<#
.SYNOPSIS
    バイナリファイルを Base64 のテキスト（*.b64）にする。*.b64 を渡すと、元のファイルに戻す。
.DESCRIPTION
    このリポジトリには JAR や Excel などのバイナリを入れず、Base64 のテキストにして入れる。
    engine の JAR はツールが実行時に自動で復元するので、測定するだけなら、このスクリプトは使わなくてよい。
    出力先に同じ名前のファイルがあれば上書きする。作ったファイルのパスを出力する。
.EXAMPLE
    powershell.exe -NoProfile -File build\Convert-Base64.ps1 samples\*.b64 -OutDir C:\work
    サンプルの報告書を Excel ファイルに戻す。
.EXAMPLE
    powershell.exe -NoProfile -File build\Convert-Base64.ps1 C:\work\new.jar -OutDir engine\helper
    engine\helper\new.jar.b64 を作る。
#>
[CmdletBinding()]
param(
    # 変換するファイル。ワイルドカードも使える
    [Parameter(Mandatory = $true, Position = 0)][string[]]$Path,
    # 出力先のフォルダー。省略すると、元のファイルと同じ場所
    [string]$OutDir
)
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
if ($OutDir) {
    $OutDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutDir)
    [void][IO.Directory]::CreateDirectory($OutDir)
}
foreach ($p in $Path) {
    $files = @(if (Test-Path -LiteralPath $p) { Get-Item -LiteralPath $p } else { Get-Item -Path $p })
    if ($files.Count -eq 0) { throw "ファイルが見つからない: $p" }
    foreach ($f in $files) {
        $dir = if ($OutDir) { $OutDir } else { $f.DirectoryName }
        if ($f.Extension -eq '.b64') {
            $out = Join-Path $dir $f.BaseName
            try { $bytes = [Convert]::FromBase64String([IO.File]::ReadAllText($f.FullName)) } catch { throw "Base64 として読めない: $($f.FullName)" }
            [IO.File]::WriteAllBytes($out, $bytes)
        } else {
            $out = Join-Path $dir ($f.Name + '.b64')
            # 76 文字ごとに改行する。1 行が長すぎると、開けないエディターや差分表示がある
            [IO.File]::WriteAllText($out, [Convert]::ToBase64String([IO.File]::ReadAllBytes($f.FullName), 'InsertLineBreaks') + "`r`n", [Text.Encoding]::ASCII)
        }
        $out
    }
}
