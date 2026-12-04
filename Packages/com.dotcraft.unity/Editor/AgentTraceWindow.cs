#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace DotCraft.UnitySdk.Editor;

internal sealed class AgentTraceWindow : EditorWindow, IHasCustomMenu
{
    private const long PollIntervalMs = 250;
    private const double HistoryIntervalSeconds = 1;
    private const string StylePath = "Packages/com.dotcraft.unity/Editor/AgentTraceWindow.uss";

    private const float SideBySideWidth = 665;

    private readonly List<RunChoice> _runs = new();
    private readonly List<Guid?> _sessions = new();
    private readonly List<AgentTraceRow> _rows = new();
    private readonly Dictionary<AgentTraceFilter, Button> _filters = new();
    private List<AgentTraceRow> _projected = new();
    private IVisualElementScheduledItem? _poll;
    private VisualElement _captureBanner = null!;
    private AgentTraceMenu _runField = null!;
    private AgentTraceMenu _sessionField = null!;
    private Button _promptButton = null!;
    private Toggle _follow = null!;
    private Label _status = null!;
    private HelpBox _storageStatus = null!;
    private ListView _list = null!;
    private AgentTraceScroll _scroll = null!;
    private Label _empty = null!;
    private AgentTraceDetailView _detail = null!;
    private AgentTraceOverview _overview = null!;
    private VisualElement _body = null!;
    private VisualElement _ledger = null!;
    private TwoPaneSplitView? _split;

    private AgentDiagnosticCapture? _active;
    private bool _playing;
    private double _nextHistoryCheck;
    private long _eventCursor = -1;
    private AgentDiagnosticSnapshot? _snapshot;
    private Guid? _runId;
    private Guid? _sessionId;
    private bool _preferActiveRun = true;
    private bool _interrupted;
    private AgentTraceFilter _filter;
    private string _search = "";
    private bool _showPrompt;
    private AgentTraceRowKey? _selection;
    private bool _refreshingRows;
    private AgentTraceUsage? _runUsage;
    private string? _deleteError;

    [MenuItem("Window/DotCraft/Agent Trace")]
    internal static void Open() => GetWindow<AgentTraceWindow>("Agent Trace");

    public void AddItemsToMenu(GenericMenu menu)
    {
        menu.AddItem(new GUIContent("Capture in Play Mode"), AgentTraceHistory.CaptureEnabled,
            () => AgentTraceHistory.CaptureEnabled = !AgentTraceHistory.CaptureEnabled);
        menu.AddItem(new GUIContent("Project Settings…"), false,
            () => SettingsService.OpenProjectSettings(DotCraftSettingsProvider.Path));
        var delete = new GUIContent("Delete saved trace…");
        if (_runId.HasValue && !IsLiveSelected)
            menu.AddItem(delete, false, DeleteSaved);
        else
            menu.AddDisabledItem(delete);
        var copy = new GUIContent("Copy selected diagnostics");
        if (_detail is { Diagnostics.Length: > 0 } detail)
            menu.AddItem(copy, false, () => EditorGUIUtility.systemCopyBuffer = detail.Diagnostics);
        else
            menu.AddDisabledItem(copy);
    }

    public void CreateGUI()
    {
        minSize = new Vector2(420, 360);
        _poll?.Pause();
        _scroll?.Cancel();
        var root = rootVisualElement;
        root.UnregisterCallback<GeometryChangedEvent>(ResizeSplit);
        root.Clear();
        if (AssetDatabase.LoadAssetAtPath<StyleSheet>(StylePath) is { } sheet && !root.styleSheets.Contains(sheet))
            root.styleSheets.Add(sheet);
        root.AddToClassList("trace-window");
        root.EnableInClassList("trace-window--light", !EditorGUIUtility.isProSkin);

        BuildHeader(root);
        BuildFilters(root);
        BuildCaptureStatus(root);
        BuildBody(root);
        _nextHistoryCheck = 0;
        _eventCursor = -1;
        Poll(true);
        _poll = root.schedule.Execute(Poll).Every(PollIntervalMs);
    }

    private void BuildHeader(VisualElement root)
    {
        var toolbar = new VisualElement();
        toolbar.AddToClassList("trace-toolbar");
        var context = new VisualElement();
        context.AddToClassList("trace-context");
        var title = new Label("Agent Trace");
        title.AddToClassList("trace-title");
        context.Add(title);
        _runField = new AgentTraceMenu(context, "trace-run", "Recorded Play Mode run");
        _runField.Element.AddToClassList("trace-menu--run");
        _runField.Changed += ChooseRun;

        _sessionField = new AgentTraceMenu(context, "trace-session", "Session");
        _sessionField.Element.style.display = DisplayStyle.None;
        _sessionField.Changed += () =>
        {
            int index = _sessionField.Index;
            _sessionId = index >= 0 && index < _sessions.Count ? _sessions[index] : null;
            _selection = null;
            _showPrompt = false;
            ReadProjection();
        };

        var actions = new VisualElement();
        actions.AddToClassList("trace-actions");
        _promptButton = new Button(() => SetPrompt(!_showPrompt))
            { name = "trace-system-prompt", text = "System prompt", tooltip = "Inspect observed system instructions for the selected event." };
        _promptButton.AddToClassList("trace-action");
        _follow = new Toggle { name = "trace-follow", text = "Follow" };
        _follow.AddToClassList("trace-follow");
        _follow.RegisterValueChangedCallback(change => _scroll.Follow(change.newValue && IsLiveSelected));
        actions.Add(_promptButton);
        actions.Add(_follow);
        toolbar.Add(context);
        toolbar.Add(actions);
        root.Add(toolbar);
    }

    private void BuildFilters(VisualElement root)
    {
        var toolbar = new VisualElement { name = "trace-filters" };
        toolbar.AddToClassList("trace-filter");
        var kinds = new VisualElement();
        kinds.AddToClassList("trace-filter__kinds");
        _filters.Clear();
        foreach (AgentTraceFilter kind in Enum.GetValues(typeof(AgentTraceFilter)))
        {
            var button = new Button(() =>
            {
                _filter = kind;
                _showPrompt = false;
                RefreshRows();
            })
            {
                name = "trace-filter-" + kind.ToString().ToLowerInvariant(),
                text = kind.ToString(),
            };
            button.AddToClassList("trace-filter__item");
            _filters.Add(kind, button);
            kinds.Add(button);
        }
        toolbar.Add(kinds);

        var search = new ToolbarSearchField { name = "trace-search", tooltip = "Search events" };
        search.AddToClassList("trace-search");
        search.Q<TextField>().textEdition.placeholder = "Search events";
        search.SetValueWithoutNotify(_search);
        search.RegisterValueChangedCallback(change =>
        {
            _search = change.newValue.Trim();
            RefreshRows();
        });
        toolbar.Add(search);
        root.Add(toolbar);
    }

    private void BuildCaptureStatus(VisualElement root)
    {
        _captureBanner = new VisualElement();
        _captureBanner.AddToClassList("trace-banner");
        var bannerText = new Label("Capture is off. Play Mode runs are not recorded.");
        bannerText.AddToClassList("trace-banner__text");
        var enable = new Button(() =>
        {
            AgentTraceHistory.CaptureEnabled = true;
            UpdateStatus();
        }) { text = "Enable" };
        enable.AddToClassList("trace-banner__button");
        _captureBanner.Add(bannerText);
        _captureBanner.Add(enable);
        root.Add(_captureBanner);

        _storageStatus = new HelpBox("", HelpBoxMessageType.Warning);
        _storageStatus.AddToClassList("trace-storage");
        root.Add(_storageStatus);
    }

    private void BuildBody(VisualElement root)
    {
        _body = new VisualElement();
        _body.AddToClassList("trace-body");
        _ledger = new VisualElement();
        _ledger.AddToClassList("trace-ledger");
        _overview = new AgentTraceOverview(RevealRow);
        _ledger.Add(_overview);

        var columns = AgentTraceRowView.Header();
        _ledger.Add(columns);
        _list = new ListView
        {
            name = "trace-events",
            selectionType = SelectionType.Single,
            virtualizationMethod = CollectionVirtualizationMethod.FixedHeight,
            fixedItemHeight = 24,
            makeItem = AgentTraceRowView.Make,
            bindItem = (element, index) => AgentTraceRowView.Bind(element, _rows[index]),
            itemsSource = _rows,
        };
        _scroll = new AgentTraceScroll(_list, UpdateFollow);
        _list.selectionChanged += _ =>
        {
            if (!_refreshingRows)
                SelectRow(_list.selectedItem as AgentTraceRow);
        };
        if (_list.Q<ScrollView>() is { } listScroll)
        {
            listScroll.contentViewport.RegisterCallback<GeometryChangedEvent>(change =>
            {
                columns.style.paddingRight = 10 + Mathf.Max(0, _list.layout.width - change.newRect.xMax);
            });
        }
        var events = new VisualElement();
        events.AddToClassList("trace-event-pane");
        events.Add(_list);
        _empty = new Label { pickingMode = PickingMode.Ignore };
        _empty.AddToClassList("trace-empty");
        events.Add(_empty);
        _ledger.Add(events);

        _status = new Label { name = "trace-status", enableRichText = false };
        _status.AddToClassList("trace-status");
        _ledger.Add(_status);

        _detail = new AgentTraceDetailView(() =>
        {
            SetPrompt(false);
            _promptButton.Focus();
        });
        _split = null;
        root.Add(_body);
        LayoutSplit(position.width);
        root.RegisterCallback<GeometryChangedEvent>(ResizeSplit);
    }

    private void ResizeSplit(GeometryChangedEvent evt) => LayoutSplit(evt.newRect.width);

    private void LayoutSplit(float width)
    {
        bool wide = width > SideBySideWidth;
        var orientation = wide ? TwoPaneSplitViewOrientation.Horizontal : TwoPaneSplitViewOrientation.Vertical;
        if (_split?.orientation == orientation)
            return;

        _split?.RemoveFromHierarchy();
        _detail.style.left = StyleKeyword.Null;
        _detail.style.top = StyleKeyword.Null;
        _split = new TwoPaneSplitView(1, wide ? Mathf.Round(width * 0.35f) : 180, orientation)
        {
            viewDataKey = wide ? "dotcraft-agent-trace-split-wide" : "dotcraft-agent-trace-split",
        };
        _split.AddToClassList("trace-split");
        _split.AddToClassList(wide ? "trace-split--wide" : "trace-split--narrow");
        _split.Add(_ledger);
        _split.Add(_detail);
        _body.Add(_split);
    }

    private void OnDisable()
    {
        _poll?.Pause();
        _poll = null;
        _scroll?.Cancel();
    }

    private bool IsLiveSelected => _runId is { } id && id == _active?.RunId;

    private void Poll() => Poll(false);

    private void Poll(bool rebuild)
    {
        bool playing = EditorApplication.isPlaying;
        var active = playing ? AgentDiagnostics.Current : null;
        bool lifecycleChanged = _playing != playing || !ReferenceEquals(_active, active);
        _playing = playing;
        _active = active;
        if (lifecycleChanged && !IsLiveSelected)
            _scroll.Cancel();

        double now = EditorApplication.timeSinceStartup;
        if (rebuild || lifecycleChanged || now >= _nextHistoryCheck)
        {
            _nextHistoryCheck = now + HistoryIntervalSeconds;
            bool selectionChanged = RefreshRuns();
            if (rebuild || lifecycleChanged || selectionChanged)
                ReadRun();
        }

        if (_runId is { } id && active?.RunId == id && active.EventSequence != _eventCursor)
            ReadRun();

        UpdateStatus();
    }

    private bool RefreshRuns()
    {
        _runs.Clear();
        if (_active is { } active)
            _runs.Add(new(active.RunId, RunLabel("Live run", active.StartedAtUtc), true));

        foreach (var saved in AgentTraceHistory.SavedRuns)
        {
            if (saved.RunId != _active?.RunId)
                _runs.Add(new(saved.RunId, RunLabel("Saved run", saved.StartedAtUtc), false));
        }

        int index = _preferActiveRun && _active is not null ? 0 : _runs.FindIndex(run => run.Id == _runId);
        if (index < 0 && _runs.Count != 0)
            index = 0;

        if (index >= 0)
            _runField.SetChoices(_runs.Select(run => run.Label).ToList(), index);
        else
            _runField.SetChoices(new[] { "No recorded runs" }, 0);
        _runField.SetEnabled(_runs.Count != 0);
        return SetRun(index >= 0 ? _runs[index].Id : null);
    }

    private void ChooseRun()
    {
        int index = _runField.Index;
        if (index < 0 || index >= _runs.Count)
            return;

        var run = _runs[index];
        _preferActiveRun = run.IsActive;
        if (SetRun(run.Id))
            ReadRun();
    }

    private bool SetRun(Guid? id)
    {
        if (_runId == id)
            return false;

        _runId = id;
        _scroll.Cancel();
        _sessionId = null;
        _selection = null;
        _showPrompt = false;
        _eventCursor = -1;
        return true;
    }

    private void ReadRun()
    {
        _interrupted = false;
        if (_runId is not { } runId)
        {
            _snapshot = null;
        }
        else if (_active is { } active && active.RunId == runId)
        {
            var snapshot = active.ReadSnapshot();
            _eventCursor = snapshot.Events.Count > 0 ? snapshot.Events[^1].Sequence : 0;
            _snapshot = snapshot;
        }
        else
        {
            _snapshot = AgentTraceHistory.ReadSaved(runId);
            _interrupted = AgentTraceHistory.WasInterrupted(runId);
        }

        RefreshSessions();
        ReadProjection();
    }

    private void RefreshSessions()
    {
        _sessions.Clear();
        _sessions.Add(null);
        var choices = new List<string> { "All sessions" };
        if (_snapshot is { } snapshot)
        {
            var seen = new HashSet<Guid>();
            foreach (var entry in snapshot.Events)
            {
                if (entry.SessionId is { } id && seen.Add(id))
                {
                    _sessions.Add(id);
                    choices.Add($"Session {seen.Count:00}");
                }
            }
        }

        bool multiple = _sessions.Count > 2;
        int index = multiple ? Math.Max(0, _sessions.IndexOf(_sessionId)) : 0;
        _sessionId = _sessions[index];
        _sessionField.SetChoices(choices, index);
        _sessionField.Element.style.display = multiple ? DisplayStyle.Flex : DisplayStyle.None;
    }

    private void ReadProjection()
    {
        var events = _snapshot?.Events ?? Array.Empty<AgentDiagnosticEvent>();
        _projected = AgentTraceTimeline.Project(events, _sessionId, IsLiveSelected, out var usage);
        _runUsage = usage;
        RefreshRows();
    }

    private void RefreshRows()
    {
        var rows = _projected.Where(row => AgentTraceTimeline.Matches(row, _filter) &&
            AgentTraceText.MatchesSearch(row, _search)).ToList();
        int index = _selection is { } key ? rows.FindIndex(row => row.Key == key) : -1;
        if (index < 0 && rows.Count != 0)
            index = 0;

        _refreshingRows = true;
        try
        {
            _rows.Clear();
            _rows.AddRange(rows);
            _list.RefreshItems();
            _list.SetSelectionWithoutNotify(index >= 0 ? new[] { index } : Array.Empty<int>());
        }
        finally
        {
            _refreshingRows = false;
        }

        var row = index >= 0 ? _rows[index] : null;
        _selection ??= row?.Key;
        _overview.Show(_rows, row?.Key);
        foreach (var (kind, button) in _filters)
            button.EnableInClassList("trace-control--selected", kind == _filter);
        ShowDetail(row);
        _scroll.RowsRefreshed();
        UpdateStatus();
    }

    private void RevealRow(AgentTraceRowKey key)
    {
        int index = _rows.FindIndex(row => row.Key == key);
        if (index < 0)
            return;
        _scroll.Cancel();
        _list.SetSelectionWithoutNotify(new[] { index });
        _list.ScrollToItem(index);
        SelectRow(_rows[index]);
    }

    private void SelectRow(AgentTraceRow? row)
    {
        _selection = row?.Key;
        _showPrompt = false;
        _overview.Select(_selection);
        ShowDetail(row);
    }

    private void SetPrompt(bool show)
    {
        _showPrompt = show;
        ShowDetail(_list.selectedItem as AgentTraceRow);
    }

    private void ShowDetail(AgentTraceRow? row)
    {
        _promptButton.EnableInClassList("trace-control--selected", _showPrompt);
        if (row is not null && _snapshot is { } snapshot)
        {
            var promptStart = _showPrompt ? AgentTraceTimeline.PromptStart(row, snapshot.Events) : null;
            _detail.Show(AgentTraceText.Detail(row, snapshot), _showPrompt, promptStart);
        }
        else
        {
            _detail.Show(null, _showPrompt, null);
        }
    }

    private void UpdateStatus()
    {
        bool activeSelected = IsLiveSelected;
        bool warning = false;
        string text;
        if (_snapshot is not { } snapshot)
        {
            text = _runId is not null ? "The selected saved trace could not be read." :
                !_playing && !AgentTraceHistory.CaptureEnabled ? "Capture is off." :
                "No recorded runs.";
        }
        else
        {
            text = activeSelected ? "Live run" : "Saved run";
            if (snapshot.DroppedCount > 0)
            {
                warning = true;
                text += $" · Incomplete: {snapshot.DroppedCount:N0} earlier events dropped";
            }
            if (_interrupted)
            {
                warning = true;
                text += " · Capture interrupted";
            }
            if (_rows.Count > 0)
                text += $" · {_rows.Count:N0} {(_rows.Count == 1 ? "event" : "events")}";
            if (_runUsage?.Summary() is { Length: > 0 } usage)
                text += " · " + usage;
        }

        if (_playing && _active is null)
            text = "Capture is disabled for this Play Mode run. " + text;
        if (_status.text != text)
            _status.text = text;
        _status.EnableInClassList("trace-status--warning", warning);
        _status.tooltip = text;
        bool hasRows = _rows.Count != 0;
        _list.style.display = hasRows ? DisplayStyle.Flex : DisplayStyle.None;
        _empty.text = _snapshot switch
        {
            null => text,
            { Events.Count: 0 } => "No recorded events yet.",
            _ => "No matching events",
        };
        _empty.style.display = hasRows ? DisplayStyle.None : DisplayStyle.Flex;

        string? storageError = AgentTraceHistory.StorageError ?? _deleteError;
        string storageText = storageError ?? "";
        if (_storageStatus.text != storageText)
            _storageStatus.text = storageText;
        _storageStatus.style.display = string.IsNullOrWhiteSpace(storageError) ? DisplayStyle.None : DisplayStyle.Flex;
        _captureBanner.style.display = AgentTraceHistory.CaptureEnabled ? DisplayStyle.None : DisplayStyle.Flex;
        _promptButton.SetEnabled(_snapshot is not null);
        UpdateFollow();
    }

    private void UpdateFollow()
    {
        _follow.SetEnabled(IsLiveSelected);
        _follow.SetValueWithoutNotify(_scroll.IsFollowing);
        _follow.tooltip = !IsLiveSelected ? "Follow is available only on a live run."
            : _scroll.IsFollowing ? "Following new events. Scroll to pause."
            : "Follow new events in this live run.";
    }

    private void DeleteSaved()
    {
        if (_runId is not { } runId || !_runs.Exists(run => run.Id == runId && !run.IsActive) ||
            (EditorApplication.isPlaying && AgentDiagnostics.Current?.RunId == runId))
            return;

        if (!EditorUtility.DisplayDialog("Delete saved trace?",
            "This removes only the selected saved diagnostic trace, not conversation history or game data.",
            "Delete trace", "Cancel"))
            return;

        if (EditorApplication.isPlaying && AgentDiagnostics.Current?.RunId == runId)
            return;

        _deleteError = AgentTraceHistory.ClearSaved(runId) ? null : "Could not delete the selected saved trace.";
        _nextHistoryCheck = 0;
        Poll();
    }

    private static string RunLabel(string kind, DateTimeOffset startedAtUtc) =>
        $"{kind} · {startedAtUtc.ToLocalTime():MM-dd HH:mm:ss}";

    private sealed record RunChoice(Guid Id, string Label, bool IsActive);
}
