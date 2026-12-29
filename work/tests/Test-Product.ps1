# 製品版の統合試験（B・E）: 実際の EAP_HOME で、片方だけ・両方・指定誤りの組合せを確かめる。
param([string]$ResultDir, [string]$ToolRoot, [Parameter(Mandatory = $true)][string]$JdkHome, [Parameter(Mandatory = $true)][string]$WorkRoot, [string]$OldHome, [string]$NewHome,
    [ValidateSet('Both', 'Single', 'Wrong')][string]$Part = 'Both')
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
if (-not $ResultDir) { $ResultDir = Join-Path $PSScriptRoot 'results' }
if (-not $ToolRoot) { $ToolRoot = Split-Path -Parent $PSScriptRoot }
Import-Module (Join-Path $ToolRoot 'modules\JspAudit.Core.psm1') -Force -DisableNameChecking
Import-Module (Join-Path $PSScriptRoot 'lib\TestLib.psm1') -Force -DisableNameChecking
Import-JspAuditCore
Start-TestGroup "Product-$Part" $ResultDir
$wars = Join-Path $WorkRoot "wars-product-$Part"
[void](& (Join-Path $PSScriptRoot 'New-TestWar.ps1') -OutDir $wars -Name main, steps)
$base = @{ OutDir = (Join-Path $WorkRoot "out-$Part"); WorkDir = (Join-Path $WorkRoot "work-$Part"); Java = $JdkHome; TrustWar = $true }
function Begin([hashtable]$More) { $a = $base.Clone(); foreach ($k in $More.Keys) { $a[$k] = $More[$k] }; Start-Audit $a $ToolRoot }
$main = Join-Path $wars 'main.war'; $steps = Join-Path $wars 'steps.war'
$have = $OldHome -and $NewHome -and (Test-Path -LiteralPath $OldHome) -and (Test-Path -LiteralPath $NewHome)
if (-not $have) {
    Add-Skipped "B-$Part" '製品 EAP_HOME を使う試験' '8.1.0 と 8.1.9 の EAP_HOME がない。再現: tests\Run-Tests.ps1 -JdkHome <JDK21> -OldHome <EAP 8.1.0> -NewHome <EAP 8.1.9>。期待: 全ケース合格'
    Complete-TestGroup; return
}

if ($Part -eq 'Both') {
    # EAP_HOME 側の設定に左右されないよう、JSP 設定が既定のままの設定ファイルを渡す
    $plain = Join-Path $WorkRoot 'default-jsp.xml'
    [IO.File]::WriteAllText($plain, '<server xmlns="urn:jboss:domain:20.0"><profile><subsystem xmlns="urn:jboss:domain:undertow:14.0" default-servlet-container="default"><servlet-container name="default"><jsp-config/></servlet-container></subsystem></profile></server>')
    $r = Wait-Audit (Begin @{ War = $main; OldHome = $OldHome; NewHome = $NewHome; IncludePublic = $true; OldConfig = $plain; NewConfig = $plain })
    $d = $r.Data; $ev = $r.Info.json
    Add-Case 'B-both-status' '両方の製品で最後まで実行' '完了/完了' "$((Get-Lane $d 'old').status)/$((Get-Lane $d 'new').status)" $ev
    foreach ($x in @(@('old', $OldHome, '2.2.8.Final-redhat-00001'), @('new', $NewHome, '2.2.9.SP1-redhat-00001'))) {
        $jars = @((Get-Lane $d $x[0]).engine.classes | Where-Object { $_.role -in 'translator', 'ecj', 'jsp-runtime', 'jstl', 'jboss-modules' } | ForEach-Object { $_.jar })
        Add-Case "B-jars-$($x[0])" "翻訳器・ECJ・JSTL・JBoss Modules を指定した EAP_HOME からだけ読み込む（$($x[0])）" '5/0' "$($jars.Count)/$(@($jars | Where-Object { -not $_.StartsWith($x[1], 'OrdinalIgnoreCase') }).Count)" ($jars -join ' ; ')
        Add-Case "B-jastow-$($x[0])" "読み込んだ Jastow の版（$($x[0])）" $x[2] (Get-Lane $d $x[0]).engine.jastowVersion
        Add-Case "B-defaults-$($x[0])" '製品既定値はその製品の JspDefinition から読む' $true (@((Get-Lane $d $x[0]).settings | Where-Object { $_.name -eq 'mapped-file' })[0].origin -like '*JspDefinition から実際に読んだ値*')
    }
    $c = @($d.comparisons | Where-Object { $_.key -eq '/limit/new-over.jsp' })[0]
    Add-Case 'E-product-newly' '実製品で「8.1.0 で成功 → 8.1.9 でメソッド長超過」' '1/61951/上限超過・コンパイル失敗/差は空欄' "$($c.priority)/$((Get-Unit $d 'old' $c.key).max)/$((Get-Unit $d 'new' $c.key).state)/$(if ($null -eq $c.diffMax) { '差は空欄' } else { $c.diffMax })" $c.reason
    $c = @($d.comparisons | Where-Object { $_.key -eq '/limit/jump.jsp' })[0]
    Add-Case 'E-product-danger' '実製品で「通常 → 危険」。差は 8.1.9 − 8.1.0' "3/$((Get-Unit $d 'new' $c.key).max - (Get-Unit $d 'old' $c.key).max)" "$($c.priority)/$($c.diffMax)" $c.reason
    $all = 0; $ng = 0
    foreach ($p in @(@('old', 'refOld'), @('new', 'refNew'))) {
        foreach ($u in (Get-Lane $d $p[0]).units) {
            $v = Get-Unit $d $p[1] $u.key; $all++
            $h1 = (@($u.classes | ForEach-Object { $_.sha256 }) -join ','); $h2 = (@($v.classes | ForEach-Object { $_.sha256 }) -join ',')
            if ($u.state -ne $v.state -or $h1 -ne $h2) { $ng++ }
        }
    }
    Add-Case 'B-public-equals-product' '公開版の対応構成は、同じ版の製品と class が SHA-256 まで一致（全対象）' "$all/0" "$all/$ng" $ev
    $bad = @($d.comparisons | Where-Object { $_.comparable -and $_.diffMax -ne ((Get-Unit $d 'new' $_.key).max - (Get-Unit $d 'old' $_.key).max) }).Count
    Add-Case 'B-sign' '全行の差分の符号と値を再計算して一致' 0 $bad
    $book = Read-Xlsx $r.Info.excel; $t2 = Get-Table $book['02_版間比較'] 4
    $n = 0; foreach ($row in $t2) { $c = @($d.comparisons | Where-Object { $_.key -ceq $row['対象パス'] })[0]; $x = if ($row.ContainsKey('新−旧 最大メソッド')) { $row['新−旧 最大メソッド'] } else { $null }; if ("$x" -ne "$($c.diffMax)") { $n++ } }
    Add-Case 'G-02-diff' "02 の差分（$($t2.Count) 行）が元データと一致し、測れない行は空欄" 0 $n $r.Info.excel
    $order = @($t2 | ForEach-Object { $_['優先区分'] } | Select-Object -Unique)
    Add-Case 'G-02-order' '02 の並び順' '旧成功→新メソッド長超過,その他のメソッド長超過,新版で危険域に移行,危険・警告・注意,その他,要確認' ($order -join ',') $r.Info.excel
}
if ($Part -eq 'Single') {
    $newOnly = Begin @{ War = $steps; NewHome = $NewHome; Mode = 'Product' }
    $r = Wait-Audit (Begin @{ War = $steps; OldHome = $OldHome })
    $d = $r.Data
    Add-Case 'B-old-only' '8.1.0 だけ: 旧版を実測し、新版は製品未指定。公開版を別枠で併走' '完了/製品未指定/完了/完了' "$((Get-Lane $d 'old').status)/$((Get-Lane $d 'new').status)/$((Get-Lane $d 'refOld').status)/$((Get-Lane $d 'refNew').status)" $r.Info.json
    Add-Case 'B-old-only-blank' '欠けている製品の列を参考値で埋めない' 0 (@($d.comparisons | Where-Object { $null -ne $_.diffMax }).Count + @((Get-Lane $d 'new').units | Where-Object { $null -ne $_.max }).Count)
    Add-Case 'B-old-only-rank' '片側だけでも順位付けする' $true (@($d.comparisons | Where-Object { $_.priority -eq 2 -or $_.priority -eq 4 }).Count -gt 5)
    $ok = @((Get-Lane $d 'old').units | Where-Object { $_.state -eq '完全測定' } | ForEach-Object { $_.max } | Sort-Object)
    Add-Case 'E-steps-old' '8.1.0 で段階を上げると 95% 以上の成功例と超過の両方が出て、偽の値は出ない' 'True/True/True' "$($ok[-1] -ge 62259)/$($ok[-1] -le 65535)/$(@((Get-Lane $d 'old').units | Where-Object { $_.state -like '上限超過*' -and $null -ne $_.max }).Count -eq 0)" "最大の成功 $($ok[-1])"
    Add-Case 'E-after-old' '超過したページの後も処理が続く' '完全測定' (Get-Unit $d 'old' '/after-all.jsp').state
    $r = Wait-Audit $newOnly
    $units = (Get-Lane $r.Data 'new').units
    $ok = @($units | Where-Object { $_.state -eq '完全測定' } | ForEach-Object { $_.max } | Sort-Object); $over = @($units | Where-Object { $_.state -like '上限超過*' })
    Add-Case 'E-steps-new' '8.1.9 でも、95% 以上の成功例と実際の超過の両方が出る。超過に数値は出ず、後のページも続く' 'True/True/0/完全測定' "$($ok[-1] -ge 62259 -and $ok[-1] -le 65535)/$($over.Count -gt 0)/$(@($over | Where-Object { $null -ne $_.max }).Count)/$((Get-Unit $r.Data 'new' '/after-all.jsp').state)" "最大の成功 $($ok[-1])、超過 $($over.Count) 件"
    Add-Case 'B-new-only' '8.1.9 だけ・方式「製品」: 公開版は実行しない' '製品未指定/完了/未実行/未実行' "$((Get-Lane $r.Data 'old').status)/$((Get-Lane $r.Data 'new').status)/$((Get-Lane $r.Data 'refOld').status)/$((Get-Lane $r.Data 'refNew').status)" $r.Info.json
}
if ($Part -eq 'Wrong') {
    $small = Join-Path $WorkRoot 'wars-small'; [void][IO.Directory]::CreateDirectory($small)
    [void](& (Join-Path $PSScriptRoot 'New-TestWar.ps1') -OutDir $small -Name hostile)
    $w = Join-Path $small 'hostile.war'
    $invalid = Begin @{ War = $w; OldHome = (Join-Path $WorkRoot 'no-such-eap'); NewHome = $NewHome }
    $same = Begin @{ War = $w; OldHome = $NewHome; NewHome = $NewHome }
    $swapped = Begin @{ War = $w; OldHome = $NewHome; NewHome = $OldHome; Mode = 'Product' }
    $r = Wait-Audit $invalid
    Add-Case 'B-invalid' '片方の指定先が不正でも、もう片方は最後まで測定し、公開版を理由付きで追加' '失敗/完了/完了/True' "$((Get-Lane $r.Data 'old').status)/$((Get-Lane $r.Data 'new').status)/$((Get-Lane $r.Data 'refNew').status)/$($r.Text -like '*を読み込めないため、公開版の参考測定を別枠に追加する*')" (Get-Lane $r.Data 'old').statusReason
    $r = Wait-Audit $same
    Add-Case 'B-same-home' '同じ EAP_HOME を両欄に指定: 版が合う側だけ測定し、重複を明示' '失敗/完了/True' "$((Get-Lane $r.Data 'old').status)/$((Get-Lane $r.Data 'new').status)/$((Get-Lane $r.Data 'old').statusReason -like '*同じ EAP_HOME*')" (Get-Lane $r.Data 'old').statusReason
    $r = Wait-Audit $swapped
    Add-Case 'B-swapped' '旧・新の逆指定: 測定せず、検出した版を示す' '失敗/失敗/True/True' "$((Get-Lane $r.Data 'old').status)/$((Get-Lane $r.Data 'new').status)/$((Get-Lane $r.Data 'old').statusReason -like '*検出した版は 8.1.9*')/$((Get-Lane $r.Data 'new').statusReason -like '*検出した版は 8.1.0*')"
    # 版を示すファイルだけを差し替えた EAP_HOME（modules は実物へのジャンクション）
    $fake = Join-Path $WorkRoot 'fake-eap'; if (Test-Path -LiteralPath $fake) { [IO.Directory]::Delete((Join-Path $fake 'modules')); Remove-Item -LiteralPath $fake -Recurse -Force }
    [void][IO.Directory]::CreateDirectory((Join-Path $fake '.installation'))
    Copy-Item -LiteralPath (Join-Path $NewHome 'jboss-modules.jar') -Destination $fake
    [IO.File]::WriteAllText((Join-Path $fake 'version.txt'), 'Red Hat JBoss Enterprise Application Platform - Version 8.1 Update 7.0')
    [IO.File]::WriteAllText((Join-Path $fake '.installation\manifest.yaml'), "streams:`n  - groupId: `"io.undertow.jastow`"`n    artifactId: `"jastow`"`n    version: `"2.2.8.Final-redhat-00001`"`n")
    [void](New-Item -ItemType Junction -Path (Join-Path $fake 'modules') -Target (Join-Path $NewHome 'modules'))
    $i = [JspAudit.EapInfo]::Inspect($fake, '8.1.9')
    Add-Case 'B-mixed' '別版の混入: メタデータどうしの不一致と、記録と実物の JAR の不一致を警告' 'True/True' "$(($i.Warnings -join ' ') -like '*製品メタデータどうしで版が一致しない*')/$(($i.Warnings -join ' ') -like '*jastow の版がインストール記録と違う*')" ($i.Warnings -join ' / ')
    [IO.Directory]::Delete((Join-Path $fake 'modules'))
    [IO.File]::Delete((Join-Path $fake 'version.txt')); [IO.File]::Delete((Join-Path $fake '.installation\manifest.yaml')); [void][IO.Directory]::CreateDirectory((Join-Path $fake 'modules'))
    $i = [JspAudit.EapInfo]::Inspect($fake, '8.1.9')
    Add-Case 'B-incomplete' 'JSP のモジュールがない EAP_HOME は使えない理由を示す' 'False/True' "$($i.Usable)/$(($i.Errors -join ' ') -like '*モジュール io.undertow.jsp が見つからない*')" ($i.Errors -join ' / ')
    # 古い生成物の混在
    $stale = Join-Path $WorkRoot 'work-Wrong\stale'; [void][IO.Directory]::CreateDirectory((Join-Path $stale 'org\apache\jsp')); [IO.File]::WriteAllText((Join-Path $stale 'org\apache\jsp\ok_jsp.class'), 'old')
    $env:CLASSPATH = $stale; $env:JAVA_TOOL_OPTIONS = '-Djspaudit.leak=1'
    $r = Wait-Audit (Begin @{ War = $w; NewHome = $NewHome; Mode = 'Product' })
    $env:CLASSPATH = $null; $env:JAVA_TOOL_OPTIONS = $null
    $log = Get-Content -LiteralPath (Join-Path $r.Info.output 'logs\engine_new.log') -Encoding UTF8 -Raw
    Add-Case 'B-stale' '親の CLASSPATH・JAVA_TOOL_OPTIONS・古い生成物に影響されない' '完全測定/False/True' "$((Get-Unit $r.Data 'new' '/ok.jsp').state)/$($log -like '*jspaudit.leak*')/$(@($r.Data.environment | Where-Object { $_.name -like '子プロセスへ引き継がなかった*' }).Count -eq 1)" $r.Info.json
    Add-Case 'B-home-unchanged' 'EAP_HOME に何も書き込まない' 0 (@(Get-ChildItem -LiteralPath $NewHome -Recurse -File -Filter '*jspaudit*' -ErrorAction SilentlyContinue).Count)
}
Complete-TestGroup
