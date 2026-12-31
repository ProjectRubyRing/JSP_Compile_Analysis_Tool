# 既存生成物の取込試験: 出所の確認、対応付け、欠けや破損、ログ、WAR 内の事前コンパイル済み class。
param([string]$ResultDir, [string]$ToolRoot, [Parameter(Mandatory = $true)][string]$JdkHome, [Parameter(Mandatory = $true)][string]$WorkRoot,
    [ValidateSet('Provenance', 'Damaged', 'Mapping')][string]$Part = 'Provenance')
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
if (-not $ResultDir) { $ResultDir = Join-Path $PSScriptRoot 'results' }
if (-not $ToolRoot) { $ToolRoot = Split-Path -Parent $PSScriptRoot }
Import-Module (Join-Path $ToolRoot 'modules\JspAudit.Core.psm1') -Force -DisableNameChecking
Import-Module (Join-Path $PSScriptRoot 'lib\TestLib.psm1') -Force -DisableNameChecking
Import-JspAuditCore
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
Start-TestGroup "Existing-$Part" $ResultDir
$wars = Join-Path $WorkRoot 'wars-existing'
[void](& (Join-Path $PSScriptRoot 'New-TestWar.ps1') -OutDir $wars -Name main)
$war = Join-Path $wars 'main.war'
$sha = (Get-FileHash -LiteralPath $war).Hash.ToLowerInvariant()
$zips = Get-FixtureZips
$base = @{ War = $war; OutDir = (Join-Path $WorkRoot 'out-existing'); WorkDir = (Join-Path $WorkRoot 'work-existing') }
function Begin([hashtable]$More) { $a = $base.Clone(); if ($More['TrustWar']) { $a += $zips }; foreach ($k in $More.Keys) { $a[$k] = $More[$k] }; Start-Audit $a $ToolRoot }
function Copy-Classes([string]$From, [string]$To) {
    if (Test-Path -LiteralPath $To) { Remove-Item -LiteralPath $To -Recurse -Force }
    foreach ($f in Get-ChildItem -LiteralPath $From -Recurse -File -Filter *.class) {
        $rel = ($f.FullName.Substring($From.Length + 1) -replace '^r\d+\\b\d+\\', '')
        $t = Join-Path $To $rel; [void][IO.Directory]::CreateDirectory((Split-Path -Parent $t))
        if (-not (Test-Path -LiteralPath $t)) { Copy-Item -LiteralPath $f.FullName -Destination $t }
    }
}
function Set-Provenance([string]$Dir, [string]$Sha, [string]$Version, [string]$Generation, [string]$File = 'provenance.txt') { [IO.File]::WriteAllText((Join-Path $Dir $File), "# 出所`r`nwar.sha256=$Sha`r`nproduct.version=$Version`r`ngeneration=$Generation`r`n") }

function New-Precompiled {
    $pre = Join-Path $wars 'precompiled.war'; Copy-Item -LiteralPath $war -Destination $pre -Force
    $z = [IO.Compression.ZipFile]::Open($pre, 'Update')
    foreach ($n in 'limit/jump_jsp.class', 'index_jsp.class') { [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($z, (Join-Path $old ('org\apache\jsp\' + $n.Replace('/', '\'))), "WEB-INF/classes/org/apache/jsp/$n") }
    $z.Dispose()
    return $pre
}

# 回収を模すのは基準の class だけ。KeepWork で追加 7 条件の作業領域を保持する必要はない。
$smapOff = Join-Path $WorkRoot 'smap-off.xml'
[IO.File]::WriteAllText($smapOff, '<subsystem xmlns="urn:jboss:domain:undertow:14.0" default-servlet-container="default"><servlet-container name="default"><jsp-config smap="false"/></servlet-container></subsystem>')
if ($Part -eq 'Mapping') { $noSmap = Begin @{ Java = $JdkHome; TrustWar = $true; KeepWork = $true; SkipSettingComparison = $true; NewConfig = $smapOff; OldConfig = $smapOff } }
$make = Wait-Audit (Begin @{ Java = $JdkHome; TrustWar = $true; KeepWork = $true; SkipSettingComparison = $true })
$old = Join-Path $WorkRoot 'classes-810'; $new = Join-Path $WorkRoot 'classes-819'
Copy-Classes (Join-Path $make.Info.work 'lane_old\scratch') $old
Copy-Classes (Join-Path $make.Info.work 'lane_new\scratch') $new
Remove-Item -LiteralPath $make.Info.work -Recurse -Force
Set-Provenance $old $sha '8.1.0' '2026-12-01 10:00 デプロイ後に回収'
Set-Provenance $new $sha '8.1 Update 9.0' '2026-12-20 10:00 更新後に回収'
$log = Join-Path $WorkRoot 'server-819.log'
[IO.File]::WriteAllText($log, @"
2026-12-20 09:58:01,000 INFO  [org.jboss.as] (Controller Boot Thread) WFLYSRV0049: JBoss EAP 8.1 Update 9.0 (WildFly Core 27.1.20.Final-redhat-00001) starting
2026-12-20 10:00:02,345 ERROR org.apache.jasper.JasperException: JBWEB004062: Unable to compile class for JSP:
JBWEB004060: An error occurred at line: 2 in the jsp file: /WEB-INF/inc/part.jspf
Syntax error in a fragment without a request URI

2026-12-20 10:01:02,345 ERROR [io.undertow.request] (default task-1) UT005023: Exception handling request to /app/limit/new-over.jsp: org.apache.jasper.JasperException: JBWEB004062: Unable to compile class for JSP: 

JBWEB004060: An error occurred at line: 999999999999 in the jsp file: /error/syntax.jsp
Syntax error in an older log entry

JBWEB004061: An error occurred at line: 73 in the generated java file
The code of method _jspService(HttpServletRequest, HttpServletResponse) is exceeding the 65535 bytes limit

Stacktrace:
	at io.undertow.jsp@2.2.9.SP1-redhat-00001//org.apache.jasper.compiler.DefaultErrorHandler.javacError(DefaultErrorHandler.java:95)
2026-12-20 10:01:05,000 ERROR [io.undertow.request] (default task-2) UT005023: Exception handling request to /app/error/syntax.jsp: org.apache.jasper.JasperException: JBWEB004062: Unable to compile class for JSP: 

JBWEB004060: An error occurred at line: 3 in the jsp file: /error/syntax.jsp
Syntax error on token ";", delete this token
3: <% int y = ; %>

Stacktrace:
	at io.undertow.jsp@2.2.9.SP1-redhat-00001//org.apache.jasper.compiler.DefaultErrorHandler.javacError(DefaultErrorHandler.java:95)
"@, (New-Object Text.UTF8Encoding($false)))

if ($Part -eq 'Provenance') {
# --- 出所を確認できた生成物どうしの比較（EAP も JDK も使わない） ---
Set-Provenance $WorkRoot ('0' * 64) '8.1.9' '2026-12-20' 'other-war.txt'
Set-Provenance $WorkRoot $sha '8.1.0' '2026-12-20' 'other-version.txt'
$repeated = Join-Path $WorkRoot 'repeated.log'; $text = [IO.File]::ReadAllText($log)
[IO.File]::WriteAllText($repeated, $text + $text.Replace('2026-12-20 10:', '2026-12-20 11:') + $text.Replace('2026-12-20 10:', '2026-12-20 12:'), (New-Object Text.UTF8Encoding($false)))
$bareNew = Join-Path $WorkRoot 'classes-noprov'; Copy-Item -LiteralPath $new -Destination $bareNew -Recurse -Force; Remove-Item -LiteralPath (Join-Path $bareNew 'provenance.txt')
$otherWar = Begin @{ NewClasses = $new; NewProvenance = (Join-Path $WorkRoot 'other-war.txt') }
$otherVersion = Begin @{ NewClasses = $new; NewProvenance = (Join-Path $WorkRoot 'other-version.txt') }
$noProv = Begin @{ NewClasses = $bareNew }
$many = Begin @{ NewClasses = $new; NewLog = $repeated }
$r = Wait-Audit (Begin @{ OldClasses = $old; NewClasses = $new; NewLog = $log })
$d = $r.Data
Add-Case 'X-verified' 'EAP も JDK もなしで、出所を確認できた生成物を該当版として使う' 'old/new' "$((Get-Lane $d 'existOld').side)/$((Get-Lane $d 'existNew').side)" $r.Info.json
$c = @($d.comparisons | Where-Object { $_.key -eq '/limit/jump.jsp' })[0]
Add-Case 'X-diff' '既存生成物どうしで差分を計算し、方式を明示' '比較できます（既存生成物を含む）/22032/3' "$($c.note)/$($c.diffMax)/$($c.priority)" $c.reason
$c = @($d.comparisons | Where-Object { $_.key -eq '/limit/new-over.jsp' })[0]
Add-Case 'X-log' '取り込んだログのメソッド長超過を、旧成功→新超過として最優先にする' '1/上限超過・コンパイル失敗/True' "$($c.priority)/$((Get-Unit $d 'existNew' '/limit/new-over.jsp').state)/$($null -eq (Get-Unit $d 'existNew' '/limit/new-over.jsp').max)" (Get-Unit $d 'existNew' '/limit/new-over.jsp').diagnostics[0].lineBasis
$issues = (Get-Unit $d 'existNew' '/error/syntax.jsp').diagnostics
Add-Case 'X-log-fragment' '要求 URI がない断片の診断は記録し、単独ページの失敗件数には加えない' '1/0' "$(@($d.problems | Where-Object { $_.message -like 'Syntax error in a fragment*' }).Count)/$(@((Get-Lane $d 'existNew').units | Where-Object { $_.key -eq '/WEB-INF/inc/part.jspf' }).Count)"
Add-Case 'X-log-number' '範囲外の行番号は使わず、診断と後続の正しい行番号を残す' '2/True/True/3' "$($issues.Count)/$($null -eq $issues[0].jspLine)/$($issues[0].lineBasis -like '*範囲外*')/$($issues[1].jspLine)"
Add-Case 'X-log-syntax' 'ログの構文エラーはメソッド長超過に混ぜない' '構文エラー' $(if ((Get-Unit $d 'existNew' '/error/syntax.jsp').diagnostics[1].message -like 'Syntax error*') { '構文エラー' } else { '?' })
$issues = @((Get-Unit (Wait-Audit $many).Data 'existNew' '/error/syntax.jsp').diagnostics)
Add-Case 'X-log-repeat' 'ログに繰り返し出た同じエラーは 1 件にまとめ、回数と時刻を添える' '2/True' "$($issues.Count)/$($issues[1].message -like '*同じエラーがログに 3 回。最初は 2026-12-20 10:01:05、最後は 2026-12-20 12:01:05*')" $issues[1].message
$b = (Get-Unit $d 'existNew' '/include/small-parent.jsp')
Add-Case 'X-map-smap' 'SMAP の JSP パスとクラス名規則で対応付け、取込元も分かる' 'SMAP の JSP パスとクラス命名規則の両方に一致/True' "$($b.classes[0].basis)/$(@($b.includes | Where-Object { $_.child -eq '/WEB-INF/inc/big.jspf' }).Count -eq 1)"
Add-Case 'X-map-tag' 'タグファイルの class も対応付ける' '完全測定' (Get-Unit $d 'existNew' '/WEB-INF/tags/wide.tag').state
Add-Case 'X-map-lost' 'SMAP で ? に化けた日本語のパスでも、class 名と文字数で対応付け、報告には元の名前を出す' '完全測定//日本語/一覧 表示.jsp' "$((Get-Unit $d 'existNew' '/日本語/一覧 表示.jsp').state)/$(@((Get-Unit $d 'existNew' '/日本語/一覧 表示.jsp').contributions | Where-Object { $_.file -like '*一覧*' })[0].file)"
$t = Get-Unit $d 'existNew' 'WEB-INF/lib/test-tags.jar!/META-INF/tags/panel.tag'
Add-Case 'X-map-jartag' 'JAR の中のタグファイルの class も対応付ける。自分自身を取込先に数えない' '完全測定/0' "$($t.state)/$(@($t.includes).Count)" $t.classes[0].basis
Add-Case 'X-map-all' '回収した JSP の class は、すべて WAR の JSP・タグに対応付く' 0 (@((Get-Lane $d 'existNew').units | Where-Object { $_.key -like '（対応不明）*' }).Count)
Add-Case 'X-missing' '生成物がない JSP は未測定（理由付き）' '未測定/True' "$((Get-Unit $d 'existOld' '/error/syntax.jsp').state)/$((Get-Unit $d 'existOld' '/error/syntax.jsp').detail -like '*対応すると確認できた class がありません*')"

# --- 出所の不一致 ---
$r = Wait-Audit $otherWar
Add-Case 'X-other-war' '別の WAR から作られた生成物は、製品版の集計に入れない' '由来不明/True/0' "$(if ((Get-Lane $r.Data 'existNew').title -like '*由来不明*') { '由来不明' })/$(((Get-Lane $r.Data 'existNew').warnings -join ' ') -like '*別の WAR*')/$(@($r.Data.comparisons | Where-Object { $_.priority -ge 1 }).Count)" ((Get-Lane $r.Data 'existNew').warnings -join ' / ')
$r = Wait-Audit $otherVersion
Add-Case 'X-version' '版が欄と違う生成物は、由来不明として扱う' $true (((Get-Lane $r.Data 'existNew').warnings -join ' ') -like '*製品の版が指定欄と違います*')
$r = Wait-Audit $noProv
Add-Case 'X-noprov' '出所ファイルがなければ単体で計測する' '/True' "$((Get-Lane $r.Data 'existNew').side)/$((Get-Unit $r.Data 'existNew' '/limit/near-95.jsp').max -gt 60000)"

}
if ($Part -eq 'Damaged') {
Remove-Item -LiteralPath (Join-Path $new 'provenance.txt')
# --- 欠け・破損・重複 ---
$dmg = Join-Path $WorkRoot 'classes-damaged'; Copy-Item -LiteralPath $new -Destination $dmg -Recurse -Force
$h = @(Get-ChildItem -LiteralPath $dmg -Recurse -Filter 'fragment_jsp$*.class')[0]; $keepMax = 0
Remove-Item -LiteralPath $h.FullName
$n = Get-ChildItem -LiteralPath $dmg -Recurse -Filter 'near_002d95_jsp.class'; $bytes = [IO.File]::ReadAllBytes($n.FullName); [IO.File]::WriteAllBytes($n.FullName, [byte[]]$bytes[0..([int]($bytes.Length / 2))])
[void][IO.Directory]::CreateDirectory((Join-Path $dmg 'copy2\org\apache\jsp')); Copy-Item -LiteralPath (Join-Path $dmg 'org\apache\jsp\index_jsp.class') -Destination (Join-Path $dmg 'copy2\org\apache\jsp')
$bigCopy = Get-ChildItem -LiteralPath $dmg -Recurse -Filter 'wide_tag.class' | Select-Object -First 1
$damaged = Begin @{ AnyClasses = $dmg }
$pre = New-Precompiled
$precompiled = Begin @{ War = $pre; Java = $JdkHome; TrustWar = $true }
$r = Wait-Audit $damaged
$d = $r.Data
$u = Get-Unit $d 'existAny' '/inner/fragment.jsp'
Add-Case 'F-partial' '内部クラスが欠けていれば部分測定とし、完全測定の通常判定を与えない' '部分測定/判定不可/True' "$($u.state)/$($u.level)/$($u.detail -like '*の .class がありません*')" $u.detail
$u = @((Get-Lane $d 'existAny').units | Where-Object { $_.key -like '*near_002d95_jsp*' })[0]
Add-Case 'F-corrupt' '壊れた class は解析失敗として残し、値を出さない' '未測定/解析失敗/True' "$($u.state)/$($u.classes[0].parseState)/$($null -eq $u.max)" $u.classes[0].parseError
Add-Case 'F-duplicate' '同じ名前の class が 2 か所にあれば二重に数えず、その旨を記録' $true ([bool](@($d.problems | Where-Object { $_.message -like '*同じ名前の class が 2 か所にあります（内容は同じです）*' }).Count))

}
if ($Part -eq 'Mapping') {
# --- SMAP のない生成物 ---
$r0 = Wait-Audit $noSmap
$bare = Join-Path $WorkRoot 'classes-nosmap'; Copy-Classes (Join-Path $r0.Info.work 'lane_new\scratch') $bare
Remove-Item -LiteralPath $r0.Info.work -Recurse -Force
$with = Get-Unit $make.Data 'new' '/limit/near-95.jsp'; $without = Get-Unit $r0.Data 'new' '/limit/near-95.jsp'
Add-Case 'X-smap-stage' 'SMAP の有無は class 全体のサイズだけに影響し、差は SMAP 属性分。code_length は同じ' 'True/True/ECJ が出力したままの .class（SMAP なし）' "$($with.max -eq $without.max)/$($with.mainBytes - $without.mainBytes -ge $with.classes[0].smapBytes)/$((Get-Lane $r0.Data 'new').stage)" "差 $($with.mainBytes - $without.mainBytes) bytes、SMAP 属性 $($with.classes[0].smapBytes) bytes"
$csv = Join-Path $WorkRoot 'map.csv'; [IO.File]::WriteAllText($csv, "class,jsp`r`norg.apache.jsp.limit.near_002d95_jsp,/limit/near-95.jsp`r`norg.apache.jsp.tag.meta.urn_003ajspaudit_003atest.panel_tag,WEB-INF/lib/test-tags.jar!/META-INF/tags/panel.tag`r`n")
$mapped = Begin @{ AnyClasses = $bare; AnyClassMap = $csv }
$r = Wait-Audit (Begin @{ AnyClasses = $bare })
$u = @((Get-Lane $r.Data 'existAny').units | Where-Object { $_.class -eq 'org.apache.jsp.limit.near_002d95_jsp' })[0]
Add-Case 'X-unknown' 'クラス名の規則だけでは対応を断定せず、候補と理由を記録' 'True/True' "$($u.key -like '（対応不明）*')/$($u.detail -like '*候補: /limit/near-95.jsp*クラス名の付け方だけ*')" $u.detail
$r = Wait-Audit $mapped
Add-Case 'X-csv' '対応表 CSV を指定すれば対応が確定する' '完全測定/対応表/完全測定' "$((Get-Unit $r.Data 'existAny' '/limit/near-95.jsp').state)/$((Get-Unit $r.Data 'existAny' '/limit/near-95.jsp').classes[0].basis)/$((Get-Unit $r.Data 'existAny' 'WEB-INF/lib/test-tags.jar!/META-INF/tags/panel.tag').state)"

}
if ($Part -eq 'Damaged') {
# --- WAR 内の事前コンパイル済み class と再コンパイルの差 ---
$r = Wait-Audit $precompiled
$u = Get-Unit $r.Data 'existWar' '/limit/jump.jsp'
$t4 = Get-Table (Read-Xlsx $r.Info.excel)['04_JSP一覧'] 3
$row = @($t4 | Where-Object { $_['ファイルのパス（大文字・小文字は WAR のとおり）'] -eq '/limit/jump.jsp' -and $_['測定方式'] -eq '製品 8.1.9（zip）' })[0]
Add-Case 'X-precompiled' 'WAR 内の事前コンパイル済み class を別枠で測り、再コンパイルとの差を示す' "完全測定/41419/$((Get-Unit $r.Data 'new' '/limit/jump.jsp').max - 41419)" "$($u.state)/$($u.max)/$($row['既存 class との差'])" $r.Info.excel
}
Complete-TestGroup
