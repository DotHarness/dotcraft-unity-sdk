# Release the Unity SDK

The **Release Unity SDK** workflow builds the UPM archive and checks it in a fresh Unity project. Manual runs on the default branch upload an Actions artifact. Version tags publish a GitHub Release after the same checks pass.

## Configure the runner

- Use a dedicated Windows x64 self-hosted runner with the `unity-sdk` label and PowerShell 7. Install the Editor revision pinned in [ProjectVersion.txt](../ProjectSettings/ProjectVersion.txt) with Windows x64 CoreCLR Player support. The runner account needs a Unity license that supports batch-mode builds.
- Set the Actions variable `UNITY_EDITOR_PATH` to the full path of the Editor's `Unity.exe`. The workflow uses the Editor's bundled .NET SDK, pinned in [global.json](../global.json).
- If the locked DotCraft packages are not on nuget.org, set the Actions variable `UNITY_NUGET_SOURCE` to a NuGet feed that contains those exact packages. For an authenticated feed, set the optional Actions secret `UNITY_NUGET_CREDENTIALS` to the NuGet environment-credential value `Username=...;Password=...;ValidAuthenticationTypes=Basic`. Keep credentials out of the URL and the checkout.
- Keep the runner restricted to trusted release work. Do not enable fork pull request jobs on this runner, and restrict who can push release tags.

## Validate and publish

Run **Release Unity SDK** manually from the default branch and download `unity-upm` from the successful run. The smoke test imports that `.tgz` via UPM, builds a Windows Player and exercises it with a local fake provider.

To publish, update [package.json](../Packages/com.dotcraft.unity/package.json) on the default branch, then push its matching `v` tag. For example, package version `0.1.0-preview.2` uses tag `v0.1.0-preview.2` and creates a pre-release. The release attaches the tested archive and its SHA-256 checksum. The workflow does not replace existing releases.

Public users can download the release only once the repository is public. They install the archive in Unity Package Manager with **Install package from tarball**.
