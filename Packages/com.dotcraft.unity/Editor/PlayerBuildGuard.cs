using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;

namespace DotCraft.UnitySdk.Editor;

internal sealed class PlayerBuildGuard : IPreprocessBuildWithReport
{
    public int callbackOrder => 0;

    public void OnPreprocessBuild(BuildReport report)
    {
        if (report.summary.platform != BuildTarget.StandaloneWindows64 ||
            PlayerSettings.GetScriptingBackend(NamedBuildTarget.Standalone) != ScriptingImplementation.CoreCLR)
        {
            throw new BuildFailedException("DotCraft for Unity requires a Windows x64 CoreCLR Player.");
        }
    }
}
