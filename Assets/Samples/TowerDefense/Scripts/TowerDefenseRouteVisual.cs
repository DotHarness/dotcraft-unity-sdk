#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace DotCraft.UnitySdk.Samples.TowerDefense;

[RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
internal sealed class TowerDefenseRouteVisual : MonoBehaviour
{
    private const float HalfWidth = 0.35f;
    private const float InnerHalfWidth = 0.29f;
    private const float EndExtension = 0.30f;
    private const float SurfaceOffset = 0.012f;
    private const int RowSize = 4;

    private Mesh? _mesh;
    private Material? _surfaceMaterial;
    private Material? _edgeMaterial;

    internal static MeshFilter Create(Transform parent, IReadOnlyList<Vector3> waypoints, float surfaceY)
    {
        if (waypoints.Count < 2)
            throw new ArgumentException("The route needs at least two waypoints.", nameof(waypoints));

        var rights = new Vector3[waypoints.Count - 1];
        for (int i = 0; i < rights.Length; i++)
        {
            Vector3 step = waypoints[i + 1] - waypoints[i];
            bool unitX = Mathf.Abs(step.x) == 1f && step.z == 0f;
            bool unitZ = Mathf.Abs(step.z) == 1f && step.x == 0f;
            if (!unitX && !unitZ)
                throw new ArgumentException($"Route segment {i} is not an orthogonal unit step.", nameof(waypoints));
            rights[i] = new Vector3(step.z, 0f, -step.x);
        }

        var vertices = new Vector3[waypoints.Count * RowSize];
        var uv = new Vector2[vertices.Length];
        float[] offsets = { -HalfWidth, -InnerHalfWidth, InnerHalfWidth, HalfWidth };
        for (int i = 0; i < waypoints.Count; i++)
        {
            Vector3 incoming = rights[Mathf.Max(i - 1, 0)];
            Vector3 outgoing = rights[Mathf.Min(i, rights.Length - 1)];
            if (incoming == -outgoing)
                throw new ArgumentException($"The route reverses at waypoint {i}.", nameof(waypoints));

            // A shared miter row keeps each band the same width on both sides of a turn.
            Vector3 across = incoming == outgoing ? outgoing : incoming + outgoing;
            Vector3 center = waypoints[i];
            center.y = surfaceY + SurfaceOffset;
            Vector3 forward = new(-outgoing.z, 0f, outgoing.x);
            if (i == 0)
                center -= forward * EndExtension;
            else if (i == waypoints.Count - 1)
                center += forward * EndExtension;

            for (int j = 0; j < RowSize; j++)
            {
                int index = i * RowSize + j;
                Vector3 world = center + across * offsets[j];
                vertices[index] = parent.InverseTransformPoint(world);
                uv[index] = new Vector2(world.x, world.z);
            }
        }

        var surfaceTriangles = new List<int>(rights.Length * 6);
        var edgeTriangles = new List<int>(rights.Length * 12);
        for (int i = 0; i < rights.Length; i++)
        {
            int row = i * RowSize;
            AddBand(edgeTriangles, row);
            AddBand(surfaceTriangles, row + 1);
            AddBand(edgeTriangles, row + 2);
        }

        // The sample's Kenney material already references this shader in player builds.
        Shader shader = Shader.Find("Universal Render Pipeline/Lit");
        if (shader == null)
            throw new InvalidOperationException("The URP/Lit shader is unavailable for the tower defense route.");

        var route = new GameObject("Route") { layer = parent.gameObject.layer };
        route.transform.SetParent(parent, false);
        var owner = route.AddComponent<TowerDefenseRouteVisual>();
        var mesh = new Mesh { name = "Tower Defense Route", vertices = vertices, uv = uv, subMeshCount = 2 };
        owner._mesh = mesh;
        mesh.SetTriangles(surfaceTriangles, 0);
        mesh.SetTriangles(edgeTriangles, 1);
        mesh.RecalculateNormals();

        Material surface = CreateMaterial(shader, "Route Terracotta", new Color32(138, 94, 74, 255));
        Material edge = CreateMaterial(shader, "Route Edges", new Color32(115, 83, 69, 255));
        owner._surfaceMaterial = surface;
        owner._edgeMaterial = edge;

        var filter = route.GetComponent<MeshFilter>();
        filter.sharedMesh = mesh;
        var renderer = route.GetComponent<MeshRenderer>();
        renderer.sharedMaterials = new[] { surface, edge };
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        return filter;
    }

    private static void AddBand(List<int> triangles, int start)
    {
        int next = start + RowSize;
        triangles.Add(start);
        triangles.Add(next);
        triangles.Add(start + 1);
        triangles.Add(start + 1);
        triangles.Add(next);
        triangles.Add(next + 1);
    }

    private static Material CreateMaterial(Shader shader, string name, Color color)
    {
        var material = new Material(shader) { name = name, color = color };
        material.SetFloat("_Smoothness", 0.08f);
        return material;
    }

    private void OnDestroy()
    {
        Destroy(_mesh);
        Destroy(_surfaceMaterial);
        Destroy(_edgeMaterial);
    }
}
