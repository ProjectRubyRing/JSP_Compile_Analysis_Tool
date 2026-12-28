# 配布 ZIP だけでの動作（A・G）: エクスプローラーと同じ方法で展開し、EAP もネットワークも使わずに実コンパイルできることを確かめる。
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
$dir = Join-Path $WorkRoot '配布 確認 (A&B)'
if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath ('\\?\' + $dir) -Recurse -Force }
[void][IO.Directory]::CreateDirectory($dir)
$z = [IO.Compression.ZipFile]::OpenRead($Zip); $count = @($z.Entries | Where-Object { $_.Name }).Count; $z.Dispose()
$shell = New-Object -ComObject Shell.Application
$shell.NameSpace($dir).CopyHere($shell.NameSpace($Zip).Items(), 0x4 + 0x10 + 0x400)
$limit = (Get-Date).AddSeconds(90)
while (@(Get-ChildItem -LiteralPath $dir -Recurse -File).Count -lt $count -and (Get-Date) -lt $limit) { Start-Sleep -Milliseconds 300 }
Start-Sleep -Milliseconds 500
$tool = @(Get-ChildItem -LiteralPath $dir -Directory)[0].FullName
function Test-Files { $n = 0; foreach ($l in [IO.File]::ReadAllLines((Join-Path $tool 'FILES.sha256'))) { $h, $p = $l -split '  ', 2; if ((Get-FileHash -LiteralPath (Join-Path $tool $p.Replace('/', '\'))).Hash -ne $h) { $n++ } }; $n }
Add-Case 'A-zip-extract' 'エクスプローラーの機能で、日本語・空白・括弧・& を含む場所へ全ファイルを展開でき、SHA-256 が一覧と一致する' "$count/0" "$(@(Get-ChildItem -LiteralPath $tool -Recurse -File).Count)/$(Test-Files)" $tool
$bin = @(Get-ChildItem -LiteralPath $tool -Recurse -File | Where-Object { [Array]::IndexOf([IO.File]::ReadAllBytes($_.FullName), [byte]0) -ge 0 })
$jars = @(Get-ChildItem -LiteralPath $tool -Recurse -Filter *.jar.b64)
Add-Case 'A-zip-text' 'JAR や Excel などのバイナリを含まず、すべてテキスト' 0 $bin.Count "Base64 にした JAR は $($jars.Count) 個 $(($bin | ForEach-Object { $_.Name }) -join ' / ')"
Add-Case 'A-zip-clean' '製品の JAR・取得キャッシュ・作業データ・WAR を含まない' '0/False/0' "$(@($jars | Where-Object { $_.Name -like '*redhat*' }).Count)/$((Test-Path -LiteralPath (Join-Path $tool 'build\cache')) -or (Test-Path -LiteralPath (Join-Path $tool 'dist')))/$(@(Get-ChildItem -LiteralPath $tool -Recurse -File | Where-Object { $_.Extension -in '.war', '.log', '.class' }).Count)" "$($jars.Count) 個の JAR"

# --- 展開した先だけで実コンパイルする。EAP・Maven・プロキシの手がかりになる環境変数は渡さない ---
$wars = Join-Path $WorkRoot '入力 (WAR&JSP)'
[void](& (Join-Path $tool 'tests\New-TestWar.ps1') -OutDir $wars -Name main)
foreach ($v in 'JAVA_HOME', 'JBOSS_HOME', 'EAP_HOME', 'M2_HOME', 'MAVEN_HOME', 'CLASSPATH', 'HTTP_PROXY', 'HTTPS_PROXY') { [Environment]::SetEnvironmentVariable($v, $null) }
$env:PATH = "$env:SystemRoot\System32;$env:SystemRoot"
# 作業フォルダーは既定では利用者名の下にあり、JAR もそこへ復元する。日本語や記号を含む場所でも読み込めることを、ここで確かめる
$work = Join-Path $WorkRoot '作業 (jar&class) 100%'
$run = Start-Audit @{ War = (Join-Path $wars 'main.war'); OutDir = (Join-Path $WorkRoot '出力 (結果&記録)'); WorkDir = $work; Java = $JdkHome; TrustWar = $true } $tool
# 動いている間、このツールのプロセスが開いた TCP 接続を採取する
$seen = @{}; $talk = @{}; $samples = 0
while (-not $run.Done.IsCompleted) {
    foreach ($p in Get-CimInstance Win32_Process -Filter "Name = 'java.exe' OR Name = 'powershell.exe'") { if ($p.CommandLine -like "*$dir*" -or $p.CommandLine -like '*jspaudit.boot.Main*') { $seen["$($p.ProcessId)"] = $p.Name } }
    foreach ($l in & "$env:SystemRoot\System32\netstat.exe" -ano -p TCP) { $c = $l.Trim() -split '\s+'; if ($c.Count -ge 5 -and $seen.ContainsKey($c[-1])) { $talk[$l.Trim()] = 1 } }
    $samples++
}
$r = Wait-Audit $run
$d = $r.Data
$u = Get-Unit $d 'refNew' '/limit/near-95.jsp'
Add-Case 'A-zip-compile' '配布 ZIP と JDK だけで、JSP の実コンパイルと計測に成功する' '1/完全測定/True' "$($r.Exit)/$($u.state)/$($u.max -gt 62259)" "M=$($u.max)、$($r.Info.excel)"
Add-Case 'A-zip-offline' "実行中、ツールのプロセス（$($seen.Count) 個）は TCP 接続を開かない（$samples 回採取）" 0 $talk.Count (($talk.Keys | Select-Object -First 3) -join ' / ')
$out = @(Get-ForeignJar $d $tool $work)
Add-Case 'A-zip-jars' '読み込んだ JAR は、すべて ZIP の Base64 から作業フォルダーへ復元したもの（日本語・空白・括弧・&・% を含む場所）' 0 $out.Count ($out -join ' / ')
Add-Case 'A-zip-readonly' '実行しても、展開したファイルは変わらず、増えない' "$count/0" "$(@(Get-ChildItem -LiteralPath $tool -Recurse -File).Count)/$(Test-Files)"
$net = @(Get-ChildItem -LiteralPath (Join-Path $tool 'src'), (Join-Path $tool 'modules'), (Join-Path $tool 'JspAudit.ps1') -Recurse -File | Select-String -Pattern 'WebClient|HttpClient|WebRequest|TcpClient|java\.net\.(Socket|http|HttpURLConnection)|openConnection|Invoke-RestMethod' | ForEach-Object { "$($_.Filename):$($_.LineNumber)" })
Add-Case 'A-zip-nonet' '実行時のソースに、ネットワークへ接続する処理がない' '' ($net -join ', ')
Complete-TestGroup
