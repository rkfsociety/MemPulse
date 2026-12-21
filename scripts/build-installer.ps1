## Build installer for MemPulse
# Читаем версию из Directory.Build.props (единственный источник)
[xml]$props = Get-Content (Resolve-Path "$PSScriptRoot\..\src\Directory.Build.props") -Raw
$Version = $props.SelectSingleNode('//Version').InnerText.Trim()
Write-Host "Version extracted: [$Version]"

if (-not $Version -or $Version -notmatch '^\d+\.\d+\.\d+$') {
    throw "Invalid or missing version. Expected format X.Y.Z"
}

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$compiler = @(
    (Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Inno Setup 6\ISCC.exe'),
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $compiler) { throw 'Inno Setup compiler not found.' }

if (-not (Test-Path (Join-Path $root 'publish\MemPulse.exe')) -or -not (Test-Path (Join-Path $root 'publish\MemPulse.Helper.exe'))) {
    throw 'Publish win-x64 MemPulse.exe and MemPulse.Helper.exe to publish/ first.'
}

Push-Location (Join-Path $root 'installer')
try {
    & $compiler "/DAppVersion=$Version" 'MemPulse.iss'
    if ($LASTEXITCODE -ne 0) { throw "ISCC failed with code $LASTEXITCODE" }
} finally { Pop-Location }

$installer = Join-Path $root 'dist\\MemPulse-Setup-x64.exe'
if (-not (Test-Path $installer)) { throw 'Installer was not created.' }
Write-Host "Built $installer"
