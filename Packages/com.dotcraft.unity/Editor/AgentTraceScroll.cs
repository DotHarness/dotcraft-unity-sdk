#nullable enable
using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace DotCraft.UnitySdk.Editor;

internal sealed class AgentTraceScroll
{
    private readonly ListView _list;
    private readonly Action _followingChanged;
    private IVisualElementScheduledItem? _pending;

    internal AgentTraceScroll(ListView list, Action followingChanged)
    {
        _list = list;
        _followingChanged = followingChanged;
        list.RegisterCallback<WheelEvent>(evt =>
        {
            if (evt.delta.y < 0f)
                Cancel();
        }, TrickleDown.TrickleDown);
        list.RegisterCallback<KeyDownEvent>(evt =>
        {
            if (evt.keyCode is KeyCode.UpArrow or KeyCode.PageUp or KeyCode.Home)
                Cancel();
        }, TrickleDown.TrickleDown);
        if (list.Q<ScrollView>() is { } scrollView)
        {
            scrollView.verticalScroller.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button == 0)
                    Cancel();
            }, TrickleDown.TrickleDown);
        }
    }

    internal bool IsFollowing { get; private set; }

    internal void Follow(bool enabled)
    {
        if (!enabled)
        {
            Cancel();
            return;
        }

        SetFollowing(true);
        QueueScroll();
    }

    internal void RowsRefreshed()
    {
        if (IsFollowing)
            QueueScroll();
    }

    internal void Cancel()
    {
        _pending?.Pause();
        SetFollowing(false);
    }

    private void SetFollowing(bool value)
    {
        if (IsFollowing == value)
            return;
        IsFollowing = value;
        _followingChanged();
    }

    private void QueueScroll()
    {
        if (_list.itemsSource is not { Count: > 0 })
            return;

        // Let the virtualized list pick up its refreshed rows before scrolling.
        _pending ??= _list.schedule.Execute(ScrollToEnd);
        _pending.ExecuteLater(0);
    }

    private void ScrollToEnd()
    {
        if (_list.itemsSource is { Count: > 0 } items)
            _list.ScrollToItem(items.Count - 1);
    }
}
