<#
.SYNOPSIS
    内容を検査してから、配布用 ZIP を dist フォルダーに作る。
.EXAMPLE
    powershell.exe -NoProfile -File build\New-DistZip.ps1
#>
[CmdletBinding()]
param([string]$OutDir)
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$root = Split-Path -Parent $PSScriptRoot
if (-not $OutDir) { $OutDir = Join-Path $root 'dist' }
Import-Module (Join-Path $root 'modules\JspAudit.Core.psm1') -Force -DisableNameChecking
$name = "JspAudit_v$(Get-JspAuditVersion)"

# --- 対象を集める（取得キャッシュ・ログ・作業物・Excel に戻したサンプルは入れない） ---
$skip = '^(\.git|dist|build\\cache)(\\|$)|^\.gitignore$|^tests\\results\\.*\.(log|err)$|^samples\\.*\.xlsx$'
$files = @(Get-ChildItem -LiteralPath $root -Recurse -File | ForEach-Object { [pscustomobject]@{ Path = $_.FullName; Rel = $_.FullName.Substring($root.Length + 1) } } | Where-Object { $_.Rel -notmatch $skip } | Sort-Object Rel)

# --- 検査 ---
$bad = New-Object System.Collections.ArrayList
foreach ($n in 'Start-JspAudit.bat', 'JspAudit.ps1', 'README.md', 'modules\JspAudit.Core.psm1', 'modules\JspAudit.Plan.psm1', 'modules\JspAudit.Gui.psm1', 'docs\startup-help.txt', 'docs\startup-10.txt', 'docs\startup-11.txt', 'docs\startup-12.txt', 'docs\startup-13.txt', 'docs\BUILD.md',
    'engine\helper\jspaudit-boot.jar.b64', 'engine\helper\jspaudit-launch.jar.b64', 'engine\helper\jspaudit-engine.jar.b64', 'engine\jars.sha256', 'engine\public\catalog.json', 'engine\eap-implicit-modules.tsv',
    'engine\licenses\THIRD-PARTY.md', 'build\dependencies.json', 'build\Build-Engine.ps1', 'build\Convert-Base64.ps1', 'tests\Run-Tests.ps1', 'tests\New-TestWar.ps1', 'tests\results\RESULTS.md') {
    if (@($files | Where-Object { $_.Rel -eq $n }).Count -eq 0) { [void]$bad.Add("必要なファイルがない: $n") }
}
if (@($files | Where-Object { $_.Rel -like 'samples\*.xlsx.b64' }).Count -eq 0) { [void]$bad.Add('samples にサンプル Excel がない') }
foreach ($f in $files) {
    $ext = [IO.Path]::GetExtension($f.Rel).ToLowerInvariant()
    $b = [IO.File]::ReadAllBytes($f.Path)
    if ([Array]::IndexOf($b, [byte]0) -ge 0) { [void]$bad.Add("バイナリファイルがある（build\Convert-Base64.ps1 で Base64 のテキストにする）: $($f.Rel)") }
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
