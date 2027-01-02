param([string]$Version, [switch]$VerifyPublished, [switch]$SelfTest)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$repo = 'rkfsociety/MemPulse'
$product = 'MemPulse'
$appId = 'CA4E1937-68E0-4468-A822-209EE88C4C3F'
$setup = 'MemPulse-Setup-x64.exe'
$versionPattern = '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$'
$setupPattern = '^MemPulse-Setup-x64-rollback-((?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*))\.exe$'
$manifestPattern = '^MemPulse-rollback-((?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*))\.json$'
$maxSetup = 536870912L
function Invoke-GhJson([string[]]$arguments) {
    $raw = & gh @arguments
    if ($LASTEXITCODE -ne 0) { throw 'GitHub API недоступен.' }
    return (($raw -join "`n") | ConvertFrom-Json)
}
function Assert-Release($release, [string]$tag) {
    if (($release.id -isnot [int] -and $release.id -isnot [long]) -or [long]$release.id -lt 1 -or
        $release.tag_name -isnot [string] -or $release.tag_name -cne $tag -or
        $release.draft -isnot [bool] -or $release.prerelease -isnot [bool] -or
        $release.draft -or $release.prerelease -or $tag -cnotmatch '^v[0-9]+\.[0-9]+\.[0-9]+$') {
        throw 'Некорректный официальный релиз.'
    }
}
function Get-Asset($release, [string]$tag, [string]$name, [long]$limit) {
    $a = @($release.assets | Where-Object name -CEQ $name)
    if ($a.Count -ne 1 -or $a[0].name -isnot [string] -or
        $a[0].state -cne 'uploaded' -or
        $a[0].browser_download_url -isnot [string] -or $a[0].browser_download_url -cne "https://github.com/$repo/releases/download/$tag/$name" -or
        ($a[0].size -isnot [int] -and $a[0].size -isnot [long]) -or [long]$a[0].size -lt 1 -or [long]$a[0].size -gt $limit -or
        $a[0].digest -isnot [string] -or $a[0].digest -cnotmatch '^sha256:[a-f0-9]{64}$') {
        throw "Актив $tag/$name не подтверждён."
    }
    return $a[0]
}
function Assert-LocalAsset([string]$path, $asset) {
    $file = Get-Item -LiteralPath $path
    if ($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        $file.Length -ne [long]$asset.size -or
        ('sha256:' + (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()) -cne $asset.digest) {
        throw "Байты актива $($asset.name) не совпали с официальным размером/SHA-256."
    }
}
function Get-SourceCommit([string]$tag) {
    $ref = Invoke-GhJson @('api',"repos/$repo/git/ref/tags/$tag")
    if ($ref.ref -cne "refs/tags/$tag" -or $ref.object.type -cne 'commit' -or
        $ref.object.sha -isnot [string] -or $ref.object.sha -cnotmatch '^[a-f0-9]{40}$') {
        throw "Исходный тег $tag не является точной ссылкой на коммит."
    }
    return $ref.object.sha
}
function Assert-Manifest($m, [string]$old, $asset) {
    $fields = @('schema','product','appId','version','sourceTag','sourceCommit','setupName','archiveAssetName','byteSize','sha256')
    if ($old -cnotmatch $versionPattern -or @($m.PSObject.Properties).Count -ne $fields.Count -or
        @($m.PSObject.Properties.Name | Where-Object { $_ -cnotin $fields }).Count -ne 0 -or
        @('product','appId','version','sourceTag','sourceCommit','setupName','archiveAssetName','sha256' |
            Where-Object { $m.PSObject.Properties[$_].Value -isnot [string] }).Count -ne 0 -or
        ($m.schema -isnot [int] -and $m.schema -isnot [long]) -or $m.schema -ne 1 -or
        $m.product -cne $product -or $m.appId -cne $appId -or $m.version -cne $old -or
        $m.sourceTag -cne "v$old" -or $m.sourceCommit -cnotmatch '^[a-f0-9]{40}$' -or
        $m.setupName -cne $setup -or $m.archiveAssetName -cne "$product-Setup-x64-rollback-$old.exe" -or
        ($m.byteSize -isnot [int] -and $m.byteSize -isnot [long]) -or [long]$m.byteSize -ne [long]$asset.size -or
        $m.sha256 -cnotmatch '^[a-f0-9]{64}$' -or ('sha256:' + $m.sha256) -cne $asset.digest) {
        throw 'Манифест архива не соответствует точным байтам исходного установщика.'
    }
}
function Read-Manifest([string]$path) {
    $file = Get-Item -LiteralPath $path
    if ($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $file.Length -lt 1 -or $file.Length -gt 8192) {
        throw 'Некорректный файл манифеста.'
    }
    $raw = [IO.File]::ReadAllText($path,[Text.UTF8Encoding]::new($false,$true))
    if (!$raw.TrimStart().StartsWith('{',[StringComparison]::Ordinal)) { throw 'Ожидался JSON-объект.' }
    return ($raw | ConvertFrom-Json)
}
function Download-Asset([string]$tag,$asset,[string]$directory) {
    # Our own unique directory; pattern contains only exact deterministic names.
    [IO.Directory]::CreateDirectory($directory) | Out-Null
    & gh release download $tag --repo $repo --pattern $asset.name --dir $directory | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Не удалось скачать $tag/$($asset.name)." }
    $path = Join-Path $directory $asset.name
    Assert-LocalAsset $path $asset
    return $path
}
function Copy-New([string]$source,[string]$destination) {
    [IO.File]::Copy($source,$destination,$false)
}
function Get-ArchiveVersions($release) {
    $set = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $manifests = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($asset in $release.assets) {
        if ($asset.name -cmatch $setupPattern) {
            if (!$set.Add($Matches[1])) { throw 'Дублирующий архивный установщик.' }
        } elseif ($asset.name -cmatch $manifestPattern) {
            if (!$manifests.Add($Matches[1])) { throw 'Дублирующий манифест архива.' }
        } elseif ($asset.name.StartsWith("$product-Setup-x64-rollback-",[StringComparison]::Ordinal) -or
            $asset.name.StartsWith("$product-rollback-",[StringComparison]::Ordinal)) {
            throw 'Неизвестный архивный актив.'
        }
    }
    if (!$set.SetEquals($manifests) -or $set.Count -gt 32) { throw 'Комплект архива неполон или превышает предел.' }
    return @($set | Sort-Object { [version]$_ })
}
if ($env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_OS -cnotin @('Windows','Linux') -or
    $env:GITHUB_REPOSITORY -cne $repo) { throw 'Только изолированный GitHub runner MemPulse.' }
if ($SelfTest) {
    $tag='v0.2.64'; $old='0.2.63'; $name="$product-Setup-x64-rollback-$old.exe"
    $hash='a' * 64
    $release=[pscustomobject]@{id=1;tag_name=$tag;draft=$false;prerelease=$false;assets=@(
        [pscustomobject]@{name=$name;state='uploaded';size=64;digest="sha256:$hash";browser_download_url="https://github.com/$repo/releases/download/$tag/$name"},
        [pscustomobject]@{name="$product-rollback-$old.json";state='uploaded';size=300;digest="sha256:$hash";browser_download_url="https://github.com/$repo/releases/download/$tag/$product-rollback-$old.json"}
    )}
    Assert-Release $release $tag
    $a=Get-Asset $release $tag $name $maxSetup
    $record=[pscustomobject]@{schema=1;product=$product;appId=$appId;version=$old;sourceTag="v$old";sourceCommit=('b'*40);
        setupName=$setup;archiveAssetName=$name;byteSize=64;sha256=$hash}
    Assert-Manifest $record $old $a
    if (@(Get-ArchiveVersions $release).Count -ne 1) { throw 'Архив не распознан.' }
    $record.appId='wrong'
    $rejected=$false
    try { Assert-Manifest $record $old $a } catch { $rejected=$true }
    if (!$rejected) { throw 'Некорректный AppID принят.' }
    $release.assets=@($a)
    $rejected=$false
    try { Get-ArchiveVersions $release | Out-Null } catch { $rejected=$true }
    if (!$rejected) { throw 'Неполная пара принята.' }
    $a.digest='invalid'
    $rejected=$false
    try { Get-Asset $release $tag $name $maxSetup | Out-Null } catch { $rejected=$true }
    if (!$rejected) { throw 'Некорректный digest принят.' }
    Write-Host 'Archive publisher metadata regression passed.'
    return
}
if ($env:GITHUB_REF -cne 'refs/heads/main' -or $Version -cnotmatch $versionPattern -or
    [string]::IsNullOrWhiteSpace($env:RUNNER_TEMP)) { throw 'Некорректный выпуск архива.' }
$dist = Join-Path (Split-Path -Parent $PSScriptRoot) 'release-bundle'
if (!(Test-Path -LiteralPath $dist -PathType Container)) { throw 'Пакет выпуска отсутствует.' }
if ($VerifyPublished) {
    $tag="v$Version"
    $release=Invoke-GhJson @('api',"repos/$repo/releases/tags/$tag")
    Assert-Release $release $tag
    $latest=Invoke-GhJson @('api',"repos/$repo/releases/latest")
    Assert-Release $latest $tag
    if ($latest.id -ne $release.id) { throw 'Проверяемый релиз не является текущим latest.' }
    if ($release.target_commitish -cne $env:GITHUB_SHA -or (Get-SourceCommit $tag) -cne $env:GITHUB_SHA) {
        throw 'Опубликованный архив относится не к текущему коммиту.'
    }
    $versions=@(Get-ArchiveVersions $release)
    $local=@(Get-ChildItem -LiteralPath $dist -File | Where-Object {$_.Name -cmatch $setupPattern -or $_.Name -cmatch $manifestPattern})
    if ($versions.Count -eq 0 -or $local.Count -ne 2*$versions.Count) { throw 'Опубликован неполный локальный набор архива.' }
    foreach ($old in $versions) {
        $name="$product-Setup-x64-rollback-$old.exe"
        $metadata="$product-rollback-$old.json"
        $a=Get-Asset $release $tag $name $maxSetup
        $m=Get-Asset $release $tag $metadata 8192
        Assert-LocalAsset (Join-Path $dist $name) $a
        Assert-LocalAsset (Join-Path $dist $metadata) $m
        $record=Read-Manifest (Join-Path $dist $metadata)
        Assert-Manifest $record $old $a
        if ((Get-SourceCommit "v$old") -cne $record.sourceCommit) { throw 'Исходный архивный тег изменился.' }
    }
    Write-Host "Архив релиза $tag подтверждён: $($versions.Count) точных установщиков и манифестов."
    return
}
$previous=Invoke-GhJson @('api',"repos/$repo/releases/latest")
$tag=[string]$previous.tag_name
Assert-Release $previous $tag
$old=$tag.Substring(1)
if ($old -cnotmatch $versionPattern -or [version]$old -ge [version]$Version) { throw 'Предыдущий актуальный выпуск не меньше нового.' }
$root=Join-Path $env:RUNNER_TEMP ("mempulse-rollback-archive-" + [Guid]::NewGuid().ToString('N'))
$versions=@(Get-ArchiveVersions $previous)
foreach ($v in $versions) {
    if ([version]$v -ge [version]$old) { throw 'Архив содержит не предыдущую версию.' }
    $dir=Join-Path $root "carry-$v"
    $asset=Get-Asset $previous $tag "$product-Setup-x64-rollback-$v.exe" $maxSetup
    $meta=Get-Asset $previous $tag "$product-rollback-$v.json" 8192
    $setupPath=Download-Asset $tag $asset $dir
    $metaPath=Download-Asset $tag $meta $dir
    $record=Read-Manifest $metaPath
    Assert-Manifest $record $v $asset
    if ((Get-SourceCommit "v$v") -cne $record.sourceCommit) { throw 'Исходный архивный тег изменился.' }
    Copy-New $setupPath (Join-Path $dist $asset.name)
    Copy-New $metaPath (Join-Path $dist $meta.name)
}
# First migration archives only the exact previous latest installer.
# Future releases carry forward previously verified archive bytes unchanged.
$add=@(@($old) | Where-Object {$_ -cnotin $versions})
if (($versions.Count+$add.Count) -gt 32) { throw 'Предел архива достигнут; старые активы не удаляются автоматически.' }
foreach ($v in $add) {
    if ($v -cnotmatch $versionPattern -or [version]$v -ge [version]$Version) { throw 'Некорректная сохраняемая версия.' }
    $sourceTag="v$v"
    $source=if ($sourceTag -ceq $tag) { $previous } else { Invoke-GhJson @('api',"repos/$repo/releases/tags/$sourceTag") }
    Assert-Release $source $sourceTag
    $commit=Get-SourceCommit $sourceTag
    if ($source.target_commitish -cne $commit) { throw 'Версия не закреплена за точным исходным коммитом.' }
    $asset=Get-Asset $source $sourceTag $setup $maxSetup
    $path=Download-Asset $sourceTag $asset (Join-Path $root "source-$v")
    $name="$product-Setup-x64-rollback-$v.exe"
    $record=[pscustomobject][ordered]@{
        schema=1;product=$product;appId=$appId;version=$v;sourceTag=$sourceTag;sourceCommit=$commit
        setupName=$setup;archiveAssetName=$name;byteSize=[long]$asset.size;sha256=$asset.digest.Substring(7)
    }
    Assert-Manifest $record $v $asset
    Copy-New $path (Join-Path $dist $name)
    $metadata=Join-Path $dist "$product-rollback-$v.json"
    $data=[Text.UTF8Encoding]::new($false).GetBytes(($record | ConvertTo-Json -Compress))
    $stream=[IO.File]::Open($metadata,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try { $stream.Write($data,0,$data.Length); $stream.Flush($true) } finally { $stream.Dispose() }
    Assert-LocalAsset (Join-Path $dist $name) $asset
}
# Outside the workflow's repository-wide concurrency lock, manual release
# changes are still possible. Fail closed if previous latest moved or its
# original/carry-forward asset metadata changed while preparing this release.
$latestAgain=Invoke-GhJson @('api',"repos/$repo/releases/latest")
Assert-Release $latestAgain $tag
if ($latestAgain.id -ne $previous.id -or $latestAgain.target_commitish -cne $previous.target_commitish) {
    throw 'Предыдущий актуальный выпуск изменился во время подготовки.'
}
$before=Get-Asset $previous $tag $setup $maxSetup
$after=Get-Asset $latestAgain $tag $setup $maxSetup
if ($before.size -ne $after.size -or $before.digest -cne $after.digest) { throw 'Исходный установщик изменился.' }
$afterVersions=@(Get-ArchiveVersions $latestAgain)
if (($afterVersions -join ',') -cne ($versions -join ',')) { throw 'Состав предыдущего архива изменился.' }
foreach ($v in $versions) {
    foreach ($name in @("$product-Setup-x64-rollback-$v.exe","$product-rollback-$v.json")) {
        $limit=if ($name.EndsWith('.json',[StringComparison]::Ordinal)) {8192} else {$maxSetup}
        $before=Get-Asset $previous $tag $name $limit
        $after=Get-Asset $latestAgain $tag $name $limit
        if ($before.size -ne $after.size -or $before.digest -cne $after.digest) { throw 'Предыдущий архив изменился.' }
    }
}
# No cleanup of historical releases or tags. Any later pruning is a separate
# operation after physical migration and a verified latest archive.
if (![string]::IsNullOrWhiteSpace($env:GITHUB_OUTPUT)) {
    Add-Content -LiteralPath $env:GITHUB_OUTPUT -Value "previous_release_id=$($previous.id)" -Encoding UTF8
}
Write-Host "Архив подготовлен для ${Version}: $($versions.Count+$add.Count) установщиков."
