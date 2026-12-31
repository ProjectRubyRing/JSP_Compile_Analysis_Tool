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
    # 解析用の JVM は別の作業フォルダーから起動するため、ここで絶対パスにする。
    foreach ($part in $Text -split ';') {
        $path = $part.Trim().Trim('"')
        if ($path) { $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($path) }
    }
}

# ==== 2. 計画 ====

function New-JspAuditRequest {
    <#
    .SYNOPSIS
        調査の指定をまとめた表を作る。指定しなかった項目は既定値になる。
    #>
    param([hashtable]$Values = @{})
    $r = @{
        War = ''; OutDir = ''; WorkDir = ''; Java = ''; Mode = ''
        OldVersion = '8.1.0'; NewVersion = '8.1.9'
        OldZip = ''; NewZip = ''; NewManagerZip = ''; OldConfig = ''; NewConfig = ''; OldContainer = ''; NewContainer = ''
        OldModules = ''; NewModules = ''; OldJars = ''; NewJars = ''; ExtraJars = ''
        OldClasses = ''; OldClassMap = ''; OldLog = ''; OldProvenance = ''
        NewClasses = ''; NewClassMap = ''; NewLog = ''; NewProvenance = ''
        AnyClasses = ''; AnyClassMap = ''; AnyLog = ''
        AllowVersionMismatch = $false; TrustWar = $false; SkipSettingComparison = $false
        Notice = [decimal]80; Warning = [decimal]90; Danger = [decimal]95
        Threads = 0; HeapMb = 1024; TimeoutSeconds = 300; KeepWork = $false; SaveJava = $false
    }
    foreach ($k in $Values.Keys) {
        if (-not $r.ContainsKey($k)) { throw "不明な指定: $k" }
        if ($null -ne $Values[$k]) { $r[$k] = $Values[$k] }
    }
    foreach ($k in 'War', 'OutDir', 'WorkDir', 'Java', 'OldZip', 'NewZip', 'NewManagerZip', 'OldConfig', 'NewConfig', 'OldClasses', 'OldClassMap', 'OldLog', 'OldProvenance',
        'NewClasses', 'NewClassMap', 'NewLog', 'NewProvenance', 'AnyClasses', 'AnyClassMap', 'AnyLog') { $r[$k] = ([string]$r[$k]).Trim().Trim('"') }
    if (-not $r.Mode) { $r.Mode = if ($r.OldZip -or $r.NewZip -or $r.NewManagerZip) { 'Zip' } else { 'Estimate' } }
    if ($r.Mode -notin 'Zip', 'Estimate') { throw '測定方式には Zip または Estimate を指定してください。' }
    if (-not $r.OutDir) { $r.OutDir = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'JspAudit' }
    if (-not $r.WorkDir) { $r.WorkDir = Join-Path $env:LOCALAPPDATA 'JspAudit\work' }
    return $r
}

function Find-JspAuditJava {
    <#
    .SYNOPSIS
        Java の候補を探す。起動はせず、release ファイルの版と javac の有無だけを見る。
        どちらのモードも javac を使うので JDK を先に、その中では Java 21、次に見つけた順に並べる。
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
        [void]$list.Add([pscustomobject]@{ Home = $h; Major = $major; Source = $Source; Order = $list.Count; Compiler = Test-Path -LiteralPath (Join-Path $h 'bin\javac.exe') -PathType Leaf })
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
    $list | Where-Object { $_.Major -ge 17 -or $_.Major -eq 0 } | Sort-Object @{ Expression = { if ($_.Compiler) { 0 } else { 1 } } }, @{ Expression = { if ($_.Major -eq 21) { 0 } else { 1 } } }, Order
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
    if ($bad) { & $check 'しきい値' '不可' $bad '値を直してください'; $fatal = $true }
    else { $o.Thresholds = New-Object JspAudit.Thresholds($Request.Notice, $Request.Warning, $Request.Danger) }

    if (-not $Request.War) { & $check 'WAR' '不可' '指定されていません' 'WAR ファイルを選択してください'; $fatal = $true }
    elseif (-not (Test-Path -LiteralPath $Request.War -PathType Leaf)) { & $check 'WAR' '不可' "見つかりません: $($Request.War)" 'パスを確認してください'; $fatal = $true }
    else { $f = Get-Item -LiteralPath $Request.War; & $check 'WAR' 'OK' ('{0}（{1:N0} バイト、{2:yyyy-MM-dd HH:mm:ss}）' -f $f.FullName, $f.Length, $f.LastWriteTime) '' }

    foreach ($p in @(@('出力先', $Request.OutDir), @('作業フォルダー', $Request.WorkDir))) {
        try {
            [void][IO.Directory]::CreateDirectory($p[1])
            $probe = Join-Path $p[1] ('.write-' + [guid]::NewGuid().ToString('N'))
            [IO.File]::WriteAllText($probe, '')
            [IO.File]::Delete($probe)
            $free = (New-Object IO.DriveInfo([IO.Path]::GetPathRoot([IO.Path]::GetFullPath($p[1])))).AvailableFreeSpace
            $need = 300MB
            if ($p[0] -eq '作業フォルダー' -and (Test-Path -LiteralPath $Request.War -PathType Leaf)) { $need += 10 * (Get-Item -LiteralPath $Request.War).Length }
            if ($p[0] -eq '作業フォルダー' -and $Request.Mode -eq 'Zip') { $need += 700MB }
            if ($free -lt $need) { & $check $p[0] '注意' ('{0}（空き {1:N0} MB。目安 {2:N0} MB）' -f $p[1], ($free / 1MB), ($need / 1MB)) '空き容量を増やすか、別のドライブを指定してください' }
            else { & $check $p[0] 'OK' ('{0}（空き {1:N0} MB）' -f $p[1], ($free / 1MB)) '' }
        } catch { & $check $p[0] '不可' "書き込めません: $($p[1])（$($_.Exception.GetBaseException().Message)）" '書き込める場所を指定してください'; $fatal = $true }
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
        $note = if ($java.Major -eq 21) { '' } else { '推奨は Java 21 です（EAP 8.1 の標準）。実環境と同じ版を指定してください' }
        & $check 'Java' $(if ($java.Major -eq 21) { 'OK' } else { '注意' }) ("$($java.Describe())［$($java.Source)］") $note
    } else {
        $text = if ($null -ne $java) { $java.Describe() } else { 'Java 17 以上が見つかりません' }
        & $check 'Java' '注意' $text 'コンパイルするには、JDK 21 のフォルダーを指定してください。なくても、ファイル一覧の作成と既存 class の読み取りはできます'
    }

    # --- 測定方式の決定 ---
    $mode = $Request.Mode
    $hasZip = $Request.OldZip -or $Request.NewZip -or $Request.NewManagerZip
    if ($mode -eq 'Zip') {
        [void]$reasons.Add('zip モードでは、指定した ZIP 内の Jastow と ECJ で JSP をコンパイルし、メソッド長を実測します。')
        if (-not $hasZip) {
            & $check '測定方式' '不可' 'EAP の ZIP が指定されていません' "$($Request.OldVersion) の本体 ZIP または $($Request.NewVersion) の Maven リポジトリ ZIP を指定してください"
            $fatal = $true
        }
    } elseif ($mode -eq 'Estimate') {
        [void]$reasons.Add('憶測モードでは、JDK の javac を使って EAP 8.1.0 と 8.1.9 のメソッド長を推定します。')
        if ($hasZip) { & $check 'EAP の ZIP' '情報' '憶測モードでは指定した ZIP を使いません。' '実測するには zip モードを選んでください' }
        if ($Request.OldVersion -ne '8.1.0' -or $Request.NewVersion -ne '8.1.9') {
            & $check '対象バージョン' '不可' '憶測モードで推定できるのは EAP 8.1.0 と 8.1.9 です。' '対象バージョンを既定値に戻してください'
            $fatal = $true
        }
    } else { throw '測定方式には Zip または Estimate を指定してください。' }

    $products = @(
        @{ Id = 'old'; Zip = @($Request.OldZip); Fallback = ''; Version = $Request.OldVersion; Config = $Request.OldConfig; Container = $Request.OldContainer; Modules = $Request.OldModules; Jars = $Request.OldJars },
        @{ Id = 'new'; Zip = @($Request.NewZip, $Request.NewManagerZip); Fallback = $Request.OldZip; Version = $Request.NewVersion; Config = $Request.NewConfig; Container = $Request.NewContainer; Modules = $Request.NewModules; Jars = $Request.NewJars })
    $lanes = New-Object System.Collections.ArrayList
    foreach ($p in $products) {
        $l = New-Object JspAudit.Lane
        $l.Side = $p.Id
        [void]$lanes.Add($l)
        if ($mode -eq 'Estimate') {
            $l.Id = if ($p.Id -eq 'old') { 'estOld' } else { 'estNew' }
            $l.Kind = [JspAudit.Lane]::Estimate
            $l.Requested = $true
            $l.Title = "推定 $($p.Version)"
            $l.Method = 'JDK の javac でメソッド長を推定'
            $l.Basis = "EAP $($p.Version) の JSP 翻訳を模した Java を javac でコンパイルし、ECJ の命令配置に合わせて長さを推定します。"
            $l.BasisShort = '推定値（JDK の javac を使用）'
            $l.EstimateAs = $p.Version
            $l.EstimateDir = Join-Path $root 'engine\estimate'
            $l.EstimateCache = Join-Path $Request.WorkDir 'estimate'
            continue
        }

        $l.Id = $p.Id
        $l.Kind = [JspAudit.Lane]::Product
        $l.Title = "製品 $($p.Version)"
        $files = @($p.Zip | Where-Object { $_ })
        if (-not $files.Count -or $fatal) { $l.Status = '製品未指定'; $l.StatusReason = '製品未指定'; continue }
        $l.Requested = $true
        $l.Title += '（zip）'
        $names = ($files | ForEach-Object { Split-Path -Leaf $_ }) -join '、'
        $l.Method = "EAP の ZIP（$names）内の Jastow と ECJ で再コンパイル"
        if ($p.Id -eq 'new' -and $lanes[0].Status -eq '失敗') { $p.Fallback = '' }
        $zip = [JspAudit.EapZip]::Prepare([string[]]$files, $p.Fallback, $Request.WorkDir)
        $i = $zip.Inspect($p.Version, $names)
        $l.Eap = $i
        $l.Evidence.AddRange($i.Evidence); $l.Warnings.AddRange($i.Warnings)
        $item = "EAP の ZIP（$($p.Version) 欄）"
        $error1 = $null
        if (-not $i.Usable) {
            $error1 = $i.Errors -join '／'
            $fix = if ($p.Id -eq 'old') { "本体の ZIP（jboss-eap-$($p.Version).zip）を指定してください" } else { "jboss-eap-$($p.Version)-maven-repository.zip を指定し、必要に応じて installation-manager の ZIP を追加してください" }
        } elseif ($p.Id -eq 'new' -and $lanes[0].Eap -and $lanes[0].Eap.Usable -and $lanes[0].Eap.Home -eq $i.Home -and $lanes[0].Status -ne '失敗') {
            $error1 = '旧版と新版に同じ ZIP が指定されています。'
            $fix = '版ごとに違う ZIP を指定してください'
        } elseif ($i.Version -and -not [JspAudit.EapInfo]::SameUpdate($i.Version, $p.Version) -and -not $Request.AllowVersionMismatch) {
            $error1 = "この欄は $($p.Version) 用ですが、検出した版は $($i.Version) です"
            $fix = '正しい版の ZIP を指定してください。意図した指定なら「版の不一致を許可」を選んでください'
        }
        if ($error1) { $l.Status = '失敗'; $l.StatusReason = $error1; & $check $item '不可' "$names（$error1）" $fix; continue }
        $l.BootJar = $i.BootJar
        $l.ModuleRoots.Add($i.ModulesDir)
        foreach ($m in @(Split-JspAuditList $p.Modules)) { $l.ModuleRoots.Add($m) }
        $found = if ($i.Version) { "検出した版 $($i.Version)" } else { '版不明' }
        $l.Basis = "ZIP 内のコンパイラで実測（$names、$found、Jastow $($i.JastowVersion)、ECJ $($i.EcjVersion)）" + $(if ($p.Config) { '・設定ファイルを反映' } else { '・製品の既定設定を使用' })
        $l.BasisShort = "製品で実測（$found）" + $(if ($p.Config) { '・設定ファイルを反映' } else { '・設定差未確認' })
        $state = if ($i.Warnings.Count) { '注意' } else { 'OK' }
        & $check $item $state ("$names → $($i.Home)（$found、Jastow $($i.JastowVersion)、ECJ $($i.EcjVersion)）" + $(if ($i.Warnings.Count) { '。' + ($i.Warnings -join '／') })) ''
    }

    # --- 設定と追加依存 ---
    $settings = @{}
    # jboss-web.xml に servlet-container があれば、EAP はその名前の JSP 設定を使う
    $wanted = if ($Request.War -and (Test-Path -LiteralPath $Request.War -PathType Leaf)) { [JspAudit.WarInventory]::PeekServletContainer($Request.War) } else { $null }
    foreach ($p in $products) {
        try {
            $settings[$p.Id] = [JspAudit.JspSettings]::Load($p.Config, $(if ($p.Container) { $p.Container } else { $wanted }))
            if ($wanted -and $p.Container -and $p.Container -ne $wanted) { $settings[$p.Id].Notes.Add("WAR の jboss-web.xml は servlet-container `"$wanted`" を指定していますが、利用者が指定した `"$($p.Container)`" の設定を使います") }
            elseif ($wanted -and -not $p.Config) { $settings[$p.Id].Notes.Add("WAR の jboss-web.xml は servlet-container `"$wanted`" を指定しています。その JSP 設定を反映するには、設定ファイルを指定してください") }
            if ($p.Config) {
                $s = $settings[$p.Id]
                $names = @($s.Values.Keys)
                $t = "$($p.Config)（$(if ($s.Container) { "servlet-container $($s.Container)、" })明示された JSP 属性 $($names.Count) 個$(if ($names.Count) { ': ' + ($names -join ', ') })）"
                & $check "設定（$($p.Version) 欄）" $(if ($s.Notes.Count) { '注意' } else { 'OK' }) ($t + $(if ($s.Notes.Count) { '。' + ($s.Notes -join '／') })) ''
            }
        } catch {
            & $check "設定（$($p.Version) 欄）" '不可' "読み込めません: $($p.Config)（$($_.Exception.GetBaseException().Message)）" 'standalone.xml または jboss-cli の出力を指定してください'
            $settings[$p.Id] = [JspAudit.JspSettings]::Load($null, $null)
            $fatal = $true
        }
    }
    foreach ($l in $lanes) {
        $p = $products | Where-Object { $_.Id -eq $l.Side }
        foreach ($j in @(Split-JspAuditList $Request.ExtraJars) + @(Split-JspAuditList $p.Jars)) {
            $files = if (Test-Path -LiteralPath $j -PathType Container) { @(Get-ChildItem -LiteralPath $j -Filter *.jar | ForEach-Object { $_.FullName }) } else { @($j) }
            foreach ($f in $files) {
                if (-not (Test-Path -LiteralPath $f -PathType Leaf)) { if ($l.Requested) { & $check '追加依存' '注意' "見つかりません: $f" 'パスを確認してください' }; continue }
                if (-not $l.ExtraJars.Contains($f)) { $l.ExtraJars.Add($f) }
            }
        }
        foreach ($k in $settings[$l.Side].SystemProperties.Keys) { $l.SystemProperties.Add("$k=$($settings[$l.Side].SystemProperties[$k])") }
        if ($hasJava) { $l.JavaExe = $java.Exe }
    }

    # --- 信頼と Java の有無 ---
    $compile = @($lanes | Where-Object { $_.Requested -and $_.Status -ne '失敗' })
    if ($compile.Count -and -not $hasJava) {
        [void]$reasons.Add('Java がないため、コンパイルは行いません（ファイル一覧の作成と、既存 class の読み取りだけを行います）')
        foreach ($l in $compile) { $l.Requested = $false; $l.Status = '未実行'; $l.StatusReason = 'JDK がないため実行していません。JDK 21 を指定するか、既存の class を取り込んでください' }
        $compile = @()
    }
    if (-not $fatal -and ($Request.TrustWar -or -not $SkipProbe)) {
        $estimator = $null
        foreach ($l in $compile) {
            try {
                if ($mode -eq 'Estimate') {
                    if (-not $estimator) { $estimator = [JspAudit.HelperBuilder]::Estimator($root, $Request.WorkDir, $java) }
                    $l.EstimatorJar = $estimator
                } else { $l.HelperDir = [JspAudit.HelperBuilder]::Engine($root, $Request.WorkDir, $java, $l.Eap) }
            } catch {
                $why = "測定用の Java プログラムを作れません: $($_.Exception.GetBaseException().Message)"
                $l.Status = '失敗'; $l.StatusReason = $why
                & $check "準備: $($l.Title)" '不可' $why 'JDK 17 以上（javac を含むもの）のフォルダーと、作業フォルダーを確認してください'
            }
        }
        $compile = @($compile | Where-Object { $_.Status -ne '失敗' })
    }
    if ($compile.Count) {
        $comparison = if ($Request.SkipSettingComparison) { '基準だけを測定します。' } else { '基準と 7 通りの設定で比較します。タグ検証クラスなどが版ごとに繰り返し実行されることがあります。' }
        & $check 'JSP 設定比較' 'OK' $comparison ''
        if ($Request.TrustWar) { & $check 'WAR の信頼確認' 'OK' '利用者が信頼できる WAR と確認しました' '' }
        else { & $check 'WAR の信頼確認' '注意' 'コンパイル中に WAR 内のタグ検証クラスなどが動く可能性があります。信頼の確認がなければ、ファイル一覧の作成と既存 class の読み取りだけを行います。' '信頼できる WAR なら、確認欄にチェックを入れてください（CLI は -TrustWar）' }
    }

    # --- エンジンの読込み確認 ---
    $defaults = @{}
    if ($compile.Count -and -not $SkipProbe -and -not $fatal) {
        # 推定対象の版を使うのは本処理から。起動と API 宣言のコンパイルは共通なので一度だけ確認する。
        $probes = if ($mode -eq 'Estimate') { $compile[0] } else { $compile }
        foreach ($p in [JspAudit.LaneProbe]::RunAll([JspAudit.Lane[]]@($probes), $root, $Request.WorkDir)) {
            $l = $p.Lane
            if ($p.Ok) {
                $defaults[$l.Id] = $p
                if ($mode -eq 'Estimate') { & $check '推定プログラム' 'OK' 'JDK で推定プログラムと API 宣言をコンパイルし、起動を確認しました。' ''; continue }
                & $check "エンジン: $($l.Title)" 'OK' ("読み込めました。Jastow {0} / ECJ {1} / Undertow {2}" -f [JspAudit.Json]::Str($p.Engine, 'jastowVersion'), [JspAudit.Json]::Str($p.Engine, 'ecjVersion'), [JspAudit.Json]::Str($p.Engine, 'undertowVersion')) ''
            } else {
                $why = "測定プログラムを起動できませんでした。$($p.Error)"
                $failed = if ($mode -eq 'Estimate') { $compile } else { $l }
                foreach ($f in $failed) { $f.Status = '失敗'; $f.StatusReason = $why }
                & $check "準備: $($l.Title)" '不可' $why 'JDK、作業フォルダー、指定したファイルを確認してください'
            }
        }
    }
    foreach ($l in $lanes) {
        $values = $null; $origin = $null
        if ($defaults.ContainsKey($l.Id) -and $defaults[$l.Id].Defaults) { $values = $defaults[$l.Id].Defaults; $origin = "製品既定（$($l.Title) の JspDefinition から実際に読んだ値）" }
        $l.Settings.AddRange($settings[$l.Side].Effective($values, $origin))
        if ($settings[$l.Side].Container) { $l.Container = $settings[$l.Side].Container }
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
        if ($missing.Count) { & $check $name '不可' ('見つかりません: ' + ($missing -join ', ')) 'パスを確認してください'; $fatal = $true; continue }
        $x = New-Object JspAudit.ExistingInput
        $x.Side = $e[0]; $x.Classes = $e[1]; $x.MapCsv = $e[2]; $x.Log = $e[3]; $x.Provenance = $e[4]; $x.Expected = $e[5]
        $o.Existing.Add($x)
        $prov = if ($e[0] -eq 'any') { '由来不明として単体で測定します' } elseif ($e[4] -or ($e[1] -and (Test-Path -LiteralPath (Join-Path $e[1] 'provenance.txt')))) { '出所ファイルあり（WAR・版・世代は実行時に照合します）' } else { '出所ファイルがないため、由来不明として単体で測定します' }
        & $check $name 'OK' ((@($e[1], $e[3]) | Where-Object { $_ }) -join ' / ') $prov
        [void]$reasons.Add("$name を取り込みます（$prov）")
    }

    $o.Lanes.AddRange([JspAudit.Lane[]]@($lanes))
    # 並列数の指定は合計の上限として扱い、版と設定の組み合わせは 1 つずつ測る
    if ($Request.Threads -gt 0) { $o.Threads = [Math]::Min(16, $Request.Threads); $o.ParallelLanes = 1 }
    $o.HeapMb = [Math]::Max(256, $Request.HeapMb)
    $o.UnitTimeoutSeconds = [Math]::Max(10, $Request.TimeoutSeconds)
    $o.KeepWork = $Request.KeepWork
    $o.SaveJava = $Request.SaveJava
    $o.SkipSettingComparison = $Request.SkipSettingComparison

    # --- 表示名と未確認事項 ---
    $run = @($lanes | Where-Object { $_.Requested -and $_.Status -ne '失敗' })
    if (-not $run.Count -and @($lanes | Where-Object { $_.Status -eq '失敗' }).Count) { $fatal = $true }
    $o.Compile = [bool]($run.Count -and $Request.TrustWar -and -not $fatal)
    $parts = New-Object System.Collections.ArrayList
    if ($o.Compile) { foreach ($l in $run) { [void]$parts.Add($l.Title) } }
    if ($o.Existing.Count) { [void]$parts.Add('既存生成物の取り込み') }
    if (-not $o.Compile) { [void]$parts.Insert(0, 'WAR のファイル一覧の作成と、既存 class の読み取り（コンパイルなし）') }
    $o.ModeLabel = $parts -join ' ＋ '
    foreach ($r in $reasons) { $o.ModeReasons.Add($r) }
    $m = Get-JspAuditMachine
    foreach ($k in $m.Keys) { $o.AddEnvironment($k, $m[$k]) }
    if ($hasJava) { $o.AddEnvironment('Java（指定元）', "$($java.Describe())［$($java.Source)］") }
    $cleared = [JspAudit.JvmProcess]::ClearedNow()
    if ($cleared.Count) { $o.AddEnvironment('測定用の JVM に渡さなかった環境変数', ($cleared -join ', ')) }
    $o.AddEnvironment('JVM の起動条件', "ヒープ上限 $($o.HeapMb) MB、並列数 $($o.Threads)、1 ページの制限時間 $($o.UnitTimeoutSeconds) 秒、file.encoding=UTF-8")
    foreach ($l in $run) {
        if ($l.Kind -eq [JspAudit.Lane]::Product) {
            $o.Unconfirmed.Add("$($l.Title): 実サーバーでの生成物との一致は、この実行では照合していません（照合するには、実サーバーの class を「既存生成物」に指定してください）")
            if (-not $settings[$l.Side].FromFile) { $o.Unconfirmed.Add("$($l.Title): 実環境の JSP 設定（standalone.xml など）を指定していないため、製品の既定の設定を使いました") }
        } elseif ($l.Kind -eq [JspAudit.Lane]::Estimate) {
            $o.Unconfirmed.Add("$($l.Title) のメソッド長は推定値です。65,535 バイトに近い場合は、zip モードで実測して上限を超えるか確認してください。")
        }
    }
    if ($run.Count) { $o.Unconfirmed.Add('グローバルモジュール、グローバルディレクトリ、デプロイメントオーバーレイ、EAR の構成は再現していません（必要なら「追加依存 JAR」で補ってください）') }

    [pscustomobject]@{
        Options = $o
        Reference = $(if ($run.Count -and $mode -eq 'Estimate') { '憶測モードのメソッド長は推定値です。上限に近い JSP は zip モードで実測してください。' } else { '' })
        Checks  = $checks.ToArray()
        Reasons = @($reasons)
        CanRun  = -not $fatal
        NeedsTrust = [bool]($run.Count -and -not $Request.TrustWar)
        # 信頼を確認したときに採用する測定方式（確認前の画面表示に使う）
        TrustedLabel = (@($run | ForEach-Object { $_.Title }) + @($(if ($o.Existing.Count) { '既存生成物の取り込み' }))) -join ' ＋ '
        Java    = $java
    }
}

Export-ModuleMember -Function Get-JspAuditRoot, Get-JspAuditVersion, Get-JspAuditBlocker, Import-JspAuditCore, Split-JspAuditList,
    New-JspAuditRequest, Find-JspAuditJava, Get-JspAuditMachine, New-JspAuditPlan
