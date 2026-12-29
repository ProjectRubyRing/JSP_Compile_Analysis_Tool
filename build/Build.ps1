<#
.SYNOPSIS
    ソースや依存を変えたときの作業をまとめたスクリプト。測定するだけなら使わない。
.DESCRIPTION
    -Task で作業を選ぶ。
      Engine   公開版エンジン（Jastow / ECJ など）と Java ヘルパーを engine フォルダーに組み立てる。
               dependencies.json に書かれた座標の JAR を Maven Central から取得し、SHA-256 を照合してから
               JBoss Modules 形式のフォルダーへ配置する。ヘルパーは src\java のソースからビルドする。
               JAR はどれも Base64 のテキスト（*.jar.b64）にして置き、復元したときの SHA-256 を engine\jars.sha256 に書く。
               取得済みの JAR は build\cache に残るので、2 回目以降はネットワークなしでも実行できる。
      Base64   バイナリファイルを Base64 のテキスト（*.b64）にする。*.b64 を渡すと、元のファイルに戻す。
               このリポジトリには JAR や Excel などのバイナリを入れず、Base64 のテキストにして入れる。
               出力先に同じ名前のファイルがあれば上書きする。作ったファイルのパスを出力する。
      DistZip  内容を検査してから、配布用 ZIP を dist フォルダーに作る。
      Sample   試験用 WAR を実際に測定し、報告書のサンプルを samples に作る（Base64 のテキスト）。
               値は測定結果のまま。作業フォルダーや EAP_HOME など、この PC に固有のパスの表記だけを置き換える。
.EXAMPLE
    powershell.exe -NoProfile -File build\Build.ps1 -Task Engine -JdkHome "C:\Program Files\Java\jdk-21"
.EXAMPLE
    powershell.exe -NoProfile -File build\Build.ps1 -Task Base64 samples\*.b64 -OutDir C:\work
    サンプルの報告書を Excel ファイルに戻す。
.EXAMPLE
    powershell.exe -NoProfile -File build\Build.ps1 -Task Base64 C:\work\new.jar -OutDir engine\helper
    engine\helper\new.jar.b64 を作る。
.EXAMPLE
    powershell.exe -NoProfile -File build\Build.ps1 -Task DistZip
.EXAMPLE
    powershell.exe -NoProfile -File build\Build.ps1 -Task Sample -JdkHome <JDK 21> -OldHome <EAP 8.1.0> -NewHome <EAP 8.1.9>
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][ValidateSet('Engine', 'Base64', 'DistZip', 'Sample')][string]$Task,
    # Base64: 変換するファイル。ワイルドカードも使える
    [Parameter(Position = 0)][string[]]$Path,
    # Base64・DistZip: 出力先のフォルダー。省略すると、Base64 は元のファイルと同じ場所、DistZip は dist
    [string]$OutDir,
    # Engine・Sample: コンパイルに使う JDK（Engine は 17 以上で、省略時は JAVA_HOME。Sample は 21 で、省略できない）
    [string]$JdkHome,
    # Engine: ヘルパーだけを作り直す
    [switch]$HelperOnly,
    # Engine: ネットワークを使わない（build\cache に無い JAR があれば失敗する）
    [switch]$Offline,
    # Sample: 測定に使う EAP_HOME と、作業場所
    [string]$OldHome,
    [string]$NewHome,
    [string]$WorkRoot
)
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

# ================================================================================================
# Base64: バイナリと Base64 の変換
# ================================================================================================

function Convert-Base64 {
    param(
        # 変換するファイル。ワイルドカードも使える
        [Parameter(Mandatory = $true, Position = 0)][string[]]$Path,
        # 出力先のフォルダー。省略すると、元のファイルと同じ場所
        [string]$OutDir
    )
    if ($OutDir) {
        $OutDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutDir)
        [void][IO.Directory]::CreateDirectory($OutDir)
    }
    foreach ($p in $Path) {
        $files = @(if (Test-Path -LiteralPath $p) { Get-Item -LiteralPath $p } else { Get-Item -Path $p })
        if ($files.Count -eq 0) { throw "ファイルが見つからない: $p" }
        foreach ($f in $files) {
            $dir = if ($OutDir) { $OutDir } else { $f.DirectoryName }
            if ($f.Extension -eq '.b64') {
                $out = Join-Path $dir $f.BaseName
                try { $bytes = [Convert]::FromBase64String([IO.File]::ReadAllText($f.FullName)) } catch { throw "Base64 として読めない: $($f.FullName)" }
                [IO.File]::WriteAllBytes($out, $bytes)
            } else {
                $out = Join-Path $dir ($f.Name + '.b64')
                # 76 文字ごとに改行する。1 行が長すぎると、開けないエディターや差分表示がある
                [IO.File]::WriteAllText($out, [Convert]::ToBase64String([IO.File]::ReadAllBytes($f.FullName), 'InsertLineBreaks') + "`r`n", [Text.Encoding]::ASCII)
            }
            $out
        }
    }
}

# ================================================================================================
# Engine: 公開版エンジンと Java ヘルパー
# ================================================================================================

$cache = Join-Path $PSScriptRoot 'cache'
$engine = Join-Path $root 'engine'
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
    [void]$b.AppendLine('<!-- Build.ps1 が build\dependencies.json から生成。依存関係は EAP 8.1 の同名モジュールに合わせている。 -->')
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
        [void](Convert-Base64 $file -OutDir $dir)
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
    [void]$md.AppendLine('公開版エンジンの JAR は、すべて Maven Central（' + $lock.repository + '）から取得した無改変のファイルです。Base64 のテキスト（`*.jar.b64`）にして収めてあり、復元すると下の表の SHA-256 と一致します。JBoss EAP の製品バイナリは含みません。')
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
    $all = Join-Path $work 'all'
    New-Item -ItemType Directory -Force -Path $all | Out-Null
    Invoke-Tool $javac @('--release', '17', '-encoding', 'UTF-8', '-Xlint:all,-options,-processing,-classfile,-deprecation', '-g', '-cp', $cp, '-d', $all, (Join-Path $root 'src\java\JspAuditHelper.java'))
    foreach ($part in 'boot', 'launch', 'engine') {
        # ソースは 1 つでも、別々のクラスローダーで読み込めるよう、JAR はクラス名で 3 つに分ける
        $classes = Join-Path $work $part
        New-Item -ItemType Directory -Force -Path (Join-Path $classes 'jspaudit') | Out-Null
        Get-ChildItem -LiteralPath (Join-Path $all 'jspaudit') -Filter *.class | Where-Object {
            $top = $_.BaseName.Split('$')[0]
            $part -eq $(if ($top -eq 'Main') { 'boot' } elseif ($top -eq 'ModuleLauncher') { 'launch' } else { 'engine' })
        } | Copy-Item -Destination (Join-Path $classes 'jspaudit')
        $target = Join-Path $work "jspaudit-$part.jar"
        Invoke-Tool $jar @('--create', '--file', $target, "--date=$jarDate", '-C', $classes, '.')
        [void](Convert-Base64 $target -OutDir $out)
    }
    Remove-Item -LiteralPath $work -Recurse -Force
    Write-Host "ヘルパー: $out に 3 個の JAR を作成しました"
}

function Write-JarList {
    # ツールは、復元した JAR をこの一覧と照合する。1 行は「SHA-256、空白 2 つ、engine からの相対パス」
    $list = New-Object 'System.Collections.Generic.SortedDictionary[string,string]' ([StringComparer]::Ordinal)
    foreach ($f in Get-ChildItem -LiteralPath $engine -Recurse -File -Filter *.jar.b64) {
        $bytes = [Convert]::FromBase64String([System.IO.File]::ReadAllText($f.FullName))
        $list[$f.FullName.Substring($engine.Length + 1).Replace('\', '/') -replace '\.b64$', ''] = (Get-FileHash -InputStream (New-Object System.IO.MemoryStream(, $bytes)) -Algorithm SHA256).Hash.ToLowerInvariant()
    }
    Write-Utf8 (Join-Path $engine 'jars.sha256') ((@($list.Keys | ForEach-Object { "$($list[$_])  $_" }) -join "`r`n") + "`r`n")
    Write-Host ("照合用の一覧: JAR {0} 個を engine\jars.sha256 に書きました" -f $list.Count)
}

function Build-Engine {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $script:lock = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'dependencies.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    New-Item -ItemType Directory -Force -Path $cache | Out-Null
    if (-not $HelperOnly) { Build-Public }
    Build-Helper
    Write-JarList
}

# ================================================================================================
# DistZip: 配布用 ZIP
# ================================================================================================

function New-DistZip([string]$OutDir) {
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    if (-not $OutDir) { $OutDir = Join-Path $root 'dist' }
    Import-Module (Join-Path $root 'modules\JspAudit.Core.psm1') -Force -DisableNameChecking
    $name = "JspAudit_v$(Get-JspAuditVersion)"

    # --- 対象を集める（取得キャッシュ・ログ・作業物・Excel に戻したサンプルは入れない） ---
    $skip = '^(\.git|dist|build\\cache)(\\|$)|^\.gitignore$|^tests\\results\\.*\.(log|err)$|^samples\\.*\.xlsx$'
    $files = @(Get-ChildItem -LiteralPath $root -Recurse -File | ForEach-Object { [pscustomobject]@{ Path = $_.FullName; Rel = $_.FullName.Substring($root.Length + 1) } } | Where-Object { $_.Rel -notmatch $skip } | Sort-Object Rel)

    # --- 検査 ---
    $bad = New-Object System.Collections.ArrayList
    foreach ($n in 'Start-JspAudit.bat', 'JspAudit.ps1', 'README.md', 'modules\JspAudit.Core.psm1', 'modules\JspAudit.Gui.psm1', 'src\cs\JspAuditCore.cs', 'src\cs\JspAuditReport.cs', 'src\java\JspAuditHelper.java', 'src\java\JspAuditEstimator.java', 'engine\estimate\api-stubs.txt', 'engine\estimate\taglibs.txt', 'docs\startup-help.txt', 'docs\startup-10.txt', 'docs\startup-11.txt', 'docs\startup-12.txt', 'docs\startup-13.txt', 'docs\BUILD.md',
        'engine\helper\jspaudit-boot.jar.b64', 'engine\helper\jspaudit-launch.jar.b64', 'engine\helper\jspaudit-engine.jar.b64', 'engine\jars.sha256', 'engine\public\catalog.json', 'engine\eap-implicit-modules.tsv',
        'engine\licenses\THIRD-PARTY.md', 'build\dependencies.json', 'build\Build.ps1', 'tests\Run-Tests.ps1', 'tests\New-TestWar.ps1', 'tests\results\RESULTS.md') {
        if (@($files | Where-Object { $_.Rel -eq $n }).Count -eq 0) { [void]$bad.Add("必要なファイルがない: $n") }
    }
    if (@($files | Where-Object { $_.Rel -like 'samples\*.xlsx.b64' }).Count -eq 0) { [void]$bad.Add('samples にサンプル Excel がない') }
    foreach ($f in $files) {
        $ext = [IO.Path]::GetExtension($f.Rel).ToLowerInvariant()
        $b = [IO.File]::ReadAllBytes($f.Path)
        if ([Array]::IndexOf($b, [byte]0) -ge 0) { [void]$bad.Add("バイナリファイルがある（build\Build.ps1 -Task Base64 で Base64 のテキストにする）: $($f.Rel)") }
        if ($ext -in '.ps1', '.psm1', '.bat') {
            $hasBom = $b.Length -ge 3 -and $b[0] -eq 0xEF -and $b[1] -eq 0xBB -and $b[2] -eq 0xBF
            $text = [Text.Encoding]::UTF8.GetString($b)
            if ([regex]::IsMatch($text, '(?<!\r)\n')) { [void]$bad.Add("改行が CRLF ではない: $($f.Rel)") }
            if ($ext -eq '.bat') { if (@($b | Where-Object { $_ -gt 0x7E }).Count) { [void]$bad.Add("ASCII 以外の文字がある: $($f.Rel)") } }
            elseif (-not $hasBom) { [void]$bad.Add("BOM がない: $($f.Rel)") }
        }
    }
    $lock = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'dependencies.json'), [Text.Encoding]::UTF8) | ConvertFrom-Json
    $known = @{}; foreach ($a in $lock.artifacts) { $known[$a.sha256] = "$($a.artifactId)-$($a.version).jar" }
    $listed = @{}; foreach ($l in [IO.File]::ReadAllLines((Join-Path $root 'engine\jars.sha256'))) { $h, $p = $l -split '  ', 2; $listed["engine\$($p.Replace('/', '\')).b64"] = $h }
    foreach ($f in @($files | Where-Object { $_.Rel -like '*.jar.b64' })) {
        if ($f.Rel -match 'redhat') { [void]$bad.Add("製品の JAR が混ざっている: $($f.Rel)") }
        $want = $listed[$f.Rel]; [void]$listed.Remove($f.Rel)
        try { $jar = New-Object IO.MemoryStream(, [Convert]::FromBase64String([IO.File]::ReadAllText($f.Path))) }
        catch { [void]$bad.Add("Base64 として読めない: $($f.Rel)"); continue }
        $h = (Get-FileHash -InputStream $jar).Hash.ToLowerInvariant()
        if ($f.Rel -like 'engine\*' -and $h -ne $want) { [void]$bad.Add("engine\jars.sha256 と一致しない JAR: $($f.Rel)") }
        if ($f.Rel -like 'engine\public\*') {
            if (-not $known.ContainsKey($h)) { [void]$bad.Add("dependencies.json にない JAR: $($f.Rel)") } else { [void]$known.Remove($h) }
        }
        $jar.Position = 0
        $z = New-Object IO.Compression.ZipArchive($jar)
        try {
            $m = $z.GetEntry('META-INF/MANIFEST.MF')
            if ($m) { $r = New-Object IO.StreamReader($m.Open()); $t = $r.ReadToEnd(); $r.Dispose(); if ($t -match '(?m)^(Implementation|Bundle|Specification)-Version: .*redhat') { [void]$bad.Add("製品の JAR が混ざっている（マニフェスト）: $($f.Rel)") } }
        } finally { $z.Dispose() }
    }
    foreach ($k in $known.Keys) { [void]$bad.Add("engine\public に足りない JAR: $($known[$k])") }
    foreach ($k in $listed.Keys) { [void]$bad.Add("engine\jars.sha256 にあるのに、ファイルがない: $k") }
    $long = @($files | Where-Object { $_.Rel.Length -gt 150 })
    if ($long.Count) { [void]$bad.Add("パスが長すぎる: $($long[0].Rel)") }
    if ($bad.Count) { $bad | ForEach-Object { Write-Host "NG: $_" }; throw "検査で $($bad.Count) 件の問題が見つかったため、ZIP を作らなかった" }

    # --- ZIP ---
    [void][IO.Directory]::CreateDirectory($OutDir)
    $zipPath = Join-Path $OutDir "$name.zip"
    if (Test-Path -LiteralPath $zipPath) { [IO.File]::Delete($zipPath) }
    $list = New-Object System.Text.StringBuilder
    $fs = [IO.File]::Open($zipPath, 'CreateNew')
    $zip = New-Object System.IO.Compression.ZipArchive($fs, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($f in $files) {
            $entry = $zip.CreateEntry("$name/" + $f.Rel.Replace('\', '/'), [System.IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = [IO.File]::GetLastWriteTime($f.Path)
            $s = $entry.Open(); $in = [IO.File]::OpenRead($f.Path)
            try { $in.CopyTo($s) } finally { $in.Dispose(); $s.Dispose() }
            [void]$list.Append((Get-FileHash -LiteralPath $f.Path).Hash.ToLowerInvariant()).Append('  ').Append($f.Rel.Replace('\', '/')).Append("`r`n")
        }
        $s = $zip.CreateEntry("$name/FILES.sha256").Open()
        $b = (New-Object Text.UTF8Encoding($false)).GetBytes($list.ToString()); $s.Write($b, 0, $b.Length); $s.Dispose()
    } finally { $zip.Dispose(); $fs.Dispose() }
    $hash = (Get-FileHash -LiteralPath $zipPath).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText("$zipPath.sha256", "$hash  $name.zip`r`n", (New-Object Text.UTF8Encoding($false)))
    '{0}（{1:N0} bytes、{2} ファイル）' -f $zipPath, (Get-Item -LiteralPath $zipPath).Length, ($files.Count + 1)
    "SHA-256 $hash"
}

# ================================================================================================
# Sample: 報告書のサンプル
# ================================================================================================

function New-Sample([string]$JdkHome, [string]$OldHome, [string]$NewHome, [string]$WorkRoot) {
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    if (-not $WorkRoot) { $WorkRoot = Join-Path ([IO.Path]::GetTempPath()) ('jspaudit-sample-' + [guid]::NewGuid().ToString('N').Substring(0, 8)) }
    [void][IO.Directory]::CreateDirectory($WorkRoot)
    Import-Module (Join-Path $root 'modules\JspAudit.Core.psm1') -Force -DisableNameChecking
    Import-Module (Join-Path $root 'tests\lib\TestLib.psm1') -Force -DisableNameChecking
    Import-JspAuditCore
    [void](& (Join-Path $root 'tests\New-TestWar.ps1') -OutDir $WorkRoot -Name main)
    $war = Join-Path $WorkRoot 'sample.war'; Copy-Item -LiteralPath (Join-Path $WorkRoot 'main.war') -Destination $war -Force
    $base = @{ War = $war; OutDir = (Join-Path $WorkRoot 'out'); WorkDir = (Join-Path $WorkRoot 'work'); Java = $JdkHome; TrustWar = $true }
    $jobs = [ordered]@{ 'sample_public-only.xlsx' = (Start-Audit $base $root) }
    if ($OldHome -and $NewHome) { $p = $base.Clone(); $p.OldHome = $OldHome; $p.NewHome = $NewHome; $p.IncludePublic = $true; $jobs['sample_products.xlsx'] = Start-Audit $p $root }

    $map = @{ $WorkRoot = 'C:\work'; $root = 'C:\JspAudit'; $JdkHome.TrimEnd('\') = 'C:\Program Files\Java\jdk-21' }
    if ($OldHome) { $map[$OldHome.TrimEnd('\')] = 'D:\eap-8.1.0' }
    if ($NewHome) { $map[$NewHome.TrimEnd('\')] = 'D:\eap-8.1.9' }
    $order = @($map.Keys | Sort-Object Length -Descending)
    foreach ($n in $jobs.Keys) {
        $r = Wait-Audit $jobs[$n]
        if ($r.Exit -notin 0, 1) { throw "測定に失敗した: $($r.Text)" }
        $out = Join-Path $WorkRoot $n
        Copy-Item -LiteralPath $r.Info.excel -Destination $out -Force
        $z = [IO.Compression.ZipFile]::Open($out, 'Update')
        try {
            foreach ($e in @($z.Entries | Where-Object { $_.FullName -like '*.xml' })) {
                $s = New-Object IO.StreamReader($e.Open(), [Text.Encoding]::UTF8); $t = $s.ReadToEnd(); $s.Dispose()
                $u = $t
                foreach ($k in $order) { $u = [regex]::Replace($u, [regex]::Escape($k), $map[$k].Replace('$', '$$'), 'IgnoreCase') }
                if ($u -ceq $t) { continue }
                $name = $e.FullName; $e.Delete()
                $w = New-Object IO.StreamWriter($z.CreateEntry($name, [System.IO.Compression.CompressionLevel]::Optimal).Open(), (New-Object Text.UTF8Encoding($false))); $w.Write($u); $w.Dispose()
            }
        } finally { $z.Dispose() }
        $left = @((Read-Xlsx $out).Values | ForEach-Object { $_.Values } | Where-Object { $_[0] -eq 's' -and $_[1] -like "*$env:USERNAME*" }).Count
        if ($left) { throw "この PC に固有のパスが残っている: $n（$left セル）" }
        '{0}（元の Excel は {1:N0} bytes）' -f (Convert-Base64 $out -OutDir (Join-Path $root 'samples')), (Get-Item -LiteralPath $out).Length
    }
    Remove-Item -LiteralPath ('\\?\' + $WorkRoot) -Recurse -Force -ErrorAction SilentlyContinue
}

switch ($Task) {
    'Engine' {
        if (-not $JdkHome) { $JdkHome = $env:JAVA_HOME }
        Build-Engine
    }
    'Base64' {
        if (-not $Path) { throw '変換するファイルを指定してください' }
        Convert-Base64 $Path -OutDir $OutDir
    }
    'DistZip' { New-DistZip $OutDir }
    'Sample' {
        if (-not $JdkHome) { throw 'JDK 21 を -JdkHome で指定してください' }
        New-Sample $JdkHome $OldHome $NewHome $WorkRoot
    }
}
