# PicHarbor Login Helper

A tiny standalone tool that signs in to Google and hands you the single-use
`oauth_token` that PicHarbor.Server needs for Google Photos sync.

## When you need it

`PicHarbor.Server` running on a headless machine (NAS, cloud server, Docker
host) cannot open a Google sign-in window itself. In that case the server's
sync page asks you to paste an `oauth_token`. Extracting that token by hand
means digging through browser cookies; this helper does it for you:

1. Download the helper build for **your own desktop computer's** OS
   (not the server's) and run it.
2. Sign in to Google in the window it opens.
3. The window switches to a result page showing the `oauth_token`.
   Use the **Copy** button (it reports success or failure), or
   **Save to file** if you prefer a text file — no file is written unless
   you click that button.
4. Paste the token into the PicHarbor server's sync page (or send it to
   `POST /api/google-photos/auth/login`).

The token is single-use and expires after a while, so paste it promptly.
The helper window stays open until you close it with its close button;
copying or saving never closes it.

## Platform requirements

The helper is small (under 5 MB on every platform) because it renders the
sign-in page with each OS's built-in web view instead of bundling a browser
engine.

### Windows — `picharbor-login-helper.exe` (~217 KB)

- Uses the Microsoft Edge **WebView2** runtime, which is preinstalled on
  Windows 10/11. If the window fails to open on an older system, install the
  free [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/).

### macOS — `PicHarborLoginHelper.app` (~144 KB)

- Uses the system **WKWebView**; nothing extra to install.
- The app is ad-hoc signed (no Apple Developer account), so on first launch
  macOS Gatekeeper may refuse to open it. Right-click the app and choose
  **Open** once to allow it.

### Linux — `picharbor-login-helper` (~39 KB)

- Requires the **WebKitGTK 4.1** runtime library (`libwebkit2gtk-4.1`).
  Most GNOME-based desktops (Ubuntu, Fedora Workstation, …) already have it
  because system apps such as GNOME Software and Yelp depend on it.
  Minimal or non-GNOME installs may not.
- If the helper fails to start with
  `error while loading shared libraries: libwebkit2gtk-4.1.so.0`,
  install the runtime package:

  ```bash
  # Debian / Ubuntu
  sudo apt install libwebkit2gtk-4.1-0

  # Fedora
  sudo dnf install webkit2gtk4.1

  # Arch
  sudo pacman -S webkit2gtk-4.1
  ```

- Note the version: the helper links against WebKitGTK **4.1** specifically.
  A system with only the older 4.0 or the GTK4-based 6.0 library still needs
  the 4.1 runtime package above.

## Building from source

Each platform has a self-contained build script; the
`.github/workflows/login-helper.yml` CI workflow builds all three.

| Platform | Script | Build-time dependencies |
| :--- | :--- | :--- |
| Windows | `windows/build.ps1` | MSVC + WebView2 SDK headers |
| macOS | `macos/build.sh` | Xcode command-line tools (Swift) |
| Linux | `linux/build.sh` | C compiler + `libwebkit2gtk-4.1-dev` (Debian/Ubuntu) or `webkit2gtk4.1-devel` (Fedora) |
