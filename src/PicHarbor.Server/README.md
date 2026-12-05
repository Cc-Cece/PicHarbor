# PicHarbor.Server

Cross-platform (`net10.0`) HTTP server adapter over `PicHarbor.AppServices` and `PicHarbor.Core`.

## Bind Modes (Desktop-Local vs NAS / Server)

- **`local` (default — desktop-local)**: binds `127.0.0.1:<Port>` (default port `5080`), prints the local URL on startup, and opens the default browser automatically (pass `--no-browser` or set `PICHARBOR_NO_BROWSER=1` to suppress browser launch).
- **`server` (NAS / server)**: binds `0.0.0.0:<Port>` for LAN / reverse-proxy / Tailscale access. **Refuses to start** unless a valid `PicHarbor:PasswordHash` is configured.

Plain HTTP is supported directly (no forced HTTPS redirect) so local networks, Docker bridges, and reverse proxies work out of the box. For full Docker, single-file publish, and reverse-proxy/Tailscale instructions, see [`docs/server-deployment.md`](../../docs/server-deployment.md).

## Generating and Configuring the Password Hash

- **Local mode (`127.0.0.1`) first run:** If no `PicHarbor:PasswordHash` is configured, opening the web UI on localhost guides you through setting an access password (minimum 8 characters), stores its PBKDF2-SHA256 hash atomically in `server-settings.json` under `PicHarbor:DataDir` (default: OS local app-data `PicHarbor/server`), and signs you in automatically. Explicit env/config `PicHarbor:PasswordHash` always takes precedence when present.
- **Server mode (`0.0.0.0`)**: First-run web setup is disabled and the server refuses to start without a preconfigured `PicHarbor:PasswordHash`.

Never store plaintext passwords in config files or source control. To pre-generate a PBKDF2-SHA256 hash using the built-in helper (the server exits immediately after printing the hash):

```bash
# Via stdin
printf '%s\n' 'your-strong-password' | dotnet run --project src/PicHarbor.Server -- --hash-password

# Or via environment variable (PowerShell)
$env:PICHARBOR_PASSWORD = 'your-strong-password'
dotnet run --project src/PicHarbor.Server -- --hash-password
Remove-Item Env:PICHARBOR_PASSWORD
```

Configure the printed hash using either:

1. **Environment variable** (recommended):
   ```bash
   export PicHarbor__BindMode=server
   export PicHarbor__PasswordHash='pbkdf2-sha256$210000$<salt>$<hash>'
   ```
   (PowerShell: `$env:PicHarbor__PasswordHash = 'pbkdf2-sha256$210000$...'`)

2. **Local untracked config** (e.g. `appsettings.Local.json` or `appsettings.Production.json`):
   ```json
   {
     "PicHarbor": {
       "BindMode": "server",
       "Port": 5080,
       "PasswordHash": "pbkdf2-sha256$210000$<salt>$<hash>",
       "ThumbnailCacheDir": "/var/cache/picharbor/thumbnails",
       "Libraries": [
         { "Id": "main", "Name": "Main Archive", "Path": "/data/PicHarborArchive" }
       ]
     }
   }
   ```

## Registering Library Roots

Every registered library entry points to an existing PicHarbor archive directory containing `picharbor.db`:

- `PicHarbor:Libraries:0:Id` — stable URL slug (e.g. `main`)
- `PicHarbor:Libraries:0:Name` — display name
- `PicHarbor:Libraries:0:Path` — absolute directory path on disk

All catalog, thumbnail, streaming, and file-download endpoints are strictly read-only with respect to library files and enforce path-traversal and symlink-escape containment inside registered roots.

## Remote Access Recommendation

For access outside `127.0.0.1`, run in `BindMode=server` behind either:

- **Tailscale / WireGuard** (private encrypted overlay network — plain HTTP over Tailscale works directly), or
- A **TLS-terminating reverse proxy** (Caddy, Nginx, Traefik) forwarding to `http://127.0.0.1:5080` (you can keep `BindMode=local` when the proxy runs on the same host).

## Thumbnails & HEIC Support

Thumbnails are generated as JPEG files (`sm`=240px, `md`=480px, `lg`=960px) using pure-managed `StbImageSharp` + `StbImageWriteSharp` (Public Domain / MIT; JPEG, PNG, GIF, BMP, zero native dependencies) and cached atomically under `PicHarbor:ThumbnailCacheDir`.

HEIC/HEIF decoding is routed through `IHeicDecoder` (default: `heif-convert` from `libheif` on `PATH`). When `libheif` is not installed on the host, HEIC thumbnail requests return `415` with error code `UNSUPPORTED_MEDIA` rather than serving broken output.

## Backup & Sync Task Endpoints

All task endpoints require an authenticated session cookie. At most one active task per kind (`AndroidBackup`, `GooglePhotosSync`) may run concurrently; a second start returns `409` with `TASK_ALREADY_RUNNING`. Task state is held in memory for the lifetime of the server process.

- `POST /api/tasks/android-backup` — start an Android FTP incremental backup into a registered library root (optional `deviceSubdir` validated by `SafePathGuard`).
- `POST /api/tasks/google-photos-sync` — start a Google Photos upload/sync task from a registered library root (optional `targetRelativePaths` validated by `SafePathGuard`).
- `GET /api/tasks` — list tasks (newest first).
- `GET /api/tasks/{taskId}` — get status for one task.
- `POST /api/tasks/{taskId}/pause` — pause a running task.
- `POST /api/tasks/{taskId}/resume` — resume a paused task.
- `POST /api/tasks/{taskId}/cancel` — cancel a running or paused task.

FTP credentials and Google Photos auth data are accepted in the request body (or config) and are never logged or written to disk in plaintext.

## WebSocket Progress (`/api/ws/progress`)

Connect via WebSocket with the authenticated `picharbor_session` cookie (unauthenticated upgrades are rejected with `401 AUTH_REQUIRED`). Client disconnects clean up the subscriber channel without affecting any running task.

Event JSON shape (`type`: `"task.progress"`):

```json
{
  "type": "task.progress",
  "timestamp": "2026-12-01T12:00:00Z",
  "taskId": "a1b2c3...",
  "kind": "AndroidBackup",
  "state": "Running",
  "plannedCount": 120,
  "completedCount": 45,
  "copiedCount": 40,
  "skippedCount": 5,
  "failedCount": 0,
  "totalBytes": 524288000,
  "bytesTransferred": 190000000,
  "currentItem": "IMG_0045.JPG",
  "errorCode": null,
  "errorMessage": null
}
```

## Per-RID Python Runtime (Google Photos Sync)

On Windows, PicHarbor continues to use its embedded `python_runtime.zip` (`WindowsEmbeddedPythonRuntimeProvider`, byte-identical). On Linux/macOS, `StandalonePythonRuntimeProvider` resolves a pre-fetched `python-build-standalone` runtime under `<runtimes>/<rid>/` (or `PICHARBOR_PYTHON_RUNTIME_DIR`) pinned in `python-runtime.manifest.json`, and **never** falls back to system `PATH` Python (throws `PYTHON_RUNTIME_MISSING` when absent).

Provision a runtime with:

```bash
python3 tools/fetch_python_runtime.py --rid linux-x64 --output runtimes
# Or verify a pre-placed archive offline:
python3 tools/fetch_python_runtime.py --rid linux-x64 --local-archive /path/to/archive.tar.gz --output runtimes
```

*(Note: Milestone 5's Docker image will pre-fetch the `linux-x64` Python runtime and install `libheif` for HEIC thumbnails.)*
