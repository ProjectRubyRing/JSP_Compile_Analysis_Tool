# 検証専用: 決まった条件の組で CLI を実行し、終了コード・標準出力・出力フォルダーを残す（版どうしの比較用）
param([string]$Tool, [string]$Out, [string]$Jdk, [string]$OldHome, [string]$NewHome, [string]$Wars, [string]$Only = '')
$ErrorActionPreference = 'Stop'
$cases = [ordered]@{
    'main-auto'      = @{ War = 'main'; TrustWar = $true; SaveJava = $true; Java = $Jdk }
    'main-both'      = @{ War = 'main'; TrustWar = $true; OldHome = $OldHome; NewHome = $NewHome; IncludePublic = $true; Java = $Jdk }
    'steps-new'      = @{ War = 'steps'; TrustWar = $true; NewHome = $NewHome; Mode = 'Product'; Java = $Jdk }
    'steps-old'      = @{ War = 'steps'; TrustWar = $true; OldHome = $OldHome; Java = $Jdk }
    'main-passive'   = @{ War = 'main'; Mode = 'Passive'; Java = $Jdk }
    'main-untrusted' = @{ War = 'main'; Java = $Jdk }
    'hostile-all'    = @{ War = 'hostile'; TrustWar = $true; Mode = 'All'; OldHome = $OldHome; NewHome = $NewHome; Java = $Jdk }
    'container-cfg'  = @{ War = 'container'; TrustWar = $true; OldConfig = 'cfg.xml'; NewConfig = 'cfg.xml'; Java = $Jdk; Threads = 1 }
    'empty'          = @{ War = 'empty'; TrustWar = $true; Java = $Jdk }
    'broken'         = @{ War = 'broken'; TrustWar = $true; Java = $Jdk }
    'ear'            = @{ War = 'ear'; TrustWar = $true; Java = $Jdk }
    'check-auto'     = @{ War = 'main'; TrustWar = $true; CheckOnly = $true; Java = $Jdk }
    'check-swapped'  = @{ War = 'main'; TrustWar = $true; CheckOnly = $true; OldHome = $NewHome; NewHome = $OldHome; Java = $Jdk }
    'check-nohome'   = @{ War = 'main'; TrustWar = $true; CheckOnly = $true; Mode = 'Product'; Java = $Jdk }
    'check-badjava'  = @{ War = 'main'; TrustWar = $true; CheckOnly = $true; Java = 'C:\no-such-jdk' }
    'check-findjava' = @{ War = 'main'; TrustWar = $true; CheckOnly = $true }
    'no-war'         = @{ TrustWar = $true; Java = $Jdk }
    'bad-threshold'  = @{ War = 'main'; Notice = 90; Warning = 80; Java = $Jdk }
    'missing-war'    = @{ War = 'nothing'; Java = $Jdk }
}
[void][IO.Directory]::CreateDirectory($Out)
[IO.File]::WriteAllText("$Wars\cfg.xml", '<server xmlns="urn:jboss:domain:20.0"><system-properties><property name="org.apache.jasper.compiler.Parser.STRICT_WHITESPACE" value="false"/></system-properties><profile><subsystem xmlns="urn:jboss:domain:undertow:14.0" default-servlet-container="default"><servlet-container name="default"><jsp-config mapped-file="false" trim-spaces="true" tag-pooling="false" generate-strings-as-char-arrays="true" x-powered-by="false"/></servlet-container><servlet-container name="other"><jsp-config optimize-scriptlets="true"/></servlet-container></subsystem></profile></server>')
foreach ($n in $cases.Keys) {
    if ($Only -and $n -notin ($Only -split ',')) { continue }
    $c = $cases[$n]; $dir = Join-Path $Out $n; [void][IO.Directory]::CreateDirectory($dir)
    $a = @('-NoProfile', '-File', "`"$Tool\JspAudit.ps1`"", '-Cli', '-PassThruJson', '-OutDir', "`"$dir\out`"", '-WorkDir', "`"$Out\work`"")
    foreach ($k in ($c.Keys | Sort-Object)) {
        $v = $c[$k]
        if ($v -is [bool]) { $a += "-$k"; continue }
        if ($k -eq 'War') { $v = "$Wars\$v.war" }
        if ($k -like '*Config') { $v = "$Wars\$v" }
        $a += "-$k"; $a += "`"$v`""
    }
    $i = New-Object Diagnostics.ProcessStartInfo("$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe", ($a -join ' '))
    $i.UseShellExecute = $false; $i.CreateNoWindow = $false; $i.RedirectStandardOutput = $true; $i.RedirectStandardError = $true
    $w = [Diagnostics.Stopwatch]::StartNew()
    $p = [Diagnostics.Process]::Start($i); $e = $p.StandardError.ReadToEndAsync(); $t = $p.StandardOutput.ReadToEnd(); $p.WaitForExit()
    [IO.File]::WriteAllText("$dir\stdout.txt", $t + '--- stderr ---' + $e.Result, (New-Object Text.UTF8Encoding($false)))
    [IO.File]::WriteAllText("$dir\exit.txt", "$($p.ExitCode)")
    "$n exit=$($p.ExitCode) $([int]$w.Elapsed.TotalSeconds)s"
}
