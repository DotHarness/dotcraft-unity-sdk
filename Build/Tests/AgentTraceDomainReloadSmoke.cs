#if UNITY_EDITOR
#nullable enable
using System;
using System.Collections;
using System.Linq;
using System.Threading.Tasks;
using DotCraft.UnitySdk;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class DotCraftUnityTraceDomainReloadSmoke
{
    private const string Key = "DotCraft.UnitySdk.Tests.TraceDomainReload";
    private static Task? _playWork;

    public static void Run()
    {
        if (!Application.isBatchMode)
            throw new InvalidOperationException("Use a disposable project in Unity batch mode.");
        AgentTraceEditorSmoke.CaptureEnabled = true;
        EditorSettings.enterPlayModeOptionsEnabled = false;
        EditorSceneManager.playModeStartScene = null;
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        SessionState.SetInt(Key, 1);
        SessionState.SetFloat(Key + ".deadline", (float)(EditorApplication.timeSinceStartup + 90));
        Observe();
        EditorApplication.EnterPlaymode();
    }

    [InitializeOnLoadMethod]
    private static void Observe()
    {
        if (SessionState.GetInt(Key, 0) == 0)
            return;
        EditorApplication.update -= Tick;
        EditorApplication.update += Tick;
    }

    private static void Tick()
    {
        try
        {
            if (EditorApplication.timeSinceStartup > SessionState.GetFloat(Key + ".deadline", 0))
                throw new TimeoutException("Timed out waiting for capture across Unity domain reload.");

            switch (SessionState.GetInt(Key, 0))
            {
                case 1 when EditorApplication.isPlaying && AgentTraceEditorSmoke.Current is { } capture:
                    SessionState.SetInt(Key, 2);
                    SessionState.SetString(Key + ".run", AgentTraceEditorSmoke.Read<Guid>(capture, "RunId").ToString());
                    _playWork = StartAndStopAsync();
                    break;
                case 2 when _playWork?.IsCompleted == true:
                    _playWork.GetAwaiter().GetResult();
                    SessionState.SetInt(Key, 3);
                    EditorApplication.ExitPlaymode();
                    break;
                case 3 when !EditorApplication.isPlayingOrWillChangePlaymode &&
                    Guid.TryParse(SessionState.GetString(Key + ".run", ""), out var runId) &&
                    AgentTraceEditorSmoke.HasSaved(runId):
                    var saved = AgentTraceEditorSmoke.ReadSaved(runId);
                    var events = AgentTraceEditorSmoke.Read<IEnumerable>(saved, "Events").Cast<object>();
                    AgentTraceEditorSmoke.Check(events.Any(e => AgentTraceEditorSmoke.Read<AgentServiceState?>(e, "HostState") ==
                        AgentServiceState.Ready), "The saved trace did not survive the exit domain reload.");
                    AgentTraceEditorSmoke.Check(!AgentTraceEditorSmoke.WasInterrupted(runId),
                        "A clean Play Mode exit was marked as interrupted by its normal domain reload.");
                    AgentTraceEditorSmoke.CheckWindow();
                    Finish(null);
                    break;
            }
        }
        catch (Exception error)
        {
            Finish(error);
        }
    }

    private static async Task StartAndStopAsync()
    {
        await AgentService.InitializeAsync(
            new AgentServiceOptions(new Uri("http://127.0.0.1:1/v1"), "fixture-model", "fixture-not-a-key"));
        await AgentService.StopAsync();
    }

    private static void Finish(Exception? error)
    {
        EditorApplication.update -= Tick;
        SessionState.EraseInt(Key);
        SessionState.EraseString(Key + ".run");
        SessionState.EraseFloat(Key + ".deadline");
        if (error is null)
            Debug.Log("DOTCRAFT_DIAGNOSTICS_PASS");
        else
        {
            Debug.LogError("DOTCRAFT_DIAGNOSTICS_FAIL");
            Debug.LogException(error);
        }
        EditorApplication.Exit(error is null ? 0 : 1);
    }
}
#endif
