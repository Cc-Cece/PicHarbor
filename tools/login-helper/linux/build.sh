#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
OUT_DIR="${1:-$SCRIPT_DIR/dist}"
OUT_BIN="$OUT_DIR/picharbor-login-helper"

mkdir -p "$OUT_DIR"

WEBKIT_PKG=""
if pkg-config --exists webkit2gtk-4.1; then
  WEBKIT_PKG="webkit2gtk-4.1"
elif pkg-config --exists webkit2gtk-4.0; then
  WEBKIT_PKG="webkit2gtk-4.0"
else
  echo "Error: neither webkit2gtk-4.1 nor webkit2gtk-4.0 development package was found." >&2
  echo "Install libwebkit2gtk-4.1-dev (Ubuntu/Debian) or webkit2gtk4.1-devel (Fedora)." >&2
  exit 1
fi

echo "Building $OUT_BIN using $WEBKIT_PKG ..."
cc -std=c11 -Os -Wall -Wextra \
  "$SCRIPT_DIR/main.c" \
  $(pkg-config --cflags "$WEBKIT_PKG") \
  -o "$OUT_BIN" \
  $(pkg-config --libs "$WEBKIT_PKG") -lm

strip --strip-unneeded "$OUT_BIN"

BYTES=$(stat -c%s "$OUT_BIN")
KB=$(awk "BEGIN { printf \"%.1f\", $BYTES / 1024 }")
echo "Built: $OUT_BIN ($BYTES bytes / ${KB} KB)"
