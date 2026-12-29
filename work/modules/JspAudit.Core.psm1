# 画面（JspAudit.Gui.psm1）と CLI の両方が使う処理。Windows PowerShell 5.1 と .NET Framework だけで動く。
#   1. 起動: 版、この PC で動くかの確認、中核の C# の読込み
#   2. 計画: 指定内容と環境から、採用する測定方式とその根拠を決める
Set-StrictMode -Version 2.0

# ==== 1. 起動 ====

$script:ToolRoot = Split-Path -Parent $PSScriptRoot
$script:Version = '1.0.0'

function Get-JspAuditRoot { $script:ToolRoot }
function Get-JspAuditVersion { $script:Version }

function Get-JspAuditBlocker {
    <#
    .SYNOPSIS
        この PC で実行できない理由を返す。問題がなければ何も返さない。
    #>
    if ($PSVersionTable.PSVersion.Major -lt 5 -or ($PSVersionTable.PSVersion.Major -eq 5 -and $PSVersionTable.PSVersion.Minor -lt 1)) {
        return "Windows PowerShell 5.1 が必要です（現在 $($PSVersionTable.PSVersion)）。Windows 11 には標準で入っています。"
    }
    if ($PSVersionTable.PSVersion.Major -gt 5) {
        return "Windows PowerShell 5.1（powershell.exe）で実行してください（現在は PowerShell $($PSVersionTable.PSVersion)）。Start-JspAudit.bat から起動すると自動で選ばれます。"
    }
    if ($ExecutionContext.SessionState.LanguageMode -ne 'FullLanguage') {
        return "組織のアプリケーション制御（WDAC / AppLocker）により、PowerShell が制限付き言語モード（$($ExecutionContext.SessionState.LanguageMode)）になっています。このツールは C# の補助コードを使うため動作しません。情報システム部門に、このフォルダーのスクリプトの許可（署名またはパス規則）を依頼してください。"
    }
    if (-not [Environment]::Is64BitProcess) {
        return '64 ビット版の Windows PowerShell で実行してください。Start-JspAudit.bat から起動すると自動で選ばれます。'
    }
    $release = (Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full' -ErrorAction SilentlyContinue).Release
    if (-not $release -or $release -lt 461808) {
        return ".NET Framework 4.7.2 以上が必要です（検出した Release 値: $release）。Windows 11 には標準で入っています。"
    }
}

function Import-JspAuditCore {
    <#
    .SYNOPSIS
        src\cs の C# をコンパイルして読み込む。2 回目以降は何もしない。
    #>
    if ('JspAudit.AuditRun' -as [type]) { return }
    $files = @(Get-ChildItem -LiteralPath (Join-Path $script:ToolRoot 'src\cs') -Filter *.cs | Sort-Object Name | ForEach-Object { $_.FullName })
    if ($files.Count -eq 0) { throw "src\cs にソースがありません。ZIP をすべて展開してから実行してください。" }
    # Add-Type -Path は BOM のないファイルを既定の文字コードで読むため、UTF-8 として読み込んでから渡す
    $sources = @($files | ForEach-Object { [IO.File]::ReadAllText($_, [Text.Encoding]::UTF8) })
    $usings = New-Object 'System.Collections.Generic.SortedSet[string]'
    $bodies = New-Object System.Text.StringBuilder
    foreach ($s in $sources) {
        foreach ($m in [regex]::Matches($s, '(?m)^using [\w.]+;\r?$')) { [void]$usings.Add($m.Value.Trim()) }
        [void]$bodies.AppendLine([regex]::Replace($s, '(?m)^using [\w.]+;\r?$', ''))
    }
    $code = ($usings -join "`n") + "`n" + $bodies.ToString()
    Add-Type -TypeDefinition $code -Language CSharp -ReferencedAssemblies @(
        'System', 'System.Core', 'System.Xml', 'System.Drawing', 'System.IO.Compression', 'System.IO.Compression.FileSystem') -ErrorAction Stop
}

function Split-JspAuditList([string]$Text) {
    # 複数のパスは Windows の慣例どおり「;」で区切る
    if ([string]::IsNullOrWhiteSpace($Text)) { return }
    $Text -split ';' | ForEach-Object { $_.Trim().Trim('"') } | Where-Object { $_ }
}

# ==== 2. 計画 ====

function New-JspAuditRequest {
    <#
    .SYNOPSIS
        調査の指定をまとめた表を作る。指定しなかった項目は既定値になる。
    #>
    param([hashtable]$Values = @{})
    $r = @{
        War = ''; OutDir = ''; WorkDir = ''; Java = ''; Mode = 'Auto'
        OldVersion = '8.1.0'; NewVersion = '8.1.9'
        OldHome = ''; NewHome = ''; OldZip = ''; NewZip = ''; NewManagerZip = ''; OldConfig = ''; NewConfig = ''; OldContainer = ''; NewContainer = ''
        OldModules = ''; NewModules = ''; OldJars = ''; NewJars = ''; ExtraJars = ''
        OldClasses = ''; OldClassMap = ''; OldLog = ''; OldProvenance = ''
        NewClasses = ''; NewClassMap = ''; NewLog = ''; NewProvenance = ''
        AnyClasses = ''; AnyClassMap = ''; AnyLog = ''
        AllowVersionMismatch = $false; IncludePublic = $false; TrustWar = $false
        Notice = [decimal]80; Warning = [decimal]90; Danger = [decimal]95
        Threads = 0; HeapMb = 1024; TimeoutSeconds = 300; KeepWork = $false; SaveJava = $false
    }
    foreach ($k in $Values.Keys) {
        if (-not $r.ContainsKey($k)) { throw "不明な指定: $k" }
        if ($null -ne $Values[$k]) { $r[$k] = $Values[$k] }
    }
    foreach ($k in 'War', 'OutDir', 'WorkDir', 'Java', 'OldHome', 'NewHome', 'OldZip', 'NewZip', 'NewManagerZip', 'OldConfig', 'NewConfig', 'OldClasses', 'OldClassMap', 'OldLog', 'OldProvenance',
        'NewClasses', 'NewClassMap', 'NewLog', 'NewProvenance', 'AnyClasses', 'AnyClassMap', 'AnyLog') { $r[$k] = ([string]$r[$k]).Trim().Trim('"') }
    if (-not $r.OutDir) { $r.OutDir = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'JspAudit' }
    if (-not $r.WorkDir) { $r.WorkDir = Join-Path $env:LOCALAPPDATA 'JspAudit\work' }
    return $r
}

function Find-JspAuditJava {
    <#
    .SYNOPSIS
        Java の候補を探す。起動はせず release ファイルの版だけを見る。Java 21 を優先し、次に見つけた順。
    #>
    $list = New-Object System.Collections.ArrayList
    $add = {
        param([string]$JavaHome, [string]$Source)
        if (-not $JavaHome) { return }
        $h = $JavaHome.Trim().Trim('"').TrimEnd('\')
        if (-not (Test-Path -LiteralPath (Join-Path $h 'bin\java.exe') -PathType Leaf)) { return }
        if (@($list | Where-Object { $_.Home -eq $h }).Count) { return }
        $major = 0
        $release = Join-Path $h 'release'
        if (Test-Path -LiteralPath $release) {
            $m = [regex]::Match([IO.File]::ReadAllText($release), 'JAVA_VERSION="(\d+)(?:\.(\d+))?')
            if ($m.Success) { $major = [int]$m.Groups[1].Value; if ($major -eq 1) { $major = [int]$m.Groups[2].Value } }
        }
        [void]$list.Add([pscustomobject]@{ Home = $h; Major = $major; Source = $Source; Order = $list.Count })
    }
    & $add $env:JAVA_HOME '環境変数 JAVA_HOME'
    foreach ($key in 'HKLM:\SOFTWARE\JavaSoft\JDK', 'HKLM:\SOFTWARE\Eclipse Adoptium\JDK', 'HKLM:\SOFTWARE\RedHat\JDK', 'HKLM:\SOFTWARE\Microsoft\JDK') {
        if (-not (Test-Path -LiteralPath $key)) { continue }
        foreach ($k in Get-ChildItem -LiteralPath $key -Recurse -ErrorAction SilentlyContinue) {
            foreach ($n in 'JavaHome', 'Path') {
                $v = $k.GetValue($n)
                if ($v) { & $add $v 'レジストリ' }
            }
        }
    }
    foreach ($p in 'RedHat', 'Red Hat', 'Eclipse Adoptium', 'Java', 'Microsoft', 'Amazon Corretto', 'Zulu', 'BellSoft', 'OpenJDK') {
        $dir = Join-Path $env:ProgramFiles $p
        if (Test-Path -LiteralPath $dir) { foreach ($d in Get-ChildItem -LiteralPath $dir -Directory -ErrorAction SilentlyContinue) { & $add $d.FullName "Program Files\$p" } }
    }
    $cmd = Get-Command java.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($cmd) { & $add (Split-Path -Parent (Split-Path -Parent $cmd.Source)) 'PATH' }
    $list | Where-Object { $_.Major -ge 17 -or $_.Major -eq 0 } | Sort-Object @{ Expression = { if ($_.Major -eq 21) { 0 } else { 1 } } }, Order
}

function Get-JspAuditMachine {
    $os = Get-CimInstance Win32_OperatingSystem -ErrorAction SilentlyContinue
    $name = if ($os) { '{0} {1}（ビルド {2}、{3}）' -f $os.Caption, $os.Version, $os.BuildNumber, $os.OSArchitecture } else { [Environment]::OSVersion.VersionString }
    $release = (Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full' -ErrorAction SilentlyContinue).Release
    [ordered]@{
        'OS' = $name
        'PowerShell' = '{0} {1}（{2} ビット）' -f $PSVersionTable.PSEdition, $PSVersionTable.PSVersion, ([IntPtr]::Size * 8)
        '.NET Framework' = "CLR $($PSVersionTable.CLRVersion)、Release $release"
        '論理プロセッサ数' = [string][Environment]::ProcessorCount
        '言語' = [Globalization.CultureInfo]::CurrentCulture.Name
    }
}

function New-JspAuditPlan {
    <#
    .SYNOPSIS
        環境チェックを行い、実行計画（AuditOptions）と確認結果の一覧を返す。
    .DESCRIPTION
        ここでは JSP をコンパイルしない。各エンジンは実際に起動して読み込めるかだけを確かめる。
    #>
    param([Parameter(Mandatory = $true)][hashtable]$Request, [switch]$SkipProbe)

    $root = Get-JspAuditRoot
    $checks = New-Object System.Collections.ArrayList
    $reasons = New-Object System.Collections.ArrayList
    $check = {
        param([string]$Item, [string]$Status, [string]$Text, [string]$Action)
        [void]$checks.Add([pscustomobject]@{ 項目 = $Item; 結果 = $Status; 内容 = $Text; 対処 = $Action })
    }
    $o = New-Object JspAudit.AuditOptions
    $o.ToolRoot = $root
    $o.ToolVersion = Get-JspAuditVersion
    $o.WarPath = $Request.War
    $o.OutputRoot = $Request.OutDir
    $o.WorkRoot = $Request.WorkDir
    $o.OldVersion = $Request.OldVersion
    $o.NewVersion = $Request.NewVersion
    $fatal = $false

    # --- しきい値・WAR・出力先 ---
    $bad = [JspAudit.Thresholds]::Validate($Request.Notice, $Request.Warning, $Request.Danger)
    if ($bad) { & $check 'しきい値' '不可' $bad '値を直す'; $fatal = $true }
    else { $o.Thresholds = New-Object JspAudit.Thresholds($Request.Notice, $Request.Warning, $Request.Danger) }

    if (-not $Request.War) { & $check 'WAR' '不可' '指定されていない' 'WAR ファイルを選択する'; $fatal = $true }
    elseif (-not (Test-Path -LiteralPath $Request.War -PathType Leaf)) { & $check 'WAR' '不可' "見つからない: $($Request.War)" 'パスを確認する'; $fatal = $true }
    else { $f = Get-Item -LiteralPath $Request.War; & $check 'WAR' 'OK' ('{0}（{1:N0} bytes、{2:yyyy-MM-dd HH:mm:ss}）' -f $f.FullName, $f.Length, $f.LastWriteTime) '' }

    foreach ($p in @(@('出力先', $Request.OutDir), @('作業フォルダー', $Request.WorkDir))) {
        try {
            [void][IO.Directory]::CreateDirectory($p[1])
            $probe = Join-Path $p[1] ('.write-' + [guid]::NewGuid().ToString('N'))
            [IO.File]::WriteAllText($probe, '')
            [IO.File]::Delete($probe)
            $free = (New-Object IO.DriveInfo([IO.Path]::GetPathRoot([IO.Path]::GetFullPath($p[1])))).AvailableFreeSpace
            $need = 300MB
            if ($p[0] -eq '作業フォルダー' -and (Test-Path -LiteralPath $Request.War -PathType Leaf)) { $need += 6 * (Get-Item -LiteralPath $Request.War).Length }
            if ($p[0] -eq '作業フォルダー' -and $Request.Mode -in 'Auto', 'Zip' -and ($Request.OldZip -or $Request.NewZip)) { $need += 700MB }
            if ($free -lt $need) { & $check $p[0] '注意' ('{0}（空き {1:N0} MB。目安 {2:N0} MB）' -f $p[1], ($free / 1MB), ($need / 1MB)) '空き容量を増やすか、別のドライブを指定する' }
            else { & $check $p[0] 'OK' ('{0}（空き {1:N0} MB）' -f $p[1], ($free / 1MB)) '' }
        } catch { & $check $p[0] '不可' "書き込めない: $($p[1])（$($_.Exception.GetBaseException().Message)）" '書き込める場所を指定する'; $fatal = $true }
    }

    # --- Java ---
    $java = $null
    if ($Request.Java) { $java = [JspAudit.JavaInfo]::Probe($Request.Java, '利用者の指定') }
    else {
        foreach ($c in @(Find-JspAuditJava)) {
            $j = [JspAudit.JavaInfo]::Probe($c.Home, $c.Source)
            if ($j.Usable) { $java = $j; break }
        }
    }
    $hasJava = $null -ne $java -and $java.Usable
    if ($hasJava) {
        $note = if ($java.Major -eq 21) { '' } else { '推奨は Java 21（EAP 8.1 の主な想定）。実環境と同じ版の指定を勧める' }
        & $check 'Java' $(if ($java.Major -eq 21) { 'OK' } else { '注意' }) ("$($java.Describe())［$($java.Source)］") $note
    } else {
        $text = if ($null -ne $java) { $java.Describe() } else { 'Java 17 以上が見つからない' }
        & $check 'Java' '注意' $text 'コンパイルするには JDK 21 のフォルダーを指定する。無くても、棚卸しと既存 class の読取りはできる'
    }

    # --- 測定方式の決定 ---
    $mode = $Request.Mode
    $wantOld = $false; $wantNew = $false; $wantPublic = $false; $wantEstimate = $false
    $hasHome = [bool]$Request.OldHome -or [bool]$Request.NewHome
    $hasZip = [bool]$Request.OldZip -or [bool]$Request.NewZip -or [bool]$Request.NewManagerZip
    if ($mode -eq 'Auto' -and $hasZip) { $mode = 'Zip'; [void]$reasons.Add('自動: EAP の zip が指定されたため、zip モードにする') }
    # 「base64 モード」は、zip と推測モードを加える前からある動き。中では「自動」と同じに扱う
    if ($mode -eq 'Base64') { $mode = 'Auto' }
    if ($hasZip -and $mode -ne 'Zip') { & $check 'EAP の zip' '情報' '指定されているが、選んだ測定方式では使わない' '使うには「zip モード」を選ぶ' }
    switch ($mode) {
        'Passive' { [void]$reasons.Add('「棚卸しのみ」が指定されたため、コンパイルしない') }
        'Public' { $wantPublic = $true; [void]$reasons.Add('「公開版」が指定されたため、同梱のコンパイラで測定する') }
        'Product' {
            $wantOld = [bool]$Request.OldHome; $wantNew = [bool]$Request.NewHome
            [void]$reasons.Add('「製品」が指定されたため、EAP_HOME が指定された版だけを測定する')
            if (-not $hasHome) { & $check '測定方式' '不可' '「製品」を選んだが、EAP_HOME が指定されていない' 'EAP_HOME を指定するか、「自動」または「公開版」を選ぶ'; $fatal = $true }
        }
        'All' { $wantOld = [bool]$Request.OldHome; $wantNew = [bool]$Request.NewHome; $wantPublic = $true; [void]$reasons.Add('「製品と公開版」が指定されたため、指定された製品と公開版の両方で測定する') }
        'Zip' {
            $wantOld = [bool]$Request.OldZip -or [bool]$Request.OldHome; $wantNew = [bool]$Request.NewZip -or [bool]$Request.NewManagerZip -or [bool]$Request.NewHome
            [void]$reasons.Add('zip モード: 渡された EAP の zip からモジュールを取り出し、製品の Jastow / ECJ で測定する。同梱の Base64 は使わない')
            if (-not $hasZip) { & $check '測定方式' '不可' '「zip モード」を選んだが、EAP の zip が指定されていない' "$($Request.OldVersion) は本体の zip、$($Request.NewVersion) は maven-repository と installation-manager の zip を指定する"; $fatal = $true }
        }
        'Estimate' {
            $wantEstimate = $true
            [void]$reasons.Add('推測モード: EAP の JAR も同梱の Base64 も使わず、JDK の javac だけで大きさを推定する。値は実測ではない')
        }
        default {
            $wantOld = [bool]$Request.OldHome; $wantNew = [bool]$Request.NewHome
            if ($wantOld -and $wantNew) { [void]$reasons.Add('自動: 両方の EAP_HOME が指定されているため、製品どうしを比較する') }
            elseif ($wantOld -or $wantNew) { $wantPublic = $true; [void]$reasons.Add('自動: 片方の EAP_HOME だけが指定されているため、その製品で測定し、公開版の参考測定を別枠で併走させる') }
            else { $wantPublic = $true; [void]$reasons.Add('自動: EAP_HOME が指定されていないため、同梱の公開版コンパイラで参考測定する') }
        }
    }
    if ($Request.IncludePublic -and $mode -eq 'Estimate') { & $check '公開版の併走' '情報' '推測モードでは、公開版の参考測定を併走させない（推定値と実測値を混ぜないため）' '公開版で測るには「base64 モード」か「公開版」を選ぶ' }
    elseif ($Request.IncludePublic -and $mode -ne 'Passive') { $wantPublic = $true }

    # --- 製品 ---
    $products = @(
        @{ Id = 'old'; Want = $wantOld; Home = $Request.OldHome; Version = $Request.OldVersion; Config = $Request.OldConfig; Container = $Request.OldContainer; Modules = $Request.OldModules; Jars = $Request.OldJars; Files = '' },
        @{ Id = 'new'; Want = $wantNew; Home = $Request.NewHome; Version = $Request.NewVersion; Config = $Request.NewConfig; Container = $Request.NewContainer; Modules = $Request.NewModules; Jars = $Request.NewJars; Files = '' })
    $lanes = New-Object System.Collections.ArrayList
    $infos = @{}
    $zips = @{}
    if ($mode -eq 'Zip' -and -not $fatal) {
        foreach ($x in @(@($products[0], @($Request.OldZip), ''), @($products[1], @($Request.NewZip, $Request.NewManagerZip), $Request.OldZip))) {
            $files = @($x[1] | Where-Object { $_ })
            if ($files.Count) { $zips[$x[0].Id] = [JspAudit.EapZip]::Prepare([string[]]$files, $x[2], $Request.WorkDir); $x[0].Home = $zips[$x[0].Id].Home; $x[0].Files = ($files | ForEach-Object { Split-Path -Leaf $_ }) -join '、' }
        }
    }
    foreach ($p in $products) {
        if (-not $zips.ContainsKey($p.Id)) { continue }
        $z = $zips[$p.Id]
        # 組み立てたフォルダーは、指定された EAP_HOME と同じように検査する。組み立てられなければ、理由だけを持たせる
        if ($z.Errors.Count) { $i = New-Object JspAudit.EapInfo; $i.Expected = $p.Version; $i.Home = $p.Files; $i.Errors.AddRange($z.Errors); $p.Home = $p.Files }
        else { $i = [JspAudit.EapInfo]::Inspect($z.Home, $p.Version); if (-not $i.Version) { $i.Version = $z.Version } }
        $i.Evidence.InsertRange(0, $z.Evidence); $i.Warnings.AddRange($z.Warnings)
        $infos[$p.Id] = $i
    }
    foreach ($p in $products) { if ($p.Home -and -not $infos.ContainsKey($p.Id)) { $infos[$p.Id] = [JspAudit.EapInfo]::Inspect($p.Home, $p.Version) } }
    $sameHome = $infos.ContainsKey('old') -and $infos.ContainsKey('new') -and $infos.old.Home -eq $infos.new.Home

    foreach ($p in $products) {
        $l = New-Object JspAudit.Lane
        $l.Id = $p.Id; $l.Side = $p.Id; $l.Kind = [JspAudit.Lane]::Product
        $l.Title = "製品 $($p.Version)"
        $l.Method = 'EAP_HOME の Jastow / ECJ で再コンパイル'
        $fromZip = $zips.ContainsKey($p.Id)
        if ($fromZip) { $l.Title += '（zip）'; $l.Method = "EAP の zip（$($p.Files)）の Jastow / ECJ で再コンパイル" }
        [void]$lanes.Add($l)
        if (-not $p.Home) { $l.Status = '製品未指定'; $l.StatusReason = '製品未指定'; continue }
        $i = $infos[$p.Id]
        $l.Eap = $i
        $l.Evidence.AddRange($i.Evidence); $l.Warnings.AddRange($i.Warnings)
        $item = if ($fromZip) { "EAP の zip（$($p.Version) 欄）" } else { "EAP_HOME（$($p.Version) 欄）" }
        if (-not $p.Want) { $l.Status = '未実行'; $l.StatusReason = "測定方式の選択により実行しない"; & $check $item '情報' $i.Home '「自動」または「製品」を選ぶと測定する'; continue }
        $l.Requested = $true
        $error1 = $null; $fix = ''
        if (-not $i.Usable) { $error1 = $i.Errors -join '／'; $fix = if (-not $fromZip) { 'EAP_HOME（jboss-modules.jar と modules があるフォルダー）を指定する' } elseif ($p.Id -eq 'old') { "本体の zip（jboss-eap-$($p.Version).zip）を指定する" } else { "jboss-eap-$($p.Version)-maven-repository.zip と jboss-eap-$($p.Version)-installation-manager.zip を指定する" } }
        elseif ($sameHome -and -not ($i.Version -and [JspAudit.EapInfo]::SameUpdate($i.Version, $p.Version))) { $error1 = "もう一方の欄と同じ EAP_HOME が指定されている（検出した版 $($i.Version)）"; $fix = "$($p.Version) の EAP_HOME を指定する" }
        elseif ($i.Version -and -not [JspAudit.EapInfo]::SameUpdate($i.Version, $p.Version) -and -not $Request.AllowVersionMismatch) {
            $error1 = "この欄は $($p.Version) 用だが、検出した版は $($i.Version)"
            $fix = "旧・新の欄を入れ替えるか、正しい$(if ($fromZip) { '版の zip' } else { ' EAP_HOME ' })を指定する。意図した指定なら「版の不一致を許可」を選ぶ"
        }
        if ($error1) { $l.Status = '失敗'; $l.StatusReason = $error1; & $check $item '不可' "$($i.Home): $error1" $fix; continue }
        $l.BootJar = $i.BootJar
        $l.ModuleRoots.Add($i.ModulesDir)
        foreach ($m in @(Split-JspAuditList $p.Modules)) { $l.ModuleRoots.Add($m) }
        $found = if ($i.Version) { "検出した版 $($i.Version)" } else { '版不明' }
        $l.Basis = "製品同梱コンパイラで実測（$(if ($fromZip) { "$($p.Files) から取り出したもの、" })$found、Jastow $($i.JastowVersion)、ECJ $($i.EcjVersion)）" + $(if ($p.Config) { '・設定ファイルを反映' } else { '・設定差未確認（製品既定で測定）' })
        $l.BasisShort = "製品で実測（$found）" + $(if ($p.Config) { '・設定ファイルを反映' } else { '・設定差未確認' })
        $state = if ($i.Warnings.Count) { '注意' } else { 'OK' }
        & $check $item $state ("$(if ($fromZip) { "$($p.Files) → " })$($i.Home)（$found、Jastow $($i.JastowVersion)、ECJ $($i.EcjVersion)）" + $(if ($i.Warnings.Count) { '。' + ($i.Warnings -join '／') })) ''
    }

    # --- 公開版 ---
    $catalogFile = Join-Path $root 'engine\public\catalog.json'
    $failedProduct = @($lanes | Where-Object { $_.Requested -and $_.Status -eq '失敗' })
    if ($mode -eq 'Auto' -and $failedProduct.Count -and -not $wantPublic) {
        $wantPublic = $true
        [void]$reasons.Add("自動: $(($failedProduct | ForEach-Object { $_.Title }) -join '、') を読み込めないため、公開版の参考測定を別枠に追加する")
    }
    $catalog = $null
    if (Test-Path -LiteralPath $catalogFile) { $catalog = [IO.File]::ReadAllText($catalogFile, [Text.Encoding]::UTF8) | ConvertFrom-Json }
    $profileOf = @{}
    foreach ($x in @(@('refOld', 'old', 'eap-8.1.0'), @('refNew', 'new', 'eap-8.1.9'))) {
        if ($wantEstimate) { continue }
        $l = New-Object JspAudit.Lane
        $l.Id = $x[0]; $l.Side = $x[1]; $l.Kind = [JspAudit.Lane]::Public
        $l.Method = '同梱の公開版 Jastow / ECJ でコンパイル'
        [void]$lanes.Add($l)
        $prof = if ($catalog) { @($catalog.profiles | Where-Object { $_.id -eq $x[2] })[0] } else { $null }
        $l.Title = if ($prof) { $prof.title } else { "公開版（$($x[2])）" }
        if (-not $wantPublic) { $l.Status = '未実行'; $l.StatusReason = '測定方式の選択により実行しない'; continue }
        $l.Requested = $true
        if (-not $prof) { $l.Status = '失敗'; $l.StatusReason = 'engine\public がない（ZIP の展開が不完全）'; & $check $l.Title '不可' $l.StatusReason 'ZIP をすべて展開し直す'; continue }
        $l.Basis = "公開版で実測・EAP への適用は参考。対応の根拠: $($prof.basis)"
        $l.BasisShort = '公開版で実測・EAP への適用は参考（根拠は 09_実行条件）'
        $profileOf[$l.Id] = $x[2]
    }

    # --- 推測モード ---
    foreach ($x in @(@('estOld', 'old', '8.1.0'), @('estNew', 'new', '8.1.9'))) {
        if (-not $wantEstimate) { continue }
        $l = New-Object JspAudit.Lane
        $l.Id = $x[0]; $l.Side = $x[1]; $l.Kind = [JspAudit.Lane]::Estimate; $l.Requested = $true
        $l.Title = "推測 $($x[2])"
        $l.Method = 'JDK の javac だけで推定（EAP の JAR も Base64 も使わない）'
        $l.Basis = "推定値。EAP $($x[2]) の Jastow が作る Java と同じ形の Java を組み立てて javac でコンパイルし、命令の並べ方を ECJ に合わせて数えた。実際のコンパイラで測った値ではない"
        $l.BasisShort = '推定値（実際のコンパイラで測った値ではない）'
        $l.EstimateAs = $x[2]
        $l.EstimateDir = Join-Path $root 'engine\estimate'
        $l.EstimateCache = Join-Path $Request.WorkDir 'estimate'
        [void]$lanes.Add($l)
    }

    # --- 設定と追加依存 ---
    $settings = @{}
    # jboss-web.xml に servlet-container があれば、EAP はその名前の JSP 設定を使う
    $wanted = if ($Request.War -and (Test-Path -LiteralPath $Request.War -PathType Leaf)) { [JspAudit.WarInventory]::PeekServletContainer($Request.War) } else { $null }
    foreach ($p in $products) {
        try {
            $settings[$p.Id] = [JspAudit.JspSettings]::Load($p.Config, $(if ($p.Container) { $p.Container } else { $wanted }))
            if ($wanted -and $p.Container -and $p.Container -ne $wanted) { $settings[$p.Id].Notes.Add("WAR の jboss-web.xml は servlet-container `"$wanted`" を指定しているが、利用者の指定 `"$($p.Container)`" の設定を使う") }
            elseif ($wanted -and -not $p.Config) { $settings[$p.Id].Notes.Add("WAR の jboss-web.xml は servlet-container `"$wanted`" を指定している。その JSP 設定を反映するには、設定ファイルを指定する") }
            if ($p.Config) {
                $s = $settings[$p.Id]
                $names = @($s.Values.Keys)
                $t = "$($p.Config)（$(if ($s.Container) { "servlet-container $($s.Container)、" })明示された JSP 属性 $($names.Count) 個$(if ($names.Count) { ': ' + ($names -join ', ') })）"
                & $check "設定（$($p.Version) 欄）" $(if ($s.Notes.Count) { '注意' } else { 'OK' }) ($t + $(if ($s.Notes.Count) { '。' + ($s.Notes -join '／') })) ''
            }
        } catch {
            & $check "設定（$($p.Version) 欄）" '不可' "読み込めない: $($p.Config)（$($_.Exception.GetBaseException().Message)）" 'standalone.xml または jboss-cli の出力を指定する'
            $settings[$p.Id] = [JspAudit.JspSettings]::Load($null, $null)
            $fatal = $true
        }
    }
    foreach ($l in $lanes) {
        $p = $products | Where-Object { $_.Id -eq $l.Side }
        foreach ($j in @(Split-JspAuditList $Request.ExtraJars) + @(Split-JspAuditList $p.Jars)) {
            $files = if (Test-Path -LiteralPath $j -PathType Container) { @(Get-ChildItem -LiteralPath $j -Filter *.jar | ForEach-Object { $_.FullName }) } else { @($j) }
            foreach ($f in $files) {
                if (-not (Test-Path -LiteralPath $f -PathType Leaf)) { if ($l.Requested) { & $check '追加依存' '注意' "見つからない: $f" 'パスを確認する' }; continue }
                if (-not $l.ExtraJars.Contains($f)) { $l.ExtraJars.Add($f) }
            }
        }
        foreach ($k in $settings[$l.Side].SystemProperties.Keys) { $l.SystemProperties.Add("$k=$($settings[$l.Side].SystemProperties[$k])") }
        if ($hasJava) { $l.JavaExe = $java.Exe }
    }

    # --- 信頼と Java の有無 ---
    $compile = @($lanes | Where-Object { $_.Requested -and $_.Status -ne '失敗' })
    if ($compile.Count -and -not $hasJava) {
        [void]$reasons.Add('Java がないため、コンパイルは行わない（棚卸しと既存 class の読取りだけ）')
        foreach ($l in $compile) { $l.Requested = $false; $l.Status = '未実行'; $l.StatusReason = 'JDK がないため未実行。JDK 21 を指定するか、既存 class を取り込む' }
        $compile = @()
    }
    if ($mode -in 'Zip', 'Estimate') {
        # この 2 つのモードは同梱の JAR（Base64）を使わない。Java のプログラムは、指定された JDK でソースから作る
        foreach ($l in $compile) {
            if ($l.Kind -eq [JspAudit.Lane]::Public) { continue }
            try {
                if ($l.Kind -eq [JspAudit.Lane]::Estimate) { $l.EstimatorJar = [JspAudit.HelperBuilder]::Estimator($root, $Request.WorkDir, $java) }
                else { $l.HelperDir = [JspAudit.HelperBuilder]::Engine($root, $Request.WorkDir, $java, $l.Eap) }
            } catch {
                $why = "測定用の Java プログラムを作れない: $($_.Exception.GetBaseException().Message)"
                $l.Status = '失敗'; $l.StatusReason = $why
                & $check "準備: $($l.Title)" '不可' $why 'JDK 21（javac を含むもの）のフォルダーを「JDK」（CLI は -Java）に指定する'
            }
        }
        $compile = @($compile | Where-Object { $_.Status -ne '失敗' })
    }
    $bundled = @($compile | Where-Object { $mode -notin 'Zip', 'Estimate' -or $_.Kind -eq [JspAudit.Lane]::Public })
    if ($bundled.Count) {
        # 同梱の JAR は Base64 のテキストなので、使う前に作業フォルダーへ復元する
        try {
            $jars = [JspAudit.BundledJars]::Restore($root, $Request.WorkDir)
            foreach ($l in $bundled) {
                $l.HelperDir = Join-Path $jars.Dir 'helper'
                if (-not $profileOf.ContainsKey($l.Id)) { continue }
                $l.BootJar = Join-Path $jars.Dir 'public\boot\jboss-modules-2.1.6.Final.jar'
                $l.ModuleRoots.Add((Join-Path $jars.Dir "public\$($profileOf[$l.Id])\modules"))
                $l.ModuleRoots.Add((Join-Path $jars.Dir 'public\common\modules'))
            }
            & $check '同梱の JAR' 'OK' "$($jars.Count) 個を Base64 から復元した（SHA-256 一致）: $($jars.Dir)" ''
        } catch {
            $why = "復元できない: $($_.Exception.GetBaseException().Message)"
            & $check '同梱の JAR' '不可' $why 'ZIP をすべて展開し直す。直らなければ、作業フォルダーの空き容量と書込み権限を確認する'
            [void]$reasons.Add('同梱の JAR を復元できないため、コンパイルは行わない（棚卸しと既存 class の読取りだけ）')
            foreach ($l in $bundled) { $l.Status = '失敗'; $l.StatusReason = "同梱の JAR を$why" }
            $compile = @($compile | Where-Object { $_.Status -ne '失敗' })
        }
    }
    if ($compile.Count) {
        if ($Request.TrustWar) { & $check 'WAR の信頼確認' 'OK' '利用者が信頼できる WAR と確認した' '' }
        else { & $check 'WAR の信頼確認' '注意' 'コンパイル中に WAR 内のタグ検証クラスなどが動き得る。信頼の確認がなければ、棚卸しと既存 class の読取りだけを行う' '信頼できる WAR なら、確認欄を選択する（CLI は -TrustWar）' }
    }
    $o.Compile = [bool]($compile.Count -and $Request.TrustWar)

    # --- エンジンの読込み確認 ---
    $defaults = @{}
    if ($compile.Count -and -not $SkipProbe) {
        foreach ($p in [JspAudit.LaneProbe]::RunAll([JspAudit.Lane[]]$compile, $root, $Request.WorkDir)) {
            $l = $p.Lane
            if ($p.Ok) {
                $defaults[$l.Id] = $p
                if ($l.Kind -eq [JspAudit.Lane]::Estimate) { & $check "準備: $($l.Title)" 'OK' '推定に使う Java プログラムを JDK で作り、起動できた（Jastow・ECJ・EAP の JAR は使わない）' ''; continue }
                & $check "エンジン: $($l.Title)" 'OK' ("読込み成功。Jastow {0} / ECJ {1} / Undertow {2}" -f [JspAudit.Json]::Str($p.Engine, 'jastowVersion'), [JspAudit.Json]::Str($p.Engine, 'ecjVersion'), [JspAudit.Json]::Str($p.Engine, 'undertowVersion')) ''
            } else {
                $l.Status = '失敗'; $l.StatusReason = "エンジンを読み込めない: $($p.Error)"
                & $check "エンジン: $($l.Title)" '不可' $l.StatusReason '不足しているファイルを確認する。公開版の参考測定は、測定方式「製品と公開版」または「公開版」で実行できる'
            }
        }
    }
    foreach ($l in $lanes) {
        $values = $null; $origin = $null
        if ($defaults.ContainsKey($l.Id) -and $defaults[$l.Id].Defaults) { $values = $defaults[$l.Id].Defaults; $origin = "製品既定（$($l.Title) の JspDefinition から実際に読んだ値）" }
        $l.Settings.AddRange($settings[$l.Side].Effective($values, $origin))
        foreach ($n in $settings[$l.Side].Notes) { $l.Warnings.Add("設定ファイル: $n") }
    }

    # --- 既存の生成物 ---
    foreach ($e in @(
            @('old', $Request.OldClasses, $Request.OldClassMap, $Request.OldLog, $Request.OldProvenance, $Request.OldVersion),
            @('new', $Request.NewClasses, $Request.NewClassMap, $Request.NewLog, $Request.NewProvenance, $Request.NewVersion),
            @('any', $Request.AnyClasses, $Request.AnyClassMap, $Request.AnyLog, '', $null))) {
        if (-not $e[1] -and -not $e[3]) { continue }
        $missing = @($e[1..4] | Where-Object { $_ -and -not (Test-Path -LiteralPath $_) })
        $name = "既存生成物$(if ($e[5]) { "（$($e[5]) 欄）" })"
        if ($missing.Count) { & $check $name '不可' ('見つからない: ' + ($missing -join ', ')) 'パスを確認する'; $fatal = $true; continue }
        $x = New-Object JspAudit.ExistingInput
        $x.Side = $e[0]; $x.Classes = $e[1]; $x.MapCsv = $e[2]; $x.Log = $e[3]; $x.Provenance = $e[4]; $x.Expected = $e[5]
        $o.Existing.Add($x)
        $prov = if ($e[0] -eq 'any') { '由来不明として単体で計測する' } elseif ($e[4] -or ($e[1] -and (Test-Path -LiteralPath (Join-Path $e[1] 'provenance.txt')))) { '出所ファイルあり（WAR・版・世代は実行時に照合）' } else { '出所ファイルがないため、由来不明として単体で計測する' }
        & $check $name 'OK' ((@($e[1], $e[3]) | Where-Object { $_ }) -join ' / ') $prov
        [void]$reasons.Add("$name を取り込む（$prov）")
    }

    $o.Lanes.AddRange([JspAudit.Lane[]]@($lanes))
    if ($Request.Threads -gt 0) { $o.Threads = [Math]::Min(16, $Request.Threads) }
    $o.HeapMb = [Math]::Max(256, $Request.HeapMb)
    $o.UnitTimeoutSeconds = [Math]::Max(10, $Request.TimeoutSeconds)
    $o.KeepWork = $Request.KeepWork
    $o.SaveJava = $Request.SaveJava

    # --- 表示名と未確認事項 ---
    $run = @($lanes | Where-Object { $_.Requested -and $_.Status -ne '失敗' })
    $parts = New-Object System.Collections.ArrayList
    if ($o.Compile) { foreach ($l in $run) { [void]$parts.Add($l.Title) } }
    if ($o.Existing.Count) { [void]$parts.Add('既存生成物の取込') }
    if (-not $o.Compile) { [void]$parts.Insert(0, 'WAR の棚卸しと既存 class の読取り（コンパイルなし）') }
    $o.ModeLabel = $parts -join ' ＋ '
    foreach ($r in $reasons) { $o.ModeReasons.Add($r) }
    $m = Get-JspAuditMachine
    foreach ($k in $m.Keys) { $o.AddEnvironment($k, $m[$k]) }
    if ($hasJava) { $o.AddEnvironment('Java（指定元）', "$($java.Describe())［$($java.Source)］") }
    $cleared = [JspAudit.JvmProcess]::ClearedNow()
    if ($cleared.Count) { $o.AddEnvironment('子プロセスへ引き継がなかった環境変数', ($cleared -join ', ')) }
    $o.AddEnvironment('JVM の起動条件', "ヒープ上限 $($o.HeapMb) MB、並列数 $($o.Threads)、1 ページの制限時間 $($o.UnitTimeoutSeconds) 秒、file.encoding=UTF-8")
    foreach ($l in $run) {
        if ($l.Kind -eq [JspAudit.Lane]::Product) {
            $o.Unconfirmed.Add("$($l.Title): 実サーバーでの生成物との一致は、この実行では照合していない（照合するには、実サーバーの class を「既存生成物」に指定する）")
            if (-not $settings[$l.Side].FromFile) { $o.Unconfirmed.Add("$($l.Title): 実環境の JSP 設定（standalone.xml など）を指定していないため、製品既定で測定した") }
        } elseif ($l.Kind -eq [JspAudit.Lane]::Estimate) {
            $o.Unconfirmed.Add("$($l.Title): 値はすべて推定。上限（65,535 bytes）の近くでは、超える・超えないの判定が実物と入れ替わることがある。base64 モード、zip モード、EAP_HOME のどれかで測り直して確かめる")
        } else { $o.Unconfirmed.Add("$($l.Title): 製品そのものではない。製品 JAR との対応は公開情報に基づく") }
    }
    if ($run.Count) { $o.Unconfirmed.Add('グローバルモジュール、グローバルディレクトリ、デプロイメントオーバーレイ、EAR の構成は再現していない（必要なら追加依存で補う）') }

    [pscustomobject]@{
        Options = $o
        # 公開版か推測モードを使うときに、画面のどのタブでも見える位置へ出す説明
        Reference = $(if (@($run | Where-Object { $_.Kind -eq [JspAudit.Lane]::Estimate }).Count) { '推測モード: 大きさはすべて推定値で、Jastow・ECJ で測った値ではない。上限に近い JSP は、ほかの方式で測り直す。' } elseif (@($run | Where-Object { $_.Kind -eq [JspAudit.Lane]::Public }).Count) { if (@($run | Where-Object { $_.Kind -eq [JspAudit.Lane]::Product }).Count) { '公開版の欄は「公開版で実測・EAP への適用は参考」。製品の欄とは分けて表示する。' } else { '公開版で実測・EAP への適用は参考（JBoss EAP 製品では測定しない）' } } else { '' })
        Checks  = $checks.ToArray()
        Reasons = @($reasons)
        CanRun  = -not $fatal
        NeedsTrust = [bool]($compile.Count -and -not $Request.TrustWar)
        # 信頼を確認したときに採用する測定方式（確認前の画面表示に使う）
        TrustedLabel = (@($run | ForEach-Object { $_.Title }) + @($(if ($o.Existing.Count) { '既存生成物の取込' }))) -join ' ＋ '
        Java    = $java
    }
}

Export-ModuleMember -Function Get-JspAuditRoot, Get-JspAuditVersion, Get-JspAuditBlocker, Import-JspAuditCore, Split-JspAuditList,
    New-JspAuditRequest, Find-JspAuditJava, Get-JspAuditMachine, New-JspAuditPlan
