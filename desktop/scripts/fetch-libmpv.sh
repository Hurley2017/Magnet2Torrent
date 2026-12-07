#!/usr/bin/env bash
set -euo pipefail

# Downloads self-contained native libmpv binaries into desktop/MyTorrent.Desktop/native/<rid>/
# Usage: ./desktop/scripts/fetch-libmpv.sh [osx-arm64|osx-x64|win-x64|linux-x64]
#
# All third-party archives are pinned to an exact release and verified against a SHA-256 digest.
# To bump a pin: download the new archive, run `shasum -a 256 <file>`, update the tag/name/digest below.
#
# linux-x64 stages the *system* libmpv2 (apt install libmpv2 patchelf) plus its non-core shared-library
# dependencies into native/linux-x64/ so the published tar.gz / AppImage do not require libmpv2 on the target.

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
DARWIN_SHA256_ARM64="9bb168ec908b4801f4231f411e3278a0aea644a2b03ce375c880d2813ab7f949"
DARWIN_SHA256_AMD64="a80df4079e8a15db2237993bd4787fdd87ecb1e3c36de5dd832f4e4385f77704"

WIN_MPV_TAG="20261207"
WIN_MPV_ASSET="mpv-dev-x86_64-20261207-git-afd386480c.7z"
WIN_MPV_SHA256="b3a816437948ed2bd93400f671006004f6c87c900023a18a7678f43bd8b9d1f6"

sha256_of() {
  if command -v sha256sum >/dev/null 2>&1; then
    sha256sum "$1" | awk '{print $1}'
  else
    shasum -a 256 "$1" | awk '{print $1}'
  fi
}

verify_sha256() {
  local file="$1" expected="$2" actual
  actual="$(sha256_of "$file")"
  if [ "$actual" != "$expected" ]; then
    echo "Error: SHA-256 mismatch for $(basename "$file"). Expected $expected but got $actual." >&2
    exit 1
  fi
}

case "$RID" in
  osx-arm64|osx-x64)
    if [ -f "$TARGET_DIR/libmpv.dylib" ]; then
      echo "libmpv already present for $RID at $TARGET_DIR"
      exit 0
    fi
    DARWIN_ARCH="arm64"
    DARWIN_SHA256="$DARWIN_SHA256_ARM64"
    if [ "$RID" = "osx-x64" ]; then DARWIN_ARCH="amd64"; DARWIN_SHA256="$DARWIN_SHA256_AMD64"; fi
    ARCHIVE="libmpv-libs_${DARWIN_TAG}_macos-${DARWIN_ARCH}-video-full.tar.gz"
    URL="https://github.com/media-kit/libmpv-darwin-build/releases/download/${DARWIN_TAG}/${ARCHIVE}"
    TMP_DIR="$(mktemp -d)"
    trap 'rm -rf "$TMP_DIR"' EXIT

    echo "Downloading self-contained macOS libmpv ($RID) from $URL..."
    curl -fsSL "$URL" -o "$TMP_DIR/$ARCHIVE"
    verify_sha256 "$TMP_DIR/$ARCHIVE" "$DARWIN_SHA256"
    tar -xzf "$TMP_DIR/$ARCHIVE" -C "$TMP_DIR"
    EXTRACTED_DIR="$(find "$TMP_DIR" -maxdepth 1 -type d -name 'libmpv-libs_*' | head -n 1)"

    mkdir -p "$TARGET_DIR"
    cp -f "$EXTRACTED_DIR"/*.dylib "$TARGET_DIR/"

    # Ensure @loader_path is in LC_RPATH and ad-hoc sign for Apple Silicon local execution.
    # NOTE: ad-hoc signing is NOT notarization; distributed .dmg builds will show a Gatekeeper warning
    # (right-click > Open, or `xattr -dr com.apple.quarantine MyTorrent.app`) until signed with a Developer ID.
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

    DL_URL="https://github.com/shinchiro/mpv-winbuild-cmake/releases/download/${WIN_MPV_TAG}/${WIN_MPV_ASSET}"
    echo "Downloading Windows libmpv from $DL_URL..."
    curl -fsSL "$DL_URL" -o "$TMP_DIR/mpv-dev.7z"
    verify_sha256 "$TMP_DIR/mpv-dev.7z" "$WIN_MPV_SHA256"
    "$SEVENZ" e "$TMP_DIR/mpv-dev.7z" -o"$TMP_DIR/out" "libmpv-2.dll" -y >/dev/null
    mkdir -p "$TARGET_DIR"
    cp -f "$TMP_DIR/out/libmpv-2.dll" "$TARGET_DIR/libmpv-2.dll"
    echo "Ready: $TARGET_DIR/libmpv-2.dll"
    ;;

  linux-x64)
    if [ -f "$TARGET_DIR/libmpv.so.2" ]; then
      echo "libmpv already present for $RID at $TARGET_DIR"
      exit 0
    fi
    if [ "$(uname -s)" != "Linux" ]; then
      echo "Error: linux-x64 libmpv can only be staged on a Linux host (needs apt-installed libmpv2)." >&2
      exit 1
    fi
    if ! command -v patchelf >/dev/null 2>&1; then
      echo "Error: patchelf is required (sudo apt install patchelf)." >&2
      exit 1
    fi

    SRC_LIB="$(ldconfig -p | awk '/libmpv\.so\.2 / && /x86-64/ {print $NF; exit}')"
    if [ -z "$SRC_LIB" ] || [ ! -f "$SRC_LIB" ]; then
      echo "Error: system libmpv.so.2 not found (sudo apt install libmpv2)." >&2
      exit 1
    fi
    SRC_LIB="$(readlink -f "$SRC_LIB")"

    # Libraries that must come from the host system (glibc, GPU/display stack, audio config, fonts).
    EXCLUDE_REGEX='^(linux-vdso|ld-linux.*|libc|libm|libdl|libpthread|librt|libutil|libresolv|libnsl|libgcc_s|libstdc\+\+|libGL|libGLX|libGLdispatch|libEGL|libOpenGL|libGLESv2|libX11|libX11-xcb|libXext|libXau|libXdmcp|libXrandr|libXrender|libXfixes|libXinerama|libXv|libXss|libXxf86vm|libxcb.*|libdrm.*|libgbm|libwayland-.*|libvdpau|libva.*|libasound|libfontconfig|libfreetype|libharfbuzz|libglib-2\.0|libgobject-2\.0|libgio-2\.0|libgmodule-2\.0|libselinux|libpcre.*|libz|libudev|libsystemd|libdbus-1)\.so'

    mkdir -p "$TARGET_DIR"
    declare -A SEEN=()
    queue=("$SRC_LIB")
    while [ "${#queue[@]}" -gt 0 ]; do
      lib="${queue[0]}"; queue=("${queue[@]:1}")
      [ -n "${SEEN[$lib]:-}" ] && continue
      SEEN[$lib]=1
      while read -r name _ dep _; do
        [ -n "$dep" ] && [ -f "$dep" ] || continue
        if [[ "$name" =~ $EXCLUDE_REGEX ]]; then continue; fi
        queue+=("$(readlink -f "$dep")")
      done < <(ldd "$lib" 2>/dev/null | grep '=>' || true)
    done

    for lib in "${!SEEN[@]}"; do
      if [ "$lib" = "$SRC_LIB" ]; then
        cp -fL "$lib" "$TARGET_DIR/libmpv.so.2"
      else
        # Preserve the SONAME-style name the dynamic linker looks up
        SONAME="$(patchelf --print-soname "$lib" 2>/dev/null || basename "$lib")"
        cp -fL "$lib" "$TARGET_DIR/$SONAME"
      fi
    done
    for f in "$TARGET_DIR"/*.so*; do
      chmod u+w "$f"
      patchelf --set-rpath '$ORIGIN' "$f"
    done
    echo "Ready: $TARGET_DIR/libmpv.so.2 ($(ls -1 "$TARGET_DIR" | wc -l | tr -d ' ') shared libraries)"
    ;;

  *)
    echo "Unsupported RID: $RID (expected osx-arm64, osx-x64, win-x64, linux-x64)" >&2
    exit 1
    ;;
esac
