#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DotCraft.Agents;
using DotCraft.Configuration;
using DotCraft.Tracing;
using Microsoft.Extensions.AI;

namespace DotCraft.UnitySdk;

internal sealed class AgentModelObservation(AgentDiagnosticCapture capture, AppConfig config)
{
    private readonly object _gate = new();
    private readonly Dictionary<string, ActiveTurn> _turns = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ModelPricing?> _pricing = new(StringComparer.Ordinal);

    private AgentDiagnosticCapture Capture => capture;

    internal IModelProvider Wrap(IModelProvider provider) => new ObservedProvider(this, provider);

    internal IDisposable TrackTurn(string harnessThreadId, Guid sessionId, string sdkTurnId)
    {
        lock (_gate)
            _turns.Add(harnessThreadId, new ActiveTurn(new(sessionId, sdkTurnId)));
        return new TurnLease(this, harnessThreadId);
    }

    private ObservedAttempt? Begin(string model, string credential, IEnumerable<ChatMessage> messages,
        ChatOptions? options, bool streaming)
    {
        var identity = ProviderRequestContextScope.Current?.CurrentIdentity;
        if (identity?.TurnId is not { Length: > 0 })
            return null;

        var kind = identity.RequestKind switch
        {
            ProviderRequestKind.Turn => "turn",
            ProviderRequestKind.Compaction => "compaction",
            ProviderRequestKind.CacheWarm => "cacheWarm",
            _ => null,
        };
        if (kind is null)
            return null;

        var transport = streaming ? ModelStreamAttemptRuntimeScope.Current : null;
        TurnCorrelation correlation;
        int request;
        int attempt;
        lock (_gate)
        {
            if (!_turns.TryGetValue(identity.CurrentThreadId, out var turn) || !turn.Matches(identity))
                return null;
            correlation = turn.Correlation;
            (request, attempt) = turn.Next(identity.RequestKind, PromptCacheRequestShapeTraceScope.RequestIndex,
                transport?.AttemptNumber);
        }

        var modelId = string.IsNullOrWhiteSpace(options?.ModelId) ? model : SanitizeModel(options.ModelId);
        string? systemPrompt = identity.RequestKind == ProviderRequestKind.Turn
            ? ObserveSystemPrompt(messages, options, credential) : null;
        return new ObservedAttempt(this, correlation, new(request, attempt, modelId, kind), transport, systemPrompt);
    }

    private static string? ObserveSystemPrompt(IEnumerable<ChatMessage> messages, ChatOptions? options, string credential)
    {
        // Diagnostics must not enumerate a one-shot message sequence before the provider sees it.
        if (messages is not IReadOnlyList<ChatMessage> materialized)
            return null;

        try
        {
            var instructions = new List<string>();
            if (options?.Instructions is { Length: > 0 } text)
                instructions.Add(text);

            var developer = new ChatRole("developer");
            foreach (var message in materialized)
            {
                if ((message.Role == ChatRole.System || message.Role == developer) &&
                    message.Text is { Length: > 0 } systemText)
                    instructions.Add(systemText);
            }

            string prompt = string.Join("\n\n", instructions);
            return string.IsNullOrEmpty(credential) ? prompt :
                prompt.Replace(credential, "[redacted]", StringComparison.Ordinal);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private ModelPricing? ResolvePricing(string model)
    {
        lock (_gate)
        {
            if (!_pricing.TryGetValue(model, out var pricing))
            {
                try { pricing = ModelCatalog.ResolvePricing(config, model); }
                catch (Exception) { pricing = null; }
                _pricing[model] = pricing;
            }
            return pricing;
        }
    }

    private static string SanitizeModel(string? value)
    {
        value = value?.Trim();
        if (value is not { Length: > 0 and <= 160 } || !char.IsAsciiLetterOrDigit(value[0])
            || value.Contains(":/", StringComparison.Ordinal))
            return "(unknown)";

        foreach (var c in value)
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_' or '/' or ':' or '@'))
                return "(unknown)";
        return value;
    }

    private sealed record TurnCorrelation(Guid SessionId, string TurnId);

    private sealed class TurnLease(AgentModelObservation owner, string threadId) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            lock (owner._gate)
                owner._turns.Remove(threadId);
        }
    }

    private sealed class ActiveTurn(TurnCorrelation correlation)
    {
        private readonly Dictionary<(ProviderRequestKind Kind, int Index), (int Request, int Attempt)> _indexed = new();
        private readonly Dictionary<ProviderRequestKind, (int Request, int Attempt, int TransportAttempt)> _unindexed = new();
        private string? _harnessTurnId;
        private int _nextRequest;

        internal TurnCorrelation Correlation { get; } = correlation;

        internal bool Matches(ProviderConversationIdentity identity)
        {
            if (identity.RequestKind == ProviderRequestKind.Turn)
                _harnessTurnId ??= identity.TurnId;
            if (identity.RequestKind == ProviderRequestKind.CacheWarm && _harnessTurnId is null)
                return false;

            // Compaction can refer to the turn whose history is being compacted, not its caller.
            return identity.RequestKind == ProviderRequestKind.Compaction || _harnessTurnId == identity.TurnId;
        }

        internal (int Request, int Attempt) Next(ProviderRequestKind kind, int? index, int? transportAttempt)
        {
            if (index is > 0)
            {
                var key = (kind, index.Value);
                var next = _indexed.TryGetValue(key, out var current)
                    ? (current.Request, current.Attempt + 1)
                    : (++_nextRequest, 1);
                return _indexed[key] = next;
            }

            if (transportAttempt is not > 0)
                return (++_nextRequest, 1);

            var retry = _unindexed.TryGetValue(kind, out var previous) && transportAttempt == previous.TransportAttempt + 1;
            int request = retry ? previous.Request : ++_nextRequest;
            int attempt = retry ? previous.Attempt + 1 : 1;
            _unindexed[kind] = (request, attempt, transportAttempt.Value);
            return (request, attempt);
        }
    }

    private sealed class ObservedProvider(AgentModelObservation observer, IModelProvider inner) : IModelProvider
    {
        public IReadOnlyCollection<string> Protocols => inner.Protocols;

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            inner.GetService(serviceType, serviceKey);

        public IChatClient CreateChatClient(EffectiveModelRuntime runtime) =>
            new ObservedChatClient(observer, inner.CreateChatClient(runtime), SanitizeModel(runtime.Model), runtime.ApiKey);
    }

    private sealed class ObservedChatClient(AgentModelObservation observer, IChatClient inner, string model, string credential)
        : DelegatingChatClient(inner)
    {
        public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var attempt = observer.Begin(model, credential, messages, options, streaming: false);
            Exception? failure = null;
            try
            {
                var response = await base.GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
                attempt?.Observe(response);
                return response;
            }
            catch (Exception error)
            {
                failure = error;
                throw;
            }
            finally
            {
                attempt?.Finish(AgentModelAttemptOutcome.Completed, failure, cancellationToken);
            }
        }

        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var attempt = observer.Begin(model, credential, messages, options, streaming: true);
            var outcome = AgentModelAttemptOutcome.Interrupted;
            Exception? failure = null;
            try
            {
                IAsyncEnumerator<ChatResponseUpdate> stream;
                try
                {
                    stream = base.GetStreamingResponseAsync(messages, options, cancellationToken)
                        .GetAsyncEnumerator(cancellationToken);
                }
                catch (Exception error)
                {
                    failure = error;
                    throw;
                }

                try
                {
                    while (true)
                    {
                        ChatResponseUpdate update;
                        try
                        {
                            if (!await stream.MoveNextAsync().ConfigureAwait(false))
                            {
                                outcome = AgentModelAttemptOutcome.Completed;
                                break;
                            }
                            update = stream.Current;
                        }
                        catch (Exception error)
                        {
                            failure = error;
                            throw;
                        }

                        attempt?.Observe(update);
                        yield return update;
                    }
                }
                finally
                {
                    try { await stream.DisposeAsync().ConfigureAwait(false); }
                    catch (Exception error)
                    {
                        failure = error;
                        throw;
                    }
                }
            }
            finally
            {
                attempt?.Finish(outcome, failure, cancellationToken);
            }
        }
    }

    private sealed class ObservedAttempt
    {
        private readonly AgentModelObservation _owner;
        private readonly AgentDiagnosticCapture _capture;
        private readonly TurnCorrelation _turn;
        private readonly AgentModelDiagnostic _started;
        private readonly ModelStreamAttemptRuntimeContext? _transport;
        private readonly long _timestamp = Stopwatch.GetTimestamp();
        private AgentModelUsage? _usage;
        private decimal? _reportedCost;
        private decimal _costMultiplier = 1m;
        private string? _responseFailure;

        internal ObservedAttempt(AgentModelObservation owner, TurnCorrelation turn, AgentModelDiagnostic started,
            ModelStreamAttemptRuntimeContext? transport, string? systemPrompt)
        {
            _owner = owner;
            _capture = owner.Capture;
            _turn = turn;
            _started = started;
            _transport = transport;
            _capture.RecordModel(AgentDiagnosticEventKind.ModelAttemptStarted,
                _turn.SessionId, _turn.TurnId, _started, systemPrompt);
        }

        internal void Observe(ChatResponse? response)
        {
            if (response is null)
                return;
            try
            {
                foreach (var message in response.Messages)
                    ObserveContents(message.Contents);
                ObserveUsage(response.Usage);
                ObserveCost(response.AdditionalProperties);
            }
            catch (Exception)
            {
                // Reading optional diagnostics must not replace a provider's response or exception.
            }
        }

        internal void Observe(ChatResponseUpdate? update)
        {
            if (update is null)
                return;
            try
            {
                ObserveContents(update.Contents);
                ObserveCost(update.AdditionalProperties);
            }
            catch (Exception) { }
        }

        private void ObserveCost(AdditionalPropertiesDictionary? properties)
        {
            if (ProviderReportedCost.TryGet(properties) is { } reported)
                _reportedCost = (_reportedCost ?? 0) + reported;
            if (ProviderCostMultiplier.TryGet(properties) is { } multiplier)
                _costMultiplier = multiplier;
        }

        private void ObserveContents(IList<AIContent> contents)
        {
            foreach (var content in contents)
            {
                if (content is UsageContent usage)
                    ObserveUsage(usage.Details);
                else if (content is ErrorContent error)
                {
                    if (string.Equals(error.ErrorCode, "server_error", StringComparison.OrdinalIgnoreCase))
                        _responseFailure = ProviderFailureKinds.ToWireName(ProviderFailureKind.InternalServerError);
                    else
                        _responseFailure ??= "providerResponseError";
                }
            }
        }

        private void ObserveUsage(UsageDetails? details)
        {
            if (details is null)
                return;

            // The extractor defaults omitted fields to zero. Keep their presence separately.
            var snapshot = TokenUsageExtractor.FromUsageDetails(details);
            var input = details.InputTokenCount is >= 0 ? snapshot.InputTokens : _usage?.InputTokens;
            var output = details.OutputTokenCount is >= 0 ? snapshot.OutputTokens : _usage?.OutputTokens;
            var cached = details.CachedInputTokenCount is >= 0 || snapshot.CachedInputTokens > 0
                ? snapshot.CachedInputTokens : _usage?.CachedInputTokens;
            var reasoning = details.ReasoningTokenCount is >= 0 || snapshot.ReasoningOutputTokens > 0
                ? snapshot.ReasoningOutputTokens : _usage?.ReasoningOutputTokens;
            var cacheWrite = snapshot.CacheWriteInputTokens > 0 ? snapshot.CacheWriteInputTokens : _usage?.CacheWriteInputTokens;
            if (input.HasValue || output.HasValue || cached.HasValue || reasoning.HasValue || cacheWrite.HasValue)
                _usage = new(input, output, cached, reasoning, cacheWrite);
        }

        internal void Finish(AgentModelAttemptOutcome outcome, Exception? error, CancellationToken cancellationToken)
        {
            var elapsed = Stopwatch.GetElapsedTime(_timestamp);
            var status = NormalizeStatus(_transport?.StatusCode);
            string? failureKind = null;
            if (cancellationToken.IsCancellationRequested
                && (error is OperationCanceledException || outcome == AgentModelAttemptOutcome.Interrupted && error is null))
            {
                outcome = AgentModelAttemptOutcome.Cancelled;
            }
            else if (error is not null)
            {
                outcome = AgentModelAttemptOutcome.Failed;
                var failure = DescribeFailure(error, status);
                status = failure.Status;
                failureKind = failure.Kind;
            }
            else if (outcome == AgentModelAttemptOutcome.Completed && _responseFailure is not null)
            {
                outcome = AgentModelAttemptOutcome.Failed;
                failureKind = _responseFailure;
            }

            _capture.RecordModel(AgentDiagnosticEventKind.ModelAttemptFinished,
                _turn.SessionId, _turn.TurnId, _started with
                {
                    Outcome = outcome, Duration = elapsed, FailureKind = failureKind, HttpStatus = status, Usage = _usage,
                    Cost = ResolveCost(),
                });
        }

        private AgentModelCost? ResolveCost()
        {
            if (_reportedCost is { } reported)
                return new(reported, ReportedByProvider: true);
            if (_usage is not { } usage || (usage.InputTokens is null && usage.OutputTokens is null))
                return null;

            var billed = new ProviderHttpUsage(usage.InputTokens ?? 0, usage.OutputTokens ?? 0,
                usage.CachedInputTokens ?? 0, usage.CacheWriteInputTokens ?? 0);
            return ModelCostCalculator.Resolve(_owner.ResolvePricing(_started.Model), billed, _costMultiplier) is { } cost
                ? new(cost, ReportedByProvider: false)
                : null;
        }

        private static int? NormalizeStatus(int? status) => status is >= 100 and <= 599 ? status : null;

        private static (string? Kind, int? Status) DescribeFailure(Exception error, int? transportStatus)
        {
            for (var current = error; current is not null; current = current.InnerException)
                if (current is ProviderFailureException carried)
                    return (ProviderFailureKinds.ToWireName(carried.Failure.Kind),
                        NormalizeStatus(carried.Failure.HttpStatus) ?? transportStatus);

            int? exceptionStatus = null;
            try { exceptionStatus = NormalizeStatus((int?)DefaultProviderFailureClassifier.TryReadStatusCode(error)); }
            catch (Exception) { }

            int? status = exceptionStatus ?? transportStatus;
            var kind = status is >= 400
                ? DefaultProviderFailureClassifier.FromStatusCode((HttpStatusCode)status.Value)
                : error switch
                {
                    HttpIOException { HttpRequestError: HttpRequestError.ResponseEnded } or TimeoutException
                        or OperationCanceledException => ProviderFailureKind.ResponseStreamDisconnected,
                    HttpRequestException or IOException or SocketException => ProviderFailureKind.HttpConnectionFailed,
                    _ => ProviderFailureKind.Other,
                };
            return (kind == ProviderFailureKind.Other ? null : ProviderFailureKinds.ToWireName(kind), status);
        }
    }
}
