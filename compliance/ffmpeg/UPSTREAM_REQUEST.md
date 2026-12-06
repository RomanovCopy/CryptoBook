# Request for the Flyleaf v1.0.5 FFmpeg 9 build source

Suggested upstream question for the maintainer of `SuRGeoNix/Flyleaf`:

> Please provide the complete build and corresponding-source material for the
> FFmpeg DLLs distributed in `Flyleaf_v1.0.5.zip` under `FFmpeg/`.
> The Flyleaf release tag points to `6854ee6add97dc518295c834ec3184ea2ebf51d3`.
> The binaries identify themselves as
> `N-129222-g53b08558ea-flyleaf` (FFmpeg commit
> `53b08558ea30c36e3fc83b85dc66863045daf221`) and report
> `LGPL version 3 or later`. We need the exact build scripts/container or
> toolchain definition, the .NET patch referenced by the release notes, and
> the exact source revisions and patches for every statically linked library
> enabled by the embedded configure command. If a corresponding-source archive
> already exists, please provide its stable URL and checksum.

Save the maintainer's response, message URL, supplied archives and checksums
beside `package-manifest.json`. Do not replace measured hashes or exported
metadata with unverified assertions.

## Maintainer response

The [maintainer confirmed](https://github.com/SuRGeoNix/Flyleaf/discussions/734#discussioncomment-20167071) that the exact patched FFmpeg source is in the [flyleaf-20261122 tag](https://github.com/SuRGeoNix/FFmpeg/tree/flyleaf-20261122). The customized BtbN build infrastructure and exact linked-library sources remain outstanding.
