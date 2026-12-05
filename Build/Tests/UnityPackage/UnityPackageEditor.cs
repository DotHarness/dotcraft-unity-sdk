#nullable enable
using System.IO;
using DotCraft.UnitySdk;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.PackageManager;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class UnityPackageEditor
{
    public static void Build()
    {
        var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(AgentService).Assembly);
        if (package is not { name: "com.dotcraft.unity", source: PackageSource.LocalTarball } ||
            package.errors is { Length: > 0 })
        {
            throw new BuildFailedException("Expected com.dotcraft.unity to resolve without errors from the staged UPM tarball.");
        }

        var target = NamedBuildTarget.Standalone;
        PlayerSettings.SetScriptingBackend(target, ScriptingImplementation.CoreCLR);

        string work = Path.GetFullPath(Path.Combine(Application.dataPath, "..", ".."));
        PlayerSettings.companyName = "DotCraftUnityPackageGate";
        PlayerSettings.productName = Path.GetFileName(work);
        PlayerSettings.runInBackground = true;

        const string scenePath = "Assets/PackageGate.unity";
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        if (!EditorSceneManager.SaveScene(scene, scenePath))
            throw new BuildFailedException("Could not save the package gate scene.");

        string output = Path.Combine(work, "Player", "UnityPackage.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = new[] { scenePath },
            locationPathName = output,
            target = BuildTarget.StandaloneWindows64,
            subtarget = (int)StandaloneBuildSubtarget.Player,
            options = BuildOptions.StrictMode,
        });
        if (report.summary.result != BuildResult.Succeeded || report.summary.totalErrors != 0)
            throw new BuildFailedException($"Package gate Player build failed: {report.summary.result}.");

        Debug.Log("DOTCRAFT_UNITY_PACKAGE_BUILD_PASS");
    }
}
