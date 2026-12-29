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
foreach ($n in 'main', 'broken', 'empty') { $run[$n] = Start-Audit @{ War = (Join-Path $wars "$n.war"); OutDir = (Join-Path $WorkRoot 'out-excel'); WorkDir = (Join-Path $WorkRoot 'work-excel'); Mode = 'Passive' } $ToolRoot }
$books = [ordered]@{}
foreach ($f in & (Join-Path $ToolRoot 'build\Build.ps1') -Task Base64 (Join-Path $ToolRoot 'samples\*.b64') -OutDir (Join-Path $WorkRoot 'samples')) { $books["サンプル $(Split-Path -Leaf $f)"] = $f }
$books['コンパイルなし（棚卸しのみ）'] = (Wait-Audit $run.main).Info.excel
$books['壊れた WAR'] = (Wait-Audit $run.broken).Info.excel
$books['JSP がない WAR'] = (Wait-Audit $run.empty).Info.excel

$has = Test-Path -LiteralPath 'Registry::HKEY_CLASSES_ROOT\Excel.Application'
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
    if (-not $has) { Add-Skipped "G-excel-$k" "Excel で開く: $k" 'Microsoft Excel がない。Excel がある PC で tests\Run-Tests.ps1 -Group Excel を実行する。期待: 修復なしで開く'; continue }
    $o = @(& "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -File (Join-Path $PSScriptRoot 'tools\Test-ExcelFile.ps1') -Path $books[$k])
    Add-Case "G-excel-$k" "Excel で修復なしに開く。全セル Meiryo UI、結合・数式なし、固定・フィルター・A4・印刷見出しあり、概要は 1 枚: $k" 'OK' $(if ($o[-1] -like 'OK:*') { 'OK' } else { ($o | Where-Object { $_ -like 'NG:*' }) -join ' / ' }) ($o[0])
}
Complete-TestGroup
