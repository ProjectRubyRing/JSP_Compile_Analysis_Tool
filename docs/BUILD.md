# ビルド手順

配布 ZIP には組立て済みの一式が入っています。ここに書く作業は、ソースを変えたときや、依存を入れ替えるときだけ必要です。

リポジトリと配布 ZIP には、バイナリを入れません。JAR と Excel は Base64 のテキスト（`*.b64`）にします（「4. バイナリと Base64 を変換する」）。

## 必要なもの

- Windows 11 x64、Windows PowerShell 5.1
- JDK 17 以上（ヘルパーのコンパイル用。検証は Temurin 21.0.12 で実施）
- 初回だけ、Maven Central（`https://repo1.maven.org/maven2/`）へのネットワーク接続

C#（`src\cs`）は、起動のたびに PowerShell の `Add-Type` でコンパイルします。推測モードのプログラム（`src\java\JspAuditEstimator.java`）と、zip モードで使うヘルパーは、測定のときに利用者の JDK でコンパイルします（`src\cs\JspAuditCore.cs` の `HelperBuilder`）。どちらも事前のビルドは不要です。

スクリプトの実行が無効な PC では、以下の `powershell.exe` に `-ExecutionPolicy RemoteSigned` を付けてください（その回だけ有効です）。

## 1. 公開版エンジンとヘルパーを作る

```
powershell.exe -NoProfile -File build\Build.ps1 -Task Engine -JdkHome "C:\Program Files\Java\jdk-21"
```

1. `build\dependencies.json` に書かれた座標の JAR を取得し、**SHA-256 を照合**します。一致しなければ止まります。
2. Base64 のテキスト（`*.jar.b64`）にして、JBoss Modules 形式で `engine\public` に配置し、`engine\licenses` に一覧とライセンス本文を書き出します。
3. `src\java\JspAuditHelper.java` をコンパイルし、クラス名で 3 つに分けて `engine\helper\*.jar.b64` を作ります。JAR 内の時刻は固定なので、同じ JDK なら同じ中身になります。
4. すべての JAR の SHA-256 を `engine\jars.sha256` に書きます。ツールは、作業フォルダーへ復元した JAR をこの一覧と照合してから使います（`src\cs\JspAuditCore.cs` の `BundledJars`）。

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
- 推測モードと zip モードの試験は `Modes-Estimate` と `Modes-Zip` です。Base64 の JAR をすべて除いたツールの写しで動かします。zip は、同梱の公開版 JAR から作ります。本物の zip で試すときは、`tests\Test-Modes.ps1 -Part Zip` に `-OldZip` `-NewZip` `-NewManagerZip` を渡します。
- 稼働中の検証用 EAP が生成した class と照合するときは `tests\Compare-LiveServer.ps1` を使います。

試験用のタグクラス（`tests\fixtures\test-classes.jar.b64`）を変えたときは、`tests\Build-Fixtures.ps1` で作り直します。

## 3. 配布 ZIP を作る

```
powershell.exe -NoProfile -File build\Build.ps1 -Task DistZip
```

次を確かめてから `dist\JspAudit_v<版>.zip` を作ります。1 つでも満たさなければ作りません。

- `ps1`／`psm1` が UTF-8（BOM 付き）と CRLF、`bat` が ASCII と CRLF である
- バイナリファイルが混ざっていない
- 復元した JAR が `engine\jars.sha256` と一致し、`engine\public` のものは `dependencies.json` の SHA-256 とも一致する
- 製品の JAR（`-redhat-` が付く版）が混ざっていない
- 必要なファイルがそろっている

ZIP の中の `FILES.sha256` は、各ファイルの SHA-256 の一覧です。

サンプルの報告書は `build\Build.ps1 -Task Sample` で作り直せます。値は試験用 WAR の測定結果のままで、パスの表記だけを置き換えます。

版を変えるときは、`modules\JspAudit.Core.psm1` の `$script:Version` を直します。

## 4. バイナリと Base64 を変換する

上のスクリプトは自動で変換します。手で変換するときは、次のコマンドを使います。`*.b64` を渡すと元のファイルに戻し、それ以外を渡すと `*.b64` を作ります。

```
powershell.exe -NoProfile -File build\Build.ps1 -Task Base64 samples\*.b64 -OutDir C:\work
powershell.exe -NoProfile -File build\Build.ps1 -Task Base64 C:\work\new.jar -OutDir engine\helper
```

中身は 76 文字ごとに改行した普通の Base64 なので、ほかのツールでも復元できます。`*.jar` や `*.xlsx` などは `.gitignore` に入れてあり、誤って登録されません。
