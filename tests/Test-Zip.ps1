# 配布 ZIP を展開し、JDK だけで推定できることを確かめる。
param([string]$ResultDir, [string]$ToolRoot, [Parameter(Mandatory = $true)][string]$JdkHome, [Parameter(Mandatory = $true)][string]$WorkRoot, [string]$Zip)
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
if (-not $ResultDir) { $ResultDir = Join-Path $PSScriptRoot 'results' }
if (-not $ToolRoot) { $ToolRoot = Split-Path -Parent $PSScriptRoot }
Import-Module (Join-Path $ToolRoot 'modules\JspAudit.Core.psm1') -Force -DisableNameChecking
Import-Module (Join-Path $PSScriptRoot 'lib\TestLib.psm1') -Force -DisableNameChecking
Import-JspAuditCore
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
if (-not $Zip) { $Zip = Join-Path $ToolRoot "dist\JspAudit_v$(Get-JspAuditVersion).zip" }
Start-TestGroup 'Zip' $ResultDir

# --- 展開（エクスプローラーの「すべて展開」と同じ機能を使う） ---
$dir = Join-Path $WorkRoot ('配布 確認 (A&B) ' + [guid]::NewGuid().ToString('N').Substring(0, 6))
[void][IO.Directory]::CreateDirectory($dir)
$z = [IO.Compression.ZipFile]::OpenRead($Zip); $count = @($z.Entries | Where-Object { $_.Name }).Count; $z.Dispose()
try { $shell = New-Object -ComObject Shell.Application }
catch {
    if ($_.Exception.GetBaseException().HResult -notin -2146959355, -2147221164, -2147024891) { throw }
    $shell = $null
}
if ($shell) {
    $shell.NameSpace($dir).CopyHere($shell.NameSpace($Zip).Items(), 0x4 + 0x10 + 0x400)
    $limit = (Get-Date).AddSeconds(90)
    while (@(Get-ChildItem -LiteralPath $dir -Recurse -File).Count -lt $count -and (Get-Date) -lt $limit) { Start-Sleep -Milliseconds 300 }
    Start-Sleep -Milliseconds 500
} else {
    Add-Skipped 'A-zip-shell' 'エクスプローラーで展開する' 'Shell.Application を起動できないため、.NET で展開しました。'
    [IO.Compression.ZipFile]::ExtractToDirectory($Zip, $dir)
}
$tool = @(Get-ChildItem -LiteralPath $dir -Directory)[0].FullName
function Test-Files { $n = 0; foreach ($l in [IO.File]::ReadAllLines((Join-Path $tool 'FILES.sha256'))) { $h, $p = $l -split '  ', 2; if ((Get-FileHash -LiteralPath (Join-Path $tool $p.Replace('/', '\'))).Hash -ne $h) { $n++ } }; $n }
Add-Case 'A-zip-extract' '日本語・空白・括弧・& を含む場所へ全ファイルを展開でき、SHA-256 が一覧と一致する' "$count/0" "$(@(Get-ChildItem -LiteralPath $tool -Recurse -File).Count)/$(Test-Files)" $tool
$bin = @(Get-ChildItem -LiteralPath $tool -Recurse -File | Where-Object { [Array]::IndexOf([IO.File]::ReadAllBytes($_.FullName), [byte]0) -ge 0 })
$jars = @(Get-ChildItem -LiteralPath $tool -Recurse -Filter *.jar)
Add-Case 'A-zip-text' '配布ファイルはすべてテキスト' 0 $bin.Count
Add-Case 'A-zip-startup' '配布物に起動用の外部メッセージを含めない' 0 @(Get-ChildItem -LiteralPath (Join-Path $tool 'docs') -Filter 'startup-*.txt').Count
Add-Case 'A-zip-clean' 'JAR・取得キャッシュ・作業データ・WAR を含まない' '0/False/0' "$($jars.Count)/$((Test-Path -LiteralPath (Join-Path $tool 'build\cache')) -or (Test-Path -LiteralPath (Join-Path $tool 'dist')))/$(@(Get-ChildItem -LiteralPath $tool -Recurse -File | Where-Object { $_.Extension -in '.war', '.log', '.class' }).Count)" "$($jars.Count) 個の JAR"

# 配布先にあるツールだけで実行する。
$wars = Join-Path $WorkRoot '入力 (WAR&JSP)'
[void](& (Join-Path $tool 'tests\New-TestWar.ps1') -OutDir $wars -Name container)
foreach ($v in 'JAVA_HOME', 'JBOSS_HOME', 'EAP_HOME', 'M2_HOME', 'MAVEN_HOME', 'CLASSPATH', 'HTTP_PROXY', 'HTTPS_PROXY') { [Environment]::SetEnvironmentVariable($v, $null) }
$env:PATH = "$env:SystemRoot\System32;$env:SystemRoot"
# 日本語や記号を含む作業フォルダーも試す。
$work = Join-Path $WorkRoot '作業 (jar&class) 100%'
$run = Start-Audit @{ War = (Join-Path $wars 'container.war'); OutDir = (Join-Path $WorkRoot '出力 (結果&記録)'); WorkDir = $work; Java = $JdkHome; TrustWar = $true } $tool
# 動いている間、このツールのプロセスが開いた TCP 接続を採取する
$seen = @{}; $connections = @{}; $samples = 0
while (-not $run.Done.IsCompleted) {
    foreach ($l in & "$env:SystemRoot\System32\netstat.exe" -ano -p TCP) {
        $c = $l.Trim() -split '\s+'
        if ($c.Count -ge 5 -and $c[0] -eq 'TCP') { $connections[$c[-1]] = $true }
    }
    if ($LASTEXITCODE -ne 0) { throw 'netstat で TCP 接続を確認できません。' }
    $samples++
    Start-Sleep -Milliseconds 100
}
$r = Wait-Audit $run
$d = $r.Data
$u = Get-Unit $d 'estNew' '/a.jsp'
Add-Case 'A-zip-compile' '配布 ZIP と JDK だけで、メソッド長の推定に成功する' '0/完全測定/True' "$($r.Exit)/$($u.state)/$($u.max -gt 0)" "M=$($u.max)、$($r.Info.excel)"
# CLI と各版の JVM を実際の PID で照合する。コマンド行の部分一致で別の試験を拾わない。
$seen[[string]$run.ProcessId] = $true
$launches = 0
foreach ($log in Get-ChildItem -LiteralPath (Join-Path $r.Info.output 'logs') -Filter 'engine_*.log') {
    foreach ($line in Get-Content -LiteralPath $log.FullName -Encoding UTF8) {
        if ($line -match '^==== JVM PID (\d+)$') { $seen[$Matches[1]] = $true; $launches++ }
    }
}
$talk = @($seen.Keys | Where-Object { $connections.ContainsKey($_) })
# 終了済み JVM の PID は再利用される場合がある。起動数は各ログから数える。
Add-Case 'A-zip-offline' "CLI と、両版の測定に使う 2 つの JVM（変更前の設定、設定を変えた 7 通り）が、TCP 接続を開かない（$samples 回採取）" '2/0' "$launches/$($talk.Count)"
Add-Case 'A-zip-jdk' '推定プログラムを作業フォルダーに作る' 1 (@(Get-ChildItem -LiteralPath $work -Recurse -Filter 'jspaudit-estimator.jar').Count)
Add-Case 'A-zip-readonly' '実行しても、展開したファイルは変わらず、増えない' "$count/0" "$(@(Get-ChildItem -LiteralPath $tool -Recurse -File).Count)/$(Test-Files)"
$net = @(Get-ChildItem -LiteralPath (Join-Path $tool 'src'), (Join-Path $tool 'modules'), (Join-Path $tool 'JspAudit.ps1') -Recurse -File | Select-String -Pattern 'WebClient|HttpClient|WebRequest|TcpClient|java\.net\.(Socket|http|HttpURLConnection)|openConnection|Invoke-RestMethod' | ForEach-Object { "$($_.Filename):$($_.LineNumber)" })
Add-Case 'A-zip-nonet' '実行時のソースに、ネットワークへ接続する処理がない' '' ($net -join ', ')
Complete-TestGroup
