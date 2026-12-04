#nullable enable
using UnityEngine;

namespace DotCraft.UnitySdk.Samples.TowerDefense;

internal static class TowerDefenseTowerVisual
{
    // The imported seat is one unit tall. Seat the weapon into it instead of joining coplanar faces.
    internal const float SeatHeight = 0.984f;
    private const float GroundHeight = 0.196f;

    internal static (GameObject Root, Transform? Pivot) Create(
        Transform parent, string padId, Vector3 position, TowerType type, TowerDefenseAssets? assets)
    {
        var root = new GameObject($"Tower_{padId}_{type}");
        root.transform.SetParent(parent, false);
        root.transform.position = position + Vector3.up * GroundHeight;

        GameObject? bodyPrefab = type switch
        {
            TowerType.Arrow or TowerType.Frost => assets?.TowerBaseRound,
            TowerType.Cannon => assets?.TowerBaseSquare,
            _ => assets?.TowerBaseHeavy,
        };
        if (bodyPrefab != null)
        {
            var body = UnityEngine.Object.Instantiate(bodyPrefab, root.transform);
            body.transform.localPosition = Vector3.zero;
            float footprint = type == TowerType.Cannon ? 0.83f : 0.90f;
            body.transform.localScale = new Vector3(footprint, 1f, footprint);
            ApplyMaterial(body, assets?.KenneyMaterial);
        }

        GameObject? headPrefab = type switch
        {
            TowerType.Arrow => assets?.WeaponBallista,
            TowerType.Cannon => assets?.WeaponCannon,
            TowerType.Frost => assets?.TowerCrystalTop,
            _ => assets?.WeaponTurret,
        };
        if (headPrefab == null)
            return (root, null);

        var pivot = new GameObject("TurretPivot").transform;
        pivot.SetParent(root.transform, false);
        pivot.localPosition = Vector3.up * SeatHeight;
        var head = UnityEngine.Object.Instantiate(headPrefab, pivot);
        head.transform.localPosition = Vector3.zero;
        if (type == TowerType.Frost)
            head.transform.localScale = new Vector3(0.87f, 1f, 0.87f);
        ApplyMaterial(head, assets?.KenneyMaterial);
        return (root, pivot);
    }

    internal static Vector3 Muzzle(Vector3 padPosition, Transform? pivot, TowerType type)
    {
        if (pivot == null)
            return padPosition + Vector3.up * 1.5f;
        return pivot.TransformPoint(type switch
        {
            TowerType.Arrow => new Vector3(0f, 0.41f, 0.42f),
            TowerType.Cannon => new Vector3(0f, 0.38f, 0.31f),
            _ => new Vector3(0f, 0.36f, 0.34f),
        });
    }

    internal static void ApplyMaterial(GameObject target, Material? material)
    {
        if (material == null)
            return;
        foreach (var renderer in target.GetComponentsInChildren<Renderer>())
            renderer.sharedMaterial = material;
    }
}
