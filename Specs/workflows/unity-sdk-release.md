# Unity SDK release

| Field | Value |
| --- | --- |
| Version | 0.1.0 |
| Status | Draft |
| Date | 2026-12-06 |

The [Unity SDK distribution](../architecture/unity-runtime-host.md) is a versioned UPM archive built by GitHub Actions and distributed through GitHub Releases.

## Package and publish

The build compiles the pinned DotCraft source with dependencies compatible with the supported Unity CoreCLR version. It uses the resulting temporary NuGet feed for the DotCraft packages and restores the other packages against the checked-in lock. The packager uses the supported Unity framework inventory to omit Unity-provided DLLs without installing or running Unity on the runner. The archive contains managed and native runtime dependencies, the SDK license and third-party notices. Build outputs are not committed to the repository.

A manual run uploads the archive and its SHA-256 checksum as a workflow artifact only. A `v` tag that matches the manifest version runs the same build and publishes that artifact on GitHub Releases. A SemVer pre-release tag creates a GitHub pre-release.

Publication does not replace existing releases. The release names the supported Unity version and platform. Users download the archive and install it through Unity Package Manager.
