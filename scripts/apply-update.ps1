param(
    [int]$ProcessId,
    [Parameter(Mandatory)][string]$TargetPath,
    [string]$SourceDirectory,
    [string]$ManifestPath,
    [Parameter(Mandatory)][string]$LogPath,
    [switch]$Recover,
    [switch]$CleanupScript
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($TargetPath))
$transaction = Join-Path $root '.MemPulse-update'
$journal = Join-Path $transaction 'journal.json'
$tokenPath = Join-Path $transaction 'token'
$healthy = Join-Path $transaction 'healthy'
$childRecord = Join-Path $transaction 'child.json'
$mutex = $null
$locked = $false
$child = $null
function Log-Update([string]$message) {
    try {
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($LogPath)) | Out-Null
        [IO.File]::AppendAllText($LogPath, "[$([DateTime]::UtcNow.ToString('o'))] [updater] $message`r`n")
    } catch { [Console]::Error.WriteLine($_.Exception.Message) }
}
function Assert-PlainPath([string]$path) {
    for ($p = [IO.Path]::GetFullPath($path); $p; $p = [IO.Path]::GetDirectoryName($p)) {
        if ((Test-Path -LiteralPath $p) -and ((Get-Item -LiteralPath $p -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'Ссылки в пути обновления запрещены.'
        }
    }
}
function Resolve-Entry([string]$base, [string]$relative) {
    if ([string]::IsNullOrWhiteSpace($relative) -or [IO.Path]::IsPathRooted($relative) -or
        $relative -match '(^|[\\/])\.\.?($|[\\/])|:' -or $relative.StartsWith('.')) { throw 'Некорректный путь пакета.' }
    $full = [IO.Path]::GetFullPath((Join-Path $base $relative))
    if (!$full.StartsWith($base.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Путь вне каталога.' }
    Assert-PlainPath $full
    return $full
}
function Replace-File([string]$source, [string]$target) {
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
    if ([IO.File]::Exists($target)) { [IO.File]::Replace($source, $target, [System.Management.Automation.Language.NullString]::Value) }
    else { [IO.File]::Move($source, $target) }
}
function Clear-Transaction {
    Assert-PlainPath $transaction
    foreach ($item in Get-ChildItem -LiteralPath $transaction -Recurse -Force) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Ссылка в журнале обновления.' }
    }
    [IO.Directory]::Delete($transaction, $true)
}
function Restore-Previous {
    $entries = @(Get-Content -LiteralPath $journal -Raw | ConvertFrom-Json)
    if (!$entries.Count) { throw 'Пустой журнал обновления.' }
    foreach ($entry in $entries) {
        $target = Resolve-Entry $root $entry.Path
        if ($entry.Existed) {
            $backup = Join-Path $transaction ("backup-" + $entry.Index)
            if ((Get-FileHash -LiteralPath $backup -Algorithm SHA256).Hash -ne $entry.OldHash) { throw 'Повреждена резервная копия.' }
            $temp = Join-Path $transaction 'restore.tmp'
            [IO.File]::Copy($backup, $temp, $true)
            Replace-File $temp $target
        } elseif ([IO.File]::Exists($target)) { [IO.File]::Delete($target) }
    }
    Log-Update 'Предыдущая версия восстановлена.'
}
function Start-Target([string]$token) {
    $info = [Diagnostics.ProcessStartInfo]::new($TargetPath)
    $info.UseShellExecute = $false
    if ($token) { $info.Arguments = "--update-ack $token" }
    return [Diagnostics.Process]::Start($info)
}
function Stop-RecordedChild {
    if (![IO.File]::Exists($childRecord)) { return }
    $record = Get-Content -LiteralPath $childRecord -Raw | ConvertFrom-Json
    $process = Get-Process -Id $record.Id -ErrorAction SilentlyContinue
    if ($process -and $process.Path -eq $TargetPath -and $process.StartTime.ToUniversalTime().Ticks.ToString() -eq $record.StartTicks) {
        $process.Kill()
        if (!$process.WaitForExit(10000)) { throw 'Не удалось остановить новую версию.' }
    }
}
try {
    Assert-PlainPath $root
    Assert-PlainPath $transaction
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $key = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($root.ToUpperInvariant()))).Replace('-', '') }
    finally { $sha.Dispose() }
    $mutex = [Threading.Mutex]::new($false, "Local\MemPulseUpdate-$key")
    try { $locked = $mutex.WaitOne(65000) } catch [Threading.AbandonedMutexException] { $locked = $true }
    if (!$locked) { throw 'Другое обновление уже выполняется.' }
    if ($ProcessId -gt 0) {
        $parent = Get-Process -Id $ProcessId -ErrorAction SilentlyContinue
        if ($parent -and !$parent.WaitForExit(60000)) { throw 'Приложение не завершилось за 60 секунд.' }
    }
    if ($Recover) {
        if ([IO.Directory]::Exists($transaction)) {
            if ([IO.File]::Exists($journal) -and !([IO.File]::Exists($healthy) -and [IO.File]::Exists($tokenPath) -and [IO.File]::ReadAllText($healthy) -eq [IO.File]::ReadAllText($tokenPath))) {
                Stop-RecordedChild
                Restore-Previous
            }
            Clear-Transaction
            Start-Target '' | Out-Null
        }
        exit 0
    }
    if ([IO.Directory]::Exists($transaction)) { throw 'Есть незавершённое обновление.' }
    $manifest = @(Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json)
    if (!$manifest.Count -or $manifest.Count -gt 4096) { throw 'Некорректный список файлов.' }
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in $manifest) {
        if (!$seen.Add($entry.Path)) { throw 'Повторяющийся путь.' }
        $null = Resolve-Entry $root $entry.Path
        $source = Resolve-Entry $SourceDirectory $entry.Path
        if ((Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne $entry.Sha256) { throw 'Ошибка SHA256 пакета.' }
    }
    [IO.Directory]::CreateDirectory($transaction) | Out-Null
    $state = @()
    $i = 0
    foreach ($entry in $manifest) {
        $target = Resolve-Entry $root $entry.Path
        $source = Resolve-Entry $SourceDirectory $entry.Path
        $stage = Join-Path $transaction ("stage-" + $i)
        [IO.File]::Copy($source, $stage)
        $exists = [IO.File]::Exists($target)
        $oldHash = ''
        if ($exists) {
            $backup = Join-Path $transaction ("backup-" + $i)
            [IO.File]::Copy($target, $backup)
            $oldHash = (Get-FileHash -LiteralPath $backup -Algorithm SHA256).Hash
        }
        $state += @{ Path = $entry.Path; Index = $i; Existed = $exists; OldHash = $oldHash }
        $i++
    }
    [IO.File]::WriteAllText("$journal.tmp", (ConvertTo-Json -InputObject $state -Depth 4))
    [IO.File]::Move("$journal.tmp", $journal)
    for ($i = 0; $i -lt $manifest.Count; $i++) {
        $target = Resolve-Entry $root $manifest[$i].Path
        Replace-File (Join-Path $transaction ("stage-" + $i)) $target
        if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $manifest[$i].Sha256) { throw 'Ошибка проверки установленного файла.' }
    }
    $token = [Guid]::NewGuid().ToString('N')
    [IO.File]::WriteAllText($tokenPath, $token)
    $child = Start-Target $token
    [IO.File]::WriteAllText($childRecord, (@{ Id = $child.Id; StartTicks = $child.StartTime.ToUniversalTime().Ticks.ToString() } | ConvertTo-Json))
    $deadline = [DateTime]::UtcNow.AddSeconds(60)
    while ([DateTime]::UtcNow -lt $deadline) {
        if ($child.HasExited) { throw 'Новая версия завершилась до подтверждения запуска.' }
        if ([IO.File]::Exists($healthy) -and [IO.File]::ReadAllText($healthy) -eq $token) {
            [IO.File]::Delete($journal)
            Clear-Transaction
            Log-Update 'Обновление подтверждено.'
            exit 0
        }
        Start-Sleep -Milliseconds 250
    }
    throw 'Истекло время подтверждения запуска.'
} catch {
    Log-Update "Ошибка обновления: $($_.Exception.Message)"
    if ($locked -and !$Recover -and [IO.Directory]::Exists($transaction)) {
        try {
            if ($child -and !$child.HasExited) {
                $child.Kill()
                if (!$child.WaitForExit(10000)) { throw 'Не удалось остановить новую версию.' }
            }
            if ([IO.File]::Exists($journal)) { Restore-Previous }
            Clear-Transaction
            Start-Target '' | Out-Null
        } catch { Log-Update "Восстановление не завершено: $($_.Exception.Message)" }
    }
    exit 1
} finally {
    if ($locked) { $mutex.ReleaseMutex() }
    if ($mutex) { $mutex.Dispose() }
    if ($CleanupScript -and $PSCommandPath) {
        Remove-Item -LiteralPath $PSCommandPath -Force -ErrorAction SilentlyContinue
        $work = [IO.Path]::GetDirectoryName($PSCommandPath)
        if ([IO.Path]::GetFileName($work) -match '^[a-f0-9]{32}$' -and [IO.Path]::GetFileName([IO.Path]::GetDirectoryName($work)) -eq 'update-helper') {
            try {
                Assert-PlainPath $work
                foreach ($item in Get-ChildItem -LiteralPath $work -Recurse -Force) {
                    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Ссылка во временном каталоге.' }
                }
                [IO.Directory]::Delete($work, $true)
            } catch { Log-Update "Очистка не завершена: $($_.Exception.Message)" }
        }
    }
}
