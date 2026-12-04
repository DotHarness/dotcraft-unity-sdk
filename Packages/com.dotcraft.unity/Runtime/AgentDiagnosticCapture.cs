#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace DotCraft.UnitySdk;

internal enum AgentDiagnosticEventKind
{
    HostStateChanged,
    SessionOpened,
    TurnRejected,
    TurnAdmitted,
    TurnStarted,
    TurnFinished,
    ToolStarted,
    ToolFinished,
    ModelAttemptStarted,
    ModelAttemptFinished,
    ToolActionObserved,
}

internal sealed record AgentDiagnosticEvent(
    long Sequence,
    TimeSpan Elapsed,
    AgentDiagnosticEventKind Kind,
    Guid? SessionId = null,
    string? TurnId = null,
    AgentServiceState? HostState = null,
    AgentTurnStatus? TurnStatus = null,
    string? ErrorCode = null,
    string? ToolName = null,
    string? ToolCallId = null,
    bool? ToolSucceeded = null,
    TimeSpan? ToolDuration = null,
    AgentModelDiagnostic? Model = null,
    string? ToolArguments = null,
    string? ToolResult = null,
    GameActionDiagnostic? GameAction = null,
    string? SystemPrompt = null);

internal sealed record AgentDiagnosticSnapshot(
    Guid RunId,
    DateTimeOffset StartedAtUtc,
    IReadOnlyList<AgentDiagnosticEvent> Events,
    long DroppedCount);

internal sealed class AgentDiagnosticCapture
{
    private const int DefaultCapacity = 4096;
    private const int MaxPayloadChars = 8192;
    private const int MaxGameChanges = 6;

    private readonly object _gate = new();
    private readonly AgentDiagnosticEvent[] _events;
    private readonly long _startedTimestamp = Stopwatch.GetTimestamp();
    private long _sequence;

    internal AgentDiagnosticCapture(int capacity = DefaultCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _events = new AgentDiagnosticEvent[capacity];
    }

    internal Guid RunId { get; } = Guid.NewGuid();
    internal DateTimeOffset StartedAtUtc { get; } = DateTimeOffset.UtcNow;

    internal long EventSequence
    {
        get { lock (_gate) return _sequence; }
    }

    internal AgentDiagnosticSnapshot ReadSnapshot()
    {
        lock (_gate)
        {
            int count = (int)Math.Min(_sequence, _events.Length);
            long dropped = _sequence - count;
            int first = (int)(dropped % _events.Length);
            int firstCount = Math.Min(count, _events.Length - first);
            var copy = new AgentDiagnosticEvent[count];
            Array.Copy(_events, first, copy, 0, firstCount);
            Array.Copy(_events, 0, copy, firstCount, count - firstCount);
            return new(RunId, StartedAtUtc, Array.AsReadOnly(copy), dropped);
        }
    }

    internal void RecordHostState(AgentServiceState state, string? errorCode = null) =>
        Append(AgentDiagnosticEventKind.HostStateChanged, hostState: state, errorCode: errorCode);

    internal void RecordSessionOpened(Guid sessionId) =>
        Append(AgentDiagnosticEventKind.SessionOpened, sessionId);

    internal void RecordTurnRejected(Guid sessionId, string errorCode) =>
        Append(AgentDiagnosticEventKind.TurnRejected, sessionId, errorCode: errorCode);

    internal void RecordTurn(AgentDiagnosticEventKind kind, Guid sessionId, string turnId,
        AgentTurnStatus? status = null, string? errorCode = null) =>
        Append(kind, sessionId, turnId, turnStatus: status, errorCode: errorCode);

    internal void RecordTool(AgentDiagnosticEventKind kind, Guid sessionId, string turnId,
        string toolName, string? callId, bool? success = null, TimeSpan? duration = null,
        string? arguments = null, string? result = null) =>
        Append(kind, sessionId, turnId, toolName: toolName, toolCallId: callId,
            toolSucceeded: success, toolDuration: duration,
            toolArguments: BoundPayload(arguments), toolResult: BoundPayload(result));

    internal void RecordGameAction(Guid sessionId, string turnId, string toolName,
        string callId, GameActionDiagnostic action)
    {
        List<GameActionChange>? changes = null;
        if (action.Changes is { Count: > 0 } reported)
        {
            changes = new List<GameActionChange>(Math.Min(reported.Count, MaxGameChanges));
            for (int i = 0; i < Math.Min(reported.Count, MaxGameChanges); i++)
            {
                if (reported[i] is { } change && BoundLabel(change.Name, 40) is { } name)
                    changes.Add(new GameActionChange(name, BoundLabel(change.Before, 80) ?? "", BoundLabel(change.After, 80) ?? ""));
            }
        }

        var bounded = new GameActionDiagnostic(action.Accepted,
            BoundLabel(action.Summary, 180) ?? (action.Accepted ? "Applied" : "Rejected"), changes?.AsReadOnly());
        Append(AgentDiagnosticEventKind.ToolActionObserved, sessionId, turnId, toolName: toolName,
            toolCallId: callId, gameAction: bounded);
    }

    private static string? BoundLabel(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var text = value.Trim();
        if (text.Length > maxLength)
            text = text[..(maxLength - 1)] + "…";
        return text.Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ');
    }

    internal static string? BoundPayload(string? payload) =>
        payload is null || payload.Length <= MaxPayloadChars
            ? payload
            : payload[..MaxPayloadChars] + $"\n… truncated ({payload.Length:N0} characters total)";

    internal void RecordModel(AgentDiagnosticEventKind kind, Guid sessionId, string turnId, AgentModelDiagnostic model,
        string? systemPrompt = null) => Append(kind, sessionId, turnId, model: model, systemPrompt: BoundPayload(systemPrompt));

    private void Append(AgentDiagnosticEventKind kind, Guid? sessionId = null, string? turnId = null,
        AgentServiceState? hostState = null, AgentTurnStatus? turnStatus = null, string? errorCode = null, string? toolName = null,
        string? toolCallId = null, bool? toolSucceeded = null, TimeSpan? toolDuration = null, AgentModelDiagnostic? model = null,
        string? toolArguments = null, string? toolResult = null, GameActionDiagnostic? gameAction = null, string? systemPrompt = null)
    {
        lock (_gate)
        {
            long sequence = _sequence + 1;
            _events[(int)(_sequence % _events.Length)] = new(sequence, Stopwatch.GetElapsedTime(_startedTimestamp),
                kind, sessionId, turnId, hostState, turnStatus, errorCode, toolName, toolCallId,
                toolSucceeded, toolDuration, model, toolArguments, toolResult, gameAction, systemPrompt);
            _sequence = sequence;
        }
    }
}
