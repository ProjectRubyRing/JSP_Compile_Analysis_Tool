# 単体試験: class 読取りの境界、しきい値、比較、診断分類、版の解釈、帳票の文字列処理、測定方式。JDK も EAP も使わない。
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
    return WithLine(declared, actual, allTags, noCode, methodName, -1, 0);
  }
  public static byte[] WithLine(long declared, int actual, bool allTags, bool noCode, byte[] methodName, int start, int attrLength) {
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
    int table = n;
    if (start >= 0) { Utf(cp, "LineNumberTable"); n++; }
    U2(s, n); cp.WriteTo(s);
    U2(s, noCode ? 0x0421 : 0x21); U2(s, 2); U2(s, 4); U2(s, 0); U2(s, 0);
    U2(s, 1);
    U2(s, noCode ? 0x0401 : 0x0009); U2(s, 5); U2(s, 6);
    if (noCode) { U2(s, 0); }
    else {
      U2(s, 1); U2(s, 7); U4(s, 12L + actual + (start >= 0 ? 12 : 0)); U2(s, 0); U2(s, 0); U4(s, declared);
      byte[] code = new byte[actual]; if (actual > 0) { code[actual - 1] = 0xB1; } s.Write(code, 0, actual);
      U2(s, 0); U2(s, start >= 0 ? 1 : 0);
      if (start >= 0) { U2(s, table); U4(s, attrLength); U2(s, 1); U2(s, start); U2(s, 10); }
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
foreach ($badName in @([byte[]](0xC1, 0x81), [byte[]](0xE0, 0x81, 0x81))) {
    $why = Test-Throws { & $parse ([ClassBuilder]::Make(5, 5, $false, $false, $badName)) }
    Add-Case "D-mutf8-invalid-$($badName.Length)" 'ASCII 文字を不正に長く符号化したメソッド名を拒否する' $true ($why -like '*Modified UTF-8*')
}
$f = & $parse ([ClassBuilder]::Make(0, 0, $false, $true, $null))
Add-Case 'D-abstract' 'abstract は Code なしで正当（長さは空）' 'True' ($null -eq $f.Methods[0].CodeLength)
$good = [ClassBuilder]::Make(1000, 1000, $false, $false, $null)
$cut = 0
foreach ($n in 0, 3, 9, 20, 60, 100, 500, ($good.Length - 1)) { if ((Test-Throws { & $parse ([byte[]]$good[0..([Math]::Max(0, $n - 1))]) }) -ne '例外なし') { $cut++ } }
Add-Case 'D-truncated' '途中で切れた class（8 箇所）はすべて解析失敗' 8 $cut
Add-Case 'D-trailing' '末尾に余分なデータがある class は解析失敗' $true ((Test-Throws { & $parse ([byte[]]($good + [byte[]](0, 0))) }) -like '*余分*')
$bad = [byte[]]$good.Clone(); $bad[10] = 99
Add-Case 'D-unknown-tag' '未知の定数プールタグは解析失敗' $true ((Test-Throws { & $parse $bad }) -like '*未知の定数プールタグ 99*')

$withLine = & $parse ([ClassBuilder]::WithLine(5, 5, $false, $false, $null, 4, 6))
Add-Case 'D-line-last' 'メソッドの最終バイトから始まる行を読み取る' 4 $withLine.Methods[0].Lines[0].Key
Add-Case 'D-line-bounds' 'メソッドの範囲外を指す行番号表は解析失敗' $true ((Test-Throws { & $parse ([ClassBuilder]::WithLine(5, 5, $false, $false, $null, 5, 6)) }) -like '*start_pc*')
Add-Case 'D-line-length' '行番号表の宣言長と行数が一致しなければ解析失敗' $true ((Test-Throws { & $parse ([ClassBuilder]::WithLine(5, 5, $false, $false, $null, 0, 5)) }) -like '*LineNumberTable*')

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
Add-Case 'U-example-a' 'a.jsp: 旧 64,000 成功・新 超過 → 最優先' '新版で新たに上限超過' ($P::Label($P::Priority((New-Unit old $ok 64000), (New-Unit new $over $null))))
Add-Case 'U-example-b' 'b.jsp: 旧 61,500 → 新 63,000 は危険域へ移行' '新版で新たに危険域/警告/危険' ("{0}/{1}/{2}" -f $P::Label($P::Priority((New-Unit old $ok 61500), (New-Unit new $ok 63000))), $t.Judge(61500), $t.Judge(63000))
Add-Case 'U-example-c' 'c.jsp: 片側だけでも危険なら順位を付ける' '上限に近い（注意以上）' ($P::Label($P::Priority($null, (New-Unit new $ok 63000))))
Add-Case 'U-example-d' 'd.jsp: class 全体 110,000 でも M=24,000 なら通常' '通常/余裕あり' ("{0}/{1}" -f $t.Judge(24000), $P::Label($P::Priority((New-Unit old $ok 24000 110000), (New-Unit new $ok 24000 110000))))
Add-Case 'U-priority-old-only' '旧だけ超過（新は未測定）' '上限超過（その他）' ($P::Label($P::Priority((New-Unit old $over $null), $null)))
Add-Case 'U-priority-fixed' '旧は超過、新は成功（危険ではない）なら超過扱いにしない' '余裕あり' ($P::Label($P::Priority((New-Unit old $over $null), (New-Unit new $ok 30000))))
Add-Case 'U-priority-failed' '新版がその他の失敗なら要確認へ' '要確認' ($P::Label($P::Priority((New-Unit old $ok 63000), (New-Unit new $ng $null))))
Add-Case 'U-priority-partial' '部分測定でも観測した危険値は見落とさない' '上限に近い（注意以上）' ($P::Label($P::Priority($null, (New-Unit new $part 63000))))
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
$d = Get-Category 'The code for the static initializer is exceeding the 65535 bytes limit'
Add-Case 'U-classify-clinit' '既存ログの static 初期化の超過は、初期化の超過として扱う' '<clinit>/初期化（<init> / <clinit>）' "$($d.Method)/$([JspAudit.LaneRunner].GetMethod('AreaFromDiagnostic', [Reflection.BindingFlags]'Static,NonPublic').Invoke($null, @($d.PSObject.BaseObject, $false)))"
$d = Get-Category 'The code of constructor list_jsp() is exceeding the 65535 bytes limit'
Add-Case 'U-classify-constructor' 'コンストラクターの超過は、宣言部のメソッドではなく初期化の超過として扱う' 'list_jsp()/初期化（<init> / <clinit>）' "$($d.Method)/$([JspAudit.LaneRunner].GetMethod('AreaFromDiagnostic', [Reflection.BindingFlags]'Static,NonPublic').Invoke($null, @($d.PSObject.BaseObject, $false)))"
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

$wide = [JspAudit.Smap]::Parse("SMAP`na.java`nJSP`n*S JSP`n*F`n0 a.jsp`n1 b.jsp`n*L`n1#0,2:9,2147483647`n2#1:11`n*E`n")
Add-Case 'U-smap-wide' 'SMAP の範囲が 32 ビットを超えても正しい行を引ける' 'True//a.jsp/1' "$($wide.Find(10, [ref]$file, [ref]$line))/$file/$line"
Add-Case 'U-smap-narrow' '重なる SMAP は狭い方を採用する' 'True//b.jsp/2' "$($wide.Find(11, [ref]$file, [ref]$line))/$file/$line"

$parts = [JspAudit.Smap]::Attribute($withLine.Methods[0], $wide)
Add-Case 'U-smap-bounded' '大きな SMAP でも実際の行番号までを集計し、命令長の合計を保つ' '4/1//a.jsp' "$($parts[0].Bytes)/$($parts[1].Bytes)/$($parts[1].File)"

# --- 受動走査 ---
$text = "<%-- <%@ include file=`"no.jspf`" %> --%>`n<%@ include file='h.jspf' %>`n<% String s = `"<%@ include file=x`"; %>`n<jsp:include page=`"/b.jsp?a=1`"/>`n<jsp:directive.include file=`"i.jspf`"/><%@ page pageEncoding=`"UTF-8`" %>"
$s = [JspAudit.JspScanner]::Scan([Text.Encoding]::UTF8.GetBytes($text), $null, $false)
Add-Case 'U-scan' '受動走査はコメントとスクリプトレットの中を拾わない' 'h.jspf@2,/b.jsp?a=1@4,i.jspf@5/UTF-8' ((($s.Items | ForEach-Object { "$($_.Value)@$($_.Line)" }) -join ',') + '/' + $s.DeclaredEncoding)

$text = "<%-- <%@ page pageEncoding='Shift_JIS' %> --%>`r<%@ page pageEncoding='UTF-8' %>`r<%@ include file='日本語.jspf' %>"
$s = [JspAudit.JspScanner]::Scan([Text.Encoding]::UTF8.GetBytes($text), $null, $false)
Add-Case 'U-scan-comment' 'コメント中の文字コード指定を無視し、CR 改行の参照行を数える' 'UTF-8/日本語.jspf/3' "$($s.DeclaredEncoding)/$($s.Items[0].Value)/$($s.Items[0].Line)"
$text = "<!-- <?xml version='1.0' encoding='Shift_JIS'?> <jsp:directive.page pageEncoding='Shift_JIS'/> --><![CDATA[<jsp:directive.page pageEncoding='MS932'/>]]><jsp:directive.page pageEncoding='UTF-8'/>"
$s = [JspAudit.JspScanner]::Scan([Text.Encoding]::UTF8.GetBytes($text), $null, $true)
Add-Case 'U-scan-xml-comment' 'XML コメントと CDATA の内部は文字コードの決定に使わない' 'UTF-8' $s.DeclaredEncoding

# --- 帳票の文字列 ---
Add-Case 'U-xml-escape' 'XML 禁止文字・_xHHHH_ 表記・改行の処理' '&lt;a&gt;&amp;_x0001_|_x005F_x0041_|1&#10;2|_xD800_' ([JspAudit.Workbook]::Escape("<a>&" + [char]1 + '|_x0041_|' + "1`r`n2|" + [char]0xD800) -replace "`n", '&#10;')
Add-Case 'U-letter' '列名' 'A,Z,AA,XFD' (([JspAudit.Sheet]::Letter(1), [JspAudit.Sheet]::Letter(26), [JspAudit.Sheet]::Letter(27), [JspAudit.Sheet]::Letter(16384)) -join ',')
foreach ($c in @(@('a/b.jsp', ''), @("a`rpage.jsp", '改行'), @("b`tpage.jsp", 'タブ'), @('../x.jsp', '..'), @('a/../../x', '..'), @('/abs', '絶対パス'), @('C:/x', 'ドライブ'), @('a\b', '逆斜線'))) {
    $m = [JspAudit.Archive]::CheckPath($c[0])
    $display = $c[0].Replace("`r", '\r').Replace("`t", '\t')
    Add-Case "U-path-$display" "展開パスの検査: $display" $true $(if ($c[1]) { "$m" -like "*$($c[1])*" } else { $null -eq $m })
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
    $all = [JspAudit.JspVariant]::All[-1]
    $commands = $all.Commands('default') -split "`n"
    $expected = @('mapped-file, value=false','generate-strings-as-char-arrays, value=true','tag-pooling, value=false') | ForEach-Object { "/subsystem=undertow/servlet-container=default/setting=jsp:write-attribute(name=$_)" }
    Add-Case 'U-settings-all' '①②③ の jboss-cli コマンドと順序' ($expected -join '/') ($commands -join '/')
    Add-Case 'U-settings-cli-name' '改行を含む名前をコマンドに埋め込まない' $false ($all.Commands("bad`ncommand") -like '*bad*')
    Add-Case 'U-settings-expr-default' '既定値付きの式は、その値を仮採用して明示' 'true/未解決の式。式に書かれた既定値を仮に採用' "$($e['trim-spaces'].Value)/$($e['trim-spaces'].Note)"
    Add-Case 'U-settings-expr' '既定値のない式は製品既定を仮採用して明示' 'false/True' "$($e['optimize-scriptlets'].Value)/$($e['optimize-scriptlets'].Note -like '未解決の式*')"
    Add-Case 'U-settings-keep' 'ツールによる変更を区別' 'true/True' "$($e['keep-generated'].Value)/$($e['keep-generated'].Note -like 'ツールによる変更*')"
    Add-Case 'U-settings-secret' '秘密値を収集しない（Jasper 以外のプロパティは読まない）' 'org.apache.jasper.compiler.Parser.STRICT_WHITESPACE' (@($x.SystemProperties.Keys) -join ',')
    Add-Case 'U-settings-init' '初期化パラメーターへの変換' 'True/True' "$([JspAudit.JspSettings]::InitParams($x.Effective($null, $null)).Contains('mappedfile=false'))/$([JspAudit.JspSettings]::InitParams($x.Effective($null, $null)).Contains('suppressSmap=true'))"
    $domain = Join-Path $tmp 'domain.xml'
    [IO.File]::WriteAllText($domain, '<domain xmlns="urn:jboss:domain:20.0"><profiles><profile name="default"><subsystem xmlns="urn:jboss:domain:undertow:14.0"><servlet-container name="default"><jsp-config mapped-file="false"/></servlet-container></subsystem></profile><profile name="full"><subsystem xmlns="urn:jboss:domain:undertow:14.0"/></profile></profiles></domain>')
    $x = [JspAudit.JspSettings]::Load($domain, $null)
    Add-Case 'U-settings-domain' 'domain.xml では使ったプロファイルの名前を示し、コマンドの宛先にする' 'default/false/True/True' "$($x.Profile)/$($x.Values['mapped-file'])/$(($x.Notes -join '') -like '*プロファイル "default" を使用*')/$([JspAudit.JspVariant]::All[1].Commands('default', $x.Profile) -ceq '/profile=default/subsystem=undertow/servlet-container=default/setting=jsp:write-attribute(name=mapped-file, value=false)')"
    Add-Case 'U-settings-profile-name' '安全でないプロファイル名をコマンドに埋め込まない' $false ([JspAudit.JspVariant]::All[1].Commands('default', "a`nb") -like "*a`nb*")
    $dmr = Join-Path $tmp 'jsp.txt'
    [IO.File]::WriteAllText($dmr, "{`n `"outcome`" => `"success`",`n `"result`" => { `"mapped-file`" => false, `"source-vm`" => `"17`", `"scratch-dir`" => undefined, `"trim-spaces`" => expression `"`${x:true}`" }`n}")
    $x = [JspAudit.JspSettings]::Load($dmr, $null)
    Add-Case 'U-settings-dmr' 'jboss-cli の出力（DMR 形式）を読む' 'false/17/${x:true}/False' "$($x.Values['mapped-file'])/$($x.Values['source-vm'])/$($x.Values['trim-spaces'])/$($x.Values.ContainsKey('scratch-dir'))"

    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    # 循環の上流と下流、参照先が重なる経路、単独の循環を同じ WAR に入れる。
    $war = Join-Path $tmp 'graph.war'
    $file = [IO.Compression.ZipFile]::Open($war, 'Create')
    try {
        $graph = [ordered]@{ entry = 'left','right'; left = 'leaf'; right = 'leaf','a'; a = 'b'; b = 'a','leaf'; leaf = @(); self = 'self' }
        foreach ($name in $graph.Keys) {
            $writer = New-Object IO.StreamWriter($file.CreateEntry("$name.jsp").Open())
            try { foreach ($child in $graph[$name]) { $writer.WriteLine("<%@ include file='$child.jsp' %>") } } finally { $writer.Dispose() }
        }
    } finally { $file.Dispose() }
    $inventory = [JspAudit.WarInventory]::Open($war, (Join-Path $tmp 'copy.war'), (Join-Path $tmp 'input'), $false, (New-Object JspAudit.ArchiveLimits), $null, [Threading.CancellationToken]::None)
    $reachable = @($graph.Keys | Where-Object { $inventory.CycleOf("/$_.jsp") } | Sort-Object)
    Add-Case 'U-include-cycle' '循環へ到達するページだけに循環経路を記録する' 'a,b,entry,right,self' ($reachable -join ',')
    $edges = @($inventory.Passive | Where-Object { $_.Resolution -like '循環*' } | ForEach-Object { "$($_.Parent)>$($_.Child)" } | Sort-Object)
    Add-Case 'U-include-edges' '循環内の全参照を表示し、入出経路は含めない' '/a.jsp>/b.jsp,/b.jsp>/a.jsp,/self.jsp>/self.jsp' ($edges -join ',')

    $limit = New-Object JspAudit.ArchiveLimits
    $limit.MaxTotalBytes = 1
    $why = Test-Throws { [JspAudit.Archive]::new($war, $limit) }
    $access = Test-Throws { [IO.File]::Open($war, 'Open', 'Read', 'None').Dispose() }
    Add-Case 'U-war-close' '展開サイズを超えた WAR を拒否した直後に排他で開ける' 'True/例外なし' "$($why -like '*合計が上限*')/$access"

    # 実測・推定の一部にしか結果がない場合の帳票を、JDK を使わずに検査する。
    $options = New-Object JspAudit.AuditOptions
    $options.WarPath = $war; $options.Compile = $true
    $run = [JspAudit.AuditRun]::new($options)
    $run.War = New-Object JspAudit.WarInventory
    $page = New-Object JspAudit.SourceItem
    $page.Container = 'WAR'; $page.EntryPath = 'test.jsp'; $page.WebPath = '/test.jsp'; $page.IsPage = $true
    $run.War.Items.Add($page)
    foreach ($id in 'estOld', 'estNew') {
        $lane = New-Object JspAudit.Lane
        $lane.Id = $id; $lane.Title = "推定 $id"; $lane.Requested = $true; $lane.Kind = [JspAudit.Lane]::Estimate
        $lane.Side = $id.Substring(3).ToLowerInvariant(); $lane.Engine = [JspAudit.Json]::Parse('{}')
        $unit = New-Unit $id $over $null
        $unit.Source = $page; $unit.Key = $page.Key; $unit.Area = 'ページ本体'
        $lane.Units[$page.Key] = $unit
        $run.Lanes.Add($lane)
    }
    function Read-TestReport($Run, [string]$Name) {
        $Run.Comparisons.Clear()
        [JspAudit.Comparer]::new($Run).Build()
        $book = [JspAudit.Workbook]::new((Join-Path $tmp $Name))
        $path = Join-Path $tmp "$Name.xlsx"
        try { [JspAudit.Report]::new($Run, $book).Build(); $book.Save($path) } finally { $book.Dispose() }
        Read-Xlsx $path
    }
    $kanji = [char]::ConvertFromUtf32(0x20BB7)
    $run.Notices.Add(('名' + $kanji + $kanji + 'あ' + $kanji) * 100)
    $sheets = Read-TestReport $run 'over'
    $run.Notices.Clear()
    $summary = ($sheets['01_調査概要'].Values | ForEach-Object { $_[1] }) -join ''
    Add-Case 'U-report-wrap' '調査概要の改行で補助漢字のサロゲートペアを分断しない' 300 ([regex]::Matches($summary, $kanji).Count)
    Add-Case 'U-report-over' '超過だけで最大値がない場合も、超過の有無を判定不能と書かない' 'True/False' "$($summary -like '*上限超過*')/$($summary -like '*上限を超えるか判定できません*')"

    $old = $run.RefOldLane.Units[$page.Key]; $old.State = $ok; $old.Level = '通常'; $old.Max = 100
    $new = $run.RefNewLane.Units[$page.Key]; $new.State = $ng; $new.Level = '判定不可'; $new.Detail = '構文エラー'
    $diag = New-Object JspAudit.Diagnostic
    $diag.LaneId = 'estNew'; $diag.UnitKey = $page.Key; $diag.Category = '構文エラー'; $diag.Advice = '構文を確認'; $diag.JspFile = $page.Key; $diag.JspLine = 42
    $new.Diagnostics.Add($diag)
    $old.State = $ng; $old.Max = $null; $old.Level = '判定不可'; $old.Detail = '構文エラー'
    $failed = Read-TestReport $run 'failed'
    $summary = ($failed['01_調査概要'].Values | ForEach-Object { $_[1] }) -join ''
    Add-Case 'U-report-no-estimate' '推定が全件失敗したときに「注意以上の対象はない」と書かない' 'True/False' "$($summary -like '*推定できた対象がありません*')/$($summary -like '*注意以上の対象はありません*')"
    $old.State = $ok; $old.Max = 100; $old.Level = '通常'; $old.Detail = $null
    $existing = New-Object JspAudit.Lane
    $existing.Kind = [JspAudit.Lane]::Existing; $existing.Id = 'existWar'; $existing.Requested = $true; $existing.Title = '事前コンパイル済み'
    $unit = New-Unit 'existWar' $ok 90; $unit.Source = $page; $unit.Key = $page.Key
    $existing.Units[$page.Key] = $unit
    $run.Lanes.Add($existing)
    $sheets = Read-TestReport $run 'mixed'
    $review = @(Get-Table $sheets['03_優先調査'] 3)[0]
    $run.Options.WarPath = Join-Path $tmp ((('長い名前&' * 40).Substring(0, 180)) + '.war')
    $long = Join-Path $tmp 'header'
    $book = [JspAudit.Workbook]::new($long)
    try { [JspAudit.Report]::new($run, $book).Build(); $book.Save("$long.xlsx") } finally { $book.Dispose() }
    $file = [IO.Compression.ZipFile]::OpenRead("$long.xlsx")
    try {
        $header = foreach ($entry in $file.Entries) {
            if ($entry.FullName -notlike 'xl/worksheets/sheet*.xml') { continue }
            $reader = New-Object IO.StreamReader($entry.Open()); try { ([xml]$reader.ReadToEnd()).worksheet.headerFooter.oddHeader.Length } finally { $reader.Dispose() }
        }
    } finally { $file.Dispose() }
    $run.Options.WarPath = $war
    Add-Case 'U-report-header' '長い WAR 名でも、ページのヘッダーを Excel の上限（255 文字）に収める' $true (($header | Measure-Object -Maximum).Maximum -le 255) "最長 $(($header | Measure-Object -Maximum).Maximum) 文字"
    Add-Case 'U-report-review' '新版の失敗について旧版の成功値を載せず、新版の診断位置と対処を示す' '推定 estNew/False/True' "$($review['測定方式'])/$($review.ContainsKey('最大メソッド長'))/$($review['次に確認する箇所'] -like '*42 行目*構文を確認*')"
    $diffs = @(Get-Table $sheets['04_JSP一覧'] 3 | Where-Object { $_.ContainsKey('既存 class との差') })
    Add-Case 'U-report-estimate-diff' '推定値から WAR 内の実測値を引いた差を表示しない' 0 $diffs.Count

    $zip = Join-Path $tmp 'duplicate.zip'
    $file = [IO.Compression.ZipFile]::Open($zip, 'Create')
    try {
        [void]$file.CreateEntry('root/modules/module.xml')
        [void]$file.CreateEntry('root/modules/module.xml')
    } finally { $file.Dispose() }
    $prepared = [JspAudit.EapZip]::Prepare([string[]]@($zip), $null, $tmp)
    Add-Case 'U-zip-duplicate' '同じ名前のエントリを含む ZIP を、展開せずに拒否する' $true (($prepared.Errors -join ' ') -like '*同じ名前のファイル*')

    $zip = Join-Path $tmp 'version.zip'
    $file = [IO.Compression.ZipFile]::Open($zip, 'Create')
    try {
        $v = '1.999999999999.0'
        [void]$file.CreateEntry("r/maven-repository/org/jboss/eap/channels/eap-8.1/$v/eap-8.1-$v-manifest.yaml")
    } finally { $file.Dispose() }
    $prepared = [JspAudit.EapZip]::Prepare([string[]]@($zip), $null, $tmp)
    Add-Case 'U-zip-version' '異常に大きい版番号を含むマニフェストは ZIP の検査エラーとして扱う' $true (($prepared.Errors -join ' ') -like '*版番号*')

} finally { Remove-Item -LiteralPath $tmp -Recurse -Force }

$paths = @(Split-JspAuditList ' "lib one.jar" ; ;sub\two.jar ')
Add-Case 'U-extra-paths' '追加依存の相対パスは起動時の場所を基準にする' "$((Join-Path $PWD 'lib one.jar'))|$((Join-Path $PWD 'sub\two.jar'))" ($paths -join '|')

# --- どの設定で成功するかの判定 ---
# 変更前,①,②,③,①②,①③,②③,①②③ の順に、長さ（数値）、「超」（上限超過）、「誤」（構文エラー）、「―」（結果なし）を並べる
# 戻り値は変更前の条件で、Trials に 8 通りの結果を持つ
function New-SettingLane([hashtable]$Pages, [string[]]$JspFile = @(), [int]$Preset = 0, [string]$Kind = 'Product', [hashtable]$Estimated = @{}, [string]$Profile) {
    $create = { param($Type, $Arguments) [Activator]::CreateInstance($Type, [Reflection.BindingFlags]'Instance,Public,NonPublic', $null, [object[]]@($Arguments | ForEach-Object { if ($_ -is [psobject]) { $_.PSObject.BaseObject } else { $_ } }), $null) }
    $sources = @{}
    foreach ($key in $Pages.Keys) {
        $s = New-Object JspAudit.SourceItem; $s.Container = 'WAR'; $s.EntryPath = $key.TrimStart('/'); $s.WebPath = $key; $s.IsTag = $key -like '*.tag'; $s.IsPage = -not $s.IsTag
        if ($key -in $JspFile) { $s.JspFileServlet = 's' }
        $sources[$key] = $s
    }
    $lanes = foreach ($v in [JspAudit.JspVariant]::All) {
        $mask = $v.Mask -bor $Preset
        $lane = New-Object JspAudit.Lane
        $lane.Id = "new-$($v.Mask)"; $lane.Title = '製品 8.1.9'; $lane.Side = 'new'; $lane.Kind = [JspAudit.Lane]::$Kind; $lane.Status = '完了'; $lane.Requested = $true
        if ($Profile) { $lane.Profile = $Profile }
        $lane.Options = [JspAudit.Json]::Parse(('{{"mapped-file":{0},"generate-strings-as-char-arrays":{1},"tag-pooling":{2}}}' -f (($mask -band 1) -eq 0), (($mask -band 2) -ne 0), (($mask -band 4) -eq 0)).ToLowerInvariant())
        $i = [Array]::IndexOf([JspAudit.JspVariant]::All, $v)
        foreach ($key in $Pages.Keys) {
            $x = $Pages[$key][$i]
            $unit = if ($x -is [int]) { New-Unit $lane.Id $ok $x } elseif ($x -eq '超') { New-Unit $lane.Id $over $null } elseif ($x -eq '誤') { New-Unit $lane.Id $ng $null } else { New-Unit $lane.Id ([JspAudit.State]::NotMeasured) $null }
            $unit.Key = $key; $unit.Source = $sources[$key]; $unit.IsTag = $sources[$key].IsTag
            if ($x -eq '超' -or $x -eq '誤') { $g = New-Object JspAudit.Diagnostic; $g.Category = $(if ($x -eq '超') { 'メソッド長超過' } else { '構文エラー' }); $g.Advice = [JspAudit.Classifier]::Advice($g.Category); $unit.Diagnostics.Add($g) }
            if ($x -eq '超' -and $Estimated.ContainsKey($key)) { [JspAudit.UnitResult].GetField('EstimatedOverLimit', [Reflection.BindingFlags]'Instance,NonPublic').SetValue($unit, [Nullable[int]]$Estimated[$key]) }
            $lane.Units[$key] = $unit
        }
        $lane
    }
    if ($JspFile) { foreach ($lane in $lanes) { $lane.JspFileOptions['s'] = $lanes[0].Options } }
    foreach ($lane in $lanes) { $lanes[0].Trials.Add((& $create ([JspAudit.SettingTrial]) @([JspAudit.JspVariant]::All[[Array]::IndexOf($lanes, $lane)], $lanes[0], $lane))) }
    $lanes[0]
}

function New-Summary([hashtable]$Pages, [string[]]$JspFile = @(), [int]$Preset = 0) {
    $m = [JspAudit.SettingSummary]::new((New-SettingLane $Pages $JspFile $Preset))
    $names = { param($l) (@($l | ForEach-Object { $_.Key }) | Sort-Object) -join '+' }
    "$($m.Verdict)/$(if ($m.Best) { $m.Best.Trial.Variant.Label } else { 'なし' })/$(($m.Minimal | ForEach-Object { $_.Trial.Variant.Label }) -join '+')/$(& $names $m.Never)/$(& $names $m.Others)/$(& $names $m.Outside)/$($m.Undecided.Count)"
}
$fine = 100, 100, 100, 100, 100, 100, 100, 100
foreach ($c in @(
    @('all', '1 つの設定で全件成功するなら、その設定を最少の組み合わせとして挙げる', '全件成功/①/①////0', @{ '/a' = '超', 900, '超', '超', 900, 900, '超', 900; '/b' = $fine }),
    @('all-pair', '別々の設定で直る 2 件は、両方を設定したときだけ全件成功とする', '全件成功/①③/①③////0', @{ '/a' = '超', 900, '超', '超', 900, 900, '超', 900; '/b' = '超', '超', '超', 900, '超', 900, 900, 900 }),
    @('all-choice', '最少の組み合わせが複数あるときは全部を挙げ、残りが多いほうを勧める', '全件成功/②/①+②////0', @{ '/a' = '超', 900, 300, '超', 300, 900, 300, 300 }),
    @('some', '一部だけ成功するなら、成功しない対象を分けて示す', '一部成功/①//b///0', @{ 'a' = '超', 900, '超', '超', 900, 900, '超', 900; 'b' = @('超') * 8 }),
    @('none', 'どの設定でも上限を超えるなら、勧める設定を出さない', '成功なし/なし//a///0', @{ 'a' = @('超') * 8; 'b' = $fine }),
    @('ok', '失敗がなければ「失敗なし」とし、設定を勧めない', '失敗なし/なし/////0', @{ 'a' = $fine }),
    @('other', '構文エラーだけなら、設定とは別の原因とする', '設定とは別の原因だけ/なし///a//0', @{ 'a' = @('誤') * 8; 'b' = $fine }),
    @('broken', '成功していた対象が失敗に変わる設定は、全件成功としない', '全件成功/①/①////0', @{ '/a' = '超', 900, 300, '超', 300, 900, 300, 300; '/b' = 100, 100, '超', 100, '超', 100, '超', '超' }),
    @('worse', '直る件数と新しく失敗する件数が同じなら、設定を勧めない', '一部成功/なし/////0', @{ '/a' = '超', 900, '超', '超', 900, 900, '超', 900; '/b' = 100, '超', 100, 100, '超', '超', 100, '超' }),
    @('unknown', '結果を得られない対象が残る設定は、全件成功としない', '一部成功/①/////0', @{ '/a' = '超', 900, '超', '超', 900, 900, '超', 900; '/b' = '超', '―', '超', '超', 900, '―', '超', '―'; '/c' = '超', 900, '超', '超', '―', 900, '超', '―' }),
    @('unknown-base', '変更前から測定できない対象があっても、失敗していた対象がすべて成功する設定は勧める', '全件成功/①/①////0', @{ '/a' = '超', 900, '超', '超', 900, 900, '超', 900; '/b' = @('―') * 8 }),
    @('undecided', '測れなかった設定があるときは、「どの設定でも成功しない」と断定しない', '成功なし/なし/////1', @{ '/a' = '超', '―', '超', '超', '超', '超', '超', '超' })
)) { Add-Case "U-summary-$($c[0])" $c[1] $c[2] (New-Summary $c[3]) }
Add-Case 'U-summary-jspfile' 'jsp-file 専用で失敗したページは、設定が効かない対象として分ける' '設定とは別の原因だけ/なし////a/0' (New-Summary @{ 'a' = @('超') * 8 } @('a'))
# --- 01・10・11 の文と表。JVM を使わずに、集計から Excel までを通す ---
function New-Answer([hashtable]$Pages, [string[]]$JspFile = @(), [string]$Kind = 'Product', [hashtable]$Estimated = @{}, [string]$Profile) {
    $dir = Join-Path ([IO.Path]::GetTempPath()) ('jspaudit-unit-' + [guid]::NewGuid().ToString('N'))
    foreach ($x in 'data', 'work') { [void][IO.Directory]::CreateDirectory((Join-Path $dir $x)) }
    try {
        $options = New-Object JspAudit.AuditOptions
        $options.WarPath = Join-Path $dir 'app.war'; $options.Compile = $true
        [IO.File]::WriteAllText($options.WarPath, 'x')
        $run = [JspAudit.AuditRun]::new($options)
        $run.OutputDir = $dir; $run.DataDir = Join-Path $dir 'data'; $run.WorkDir = Join-Path $dir 'work'
        $run.War = New-Object JspAudit.WarInventory
        $lane = New-SettingLane $Pages $JspFile 0 $Kind $Estimated $Profile
        $lane.Engine = [JspAudit.Json]::Parse('{}')
        foreach ($u in $lane.Units.Values) { $run.War.Items.Add($u.Source) }
        $run.Lanes.Add($lane)
        [void][JspAudit.AuditRun].GetMethod('Finish', [Reflection.BindingFlags]'Instance,NonPublic').Invoke($run, $null)
        $book = Read-Xlsx $run.ExcelPath
        $r = @{ Book = $book }
        foreach ($n in '01', '10', '11') { $s = $book[@($book.Keys | Where-Object { $_ -like "$n*" })[0]]; $r["Cells$n"] = @($s.Values | Where-Object { $_[0] -eq 's' } | ForEach-Object { $_[1] }); $r["Text$n"] = $r["Cells$n"] -join '' }
        $r.Rows = @(Get-Table $book['11_新版の失敗対策'] '対象の JSP')
        $r
    } finally { Remove-Item -LiteralPath $dir -Recurse -Force }
}
$write = '/subsystem=undertow/servlet-container=default/setting=jsp:write-attribute'
$a = New-Answer @{ '/a.jsp' = '超', 900, 300, '超', 300, 900, 300, 300; '/b.jsp' = '超', 900, 300, '超', 300, 900, 300, 300; '/WEB-INF/tags/u.tag' = '超', 900, 300, '超', 300, 900, 300, 300 }
Add-Case 'U-answer-choice' '最少の組み合わせが複数あれば、推奨とほかの候補に加えて、成功する組み合わせをすべて挙げる' 'True/True/True/True' "$($a.Text11 -like '*次の 2 通りのどちらに設定しても、8.1.9 で失敗している 3 件（JSP 2 件、共有タグ 1 件）がすべて成功します（実測）。*')/$($a.Text11 -like '*推奨　② generate-strings-as-char-arrays=true*')/$($a.Text11 -like '*または　① mapped-file=false*')/$($a.Text11 -like '*次の 6 通りです: ①だけ、②だけ、①と②、①と③、②と③、①②③。*')"
Add-Case 'U-answer-command' '01 には推奨の設定のコマンドだけを、reload と合わせて載せる' "$write(name=generate-strings-as-char-arrays, value=true)|:reload" (@($a.Cells01 | Where-Object { $_ -like '/*write-attribute*' -or $_ -like ':reload*' }) -join '|')
Add-Case 'U-answer-steps' '11 の手順では、変更するものと変更しないものを分ける' '変更しない,変更する,変更しない' (@($a.Cells11 | Where-Object { $_ -in '変更する', '変更しない' }) -join ',')
$a = New-Answer @{ '/a.jsp' = '超', 900, '超', '超', 900, 900, '超', 900; '/WEB-INF/tags/t.tag' = @('―') * 8; '/ok.jsp' = $fine }
Add-Case 'U-answer-unmeasured' '変更前から測定できない対象は件数から外し、推奨を示したうえで別に知らせる' 'True/True/設定を変える' "$($a.Text11 -like '*① mapped-file=false に設定すると、8.1.9 で失敗している JSP 1 件が成功します（実測）。*')/$($a.Text11 -like '*変更前の設定で測定できなかった対象が 1 件あります。上の件数には含めていません*')/$($a.Rows[0]['対策'])"
$p = @{}; foreach ($i in 1..18) { $p['/p{0:D2}.jsp' -f $i] = '超', 9000, 800, '超', 800, 9000, 800, 800 }; foreach ($i in 1..4) { $p["/t$i.jsp"] = '超', '超', '超', 5000, '超', 5000, 5000, 5000 }; foreach ($i in 1..3) { $p["/never$i.jsp"] = @('超') * 8 }
$a = New-Answer $p
Add-Case 'U-answer-many' '失敗が多いときは成否の並びが同じ JSP をまとめ、全件を 01 に収める' '/p01.jsp|ほか 17 件（計 18 件）,/t1.jsp|ほか 3 件（計 4 件）,/never1.jsp|ほか 2 件（計 3 件）' ((@($a.Cells01 | Where-Object { $_ -like '*件（計 * 件）' }) -join ',') -replace "`n", '|')
Add-Case 'U-answer-both' '別々の設定で成功する JSP があれば、両方を変える組み合わせのうち、残りが多いものを勧め、同じ JSP が成功するものをすべて挙げる' 'True/True/25' "$($a.Text11 -like '*② generate-strings-as-char-arrays=true と ③ tag-pooling=false に設定すると、8.1.9 で失敗している JSP 25 件のうち 22 件が成功します（実測）。全件が成功する組み合わせはありません。*')/$($a.Text11 -like '*この 22 件が成功する組み合わせは、7 通りのうち次の 3 通りです: ①と③、②と③、①②③。*')/$($a.Rows.Count)"
$a = New-Answer @{ '/a.jsp' = @('超') * 8; '/ok.jsp' = $fine }
Add-Case 'U-answer-none' 'どの組み合わせでも成功しないときは、設定のコマンドを載せず、JSP の修正を求める' 'True/0/0/JSP を修正する' "$($a.Text11 -like '*①②③をどう組み合わせても、8.1.9 で失敗している JSP 1 件は成功しません。JSP の修正（分割など）が必要です。*')/$(@($a.Cells01 | Where-Object { $_ -like '/subsystem*' }).Count)/$(@($a.Cells11 | Where-Object { $_ -like '/subsystem*' }).Count)/$($a.Rows[0]['対策'])"
$a = New-Answer @{ '/a.jsp' = '超', 900, '超', '超', 900, 900, '超', 900; '/b.jsp' = 100, '超', 100, 100, '超', '超', 100, '超' }
Add-Case 'U-answer-worse' '成功に変わる JSP と新しく失敗する JSP が同数なら、推奨はせず、影響を添えて設定を示す' 'True/True/①だけ/True' "$($a.Text11 -like '*WAR 全体に勧められる組み合わせはありません。*/a.jsp（①だけ）*')/$(-not ($a.Cells01 | Where-Object { $_ -like '*推奨' }))/$($a.Rows[0]['成功させる設定'])/$($a.Rows[0]['次にすること'] -like '*変更前は成功している別の JSP が 1 件失敗します*')"
$a = New-Answer @{ '/a.jsp' = '超', 65100, '超', '超', 65100, 65100, '超', 65100; '/b.jsp' = '超', 900, '超', '超', 900, 900, '超', 900 } @() 'Estimate' @{ '/a.jsp' = 65900; '/b.jsp' = 80000 }
Add-Case 'U-answer-close' '推定値が上限に近い JSP だけについて、実測で確かめるよう求める' 'True/True/False' "$($a.Text11 -like '*実際の成否が推定と違う可能性があります*/a.jsp（変更前の推定 65,900 バイト）*')/$($a.Rows[0]['次にすること'] -like '*zip モードで実測してから判断*')/$($a.Rows[1]['次にすること'] -like '*zip モード*')"
Add-Case 'U-answer-wrap' '折り返した行を空白で始めない' 0 @($a.Cells01 | Where-Object { $_ -like ' *' }).Count
$a = New-Answer @{ '/e.page' = @('超') * 8; '/ok.jsp' = $fine } @('/e.page')
Add-Case 'U-answer-jspfile' 'jsp-file 専用のページには、サーバーの設定ではなく init-param での設定を案内する' 'True/True' "$($a.Text11 -like '*web.xml の jsp-file 専用のページで、サーバーの JSP 設定が効かない*')/$($a.Rows[0]['次にすること'] -like '*init-param（mappedfile、genStringAsCharArray、enablePooling）*')"
$a = New-Answer @{ '/a.jsp' = '超', 900, '超', '超', 900, 900, '超', 900 } @() 'Product' @{} 'full-ha'
Add-Case 'U-answer-domain' 'domain.xml の設定なら、プロファイルを宛先に含め、全サーバーを再読み込みする' "/profile=full-ha$write(name=mapped-file, value=false)|:reload-servers" (@($a.Cells01 | Where-Object { $_ -like '/*write-attribute*' -or $_ -like ':reload*' }) -join '|')
Add-Case 'U-summary-preset' '基準ですでに①が有効なら、①だけの変更を成功の理由にしない' '全件成功/③/③////0' (New-Summary @{ '/a' = '超', '超', '超', 900, '超', 900, 900, 900 } @() 1)

# 測定方式の既定値と、外部に公開する選択肢
Add-Case 'U-mode-default' 'ZIP がない場合は推定する' 'Estimate' (New-JspAuditRequest).Mode
Add-Case 'U-mode-zip' 'ZIP があれば実測する' 'Zip' (New-JspAuditRequest @{ NewZip = 'test.zip' }).Mode
Add-Case 'U-mode-explicit' '明示した方式を優先する' 'Estimate' (New-JspAuditRequest @{ Mode = 'Estimate'; OldZip = 'test.zip' }).Mode
Add-Case 'U-mode-invalid' '未対応の測定方式は受け付けない' $true ((Test-Throws { New-JspAuditRequest @{ Mode = 'unknown' } }) -like '*Zip*Estimate*')
$cmd = Get-Command (Join-Path $ToolRoot 'JspAudit.ps1')
$set = $cmd.Parameters['Mode'].Attributes | Where-Object { $_ -is [System.Management.Automation.ValidateSetAttribute] }
Add-Case 'U-mode-cli' 'CLI の選択肢は 2 つだけ' 'Estimate,Zip' (($set.ValidValues | Sort-Object) -join ',')
$gui = [IO.File]::ReadAllText((Join-Path $ToolRoot 'modules\JspAudit.Gui.psm1'))
Add-Case 'U-mode-gui' '画面の選択肢は CLI と同じ' 'Estimate,Zip' (([regex]::Matches($gui, '<ComboBoxItem Tag="([^"]+)"') | ForEach-Object { $_.Groups[1].Value } | Sort-Object) -join ',')

$c = New-Object JspAudit.Comparison
$c.RefOld = New-Object JspAudit.UnitResult
$c.RefNew = New-Object JspAudit.UnitResult
$c.RefOld.State = [JspAudit.State]::Failed
$c.RefNew.State = [JspAudit.State]::Failed
Add-Case 'U-estimate-failed' '両版の推定に失敗した場合は新版の原因を優先して表示する' $true ($c.RefFocus -eq $c.RefNew)
$c.RefOld.Max = 62000
Add-Case 'U-estimate-one' '旧版だけ推定できた場合は旧版の値を表示する' $true ($c.RefFocus -eq $c.RefOld)

Complete-TestGroup
