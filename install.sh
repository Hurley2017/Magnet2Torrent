#!/usr/bin/env bash
# MyTorrent Cross-Platform Installer for macOS & Linux
# Usage: curl -fsSL https://raw.githubusercontent.com/Hurley2017/Magnet2Torrent/main/install.sh | bash
set -euo pipefail

REPO="Hurley2017/Magnet2Torrent"
APP_NAME="MyTorrent"
TMP_DIR="$(mktemp -d)"

cleanup() {
  if [ -n "${MOUNT_POINT:-}" ] && [ -d "$MOUNT_POINT" ]; then
    hdiutil detach "$MOUNT_POINT" -quiet >/dev/null 2>&1 || true
  fi
  rm -rf "$TMP_DIR"
}
trap cleanup EXIT

echo ""
echo "  =================================================================="
echo "                  MyTorrent Cross-Platform Installer                "
echo "  =================================================================="
echo "  [!] ADVISORY: Intended strictly for legal, open-source, and"
echo "      public-domain P2P file distribution. Do NOT use for piracy."
echo ""

OS="$(uname -s)"
ARCH="$(uname -m)"

case "$OS" in
  Darwin)
    case "$ARCH" in
      arm64|aarch64)
        ASSET="MyTorrent-osx-arm64.dmg"
        ;;
      x86_64|amd64)
        ASSET="MyTorrent-osx-x64.dmg"
        ;;
      *)
        echo "[!] Unsupported macOS architecture: $ARCH" >&2
        exit 1
        ;;
    esac

    URL="https://github.com/${REPO}/releases/latest/download/${ASSET}"
    DMG_PATH="${TMP_DIR}/${ASSET}"

    echo "[*] Downloading ${ASSET}..."
    curl -fL --progress-bar "$URL" -o "$DMG_PATH"

    MOUNT_POINT="${TMP_DIR}/mnt"
    mkdir -p "$MOUNT_POINT"
    echo "[*] Mounting disk image..."
    hdiutil attach "$DMG_PATH" -mountpoint "$MOUNT_POINT" -nobrowse -quiet

    TARGET_APP="/Applications/${APP_NAME}.app"
    if [ -w "/Applications" ]; then
      DEST_DIR="/Applications"
    else
      DEST_DIR="${HOME}/Applications"
      mkdir -p "$DEST_DIR"
      TARGET_APP="${DEST_DIR}/${APP_NAME}.app"
    fi

    echo "[*] Installing ${APP_NAME}.app to ${DEST_DIR}..."
    rm -rf "$TARGET_APP"
    cp -R "${MOUNT_POINT}/${APP_NAME}.app" "$DEST_DIR/"
    hdiutil detach "$MOUNT_POINT" -quiet || true
    unset MOUNT_POINT

    echo "[+] Installed ${TARGET_APP}."
    echo "    Launch via Spotlight or: open \"${TARGET_APP}\""
    ;;

  Linux)
    case "$ARCH" in
      x86_64|amd64)
        ASSET="MyTorrent-linux-x64.AppImage"
        ;;
      *)
        echo "[!] Unsupported Linux architecture for AppImage: $ARCH" >&2
        echo "    You can build from source with .NET 10: dotnet run --project desktop/MyTorrent.Desktop" >&2
        exit 1
        ;;
    esac

    URL="https://github.com/${REPO}/releases/latest/download/${ASSET}"
    BIN_DIR="${HOME}/.local/bin"
    APP_DIR="${HOME}/.local/share/applications"
    ICON_DIR="${HOME}/.local/share/icons/hicolor/256x256/apps"
    TARGET_BIN="${BIN_DIR}/mytorrent"

    mkdir -p "$BIN_DIR" "$APP_DIR" "$ICON_DIR"

    echo "[*] Downloading ${ASSET}..."
    curl -fL --progress-bar "$URL" -o "$TARGET_BIN"
    chmod +x "$TARGET_BIN"

    curl -fsSL "https://raw.githubusercontent.com/${REPO}/main/desktop/MyTorrent.Desktop/Assets/icon.png" \
      -o "${ICON_DIR}/mytorrent.png" || true

    cat <<EOF > "${APP_DIR}/mytorrent.desktop"
[Desktop Entry]
Type=Application
Name=MyTorrent
GenericName=BitTorrent Client & Media Streamer
Comment=Search public BitTorrent indexes, stream media directly, and manage downloads
Exec=${TARGET_BIN} %U
Icon=mytorrent
Terminal=false
Categories=Network;FileTransfer;P2P;AudioVideo;
MimeType=x-scheme-handler/magnet;application/x-bittorrent;
StartupNotify=true
StartupWMClass=MyTorrent
EOF

    if command -v update-desktop-database >/dev/null 2>&1; then
      update-desktop-database "$APP_DIR" >/dev/null 2>&1 || true
    fi
    if command -v xdg-mime >/dev/null 2>&1; then
      xdg-mime default mytorrent.desktop x-scheme-handler/magnet >/dev/null 2>&1 || true
      xdg-mime default mytorrent.desktop application/x-bittorrent >/dev/null 2>&1 || true
    fi

    echo "[+] Installed ${TARGET_BIN} and desktop entry."
    case ":${PATH}:" in
      *":${BIN_DIR}:"*) ;;
      *) echo "    Note: Add ${BIN_DIR} to your PATH to launch with 'mytorrent'." ;;
    esac
    ;;

  *)
    echo "[!] Unsupported OS: $OS (use install.ps1 on Windows)" >&2
    exit 1
    ;;
esac
