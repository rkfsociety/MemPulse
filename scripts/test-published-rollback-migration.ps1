param([Parameter(Mandatory)][string]$PublishedRoot,
      [Parameter(Mandatory)][string]$EvidenceDirectory)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_OS -cne 'Windows' -or
    $env:GITHUB_REPOSITORY -cne 'rkfsociety/MemPulse' -or $env:GITHUB_REF -cne 'refs/heads/main' -or
    $env:GITHUB_EVENT_NAME -cne 'workflow_dispatch') { throw 'Только ручная проверка в изолированном GitHub Windows runner.' }

$Product = 'MemPulse'
$AppId = 'CA4E1937-68E0-4468-A822-209EE88C4C3F'
$SetupName = 'MemPulse-Setup-x64.exe'
$Executable = 'MemPulse.exe'
$Version = '0.2.64'
$oldVersion = '0.2.63'
$commit = '813e62cd1c8b2dea81015a38e3d3eb1ebec96659'
$oldCommit = '0823cc27cfc049dc8d187d9e88c594021f469962'
$oldSha = 'bfed05099fce8332b8a14e41ab8892db22596b08f9850325cdbe4951a5ddc0b1'
$oldSize = 57336440L
$MaxSetupBytes = 536870912L
$published = (Resolve-Path -LiteralPath $PublishedRoot).Path
$source = Join-Path $published 'scripts/installed-update.ps1'
$actual = & git -C $published rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $actual -cne $commit) { throw 'Неверный исходный коммит релиза.' }
$release = (& gh api "repos/rkfsociety/MemPulse/releases/tags/v$Version" | ConvertFrom-Json)
if ($LASTEXITCODE -ne 0 -or $release.tag_name -cne "v$Version" -or $release.draft -or $release.prerelease -or
    $release.target_commitish -cne $commit) { throw 'Не подтверждён точный опубликованный релиз.' }
$reference = (& gh api "repos/rkfsociety/MemPulse/git/ref/tags/v$oldVersion" | ConvertFrom-Json)
if ($LASTEXITCODE -ne 0 -or $reference.ref -cne "refs/tags/v$oldVersion" -or
    $reference.object.type -cne 'commit' -or $reference.object.sha -cne $oldCommit) { throw 'Не подтверждён исходный старый тег.' }

$key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{$AppId}_is1"
$appRoot = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'MemPulse'
if (Test-Path -LiteralPath $key -ErrorAction Stop) { throw 'Приложение уже зарегистрировано.' }
if (Test-Path -LiteralPath $appRoot) { throw 'Профиль MemPulse уже существует.' }
$work = Join-Path $env:RUNNER_TEMP ("mempulse-published-" + [Guid]::NewGuid().ToString('N'))
$target = Join-Path $work 'Custom install path'
$logs = Join-Path $appRoot 'Logs'
$cacheRoot = Join-Path $appRoot 'Updates\rollback-v1'
[IO.Directory]::CreateDirectory($work) | Out-Null
$evidence = [IO.Path]::GetFullPath($EvidenceDirectory)
[IO.Directory]::CreateDirectory($evidence) | Out-Null
$evidenceLog = Join-Path $evidence 'migration.txt'

function Record([string]$message) {
    Add-Content -LiteralPath $evidenceLog -Value $message -Encoding utf8
    Write-Host $message
}
function Require([bool]$condition, [string]$message) {
    if (!$condition) { throw $message }
}
function Invoke-OwnedProcess([string]$file, [string[]]$arguments, [int]$timeoutSeconds, [int]$expectedExit = 0) {
    $psi = [Diagnostics.ProcessStartInfo]::new($file)
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    foreach ($arg in $arguments) { $psi.ArgumentList.Add($arg) }
    $process = [Diagnostics.Process]::Start($psi)
    if (!$process) { throw "Не запущен $file." }
    try {
        if (!$process.WaitForExit($timeoutSeconds * 1000)) { throw "Тайм-аут $file; повторный установщик запрещён." }
        if ($process.ExitCode -ne $expectedExit) { throw "Неожиданный код процесса $($process.ExitCode), ожидался $expectedExit — $file." }
    } finally { $process.Dispose() }
}
function Invoke-Installer([string]$file) {
    Invoke-OwnedProcess $file @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/NOICONS',"/DIR=$target") 180
}
function Stop-OwnedApp {
    $expected = Join-Path $target $Executable
    $owned = @(Get-Process -Name MemPulse -ErrorAction SilentlyContinue | Where-Object {
        $_.Path -and [string]::Equals($_.Path,$expected,[StringComparison]::OrdinalIgnoreCase)
    })
    foreach ($p in $owned) {
        try {
            if (!$p.HasExited) { $p.Kill(); Require ($p.WaitForExit(10000)) 'Приложение runner не остановлено.' }
        } finally { $p.Dispose() }
    }
}
function Get-OwnedApp {
    $expected = Join-Path $target $Executable
    $owned = @(Get-Process -Name MemPulse -ErrorAction SilentlyContinue | Where-Object {
        $_.Path -and [string]::Equals($_.Path,$expected,[StringComparison]::OrdinalIgnoreCase)
    })
    Require ($owned.Count -eq 1) 'Ожидался один реальный процесс приложения runner.'
    return $owned[0]
}
function Assert-LogSince([int]$start, [string[]]$markers) {
    $lines = @(Get-Content -LiteralPath (Join-Path $logs 'installed-update.log'))
    Require ($lines.Count -gt $start) 'Нет новых сообщений updater.'
    $segment = $lines[$start..($lines.Count-1)] -join [Environment]::NewLine
    foreach ($marker in $markers) { Require ($segment.Contains($marker)) "Не подтверждён маркер: $marker" }
    return $lines.Count
}
function Invoke-Helper([string]$script, [string[]]$additional, [int]$expectedExit = 0) {
    $windowsPS = Join-Path ([Environment]::GetFolderPath('System')) 'WindowsPowerShell\v1.0\powershell.exe'
    $arguments = @('-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',$script,
        '-Product',$Product,'-AppId',$AppId,'-SetupName',$SetupName,'-Executable',$Executable,
        '-Version',$Version,'-TargetDirectory',$target) + $additional
    Invoke-OwnedProcess $windowsPS $arguments 900 $expectedExit
}
function Assert-NoStages {
    Require (@(Get-ChildItem -LiteralPath $cacheRoot -Force | Where-Object {$_.Name -like '.*'}).Count -eq 0) 'Остался незавершённый stage.'
}

# Load exact released helper functions without executing its top-level setup.
$tokens = $null; $errors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile($source,[ref]$tokens,[ref]$errors)
Require ($errors.Count -eq 0) 'Опубликованный helper не разбирается.'
foreach ($function in $ast.EndBlock.Statements | Where-Object { $_ -is [System.Management.Automation.Language.FunctionDefinitionAst] }) {
    Invoke-Expression $function.Extent.Text
}

$newSetup = Join-Path $work 'published-current.exe'
$oldSetup = Join-Path $work 'published-archive.exe'
$sentinel = Join-Path $target 'migration-user-data-sentinel.txt'
$completed = $false
try {
    Record "Released helper commit=$commit; historical source=$oldCommit."
    $newReceipt = Save-VerifiedSetup $Version $newSetup $null
    Require ($newReceipt.digestSource -ceq 'github-api') 'Текущий digest не получен из API.'
    $oldReceipt = Save-VerifiedArchivedSetup $oldVersion $Version $oldSetup
    Require ($oldReceipt.sourceTag -ceq "v$oldVersion" -and $oldReceipt.assetName -ceq $SetupName -and
        $oldReceipt.digestSource -ceq 'github-api' -and [long]$oldReceipt.byteSize -eq $oldSize -and
        $oldReceipt.sha256 -ceq $oldSha) 'Неверные точные архивные байты/происхождение.'
    Assert-SetupBytes $oldSetup $oldReceipt
    Record "Live archive fetched by released helper; sourceTag=v$oldVersion; bytes=$oldSize; SHA256=$oldSha."

    Invoke-Installer $newSetup
    Assert-InstalledVersion $Version
    [IO.File]::WriteAllText($sentinel,'preserve')
    Require (!(Test-Path -LiteralPath $cacheRoot)) 'Seed не является холодным.'
    Invoke-Helper $source @('-SeedCurrent')
    $current = Read-ExactCachePair (Join-Path $cacheRoot $Version) $Version
    Assert-SameCacheReceipt $current $newReceipt
    Require ($current.digestSource -ceq 'github-api') 'Текущий seed не подтверждён API.'
    $time = (Get-Item -LiteralPath (Join-Path (Join-Path $cacheRoot $Version) 'receipt.json')).LastWriteTimeUtc
    Invoke-Helper $source @('-SeedCurrent')
    Require ((Get-Item -LiteralPath (Join-Path (Join-Path $cacheRoot $Version) 'receipt.json')).LastWriteTimeUtc -eq $time) 'Повторный seed перезаписал прочитанную пару.'
    Record "Genuine installed v$Version seeded by exact released helper; real current setup and receipt verified; repeated seed did not rewrite."

    Invoke-Installer $oldSetup
    Assert-InstalledVersion $oldVersion
    Require (!(Test-Path -LiteralPath (Join-Path $cacheRoot $oldVersion))) 'Нет холодного cache предыдущей версии.'
    Require ([IO.File]::ReadAllText($sentinel) -ceq 'preserve') 'Данные установки изменились.'
    $oldApp = Start-Process -FilePath (Join-Path $target $Executable) -PassThru
    Require (!$oldApp.WaitForExit(10000)) 'Старая версия не запустилась.'
    $oldPid = $oldApp.Id
    Stop-OwnedApp

    # A test-only copy of the exact published helper: only old release API 404
    # and health rejection after a genuine ACK are injected. Other API calls,
    # archive download, both Inno installers, health ACK, rollback and old UI
    # liveness are real. No GitHub release or tag is deleted.
    $text = [IO.File]::ReadAllText($source)
    $insertion = @'
class MigrationSynthetic404 : System.Exception {
    [object]$Response
    MigrationSynthetic404() : base('CI exact historical release HTTP 404') {
        $this.Response = [pscustomobject]@{ StatusCode = 404 }
    }
}
function Invoke-RestMethod {
    param([string]$Uri, $Headers, [int]$TimeoutSec)
    if ($Uri -ceq 'https://api.github.com/repos/rkfsociety/MemPulse/releases/tags/v0.2.63') {
        Write-UpdateLog 'CI_INJECTED_OLD_RELEASE_HTTP_404'
        throw [MigrationSynthetic404]::new()
    }
    Microsoft.PowerShell.Utility\Invoke-RestMethod -Uri $Uri -Headers $Headers -TimeoutSec $TimeoutSec
}
'@
    $seam = 'if ($SeedCurrent) {'
    $health = '    Wait-InstalledHealth $stage $nonce $Version $child'
    Require (([regex]::Matches($text,[regex]::Escape($seam))).Count -eq 1) 'Неоднозначная граница seam.'
    Require (([regex]::Matches($text,[regex]::Escape($health))).Count -eq 1) 'Неоднозначная граница health.'
    $modified = $text.Replace($seam,($insertion + [Environment]::NewLine + $seam))
    $modified = $modified.Replace($health,($health + [Environment]::NewLine +
        "    throw 'CI_FORCED_REJECTION_AFTER_REAL_ACK'"))
    $injected = Join-Path $work 'test-fault-helper.ps1'
    [IO.File]::WriteAllText($injected,$modified,[Text.UTF8Encoding]::new($true))
    $before = @(Get-Content -LiteralPath (Join-Path $logs 'installed-update.log')).Count
    Invoke-Helper $injected @('-ParentId',"$oldPid",'-SetupPath',$newSetup) 1
    Assert-InstalledVersion $oldVersion
    $rolledBack = Read-ExactCachePair (Join-Path $cacheRoot $oldVersion) $oldVersion
    Assert-SameCacheReceipt $rolledBack $oldReceipt
    Assert-NoStages
    $restored = Get-OwnedApp
    $restoredId = $restored.Id
    $restored.Dispose()
    Require ([IO.File]::ReadAllText($sentinel) -ceq 'preserve') 'Rollback изменил пользовательские данные.'
    $before = Assert-LogSince $before @('CI_INJECTED_OLD_RELEASE_HTTP_404',
        "Предыдущий установщик проверен из архива официального релиза v$Version.",
        "Регистрация и файл подтверждены: $Version.",'CI_FORCED_REJECTION_AFTER_REAL_ACK',
        "Старая версия $oldVersion восстановлена; процесс оставался жив 10 секунд")
    Record "REAL .63 archive fallback and rollback with ONLY old HTTP404 and post-ACK rejection injected; restored registration/executables/cache; previous process alive PID=$restoredId."

    Stop-OwnedApp
    Invoke-Helper $source @('-ParentId',"$restoredId",'-SetupPath',$newSetup)
    Assert-InstalledVersion $Version
    $prior = Read-ExactCachePair (Join-Path $cacheRoot $oldVersion) $oldVersion
    $current = Read-ExactCachePair (Join-Path $cacheRoot $Version) $Version
    Assert-SameCacheReceipt $prior $oldReceipt
    Assert-SameCacheReceipt $current $newReceipt
    Assert-NoStages
    $running = Get-OwnedApp
    $running.Dispose()
    Require ([IO.File]::ReadAllText($sentinel) -ceq 'preserve') 'Upgrade изменил данные.'
    $null = Assert-LogSince $before @('Предыдущий установщик проверен из локального кэша.',
        "Обновление $oldVersion -> $Version завершено, подтверждён новый процесс PID")
    Record 'REAL unchanged published helper upgrade completed from restored .63 cache, real UI ACK and retained both exact pairs.'
    $completed = $true
} finally {
    # Never perform speculative cleanup after uncertain process/installer failures.
    # Hosted runner is ephemeral; preserve logs for inspection.
    if (Test-Path -LiteralPath (Join-Path $logs 'installed-update.log')) {
        Copy-Item -LiteralPath (Join-Path $logs 'installed-update.log') -Destination (Join-Path $evidence 'installed-update.log')
    }
    if ($completed) {
        Stop-OwnedApp
        $entry = Get-Registration
        $uninstaller = ([string]$entry.UninstallString).Trim('"')
        Invoke-OwnedProcess $uninstaller @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART') 180
        Require (!(Test-Path -LiteralPath $key)) 'Деинсталлятор не удалил регистрацию.'
        Require ([IO.File]::ReadAllText($sentinel) -ceq 'preserve') 'Деинсталлятор удалил тестовые данные.'
        Record 'Installed release smoke completed; registration removed, sentinel preserved.'
    }
}
