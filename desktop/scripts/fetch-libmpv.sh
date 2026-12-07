#!/usr/bin/env bash
set -euo pipefail

# Downloads self-contained native libmpv binaries into desktop/MyTorrent.Desktop/native/<rid>/
# Usage: ./desktop/scripts/fetch-libmpv.sh [osx-arm64|osx-x64|win-x64]

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"
NATIVE_ROOT="$REPO_ROOT/desktop/MyTorrent.Desktop/native"

RID="${1:-}"
if [ -z "$RID" ]; then
  OS="$(uname -s)"
  ARCH="$(uname -m)"
  if [ "$OS" = "Darwin" ]; then
    if [ "$ARCH" = "arm64" ]; then RID="osx-arm64"; else RID="osx-x64"; fi
  elif [ "$OS" = "Linux" ]; then
    RID="linux-x64"
  else
    RID="win-x64"
  fi
fi

TARGET_DIR="$NATIVE_ROOT/$RID"
DARWIN_TAG="v0.7.3"

case "$RID" in
  osx-arm64|osx-x64)
    if [ -f "$TARGET_DIR/libmpv.dylib" ]; then
      echo "libmpv already present for $RID at $TARGET_DIR"
      exit 0
    fi
    DARWIN_ARCH="arm64"
    if [ "$RID" = "osx-x64" ]; then DARWIN_ARCH="amd64"; fi
    ARCHIVE="libmpv-libs_${DARWIN_TAG}_macos-${DARWIN_ARCH}-video-full.tar.gz"
    URL="https://github.com/media-kit/libmpv-darwin-build/releases/download/${DARWIN_TAG}/${ARCHIVE}"
    TMP_DIR="$(mktemp -d)"
    trap 'rm -rf "$TMP_DIR"' EXIT

    echo "Downloading self-contained macOS libmpv ($RID) from $URL..."
    curl -fsSL "$URL" -o "$TMP_DIR/$ARCHIVE"
    tar -xzf "$TMP_DIR/$ARCHIVE" -C "$TMP_DIR"
    EXTRACTED_DIR="$(find "$TMP_DIR" -maxdepth 1 -type d -name 'libmpv-libs_*' | head -n 1)"

    mkdir -p "$TARGET_DIR"
    cp -f "$EXTRACTED_DIR"/*.dylib "$TARGET_DIR/"

    # Ensure @loader_path is in LC_RPATH and ad-hoc sign for Apple Silicon / Gatekeeper local execution
    if command -v install_name_tool >/dev/null 2>&1; then
      for dylib in "$TARGET_DIR"/*.dylib; do
        chmod u+w "$dylib"
        install_name_tool -add_rpath "@loader_path" "$dylib" 2>/dev/null || true
      done
    fi
    if command -v codesign >/dev/null 2>&1; then
      for dylib in "$TARGET_DIR"/*.dylib; do
        codesign --force --sign - "$dylib" >/dev/null 2>&1 || true
      done
    fi
    echo "Ready: $TARGET_DIR/libmpv.dylib ($(ls -1 "$TARGET_DIR"/*.dylib | wc -l | tr -d ' ') dylibs)"
    ;;

  win-x64)
    if [ -f "$TARGET_DIR/libmpv-2.dll" ]; then
      echo "libmpv already present for $RID at $TARGET_DIR"
      exit 0
    fi
    if ! command -v 7z >/dev/null 2>&1 && ! command -v 7zz >/dev/null 2>&1; then
      echo "Error: 7z or 7zz is required to extract Windows libmpv archive." >&2
      exit 1
    fi
    SEVENZ="$(command -v 7z || command -v 7zz)"
    TMP_DIR="$(mktemp -d)"
    trap 'rm -rf "$TMP_DIR"' EXIT

    DL_URL="$(curl -fsSL "https://api.github.com/repos/shinchiro/mpv-winbuild-cmake/releases/latest" \
      | grep -oE 'https://github.com/shinchiro/mpv-winbuild-cmake/releases/download/[^"]+/mpv-dev-x86_64-[^"v][^"]+\.7z' \
      | head -n 1)"
    echo "Downloading Windows libmpv from $DL_URL..."
    curl -fsSL "$DL_URL" -o "$TMP_DIR/mpv-dev.7z"
    "$SEVENZ" e "$TMP_DIR/mpv-dev.7z" -o"$TMP_DIR/out" "libmpv-2.dll" -y >/dev/null
    mkdir -p "$TARGET_DIR"
    cp -f "$TMP_DIR/out/libmpv-2.dll" "$TARGET_DIR/libmpv-2.dll"
    echo "Ready: $TARGET_DIR/libmpv-2.dll"
    ;;

  linux-x64)
    echo "Linux uses system libmpv (install via: sudo apt install libmpv2 or libmpv-dev)."
    ;;

  *)
    echo "Unsupported RID: $RID (expected osx-arm64, osx-x64, win-x64, linux-x64)" >&2
    exit 1
    ;;
esac
