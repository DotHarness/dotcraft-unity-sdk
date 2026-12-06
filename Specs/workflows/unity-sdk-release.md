# Unity SDK release

| Field | Value |
| --- | --- |
| Version | 0.1.0 |
| Status | Draft |
| Date | 2026-12-06 |

The [Unity SDK distribution](../architecture/unity-runtime-host.md) is a versioned UPM archive built locally and distributed through GitHub Releases.

## Package and publish

The maintainer builds the archive with the SDK license, third-party notices, and managed and native runtime dependencies. The archive and its matching package manifest are committed together. A `v` tag that matches the manifest version publishes that archive and its SHA-256 checksum without rebuilding it or running Unity in GitHub Actions. A SemVer pre-release tag creates a GitHub pre-release.

Publication does not replace existing releases. The release names the supported Unity version and platform. Users download the archive and install it through Unity Package Manager.
