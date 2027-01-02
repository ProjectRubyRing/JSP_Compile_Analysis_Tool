# 配布するテキストを検査し、ハッシュ一覧付き ZIP を作る。JDK やネットワーク接続は不要。
[CmdletBinding()]
param([ValidateSet('DistZip')][string]$Task = 'DistZip', [string]$OutDir)
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

function New-DistZip([string]$OutDir) {
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    if (-not $OutDir) { $OutDir = Join-Path $root 'dist' }

    # 取得キャッシュ・ログ・過去の結果・作業ファイルを含めない。
    $files = @(foreach ($item in 'JspAudit.ps1','Start-JspAudit.bat','README.md','build\Build.ps1','docs','modules','src','engine','tests') {
        foreach ($f in Get-ChildItem -LiteralPath (Join-Path $root $item) -Recurse -File) {
            $rel = $f.FullName.Substring($root.Length + 1)
            if ($rel -match '^tests\\results\\' -or $f.Extension -notin '.ps1','.psm1','.bat','.md','.txt','.tsv','.cs','.java','.json') { continue }
            [pscustomobject]@{ Path = $f.FullName; Rel = $rel }
        }
    })
    $files = @($files | Sort-Object Rel)

    # --- 検査 ---
    $bad = New-Object System.Collections.ArrayList
    $utf8 = New-Object Text.UTF8Encoding($false, $true)
    foreach ($n in 'Start-JspAudit.bat', 'JspAudit.ps1', 'README.md', 'modules\JspAudit.Core.psm1', 'modules\JspAudit.Gui.psm1', 'src\cs\JspAuditCore.cs', 'src\cs\JspAuditReport.cs', 'src\cs\JspSettingsComparison.cs', 'src\java\JspAuditHelper.java', 'src\java\JspAuditEstimator.java', 'engine\estimate\api-stubs.txt', 'engine\estimate\taglibs.txt', 'docs\BUILD.md',
        'engine\eap-implicit-modules.tsv', 'build\Build.ps1', 'tests\Run-Tests.ps1', 'tests\Build-Fixtures.ps1', 'tests\fixtures\dependencies.json', 'tests\New-TestWar.ps1') {
        if (@($files | Where-Object { $_.Rel -eq $n }).Count -eq 0) { [void]$bad.Add("必要なファイルがない: $n") }
    }
    foreach ($f in $files) {
        $ext = [IO.Path]::GetExtension($f.Rel).ToLowerInvariant()
        $b = [IO.File]::ReadAllBytes($f.Path)
        if ([Array]::IndexOf($b, [byte]0) -ge 0) { [void]$bad.Add("バイナリファイルがある: $($f.Rel)") }
        if ($ext -in '.ps1', '.psm1', '.bat') {
            $hasBom = $b.Length -ge 3 -and $b[0] -eq 0xEF -and $b[1] -eq 0xBB -and $b[2] -eq 0xBF
            try { $text = $utf8.GetString($b) }
            catch [Text.DecoderFallbackException] { [void]$bad.Add("UTF-8 として読み取れない: $($f.Rel)"); continue }
            if ([regex]::IsMatch($text, '(?<!\r)\n')) { [void]$bad.Add("改行が CRLF ではない: $($f.Rel)") }
            if ($ext -eq '.bat') { if (@($b | Where-Object { $_ -gt 0x7E }).Count) { [void]$bad.Add("ASCII 以外の文字がある: $($f.Rel)") } }
            elseif (-not $hasBom) { [void]$bad.Add("BOM がない: $($f.Rel)") }
            else {
                # CLI だけでは読み込まれない GUI も、配布するファイルのまま構文解析する。
                $tokens = $errors = $null
                [void][System.Management.Automation.Language.Parser]::ParseFile($f.Path, [ref]$tokens, [ref]$errors)
                foreach ($e in $errors) { [void]$bad.Add("$($f.Rel) $($e.Extent.StartLineNumber) 行 $($e.Extent.StartColumnNumber) 文字: $($e.Message)") }
            }
        }
    }
    $long = @($files | Where-Object { $_.Rel.Length -gt 150 })
    if ($long.Count) { [void]$bad.Add("パスが長すぎる: $($long[0].Rel)") }
    if ($bad.Count) { $bad | ForEach-Object { Write-Host "NG: $_" }; throw "検査で $($bad.Count) 件の問題が見つかったため、ZIP を作らなかった" }

    # --- ZIP ---
    Import-Module (Join-Path $root 'modules\JspAudit.Core.psm1') -Force -DisableNameChecking
    $name = "JspAudit_v$(Get-JspAuditVersion)"
    [void][IO.Directory]::CreateDirectory($OutDir)
    $zipPath = Join-Path $OutDir "$name.zip"
    if (Test-Path -LiteralPath $zipPath) { [IO.File]::Delete($zipPath) }
    $list = New-Object System.Text.StringBuilder
    $fs = [IO.File]::Open($zipPath, 'CreateNew')
    $zip = New-Object System.IO.Compression.ZipArchive($fs, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($f in $files) {
            $entry = $zip.CreateEntry("$name/" + $f.Rel.Replace('\', '/'), [System.IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = [IO.File]::GetLastWriteTime($f.Path)
            $s = $entry.Open(); $in = [IO.File]::OpenRead($f.Path)
            try { $in.CopyTo($s) } finally { $in.Dispose(); $s.Dispose() }
            [void]$list.Append((Get-FileHash -LiteralPath $f.Path).Hash.ToLowerInvariant()).Append('  ').Append($f.Rel.Replace('\', '/')).Append("`r`n")
        }
        $s = $zip.CreateEntry("$name/FILES.sha256").Open()
        $b = (New-Object Text.UTF8Encoding($false)).GetBytes($list.ToString()); $s.Write($b, 0, $b.Length); $s.Dispose()
    } finally { $zip.Dispose(); $fs.Dispose() }
    $hash = (Get-FileHash -LiteralPath $zipPath).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText("$zipPath.sha256", "$hash  $name.zip`r`n", (New-Object Text.UTF8Encoding($false)))
    '{0}（{1:N0} bytes、{2} ファイル）' -f $zipPath, (Get-Item -LiteralPath $zipPath).Length, ($files.Count + 1)
    "SHA-256 $hash"
}

New-DistZip $OutDir
