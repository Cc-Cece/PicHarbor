# PicHarbor.Server

Cross-platform (`net10.0`) HTTP server adapter over `PicHarbor.AppServices` and `PicHarbor.Core`.

## Bind Modes

- **`local` (default)**: binds `127.0.0.1:<Port>` (default port `5080`). Suitable for single-machine desktop/local access.
- **`server`**: binds `0.0.0.0:<Port>` for LAN / reverse-proxy / Tailscale access. **Refuses to start** unless a valid `PicHarbor:PasswordHash` is configured.

Plain HTTP is supported directly (no forced HTTPS redirect) so local networks, Docker bridges, and reverse proxies work out of the box.

## Generating and Configuring the Password Hash

Never store plaintext passwords in config files or source control. Generate a PBKDF2-SHA256 hash using the built-in helper (the server exits immediately after printing the hash):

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
