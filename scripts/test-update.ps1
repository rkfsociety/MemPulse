param([Parameter(Mandatory)][string]$Product, [Parameter(Mandatory)][string]$Executable)
$ErrorActionPreference = 'Stop'
$root = Join-Path ([IO.Path]::GetTempPath()) ("pulse-update-test-" + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($root) | Out-Null
$target = Join-Path $root $Executable
$source = Join-Path $root 'source'
$transaction = Join-Path $root ('.' + $Product + '-update')
$script = Join-Path $PSScriptRoot 'apply-update.ps1'
try {
    [IO.Directory]::CreateDirectory($source) | Out-Null
    [IO.File]::Copy("$env:WINDIR\\System32\\where.exe", $target)
    [IO.File]::Copy("$env:WINDIR\\System32\\hostname.exe", (Join-Path $source $Executable))
    $original = (Get-FileHash -LiteralPath $target).Hash
    $manifest = Join-Path $root 'manifest.json'
    $hash = (Get-FileHash -LiteralPath (Join-Path $source $Executable)).Hash
    [IO.File]::WriteAllText($manifest, (ConvertTo-Json -InputObject @(@{Path=$Executable; Sha256=$hash})), [Text.UTF8Encoding]::new($true))
    & powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $script -TargetPath $target -SourceDirectory $source -ManifestPath $manifest -LogPath (Join-Path $root 'log') 2>&1 | Out-Null
    if ($LASTEXITCODE -eq 0 -or (Get-FileHash -LiteralPath $target).Hash -ne $original -or (Test-Path $transaction)) {
        throw 'Откат после отсутствия подтверждения не выполнен.'
    }
    [IO.Directory]::CreateDirectory($transaction) | Out-Null
    [IO.File]::Copy($target, (Join-Path $transaction 'backup-0'))
    $journal = ConvertTo-Json -InputObject @(@{Path=$Executable; Index=0; Existed=$true; OldHash=$original})
    [IO.File]::WriteAllText((Join-Path $transaction 'journal.json'), $journal, [Text.UTF8Encoding]::new($true))
    [IO.File]::Copy((Join-Path $source $Executable), $target, $true)
    & powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $script -Recover -TargetPath $target -LogPath (Join-Path $root 'log') 2>&1 | Out-Null
    if ($LASTEXITCODE -ne 0 -or (Get-FileHash -LiteralPath $target).Hash -ne $original -or (Test-Path $transaction)) {
        throw 'Восстановление прерванного обновления не выполнено.'
    }
    Write-Host 'Откат и восстановление проверены.'
} finally {
    $full = [IO.Path]::GetFullPath($root)
    if ([IO.Path]::GetDirectoryName($full) -eq [IO.Path]::GetTempPath().TrimEnd('\') -and [IO.Path]::GetFileName($full) -match '^pulse-update-test-[a-f0-9]{32}$') {
        [IO.Directory]::Delete($full, $true)
    }
}
