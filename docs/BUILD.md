# ビルドと試験

Windows 11 x64 の Windows PowerShell 5.1（`powershell.exe`）を使い、ツールを展開したフォルダーの直下で実行します。組織の実行ポリシーに従ってください。

## 1. 配布 ZIP の作成

```powershell
powershell.exe -NoProfile -File build\Build.ps1 -Task DistZip
```

既定では `dist\JspAudit_v<版>.zip` と、ZIP 全体の SHA-256 を記した `.zip.sha256` を出力します。`-OutDir` で保存先を変更できます。版は `modules\JspAudit.Core.psm1` の `$script:Version` です。

- 必須ファイルの有無、バイナリの混入、パス長、スクリプトの文字コードと改行を検査します。PowerShell は UTF-8（BOM 付き）、BAT は ASCII、いずれも CRLF です。GUI を含むすべての `.ps1` と `.psm1` を構文解析し、エラーがあれば ZIP を作りません。
- 起動ファイル、ソース、定義、説明書、ビルドと試験のスクリプト、試験用の依存一覧を収録します。各ファイルの相対パスと SHA-256 は ZIP 内の `FILES.sha256` に記録します。
- 起動時の案内は `JspAudit.ps1` 末尾のコメントにあります。実行ポリシーで起動できない場合も、BAT は該当する案内を文字列として読み取ります。
- EAP の製品ファイル、試験結果、取得キャッシュ、生成した WAR・JAR は配布しません。配布 ZIP の作成に JDK やネットワーク接続は不要です。

## 2. 解析時のビルド

利用者が事前にビルドする必要はありません。起動時に `modules\JspAudit.Core.psm1` が `src\cs` の C# ソースを読み、`Add-Type` でコンパイルします。

コンパイルを伴う解析には JDK 17 以上（推奨 21）が必要です。`JspAuditCore.cs` の `HelperBuilder` は選択した方式に必要な Java プログラムを作成します。

| 方式 | ソース | 使用するもの |
|---|---|---|
| zip モード | `src\java\JspAuditHelper.java` | 指定した EAP の ZIP から取り出した JBoss Modules、Jastow、ECJ など |
| 憶測モード | `src\java\JspAuditEstimator.java` | JDK の javac、`engine\estimate` の API 宣言とタグ定義 |

Java プログラムはソース、JDK の実行時バージョン、コンパイルに使う JAR の内容に応じて作り直します。新規作成した状態で試すには、空のフォルダーを `-WorkDir` に指定します。

## 3. 自動試験

単体試験は外部ライブラリを取得せずに実行できます。

```powershell
powershell.exe -NoProfile -File tests\Test-Unit.ps1
```

既定の試験をまとめて実行するには、JDK のフォルダーを指定します。

```powershell
powershell.exe -NoProfile -File tests\Run-Tests.ps1 -JdkHome "C:\Program Files\Java\jdk-21"
```

1. `tests\Build-Fixtures.ps1` が `tests\fixtures\dependencies.json` に記載された試験用 JAR を `build\cache` に用意します。足りないファイルは Maven Central から取得し、SHA-256 の不一致があれば停止します。これらの依存は試験専用です。
2. 試験用のタグなどをソースからコンパイルします。EAP 本体、Maven リポジトリ、補助ファイルの構造を模した ZIP と、破損・不足のある試験用 ZIP を `build\cache\fixtures` に作成します。
3. 各試験が必要な WAR を生成します。コンパイル、既存生成物、異常入力、中止、同時実行、報告書などを確認し、両版の実測値と推定値を比較します。製品 ZIP による照合と実際の Excel による表示確認には、別途その環境が必要です。

キャッシュを準備してからネットワークを使わずに試験する場合は、次のように実行します。

```powershell
powershell.exe -NoProfile -File tests\Build-Fixtures.ps1 -JdkHome "D:\jdk-21"
powershell.exe -NoProfile -File tests\Run-Tests.ps1 -JdkHome "D:\jdk-21" -Offline -Parallel 2
```

`-Group` で対象を絞れます。例えば `Modes-Estimate` は推定誤差と状態の比較、`Modes-Zip` は ZIP の種類・版・不足・破損・再利用、`Compile` はコンパイル結果と帳票の照合を行います。

`Compile` では両版それぞれで変更前の設定と 7 通りの JSP 設定を試し、翻訳器が返す実効値、各バイト数の差、上限超過からの回復と構文エラーの区別、対策用コマンドを JSON と Excel で確認します。01 と 10 の表は、列（設定値）と行（JSP）の両方向で元データと照合します。ほかの組み合わせの結果を使い回した値が、その設定だけを単独で測った値と一致することも確かめます。13 枚目のシートでは、両版の全設定について変更前後の値と説明を照合し、効果の重複、版による増減の逆転、最長メソッドの交代を検査します。`Unit` では、JVM を使わずに成否の組み合わせを与え、01・10・11 の結論、表、手順の文を検査します。

`Bat` は docs を含めない構成で起動案内を検査します。試験用コピーで画面表示だけを差し替え、実行ポリシーが Restricted のときに `Y` で日本語の画面を組み立てられることと、BOM 欠落時の復旧案内を確認します。

試験が同時に起動する調査の数は、論理プロセッサ数の半分と、空きメモリー（1 本あたり 1 GB）の範囲に抑えます（最低 2 本）。

## 4. 製品 ZIP と実機を使う試験

製品 ZIP を指定すると、試験用 ZIP による検証に加えて、指定した製品と試験用 ZIP で生成した結果を照合します。旧版と新版は片方だけでも指定できます。

```powershell
powershell.exe -NoProfile -File tests\Run-Tests.ps1 -Group Modes-Zip -JdkHome D:\jdk-21 -OldZip D:\zip\jboss-eap-8.1.0.zip -NewZip D:\zip\jboss-eap-8.1.9-maven-repository.zip -NewManagerZip D:\zip\jboss-eap-8.1.9-installation-manager.zip
```

稼働中の検証用 EAP が生成した class と照合するときは、`tests\Compare-LiveServer.ps1` 冒頭の手順に従い、同じ WAR、製品 ZIP、回収した class を指定します。

```powershell
powershell.exe -NoProfile -File tests\Run-Tests.ps1 -Group Zip -JdkHome D:\jdk-21
powershell.exe -NoProfile -File tests\Run-Tests.ps1 -Group Excel -JdkHome D:\jdk-21
powershell.exe -NoProfile -File tests\Run-Tests.ps1 -Group Gui -JdkHome D:\jdk-21
```

- `Zip` は配布 ZIP の試験です。先に第 1 節のコマンドで `dist` に作成します。展開後のハッシュ、JDK だけでの動作、実行後のファイルの変化を確認します。
- `Excel` はファイル内部を検査し、Microsoft Excel を利用できる場合は実際に開いて修復の有無と書式・印刷設定を確認します。
- `Gui` は実際に画面を操作します。対話可能なデスクトップで単独で実行してください。

## 5. 結果の確認

`tests\Run-Tests.ps1` は、既定で `tests\results` に組ごとの JSON とログを保存し、`RESULTS.md` に集計します。各組の最終結果が残るため、実行日時と「未実施」の理由を確認してください。今回の試験だけを集計する場合は、空のフォルダーを `-ResultDir` に指定します。

`-WorkRoot` を指定すると試験用の作業ファイルを残します。省略すると、実行用に作成した一時フォルダーを終了時に削除します。ログや作業ファイルには端末上のパスが含まれるため、共有前に内容を確認してください。
