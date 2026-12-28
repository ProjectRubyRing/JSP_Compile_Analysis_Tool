# 起動用 BAT の試験: 特殊文字を含むパス、終了コード、起動できないときの案内（G）。画面は開かない。
param([string]$ResultDir, [string]$ToolRoot, [Parameter(Mandatory = $true)][string]$JdkHome, [Parameter(Mandatory = $true)][string]$WorkRoot)
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
if (-not $ResultDir) { $ResultDir = Join-Path $PSScriptRoot 'results' }
if (-not $ToolRoot) { $ToolRoot = Split-Path -Parent $PSScriptRoot }
Import-Module (Join-Path $PSScriptRoot 'lib\TestLib.psm1') -Force -DisableNameChecking
Start-TestGroup 'Bat' $ResultDir
$dir = Join-Path $WorkRoot '試験 用 (A&B) 100%'
if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force }
[void][IO.Directory]::CreateDirectory($dir)
foreach ($n in 'Start-JspAudit.bat', 'JspAudit.ps1', 'modules', 'src', 'docs', 'engine') { Copy-Item -LiteralPath (Join-Path $ToolRoot $n) -Destination $dir -Recurse }
$bat = Join-Path $dir 'Start-JspAudit.bat'
[void](& (Join-Path $PSScriptRoot 'New-TestWar.ps1') -OutDir (Join-Path $dir '入力 (WAR&JSP)') -Name empty, container)

function Start-Bat([string]$File, [string]$Arguments, [string]$Policy, [string]$Answer) {
    # エクスプローラーと同じく cmd.exe に渡す。実行ポリシーは環境変数で、このプロセスだけに与える
    $i = New-Object Diagnostics.ProcessStartInfo("$env:SystemRoot\System32\cmd.exe", "/d /s /c `"`"$File`" $Arguments`"")
    $i.UseShellExecute = $false; $i.CreateNoWindow = $true; $i.RedirectStandardInput = $true; $i.RedirectStandardOutput = $true; $i.RedirectStandardError = $true
    $i.WorkingDirectory = "$env:SystemRoot\System32"
    $i.EnvironmentVariables.Remove('PSExecutionPolicyPreference')
    # PowerShell 7 から起動したときに残る値。5.1 の標準モジュールを読めなくなる
    $i.EnvironmentVariables['PSModulePath'] = "$env:ProgramFiles\PowerShell\7\Modules"
    if ($Policy) { $i.EnvironmentVariables['PSExecutionPolicyPreference'] = $Policy }
    $p = [Diagnostics.Process]::Start($i)
    $err = $p.StandardError.ReadToEndAsync(); $out = $p.StandardOutput.ReadToEndAsync()
    if ($Answer) { $p.StandardInput.WriteLine($Answer) }
    $p.StandardInput.Close()
    if (-not $p.WaitForExit(90000)) { $p.Kill(); return [pscustomobject]@{ Exit = 'timeout'; Text = '' } }
    [pscustomobject]@{ Exit = $p.ExitCode; Text = $out.Result + $err.Result }
}

# --- 引数付き: 日本語・空白・括弧・& を含むパスでも、引数と終了コードがそのまま伝わる ---
$war = Join-Path $dir '入力 (WAR&JSP)\container.war'
$out = Join-Path $dir '出力 (結果&記録)'
$r = Start-Bat $bat "-Cli -PassThruJson -War `"$war`" -OutDir `"$out`" -Java `"$JdkHome`" -TrustWar" 'RemoteSigned' ''
$m = [regex]::Match($r.Text, 'JSPAUDIT-RESULT (\{.*\})')
$info = if ($m.Success) { ConvertFrom-Json $m.Groups[1].Value } else { $null }
Add-Case 'G-bat-path' '日本語・空白・括弧・&・% を含む場所の BAT から、実コンパイルして Excel を出力する' '0/True' "$($r.Exit)/$($null -ne $info -and (Test-Path -LiteralPath $info.excel))" $(if ($info) { $info.excel } else { $r.Text })
$r = Start-Bat $bat "-Cli -War `"$(Join-Path $dir 'なし.war')`" -OutDir `"$out`"" 'RemoteSigned' ''
Add-Case 'G-bat-exit' 'BAT が PowerShell 側の終了コード（4: 指定の誤り）を返す' 4 $r.Exit

# --- 同梱の JAR（Base64）が壊れている場合 ---
$b64 = Join-Path $dir 'engine\helper\jspaudit-boot.jar.b64'; $good = [IO.File]::ReadAllText($b64)
[IO.File]::WriteAllText($b64, $good.Substring(0, 2000))
$r = Start-Bat $bat "-Cli -PassThruJson -War `"$war`" -OutDir `"$out`" -WorkDir `"$(Join-Path $WorkRoot 'work-broken')`" -Java `"$JdkHome`" -TrustWar" 'RemoteSigned' ''
[IO.File]::WriteAllText($b64, $good)
$m = [regex]::Match($r.Text, 'JSPAUDIT-RESULT (\{.*\})')
$info = if ($m.Success) { ConvertFrom-Json $m.Groups[1].Value } else { $null }
Add-Case 'G-jar-broken' '同梱の JAR のテキストが途中で切れているとき、使わずに理由と対処を示し、棚卸しだけの報告書を出して 1 を返す' '1/True/True' "$($r.Exit)/$($r.Text -like '*同梱の JAR: 復元できない: *jspaudit-boot.jar.b64*ZIP をすべて展開し直す*')/$($null -ne $info -and (Test-Path -LiteralPath $info.excel))" (([regex]::Match($r.Text, '復元できない: .*')).Value.Trim())

# --- 実行ポリシー ---
$r = Start-Bat $bat '' 'Restricted' 'N'
Add-Case 'G-policy-ask' '実行ポリシーが Restricted（Windows の初期状態）のとき、日本語で説明して確認する。N なら何もしない' 'True/False/5' "$($r.Text -like '*今回の起動に限って、スクリプトの実行を許可して画面を開きますか*')/$($r.Text -like '*about_Execution_Policies*')/$($r.Exit)"
$r = Start-Bat $bat "-Cli -War `"$war`"" 'Restricted' ''
Add-Case 'G-policy-args' '同じ状態で引数付きのときは、確認せずに対処を示し、測定結果の 1 と紛れない終了コード 5 を返す' 'True/5' "$($r.Text -like '*-ExecutionPolicy RemoteSigned*')/$($r.Exit)"
$r = Start-Bat $bat '' 'AllSigned' ''
Add-Case 'G-policy-signed' '署名を必須とするポリシー（AllSigned）のとき、組織への依頼を案内する' 'True/5' "$($r.Text -like '*情報システム部門に、このフォルダーのスクリプトの実行許可*')/$($r.Exit)"
foreach ($f in @(Get-ChildItem -LiteralPath $dir -Recurse -File)) { Set-Content -LiteralPath $f.FullName -Stream Zone.Identifier -Value "[ZoneTransfer]`r`nZoneId=3" }
$r = Start-Bat $bat '' 'RemoteSigned' ''
Add-Case 'G-motw-help' 'インターネットから入手した印（Zone.Identifier）が残っているとき、ブロック解除の手順を示す' 'True/5' "$($r.Text -like '*インターネットから入手した*プロパティ*許可する*')/$($r.Exit)"
foreach ($f in @(Get-ChildItem -LiteralPath $dir -Recurse -File)) { Unblock-File -LiteralPath $f.FullName }

# --- 展開せずに BAT だけを実行した場合 ---
$alone = Join-Path $WorkRoot 'bat だけ'; [void][IO.Directory]::CreateDirectory($alone); Copy-Item -LiteralPath $bat -Destination $alone
$r = Start-Bat (Join-Path $alone 'Start-JspAudit.bat') '' 'RemoteSigned' ''
Add-Case 'G-bat-alone' 'ZIP を展開せずに実行したとき、展開を促して 4 を返す' 'True/4' "$($r.Text -like '*Extract the whole ZIP file first*')/$($r.Exit)"
[IO.File]::Move((Join-Path $dir 'modules\JspAudit.Plan.psm1'), (Join-Path $dir 'plan.moved'))
$r = Start-Bat $bat '' 'RemoteSigned' ''
Add-Case 'G-incomplete' 'ファイルが欠けているとき、画面を開かず理由を示して 4 を返す' 'True/4' "$($r.Text -like '*modules\JspAudit.Plan.psm1 がありません。ZIP をすべて展開してから*')/$($r.Exit)"
Complete-TestGroup
