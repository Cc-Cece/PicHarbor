# PicHarbor.Server Deployment Guide

`PicHarbor.Server` is a cross-platform (`net10.0`) HTTP server hosting the Style C web UI, gallery/search/thumbnail/streaming APIs, and Android FTP / Google Photos backup task endpoints over `PicHarbor.AppServices` and `PicHarbor.Core`.

---

## 1. Run Modes: Desktop-Local vs NAS / Server

| Mode | `PicHarbor__BindMode` | Bind Address | Password Hash Required | Browser Launch |
| :--- | :--- | :--- | :--- | :--- |
| **Desktop-Local** (default) | `local` | `127.0.0.1:5080` | Recommended (required to log in) | Prints URL and opens local browser (disable with `--no-browser` or `PICHARBOR_NO_BROWSER=1`) |
| **NAS / Server** | `server` | `0.0.0.0:5080` | **Mandatory** — server refuses to start without a valid PBKDF2 hash | Disabled |

Plain HTTP is supported directly (no forced HTTPS redirect). For remote access outside localhost, prefer:

- **Tailscale / WireGuard** (encrypted private overlay; plain HTTP works directly), or
- A **TLS-terminating reverse proxy** (Caddy, Nginx, Traefik) forwarding to `http://127.0.0.1:5080`.

---

## 2. First-Run Password Setup

- **Desktop-Local mode (`BindMode=local`, `127.0.0.1`)**: When no `PicHarbor__PasswordHash` is configured, opening `http://127.0.0.1:5080/` shows a one-time **Set access password** screen (minimum 8 characters, localhost-only). The server hashes the password with PBKDF2-SHA256, persists it atomically to `server-settings.json` inside `PicHarbor__DataDir` (default: OS local app-data `PicHarbor/server`), and signs you in automatically. An explicit `PicHarbor__PasswordHash` from environment or config always takes precedence over the persisted file.
- **NAS / Server mode (`BindMode=server`, `0.0.0.0`)**: Web-based first-run setup is disabled; you **must** preconfigure `PicHarbor__PasswordHash` before starting the server.

Never store plaintext passwords in config files or git. To pre-generate a PBKDF2-SHA256 hash using `--hash-password` (prints the hash to stdout and exits immediately):

```bash
# Linux / macOS
printf '%s\n' 'your-strong-password' | ./PicHarbor.Server --hash-password

# Windows PowerShell
$env:PICHARBOR_PASSWORD = 'your-strong-password'
.\PicHarbor.Server.exe --hash-password
Remove-Item Env:PICHARBOR_PASSWORD
```

Pass the generated hash via environment variable `PicHarbor__PasswordHash` (or `PicHarbor:PasswordHash` in an untracked local config file).

---

## 3. Docker Quickstart (NAS / Linux Server)

1. Generate a password hash (using a local binary or `dotnet run --project src/PicHarbor.Server -- --hash-password`) and export it:
   ```bash
   export PICHARBOR_PASSWORD_HASH='pbkdf2-sha256$210000$<salt>$<hash>'
   ```
2. Start the container with `docker compose`:
   ```bash
   docker compose up -d --build
   ```
3. To bundle the pinned `linux-x64` `python-build-standalone` runtime for Google Photos sync at image build time (once official SHA-256 checksums are verified in `python-runtime.manifest.json`):
   ```bash
   FETCH_PYTHON_RUNTIME=true docker compose up -d --build
   ```
4. Verify health:
   ```bash
   curl -fsS http://127.0.0.1:5080/api/health
   ```

The container runs as the non-root `app` user, installs `libheif-examples` (`heif-convert`) for HEIC thumbnails, and mounts three named volumes:

- `/data/archive` — PicHarbor archive directory containing `picharbor.db`
- `/data/config` — optional local configuration overrides
- `/data/cache` — atomic on-disk thumbnail cache

---

## 4. Single-File Binary Quickstart (Per OS)

Build all four self-contained single-file binaries (`win-x64`, `osx-arm64`, `osx-x64`, `linux-x64`) + `artifacts/release/manifest.json`:

```powershell
./scripts/publish-server.ps1
# Or publish a single RID:
./scripts/publish-server.ps1 -Rids win-x64
```

*Note: IL trimming (`PublishTrimmed`) is intentionally disabled because ASP.NET Core minimal API JSON serialization, `MetadataExtractor`, and `Microsoft.Data.Sqlite` rely on reflection.*

### Windows (`win-x64`)
```powershell
$env:PicHarbor__PasswordHash = 'pbkdf2-sha256$210000$...'
$env:PicHarbor__Libraries__0__Id = 'main'
$env:PicHarbor__Libraries__0__Name = 'Main Archive'
$env:PicHarbor__Libraries__0__Path = 'D:\PicHarbor_Library'
.\artifacts\release\win-x64\PicHarbor.Server.exe
```

### macOS (`osx-arm64` / `osx-x64`)
```bash
export PicHarbor__PasswordHash='pbkdf2-sha256$210000$...'
export PicHarbor__Libraries__0__Id=main
export PicHarbor__Libraries__0__Name='Main Archive'
export PicHarbor__Libraries__0__Path="$HOME/PicHarbor_Library"
./artifacts/release/osx-arm64/PicHarbor.Server
```

### Linux (`linux-x64`)
```bash
export PicHarbor__BindMode=server
export PicHarbor__PasswordHash='pbkdf2-sha256$210000$...'
export PicHarbor__Libraries__0__Id=main
export PicHarbor__Libraries__0__Name='Main Archive'
export PicHarbor__Libraries__0__Path=/srv/picharbor/archive
./artifacts/release/linux-x64/PicHarbor.Server --no-browser
```

---

## 5. Library Root Registration & Backup Tasks

Register one or more PicHarbor archive directories (`picharbor.db`) via `PicHarbor__Libraries__<index>__Id`, `Name`, and `Path` (or the `PicHarbor:Libraries` array in `appsettings.Local.json`).

- **Android FTP Backup**: in the web UI **Backup** screen (or `POST /api/tasks/android-backup`), pick a registered library root, enter the Android FTP host/port/credentials and album paths, and monitor live progress over `/api/ws/progress`.
- **Google Photos Sync**: provision the per-RID Python runtime via `python3 tools/fetch_python_runtime.py --rid <rid> --output runtimes` (or set `PICHARBOR_PYTHON_RUNTIME_DIR`). Authenticate via `GET /api/google-photos/auth/status` + `POST /api/google-photos/auth/login` using either the single-use `oauth_token` cookie from `https://accounts.google.com/EmbeddedSetup` (exchanged via `gpmc` into reusable `auth_data`) or a pasted `auth_data` string. On a headless server there is no local sign-in window to obtain that token: run the standalone login helper (see [`tools/login-helper/README.md`](../tools/login-helper/README.md)) on your own desktop computer, sign in there, and paste the `oauth_token` it shows into the server's sync page. Credentials are never written to `server-settings.json` or plaintext config; they are stored in `google-photos-auth.dat` under `PicHarbor__DataDir` using `PlatformServices.DataProtector` (Windows DPAPI `CurrentUser` encryption; on macOS/Linux, OS-level `0700` directory + `0600` owner-only file permissions — no Keychain/SecretService dependency yet).

---

## 6. Security Notes

- **Authentication**: All API endpoints (except `/api/health` and `/api/auth/login`) and `/gallery-assets/*` require a valid `HttpOnly` `picharbor_session` cookie. Server mode (`0.0.0.0`) refuses to start without a valid PBKDF2 password hash.
- **File Containment**: Every gallery, search, item-detail, thumbnail, streaming, file-download, and backup-destination path is strictly confined to registered library roots via `SafePathGuard` (blocking `..`, percent-encoded traversal, absolute/drive paths, and out-of-root symlinks).
- **Read-Only Media APIs**: PicHarbor.Server never deletes or modifies user photos; local cleanup remains Google Photos' official feature.
