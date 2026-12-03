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

# Ad-hoc codesign (matches project macOS distribution convention)
codesign --force --deep --sign - "$APP_DIR"

# The Server bundle and the GitHub release fallback both ship the helper as a
# zip (a bare .app directory cannot be a release asset or a download).
# ditto preserves the bundle structure, permissions, and signature.
ZIP_PATH="$OUT_DIR/PicHarborLoginHelper-macos.zip"
rm -f "$ZIP_PATH"
ditto -c -k --keepParent "$APP_DIR" "$ZIP_PATH"

BIN_BYTES=$(stat -f%z "$BIN_PATH")
APP_KB=$(du -sk "$APP_DIR" | awk '{print $1}')
ZIP_BYTES=$(stat -f%z "$ZIP_PATH")
echo "Built binary: $BIN_PATH ($BIN_BYTES bytes)"
echo "Built app bundle: $APP_DIR (${APP_KB} KB)"
echo "Built zip: $ZIP_PATH ($ZIP_BYTES bytes)"
