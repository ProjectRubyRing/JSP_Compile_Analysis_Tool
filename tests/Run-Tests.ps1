<#
.SYNOPSIS
    試験をまとめて実行し、結果を tests\results に残す。独立した組は並行して動かす。
.DESCRIPTION
    -Group には、既定の組のほかに次を指定できる。
      Zip  配布 ZIP（dist）を展開して試す。先に build\Build.ps1 -Task DistZip を実行しておく
      Gui  画面を実際に操作する。対話できるデスクトップで、単独で実行する
.EXAMPLE
    powershell.exe -NoProfile -File tests\Run-Tests.ps1 -JdkHome "C:\Program Files\Java\jdk-21"
#>
param([Parameter(Mandatory = $true)][string]$JdkHome, [string]$OldZip, [string]$NewZip, [string]$NewManagerZip, [switch]$Offline, [string]$WorkRoot, [string]$ToolRoot, [string]$ResultDir,
    [string[]]$Group, [int]$Parallel = 0)
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$defaultGroups = @('Unit', 'Compile', 'Passive-NoJdk', 'Passive-Input', 'Passive-Output', 'Existing-Provenance', 'Existing-Damaged', 'Existing-Mapping', 'Trap-Stuck', 'Trap-Cancel', 'Modes-Estimate', 'Modes-Zip', 'Bat', 'Excel')
if (-not $Group) { $Group = $defaultGroups }
foreach ($g in $Group) {
    if ($g -notin $defaultGroups -and $g -notin 'Zip', 'Gui') { throw "指定された試験はありません: $g" }
}
$Group = @($Group | Select-Object -Unique)
# 組どうしは独立。重い処理（ツール本体の起動）の同時数は、TestLib の Start-Audit が PC 全体で、論理プロセッサの半分と空きメモリーの範囲に抑える（実測では、それ以上に増やすとかえって遅くなる）
if ($Parallel -le 0) { $Parallel = [Math]::Min(3, [Environment]::ProcessorCount) }
if (-not $ToolRoot) { $ToolRoot = Split-Path -Parent $PSScriptRoot }
if (-not $ResultDir) { $ResultDir = Join-Path $PSScriptRoot 'results' }
if (@($Group | Where-Object { $_ -notin 'Unit', 'Bat', 'Zip' }).Count) {
    & (Join-Path $PSScriptRoot 'Build-Fixtures.ps1') -JdkHome $JdkHome -Offline:$Offline
}
# 指定済みの作業場所は消さず、今回新設した一時フォルダーだけを片付ける。
$temporary = -not $WorkRoot
$tempParent = [IO.Path]::GetTempPath()
if ($temporary) { $WorkRoot = Join-Path $tempParent ('jspaudit-tests-' + [guid]::NewGuid().ToString('N').Substring(0, 8)) }
elseif (@($Group | Where-Object { Test-Path -LiteralPath (Join-Path $WorkRoot $_) }).Count) {
    $WorkRoot = Join-Path $WorkRoot ('run-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
}
$WorkRoot = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($WorkRoot)
$ResultDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ResultDir)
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
        if ($g -eq 'Modes-Zip') {
            foreach ($key in 'OldZip','NewZip','NewManagerZip') {
                $value = Get-Variable -Name $key -ValueOnly
                if ($value) { $arg += " -$key `"$value`"" }
            }
        }
        $log = Join-Path $ResultDir "$g.log"
        $p = Start-Process -FilePath "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -ArgumentList $arg -NoNewWindow -PassThru -RedirectStandardOutput $log -RedirectStandardError "$log.err"
        [void]$p.Handle
        [void]$running.Add(@{ Group = $g; Process = $p; Log = $log })
    }
    Start-Sleep -Milliseconds 300
    foreach ($r in @($running)) {
        if (-not $r.Process.HasExited) { continue }
        $running.Remove($r)
        $r.Process.WaitForExit()
        $lines = [IO.File]::ReadAllLines($r.Log, [Console]::OutputEncoding)
        $err = [IO.File]::ReadAllLines("$($r.Log).err", [Console]::OutputEncoding)
        foreach ($l in $lines) { if ($l -notlike '`[ OK*') { $l } }
        if ($err.Count) { $err }
        if ($lines.Count -eq 0 -or $lines[-1] -notlike "$($r.Group): 合格*") {
            "$($r.Group): 途中で終わった（終了コード $($r.Process.ExitCode)）"
            $failed++
        } elseif ($r.Process.ExitCode -ne 0) { $failed++ }
        $r.Process.Dispose()
    }
}
# 並行して動く別の組がハンドルを引き継ぐので、空のエラー出力は全部終わってから消す
foreach ($f in Get-ChildItem -LiteralPath $ResultDir -Filter '*.log.err') { if ($f.Length -eq 0) { Remove-Item -LiteralPath $f.FullName } }
& (Join-Path $PSScriptRoot 'New-ResultReport.ps1') -ResultDir $ResultDir -JdkHome $JdkHome -Replace @{ $WorkRoot = '<作業場所>' }
if ($temporary) {
    $actual = (Resolve-Path -LiteralPath $WorkRoot).ProviderPath
    if ((Split-Path -Parent $actual) -ne $tempParent.TrimEnd('\') -or (Split-Path -Leaf $actual) -notmatch '^jspaudit-tests-[0-9a-f]{8}$') { throw "一時フォルダーの場所を確認できません: $actual" }
    Remove-Item -LiteralPath $actual -Recurse -Force
}
if ($failed) { "不合格を含む組: $failed"; exit 1 }
'すべて合格（未実施を除く）'
