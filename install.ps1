# MyTorrent Windows Native App Installer Launcher (PowerShell iex)
# Downloads and runs the latest official MyTorrent Windows x64 Setup (.exe)
# Usage: irm https://raw.githubusercontent.com/Hurley2017/Magnet2Torrent/main/install.ps1 | iex

$ErrorActionPreference = 'Stop'

try {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
} catch {
    # Ignore if platform defaults already enforce TLS 1.2+
}

$InstallerUrl = 'https://github.com/Hurley2017/Magnet2Torrent/releases/latest/download/MyTorrent-Setup-win-x64.exe'
$TempSetup = Join-Path ([System.IO.Path]::GetTempPath()) 'MyTorrent-Setup-win-x64.exe'

Write-Host ''
Write-Host '  ==================================================================' -ForegroundColor Red
Write-Host '                    MyTorrent Windows Installer                     ' -ForegroundColor White
Write-Host '  ==================================================================' -ForegroundColor Red
Write-Host '  [!] ADVISORY: Intended strictly for legal, open-source, and' -ForegroundColor Yellow
Write-Host '      public-domain P2P file distribution. Do NOT use for piracy.' -ForegroundColor Yellow
Write-Host ''

# Clean up any legacy pre-rename shortcuts/folders if present
$desktopDir = [Environment]::GetFolderPath('Desktop')
foreach ($oldShortcut in @('Magnet2Torrent.lnk', 'Magnet2Torrent CLI.lnk')) {
    $p = Join-Path $desktopDir $oldShortcut
    if (Test-Path $p) {
        Remove-Item -Path $p -Force -ErrorAction SilentlyContinue
    }
}
foreach ($oldDir in @(
    (Join-Path $env:LOCALAPPDATA 'Programs\Magnet2Torrent'),
    (Join-Path $env:LOCALAPPDATA 'Magnet2Torrent\app'),
    (Join-Path $env:LOCALAPPDATA 'Magnet2Torrent\bin')
)) {
    if (Test-Path $oldDir) {
        Remove-Item -Path $oldDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host '[*] Downloading MyTorrent-Setup-win-x64.exe from GitHub Releases...' -ForegroundColor Cyan
Invoke-WebRequest -Uri $InstallerUrl -OutFile $TempSetup -UseBasicParsing

if (-not (Test-Path $TempSetup)) {
    throw 'Failed to download MyTorrent-Setup-win-x64.exe.'
}

Write-Host '[*] Launching Windows Setup Wizard...' -ForegroundColor Green
Start-Process -FilePath $TempSetup -Wait
Write-Host '[+] Installer finished.' -ForegroundColor Green
