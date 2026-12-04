#nullable enable
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace DotCraft.UnitySdk.Samples.TowerDefense;

internal sealed class TowerDefenseBattleFx : MonoBehaviour
{
    private const string ShaderName = "DotCraft/Tower Defense/Battle Effects";
    private const float GroundFxHeight = 0.222f;
    private const float BeamHeight = 12f;
    private const float SparkGravity = 7f;
    private static readonly int TintId = Shader.PropertyToID("_Tint");
    private static readonly int ShapeId = Shader.PropertyToID("_Shape");
    private static readonly int BoardHalfExtentsId = Shader.PropertyToID("_BoardHalfExtents");

    private enum Profile { Ring, Spark, Beam, Trail }

    private struct Effect
    {
        public MeshRenderer Renderer;
        public Profile Profile;
        public Vector3 Origin;
        public Vector3 Velocity;
        public Color Color;
        public float Size;
        public float Elapsed;
        public float Duration;
    }

    private readonly List<Effect> _active = new();
    private readonly Stack<MeshRenderer> _pool = new();
    private readonly List<(TrailRenderer Renderer, float Duration)> _trails = new();
    private readonly System.Random _random = new();

    private MaterialPropertyBlock _properties = null!;
    private Transform? _container;
    private Camera? _camera;
    private Material? _material;
    private Material? _trailMaterial;
    private Mesh? _ring;
    private Mesh? _spark;
    private Mesh? _beam;
    private float _simulationScale = 1f;

    public void Initialize(Transform root, Shader? shader)
    {
        if (_material != null)
            return;

        if (shader == null)
            shader = Shader.Find(ShaderName);
        if (shader == null || !shader.isSupported)
            return;

        _properties = new MaterialPropertyBlock();
        _container = new GameObject("Battle Effects").transform;
        _container.SetParent(root, false);
        _camera = Camera.main;
        _material = new Material(shader) { name = "Tower Defense Battle Effects" };
        _material.SetVector(BoardHalfExtentsId,
            new Vector4(TowerDefenseGame.GridWidth * 0.5f, TowerDefenseGame.GridHeight * 0.5f, 0f, 0f));
        _trailMaterial = new Material(shader) { name = "Tower Defense Flight Trail" };
        _trailMaterial.SetVector(ShapeId, new Vector4((float)Profile.Trail, 0f, 0f, 0f));

        _ring = CreateRing();
        _spark = CreateQuad("Spark Ribbon", -0.5f);
        _beam = CreateQuad("Orbital Column", 0f);
    }

    public void Pulse(Vector3 center, float diameter, float duration, Color color)
    {
        if (_ring == null || diameter <= 0f || duration <= 0f)
            return;

        Add(new Effect
        {
            Profile = Profile.Ring,
            Origin = new Vector3(center.x, GroundFxHeight, center.z),
            Color = color,
            Size = diameter * 0.5f,
            Duration = duration,
        }, _ring);
    }

    public void StrikeBeam(Vector3 ground, float duration, Color color)
    {
        if (_beam == null || duration <= 0f)
            return;

        Add(new Effect
        {
            Profile = Profile.Beam,
            Origin = new Vector3(ground.x, GroundFxHeight, ground.z),
            Color = color,
            Duration = duration,
        }, _beam);
    }

    public void Burst(Vector3 position, bool large, Color color)
    {
        if (_spark == null)
            return;

        int count = large ? 9 : 4;
        float spin = Range(0f, Mathf.PI * 2f);
        position.y = Mathf.Max(position.y + 0.16f, GroundFxHeight + 0.12f);
        for (int i = 0; i < count; i++)
        {
            float angle = spin + Mathf.PI * 2f * i / count + Range(-0.23f, 0.23f);
            float speed = large ? Range(1.1f, 2.8f) : Range(0.85f, 1.85f);
            Color tint = Color.Lerp(color, new Color(1f, 0.82f, 0.53f, color.a), Range(0f, 0.16f));
            Add(new Effect
            {
                Profile = Profile.Spark,
                Origin = position,
                Velocity = new Vector3(Mathf.Cos(angle) * speed, Range(0.4f, large ? 1.75f : 1.2f),
                    Mathf.Sin(angle) * speed),
                Color = tint,
                Size = large ? Range(0.12f, 0.24f) : Range(0.08f, 0.15f),
                Duration = large ? Range(0.20f, 0.34f) : Range(0.13f, 0.23f),
            }, _spark);
        }
    }

    public void ConfigureTrail(GameObject projectile, TowerType type)
    {
        if (_trailMaterial == null)
            return;

        var (width, duration, head, tail) = type switch
        {
            TowerType.Cannon => (0.105f, 0.18f, new Color(1f, 0.66f, 0.25f), new Color(0.83f, 0.28f, 0.11f)),
            TowerType.Laser => (0.047f, 0.095f, new Color(0.43f, 0.95f, 1f), new Color(0.18f, 0.55f, 0.98f)),
            _ => (0.061f, 0.115f, new Color(0.99f, 0.83f, 0.38f), new Color(0.70f, 0.41f, 0.14f)),
        };

        var trail = projectile.AddComponent<TrailRenderer>();
        ConfigureRenderer(trail);
        trail.sharedMaterial = _trailMaterial;
        trail.time = duration / _simulationScale;
        trail.textureMode = LineTextureMode.Stretch;
        trail.alignment = LineAlignment.View;
        trail.applyActiveColorSpace = true;
        trail.minVertexDistance = 0.035f;
        trail.widthMultiplier = width;
        trail.widthCurve = new AnimationCurve(new Keyframe(0f, 0.62f), new Keyframe(0.20f, 1f),
            new Keyframe(0.58f, 0.49f), new Keyframe(1f, 0.035f));
        var gradient = new Gradient();
        gradient.SetKeys(
            new[] { new GradientColorKey(head, 0f), new GradientColorKey(tail, 0.75f) },
            new[] { new GradientAlphaKey(0.83f, 0f), new GradientAlphaKey(0.56f, 0.28f),
                new GradientAlphaKey(0.18f, 0.70f), new GradientAlphaKey(0f, 1f) });
        trail.colorGradient = gradient;
        _trails.Add((trail, duration));
    }

    public void Tick(float dt)
    {
        if (dt <= 0f)
            return;

        if (_camera == null)
            _camera = Camera.main;
        for (int i = _active.Count - 1; i >= 0; i--)
        {
            var effect = _active[i];
            effect.Elapsed += dt;
            if (effect.Elapsed >= effect.Duration)
            {
                Return(effect.Renderer);
                int last = _active.Count - 1;
                _active[i] = _active[last];
                _active.RemoveAt(last);
                continue;
            }

            Animate(effect);
            _active[i] = effect;
        }

        float frameDelta = Time.deltaTime;
        float scale = frameDelta > 0f ? dt / frameDelta : 1f;
        bool scaleChanged = !Mathf.Approximately(scale, _simulationScale);
        _simulationScale = scale;
        for (int i = _trails.Count - 1; i >= 0; i--)
        {
            var (renderer, duration) = _trails[i];
            if (renderer == null)
            {
                int last = _trails.Count - 1;
                _trails[i] = _trails[last];
                _trails.RemoveAt(last);
            }
            else if (scaleChanged)
            {
                renderer.time = duration / scale;
            }
        }
    }

    public void Clear()
    {
        foreach (var effect in _active)
            Return(effect.Renderer);
        _active.Clear();

        foreach (var (trail, _) in _trails)
        {
            if (trail == null)
                continue;
            trail.emitting = false;
            trail.Clear();
            Destroy(trail);
        }
        _trails.Clear();
    }

    private void Add(Effect effect, Mesh mesh)
    {
        MeshRenderer renderer;
        if (_pool.Count > 0)
        {
            renderer = _pool.Pop();
        }
        else
        {
            var child = new GameObject("Battle Effect");
            child.transform.SetParent(_container, false);
            child.AddComponent<MeshFilter>();
            renderer = child.AddComponent<MeshRenderer>();
            ConfigureRenderer(renderer);
            renderer.sharedMaterial = _material;
        }

        renderer.GetComponent<MeshFilter>().sharedMesh = mesh;
        effect.Renderer = renderer;
        Animate(effect);
        renderer.enabled = true;
        _active.Add(effect);
    }

    private void Return(MeshRenderer renderer)
    {
        if (renderer == null)
            return;

        renderer.enabled = false;
        _pool.Push(renderer);
    }

    private void Animate(Effect effect)
    {
        var target = effect.Renderer.transform;
        float t = effect.Elapsed / effect.Duration;
        float remaining = 1f - t;
        Color tint = effect.Color;
        float radius = 0f;
        switch (effect.Profile)
        {
            case Profile.Ring:
                radius = effect.Size * (1f - 0.52f * remaining * remaining * remaining);
                target.SetPositionAndRotation(effect.Origin, Quaternion.identity);
                target.localScale = new Vector3(radius, 1f, radius);
                tint.a *= 0.84f * (1f - Mathf.SmoothStep(0f, 1f, t));
                break;

            case Profile.Beam:
                Vector3 axis = ViewDirection(effect.Origin);
                axis.y = 0f;
                var rotation = axis.sqrMagnitude > 0.001f ? Quaternion.LookRotation(axis) : Quaternion.identity;
                target.SetPositionAndRotation(effect.Origin, rotation);
                target.localScale = new Vector3(0.12f + 0.28f * remaining, BeamHeight, 1f);
                tint.a *= 0.82f * remaining * remaining;
                break;

            case Profile.Spark:
                float elapsed = effect.Elapsed;
                Vector3 velocity = effect.Velocity - Vector3.up * (SparkGravity * elapsed);
                Vector3 position = effect.Origin + (effect.Velocity + velocity) * (0.5f * elapsed);
                position.y = Mathf.Max(GroundFxHeight + 0.01f, position.y);
                Vector3 view = ViewDirection(position);
                Vector3 up = Vector3.ProjectOnPlane(velocity, view);
                target.SetPositionAndRotation(position, up.sqrMagnitude > 0.001f
                    ? Quaternion.LookRotation(view, up) : Quaternion.LookRotation(view));
                target.localScale = new Vector3(effect.Size * (0.17f + 0.23f * remaining),
                    effect.Size * (0.35f + 0.65f * remaining), 1f);
                tint.a *= 0.95f * remaining;
                break;
        }

        _properties.SetColor(TintId, tint);
        _properties.SetVector(ShapeId, new Vector4((float)effect.Profile, radius, t, 0f));
        effect.Renderer.SetPropertyBlock(_properties);
    }

    private Vector3 ViewDirection(Vector3 position)
    {
        if (_camera == null)
            return Vector3.forward;
        return _camera.orthographic ? -_camera.transform.forward : (_camera.transform.position - position).normalized;
    }

    private static void ConfigureRenderer(Renderer renderer)
    {
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        renderer.lightProbeUsage = LightProbeUsage.Off;
        renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
        renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
    }

    private float Range(float min, float max) => Mathf.Lerp(min, max, (float)_random.NextDouble());

    private static Mesh CreateRing()
    {
        const int segments = 96;
        const float inner = -0.32f;
        const float outer = 0.20f;
        var vertices = new Vector3[(segments + 1) * 2];
        var uv = new Vector2[vertices.Length];
        var triangles = new int[segments * 6];
        for (int i = 0; i <= segments; i++)
        {
            float arc = (float)i / segments;
            float angle = arc * Mathf.PI * 2f;
            var radial = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
            int v = i * 2;
            vertices[v] = radial * (1f + inner);
            vertices[v + 1] = radial * (1f + outer);
            uv[v] = new Vector2(arc, inner);
            uv[v + 1] = new Vector2(arc, outer);
            if (i == segments)
                break;
            int t = i * 6;
            triangles[t] = v;
            triangles[t + 1] = v + 1;
            triangles[t + 2] = v + 2;
            triangles[t + 3] = v + 1;
            triangles[t + 4] = v + 3;
            triangles[t + 5] = v + 2;
        }
        return new Mesh { name = "Pulse Annulus", vertices = vertices, uv = uv, triangles = triangles };
    }

    private static Mesh CreateQuad(string name, float bottom) => new()
    {
        name = name,
        vertices = new[]
        {
            new Vector3(-0.5f, bottom, 0f), new Vector3(0.5f, bottom, 0f),
            new Vector3(-0.5f, bottom + 1f, 0f), new Vector3(0.5f, bottom + 1f, 0f),
        },
        uv = new[] { Vector2.zero, Vector2.right, Vector2.up, Vector2.one },
        triangles = new[] { 0, 1, 2, 2, 1, 3 },
    };

    private void OnDestroy()
    {
        Clear();
        if (_container != null) Destroy(_container.gameObject);
        Destroy(_material);
        Destroy(_trailMaterial);
        Destroy(_ring);
        Destroy(_spark);
        Destroy(_beam);
    }
}
