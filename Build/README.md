# Release the Unity SDK

The **Release Unity SDK** workflow builds the UPM archive without installing Unity. Users download it from GitHub Releases and select **Install package from tarball** in Unity Package Manager.

1. Set the release version in [package.json](../Packages/com.dotcraft.unity/package.json) and push the change.
2. Run **Release Unity SDK** manually to build the `unity-upm` artifact without publishing.
3. Push the matching version tag, for example `v0.1.0`. The workflow builds and attaches the archive and its SHA-256 checksum to the release.

To build locally, install Git, PowerShell 7.4 or later, and the [.NET SDK pinned for packaging](global.json). Run from the repository root:

```powershell
./Build/New-UnityRelease.ps1
```

The archive is written to `Build/artifacts/`. If the supported Unity version changes, update the framework DLL inventory under [RuntimeDependencies](RuntimeDependencies) from the matching Editor and Windows x64 CoreCLR Player.
