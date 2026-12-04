#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DotCraft.UnitySdk.Editor;

internal readonly record struct AgentTraceRowText(string Title, string Duration, string Time);

internal readonly record struct AgentTraceBlock(string Label, string Text, string? Original = null);

internal readonly record struct AgentTraceFieldGroup(string Label, IReadOnlyList<(string Label, string Value)> Fields);

internal sealed record AgentTraceDetailText(
    AgentTraceRowKey Key, string Title, string Status, AgentTraceOutcome Outcome,
    IReadOnlyList<(string Label, string Value)> Fields, IReadOnlyList<AgentTraceBlock> Blocks,
    IReadOnlyList<AgentTraceFieldGroup> Groups, IReadOnlyList<string> Notes, string Diagnostics);

internal static class AgentTraceText
{
    internal static string Name(AgentTraceOutcome outcome) => outcome switch
    {
        AgentTraceOutcome.Started => "In progress",
        AgentTraceOutcome.TimedOut => "Timed out",
        AgentTraceOutcome.Unknown => "Not recorded",
        _ => outcome.ToString(),
    };

    internal static AgentTraceRowText Row(AgentTraceRow row)
    {
        string title = row.Key.Kind switch
        {
            AgentTraceRowKind.Turn => $"Turn {row.TurnNumber:00}",
            AgentTraceRowKind.Request => $"Model request {row.Key.Request}",
            AgentTraceRowKind.Tool => row.ToolName ?? "Tool call",
            _ => EventTitle(row),
        };
        var duration = row.Key.Kind == AgentTraceRowKind.Tool ? row.ToolEnd?.ToolDuration : row.WallTime;
        return new(title, Duration(duration) ?? "—", Elapsed(row.First.Elapsed));
    }

    internal static bool MatchesSearch(AgentTraceRow row, string query)
    {
        if (query.Length == 0)
            return true;
        bool Contains(string? value) => value?.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        var entries = row.Key.Kind == AgentTraceRowKind.Turn
            ? row.Events.Where(e => e.Kind == AgentDiagnosticEventKind.TurnFinished)
            : row.Events;
        return Contains(Row(row).Title) || Contains(Status(row)) || entries.Any(e =>
            Contains(e.ErrorCode) || Contains(e.Model?.Model) || Contains(e.Model?.FailureKind) ||
            Contains(e.ToolArguments) || Contains(e.ToolResult) || Contains(e.GameAction?.Summary) ||
            (e.GameAction?.Changes?.Any(c => Contains(c.Name) || Contains(c.Before) || Contains(c.After)) ?? false));
    }

    internal static AgentTraceDetailText Detail(AgentTraceRow row, AgentDiagnosticSnapshot snapshot)
    {
        var entry = row.First;
        var fields = new List<(string, string)>();
        var notes = new List<string>();
        var blocks = new List<AgentTraceBlock>();
        var groups = new List<AgentTraceFieldGroup>();
        switch (row.Key.Kind)
        {
            case AgentTraceRowKind.Turn:
                Add(fields, "Wall time", Duration(row.WallTime));
                fields.Add(("Observed calls", Join(Count(row.ModelCount, "model request"), Count(row.ToolCount, "tool call"))));
                Add(fields, "Model attempt sum", Duration(row.AttemptTimeSum));
                Add(fields, "Tool duration sum", Duration(row.ToolTimeSum));
                Add(fields, "Code", row.Events.LastOrDefault(e => e.Kind == AgentDiagnosticEventKind.TurnFinished)?.ErrorCode);
                if (row.AttemptTimeSum is not null || row.ToolTimeSum is not null)
                    notes.Add("Duration sums include recorded timings only and can overlap.");
                AddUsage(fields, row.Usage, row.ModelCount > 0);
                break;
            case AgentTraceRowKind.Request:
                var latest = row.LatestAttempt.Model!;
                fields.Add(("Model", latest.Model));
                fields.Add(("Request kind", RequestKind(latest.RequestKind)));
                if (row.WasRetried)
                    fields.Add(("Retries", (latest.Attempt - 1).ToString(CultureInfo.InvariantCulture)));
                Add(fields, "Wall time", Duration(row.WallTime));
                Add(fields, "Attempt time sum", Duration(row.AttemptTimeSum));
                AddAttemptFailure(fields, latest);
                AddUsage(fields, row.Usage, true);
                if (row.WasRetried)
                    AddAttempts(row, groups);
                break;
            case AgentTraceRowKind.Tool:
                var end = row.ToolEnd;
                fields.Add(("Invocation", Invocation(row)));
                Add(fields, "Duration", Duration(end?.ToolDuration));
                Add(fields, "Code", end?.ErrorCode);
                var arguments = row.Events.FirstOrDefault(e => e.ToolArguments is not null)?.ToolArguments;
                if (arguments is not null)
                    blocks.Add(new("Arguments", Pretty(arguments), arguments));
                if (end?.ToolResult is { } result)
                    blocks.Add(new("Result", Pretty(result), result));
                if (row.GameEvent?.GameAction is { } action)
                {
                    var changes = new List<(string, string)>
                    {
                        ("Game action", Join(action.Accepted ? "Applied" : "Rejected", action.Summary)),
                    };
                    if (action.Changes is { } recorded)
                        foreach (var change in recorded)
                            changes.Add((change.Name, $"{change.Before} → {change.After}"));
                    groups.Add(new("Game changes", changes));
                }
                break;
            default:
                Add(fields, "Code", entry.ErrorCode);
                if (entry.HostState is { } state)
                {
                    fields.Add(("Service state", state.ToString()));
                    if (state == AgentServiceState.Ready && entry.ErrorCode is null)
                        notes.Add("The local Agent Service is ready. This does not verify provider authentication.");
                }
                break;
        }

        fields.Add(("Time", $"{Elapsed(entry.Elapsed)} from run start"));
        return new(row.Key, Row(row).Title, Status(row), row.Outcome, fields, blocks, groups, notes, Diagnostics(row, snapshot));
    }

    private static void AddAttempts(AgentTraceRow row, List<AgentTraceFieldGroup> groups)
    {
        int latestAttempt = row.LatestAttempt.Model!.Attempt;
        foreach (var attempt in row.Events.GroupBy(e => e.Model!.Attempt))
        {
            var end = attempt.LastOrDefault(e => e.Kind == AgentDiagnosticEventKind.ModelAttemptFinished);
            var outcome = row.AttemptOutcome(attempt.Key, latestAttempt, end);
            var fields = new List<(string, string)> { ("Outcome", Name(outcome)) };
            if (end?.Model is { } model)
            {
                Add(fields, "Duration", Duration(model.Duration));
                AddAttemptFailure(fields, model);
                AddUsage(fields, AgentTraceUsage.Of(model), true);
            }
            groups.Add(new($"Attempt {attempt.Key}", fields));
        }
    }

    private static void AddAttemptFailure(List<(string, string)> fields, AgentModelDiagnostic model)
    {
        Add(fields, "Failure kind", model.FailureKind);
        Add(fields, "HTTP status", model.HttpStatus?.ToString(CultureInfo.InvariantCulture));
    }

    private static string Status(AgentTraceRow row) => row.Key.Kind switch
    {
        AgentTraceRowKind.Tool => row.GameEvent?.GameAction switch
        {
            { Accepted: true } when row.Outcome == AgentTraceOutcome.Failed => "Applied · call failed",
            { Accepted: true } => "Applied",
            { Accepted: false } when row.Outcome == AgentTraceOutcome.Failed => "Rejected · call failed",
            { Accepted: false } => "Game rejected",
            _ => Invocation(row),
        },
        AgentTraceRowKind.Request when row.WasRetried => row.Outcome switch
        {
            AgentTraceOutcome.Started => "Retrying",
            _ => $"{Name(row.Outcome)} · retried",
        },
        _ => Name(row.Outcome),
    };

    private static string Invocation(AgentTraceRow row) => row.ToolEnd is { } end ? end.ToolSucceeded switch
    {
        true => "Call succeeded",
        false => "Call failed",
        _ => "Outcome not recorded",
    } : row.WaitingForToolEnd ? "Waiting for result" : "Result not recorded";

    private static string EventTitle(AgentTraceRow row)
    {
        var entry = row.First;
        return entry.Kind switch
        {
            AgentDiagnosticEventKind.HostStateChanged when entry.HostState == AgentServiceState.Faulted => "Agent Service faulted",
            AgentDiagnosticEventKind.HostStateChanged when entry.ErrorCode is not null => "Agent Service operation failed",
            AgentDiagnosticEventKind.HostStateChanged => entry.HostState switch
            {
                AgentServiceState.Ready => "Agent Service ready",
                AgentServiceState.Starting => "Agent Service starting",
                AgentServiceState.Stopping => "Agent Service stopping",
                AgentServiceState.Stopped => "Agent Service stopped",
                _ => "Agent Service state",
            },
            AgentDiagnosticEventKind.TurnRejected => "Submission rejected",
            _ => entry.Kind.ToString(),
        };
    }

    private static string Diagnostics(AgentTraceRow row, AgentDiagnosticSnapshot snapshot)
    {
        var entry = row.First;
        var lines = new List<string>
        {
            $"Run ID: {snapshot.RunId:D}",
            $"Local time: {snapshot.StartedAtUtc.Add(entry.Elapsed).ToLocalTime():yyyy-MM-dd HH:mm:ss.fff}",
        };
        if (entry.TurnId is { } turn)
            lines.Add($"Turn ID: {turn}");
        if ((row.Key.CallId ?? entry.ToolCallId) is { } call)
            lines.Add($"Call ID: {call}");

        foreach (var item in row.Events)
        {
            string attempt = item.Model is { } model ? $" · request {model.Request}, attempt {model.Attempt}" : "";
            lines.Add($"#{item.Sequence}  {Elapsed(item.Elapsed)}  {item.Kind}{attempt}");
        }
        return string.Join("\n", lines);
    }

    private static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static string Pretty(string payload)
    {
        try
        {
            return JsonNode.Parse(payload) switch
            {
                JsonValue value when value.TryGetValue(out string? text) => text,
                { } node => node.ToJsonString(Indented),
                null => payload,
            };
        }
        catch (JsonException)
        {
            return payload;
        }
    }

    private static string RequestKind(string kind) => kind switch
    {
        "turn" => "Turn",
        "compaction" => "Compaction",
        "cacheWarm" => "Cache warm",
        _ => kind,
    };

    private static void AddUsage(List<(string, string)> fields, AgentTraceUsage? usage, bool relevant)
    {
        if (usage is { HasUsage: true })
            usage.AddFields(fields);
        if (relevant && (usage is null || !usage.HasTokens))
            fields.Add(("Token usage", "Not reported"));
    }

    private static void Add(List<(string, string)> fields, string label, string? value)
    {
        if (!string.IsNullOrEmpty(value))
            fields.Add((label, value!));
    }

    private static string Join(params string?[] parts) => string.Join(" · ", parts.Where(part => !string.IsNullOrEmpty(part)));
    private static string Count(int number, string name) => $"{number} {name}{(number == 1 ? "" : "s")}";

    internal static string Elapsed(TimeSpan elapsed) =>
        "+" + elapsed.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture) + " s";
    private static string? Duration(TimeSpan? duration) => duration is not { } value ? null
        : value.TotalSeconds >= 1 ? $"{value.TotalSeconds:0.00} s" : $"{value.TotalMilliseconds:0.0} ms";
}
