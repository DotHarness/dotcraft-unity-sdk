#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace DotCraft.UnitySdk.Samples.TowerDefense;

internal sealed class TowerDefenseAiFeedback : IDisposable
{
    private const int MaxCues = 8;
    private const float ResultSeconds = 1.65f;
    private const float FocusSeconds = 0.58f;
    private const float ResultWidth = 164f;
    private const float PointerWidth = 120f;
    private const float ChipHeight = 25f;
    private static readonly Vector3 Neutral = new(0f, 0.9f, 0f);

    private readonly Transform _owner;
    private readonly VisualElement _layer;
    private readonly VisualElement _arrow;
    private readonly VisualElement _pointer;
    private readonly VisualElement _planningSpinner;
    private readonly Label _pointerLabel;
    private readonly List<TowerDefenseAiAction> _pending = new();
    private readonly List<ActionCue> _cues = new(MaxCues);
    private readonly List<TowerDefenseBuildScaffold> _scaffolds = new(MaxCues);
    private readonly List<Rect> _occupied = new(MaxCues + 2);
    private readonly MaterialPropertyBlock _tint = new();
    private Material? _material;
    private Vector3 _pointerWorld = Neutral;
    private Vector3 _destination = Neutral;
    private float _focusUntil;
    private bool _pointing;

    public TowerDefenseAiFeedback(Transform owner, VisualElement root)
    {
        _owner = owner;
        _layer = root.Q("ai-board-overlay");
        _arrow = new VisualElement { pickingMode = PickingMode.Ignore };
        _arrow.AddToClassList("ai-board-arrow");
        _arrow.generateVisualContent += DrawArrow;
        _layer.Add(_arrow);
        _pointer = CreateChip("AI Commander", spinning: true, PointerWidth, out _planningSpinner);
        _pointerLabel = _pointer.Q<Label>();
        _layer.Add(_pointer);
        Clear();
    }

    public void Record(TowerDefenseAiAction action) => _pending.Add(action);

    public void Tick(bool planning, float now)
    {
        foreach (var action in _pending)
            ShowAction(action, now);
        _pending.Clear();

        AnimateScaffolds(now);
        for (int i = _cues.Count - 1; i >= 0; i--)
        {
            if (now - _cues[i].Started >= ResultSeconds)
                RemoveCue(i);
        }

        bool focused = now < _focusUntil;
        if (!focused)
            _destination = Neutral;
        var next = Vector3.Lerp(_pointerWorld, _destination, 1f - Mathf.Exp(-18f * Time.unscaledDeltaTime));
        _pointerWorld = (planning || focused) ? next : Neutral;

        Rect board = _layer.contentRect;
        var camera = (planning || focused || _cues.Count > 0) ? Camera.main : null;
        if (camera == null || _layer.panel is null || !(board.width >= ResultWidth && board.height >= ChipHeight))
        {
            Hide(_arrow, true);
            Hide(_pointer, true);
            foreach (var cue in _cues)
                Hide(cue.Root, true);
            return;
        }

        _occupied.Clear();
        DrawPointer(camera, board, planning, focused, now);
        for (int i = _cues.Count - 1; i >= 0; i--)
            DrawCue(_cues[i], camera, board, now);
    }

    private void ShowAction(TowerDefenseAiAction action, float now)
    {
        var ground = action.Pad is { } pad
            ? TowerDefenseGame.CellToWorld(new Vector2Int(pad.X, pad.Z))
            : (Vector3?)null;
        if (action.Accepted is null)
        {
            _pointing = ground.HasValue;
            _destination = ground is { } center ? center + Vector3.up * 0.29f : Neutral;
            if (!_pointing)
                _pointerWorld = Neutral;
            _focusUntil = now + FocusSeconds;
            return;
        }

        bool accepted = action.Accepted.Value;
        string operation = action.Operation switch
        {
            TowerDefenseAiOperation.Build => accepted ? "Built" : "Build rejected",
            TowerDefenseAiOperation.Upgrade => accepted ? "Upgraded" : "Upgrade denied",
            TowerDefenseAiOperation.Sell => accepted ? "Sold" : "Sale rejected",
            TowerDefenseAiOperation.Targeting => accepted ? "Retargeted" : "Targeting failed",
            _ => accepted ? "Strike fired" : "Strike rejected",
        };
        var caption = action.Pad is null ? $"AI · {operation}" : $"{action.Pad.PadId} · {operation}";
        if (_cues.Count == MaxCues)
            RemoveCue(0);
        _cues.Add(new ActionCue(_layer, ground, caption, accepted, now));

        if (accepted && action.Operation == TowerDefenseAiOperation.Build && action.Pad is { } buildPad && ground is { } position)
            ShowScaffold(buildPad.PadId, position, now);
    }

    private void DrawPointer(Camera camera, Rect board, bool planning, bool focused, float now)
    {
        if ((!planning && !focused) || !TryProject(camera, board, _pointerWorld, out var tip))
        {
            Hide(_arrow, true);
            Hide(_pointer, true);
            return;
        }

        bool arrowVisible = !focused || _pointing;
        Hide(_arrow, !arrowVisible);
        Hide(_pointer, false);
        if (arrowVisible)
        {
            Move(_arrow, tip - Vector2.one);
            _occupied.Add(new Rect(tip, new Vector2(23f, 29f)));
        }

        float side = tip.x + 19f + PointerWidth <= board.xMax ? tip.x + 19f : tip.x - PointerWidth - 8f;
        float x = arrowVisible ? side : tip.x - PointerWidth / 2f;
        var rect = Place(board, x, tip.y + 19f, PointerWidth);
        Move(_pointer, rect.position);
        _occupied.Add(rect);
        bool isPlanning = planning && !focused;
        _pointerLabel.text = isPlanning ? "AI planning" : "AI Commander";
        Hide(_planningSpinner, !isPlanning);
        if (isPlanning)
            Spin(_planningSpinner, now);
    }

    private void DrawCue(ActionCue cue, Camera camera, Rect board, float now)
    {
        var world = cue.Ground is { } ground ? ground + Vector3.up * 0.32f : Neutral;
        if (!TryProject(camera, board, world, out var anchor) || !TryPlaceCaption(board, anchor, out var rect))
        {
            Hide(cue.Root, true);
            return;
        }

        Hide(cue.Root, false);
        cue.Root.style.opacity = Mathf.Clamp01((ResultSeconds - (now - cue.Started)) / 0.25f);
        Move(cue.Chip, rect.position);
        _occupied.Add(rect);
        if (cue.Accepted)
            Spin(cue.Spinner, now);

        if (cue.Ground is not null)
        {
            var end = new Vector2(Mathf.Clamp(anchor.x, rect.xMin + 5f, rect.xMax - 5f),
                Mathf.Clamp(anchor.y, rect.yMin, rect.yMax));
            var delta = end - anchor;
            Move(cue.Dot, anchor - new Vector2(2.5f, 2.5f));
            Move(cue.Tether, anchor);
            cue.Tether.style.width = delta.magnitude;
            cue.Tether.style.rotate = new Rotate(Angle.Degrees(Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg));
        }
    }

    private bool TryPlaceCaption(Rect board, Vector2 anchor, out Rect rect)
    {
        for (int row = 0; row < MaxCues; row++)
        {
            float distance = 13f + row * (ChipHeight + 4f);
            if (TryAt(anchor.y - distance - ChipHeight, out rect) || TryAt(anchor.y + distance, out rect))
                return true;
        }
        rect = default;
        return false;

        bool TryAt(float y, out Rect candidate)
        {
            candidate = Place(board, anchor.x - ResultWidth / 2f, y, ResultWidth);
            if (y < board.yMin || y + ChipHeight > board.yMax)
                return false;
            foreach (var used in _occupied)
            {
                var margin = new Rect(used.x - 3f, used.y - 2f, used.width + 6f, used.height + 4f);
                if (candidate.Overlaps(margin))
                    return false;
            }
            return true;
        }
    }

    private bool TryProject(Camera camera, Rect board, Vector3 world, out Vector2 local)
    {
        var screen = camera.WorldToScreenPoint(world);
        local = _layer.WorldToLocal(RuntimePanelUtils.ScreenToPanel(_layer.panel,
            new Vector2(screen.x, Screen.height - screen.y)));
        return screen.z > 0f && board.Contains(local);
    }

    private void ShowScaffold(string padId, Vector3 center, float now)
    {
        foreach (var scaffold in _scaffolds)
        {
            if (scaffold.PadId != padId)
                continue;
            scaffold.Started = now;
            return;
        }

        _material ??= TowerDefenseBuildScaffold.CreateMaterial();
        if (_material == null)
            return;
        if (_scaffolds.Count == MaxCues)
        {
            _scaffolds[0].Remove();
            _scaffolds.RemoveAt(0);
        }
        _scaffolds.Add(new TowerDefenseBuildScaffold(_owner, _material, padId, center, now));
    }

    private void AnimateScaffolds(float now)
    {
        for (int i = _scaffolds.Count - 1; i >= 0; i--)
        {
            var scaffold = _scaffolds[i];
            float elapsed = now - scaffold.Started;
            if (elapsed < TowerDefenseBuildScaffold.Duration)
                scaffold.Animate(elapsed, _tint);
            else
            {
                scaffold.Remove();
                _scaffolds.RemoveAt(i);
            }
        }
    }

    public void Clear()
    {
        _pending.Clear();
        for (int i = _cues.Count - 1; i >= 0; i--)
            RemoveCue(i);
        foreach (var scaffold in _scaffolds)
            scaffold.Remove();
        _scaffolds.Clear();
        _focusUntil = 0f;
        _pointing = false;
        _pointerWorld = _destination = Neutral;
        Hide(_arrow, true);
        Hide(_pointer, true);
    }

    public void Dispose()
    {
        Clear();
        _arrow.RemoveFromHierarchy();
        _pointer.RemoveFromHierarchy();
        if (_material != null)
            UnityEngine.Object.Destroy(_material);
    }

    private void RemoveCue(int index)
    {
        _cues[index].Root.RemoveFromHierarchy();
        _cues.RemoveAt(index);
    }

    private static Rect Place(Rect frame, float x, float y, float width) => new(
        Mathf.Clamp(x, frame.xMin, frame.xMax - width),
        Mathf.Clamp(y, frame.yMin, frame.yMax - ChipHeight), width, ChipHeight);

    private static void Hide(VisualElement node, bool hidden) => node.EnableInClassList("hidden", hidden);

    private static void Move(VisualElement node, Vector2 local)
    {
        node.style.left = local.x;
        node.style.top = local.y;
    }

    private static void Spin(VisualElement spinner, float now) =>
        spinner.style.rotate = new Rotate(Angle.Degrees(Mathf.Repeat(now * 330f, 360f)));

    private static VisualElement Part(string className)
    {
        var element = new VisualElement { pickingMode = PickingMode.Ignore };
        element.AddToClassList(className);
        return element;
    }

    private static VisualElement CreateChip(string text, bool spinning, float width, out VisualElement spinner)
    {
        var chip = Part("ai-board-chip");
        chip.style.width = width;
        chip.style.height = ChipHeight;
        spinner = Part("ai-board-spinner");
        Hide(spinner, !spinning);
        chip.Add(spinner);
        var label = new Label(text) { pickingMode = PickingMode.Ignore };
        label.AddToClassList("ai-board-label");
        chip.Add(label);
        return chip;
    }

    private static void DrawArrow(MeshGenerationContext context)
    {
        var pen = context.painter2D;
        pen.lineWidth = 2f;
        pen.lineJoin = LineJoin.Round;
        pen.fillColor = new Color(0.57f, 1f, 0.89f);
        pen.strokeColor = new Color(0.035f, 0.11f, 0.16f);
        pen.BeginPath();
        pen.MoveTo(new Vector2(1f, 1f));
        pen.LineTo(new Vector2(21f, 14f));
        pen.LineTo(new Vector2(13f, 15f));
        pen.LineTo(new Vector2(17f, 24f));
        pen.LineTo(new Vector2(12f, 27f));
        pen.LineTo(new Vector2(7f, 18f));
        pen.LineTo(new Vector2(2f, 24f));
        pen.ClosePath();
        pen.Fill();
        pen.Stroke();
    }

    private sealed class ActionCue
    {
        public ActionCue(VisualElement layer, Vector3? ground, string caption, bool accepted, float now)
        {
            Root = Part("ai-board-overlay");
            Ground = ground;
            Started = now;
            Accepted = accepted;
            Dot = Part("ai-board-dot");
            Tether = Part("ai-board-tether");
            Chip = CreateChip(caption, accepted, ResultWidth, out var spinner);
            Spinner = spinner;
            Root.EnableInClassList("ai-board-rejected", !accepted);
            Hide(Dot, ground is null);
            Hide(Tether, ground is null);
            Root.Add(Tether);
            Root.Add(Dot);
            Root.Add(Chip);
            layer.Add(Root);
        }

        public VisualElement Root { get; }
        public VisualElement Dot { get; }
        public VisualElement Tether { get; }
        public VisualElement Chip { get; }
        public VisualElement Spinner { get; }
        public Vector3? Ground { get; }
        public float Started { get; }
        public bool Accepted { get; }
    }
}
