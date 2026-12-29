# 単体試験: class 読取りの境界、しきい値、比較、診断分類、版の解釈、帳票の文字列処理、同梱 JAR の復元。JDK も EAP も使わない。
param([string]$ResultDir = (Join-Path $PSScriptRoot 'results'), [string]$ToolRoot = (Split-Path -Parent $PSScriptRoot))
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $ToolRoot 'modules\JspAudit.Core.psm1') -Force -DisableNameChecking
Import-Module (Join-Path $PSScriptRoot 'lib\TestLib.psm1') -Force -DisableNameChecking
Import-JspAuditCore
Start-TestGroup 'Unit' $ResultDir

# --- 境界試験用の class を 1 バイトずつ組み立てる（ツールの読取り器とは独立） ---
Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.IO; using System.Text;
public static class ClassBuilder {
  static void U2(Stream s, int v) { s.WriteByte((byte)(v >> 8)); s.WriteByte((byte)v); }
  static void U4(Stream s, long v) { U2(s, (int)(v >> 16) & 0xFFFF); U2(s, (int)v & 0xFFFF); }
  static void Utf(Stream s, byte[] b) { s.WriteByte(1); U2(s, b.Length); s.Write(b, 0, b.Length); }
  static void Utf(Stream s, string t) { Utf(s, Encoding.UTF8.GetBytes(t)); }
  // declared: 書き込む code_length、actual: 実際に置く命令 bytes（どちらも long で受け、不正値も作れるようにする）
  public static byte[] Make(long declared, int actual, bool allTags, bool noCode, byte[] methodName) {
    MemoryStream s = new MemoryStream();
    U4(s, 0xCAFEBABE); U2(s, 0); U2(s, 65);
    MemoryStream cp = new MemoryStream(); int n = 1;
    Utf(cp, "T"); n++;                             // 1
    cp.WriteByte(7); U2(cp, 1); n++;               // 2 Class T
    Utf(cp, "java/lang/Object"); n++;              // 3
    cp.WriteByte(7); U2(cp, 3); n++;               // 4 Class Object
    Utf(cp, methodName ?? Encoding.UTF8.GetBytes("run")); n++; // 5
    Utf(cp, "()V"); n++;                           // 6
    Utf(cp, "Code"); n++;                          // 7
    if (allTags) {
      cp.WriteByte(3); U4(cp, 1); n++;             // 8 Integer
      cp.WriteByte(4); U4(cp, 1); n++;             // 9 Float
      cp.WriteByte(5); U4(cp, 0); U4(cp, 1); n += 2;  // 10 Long（索引を 2 個使う）
      cp.WriteByte(6); U4(cp, 0); U4(cp, 1); n += 2;  // 12 Double（索引を 2 個使う）
      cp.WriteByte(8); U2(cp, 1); n++;             // 14 String
      cp.WriteByte(12); U2(cp, 5); U2(cp, 6); n++; // 15 NameAndType
      cp.WriteByte(9); U2(cp, 2); U2(cp, 15); n++; // 16 Fieldref
      cp.WriteByte(10); U2(cp, 2); U2(cp, 15); n++;// 17 Methodref
      cp.WriteByte(11); U2(cp, 2); U2(cp, 15); n++;// 18 InterfaceMethodref
      cp.WriteByte(15); cp.WriteByte(6); U2(cp, 17); n++; // 19 MethodHandle
      cp.WriteByte(16); U2(cp, 6); n++;            // 20 MethodType
      cp.WriteByte(17); U2(cp, 0); U2(cp, 15); n++;// 21 Dynamic
      cp.WriteByte(18); U2(cp, 0); U2(cp, 15); n++;// 22 InvokeDynamic
      cp.WriteByte(19); U2(cp, 1); n++;            // 23 Module
      cp.WriteByte(20); U2(cp, 1); n++;            // 24 Package
    }
    U2(s, n); cp.WriteTo(s);
    U2(s, noCode ? 0x0421 : 0x21); U2(s, 2); U2(s, 4); U2(s, 0); U2(s, 0);
    U2(s, 1);
    U2(s, noCode ? 0x0401 : 0x0009); U2(s, 5); U2(s, 6);
    if (noCode) { U2(s, 0); }
    else {
      U2(s, 1); U2(s, 7); U4(s, 12L + actual); U2(s, 0); U2(s, 0); U4(s, declared);
      byte[] code = new byte[actual]; if (actual > 0) { code[actual - 1] = 0xB1; } s.Write(code, 0, actual);
      U2(s, 0); U2(s, 0);
    }
    U2(s, 0);
    return s.ToArray();
  }
}
'@
$parse = { param([byte[]]$b) [JspAudit.ClassFile]::Parse($b) }

$t = New-Object JspAudit.Thresholds
foreach ($c in @(@(1, '通常'), @(52427, '通常'), @(52428, '注意'), @(58981, '注意'), @(58982, '警告'), @(62258, '警告'), @(62259, '危険'), @(65534, '危険'), @(65535, '危険'))) {
    $f = & $parse ([ClassBuilder]::Make($c[0], $c[0], $false, $false, $null))
    $n = $f.Methods[0].CodeLength
    Add-Case "D-$($c[0])" "code_length $($c[0]) の読取りと判定" "$($c[0])/$($c[1])" "$n/$($t.Judge($n))" 'ClassBuilder が生成した class'
}
Add-Case 'D-remaining' 'M=65,535 は有効で残り 0' '0' ([JspAudit.Thresholds]::Limit - 65535)
Add-Case 'D-invalid-0' 'code_length 0 は解析失敗' $true ((Test-Throws { & $parse ([ClassBuilder]::Make(0, 0, $false, $false, $null)) }) -like '*範囲外*')
Add-Case 'D-invalid-65536' 'code_length 65,536 は解析失敗' $true ((Test-Throws { & $parse ([ClassBuilder]::Make(65536, 65536, $false, $false, $null)) }) -like '*範囲外*')
Add-Case 'D-invalid-huge' '符号付きなら負になる長さ（0x80000001）を負と誤らず拒否' $true ((Test-Throws { & $parse ([ClassBuilder]::Make(2147483649, 10, $false, $false, $null)) }) -like '*2147483649*')
Add-Case 'D-judge-65536' '判定関数も 65,536 を受け付けない' $true ((Test-Throws { $t.Judge(65536) }) -like '*1～65535*')
$f = & $parse ([ClassBuilder]::Make(100, 100, $true, $false, $null))
Add-Case 'D-cp-tags' 'Java 21 までの全定数プールタグ（Long/Double の 2 スロットを含む）' 'T/100/25' "$($f.ThisClass)/$($f.Methods[0].CodeLength)/$($f.ConstantPoolCount)"
$f = & $parse ([ClassBuilder]::Make(5, 5, $false, $false, [byte[]](0x61, 0xC0, 0x80, 0xED, 0xA0, 0xBD, 0xED, 0xB8, 0x80, 0xE3, 0x81, 0x82)))
Add-Case 'D-mutf8' 'Modified UTF-8（C0 80 の NUL、サロゲート 3 bytes×2、かな）' ("a" + [char]0 + [char]0xD83D + [char]0xDE00 + 'あ') $f.Methods[0].Name
$f = & $parse ([ClassBuilder]::Make(0, 0, $false, $true, $null))
Add-Case 'D-abstract' 'abstract は Code なしで正当（長さは空）' 'True' ($null -eq $f.Methods[0].CodeLength)
$good = [ClassBuilder]::Make(1000, 1000, $false, $false, $null)
$cut = 0
foreach ($n in 0, 3, 9, 20, 60, 100, 500, ($good.Length - 1)) { if ((Test-Throws { & $parse ([byte[]]$good[0..([Math]::Max(0, $n - 1))]) }) -ne '例外なし') { $cut++ } }
Add-Case 'D-truncated' '途中で切れた class（8 箇所）はすべて解析失敗' 8 $cut
Add-Case 'D-trailing' '末尾に余分なデータがある class は解析失敗' $true ((Test-Throws { & $parse ([byte[]]($good + [byte[]](0, 0))) }) -like '*余分*')
$bad = [byte[]]$good.Clone(); $bad[10] = 99
Add-Case 'D-unknown-tag' '未知の定数プールタグは解析失敗' $true ((Test-Throws { & $parse $bad }) -like '*未知の定数プールタグ 99*')

# --- しきい値 ---
Add-Case 'U-threshold-bytes' '既定しきい値の下限 bytes' '52428,58982,62259' (([JspAudit.Thresholds]::MinBytes(80), [JspAudit.Thresholds]::MinBytes(90), [JspAudit.Thresholds]::MinBytes(95)) -join ',')
foreach ($x in @(@(0, 90, 95), @(80, 80, 95), @(95, 90, 80), @(80, 90, 101))) { Add-Case "U-threshold-$($x -join '-')" "しきい値 $($x -join ' / ') は拒否" $true ($null -ne [JspAudit.Thresholds]::Validate($x[0], $x[1], $x[2])) }
Add-Case 'U-threshold-100' '危険 100 % は許可' $true ($null -eq [JspAudit.Thresholds]::Validate(80, 90, 100))
Add-Case 'U-64000' 'M=64,000 → 残り 1,535、使用率 97.66 %、危険' '1535/97.66/危険' ('{0}/{1:0.00}/{2}' -f (65535 - 64000), (64000 / 65535 * 100), $t.Judge(64000))

# --- 比較と優先順位（依頼書の説明例） ---
function New-Unit([string]$Lane, [string]$State, $Max, [long]$Class = 1000) {
    $u = New-Object JspAudit.UnitResult
    $u.LaneId = $Lane; $u.State = $State
    if ($null -ne $Max) { $u.Max = [long]$Max; $u.Level = $t.Judge($Max); $u.MainBytes = $Class }
    if ($State -eq [JspAudit.State]::TooLong) { $u.Level = [JspAudit.Level]::Over }
    $u
}
$P = [JspAudit.Comparer]
$ok = [JspAudit.State]::Measured; $over = [JspAudit.State]::TooLong; $ng = [JspAudit.State]::Failed; $part = [JspAudit.State]::Partial
Add-Case 'U-example-a' 'a.jsp: 旧 64,000 成功・新 超過 → 最優先' '旧成功→新メソッド長超過' ($P::Label($P::Priority((New-Unit old $ok 64000), (New-Unit new $over $null))))
Add-Case 'U-example-b' 'b.jsp: 旧 61,500 → 新 63,000 は危険域へ移行' '新版で危険域に移行/警告/危険' ("{0}/{1}/{2}" -f $P::Label($P::Priority((New-Unit old $ok 61500), (New-Unit new $ok 63000))), $t.Judge(61500), $t.Judge(63000))
Add-Case 'U-example-c' 'c.jsp: 片側だけでも危険なら順位を付ける' '危険・警告・注意' ($P::Label($P::Priority($null, (New-Unit new $ok 63000))))
Add-Case 'U-example-d' 'd.jsp: class 全体 110,000 でも M=24,000 なら通常' '通常/その他' ("{0}/{1}" -f $t.Judge(24000), $P::Label($P::Priority((New-Unit old $ok 24000 110000), (New-Unit new $ok 24000 110000))))
Add-Case 'U-priority-old-only' '旧だけ超過（新は未測定）' 'その他のメソッド長超過' ($P::Label($P::Priority((New-Unit old $over $null), $null)))
Add-Case 'U-priority-fixed' '旧は超過、新は成功（危険ではない）なら超過扱いにしない' 'その他' ($P::Label($P::Priority((New-Unit old $over $null), (New-Unit new $ok 30000))))
Add-Case 'U-priority-failed' '新版がその他の失敗なら要確認へ' '要確認' ($P::Label($P::Priority((New-Unit old $ok 63000), (New-Unit new $ng $null))))
Add-Case 'U-priority-partial' '部分測定でも観測した危険値は見落とさない' '危険・警告・注意' ($P::Label($P::Priority($null, (New-Unit new $part 63000))))
$o = @(@(4, 63000, '/b'), @(1, $null, '/z'), @(4, 65000, '/a'), @(0, $null, '/q'), @(3, 62500, '/c'), @(5, 100, '/n'), @(2, $null, '/y'))
$list = New-Object 'System.Collections.Generic.List[object]'; foreach ($x in $o) { $list.Add($x) }
$sorted = $list.ToArray(); [Array]::Sort($sorted, [Comparison[object]] { param($a, $b) $P::Order($a[0], (New-Unit x $ok $(if ($a[1]) { $a[1] } else { 1 })), $a[2], $b[0], (New-Unit x $ok $(if ($b[1]) { $b[1] } else { 1 })), $b[2]) })
Add-Case 'U-order' '優先順 → 残りの少ない順 → 要確認は最後' '/z,/y,/c,/a,/b,/n,/q' (($sorted | ForEach-Object { $_[2] }) -join ',')

# --- 診断の分類 ---
function Get-Category([string]$Text, [string]$Source = 'log') {
    $d = New-Object JspAudit.Diagnostic; $d.Message = $Text; $m = $null
    $d.Id = [JspAudit.Classifier]::IdFromText($Text, [ref]$m); $d.Method = $m
    [JspAudit.Classifier]::Apply($d, $(if ($d.Id) { 'ecj' } else { $Source }), $null); $d
}
foreach ($c in @(
        @('The code of method _jspService(HttpServletRequest, HttpServletResponse) is exceeding the 65535 bytes limit', 'メソッド長超過'),
        @('The code for the static initializer is exceeding the 65535 bytes limit', 'メソッド長超過'),
        @('The code of constructor a_jsp() is exceeding the 65535 bytes limit', 'メソッド長超過'),
        @('String constant is exceeding the limit of 65535 bytes of UTF8 encoding', '文字列定数の長さ制限'),
        @('The type generates a string that requires more than 65535 bytes to encode in Utf8 format in the constant pool', '文字列定数の長さ制限'),
        @('Too many constants, the constant pool for a_jsp would exceed 65536 entries', '定数プールの上限'),
        @('Too many fields for type a_jsp. Maximum is 65535', 'その他のクラス構造上限'),
        @('Too many methods for type a_jsp. Maximum is 65535', 'その他のクラス構造上限'),
        @('Port 65535 is already in use', 'その他'),
        @('JBWEB004113: The absolute uri: urn:x cannot be resolved in either web.xml or the jar files deployed with this application', 'TLD・タグ定義'),
        @('JBWEB004163: Page-encoding specified in jsp-property-group (UTF-8) is different from that specified in page directive (SHIFT_JIS)', 'エンコード'),
        @('JBWEB004036: File "/x.jspf" not found', '取込先の解決失敗'))) {
    Add-Case ('U-classify-' + $c[0].Substring(0, [Math]::Min(28, $c[0].Length))) "分類: $($c[0])" $c[1] (Get-Category $c[0]).Category
}
Add-Case 'U-classify-method' '超過したメソッド名の取出し' '_jspService(HttpServletRequest, HttpServletResponse)' (Get-Category 'The code of method _jspService(HttpServletRequest, HttpServletResponse) is exceeding the 65535 bytes limit').Method

# --- 版の解釈 ---
foreach ($c in @(@('8.1', '8.1.0'), @('8.1 Update 9.0', '8.1.9'), @('JBoss EAP 8.1 Update 9.1', '8.1.9.1'), @('EAP 8.1 GA', '8.1.0'), @('8.1.9', '8.1.9'), @('EAP 8.1 Update 0.1', '8.1.0.1'))) { Add-Case "U-version-$($c[0])" "版の解釈: $($c[0])" $c[1] ([JspAudit.EapInfo]::Normalize($c[0])) }
Add-Case 'U-version-same' '8.1.9.1 は 8.1.9 系列、8.1.90 は別' 'True/False' "$([JspAudit.EapInfo]::SameUpdate('8.1.9.1','8.1.9'))/$([JspAudit.EapInfo]::SameUpdate('8.1.90','8.1.9'))"

# --- クラス名の規則（Jastow の JspUtil と同じ） ---
foreach ($c in @(@('/view/a.jsp', 'org.apache.jsp.view.a_jsp'), @('/WEB-INF/x-y_z.jsp', 'org.apache.jsp.WEB_002dINF.x_002dy_005fz_jsp'), @('/1st/new.jsp', 'org.apache.jsp._1st.new_jsp'), @('/new/a.jsp', 'org.apache.jsp.new_.a_jsp'), @('/日本語/一覧 表示.jsp', 'org.apache.jsp.日本語.一覧_0020表示_jsp'))) { Add-Case "U-name-$($c[0])" "生成クラス名: $($c[0])" $c[1] ([JspAudit.JspNames]::ClassOf($c[0])) }

# --- SMAP ---
$cand = [string[]]@('/日本語/一覧 表示.jsp', '/日本誌/一覧 表示.jsp', '/abc/ab cd.jsp')
Add-Case 'U-smap-lost' '「?」になった日本語名を、自分の翻訳単位から元へ戻す' '/日本語/一覧 表示.jsp' ([JspAudit.Smap]::Original('/???/?? ??.jsp', [string[]]@('/日本語/一覧 表示.jsp'), $cand))
Add-Case 'U-smap-ambiguous' '候補が 2 つあるときは、勝手に決めない' $null ([JspAudit.Smap]::Original('/???/?? ??.jsp', $cand))
Add-Case 'U-smap-ascii' 'ASCII の部分が違う名前には一致しない' 'False/False/True' "$([JspAudit.Smap]::SameButLost('/???/x.jsp', '/日本語/y.jsp'))/$([JspAudit.Smap]::SameButLost('/??/x.jsp', '/日本語/x.jsp'))/$([JspAudit.Smap]::SameButLost('/?/x.jsp', "/$([char]::ConvertFromUtf32(0x20BB7))/x.jsp"))"
$sm = [JspAudit.Smap]::Parse("SMAP`na_jsp.java`nJSP`n*S JSP`n*F`n+ 0 a.jsp`nview/a.jsp`n+ 1 h.jspf`nWEB-INF/h.jspf`n*L`n1:10`n3,2:20,5`n7#1:12,3`n*E`n")
$file = $null; $line = 0
$r = foreach ($j in 10, 13, 24, 25, 29, 99) { if ($sm.Find($j, [ref]$file, [ref]$line)) { "$file`:$line" } else { 'なし' } }
Add-Case 'U-smap' 'SMAP の行対応（ファイル切替・繰返し・増分）' '/view/a.jsp:1,/WEB-INF/h.jspf:7,/view/a.jsp:3,/view/a.jsp:4,/view/a.jsp:4,なし' ($r -join ',')

# --- 受動走査 ---
$text = "<%-- <%@ include file=`"no.jspf`" %> --%>`n<%@ include file='h.jspf' %>`n<% String s = `"<%@ include file=x`"; %>`n<jsp:include page=`"/b.jsp?a=1`"/>`n<jsp:directive.include file=`"i.jspf`"/><%@ page pageEncoding=`"UTF-8`" %>"
$s = [JspAudit.JspScanner]::Scan([Text.Encoding]::UTF8.GetBytes($text), $null, $false)
Add-Case 'U-scan' '受動走査はコメントとスクリプトレットの中を拾わない' 'h.jspf@2,/b.jsp?a=1@4,i.jspf@5/UTF-8' ((($s.Items | ForEach-Object { "$($_.Value)@$($_.Line)" }) -join ',') + '/' + $s.DeclaredEncoding)

# --- 帳票の文字列 ---
Add-Case 'U-xml-escape' 'XML 禁止文字・_xHHHH_ 表記・改行の処理' '&lt;a&gt;&amp;_x0001_|_x005F_x0041_|1&#10;2|_xD800_' ([JspAudit.Workbook]::Escape("<a>&" + [char]1 + '|_x0041_|' + "1`r`n2|" + [char]0xD800) -replace "`n", '&#10;')
Add-Case 'U-letter' '列名' 'A,Z,AA,XFD' (([JspAudit.Sheet]::Letter(1), [JspAudit.Sheet]::Letter(26), [JspAudit.Sheet]::Letter(27), [JspAudit.Sheet]::Letter(16384)) -join ',')
foreach ($c in @(@('a/b.jsp', ''), @('../x.jsp', '..'), @('a/../../x', '..'), @('/abs', '絶対パス'), @('C:/x', 'ドライブ'), @('a\b', '逆斜線'))) {
    $m = [JspAudit.Archive]::CheckPath($c[0])
    Add-Case "U-path-$($c[0])" "展開パスの検査: $($c[0])" $true $(if ($c[1]) { "$m" -like "*$($c[1])*" } else { $null -eq $m })
}
$j = [JspAudit.Json]::Parse('{"a":[1,2.5,"\u3042\n",true,null],"b":{"c":-9007199254740993}}')
Add-Case 'U-json' 'JSON の読取り（整数の桁落ちなし）' "2.5/あ/-9007199254740993" "$($j.a[1])/$($j.a[2].Trim())/$($j.b.c)"

# --- JSP 設定 ---
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('jspaudit-unit-' + [guid]::NewGuid().ToString('N')); [void][IO.Directory]::CreateDirectory($tmp)
try {
    $xml = Join-Path $tmp 'standalone.xml'
    [IO.File]::WriteAllText($xml, '<server xmlns="urn:jboss:domain:20.0"><system-properties><property name="org.apache.jasper.compiler.Parser.STRICT_WHITESPACE" value="false"/><property name="db.password" value="secret"/></system-properties><profile><subsystem xmlns="urn:jboss:domain:undertow:14.0" default-servlet-container="web"><servlet-container name="default"><jsp-config mapped-file="true"/></servlet-container><servlet-container name="web"><jsp-config mapped-file="false" trim-spaces="${env.TRIM:true}" optimize-scriptlets="${jsp.opt}" keep-generated="false" smap="false"/></servlet-container></subsystem></profile></server>')
    $x = [JspAudit.JspSettings]::Load($xml, $null)
    $e = @{}; foreach ($v in $x.Effective($null, $null)) { $e[$v.Name] = $v }
    Add-Case 'U-settings-container' '既定の servlet-container の jsp-config を読む' 'web/false' "$($x.Container)/$($e['mapped-file'].Value)"
    Add-Case 'U-settings-expr-default' '既定値付きの式は、その値を仮採用して明示' 'true/未解決の式。式に書かれた既定値を仮に採用' "$($e['trim-spaces'].Value)/$($e['trim-spaces'].Note)"
    Add-Case 'U-settings-expr' '既定値のない式は製品既定を仮採用して明示' 'false/True' "$($e['optimize-scriptlets'].Value)/$($e['optimize-scriptlets'].Note -like '未解決の式*')"
    Add-Case 'U-settings-keep' 'ツールによる変更を区別' 'true/True' "$($e['keep-generated'].Value)/$($e['keep-generated'].Note -like 'ツールによる変更*')"
    Add-Case 'U-settings-secret' '秘密値を収集しない（Jasper 以外のプロパティは読まない）' 'org.apache.jasper.compiler.Parser.STRICT_WHITESPACE' (@($x.SystemProperties.Keys) -join ',')
    Add-Case 'U-settings-init' '初期化パラメーターへの変換' 'True/True' "$([JspAudit.JspSettings]::InitParams($x.Effective($null, $null)).Contains('mappedfile=false'))/$([JspAudit.JspSettings]::InitParams($x.Effective($null, $null)).Contains('suppressSmap=true'))"
    $dmr = Join-Path $tmp 'jsp.txt'
    [IO.File]::WriteAllText($dmr, "{`n `"outcome`" => `"success`",`n `"result`" => { `"mapped-file`" => false, `"source-vm`" => `"17`", `"scratch-dir`" => undefined, `"trim-spaces`" => expression `"`${x:true}`" }`n}")
    $x = [JspAudit.JspSettings]::Load($dmr, $null)
    Add-Case 'U-settings-dmr' 'jboss-cli の出力（DMR 形式）を読む' 'false/17/${x:true}/False' "$($x.Values['mapped-file'])/$($x.Values['source-vm'])/$($x.Values['trim-spaces'])/$($x.Values.ContainsKey('scratch-dir'))"
} finally { Remove-Item -LiteralPath $tmp -Recurse -Force }

# --- 同梱 JAR の復元（Base64 のテキスト → JAR） ---
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('jspaudit-unit-' + [guid]::NewGuid().ToString('N')); [void][IO.Directory]::CreateDirectory($tmp)
try {
    $sha = { param([string]$File) (Get-FileHash -LiteralPath $File).Hash.ToLowerInvariant() }
    # 空の場所へ 3 つ同時に復元しても、書きかけのファイルを使わず、余分なファイルも残さない
    $work = Join-Path $tmp '作業 (A&B) 100%'
    $jobs = @(1..3 | ForEach-Object { $p = [PowerShell]::Create().AddScript('param($t, $w) [JspAudit.BundledJars]::Restore($t, $w)').AddArgument($ToolRoot).AddArgument($work); @{ P = $p; H = $p.BeginInvoke() } })
    $all = @($jobs | ForEach-Object { $_.P.EndInvoke($_.H)[0]; $_.P.Dispose() })
    $jars = @{}; foreach ($f in Get-ChildItem -LiteralPath $work -Recurse -Filter *.jar) { $jars[$f.Name] = & $sha $f.FullName }
    $lock = [IO.File]::ReadAllText((Join-Path $ToolRoot 'build\dependencies.json'), [Text.Encoding]::UTF8) | ConvertFrom-Json
    $wrong = @($lock.artifacts | Where-Object { $jars["$($_.artifactId)-$($_.version).jar"] -ne $_.sha256 })
    Add-Case 'U-jar-restore' '同梱の JAR を Base64 から復元すると、公開版の 23 個すべてが dependencies.json（Maven Central の配布物）の SHA-256 と一致する' '26/26/23/0' "$($all[0].Count)/$($jars.Count)/$(@($lock.artifacts).Count)/$($wrong.Count)" $all[0].Dir
    Add-Case 'U-jar-parallel' '同時に 3 つ復元しても、1 か所にそろい、書きかけのファイルを残さない' '1/0' "$(@($all | ForEach-Object { $_.Dir } | Select-Object -Unique).Count)/$(@(Get-ChildItem -LiteralPath $work -Recurse -Filter *.part).Count)"
    $lost = @(foreach ($x in Get-ChildItem -LiteralPath $all[0].Dir -Recurse -Filter module.xml) { foreach ($p in ([xml][IO.File]::ReadAllText($x.FullName)).module.resources.'resource-root') { if (-not (Test-Path -LiteralPath (Join-Path $x.DirectoryName $p.path))) { $p.path } } })
    Add-Case 'U-jar-module' 'module.xml（21 個）も復元先に置き、それが指す JAR は、すべて同じフォルダーにある' '21/0' "$(@(Get-ChildItem -LiteralPath $all[0].Dir -Recurse -Filter module.xml).Count)/$($lost.Count)" ($lost -join ', ')

    # 小さなツールの模型で、使い回し・修復・壊れた入力を確かめる
    $mini = Join-Path $tmp 'mini'; $m = Join-Path $mini 'engine\public\m\main'; [void][IO.Directory]::CreateDirectory($m)
    $raw = [byte[]](0..255 + 0..255); [IO.File]::WriteAllBytes((Join-Path $tmp 'a.jar'), $raw)
    [IO.File]::WriteAllText("$m\module.xml", '<module/>')
    [void](& (Join-Path $ToolRoot 'build\Build.ps1') -Task Base64 (Join-Path $tmp 'a.jar') -OutDir $m)
    [IO.File]::WriteAllText("$mini\engine\jars.sha256", "$(& $sha (Join-Path $tmp 'a.jar'))  public/m/main/a.jar`r`n")
    [void](& (Join-Path $ToolRoot 'build\Build.ps1') -Task Base64 "$m\*.b64" -OutDir (Join-Path $tmp 'back'))
    Add-Case 'U-b64-roundtrip' '変換スクリプトで Base64 にして戻すと、元と同じになる。Base64 は 76 文字ごとに改行する' "$(& $sha (Join-Path $tmp 'a.jar'))/76" "$(& $sha (Join-Path $tmp 'back\a.jar'))/$(([IO.File]::ReadAllLines("$m\a.jar.b64") | Measure-Object Length -Maximum).Maximum)"
    $w = Join-Path $tmp 'w'; $r = [JspAudit.BundledJars]::Restore($mini, $w); $jar = Join-Path $r.Dir 'public\m\main\a.jar'
    $old = [DateTime]::new(2020, 1, 1); [IO.File]::SetLastWriteTime($jar, $old)
    [void][JspAudit.BundledJars]::Restore($mini, $w)
    Add-Case 'U-jar-reuse' '復元済みで正しい JAR は、作り直さない' $old ([IO.File]::GetLastWriteTime($jar))
    [IO.File]::WriteAllBytes($jar, [byte[]]$raw[0..99])
    [void][JspAudit.BundledJars]::Restore($mini, $w)
    Add-Case 'U-jar-repair' '復元済みの JAR が壊れていれば、使わずに作り直す' (& $sha (Join-Path $tmp 'a.jar')) (& $sha $jar)
    [IO.File]::WriteAllText("$m\module.xml", '<module name="m"/>')
    Add-Case 'U-jar-version' '中身が違う版のツールは、別の場所へ復元する（互いに上書きしない）' $true ([JspAudit.BundledJars]::Restore($mini, $w).Dir -ne $r.Dir)
    # Base64 としては正しいまま、中身の 1 文字だけを変える。次に、Base64 ではない文字を混ぜる。最後に、ファイルをなくす
    $text = [IO.File]::ReadAllText("$m\a.jar.b64"); $w2 = Join-Path $tmp 'w2'
    $seen = @(foreach ($t in ('B' + $text.Substring(1)), ('<<<<<<< HEAD' + $text), $null) {
        if ($null -eq $t) { [IO.File]::Delete("$m\a.jar.b64") } else { [IO.File]::WriteAllText("$m\a.jar.b64", $t) }
        Test-Throws { [JspAudit.BundledJars]::Restore($mini, $w2) }
    })
    Add-Case 'U-jar-broken' '同梱のテキストが壊れている・ないときは、ファイル名を示して止まり、JAR を作らない' 'True/True/True/0' "$($seen[0] -like '*SHA-256 が*一致しない*a.jar.b64')/$($seen[1] -like 'Base64 として読めない*a.jar.b64')/$($seen[2] -like '*a.jar.b64*')/$(@(Get-ChildItem -LiteralPath $tmp -Recurse -File | Where-Object { $_.FullName.StartsWith("$w2\") }).Count)" ($seen -join ' / ')
} finally { Remove-Item -LiteralPath $tmp -Recurse -Force }

Complete-TestGroup
