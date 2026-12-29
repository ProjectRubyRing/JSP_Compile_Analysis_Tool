<#
.SYNOPSIS
    試験をまとめて実行し、結果を tests\results に残す。独立した組は並行して動かす。
.DESCRIPTION
    -Group には、既定の組のほかに次を指定できる。
      Zip  配布 ZIP（dist）を展開して試す。先に build\Build.ps1 -Task DistZip を実行しておく
      Gui  画面を実際に操作する。対話できるデスクトップで、単独で実行する
.EXAMPLE
    powershell.exe -NoProfile -File tests\Run-Tests.ps1 -JdkHome "C:\Program Files\Java\jdk-21"
    EAP がない環境。製品を使う試験は「未実施」として記録する。
.EXAMPLE
    powershell.exe -NoProfile -File tests\Run-Tests.ps1 -JdkHome <JDK21> -OldHome D:\eap-8.1.0 -NewHome D:\eap-8.1.9
#>
param([Parameter(Mandatory = $true)][string]$JdkHome, [string]$OldHome, [string]$NewHome, [string]$WorkRoot, [string]$ToolRoot, [string]$ResultDir,
    [string[]]$Group = @('Unit', 'Public', 'Passive-NoJdk', 'Passive-Input', 'Passive-Output', 'Existing-Provenance', 'Existing-Damaged', 'Existing-Mapping', 'Trap-Stuck', 'Trap-Cancel', 'Product-Both', 'Product-Single', 'Product-Wrong', 'Modes-Estimate', 'Modes-Zip', 'Bat', 'Excel'), [int]$Parallel = 0)
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
# 組どうしは独立。重い処理（ツール本体の起動）の同時数は、TestLib の Start-Audit が PC 全体で論理プロセッサの半分までに抑える（実測では、それ以上に増やすとかえって遅くなる）
if ($Parallel -le 0) { $Parallel = [Math]::Max(2, [Environment]::ProcessorCount) }
if (-not $ToolRoot) { $ToolRoot = Split-Path -Parent $PSScriptRoot }
if (-not $ResultDir) { $ResultDir = Join-Path $PSScriptRoot 'results' }
if (-not $WorkRoot) { $WorkRoot = Join-Path ([IO.Path]::GetTempPath()) ('jspaudit-tests-' + [guid]::NewGuid().ToString('N').Substring(0, 8)) }
[void][IO.Directory]::CreateDirectory($WorkRoot); [void][IO.Directory]::CreateDirectory($ResultDir)
$queue = New-Object System.Collections.Queue
foreach ($g in $Group) { $queue.Enqueue($g) }
$running = New-Object System.Collections.ArrayList
$failed = 0
while ($queue.Count -or $running.Count) {
    while ($queue.Count -and $running.Count -lt $Parallel) {
        $g = $queue.Dequeue()
        $name = ($g -split '-')[0]
        $arg = "-NoProfile -File `"$(Join-Path $PSScriptRoot "Test-$name.ps1")`" -ToolRoot `"$ToolRoot`" -ResultDir `"$ResultDir`""
        if ($name -ne 'Unit') { $arg += " -JdkHome `"$JdkHome`" -WorkRoot `"$(Join-Path $WorkRoot $g)`""; [void][IO.Directory]::CreateDirectory((Join-Path $WorkRoot $g)) }
        if ($g -like '*-*') { $arg += " -Part $(($g -split '-')[1])" }
        if ($name -eq 'Product') { if ($OldHome) { $arg += " -OldHome `"$OldHome`"" }; if ($NewHome) { $arg += " -NewHome `"$NewHome`"" } }
        $log = Join-Path $ResultDir "$g.log"
        $p = Start-Process -FilePath "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -ArgumentList $arg -NoNewWindow -PassThru -RedirectStandardOutput $log -RedirectStandardError "$log.err"
        [void]$p.Handle
        [void]$running.Add(@{ Group = $g; Process = $p; Log = $log })
    }
    Start-Sleep -Milliseconds 300
    foreach ($r in @($running)) {
        if (-not $r.Process.HasExited) { continue }
        $running.Remove($r)
        $lines = @(Get-Content -LiteralPath $r.Log)
        $err = @(Get-Content -LiteralPath "$($r.Log).err")
        foreach ($l in $lines) { if ($l -notlike '`[ OK*') { $l } }
        if ($err.Count) { $err }
        if ($r.Process.ExitCode -ne 0) { $failed++ }
        if ($lines.Count -eq 0 -or $lines[-1] -notlike "$($r.Group): 合格*") { "$($r.Group): 途中で終わった（終了コード $($r.Process.ExitCode)）" }
    }
}
# 並行して動く別の組がハンドルを引き継ぐので、空のエラー出力は全部終わってから消す
foreach ($f in Get-ChildItem -LiteralPath $ResultDir -Filter '*.log.err') { if ($f.Length -eq 0) { Remove-Item -LiteralPath $f.FullName } }
& (Join-Path $PSScriptRoot 'New-ResultReport.ps1') -ResultDir $ResultDir -JdkHome $JdkHome -OldHome $OldHome -NewHome $NewHome -Replace @{ $WorkRoot = '<作業場所>' }
Remove-Item -LiteralPath ('\\?\' + $WorkRoot) -Recurse -Force -ErrorAction SilentlyContinue
if ($failed) { "不合格を含む組: $failed"; exit 1 }
'すべて合格（未実施を除く）'
