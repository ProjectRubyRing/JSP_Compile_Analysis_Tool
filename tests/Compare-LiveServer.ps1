<#
.SYNOPSIS
    稼働中の検証用 EAP が実際に生成した class と、本ツールの測定結果を 1 ファイルずつ照合する（任意の試験）。
.DESCRIPTION
    手順:
      1. 検証用の EAP に、照合したい WAR を配備する（業務サーバーでは行わない）。
      2. 各 JSP を「?jsp_precompile=true」付きで開き、サーバーに翻訳・コンパイルさせる。
      3. サーバーの standalone\tmp\<WAR 名>\org を、フォルダーごと別の場所へコピーする。
      4. 本スクリプトへ WAR・EAP の ZIP・コピーした場所を渡す。
    本スクリプトはサーバーへ接続しない。サーバーのファイルも変更しない。
#>
param([Parameter(Mandatory = $true)][string]$War, [Parameter(Mandatory = $true)][string]$JdkHome, [Parameter(Mandatory = $true)][string]$WorkRoot,
    [string]$OldZip, [string]$OldClasses, [string]$OldConfig, [string]$NewZip, [string]$NewManagerZip, [string]$NewClasses, [string]$NewConfig, [string]$Name = 'Live', [string]$ResultDir, [string]$ToolRoot)
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
if (-not $ResultDir) { $ResultDir = Join-Path $PSScriptRoot 'results' }
if (-not $ToolRoot) { $ToolRoot = Split-Path -Parent $PSScriptRoot }
Import-Module (Join-Path $ToolRoot 'modules\JspAudit.Core.psm1') -Force -DisableNameChecking
Import-Module (Join-Path $PSScriptRoot 'lib\TestLib.psm1') -Force -DisableNameChecking
Import-JspAuditCore
Start-TestGroup $Name $ResultDir
if (-not $OldZip -and -not $NewZip) { throw '照合する版の EAP の ZIP と class を指定してください。' }
if ([bool]$OldZip -ne [bool]$OldClasses -or [bool]$NewZip -ne [bool]$NewClasses) { throw '製品 ZIP と実サーバーから回収した class は版ごとに組で指定してください。' }
$sha = (Get-FileHash -LiteralPath $War).Hash.ToLowerInvariant()
$a = @{ War = $War; OutDir = (Join-Path $WorkRoot "out-$Name"); WorkDir = (Join-Path $WorkRoot "work-$Name"); Java = $JdkHome; TrustWar = $true; Mode = 'Zip' }
if ($NewManagerZip) { $a.NewManagerZip = $NewManagerZip }
$sides = @()
foreach ($s in @(@('old', '8.1.0', $OldZip, $OldClasses, $OldConfig, 'Old'), @('new', '8.1.9', $NewZip, $NewClasses, $NewConfig, 'New'))) {
    if (-not $s[2]) { continue }
    $p = Join-Path $WorkRoot "provenance-$Name-$($s[0]).txt"; [void][IO.Directory]::CreateDirectory($WorkRoot)
    [IO.File]::WriteAllText($p, "war.sha256=$sha`r`nproduct.version=$($s[1])`r`ngeneration=検証用サーバーが生成した class（$(Get-Date -Format 'yyyy-MM-dd HH:mm') に照合）`r`n")
    $a["$($s[5])Zip"] = $s[2]; $a["$($s[5])Classes"] = $s[3]; $a["$($s[5])Provenance"] = $p
    if ($s[4]) { $a["$($s[5])Config"] = $s[4] }
    $sides += , $s
}
$r = Invoke-Audit $a $ToolRoot
foreach ($s in $sides) {
    $live = "exist$($s[5])"
    $only = @(); $length = @(); $size = @(); $hash = @(); $n = 0; $classes = 0
    foreach ($u in (Get-Lane $r.Data $s[0]).units) {
        if ($u.state -eq '対象外') { continue }
        $v = Get-Unit $r.Data $live $u.key
        $has = $null -ne $v -and @($v.classes).Count -gt 0
        if (($u.state -eq '完全測定') -ne $has) { $only += "$($u.key)（ツール: $($u.state)、サーバー: $(if ($has) { 'class あり' } else { 'class なし' })）"; continue }
        if (-not $has) { continue }
        $n++
        $by = New-Object System.Collections.Hashtable ([StringComparer]::Ordinal)
        foreach ($c in $v.classes) { $by[$c.name] = $c }
        if (@($u.classes).Count -ne $by.Count) { $length += "$($u.key): class の数が違う" }
        foreach ($c in $u.classes) {
            $classes++
            $w = $by[$c.name]
            if ($null -eq $w) { $length += "$($c.name): サーバー側にない"; continue }
            $m1 = ($c.methods | ForEach-Object { "$($_.name)$($_.descriptor)=$($_.codeLength)" }) -join ';'
            $m2 = ($w.methods | ForEach-Object { "$($_.name)$($_.descriptor)=$($_.codeLength)" }) -join ';'
            if ($m1 -cne $m2) { $length += $c.name }
            if ($c.bytes -ne $w.bytes) { $size += $c.name }
            if ($c.sha256 -ne $w.sha256) { $hash += $c.name }
        }
    }
    Add-Case "$Name-$($s[1])-success" "$($s[1]): サーバーで翻訳できたページと、ツールで測定できたページが一致" '' ($only -join ' / ') $r.Info.json
    Add-Case "$Name-$($s[1])-length" "$($s[1]): 全メソッドの code_length がサーバーの class と一致（$n 対象・$classes class）" '' ($length -join ' / ') $r.Info.json
    Add-Case "$Name-$($s[1])-bytes" "$($s[1]): class 全体の bytes も一致" '' ($size -join ' / ') $r.Info.json
    # 静的取込先の更新日時は class に定数として入る。サーバーが取込先を展開した時刻になることがあり、長さには影響しない
    Write-Host "       参考: SHA-256 まで一致 $($classes - $hash.Count) / $classes class。違うもの: $($hash -join ', ')"
    if ($sides.Count -and $r.Data) { Add-Case "$Name-$($s[1])-count" "$($s[1]): 比較した class が 1 つ以上ある" $true ($classes -gt 0) }
}
Complete-TestGroup
