# Third-Party Notices (PicHarbor Media & Runtime Dependencies)

PicHarbor is licensed under the **GNU General Public License v3.0 (GPLv3)** (see `LICENSE`).
The server media pipeline and Google Photos sync runtime bundle or dynamically link the following third-party components (pinned and SHA-256 verified via `native-deps.manifest.json` and `python-runtime.manifest.json`):

## 1. libheif (v1.19.7)
- **Purpose**: Native HEIC/HEIF image decoding (in-process via P/Invoke).
- **License**: GNU Lesser General Public License v3.0 (LGPL-3.0).
- **Source**: <https://github.com/strukturag/libheif>
- **Distribution**: Prebuilt shared libraries redistributed from `pillow-heif` 0.22.0 binary wheels (`libheif.dll` / `libheif.dylib` / `libheif.so.1` in `native/<rid>/`, or Debian `libheif1` in Docker). Users may replace the shared library with a compatible build.

## 2. libde265
- **Purpose**: HEVC decoding backend used by `libheif`.
- **License**: GNU Lesser General Public License v3.0 (LGPL-3.0).
- **Source**: <https://github.com/strukturag/libde265>
- **Distribution**: Dynamically linked alongside `libheif` in `native/<rid>/` (or via Debian `libheif1` in Docker).

## 3. Codec & Runtime Libraries Bundled with libheif
The prebuilt `pillow-heif` 0.22.0 binary wheels include the following runtime dependencies of `libheif`:
- **libaom** (AV1 codec): BSD-2-Clause License — <https://aomedia.googlesource.com/aom/>
- **libx265** (HEVC codec): GNU General Public License v2.0 or later (GPL-2.0-or-later), compatible with PicHarbor's GPLv3 license — <https://bitbucket.org/multicoreware/x265_git>
- **libvmaf** (macOS wheels): BSD-2-Clause-Patent License — <https://github.com/Netflix/vmaf>
- **MinGW-w64 / GCC Runtime (`libgcc_s_seh`, `libstdc++`, `libwinpthread`)** (Windows wheels): GPL-3.0 with GCC Runtime Library Exception 3.1 / MIT (winpthreads) — <https://gcc.gnu.org/> | <https://www.mingw-w64.org/>
- **pillow-heif** (wheel packaging): BSD-3-Clause License — <https://github.com/bigcat88/pillow_heif>

## 4. FFmpeg (static build n8.1.2-2)
- **Purpose**: Video poster frame extraction and lazy HEVC-to-H.264 compatibility transcode caching (`?compat=h264`).
- **License**: GNU General Public License v3.0 (GPLv3) / LGPL-2.1+ depending on build configuration. Desktop bundles redistribute pinned static binaries from `shaka-project/static-ffmpeg-binaries` (GPLv3-compatible with PicHarbor's GPLv3 license); Docker images use the Debian distribution `ffmpeg` package.
- **Source**: <https://ffmpeg.org/> | <https://github.com/shaka-project/static-ffmpeg-binaries>

## 5. python-build-standalone (CPython 3.12.9)
- **Purpose**: Isolated private Python runtime for Google Photos sync (`gpmc`) on macOS and Linux (`runtimes/<rid>/`).
- **License**: Python Software Foundation License Version 2 (PSF-2.0); `python-build-standalone` build scripts under MPL-2.0.
- **Source**: <https://github.com/astral-sh/python-build-standalone> | <https://www.python.org/>

## 6. Microsoft Edge WebView2 SDK (Windows only)
- **Purpose**: Optional Windows-only embedded Google sign-in window (`PicHarbor.WebView2LoginHost.exe`).
- **License**: Microsoft WebView2 SDK License Terms.
- **Source**: <https://developer.microsoft.com/en-us/microsoft-edge/webview2/>
