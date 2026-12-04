#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.UIElements;

namespace DotCraft.UnitySdk.Editor;

internal sealed class AgentTraceOverview : VisualElement
{
    private readonly Label[] _ticks = new Label[4];
    private readonly Dictionary<AgentTraceFilter, VisualElement> _tracks = new();
    private readonly List<(AgentTraceMark Mark, Button Button)> _buttons = new();
    private readonly Action<AgentTraceRowKey> _select;
    private double _startSeconds;
    private double _durationSeconds = 1;

    internal AgentTraceOverview(Action<AgentTraceRowKey> select)
    {
        name = "trace-timeline";
        AddToClassList("trace-overview");
        _select = select;

        var axis = new VisualElement();
        axis.AddToClassList("trace-overview__axis");
        for (int i = 0; i < _ticks.Length; i++)
        {
            var tick = new Label();
            _ticks[i] = tick;
            axis.Add(tick);
        }
        Add(axis);

        AddLane(AgentTraceFilter.Input, "Input", "input");
        AddLane(AgentTraceFilter.Model, "Model", "model");
        AddLane(AgentTraceFilter.Tools, "Tools", "tools");
    }

    internal void Show(IReadOnlyList<AgentTraceRow> rows, AgentTraceRowKey? selection)
    {
        foreach (var track in _tracks.Values)
            track.Clear();
        _buttons.Clear();

        foreach (var row in rows)
        {
            var title = AgentTraceText.Row(row).Title;
            foreach (var mark in AgentTraceTimeline.Marks(row))
                AddMark(mark, title);
        }

        style.display = _buttons.Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
        if (_buttons.Count == 0)
            return;

        _startSeconds = double.PositiveInfinity;
        double endSeconds = 0;
        foreach (var (mark, _) in _buttons)
        {
            _startSeconds = Math.Min(_startSeconds, mark.Start.TotalSeconds);
            endSeconds = Math.Max(endSeconds, (mark.End ?? mark.Start).TotalSeconds);
        }

        _durationSeconds = Math.Max(0.1, endSeconds - _startSeconds);
        for (int i = 0; i < _ticks.Length; i++)
        {
            double seconds = _startSeconds + _durationSeconds * i / (_ticks.Length - 1);
            _ticks[i].text = "+" + seconds.ToString("0.###", CultureInfo.InvariantCulture) + " s";
        }

        foreach (var lane in _tracks.Keys)
            Position(lane);
        Select(selection);
    }

    internal void Select(AgentTraceRowKey? selection)
    {
        foreach (var (mark, button) in _buttons)
            button.EnableInClassList("trace-mark--selected", mark.RowKey == selection);
    }

    private void AddLane(AgentTraceFilter kind, string title, string nameSuffix)
    {
        var lane = new VisualElement();
        lane.AddToClassList("trace-overview__lane");

        var label = new Label(title);
        label.AddToClassList("trace-overview__label");
        lane.Add(label);

        var track = new VisualElement { name = "trace-lane-" + nameSuffix };
        track.AddToClassList("trace-overview__track");
        track.RegisterCallback<GeometryChangedEvent>(_ => Position(kind));
        lane.Add(track);
        _tracks.Add(kind, track);
        Add(lane);
    }

    private void AddMark(AgentTraceMark mark, string title)
    {
        string time = AgentTraceText.Elapsed(mark.Start);
        if (mark.End is { } end)
            time += " – " + AgentTraceText.Elapsed(end);

        var button = new Button(() => _select(mark.RowKey))
        {
            name = "trace-mark",
            tooltip = $"{title} · {time} · {AgentTraceText.Name(mark.Outcome)}",
        };
        button.AddToClassList("trace-mark");
        var fill = new VisualElement { pickingMode = PickingMode.Ignore };
        fill.AddToClassList("trace-mark__fill");
        fill.AddToClassList("trace-mark__fill--" + mark.Lane.ToString().ToLowerInvariant());
        if (AgentTraceTimeline.IsWarning(mark.Outcome))
        {
            bool severe = mark.Outcome is AgentTraceOutcome.Failed or AgentTraceOutcome.Rejected or AgentTraceOutcome.TimedOut;
            fill.AddToClassList(severe ? "trace-mark__fill--error" : "trace-mark__fill--warning");
        }
        button.Add(fill);
        _tracks[mark.Lane].Add(button);
        _buttons.Add((mark, button));
    }

    private void Position(AgentTraceFilter lane)
    {
        const float minMarkWidth = 6;
        float width = _tracks[lane].contentRect.width;
        if (!float.IsFinite(width) || width <= 0)
            return;

        foreach (var (mark, button) in _buttons)
        {
            if (mark.Lane != lane)
                continue;
            float start = Offset(mark.Start, width);
            float end = mark.End is { } value ? Offset(value, width) : start;
            float length = Mathf.Min(width, Mathf.Max(minMarkWidth, end - start));
            button.style.left = Mathf.Clamp(start, 0, width - length);
            button.style.width = length;
        }
    }

    private float Offset(TimeSpan time, float width) =>
        (float)Math.Clamp((time.TotalSeconds - _startSeconds) / _durationSeconds, 0, 1) * width;
}
