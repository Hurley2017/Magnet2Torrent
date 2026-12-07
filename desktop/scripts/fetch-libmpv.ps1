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

# Pinned build + SHA-256 digest of the shinchiro/mpv-winbuild-cmake archive (no `releases/latest`).
# To bump: pick a release, download the archive, run `Get-FileHash -Algorithm SHA256`, update all three values.
$MpvTag = "20261207"
$MpvAssetName = "mpv-dev-x86_64-20261207-git-afd386480c.7z"
$MpvSha256 = "b3a816437948ed2bd93400f671006004f6c87c900023a18a7678f43bd8b9d1f6"
$MpvUrl = "https://github.com/shinchiro/mpv-winbuild-cmake/releases/download/$MpvTag/$MpvAssetName"

$TempDir = Join-Path ([System.IO.Path]::GetTempPath()) ("mytorrent-mpv-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $TempDir | Out-Null

try {
    $ArchivePath = Join-Path $TempDir $MpvAssetName
    Write-Host "Downloading Windows libmpv from $MpvUrl..."
    Invoke-WebRequest -Uri $MpvUrl -OutFile $ArchivePath

    $ActualSha256 = (Get-FileHash -Algorithm SHA256 -Path $ArchivePath).Hash.ToLowerInvariant()
    if ($ActualSha256 -ne $MpvSha256) {
        throw "SHA-256 mismatch for $MpvAssetName. Expected $MpvSha256 but got $ActualSha256."
    }

    $SevenZip = Get-Command 7z -ErrorAction SilentlyContinue
    if (-not $SevenZip) {
        $Candidate = "C:\Program Files\7-Zip\7z.exe"
        if (Test-Path $Candidate) { $SevenZip = $Candidate }
    }
    if (-not $SevenZip) {
        throw "7z.exe is required to extract $MpvAssetName. Install 7-Zip or run on a GitHub Actions windows-latest runner."
    }

    $OutDir = Join-Path $TempDir "extracted"
    New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
    & $SevenZip e $ArchivePath "-o$OutDir" "libmpv-2.dll" -y | Out-Null

    $ExtractedDll = Join-Path $OutDir "libmpv-2.dll"
    if (-not (Test-Path $ExtractedDll)) {
        throw "libmpv-2.dll not found inside $MpvAssetName"
    }

    New-Item -ItemType Directory -Force -Path $TargetDir | Out-Null
    Copy-Item -Force $ExtractedDll $TargetDll
    Write-Host "Ready: $TargetDll"
}
finally {
    Remove-Item -Recurse -Force $TempDir -ErrorAction SilentlyContinue
}
