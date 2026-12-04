#nullable enable
using UnityEngine;
using UnityEngine.InputSystem;

namespace DotCraft.UnitySdk.Samples.TowerDefense;

[RequireComponent(typeof(Camera))]
[DisallowMultipleComponent]
internal sealed class TowerDefenseCameraRig : MonoBehaviour
{
    internal const float MinimumZoom = 3.15f;
    internal const float MaximumZoom = 7.25f;
    private const float ZoomPerWheelStep = 0.18f;
    internal static readonly Vector2 PanBounds = new(2.9f, 2.15f);

    private static readonly Plane BoardPlane = new(Vector3.up, new Vector3(0f, 0.20f, 0f));
    private Camera _camera = null!;
    private Vector3 _origin;
    private Vector3 _pan;
    private Vector2 _lastPointer;
    private bool _dragging;
    private float _shake;

    private void Awake()
    {
        _camera = GetComponent<Camera>();
        _origin = transform.position;
    }

    internal void Shake(float strength) => _shake = Mathf.Max(_shake, strength);

    private void LateUpdate()
    {
        transform.position = _origin + _pan;
        if (Mouse.current is { } mouse && _camera.orthographic)
            ReadPointer(mouse);
        else
            _dragging = false;

        var time = Time.unscaledTime;
        _shake = Mathf.MoveTowards(_shake, 0f, 3.5f * Time.unscaledDeltaTime);
        transform.position += (transform.right * Mathf.Sin(time * 83f) + transform.up * Mathf.Sin(time * 109f) * 0.48f)
            * (_shake * 0.14f);
    }

    private void ReadPointer(Mouse mouse)
    {
        var pointer = mouse.position.ReadValue();
        bool inside = _camera.pixelRect.Contains(pointer);
        if (inside)
        {
            float steps = mouse.scroll.ReadValue().y;
            if (InputSystem.settings.scrollDeltaBehavior == InputSettings.ScrollDeltaBehavior.KeepPlatformSpecificInputRange)
                steps /= 120f;
            if (Mathf.Abs(steps) > 0.001f)
                ZoomAt(pointer, steps);
        }

        if (!mouse.middleButton.isPressed)
        {
            _dragging = false;
            return;
        }

        if (_dragging)
            PanFrom(_lastPointer, pointer);
        else if (inside)
            _dragging = true;

        _lastPointer = pointer;
    }

    internal void ZoomAt(Vector2 pointer, float steps)
    {
        bool anchored = TryProject(pointer, out var before);
        _camera.orthographicSize = Mathf.Clamp(
            _camera.orthographicSize * Mathf.Exp(-steps * ZoomPerWheelStep), MinimumZoom, MaximumZoom);
        if (anchored && TryProject(pointer, out var after))
            Move(before - after);
    }

    internal void PanFrom(Vector2 previous, Vector2 current)
    {
        if (TryProject(previous, out var before) && TryProject(current, out var after))
            Move(before - after);
    }

    private bool TryProject(Vector2 pointer, out Vector3 point)
    {
        var ray = _camera.ScreenPointToRay(pointer);
        bool hit = BoardPlane.Raycast(ray, out float distance);
        point = hit ? ray.GetPoint(distance) : Vector3.zero;
        return hit;
    }

    private void Move(Vector3 delta)
    {
        _pan.x = Mathf.Clamp(_pan.x + delta.x, -PanBounds.x, PanBounds.x);
        _pan.z = Mathf.Clamp(_pan.z + delta.z, -PanBounds.y, PanBounds.y);
        transform.position = _origin + _pan;
    }
}
