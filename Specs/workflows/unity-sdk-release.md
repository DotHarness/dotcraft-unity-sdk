# Unity SDK release

| Field | Value |
| --- | --- |
| Version | 0.1.0 |
| Status | Draft |
| Date | 2026-12-06 |

The release workflow validates and publishes the installable UPM archive for the [Unity SDK distribution](../architecture/unity-runtime-host.md). Users download the archive from GitHub Releases and install it through Unity Package Manager.

## Release inputs

A manual run on the default branch produces a testable archive without creating a release. A version tag on a commit reachable from the default branch can publish. The tag is prefixed with `v` and exactly matches the package manifest version after the prefix. A SemVer pre-release tag produces a GitHub pre-release.

Builds run on a Windows x64 runner with the pinned Unity 7 CoreCLR Editor, Windows x64 Player support and the required .NET SDK. Runtime packages are restored from configured sources in locked mode. Build-time access to a private feed does not become a prerequisite for package users. Packages must match the recorded versions and hashes without relying on a developer's cache.

## Validation and delivery

The workflow installs the generated archive in an isolated Unity project. A minimal Windows x64 CoreCLR Player built from that project runs a turn against a loopback test provider. This validates the distributed DLLs and Unity import settings without depending on live model credentials. A failed restore, build, import or test prevents publication.

The release contains the exact validated archive and its SHA-256 checksum. The archive carries the SDK license and the third-party notices required by the distribution contract. Publication uses a job separate from the build and does not replace an existing version. The release records the tested Unity version and platform.
