# Magnet2Torrent Windows Native App Installer Launcher (PowerShell iex)
# Downloads and runs the official Magnet2Torrent v2.0.0 Windows Setup (.exe)
# Usage: irm https://raw.githubusercontent.com/Hurley2017/Magnet2Torrent/main/install.ps1 | iex

$ErrorActionPreference = 'Stop'

try {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
} catch {
    # Ignore if platform defaults already enforce TLS 1.2+
}

$InstallerUrl = 'https://github.com/Hurley2017/Magnet2Torrent/releases/download/v2.0.0/Magnet2Torrent-Setup-2.0.0.exe'
$TempSetup = Join-Path ([System.IO.Path]::GetTempPath()) 'Magnet2Torrent-Setup-2.0.0.exe'

Write-Host ''
Write-Host '  ==================================================================' -ForegroundColor Red
Write-Host '                 Magnet2Torrent Windows Installer                   ' -ForegroundColor White
Write-Host '  ==================================================================' -ForegroundColor Red
Write-Host '  [!] ADVISORY: Intended strictly for legal, open-source, and' -ForegroundColor Yellow
Write-Host '      public-domain P2P file distribution. Do NOT use for piracy.' -ForegroundColor Yellow
Write-Host ''

# Clean up any legacy CLI shortcuts/folders if present
$legacyDesk = Join-Path ([Environment]::GetFolderPath('Desktop')) 'Magnet2Torrent CLI.lnk'
if (Test-Path $legacyDesk) {
    Remove-Item -Path $legacyDesk -Force -ErrorAction SilentlyContinue
}
$legacyApp = Join-Path $env:LOCALAPPDATA 'Magnet2Torrent\app'
if (Test-Path $legacyApp) {
    Remove-Item -Path $legacyApp -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host '[*] Downloading Magnet2Torrent-Setup-2.0.0.exe from GitHub Releases...' -ForegroundColor Cyan
Invoke-WebRequest -Uri $InstallerUrl -OutFile $TempSetup -UseBasicParsing

if (-not (Test-Path $TempSetup)) {
    throw 'Failed to download Magnet2Torrent-Setup-2.0.0.exe.'
}

Write-Host '[*] Launching Windows Setup Wizard...' -ForegroundColor Green
Start-Process -FilePath $TempSetup -Wait
Write-Host '[+] Installer finished.' -ForegroundColor Green
