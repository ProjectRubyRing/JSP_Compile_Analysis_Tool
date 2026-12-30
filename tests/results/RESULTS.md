# 検証結果

合格 306、不合格 0、未実施 6（19 組）。

## 実行環境

| 項目 | 内容 |
|---|---|
| OS | Microsoft Windows NT 10.0.26300.0 |
| PowerShell | Desktop 5.1.26100.10248、CLR 4.0.30319.42000 |
| JDK | Oracle Corporation 17.0.11+7-LTS-207 |
| Excel | 16.0.20817.20000（x64） |

通常の試験では試験用の ZIP を使います。製品 ZIP による検証の実施状況は Modes-Zip を参照してください。
各組の最終実行結果をまとめています。実行日時が異なる組や、今回再実施していない過去の実機試験を含む場合があります。

## 組ごとの結果

| 組 | 内容 | 合格 | 不合格 | 未実施 | 実行日時 |
|---|---|---:|---:|---:|---|
| Unit | 単体試験（class、しきい値、診断、比較、測定方式） | 93 | 0 | 0 | 2026-12-30 03:44:29 |
| Compile | 試験用 ZIP でのコンパイルと帳票の照合 | 72 | 0 | 0 | 2026-12-30 03:45:14 |
| Passive-NoJdk | JDK なし・コンパイルを許可しない場合（A） | 7 | 0 | 0 | 2026-12-30 03:44:37 |
| Passive-Input | 壊れた WAR、JSP なし、危険なパス、servlet-container の選択（C・F） | 18 | 0 | 0 | 2026-12-30 03:45:15 |
| Passive-Output | 出力先・指定の誤り・同時実行・しきい値（F） | 6 | 0 | 0 | 2026-12-30 03:45:54 |
| Existing-Provenance | 既存 class・ログの取込と出所の確認 | 13 | 0 | 0 | 2026-12-30 03:45:59 |
| Existing-Damaged | 欠け・破損・重複、WAR 内の事前コンパイル済み class（F） | 4 | 0 | 0 | 2026-12-30 03:46:15 |
| Existing-Mapping | SMAP がない class の対応付け | 3 | 0 | 0 | 2026-12-30 03:46:39 |
| Trap-Stuck | 応答しない JSP・JVM を落とす JSP（F） | 4 | 0 | 0 | 2026-12-30 03:46:51 |
| Trap-Cancel | 中止と再実行（F） | 4 | 0 | 0 | 2026-12-30 03:46:52 |
| Live-810 | 稼働中の EAP 8.1.0 が生成した class との照合（B） | 4 | 0 | 0 | 2026-12-28 23:49:38 |
| Live-819 | 稼働中の EAP 8.1.9 が生成した class との照合（B） | 4 | 0 | 0 | 2026-12-28 23:49:38 |
| LiveCustom-810 | 同、JSP 設定を変えた EAP 8.1.0（B） | 4 | 0 | 0 | 2026-12-28 23:49:38 |
| LiveCustom-819 | 同、JSP 設定を変えた EAP 8.1.9（B） | 4 | 0 | 0 | 2026-12-28 23:49:38 |
| Bat | 起動用 BAT: 特殊文字を含むパス、終了コード、実行ポリシーの案内（G） | 8 | 0 | 0 | 2026-12-30 03:48:24 |
| Modes-Estimate | 憶測モードと ZIP による実測の比較 | 22 | 0 | 0 | 2026-12-30 03:49:21 |
| Modes-Zip | ZIP の検査と実測 | 23 | 0 | 1 | 2026-12-30 03:50:39 |
| Zip | 配布 ZIP だけでの動作（A・G） | 8 | 0 | 0 | 2026-12-30 03:44:07 |
| Excel | Excel 実機での表示・印刷・修復の確認（G） | 5 | 0 | 5 | 2026-12-30 03:51:15 |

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
| U-zip-duplicate | 同じ名前のエントリを含む ZIP を、展開せずに拒否する | True | True | 合格 |  |
| U-zip-version | 異常に大きい版番号を含むマニフェストは ZIP の検査エラーとして扱う | True | True | 合格 |  |
| U-extra-paths | 追加依存の相対パスは起動時の場所を基準にする | &lt;ツール>\lib one.jar\|&lt;ツール>\sub\two.jar | &lt;ツール>\lib one.jar\|&lt;ツール>\sub\two.jar | 合格 |  |
| U-mode-default | ZIP がない場合は推定する | Estimate | Estimate | 合格 |  |
| U-mode-zip | ZIP があれば実測する | Zip | Zip | 合格 |  |
| U-mode-explicit | 明示した方式を優先する | Estimate | Estimate | 合格 |  |
| U-mode-invalid | 未対応の測定方式は受け付けない | True | True | 合格 |  |
| U-mode-cli | CLI の選択肢は 2 つだけ | Estimate,Zip | Estimate,Zip | 合格 |  |
| U-mode-gui | 画面の選択肢は CLI と同じ | Estimate,Zip | Estimate,Zip | 合格 |  |
| U-estimate-failed | 両版の推定に失敗した場合は新版の原因を優先して表示する | True | True | 合格 |  |
| U-estimate-one | 旧版だけ推定できた場合は旧版の値を表示する | True | True | 合格 |  |

## Compile

| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |
|---|---|---|---|---|---|
| A-exit | 失敗や超過を含む WAR でも最後まで完了（終了コード 1） | 1 | 1 | 合格 | <作業場所>\Compile\out-compile\JspAudit_main_20261230_034445\data\result.json |
| A-class | 生成 class が実在し、code_length が得られる | True/True/True | True/True/True | 合格 | <作業場所>\Compile\work-compile\20261230-034445-13856d\lane_new\scratch\r1\b2\org\apache\jsp\view\a_jsp.class |
| A-engine | 両版の ZIP に指定した Jastow を読み込む | 2.2.8.Final,2.2.10.Final | 2.2.8.Final,2.2.10.Final | 合格 | <作業場所>\Compile\out-compile\JspAudit_main_20261230_034445\data\result.json |
| A-not-copied | 2 構成は別々に実測（同じ結果の複写ではない） | True | True | 合格 | <作業場所>\Compile\out-compile\JspAudit_main_20261230_034445\data\result.json |
| A-war-unchanged | 原本の WAR を変更しない | B033318416C6047976250AEBC9B1918B14365A67A5A643D78E6CC63DFFD6985F | B033318416C6047976250AEBC9B1918B14365A67A5A643D78E6CC63DFFD6985F | 合格 |  |
| C-/日本語/一覧 表示.jsp | 日本語・空白・BOM・CRLF を完全測定できる | 完全測定 | 完全測定 | 合格 | <作業場所>\Compile\out-compile\JspAudit_main_20261230_034445\data\result.json |
| C-/legacy/sjis.jsp | CP932（①を含む） を完全測定できる | 完全測定 | 完全測定 | 合格 | <作業場所>\Compile\out-compile\JspAudit_main_20261230_034445\data\result.json |
| C-/view/a.jsp | 同名別階層（view） を完全測定できる | 完全測定 | 完全測定 | 合格 | <作業場所>\Compile\out-compile\JspAudit_main_20261230_034445\data\result.json |
| C-/admin/a.jsp | 同名別階層（admin） を完全測定できる | 完全測定 | 完全測定 | 合格 | <作業場所>\Compile\out-compile\JspAudit_main_20261230_034445\data\result.json |
| C-/view/A.jsp | 大小文字だけ違う名前 を完全測定できる | 完全測定 | 完全測定 | 合格 | <作業場所>\Compile\out-compile\JspAudit_main_20261230_034445\data\result.json |
| C-/WEB-INF/jsp/hidden.jsp | WEB-INF 配下 を完全測定できる | 完全測定 | 完全測定 | 合格 | <作業場所>\Compile\out-compile\JspAudit_main_20261230_034445\data\result.json |
| C-/doc/page.jspx | JSPX と jsp:directive.include を完全測定できる | 完全測定 | 完全測定 | 合格 | <作業場所>\Compile\out-compile\JspAudit_main_20261230_034445\data\result.json |
| C-/named/entry.page | web.xml の jsp-file を完全測定できる | 完全測定 | 完全測定 | 合格 | <作業場所>\Compile\out-compile\JspAudit_main_20261230_034445\data\result.json |
| C-/extra/report.mapped | jsp-property-group の追加拡張子 を完全測定できる | 完全測定 | 完全測定 | 合格 | <作業場所>\Compile\out-compile\JspAudit_main_20261230_034445\data\result.json |
| C-/lib/from-jar.jsp | JAR の META-INF/resources を完全測定できる | 完全測定 | 完全測定 | 合格 | <作業場所>\Compile\out-compile\JspAudit_main_20261230_034445\data\result.json |
| C-/tag/jstl.jsp | JSTL を完全測定できる | 完全測定 | 完全測定 | 合格 | <作業場所>\Compile\out-compile\JspAudit_main_20261230_034445\data\result.json |
| C-/tag/scripting-var.jsp | TagExtraInfo とスクリプト変数・useBean を完全測定できる | 完全測定 | 完全測定 | 合格 | <作業場所>\Compile\out-compile\JspAudit_main_20261230_034445\data\result.json |
| C-/tag/tagfile.jsp | タグファイル（WAR と JAR） を完全測定できる | 完全測定 | 完全測定 | 合格 | <作業場所>\Compile\out-compile\JspAudit_main_20261230_034445\data\result.json |
| C-/WEB-INF/tags/box.tag | 共有タグ（WAR） を完全測定できる | 完全測定 | 完全測定 | 合格 | <作業場所>\Compile\out-compile\JspAudit_main_20261230_034445\data\result.json |
| C-/WEB-INF/tags/xml.tagx | 共有タグ（XML 形式の .tagx） を完全測定できる | 完全測定 | 完全測定 | 合格 | <作業場所>\Compile\out-compile\JspAudit_main_20261230_034445\data\result.json |
| C-WEB-INF/lib/test-tags.jar!/META-INF/tags/panel.tag | 共有タグ（JAR） を完全測定できる | 完全測定 | 完全測定 | 合格 | <作業場所>\Compile\out-compile\JspAudit_main_20261230_034445\data\result.json |
| C-case | 大小文字違いの 2 ページが混ざらない（クラス名とハッシュが別） | org.apache.jsp.view.a_jsp/org.apache.jsp.view.A_jsp/True | org.apache.jsp.view.a_jsp/org.apache.jsp.view.A_jsp/True | 合格 | <作業場所>\Compile\out-compile\JspAudit_main_20261230_034445\data\result.json |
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
| E-newly | ZIP の実測で「旧構成で成功 → 新構成で超過」を検出 | /limit/new-over.jsp | /limit/new-over.jsp | 合格 | <作業場所>\Compile\out-compile\JspAudit_main_20261230_034445\data\result.json |
| E-java-saved | 失敗した生成 Java を残せる | True | True | 合格 |  |
| E-steps-old | 段階を上げると、95% 以上の成功例と実際の超過の両方が出る。超過に数値は出ず、後のページも続く（old） | True/True/0/完全測定 | True/True/0/完全測定 | 合格 | 最大の成功 65503、超過 7 件 |
| E-steps-new | 段階を上げると、95% 以上の成功例と実際の超過の両方が出る。超過に数値は出ず、後のページも続く（new） | True/True/0/完全測定 | True/True/0/完全測定 | 合格 | 最大の成功 65503、超過 9 件 |
| A-total-old | 状態別の合計が対象数と一致（old） | 51 | 51 | 合格 |  |
| A-total-new | 状態別の合計が対象数と一致（new） | 51 | 51 | 合格 |  |
| D-independent | 実生成 class の code_length が、独立した Java 実装の読取り結果と全件一致（36 classes, 359 methods） | 359/0 | 359/0 | 合格 | <作業場所>\Compile\independent.tsv |
| D-javap | javap で見た最後の命令（return、1 byte）の位置とも矛盾しない | 63823/return | 63823/return | 合格 | <作業場所>\Compile\work-compile\20261230-034445-13856d\lane_new\scratch\r1\b1\org\apache\jsp\limit\near_002d95_jsp.class |
| C-ties | 最大が同じ長さで 2 つあるとき、両方に最大の印を付ける | t1,t2/1 | t1,t2/1 | 合格 | <作業場所>\Compile\out-compile\JspAudit_main_20261230_034445\JspAudit_main_20261230_034445.xlsx |
| G-methods | 06 の行数と code_length の合計が元データと一致 | 727/1203160 | 727/1203160 | 合格 | <作業場所>\Compile\out-compile\JspAudit_main_20261230_034445\JspAudit_main_20261230_034445.xlsx |
| G-list | 04 の全行（107 行）が元データと一致し、残り = 65,535 − M | 0 | 0 | 合格 | <作業場所>\Compile\out-compile\JspAudit_main_20261230_034445\JspAudit_main_20261230_034445.xlsx |
| G-derived | 06 の残りと使用率（丸め前の値）を再計算して一致 | 0 | 0 | 合格 |  |
| G-names | 日本語のファイル名が ? に化けた値を、どのシートにも出さない | 0 | 0 | 合格 |  |
| G-sheets | 9 シートがそろう | 01_調査概要,02_版間比較,03_優先調査,04_JSP一覧,05_クラス明細,06_メソッド明細,07_取込関係,08_エラー・未測定,09_実行条件 | 01_調査概要,02_版間比較,03_優先調査,04_JSP一覧,05_クラス明細,06_メソッド明細,07_取込関係,08_エラー・未測定,09_実行条件 | 合格 |  |
| E-product-newly | ZIP で「8.1.0 で成功 → 8.1.9 でメソッド長超過」 | 1/61951/上限超過・コンパイル失敗/差は空欄 | 1/61951/上限超過・コンパイル失敗/差は空欄 | 合格 | 旧版では上限内（最大 61,951 バイト、残り 3,584 バイト）でしたが、新版では _jspService(HttpServletRequest, HttpServletResponse) が上限を超えます。 |
| E-product-danger | ZIP で「通常 → 危険」。差は 8.1.9 − 8.1.0 | 3/22032 | 3/22032 | 合格 | 旧版は「通常」、新版は「危険」です（残り 2,084 バイト、旧版との差 +22,032 バイト）。 |
| B-sign | 全行の差分の符号と値を再計算して一致 | 0 | 0 | 合格 |  |
| G-02-diff | 02 の差分（50 行）が元データと一致し、測れない行は空欄 | 0 | 0 | 合格 | <作業場所>\Compile\out-compile\JspAudit_main_20261230_034445\JspAudit_main_20261230_034445.xlsx |
| G-02-order | 02 の並び順 | 旧成功→新メソッド長超過,その他のメソッド長超過,新版で危険域に移行,危険・警告・注意,その他,要確認 | 旧成功→新メソッド長超過,その他のメソッド長超過,新版で危険域に移行,危険・警告・注意,その他,要確認 | 合格 | <作業場所>\Compile\out-compile\JspAudit_main_20261230_034445\JspAudit_main_20261230_034445.xlsx |
| G-01-zip | 実測だけの概要に推定の案内を混ぜない | True/False | True/False | 合格 |  |

## Passive-NoJdk

| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |
|---|---|---|---|---|---|
| A-nojdk | JDK がなくても終了せず、棚卸しと Excel 出力ができる | 1/True | 1/True | 合格 | <作業場所>\Passive-NoJdk\out-passive\JspAudit_main_20261230_034435\JspAudit_main_20261230_034435.xlsx |
| A-nojdk-row | 原本 bytes を出し、メソッド長は未測定、必要条件を示す | 未測定/True/True | 未測定/True/True | 合格 | メソッド長は未測定。必要条件: JDK 21 の指定と WAR の信頼確認、または既存 class の取込 |
| A-nojdk-overview | 未測定を「問題なし」と表示しない。原本の大きい順は参考と明記 | True/True | True/True | 合格 |  |
| A-nojdk-include | 受動走査で取込関係を出す（コメント内は拾わない・推定と明記） | 1//WEB-INF/inc/big.jspf/受動走査（推定） | 1//WEB-INF/inc/big.jspf/受動走査（推定） | 合格 |  |
| A-nojdk-bom | BOM と pageEncoding を記録 | UTF-8/UTF-8 | UTF-8/UTF-8 | 合格 |  |
| A-nojdk-bytes | 原本 bytes は ZipArchiveEntry.Length と全件一致 | 0 | 0 | 合格 |  |
| A-untrusted | 信頼の確認がなければ、JDK があってもコンパイルしない | 0/False | 0/False | 合格 | <作業場所>\Passive-NoJdk\out-passive\JspAudit_main_20261230_034436\data\result.json |

## Passive-Input

| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |
|---|---|---|---|---|---|
| F-broken | 壊れた WAR: 理由を示して終了コード 2、報告書は残す | 2/True/True | 2/True/True | 合格 | ZIP の終端レコードが見つからない（WAR が壊れているか、ZIP 形式ではない） |
| F-broken-summary | WAR の破損を対象なしと誤って案内しない | True/False | True/False | 合格 |  |
| F-ear | EAR を選んだ場合は、中の WAR を指定するよう案内する | True | True | 合格 |  |
| F-empty | JSP がない WAR: その旨を示して正常に終える | 0/翻訳対象の JSP が WAR 内にない | 0/翻訳対象の JSP が WAR 内にない | 合格 | <作業場所>\Passive-Input\out-passive\JspAudit_empty_20261230_034454\JspAudit_empty_20261230_034454.xlsx |
| F-empty-summary | JSP がない場合に全件測定したかのような案内を出さない | True/False | True/False | 合格 |  |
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
| F-threshold-custom | 変更したしきい値で判定する | 注意/警告 | 注意/警告 | 合格 | <作業場所>\Passive-Output\out-passive\JspAudit_main_20261230_034516\data\result.json |

## Existing-Provenance

| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |
|---|---|---|---|---|---|
| X-verified | EAP も JDK もなしで、出所を確認できた生成物を該当版として使う | old/new | old/new | 合格 | <作業場所>\Existing-Provenance\out-existing\JspAudit_main_20261230_034556_4\data\result.json |
| X-diff | 既存生成物どうしで差分を計算し、方式を明示 | 比較可（既存生成物を含む）/22032/3 | 比較可（既存生成物を含む）/22032/3 | 合格 | 旧版は「通常」、新版は「危険」です（残り 2,084 バイト、旧版との差 +22,032 バイト）。 |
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
| X-precompiled | WAR 内の事前コンパイル済み class を別枠で測り、再コンパイルとの差を示す | 完全測定/41419/22032 | 完全測定/41419/22032 | 合格 | <作業場所>\Existing-Damaged\out-existing\JspAudit_precompiled_20261230_034602\JspAudit_precompiled_20261230_034602.xlsx |

## Existing-Mapping

| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |
|---|---|---|---|---|---|
| X-smap-stage | SMAP の有無は class 全体 bytes だけに影響し、差は SMAP 属性分。code_length は同じ | True/True/ECJ 出力そのまま（SMAP 抑止） | True/True/ECJ 出力そのまま（SMAP 抑止） | 合格 | 差 119 bytes、SMAP 属性 96 bytes |
| X-unknown | クラス名の規則だけでは対応を断定せず、候補と理由を記録 | True/True | True/True | 合格 | JSP との対応を確定できない。候補: /limit/near-95.jsp（根拠はクラス命名規則だけ。SMAP・対応表・web.xml の裏付けがない） |
| X-csv | 対応表 CSV を指定すれば対応が確定する | 完全測定/対応表/完全測定 | 完全測定/対応表/完全測定 | 合格 |  |

## Trap-Stuck

| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |
|---|---|---|---|---|---|
| F-hang-old | タイムアウト: 該当の 1 件だけを失敗にし、残り 6 件は測定する | その他の失敗/True/6 | その他の失敗/True/6 | 合格 | コンパイルが 10 秒以内に終わらないため打ち切った |
| F-hang-new | タイムアウト: 該当の 1 件だけを失敗にし、残り 6 件は測定する | その他の失敗/True/6 | その他の失敗/True/6 | 合格 | コンパイルが 10 秒以内に終わらないため打ち切った |
| F-halt-old | JVM の強制終了: 該当の 1 件だけを失敗にし、残り 6 件は測定する | その他の失敗/True/6 | その他の失敗/True/6 | 合格 | JVM が異常終了した（終了コード 77） |
| F-halt-new | JVM の強制終了: 該当の 1 件だけを失敗にし、残り 6 件は測定する | その他の失敗/True/6 | その他の失敗/True/6 | 合格 | JVM が異常終了した（終了コード 77） |

## Trap-Cancel

| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |
|---|---|---|---|---|---|
| F-cancel | 中止: 途中結果を残し、未処理数を明示して Excel も出力 | True/中止/True/True/29 | True/中止/True/True/29 | 合格 | 利用者が中止した。未処理 25 件（処理済み 4、未処理 25） |
| F-cancel-process | 中止すると、この実行で起動した JVM が終了する | 1/0 | 1/0 | 合格 |  |
| F-cancel-exit | 中止の終了コードは 3 | 3 | 3 | 合格 |  |
| F-restart | 中止後に同じ指定で再実行すると、最後まで完了する | 完了/完了 | 完了/完了 | 合格 | <作業場所>\Trap-Cancel\out-trap\JspAudit_steps_20261230_034638\data\result.json |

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
| G-bat-path | 日本語・空白・括弧・&・% を含む場所の BAT から、推定して Excel を出力する | 0/True | 0/True | 合格 | <作業場所>\Bat\試験 用 (A&B) 100% a6f379\出力 (結果&記録)\JspAudit_container_20261230_034733\JspAudit_container_20261230_034733.xlsx |
| G-bat-exit | BAT が PowerShell 側の終了コード（4: 指定の誤り）を返す | 4 | 4 | 合格 |  |
| G-policy-ask | 実行ポリシーが Restricted（Windows の初期状態）のとき、日本語で説明して確認する。N なら何もしない | True/False/5 | True/False/5 | 合格 |  |
| G-policy-args | 同じ状態で引数付きのときは、確認せずに対処を示し、測定結果の 1 と紛れない終了コード 5 を返す | True/5 | True/5 | 合格 |  |
| G-policy-signed | 署名を必須とするポリシー（AllSigned）のとき、組織への依頼を案内する | True/5 | True/5 | 合格 |  |
| G-motw-help | インターネットから入手した印（Zone.Identifier）が残っているとき、ブロック解除の手順を示す | True/5 | True/5 | 合格 |  |
| G-bat-alone | ZIP を展開せずに実行したとき、展開を促して 4 を返す | True/4 | True/4 | 合格 |  |
| G-incomplete | ファイルが欠けているとき、画面を開かず理由を示して 4 を返す | True/4 | True/4 | 合格 |  |

## Modes-Estimate

| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |
|---|---|---|---|---|---|
| H-main-run | 方式を省略すると憶測モードで完了する（main.war） | 1/完了,完了 | 1/完了,完了 | 合格 | <作業場所>\Modes-Estimate\out\JspAudit_main_20261230_034706\data\result.json |
| H-main-zip | 比較元の ZIP でも両版の測定が完了する（main.war） | 完了,完了 | 完了,完了 | 合格 | <作業場所>\Modes-Estimate\out\JspAudit_main_20261230_034711\data\result.json |
| H-main-state-Old | 成功・上限超過・失敗の判定が zip モードと一致する（main.war、51 件） |  |  | 合格 | <作業場所>\Modes-Estimate\out\JspAudit_main_20261230_034706\data\result.json |
| H-main-state-New | 成功・上限超過・失敗の判定が zip モードと一致する（main.war、51 件） |  |  | 合格 | <作業場所>\Modes-Estimate\out\JspAudit_main_20261230_034706\data\result.json |
| H-patterns-run | 方式を省略すると憶測モードで完了する（patterns.war） | 0/完了,完了 | 0/完了,完了 | 合格 | <作業場所>\Modes-Estimate\out\JspAudit_patterns_20261230_034705\data\result.json |
| H-patterns-zip | 比較元の ZIP でも両版の測定が完了する（patterns.war） | 完了,完了 | 完了,完了 | 合格 | <作業場所>\Modes-Estimate\out\JspAudit_patterns_20261230_034711\data\result.json |
| H-patterns-state-Old | 成功・上限超過・失敗の判定が zip モードと一致する（patterns.war、11 件） |  |  | 合格 | <作業場所>\Modes-Estimate\out\JspAudit_patterns_20261230_034705\data\result.json |
| H-patterns-state-New | 成功・上限超過・失敗の判定が zip モードと一致する（patterns.war、11 件） |  |  | 合格 | <作業場所>\Modes-Estimate\out\JspAudit_patterns_20261230_034705\data\result.json |
| H-steps-run | 方式を省略すると憶測モードで完了する（steps.war） | 1/完了,完了 | 1/完了,完了 | 合格 | <作業場所>\Modes-Estimate\out\JspAudit_steps_20261230_034706\data\result.json |
| H-steps-zip | 比較元の ZIP でも両版の測定が完了する（steps.war） | 完了,完了 | 完了,完了 | 合格 | <作業場所>\Modes-Estimate\out\JspAudit_steps_20261230_034713\data\result.json |
| H-steps-state-Old | 成功・上限超過・失敗の判定が zip モードと一致する（steps.war、29 件） |  |  | 合格 | <作業場所>\Modes-Estimate\out\JspAudit_steps_20261230_034706\data\result.json |
| H-steps-state-New | 成功・上限超過・失敗の判定が zip モードと一致する（steps.war、29 件） |  |  | 合格 | <作業場所>\Modes-Estimate\out\JspAudit_steps_20261230_034706\data\result.json |
| H-error | 最大メソッドの誤差が 2% 以内（133 件。同じ値 97 件、平均 0.043%、最大 1.57%: /scriptlet.jsp 1528 → 1552） | True | True | 合格 | /scriptlet.jsp 1528 → 1552 ; /scriptlet.jsp 1528 → 1552 ; /tags.jsp 933 → 930 ; /tags.jsp 1060 → 1057 ; /big250.jsp 10049 → 10077 ; /big250.jsp 10049 → 10077 ; /big500.jsp 19799 → 19854 ; /big500.jsp 19799 → 19854 ; /big60.jsp 2644 → 2651 ; /big60.jsp 2644 → 2651 |
| H-no-engine | Jastow と ECJ を読み込まずに推定する | False/0 | False/0 | 合格 |  |
| H-blank | 推定結果を製品実測値に転記しない | estOld,estNew/0 | estOld,estNew/0 | 合格 |  |
| H-over | 上限を超えた JSP には、推定の大きさを示す | True | True | 合格 | メソッド長超過: メソッド _jspService(HttpServletRequest, HttpServletResponse) が上限の 65,535 バイトを超える（推定 67,421 バイト）／生成 Java の行数内訳（参考）: /limit/over.jsp 8,401 行 |
| H-console | 画面の出力で、推定値であることを示す | True | True | 合格 |   憶測モードのメソッド長は推定値です。上限に近い JSP は zip モードで実測してください。 |
| H-report | 全シートに推定値と明記する |  |  | 合格 | <作業場所>\Modes-Estimate\out\JspAudit_main_20261230_034706\JspAudit_main_20261230_034706.xlsx |
| H-diff | 比較シートに推定値だけを表示し、差は新版から旧版を引いた値とする | True/False | True/False | 合格 |  |
| H-no-jdk | JDK のパスが誤っていれば、指定を促す | True | True | 合格 |   [注意] Java: <作業場所>\Modes-Estimate\no-jdk（bin\java.exe がない）          → コンパイルするには JDK 21 のフォルダーを指定する。無くても、棚卸しと既存 class の読取りはできる |
| H-explicit | 明示した憶測モードでは ZIP を開かず、推定プログラムを一度だけ確認する | 0/True/1 | 0/True/1 | 合格 |  |
| H-version | 推定が未対応の新版に対して誤った版の推定値を出さない | 4 | 4 | 合格 |  |

## Modes-Zip

| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |
|---|---|---|---|---|---|
| I-run | 3 つの ZIP で両版を測定できる | 1/完了,完了 | 1/完了,完了 | 合格 | <作業場所>\Modes-Zip\out\JspAudit_main_20261230_034759\data\result.json |
| I-version | zip の中身から版を判定する | 8.1.0,8.1.9 | 8.1.0,8.1.9 | 合格 |  |
| I-jars | 翻訳器・ECJ などは、zip から取り出したものだけを読み込む | 2.2.8.Final,2.2.10.Final/0 | 2.2.8.Final,2.2.10.Final/0 | 合格 |  |
| I-auto | 測定方式を指定しなくても zip を渡せば zip モードになり、新版の 2 つの zip は順序が逆でもよい | 完了,完了 | 完了,完了 | 合格 | <作業場所>\Modes-Zip\out\JspAudit_main_20261230_034821\data\result.json |
| I-cache | 同じ zip は、前に展開したものを使う | 2 | 2 | 合格 |  |
| I-same-old | 再実行しても class が SHA-256 まで一致する（51 件） |  |  | 合格 | <作業場所>\Modes-Zip\out\JspAudit_main_20261230_034759\data\result.json |
| I-same-new | 再実行しても class が SHA-256 まで一致する（51 件） |  |  | 合格 | <作業場所>\Modes-Zip\out\JspAudit_main_20261230_034759\data\result.json |
| I-bad-partial | 測れない指定では理由を示す: 片方の ZIP が壊れている場合の環境チェック | True | True | 合格 | JspAudit 1.0.0<br><br>環境チェック<br>  [OK] WAR: <作業場所>\Modes-Zip\wars\main.war（201,134 bytes、2026-12-30 03:47:00）<br>  [OK] 出力先: <作業場所>\Modes-Zip\out（空き 7,144 MB）<br>  [OK] 作業フォルダー: <作業場所>\Modes-Zip\作業 (zip&class) 100%（空き 7,144 MB）<br>  [注意] Java: Java 17.0.11（Oracle Corporation、17.0.11+7-LTS-207） &lt;JDK>［利用者の指定］<br>         → 推奨は Java 21（EAP 8.1 の主な想定）。実環境と同じ版の指定を勧める<br>  [不可] EAP の ZIP（8.1.0 欄）: cut.zip（cut.zip を zip として読めない（形式が不正か、ダウンロードが途中で切れている可能性があります）。中央ディレクトリの終わりレコードが見つかりません。）<br>         → 本体の ZIP（jboss-eap-8.1.0.zip）を指定する<br>  [OK] EAP の ZIP（8.1.9 欄）: jboss-eap-8.1.9-maven-repository.zip → <作業場所>\Modes-Zip\作業 (zip&class) 100%\eap\63267b119215（検出した版 8.1.9、Jastow 2.2.10.Final、ECJ 3.33.0.v20230218-1114）<br>  [OK] WAR の信頼確認: 利用者が信頼できる WAR と確認した<br>  [OK] エンジン: 製品 8.1.9（zip）: 読込み成功。Jastow 2.2.10.Final / ECJ v20230218-1114, 3.33.0 / Undertow 2.3.26.Final<br><br>採用する測定方式: 製品 8.1.9（zip）<br>  根拠: zip モードでは、指定した ZIP 内の Jastow と ECJ で JSP をコンパイルし、メソッド長を実測します。<br> |
| I-bad-same | 測れない指定では理由を示す: 両版の欄に同じ本体 ZIP を指定 | True | True | 合格 | JspAudit 1.0.0<br><br>環境チェック<br>  [OK] WAR: <作業場所>\Modes-Zip\wars\main.war（201,134 bytes、2026-12-30 03:47:00）<br>  [OK] 出力先: <作業場所>\Modes-Zip\out（空き 7,116 MB）<br>  [OK] 作業フォルダー: <作業場所>\Modes-Zip\作業 (zip&class) 100%（空き 7,116 MB）<br>  [注意] Java: Java 17.0.11（Oracle Corporation、17.0.11+7-LTS-207） &lt;JDK>［利用者の指定］<br>         → 推奨は Java 21（EAP 8.1 の主な想定）。実環境と同じ版の指定を勧める<br>  [OK] EAP の ZIP（8.1.0 欄）: jboss-eap-8.1.0.zip → <作業場所>\Modes-Zip\作業 (zip&class) 100%\eap\d5b9d8031326（検出した版 8.1.0、Jastow 2.2.8.Final、ECJ 3.33.0.v20230218-1114）<br>  [不可] EAP の ZIP（8.1.9 欄）: jboss-eap-8.1.0.zip（旧版と新版に同じ ZIP が指定されています。）<br>         → 比較する版ごとに異なる ZIP を指定する<br>  [OK] WAR の信頼確認: 利用者が信頼できる WAR と確認した<br>  [OK] エンジン: 製品 8.1.0（zip）: 読込み成功。Jastow 2.2.8.Final / ECJ v20230218-1114, 3.33.0 / Undertow 2.3.18.Final<br><br>採用する測定方式: 製品 8.1.0（zip）<br>  根拠: zip モードでは、指定した ZIP 内の Jastow と ECJ で JSP をコンパイルし、メソッド長を実測します。<br> |
| I-bad-duplicate | 測れない指定では理由を示す: 同じリポジトリを 2 回指定 | True | True | 合格 | JspAudit 1.0.0<br><br>環境チェック<br>  [OK] WAR: <作業場所>\Modes-Zip\wars\main.war（201,134 bytes、2026-12-30 03:47:00）<br>  [OK] 出力先: <作業場所>\Modes-Zip\out（空き 7,144 MB）<br>  [OK] 作業フォルダー: <作業場所>\Modes-Zip\作業 (zip&class) 100%（空き 7,144 MB）<br>  [注意] Java: Java 17.0.11（Oracle Corporation、17.0.11+7-LTS-207） &lt;JDK>［利用者の指定］<br>         → 推奨は Java 21（EAP 8.1 の主な想定）。実環境と同じ版の指定を勧める<br>  [不可] EAP の ZIP（8.1.9 欄）: jboss-eap-8.1.9-maven-repository.zip、jboss-eap-8.1.9-maven-repository.zip（同じ版の欄に本体または Maven リポジトリの ZIP が複数あります。版ごとに 1 つだけ指定してください。）<br>         → jboss-eap-8.1.9-maven-repository.zip を指定し、必要に応じて installation-manager の ZIP を追加する<br><br>採用する測定方式: WAR の棚卸しと既存 class の読取り（コンパイルなし）<br>  根拠: zip モードでは、指定した ZIP 内の Jastow と ECJ で JSP をコンパイルし、メソッド長を実測します。<br><br>「不可」の項目を直してから、もう一度実行してください。<br> |
| I-bad-none | 測れない指定では理由を示す: zip モードを選んだが、zip の指定がない | True | True | 合格 | JspAudit 1.0.0<br><br>環境チェック<br>  [OK] WAR: <作業場所>\Modes-Zip\wars\main.war（201,134 bytes、2026-12-30 03:47:00）<br>  [OK] 出力先: <作業場所>\Modes-Zip\out（空き 7,138 MB）<br>  [OK] 作業フォルダー: <作業場所>\Modes-Zip\作業 (zip&class) 100%（空き 7,138 MB）<br>  [注意] Java: Java 17.0.11（Oracle Corporation、17.0.11+7-LTS-207） &lt;JDK>［利用者の指定］<br>         → 推奨は Java 21（EAP 8.1 の主な想定）。実環境と同じ版の指定を勧める<br>  [不可] 測定方式: EAP の zip が指定されていない<br>         → 8.1.0 の本体 ZIP または 8.1.9 の Maven リポジトリ ZIP を指定する<br><br>採用する測定方式: WAR の棚卸しと既存 class の読取り（コンパイルなし）<br>  根拠: zip モードでは、指定した ZIP 内の Jastow と ECJ で JSP をコンパイルし、メソッド長を実測します。<br><br>「不可」の項目を直してから、もう一度実行してください。<br> |
| I-bad-cut | 測れない指定では理由を示す: 途中で切れた zip | True | True | 合格 | JspAudit 1.0.0<br><br>環境チェック<br>  [OK] WAR: <作業場所>\Modes-Zip\wars\main.war（201,134 bytes、2026-12-30 03:47:00）<br>  [OK] 出力先: <作業場所>\Modes-Zip\out（空き 7,136 MB）<br>  [OK] 作業フォルダー: <作業場所>\Modes-Zip\作業 (zip&class) 100%（空き 7,136 MB）<br>  [注意] Java: Java 17.0.11（Oracle Corporation、17.0.11+7-LTS-207） &lt;JDK>［利用者の指定］<br>         → 推奨は Java 21（EAP 8.1 の主な想定）。実環境と同じ版の指定を勧める<br>  [不可] EAP の ZIP（8.1.0 欄）: cut.zip（cut.zip を zip として読めない（形式が不正か、ダウンロードが途中で切れている可能性があります）。中央ディレクトリの終わりレコードが見つかりません。）<br>         → 本体の ZIP（jboss-eap-8.1.0.zip）を指定する<br><br>採用する測定方式: WAR の棚卸しと既存 class の読取り（コンパイルなし）<br>  根拠: zip モードでは、指定した ZIP 内の Jastow と ECJ で JSP をコンパイルし、メソッド長を実測します。<br><br>「不可」の項目を直してから、もう一度実行してください。<br> |
| I-bad-missing | 測れない指定では理由を示す: 存在しない zip | True | True | 合格 | JspAudit 1.0.0<br><br>環境チェック<br>  [OK] WAR: <作業場所>\Modes-Zip\wars\main.war（201,134 bytes、2026-12-30 03:47:00）<br>  [OK] 出力先: <作業場所>\Modes-Zip\out（空き 7,153 MB）<br>  [OK] 作業フォルダー: <作業場所>\Modes-Zip\作業 (zip&class) 100%（空き 7,153 MB）<br>  [注意] Java: Java 17.0.11（Oracle Corporation、17.0.11+7-LTS-207） &lt;JDK>［利用者の指定］<br>         → 推奨は Java 21（EAP 8.1 の主な想定）。実環境と同じ版の指定を勧める<br>  [不可] EAP の ZIP（8.1.0 欄）: x.zip（zip が見つからない: &lt;ツール>\build\cache\fixtures\x.zip）<br>         → 本体の ZIP（jboss-eap-8.1.0.zip）を指定する<br><br>採用する測定方式: WAR の棚卸しと既存 class の読取り（コンパイルなし）<br>  根拠: zip モードでは、指定した ZIP 内の Jastow と ECJ で JSP をコンパイルし、メソッド長を実測します。<br><br>「不可」の項目を直してから、もう一度実行してください。<br> |
| I-bad-kind | 測れない指定では理由を示す: EAP でも Maven リポジトリでもない zip | True | True | 合格 | JspAudit 1.0.0<br><br>環境チェック<br>  [OK] WAR: <作業場所>\Modes-Zip\wars\main.war（201,134 bytes、2026-12-30 03:47:00）<br>  [OK] 出力先: <作業場所>\Modes-Zip\out（空き 7,129 MB）<br>  [OK] 作業フォルダー: <作業場所>\Modes-Zip\作業 (zip&class) 100%（空き 7,129 MB）<br>  [注意] Java: Java 17.0.11（Oracle Corporation、17.0.11+7-LTS-207） &lt;JDK>［利用者の指定］<br>         → 推奨は Java 21（EAP 8.1 の主な想定）。実環境と同じ版の指定を勧める<br>  [不可] EAP の ZIP（8.1.0 欄）: jboss-eap-8.1.9-installation-manager.zip（jboss-eap-8.1.9-installation-manager.zip は EAP 本体でも Maven リポジトリでもない（先頭の中身: jboss-eap-8.1.9-installation-manager/bin、jboss-eap-8.1.9-installation-manager/lib））<br>         → 本体の ZIP（jboss-eap-8.1.0.zip）を指定する<br><br>採用する測定方式: WAR の棚卸しと既存 class の読取り（コンパイルなし）<br>  根拠: zip モードでは、指定した ZIP 内の Jastow と ECJ で JSP をコンパイルし、メソッド長を実測します。<br><br>「不可」の項目を直してから、もう一度実行してください。<br> |
| I-bad-swap | 測れない指定では理由を示す: 8.1.9 の zip を 8.1.0 の欄に指定 | True | True | 合格 | JspAudit 1.0.0<br><br>環境チェック<br>  [OK] WAR: <作業場所>\Modes-Zip\wars\main.war（201,134 bytes、2026-12-30 03:47:00）<br>  [OK] 出力先: <作業場所>\Modes-Zip\out（空き 7,120 MB）<br>  [OK] 作業フォルダー: <作業場所>\Modes-Zip\作業 (zip&class) 100%（空き 7,120 MB）<br>  [注意] Java: Java 17.0.11（Oracle Corporation、17.0.11+7-LTS-207） &lt;JDK>［利用者の指定］<br>         → 推奨は Java 21（EAP 8.1 の主な想定）。実環境と同じ版の指定を勧める<br>  [不可] EAP の ZIP（8.1.0 欄）: jboss-eap-8.1.9-maven-repository.zip（この欄は 8.1.0 用だが、検出した版は 8.1.9）<br>         → 正しい版の ZIP を指定する。意図した指定なら「版の不一致を許可」を選ぶ<br><br>採用する測定方式: WAR の棚卸しと既存 class の読取り（コンパイルなし）<br>  根拠: zip モードでは、指定した ZIP 内の Jastow と ECJ で JSP をコンパイルし、メソッド長を実測します。<br><br>「不可」の項目を直してから、もう一度実行してください。<br> |
| I-bad-swap-new | 測れない指定では理由を示す: 8.1.0 の zip を 8.1.9 の欄に指定 | True | True | 合格 | JspAudit 1.0.0<br><br>環境チェック<br>  [OK] WAR: <作業場所>\Modes-Zip\wars\main.war（201,134 bytes、2026-12-30 03:47:00）<br>  [OK] 出力先: <作業場所>\Modes-Zip\out（空き 7,127 MB）<br>  [OK] 作業フォルダー: <作業場所>\Modes-Zip\作業 (zip&class) 100%（空き 7,127 MB）<br>  [注意] Java: Java 17.0.11（Oracle Corporation、17.0.11+7-LTS-207） &lt;JDK>［利用者の指定］<br>         → 推奨は Java 21（EAP 8.1 の主な想定）。実環境と同じ版の指定を勧める<br>  [不可] EAP の ZIP（8.1.9 欄）: jboss-eap-8.1.0.zip（この欄は 8.1.9 用だが、検出した版は 8.1.0）<br>         → 正しい版の ZIP を指定する。意図した指定なら「版の不一致を許可」を選ぶ<br><br>採用する測定方式: WAR の棚卸しと既存 class の読取り（コンパイルなし）<br>  根拠: zip モードでは、指定した ZIP 内の Jastow と ECJ で JSP をコンパイルし、メソッド長を実測します。<br><br>「不可」の項目を直してから、もう一度実行してください。<br> |
| I-bad-jar | 測れない指定では理由を示す: Jastow の JAR が入っていない Maven リポジトリ | True | True | 合格 | JspAudit 1.0.0<br><br>環境チェック<br>  [OK] WAR: <作業場所>\Modes-Zip\wars\main.war（201,134 bytes、2026-12-30 03:47:00）<br>  [OK] 出力先: <作業場所>\Modes-Zip\out（空き 7,127 MB）<br>  [OK] 作業フォルダー: <作業場所>\Modes-Zip\作業 (zip&class) 100%（空き 7,127 MB）<br>  [注意] Java: Java 17.0.11（Oracle Corporation、17.0.11+7-LTS-207） &lt;JDK>［利用者の指定］<br>         → 推奨は Java 21（EAP 8.1 の主な想定）。実環境と同じ版の指定を勧める<br>  [不可] EAP の ZIP（8.1.9 欄）: no-jastow.zip（JSP のコンパイルに必要な JAR が zip の中にない: io.undertow.jastow:jastow）<br>         → jboss-eap-8.1.9-maven-repository.zip を指定し、必要に応じて installation-manager の ZIP を追加する<br><br>採用する測定方式: WAR の棚卸しと既存 class の読取り（コンパイルなし）<br>  根拠: zip モードでは、指定した ZIP 内の Jastow と ECJ で JSP をコンパイルし、メソッド長を実測します。<br><br>「不可」の項目を直してから、もう一度実行してください。<br> |
| I-bad-no-pack | 測れない指定では理由を示す: モジュール定義が入っていない Maven リポジトリ | True | True | 合格 | JspAudit 1.0.0<br><br>環境チェック<br>  [OK] WAR: <作業場所>\Modes-Zip\wars\main.war（201,134 bytes、2026-12-30 03:47:00）<br>  [OK] 出力先: <作業場所>\Modes-Zip\out（空き 7,127 MB）<br>  [OK] 作業フォルダー: <作業場所>\Modes-Zip\作業 (zip&class) 100%（空き 7,127 MB）<br>  [注意] Java: Java 17.0.11（Oracle Corporation、17.0.11+7-LTS-207） &lt;JDK>［利用者の指定］<br>         → 推奨は Java 21（EAP 8.1 の主な想定）。実環境と同じ版の指定を勧める<br>  [不可] EAP の ZIP（8.1.9 欄）: no-pack.zip（no-pack.zip に、モジュールの定義（Galleon 機能パック）が見つからない。8.1.0 の本体の zip も指定すると、そのモジュール定義に 8.1.9 の JAR を当てはめて測定できる）<br>         → jboss-eap-8.1.9-maven-repository.zip を指定し、必要に応じて installation-manager の ZIP を追加する<br><br>採用する測定方式: WAR の棚卸しと既存 class の読取り（コンパイルなし）<br>  根拠: zip モードでは、指定した ZIP 内の Jastow と ECJ で JSP をコンパイルし、メソッド長を実測します。<br><br>「不可」の項目を直してから、もう一度実行してください。<br> |
| I-no-pack | モジュール定義が無い Maven リポジトリでも、8.1.0 の本体の zip があれば、その定義に 8.1.9 の JAR を当てはめて測れる | 完了/2.2.10.Final | 完了/2.2.10.Final | 合格 | <作業場所>\Modes-Zip\out\JspAudit_patterns_20261230_035002\data\result.json |
| I-partial | 旧版の ZIP が破損しても新版は測定し、部分失敗を返す | 1/失敗/完了 | 1/失敗/完了 | 合格 | <作業場所>\Modes-Zip\out\JspAudit_patterns_20261230_035016\data\result.json |
| I-single | 旧版だけの場合は新版の値と版間差を空欄にする | 完了/製品未指定/0 | 完了/製品未指定/0 | 合格 | <作業場所>\Modes-Zip\out\JspAudit_steps_20261230_035025\data\result.json |
| I-single-rank | 旧版だけでも超過・上限付近のページに順位を付ける | True | True | 合格 |  |
| I-new-only | 新版だけで測定でき、旧版の値と版間差は空欄になる | 製品未指定/完了/0/0 | 製品未指定/完了/0/0 | 合格 | <作業場所>\Modes-Zip\out\JspAudit_patterns_20261230_035036\data\result.json |
| I-real | 本物の EAP の zip を使う試験 |  | zip がない。再現: tests\Test-Modes.ps1 -Part Zip -JdkHome &lt;JDK21> -WorkRoot <作業場所> -OldZip <jboss-eap-8.1.0.zip> -NewZip <maven-repository.zip> -NewManagerZip <installation-manager.zip>。期待: 測定でき、試験用 ZIPと値が一致する | 未実施 |  |

## Zip

| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |
|---|---|---|---|---|---|
| A-zip-extract | 日本語・空白・括弧・& を含む場所へ全ファイルを展開でき、SHA-256 が一覧と一致する | 48/0 | 48/0 | 合格 | <作業場所>\Zip\配布 確認 (A&B) afefdd\JspAudit_v1.0.0 |
| A-zip-text | 配布ファイルはすべてテキスト | 0 | 0 | 合格 |  |
| A-zip-clean | JAR・取得キャッシュ・作業データ・WAR を含まない | 0/False/0 | 0/False/0 | 合格 | 0 個の JAR |
| A-zip-compile | 配布 ZIP と JDK だけで、メソッド長の推定に成功する | 0/完全測定/True | 0/完全測定/True | 合格 | M=266、<作業場所>\Zip\出力 (結果&記録)\JspAudit_container_20261230_034403\JspAudit_container_20261230_034403.xlsx |
| A-zip-offline | CLI と測定用 JVM の TCP 接続を確認する（88 回採取） | 3/0 | 3/0 | 合格 |  |
| A-zip-jdk | 推定プログラムを作業フォルダーに作る | 1 | 1 | 合格 |  |
| A-zip-readonly | 実行しても、展開したファイルは変わらず、増えない | 48/0 | 48/0 | 合格 |  |
| A-zip-nonet | 実行時のソースに、ネットワークへ接続する処理がない |  |  | 合格 |  |

## Excel

| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |
|---|---|---|---|---|---|
| G-mono-Estimate | 配色が白・黒・グレーだけで、マクロも外部リンクもない: Estimate | /0 | /0 | 合格 |  |
| G-excel-Estimate | Excel で開く: Estimate |  | Excel を起動できませんでした（0x80080005）。 Excel を使用できる環境で tests\Run-Tests.ps1 -Group Excel を実行してください。 | 未実施 |  |
| G-mono-Zip | 配色が白・黒・グレーだけで、マクロも外部リンクもない: Zip | /0 | /0 | 合格 |  |
| G-excel-Zip | Excel で開く: Zip |  | Excel を起動できませんでした（0x80080005）。 Excel を使用できる環境で tests\Run-Tests.ps1 -Group Excel を実行してください。 | 未実施 |  |
| G-mono-コンパイルなし（棚卸しのみ） | 配色が白・黒・グレーだけで、マクロも外部リンクもない: コンパイルなし（棚卸しのみ） | /0 | /0 | 合格 |  |
| G-excel-コンパイルなし（棚卸しのみ） | Excel で開く: コンパイルなし（棚卸しのみ） |  | Excel を起動できませんでした（0x80080005）。 Excel を使用できる環境で tests\Run-Tests.ps1 -Group Excel を実行してください。 | 未実施 |  |
| G-mono-壊れた WAR | 配色が白・黒・グレーだけで、マクロも外部リンクもない: 壊れた WAR | /0 | /0 | 合格 |  |
| G-excel-壊れた WAR | Excel で開く: 壊れた WAR |  | Excel を起動できませんでした（0x80080005）。 Excel を使用できる環境で tests\Run-Tests.ps1 -Group Excel を実行してください。 | 未実施 |  |
| G-mono-JSP がない WAR | 配色が白・黒・グレーだけで、マクロも外部リンクもない: JSP がない WAR | /0 | /0 | 合格 |  |
| G-excel-JSP がない WAR | Excel で開く: JSP がない WAR |  | Excel を起動できませんでした（0x80080005）。 Excel を使用できる環境で tests\Run-Tests.ps1 -Group Excel を実行してください。 | 未実施 |  |
