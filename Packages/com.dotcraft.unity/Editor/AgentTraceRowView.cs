#nullable enable
using UnityEngine.UIElements;

namespace DotCraft.UnitySdk.Editor;

internal static class AgentTraceRowView
{
    private static readonly string[] OutcomeClasses = { "ok", "error", "warn", "active", "idle" };

    internal static VisualElement Header()
    {
        var row = new VisualElement { name = "trace-columns" };
        row.AddToClassList("trace-row");
        row.AddToClassList("trace-columns");
        AddLabel(row, "trace-row__title").text = "Event";
        AddLabel(row, "trace-row__duration").text = "Duration";
        AddLabel(row, "trace-row__time").text = "Time";
        return row;
    }

    internal static VisualElement Make()
    {
        var row = new VisualElement();
        row.AddToClassList("trace-row");
        var dot = new VisualElement { pickingMode = PickingMode.Ignore };
        dot.AddToClassList("trace-dot");
        row.Add(dot);
        row.userData = new Parts(dot,
            AddLabel(row, "trace-row__title"),
            AddLabel(row, "trace-row__duration"),
            AddLabel(row, "trace-row__time"));
        return row;
    }

    internal static void Bind(VisualElement element, AgentTraceRow row)
    {
        var parts = (Parts)element.userData;
        var text = AgentTraceText.Row(row);
        element.EnableInClassList("trace-row--turn", row.Key.Kind == AgentTraceRowKind.Turn);
        element.tooltip = $"{text.Title} · {text.Duration} · {text.Time} · {AgentTraceText.Name(row.Outcome)}";

        parts.Title.text = text.Title;
        parts.Duration.text = text.Duration;
        parts.Time.text = text.Time;
        var outcome = row.WasRetried && !AgentTraceTimeline.IsWarning(row.Outcome)
            ? AgentTraceOutcome.Interrupted : row.Outcome;
        SetOutcome(parts.Dot, "trace-dot--", outcome);
    }

    internal static void SetOutcome(VisualElement element, string prefix, AgentTraceOutcome outcome)
    {
        string current = OutcomeClass(outcome);
        foreach (string name in OutcomeClasses)
            element.EnableInClassList(prefix + name, name == current);
    }

    private static string OutcomeClass(AgentTraceOutcome outcome) => outcome switch
    {
        AgentTraceOutcome.Completed => "ok",
        AgentTraceOutcome.Failed or AgentTraceOutcome.Rejected or AgentTraceOutcome.TimedOut => "error",
        AgentTraceOutcome.Cancelled or AgentTraceOutcome.Interrupted => "warn",
        AgentTraceOutcome.Started => "active",
        _ => "idle",
    };

    private static Label AddLabel(VisualElement parent, string className)
    {
        var label = new Label { enableRichText = false };
        label.AddToClassList(className);
        parent.Add(label);
        return label;
    }

    private sealed record Parts(VisualElement Dot, Label Title, Label Duration, Label Time);
}
