# tests\results の JSON をまとめて RESULTS.md を作る。作業場所などの個人環境のパスは、意味の分かる名前に置き換える。
param([string]$ResultDir, [string]$JdkHome, [string]$OldHome, [string]$NewHome, [hashtable]$Replace = @{})
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
if (-not $ResultDir) { $ResultDir = Join-Path $PSScriptRoot 'results' }
$root = Split-Path -Parent $PSScriptRoot
$utf8 = New-Object Text.UTF8Encoding($false)

# 長いパスから順に置き換える
$map = @{}
foreach ($k in $Replace.Keys) { $map[$k] = $Replace[$k] }
if ($OldHome) { $map[$OldHome.TrimEnd('\')] = '<EAP 8.1.0>' }
if ($NewHome) { $map[$NewHome.TrimEnd('\')] = '<EAP 8.1.9>' }
if ($JdkHome) { $map[$JdkHome.TrimEnd('\')] = '<JDK 21>' }
$map[$root] = '<ツール>'
$map[[IO.Path]::GetTempPath().TrimEnd('\')] = '%TEMP%'
$map[$env:USERPROFILE] = '%USERPROFILE%'
$order = @($map.Keys | Sort-Object Length -Descending)
function Hide([string]$Text) {
    foreach ($k in $order) { foreach ($v in $k, $k.Replace('\', '\\'), $k.Replace('\', '/')) { $Text = [regex]::Replace($Text, [regex]::Escape($v), $map[$k].Replace('$', '$$'), 'IgnoreCase') } }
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
    'Unit' = '単体: class の読取り、判定境界、診断の分類、比較（D・E）、同梱 JAR の復元'; 'Public' = '公開版だけでの実コンパイル（A・C・D・E・G）'
    'Passive-NoJdk' = 'JDK なし・コンパイルを許可しない場合（A）'; 'Passive-Input' = '壊れた WAR、JSP なし、危険なパス、servlet-container の選択（C・F）'; 'Passive-Output' = '出力先・指定の誤り・同時実行・しきい値（F）'
    'Existing-Provenance' = '既存 class・ログの取込と出所の確認'; 'Existing-Damaged' = '欠け・破損・重複、WAR 内の事前コンパイル済み class（F）'; 'Existing-Mapping' = 'SMAP がない class の対応付け'
    'Trap-Stuck' = '応答しない JSP・JVM を落とす JSP（F）'; 'Trap-Cancel' = '中止と再実行（F）'
    'Product-Both' = '製品 8.1.0 と 8.1.9（B・E・G）'; 'Product-Single' = '片方の製品だけ（B・E）'; 'Product-Wrong' = '指定誤り・逆指定・同じホーム・別版の混入・古い生成物（B）'
    'Live-810' = '稼働中の EAP 8.1.0 が生成した class との照合（B）'; 'Live-819' = '稼働中の EAP 8.1.9 が生成した class との照合（B）'
    'LiveCustom-810' = '同、JSP 設定を変えた EAP 8.1.0（B）'; 'LiveCustom-819' = '同、JSP 設定を変えた EAP 8.1.9（B）'
    'Bat' = '起動用 BAT: 特殊文字を含むパス、終了コード、実行ポリシーの案内（G）'
    'Modes-Estimate' = '推測モードと、base64 モードとの差（H）'; 'Modes-Zip' = 'EAP の zip を使うモード（I）'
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
$os = Get-CimInstance Win32_OperatingSystem
& $w "| OS | $($os.Caption) $($os.Version)（$($os.OSArchitecture)） |"
& $w "| PowerShell | $($PSVersionTable.PSEdition) $($PSVersionTable.PSVersion)、CLR $($PSVersionTable.CLRVersion) |"
if ($JdkHome) { $rel = [IO.File]::ReadAllText((Join-Path $JdkHome 'release')); $q = { param($n) [regex]::Match($rel, "(?m)^$n=`"([^`"]*)`"").Groups[1].Value }; & $w "| JDK | $(& $q 'IMPLEMENTOR') $(& $q 'JAVA_RUNTIME_VERSION') |" }
$excel = Get-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Office\ClickToRun\Configuration' -ErrorAction SilentlyContinue
if ($excel) { & $w "| Excel | $($excel.VersionToReport)（$($excel.Platform)） |" }
# 製品なしで一部の組だけをやり直したときは、前に製品で行った組の結果が残る。その回の結果ではないことを示す
$none = if (@($groups | Where-Object { $_.group -match '^(Product|Live)' -and $_.passed }).Count) { '今回はなし（Product と Live の組は、下の表の実行日時に、製品がある環境で行った結果）' } else { 'なし（製品を使う試験は未実施）' }
foreach ($h in @(@('EAP 8.1.0', $OldHome), @('EAP 8.1.9', $NewHome))) { if ($h[1]) { & $w "| $($h[0]) | $(([IO.File]::ReadAllText((Join-Path $h[1] 'version.txt'))).Trim()) |" } else { & $w "| $($h[0]) | $none |" } }
& $w ''
& $w '製品は、Red Hat の公開 Maven リポジトリから検証用に組み立てたものを使いました。配布物には含みません。'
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
