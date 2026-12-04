#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace DotCraft.UnitySdk.Editor;

internal enum AgentTraceOutcome
{
    None, Started, Completed, Failed, Cancelled, TimedOut, Interrupted, Rejected, Unknown,
}

internal enum AgentTraceRowKind
{
    Event, Turn, Request, Tool,
}

internal enum AgentTraceFilter
{
    All, Input, Model, Tools, Errors,
}

internal readonly record struct AgentTraceMark(
    AgentTraceRowKey RowKey, AgentTraceFilter Lane, TimeSpan Start, TimeSpan? End, AgentTraceOutcome Outcome);

internal readonly record struct AgentTraceRowKey(
    AgentTraceRowKind Kind, Guid? SessionId, string? TurnId, int Request = 0, string? CallId = null, long Sequence = 0);

internal sealed record AgentTraceRow(
    AgentTraceRowKey Key,
    IReadOnlyList<AgentDiagnosticEvent> Events,
    AgentTraceOutcome Outcome,
    TimeSpan? WallTime = null,
    TimeSpan? AttemptTimeSum = null,
    TimeSpan? ToolTimeSum = null,
    int ModelCount = 0,
    int ToolCount = 0,
    AgentTraceUsage? Usage = null,
    bool WasRetried = false,
    bool WaitingForToolEnd = false,
    int TurnNumber = 0)
{
    internal AgentDiagnosticEvent First => Events[0];
    internal AgentDiagnosticEvent LatestAttempt => FindLatestAttempt(Events);
    internal AgentDiagnosticEvent? ToolEnd => Events.LastOrDefault(e => e.Kind == AgentDiagnosticEventKind.ToolFinished);
    internal AgentDiagnosticEvent? GameEvent => Events.LastOrDefault(e => e.GameAction is not null);
    internal string? ToolName => Events.FirstOrDefault(e => e.ToolName is not null)?.ToolName;
    internal bool HasWarning => AgentTraceTimeline.IsWarning(Outcome) || WasRetried;

    internal static AgentDiagnosticEvent FindLatestAttempt(IReadOnlyList<AgentDiagnosticEvent> events) =>
        events.Aggregate((latest, next) => next.Model!.Attempt >= latest.Model!.Attempt ? next : latest);

    internal AgentTraceOutcome AttemptOutcome(int attempt, int latestAttempt, AgentDiagnosticEvent? end) =>
        end is not null ? AgentTraceTimeline.Outcome(end) :
        attempt == latestAttempt ? Outcome : AgentTraceOutcome.Unknown;
}

internal static class AgentTraceTimeline
{
    internal static List<AgentTraceRow> Project(
        IReadOnlyList<AgentDiagnosticEvent> events, Guid? sessionId, bool live, out AgentTraceUsage usage)
    {
        var selected = events.Where(entry => sessionId is null || sessionId == entry.SessionId ||
            entry is { Kind: AgentDiagnosticEventKind.HostStateChanged, SessionId: null }).ToList();
        usage = Usage(selected);

        var turns = selected.Where(e => e.TurnId is not null && ActivityKind(e) is not null)
            .GroupBy(e => Key(e, AgentTraceRowKind.Turn));
        var groups = new List<List<AgentTraceRow>>();
        int turnNumber = 0;
        foreach (var turn in turns)
        {
            var entries = turn.ToArray();
            var terminal = entries.LastOrDefault(entry => entry.Kind == AgentDiagnosticEventKind.TurnFinished);
            var admitted = entries.FirstOrDefault(entry => entry.Kind == AgentDiagnosticEventKind.TurnAdmitted);
            var started = admitted ?? entries.FirstOrDefault(entry => entry.Kind == AgentDiagnosticEventKind.TurnStarted);
            var result = terminal is not null ? Outcome(terminal)
                : live ? AgentTraceOutcome.Started : AgentTraceOutcome.Unknown;
            var operations = Operations(entries, live && terminal is null).ToList();

            var summary = new AgentTraceRow(turn.Key, entries, result, WallTime: Span(started, terminal),
                AttemptTimeSum: Sum(operations.Select(row => row.AttemptTimeSum)),
                ToolTimeSum: Sum(operations.Select(row => row.ToolTimeSum)),
                ModelCount: operations.Count(row => row.Key.Kind == AgentTraceRowKind.Request),
                ToolCount: operations.Count(row => row.Key.Kind == AgentTraceRowKind.Tool),
                Usage: Usage(entries), TurnNumber: ++turnNumber);
            operations.Insert(0, summary);
            groups.Add(operations);
        }

        foreach (var entry in selected)
        {
            if (entry.Kind is not (AgentDiagnosticEventKind.HostStateChanged or AgentDiagnosticEventKind.TurnRejected))
                continue;
            var row = new AgentTraceRow(Key(entry, AgentTraceRowKind.Event), new[] { entry }, Outcome(entry));
            groups.Add(new List<AgentTraceRow> { row });
        }

        foreach (var row in Operations(selected.Where(e => e.TurnId is null), live))
            groups.Add(new List<AgentTraceRow> { row });

        return groups.OrderBy(group => group[0].First.Sequence).SelectMany(group => group).ToList();
    }

    internal static bool Matches(AgentTraceRow row, AgentTraceFilter filter) => filter switch
    {
        AgentTraceFilter.All => true,
        AgentTraceFilter.Errors => row.HasWarning,
        _ => Lane(row) == filter,
    };

    internal static IEnumerable<AgentTraceMark> Marks(AgentTraceRow row)
    {
        switch (Lane(row))
        {
            case AgentTraceFilter.Input:
                var input = row.Events.FirstOrDefault(e =>
                    e.Kind is AgentDiagnosticEventKind.TurnAdmitted or AgentDiagnosticEventKind.TurnRejected);
                if (input is not null)
                    yield return new(row.Key, AgentTraceFilter.Input, input.Elapsed, null, row.Outcome);
                break;
            case AgentTraceFilter.Model:
                int latestAttempt = row.LatestAttempt.Model!.Attempt;
                foreach (var attempt in row.Events.GroupBy(e => e.Model!.Attempt))
                {
                    var start = attempt.FirstOrDefault(e => e.Kind == AgentDiagnosticEventKind.ModelAttemptStarted);
                    var end = attempt.LastOrDefault(e => e.Kind == AgentDiagnosticEventKind.ModelAttemptFinished);
                    yield return MakeMark(row, AgentTraceFilter.Model, start, end, row.AttemptOutcome(attempt.Key, latestAttempt, end));
                }
                break;
            case AgentTraceFilter.Tools:
                var toolStart = row.Events.FirstOrDefault(e => e.Kind == AgentDiagnosticEventKind.ToolStarted);
                yield return MakeMark(row, AgentTraceFilter.Tools, toolStart, row.ToolEnd, row.Outcome);
                break;
        }
    }

    internal static AgentDiagnosticEvent? PromptStart(AgentTraceRow row, IReadOnlyList<AgentDiagnosticEvent> events)
    {
        if (row.Key.Kind == AgentTraceRowKind.Request)
            return row.Events.LastOrDefault(e => e.Kind == AgentDiagnosticEventKind.ModelAttemptStarted);
        if (row.Key.SessionId is not { } session || row.Key.TurnId is not { } turn)
            return null;
        return events.LastOrDefault(e => e.Kind == AgentDiagnosticEventKind.ModelAttemptStarted &&
            e.SessionId == session && e.TurnId == turn);
    }

    internal static bool IsWarning(AgentTraceOutcome outcome) => outcome is AgentTraceOutcome.Failed or
        AgentTraceOutcome.Cancelled or AgentTraceOutcome.TimedOut or AgentTraceOutcome.Interrupted or AgentTraceOutcome.Rejected;

    private static AgentTraceFilter? Lane(AgentTraceRow row) => row.Key.Kind switch
    {
        AgentTraceRowKind.Request => AgentTraceFilter.Model,
        AgentTraceRowKind.Tool => AgentTraceFilter.Tools,
        AgentTraceRowKind.Turn => AgentTraceFilter.Input,
        AgentTraceRowKind.Event when row.First.Kind == AgentDiagnosticEventKind.TurnRejected => AgentTraceFilter.Input,
        _ => null,
    };

    private static AgentTraceMark MakeMark(AgentTraceRow row, AgentTraceFilter lane,
        AgentDiagnosticEvent? start, AgentDiagnosticEvent? end, AgentTraceOutcome outcome) =>
        new(row.Key, lane, (start ?? end ?? row.First).Elapsed, Span(start, end) is not null ? end!.Elapsed : null, outcome);

    private static IEnumerable<AgentTraceRow> Operations(IEnumerable<AgentDiagnosticEvent> entries, bool live) =>
        entries.Select(e => (Entry: e, Kind: ActivityKind(e)))
            .Where(item => item.Kind is AgentTraceRowKind.Request or AgentTraceRowKind.Tool)
            .GroupBy(item => Key(item.Entry, item.Kind!.Value))
            .Select(group => Operation(group.Key, group.Select(item => item.Entry).ToArray(), live));

    private static AgentTraceRow Operation(AgentTraceRowKey key, IReadOnlyList<AgentDiagnosticEvent> entries, bool live)
    {
        var pending = live ? AgentTraceOutcome.Started : AgentTraceOutcome.Unknown;
        if (key.Kind == AgentTraceRowKind.Tool)
        {
            var end = entries.LastOrDefault(e => e.Kind == AgentDiagnosticEventKind.ToolFinished);
            var action = entries.LastOrDefault(e => e.GameAction is not null)?.GameAction;
            var result = end is not null ? Outcome(end) : pending;
            if (action is { Accepted: false } && result != AgentTraceOutcome.Failed)
                result = AgentTraceOutcome.Rejected;
            return new(key, entries, result, ToolTimeSum: end?.ToolDuration, WaitingForToolEnd: live && end is null);
        }

        var latest = AgentTraceRow.FindLatestAttempt(entries);
        bool finished = latest.Kind == AgentDiagnosticEventKind.ModelAttemptFinished;
        var start = entries.FirstOrDefault(e => e.Kind == AgentDiagnosticEventKind.ModelAttemptStarted && e.Model!.Attempt == 1);
        return new(key, entries, finished ? Outcome(latest) : pending, WallTime: Span(start, finished ? latest : null),
            AttemptTimeSum: Sum(entries.Where(e => e.Kind == AgentDiagnosticEventKind.ModelAttemptFinished).Select(e => e.Model!.Duration)),
            Usage: Usage(entries),
            WasRetried: latest.Model!.Attempt > 1);
    }

    private static AgentTraceRowKey Key(AgentDiagnosticEvent entry, AgentTraceRowKind kind) =>
        new(kind, entry.SessionId, entry.TurnId, kind == AgentTraceRowKind.Request ? entry.Model!.Request : 0,
            kind == AgentTraceRowKind.Tool ? entry.ToolCallId : null,
            kind == AgentTraceRowKind.Event || (kind == AgentTraceRowKind.Tool && string.IsNullOrEmpty(entry.ToolCallId)) ||
            (kind == AgentTraceRowKind.Request && entry.TurnId is null) ? entry.Sequence : 0);

    private static AgentTraceRowKind? ActivityKind(AgentDiagnosticEvent entry) => entry.Kind switch
    {
        AgentDiagnosticEventKind.TurnAdmitted or AgentDiagnosticEventKind.TurnStarted or
            AgentDiagnosticEventKind.TurnFinished => AgentTraceRowKind.Turn,
        AgentDiagnosticEventKind.ToolStarted or AgentDiagnosticEventKind.ToolActionObserved or
            AgentDiagnosticEventKind.ToolFinished => AgentTraceRowKind.Tool,
        AgentDiagnosticEventKind.ModelAttemptStarted or AgentDiagnosticEventKind.ModelAttemptFinished
            when entry.Model is not null => AgentTraceRowKind.Request,
        _ => null,
    };

    private static TimeSpan? Span(AgentDiagnosticEvent? start, AgentDiagnosticEvent? end) =>
        start is not null && end is not null && end.Elapsed >= start.Elapsed ? end.Elapsed - start.Elapsed : null;

    private static TimeSpan? Sum(IEnumerable<TimeSpan?> timings)
    {
        TimeSpan? sum = null;
        foreach (var timing in timings)
            if (timing is { } value)
                sum = (sum ?? TimeSpan.Zero) + value;
        return sum;
    }

    private static AgentTraceUsage Usage(IReadOnlyList<AgentDiagnosticEvent> entries)
    {
        var usage = new AgentTraceUsage();
        var unfinished = new HashSet<(AgentTraceRowKey Request, int Attempt)>();
        var coverage = new Dictionary<AgentTraceRowKey, (int Highest, int Finished)>();
        foreach (var entry in entries)
        {
            if (entry.Model is not { } model)
                continue;
            var request = Key(entry, AgentTraceRowKind.Request) with { Sequence = 0 };
            var key = (request, model.Attempt);
            if (entry.Kind == AgentDiagnosticEventKind.ModelAttemptStarted)
                unfinished.Add(key);
            else if (entry.Kind == AgentDiagnosticEventKind.ModelAttemptFinished)
            {
                unfinished.Remove(key);
                var (highest, finished) = coverage.GetValueOrDefault(request);
                coverage[request] = (Math.Max(highest, model.Attempt), finished + 1);
                usage.Add(model);
            }
        }
        usage.CostIncomplete = unfinished.Count != 0 || coverage.Values.Any(item => item.Finished < item.Highest);
        return usage;
    }

    internal static AgentTraceOutcome Outcome(AgentDiagnosticEvent entry) => entry.Kind switch
    {
        AgentDiagnosticEventKind.HostStateChanged when entry.ErrorCode is not null ||
            entry.HostState == AgentServiceState.Faulted => AgentTraceOutcome.Failed,
        AgentDiagnosticEventKind.HostStateChanged => entry.HostState switch
        {
            AgentServiceState.Starting or AgentServiceState.Stopping => AgentTraceOutcome.Started,
            AgentServiceState.Ready or AgentServiceState.Stopped => AgentTraceOutcome.Completed,
            _ => AgentTraceOutcome.Unknown,
        },
        AgentDiagnosticEventKind.ModelAttemptStarted => AgentTraceOutcome.Started,
        AgentDiagnosticEventKind.TurnRejected => AgentTraceOutcome.Rejected,
        AgentDiagnosticEventKind.TurnFinished => entry.TurnStatus switch
        {
            AgentTurnStatus.Completed => AgentTraceOutcome.Completed,
            AgentTurnStatus.Failed => AgentTraceOutcome.Failed,
            AgentTurnStatus.Cancelled => AgentTraceOutcome.Cancelled,
            AgentTurnStatus.TimedOut => AgentTraceOutcome.TimedOut,
            _ => AgentTraceOutcome.Unknown,
        },
        AgentDiagnosticEventKind.ToolFinished => entry.ToolSucceeded switch
        {
            true => AgentTraceOutcome.Completed,
            false => AgentTraceOutcome.Failed,
            _ => AgentTraceOutcome.Unknown,
        },
        AgentDiagnosticEventKind.ModelAttemptFinished => entry.Model?.Outcome switch
        {
            AgentModelAttemptOutcome.Completed => AgentTraceOutcome.Completed,
            AgentModelAttemptOutcome.Failed => AgentTraceOutcome.Failed,
            AgentModelAttemptOutcome.Cancelled => AgentTraceOutcome.Cancelled,
            AgentModelAttemptOutcome.Interrupted => AgentTraceOutcome.Interrupted,
            _ => AgentTraceOutcome.Unknown,
        },
        _ => AgentTraceOutcome.None,
    };
}
