<#
.SYNOPSIS
    試験用 WAR を実際に測定し、報告書のサンプルを samples に作る（Base64 のテキスト）。
.DESCRIPTION
    値は測定結果のまま。作業フォルダーや EAP_HOME など、この PC に固有のパスの表記だけを置き換える。
.EXAMPLE
    powershell.exe -NoProfile -File build\New-Sample.ps1 -JdkHome <JDK 21> -OldHome <EAP 8.1.0> -NewHome <EAP 8.1.9>
#>
param([Parameter(Mandatory = $true)][string]$JdkHome, [string]$OldHome, [string]$NewHome, [string]$WorkRoot)
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$root = Split-Path -Parent $PSScriptRoot
if (-not $WorkRoot) { $WorkRoot = Join-Path ([IO.Path]::GetTempPath()) ('jspaudit-sample-' + [guid]::NewGuid().ToString('N').Substring(0, 8)) }
[void][IO.Directory]::CreateDirectory($WorkRoot)
Import-Module (Join-Path $root 'modules\JspAudit.Core.psm1') -Force -DisableNameChecking
Import-Module (Join-Path $root 'tests\lib\TestLib.psm1') -Force -DisableNameChecking
Import-JspAuditCore
[void](& (Join-Path $root 'tests\New-TestWar.ps1') -OutDir $WorkRoot -Name main)
$war = Join-Path $WorkRoot 'sample.war'; Copy-Item -LiteralPath (Join-Path $WorkRoot 'main.war') -Destination $war -Force
$base = @{ War = $war; OutDir = (Join-Path $WorkRoot 'out'); WorkDir = (Join-Path $WorkRoot 'work'); Java = $JdkHome; TrustWar = $true }
$jobs = [ordered]@{ 'sample_public-only.xlsx' = (Start-Audit $base $root) }
if ($OldHome -and $NewHome) { $p = $base.Clone(); $p.OldHome = $OldHome; $p.NewHome = $NewHome; $p.IncludePublic = $true; $jobs['sample_products.xlsx'] = Start-Audit $p $root }

$map = @{ $WorkRoot = 'C:\work'; $root = 'C:\JspAudit'; $JdkHome.TrimEnd('\') = 'C:\Program Files\Java\jdk-21' }
if ($OldHome) { $map[$OldHome.TrimEnd('\')] = 'D:\eap-8.1.0' }
if ($NewHome) { $map[$NewHome.TrimEnd('\')] = 'D:\eap-8.1.9' }
$order = @($map.Keys | Sort-Object Length -Descending)
foreach ($n in $jobs.Keys) {
    $r = Wait-Audit $jobs[$n]
    if ($r.Exit -notin 0, 1) { throw "測定に失敗した: $($r.Text)" }
    $out = Join-Path $WorkRoot $n
    Copy-Item -LiteralPath $r.Info.excel -Destination $out -Force
    $z = [IO.Compression.ZipFile]::Open($out, 'Update')
    try {
        foreach ($e in @($z.Entries | Where-Object { $_.FullName -like '*.xml' })) {
            $s = New-Object IO.StreamReader($e.Open(), [Text.Encoding]::UTF8); $t = $s.ReadToEnd(); $s.Dispose()
            $u = $t
            foreach ($k in $order) { $u = [regex]::Replace($u, [regex]::Escape($k), $map[$k].Replace('$', '$$'), 'IgnoreCase') }
            if ($u -ceq $t) { continue }
            $name = $e.FullName; $e.Delete()
            $w = New-Object IO.StreamWriter($z.CreateEntry($name, [System.IO.Compression.CompressionLevel]::Optimal).Open(), (New-Object Text.UTF8Encoding($false))); $w.Write($u); $w.Dispose()
        }
    } finally { $z.Dispose() }
    $left = @((Read-Xlsx $out).Values | ForEach-Object { $_.Values } | Where-Object { $_[0] -eq 's' -and $_[1] -like "*$env:USERNAME*" }).Count
    if ($left) { throw "この PC に固有のパスが残っている: $n（$left セル）" }
    '{0}（元の Excel は {1:N0} bytes）' -f (& (Join-Path $PSScriptRoot 'Convert-Base64.ps1') $out -OutDir (Join-Path $root 'samples')), (Get-Item -LiteralPath $out).Length
}
Remove-Item -LiteralPath ('\\?\' + $WorkRoot) -Recurse -Force -ErrorAction SilentlyContinue
