<#
.SYNOPSIS
    公開版エンジン（Jastow / ECJ など）と Java ヘルパーを engine フォルダーに組み立てる。
.DESCRIPTION
    dependencies.json に書かれた座標の JAR を Maven Central から取得し、SHA-256 を照合してから
    JBoss Modules 形式のフォルダーへ配置する。ヘルパーは src\java のソースからビルドする。
    取得済みの JAR は build\cache に残るので、2 回目以降はネットワークなしでも実行できる。
    利用者がこのスクリプトを実行する必要はない（配布 ZIP には組立て済みの engine が入っている）。
.EXAMPLE
    powershell.exe -NoProfile -File build\Build-Engine.ps1 -JdkHome "C:\Program Files\Java\jdk-21"
#>
[CmdletBinding()]
param(
    # ヘルパーのコンパイルに使う JDK（17 以上）。省略時は JAVA_HOME。
    [string]$JdkHome = $env:JAVA_HOME,
    # ヘルパーだけを作り直す
    [switch]$HelperOnly,
    # ネットワークを使わない（build\cache に無い JAR があれば失敗する）
    [switch]$Offline
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem

$root = Split-Path -Parent $PSScriptRoot
$cache = Join-Path $PSScriptRoot 'cache'
$engine = Join-Path $root 'engine'
$lock = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'dependencies.json') -Raw -Encoding UTF8 | ConvertFrom-Json
# 成果物の JAR を再現可能にするため、エントリの時刻を固定する
$jarDate = '2026-01-01T00:00:00Z'

function Write-Utf8([string]$Path, [string]$Text) {
    [System.IO.File]::WriteAllText($Path, $Text, (New-Object System.Text.UTF8Encoding($false)))
}

function Invoke-Tool([string]$Exe, [string[]]$Arguments) {
    # Windows PowerShell 5.1 は標準エラーの 1 行目を例外として扱うことがあるため、終了コードだけで判定する
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { $out = & $Exe @Arguments 2>&1 | ForEach-Object { "$_" } } finally { $ErrorActionPreference = $old }
    if ($LASTEXITCODE -ne 0) { throw ("{0} が失敗しました (exit {1})`n{2}" -f (Split-Path -Leaf $Exe), $LASTEXITCODE, ($out -join "`n")) }
}

function Get-Artifact($a) {
    $name = '{0}-{1}.jar' -f $a.artifactId, $a.version
    $file = Join-Path $cache $name
    if (-not (Test-Path -LiteralPath $file)) {
        if ($Offline) { throw "オフライン指定ですが、キャッシュに $name がありません" }
        $url = '{0}{1}/{2}/{3}/{4}' -f $lock.repository, ($a.groupId -replace '\.', '/'), $a.artifactId, $a.version, $name
        Write-Host "  取得: $url"
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        (New-Object System.Net.WebClient).DownloadFile($url, "$file.part")
        Move-Item -LiteralPath "$file.part" -Destination $file -Force
    }
    $actual = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $a.sha256) { throw "SHA-256 が一致しません: $name`n  期待 $($a.sha256)`n  実際 $actual" }
    return $file
}

function New-ModuleXml([string]$Name, [string[]]$Jars) {
    $b = New-Object System.Text.StringBuilder
    [void]$b.AppendLine('<?xml version="1.0" encoding="UTF-8"?>')
    [void]$b.AppendLine('<!-- Build-Engine.ps1 が build\dependencies.json から生成。依存関係は EAP 8.1 の同名モジュールに合わせている。 -->')
    [void]$b.AppendLine('<module xmlns="urn:jboss:module:1.9" name="' + $Name + '">')
    [void]$b.AppendLine('    <resources>')
    foreach ($j in $Jars) { [void]$b.AppendLine('        <resource-root path="' + $j + '"/>') }
    [void]$b.AppendLine('    </resources>')
    $deps = @($lock.modules.$Name)
    if ($deps.Count -gt 0) {
        [void]$b.AppendLine('    <dependencies>')
        foreach ($d in $deps) {
            $p = $d -split '\+'
            $attr = ''
            if ($p -contains 'export') { $attr += ' export="true"' }
            if ($p -contains 'services') { $attr += ' services="import"' }
            [void]$b.AppendLine('        <module name="' + $p[0] + '"' + $attr + '/>')
        }
        [void]$b.AppendLine('    </dependencies>')
    }
    [void]$b.AppendLine('</module>')
    return $b.ToString()
}

function Build-Public {
    $public = Join-Path $engine 'public'
    if (Test-Path -LiteralPath $public) { Remove-Item -LiteralPath $public -Recurse -Force }
    $groups = @{}
    $list = New-Object System.Collections.ArrayList
    foreach ($a in $lock.artifacts) {
        $file = Get-Artifact $a
        $name = Split-Path -Leaf $file
        if ($a.module -eq '*boot') {
            $dir = Join-Path $public 'boot'
        } else {
            $dir = Join-Path $public ('{0}\modules\{1}\main' -f $a.profile, ($a.module -replace '\.', '\'))
            $key = "$($a.profile)|$($a.module)"
            if (-not $groups.ContainsKey($key)) { $groups[$key] = New-Object System.Collections.ArrayList }
            [void]$groups[$key].Add($name)
        }
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
        Copy-Item -LiteralPath $file -Destination $dir -Force
        [void]$list.Add([pscustomobject][ordered]@{
            profile = $a.profile; module = $a.module; file = $name
            coordinate = ('{0}:{1}:{2}' -f $a.groupId, $a.artifactId, $a.version)
            sha256 = $a.sha256; license = $a.license; purpose = $a.purpose
            source = ('{0}{1}/{2}/{3}/{4}' -f $lock.repository, ($a.groupId -replace '\.', '/'), $a.artifactId, $a.version, $name)
        })
    }
    foreach ($key in $groups.Keys) {
        $p = $key -split '\|'
        $dir = Join-Path $public ('{0}\modules\{1}\main' -f $p[0], ($p[1] -replace '\.', '\'))
        Write-Utf8 (Join-Path $dir 'module.xml') (New-ModuleXml $p[1] $groups[$key])
    }
    $catalog = [ordered]@{ repository = $lock.repository; profiles = $lock.profiles; artifacts = $list }
    Write-Utf8 (Join-Path $public 'catalog.json') (ConvertTo-Json $catalog -Depth 6)

    # ライセンス本文と告知を JAR から取り出す
    $licenses = Join-Path $engine 'licenses'
    if (Test-Path -LiteralPath $licenses) { Remove-Item -LiteralPath $licenses -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $licenses | Out-Null
    foreach ($t in $lock.licenseTexts) {
        $g, $id = $t.artifact -split ':'
        $a = @($lock.artifacts | Where-Object { $_.groupId -eq $g -and $_.artifactId -eq $id })[-1]
        $zip = [System.IO.Compression.ZipFile]::OpenRead((Get-Artifact $a))
        try {
            $entry = $zip.GetEntry($t.entry)
            if ($null -eq $entry) { throw "$($t.artifact) に $($t.entry) がありません" }
            [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $licenses $t.file), $true)
        } finally { $zip.Dispose() }
    }
    $md = New-Object System.Text.StringBuilder
    [void]$md.AppendLine('# 同梱している第三者ソフトウェア')
    [void]$md.AppendLine()
    [void]$md.AppendLine('公開版エンジンの JAR は、すべて Maven Central（' + $lock.repository + '）から取得した無改変のファイルです。JBoss EAP の製品バイナリは含みません。')
    [void]$md.AppendLine()
    [void]$md.AppendLine('| 構成 | Maven 座標 | 用途 | ライセンス | SHA-256 |')
    [void]$md.AppendLine('|---|---|---|---|---|')
    foreach ($x in $list) { [void]$md.AppendLine("| $($x.profile) | $($x.coordinate) | $($x.purpose) | $($x.license) | ``$($x.sha256)`` |") }
    [void]$md.AppendLine()
    [void]$md.AppendLine('`EPL-2.0 OR GPL-2.0-with-classpath-exception` のものは、EPL-2.0 を選んで再配布しています。ソースコードは各座標の `-sources.jar`（Maven Central）で入手できます。')
    [void]$md.AppendLine('ライセンス本文と告知は、このフォルダーの各ファイルを参照してください。')
    Write-Utf8 (Join-Path $licenses 'THIRD-PARTY.md') $md.ToString()
    Write-Host ("公開版エンジン: JAR {0} 個を配置しました" -f $list.Count)
}

function Build-Helper {
    if (-not $JdkHome) { throw 'JDK を -JdkHome で指定してください（17 以上）' }
    $javac = Join-Path $JdkHome 'bin\javac.exe'
    $jar = Join-Path $JdkHome 'bin\jar.exe'
    if (-not (Test-Path -LiteralPath $javac)) { throw "javac.exe がありません: $javac" }
    $work = Join-Path $PSScriptRoot 'work'
    if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
    $out = Join-Path $engine 'helper'
    New-Item -ItemType Directory -Force -Path $out | Out-Null

    # API の下限を保証するため、古い側（8.1.0 対応構成）に対してコンパイルする
    $cp = @($lock.artifacts | Where-Object { $_.profile -ne 'eap-8.1.9' } | ForEach-Object { Get-Artifact $_ }) -join ';'
    foreach ($part in 'boot', 'launch', 'engine') {
        $src = @(Get-ChildItem -LiteralPath (Join-Path $root "src\java\$part") -Recurse -Filter *.java | ForEach-Object { $_.FullName })
        $classes = Join-Path $work $part
        New-Item -ItemType Directory -Force -Path $classes | Out-Null
        Invoke-Tool $javac (@('--release', '17', '-encoding', 'UTF-8', '-Xlint:all,-options,-processing,-classfile,-deprecation', '-g', '-cp', $cp, '-d', $classes) + $src)
        $target = Join-Path $out "jspaudit-$part.jar"
        if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Force }
        Invoke-Tool $jar @('--create', '--file', $target, "--date=$jarDate", '-C', $classes, '.')
    }
    Remove-Item -LiteralPath $work -Recurse -Force
    Write-Host "ヘルパー: $out に 3 個の JAR を作成しました"
}

New-Item -ItemType Directory -Force -Path $cache | Out-Null
if (-not $HelperOnly) { Build-Public }
Build-Helper
