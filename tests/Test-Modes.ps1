# 憶測モードと zip モードの統合試験（H・I）。
#   Estimate  JDK だけで推定し、同じ WAR の ZIP モードの実測値と比べる
#   Zip       試験用の本体 ZIP と Maven リポジトリ ZIP を使い、両版を測定する
# 本物の zip で試すときは、-OldZip、-NewZip、-NewManagerZip を渡す（Zip の最後に、その zip での測定を加える）。
param([string]$ResultDir, [string]$ToolRoot, [Parameter(Mandatory = $true)][string]$JdkHome, [Parameter(Mandatory = $true)][string]$WorkRoot,
    [ValidateSet('Estimate', 'Zip')][string]$Part = 'Estimate', [string]$OldZip, [string]$NewZip, [string]$NewManagerZip)
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
if (-not $ResultDir) { $ResultDir = Join-Path $PSScriptRoot 'results' }
if (-not $ToolRoot) { $ToolRoot = Split-Path -Parent $PSScriptRoot }
Import-Module (Join-Path $ToolRoot 'modules\JspAudit.Core.psm1') -Force -DisableNameChecking
Import-Module (Join-Path $PSScriptRoot 'lib\TestLib.psm1') -Force -DisableNameChecking
Import-JspAuditCore
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
Start-TestGroup "Modes-$Part" $ResultDir
$wars = Join-Path $WorkRoot 'wars'
[void](& (Join-Path $PSScriptRoot 'New-TestWar.ps1') -OutDir $wars -Name main, patterns, steps, deep)

$zips = Get-FixtureDirectory
$pair = Get-FixtureZips
$server = $pair.OldZip; $maven = $pair.NewZip
$base = @{ OutDir = (Join-Path $WorkRoot 'out'); Java = $JdkHome; TrustWar = $true }
function Begin([hashtable]$More, [string]$Tool) { $a = $base.Clone(); foreach ($k in $More.Keys) { $a[$k] = $More[$k] }; Start-Audit $a $Tool }

function Compare-Lane($Left, [string]$LeftLane, $Right, [string]$RightLane) {
    <# 同じページ・タグどうしの状態と最大メソッドを比べる。戻り値: 対象数、状態の違う対象、値の差（%）の一覧 #>
    $r = [pscustomobject]@{ Count = 0; Differ = (New-Object System.Collections.ArrayList); Errors = (New-Object System.Collections.ArrayList); Same = 0; Measured = 0 }
    $leftUnits = (Get-Lane $Left $LeftLane).units
    $byKey = New-Object 'System.Collections.Generic.Dictionary[string,object]' ([StringComparer]::Ordinal)
    foreach ($v in (Get-Lane $Right $RightLane).units) { $byKey.Add($v.key, $v) }
    foreach ($u in $leftUnits) {
        $v = $byKey[$u.key]; $r.Count++
        [void]$byKey.Remove($u.key)
        if ($null -eq $v -or $u.state -ne $v.state) { [void]$r.Differ.Add("$($u.key): $($u.state) / $(if ($v) { $v.state } else { 'なし' })"); continue }
        if (($null -eq $u.max) -ne ($null -eq $v.max)) { [void]$r.Differ.Add("$($u.key): 片側の最大値がない"); continue }
        if ($null -eq $u.max) { continue }
        $r.Measured++
        if ($u.max -eq $v.max) { $r.Same++ }
        [void]$r.Errors.Add([pscustomobject]@{ Key = $u.key; Percent = [Math]::Abs($u.max - $v.max) * 100.0 / $v.max; Text = "$($u.key) $($v.max) → $($u.max)" })
    }
    foreach ($key in $byKey.Keys) { [void]$r.Differ.Add("$key が比較元にしかない") }
    $r
}

if ($Part -eq 'Estimate') {
    # 作業フォルダーは既定では利用者名の下にある。日本語や記号を含む場所でも動くことを、ここで確かめる
    $work = Join-Path $WorkRoot '作業 (憶測&JDK;確認) 100%'
    $all = New-Object System.Collections.ArrayList; $same = 0; $n = 0
    foreach ($w in 'main', 'patterns', 'steps') {
        # 版ごとの誤差は基準で比較する。追加条件は main で検査し、同時に保持する JVM は 1 組に抑える。
        $war = Join-Path $wars "$w.war"
        $estimate = Begin @{ War = $war; WorkDir = $work; SkipSettingComparison = ($w -ne 'main') } $ToolRoot
        $reference = Begin @{ War = $war; Mode = 'Zip'; OldZip = $server; NewZip = $maven; WorkDir = (Join-Path $WorkRoot 'work-ref'); SkipSettingComparison = $true } $ToolRoot
        $e = Wait-Audit $estimate; $b = Wait-Audit $reference
        Add-Case "H-$w-run" "方式を省略すると憶測モードで完了する（$w.war）" "$($b.Exit)/完了,完了" "$($e.Exit)/$((Get-Lane $e.Data 'estOld').status),$((Get-Lane $e.Data 'estNew').status)" $(if ($e.Info) { $e.Info.json } else { $e.Text })
        Add-Case "H-$w-zip" "比較元の ZIP でも両版の測定が完了する（$w.war）" '完了,完了' "$((Get-Lane $b.Data 'old').status),$((Get-Lane $b.Data 'new').status)" $b.Info.json
        foreach ($s in 'Old', 'New') {
            $c = Compare-Lane $e.Data "est$s" $b.Data $s.ToLowerInvariant()
            # iftags-290 は 8.1.9 で上限まで 116 bytes。推定でも判定が一致することまで見る
            Add-Case "H-$w-state-$s" "成功・上限超過・失敗の判定が zip モードと一致する（$w.war、$($c.Count) 件）" '' (@($c.Differ) -join ' ; ') $e.Info.json
            [void]$all.AddRange($c.Errors); $same += $c.Same; $n += $c.Measured
        }
        if ($w -eq 'main') { $main = $e }
    }
    $max = @($all | Sort-Object Percent -Descending)[0]
    $mean = ($all | Measure-Object Percent -Average).Average
    Add-Case 'H-error' "最大メソッドの誤差が 2% 以内（$n 件。同じ値 $same 件、平均 $('{0:N3}' -f $mean)%、最大 $('{0:N2}' -f $max.Percent)%: $($max.Text)）" $true ($max.Percent -le 2) ((@($all | Sort-Object Percent -Descending)[0..9] | ForEach-Object { $_.Text }) -join ' ; ')
    $d = $main.Data
    Add-Case 'H-no-engine' 'Jastow と ECJ を読み込まずに推定する' 'False/0' "$(Test-Path -LiteralPath (Join-Path $work 'eap'))/$(@((Get-Lane $d 'estOld').engine.classes).Count)"
    Add-Case 'H-blank' '推定結果を製品実測値に転記しない' 'estOld,estNew/0' "$(($d.lanes.id) -join ',')/$(@($d.comparisons | Where-Object { $_.comparable -or $null -ne $_.diffMax }).Count)"
    $over = Get-Unit $d 'estNew' '/limit/over.jsp'
    Add-Case 'H-over' '上限を超えた JSP には、推定の大きさを示す' $true ("$($over.detail)" -match '推定 6\d,\d{3} バイト') "$($over.detail)"
    Add-Case 'H-console' '画面の出力で、推定値であることを示す' $true ($main.Text -like '*憶測モードのメソッド長は推定値*') (($main.Text -split "\r?\n" | Where-Object { $_ -like "*憶測モードのメソッド長は推定値*" }) -join " ")
    $book = Read-Xlsx $main.Info.excel
    $advice = @($d.newVersionRemedies | Where-Object { $_.key -eq '/limit/over.jsp' })[0]
    Add-Case 'H-variants' '憶測モードでは全 16 条件を推定として記録し、成功した候補も実測を促す' '16/0/True' "$($d.settingTrials.Count)/$(@($d.settingTrials | Where-Object { $_.kind -ne '推定' }).Count)/$($advice.advice -like '*推定では成功*実測してから*')" $advice.advice
    $bad = @(foreach ($s in $book.Keys) { if (-not @($book[$s].Values | Where-Object { $_[0] -eq 's' -and $_[1] -like '*推定値*' }).Count) { $s } })
    Add-Case 'H-report' '全シートに推定値と明記する' '' ($bad -join ',') $main.Info.excel
    $table = Get-Table $book['02_版間比較'] 4
    $jump = @($table | Where-Object { $_['対象パス'] -eq '/limit/jump.jsp' })[0]
    Add-Case 'H-diff' '比較シートに推定値だけを表示し、差は新版から旧版を引いた値とする' 'True/False' "$($jump['推定の差（新版 − 旧版）'] -eq ($jump['8.1.9 推定の最大メソッド長'] - $jump['8.1.0 推定の最大メソッド長']))/$($jump.ContainsKey('新−旧 最大メソッド'))"
    $x = [IO.Path]::GetFullPath((Join-Path $WorkRoot 'no-jdk')); [void][IO.Directory]::CreateDirectory($x)
    $r = Wait-Audit (Begin @{ War = (Join-Path $wars 'patterns.war'); Mode = 'Estimate'; Java = $x; WorkDir = (Join-Path $WorkRoot 'work-nojdk') } $ToolRoot)
    Add-Case 'H-no-jdk' 'JDK のパスが誤っていれば、指定を促す' $true ($r.Text -like '*bin\java.exe がありません*' -and $r.Text -like '*JDK 21 のフォルダーを指定してください*') (($r.Text -split "\r?\n" | Where-Object { $_ -like "*bin\java.exe*" -or $_ -like "*JDK 21 のフォルダーを指定してください*" }) -join " ")
    $e = Wait-Audit (Begin @{ War = (Join-Path $wars 'patterns.war'); Mode = 'Estimate'; OldZip = (Join-Path $zips 'cut.zip'); WorkDir = $work; CheckOnly = $true } $ToolRoot)
    Add-Case 'H-explicit' '明示した憶測モードでは ZIP を開かず、推定プログラムを一度だけ確認する' '0/True/1' "$($e.Exit)/$($e.Text -like '*指定した ZIP を使いません*')/$([regex]::Matches($e.Text, '\[OK\] 推定プログラム:').Count)"
    $e = Wait-Audit (Begin @{ War = (Join-Path $wars 'patterns.war'); Mode = 'Estimate'; NewVersion = '8.1.8'; WorkDir = $work; CheckOnly = $true } $ToolRoot)
    Add-Case 'H-version' '推定が未対応の新版に対して誤った版の推定値を出さない' 4 $e.Exit
    $try = @((Get-Unit $d 'estNew' '/limit/new-over.jsp').diagnostics); $init = @((Get-Unit $d 'estNew' '/limit/clinit.jsp').diagnostics)
    Add-Case 'H-method' '上限を超えたメソッドの名前を示し、中にある try の数だけ同じ診断を並べない' '1/_jspService(HttpServletRequest, HttpServletResponse)/1/<clinit>' "$($try.Count)/$($try[0].method)/$($init.Count)/$($init[0].method)"
    $deep = Wait-Audit (Begin @{ War = (Join-Path $wars 'deep.war'); Mode = 'Estimate'; WorkDir = $work } $ToolRoot)
    Add-Case 'H-deep' '長い else if と文字列の連結がある JSP も推定できる' '完全測定/完全測定' "$((Get-Unit $deep.Data 'estNew' '/else-if.jsp').state)/$((Get-Unit $deep.Data 'estNew' '/concat.jsp').state)" $deep.Info.json
    $trial = @($deep.Data.settingTrials | Where-Object { $_.lane -eq 'estNew' -and $_.variant -eq '①' })[0]
    $state = @{}; foreach ($u in $trial.units) { $state[$u.key] = $u.compiled }
    Add-Case 'H-shared-tag' '共有タグは、使うページに効く設定で計算する（jsp-file のページにはサーバーの設定が効かない）' 'True/False' "$($state['/normal.jsp'])/$($state['/direct.jspf'])" $deep.Info.json
}

if ($Part -eq 'Zip') {
    $manager = Join-Path $zips 'jboss-eap-8.1.9-installation-manager.zip'
    $cut = Join-Path $zips 'cut.zip'
    $lostZip = Join-Path $zips 'no-jastow.zip'
    $noPack = Join-Path $zips 'no-pack.zip'

    # --- 正しい組合せ ---
    $war = Join-Path $wars 'main.war'; $work = Join-Path $WorkRoot '作業 (zip&class) 100%'
    $zipRun = Begin @{ War = $war; Mode = 'Zip'; OldZip = $server; NewZip = $maven; NewManagerZip = $manager; WorkDir = $work } $ToolRoot
    $r = Wait-Audit $zipRun; $d = $r.Data
    Add-Case 'I-run' '3 つの ZIP で両版を測定できる' "1/完了,完了" "$($r.Exit)/$((Get-Lane $d 'old').status),$((Get-Lane $d 'new').status)" $(if ($r.Info) { $r.Info.json } else { $r.Text })
    Add-Case 'I-version' 'zip の中身から版を判定する' '8.1.0,8.1.9' "$((Get-Lane $d 'old').eapVersion),$((Get-Lane $d 'new').eapVersion)"
    $outside = @(foreach ($l in 'old', 'new') { foreach ($c in (Get-Lane $d $l).engine.classes) { if ($c.ContainsKey('jar') -and -not $c.jar.StartsWith((Join-Path $work 'eap'), 'OrdinalIgnoreCase')) { $c.jar } } })
    Add-Case 'I-jars' '翻訳器・ECJ などは、zip から取り出したものだけを読み込む' '2.2.8.Final,2.2.10.Final/0' "$((Get-Lane $d 'old').engine.jastowVersion),$((Get-Lane $d 'new').engine.jastowVersion)/$($outside.Count)" ($outside -join ' ; ')
    $again = Wait-Audit (Begin @{ War = $war; OldZip = $server; NewZip = $manager; NewManagerZip = $maven; WorkDir = $work } $ToolRoot)
    Add-Case 'I-auto' '測定方式を指定しなくても zip を渡せば zip モードになり、新版の 2 つの zip は順序が逆でもよい' '完了,完了' "$((Get-Lane $again.Data 'old').status),$((Get-Lane $again.Data 'new').status)" $again.Info.json
    Add-Case 'I-cache' '同じ zip は、前に展開したものを使う' 2 @(Get-ChildItem -LiteralPath (Join-Path $work 'eap') -Directory).Count
    foreach ($x in @(@('old', 'old'), @('new', 'new'))) {
        $ng = @(foreach ($u in (Get-Lane $d $x[0]).units) { $v = Get-Unit $again.Data $x[1] $u.key; if ($u.state -ne $v.state -or (@($u.classes | ForEach-Object { $_.sha256 }) -join ',') -ne (@($v.classes | ForEach-Object { $_.sha256 }) -join ',')) { $u.key } })
        Add-Case "I-same-$($x[0])" "再実行しても class が SHA-256 まで一致する（$((Get-Lane $d $x[0]).units.Count) 件）" '' ($ng -join ',') $r.Info.json
    }

    # --- 足りない・壊れている・版が違う zip ---
    $check = { param([hashtable]$More) $a = @{ War = $war; OutDir = $base.OutDir; Java = $JdkHome; WorkDir = $work; CheckOnly = $true; TrustWar = $true }; foreach ($k in $More.Keys) { $a[$k] = $More[$k] }; Wait-Audit (Start-Audit $a $ToolRoot) }
    foreach ($x in @(
            @('partial', '片方の ZIP が壊れている場合の環境チェック', @{ OldZip = $cut; NewZip = $maven }, '*cut.zip を ZIP として読み取れません*'),
            @('same', '両版の欄に同じ本体 ZIP を指定', @{ OldZip = $server; NewZip = $server }, '*旧版と新版に同じ ZIP*'),
            @('duplicate', '同じリポジトリを 2 回指定', @{ NewZip = $maven; NewManagerZip = $maven }, '*ZIP が複数*'),
            @('none', 'zip モードを選んだが、zip の指定がない', @{ Mode = 'Zip' }, '*EAP の ZIP が指定されていません*'),
            @('cut', '途中で切れた zip', @{ OldZip = $cut }, '*cut.zip を ZIP として読み取れません*ダウンロードが途中で切れている*'),
            @('missing', '存在しない zip', @{ OldZip = (Join-Path $zips 'x.zip') }, '*ZIP が見つかりません*x.zip*'),
            @('kind', 'EAP でも Maven リポジトリでもない zip', @{ OldZip = $manager }, '*installation-manager.zip は EAP 本体でも Maven リポジトリでもありません*'),
            @('swap', '8.1.9 の zip を 8.1.0 の欄に指定', @{ OldZip = $maven }, '*この欄は 8.1.0 用ですが、検出した版は 8.1.9*'),
            @('swap-new', '8.1.0 の zip を 8.1.9 の欄に指定', @{ NewZip = $server }, '*この欄は 8.1.9 用ですが、検出した版は 8.1.0*'),
            @('jar', 'Jastow の JAR が入っていない Maven リポジトリ', @{ NewZip = $lostZip }, '*必要な JAR が ZIP の中にありません: io.undertow.jastow:jastow*'),
            @('no-pack', 'モジュール定義が入っていない Maven リポジトリ', @{ NewZip = $noPack }, '*Galleon 機能パック*見つかりません*8.1.0 の本体の ZIP も指定すると*'))) {
        $c = & $check $x[2]
        Add-Case "I-bad-$($x[0])" "測れない指定では理由を示す: $($x[1])" $true ($c.Exit -eq 4 -and $c.Text -like $x[3]) $c.Text
    }
    $c = Wait-Audit (Begin @{ War = (Join-Path $wars 'patterns.war'); OldZip = $server; NewZip = $noPack; WorkDir = $work } $ToolRoot)
    $p = Get-Lane $c.Data 'new'
    Add-Case 'I-no-pack' 'モジュール定義が無い Maven リポジトリでも、8.1.0 の本体の zip があれば、その定義に 8.1.9 の JAR を当てはめて測れる' '完了/2.2.10.Final' "$($p.status)/$($p.engine.jastowVersion)" $c.Info.json
    $partial = Wait-Audit (Begin @{ War = (Join-Path $wars 'patterns.war'); OldZip = $cut; NewZip = $maven; WorkDir = $work } $ToolRoot)
    Add-Case 'I-partial' '旧版の ZIP が破損しても新版は測定し、部分失敗を返す' '1/失敗/完了' "$($partial.Exit)/$((Get-Lane $partial.Data 'old').status)/$((Get-Lane $partial.Data 'new').status)" $partial.Info.json
    $single = Wait-Audit (Begin @{ War = (Join-Path $wars 'steps.war'); OldZip = $server; WorkDir = $work } $ToolRoot)
    $one = $single.Data
    Add-Case 'I-single' '旧版だけの場合は新版の値と版間差を空欄にする' '完了/製品未指定/0' "$((Get-Lane $one 'old').status)/$((Get-Lane $one 'new').status)/$(@($one.comparisons | Where-Object { $null -ne $_.diffMax }).Count)" $single.Info.json
    Add-Case 'I-single-rank' '旧版だけでも超過・上限付近のページに順位を付ける' $true (@($one.comparisons | Where-Object { $_.priority -eq 2 -or $_.priority -eq 4 }).Count -gt 5)
    Add-Case 'I-single-settings' '旧版だけなら設定比較は旧版の 8 条件だけで、新版の候補と版間差を出さない' '8/0/0' "$($one.settingTrials.Count)/$($one.newVersionRemedies.Count)/$(@($one.settingTrials.units | Where-Object { $null -ne $_.newMinusOldMax }).Count)"
    $singleNew = Wait-Audit (Begin @{ War = (Join-Path $wars 'patterns.war'); NewZip = $maven; WorkDir = $work } $ToolRoot)
    Add-Case 'I-new-only' '新版だけで測定でき、旧版の値と版間差は空欄になる' '製品未指定/完了/0/0' "$((Get-Lane $singleNew.Data 'old').status)/$((Get-Lane $singleNew.Data 'new').status)/$(@((Get-Lane $singleNew.Data 'old').units | Where-Object { $null -ne $_.max }).Count)/$(@($singleNew.Data.comparisons | Where-Object { $null -ne $_.diffMax }).Count)" $singleNew.Info.json

    if ($OldZip -or $NewZip) {
        $a = @{ War = $war; Mode = 'Zip'; WorkDir = (Join-Path $WorkRoot 'work-real') }
        if ($OldZip) { $a.OldZip = $OldZip }; if ($NewZip) { $a.NewZip = $NewZip }; if ($NewManagerZip) { $a.NewManagerZip = $NewManagerZip }
        $c = Wait-Audit (Begin $a $ToolRoot)
        foreach ($x in @(@('old', $OldZip), @('new', $NewZip))) {
            if (-not $x[1]) { continue }
            $m = Compare-Lane $c.Data $x[0] $d $x[0]
            Add-Case "I-real-$($x[0])" "渡された zip で測定でき、試験用 ZIPと値が一致する（$(Split-Path -Leaf $x[1])、$($m.Count) 件）" "完了/$($m.Measured)/" "$((Get-Lane $c.Data $x[0]).status)/$($m.Same)/$(@($m.Differ) -join ' ; ')" $c.Info.json
            $lane = Get-Lane $c.Data $x[0]
            $jars = @($lane.engine.classes | Where-Object { $_.role -in 'translator', 'ecj', 'jstl', 'jsp-runtime', 'jboss-modules' })
            $other = @($jars | Where-Object { -not $_.jar -or -not $_.jar.StartsWith($lane.eapHome, 'OrdinalIgnoreCase') })
            Add-Case "I-real-jars-$($x[0])" '指定した ZIP のモジュールから翻訳器・ECJ・JSTL などを読み込む' '5/0' "$($jars.Count)/$($other.Count)" $c.Info.json
            $mapped = @($lane.settings | Where-Object { $_.name -eq 'mapped-file' })[0]
            Add-Case "I-real-defaults-$($x[0])" 'JSP の既定値は製品の JspDefinition から読み取る' $true ($mapped.origin -like '*JspDefinition から実際に読んだ値*') $c.Info.json
        }
    } else { Add-Skipped 'I-real' '本物の EAP の zip を使う試験' 'zip がない。再現: tests\Test-Modes.ps1 -Part Zip -JdkHome <JDK21> -WorkRoot <作業場所> -OldZip <jboss-eap-8.1.0.zip> -NewZip <maven-repository.zip> -NewManagerZip <installation-manager.zip>。期待: 測定でき、試験用 ZIPと値が一致する' }
}
Complete-TestGroup
