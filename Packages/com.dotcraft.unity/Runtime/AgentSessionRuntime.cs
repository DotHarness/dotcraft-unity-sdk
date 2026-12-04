#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DotCraft.Sessions;
using Microsoft.Extensions.AI;

namespace DotCraft.UnitySdk;

internal sealed class AgentSessionRuntime(
    ISessionService sessions,
    HostSettings settings,
    GameSessionDirectory directory,
    AgentDiagnosticCapture? diagnostics,
    AgentModelObservation? modelObservation)
{
    private const string Channel = "unity.game";
    private const int MaxInputLength = 32_768;

    private readonly object _gate = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly SemaphoreSlim _opening = new(1);
    private readonly Dictionary<string, AgentSession> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AgentTurn> _turns = new(StringComparer.Ordinal);
    private Task? _stop;
    private bool _stopping;
    private int _operations;

    internal Task<AgentSession> OpenAsync(AgentSessionKey key, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (string.IsNullOrWhiteSpace(key.ProfileId) || string.IsNullOrWhiteSpace(key.PlayerId)
            || string.IsNullOrWhiteSpace(key.ActorId) || string.IsNullOrWhiteSpace(key.ConversationId)
            || (key.SaveId is not null && string.IsNullOrWhiteSpace(key.SaveId)))
            throw new AgentServiceException("invalid_session_key", "Provide a stable profile, player, actor and conversation ID.");

        if (!settings.Profiles.TryGetValue(key.ProfileId, out var profile))
            throw new AgentServiceException("unknown_profile", "The requested agent profile is not configured.");

        return RunOperationAsync(token => OpenCoreAsync(key, profile, token), "session_open_failed",
            "The agent session could not be opened.", ct);
    }

    private async Task<AgentSession> OpenCoreAsync(AgentSessionKey key, ResolvedAgentProfile profile, CancellationToken ct)
    {
        var id = ThreadIdFor(key);
        await _opening.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_sessions.TryGetValue(id, out var existing))
            {
                if (existing.Key != key)
                    throw SessionConflict();
                return existing;
            }

            SessionThread? stored;
            try { stored = (await sessions.ReadThreadSnapshotAsync(id, ct).ConfigureAwait(false)).Thread; }
            catch (ThreadNotFoundException) { stored = null; }

            if (stored is not null)
                ValidateStoredThread(stored, id, key);

            if (!directory.TryGet(id, out var binding))
            {
                binding = new GameSessionBinding(key, profile.Tools, diagnostics);
                directory.Register(id, binding);
            }
            else if (binding.Key != key)
            {
                throw SessionConflict();
            }

            if (stored is null)
            {
                await sessions.CreateThreadAsync(
                    new SessionIdentity
                    {
                        ChannelName = Channel,
                        UserId = key.PlayerId,
                        ChannelContext = id,
                        WorkspacePath = settings.Workspace,
                    },
                    new ThreadConfiguration { ApprovalPolicy = ApprovalPolicy.Deny },
                    threadId: id,
                    ct: ct,
                    composition: new ThreadComposition { SystemPrompt = profile.SystemPrompt, ToolSources = [GameToolSource.Id] })
                    .ConfigureAwait(false);
            }
            else
            {
                // Cold loading settles an interrupted Turn without preparing or contacting its provider.
                await sessions.GetThreadAsync(id, ct).ConfigureAwait(false);
            }

            var session = new AgentSession(this, id, binding);
            _sessions.Add(id, session);
            diagnostics?.RecordSessionOpened(session.DiagnosticId);
            return session;
        }
        finally
        {
            _opening.Release();
        }
    }

    private void ValidateStoredThread(SessionThread thread, string id, AgentSessionKey key)
    {
        if (thread.Id != id || thread.OriginChannel != Channel
            || thread.WorkspacePath != settings.Workspace || thread.UserId != key.PlayerId
            || thread.ChannelContext != id || thread.HistoryMode != HistoryMode.Server || thread.Ephemeral
            || thread.Configuration?.ApprovalPolicy != ApprovalPolicy.Deny
            || thread.Composition?.ToolSources is not [GameToolSource.Id])
            throw SessionConflict();
    }

    private static string ThreadIdFor(AgentSessionKey key)
    {
        string?[] identity = [key.ProfileId, key.PlayerId, key.ActorId, key.ConversationId, key.SaveId];
        var hash = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(identity));
        return "unity_v1_" + Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static AgentServiceException SessionConflict() =>
        new("session_conflict", "Stored history does not belong to the requested agent session.");

    internal Task<IReadOnlyList<AgentMessage>> ReadHistoryAsync(AgentSession session, CancellationToken ct) =>
        RunOperationAsync<IReadOnlyList<AgentMessage>>(async token =>
        {
            var messages = new List<AgentMessage>();
            ThreadHistoryCursor? cursor = null;
            do
            {
                var page = await sessions.ListThreadItemsAsync(session.ThreadId, null, cursor, 100,
                    ThreadHistorySortDirection.Ascending, token).ConfigureAwait(false);
                foreach (var entry in page.Data)
                {
                    if (entry.Item.AsUserMessage is { } user)
                        messages.Add(new(AgentMessageRole.User, user.Text));
                    else if (entry.Item.AsAgentMessage is { } agent)
                        messages.Add(new(AgentMessageRole.Assistant, agent.Text));
                }

                cursor = page.NextCursor;
            } while (cursor is not null);

            return messages.AsReadOnly();
        }, "history_unavailable", "The session history could not be read.", ct);

    internal Task<AgentTurn> SendAsync(AgentSession session, string input, CancellationToken ct)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(input) || input.Length > MaxInputLength)
                throw new AgentServiceException("invalid_input", "Provide a nonempty prompt of at most 32768 characters.");

            ct.ThrowIfCancellationRequested();
            var admitted = new TaskCompletionSource<AgentTurn>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate)
            {
                ThrowIfStopping();
                if (_turns.ContainsKey(session.ThreadId))
                    throw new AgentServiceException("session_busy", "The session already has an active Turn.");
                if (_turns.Count >= settings.MaxConcurrentTurns)
                    throw new AgentServiceException("turn_capacity", "The Agent Service is at its active Turn limit.");

                var turn = new AgentTurn(session.Binding);
                _turns.Add(session.ThreadId, turn);
                _operations++;
                _ = Task.Run(() => RunTurnAsync(session, input, turn, admitted, ct));
            }
            return admitted.Task;
        }
        catch (AgentServiceException error)
        {
            diagnostics?.RecordTurnRejected(session.DiagnosticId, error.Code);
            throw;
        }
        catch (OperationCanceledException)
        {
            diagnostics?.RecordTurnRejected(session.DiagnosticId, "admission_cancelled");
            throw;
        }
    }

    private async Task RunTurnAsync(AgentSession session, string input, AgentTurn turn,
        TaskCompletionSource<AgentTurn> admitted, CancellationToken caller)
    {
        var outcome = new AgentTurnResult(AgentTurnStatus.Failed, "turn_failed");
        AgentServiceException? rejection = null;
        IDisposable? modelTurn = null;
        using var timeout = new CancellationTokenSource(settings.TurnTimeout);
        try
        {
            IAsyncEnumerable<SessionEvent> stream;
            using (var admission = CancellationTokenSource.CreateLinkedTokenSource(caller, _shutdown.Token, timeout.Token))
            {
                var ct = admission.Token;
                await sessions.ResumeThreadAsync(session.ThreadId, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                session.Binding.SetActive(turn.Id, settings.MaxToolCalls);
                ct.ThrowIfCancellationRequested();
                if (turn.Cancellation.IsCompleted)
                    throw new OperationCanceledException(ct);
                modelTurn = modelObservation?.TrackTurn(session.ThreadId, session.DiagnosticId, turn.Id);
                // Keep the reader alive until Harness has settled the Turn, including after cancellation.
                stream = sessions.SubmitInputAsync(session.ThreadId, [new TextContent(input)], ct: CancellationToken.None);
            }

            diagnostics?.RecordTurn(AgentDiagnosticEventKind.TurnAdmitted, session.DiagnosticId, turn.Id);
            admitted.TrySetResult(turn);
            outcome = await ObserveTurnAsync(session, stream, turn, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!admitted.Task.IsCompleted
            && (caller.IsCancellationRequested || timeout.IsCancellationRequested || _shutdown.IsCancellationRequested
                || turn.Cancellation.IsCompleted))
        {
            rejection = timeout.IsCancellationRequested
                ? new AgentServiceException("turn_timeout", "The Turn timed out before it was admitted.")
                : new AgentServiceException("host_stopping", "The Agent Service is stopping.");
        }
        catch (Exception)
        {
            rejection = new AgentServiceException("turn_start_failed", "The Turn could not be started.");
        }
        finally
        {
            modelTurn?.Dispose();
            session.Binding.ClearActive(turn.Id);
            lock (_gate)
            {
                _turns.Remove(session.ThreadId);
                if (!admitted.Task.IsCompleted)
                {
                    if (caller.IsCancellationRequested)
                    {
                        diagnostics?.RecordTurnRejected(session.DiagnosticId, "admission_cancelled");
                        admitted.TrySetCanceled(caller);
                    }
                    else
                    {
                        rejection ??= new AgentServiceException("turn_start_failed", "The Turn could not be started.");
                        diagnostics?.RecordTurnRejected(session.DiagnosticId, rejection.Code);
                        admitted.TrySetException(rejection);
                    }
                }
                else
                {
                    diagnostics?.RecordTurn(AgentDiagnosticEventKind.TurnFinished, session.DiagnosticId, turn.Id,
                        outcome.Status, outcome.ErrorCode);
                }
                turn.Finish(outcome);
                EndOperation();
            }
        }
    }

    private async Task<AgentTurnResult> ObserveTurnAsync(AgentSession session, IAsyncEnumerable<SessionEvent> stream,
        AgentTurn turn, CancellationToken timeout)
    {
        var harnessTurnId = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var terminal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var deadline = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var deadlineRegistration = timeout.UnsafeRegister(static state => ((TaskCompletionSource)state!).TrySetResult(), deadline);
        var pump = PumpAsync();

        Task first = await Task.WhenAny(pump, turn.Cancellation, deadline.Task).ConfigureAwait(false);
        var timedOut = first == deadline.Task;
        if (first != pump)
        {
            turn.Cancel();
            await Task.WhenAny(harnessTurnId.Task, pump).ConfigureAwait(false);
            if (harnessTurnId.Task.IsCompletedSuccessfully && !terminal.Task.IsCompleted && !pump.IsCompleted)
            {
                try
                {
                    await sessions.CancelTurnAsync(session.ThreadId, await harnessTurnId.Task.ConfigureAwait(false))
                        .ConfigureAwait(false);
                }
                finally
                {
                    await pump.ConfigureAwait(false);
                }
            }
        }

        var result = await pump.ConfigureAwait(false);
        return timedOut && result.Status == AgentTurnStatus.Cancelled
            ? new(AgentTurnStatus.TimedOut, "turn_timeout")
            : result;

        async Task<AgentTurnResult> PumpAsync()
        {
            AgentTurnResult? outcome = null;
            Dictionary<string, long>? toolStarts = null;
            Dictionary<string, string>? toolArguments = null;
            Dictionary<string, StringBuilder>? streamedArguments = null;
            await foreach (var item in stream.ConfigureAwait(false))
            {
                if (item.TurnId is { Length: > 0 } id)
                    harnessTurnId.TrySetResult(id);
                switch (item.EventType)
                {
                    case SessionEventType.TurnStarted:
                        diagnostics?.RecordTurn(AgentDiagnosticEventKind.TurnStarted, session.DiagnosticId, turn.Id);
                        turn.Emit(new(AgentTurnEventKind.Started));
                        break;
                    case SessionEventType.ItemDelta when item.DeltaPayload is { } delta:
                        turn.Emit(new(AgentTurnEventKind.TextDelta, Text: delta.TextDelta));
                        break;
                    case SessionEventType.ItemDelta when diagnostics is not null
                        && item.ToolCallArgumentsDeltaPayload is { ToolName: { } toolName, CallId: { } callId } argsDelta:
                        if (!string.IsNullOrWhiteSpace(callId) && !string.IsNullOrEmpty(argsDelta.Delta))
                        {
                            streamedArguments ??= new(StringComparer.Ordinal);
                            if (!streamedArguments.TryGetValue(callId, out var buffer))
                                streamedArguments.Add(callId, buffer = new StringBuilder());
                            buffer.Append(argsDelta.Delta);
                        }
                        RecordToolStarted(toolName, callId);
                        break;
                    case SessionEventType.ItemStarted when item.ItemPayload?.AsToolCall is { } call:
                        if (diagnostics is not null)
                            RecordToolStarted(call.ToolName, call.CallId, KeepArguments(call));
                        turn.Emit(new(AgentTurnEventKind.ToolStarted, ToolName: call.ToolName, CallId: call.CallId));
                        break;
                    case SessionEventType.ItemCompleted when diagnostics is not null && item.ItemPayload?.AsToolCall is { } call:
                        // Streaming providers announce the call first and attach its arguments on completion.
                        KeepArguments(call);
                        break;
                    case SessionEventType.ItemCompleted when item.ItemPayload?.AsToolResult is { } result:
                        if (diagnostics is not null)
                        {
                            TimeSpan? duration = toolStarts?.Remove(result.CallId, out var started) == true
                                ? Stopwatch.GetElapsedTime(started) : null;
                            string? arguments = toolArguments?.Remove(result.CallId, out var recorded) == true ? recorded
                                : streamedArguments?.Remove(result.CallId, out var streamed) == true ? streamed.ToString() : null;
                            streamedArguments?.Remove(result.CallId);
                            diagnostics.RecordTool(AgentDiagnosticEventKind.ToolFinished, session.DiagnosticId, turn.Id,
                                result.ToolName, result.CallId, result.Success, duration, arguments, result.Result);
                        }
                        turn.Emit(new(AgentTurnEventKind.ToolCompleted, ToolName: result.ToolName,
                            CallId: result.CallId, Success: result.Success));
                        break;
                    case SessionEventType.TurnCompleted:
                        outcome = new(AgentTurnStatus.Completed);
                        terminal.TrySetResult();
                        break;
                    case SessionEventType.TurnCancelled:
                        outcome = new(AgentTurnStatus.Cancelled);
                        terminal.TrySetResult();
                        break;
                    case SessionEventType.TurnFailed:
                        outcome = new(AgentTurnStatus.Failed, "turn_failed");
                        terminal.TrySetResult();
                        break;
                }
            }
            return outcome ?? new(AgentTurnStatus.Failed, "turn_incomplete");

            string? KeepArguments(ToolCallPayload call)
            {
                if (call.Arguments?.ToJsonString() is not { } arguments || string.IsNullOrWhiteSpace(call.CallId))
                    return null;
                (toolArguments ??= new(StringComparer.Ordinal))[call.CallId] = arguments;
                return arguments;
            }

            void RecordToolStarted(string toolName, string callId, string? arguments = null)
            {
                // A streaming preview may announce the name before it has a call ID.
                if (diagnostics is null || string.IsNullOrWhiteSpace(callId))
                    return;

                toolStarts ??= new(StringComparer.Ordinal);
                if (toolStarts.TryAdd(callId, Stopwatch.GetTimestamp()))
                    diagnostics.RecordTool(AgentDiagnosticEventKind.ToolStarted, session.DiagnosticId, turn.Id,
                        toolName, callId, arguments: arguments);
            }
        }
    }

    internal Task StopAsync()
    {
        lock (_gate)
        {
            if (_stop is not null)
                return _stop;

            _stopping = true;
            foreach (var turn in _turns.Values)
                turn.Cancel();
            if (_operations == 0)
                _drained.TrySetResult();
            return _stop = StopCoreAsync();
        }
    }

    private async Task StopCoreAsync()
    {
        try { await _shutdown.CancelAsync().ConfigureAwait(false); }
        finally
        {
            await _drained.Task.ConfigureAwait(false);
            _shutdown.Dispose();
        }
    }

    private Task<T> RunOperationAsync<T>(Func<CancellationToken, Task<T>> run, string code, string message, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            ThrowIfStopping();
            _operations++;
            return Task.Run(async () =>
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _shutdown.Token);
                try { return await run(linked.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (linked.IsCancellationRequested) { throw; }
                catch (AgentServiceException) { throw; }
                catch (Exception) { throw new AgentServiceException(code, message); }
                finally
                {
                    lock (_gate) EndOperation();
                }
            });
        }
    }

    private void ThrowIfStopping()
    {
        if (_stopping)
            throw new AgentServiceException("host_stopping", "The Agent Service is stopping.");
    }

    private void EndOperation()
    {
        if (--_operations == 0 && _stopping)
            _drained.TrySetResult();
    }
}
