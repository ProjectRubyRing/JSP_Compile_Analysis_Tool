# 試験の共通部品。各ケースの期待値・実測値・合否・証跡を残す。
Set-StrictMode -Version 2.0
$script:Cases = New-Object System.Collections.ArrayList
$script:Group = ''
$script:Dir = ''
$script:Watch = $null

function Start-TestGroup([string]$Name, [string]$ResultDir) {
    $script:Group = $Name; $script:Dir = $ResultDir; $script:Cases.Clear(); $script:Watch = [Diagnostics.Stopwatch]::StartNew()
    [void][IO.Directory]::CreateDirectory($ResultDir)
}

function Add-Case([string]$Id, [string]$Title, $Expected, $Actual, [string]$Evidence = '', [Nullable[bool]]$Pass) {
    $e = "$Expected"; $a = "$Actual"
    $ok = if ($null -ne $Pass) { [bool]$Pass } else { $e -ceq $a }
    [void]$script:Cases.Add([pscustomobject][ordered]@{ id = $Id; title = $Title; result = $(if ($ok) { '合格' } else { '不合格' }); expected = $e; actual = $a; evidence = $Evidence })
    Write-Output ('[{0}] {1} {2}{3}' -f $(if ($ok) { ' OK ' } else { '不合格' }), $Id, $Title, $(if (-not $ok) { "`n       期待: $e`n       実測: $a" }))
}

function Add-Skipped([string]$Id, [string]$Title, [string]$Reason) {
    [void]$script:Cases.Add([pscustomobject][ordered]@{ id = $Id; title = $Title; result = '未実施'; expected = ''; actual = $Reason; evidence = '' })
    Write-Output "[未実施] $Id $Title : $Reason"
}

function Test-Throws([scriptblock]$Body) {
    try { [void](& $Body); return '例外なし' } catch { return $_.Exception.GetBaseException().Message }
}

function Complete-TestGroup {
    $ng = @($script:Cases | Where-Object { $_.result -eq '不合格' }).Count
    $r = [ordered]@{ group = $script:Group; finishedAt = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss'); seconds = [Math]::Round($script:Watch.Elapsed.TotalSeconds, 1)
        passed = @($script:Cases | Where-Object { $_.result -eq '合格' }).Count; failed = $ng; skipped = @($script:Cases | Where-Object { $_.result -eq '未実施' }).Count; cases = @($script:Cases) }
    [IO.File]::WriteAllText((Join-Path $script:Dir "$($script:Group).json"), (ConvertTo-Json $r -Depth 5), (New-Object Text.UTF8Encoding($false)))
    Write-Output ('{0}: 合格 {1}、不合格 {2}、未実施 {3}（{4} 秒）' -f $script:Group, $r.passed, $ng, $r.skipped, $r.seconds)
    if ($ng) { exit 1 }
}

Add-Type -TypeDefinition @'
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
namespace JspAuditTest
{
    /// <summary>CLI の起動 1 回。PC 全体で同時に動く数を、名前付きセマフォで抑える（別の組の試験とも共有する）。</summary>
    public sealed class CliRun
    {
        public volatile int ProcessId;
        public int Exit;
        public string Text;
        public readonly Task Done;

        public CliRun(string exe, string arguments, int slots)
        {
            Done = Task.Factory.StartNew(delegate
            {
                using (Semaphore gate = new Semaphore(slots, slots, @"Local\JspAuditTests"))
                {
                    gate.WaitOne();
                    try
                    {
                        ProcessStartInfo i = new ProcessStartInfo(exe, arguments);
                        i.UseShellExecute = false; i.CreateNoWindow = true; i.RedirectStandardOutput = true; i.RedirectStandardError = true;
                        // コンソールを持たない Windows PowerShell 5.1 子プロセスは OEM コードページで出力する。
                        i.StandardOutputEncoding = i.StandardErrorEncoding = System.Text.Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
                        using (Process p = Process.Start(i))
                        {
                            ProcessId = p.Id;
                            Task<string> err = p.StandardError.ReadToEndAsync();
                            string text = p.StandardOutput.ReadToEnd();
                            p.WaitForExit();
                            Text = text + err.Result;
                            Exit = p.ExitCode;
                        }
                    }
                    finally { gate.Release(); }
                }
            }, TaskCreationOptions.LongRunning);
        }
    }
}
'@

function Start-Audit([hashtable]$Arguments, [string]$ToolRoot) {
    <# CLI を利用者と同じ経路（powershell.exe 5.1）で起動する。終わるのを待たずに戻る。結果は Wait-Audit で受け取る #>
    $list = New-Object System.Collections.ArrayList
    [void]$list.AddRange(@('-NoProfile', '-File', "`"$(Join-Path $ToolRoot 'JspAudit.ps1')`"", '-Cli', '-PassThruJson'))
    foreach ($k in $Arguments.Keys) {
        if ($Arguments[$k] -is [bool]) { if ($Arguments[$k]) { [void]$list.Add("-$k") } }
        else { [void]$list.Add("-$k"); [void]$list.Add("`"$($Arguments[$k])`"") }
    }
    # 1 回の調査は 1 GB ほど使う。空きメモリーを超えて同時に動かすと、ページファイルが膨らみ、かえって遅くなる
    # CIM の参照が許可されていない場合は、StrictMode でも下の既定値を使えるようにする。
    $free = Get-CimInstance Win32_OperatingSystem -ErrorAction SilentlyContinue | Select-Object -ExpandProperty FreePhysicalMemory
    $slots = [Math]::Min([int]([Environment]::ProcessorCount / 2), $(if ($free) { [int][Math]::Floor($free / 1MB) } else { 2 }))
    New-Object JspAuditTest.CliRun("$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe", ($list -join ' '), [Math]::Max(2, $slots))
}

function Wait-Audit($Run) {
    <# 出力・終了コード・結果 JSON を返す #>
    $Run.Done.Wait()
    $m = [regex]::Match($Run.Text, 'JSPAUDIT-RESULT (\{.*\})')
    $info = if ($m.Success) { ConvertFrom-Json $m.Groups[1].Value } else { $null }
    $json = if ($info -and $info.json -and (Test-Path -LiteralPath $info.json)) { Read-Json $info.json } else { $null }
    [pscustomobject]@{ Exit = $Run.Exit; Text = $Run.Text; Info = $info; Data = $json }
}

function Invoke-Audit([hashtable]$Arguments, [string]$ToolRoot) { Wait-Audit (Start-Audit $Arguments $ToolRoot) }

function Read-Json([string]$Path) {
    # ConvertFrom-Json は大きさに上限があるため、ツールの読取り器を使う（読取り器自体は Unit で別に検査する）
    [JspAudit.Json]::Parse([IO.File]::ReadAllText($Path, [Text.Encoding]::UTF8))
}

function Get-Unit($Data, [string]$Lane, [string]$Key) {
    foreach ($l in $Data.lanes) { if ($l.id -eq $Lane) { foreach ($u in $l.units) { if ($u.key -ceq $Key) { return $u } } } }
}

function Get-Lane($Data, [string]$Lane) { foreach ($l in $Data.lanes) { if ($l.id -eq $Lane) { return $l } } }

function Get-FixtureDirectory {
    Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'build\cache\fixtures'
}

function Get-FixtureZips {
    $dir = Get-FixtureDirectory
    @{ OldZip = (Join-Path $dir 'jboss-eap-8.1.0.zip'); NewZip = (Join-Path $dir 'jboss-eap-8.1.9-maven-repository.zip') }
}

function Read-Xlsx([string]$Path) {
    <# ツールとは別の読取り方（System.Xml と ZipArchive）でセルを取り出す。戻り値: シート名 → (セル番地 → @(型, 値, 書式番号)) #>
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $z = [IO.Compression.ZipFile]::OpenRead($Path)
    try {
        $load = { param($n) $d = New-Object Xml.XmlDocument; $d.PreserveWhitespace = $true; $s = $z.GetEntry($n).Open(); try { $d.Load($s) } finally { $s.Dispose() }; $d }
        $ns = New-Object Xml.XmlNamespaceManager((New-Object Xml.NameTable)); $ns.AddNamespace('m', 'http://schemas.openxmlformats.org/spreadsheetml/2006/main')
        $shared = New-Object System.Collections.ArrayList
        foreach ($si in (& $load 'xl/sharedStrings.xml').DocumentElement.ChildNodes) { [void]$shared.Add($si.InnerText) }
        $book = [ordered]@{}
        $i = 0
        foreach ($s in (& $load 'xl/workbook.xml').SelectNodes('//m:sheets/m:sheet', $ns)) {
            $i++
            $cells = New-Object 'System.Collections.Generic.Dictionary[string,object[]]'
            foreach ($c in (& $load "xl/worksheets/sheet$i.xml").SelectNodes('//m:sheetData/m:row/m:c', $ns)) {
                $v = $c.FirstChild
                if ($null -eq $v) { continue }
                $type = $c.GetAttribute('t')
                $value = if ($type -eq 's') { $shared[[int]$v.InnerText] } else { [double]::Parse($v.InnerText, [Globalization.CultureInfo]::InvariantCulture) }
                $cells[$c.GetAttribute('r')] = @($(if ($type -eq 's') { 's' } else { 'n' }), $value, [int]$c.GetAttribute('s'))
            }
            $book[$s.GetAttribute('name')] = $cells
        }
        return $book
    } finally { $z.Dispose() }
}

function Get-Table($Sheet, $Header) {
    <# 見出し行の名前 → 値 の表にして返す。Header は行番号か、A 列の見出しの文字列。同じ見出しが 2 回目以降に出たら「名前#2」とする #>
    $HeaderRow = 0
    if ($Header -is [int]) { $HeaderRow = $Header }
    else { foreach ($k in $Sheet.Keys) { if ($k -match '^A(\d+)$' -and $Sheet[$k][1] -ceq $Header) { $HeaderRow = [int]$Matches[1]; break } } }
    $cols = @{}
    $seen = @{}
    foreach ($k in $Sheet.Keys) {
        $m = [regex]::Match($k, '^([A-Z]+)(\d+)$')
        if ([int]$m.Groups[2].Value -eq $HeaderRow) { $cols[$m.Groups[1].Value] = $Sheet[$k][1] }
    }
    $order = @($cols.Keys | Sort-Object Length, { $_ })
    $names = @{}
    foreach ($c in $order) { $n = $cols[$c]; if ($seen.ContainsKey($n)) { $seen[$n]++; $n = "$n#$($seen[$n])" } else { $seen[$n] = 1 }; $names[$c] = $n }
    $rows = @{}
    foreach ($k in $Sheet.Keys) {
        $m = [regex]::Match($k, '^([A-Z]+)(\d+)$')
        $r = [int]$m.Groups[2].Value
        if ($r -le $HeaderRow -or -not $names.ContainsKey($m.Groups[1].Value)) { continue }
        if (-not $rows.ContainsKey($r)) { $rows[$r] = @{ '_row' = $r } }
        $rows[$r][$names[$m.Groups[1].Value]] = $Sheet[$k][1]
    }
    @($rows.Keys | Sort-Object | ForEach-Object { $rows[$_] })
}

Export-ModuleMember -Function *
