# 画面の試験（F・G）。対話できるデスクトップが必要で、実行中は実際に画面と Excel が開く。
param([string]$ResultDir, [string]$ToolRoot, [Parameter(Mandatory = $true)][string]$JdkHome, [Parameter(Mandatory = $true)][string]$WorkRoot, [switch]$NoExcel)
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
if (-not $ResultDir) { $ResultDir = Join-Path $PSScriptRoot 'results' }
if (-not $ToolRoot) { $ToolRoot = Split-Path -Parent $PSScriptRoot }
Import-Module (Join-Path $ToolRoot 'modules\JspAudit.Core.psm1') -Force -DisableNameChecking
Import-Module (Join-Path $PSScriptRoot 'lib\TestLib.psm1') -Force -DisableNameChecking
Import-JspAuditCore
Start-TestGroup 'Gui' $ResultDir
$in = Join-Path $WorkRoot '入力 (WAR&JSP)'
[void](& (Join-Path $PSScriptRoot 'New-TestWar.ps1') -OutDir $in -Name steps, container)
$shots = Join-Path $WorkRoot 'shots'
$bat = Join-Path $ToolRoot 'Start-JspAudit.bat'
function Drive([string]$Name, [hashtable]$More) {
    $a = @{ Bat = $bat; OutDir = (Join-Path $WorkRoot "出力 $Name (結果&記録)"); ShotDir = (Join-Path $shots $Name); Java = $JdkHome; Timeout = 90 }
    foreach ($k in $More.Keys) { $a[$k] = $More[$k] }
    $t = @(& (Join-Path $PSScriptRoot 'tools\Invoke-GuiTest.ps1') @a)
    $h = @{ Text = ($t -join "`n"); Out = $a.OutDir }
    foreach ($l in $t) { $p = "$l" -split ': ', 2; if ($p.Count -eq 2) { $h[$p[0]] = $p[1] } }
    $j = @(Get-ChildItem -LiteralPath $a.OutDir -Recurse -Filter result.json -ErrorAction SilentlyContinue | Select-Object -First 1)
    $h.Data = if ($j.Count) { Read-Json $j[0].FullName } else { $null }
    $h.Excel = @(Get-ChildItem -LiteralPath $a.OutDir -Recurse -Filter *.xlsx -ErrorAction SilentlyContinue).Count
    return $h
}
$r = Drive '実測' @{ Mode = 'zip モード（EAP の ZIP で実測）'; OldZip = (Get-FixtureZips).OldZip; War = (Join-Path $in 'container.war'); OpenExcel = (-not $NoExcel) }
Add-Case 'G-gui' "BAT のダブルクリック → WAR 指定 → 環境チェック → 解析開始 → 完了 → 画面を閉じる（場所: $ToolRoot）" '完了しました。/0/1' "$($r['状態'])/$($r['起動バッチの終了コード'])/$($r.Excel)" $shots
$policy = & "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -Command '$env:PSExecutionPolicyPreference = $null; Get-ExecutionPolicy'
Add-Case 'G-gui-policy' "この PC の実行ポリシー（$policy）のまま開ける。初期状態の Restricted なら、確認に Y と答えて開く" $(if ($policy -eq 'Restricted') { 'Y を押した' } else { 'なし' }) $r['実行ポリシーの確認']
Add-Case 'G-gui-measured' '画面から実コンパイルした結果に、実測値がある' '完全測定' (Get-Unit $r.Data 'old' '/a.jsp').state
if ($NoExcel) { Add-Skipped 'G-gui-excel' '「Excel を開く」で報告書が開く' 'Excel を使わない指定（-NoExcel）。Excel がある PC で、この指定なしで再実行する。期待: JspAudit_*.xlsx が開く' }
else { Add-Case 'G-gui-excel' '「Excel を開く」で報告書が開く' $true ($r['Excel が開いた'] -like '*JspAudit_container_*') $r['Excel が開いた'] }
$r = Drive '憶測モード' @{ War = (Join-Path $in 'container.war'); Mode = '憶測モード（JDK で推定）' }
Add-Case 'H-gui' '画面で憶測モードを選ぶと、JDK だけで推定し、推定値であることをどのタブでも見える位置に示す' '完了しました。/完全測定/True' "$($r['状態'])/$((Get-Unit $r.Data 'estNew' '/a.jsp').state)/$($r['参考の表示'] -like '憶測モードのメソッド長は推定値*')" $r['参考の表示']
$r = Drive '中止' @{ War = (Join-Path $in 'steps.war'); CancelAfter = 0.2 }
$left = @(foreach ($l in $r.Data.lanes) { foreach ($u in $l.units) { if ($u.state -eq '未測定' -and $u.detail -like '中止*') { $u.key } } }).Count
Add-Case 'F-gui-cancel' '画面の「中止」で止まり、途中結果と未処理数を残す' '中止しました。ここまでの結果を出力しました。/1/True' "$($r['状態'])/$($r.Excel)/$($left -gt 0)" "未処理 $left 件"
$ids = @(Get-ChildItem -LiteralPath $r.Out -Filter 'engine_*.log' -Recurse | ForEach-Object {
    Get-Content -LiteralPath $_.FullName -Encoding UTF8 | ForEach-Object { if ($_ -match '^==== JVM PID (\d+)$') { [int]$Matches[1] } }
})
$leftover = @(Get-Process -Name java -ErrorAction SilentlyContinue | Where-Object { $ids -contains $_.Id })
Add-Case 'F-gui-process' '中止した後に、この実行で起動した JVM を残さない' 'True/0' "$($ids.Count -gt 0)/$($leftover.Count)"
$r = Drive '信頼しない' @{ War = (Join-Path $in 'container.war'); Trust = 'No' }
Add-Case 'A-gui-untrusted' '信頼確認で「いいえ」なら、コンパイルせず、ファイル一覧だけを作る' '完了しました。/False/1' "$($r['状態'])/$($r.Data.compile)/$($r.Excel)"
Complete-TestGroup
