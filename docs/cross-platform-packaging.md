# Cross-Platform Packaging & iPhone USB Setup (macOS / Linux)

This document covers packaging and running `PicHarbor.Server` on macOS and Linux, including iPhone USB backup via system `libimobiledevice` / `usbmuxd`.

> **Windows desktop users:** The WPF desktop app (`PicHarbor.Gui`), Windows CLI, Inno Setup installer, and Windows CI/release workflows are unchanged.

---

## 1. macOS `.app` Bundle (Unsigned / Ad-Hoc Signed)

### Prerequisites on macOS

1. **iPhone USB libraries** (required only for iPhone USB backup):
   ```bash
   brew install libimobiledevice usbmuxd
   ```
   `PicHarbor.Core` automatically resolves `libimobiledevice`, `libplist`, and `libusbmuxd` from Homebrew (`/opt/homebrew/lib` on Apple Silicon, `/usr/local/lib` on Intel) and connects to `/var/run/usbmuxd`.
   - Custom library directory override: set `PICHARBOR_LIBIMOBILEDEVICE_DIR=/path/to/lib`.
   - Custom socket path override: set `USBMUXD_SOCKET_ADDRESS=/var/run/usbmuxd`.

2. **HEIC thumbnails** (optional): macOS ships with `sips` (and Homebrew provides `ffmpeg` / `libheif`), which `PicHarbor.Server` uses to decode HEIC/HEIF for cached thumbnails.

### Building `PicHarbor.app`

Publish and bundle for Apple Silicon (`osx-arm64`) or Intel (`osx-x64`):

```bash
./scripts/package-macos-app.sh --rid osx-arm64 --version 1.0.0
# or
./scripts/package-macos-app.sh --rid osx-x64 --version 1.0.0
```

When run on macOS, the script applies an **ad-hoc signature** (`codesign --force --deep --sign - PicHarbor.app`) and outputs `artifacts/packages/PicHarbor-<version>-<rid>.tar.gz`.

### Opening an Unsigned / Ad-Hoc Signed `.app` (Gatekeeper)

Because `PicHarbor.app` is ad-hoc signed without an Apple Developer ID notarization ticket, macOS Gatekeeper will quarantine downloads from the internet. Users can open it via either method:

1. **System Settings (recommended GUI flow):**
   - Double-click `PicHarbor.app` once (macOS shows an "unidentified developer" warning).
   - Open **System Settings → Privacy & Security**, scroll to the Security section, and click **Open Anyway**.
2. **Terminal (remove quarantine attribute):**
   ```bash
   xattr -cr /Applications/PicHarbor.app
   ```

Launching `PicHarbor.app` starts `PicHarbor.Server` in local mode (`127.0.0.1:5080`) and opens the Web UI in the default browser.

---

## 2. Linux Tarball (`linux-x64`)

### Packaging

```bash
./scripts/package-linux-tarball.sh --version 1.0.0
```

Outputs `artifacts/packages/picharbor-server-<version>-linux-x64.tar.gz` containing:
- `bin/PicHarbor.Server` (self-contained single-file binary) + `wwwroot/` static Web UI assets
- `install.sh` (installs to `/opt/picharbor` and symlinks `/usr/local/bin/picharbor-server`)
- `systemd/picharbor-server.service` (systemd unit template)

### iPhone USB Setup (`usbmuxd` + `udev`)

1. Install system packages:
   - **Debian / Ubuntu:**
     ```bash
     sudo apt-get update
     sudo apt-get install -y usbmuxd libimobiledevice6 libplist3
     ```
   - **Fedora:**
     ```bash
     sudo dnf install -y usbmuxd libimobiledevice libplist
     ```
   - **Arch Linux:**
     ```bash
     sudo pacman -S usbmuxd libimobiledevice libplist
     ```

2. Ensure `usbmuxd` is running and `/var/run/usbmuxd` exists:
   ```bash
   sudo systemctl enable --now usbmuxd
   ls -la /var/run/usbmuxd
   ```

3. **udev permissions:** Standard distro `usbmuxd` packages ship `/usr/lib/udev/rules.d/39-usbmuxd.rules`, which automatically starts `usbmuxd` when an iPhone is plugged in and sets socket permissions (`0666` on `/var/run/usbmuxd`). If your container or custom setup restricts the socket, add the service user to the `plugdev` / `usbmux` group or mount `/var/run/usbmuxd:/var/run/usbmuxd` in Docker.

4. Pair the device once (unlock iPhone and tap **Trust This Computer**):
   ```bash
   idevicepair pair
   ```

---

## 3. Desktop Webview Shell (Photino) — Deferred

Wrapping the Web UI in a native Photino.NET window on macOS/Linux is **intentionally deferred** past Stage 3:

- **Rationale:** Launching `PicHarbor.Server` on `127.0.0.1` and opening the system browser already delivers the full Style C Web UI, native dark mode, hardware-accelerated video Range playback, and zero extra native webview dependencies (`WebKitGTK` ABI differences across Linux distros, WKWebView entitlements on macOS).
- **Path forward:** Because the Web UI is 100% static assets over the HTTP/WebSocket API, adding a thin Photino shell later requires no changes to `PicHarbor.Core`, `PicHarbor.AppServices`, or `PicHarbor.Server`.
