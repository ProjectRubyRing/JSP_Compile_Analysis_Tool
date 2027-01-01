# 試験用 ZIP で JSP をコンパイルし、クラス・診断・帳票の一致を確かめる。
param([string]$ResultDir, [string]$ToolRoot,
    [Parameter(Mandatory = $true)][string]$JdkHome, [Parameter(Mandatory = $true)][string]$WorkRoot)
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
if (-not $ResultDir) { $ResultDir = Join-Path $PSScriptRoot 'results' }
if (-not $ToolRoot) { $ToolRoot = Split-Path -Parent $PSScriptRoot }
Import-Module (Join-Path $ToolRoot 'modules\JspAudit.Core.psm1') -Force -DisableNameChecking
Import-Module (Join-Path $PSScriptRoot 'lib\TestLib.psm1') -Force -DisableNameChecking
Import-JspAuditCore
Start-TestGroup 'Compile' $ResultDir
$wars = Join-Path $WorkRoot 'wars-compile'
$zips = Get-FixtureZips
[void](& (Join-Path $PSScriptRoot 'New-TestWar.ps1') -OutDir $wars -Name main)
$war = Join-Path $wars 'main.war'
$hash = (Get-FileHash -LiteralPath $war).Hash

[void](& (Join-Path $PSScriptRoot 'New-TestWar.ps1') -OutDir $wars -Name steps)
$stepRun = Start-Audit @{ War = (Join-Path $wars 'steps.war'); OutDir = (Join-Path $WorkRoot 'out-steps'); WorkDir = (Join-Path $WorkRoot 'work-steps'); Java = $JdkHome; TrustWar = $true; OldZip = $zips.OldZip; NewZip = $zips.NewZip; SkipSettingComparison = $true } $ToolRoot
$r = Invoke-Audit @{ War = $war; OutDir = (Join-Path $WorkRoot 'out-compile'); WorkDir = (Join-Path $WorkRoot 'work-compile'); Java = $JdkHome; TrustWar = $true; OldZip = $zips.OldZip; NewZip = $zips.NewZip; KeepWork = $true; SaveJava = $true } $ToolRoot
$d = $r.Data
$ev = $r.Info.json

# --- A: 実コンパイル ---
Add-Case 'A-exit' '失敗や超過を含む WAR でも最後まで完了（終了コード 1）' 1 $r.Exit $ev
$a = Get-Unit $d 'new' '/view/a.jsp'
$cls = $a.classes[0].file
Add-Case 'A-class' '生成 class が実在し、code_length が得られる' 'True/True/True' "$(Test-Path -LiteralPath $cls)/$($a.jspService -gt 0)/$($a.mainBytes -eq (Get-Item -LiteralPath $cls).Length)" $cls
Add-Case 'A-engine' '両版の ZIP に指定した Jastow を読み込む' '2.2.8.Final,2.2.10.Final' "$((Get-Lane $d 'old').engine.jastowVersion),$((Get-Lane $d 'new').engine.jastowVersion)" $ev
Add-Case 'A-not-copied' '2 構成は別々に実測（同じ結果の複写ではない）' $true ((Get-Unit $d 'old' '/limit/jump.jsp').max -ne (Get-Unit $d 'new' '/limit/jump.jsp').max) $ev
Add-Case 'A-war-unchanged' '原本の WAR を変更しない' $hash (Get-FileHash -LiteralPath $war).Hash

# --- C: 内容の種類 ---
foreach ($c in @(
        @('/日本語/一覧 表示.jsp', '日本語・空白・BOM・CRLF'), @('/legacy/sjis.jsp', 'CP932（①を含む）'), @('/view/a.jsp', '同名別階層（view）'), @('/admin/a.jsp', '同名別階層（admin）'),
        @('/view/A.jsp', '大小文字だけ違う名前'), @('/WEB-INF/jsp/hidden.jsp', 'WEB-INF 配下'), @('/doc/page.jspx', 'JSPX と jsp:directive.include'), @('/named/entry.page', 'web.xml の jsp-file'),
        @('/extra/report.mapped', 'jsp-property-group の追加拡張子'), @('/lib/from-jar.jsp', 'JAR の META-INF/resources'), @('/tag/jstl.jsp', 'JSTL'), @('/tag/scripting-var.jsp', 'TagExtraInfo とスクリプト変数・useBean'),
        @('/tag/tagfile.jsp', 'タグファイル（WAR と JAR）'), @('/WEB-INF/tags/box.tag', '共有タグ（WAR）'), @('/WEB-INF/tags/xml.tagx', '共有タグ（XML 形式の .tagx）'), @('WEB-INF/lib/test-tags.jar!/META-INF/tags/panel.tag', '共有タグ（JAR）'))) {
    Add-Case "C-$($c[0])" "$($c[1]) を完全測定できる" '完全測定' (Get-Unit $d 'new' $c[0]).state $ev
}
$x = Get-Unit $d 'new' '/view/a.jsp'; $y = Get-Unit $d 'new' '/view/A.jsp'
Add-Case 'C-case' '大小文字違いの 2 ページが混ざらない（クラス名とハッシュが別）' 'org.apache.jsp.view.a_jsp/org.apache.jsp.view.A_jsp/True' "$($x.class)/$($y.class)/$($x.classes[0].sha256 -ne $y.classes[0].sha256)" $ev
$s = @($d.war.items | Where-Object { $_.webPath -ceq '/size/big-source.jsp' })[0]; $u = Get-Unit $d 'new' '/size/big-source.jsp'
Add-Case 'C-big-source' '原本が 65,535 bytes を超えても、メソッドが小さければ通常' 'True/通常' "$($s.bytes -gt 65535)/$($u.level)" "$($s.bytes) bytes / M=$($u.max)"
$u = Get-Unit $d 'new' '/size/big-class.jsp'
Add-Case 'C-big-class' 'class 全体が 65,535 bytes を超えても、メソッドが小さければ通常' 'True/通常' "$($u.mainBytes -gt 65535)/$($u.level)" "class $($u.mainBytes) bytes / M=$($u.max)"
$s = @($d.war.items | Where-Object { $_.webPath -ceq '/include/small-parent.jsp' })[0]; $u = Get-Unit $d 'new' '/include/small-parent.jsp'
Add-Case 'C-static-include' '小さな親が静的取込で大きくなり、原因の取込元が分かる' 'True/注意//WEB-INF/inc/big.jspf' "$($s.bytes -lt 300)/$($u.level)/$($u.contributions[0].file)" "原本 $($s.bytes) bytes / M=$($u.max)"
Add-Case 'C-contribution-sum' '取込元別の内訳の合計は M と一致' $u.max (($u.contributions | ForEach-Object { $_.bytes } | Measure-Object -Sum).Sum)
$u = Get-Unit $d 'new' '/include/dynamic.jsp'
Add-Case 'C-dynamic-include' '動的 include の呼出し先は親の長さに加えない' 'True/True' "$($u.max -lt 1000)/$((Get-Unit $d 'new' '/include/small-parent.jsp').max -gt 50000)" "親 M=$($u.max)"
Add-Case 'C-dynamic-kinds' '動的 include・forward・実行時に決まる参照を区別' '/include/child.jsp,,/include/small-parent.jsp,/index.jsp' (($u.includes | ForEach-Object { $_.child }) -join ',')
$k = (Get-Unit $d 'new' '/prelude/page.jsp').includes | ForEach-Object { "$($_.kind):$($_.child)" }
Add-Case 'C-prelude' '暗黙の prelude / coda' '暗黙のprelude:/WEB-INF/inc/prelude.jspf,暗黙のcoda:/WEB-INF/inc/coda.jspf' ($k -join ',')
foreach ($c in @(@('/max/helper-method.jsp', '補助メソッド（_jspx_meth_*）'), @('/max/declaration.jsp', 'JSP 宣言部のメソッド'), @('/inner/fragment.jsp', '内部クラス'), @('/WEB-INF/tags/wide.tag', '共有タグ（doTag）'))) {
    $u = Get-Unit $d 'new' $c[0]
    Add-Case "C-area-$($c[0])" "_jspService 以外が最大: $($c[1])" "$($c[1])/True" "$($u.area)/$($null -eq $u.jspService -or $u.max -gt $u.jspService)" "M=$($u.max)、_jspService=$($u.jspService)、最大 $($u.maxClass).$($u.maxMethod)"
}
Add-Case 'C-hidden' '隠れた資源を黙って捨てない' 'True' (@($d.war.items | Where-Object { $_.hiddenBy -and $_.path -eq 'META-INF/resources/index.jsp' }).Count -eq 1)
Add-Case 'C-unused-tag' '参照されないタグは対象外と理由を示す' '対象外' (Get-Unit $d 'new' '/WEB-INF/tags/unused.tag').state
$u = Get-Unit $d 'new' '/include/fragment-only.jsp'
Add-Case 'C-fragment' '断片の単独失敗と親の成功を分ける' 'その他の失敗/True/完全測定' "$($u.state)/$($u.detail -like '*断片の可能性*')/$((Get-Unit $d 'new' '/include/uses-fragment.jsp').state)"
Add-Case 'C-stdout' 'WAR のコードが標準出力へ書いた偽イベントに惑わされない' 'True/True' "$($null -eq (Get-Unit $d 'new' '/fake.jsp'))/$((Get-Content -LiteralPath (Join-Path $r.Info.output 'logs\engine_new.log') -Encoding UTF8 -Raw) -like '*NoisyValidator: 検証中*')"

$e = Get-Lane $d 'new'
$java = @(Get-ChildItem -LiteralPath (Join-Path $r.Info.work 'lane_new\scratch') -Recurse -Filter 'entry_page.java')
Add-Case 'C-jspfile' 'jsp-file だけから届くページは、EAP と同じくサーバーの JSP 設定ではなく Jastow の既定値で翻訳する' 'True/False/0' "$($e.options['x-powered-by'])/$($e.jspFileOptions['named']['x-powered-by'])/$(@($java | Where-Object { [IO.File]::ReadAllText($_.FullName) -like '*X-Powered-By*' }).Count)" "M=$((Get-Unit $d 'new' '/named/entry.page').max)"

# --- E / F: 上限超過と各種エラー ---
foreach ($c in @(
        @('/limit/over.jsp', '上限超過・コンパイル失敗', 'メソッド長超過', 'BytecodeExceeds64KLimit'), @('/limit/clinit.jsp', '上限超過・コンパイル失敗', 'メソッド長超過', 'BytecodeExceeds64KLimitForClinit'),
        @('/WEB-INF/tags/too-long.tag', '上限超過・コンパイル失敗', 'メソッド長超過', 'BytecodeExceeds64KLimit'), @('/limit/string-constant.jsp', 'その他の失敗', '文字列定数の長さ制限', 'TooManyBytesForStringConstant'),
        @('/error/syntax.jsp', 'その他の失敗', '構文エラー', 'ParsingErrorDeleteToken'), @('/error/missing-class.jsp', 'その他の失敗', '依存不足・型の解決失敗', 'CannotImportPackage'),
        @('/error/missing-taglib.jsp', 'その他の失敗', 'TLD・タグ定義', 'JBWEB004113'), @('/error/missing-include.jsp', 'その他の失敗', '取込先の解決失敗', 'JBWEB004036'),
        @('/error/encoding.jsp', 'その他の失敗', 'エンコード', 'JBWEB004163'), @('/error/uses-broken-tag.jsp', 'その他の失敗', '参照タグの失敗', 'JBWEB004060'), @('/error/uses-long-tag.jsp', 'その他の失敗', '参照タグの失敗', 'JBWEB004061'))) {
    $u = Get-Unit $d 'new' $c[0]
    Add-Case "E-$($c[0])" "失敗の分類: $($c[0])" "$($c[1])/$($c[2])/$($c[3])/値なし" "$($u.state)/$($u.diagnostics[0].category)/$($u.diagnostics[0].id)/$(if ($null -eq $u.max) { '値なし' } else { $u.max })" $u.diagnostics[0].message
}
$u = Get-Unit $d 'new' '/error/recursive.jsp'
Add-Case 'E-recursive' '取込の循環を検出し、経路を示す' '取込の循環/True' "$($u.diagnostics[0].category)/$($u.diagnostics[0].message -like '*/error/recursive.jsp → /error/recursive.jsp*')"
Add-Case 'E-syntax-line' '診断に JSP の行番号と生成 Java が付く' '/error/syntax.jsp:3/syntax_jsp.java/True' "$((Get-Unit $d 'new' '/error/syntax.jsp').diagnostics[0].jspFile):$((Get-Unit $d 'new' '/error/syntax.jsp').diagnostics[0].jspLine)/$((Get-Unit $d 'new' '/error/syntax.jsp').diagnostics[0].javaFile)/$((Get-Unit $d 'new' '/error/syntax.jsp').diagnostics[0].javaLine -gt 0)"
Add-Case 'E-tag-both' '1 つの壊れたタグを使う 2 ページの両方からタグを追える' '/WEB-INF/tags/broken.tag,/WEB-INF/tags/broken.tag' ((Get-Unit $d 'new' '/error/uses-broken-tag.jsp').failedTag + ',' + (Get-Unit $d 'new' '/error/uses-broken-tag-2.jsp').failedTag)
Add-Case 'E-newly' 'ZIP の実測で「旧構成で成功 → 新構成で超過」を検出' '/limit/new-over.jsp' (@($d.comparisons | Where-Object { $_.priority -eq 1 } | ForEach-Object { $_.key }) -join ',') $ev
Add-Case 'E-java-saved' '失敗した生成 Java を残せる' $true (Test-Path -LiteralPath (Join-Path $r.Info.output 'generated-java\new\org.apache.jsp.limit.over_jsp.java'))

$s = Wait-Audit $stepRun
Add-Case 'E-skip-trials' '変更前の設定だけを測る指定では追加の JVM を起動せず、成功候補も出さない' '0/2/0' "$($s.Data.settingTrials.Count)/$(@(Get-ChildItem (Join-Path $s.Info.output 'logs') -Filter 'engine_*.log').Count)/$(@($s.Data.newVersionRemedies | Where-Object { $_.recommended }).Count)"
foreach ($l in 'old', 'new') {
    $units = (Get-Lane $s.Data $l).units
    $ok = @($units | Where-Object { $_.state -eq '完全測定' } | ForEach-Object { $_.max } | Sort-Object); $over = @($units | Where-Object { $_.state -like '上限超過*' })
    Add-Case "E-steps-$l" "段階を上げると、95% 以上の成功例と実際の超過の両方が出る。超過に数値は出ず、後のページも続く（$l）" 'True/True/0/完全測定' "$($ok[-1] -ge 62259 -and $ok[-1] -le 65535)/$($over.Count -gt 0)/$(@($over | Where-Object { $null -ne $_.max }).Count)/$((Get-Unit $s.Data $l '/after-all.jsp').state)" "最大の成功 $($ok[-1])、超過 $($over.Count) 件"
}

# --- 集計の整合 ---
foreach ($l in 'old', 'new') {
    $n = @((Get-Lane $d $l).units).Count
    $target = @($d.war.items | Where-Object { ($_.isPage -or $_.isTag) -and -not $_.hiddenBy }).Count
    Add-Case "A-total-$l" "状態別の合計が対象数と一致（$l）" $target $n
}

# --- D: 独立した読取り器との照合 ---
$scratch = Join-Path $r.Info.work 'lane_new\scratch'
$tsv = Join-Path $WorkRoot 'independent.tsv'
$env:JAVA_TOOL_OPTIONS = $null
$o = & (Join-Path $JdkHome 'bin\java.exe') '-Dfile.encoding=UTF-8' (Join-Path $PSScriptRoot 'java\CodeLengthReader.java') $scratch $tsv
# PowerShell の @{} は大小文字を区別しない。a_jsp と A_jsp を取り違えないよう、序数比較の表を使う
$truth = New-Object System.Collections.Hashtable ([StringComparer]::Ordinal)
foreach ($line in [IO.File]::ReadAllLines($tsv, [Text.Encoding]::UTF8)) { $p = $line -split "`t"; $truth["$($p[1].Replace('/', '.'))|$($p[2])|$($p[3])"] = [long]$p[4] }
$same = 0; $diff = 0
foreach ($u in (Get-Lane $d 'new').units) { foreach ($c in $u.classes) { foreach ($m in $c.methods) { if ($null -eq $m.codeLength) { continue }; if ($truth["$($c.name)|$($m.name)|$($m.descriptor)"] -eq $m.codeLength) { $same++ } else { $diff++ } } } }
Add-Case 'D-independent' "実生成 class の code_length が、独立した Java 実装の読取り結果と全件一致（$o）" "$($truth.Count)/0" "$same/$diff" $tsv
$big = Get-Unit $d 'new' '/limit/near-95.jsp'
$jp = & (Join-Path $JdkHome 'bin\javap.exe') -c -p $big.classes[0].file
$last = $null; $in = $false
foreach ($t in $jp) { if ($t -match ' _jspService\(') { $in = $true; continue }; if ($in) { if ($t -match '^\s+(\d+): (\w+)') { $last = @([int]$Matches[1], $Matches[2]) } elseif ($t -match 'Exception table') { break } } }
Add-Case 'D-javap' 'javap で見た最後の命令（return、1 byte）の位置とも矛盾しない' "$($big.max)/return" "$($last[0] + 1)/$($last[1])" $big.classes[0].file

# --- 帳票と元データの一致 ---
$book = Read-Xlsx $r.Info.excel
$t6 = Get-Table $book['06_メソッド明細'] 3
$tie = @($t6 | Where-Object { $_['生成元'] -eq '/max/ties.jsp' -and $_['測定方式'] -eq '製品 8.1.9（zip）' -and $_.ContainsKey('最大') })
Add-Case 'C-ties' '最大が同じ長さで 2 つあるとき、両方に最大の印を付ける' 't1,t2/1' "$(($tie | ForEach-Object { $_['メソッド名'] } | Sort-Object) -join ',')/$(@($tie | ForEach-Object { $_['メソッド長（バイト）'] } | Select-Object -Unique).Count)" $r.Info.excel
$sum = ($t6 | ForEach-Object { if ($_.ContainsKey('メソッド長（バイト）')) { $_['メソッド長（バイト）'] } } | Measure-Object -Sum).Sum
$jsum = 0; $jcount = 0
foreach ($l in $d.lanes) { foreach ($u in $l.units) { foreach ($c in $u.classes) { foreach ($m in $c.methods) { $jcount++; if ($null -ne $m.codeLength) { $jsum += $m.codeLength } } } } }
Add-Case 'G-methods' '06 の行数と code_length の合計が元データと一致' "$jcount/$jsum" "$($t6.Count)/$sum" $r.Info.excel
$t4 = Get-Table $book['04_JSP一覧'] 3
$bad = 0
foreach ($row in $t4) {
    if ($row['測定方式'] -eq '—') { continue }
    $lane = @($d.lanes | Where-Object { $_.title -eq $row['測定方式'] })[0]
    $key = $row['完全パス（大小文字は WAR のとおり）']
    $item = @($d.war.items | Where-Object { ($_.webPath -ceq $key) -or ("$($_.container)!/$($_.path)" -ceq $key) })[0]
    $u = Get-Unit $d $lane.id $item.key
    foreach ($p in @(@('最大メソッド長', 'max'), @('残り', 'remaining'), @('_jspService', 'jspService'), @('主 class（バイト）', 'mainBytes'), @('class 合計（バイト）', 'totalBytes'), @('測定状態', 'state'), @('危険度', 'level'))) {
        $v = if ($row.ContainsKey($p[0])) { $row[$p[0]] } else { $null }
        if ("$v" -cne "$($u[$p[1]])") { $bad++ }
    }
    if ($row['原本（バイト）'] -ne $item.bytes) { $bad++ }
}
Add-Case 'G-list' "04 の全行（$($t4.Count) 行）が元データと一致し、残り = 65,535 − M" 0 $bad $r.Info.excel
$wrong = @($t6 | Where-Object { $_.ContainsKey('メソッド長（バイト）') -and ($_['残り'] -ne 65535 - $_['メソッド長（バイト）'] -or [Math]::Abs($_['使用率'] - $_['メソッド長（バイト）'] / 65535) -gt 1e-12) }).Count
Add-Case 'G-derived' '06 の残りと使用率（丸め前の値）を再計算して一致' 0 $wrong
$lost = @(foreach ($s in $book.Values) { foreach ($c in $s.Values) { if ($c[0] -eq 's' -and $c[1] -match '\?\?') { $c[1] } } })
Add-Case 'G-names' '日本語のファイル名が ? に化けた値を、どのシートにも出さない' 0 $lost.Count ($lost -join ' / ')
Add-Case 'G-sheets' '基準の 9 シートと、設定の比較・対策・詳細・増減理由の 4 シートがそろう' '01_調査概要,02_版間比較,03_優先調査,04_JSP一覧,05_クラス明細,06_メソッド明細,07_取込関係,08_エラー・未測定,09_実行条件,10_設定別比較,11_新版の失敗対策,12_設定別の詳細,13_バイト数の増減理由' (@($book.Keys) -join ',')
$t10 = @(Get-Table $book['10_設定別比較'] '対象の JSP')
$t11 = @(Get-Table $book['11_新版の失敗対策'] '対象の JSP')
$t12 = @(Get-Table $book['12_設定別の詳細'] '対象の JSP')
$t13 = @(Get-Table $book['13_バイト数の増減理由'] '対象の JSP')
# 報告書の見出しと、JSON の呼び方との対応
$headings = [ordered]@{ '基準' = '変更前'; '①' = '①だけ'; '②' = '②だけ'; '③' = '③だけ'; '①②' = '①と②'; '①③' = '①と③'; '②③' = '②と③'; '①②③' = '①②③' }
$labels = @{}; foreach ($k in $headings.Keys) { $labels[$headings[$k]] = $k }
# 大文字・小文字だけ異なる JSP も区別し、両版・全設定の数値と説明を照合する。
$reasons = New-Object 'Collections.Generic.Dictionary[string,object]' ([StringComparer]::Ordinal)
foreach ($row in $t13) { $reasons.Add("$($row['版'])/$($labels[$row['変えた設定']])$($row['対象の JSP'])", $row) }
$bad = 0
foreach ($trial in $d.settingTrials) {
    if ($trial.variant -eq '基準') { continue }
    $ver = if ($trial.lane -eq 'new') { '8.1.9' } else { '8.1.0' }
    foreach ($u in $trial.units) {
        $base = Get-Unit $d $trial.lane $u.key
        $x = $reasons["$ver/$($trial.variant)$($u.key)"]
        if ("$($x['変更前'])" -ne "$($base.max)" -or "$($x['変更後'])" -ne "$($u.max)" -or "$($x['差'])" -ne "$($u.diffMax)" -or
            -not $u.explanation -or -not $u.effects -or $x['最大メソッド長の変化'] -cne $u.explanation -or
            $x['設定を 1 つずつ加えたときの増減と理由'] -cne $u.effects) { $bad++ }
    }
}
Add-Case 'G-reason-values' '13 は JSP・共有タグごとに両版の 7 通りのバイト数、差、説明を JSON と一致させる' "$($d.comparisons.Count * 14)/0" "$($t13.Count)/$bad"
$effects = '設定を 1 つずつ加えたときの増減と理由'
$why = '最大メソッド長の変化'
$lines = $reasons['8.1.9/①/limit/near-95.jsp']
$pair = $reasons['8.1.9/①②/limit/near-95.jsp']
$triple = $reasons['8.1.9/①②③/limit/new-danger.jsp']
Add-Case 'G-reason-lines' '①は生成 Java の書き出し箇所数で説明し、①②で効果が重なることを示す' 'True/True/True' "$($lines[$effects] -like '*7,951 か所から*減*')/$($pair[$effects] -like '*②に①を追加*増減なし*文字配列*')/$($pair['変更後'] -eq $reasons['8.1.9/②/limit/near-95.jsp']['変更後'])"
$bad = 0
foreach ($pairing in @(@('②③','①'), @('①③','②'), @('①②','③'))) {
    $diff = $triple['変更後'] - $reasons["8.1.9/$($pairing[0])/limit/new-danger.jsp"]['変更後']
    $effect = if ($diff -eq 0) { '増減なし' } else { [Math]::Abs($diff).ToString('N0') + $(if ($diff -lt 0) { ' バイト減' } else { ' バイト増' }) }
    if ($triple[$effects] -notlike "*$($headings[$pairing[0]])に$($pairing[1])を追加　$effect*") { $bad++ }
}
Add-Case 'G-reason-triple' '①②③の効果は 1 つずつ外した全 3 条件から差を検算できる' 0 $bad
Add-Case 'G-reason-pooling' '同じタグの③が旧版で増加・新版で減少することを区別し、返却判定の変化を示す' 'True/True' "$($reasons['8.1.0/③/limit/jump.jsp'][$effects] -like '*バイト増*個別*')/$($reasons['8.1.9/③/limit/jump.jsp'][$effects] -like '*バイト減*返却済み*282 か所*')"
Add-Case 'G-reason-methods' '最大メソッド以外の初期化・タグ処理の増減と、分量の大きい取り込み元を示す' 'True/True/True' "$($pair[$effects] -like '*初期化*バイト増*')/$($reasons['8.1.9/③/tag/jstl.jsp'][$effects] -like '*増減なし*補助メソッドの合計*バイト減*')/$($reasons['8.1.9/①/include/small-parent.jsp'][$why] -like '*52,785 バイト*/WEB-INF/inc/big.jspf*')"
Add-Case 'G-reason-moved' '最長メソッドの交代、専用ページ、参照タグの失敗、変更前の長さが不明な場合を区別する' 'True/True/True/True' "$($reasons['8.1.9/②/max/helper-method.jsp'][$why] -like '*_jspx_meth_*から _jspService*')/$($reasons['8.1.9/①/named/entry.page'][$why] -like '*jsp-file*適用されません*')/$($reasons['8.1.9/①/error/uses-long-tag.jsp'][$why] -like '*too-long.tag*')/$($reasons['8.1.9/①/limit/over.jsp'][$why] -like '*削減量は不明*')"
$variants = '基準,①,②,③,①②,①③,②③,①②③'
Add-Case 'G-trial-rows' '10 は 1 行 1 対象、12 は対象ごとに変更前と 7 通り、11 は新版の全失敗を載せる' "$($d.comparisons.Count)/$($d.comparisons.Count * 8)/$(@($e.units | Where-Object { $_.state -like '*失敗' }).Count)" "$($t10.Count)/$($t12.Count)/$($t11.Count)"
$bad = 0
foreach ($row in $t10) {
    $cells = @(@($d.settingTrials | Where-Object { $_.lane -eq 'new' }) | ForEach-Object { , @($_, $headings[$_.variant]) }) + , @(@($d.settingTrials | Where-Object { $_.lane -eq 'old' -and $_.variant -eq '基準' })[0], "8.1.0`n（変更前）")
    foreach ($cell in $cells) {
        $u = @($cell[0].units | Where-Object { $_.key -ceq $row['対象の JSP'] })[0]
        $expected = switch ($(if ($u) { $u.state } else { '' })) { '完全測定' { $u.max } '上限超過・コンパイル失敗' { '上限超過' } 'その他の失敗' { 'エラー' } default { '未測定' } }
        if ("$($row[$cell[1]])" -cne "$expected") { $bad++ }
    }
}
Add-Case 'G-trial-values' '10 の新版 8 通りと旧版の変更前が元データと一致し、失敗は「上限超過」「エラー」と表示する' 0 $bad $r.Info.excel
# 表の上に置いた、列ごとの設定値と件数
$sheet = $book['10_設定別比較']
$top = @{}; foreach ($k in $sheet.Keys) { if ($k -match '^A(\d+)$') { $top["$($sheet[$k][1])"] = [int]$Matches[1] } }
$bad = 0; $column = 2
foreach ($v in $headings.Keys) {
    $letter = [string][char](65 + $column++)
    $trial = @($d.settingTrials | Where-Object { $_.lane -eq 'new' -and $_.variant -eq $v })[0]
    $real = @($trial.units | Where-Object { $_.key -ceq '/limit/near-95.jsp' })[0].effective
    foreach ($p in @(@('① mapped-file', 'mapped-file'), @('② generate-strings-as-char-arrays', 'generate-strings-as-char-arrays'), @('③ tag-pooling', 'tag-pooling'))) { if ($sheet["$letter$($top[$p[0]])"][1] -cne "$($real[$p[1]])".ToLowerInvariant()) { $bad++ } }
    $ok = @($trial.units | Where-Object { $_.state -eq '完全測定' -or $_.state -eq '部分測定' }).Count
    if ($sheet["$letter$($top['成功する件数'])"][1] -ne $ok) { $bad++ }
}
Add-Case 'G-trial-legend' '10 の列ごとの設定値が、翻訳器が実際に使った値と一致する。成功する件数も元データと一致する' 0 $bad $r.Info.excel
foreach ($side in 'old', 'new') {
    $trials = @($d.settingTrials | Where-Object { $_.lane -eq $side })
    $logs = @($trials | ForEach-Object { Split-Path -Leaf $_.log })
    $starts = @(Get-Content -LiteralPath (Join-Path $r.Info.output "logs\engine_$side-settings.log") -Encoding UTF8 | Where-Object { $_ -like '==== JVM PID *' }).Count
    Add-Case "E-trials-$side" '変更前は専用の JVM で測り、設定を変えた 7 通りは 1 つの JVM でまとめて測る' "$variants/engine_$side.log/engine_$side-settings.log/1" "$(($trials.variant) -join ',')/$($logs[0])/$(($logs[1..7] | Select-Object -Unique) -join ',')/$starts"
    $bad = 0
    foreach ($trial in $trials) {
        $flags = @($trial.units | Where-Object { $_.key -ceq '/limit/near-95.jsp' })[0].effective
        if ($flags['mapped-file'] -ne ($trial.variant -notlike '*①*') -or $flags['generate-strings-as-char-arrays'] -ne ($trial.variant -like '*②*') -or $flags['tag-pooling'] -ne ($trial.variant -notlike '*③*')) { $bad++ }
        $named = @($trial.units | Where-Object { $_.key -ceq '/named/entry.page' })[0]
        if ($named.detail -notlike '*jsp-file*' -or $named.max -ne (Get-Unit $d $side $named.key).max) { $bad++ }
        foreach ($u in $trial.units) {
            $base = Get-Unit $d $side $u.key
            foreach ($p in @(@('max','diffMax'), @('jspService','diffJspService'), @('mainBytes','diffMainBytes'), @('totalBytes','diffTotalBytes'))) {
                $expected = if ($trial.variant -ne '基準' -and $base.state -eq '完全測定' -and $u.state -eq '完全測定' -and $null -ne $base[$p[0]] -and $null -ne $u[$p[0]]) { $u[$p[0]] - $base[$p[0]] } else { $null }
                if ("$expected" -ne "$($u[$p[1]])") { $bad++ }
            }
        }
    }
    Add-Case "E-effective-$side" 'Jastow の実効値と各設定での全差分を検算。jsp-file 専用のページには適用しない' 0 $bad
}
$near = @($t12 | Where-Object { $_['対象の JSP'] -eq '/limit/near-95.jsp' -and $_['設定'] -eq '①だけ' })[0]
Add-Case 'G-mapped' '① で両版のメソッド長が減る。版の差は同じ設定どうしで計算する' 'True/True/True' "$($near['8.1.0 変更前との差'] -lt 0)/$($near['8.1.9 変更前との差'] -lt 0)/$($near['版の差（8.1.9 − 8.1.0）'] -eq ($near['8.1.9 最大メソッド長'] - $near['8.1.0 最大メソッド長']))"
$over = @($t12 | Where-Object { $_['対象の JSP'] -eq '/limit/over.jsp' -and $_['設定'] -eq '①だけ' })[0]
$row = @($t10 | Where-Object { $_['対象の JSP'] -eq '/limit/over.jsp' })[0]
$fix = @($t11 | Where-Object { $_['対象の JSP'] -eq '/limit/over.jsp' })[0]
$length = $fix["推奨の設定での`n最大メソッド長"]
Add-Case 'G-remedy' '上限超過から成功に変わる設定と、その長さを示し、測れない差は空欄にする' "成功/False/①だけ、または②だけ/設定を変える/①だけ、または②だけ/$($row[$headings[$d.settingSummary.recommended]])/$(65535 - $length)" "$($over['8.1.9 結果'])/$($over.ContainsKey('8.1.9 変更前との差'))/$($row['この JSP を成功させる設定'])/$($fix['対策'])/$($fix['成功させる設定'])/$length/$($fix["上限までの`n残り"])"
$never = @($t11 | Where-Object { $_['対象の JSP'] -eq '/limit/new-over.jsp' })[0]; $cause = @($t11 | Where-Object { $_['対象の JSP'] -eq '/error/syntax.jsp' })[0]
Add-Case 'G-remedy-others' '設定で成功しない JSP は修正箇所を、別の原因の失敗は診断の位置と直し方を示す' 'JSP を修正する/なし/True/原因を取り除く/True' "$($never['対策'])/$($never['成功させる設定'])/$($never['次にすること'] -like '*①②③を変えても成功しません*_jspService*/limit/new-over.jsp*')/$($cause['対策'])/$($cause['次にすること'] -like '*/error/syntax.jsp の 3 行目*')"
$syntax = @($d.newVersionRemedies | Where-Object { $_.key -eq '/error/syntax.jsp' })[0]
$best = @($d.newVersionRemedies | Where-Object { $_.key -eq '/limit/over.jsp' })[0]
$cmd = '/subsystem=undertow/servlet-container=default/setting=jsp:write-attribute(name=generate-strings-as-char-arrays, value=true)'
Add-Case 'G-best' '新しい失敗の数が同じ候補では、設定の数が少なく、この JSP が最も短くなる②を案内する' "②/$cmd" "$($best.recommended)/$($best.commands)"
$jump = @($t10 | Where-Object { $_['対象の JSP'] -eq '/limit/jump.jsp' })[0]
Add-Case 'G-trial-version-diff' '10 の増減が 02 と同じ符号・大きさになる' (@($d.comparisons | Where-Object { $_.key -eq '/limit/jump.jsp' })[0].diffMax) $jump["版による増減`n（変更前）"]
Add-Case 'G-no-remedy' '7 通りとも構文エラーなら設定を勧めず原因別の対処を示す' '0/True/True' "$($syntax.candidates.Count)/$($null -eq $syntax.commands)/$($syntax.advice -like '*7 通りのどの設定でも失敗*記述を直してください*')"

# --- どの設定で成功するか（01 と 11 の結論） ---
$sum = $d.settingSummary
$failed = @((Get-Lane $d 'new').units | Where-Object { $_.state -like '*失敗' } | ForEach-Object { $_.key } | Sort-Object)
$listed = @(@($sum.targets) + @($sum.otherCauses) + @($sum.jspFileOnly) | Sort-Object)
Add-Case 'G-summary-all' '新版で失敗した全対象を「設定で直る見込みを調べた」「別の原因」「jsp-file 専用」のどれか 1 つに分ける' ($failed -join ',') ($listed -join ',')
$bad = 0
foreach ($o in $sum.outcomes) {
    $trial = @($d.settingTrials | Where-Object { $_.lane -eq 'new' -and $_.variant -eq $o.variant })[0]
    $state = New-Object System.Collections.Hashtable ([StringComparer]::Ordinal); foreach ($u in $trial.units) { $state[$u.key] = $u.state }
    $fixed = @($sum.targets | Where-Object { $state[$_] -eq '完全測定' }).Count
    $broken = @((Get-Lane $d 'new').units | Where-Object { $_.state -eq '完全測定' -and $state[$_.key] -like '*失敗' }).Count
    if ($o.fixed -ne $fixed -or @($o.newlyFailing).Count -ne $broken) { $bad++ }
}
Add-Case 'G-summary-counts' '組み合わせごとの「成功に変わる件数」「新しく失敗する件数」を元データから数え直して一致' '0/一部成功/①/3' "$bad/$($sum.verdict)/$($sum.recommended)/$(@($sum.neverFixed).Count)"
foreach ($s in '01_調査概要', '11_新版の失敗対策') {
    $text = ($book[$s].Values | ForEach-Object { $_[1] }) -join ''
    Add-Case "G-conclusion-$($s.Substring(0, 2))" "結論に、設定の名前と値、成功する件数、残る JSP を書く: $s" 'True/True/True' "$($text -like '*① mapped-file=false に設定すると、8.1.9 で失敗している 6 件（JSP 5 件、共有タグ 1 件）のうち 3 件が成功します（実測）。全件が成功する組み合わせはありません。*')/$($text -like '*①②③をどう組み合わせても成功しない 3 件*/limit/new-over.jsp*')/$($text -like '*① mapped-file*② generate-strings-as-char-arrays*③ tag-pooling*')"
}
# 01 の組み合わせの表を、列（設定値）と行（JSP）の両方向で元データと照合する
$sheet = $book['01_調査概要']
$top = @{}; foreach ($k in $sheet.Keys) { if ($k -match '^A(\d+)$') { $top["$($sheet[$k][1])"] = [int]$Matches[1] } }
$head = $top['設定値と結果']; $bad = 0; $column = 1
foreach ($v in $headings.Keys) {
    $letter = [string][char](65 + $column++)
    $trial = @($d.settingTrials | Where-Object { $_.lane -eq 'new' -and $_.variant -eq $v })[0]
    $units = New-Object System.Collections.Hashtable ([StringComparer]::Ordinal); foreach ($u in $trial.units) { $units[$u.key] = $u }
    $real = $units['/limit/near-95.jsp'].effective
    $name = $headings[$v] + $(if ($v -eq $sum.recommended) { "`n推奨" })
    if ($sheet["$letter$head"][1] -cne $name) { $bad++ }
    $i = 1; foreach ($p in 'mapped-file', 'generate-strings-as-char-arrays', 'tag-pooling') { if ($sheet["$letter$($head + $i++)"][1] -cne "$($real[$p])".ToLowerInvariant()) { $bad++ } }
    foreach ($key in $sum.targets) { if ($sheet["$letter$($top[$key])"][1] -cne $(if ($units[$key].compiled) { '○' } else { '×' })) { $bad++ } }
    if ($v -ne '基準') {
        $o = @($sum.outcomes | Where-Object { $_.variant -eq $v })[0]
        if ($sheet["$letter$($top['成功に変わる件数（6 件中）'])"][1] -ne $o.fixed -or $sheet["$letter$($top['新しく失敗する件数'])"][1] -ne @($o.newlyFailing).Count) { $bad++ }
    }
}
Add-Case 'G-answer-table' '01 の表で、列の設定値は翻訳器の実効値と、○×と件数は測定結果と一致する' 0 $bad $r.Info.excel
$command = @($d.settingTrials | Where-Object { $_.lane -eq 'new' -and $_.variant -eq $sum.recommended })[0].commands
Add-Case 'G-answer-command' '01 に、推奨の設定にするコマンドだけを、途中で折り返さずに載せる' "$command/1/True" "$(@($sheet.Values | Where-Object { $_[1] -like '/subsystem=*' } | ForEach-Object { $_[1] }) -join '|')/$(@($sheet.Values | Where-Object { $_[1] -like '/subsystem=*' }).Count)/$(@($sheet.Values | Where-Object { $_[1] -ceq ':reload' }).Count -eq 1)"
$text = ($book['11_新版の失敗対策'].Values | ForEach-Object { $_[1] }) -join "`n"
Add-Case 'G-commands' '11 に①②③の jboss-cli コマンドと reload を載せ、推奨の設定で変えるものを示す' '3/True/1/2' "$($text.Split([string[]]@('/subsystem=undertow/servlet-container=default/setting=jsp:write-attribute'), 'None').Count - 1)/$($text -like '*:reload*')/$(@($book['11_新版の失敗対策'].Values | Where-Object { $_[1] -ceq '変更する' }).Count)/$(@($book['11_新版の失敗対策'].Values | Where-Object { $_[1] -ceq '変更しない' }).Count)"
$c = @($d.comparisons | Where-Object { $_.key -eq '/limit/new-over.jsp' })[0]
Add-Case 'E-product-newly' 'ZIP で「8.1.0 で成功 → 8.1.9 でメソッド長超過」' '1/61951/上限超過・コンパイル失敗/差は空欄' "$($c.priority)/$((Get-Unit $d 'old' $c.key).max)/$((Get-Unit $d 'new' $c.key).state)/$(if ($null -eq $c.diffMax) { '差は空欄' } else { $c.diffMax })" $c.reason
$c = @($d.comparisons | Where-Object { $_.key -eq '/limit/jump.jsp' })[0]
Add-Case 'E-product-danger' 'ZIP で「通常 → 危険」。差は 8.1.9 − 8.1.0' "3/$((Get-Unit $d 'new' $c.key).max - (Get-Unit $d 'old' $c.key).max)" "$($c.priority)/$($c.diffMax)" $c.reason
$bad = @($d.comparisons | Where-Object { $_.comparable -and $_.diffMax -ne ((Get-Unit $d 'new' $_.key).max - (Get-Unit $d 'old' $_.key).max) }).Count
Add-Case 'B-sign' '全行の差分の符号と値を再計算して一致' 0 $bad
$book = Read-Xlsx $r.Info.excel; $t2 = Get-Table $book['02_版間比較'] 4
$n = 0; foreach ($row in $t2) { $c = @($d.comparisons | Where-Object { $_.key -ceq $row['対象パス'] })[0]; $x = if ($row.ContainsKey('新−旧 最大メソッド')) { $row['新−旧 最大メソッド'] } else { $null }; if ("$x" -ne "$($c.diffMax)") { $n++ } }
Add-Case 'G-02-diff' "02 の差分（$($t2.Count) 行）が元データと一致し、測れない行は空欄" 0 $n $r.Info.excel
$order = @($t2 | ForEach-Object { $_['優先区分'] } | Select-Object -Unique)
Add-Case 'G-02-order' '02 の並び順' '新版で新たに上限超過,上限超過（その他）,新版で新たに危険域,上限に近い（注意以上）,余裕あり,要確認' ($order -join ',') $r.Info.excel
$first = ($book['01_調査概要'].Values | ForEach-Object { $_[1] }) -join ' '
Add-Case 'G-01-zip' '実測だけの概要に推定の案内を混ぜない' 'True/False' "$($first -like '*実測で判定できた*')/$($first -like '*推定値*')"
Remove-Item -LiteralPath $r.Info.work -Recurse -Force

# ①②が既に有効なら実際のコンパイルは基準と③だけ。結果を再利用しても 7 通りの説明を表示する。
$config = Join-Path $wars 'preset.json'
[IO.File]::WriteAllText($config, '{"mapped-file":false,"generate-strings-as-char-arrays":true}')
$request = New-JspAuditRequest @{ War = $war; NewZip = $zips.NewZip; NewConfig = $config; Java = $JdkHome; TrustWar = $true; OutDir = (Join-Path $WorkRoot 'out-preset'); WorkDir = (Join-Path $WorkRoot 'work-compile') }
$run = [JspAudit.AuditRun]::new((New-JspAuditPlan $request -SkipProbe).Options)
$run.Start()
if (-not $run.Wait(120000)) { $run.Cancel(); throw '設定済みの項目を含む測定が時間内に終わりませんでした。' }
$preset = (Read-Json $run.JsonPath).settingTrials
$pages = 2 * $preset[0].pages
Add-Case 'G-reuse-progress' '基準と③のみを実行し、進捗が全件に達する' "8/$pages/$pages" "$($preset.Count)/$($run.Progress.Done)/$($run.Progress.Total)"
$already = @($preset[4].units | Where-Object { $_.key -ceq '/limit/new-danger.jsp' })[0]
$again = @($preset[7].units | Where-Object { $_.key -ceq $already.key })[0]
Add-Case 'G-reuse-reason' '設定済みの①②の差は 0。①②③では③の効果だけを説明する' '基準/0/③/True/True' "$($preset[4].sameAs)/$($already.diffMax)/$($preset[7].sameAs)/$($again.diffMax -lt 0)/$($again.effects -like '*①を追加*変更前から設定済み*②を追加*変更前から設定済み*③を追加*バイト減*')"
# 生成 Java が同じときに前の条件の結果を使っても、その設定だけを単独で測った値と変わらない
$bad = 0
foreach ($x in @(@(0, '①②'), @(3, '①②③'))) {
    $shared = @($d.settingTrials | Where-Object { $_.lane -eq 'new' -and $_.variant -eq $x[1] })[0]
    $units = New-Object System.Collections.Hashtable ([StringComparer]::Ordinal); foreach ($u in $shared.units) { $units[$u.key] = $u }
    foreach ($u in $preset[$x[0]].units) { foreach ($p in 'state', 'max', 'maxMethod', 'jspService', 'mainBytes', 'totalBytes', 'initializerBytes', 'tagHelperBytes') { if ("$($u[$p])" -cne "$($units[$u.key][$p])") { $bad++ } } }
}
Add-Case 'G-reuse-same' "同じ設定を変更前として単独で測った値と、まとめて測った値が一致する（$($preset[0].units.Count) 件 × 2 通り）" 0 $bad
Complete-TestGroup
