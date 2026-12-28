<#
.SYNOPSIS
    試験用タグの Java をコンパイルし、tests\fixtures\test-classes.jar を作る（JDK が必要）。
.DESCRIPTION
    配布物には作成済みの JAR が入っているので、Java を変更したときだけ実行する。
#>
param([string]$JdkHome = $env:JAVA_HOME)
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path ([IO.Path]::GetTempPath()) ('jspaudit-fixtures-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out | Out-Null
try {
    $cp = @(Get-ChildItem -LiteralPath (Join-Path $root 'engine\public\common\modules') -Recurse -Filter 'jakarta.servlet*.jar' | ForEach-Object { $_.FullName }) -join ';'
    $src = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'fixtures\java') -Recurse -Filter *.java | ForEach-Object { $_.FullName })
    $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    & (Join-Path $JdkHome 'bin\javac.exe') --release 17 -encoding UTF-8 -cp $cp -d $out @src 2>&1 | ForEach-Object { "$_" }
    if ($LASTEXITCODE -ne 0) { throw 'javac が失敗しました' }
    $jar = Join-Path $PSScriptRoot 'fixtures\test-classes.jar'
    if (Test-Path -LiteralPath $jar) { Remove-Item -LiteralPath $jar }
    & (Join-Path $JdkHome 'bin\jar.exe') --create --file $jar --date=2026-01-01T00:00:00Z -C $out .
    if ($LASTEXITCODE -ne 0) { throw 'jar が失敗しました' }
    $ErrorActionPreference = $old
    "作成: $jar"
} finally { Remove-Item -LiteralPath $out -Recurse -Force }
