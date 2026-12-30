# tests\results の JSON をまとめて RESULTS.md を作る。作業場所などの個人環境のパスは、意味の分かる名前に置き換える。
param([string]$ResultDir, [string]$JdkHome, [hashtable]$Replace = @{})
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
if (-not $ResultDir) { $ResultDir = Join-Path $PSScriptRoot 'results' }
$root = Split-Path -Parent $PSScriptRoot
$utf8 = New-Object Text.UTF8Encoding($false)

# 長いパスから順に置き換える
$map = @{}
foreach ($k in $Replace.Keys) { $map[$k] = $Replace[$k] }
if ($JdkHome) { $map[$JdkHome.TrimEnd('\')] = '<JDK>' }
$map[$root] = '<ツール>'
$map[[IO.Path]::GetTempPath().TrimEnd('\')] = '%TEMP%'
$map[$env:USERPROFILE] = '%USERPROFILE%'
$order = @($map.Keys | Sort-Object Length -Descending)
function Hide([string]$Text) {
    # CLI が出力した JSON を証跡に含む場合、パスの区切りは二重にエスケープされている。
    foreach ($k in $order) {
        foreach ($v in $k.Replace('\', '\\\\'), $k.Replace('\', '\\'), $k.Replace('\', '/'), $k) {
            $Text = [regex]::Replace($Text, [regex]::Escape($v), $map[$k].Replace('$', '$$'), 'IgnoreCase')
        }
    }
    return $Text
}
# 制御文字（NUL など）は、見える形に直す
function Cell([string]$Text) { [regex]::Replace((Hide $Text), '[\x00-\x08\x0B\x0C\x0E-\x1F]', { param($m) '\u{0:x4}' -f [int]$m.Value[0] }).Replace('|', '\|').Replace("`r", '').Replace("`n", '<br>').Replace('<EAP', '&lt;EAP').Replace('<JDK', '&lt;JDK').Replace('<ツール', '&lt;ツール') }

$groups = New-Object System.Collections.ArrayList
foreach ($f in Get-ChildItem -LiteralPath $ResultDir -Filter *.json | Sort-Object Name) {
    $text = Hide ([IO.File]::ReadAllText($f.FullName, [Text.Encoding]::UTF8))
    [IO.File]::WriteAllText($f.FullName, $text, $utf8)
    [void]$groups.Add((ConvertFrom-Json $text))
}
$titles = [ordered]@{
    'Unit' = '単体試験（class、しきい値、診断、比較、測定方式）'; 'Compile' = '試験用 ZIP でのコンパイルと帳票の照合'
    'Passive-NoJdk' = 'JDK なし・コンパイルを許可しない場合（A）'; 'Passive-Input' = '壊れた WAR、JSP なし、危険なパス、servlet-container の選択（C・F）'; 'Passive-Output' = '出力先・指定の誤り・同時実行・しきい値（F）'
    'Existing-Provenance' = '既存 class・ログの取込と出所の確認'; 'Existing-Damaged' = '欠け・破損・重複、WAR 内の事前コンパイル済み class（F）'; 'Existing-Mapping' = 'SMAP がない class の対応付け'
    'Trap-Stuck' = '応答しない JSP・JVM を落とす JSP（F）'; 'Trap-Cancel' = '中止と再実行（F）'
    'Live-810' = '稼働中の EAP 8.1.0 が生成した class との照合（B）'; 'Live-819' = '稼働中の EAP 8.1.9 が生成した class との照合（B）'
    'LiveCustom-810' = '同、JSP 設定を変えた EAP 8.1.0（B）'; 'LiveCustom-819' = '同、JSP 設定を変えた EAP 8.1.9（B）'
    'Bat' = '起動用 BAT: 特殊文字を含むパス、終了コード、実行ポリシーの案内（G）'
    'Modes-Estimate' = '憶測モードと ZIP による実測の比較'; 'Modes-Zip' = 'ZIP の検査と実測'
    'Zip' = '配布 ZIP だけでの動作（A・G）'; 'Gui' = 'BAT のダブルクリックと画面（F・G）'; 'Excel' = 'Excel 実機での表示・印刷・修復の確認（G）'
}
$sum = { param($n) $t = 0; foreach ($g in $groups) { $t += $g.$n }; $t }
$o = New-Object System.Text.StringBuilder
$w = { param($s) [void]$o.Append($s).Append("`r`n") }
& $w '# 検証結果'
& $w ''
& $w "合格 $(& $sum 'passed')、不合格 $(& $sum 'failed')、未実施 $(& $sum 'skipped')（$($groups.Count) 組）。"
& $w ''
& $w '## 実行環境'
& $w ''
& $w '| 項目 | 内容 |'
& $w '|---|---|'
$os = Get-CimInstance Win32_OperatingSystem -ErrorAction SilentlyContinue
$osName = if ($os) { "$($os.Caption) $($os.Version)（$($os.OSArchitecture)）" } else { [Environment]::OSVersion.VersionString }
& $w "| OS | $osName |"
& $w "| PowerShell | $($PSVersionTable.PSEdition) $($PSVersionTable.PSVersion)、CLR $($PSVersionTable.CLRVersion) |"
if ($JdkHome) { $rel = [IO.File]::ReadAllText((Join-Path $JdkHome 'release')); $q = { param($n) [regex]::Match($rel, "(?m)^$n=`"([^`"]*)`"").Groups[1].Value }; & $w "| JDK | $(& $q 'IMPLEMENTOR') $(& $q 'JAVA_RUNTIME_VERSION') |" }
$excel = Get-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Office\ClickToRun\Configuration' -ErrorAction SilentlyContinue
if ($excel) { & $w "| Excel | $($excel.VersionToReport)（$($excel.Platform)） |" }
& $w ''
& $w '通常の試験では試験用の ZIP を使います。製品 ZIP による検証の実施状況は Modes-Zip を参照してください。'
& $w '各組の最終実行結果をまとめています。実行日時が異なる組や、今回再実施していない過去の実機試験を含む場合があります。'
& $w ''
& $w '## 組ごとの結果'
& $w ''
& $w '| 組 | 内容 | 合格 | 不合格 | 未実施 | 実行日時 |'
& $w '|---|---|---:|---:|---:|---|'
$sorted = @($titles.Keys | ForEach-Object { $n = $_; $groups | Where-Object { $_.group -eq $n } }) + @($groups | Where-Object { -not $titles.Contains($_.group) })
foreach ($g in $sorted) { & $w "| $($g.group) | $(if ($titles.Contains($g.group)) { $titles[$g.group] }) | $($g.passed) | $($g.failed) | $($g.skipped) | $($g.finishedAt) |" }
foreach ($g in $sorted) {
    & $w ''
    & $w "## $($g.group)"
    & $w ''
    & $w '| ID | 確認したこと | 期待値 | 実測値 | 合否 | 証跡 |'
    & $w '|---|---|---|---|---|---|'
    foreach ($c in $g.cases) { & $w "| $(Cell $c.id) | $(Cell $c.title) | $(Cell $c.expected) | $(Cell $c.actual) | $($c.result) | $(Cell $c.evidence) |" }
}
[IO.File]::WriteAllText((Join-Path $ResultDir 'RESULTS.md'), $o.ToString(), $utf8)
"$(Join-Path $ResultDir 'RESULTS.md')（合格 $(& $sum 'passed')、不合格 $(& $sum 'failed')、未実施 $(& $sum 'skipped')）"
