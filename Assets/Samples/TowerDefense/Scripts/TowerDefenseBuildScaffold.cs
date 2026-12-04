#nullable enable
using UnityEngine;
using UnityEngine.Rendering;

namespace DotCraft.UnitySdk.Samples.TowerDefense;

internal sealed class TowerDefenseBuildScaffold
{
    private static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
    private static readonly int ColorProperty = Shader.PropertyToID("_Color");

    private readonly Transform _root;
    private readonly LineRenderer[] _frame;

    public TowerDefenseBuildScaffold(Transform owner, Material material, string padId, Vector3 center, float now)
    {
        PadId = padId;
        Started = now;
        _root = new GameObject($"AI build scaffold · {padId}").transform;
        _root.SetParent(owner, false);
        _root.position = center;
        const int sides = 6;
        const float bottom = 0.24f;
        const float top = 1.35f;
        _frame = new LineRenderer[sides + 2];
        _frame[0] = CreateLine("Footprint", material, 0.037f, Ring(36, 0.55f, bottom));
        _frame[1] = CreateLine("Upper rim", material, 0.022f, Ring(sides, 0.42f, top));
        for (int i = 0; i < sides; i++)
        {
            var direction = Radial(i, sides);
            _frame[i + 2] = CreateLine("Strut", material, 0.022f, new[]
            {
                direction * 0.55f + Vector3.up * bottom,
                direction * 0.57f + Vector3.up * 0.68f,
                direction * 0.42f + Vector3.up * top,
            });
        }
    }

    public const float Duration = 1.15f;
    public string PadId { get; }
    public float Started { get; set; }

    public static Material? CreateMaterial()
    {
        var shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null || !shader.isSupported)
        {
            shader = Shader.Find("Sprites/Default");
            return shader == null || !shader.isSupported ? null : new Material(shader) { name = "AI build scaffold" };
        }

        var material = new Material(shader) { name = "AI build scaffold" };
        material.SetOverrideTag("RenderType", "Transparent");
        material.SetFloat("_Surface", 1f);
        material.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
        material.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
        material.SetInt("_SrcBlendAlpha", (int)BlendMode.OneMinusDstAlpha);
        material.SetInt("_DstBlendAlpha", (int)BlendMode.One);
        material.SetInt("_ZWrite", 0);
        material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        material.renderQueue = (int)RenderQueue.Transparent;
        return material;
    }

    public void Animate(float elapsed, MaterialPropertyBlock tint)
    {
        float progress = elapsed / Duration;
        float fade = Mathf.Clamp01((1f - progress) * 2.2f);
        float span = Mathf.Lerp(0.85f, 1.05f, Mathf.Clamp01(progress * 2.5f));
        _root.localScale = new Vector3(span, 1f, span);
        _root.localRotation = Quaternion.Euler(0f, elapsed * 80f, 0f);

        var color = new Color(0.30f, 0.98f, 0.91f, 0.64f * fade);
        tint.SetColor(BaseColor, color);
        tint.SetColor(ColorProperty, color);
        foreach (var line in _frame)
            line.SetPropertyBlock(tint);
    }

    public void Remove()
    {
        _root.gameObject.SetActive(false);
        Object.Destroy(_root.gameObject);
    }

    private static Vector3 Radial(int step, int count)
    {
        float angle = step * Mathf.PI * 2f / count;
        return new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
    }

    private static Vector3[] Ring(int sides, float radius, float height)
    {
        var points = new Vector3[sides + 1];
        for (int i = 0; i <= sides; i++)
            points[i] = Radial(i, sides) * radius + Vector3.up * height;
        return points;
    }

    private LineRenderer CreateLine(string name, Material material, float width, Vector3[] points)
    {
        var child = new GameObject(name);
        child.transform.SetParent(_root, false);
        var line = child.AddComponent<LineRenderer>();
        line.useWorldSpace = false;
        line.sharedMaterial = material;
        line.shadowCastingMode = ShadowCastingMode.Off;
        line.receiveShadows = false;
        line.widthMultiplier = width;
        line.positionCount = points.Length;
        line.SetPositions(points);
        return line;
    }
}
