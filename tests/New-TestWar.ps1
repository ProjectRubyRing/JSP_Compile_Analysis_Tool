<#
.SYNOPSIS
    試験用の WAR を作る。何度実行しても同じ中身になる。
.DESCRIPTION
    JDK も EAP も使わない（タグのクラスは fixtures\test-classes.jar.b64 から取り出す）。
      main.war      文字コード・取込・タグ・内部クラス・上限付近・各種エラーをまとめた WAR
      steps.war     反復出力を段階的に増やし、上限の手前から超過までを並べた WAR
      empty.war     JSP がない WAR
      broken.war    途中で切れた WAR
      hostile.war   展開先の外を指すパス・重複・予約名・大小文字違いを含む WAR
      ear.war       中に WAR が入った EAR（誤って選んだ場合の試験用）
      container.war jboss-web.xml で servlet-container を指定した WAR（jsp-file と *.jsp の両方から届くページを含む）
      hang.war      コンパイル中に応答しなくなる JSP を含む WAR
      halt.war      コンパイル中に JVM を終了させる JSP を含む WAR
.EXAMPLE
    powershell.exe -NoProfile -File tests\New-TestWar.ps1 -OutDir C:\work\wars
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$OutDir,
    [string[]]$Name = @('main', 'steps', 'empty', 'broken', 'hostile', 'ear', 'container', 'hang', 'halt')
)
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

$fixtures = [Convert]::FromBase64String([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'fixtures\test-classes.jar.b64')))
$stamp = New-Object DateTimeOffset(2026, 1, 2, 3, 4, 6, [TimeSpan]::FromHours(9))
$utf8 = New-Object System.Text.UTF8Encoding($false)
[void][IO.Directory]::CreateDirectory($OutDir)

$Page = '<%@ page contentType="text/html; charset=UTF-8" pageEncoding="UTF-8" %>'
$Core = '<%@ taglib prefix="c" uri="http://java.sun.com/jsp/jstl/core" %>'
$Tags = '<%@ taglib prefix="t" tagdir="/WEB-INF/tags" %>'
$Test = '<%@ taglib prefix="x" uri="urn:jspaudit:test" %>'

function New-Zip([string]$Path, [scriptblock]$Body) {
    if (Test-Path -LiteralPath $Path) { Remove-Item -LiteralPath $Path -Force }
    $fs = [IO.File]::Open($Path, 'CreateNew')
    try {
        $zip = New-Object System.IO.Compression.ZipArchive($fs, [System.IO.Compression.ZipArchiveMode]::Create)
        try { & $Body $zip } finally { $zip.Dispose() }
    } finally { $fs.Dispose() }
}

function Add-Bytes($Zip, [string]$Entry, [byte[]]$Bytes) {
    $e = $Zip.CreateEntry($Entry, [System.IO.Compression.CompressionLevel]::Optimal)
    $e.LastWriteTime = $stamp
    $s = $e.Open()
    try { $s.Write($Bytes, 0, $Bytes.Length) } finally { $s.Dispose() }
}

function Add-Text($Zip, [string]$Entry, [string]$Text, [switch]$Bom, [switch]$Crlf, [Text.Encoding]$Encoding = $utf8) {
    $t = $Text -replace "`r`n", "`n"
    if ($Crlf) { $t = $t -replace "`n", "`r`n" }
    $b = $Encoding.GetBytes($t)
    if ($Bom) { $b = [byte[]](0xEF, 0xBB, 0xBF) + $b }
    Add-Bytes $Zip $Entry $b
}

function Add-FixtureClasses($Zip, [string]$Prefix, [string]$Filter) {
    $j = New-Object IO.Compression.ZipArchive((New-Object IO.MemoryStream(, $fixtures)))
    try {
        foreach ($e in $j.Entries) {
            if ($e.FullName -notlike $Filter -or $e.FullName -notlike '*.class') { continue }
            $m = New-Object IO.MemoryStream
            $s = $e.Open()
            try { $s.CopyTo($m) } finally { $s.Dispose() }
            Add-Bytes $Zip ($Prefix + $e.FullName) $m.ToArray()
        }
    } finally { $j.Dispose() }
}

# 1 行 = 出力命令 1 個（8 bytes 前後）
function Get-Lines([int]$Count, [string]$Label = '行') {
    $b = New-Object Text.StringBuilder
    for ($i = 1; $i -le $Count; $i++) { [void]$b.Append('<p>').Append($Label).Append(' ').Append($i).Append("</p>`n") }
    $b.ToString()
}

# 本文に式がある JSTL タグ。処理が _jspService に直接展開され、Jastow の版で大きさが変わる
function Get-IfTags([int]$Count) {
    $b = New-Object Text.StringBuilder
    for ($i = 1; $i -le $Count; $i++) { [void]$b.Append('<c:if test="${param.k eq ''v''}"><%= request.getMethod() %></c:if>').Append("`n") }
    $b.ToString()
}

function Get-Repeat([string]$Text, [int]$Count) { (New-Object Text.StringBuilder).Insert(0, $Text, $Count).ToString() }

function New-TagJar {
    $m = New-Object IO.MemoryStream
    $zip = New-Object System.IO.Compression.ZipArchive($m, [System.IO.Compression.ZipArchiveMode]::Create, $true)
    Add-FixtureClasses $zip '' 'test/tags/*'
    Add-Text $zip 'META-INF/test.tld' @'
<?xml version="1.0" encoding="UTF-8"?>
<taglib xmlns="https://jakarta.ee/xml/ns/jakartaee" version="3.1">
  <tlib-version>1.0</tlib-version><short-name>x</short-name><uri>urn:jspaudit:test</uri>
  <validator><validator-class>test.tags.NoisyValidator</validator-class></validator>
  <tag><name>var</name><tag-class>test.tags.VarTag</tag-class><tei-class>test.tags.VarTei</tei-class><body-content>JSP</body-content>
    <attribute><name>name</name><required>true</required><rtexprvalue>false</rtexprvalue></attribute></tag>
  <tag><name>hello</name><tag-class>test.tags.HelloTag</tag-class><body-content>scriptless</body-content>
    <attribute><name>who</name><required>false</required><rtexprvalue>true</rtexprvalue></attribute></tag>
  <tag><name>sleep</name><tag-class>test.tags.HelloTag</tag-class><tei-class>test.tags.SleepTei</tei-class><body-content>empty</body-content></tag>
  <tag><name>halt</name><tag-class>test.tags.HelloTag</tag-class><tei-class>test.tags.HaltTei</tei-class><body-content>empty</body-content></tag>
  <tag-file><name>panel</name><path>/META-INF/tags/panel.tag</path></tag-file>
</taglib>
'@
    Add-Text $zip 'META-INF/tags/panel.tag' "<%@ attribute name=`"title`" required=`"true`" %>`n<section><h2>`${title}</h2><jsp:doBody/></section>`n"
    Add-Text $zip 'META-INF/resources/lib/from-jar.jsp' "$Page`n<p>JAR の中の JSP</p>`n"
    Add-Text $zip 'META-INF/resources/index.jsp' "$Page`n<p>WAR 本体に隠される JSP</p>`n"
    $zip.Dispose()
    , $m.ToArray()
}

$WebXml = @'
<?xml version="1.0" encoding="UTF-8"?>
<web-app xmlns="https://jakarta.ee/xml/ns/jakartaee" version="6.0">
  <servlet><servlet-name>named</servlet-name><jsp-file>/named/entry.page</jsp-file></servlet>
  <servlet-mapping><servlet-name>named</servlet-name><url-pattern>/named</url-pattern></servlet-mapping>
  <jsp-config>
    <jsp-property-group>
      <url-pattern>/prelude/*</url-pattern>
      <include-prelude>/WEB-INF/inc/prelude.jspf</include-prelude>
      <include-coda>/WEB-INF/inc/coda.jspf</include-coda>
    </jsp-property-group>
    <jsp-property-group><url-pattern>*.mapped</url-pattern><page-encoding>UTF-8</page-encoding></jsp-property-group>
    <jsp-property-group><url-pattern>/error/encoding.jsp</url-pattern><page-encoding>UTF-8</page-encoding></jsp-property-group>
  </jsp-config>
</web-app>
'@

function New-MainWar([string]$Path) {
    New-Zip $Path {
        param($z)
        Add-Text $z 'WEB-INF/web.xml' $WebXml
        Add-FixtureClasses $z 'WEB-INF/classes/' 'test/beans/*'
        Add-Bytes $z 'WEB-INF/lib/test-tags.jar' (New-TagJar)

        # --- 基本・文字コード・同名別階層 ---
        Add-Text $z 'index.jsp' "$Page`n<html><body>索引 <%= new java.util.Date() %></body></html>`n"
        Add-Text $z '日本語/一覧 表示.jsp' "$Page`n<html><body>日本語のパス、BOM、CRLF`n<%= `"件数`" %></body></html>`n" -Bom -Crlf
        Add-Text $z 'legacy/sjis.jsp' "<%@ page contentType=`"text/html; charset=Windows-31J`" pageEncoding=`"Windows-31J`" %>`n<p>日本語（CP932）①</p>`n" -Encoding ([Text.Encoding]::GetEncoding(932)) -Crlf
        Add-Text $z 'view/a.jsp' "$Page`n<p>view の a</p>`n"
        Add-Text $z 'admin/a.jsp' "$Page`n<p>admin の a</p>`n<p>別の階層</p>`n"
        Add-Text $z 'view/A.jsp' "$Page`n<p>大文字の A（Windows では同じ名前になる）</p>`n<p>2 行目</p>`n"
        Add-Text $z 'WEB-INF/jsp/hidden.jsp' "$Page`n<p>WEB-INF 配下</p>`n"
        Add-Text $z 'doc/page.jspx' "<?xml version=`"1.0`" encoding=`"UTF-8`"?>`n<jsp:root xmlns:jsp=`"http://java.sun.com/JSP/Page`" version=`"2.0`"><jsp:directive.page contentType=`"text/html; charset=UTF-8`"/>`n<jsp:directive.include file=`"/WEB-INF/inc/part.jspf`"/><p>JSPX</p></jsp:root>`n"
        Add-Text $z 'named/entry.page' "<%@ page contentType=`"text/plain; charset=UTF-8`" pageEncoding=`"UTF-8`" %>jsp-file`n"
        Add-Text $z 'extra/report.mapped' "<%@ page contentType=`"text/plain; charset=UTF-8`" %>拡張子の追加マッピング`n"

        # --- 取込 ---
        Add-Text $z 'WEB-INF/inc/part.jspf' "<span>part</span>`n"
        Add-Text $z 'WEB-INF/inc/prelude.jspf' "<%@ page pageEncoding=`"UTF-8`" %><header>prelude</header>`n"
        Add-Text $z 'WEB-INF/inc/coda.jspf' "<%@ page pageEncoding=`"UTF-8`" %><footer>coda</footer>`n"
        Add-Text $z 'prelude/page.jsp' "$Page`n<p>prelude と coda が付くページ</p>`n"
        Add-Text $z 'WEB-INF/inc/big.jspf' ("<%@ page pageEncoding=`"UTF-8`" %>`n<%@ include file=`"part.jspf`" %>`n" + (Get-Lines 6600 '断片'))
        Add-Text $z 'include/small-parent.jsp' "$Page`n<%-- <%@ include file=`"comment.jspf`" %> --%>`n<%@ include file=`"/WEB-INF/inc/big.jspf`" %>`n"
        Add-Text $z 'include/dynamic.jsp' "$Page`n<jsp:include page=`"child.jsp`"><jsp:param name=`"p`" value=`"1`"/></jsp:include>`n<jsp:include page='<%= request.getParameter(`"next`") %>'/>`n<jsp:include page=`"/include/small-parent.jsp?x=1`"/>`n<% if (request.getParameter(`"f`") != null) { %><jsp:forward page=`"/index.jsp`"/><% } %>`n"
        Add-Text $z 'include/child.jsp' "$Page`n<p>子</p>`n"
        Add-Text $z 'include/fragment-only.jsp' "<p><%= title %></p>`n"
        Add-Text $z 'include/uses-fragment.jsp' "$Page`n<% String title = `"題名`"; %>`n<%@ include file=`"fragment-only.jsp`" %>`n"

        # --- タグ・JSTL・内部クラス ---
        Add-Text $z 'WEB-INF/tags/box.tag' "<%@ tag pageEncoding=`"UTF-8`" %><%@ attribute name=`"title`" required=`"true`" %>`n<div><h1>`${title}</h1><jsp:doBody/></div>`n"
        Add-Text $z 'WEB-INF/tags/wide.tag' ("<%@ tag pageEncoding=`"UTF-8`" %>`n" + (Get-Lines 7700 'タグ'))
        Add-Text $z 'WEB-INF/tags/xml.tagx' "<?xml version=`"1.0`" encoding=`"UTF-8`"?>`n<jsp:root xmlns:jsp=`"http://java.sun.com/JSP/Page`" version=`"2.0`"><jsp:directive.attribute name=`"v`"/><p>`${v}</p></jsp:root>`n"
        Add-Text $z 'tag/tagx.jsp' "$Page$Tags`n<t:xml v=`"値`"/>`n"
        Add-Text $z 'WEB-INF/tags/unused.tag' "<%@ tag pageEncoding=`"UTF-8`" %><p>どこからも使われない</p>`n"
        Add-Text $z 'WEB-INF/tags/broken.tag' "<%@ tag pageEncoding=`"UTF-8`" %><% int x = `"文字列`"; %>`n"
        Add-Text $z 'WEB-INF/tags/too-long.tag' ("<%@ tag pageEncoding=`"UTF-8`" %>`n" + (Get-Lines 9600 'タグ'))
        Add-Text $z 'tag/jstl.jsp' "$Page$Core`n<c:forEach var=`"i`" items=`"`${paramValues.a}`"><c:out value=`"`${i}`"/></c:forEach>`n<c:choose><c:when test=`"`${empty param.a}`">空</c:when><c:otherwise>あり</c:otherwise></c:choose>`n"
        Add-Text $z 'tag/tagfile.jsp' "$Page$Tags$Test`n<t:box title=`"題`">本文</t:box>`n<x:panel title=`"JAR のタグ`"><b>panel</b></x:panel>`n<x:hello who=`"太郎`"/>`n"
        Add-Text $z 'tag/scripting-var.jsp' "$Page$Test`n<x:var name=`"v1`"><%= v1.length() %></x:var>`n<jsp:useBean id=`"item`" class=`"test.beans.Item`" scope=`"request`"/><jsp:setProperty name=`"item`" property=`"name`" param=`"n`"/><jsp:getProperty name=`"item`" property=`"name`"/>`n"
        Add-Text $z 'tag/wide.jsp' "$Page$Tags`n<t:wide/>`n"
        Add-Text $z 'inner/fragment.jsp' ("$Page$Test`n<x:hello who=`"a`"><jsp:body>`n" + (Get-Lines 7700 '断片クラス') + "</jsp:body></x:hello>`n")

        # --- 最大が _jspService 以外 ---
        Add-Text $z 'max/helper-method.jsp' ("$Page$Core`n<c:if test=`"`${param.a eq 'b'}`">`n" + (Get-Lines 7600 '補助') + "</c:if>`n")
        Add-Text $z 'max/declaration.jsp' ("$Page`n<%! int big(int i) {`n" + (Get-Repeat "i++; i++; i++; i++; i++; i++; i++; i++; i++; i++;`n" 1800) + "return i; } %>`n<%= big(1) %>`n")

        $same = Get-Repeat "i++; i++; i++; i++; i++; i++; i++; i++; i++; i++;`n" 60
        Add-Text $z 'max/ties.jsp' "$Page`n<%! int t1(int i) {`n${same}return i; }`nint t2(int i) {`n${same}return i; } %>`n<%= t1(1) + t2(2) %>`n"

        # --- 原本や class 全体が大きいだけの例 ---
        Add-Text $z 'size/big-source.jsp' ("$Page`n<%--`n" + (Get-Repeat "この行はコメントなので命令にならない 0123456789`n" 1500) + "--%>`n<p>小さい</p>`n")
        $decl = New-Object Text.StringBuilder
        [void]$decl.Append("<%! int m0(int i) {`n").Append((Get-Repeat "i++; i++; i++; i++; i++; i++; i++; i++; i++; i++;`n" 800)).Append("return i; }`n")
        for ($k = 1; $k -le 16; $k++) { [void]$decl.Append("int m$k(int i) {`n").Append((Get-Repeat "i++; i++; i++; i++; i++; i++; i++; i++; i++; i++;`n" 170)).Append("return i; }`n") }
        Add-Text $z 'size/big-class.jsp' ("$Page`n" + $decl.ToString() + "%>`n<%= m0(1) %>`n")

        # --- 上限の付近 ---
        Add-Text $z 'limit/near-95.jsp' ("$Page`n" + (Get-Lines 7950))
        Add-Text $z 'limit/over.jsp' ("$Page`n" + (Get-Lines 8400))
        Add-Text $z 'limit/new-over.jsp' ("$Page$Core`n" + (Get-IfTags 400))
        Add-Text $z 'limit/new-danger.jsp' ("$Page$Core`n" + (Get-Lines 7450) + (Get-IfTags 14))
        Add-Text $z 'limit/jump.jsp' ("$Page$Core`n" + (Get-IfTags 282))
        Add-Text $z 'limit/string-constant.jsp' ("$Page`n<%! static final String S = `"" + (Get-Repeat 'a' 70000) + "`"; %>`n<%= S.length() %>`n")
        $init = New-Object Text.StringBuilder
        for ($k = 0; $k -lt 12000; $k++) { [void]$init.Append($k + 1000).Append(','); if ($k % 20 -eq 19) { [void]$init.Append("`n") } }
        Add-Text $z 'limit/clinit.jsp' ("$Page`n<%! static int[] TABLE = {`n" + $init.ToString() + "0}; %>`n<%= TABLE.length %>`n")

        # --- エラー ---
        Add-Text $z 'error/syntax.jsp' "$Page`n<p>1 行目</p>`n<% int y = ; %>`n"
        Add-Text $z 'error/missing-class.jsp' "<%@ page import=`"com.example.missing.Service`" %>$Page`n<%= new Service().toString() %>`n"
        Add-Text $z 'error/missing-taglib.jsp' "$Page<%@ taglib prefix=`"m`" uri=`"urn:no-such-library`" %>`n<m:x/>`n"
        Add-Text $z 'error/missing-include.jsp' "$Page`n<%@ include file=`"no-such.jspf`" %>`n"
        Add-Text $z 'error/recursive.jsp' "$Page`n<%@ include file=`"recursive.jsp`" %>`n"
        Add-Text $z 'error/encoding.jsp' "<%@ page contentType=`"text/html; charset=UTF-8`" pageEncoding=`"Shift_JIS`" %>`n<p>宣言と web.xml が違う</p>`n"
        Add-Text $z 'error/uses-broken-tag.jsp' "$Page$Tags`n<t:broken/>`n"
        Add-Text $z 'error/uses-broken-tag-2.jsp' "$Page$Tags`n<p>2 件目</p><t:broken/>`n"
        Add-Text $z 'error/uses-long-tag.jsp' "$Page$Tags`n<t:too-long/>`n"
        Add-Text $z 'css/site.css' "body { color: #000 }`n"
        Add-Bytes $z 'img/dot.png' ([byte[]](0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A))
    }
}

function New-StepsWar([string]$Path) {
    New-Zip $Path {
        param($z)
        Add-Text $z 'WEB-INF/web.xml' '<web-app xmlns="https://jakarta.ee/xml/ns/jakartaee" version="6.0"/>'
        # 3 bytes の命令（iinc）と 2 bytes の命令の組合せで、どの長さでも作れるようにする
        foreach ($n in 60, 70, 80, 85, 90, 95, 97, 98, 99, 100, 101, 105, 120) {
            Add-Text $z ('step/lines-{0:D3}.jsp' -f $n) ("$Page`n" + (Get-Lines ([int](8160 * $n / 100))))
        }
        foreach ($n in 100, 200, 240, 260, 270, 275, 280, 285, 290, 300, 400, 430, 450, 460, 470) {
            Add-Text $z ('step/iftags-{0:D3}.jsp' -f $n) ("$Page$Core`n" + (Get-IfTags $n))
        }
        Add-Text $z 'after-all.jsp' "$Page`n<p>超過したページの後も処理が続くことの確認</p>`n"
    }
}

function New-HostileWar([string]$Path) {
    New-Zip $Path {
        param($z)
        Add-Text $z 'ok.jsp' "$Page`n<p>正常</p>`n"
        Add-Text $z '../outside.jsp' "$Page`noutside`n"
        Add-Text $z '/absolute.jsp' "$Page`nabsolute`n"
        Add-Text $z 'C:/drive.jsp' "$Page`ndrive`n"
        Add-Text $z 'back\slash.jsp' "$Page`nbackslash`n"
        Add-Text $z 'dup.jsp' "$Page`n<p>先</p>`n"
        Add-Text $z 'dup.jsp' "$Page`n<p>後（使われない）</p>`n<p>2</p>`n"
        Add-Text $z 'con.jsp' "$Page`n<p>Windows の予約名</p>`n"
        Add-Text $z 'dir/Case.jsp' "$Page`n<p>Case</p>`n"
        Add-Text $z 'dir/case.jsp' "$Page`n<p>case</p>`n<p>2</p>`n"
        Add-Text $z ('long/' + ('d' * 120) + '/' + ('e' * 120) + '/page.jsp') "$Page`n<p>長いパス</p>`n"
        Add-Text $z 'tail./x.jsp' "$Page`n<p>末尾がドットのフォルダー</p>`n"
        Add-Text $z 'xxe.jspx' "<?xml version=`"1.0`"?>`n<!DOCTYPE r [<!ENTITY e SYSTEM `"file:///c:/windows/win.ini`">]>`n<r xmlns:jsp=`"http://java.sun.com/JSP/Page`"><jsp:directive.page contentType=`"text/plain`"/>&e;</r>`n"
        Add-Bytes $z 'WEB-INF/lib/broken.jar' ([byte[]](1, 2, 3, 4))
    }
}

function New-TrapWar([string]$Path, [string]$Tag) {
    New-Zip $Path {
        param($z)
        Add-Text $z 'WEB-INF/web.xml' '<web-app xmlns="https://jakarta.ee/xml/ns/jakartaee" version="6.0"/>'
        Add-Bytes $z 'WEB-INF/lib/test-tags.jar' (New-TagJar)
        foreach ($i in 1..6) { Add-Text $z "p$i.jsp" "$Page`n<p>$i</p>`n" }
        Add-Text $z 'p3-trap.jsp' "$Page$Test`n<x:$Tag/>`n"
    }
}

foreach ($n in $Name) {
    $file = Join-Path $OutDir "$n.war"
    switch ($n) {
        'main' { New-MainWar $file }
        'steps' { New-StepsWar $file }
        'empty' { New-Zip $file { param($z) Add-Text $z 'index.html' '<html></html>'; Add-Text $z 'WEB-INF/web.xml' '<web-app/>' } }
        'broken' {
            New-Zip $file { param($z) Add-Text $z 'a.jsp' "$Page`n<p>a</p>`n"; Add-Text $z 'b.jsp' "$Page`n<p>b</p>`n" }
            $b = [IO.File]::ReadAllBytes($file)
            [IO.File]::WriteAllBytes($file, [byte[]]$b[0..([int]($b.Length * 0.6))])
        }
        'hostile' { New-HostileWar $file }
        'ear' { New-Zip $file { param($z) Add-Text $z 'META-INF/application.xml' '<application/>'; Add-Bytes $z 'web.war' ([byte[]](80, 75, 5, 6) + (New-Object byte[] 18)) } }
        'container' {
            New-Zip $file {
                param($z)
                Add-Text $z 'WEB-INF/web.xml' '<web-app xmlns="https://jakarta.ee/xml/ns/jakartaee" version="6.0"><servlet><servlet-name>top</servlet-name><jsp-file>/both.jsp</jsp-file></servlet><servlet-mapping><servlet-name>top</servlet-name><url-pattern>/top</url-pattern></servlet-mapping></web-app>'
                Add-Text $z 'WEB-INF/jboss-web.xml' '<jboss-web xmlns="urn:jboss:jbossweb"><servlet-container>special</servlet-container></jboss-web>'
                Add-Text $z 'a.jsp' "$Page`n<p>a</p>`n"
                Add-Text $z 'both.jsp' "$Page`n<p>a</p>`n"
            }
        }
        'hang' { New-TrapWar $file 'sleep' }
        'halt' { New-TrapWar $file 'halt' }
        default { throw "不明な種類: $n" }
    }
    $file
}
