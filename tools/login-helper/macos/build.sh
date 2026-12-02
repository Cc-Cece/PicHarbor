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
swiftc \
  -O \
  -whole-module-optimization \
  "$SCRIPT_DIR/main.swift" \
  -framework Cocoa \
  -framework WebKit \
  -framework Network \
  -o "$BIN_PATH"

strip -x "$BIN_PATH"
cp "$SCRIPT_DIR/Info.plist" "$APP_DIR/Contents/Info.plist"

# Ad-hoc codesign (matches project macOS distribution convention)
codesign --force --deep --sign - "$APP_DIR"

BIN_BYTES=$(stat -f%z "$BIN_PATH")
APP_KB=$(du -sk "$APP_DIR" | awk '{print $1}')
echo "Built binary: $BIN_PATH ($BIN_BYTES bytes)"
echo "Built app bundle: $APP_DIR (${APP_KB} KB)"
