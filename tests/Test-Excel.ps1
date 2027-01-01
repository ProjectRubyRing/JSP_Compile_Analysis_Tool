# 実物の Excel で報告書を開く試験（G）。修復の有無、フォント、結合、数式、印刷設定、白黒だけの配色を確かめる。Microsoft Excel が必要。
param([string]$ResultDir, [string]$ToolRoot, [string]$JdkHome, [Parameter(Mandatory = $true)][string]$WorkRoot)
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
if (-not $ResultDir) { $ResultDir = Join-Path $PSScriptRoot 'results' }
if (-not $ToolRoot) { $ToolRoot = Split-Path -Parent $PSScriptRoot }
Import-Module (Join-Path $ToolRoot 'modules\JspAudit.Core.psm1') -Force -DisableNameChecking
Import-Module (Join-Path $PSScriptRoot 'lib\TestLib.psm1') -Force -DisableNameChecking
Import-JspAuditCore
Start-TestGroup 'Excel' $ResultDir
$wars = Join-Path $WorkRoot 'wars-excel'
[void](& (Join-Path $PSScriptRoot 'New-TestWar.ps1') -OutDir $wars -Name main, broken, empty)
$run = @{}
foreach ($n in 'main', 'broken', 'empty') { $run[$n] = Start-Audit @{ War = (Join-Path $wars "$n.war"); OutDir = (Join-Path $WorkRoot 'out-excel'); WorkDir = (Join-Path $WorkRoot 'work-excel'); Java = $JdkHome } $ToolRoot }
$books = [ordered]@{}
$zips = Get-FixtureZips
foreach ($mode in 'Estimate', 'Zip') {
    $a = @{ War = (Join-Path $wars 'main.war'); OutDir = (Join-Path $WorkRoot 'out-excel'); WorkDir = (Join-Path $WorkRoot 'work-excel'); Java = $JdkHome; TrustWar = $true; Mode = $mode }
    if ($mode -eq 'Zip') { $a += $zips }
    $run[$mode] = Start-Audit $a $ToolRoot
}
foreach ($mode in 'Estimate', 'Zip') { $books[$mode] = (Wait-Audit $run[$mode]).Info.excel }
$books['コンパイルなし（棚卸しのみ）'] = (Wait-Audit $run.main).Info.excel
$books['壊れた WAR'] = (Wait-Audit $run.broken).Info.excel
$books['JSP がない WAR'] = (Wait-Audit $run.empty).Info.excel

$unavailable = if (-not (Test-Path -LiteralPath 'Registry::HKEY_CLASSES_ROOT\Excel.Application')) { 'Microsoft Excel がインストールされていません。' }
foreach ($k in $books.Keys) {
    # 白・黒・グレーだけか（R = G = B か）を、書式の定義で確かめる
    $z = [IO.Compression.ZipFile]::OpenRead($books[$k])
    try {
        $color = @()
        foreach ($n in 'xl/styles.xml', 'xl/theme/theme1.xml') {
            $e = $z.GetEntry($n); if (-not $e) { continue }
            $s = New-Object IO.StreamReader($e.Open()); $t = $s.ReadToEnd(); $s.Dispose()
            $color += @([regex]::Matches($t, '(?:rgb|val|lastClr)="(?:FF)?([0-9A-Fa-f]{6})"') | ForEach-Object { $_.Groups[1].Value } | Where-Object { $_.Substring(0, 2) -ne $_.Substring(2, 2) -or $_.Substring(2, 2) -ne $_.Substring(4, 2) })
        }
        $macro = @($z.Entries | Where-Object { $_.FullName -like '*vba*' -or $_.FullName -like '*externalLink*' }).Count
    } finally { $z.Dispose() }
    Add-Case "G-mono-$k" "配色が白・黒・グレーだけで、マクロも外部リンクもない: $k" '/0' "$(($color | Select-Object -Unique) -join ',')/$macro"
    if (-not $unavailable) {
        $o = @(& "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -File (Join-Path $PSScriptRoot 'tools\Test-ExcelFile.ps1') -Path $books[$k])
        if ($LASTEXITCODE -eq 2 -and $o -like '*0x80080005*') { $unavailable = 'Excel を起動できませんでした（0x80080005）。' }
    }
    if ($unavailable) {
        Add-Skipped "G-excel-$k" "Excel で開く: $k" "$unavailable Excel を使用できる環境で tests\Run-Tests.ps1 -Group Excel を実行してください。"
        continue
    }
    if (-not $o.Count) { throw "Excel の確認結果を取得できませんでした（$k、終了コード $LASTEXITCODE）。" }
    Add-Case "G-excel-$k" "Excel で修復なしに開く。全セル Meiryo UI、結合・数式なし、固定・フィルター・A4・印刷見出しあり、概要は 2 枚まで: $k" 'OK' $(if ($o[-1] -like 'OK:*') { 'OK' } else { ($o | Where-Object { $_ -like 'NG:*' }) -join ' / ' }) ($o[0])
}
Complete-TestGroup
