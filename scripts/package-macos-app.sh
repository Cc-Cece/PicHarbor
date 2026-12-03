#!/usr/bin/env bash
set -euo pipefail

# Wraps a published PicHarbor.Server true single-file macOS binary into a
# double-clickable PicHarbor.app bundle with ad-hoc codesigning (codesign -s -).
# The single-file binary already embeds every companion component, so the
# bundle only carries the binary, a small launcher, Info.plist, and the icon.
#
# Usage:
#   ./scripts/package-macos-app.sh --rid osx-arm64 --version 2.8.0-alpha4 \
#     --binary artifacts/release/PicHarbor.Server-osx-arm64 \
#     [--output-dir artifacts/release]

RID="osx-arm64"
VERSION=""
BINARY=""
OUTPUT_DIR="artifacts/release"

while [[ $# -gt 0 ]]; do
  case "$1" in
    --rid) RID="$2"; shift 2 ;;
    --version) VERSION="$2"; shift 2 ;;
    --binary) BINARY="$2"; shift 2 ;;
    --output-dir) OUTPUT_DIR="$2"; shift 2 ;;
    *) echo "Unknown argument: $1" >&2; exit 2 ;;
  esac
done

if [[ "$RID" != "osx-arm64" && "$RID" != "osx-x64" ]]; then
  echo "Error: --rid must be osx-arm64 or osx-x64 (got '$RID')." >&2
  exit 2
fi
if [[ -z "$VERSION" ]]; then
  echo "Error: --version is required." >&2
  exit 2
fi

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
BINARY="${BINARY:-$REPO_ROOT/artifacts/release/PicHarbor.Server-$RID}"
OUTPUT_DIR="$REPO_ROOT/$OUTPUT_DIR"

if [[ ! -f "$BINARY" ]]; then
  echo "Error: single-file binary not found at $BINARY" >&2
  exit 1
fi

STAGE_DIR="$OUTPUT_DIR/stage-$RID"
APP_DIR="$STAGE_DIR/PicHarbor.app"
CONTENTS_DIR="$APP_DIR/Contents"
MACOS_DIR="$CONTENTS_DIR/MacOS"
RESOURCES_DIR="$CONTENTS_DIR/Resources"

rm -rf "$STAGE_DIR"
mkdir -p "$MACOS_DIR" "$RESOURCES_DIR"

cp "$BINARY" "$MACOS_DIR/PicHarbor.Server"
chmod +x "$MACOS_DIR/PicHarbor.Server"

# Launcher: if an instance is already running, prompt with a native macOS dialog
# (matching the 4 options of ServerInstanceMenu: Open / Restart / Stop / Cancel,
# falling back to silently opening the management page if no GUI session exists);
# otherwise start the server (its headed detection opens the browser itself).
cat > "$MACOS_DIR/picharbor-launcher" <<'EOF'
#!/usr/bin/env bash
APP_MACOS_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
SERVER="$APP_MACOS_DIR/PicHarbor.Server"
PORT_ARGS=()
if [[ -n "${PICHARBOR_PORT:-}" ]]; then
  PORT_ARGS=(--port "$PICHARBOR_PORT")
fi
if STATUS_LINE="$("$SERVER" --status "${PORT_ARGS[@]}" 2>/dev/null)"; then
  URL=""
  if [[ "$STATUS_LINE" =~ URL[[:space:]]+([^,[:space:]]+) ]]; then
    URL="${BASH_REMATCH[1]}"
  fi
  URL="${URL:-http://127.0.0.1:${PICHARBOR_PORT:-5080}/}"
  URL="${URL/0.0.0.0/127.0.0.1}"
  # If initial setup wizard is not yet completed, open the wizard directly.
  if [[ "$STATUS_LINE" == *"[setup-required]"* ]]; then
    open "$URL" || true
    exit 0
  fi
  PID_TEXT=""
  if [[ "$STATUS_LINE" =~ PID[[:space:]]+([0-9]+) ]]; then
    PID_TEXT="PID: ${BASH_REMATCH[1]}"
  fi
  PROMPT="PicHarbor Server 已在运行"
  if [[ -n "$PID_TEXT" ]]; then
    PROMPT="${PROMPT} (${PID_TEXT})"
  fi
  PROMPT="${PROMPT}
地址: ${URL}
请选择操作："

  # Note: AppleScript display dialog allows at most 3 buttons; choose from list
  # provides all 4 choices natively (Open default, Restart, Stop, Cancel).
  if CHOICE="$(osascript - "$PROMPT" <<'APPLESCRIPT' 2>/dev/null
on run argv
  set promptText to item 1 of argv
  set chosen to choose from list {"打开管理页面", "重启服务", "停止服务"} with title "PicHarbor Server 已在运行" with prompt promptText default items {"打开管理页面"} OK button name "确定" cancel button name "取消"
  if chosen is false then
    return "CANCEL"
  end if
  return item 1 of chosen
end run
APPLESCRIPT
)"; then
    case "$CHOICE" in
      "打开管理页面")
        open "$URL" || true
        ;;
      "重启服务")
        "$SERVER" --restart "${PORT_ARGS[@]}" >/dev/null 2>&1 || true
        ;;
      "停止服务")
        "$SERVER" --stop "${PORT_ARGS[@]}" >/dev/null 2>&1 || true
        ;;
      "CANCEL"|"")
        ;;
    esac
  else
    open "$URL" || true
  fi
  exit 0
fi
exec "$SERVER" "${PORT_ARGS[@]}"
EOF
chmod +x "$MACOS_DIR/picharbor-launcher"

# Icon: build AppIcon.icns from the padded macOS master PNG. The Gui .ico
# artwork is full-bleed; macOS icons inset artwork to 824 of 1024 (80.5%)
# with a 100px transparent margin, so the full-bleed source rendered
# visibly larger than neighboring apps. PicHarbor-mac-1024.png carries the
# artwork on that grid. Fall back to the .ico extraction if it is missing.
# iconutil/sips exist on macOS runners; elsewhere the bundle ships icon-less
# (structure tests only) and the warning makes the gap visible.
ICO_PATH="$REPO_ROOT/src/PicHarbor.Gui/Assets/PicHarbor.ico"
MAC_ICON_MASTER="$REPO_ROOT/src/PicHarbor.Gui/Assets/PicHarbor-mac-1024.png"
if command -v iconutil >/dev/null 2>&1 && command -v sips >/dev/null 2>&1 && [[ -f "$MAC_ICON_MASTER" ]]; then
  ICONSET_DIR="$STAGE_DIR/AppIcon.iconset"
  mkdir -p "$ICONSET_DIR"
  for size in 16 32 64 128 256 512; do
    sips -z "$size" "$size" "$MAC_ICON_MASTER" --out "$ICONSET_DIR/icon_${size}x${size}.png" >/dev/null
  done
  sips -z 512 512 "$MAC_ICON_MASTER" --out "$ICONSET_DIR/icon_256x256@2x.png" >/dev/null
  sips -z 1024 1024 "$MAC_ICON_MASTER" --out "$ICONSET_DIR/icon_512x512@2x.png" >/dev/null
  iconutil -c icns "$ICONSET_DIR" -o "$RESOURCES_DIR/AppIcon.icns"
  rm -rf "$ICONSET_DIR"
elif command -v iconutil >/dev/null 2>&1 && command -v sips >/dev/null 2>&1 && [[ -f "$ICO_PATH" ]]; then
  ICONSET_DIR="$STAGE_DIR/AppIcon.iconset"
  mkdir -p "$ICONSET_DIR"
  python3 - "$ICO_PATH" "$STAGE_DIR/icon-256.png" <<'PYEOF'
import struct, sys
data = open(sys.argv[1], 'rb').read()
count = struct.unpack('<H', data[4:6])[0]
best = None
for i in range(count):
    w, h, _, _, _, _, size, off = struct.unpack('<BBBBHHII', data[6 + i * 16:22 + i * 16])
    if best is None or size > best[0]:
        best = (size, off)
open(sys.argv[2], 'wb').write(data[best[1]:best[1] + best[0]])
PYEOF
  for size in 16 32 64 128 256 512; do
    sips -z "$size" "$size" "$STAGE_DIR/icon-256.png" --out "$ICONSET_DIR/icon_${size}x${size}.png" >/dev/null
  done
  sips -z 512 512 "$STAGE_DIR/icon-256.png" --out "$ICONSET_DIR/icon_256x256@2x.png" >/dev/null
  iconutil -c icns "$ICONSET_DIR" -o "$RESOURCES_DIR/AppIcon.icns"
  rm -rf "$ICONSET_DIR" "$STAGE_DIR/icon-256.png"
else
  echo "Warning: iconutil/sips or PicHarbor.ico unavailable; bundling without an icon." >&2
fi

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
  <key>CFBundleIconFile</key>
  <string>AppIcon</string>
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
  <key>CFBundleSupportedPlatforms</key>
  <array>
    <string>MacOSX</string>
  </array>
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
if command -v hdiutil >/dev/null 2>&1; then
  # DMG with a drag-to-Applications layout: the Mac-native install gesture.
  # Two-step build (explicit-size RW image, then UDZO convert): one-step
  # `hdiutil create -srcfolder` fails with "No space left on device" on
  # macos-latest arm64 runners despite ample free disk.
  ARCHIVE_PATH="$OUTPUT_DIR/PicHarbor-${VERSION}-${RID}.dmg"
  TMP_DMG="$STAGE_DIR/tmp.dmg"
  MNT_DIR="$STAGE_DIR/mnt"
  mkdir -p "$MNT_DIR"
  APP_MB="$(du -sm "$APP_DIR" | cut -f1)"
  SIZE_MB=$((APP_MB + 128))
  hdiutil create -size "${SIZE_MB}m" -fs HFS+ -volname "PicHarbor ${VERSION}" -ov "$TMP_DMG" >/dev/null
  hdiutil attach "$TMP_DMG" -mountpoint "$MNT_DIR" -nobrowse >/dev/null
  ditto "$APP_DIR" "$MNT_DIR/PicHarbor.app"
  ln -s /Applications "$MNT_DIR/Applications"
  hdiutil detach "$MNT_DIR" >/dev/null
  hdiutil convert "$TMP_DMG" -format UDZO -o "$ARCHIVE_PATH" >/dev/null
  rm -f "$TMP_DMG"
else
  echo "Warning: hdiutil not found on this host; falling back to tar.gz (run on macOS for the DMG)." >&2
  ARCHIVE_PATH="$OUTPUT_DIR/PicHarbor-${VERSION}-${RID}.app.tar.gz"
  tar -C "$STAGE_DIR" -czf "$ARCHIVE_PATH" "PicHarbor.app"
fi
if command -v shasum >/dev/null 2>&1; then
  (cd "$OUTPUT_DIR" && shasum -a 256 "$(basename "$ARCHIVE_PATH")" > "$(basename "$ARCHIVE_PATH").sha256")
else
  (cd "$OUTPUT_DIR" && sha256sum "$(basename "$ARCHIVE_PATH")" > "$(basename "$ARCHIVE_PATH").sha256")
fi
rm -rf "$STAGE_DIR"
echo "Created $ARCHIVE_PATH"
