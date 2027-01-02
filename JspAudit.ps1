<#
.SYNOPSIS
    JSP のコンパイル結果を調べ、1 メソッド 65,535 バイトの上限に対する余裕を Excel にまとめる。
.DESCRIPTION
    引数なしで起動すると画面が開く。-Cli を付けると、同じ処理をコマンドラインで実行する。
    複数のパスを渡す引数は「;」で区切る。
.EXAMPLE
    .\JspAudit.ps1 -Cli -War app.war -TrustWar -OldZip D:\jboss-eap-8.1.0.zip -NewZip D:\jboss-eap-8.1.9-maven-repository.zip -NewManagerZip D:\jboss-eap-8.1.9-installation-manager.zip -Java D:\jdk-21
    zip モード: インストールせずに、EAP の zip の中のモジュールで測定する。
.EXAMPLE
    .\JspAudit.ps1 -Cli -War app.war -TrustWar -Mode Estimate -Java D:\jdk-21
    憶測モードでは、JDK の javac でメソッド長を推定する。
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
    # 省略時は ZIP の指定があれば実測、なければ推定
    [ValidateSet('Zip', 'Estimate')][string]$Mode,
    [string]$OldVersion = '8.1.0',
    [string]$NewVersion = '8.1.9',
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
    [switch]$TrustWar,
    [decimal]$Notice = 80,
    [decimal]$Warning = 90,
    [decimal]$Danger = 95,
    [int]$Threads = 0,
    [int]$HeapMb = 1024,
    [int]$TimeoutSeconds = 300,
    [switch]$KeepWork,
    [switch]$SaveJava,
    # 変更前の設定だけを測定し、JSP 設定を変えた 7 通りの測定を省く
    [switch]$SkipSettingComparison,
    # 環境チェックだけを行う
    [switch]$CheckOnly,
    # 完了後に結果の場所を JSON で標準出力へ書く（自動テスト用）
    [switch]$PassThruJson
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

function Get-JspAuditModulePath([string]$Name) {
    $path = Join-Path $PSScriptRoot "modules\$Name"
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        Write-Host "modules\$Name がありません。ZIP をすべて展開してから実行してください。"
        exit 4
    }
    # Windows PowerShell 5.1 は BOM がないと ANSI で読み、日本語の直後の引用符まで失うことがある。
    if ($PSVersionTable.PSVersion.Major -eq 5) {
        $bom = Get-Content -LiteralPath $path -Encoding Byte -TotalCount 3
        if (($bom -join ',') -ne ((0xEF, 0xBB, 0xBF) -join ',')) {
            Write-Host "modules\$Name が BOM 付き UTF-8 ではありません。信頼できる配布 ZIP を新しいフォルダーにすべて展開し直してください。"
            exit 4
        }
    }
    return $path
}

Import-Module (Get-JspAuditModulePath 'JspAudit.Core.psm1') -Force -DisableNameChecking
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
foreach ($k in 'War', 'OutDir', 'WorkDir', 'Java', 'OldZip', 'NewZip', 'NewManagerZip', 'OldConfig', 'NewConfig', 'OldClasses', 'OldClassMap', 'OldLog', 'OldProvenance',
    'NewClasses', 'NewClassMap', 'NewLog', 'NewProvenance', 'AnyClasses', 'AnyClassMap', 'AnyLog') {
    if ($values.ContainsKey($k) -and $values[$k]) { $values[$k] = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($values[$k].Trim('"')) }
}

if (-not $Cli) {
    Import-Module (Get-JspAuditModulePath 'JspAudit.Gui.psm1') -Force -DisableNameChecking
    # 個々の解析の成否は画面と帳票で示す。ここでは画面を正常に閉じたことだけを返す
    [void](Show-JspAuditWindow -Values $values)
    exit 0
}

$request = New-JspAuditRequest $values
Write-Host "JspAudit $(Get-JspAuditVersion)"
$plan = New-JspAuditPlan $request -SkipProbe:(-not $TrustWar -and -not $CheckOnly)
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
if ($CheckOnly) {
    if ($plan.Checks.結果 -contains '不可') { exit 4 }
    exit 0
}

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

<#
Start-JspAudit.bat は実行ポリシーによって起動できない場合にも、以下の案内を文字列として読み取る。

[startup-10]
この PC では、PowerShell スクリプトの実行が無効になっています（Windows の初期状態です）。

今回の起動に限って、スクリプトの実行を許可して画面を開きますか？
PC の設定は変わりません。次に起動するときも、同じ確認が出ます。

  Y … 許可して開く
  N … 開かない

[startup-11]
この PC では、PowerShell スクリプトの実行が無効になっています（Windows の初期状態です）。
コマンドラインで使うときは、powershell.exe に -ExecutionPolicy RemoteSigned を付けて
JspAudit.ps1 を直接実行してください。その回だけ許可され、PC の設定は変わりません。

  powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File JspAudit.ps1 -Cli -War <WAR> ...

[startup-12]
組織の設定（グループポリシーなど）により、このツールのスクリプトを実行できません。

このツールのスクリプトには、デジタル署名がありません。
情報システム部門に、このフォルダーのスクリプトの実行許可（署名またはパスの規則）を依頼してください。

[startup-13]
このツールのファイルに、「インターネットから入手した」という印が付いているため、開けません。

次の手順で、展開し直してください。

  1. 入手した ZIP を右クリックし、「プロパティ」を開く
  2. 「許可する」（または「ブロックの解除」）にチェックを付けて「OK」を押す
  3. ZIP を右クリックし、「すべて展開」を選ぶ
  4. 新しく展開したフォルダーの Start-JspAudit.bat を実行する

入手元を信頼できない場合は、実行しないでください。

[startup-14]
JspAudit.ps1 が BOM 付き UTF-8 ではありません。
信頼できる配布 ZIP を新しいフォルダーにすべて展開し直してください。

[startup-help]
==============================================================
 画面を開けませんでした
==============================================================

上に表示された内容を確認してください。よくある原因は次のとおりです。

・ZIP をすべて展開していない
  ZIP を右クリックし「すべて展開」してから、展開先の Start-JspAudit.bat を実行してください。

・ウイルス対策ソフトやアプリケーション制御（WDAC / AppLocker）が止めている
  「制限付き言語モード」「補助コードを読み込めません」と表示されます。
  情報システム部門に、このフォルダーのスクリプトと csc.exe の実行許可を依頼してください。

終了コード 4 は指定や環境の誤り、5 はこの PC の制約で実行できないことを表します。
くわしくは README.md の「起動できないとき」を参照してください。
#>
