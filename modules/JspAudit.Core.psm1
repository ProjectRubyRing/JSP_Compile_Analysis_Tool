# 中核の C# を読み込む。Windows PowerShell 5.1 と .NET Framework だけで動く。
Set-StrictMode -Version 2.0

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

Export-ModuleMember -Function Get-JspAuditRoot, Get-JspAuditVersion, Get-JspAuditBlocker, Import-JspAuditCore, Split-JspAuditList
