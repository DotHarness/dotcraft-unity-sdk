# Release the Unity SDK

Build the UPM archive locally, then push a version tag to publish it through GitHub Releases.

1. Set the release version in [package.json](../Packages/com.dotcraft.unity/package.json).
2. From the repository root, use PowerShell 7 and the .NET SDK bundled with the Editor pinned in [ProjectVersion.txt](../ProjectSettings/ProjectVersion.txt). Run the package builder with the path to that Editor. If any locked NuGet packages come from a local feed, pass its NuGet configuration with `-RestoreConfigFile`.

   ```powershell
   $editor = 'C:/path/to/Unity/Editor/Unity.exe'
   $env:PATH = "$(Split-Path $editor)/Data/DotNetSdk;$env:PATH"
   ./Build/New-UnityPackage.ps1 -UnityEditor $editor
   ```

   The builder reads the Editor and Windows CoreCLR framework files without launching Unity.
3. Commit the generated `Build/artifacts/com.dotcraft.unity-<version>.tgz` under `Build/releases/` along with the manifest. Push the commit, then push its matching tag (for example, `v0.1.0` for version `0.1.0`).

The **Release Unity SDK** workflow attaches that archive and its SHA-256 checksum to the release. Users install the archive in Unity Package Manager with **Install package from tarball**.
