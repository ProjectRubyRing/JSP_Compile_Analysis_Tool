# 検証専用: 直す前後を同じ入力で交互に動かし、所要時間と結果を残す
param([string]$Mode, [string]$Jdk)
$fix = 'D:\v\work\build\cache\fixtures'
$zips = @{ OldZip = "$fix\jboss-eap-8.1.0.zip"; NewZip = "$fix\jboss-eap-8.1.9-maven-repository.zip" }
[void][IO.Directory]::CreateDirectory('D:\v\out')
function Run([string]$Tool, [string]$War, [string]$Tag) {
    $a = @('-NoProfile', '-File', "D:\v\$Tool\JspAudit.ps1", '-Cli', '-War', "D:\v\wars\$War.war", '-TrustWar', '-Mode', $Mode, '-Java', $Jdk, '-OutDir', "D:\v\out\$Tag", '-WorkDir', "D:\v\work-$Tool")
    if ($Mode -eq 'Zip') { foreach ($k in $zips.Keys) { $a += "-$k"; $a += $zips[$k] } }
    $w = [Diagnostics.Stopwatch]::StartNew()
    $o = & powershell.exe @a 2>&1 | Out-String
    $code = $LASTEXITCODE
    $dir = @(Get-ChildItem "D:\v\out\$Tag" -Directory -ErrorAction SilentlyContinue)
    $inner = if ($dir) { $j = [IO.File]::ReadAllText((Join-Path $dir[0].FullName 'data\result.json')); $q = foreach ($n in 'startedAt', 'finishedAt') { [DateTimeOffset]::Parse([regex]::Match($j, "`"$n`":\s*`"([^`"]+)").Groups[1].Value) }; [Math]::Round(($q[1] - $q[0]).TotalSeconds, 1) }
    "TIME $Mode $War $Tool exit=$code wall=$([Math]::Round($w.Elapsed.TotalSeconds, 1)) inner=$inner"
    [IO.File]::WriteAllText("D:\v\out\$Tag.txt", $o)
    foreach ($d in $dir) { if (Test-Path "$($d.FullName)\logs") { Remove-Item "$($d.FullName)\logs" -Recurse -Force } }
}
"CPU $([Environment]::ProcessorCount) MEM $([Math]::Round((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1GB, 1))GB"
# 1 回目は補助プログラムの用意を含むため、別に数える
Run base case_ok warm-base; Run work case_ok warm-work
foreach ($i in 1, 2) { Run base main "main-base-$i"; Run work main "main-work-$i" }
Run base large 'large-base'; Run work large 'large-work'
foreach ($c in 'case_all', 'case_none', 'case_mix') { Run work $c $c }
