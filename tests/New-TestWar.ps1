<#
.SYNOPSIS
    試験用の WAR を作る。何度実行しても同じ中身になる。
.DESCRIPTION
    タグを使う場合は、先に tests\Build-Fixtures.ps1 を実行しておく。
      main.war      文字コード・取込・タグ・内部クラス・上限付近・各種エラーをまとめた WAR
      patterns.war  スクリプトレット・JSTL・タグの書き方をいろいろ混ぜた WAR（憶測モードの誤差を測る）
      steps.war     反復出力を段階的に増やし、上限の手前から超過までを並べた WAR
      deep.war      長い else if と文字列の連結、設定の違う 2 つの経路から使う共有タグを含む WAR
      empty.war     JSP がない WAR
      broken.war    途中で切れた WAR
      hostile.war   展開先の外を指すパス・重複・予約名・大小文字違いを含む WAR
      ear.war       中に WAR が入った EAR（誤って選んだ場合の試験用）
      container.war jboss-web.xml で servlet-container を指定した WAR（jsp-file と *.jsp の両方から届くページを含む）
      hang.war      コンパイル中に応答しなくなる JSP を含む WAR
      mappings.war  jsp-file で指定した断片と、追加拡張子・コメント内の文字コード指定
      halt.war      コンパイル中に JVM を終了させる JSP を含む WAR
.EXAMPLE
    powershell.exe -NoProfile -File tests\New-TestWar.ps1 -OutDir C:\work\wars
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$OutDir,
    [string[]]$Name = @('main', 'patterns', 'steps', 'empty', 'broken', 'hostile', 'ear', 'container', 'mappings', 'hang', 'halt')
)
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

if (@($Name | Where-Object { $_ -in 'main', 'halt', 'hang' }).Count) {
    $fixtureJar = Join-Path (Split-Path -Parent $PSScriptRoot) 'build\cache\fixtures\test-classes.jar'
    if (-not (Test-Path -LiteralPath $fixtureJar)) { throw '先に tests\Build-Fixtures.ps1 -JdkHome <JDK> を実行してください。' }
    $fixtures = [IO.File]::ReadAllBytes($fixtureJar)
}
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

function New-PatternsWar([string]$Path) {
    # 憶測モードの誤差を測るための、いろいろな書き方の JSP。big は決まった順に 9 種類の部品を並べる
    New-Zip $Path {
        param($z)
        Add-Text $z 'WEB-INF/web.xml' '<web-app xmlns="https://jakarta.ee/xml/ns/jakartaee" version="6.0"/>'
        Add-Text $z 'WEB-INF/tags/ui/panel.tag' @'
<%@ tag pageEncoding="UTF-8" body-content="scriptless" dynamic-attributes="rest" %><%@ taglib prefix="c" uri="jakarta.tags.core" %>
<%@ attribute name="title" required="true" %><%@ attribute name="level" type="java.lang.Integer" %><%@ attribute name="foot" fragment="true" %>
<%@ variable name-given="inner" scope="NESTED" %><%@ variable name-given="done" scope="AT_END" %>
<div class="p${level}"><h2>${title}</h2><c:set var="inner" value="x"/><jsp:doBody/><c:if test="${not empty foot}"><jsp:invoke fragment="foot"/></c:if></div>
<c:forEach items="${rest}" var="e">${e.key}=${e.value}</c:forEach><c:set var="done" value="1"/>
'@
        Add-Text $z 'WEB-INF/tags/ui/row.tag' @'
<%@ tag pageEncoding="UTF-8" import="java.util.*" %><%@ attribute name="items" type="java.util.List" rtexprvalue="true" %><%@ attribute name="css" %>
<% if (items != null) { for (Object o : items) { String s = String.valueOf(o); %><tr class="<%= css %>"><td><%= s %></td></tr><% } } %>
'@
        Add-Text $z 'scriptlet.jsp' @'
<%@ page contentType="text/html; charset=UTF-8" pageEncoding="UTF-8" import="java.util.*,java.text.*,java.io.*" %>
<%!
  private static final String[] COLS = {"id","name","age"};
  private static final Map<String,Integer> M = new HashMap<String,Integer>();
  static { M.put("a", 1); M.put("b", 2); }
  private String esc(String s) { if (s == null) return ""; StringBuilder b = new StringBuilder(); for (int i = 0; i < s.length(); i++) { char c = s.charAt(i); switch (c) { case '<': b.append("&lt;"); break; case '>': b.append("&gt;"); break; case '&': b.append("&amp;"); break; case '"': b.append("&quot;"); break; default: b.append(c); } } return b.toString(); }
  int calc(int a, int b) throws IOException { try { return a / b; } catch (ArithmeticException e) { log("calc" + e.getMessage()); return 0; } finally { log("end"); } }
  synchronized long sum(long[] v) { long t = 0; for (long x : v) t += x; synchronized (this) { t++; } return t; }
%>
<%
  String mode = request.getParameter("mode");
  int page1 = 0; int unused = 5; String u2 = request.getParameter("x"); long big = 100000L; double rate = 0.5; float f = 1.5f; boolean flag = false;
  try { page1 = Integer.parseInt(request.getParameter("page")); } catch (NumberFormatException e) { page1 = 1; } 
  SimpleDateFormat df = new SimpleDateFormat("yyyy/MM/dd");
  List<Map<String,Object>> rows = (List<Map<String,Object>>) request.getAttribute("rows");
  if (rows == null) { rows = new ArrayList<Map<String,Object>>(); }
  if ("edit".equals(mode)) { flag = true; } else if ("view".equals(mode) || mode == null) { flag = false; } else { flag = !flag; }
  switch (page1) { case 1: rate = 1; break; case 2: rate = 2; break; case 10: rate = 3; break; default: rate = 0; }
  switch (page1) { case 1: case 100: case 5000: big++; }
  String kind = mode == null ? "none" : mode; 
  switch (kind) { case "a": big = 1; break; case "b": big = 2; break; case "Aa": case "BB": big = 3; break; default: big = 4; }
  int i = 0; while (i < 10) { i++; if (i == 5) continue; if (i == 8) break; } do { i--; } while (i > 0);
  for (Iterator<Map<String,Object>> it = rows.iterator(); it.hasNext();) { Map<String,Object> r = it.next(); 
%>
<tr><td><%= r.get("id") %></td><td><%= esc((String) r.get("name")) %></td><td><%= df.format(new Date()) %></td><td><%= page1 * 10 + i %></td><td><%= "a" + r.size() + "b" %></td></tr>
<% } %>
<% for (int k = 0; k < COLS.length; k++) { %><th><%= COLS[k] %></th><% } %>
<% Runnable run = () -> System.out.println("x"); run.run(); Collections.sort(new ArrayList<String>(), new Comparator<String>() { public int compare(String a, String b) { return a.compareTo(b); } }); %>
<%= flag ? "yes" : "no" %><%= big %><%= rate %><%= f %><%= 'c' %><%= calc(1, 2) %>
<% String msg = "count=" + rows.size() + ", page=" + page1; msg += "x" + i; out.println(msg + "" + 1 + 'c' + 1.0 + null + true); int[] a = {1,2,3}; a[0] += 2; a[1]++; Integer box = i; int un = box; long l2 = un; box++; Object o = flag ? (Object) "s" : Integer.valueOf(1); if (o instanceof String && ((String) o).length() > 0) { %>S<% } %>
<% try { new FileInputStream("x").close(); } catch (FileNotFoundException e) { out.print(e); } catch (IOException e) { throw new RuntimeException("io" + e, e); } finally { out.flush(); } %>
<% try (StringReader sr = new StringReader("a")) { out.print(sr.read()); } %>
<% final int c1 = 3; int c2 = c1 + 4; out.print(c2); int x = 1 << 3 | 2 & 5 ^ 1; x = ~x; x = -x; x >>>= 1; out.print(x > 3 ? x : 0); boolean z = x > 1 && !(flag || rate < 2.0); out.print(z); %>
'@
        Add-Text $z 'jstl.jsp' @'
<%@ page contentType="text/html; charset=UTF-8" pageEncoding="UTF-8" %>
<%@ taglib prefix="c" uri="jakarta.tags.core" %><%@ taglib prefix="fmt" uri="jakarta.tags.fmt" %><%@ taglib prefix="fn" uri="http://java.sun.com/jsp/jstl/functions" %>
<c:set var="a" value="1"/><c:set var="b" scope="request">body text ${a}</c:set>
<c:if test="${a == 1}"><p>one</p><c:if test="${b eq 'x'}">nest<c:out value="${a}" default="d" escapeXml="false"/></c:if></c:if>
<c:choose><c:when test="${a > 1}">w1</c:when><c:when test="${a lt 1}">w2 <c:out value="${b}"/></c:when><c:otherwise>o</c:otherwise></c:choose>
<c:forEach var="i" begin="1" end="10" step="2" varStatus="s"><li class="${s.index % 2 == 0 ? 'e' : 'o'}">${i} ${s.count}<c:forEach items="${i.list}" var="j">${j.name}<c:if test="${s.last}">,</c:if></c:forEach></li></c:forEach>
<c:forTokens items="a,b" delims="," var="t">${t}</c:forTokens><c:url value="/x" var="u"><c:param name="p" value="${a}"/></c:url><a href="${u}">l</a>
<c:remove var="a"/><c:catch var="ex">z</c:catch><c:import url="/x.html"/><c:redirect url="/y"/>
<fmt:setLocale value="ja_JP"/><fmt:setBundle basename="m"/><fmt:message key="k"><fmt:param value="${b}"/></fmt:message><fmt:formatNumber value="${n}" pattern="#,##0" type="number" maxFractionDigits="2"/><fmt:formatDate value="${d}" pattern="yyyy/MM/dd"/><fmt:parseDate value="2020" pattern="yyyy" var="pd"/>
${fn:length(list)} ${fn:escapeXml(param.q)} ${fn:substring(b, 0, 3)} \${raw} \#{x}
<%@ include file="sub/inc.jspf" %>
<jsp:include page="sub/inc2.jsp"><jsp:param name="a" value="1"/><jsp:param name="b" value="${b}"/></jsp:include><jsp:include page="<%= \"sub/\" + 1 %>" flush="true"/>
'@
        Add-Text $z 'sub/inc.jspf' '<p>${param.a} <%= request.getContextPath() %></p>'
        Add-Text $z 'sub/inc2.jsp' ($Page.Replace(' %>', ' session="false" buffer="16kb" %>') + "`n<p>2</p>`n")
        Add-Text $z 'err.jsp' ($Page.Replace(' %>', ' isErrorPage="true" %>') + "`n<%= exception.getMessage() %><% if (session.isNew()) { %>new<% } %>`n")
        Add-Text $z 'tags.jsp' @'
<%@ page contentType="text/html; charset=UTF-8" pageEncoding="UTF-8" %>
<%@ taglib prefix="ui" tagdir="/WEB-INF/tags/ui" %><%@ taglib prefix="c" uri="jakarta.tags.core" %>
<ui:panel title="T" level="2" data-x="1" data-y="${v}"><jsp:attribute name="foot">f ${title}</jsp:attribute><jsp:body>in ${inner}<c:if test="${v}">q</c:if></jsp:body></ui:panel>${done}
<ui:panel title="${t}">simple</ui:panel><ui:row items="${rows}" css="k"/><ui:row items="<%= new java.util.ArrayList() %>"/>
<c:forEach items="${l}" var="r"><ui:panel title="${r}"><c:out value="${r}"/></ui:panel></c:forEach>
'@
        Add-Text $z 'doc.jspx' @'
<?xml version="1.0" encoding="UTF-8"?>
<html xmlns="http://www.w3.org/1999/xhtml" xmlns:jsp="http://java.sun.com/JSP/Page" xmlns:c="jakarta.tags.core">
<jsp:directive.page contentType="text/html; charset=UTF-8" import="java.util.*"/><jsp:declaration>int n = 1;</jsp:declaration>
<head><title>${t}</title></head><body class="b" id="${id}"><jsp:scriptlet>for (int i = 0; i &lt; 3; i++) {</jsp:scriptlet><p><jsp:expression>i + n</jsp:expression></p><jsp:scriptlet>}</jsp:scriptlet>
<c:if test="${x &gt; 1}"><br/>x</c:if><c:forEach items="${l}" var="e"><td align="r">${e}</td></c:forEach><jsp:text><![CDATA[<raw> ${v}]]></jsp:text></body></html>
'@
        $parts = @(
            '<tr class="r{0}"><td>項目{0}</td><td><c:out value="${{f.a{0}}}"/></td></tr>',
            '<input type="text" name="f{0}" value="${{f.n{0}}}" size="10"/>',
            '<c:if test="${{f.b{0} == ''1''}}"><span>選択{0}</span><c:out value="${{x}}"/></c:if>',
            '<c:choose><c:when test="${{s{0}}}">A</c:when><c:otherwise>B{0}</c:otherwise></c:choose>',
            '<c:forEach var="o{0}" items="${{l{0}}}"><option value="${{o{0}.id}}">${{o{0}.name}}</option></c:forEach>',
            '<fmt:formatNumber value="${{n{0}}}" pattern="#,##0"/>',
            '<% if ("{0}".equals(mode)) {{ total += {0}; %><b>x</b><% }} else {{ %><i><%= "n" + total %></i><% }} %>',
            '<% for (int i{0} = 0; i{0} < 3; i{0}++) {{ String v = request.getParameter("p" + i{0}); if (v != null) {{ %><td><%= v %></td><% }} }} %>',
            '<% try {{ total += Integer.parseInt(mode); }} catch (NumberFormatException e{0}) {{ total = 0; }} %>')
        foreach ($count in 60, 250, 500) {
            $b = New-Object System.Text.StringBuilder("$Page`n$Core<%@ taglib prefix=`"fmt`" uri=`"http://java.sun.com/jsp/jstl/fmt`" %>`n<% String mode = request.getParameter(`"m`"); int total = 0; %>`n")
            for ($i = 0; $i -lt $count; $i++) { [void]$b.Append(($parts[($i * 7 + [int][Math]::Floor($i / 9)) % 9] -f $i)).Append("`n") }
            Add-Text $z "big$count.jsp" $b.ToString()
        }
    }
}

foreach ($n in $Name) {
    $file = Join-Path $OutDir "$n.war"
    switch ($n) {
        'main' { New-MainWar $file }
        'patterns' { New-PatternsWar $file }
        'steps' { New-StepsWar $file }
        'deep' {
            New-Zip $file {
                param($z)
                Add-Text $z 'WEB-INF/web.xml' '<web-app xmlns="https://jakarta.ee/xml/ns/jakartaee" version="6.0"><servlet><servlet-name>direct</servlet-name><jsp-file>/direct.jspf</jsp-file></servlet><servlet-mapping><servlet-name>direct</servlet-name><url-pattern>/direct</url-pattern></servlet-mapping></web-app>'
                $b = New-Object Text.StringBuilder; $s = New-Object Text.StringBuilder
                foreach ($i in 1..900) { [void]$b.Append("else if (x == $i) { r = `"$i`"; }`n"); [void]$s.Append("`n + `"x$i`" + a") }
                Add-Text $z 'else-if.jsp' "$Page`n<% int x = request.getContentLength(); String r = `"`"; if (x == 0) { r = `"0`"; }`n$b%><%= r %>`n"
                Add-Text $z 'concat.jsp' "$Page`n<% String a = request.getMethod(); String s = a$s; %><%= s %>`n"
                Add-Text $z 'WEB-INF/tags/long.tag' ("<%@ tag pageEncoding=`"UTF-8`" %>`n" + (Get-Lines 9600))
                Add-Text $z 'normal.jsp' "$Page`n$Tags`n<t:long/>`n"
                Add-Text $z 'direct.jspf' "$Page`n$Tags`n<t:long/>`n"
            }
        }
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
        'mappings' {
            New-Zip $file {
                param($z)
                Add-Text $z 'WEB-INF/web.xml' @'
<web-app xmlns="https://jakarta.ee/xml/ns/jakartaee" version="6.0">
  <servlet><servlet-name>fragment</servlet-name><jsp-file>/entry.jspf</jsp-file></servlet>
  <servlet><servlet-name>print</servlet-name><jsp-file>/print.pdf</jsp-file></servlet>
  <servlet-mapping><servlet-name>fragment</servlet-name><url-pattern>/entry</url-pattern></servlet-mapping>
  <servlet-mapping><servlet-name>print</servlet-name><url-pattern>/print</url-pattern></servlet-mapping>
  <jsp-config>
    <jsp-property-group><url-pattern>/xml.mapped</url-pattern><page-encoding>ISO-8859-1</page-encoding><is-xml>true</is-xml></jsp-property-group>
    <jsp-property-group><url-pattern>*.mapped</url-pattern><page-encoding>UTF-8</page-encoding></jsp-property-group>
  </jsp-config>
</web-app>
'@
                $stream = New-Object IO.MemoryStream
                $jar = New-Object IO.Compression.ZipArchive($stream, 'Create', $true)
                try {
                    Add-Text $jar 'META-INF/resources/lib/jar.mapped' "$Page`n<%@ include file='/part.jspf' %>"
                    Add-Text $jar 'META-INF/resources/entry.jspf' "<%@ include file='hidden.jspf' %>"
                } finally { $jar.Dispose() }
                Add-Bytes $z 'WEB-INF/lib/pages.jar' $stream.ToArray()
                $stream.Dispose()
                Add-Text $z 'entry.jspf' "$Page`n<p>単独ページ</p>"
                Add-Text $z 'index.mapped' "<%-- <%@ page pageEncoding='Shift_JIS' %> --%>`n$Page`n<%@ include file='part.jspf' %>"
                Add-Text $z 'part.jspf' "$Page`n<p>断片</p>"
                Add-Text $z 'print.pdf' "$Page`n<p>帳票の出力用 JSP</p>"
                Add-Text $z 'xml.mapped' @'
<jsp:root xmlns:jsp="http://java.sun.com/JSP/Page" version="2.0">
  <!-- <jsp:directive.page pageEncoding="Shift_JIS"/> -->
  <jsp:directive.page pageEncoding="ISO-8859-1"/>
  <jsp:text>XML</jsp:text>
</jsp:root>
'@
                Add-Text $z 'WEB-INF/tags/implicit.tld' '<taglib xmlns="https://jakarta.ee/xml/ns/jakartaee" version="3.1"><tlib-version>1.0</tlib-version><short-name>t</short-name></taglib>'
                Add-Text $z 'WEB-INF/tags/label.tag' '<span>label</span>'
                foreach ($i in 1..4) { Add-Text $z "use-$i.jsp" "$Page`n$Tags`n<t:label/><t:label/>" }
            }
        }
        'hang' { New-TrapWar $file 'sleep' }
        'halt' { New-TrapWar $file 'halt' }
        default { throw "不明な種類: $n" }
    }
    $file
}
