# 検証専用: 直す前後を同じ入力で交互に動かし、所要時間と結果を残す
param([string]$Jdk, [string[]]$War)
[void][IO.Directory]::CreateDirectory('D:\v\out')
"CPU $([Environment]::ProcessorCount) MEM $([Math]::Round((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1GB, 1))GB"
function Run([string]$Tool, [string]$War) {
    $tag = "$Tool-$War"
    $a = @('-NoProfile', '-ExecutionPolicy', 'RemoteSigned', '-File', "D:\v\$Tool\JspAudit.ps1", '-Cli', '-War', "D:\v\wars\$War.war", '-TrustWar', '-Mode', 'Estimate', '-Java', $Jdk, '-OutDir', "D:\v\out\$tag", '-WorkDir', "D:\v\work-$Tool")
    $w = [Diagnostics.Stopwatch]::StartNew()
    $o = & powershell.exe @a 2>&1 | Out-String
    $code = $LASTEXITCODE
    $dir = @(Get-ChildItem "D:\v\out\$tag" -Directory -ErrorAction SilentlyContinue)
    $inner = if ($dir) { $j = [IO.File]::ReadAllText((Join-Path $dir[0].FullName 'data\result.json')); $q = foreach ($n in 'startedAt', 'finishedAt') { [DateTimeOffset]::Parse([regex]::Match($j, "`"$n`":\s*`"([^`"]+)").Groups[1].Value) }; [Math]::Round(($q[1] - $q[0]).TotalSeconds, 1) }
    $left = @(cmd /c dir /s /b /a-d "D:\v\work-$Tool" 2>$null).Count
    "TIME $War $Tool exit=$code wall=$([Math]::Round($w.Elapsed.TotalSeconds, 1)) inner=$inner left=$left"
    [IO.File]::WriteAllText("D:\v\out\$tag.txt", $o)
}
foreach ($c in $War) { Run base $c; Run work $c }
