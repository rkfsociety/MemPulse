param(
    [string]$Version = '1.0.0',
    [string]$Tag = 'v0.1.2'
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$feedDir = Join-Path $root '.nuget-local'
New-Item -ItemType Directory -Path $feedDir -Force | Out-Null

$packageName = "PCPulse.Contracts.$Version.nupkg"
$packagePath = Join-Path $feedDir $packageName
$shaPath = "$packagePath.sha256"

$baseUrl = "https://github.com/rkfsociety/PCPulse/releases/download/$Tag"
$packageUrl = "$baseUrl/$packageName"
$pinned = '340e85e56fd8090155646d4ab5567278d0d62947697d97ce992e578d8c9abb2d'
$usePin = $Tag -eq 'v0.1.2' -and $Version -eq '1.0.0'

function Test-PackageChecksum([string]$pkg, [string]$shaFile) {
    if (!(Test-Path $pkg) -or !(Test-Path $shaFile)) { return $false }
    $expectedLine = (Get-Content $shaFile -Raw).Trim()
    if ($expectedLine -notmatch '^([a-fA-F0-9]{64})\b') { return $false }
    $expected = $Matches[1].ToLowerInvariant()
    if ($usePin -and $expected -ne $pinned) { return $false }
    $actual = (Get-FileHash $pkg -Algorithm SHA256).Hash.ToLowerInvariant()
    return $actual -eq $expected
}

if (Test-PackageChecksum $packagePath $shaPath) {
    Write-Host "PCPulse.Contracts $Version already cached and verified in .nuget-local."
    exit 0
}

Write-Host "Downloading $packageUrl ..."
if ($usePin) {
    "$pinned  $packageName" | Set-Content $shaPath -Encoding ascii
} else {
    Invoke-WebRequest -Uri "$baseUrl/$packageName.sha256" -OutFile $shaPath
}
Invoke-WebRequest -Uri $packageUrl -OutFile $packagePath

if (-not (Test-PackageChecksum $packagePath $shaPath)) {
    Remove-Item $packagePath -Force -ErrorAction SilentlyContinue
    throw "SHA-256 verification failed for $packageName."
}

Write-Host "Verified $packageName in $feedDir."
