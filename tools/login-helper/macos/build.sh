#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
OUT_DIR="${1:-$SCRIPT_DIR/dist}"
APP_NAME="PicHarborLoginHelper"
APP_DIR="$OUT_DIR/$APP_NAME.app"
MACOS_DIR="$APP_DIR/Contents/MacOS"
BIN_PATH="$MACOS_DIR/$APP_NAME"

rm -rf "$APP_DIR"
mkdir -p "$MACOS_DIR"

echo "Building $APP_DIR ..."
# Universal binary (arm64 + x86_64): one zip serves Apple Silicon and Intel
# Macs. Explicit deployment targets keep the helper runnable on macOS 11+
# instead of inheriting the build runner's OS version.
for arch in arm64 x86_64; do
  swiftc \
    -O \
    -whole-module-optimization \
    -target "${arch}-apple-macosx11.0" \
    "$SCRIPT_DIR/main.swift" \
    -framework Cocoa \
    -framework WebKit \
    -framework Network \
    -o "$OUT_DIR/$APP_NAME.$arch"
done
lipo -create "$OUT_DIR/$APP_NAME.arm64" "$OUT_DIR/$APP_NAME.x86_64" -output "$BIN_PATH"
rm -f "$OUT_DIR/$APP_NAME.arm64" "$OUT_DIR/$APP_NAME.x86_64"
ARCHS="$(lipo -archs "$BIN_PATH")"
echo "Universal architectures: $ARCHS"
case "$ARCHS" in
  *arm64*x86_64*|*x86_64*arm64*) ;;
  *) echo "ERROR: expected a universal arm64 + x86_64 binary, got: $ARCHS" >&2; exit 1 ;;
esac

strip -x "$BIN_PATH"
cp "$SCRIPT_DIR/Info.plist" "$APP_DIR/Contents/Info.plist"

# Icon: same padded macOS master as the Server .app (824-of-1024 grid), so
# the helper sits at the same visual size as neighboring apps.
MAC_ICON_MASTER="$SCRIPT_DIR/../../../src/PicHarbor.Gui/Assets/PicHarbor-mac-1024.png"
if command -v iconutil >/dev/null 2>&1 && command -v sips >/dev/null 2>&1 && [[ -f "$MAC_ICON_MASTER" ]]; then
  mkdir -p "$APP_DIR/Contents/Resources"
  ICONSET_DIR="$OUT_DIR/AppIcon.iconset"
  mkdir -p "$ICONSET_DIR"
  for size in 16 32 64 128 256 512; do
    sips -z "$size" "$size" "$MAC_ICON_MASTER" --out "$ICONSET_DIR/icon_${size}x${size}.png" >/dev/null
  done
  sips -z 512 512 "$MAC_ICON_MASTER" --out "$ICONSET_DIR/icon_256x256@2x.png" >/dev/null
  sips -z 1024 1024 "$MAC_ICON_MASTER" --out "$ICONSET_DIR/icon_512x512@2x.png" >/dev/null
  iconutil -c icns "$ICONSET_DIR" -o "$APP_DIR/Contents/Resources/AppIcon.icns"
  rm -rf "$ICONSET_DIR"
else
  echo "Warning: iconutil/sips or mac icon master unavailable; bundling without an icon." >&2
fi

# Ad-hoc codesign (matches project macOS distribution convention)
codesign --force --deep --sign - "$APP_DIR"

# Ship as a DMG (same install gesture as the Server .app): open, drag to
# Applications, run; delete the app afterwards to uninstall. Two-step
# build with an explicit-size RW image, then UDZO convert.
DMG_PATH="$OUT_DIR/PicHarborLoginHelper-macos.dmg"
TMP_DMG="$OUT_DIR/tmp-helper.dmg"
MNT_DIR="$OUT_DIR/mnt"
mkdir -p "$MNT_DIR"
APP_MB="$(du -sm "$APP_DIR" | cut -f1)"
SIZE_MB=$((APP_MB + 32))
rm -f "$DMG_PATH" "$TMP_DMG"
hdiutil create -size "${SIZE_MB}m" -fs HFS+ -volname "PicHarbor Login Helper" -ov "$TMP_DMG" >/dev/null
hdiutil attach "$TMP_DMG" -mountpoint "$MNT_DIR" -nobrowse >/dev/null
ditto "$APP_DIR" "$MNT_DIR/PicHarborLoginHelper.app"
ln -s /Applications "$MNT_DIR/Applications"
hdiutil detach "$MNT_DIR" >/dev/null
hdiutil convert "$TMP_DMG" -format UDZO -o "$DMG_PATH" >/dev/null
rm -f "$TMP_DMG"
test -f "$DMG_PATH"

BIN_BYTES=$(stat -f%z "$BIN_PATH")
APP_KB=$(du -sk "$APP_DIR" | awk '{print $1}')
DMG_BYTES=$(stat -f%z "$DMG_PATH")
echo "Built binary: $BIN_PATH ($BIN_BYTES bytes)"
echo "Built app bundle: $APP_DIR (${APP_KB} KB)"
echo "Built DMG: $DMG_PATH ($DMG_BYTES bytes)"
