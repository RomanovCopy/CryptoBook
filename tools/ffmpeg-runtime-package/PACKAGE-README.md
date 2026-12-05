# Flyleaf FFmpeg 9 runtime for CryptoBook

This package contains the seven unmodified Windows x64 FFmpeg shared libraries
from the official Flyleaf v1.0.5 archive:

- upstream release: <https://github.com/SuRGeoNix/Flyleaf/releases/tag/flyleaf-v1.0.5>
- upstream archive: `Flyleaf_v1.0.5.zip`
- archive SHA-256: `9274A67B00D71A17B01031D866308FA1407441D4D3649EB958AFBFD69B0A084B`
- Flyleaf source tag commit: `6854ee6add97dc518295c834ec3184ea2ebf51d3`
- embedded FFmpeg commit: `53b08558ea30c36e3fc83b85dc66863045daf221`
- embedded product version: `N-129222-g53b08558ea-flyleaf`

The native libraries report `LGPL version 3 or later`. CryptoBook only changes
their package layout to `runtimes/win-x64/native`; the DLL bytes are preserved.
Exact hashes, exported versions, build configuration and the known source-code
availability boundary are recorded in CryptoBook's `compliance/ffmpeg/` data.
