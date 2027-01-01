# 応答しない JSP・JVM を落とす JSP・中止の試験（F）。
param([string]$ResultDir, [string]$ToolRoot, [Parameter(Mandatory = $true)][string]$JdkHome, [Parameter(Mandatory = $true)][string]$WorkRoot,
    [ValidateSet('Stuck', 'Cancel')][string]$Part = 'Stuck')
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
if (-not $ResultDir) { $ResultDir = Join-Path $PSScriptRoot 'results' }
if (-not $ToolRoot) { $ToolRoot = Split-Path -Parent $PSScriptRoot }
Import-Module (Join-Path $ToolRoot 'modules\JspAudit.Core.psm1') -Force -DisableNameChecking
Import-Module (Join-Path $PSScriptRoot 'lib\TestLib.psm1') -Force -DisableNameChecking
Import-JspAuditCore
Start-TestGroup "Trap-$Part" $ResultDir
$wars = Join-Path $WorkRoot 'wars-trap'
[void](& (Join-Path $PSScriptRoot 'New-TestWar.ps1') -OutDir $wars -Name hang, halt, steps)
$zips = Get-FixtureZips
$base = @{ OldZip = $zips.OldZip; NewZip = $zips.NewZip; OutDir = (Join-Path $WorkRoot 'out-trap'); WorkDir = (Join-Path $WorkRoot 'work-trap'); Java = $JdkHome; TrustWar = $true }

if ($Part -eq 'Stuck') {
$jobs = @{}
foreach ($w in 'hang', 'halt') { $a = $base.Clone(); $a.War = (Join-Path $wars "$w.war"); $a.TimeoutSeconds = 10; $jobs[$w] = Start-Audit $a $ToolRoot }
foreach ($w in @(@('hang', 'タイムアウト', '*秒以内に終わらない*'), @('halt', 'JVM の強制終了', '*JVM が異常終了した*'))) {
    $r = Wait-Audit $jobs[$w[0]]
    foreach ($l in 'old', 'new') {
        $u = Get-Unit $r.Data $l '/p3-trap.jsp'
        $rest = @((Get-Lane $r.Data $l).units | Where-Object { $_.key -like '/p?.jsp' -and $_.state -eq '完全測定' }).Count
        Add-Case "F-$($w[0])-$l" "$($w[1]): 該当の 1 件だけを失敗にし、残り 6 件は測定する" 'その他の失敗/True/6' "$($u.state)/$($u.detail -like $w[2])/$rest" $u.detail
    }
}

}
if ($Part -eq 'Cancel') {
# --- 中止と再実行 ---
$q = New-JspAuditRequest @{ OldZip = $zips.OldZip; NewZip = $zips.NewZip; War = (Join-Path $wars 'steps.war'); OutDir = $base.OutDir; WorkDir = $base.WorkDir; Java = $JdkHome; TrustWar = $true; Threads = 1 }
$run = New-Object JspAudit.AuditRun((New-JspAuditPlan $q).Options)
$run.Start()
$limit = (Get-Date).AddSeconds(40)
while ($run.Progress.Done -lt 3 -and (Get-Date) -lt $limit) { Start-Sleep -Milliseconds 50 }
# この実行が起動した JVM に限って、開始時と中止後を比較する。
$ids = @()
try {
    $log = Join-Path $run.LogDir 'engine_old.log'
    if (Test-Path -LiteralPath $log) {
        $ids = @(Get-Content -LiteralPath $log -Encoding UTF8 | ForEach-Object { if ($_ -match '^==== JVM PID (\d+)$') { [int]$Matches[1] } })
    }
    $running = @(Get-Process -Name java -ErrorAction SilentlyContinue | Where-Object { $ids -contains $_.Id }).Count
} finally { $run.Cancel() }
$ended = $run.Wait(20000)
$d = Read-Json $run.JsonPath
$old = Get-Lane $d 'old'
$done = @($old.units | Where-Object { $_.state -ne '未測定' }).Count; $rest = @($old.units | Where-Object { $_.state -eq '未測定' }).Count
Add-Case 'F-cancel' '中止: 途中結果を残し、未処理数を明示して Excel も出力' "True/中止/True/True/$(@($old.units).Count)" "$ended/$($old.status)/$($done -ge 3 -and $rest -gt 0)/$(Test-Path -LiteralPath $run.ExcelPath)/$($done + $rest)" "$($old.statusReason)（処理済み $done、未処理 $rest）"
Start-Sleep -Milliseconds 500
$remaining = @(Get-Process -Name java -ErrorAction SilentlyContinue | Where-Object { $ids -contains $_.Id }).Count
Add-Case 'F-cancel-process' '中止すると、この実行で起動した JVM が終了する' '1/0' "$running/$remaining"
Add-Case 'F-cancel-exit' '中止の終了コードは 3' 3 $run.ExitCode
$q.Threads = 0
# 両版を、変更前の設定と 7 通りの組み合わせでコンパイルする。
$again = New-Object JspAudit.AuditRun((New-JspAuditPlan $q -SkipProbe).Options); $again.Start(); [void]$again.Wait(240000)
Add-Case 'F-restart' '中止後に同じ指定で再実行すると、最後まで完了する' '完了/完了' "$($again.OldLane.Status)/$($again.NewLane.Status)" $again.JsonPath
}
Complete-TestGroup
