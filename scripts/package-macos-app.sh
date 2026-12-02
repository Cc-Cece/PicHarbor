#!/usr/bin/env bash
set -euo pipefail

# Packages a published PicHarbor.Server macOS build (osx-arm64 or osx-x64)
# into a launchable PicHarbor.app bundle with ad-hoc codesigning (codesign -s -).
#
# Usage:
#   ./scripts/package-macos-app.sh --rid osx-arm64 --version 1.0.0 \
#     [--publish-dir artifacts/server/osx-arm64] [--output-dir artifacts/packages]

RID="osx-arm64"
VERSION="1.0.0"
PUBLISH_DIR=""
OUTPUT_DIR="artifacts/packages"

while [[ $# -gt 0 ]]; do
  case "$1" in
    --rid) RID="$2"; shift 2 ;;
    --version) VERSION="$2"; shift 2 ;;
    --publish-dir) PUBLISH_DIR="$2"; shift 2 ;;
    --output-dir) OUTPUT_DIR="$2"; shift 2 ;;
    *) echo "Unknown argument: $1" >&2; exit 2 ;;
  esac
done

if [[ "$RID" != "osx-arm64" && "$RID" != "osx-x64" ]]; then
  echo "Error: --rid must be osx-arm64 or osx-x64 (got '$RID')." >&2
  exit 2
fi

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

STAGE_DIR="$OUTPUT_DIR/stage-$RID"
APP_DIR="$STAGE_DIR/PicHarbor.app"
CONTENTS_DIR="$APP_DIR/Contents"
MACOS_DIR="$CONTENTS_DIR/MacOS"
RESOURCES_DIR="$CONTENTS_DIR/Resources"

rm -rf "$STAGE_DIR"
mkdir -p "$MACOS_DIR" "$RESOURCES_DIR"

cp -R "$PUBLISH_DIR"/. "$MACOS_DIR/"
chmod +x "$MACOS_DIR/PicHarbor.Server"

# Fetch & verify pinned native media libraries (libheif, libde265, ffmpeg) and standalone Python runtime.
python3 "$REPO_ROOT/tools/fetch_native_deps.py" --rid "$RID" --output "$REPO_ROOT/native"
python3 "$REPO_ROOT/tools/fetch_python_runtime.py" --rid "$RID" \
  --manifest "$REPO_ROOT/python-runtime.manifest.json" \
  --output "$REPO_ROOT/runtimes"

mkdir -p "$MACOS_DIR/native/$RID"
cp -R "$REPO_ROOT/native/$RID"/. "$MACOS_DIR/native/$RID/"
chmod +x "$MACOS_DIR/native/$RID/ffmpeg"

mkdir -p "$MACOS_DIR/runtimes/$RID"
cp -R "$REPO_ROOT/runtimes/$RID"/. "$MACOS_DIR/runtimes/$RID/"
chmod +x "$MACOS_DIR/runtimes/$RID/python/bin/python3"

if [[ -f "$REPO_ROOT/THIRD_PARTY_NOTICES.md" ]]; then
  cp "$REPO_ROOT/THIRD_PARTY_NOTICES.md" "$RESOURCES_DIR/THIRD_PARTY_NOTICES.md"
fi

cat > "$MACOS_DIR/picharbor-launcher" <<'EOF'
#!/usr/bin/env bash
set -euo pipefail
APP_MACOS_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PORT="${PICHARBOR_PORT:-5080}"
export PicHarbor__BindMode="${PicHarbor__BindMode:-local}"
export PicHarbor__Port="$PORT"

"$APP_MACOS_DIR/PicHarbor.Server" &
SERVER_PID=$!

for _ in $(seq 1 40); do
  if curl -fsS "http://127.0.0.1:${PORT}/api/health" >/dev/null 2>&1; then
    open "http://127.0.0.1:${PORT}/" || true
    break
  fi
  sleep 0.25
done

wait "$SERVER_PID"
EOF
chmod +x "$MACOS_DIR/picharbor-launcher"

cat > "$CONTENTS_DIR/Info.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleDevelopmentRegion</key>
  <string>en</string>
  <key>CFBundleDisplayName</key>
  <string>PicHarbor</string>
  <key>CFBundleExecutable</key>
  <string>picharbor-launcher</string>
  <key>CFBundleIdentifier</key>
  <string>app.picharbor.desktop</string>
  <key>CFBundleInfoDictionaryVersion</key>
  <string>6.0</string>
  <key>CFBundleName</key>
  <string>PicHarbor</string>
  <key>CFBundlePackageType</key>
  <string>APPL</string>
  <key>CFBundleShortVersionString</key>
  <string>${VERSION}</string>
  <key>CFBundleVersion</key>
  <string>${VERSION}</string>
  <key>LSMinimumSystemVersion</key>
  <string>12.0</string>
  <key>NSHighResolutionCapable</key>
  <true/>
</dict>
</plist>
EOF

if command -v codesign >/dev/null 2>&1; then
  echo "Applying ad-hoc signature (codesign -s -) to $APP_DIR ..."
  codesign --force --deep --sign - "$APP_DIR"
else
  echo "Warning: codesign not found on this host; skipping ad-hoc signing (run on macOS before distribution)." >&2
fi

mkdir -p "$OUTPUT_DIR"
ARCHIVE_PATH="$OUTPUT_DIR/PicHarbor-${VERSION}-${RID}.tar.gz"
tar -C "$STAGE_DIR" -czf "$ARCHIVE_PATH" "PicHarbor.app"
echo "Created $ARCHIVE_PATH"
