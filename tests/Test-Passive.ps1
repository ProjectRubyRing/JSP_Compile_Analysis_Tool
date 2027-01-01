# JDK なしの棚卸しと異常系の試験（A・F）。
param([string]$ResultDir, [string]$ToolRoot, [Parameter(Mandatory = $true)][string]$JdkHome, [Parameter(Mandatory = $true)][string]$WorkRoot,
    [ValidateSet('NoJdk', 'Input', 'Output')][string]$Part = 'NoJdk')
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
if (-not $ResultDir) { $ResultDir = Join-Path $PSScriptRoot 'results' }
if (-not $ToolRoot) { $ToolRoot = Split-Path -Parent $PSScriptRoot }
Import-Module (Join-Path $ToolRoot 'modules\JspAudit.Core.psm1') -Force -DisableNameChecking
Import-Module (Join-Path $PSScriptRoot 'lib\TestLib.psm1') -Force -DisableNameChecking
Import-JspAuditCore
Start-TestGroup "Passive-$Part" $ResultDir
$wars = Join-Path $WorkRoot 'wars-passive'
[void](& (Join-Path $PSScriptRoot 'New-TestWar.ps1') -OutDir $wars -Name main, empty, broken, hostile, ear, container, mappings)
$base = @{ OutDir = (Join-Path $WorkRoot 'out-passive'); WorkDir = (Join-Path $WorkRoot 'work-passive') }
function Begin([hashtable]$More) { $a = $base.Clone(); foreach ($k in $More.Keys) { $a[$k] = $More[$k] }; Start-Audit $a $ToolRoot }

if ($Part -eq 'NoJdk') {
# --- JDK なし（存在しない場所を指定して「見つからない」状態を作る） ---
$untrusted = Begin @{ War = (Join-Path $wars 'main.war') ; Java = $JdkHome }
$r = Wait-Audit (Begin @{ War = (Join-Path $wars 'main.war'); Java = (Join-Path $WorkRoot 'no-jdk'); TrustWar = $true })
$d = $r.Data
Add-Case 'A-nojdk' 'JDK がなくても終了せず、棚卸しと Excel 出力ができる' '1/True' "$($r.Exit)/$(Test-Path -LiteralPath $r.Info.excel)" $r.Info.excel
$book = Read-Xlsx $r.Info.excel
$t4 = Get-Table $book['04_JSP一覧'] 3
$row = @($t4 | Where-Object { $_['完全パス（大小文字は WAR のとおり）'] -ceq '/index.jsp' })[0]
Add-Case 'A-nojdk-row' '原本 bytes を出し、メソッド長は未測定、必要条件を示す' '未測定/True/True' "$($row['測定状態'])/$($row['原本（バイト）'] -gt 0)/$($row['状態の詳細'] -like '*JDK 17 以上（推奨 21）*既存の class を取り込んでください*')" $row['状態の詳細']
$first = ($book['01_調査概要'].Values | ForEach-Object { $_[1] }) -join "`n"
Add-Case 'A-nojdk-overview' '未測定を「問題なし」と表示しない。原本の大きい順は参考と明記' 'True/True' "$($first -like '*上限を超えるか判定できません*')/$($first -like '*参考: 原本の大きい順（メソッド長の大小を示すものではない）*')"
$inc = @($d.war.passiveIncludes | Where-Object { $_.parent -eq '/include/small-parent.jsp' })
Add-Case 'A-nojdk-include' '受動走査で取込関係を出す（コメント内は拾わない・推定と明記）' '1//WEB-INF/inc/big.jspf/受動走査（推定）' "$($inc.Count)/$($inc[0].child)/$($inc[0].basis)"
$m = @($d.war.items | Where-Object { $_.webPath -eq '/日本語/一覧 表示.jsp' })[0]
Add-Case 'A-nojdk-bom' 'BOM と pageEncoding を記録' 'UTF-8/UTF-8' "$($m.bom)/$($m.declaredEncoding)"
$zip = [IO.Compression.ZipFile]::OpenRead((Join-Path $wars 'main.war')); $ng = 0
foreach ($i in $d.war.items) { if ($i.container -ne 'WAR') { continue }; if ($zip.GetEntry($i.path).Length -ne $i.bytes) { $ng++ } }
$zip.Dispose()
Add-Case 'A-nojdk-bytes' '原本 bytes は ZipArchiveEntry.Length と全件一致' 0 $ng
$r = Wait-Audit $untrusted
Add-Case 'A-untrusted' '信頼の確認がなければ、JDK があってもコンパイルしない' '0/False' "$(@($r.Data.lanes | Where-Object { $null -ne $_.engine }).Count)/$($r.Data.compile)" $r.Info.json
Add-Case 'A-no-trials' 'JDK なし・信頼確認なしでは設定比較も実行しない' '0/0' "$($d.settingTrials.Count)/$($r.Data.settingTrials.Count)"

}
if ($Part -eq 'Input') {
# --- 壊れた入力 ---
$broken = Begin @{ War = (Join-Path $wars 'broken.war') }
$empty = Begin @{ War = (Join-Path $wars 'empty.war'); Java = $JdkHome; TrustWar = $true }
$hostile = Begin @{ War = (Join-Path $wars 'hostile.war'); Java = $JdkHome; TrustWar = $true; KeepWork = $true }
$two = Join-Path $WorkRoot 'two-containers.xml'
[IO.File]::WriteAllText($two, '<server xmlns="urn:jboss:domain:20.0"><profile><subsystem xmlns="urn:jboss:domain:undertow:14.0" default-servlet-container="default"><servlet-container name="default"><jsp-config/></servlet-container><servlet-container name="special"><jsp-config x-powered-by="false" tag-pooling="false"/></servlet-container></subsystem></profile></server>')
$c1 = Begin @{ War = (Join-Path $wars 'container.war'); Java = $JdkHome; TrustWar = $true; NewConfig = $two }
$mappingWar = Join-Path $wars 'mappings.war'
$mapped = Begin @{ War = $mappingWar; Java = $JdkHome; TrustWar = $true; Threads = 3 }
$passive = Begin @{ War = $mappingWar; Java = $JdkHome }
$measured = Begin (@{ War = $mappingWar; Java = $JdkHome; TrustWar = $true } + (Get-FixtureZips))
$r = Wait-Audit $broken
Add-Case 'F-broken' '壊れた WAR: 理由を示して終了コード 2、報告書は残す' '2/True/True' "$($r.Exit)/$($r.Data.warError -like '*終端レコード*')/$(Test-Path -LiteralPath $r.Info.excel)" $r.Data.warError
$summary = ((Read-Xlsx $r.Info.excel)['01_調査概要'].Values | ForEach-Object { $_[1] }) -join ' '
Add-Case 'F-broken-summary' 'WAR の破損を対象なしと誤って案内しない' 'True/False' "$($summary -like '*WAR を開けなかった*')/$($summary -like '*対象の JSP はありません*')"
$r = Wait-Audit (Begin @{ War = (Join-Path $wars 'ear.war') })
Add-Case 'F-ear' 'EAR を選んだ場合は、中の WAR を指定するよう案内する' $true ($r.Data.notices[0] -like '*中に別の WAR がある（web.war）*取り出して*')
$r = Wait-Audit $empty
Add-Case 'F-empty' 'JSP がない WAR: その旨を示して正常に終える' '0/翻訳対象の JSP が WAR 内にない' "$($r.Exit)/$($r.Data.notices[0])" $r.Info.excel
$summary = ((Read-Xlsx $r.Info.excel)['01_調査概要'].Values | ForEach-Object { $_[1] }) -join ' '
Add-Case 'F-empty-summary' 'JSP がない場合に全件測定したかのような案内を出さない' 'True/False' "$($summary -like '*比較対象の JSP はありません*')/$($summary -like '*すべての対象を測定*')"
$r = Wait-Audit $c1
$trial = @($r.Data.settingTrials | Where-Object { $_.lane -eq 'estNew' -and $_.variant -eq '①' })[0]
$flags = $trial.units[0].effective
Add-Case 'C-trial-container' '① だけを書き込み、指定済みの③とコンテナー名を維持する' 'False/False/False/1/True' "$($flags['mapped-file'])/$($flags['generate-strings-as-char-arrays'])/$($flags['tag-pooling'])/$($trial.overrides.Count)/$($trial.commands -ceq '/subsystem=undertow/servlet-container=special/setting=jsp:write-attribute(name=mapped-file, value=false)')"
$reuse = @($r.Data.settingTrials | Where-Object { $_.lane -eq 'estNew' } | ForEach-Object { "$($_.variant)=$($_.sameAs)" }) -join ','
Add-Case 'C-trial-reuse' '変更前からすでに③なら、③を含む組み合わせは測り直さず、同じ値になる組み合わせの結果を使う' '基準=,①=,②=,③=基準,①②=,①③=①,②③=②,①②③=①②' $reuse
$x = @((Get-Lane $r.Data 'estNew').settings | Where-Object { $_.name -eq 'x-powered-by' })[0]
Add-Case 'C-container' 'jboss-web.xml が指定する servlet-container の JSP 設定を使う（既定のものを使わない）' 'false/True/10' "$($x.value)/$($x.origin -like '*servlet-container special*')/$((Get-Unit $r.Data 'estOld' '/a.jsp').max - (Get-Unit $r.Data 'estNew' '/a.jsp').max)" $x.origin
Add-Case 'C-container-note' '設定ファイルがない側には、反映できていないことを警告する' $true (((Get-Lane $r.Data 'estOld').warnings -join ' ') -like '*servlet-container "special" を指定している*')
Add-Case 'C-jspfile-both' '*.jsp と jsp-file の両方から届くページは通常の設定で測り、もう一方の経路を注記する' 'True/True' "$((Get-Unit $r.Data 'estNew' '/both.jsp').max -eq (Get-Unit $r.Data 'estNew' '/a.jsp').max)/$(@($r.Data.war.items | Where-Object { $_.webPath -eq '/both.jsp' })[0].reason -like '*jsp-file（servlet-name top）からも使われる*')"
$r = Wait-Audit $mapped
$log = [IO.File]::ReadAllText((Join-Path (Split-Path -Parent $r.Info.excel) 'logs\audit.log'), [Text.Encoding]::UTF8)
Add-Case 'C-threads' '並列数を指定したときは、JVM を 1 つずつ、指定した並列数で動かす' $true ($log -like '*JVM の数: 1（同時に 1、1 つあたりの並列数 3）*')
$entry = Get-Unit $r.Data 'estNew' '/entry.jspf'
Add-Case 'C-jspfile-fragment' 'jsp-file で単独のページに指定された JSPF を専用の設定で測る' '完全測定/True' "$(if ($entry) { $entry.state })/$((Get-Lane $r.Data 'estNew').jspFileOptions.ContainsKey('fragment'))"
$item = @($r.Data.war.items | Where-Object { $_.webPath -eq '/index.mapped' })[0]
Add-Case 'C-mapped-scan' '追加拡張子も宣言と include を走査し、コメント内の指定は無視する' 'UTF-8/UTF-8/1' "$($item.declaredEncoding)/$($item.configEncoding)/$(@($r.Data.war.passiveIncludes | Where-Object { $_.parent -eq '/index.mapped' -and $_.child -eq '/part.jspf' }).Count)"
Add-Case 'C-mapped-compile' 'コメントと web.xml の文字コードが違っても推定できる' '完全測定' (Get-Unit $r.Data 'estNew' '/index.mapped').state
$xml = @($r.Data.war.items | Where-Object { $_.webPath -eq '/xml.mapped' })[0]
Add-Case 'C-mapped-xml' '完全一致の文字コードと XML 形式の指定が拡張子の指定より優先される' 'ISO-8859-1/ISO-8859-1/完全測定' "$($xml.configEncoding)/$($xml.declaredEncoding)/$((Get-Unit $r.Data 'estNew' '/xml.mapped').state)"
Add-Case 'C-jspfile-extension' '通常は展開を省く拡張子でも jsp-file で明示したページは測定する' '完全測定' (Get-Unit $r.Data 'estNew' '/print.pdf').state
$uses = @((Get-Lane $r.Data 'estNew').units | Where-Object { $_.key -like '/use-*.jsp' -and $_.state -eq '完全測定' })
Add-Case 'C-mapped-tagdir' '同じ tagdir のタグを繰り返し使うページを並列に推定できる' 4 $uses.Count
$z = Wait-Audit $measured
Add-Case 'C-mapped-zip' '製品 ZIP でも jsp-file の JSPF と JAR 内の追加拡張子を測定する' '完全測定/完全測定' "$((Get-Unit $z.Data 'new' '/entry.jspf').state)/$((Get-Unit $z.Data 'new' '/lib/jar.mapped').state)"
$reasons = @(foreach ($x in @($z.Data, 'new'), @($r.Data, 'estNew')) {
    @(foreach ($k in '/limit/table.jsp', '/limit/tags.jsp', '/error/no-type.jsp') { $u = Get-Unit $x[0] $x[1] $k; "$($u.diagnostics[0].category)・$($u.diagnostics[0].method)・$($u.area)" }) -join ' / '
})
Add-Case 'C-over-place' '上限を超えたメソッドの名前と場所、クラス不足の分類を示す' 'メソッド長超過・table_jsp()・初期化（<init> / <clinit>） / メソッド長超過・_jspService(HttpServletRequest, HttpServletResponse)・_jspService / 依存不足・型の解決失敗・・' $reasons[0]
Add-Case 'C-over-place-est' '憶測モードでも、PC の表示言語にかかわらず zip モードと同じ内容になる' $reasons[0] $reasons[1]
$p = Wait-Audit $passive
foreach ($result in $r, $p) {
    $item = @($result.Data.war.items | Where-Object { $_.webPath -eq '/lib/jar.mapped' })[0]
    $refs = @($result.Data.war.passiveIncludes | Where-Object { $_.parent -eq '/lib/jar.mapped' -or $_.child -eq '/hidden.jspf' })
    Add-Case "C-mapped-jar-$($result.Data.compile)" 'JAR 内の追加拡張子を正しい格納元で走査し、隠れた断片の参照は拾わない' 'WEB-INF/lib/pages.jar/UTF-8/1//part.jspf' "$($item.container)/$($item.declaredEncoding)/$($refs.Count)/$($refs[0].child)"
}
$r = Wait-Audit $hostile
$d = $r.Data
$p = @{}; foreach ($x in $d.problems) { if ($x.unit) { $p[$x.unit] = $x.message } }
Add-Case 'F-hostile-paths' '危険なパス 4 種を拒否し、理由を残す' 'True/True/True/True' "$($p['../outside.jsp'] -like '*..*')/$($p['/absolute.jsp'] -like '*絶対パス*')/$($p['C:/drive.jsp'] -like '*ドライブ*')/$($p['back\slash.jsp'] -like '*逆斜線*')"
$outside = @(Get-ChildItem -LiteralPath (Split-Path -Parent $r.Info.work) -Filter 'outside.jsp' -Recurse -ErrorAction SilentlyContinue).Count
Add-Case 'F-hostile-escape' '展開先の外へ何も書き出さない' 0 $outside
Add-Case 'F-hostile-dup' '同じパスの重複は先のものを採用し、記録する' '完全測定/True' "$((Get-Unit $d 'estNew' '/dup.jsp').state)/$(($d.problems | ForEach-Object { $_.message }) -like '*重複している*' -as [bool])"
foreach ($k in '/con.jsp', '/dir/Case.jsp', '/dir/case.jsp', '/tail./x.jsp', "/long/$('d' * 120)/$('e' * 120)/page.jsp") { Add-Case "F-hostile-$($k.Substring(0, [Math]::Min(14, $k.Length)))" "Windows で扱いにくい名前でも測定できる: $($k.Substring(0, [Math]::Min(24, $k.Length)))" '完全測定' (Get-Unit $d 'estNew' $k).state }
Add-Case 'F-hostile-xxe' '外部実体の中身を取り込まない' $false ((Get-ChildItem -LiteralPath $r.Info.work -Recurse -Filter 'xxe_jspx.java' | ForEach-Object { [IO.File]::ReadAllText($_.FullName) }) -join '' -like '*fonts*')
Add-Case 'F-hostile-jar' '壊れた JAR を記録し、処理は続ける' $true ([bool](@($d.problems | Where-Object { $_.unit -eq '/WEB-INF/lib/broken.jar' }).Count))
Remove-Item -LiteralPath ('\\?\' + $r.Info.work) -Recurse -Force -ErrorAction SilentlyContinue

}
if ($Part -eq 'Output') {
# --- 出力先・指定の誤り・再実行 ---
$file = Join-Path $WorkRoot 'not-a-folder.txt'; [IO.File]::WriteAllText($file, 'x')
$outdir = Begin @{ War = (Join-Path $wars 'empty.war'); OutDir = (Join-Path $file 'out') }
$nowar = Begin @{ War = (Join-Path $wars 'no.war') }
$order = Begin @{ War = (Join-Path $wars 'empty.war'); Notice = 95; Warning = 90; Danger = 80 }
$first = Begin @{ War = (Join-Path $wars 'empty.war') }; $second = Begin @{ War = (Join-Path $wars 'empty.war') }
$custom = Begin @{ War = (Join-Path $wars 'main.war'); Java = $JdkHome; TrustWar = $true; Notice = 30; Warning = 60; Danger = 99.9; SkipSettingComparison = $true }
$r = Wait-Audit $outdir
Add-Case 'F-outdir' '書き込めない出力先: 理由と対処を示して終了コード 4' '4/True' "$($r.Exit)/$($r.Text -like '*書き込めない*書き込める場所を指定する*')"
$r = Wait-Audit $nowar
Add-Case 'F-nowar' 'WAR が見つからない: 終了コード 4' '4/True' "$($r.Exit)/$($r.Text -like '*見つからない*')"
$r = Wait-Audit $order
Add-Case 'F-threshold' 'しきい値の順序が不正: 終了コード 4' '4/True' "$($r.Exit)/$($r.Text -like '*注意 < 警告 < 危険*')"
$a = Wait-Audit $first; $b = Wait-Audit $second
Add-Case 'F-rerun' '同じ WAR を同時に 2 回実行しても、互いの結果を上書きしない' 'True/True' "$($a.Info.output -ne $b.Info.output)/$(Test-Path -LiteralPath $a.Info.excel)"
Add-Case 'F-work-clean' '作業データは終了時に消える' $false (Test-Path -LiteralPath $b.Info.work)

# --- しきい値の変更 ---
$r = Wait-Audit $custom
Add-Case 'F-threshold-custom' '変更したしきい値で判定する' '注意/警告' "$((Get-Unit $r.Data 'estNew' '/size/big-class.jsp').level)/$((Get-Unit $r.Data 'estNew' '/limit/near-95.jsp').level)" $r.Info.json
}
Complete-TestGroup
