#if UNITY_EDITOR
#nullable enable
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using DotCraft.UnitySdk;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

internal static class AgentTraceEditorSmoke
{
    internal const BindingFlags Members = BindingFlags.Public | BindingFlags.NonPublic |
        BindingFlags.Instance | BindingFlags.Static;

    private static readonly Assembly EditorAssembly = Assembly.Load("DotCraft.UnitySdk.Editor");
    private static readonly Type History = EditorAssembly.GetType("DotCraft.UnitySdk.Editor.AgentTraceHistory", true)!;
    private static readonly PropertyInfo Preference = History.GetProperty("CaptureEnabled", Members)!;

    internal static bool CaptureEnabled
    {
        get => (bool)Preference.GetValue(null)!;
        set => Preference.SetValue(null, value);
    }

    internal static object? Current => typeof(AgentService).Assembly
        .GetType("DotCraft.UnitySdk.AgentDiagnostics", true)!.GetProperty("Current", Members)!.GetValue(null);

    internal static bool HasSaved(Guid runId) =>
        ((IEnumerable)History.GetProperty("SavedRuns", Members)!.GetValue(null)!).Cast<object>()
            .Any(run => Read<Guid>(run, "RunId") == runId);

    internal static bool WasInterrupted(Guid runId) =>
        (bool)History.GetMethod("WasInterrupted", Members)!.Invoke(null, new object[] { runId })!;

    internal static object ReadSaved(Guid runId) =>
        History.GetMethod("ReadSaved", Members)!.Invoke(null, new object[] { runId }) ??
        throw new InvalidOperationException("The trace run was not saved.");

    internal static T Read<T>(object instance, string property) =>
        (T)instance.GetType().GetProperty(property, Members)!.GetValue(instance)!;

    internal static void CheckWindow()
    {
        var type = EditorAssembly.GetType("DotCraft.UnitySdk.Editor.AgentTraceWindow", true)!;
        var window = (EditorWindow)ScriptableObject.CreateInstance(type);
        try
        {
            type.GetMethod("CreateGUI", Members)!.Invoke(window, null);
            var root = window.rootVisualElement;
            Check(root.Q<ListView>("trace-events")?.itemsSource is { Count: > 0 },
                "The trace timeline did not show recorded events.");
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(window);
        }
    }

    internal static void CheckSavedAndClear(Guid runId)
    {
        var saved = ReadSaved(runId);
        Check(Read<Guid>(saved, "RunId") == runId, "Stored trace run changed identity.");
        var events = Read<IEnumerable>(saved, "Events").Cast<object>();
        Check(events.Any(e => Read<object>(e, "Kind").ToString() == "ModelAttemptFinished" &&
            Read<object?>(Read<object>(e, "Model"), "Usage") is not null), "Stored trace dropped model usage.");

        string workspace = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Library", "DotCraft", "PlayMode"));
        var files = Directory.GetFiles(Path.Combine(workspace, "Trace"), "*.json");
        Check(files.Length != 0, "Trace was not persisted inside the project Library.");
        foreach (var file in files)
        {
            string json = File.ReadAllText(file);
            Check(!json.Contains("fixture-not-a-key", StringComparison.Ordinal) &&
                !json.Contains("diagnostics smoke complete", StringComparison.Ordinal) &&
                !json.Contains("diagnostics smoke response", StringComparison.Ordinal),
                "Sensitive fixture payload escaped into the retained trace.");
            Check(json.Contains("diagnostics smoke tool result", StringComparison.Ordinal),
                "Retained trace dropped the tool result.");
        }

        CheckWindow();
        string database = Path.Combine(workspace, ".craft", "state.db");
        byte[] before = SHA256.HashData(File.ReadAllBytes(database));
        Check((bool)History.GetMethod("ClearSaved", Members)!.Invoke(null, new object[] { runId })! &&
            !HasSaved(runId), "Clear did not remove the retained trace.");
        Check(before.SequenceEqual(SHA256.HashData(File.ReadAllBytes(database))),
            "Clearing diagnostics modified the session database.");
    }

    internal static void Check(bool valid, string message)
    {
        if (!valid)
            throw new InvalidOperationException(message);
    }
}
#endif
