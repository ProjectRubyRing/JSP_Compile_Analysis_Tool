# 検証結果

合格 298、不合格 0、未実施 0（21 組）。

## 実行環境

| 項目 | 内容 |
|---|---|
| OS | Microsoft Windows 11 Home 10.0.26300（64 ビット） |
| PowerShell | Desktop 5.1.26100.10248、CLR 4.0.30319.42000 |
| JDK | Eclipse Adoptium 21.0.13.1+2-LTS |
| Excel | 16.0.20817.20000（x64） |
| EAP 8.1.0 | 今回はなし（Product と Live の組は、下の表の実行日時に、製品がある環境で行った結果） |
| EAP 8.1.9 | 今回はなし（Product と Live の組は、下の表の実行日時に、製品がある環境で行った結果） |

製品は、Red Hat の公開 Maven リポジトリから検証用に組み立てたものを使いました。配布物には含みません。

## 組ごとの結果

| 組 | 内容 | 合格 | 不合格 | 未実施 | 実行日時 |
|---|---|---:|---:|---:|---|
| Unit | 単体: class の読取り、判定境界、診断の分類、比較（D・E）、同梱 JAR の復元 | 90 | 0 | 0 | 2026-12-29 03:59:57 |
| Public | 公開版だけでの実コンパイル（A・C・D・E・G） | 73 | 0 | 0 | 2026-12-29 03:50:52 |
| Passive-NoJdk | JDK なし・コンパイルを許可しない場合（A） | 7 | 0 | 0 | 2026-12-29 03:50:46 |
| Passive-Input | 壊れた WAR、JSP なし、危険なパス、servlet-container の選択（C・F） | 16 | 0 | 0 | 2026-12-29 03:51:31 |
| Passive-Output | 出力先・指定の誤り・同時実行・しきい値（F） | 6 | 0 | 0 | 2026-12-29 03:51:22 |
| Existing-Provenance | 既存 class・ログの取込と出所の確認 | 13 | 0 | 0 | 2026-12-29 03:51:41 |
| Existing-Damaged | 欠け・破損・重複、WAR 内の事前コンパイル済み class（F） | 4 | 0 | 0 | 2026-12-29 03:51:51 |
| Existing-Mapping | SMAP がない class の対応付け | 3 | 0 | 0 | 2026-12-29 03:51:47 |
| Trap-Stuck | 応答しない JSP・JVM を落とす JSP（F） | 4 | 0 | 0 | 2026-12-29 03:50:44 |
| Trap-Cancel | 中止と再実行（F） | 4 | 0 | 0 | 2026-12-29 03:50:21 |
| Product-Both | 製品 8.1.0 と 8.1.9（B・E・G） | 13 | 0 | 0 | 2026-12-28 23:50:34 |
| Product-Single | 片方の製品だけ（B・E） | 7 | 0 | 0 | 2026-12-28 23:47:23 |
| Product-Wrong | 指定誤り・逆指定・同じホーム・別版の混入・古い生成物（B） | 7 | 0 | 0 | 2026-12-28 23:48:18 |
| Live-810 | 稼働中の EAP 8.1.0 が生成した class との照合（B） | 4 | 0 | 0 | 2026-12-28 23:49:38 |
| Live-819 | 稼働中の EAP 8.1.9 が生成した class との照合（B） | 4 | 0 | 0 | 2026-12-28 23:49:38 |
| LiveCustom-810 | 同、JSP 設定を変えた EAP 8.1.0（B） | 4 | 0 | 0 | 2026-12-28 23:49:38 |
| LiveCustom-819 | 同、JSP 設定を変えた EAP 8.1.9（B） | 4 | 0 | 0 | 2026-12-28 23:49:38 |
| Bat | 起動用 BAT: 特殊文字を含むパス、終了コード、実行ポリシーの案内（G） | 9 | 0 | 0 | 2026-12-29 03:51:36 |
| Zip | 配布 ZIP だけでの動作（A・G） | 8 | 0 | 0 | 2026-12-29 04:00:22 |
| Gui | BAT のダブルクリックと画面（F・G） | 8 | 0 | 0 | 2026-12-29 03:56:29 |
| Excel | Excel 実機での表示・印刷・修復の確認（G） | 10 | 0 | 0 | 2026-12-29 03:52:37 |

## Unit

| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |
|---|---|---|---|---|---|
| D-1 | code_length 1 の読取りと判定 | 1/通常 | 1/通常 | 合格 | ClassBuilder が生成した class |
| D-52427 | code_length 52427 の読取りと判定 | 52427/通常 | 52427/通常 | 合格 | ClassBuilder が生成した class |
| D-52428 | code_length 52428 の読取りと判定 | 52428/注意 | 52428/注意 | 合格 | ClassBuilder が生成した class |
| D-58981 | code_length 58981 の読取りと判定 | 58981/注意 | 58981/注意 | 合格 | ClassBuilder が生成した class |
| D-58982 | code_length 58982 の読取りと判定 | 58982/警告 | 58982/警告 | 合格 | ClassBuilder が生成した class |
| D-62258 | code_length 62258 の読取りと判定 | 62258/警告 | 62258/警告 | 合格 | ClassBuilder が生成した class |
| D-62259 | code_length 62259 の読取りと判定 | 62259/危険 | 62259/危険 | 合格 | ClassBuilder が生成した class |
| D-65534 | code_length 65534 の読取りと判定 | 65534/危険 | 65534/危険 | 合格 | ClassBuilder が生成した class |
| D-65535 | code_length 65535 の読取りと判定 | 65535/危険 | 65535/危険 | 合格 | ClassBuilder が生成した class |
| D-remaining | M=65,535 は有効で残り 0 | 0 | 0 | 合格 |  |
| D-invalid-0 | code_length 0 は解析失敗 | True | True | 合格 |  |
| D-invalid-65536 | code_length 65,536 は解析失敗 | True | True | 合格 |  |
| D-invalid-huge | 符号付きなら負になる長さ（0x80000001）を負と誤らず拒否 | True | True | 合格 |  |
| D-judge-65536 | 判定関数も 65,536 を受け付けない | True | True | 合格 |  |
| D-cp-tags | Java 21 までの全定数プールタグ（Long/Double の 2 スロットを含む） | T/100/25 | T/100/25 | 合格 |  |
| D-mutf8 | Modified UTF-8（C0 80 の NUL、サロゲート 3 bytes×2、かな） | a\u0000😀あ | a\u0000😀あ | 合格 |  |
| D-abstract | abstract は Code なしで正当（長さは空） | True | True | 合格 |  |
| D-truncated | 途中で切れた class（8 箇所）はすべて解析失敗 | 8 | 8 | 合格 |  |
| D-trailing | 末尾に余分なデータがある class は解析失敗 | True | True | 合格 |  |
| D-unknown-tag | 未知の定数プールタグは解析失敗 | True | True | 合格 |  |
| U-threshold-bytes | 既定しきい値の下限 bytes | 52428,58982,62259 | 52428,58982,62259 | 合格 |  |
| U-threshold-0-90-95 | しきい値 0 / 90 / 95 は拒否 | True | True | 合格 |  |
| U-threshold-80-80-95 | しきい値 80 / 80 / 95 は拒否 | True | True | 合格 |  |
| U-threshold-95-90-80 | しきい値 95 / 90 / 80 は拒否 | True | True | 合格 |  |
| U-threshold-80-90-101 | しきい値 80 / 90 / 101 は拒否 | True | True | 合格 |  |
| U-threshold-100 | 危険 100 % は許可 | True | True | 合格 |  |
| U-64000 | M=64,000 → 残り 1,535、使用率 97.66 %、危険 | 1535/97.66/危険 | 1535/97.66/危険 | 合格 |  |
| U-example-a | a.jsp: 旧 64,000 成功・新 超過 → 最優先 | 旧成功→新メソッド長超過 | 旧成功→新メソッド長超過 | 合格 |  |
| U-example-b | b.jsp: 旧 61,500 → 新 63,000 は危険域へ移行 | 新版で危険域に移行/警告/危険 | 新版で危険域に移行/警告/危険 | 合格 |  |
| U-example-c | c.jsp: 片側だけでも危険なら順位を付ける | 危険・警告・注意 | 危険・警告・注意 | 合格 |  |
| U-example-d | d.jsp: class 全体 110,000 でも M=24,000 なら通常 | 通常/その他 | 通常/その他 | 合格 |  |
| U-priority-old-only | 旧だけ超過（新は未測定） | その他のメソッド長超過 | その他のメソッド長超過 | 合格 |  |
| U-priority-fixed | 旧は超過、新は成功（危険ではない）なら超過扱いにしない | その他 | その他 | 合格 |  |
| U-priority-failed | 新版がその他の失敗なら要確認へ | 要確認 | 要確認 | 合格 |  |
| U-priority-partial | 部分測定でも観測した危険値は見落とさない | 危険・警告・注意 | 危険・警告・注意 | 合格 |  |
| U-order | 優先順 → 残りの少ない順 → 要確認は最後 | /z,/y,/c,/a,/b,/n,/q | /z,/y,/c,/a,/b,/n,/q | 合格 |  |
| U-classify-The code of method _jspServi | 分類: The code of method _jspService(HttpServletRequest, HttpServletResponse) is exceeding the 65535 bytes limit | メソッド長超過 | メソッド長超過 | 合格 |  |
| U-classify-The code for the static init | 分類: The code for the static initializer is exceeding the 65535 bytes limit | メソッド長超過 | メソッド長超過 | 合格 |  |
| U-classify-The code of constructor a_js | 分類: The code of constructor a_jsp() is exceeding the 65535 bytes limit | メソッド長超過 | メソッド長超過 | 合格 |  |
| U-classify-String constant is exceeding | 分類: String constant is exceeding the limit of 65535 bytes of UTF8 encoding | 文字列定数の長さ制限 | 文字列定数の長さ制限 | 合格 |  |
| U-classify-The type generates a string  | 分類: The type generates a string that requires more than 65535 bytes to encode in Utf8 format in the constant pool | 文字列定数の長さ制限 | 文字列定数の長さ制限 | 合格 |  |
| U-classify-Too many constants, the cons | 分類: Too many constants, the constant pool for a_jsp would exceed 65536 entries | 定数プールの上限 | 定数プールの上限 | 合格 |  |
| U-classify-Too many fields for type a_j | 分類: Too many fields for type a_jsp. Maximum is 65535 | その他のクラス構造上限 | その他のクラス構造上限 | 合格 |  |
| U-classify-Too many methods for type a_ | 分類: Too many methods for type a_jsp. Maximum is 65535 | その他のクラス構造上限 | その他のクラス構造上限 | 合格 |  |
| U-classify-Port 65535 is already in use | 分類: Port 65535 is already in use | その他 | その他 | 合格 |  |
| U-classify-JBWEB004113: The absolute ur | 分類: JBWEB004113: The absolute uri: urn:x cannot be resolved in either web.xml or the jar files deployed with this application | TLD・タグ定義 | TLD・タグ定義 | 合格 |  |
| U-classify-JBWEB004163: Page-encoding s | 分類: JBWEB004163: Page-encoding specified in jsp-property-group (UTF-8) is different from that specified in page directive (SHIFT_JIS) | エンコード | エンコード | 合格 |  |
| U-classify-JBWEB004036: File "/x.jspf"  | 分類: JBWEB004036: File "/x.jspf" not found | 取込先の解決失敗 | 取込先の解決失敗 | 合格 |  |
| U-classify-method | 超過したメソッド名の取出し | _jspService(HttpServletRequest, HttpServletResponse) | _jspService(HttpServletRequest, HttpServletResponse) | 合格 |  |
| U-version-8.1 | 版の解釈: 8.1 | 8.1.0 | 8.1.0 | 合格 |  |
| U-version-8.1 Update 9.0 | 版の解釈: 8.1 Update 9.0 | 8.1.9 | 8.1.9 | 合格 |  |
| U-version-JBoss EAP 8.1 Update 9.1 | 版の解釈: JBoss EAP 8.1 Update 9.1 | 8.1.9.1 | 8.1.9.1 | 合格 |  |
| U-version-EAP 8.1 GA | 版の解釈: EAP 8.1 GA | 8.1.0 | 8.1.0 | 合格 |  |
| U-version-8.1.9 | 版の解釈: 8.1.9 | 8.1.9 | 8.1.9 | 合格 |  |
| U-version-EAP 8.1 Update 0.1 | 版の解釈: EAP 8.1 Update 0.1 | 8.1.0.1 | 8.1.0.1 | 合格 |  |
| U-version-same | 8.1.9.1 は 8.1.9 系列、8.1.90 は別 | True/False | True/False | 合格 |  |
| U-name-/view/a.jsp | 生成クラス名: /view/a.jsp | org.apache.jsp.view.a_jsp | org.apache.jsp.view.a_jsp | 合格 |  |
| U-name-/WEB-INF/x-y_z.jsp | 生成クラス名: /WEB-INF/x-y_z.jsp | org.apache.jsp.WEB_002dINF.x_002dy_005fz_jsp | org.apache.jsp.WEB_002dINF.x_002dy_005fz_jsp | 合格 |  |
| U-name-/1st/new.jsp | 生成クラス名: /1st/new.jsp | org.apache.jsp._1st.new_jsp | org.apache.jsp._1st.new_jsp | 合格 |  |
| U-name-/new/a.jsp | 生成クラス名: /new/a.jsp | org.apache.jsp.new_.a_jsp | org.apache.jsp.new_.a_jsp | 合格 |  |
| U-name-/日本語/一覧 表示.jsp | 生成クラス名: /日本語/一覧 表示.jsp | org.apache.jsp.日本語.一覧_0020表示_jsp | org.apache.jsp.日本語.一覧_0020表示_jsp | 合格 |  |
| U-smap-lost | 「?」になった日本語名を、自分の翻訳単位から元へ戻す | /日本語/一覧 表示.jsp | /日本語/一覧 表示.jsp | 合格 |  |
| U-smap-ambiguous | 候補が 2 つあるときは、勝手に決めない |  |  | 合格 |  |
| U-smap-ascii | ASCII の部分が違う名前には一致しない | False/False/True | False/False/True | 合格 |  |
| U-smap | SMAP の行対応（ファイル切替・繰返し・増分） | /view/a.jsp:1,/WEB-INF/h.jspf:7,/view/a.jsp:3,/view/a.jsp:4,/view/a.jsp:4,なし | /view/a.jsp:1,/WEB-INF/h.jspf:7,/view/a.jsp:3,/view/a.jsp:4,/view/a.jsp:4,なし | 合格 |  |
| U-scan | 受動走査はコメントとスクリプトレットの中を拾わない | h.jspf@2,/b.jsp?a=1@4,i.jspf@5/UTF-8 | h.jspf@2,/b.jsp?a=1@4,i.jspf@5/UTF-8 | 合格 |  |
| U-xml-escape | XML 禁止文字・_xHHHH_ 表記・改行の処理 | &lt;a&gt;&amp;_x0001_\|_x005F_x0041_\|1&#10;2\|_xD800_ | &lt;a&gt;&amp;_x0001_\|_x005F_x0041_\|1&#10;2\|_xD800_ | 合格 |  |
| U-letter | 列名 | A,Z,AA,XFD | A,Z,AA,XFD | 合格 |  |
| U-path-a/b.jsp | 展開パスの検査: a/b.jsp | True | True | 合格 |  |
| U-path-../x.jsp | 展開パスの検査: ../x.jsp | True | True | 合格 |  |
| U-path-a/../../x | 展開パスの検査: a/../../x | True | True | 合格 |  |
| U-path-/abs | 展開パスの検査: /abs | True | True | 合格 |  |
| U-path-C:/x | 展開パスの検査: C:/x | True | True | 合格 |  |
| U-path-a\b | 展開パスの検査: a\b | True | True | 合格 |  |
| U-json | JSON の読取り（整数の桁落ちなし） | 2.5/あ/-9007199254740993 | 2.5/あ/-9007199254740993 | 合格 |  |
| U-settings-container | 既定の servlet-container の jsp-config を読む | web/false | web/false | 合格 |  |
| U-settings-expr-default | 既定値付きの式は、その値を仮採用して明示 | true/未解決の式。式に書かれた既定値を仮に採用 | true/未解決の式。式に書かれた既定値を仮に採用 | 合格 |  |
| U-settings-expr | 既定値のない式は製品既定を仮採用して明示 | false/True | false/True | 合格 |  |
| U-settings-keep | ツールによる変更を区別 | true/True | true/True | 合格 |  |
| U-settings-secret | 秘密値を収集しない（Jasper 以外のプロパティは読まない） | org.apache.jasper.compiler.Parser.STRICT_WHITESPACE | org.apache.jasper.compiler.Parser.STRICT_WHITESPACE | 合格 |  |
| U-settings-init | 初期化パラメーターへの変換 | True/True | True/True | 合格 |  |
| U-settings-dmr | jboss-cli の出力（DMR 形式）を読む | false/17/${x:true}/False | false/17/${x:true}/False | 合格 |  |
| U-jar-restore | 同梱の JAR を Base64 から復元すると、公開版の 23 個すべてが dependencies.json（Maven Central の配布物）の SHA-256 と一致する | 26/26/23/0 | 26/26/23/0 | 合格 | %TEMP%\jspaudit-unit-37d178735ab04c3ca08b46bb11e2c01c\作業 (A&B) 100%\engine\7b56fe8728728758 |
| U-jar-parallel | 同時に 3 つ復元しても、1 か所にそろい、書きかけのファイルを残さない | 1/0 | 1/0 | 合格 |  |
| U-jar-module | module.xml（21 個）も復元先に置き、それが指す JAR は、すべて同じフォルダーにある | 21/0 | 21/0 | 合格 |  |
| U-b64-roundtrip | 変換スクリプトで Base64 にして戻すと、元と同じになる。Base64 は 76 文字ごとに改行する | 110009dcee21620b166f3abfecb5eff7a873be729d1c2d53822e7acc5f34eb9b/76 | 110009dcee21620b166f3abfecb5eff7a873be729d1c2d53822e7acc5f34eb9b/76 | 合格 |  |
| U-jar-reuse | 復元済みで正しい JAR は、作り直さない | 01/01/2020 00:00:00 | 01/01/2020 00:00:00 | 合格 |  |
| U-jar-repair | 復元済みの JAR が壊れていれば、使わずに作り直す | 110009dcee21620b166f3abfecb5eff7a873be729d1c2d53822e7acc5f34eb9b | 110009dcee21620b166f3abfecb5eff7a873be729d1c2d53822e7acc5f34eb9b | 合格 |  |
| U-jar-version | 中身が違う版のツールは、別の場所へ復元する（互いに上書きしない） | True | True | 合格 |  |
| U-jar-broken | 同梱のテキストが壊れている・ないときは、ファイル名を示して止まり、JAR を作らない | True/True/True/0 | True/True/True/0 | 合格 | SHA-256 が engine\jars.sha256 と一致しない（ファイルが壊れているか、別の版が混ざっている）: %TEMP%\jspaudit-unit-37d178735ab04c3ca08b46bb11e2c01c\mini\engine\public\m\main\a.jar.b64 / Base64 として読めない（ファイルが壊れている）: %TEMP%\jspaudit-unit-37d178735ab04c3ca08b46bb11e2c01c\mini\engine\public\m\main\a.jar.b64 / ファイル '%TEMP%\jspaudit-unit-37d178735ab04c3ca08b46bb11e2c01c\mini\engine\public\m\main\a.jar.b64' が見つかりませんでした。 |

## Public

| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |
|---|---|---|---|---|---|
| A-exit | 失敗や超過を含む WAR でも最後まで完了（終了コード 1） | 1 | 1 | 合格 | <作業場所>\Public\out-public\JspAudit_main_20261229_035023\data\result.json |
| A-class | 生成 class が実在し、code_length が得られる | True/True/True | True/True/True | 合格 | <作業場所>\Public\work-public\20261229-035023-cfef20\lane_refNew\scratch\r1\b2\org\apache\jsp\view\a_jsp.class |
| A-product-blank | 製品 2 版には値を転記しない（全ページ未測定・値なし） | 0 | 0 | 合格 | <作業場所>\Public\out-public\JspAudit_main_20261229_035023\data\result.json |
| A-product-diff-blank | 製品どうしの差分はすべて空欄 | 0 | 0 | 合格 | <作業場所>\Public\out-public\JspAudit_main_20261229_035023\data\result.json |
| A-engine | 同梱の Jastow / ECJ（Base64 から復元した JAR）だけを読み込んだ（製品 JAR ではない） | 2.2.8.Final,2.2.10.Final/0 | 2.2.8.Final,2.2.10.Final/0 | 合格 | <作業場所>\Public\out-public\JspAudit_main_20261229_035023\data\result.json |
| A-not-copied | 2 構成は別々に実測（同じ結果の複写ではない） | True | True | 合格 | <作業場所>\Public\out-public\JspAudit_main_20261229_035023\data\result.json |
| A-war-unchanged | 原本の WAR を変更しない | EB1FE6B774ECE816B51A198015022135AC53368FDA80DF1E4B444EB6114174F7 | EB1FE6B774ECE816B51A198015022135AC53368FDA80DF1E4B444EB6114174F7 | 合格 |  |
| C-/日本語/一覧 表示.jsp | 日本語・空白・BOM・CRLF を完全測定できる | 完全測定 | 完全測定 | 合格 | <作業場所>\Public\out-public\JspAudit_main_20261229_035023\data\result.json |
| C-/legacy/sjis.jsp | CP932（①を含む） を完全測定できる | 完全測定 | 完全測定 | 合格 | <作業場所>\Public\out-public\JspAudit_main_20261229_035023\data\result.json |
| C-/view/a.jsp | 同名別階層（view） を完全測定できる | 完全測定 | 完全測定 | 合格 | <作業場所>\Public\out-public\JspAudit_main_20261229_035023\data\result.json |
| C-/admin/a.jsp | 同名別階層（admin） を完全測定できる | 完全測定 | 完全測定 | 合格 | <作業場所>\Public\out-public\JspAudit_main_20261229_035023\data\result.json |
| C-/view/A.jsp | 大小文字だけ違う名前 を完全測定できる | 完全測定 | 完全測定 | 合格 | <作業場所>\Public\out-public\JspAudit_main_20261229_035023\data\result.json |
| C-/WEB-INF/jsp/hidden.jsp | WEB-INF 配下 を完全測定できる | 完全測定 | 完全測定 | 合格 | <作業場所>\Public\out-public\JspAudit_main_20261229_035023\data\result.json |
| C-/doc/page.jspx | JSPX と jsp:directive.include を完全測定できる | 完全測定 | 完全測定 | 合格 | <作業場所>\Public\out-public\JspAudit_main_20261229_035023\data\result.json |
| C-/named/entry.page | web.xml の jsp-file を完全測定できる | 完全測定 | 完全測定 | 合格 | <作業場所>\Public\out-public\JspAudit_main_20261229_035023\data\result.json |
| C-/extra/report.mapped | jsp-property-group の追加拡張子 を完全測定できる | 完全測定 | 完全測定 | 合格 | <作業場所>\Public\out-public\JspAudit_main_20261229_035023\data\result.json |
| C-/lib/from-jar.jsp | JAR の META-INF/resources を完全測定できる | 完全測定 | 完全測定 | 合格 | <作業場所>\Public\out-public\JspAudit_main_20261229_035023\data\result.json |
| C-/tag/jstl.jsp | JSTL を完全測定できる | 完全測定 | 完全測定 | 合格 | <作業場所>\Public\out-public\JspAudit_main_20261229_035023\data\result.json |
| C-/tag/scripting-var.jsp | TagExtraInfo とスクリプト変数・useBean を完全測定できる | 完全測定 | 完全測定 | 合格 | <作業場所>\Public\out-public\JspAudit_main_20261229_035023\data\result.json |
| C-/tag/tagfile.jsp | タグファイル（WAR と JAR） を完全測定できる | 完全測定 | 完全測定 | 合格 | <作業場所>\Public\out-public\JspAudit_main_20261229_035023\data\result.json |
| C-/WEB-INF/tags/box.tag | 共有タグ（WAR） を完全測定できる | 完全測定 | 完全測定 | 合格 | <作業場所>\Public\out-public\JspAudit_main_20261229_035023\data\result.json |
| C-/WEB-INF/tags/xml.tagx | 共有タグ（XML 形式の .tagx） を完全測定できる | 完全測定 | 完全測定 | 合格 | <作業場所>\Public\out-public\JspAudit_main_20261229_035023\data\result.json |
| C-WEB-INF/lib/test-tags.jar!/META-INF/tags/panel.tag | 共有タグ（JAR） を完全測定できる | 完全測定 | 完全測定 | 合格 | <作業場所>\Public\out-public\JspAudit_main_20261229_035023\data\result.json |
| C-case | 大小文字違いの 2 ページが混ざらない（クラス名とハッシュが別） | org.apache.jsp.view.a_jsp/org.apache.jsp.view.A_jsp/True | org.apache.jsp.view.a_jsp/org.apache.jsp.view.A_jsp/True | 合格 | <作業場所>\Public\out-public\JspAudit_main_20261229_035023\data\result.json |
| C-big-source | 原本が 65,535 bytes を超えても、メソッドが小さければ通常 | True/通常 | True/通常 | 合格 | 99099 bytes / M=273 |
| C-big-class | class 全体が 65,535 bytes を超えても、メソッドが小さければ通常 | True/通常 | True/通常 | 合格 | class 126256 bytes / M=24002 |
| C-static-include | 小さな親が静的取込で大きくなり、原因の取込元が分かる | True/注意//WEB-INF/inc/big.jspf | True/注意//WEB-INF/inc/big.jspf | 合格 | 原本 161 bytes / M=53072 |
| C-contribution-sum | 取込元別の内訳の合計は M と一致 | 53072 | 53072 | 合格 |  |
| C-dynamic-include | 動的 include の呼出し先は親の長さに加えない | True/True | True/True | 合格 | 親 M=389 |
| C-dynamic-kinds | 動的 include・forward・実行時に決まる参照を区別 | /include/child.jsp,,/include/small-parent.jsp,/index.jsp | /include/child.jsp,,/include/small-parent.jsp,/index.jsp | 合格 |  |
| C-prelude | 暗黙の prelude / coda | 暗黙のprelude:/WEB-INF/inc/prelude.jspf,暗黙のcoda:/WEB-INF/inc/coda.jspf | 暗黙のprelude:/WEB-INF/inc/prelude.jspf,暗黙のcoda:/WEB-INF/inc/coda.jspf | 合格 |  |
| C-area-/max/helper-method.jsp | _jspService 以外が最大: 補助メソッド（_jspx_meth_*） | 補助メソッド（_jspx_meth_*）/True | 補助メソッド（_jspx_meth_*）/True | 合格 | M=53412、_jspService=284、最大 org.apache.jsp.max.helper_002dmethod_jsp._jspx_meth_c_005fif_005f0 |
| C-area-/max/declaration.jsp | _jspService 以外が最大: JSP 宣言部のメソッド | JSP 宣言部のメソッド/True | JSP 宣言部のメソッド/True | 合格 | M=54002、_jspService=283、最大 org.apache.jsp.max.declaration_jsp.big |
| C-area-/inner/fragment.jsp | _jspService 以外が最大: 内部クラス | 内部クラス/True | 内部クラス/True | 合格 | M=53802、_jspService=284、最大 org.apache.jsp.inner.fragment_jsp$Helper.invoke0 |
| C-area-/WEB-INF/tags/wide.tag | _jspService 以外が最大: 共有タグ（doTag） | 共有タグ（doTag）/True | 共有タグ（doTag）/True | 合格 | M=54064、_jspService=、最大 org.apache.jsp.tag.webwide_tag.doTag |
| C-hidden | 隠れた資源を黙って捨てない | True | True | 合格 |  |
| C-unused-tag | 参照されないタグは対象外と理由を示す | 対象外 | 対象外 | 合格 |  |
| C-fragment | 断片の単独失敗と親の成功を分ける | その他の失敗/True/完全測定 | その他の失敗/True/完全測定 | 合格 |  |
| C-stdout | WAR のコードが標準出力へ書いた偽イベントに惑わされない | True/True | True/True | 合格 |  |
| C-jspfile | jsp-file だけから届くページは、EAP と同じくサーバーの JSP 設定ではなく Jastow の既定値で翻訳する | True/False/0 | True/False/0 | 合格 | M=249 |
| E-/limit/over.jsp | 失敗の分類: /limit/over.jsp | 上限超過・コンパイル失敗/メソッド長超過/BytecodeExceeds64KLimit/値なし | 上限超過・コンパイル失敗/メソッド長超過/BytecodeExceeds64KLimit/値なし | 合格 | The code of method _jspService(HttpServletRequest, HttpServletResponse) is exceeding the 65535 bytes limit |
| E-/limit/clinit.jsp | 失敗の分類: /limit/clinit.jsp | 上限超過・コンパイル失敗/メソッド長超過/BytecodeExceeds64KLimitForClinit/値なし | 上限超過・コンパイル失敗/メソッド長超過/BytecodeExceeds64KLimitForClinit/値なし | 合格 | The code for the static initializer is exceeding the 65535 bytes limit |
| E-/WEB-INF/tags/too-long.tag | 失敗の分類: /WEB-INF/tags/too-long.tag | 上限超過・コンパイル失敗/メソッド長超過/BytecodeExceeds64KLimit/値なし | 上限超過・コンパイル失敗/メソッド長超過/BytecodeExceeds64KLimit/値なし | 合格 | The code of method doTag() is exceeding the 65535 bytes limit |
| E-/limit/string-constant.jsp | 失敗の分類: /limit/string-constant.jsp | その他の失敗/文字列定数の長さ制限/TooManyBytesForStringConstant/値なし | その他の失敗/文字列定数の長さ制限/TooManyBytesForStringConstant/値なし | 合格 | The type generates a string that requires more than 65535 bytes to encode in Utf8 format in the constant pool |
| E-/error/syntax.jsp | 失敗の分類: /error/syntax.jsp | その他の失敗/構文エラー/ParsingErrorDeleteToken/値なし | その他の失敗/構文エラー/ParsingErrorDeleteToken/値なし | 合格 | Syntax error on token ";", delete this token |
| E-/error/missing-class.jsp | 失敗の分類: /error/missing-class.jsp | その他の失敗/依存不足・型の解決失敗/CannotImportPackage/値なし | その他の失敗/依存不足・型の解決失敗/CannotImportPackage/値なし | 合格 | Only a type can be imported. com.example.missing.Service resolves to a package |
| E-/error/missing-taglib.jsp | 失敗の分類: /error/missing-taglib.jsp | その他の失敗/TLD・タグ定義/JBWEB004113/値なし | その他の失敗/TLD・タグ定義/JBWEB004113/値なし | 合格 | JBWEB004113: The absolute uri: urn:no-such-library cannot be resolved in either web.xml or the jar files deployed with this application |
| E-/error/missing-include.jsp | 失敗の分類: /error/missing-include.jsp | その他の失敗/取込先の解決失敗/JBWEB004036/値なし | その他の失敗/取込先の解決失敗/JBWEB004036/値なし | 合格 | JBWEB004036: File "no-such.jspf" not found |
| E-/error/encoding.jsp | 失敗の分類: /error/encoding.jsp | その他の失敗/エンコード/JBWEB004163/値なし | その他の失敗/エンコード/JBWEB004163/値なし | 合格 | JBWEB004163: Page-encoding specified in jsp-property-group (UTF-8) is different from that specified in page directive (SHIFT_JIS) |
| E-/error/uses-broken-tag.jsp | 失敗の分類: /error/uses-broken-tag.jsp | その他の失敗/参照タグの失敗/JBWEB004060/値なし | その他の失敗/参照タグの失敗/JBWEB004060/値なし | 合格 | JBWEB004062: Unable to compile class for JSP: <br>JBWEB004060: An error occurred at line: 1 in the jsp file: /WEB-INF/tags/broken.tag<br>Type mismatch: cannot convert from String to int<br>1: <%@ tag pageEncoding="UTF-8" %><% int x = "文字列"; %> |
| E-/error/uses-long-tag.jsp | 失敗の分類: /error/uses-long-tag.jsp | その他の失敗/参照タグの失敗/JBWEB004061/値なし | その他の失敗/参照タグの失敗/JBWEB004061/値なし | 合格 | JBWEB004062: Unable to compile class for JSP: <br>JBWEB004061: An error occurred at line: 79 in the generated java file<br>The code of method doTag() is exceeding the 65535 bytes limit |
| E-recursive | 取込の循環を検出し、経路を示す | 取込の循環/True | 取込の循環/True | 合格 |  |
| E-syntax-line | 診断に JSP の行番号と生成 Java が付く | /error/syntax.jsp:3/syntax_jsp.java/True | /error/syntax.jsp:3/syntax_jsp.java/True | 合格 |  |
| E-tag-both | 1 つの壊れたタグを使う 2 ページの両方からタグを追える | /WEB-INF/tags/broken.tag,/WEB-INF/tags/broken.tag | /WEB-INF/tags/broken.tag,/WEB-INF/tags/broken.tag | 合格 |  |
| E-ref-newly | 公開版どうしで「旧構成で成功 → 新構成で超過」を検出 | /limit/new-over.jsp | /limit/new-over.jsp | 合格 | <作業場所>\Public\out-public\JspAudit_main_20261229_035023\data\result.json |
| E-java-saved | 失敗した生成 Java を残せる | True | True | 合格 |  |
| E-steps-refOld | 段階を上げると、95% 以上の成功例と実際の超過の両方が出る。超過に数値は出ず、後のページも続く（refOld） | True/True/0/完全測定 | True/True/0/完全測定 | 合格 | 最大の成功 65503、超過 7 件 |
| E-steps-refNew | 段階を上げると、95% 以上の成功例と実際の超過の両方が出る。超過に数値は出ず、後のページも続く（refNew） | True/True/0/完全測定 | True/True/0/完全測定 | 合格 | 最大の成功 65503、超過 9 件 |
| A-total-refOld | 状態別の合計が対象数と一致（refOld） | 51 | 51 | 合格 |  |
| A-total-refNew | 状態別の合計が対象数と一致（refNew） | 51 | 51 | 合格 |  |
| A-total-old | 状態別の合計が対象数と一致（old） | 51 | 51 | 合格 |  |
| A-total-new | 状態別の合計が対象数と一致（new） | 51 | 51 | 合格 |  |
| D-independent | 実生成 class の code_length が、独立した Java 実装の読取り結果と全件一致（36 classes, 359 methods） | 359/0 | 359/0 | 合格 | <作業場所>\Public\independent.tsv |
| D-javap | javap で見た最後の命令（return、1 byte）の位置とも矛盾しない | 63823/return | 63823/return | 合格 | <作業場所>\Public\work-public\20261229-035023-cfef20\lane_refNew\scratch\r1\b1\org\apache\jsp\limit\near_002d95_jsp.class |
| C-ties | 最大が同じ長さで 2 つあるとき、両方に最大の印を付ける | t1,t2/1 | t1,t2/1 | 合格 | <作業場所>\Public\out-public\JspAudit_main_20261229_035023\JspAudit_main_20261229_035023.xlsx |
| G-methods | 06 の行数と code_length の合計が元データと一致 | 727/1203160 | 727/1203160 | 合格 | <作業場所>\Public\out-public\JspAudit_main_20261229_035023\JspAudit_main_20261229_035023.xlsx |
| G-list | 04 の全行（107 行）が元データと一致し、残り = 65,535 − M | 0 | 0 | 合格 | <作業場所>\Public\out-public\JspAudit_main_20261229_035023\JspAudit_main_20261229_035023.xlsx |
| G-derived | 06 の残りと使用率（丸め前の値）を再計算して一致 | 0 | 0 | 合格 |  |
| G-names | 日本語のファイル名が ? に化けた値を、どのシートにも出さない | 0 | 0 | 合格 |  |
| G-label | 「公開版で実測・EAP への適用は参考」を、結果を載せる全シートに表示する |  |  | 合格 |  |
| G-sheets | 9 シートがそろう | 01_調査概要,02_版間比較,03_優先調査,04_JSP一覧,05_クラス明細,06_メソッド明細,07_取込関係,08_エラー・未測定,09_実行条件 | 01_調査概要,02_版間比較,03_優先調査,04_JSP一覧,05_クラス明細,06_メソッド明細,07_取込関係,08_エラー・未測定,09_実行条件 | 合格 |  |
| G-02-blank | 02 の製品側の差・M はすべて空欄 | 0 | 0 | 合格 |  |
| G-01-banner | 概要の上部に参考測定であることを表示 | True | True | 合格 |  |

## Passive-NoJdk

| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |
|---|---|---|---|---|---|
| A-nojdk | JDK がなくても終了せず、棚卸しと Excel 出力ができる | 1/True | 1/True | 合格 | <作業場所>\Passive-NoJdk\out-passive\JspAudit_main_20261229_035044\JspAudit_main_20261229_035044.xlsx |
| A-nojdk-row | 原本 bytes を出し、メソッド長は未測定、必要条件を示す | 未測定/True/True | 未測定/True/True | 合格 | メソッド長は未測定。必要条件: JDK 21 の指定と WAR の信頼確認、または既存 class の取込 |
| A-nojdk-overview | 未測定を「問題なし」と表示しない。原本の大きい順は参考と明記 | True/True | True/True | 合格 |  |
| A-nojdk-include | 受動走査で取込関係を出す（コメント内は拾わない・推定と明記） | 1//WEB-INF/inc/big.jspf/受動走査（推定） | 1//WEB-INF/inc/big.jspf/受動走査（推定） | 合格 |  |
| A-nojdk-bom | BOM と pageEncoding を記録 | UTF-8/UTF-8 | UTF-8/UTF-8 | 合格 |  |
| A-nojdk-bytes | 原本 bytes は ZipArchiveEntry.Length と全件一致 | 0 | 0 | 合格 |  |
| A-untrusted | 信頼の確認がなければ、JDK があってもコンパイルしない | 0/False | 0/False | 合格 | <作業場所>\Passive-NoJdk\out-passive\JspAudit_main_20261229_035030\data\result.json |

## Passive-Input

| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |
|---|---|---|---|---|---|
| F-broken | 壊れた WAR: 理由を示して終了コード 2、報告書は残す | 2/True/True | 2/True/True | 合格 | ZIP の終端レコードが見つからない（WAR が壊れているか、ZIP 形式ではない） |
| F-ear | EAR を選んだ場合は、中の WAR を指定するよう案内する | True | True | 合格 |  |
| F-empty | JSP がない WAR: その旨を示して正常に終える | 0/翻訳対象の JSP が WAR 内にない | 0/翻訳対象の JSP が WAR 内にない | 合格 | <作業場所>\Passive-Input\out-passive\JspAudit_empty_20261229_035000\JspAudit_empty_20261229_035000.xlsx |
| C-container | jboss-web.xml が指定する servlet-container の JSP 設定を使う（既定のものを使わない） | false/True/10 | false/True/10 | 合格 | 設定ファイル（two-containers.xml、servlet-container special） |
| C-container-note | 設定ファイルがない側には、反映できていないことを警告する | True | True | 合格 |  |
| C-jspfile-both | *.jsp と jsp-file の両方から届くページは通常の設定で測り、もう一方の経路を注記する | True/True | True/True | 合格 |  |
| F-hostile-paths | 危険なパス 4 種を拒否し、理由を残す | True/True/True/True | True/True/True/True | 合格 |  |
| F-hostile-escape | 展開先の外へ何も書き出さない | 0 | 0 | 合格 |  |
| F-hostile-dup | 同じパスの重複は先のものを採用し、記録する | 完全測定/True | 完全測定/True | 合格 |  |
| F-hostile-/con.jsp | Windows で扱いにくい名前でも測定できる: /con.jsp | 完全測定 | 完全測定 | 合格 |  |
| F-hostile-/dir/Case.jsp | Windows で扱いにくい名前でも測定できる: /dir/Case.jsp | 完全測定 | 完全測定 | 合格 |  |
| F-hostile-/dir/case.jsp | Windows で扱いにくい名前でも測定できる: /dir/case.jsp | 完全測定 | 完全測定 | 合格 |  |
| F-hostile-/tail./x.jsp | Windows で扱いにくい名前でも測定できる: /tail./x.jsp | 完全測定 | 完全測定 | 合格 |  |
| F-hostile-/long/dddddddd | Windows で扱いにくい名前でも測定できる: /long/dddddddddddddddddd | 完全測定 | 完全測定 | 合格 |  |
| F-hostile-xxe | 外部実体の中身を取り込まない | False | False | 合格 |  |
| F-hostile-jar | 壊れた JAR を記録し、処理は続ける | True | True | 合格 |  |

## Passive-Output

| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |
|---|---|---|---|---|---|
| F-outdir | 書き込めない出力先: 理由と対処を示して終了コード 4 | 4/True | 4/True | 合格 |  |
| F-nowar | WAR が見つからない: 終了コード 4 | 4/True | 4/True | 合格 |  |
| F-threshold | しきい値の順序が不正: 終了コード 4 | 4/True | 4/True | 合格 |  |
| F-rerun | 同じ WAR を同時に 2 回実行しても、互いの結果を上書きしない | True/True | True/True | 合格 |  |
| F-work-clean | 作業データは終了時に消える | False | False | 合格 |  |
| F-threshold-custom | 変更したしきい値で判定する | 注意/警告 | 注意/警告 | 合格 | <作業場所>\Passive-Output\out-passive\JspAudit_main_20261229_035104\data\result.json |

## Existing-Provenance

| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |
|---|---|---|---|---|---|
| X-verified | EAP も JDK もなしで、出所を確認できた生成物を該当版として使う | old/new | old/new | 合格 | <作業場所>\Existing-Provenance\out-existing\JspAudit_main_20261229_035138\data\result.json |
| X-diff | 既存生成物どうしで差分を計算し、方式を明示 | 比較可（既存生成物を含む）/22032/3 | 比較可（既存生成物を含む）/22032/3 | 合格 | 旧版は通常、新版は危険（残り 2,084、旧版との差 +22,032） |
| X-log | 取り込んだログのメソッド長超過を、旧成功→新超過として最優先にする | 1/上限超過・コンパイル失敗/True | 1/上限超過・コンパイル失敗/True | 合格 | 対応の根拠: ログの要求 URI /app/limit/new-over.jsp（動的 include 先の失敗なら別のページの可能性がある） |
| X-log-syntax | ログの構文エラーはメソッド長超過に混ぜない | 構文エラー | 構文エラー | 合格 |  |
| X-map-smap | SMAP の JSP パスとクラス名規則で対応付け、取込元も分かる | SMAP の JSP パスとクラス命名規則の両方に一致/True | SMAP の JSP パスとクラス命名規則の両方に一致/True | 合格 |  |
| X-map-tag | タグファイルの class も対応付ける | 完全測定 | 完全測定 | 合格 |  |
| X-map-lost | SMAP で ? に化けた日本語のパスでも、class 名と文字数で対応付け、報告には元の名前を出す | 完全測定//日本語/一覧 表示.jsp | 完全測定//日本語/一覧 表示.jsp | 合格 |  |
| X-map-jartag | JAR の中のタグファイルの class も対応付ける。自分自身を取込先に数えない | 完全測定/0 | 完全測定/0 | 合格 | SMAP の JAR 内パスとクラス名に一致（該当するタグファイルは 1 つだけ） |
| X-map-all | 回収した JSP の class は、すべて WAR の JSP・タグに対応付く | 0 | 0 | 合格 |  |
| X-missing | 生成物がない JSP は未測定（理由付き） | 未測定/True | 未測定/True | 合格 |  |
| X-other-war | 別の WAR から作られた生成物は、製品版の集計に入れない | 由来不明/True/0 | 由来不明/True/0 | 合格 | 別の WAR から作られた生成物（war.sha256 が一致しない: 0000000000000000000000000000000000000000000000000000000000000000） |
| X-version | 版が欄と違う生成物は、由来不明として扱う | True | True | 合格 |  |
| X-noprov | 出所ファイルがなければ単体で計測する | /True | /True | 合格 |  |

## Existing-Damaged

| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |
|---|---|---|---|---|---|
| F-partial | 内部クラスが欠けていれば部分測定とし、完全測定の通常判定を与えない | 部分測定/判定不可/True | 部分測定/判定不可/True | 合格 | 観測できた範囲の最大値: 内部クラス org.apache.jsp.inner.fragment_jsp$Helper の .class がない |
| F-corrupt | 壊れた class は解析失敗として残し、値を出さない | 未測定/解析失敗/True | 未測定/解析失敗/True | 合格 | ファイルが途中で終わっている（Utf8、位置 137181、必要 16 bytes、残り 4 bytes） |
| F-duplicate | 同じ名前の class が 2 か所にあれば二重に数えず、その旨を記録 | True | True | 合格 |  |
| X-precompiled | WAR 内の事前コンパイル済み class を別枠で測り、再コンパイルとの差を示す | 完全測定/41419/22032 | 完全測定/41419/22032 | 合格 | <作業場所>\Existing-Damaged\out-existing\JspAudit_precompiled_20261229_035139\JspAudit_precompiled_20261229_035139.xlsx |

## Existing-Mapping

| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |
|---|---|---|---|---|---|
| X-smap-stage | SMAP の有無は class 全体 bytes だけに影響し、差は SMAP 属性分。code_length は同じ | True/True/ECJ 出力そのまま（SMAP 抑止） | True/True/ECJ 出力そのまま（SMAP 抑止） | 合格 | 差 119 bytes、SMAP 属性 96 bytes |
| X-unknown | クラス名の規則だけでは対応を断定せず、候補と理由を記録 | True/True | True/True | 合格 | JSP との対応を確定できない。候補: /limit/near-95.jsp（根拠はクラス命名規則だけ。SMAP・対応表・web.xml の裏付けがない） |
| X-csv | 対応表 CSV を指定すれば対応が確定する | 完全測定/対応表/完全測定 | 完全測定/対応表/完全測定 | 合格 |  |

## Trap-Stuck

| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |
|---|---|---|---|---|---|
| F-hang-refOld | タイムアウト: 該当の 1 件だけを失敗にし、残り 6 件は測定する | その他の失敗/True/6 | その他の失敗/True/6 | 合格 | コンパイルが 10 秒以内に終わらないため打ち切った |
| F-hang-refNew | タイムアウト: 該当の 1 件だけを失敗にし、残り 6 件は測定する | その他の失敗/True/6 | その他の失敗/True/6 | 合格 | コンパイルが 10 秒以内に終わらないため打ち切った |
| F-halt-refOld | JVM の強制終了: 該当の 1 件だけを失敗にし、残り 6 件は測定する | その他の失敗/True/6 | その他の失敗/True/6 | 合格 | JVM が異常終了した（終了コード 77） |
| F-halt-refNew | JVM の強制終了: 該当の 1 件だけを失敗にし、残り 6 件は測定する | その他の失敗/True/6 | その他の失敗/True/6 | 合格 | JVM が異常終了した（終了コード 77） |

## Trap-Cancel

| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |
|---|---|---|---|---|---|
| F-cancel | 中止: 途中結果を残し、未処理数を明示して Excel も出力 | True/中止/True/True/29 | True/中止/True/True/29 | 合格 | 利用者が中止した。未処理 26 件（処理済み 3、未処理 26） |
| F-cancel-process | 起動した JVM だけを終了し、残さない | 1/0 | 1/0 | 合格 |  |
| F-cancel-exit | 中止の終了コードは 3 | 3 | 3 | 合格 |  |
| F-restart | 中止後に同じ指定で再実行すると、最後まで完了する | 完了/完了 | 完了/完了 | 合格 | <作業場所>\Trap-Cancel\out-trap\JspAudit_steps_20261229_035003\data\result.json |

## Product-Both

| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |
|---|---|---|---|---|---|
| B-both-status | 両方の製品で最後まで実行 | 完了/完了 | 完了/完了 | 合格 | <作業場所>\Product-Both\out-Both\JspAudit_main_20261228_235010\data\result.json |
| B-jars-old | 翻訳器・ECJ・JSTL・JBoss Modules を指定した EAP_HOME からだけ読み込む（old） | 5/0 | 5/0 | 合格 | &lt;EAP 8.1.0>\modules\system\layers\base\io\undertow\jsp\main\jastow-2.2.8.Final-redhat-00001.jar ; &lt;EAP 8.1.0>\modules\system\layers\base\io\undertow\jsp\main\jastow-2.2.8.Final-redhat-00001.jar ; &lt;EAP 8.1.0>\modules\system\layers\base\org\eclipse\jdt\ecj\main\ecj-3.33.0.redhat-00001.jar ; &lt;EAP 8.1.0>\modules\system\layers\base\jakarta\servlet\jstl\api\main\jakarta.servlet.jsp.jstl-3.0.2.redhat-00001.jar ; &lt;EAP 8.1.0>\jboss-modules.jar |
| B-jastow-old | 読み込んだ Jastow の版（old） | 2.2.8.Final-redhat-00001 | 2.2.8.Final-redhat-00001 | 合格 |  |
| B-defaults-old | 製品既定値はその製品の JspDefinition から読む | True | True | 合格 |  |
| B-jars-new | 翻訳器・ECJ・JSTL・JBoss Modules を指定した EAP_HOME からだけ読み込む（new） | 5/0 | 5/0 | 合格 | &lt;EAP 8.1.9>\modules\system\layers\base\io\undertow\jsp\main\jastow-2.2.9.SP1-redhat-00001.jar ; &lt;EAP 8.1.9>\modules\system\layers\base\io\undertow\jsp\main\jastow-2.2.9.SP1-redhat-00001.jar ; &lt;EAP 8.1.9>\modules\system\layers\base\org\eclipse\jdt\ecj\main\ecj-3.33.0.redhat-00001.jar ; &lt;EAP 8.1.9>\modules\system\layers\base\jakarta\servlet\jstl\api\main\jakarta.servlet.jsp.jstl-3.0.2.redhat-00001.jar ; &lt;EAP 8.1.9>\jboss-modules.jar |
| B-jastow-new | 読み込んだ Jastow の版（new） | 2.2.9.SP1-redhat-00001 | 2.2.9.SP1-redhat-00001 | 合格 |  |
| B-defaults-new | 製品既定値はその製品の JspDefinition から読む | True | True | 合格 |  |
| E-product-newly | 実製品で「8.1.0 で成功 → 8.1.9 でメソッド長超過」 | 1/61951/上限超過・コンパイル失敗/差は空欄 | 1/61951/上限超過・コンパイル失敗/差は空欄 | 合格 | 旧版は成功（最大 61,951、残り 3,584）、新版は _jspService(HttpServletRequest, HttpServletResponse)（BytecodeExceeds64KLimit） が上限超過 |
| E-product-danger | 実製品で「通常 → 危険」。差は 8.1.9 − 8.1.0 | 3/22032 | 3/22032 | 合格 | 旧版は通常、新版は危険（残り 2,084、旧版との差 +22,032） |
| B-public-equals-product | 公開版の対応構成は、同じ版の製品と class が SHA-256 まで一致（全対象） | 102/0 | 102/0 | 合格 | <作業場所>\Product-Both\out-Both\JspAudit_main_20261228_235010\data\result.json |
| B-sign | 全行の差分の符号と値を再計算して一致 | 0 | 0 | 合格 |  |
| G-02-diff | 02 の差分（50 行）が元データと一致し、測れない行は空欄 | 0 | 0 | 合格 | <作業場所>\Product-Both\out-Both\JspAudit_main_20261228_235010\JspAudit_main_20261228_235010.xlsx |
| G-02-order | 02 の並び順 | 旧成功→新メソッド長超過,その他のメソッド長超過,新版で危険域に移行,危険・警告・注意,その他,要確認 | 旧成功→新メソッド長超過,その他のメソッド長超過,新版で危険域に移行,危険・警告・注意,その他,要確認 | 合格 | <作業場所>\Product-Both\out-Both\JspAudit_main_20261228_235010\JspAudit_main_20261228_235010.xlsx |

## Product-Single

| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |
|---|---|---|---|---|---|
| B-old-only | 8.1.0 だけ: 旧版を実測し、新版は製品未指定。公開版を別枠で併走 | 完了/製品未指定/完了/完了 | 完了/製品未指定/完了/完了 | 合格 | <作業場所>\Product-Single\out-Single\JspAudit_steps_20261228_234700\data\result.json |
| B-old-only-blank | 欠けている製品の列を参考値で埋めない | 0 | 0 | 合格 |  |
| B-old-only-rank | 片側だけでも順位付けする | True | True | 合格 |  |
| E-steps-old | 8.1.0 で段階を上げると 95% 以上の成功例と超過の両方が出て、偽の値は出ない | True/True/True | True/True/True | 合格 | 最大の成功 65503 |
| E-after-old | 超過したページの後も処理が続く | 完全測定 | 完全測定 | 合格 |  |
| E-steps-new | 8.1.9 でも、95% 以上の成功例と実際の超過の両方が出る。超過に数値は出ず、後のページも続く | True/True/0/完全測定 | True/True/0/完全測定 | 合格 | 最大の成功 65503、超過 9 件 |
| B-new-only | 8.1.9 だけ・方式「製品」: 公開版は実行しない | 製品未指定/完了/未実行/未実行 | 製品未指定/完了/未実行/未実行 | 合格 | <作業場所>\Product-Single\out-Single\JspAudit_steps_20261228_234654\data\result.json |

## Product-Wrong

| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |
|---|---|---|---|---|---|
| B-invalid | 片方の指定先が不正でも、もう片方は最後まで測定し、公開版を理由付きで追加 | 失敗/完了/完了/True | 失敗/完了/完了/True | 合格 | フォルダーが存在しない: <作業場所>\Product-Wrong\no-such-eap |
| B-same-home | 同じ EAP_HOME を両欄に指定: 版が合う側だけ測定し、重複を明示 | 失敗/完了/True | 失敗/完了/True | 合格 | もう一方の欄と同じ EAP_HOME が指定されている（検出した版 8.1.9） |
| B-swapped | 旧・新の逆指定: 測定せず、検出した版を示す | 失敗/失敗/True/True | 失敗/失敗/True/True | 合格 |  |
| B-mixed | 別版の混入: メタデータどうしの不一致と、記録と実物の JAR の不一致を警告 | True/True | True/True | 合格 | 製品メタデータどうしで版が一致しない: 8.1.7 / 8.1.9（更新の途中、または別版のファイルが混入した可能性） / jastow の版がインストール記録と違う（記録 2.2.8.Final-redhat-00001 / 実物 2.2.9.SP1-redhat-00001）。別版のファイルが混入した可能性がある / 選択欄は 8.1.9 だが、検出した版は 8.1.7 |
| B-incomplete | JSP のモジュールがない EAP_HOME は使えない理由を示す | False/True | False/True | 合格 | モジュール io.undertow.jsp が見つからない（この EAP_HOME では JSP をコンパイルできない） / モジュール org.eclipse.jdt.ecj が見つからない（この EAP_HOME では JSP をコンパイルできない） |
| B-stale | 親の CLASSPATH・JAVA_TOOL_OPTIONS・古い生成物に影響されない | 完全測定/False/True | 完全測定/False/True | 合格 | <作業場所>\Product-Wrong\out-Wrong\JspAudit_hostile_20261228_234814\data\result.json |
| B-home-unchanged | EAP_HOME に何も書き込まない | 0 | 0 | 合格 |  |

## Live-810

| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |
|---|---|---|---|---|---|
| Live-810-8.1.0-success | 8.1.0: サーバーで翻訳できたページと、ツールで測定できたページが一致 |  |  | 合格 | <作業場所>\out-Live-810\JspAudit_live2_20261228_234928\data\result.json |
| Live-810-8.1.0-length | 8.1.0: 全メソッドの code_length がサーバーの class と一致（32 対象・34 class） |  |  | 合格 | <作業場所>\out-Live-810\JspAudit_live2_20261228_234928\data\result.json |
| Live-810-8.1.0-bytes | 8.1.0: class 全体の bytes も一致 |  |  | 合格 | <作業場所>\out-Live-810\JspAudit_live2_20261228_234928\data\result.json |
| Live-810-8.1.0-count | 8.1.0: 比較した class が 1 つ以上ある | True | True | 合格 |  |

## Live-819

| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |
|---|---|---|---|---|---|
| Live-819-8.1.9-success | 8.1.9: サーバーで翻訳できたページと、ツールで測定できたページが一致 |  |  | 合格 | <作業場所>\out-Live-819\JspAudit_live2_20261228_234928\data\result.json |
| Live-819-8.1.9-length | 8.1.9: 全メソッドの code_length がサーバーの class と一致（31 対象・33 class） |  |  | 合格 | <作業場所>\out-Live-819\JspAudit_live2_20261228_234928\data\result.json |
| Live-819-8.1.9-bytes | 8.1.9: class 全体の bytes も一致 |  |  | 合格 | <作業場所>\out-Live-819\JspAudit_live2_20261228_234928\data\result.json |
| Live-819-8.1.9-count | 8.1.9: 比較した class が 1 つ以上ある | True | True | 合格 |  |

## LiveCustom-810

| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |
|---|---|---|---|---|---|
| LiveCustom-810-8.1.0-success | 8.1.0: サーバーで翻訳できたページと、ツールで測定できたページが一致 |  |  | 合格 | <作業場所>\out-LiveCustom-810\JspAudit_live2_20261228_234928\data\result.json |
| LiveCustom-810-8.1.0-length | 8.1.0: 全メソッドの code_length がサーバーの class と一致（34 対象・36 class） |  |  | 合格 | <作業場所>\out-LiveCustom-810\JspAudit_live2_20261228_234928\data\result.json |
| LiveCustom-810-8.1.0-bytes | 8.1.0: class 全体の bytes も一致 |  |  | 合格 | <作業場所>\out-LiveCustom-810\JspAudit_live2_20261228_234928\data\result.json |
| LiveCustom-810-8.1.0-count | 8.1.0: 比較した class が 1 つ以上ある | True | True | 合格 |  |

## LiveCustom-819

| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |
|---|---|---|---|---|---|
| LiveCustom-819-8.1.9-success | 8.1.9: サーバーで翻訳できたページと、ツールで測定できたページが一致 |  |  | 合格 | <作業場所>\out-LiveCustom-819\JspAudit_live2_20261228_234928\data\result.json |
| LiveCustom-819-8.1.9-length | 8.1.9: 全メソッドの code_length がサーバーの class と一致（34 対象・36 class） |  |  | 合格 | <作業場所>\out-LiveCustom-819\JspAudit_live2_20261228_234928\data\result.json |
| LiveCustom-819-8.1.9-bytes | 8.1.9: class 全体の bytes も一致 |  |  | 合格 | <作業場所>\out-LiveCustom-819\JspAudit_live2_20261228_234928\data\result.json |
| LiveCustom-819-8.1.9-count | 8.1.9: 比較した class が 1 つ以上ある | True | True | 合格 |  |

## Bat

| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |
|---|---|---|---|---|---|
| G-bat-path | 日本語・空白・括弧・&・% を含む場所の BAT から、実コンパイルして Excel を出力する | 0/True | 0/True | 合格 | <作業場所>\Bat\試験 用 (A&B) 100%\出力 (結果&記録)\JspAudit_container_20261229_035016\JspAudit_container_20261229_035016.xlsx |
| G-bat-exit | BAT が PowerShell 側の終了コード（4: 指定の誤り）を返す | 4 | 4 | 合格 |  |
| G-jar-broken | 同梱の JAR のテキストが途中で切れているとき、使わずに理由と対処を示し、棚卸しだけの報告書を出して 1 を返す | 1/True/True | 1/True/True | 合格 | 復元できない: Base64 として読めない（ファイルが壊れている）: <作業場所>\Bat\試験 用 (A&B) 100%\engine\helper\jspaudit-boot.jar.b64 |
| G-policy-ask | 実行ポリシーが Restricted（Windows の初期状態）のとき、日本語で説明して確認する。N なら何もしない | True/False/5 | True/False/5 | 合格 |  |
| G-policy-args | 同じ状態で引数付きのときは、確認せずに対処を示し、測定結果の 1 と紛れない終了コード 5 を返す | True/5 | True/5 | 合格 |  |
| G-policy-signed | 署名を必須とするポリシー（AllSigned）のとき、組織への依頼を案内する | True/5 | True/5 | 合格 |  |
| G-motw-help | インターネットから入手した印（Zone.Identifier）が残っているとき、ブロック解除の手順を示す | True/5 | True/5 | 合格 |  |
| G-bat-alone | ZIP を展開せずに実行したとき、展開を促して 4 を返す | True/4 | True/4 | 合格 |  |
| G-incomplete | ファイルが欠けているとき、画面を開かず理由を示して 4 を返す | True/4 | True/4 | 合格 |  |

## Zip

| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |
|---|---|---|---|---|---|
| A-zip-extract | エクスプローラーの機能で、日本語・空白・括弧・& を含む場所へ全ファイルを展開でき、SHA-256 が一覧と一致する | 164/0 | 164/0 | 合格 | <作業場所>\配布 確認 (A&B)\JspAudit_v1.0.0 |
| A-zip-text | JAR や Excel などのバイナリを含まず、すべてテキスト | 0 | 0 | 合格 | Base64 にした JAR は 27 個  |
| A-zip-clean | 製品の JAR・取得キャッシュ・作業データ・WAR を含まない | 0/False/0 | 0/False/0 | 合格 | 27 個の JAR |
| A-zip-compile | 配布 ZIP と JDK だけで、JSP の実コンパイルと計測に成功する | 1/完全測定/True | 1/完全測定/True | 合格 | M=63823、<作業場所>\出力 (結果&記録)\JspAudit_main_20261229_040012\JspAudit_main_20261229_040012.xlsx |
| A-zip-offline | 実行中、ツールのプロセス（5 個）は TCP 接続を開かない（90 回採取） | 0 | 0 | 合格 |  |
| A-zip-jars | 読み込んだ JAR は、すべて ZIP の Base64 から作業フォルダーへ復元したもの（日本語・空白・括弧・&・% を含む場所） | 0 | 0 | 合格 |  |
| A-zip-readonly | 実行しても、展開したファイルは変わらず、増えない | 164/0 | 164/0 | 合格 |  |
| A-zip-nonet | 実行時のソースに、ネットワークへ接続する処理がない |  |  | 合格 |  |

## Gui

| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |
|---|---|---|---|---|---|
| G-gui | BAT のダブルクリック → WAR 指定 → 環境チェック → 解析開始 → 完了 → 画面を閉じる（場所: &lt;ツール>） | 完了しました。/0/1 | 完了しました。/0/1 | 合格 | <作業場所>\shots |
| G-gui-policy | この PC の実行ポリシー（Restricted）のまま開ける。初期状態の Restricted なら、確認に Y と答えて開く | Y を押した | Y を押した | 合格 |  |
| G-gui-measured | 画面から実コンパイルした結果に、実測値がある | 完全測定 | 完全測定 | 合格 |  |
| G-gui-label | 参考測定であることを、画面のどのタブでも見える位置に表示する | 公開版で実測・EAP への適用は参考（JBoss EAP 製品では測定しない） | 公開版で実測・EAP への適用は参考（JBoss EAP 製品では測定しない） | 合格 |  |
| G-gui-excel | 「Excel を開く」で報告書が開く | True | True | 合格 | JspAudit_container_20261229_035546.xlsx - Excel |
| F-gui-cancel | 画面の「中止」で止まり、途中結果と未処理数を残す | 中止しました。ここまでの結果を出力しました。/1/True | 中止しました。ここまでの結果を出力しました。/1/True | 合格 | 未処理 27 件 |
| F-gui-process | 中止した後に、起動した JVM を残さない | 0 | 0 | 合格 |  |
| A-gui-untrusted | 信頼確認で「いいえ」なら、コンパイルせず棚卸しだけを行う | 完了しました。/False/1 | 完了しました。/False/1 | 合格 |  |

## Excel

| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |
|---|---|---|---|---|---|
| G-mono-サンプル sample_products.xlsx | 配色が白・黒・グレーだけで、マクロも外部リンクもない: サンプル sample_products.xlsx | /0 | /0 | 合格 |  |
| G-excel-サンプル sample_products.xlsx | Excel で修復なしに開く。全セル Meiryo UI、結合・数式なし、固定・フィルター・A4・印刷見出しあり、概要は 1 枚: サンプル sample_products.xlsx | OK | OK | 合格 | Excel 16.0 で開いた: sample_products.xlsx（9 シート） |
| G-mono-サンプル sample_public-only.xlsx | 配色が白・黒・グレーだけで、マクロも外部リンクもない: サンプル sample_public-only.xlsx | /0 | /0 | 合格 |  |
| G-excel-サンプル sample_public-only.xlsx | Excel で修復なしに開く。全セル Meiryo UI、結合・数式なし、固定・フィルター・A4・印刷見出しあり、概要は 1 枚: サンプル sample_public-only.xlsx | OK | OK | 合格 | Excel 16.0 で開いた: sample_public-only.xlsx（9 シート） |
| G-mono-コンパイルなし（棚卸しのみ） | 配色が白・黒・グレーだけで、マクロも外部リンクもない: コンパイルなし（棚卸しのみ） | /0 | /0 | 合格 |  |
| G-excel-コンパイルなし（棚卸しのみ） | Excel で修復なしに開く。全セル Meiryo UI、結合・数式なし、固定・フィルター・A4・印刷見出しあり、概要は 1 枚: コンパイルなし（棚卸しのみ） | OK | OK | 合格 | Excel 16.0 で開いた: JspAudit_main_20261229_035108.xlsx（9 シート） |
| G-mono-壊れた WAR | 配色が白・黒・グレーだけで、マクロも外部リンクもない: 壊れた WAR | /0 | /0 | 合格 |  |
| G-excel-壊れた WAR | Excel で修復なしに開く。全セル Meiryo UI、結合・数式なし、固定・フィルター・A4・印刷見出しあり、概要は 1 枚: 壊れた WAR | OK | OK | 合格 | Excel 16.0 で開いた: JspAudit_broken_20261229_035113.xlsx（9 シート） |
| G-mono-JSP がない WAR | 配色が白・黒・グレーだけで、マクロも外部リンクもない: JSP がない WAR | /0 | /0 | 合格 |  |
| G-excel-JSP がない WAR | Excel で修復なしに開く。全セル Meiryo UI、結合・数式なし、固定・フィルター・A4・印刷見出しあり、概要は 1 枚: JSP がない WAR | OK | OK | 合格 | Excel 16.0 で開いた: JspAudit_empty_20261229_035122.xlsx（9 シート） |
