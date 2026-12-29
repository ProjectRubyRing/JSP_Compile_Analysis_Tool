<#
.SYNOPSIS
    JSP のコンパイル結果を調べ、1 メソッド 65,535 バイトの上限に対する余裕を Excel にまとめる。
.DESCRIPTION
    引数なしで起動すると画面が開く。-Cli を付けると、同じ処理をコマンドラインで実行する。
    複数のパスを渡す引数は「;」で区切る。
.EXAMPLE
    .\JspAudit.ps1 -Cli -War C:\work\app.war -TrustWar
    EAP がない環境で、同梱の公開版コンパイラによる参考測定を行う。
.EXAMPLE
    .\JspAudit.ps1 -Cli -War app.war -TrustWar -OldHome D:\eap-8.1.0 -NewHome D:\eap-8.1.9
    両方の製品で同じ WAR をコンパイルして比較する。
.EXAMPLE
    .\JspAudit.ps1 -Cli -War app.war -TrustWar -OldZip D:\jboss-eap-8.1.0.zip -NewZip D:\jboss-eap-8.1.9-maven-repository.zip -NewManagerZip D:\jboss-eap-8.1.9-installation-manager.zip -Java D:\jdk-21
    zip モード: インストールせずに、EAP の zip の中のモジュールで測定する。
.EXAMPLE
    .\JspAudit.ps1 -Cli -War app.war -TrustWar -Mode Estimate -Java D:\jdk-21
    推測モード: EAP の JAR も同梱の Base64 も使わず、JDK だけで大きさを推定する（実測値ではない）。
.NOTES
    終了コード: 0 完了（対象をすべて測定できた） / 1 完了（上限超過・失敗・部分測定・未測定がある） / 2 続行不能 / 3 中止 / 4 指定や環境の誤り / 5 この PC の制約で実行できない
#>
[CmdletBinding()]
param(
    [switch]$Cli,
    [string]$War,
    [string]$OutDir,
    [string]$WorkDir,
    [string]$Java,
    # Base64 は Auto と同じ動き。Zip は EAP の zip、Estimate は JDK だけを使う
    [ValidateSet('Auto', 'Base64', 'Zip', 'Estimate', 'Product', 'Public', 'All', 'Passive')][string]$Mode = 'Auto',
    [string]$OldVersion = '8.1.0',
    [string]$NewVersion = '8.1.9',
    [string]$OldHome,
    [string]$NewHome,
    # EAP の zip。旧版は本体の zip、新版は maven-repository の zip と installation-manager の zip
    [string]$OldZip,
    [string]$NewZip,
    [string]$NewManagerZip,
    [string]$OldConfig,
    [string]$NewConfig,
    [string]$OldContainer,
    [string]$NewContainer,
    [string]$OldModules,
    [string]$NewModules,
    [string]$OldJars,
    [string]$NewJars,
    [string]$ExtraJars,
    [string]$OldClasses,
    [string]$OldClassMap,
    [string]$OldLog,
    [string]$OldProvenance,
    [string]$NewClasses,
    [string]$NewClassMap,
    [string]$NewLog,
    [string]$NewProvenance,
    [string]$AnyClasses,
    [string]$AnyClassMap,
    [string]$AnyLog,
    [switch]$AllowVersionMismatch,
    [switch]$IncludePublic,
    [switch]$TrustWar,
    [decimal]$Notice = 80,
    [decimal]$Warning = 90,
    [decimal]$Danger = 95,
    [int]$Threads = 0,
    [int]$HeapMb = 1024,
    [int]$TimeoutSeconds = 300,
    [switch]$KeepWork,
    [switch]$SaveJava,
    # 環境チェックだけを行う
    [switch]$CheckOnly,
    # 完了後に結果の場所を JSON で標準出力へ書く（自動テスト用）
    [switch]$PassThruJson
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$modules = Join-Path $PSScriptRoot 'modules'
$core = Join-Path $modules 'JspAudit.Core.psm1'
if (-not (Test-Path -LiteralPath $core)) {
    Write-Host 'modules\JspAudit.Core.psm1 がありません。ZIP をすべて展開してから実行してください。'
    exit 4
}
Import-Module $core -Force -DisableNameChecking
$blocker = Get-JspAuditBlocker
if ($blocker) { Write-Host $blocker; exit 5 }

try { Import-JspAuditCore }
catch {
    Write-Host '補助コードを読み込めませんでした。'
    Write-Host $_.Exception.Message
    Write-Host 'ウイルス対策ソフトやアプリケーション制御が csc.exe の実行を止めていないかを、情報システム部門に確認してください。'
    exit 5
}

$values = @{}
foreach ($k in $PSBoundParameters.Keys) {
    if ($k -in 'Cli', 'CheckOnly', 'PassThruJson', 'Verbose', 'Debug', 'ErrorAction') { continue }
    $v = $PSBoundParameters[$k]
    $values[$k] = if ($v -is [switch]) { [bool]$v } else { $v }
}
# 相対パスは、起動したときの場所を基準に解決する
foreach ($k in 'War', 'OutDir', 'WorkDir', 'Java', 'OldHome', 'NewHome', 'OldZip', 'NewZip', 'NewManagerZip', 'OldConfig', 'NewConfig', 'OldClasses', 'OldClassMap', 'OldLog', 'OldProvenance',
    'NewClasses', 'NewClassMap', 'NewLog', 'NewProvenance', 'AnyClasses', 'AnyClassMap', 'AnyLog') {
    if ($values.ContainsKey($k) -and $values[$k]) { $values[$k] = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($values[$k].Trim('"')) }
}

if (-not $Cli) {
    Import-Module (Join-Path $modules 'JspAudit.Gui.psm1') -Force -DisableNameChecking
    # 個々の解析の成否は画面と帳票で示す。ここでは画面を正常に閉じたことだけを返す
    [void](Show-JspAuditWindow -Values $values)
    exit 0
}

$request = New-JspAuditRequest $values
Write-Host "JspAudit $(Get-JspAuditVersion)"
$plan = New-JspAuditPlan $request
Write-Host ''
Write-Host '環境チェック'
foreach ($c in $plan.Checks) {
    Write-Host ('  [{0}] {1}: {2}' -f $c.結果, $c.項目, $c.内容)
    if ($c.対処 -and $c.結果 -ne 'OK') { Write-Host ('         → ' + $c.対処) }
}
Write-Host ''
Write-Host "採用する測定方式: $($plan.Options.ModeLabel)"
if ($plan.Reference -and ($plan.Options.Compile -or $CheckOnly)) { Write-Host "  $($plan.Reference)" }
foreach ($r in $plan.Reasons) { Write-Host "  根拠: $r" }
if (-not $plan.CanRun) { Write-Host ''; Write-Host '「不可」の項目を直してから、もう一度実行してください。'; exit 4 }
if ($CheckOnly) { exit 0 }

$run = New-Object JspAudit.AuditRun($plan.Options)
Write-Host ''
$run.Start()
try {
    while (-not $run.Wait(300)) { foreach ($l in $run.Progress.TakeLog()) { Write-Host $l } }
} finally {
    # Ctrl+C で抜けるときも、起動した JVM を残さない
    if (-not $run.IsFinished) { $run.Cancel(); [void]$run.Wait(60000) }
}
foreach ($l in $run.Progress.TakeLog()) { Write-Host $l }
Write-Host ''
if ($run.Fatal) { Write-Host "続行できませんでした: $($run.Fatal)" }
if ($run.WarError) { Write-Host "WAR を開けませんでした: $($run.WarError)" }
if ($run.ExcelPath) { Write-Host "Excel : $($run.ExcelPath)" }
if ($run.OutputDir) { Write-Host "出力先: $($run.OutputDir)" }
if ($PassThruJson) {
    Write-Output ('JSPAUDIT-RESULT ' + (ConvertTo-Json -Compress @{ excel = $run.ExcelPath; json = $run.JsonPath; output = $run.OutputDir; work = $run.WorkDir; exit = $run.ExitCode }))
}
exit $run.ExitCode
