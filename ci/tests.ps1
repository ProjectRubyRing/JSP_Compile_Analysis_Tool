# 検証専用: JAR を取得せずに動かせる試験を、独立した組ごとに並行して動かす
param([string]$Jdk, [switch]$Only)
$t = 'D:\v\work'; $res = 'D:\v\res'; $queue = New-Object Collections.Queue
$all = 'Existing-Provenance', 'Modes-Estimate', 'Trap-Stuck', 'Trap-Cancel', 'Passive-Output', 'Passive-Input', 'Existing-Damaged', 'Existing-Mapping', 'Passive-NoJdk', 'Bat', 'Unit'
if ($Only) { $all = 'Existing-Provenance', 'Existing-Damaged', 'Existing-Mapping', 'Unit' }
foreach ($g in $all) { $queue.Enqueue($g) }
$running = @()
while ($queue.Count -or $running.Count) {
    while ($queue.Count -and $running.Count -lt 3) {
        $g = $queue.Dequeue(); $n, $part = $g -split '-', 2
        $a = "-NoProfile -ExecutionPolicy RemoteSigned -File $t\tests\Test-$n.ps1 -ToolRoot $t -ResultDir $res"
        if ($n -ne 'Unit') { [void][IO.Directory]::CreateDirectory("D:\v\tw\$g"); $a += " -JdkHome `"$Jdk`" -WorkRoot D:\v\tw\$g" }
        if ($part) { $a += " -Part $part" }
        $p = Start-Process powershell.exe -ArgumentList $a -NoNewWindow -PassThru -RedirectStandardOutput "$res\$g.log" -RedirectStandardError "$res\$g.log.err"
        [void]$p.Handle; $running += @{ G = $g; P = $p }
    }
    Start-Sleep -Milliseconds 300
    $running = @(foreach ($r in $running) { if ($r.P.HasExited) { "END $($r.G) exit=$($r.P.ExitCode)" | Out-Host } else { $r } })
}
