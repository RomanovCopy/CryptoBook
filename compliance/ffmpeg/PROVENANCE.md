# FFmpeg binary provenance

This record applies to `CryptoBook.Flyleaf.FFmpeg.Runtime.Windows.X64`
9.1.20261128, the RID-native package used by CryptoBook. The package contains
the unmodified FFmpeg DLLs from the official Flyleaf v1.0.5 archive. Exact
archive, package and library hashes are in `package-manifest.json`.

## Confirmed facts

1. The upstream archive is the official
   [`Flyleaf_v1.0.5.zip`](https://github.com/SuRGeoNix/Flyleaf/releases/tag/flyleaf-v1.0.5)
   asset, size 42,320,417 bytes and SHA-256
   `9274A67B00D71A17B01031D866308FA1407441D4D3649EB958AFBFD69B0A084B`.
2. The Flyleaf tag resolves to commit
   [`6854ee6add97dc518295c834ec3184ea2ebf51d3`](https://github.com/SuRGeoNix/Flyleaf/commit/6854ee6add97dc518295c834ec3184ea2ebf51d3).
   CryptoBook repackages the seven DLLs from the release archive into
   `runtimes/win-x64/native`; the local package and every DLL are hashed and
   verified by `Test-FfmpegProvenance.ps1`.
3. Every DLL identifies product version
   `N-129222-g53b08558ea-flyleaf`, exports its FFmpeg API version, reports
   `LGPL version 3 or later`, and exposes the same complete configure command.
4. The embedded abbreviated revision resolves uniquely to FFmpeg commit
   [`53b08558ea30c36e3fc83b85dc66863045daf221`](https://github.com/FFmpeg/FFmpeg/commit/53b08558ea30c36e3fc83b85dc66863045daf221),
   dated 2026-11-22. The build contains the Cook decoder fix for
   [CVE-2026-125203](https://osv.dev/vulnerability/CVE-2026-125203).
5. The exported configuration records the shared-library build, disabled
   encoders and the linked libraries.

## Local package reproduction

`tools/ffmpeg-runtime-package/New-FlyleafFfmpegRuntimePackage.ps1` downloads the
pinned upstream archive, validates its size and SHA-256, validates every native
library against `package-manifest.json`, and creates the local RID package.
`NuGet.config` maps only this package ID to `third_party/nuget`; all other
packages remain sourced from NuGet.org.

## Source availability boundary

The exact FFmpeg core source and exact Flyleaf release source are known and are
archived by `New-FfmpegCoreSourceSnapshot.ps1`. The official binary release and
tag do not include the custom FFmpeg build recipe, the referenced .NET patch
set, or exact source revisions for every statically linked dependency named by
the exported configuration. Those items remain an upstream evidence request.

The upstream recipe, patches and linked-library source set are still needed
for a complete corresponding-source archive for the native libraries.

## Verification

From the repository root, after locked restore:

```powershell
pwsh -File tools/compliance/Test-FfmpegProvenance.ps1
```

The verifier checks the committed local-feed package against the restored
package, parses package identity and license metadata, hashes every DLL, calls
the exported version/configuration/license functions and compares every value
with the checked-in manifest.
