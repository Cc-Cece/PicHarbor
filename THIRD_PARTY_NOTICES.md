# Third-Party Notices (PicHarbor Media Backend)

PicHarbor is licensed under the **GNU General Public License v3.0 (GPLv3)** (see `LICENSE`).
The server media pipeline optionally bundles or dynamically links the following third-party native components:

## 1. libheif
- **Purpose**: Native HEIC/HEIF image decoding (in-process via P/Invoke).
- **License**: GNU Lesser General Public License v3.0 (LGPL-3.0).
- **Source**: <https://github.com/strukturag/libheif>
- **Distribution**: Dynamically linked (`libheif.dll` / `libheif.dylib` / `libheif.so.1` in `native/<rid>/`, or Debian `libheif1` in Docker). Users may replace the shared library with a compatible build.

## 2. libde265
- **Purpose**: HEVC decoding backend used by `libheif`.
- **License**: GNU Lesser General Public License v3.0 (LGPL-3.0).
- **Source**: <https://github.com/strukturag/libde265>
- **Distribution**: Dynamically linked (`libde265.dll` / `libde265.dylib` / `libde265.so.0` in `native/<rid>/`, or via Debian `libheif1` in Docker).

## 3. FFmpeg (with libx264 or OpenH264)
- **Purpose**: Video poster frame extraction and lazy HEVC-to-H.264 compatibility transcode caching (`?compat=h264`).
- **License**:
  - Docker images use the Debian distribution `ffmpeg` package (GPLv3).
  - Desktop bundles may include a trimmed `ffmpeg` binary in `native/<rid>/` built either under **LGPL-2.1+ with BSD-2-Clause OpenH264** (recommended for desktop distribution) or **GPLv3 with libx264** (with corresponding build script and exact source archive provided alongside the release).
- **Source**: <https://ffmpeg.org/> | <https://github.com/cisco/openh264>
