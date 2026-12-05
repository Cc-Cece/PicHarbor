#!/usr/bin/env bash
set -euo pipefail

# Packages a published PicHarbor.Server linux-x64 build into a distributable
# tarball with an install.sh helper, systemd unit template, and udev/usbmuxd notes.
#
# Usage:
#   ./scripts/package-linux-tarball.sh --version 1.0.0 \
#     [--publish-dir artifacts/server/linux-x64] [--output-dir artifacts/packages]

RID="linux-x64"
VERSION="1.0.0"
PUBLISH_DIR=""
OUTPUT_DIR="artifacts/packages"

while [[ $# -gt 0 ]]; do
  case "$1" in
    --version) VERSION="$2"; shift 2 ;;
    --publish-dir) PUBLISH_DIR="$2"; shift 2 ;;
    --output-dir) OUTPUT_DIR="$2"; shift 2 ;;
    *) echo "Unknown argument: $1" >&2; exit 2 ;;
  esac
done

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
PUBLISH_DIR="${PUBLISH_DIR:-$REPO_ROOT/artifacts/server/$RID}"
OUTPUT_DIR="$REPO_ROOT/$OUTPUT_DIR"

if [[ ! -f "$PUBLISH_DIR/PicHarbor.Server" ]]; then
  echo "Published binary not found at $PUBLISH_DIR/PicHarbor.Server — publishing now..."
  dotnet publish "$REPO_ROOT/src/PicHarbor.Server/PicHarbor.Server.csproj" \
    -c Release \
    -p:PublishProfile="$RID" \
    -p:RuntimeIdentifiers="$RID" \
    -o "$PUBLISH_DIR"
fi

BUNDLE_NAME="picharbor-server-${VERSION}-${RID}"
STAGE_DIR="$OUTPUT_DIR/stage-$RID"
BUNDLE_DIR="$STAGE_DIR/$BUNDLE_NAME"

rm -rf "$STAGE_DIR"
mkdir -p "$BUNDLE_DIR/bin" "$BUNDLE_DIR/systemd"

cp -R "$PUBLISH_DIR"/. "$BUNDLE_DIR/bin/"
chmod +x "$BUNDLE_DIR/bin/PicHarbor.Server"

# Fetch & verify pinned native media libraries (libheif, libde265, ffmpeg) and standalone Python runtime.
python3 "$REPO_ROOT/tools/fetch_native_deps.py" --rid "$RID" --output "$REPO_ROOT/native"
python3 "$REPO_ROOT/tools/fetch_python_runtime.py" --rid "$RID" \
  --manifest "$REPO_ROOT/python-runtime.manifest.json" \
  --output "$REPO_ROOT/runtimes"

mkdir -p "$BUNDLE_DIR/bin/native/$RID"
cp -R "$REPO_ROOT/native/$RID"/. "$BUNDLE_DIR/bin/native/$RID/"
chmod +x "$BUNDLE_DIR/bin/native/$RID/ffmpeg"

mkdir -p "$BUNDLE_DIR/bin/runtimes/$RID"
cp -R "$REPO_ROOT/runtimes/$RID"/. "$BUNDLE_DIR/bin/runtimes/$RID/"
chmod +x "$BUNDLE_DIR/bin/runtimes/$RID/python/bin/python3"

if [[ -f "$REPO_ROOT/THIRD_PARTY_NOTICES.md" ]]; then
  cp "$REPO_ROOT/THIRD_PARTY_NOTICES.md" "$BUNDLE_DIR/THIRD_PARTY_NOTICES.md"
fi

cat > "$BUNDLE_DIR/systemd/picharbor-server.service" <<'EOF'
[Unit]
Description=PicHarbor Photo Archive Server
After=network-online.target usbmuxd.service
Wants=network-online.target

[Service]
Type=simple
User=picharbor
Group=picharbor
WorkingDirectory=/opt/picharbor
Environment=PicHarbor__BindMode=server
Environment=PicHarbor__Port=5080
EnvironmentFile=-/etc/picharbor/server.env
ExecStart=/opt/picharbor/PicHarbor.Server
Restart=on-failure
RestartSec=5

[Install]
WantedBy=multi-user.target
EOF

cat > "$BUNDLE_DIR/install.sh" <<'EOF'
#!/usr/bin/env bash
set -euo pipefail

PREFIX="${PREFIX:-/opt/picharbor}"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

echo "Installing PicHarbor.Server to $PREFIX ..."
mkdir -p "$PREFIX"
cp -R "$SCRIPT_DIR/bin"/. "$PREFIX/"
chmod +x "$PREFIX/PicHarbor.Server"

if [[ -d /usr/local/bin && -w /usr/local/bin ]]; then
  ln -sf "$PREFIX/PicHarbor.Server" /usr/local/bin/picharbor-server
  echo "Symlinked /usr/local/bin/picharbor-server -> $PREFIX/PicHarbor.Server"
fi

cat <<'NOTE'

Installation complete.
- Local mode:  picharbor-server
- Server mode: generate a password hash first:
    picharbor-server --hash-password
  then export PicHarbor__BindMode=server and PicHarbor__PasswordHash='<hash>'.
- iPhone USB support (Debian/Ubuntu):
    sudo apt-get install -y usbmuxd libimobiledevice6
    sudo systemctl enable --now usbmuxd
- Systemd unit template: systemd/picharbor-server.service
NOTE
EOF
chmod +x "$BUNDLE_DIR/install.sh"

mkdir -p "$OUTPUT_DIR"
ARCHIVE_PATH="$OUTPUT_DIR/${BUNDLE_NAME}.tar.gz"
tar -C "$STAGE_DIR" -czf "$ARCHIVE_PATH" "$BUNDLE_NAME"
echo "Created $ARCHIVE_PATH"
