param(
    [string]$Rid = "win-x64"
)

$ErrorActionPreference = "Stop"

$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..")
$TargetDir = Join-Path $RepoRoot "desktop\MyTorrent.Desktop\native\$Rid"
$TargetDll = Join-Path $TargetDir "libmpv-2.dll"

if (Test-Path $TargetDll) {
    Write-Host "libmpv already present at $TargetDll"
    exit 0
}

$Release = Invoke-RestMethod -Uri "https://api.github.com/repos/shinchiro/mpv-winbuild-cmake/releases/latest"
$Asset = $Release.assets | Where-Object { $_.name -match '^mpv-dev-x86_64-[0-9].*\.7z$' } | Select-Object -First 1
if (-not $Asset) {
    throw "Could not locate mpv-dev-x86_64 .7z asset in shinchiro/mpv-winbuild-cmake latest release."
}

$TempDir = Join-Path ([System.IO.Path]::GetTempPath()) ("mytorrent-mpv-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $TempDir | Out-Null

try {
    $ArchivePath = Join-Path $TempDir $Asset.name
    Write-Host "Downloading Windows libmpv from $($Asset.browser_download_url)..."
    Invoke-WebRequest -Uri $Asset.browser_download_url -OutFile $ArchivePath

    $SevenZip = Get-Command 7z -ErrorAction SilentlyContinue
    if (-not $SevenZip) {
        $Candidate = "C:\Program Files\7-Zip\7z.exe"
        if (Test-Path $Candidate) { $SevenZip = $Candidate }
    }
    if (-not $SevenZip) {
        throw "7z.exe is required to extract $($Asset.name). Install 7-Zip or run on a GitHub Actions windows-latest runner."
    }

    $OutDir = Join-Path $TempDir "extracted"
    New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
    & $SevenZip e $ArchivePath "-o$OutDir" "libmpv-2.dll" -y | Out-Null

    $ExtractedDll = Join-Path $OutDir "libmpv-2.dll"
    if (-not (Test-Path $ExtractedDll)) {
        throw "libmpv-2.dll not found inside $($Asset.name)"
    }

    New-Item -ItemType Directory -Force -Path $TargetDir | Out-Null
    Copy-Item -Force $ExtractedDll $TargetDll
    Write-Host "Ready: $TargetDll"
}
finally {
    Remove-Item -Recurse -Force $TempDir -ErrorAction SilentlyContinue
}
