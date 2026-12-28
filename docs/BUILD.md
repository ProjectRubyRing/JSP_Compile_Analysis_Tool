# ビルド手順

配布 ZIP には組立て済みの一式が入っています。ここに書く作業は、ソースを変えたときや、依存を入れ替えるときだけ必要です。

## 必要なもの

- Windows 11 x64、Windows PowerShell 5.1
- JDK 17 以上（ヘルパーのコンパイル用。検証は Temurin 21.0.12 で実施）
- 初回だけ、Maven Central（`https://repo1.maven.org/maven2/`）へのネットワーク接続

C#（`src\cs`）は、起動のたびに PowerShell の `Add-Type` でコンパイルします。事前のビルドは不要です。

スクリプトの実行が無効な PC では、以下の `powershell.exe` に `-ExecutionPolicy RemoteSigned` を付けてください（その回だけ有効です）。

## 1. 公開版エンジンとヘルパーを作る

```
powershell.exe -NoProfile -File build\Build-Engine.ps1 -JdkHome "C:\Program Files\Java\jdk-21"
```

1. `build\dependencies.json` に書かれた座標の JAR を取得し、**SHA-256 を照合**します。一致しなければ止まります。
2. JBoss Modules 形式で `engine\public` に配置し、`engine\licenses` に一覧とライセンス本文を書き出します。
3. `src\java` をコンパイルして `engine\helper\*.jar` を作ります。JAR 内の時刻は固定なので、同じ JDK なら同じ中身になります。

| オプション | 内容 |
|---|---|
| `-HelperOnly` | ヘルパーだけを作り直す |
| `-Offline` | ネットワークを使わない。`build\cache` に無い JAR があれば失敗する |

依存を入れ替えるときは、`dependencies.json` の座標と SHA-256、`modules` の依存関係、`profiles` の根拠（`basis`）を直し、試験をすべて実行してください。

## 2. 試験する

```
powershell.exe -NoProfile -File tests\Run-Tests.ps1 -JdkHome <JDK 21> -OldHome <EAP 8.1.0> -NewHome <EAP 8.1.9>
```

- 独立した組を並行して動かし、結果を `tests\results\*.json` と `RESULTS.md` に残します。同時に動かす数は、論理プロセッサの半分までに抑えます。
- 画面の試験は `-Group Gui`、配布 ZIP の試験は `-Group Zip` を付けて実行します。画面の試験には対話できるデスクトップが必要で、実行中は実際に画面と Excel が開きます。
- 稼働中の検証用 EAP が生成した class と照合するときは `tests\Compare-LiveServer.ps1` を使います。

試験用のタグクラス（`tests\fixtures\test-classes.jar`）を変えたときは、`tests\Build-Fixtures.ps1` で作り直します。

## 3. 配布 ZIP を作る

```
powershell.exe -NoProfile -File build\New-DistZip.ps1
```

次を確かめてから `dist\JspAudit_v<版>.zip` を作ります。1 つでも満たさなければ作りません。

- `ps1`／`psm1` が UTF-8（BOM 付き）と CRLF、`bat` が ASCII と CRLF である
- `engine\public` の JAR が `dependencies.json` の SHA-256 と一致する
- 製品の JAR（`-redhat-` が付く版）が混ざっていない
- 必要なファイルがそろっている

ZIP の中の `FILES.sha256` は、各ファイルの SHA-256 の一覧です。

サンプルの報告書は `build\New-Sample.ps1` で作り直せます。値は試験用 WAR の測定結果のままで、パスの表記だけを置き換えます。

版を変えるときは、`modules\JspAudit.Core.psm1` の `$script:Version` を直します。
