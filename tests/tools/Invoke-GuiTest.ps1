<#
.SYNOPSIS
    Start-JspAudit.bat から画面を起動し、UI オートメーションで操作して結果を確かめる（対話できるデスクトップが必要）。
.DESCRIPTION
    WAR の指定 → 環境チェック → 解析開始 → 信頼確認で「はい」→ 完了待ち → 画面を閉じる、までを実際のボタンで行う。
    -CancelAfter を付けると、その秒数の後に「中止」を押す。画面は PrintWindow で撮るため、ほかの画面は写らない。
#>
param(
    [Parameter(Mandatory = $true)][string]$Bat,
    [Parameter(Mandatory = $true)][string]$War,
    [Parameter(Mandatory = $true)][string]$OutDir,
    [Parameter(Mandatory = $true)][string]$ShotDir,
    [string]$Java, [string]$OldHome, [string]$NewHome,
    # 測定方式の表示名。省略すると、起動したときのまま（自動）
    [string]$Mode,
    [ValidateSet('Yes', 'No', 'Checkbox')][string]$Trust = 'Yes',
    [double]$CancelAfter = 0,
    [switch]$OpenExcel,
    [int]$Timeout = 150
)
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms
Add-Type -ReferencedAssemblies System.Drawing @'
using System; using System.Drawing; using System.Runtime.InteropServices;
public static class Shot {
  [StructLayout(LayoutKind.Sequential)] public struct R { public int L, T, Rt, B; }
  [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out R r);
  [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint f);
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
  [DllImport("kernel32.dll")] static extern bool FreeConsole();
  [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);
  [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateFileW(string n, uint access, uint share, IntPtr sa, uint mode, uint flags, IntPtr t);
  [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
  [StructLayout(LayoutKind.Explicit, CharSet = CharSet.Unicode)] struct Rec {
    [FieldOffset(0)] public short Type; [FieldOffset(4)] public int Down; [FieldOffset(8)] public short Repeat; [FieldOffset(10)] public short Vk;
    [FieldOffset(12)] public short Scan; [FieldOffset(14)] public char Ch; [FieldOffset(16)] public int State; }
  [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool WriteConsoleInputW(IntPtr h, Rec[] r, int n, out int written);
  /// 指定したプロセスのコンソールにだけ、キー 1 つを送る（ほかの画面には影響しない）
  public static bool Key(int pid, char c) {
    FreeConsole();
    if (!AttachConsole(pid)) { AttachConsole(-1); return false; }
    IntPtr h = CreateFileW("CONIN$", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
    Rec d = new Rec(); d.Type = 1; d.Down = 1; d.Repeat = 1; d.Vk = (short)char.ToUpperInvariant(c); d.Ch = c;
    Rec u = d; u.Down = 0;
    int n; bool ok = WriteConsoleInputW(h, new Rec[] { d, u }, 2, out n) && n == 2;
    CloseHandle(h); FreeConsole(); AttachConsole(-1);
    return ok;
  }
  public static void Click(IntPtr button) { PostMessage(button, 0x00F5, IntPtr.Zero, IntPtr.Zero); }
  public static void Save(IntPtr h, string path) {
    R r; GetWindowRect(h, out r);
    using (Bitmap b = new Bitmap(r.Rt - r.L, r.B - r.T)) { using (Graphics g = Graphics.FromImage(b)) { IntPtr dc = g.GetHdc(); PrintWindow(h, dc, 2); g.ReleaseHdc(dc); } b.Save(path); }
  }
}
'@
[void][Shot]::SetProcessDPIAware()
$A = [System.Windows.Automation.AutomationElement]
$T = [System.Windows.Automation.TreeScope]
[void][IO.Directory]::CreateDirectory($ShotDir)
$script:n = 0

function Wait-For([scriptblock]$Test, [int]$Seconds, [string]$What) {
    $end = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $end) { $r = & $Test; if ($r) { return $r }; Start-Sleep -Milliseconds 200 }
    throw "待ち時間切れ: $What"
}
function Find-Element($Root, [string]$Name, [string]$Type) {
    $c = New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, $Name)
    if ($Type) { $c = New-Object System.Windows.Automation.AndCondition($c, (New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, [System.Windows.Automation.ControlType]::$Type))) }
    $Root.FindFirst($T::Descendants, $c)
}
function Set-Text($Root, [string]$Name, [string]$Value) {
    $e = Find-Element $Root $Name 'Edit'
    if (-not $e) { throw "入力欄がない: $Name" }
    $e.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($Value)
}
function Invoke-Button($Root, [string]$Name) {
    $e = Wait-For { $x = Find-Element $Root $Name 'Button'; if ($x -and $x.Current.IsEnabled) { $x } } 30 "ボタン $Name"
    $e.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}
function Select-Tab($Root, [string]$Name) {
    (Find-Element $Root $Name 'TabItem').GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Milliseconds 300
}
function Save-Shot($Window, [string]$Name) {
    $script:n++
    $f = Join-Path $ShotDir ('{0:D2}_{1}.png' -f $script:n, $Name)
    [Shot]::Save([IntPtr]$Window.Current.NativeWindowHandle, $f)
    "画面: $f"
}
function Get-Status($Root) { $e = $Root.FindFirst($T::Descendants, (New-Object System.Windows.Automation.PropertyCondition($A::AutomationIdProperty, 'PhaseText'))); if ($e) { $e.Current.Name } }
function Get-ById($Root, [string]$Id) { $Root.FindFirst($T::Descendants, (New-Object System.Windows.Automation.PropertyCondition($A::AutomationIdProperty, $Id))) }

$title = 'JSP 65,535 バイト上限調査'
$byTitle = New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, $title)
if ($A::RootElement.FindFirst($T::Children, $byTitle)) { throw 'すでに同じ画面が開いているため、試験を中止した' }

# エクスプローラーでのダブルクリックと同じ経路（関連付けによる起動）で開始する。
# この試験を動かしている PowerShell の実行ポリシーやモジュールの場所は、引き継がせない
$keep = @{}
foreach ($v in 'PSExecutionPolicyPreference', 'PSModulePath') { $keep[$v] = [Environment]::GetEnvironmentVariable($v); [Environment]::SetEnvironmentVariable($v, $null) }
$p = Start-Process -FilePath $Bat -PassThru
foreach ($v in @($keep.Keys)) { [Environment]::SetEnvironmentVariable($v, $keep[$v]) }
$sw = [Diagnostics.Stopwatch]::StartNew()
$asked = $false
$w = Wait-For {
    $x = $A::RootElement.FindFirst($T::Children, $byTitle)
    if ($x) { return $x }
    # 実行ポリシーが初期状態（Restricted）の PC では、開く前に確認が出る。利用者と同じく Y を押す
    if (-not $script:asked -and @(Get-CimInstance Win32_Process -Filter "Name = 'choice.exe' AND ParentProcessId = $($p.Id)").Count) { $script:asked = [Shot]::Key($p.Id, 'y'); $sw.Restart() }
} 60 '画面の表示'
"実行ポリシーの確認: $(if ($asked) { 'Y を押した' } else { 'なし' })"
"画面が開くまで {0:0.0} 秒" -f $sw.Elapsed.TotalSeconds
Start-Sleep -Milliseconds 800
Save-Shot $w '起動直後'
Set-Text $w 'WAR' $War
Set-Text $w '出力先' $OutDir
if ($Mode) {
    $box = Find-Element $w '測定方式' 'ComboBox'
    $open = $box.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern); $open.Expand()
    $item = Wait-For { Find-Element $box $Mode 'ListItem' } 10 "測定方式の選択肢 $Mode"
    $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); $open.Collapse()
    Save-Shot $w '測定方式'
}
if ($Java) { Select-Tab $w '詳細設定'; Set-Text $w 'JDK' $Java; Save-Shot $w '詳細設定' }
Select-Tab $w '製品・既存生成物'
if ($OldHome -or $NewHome) {
    $edits = $w.FindAll($T::Descendants, (New-Object System.Windows.Automation.AndCondition((New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, 'EAP_HOME')), (New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, [System.Windows.Automation.ControlType]::Edit)))))
    if ($OldHome) { $edits[0].GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($OldHome) }
    if ($NewHome) { $edits[1].GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($NewHome) }
}
Save-Shot $w '製品の指定'
if ($Trust -eq 'Checkbox') { (Find-Element $w 'この WAR は信頼できる' 'CheckBox').GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle() }
Invoke-Button $w '環境チェック'
[void](Wait-For { $b = Find-Element $w '解析開始' 'Button'; $c = Find-Element $w '環境チェック' 'Button'; $b.Current.IsEnabled -and $c.Current.IsEnabled } 60 '環境チェックの完了')
Save-Shot $w '環境チェック'
$band = Get-ById $w 'RefText'
"参考の表示: $(if ($band) { $band.Current.Name } else { 'なし' })"
Invoke-Button $w '解析開始'
if ($Trust -ne 'Checkbox') {
    $dlg = Wait-For { Find-Element $w 'WAR の信頼確認' 'Window' } 20 '信頼確認の表示'
    Save-Shot $dlg '信頼確認'
    # メッセージボックスのボタンは Win32 の部品なので、識別子（はい = 6、いいえ = 7）で探して押す
    [Shot]::Click([IntPtr](Get-ById $dlg $(if ($Trust -eq 'Yes') { '6' } else { '7' })).Current.NativeWindowHandle)
}
[void](Wait-For { $c = Find-Element $w '中止' 'Button'; $c.Current.IsEnabled -or (Get-Status $w) -like '完了*' } 60 '解析の開始')
Start-Sleep -Seconds 2
Save-Shot $w '解析中'
if ($CancelAfter -gt 0) { Start-Sleep -Milliseconds ([int]($CancelAfter * 1000)); Invoke-Button $w '中止' }
$end = Wait-For { $s = Get-Status $w; if ($s -like '完了しました*' -or $s -like '中止しました*' -or $s -like '続行できません*' -or $s -like 'WAR を開けません*') { $s } } $Timeout '解析の完了'
"状態: $end"
"件数: $((Get-ById $w 'CountText').Current.Name)"
Save-Shot $w '完了'
if ($OpenExcel) {
    $before = @(Get-Process excel -ErrorAction SilentlyContinue | ForEach-Object { $_.Id })
    # 以前に開いた別の報告書と取り違えないよう、今回のファイル名で探す
    $file = @(Get-ChildItem -LiteralPath $OutDir -Recurse -Filter 'JspAudit_*.xlsx' | Sort-Object LastWriteTime)[-1].Name
    Invoke-Button $w 'Excel を開く'
    $x = Wait-For { @(Get-Process excel -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowTitle -like "$file*" })[0] } 60 'Excel の表示'
    "Excel が開いた: $($x.MainWindowTitle)"
    if ($before -contains $x.Id) { 'もともと開いていた Excel に開いたため、ブックは閉じずに残した' }
    else {
        # 読込み中は終了の要求が無視されることがあるので、閉じるまで繰り返す
        for ($k = 0; $k -lt 10 -and -not $x.HasExited; $k++) { [void]$x.CloseMainWindow(); [void]$x.WaitForExit(1500) }
        "Excel を閉じた: $($x.HasExited)"
    }
}
$w.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
[void]$p.WaitForExit(30000)
"起動バッチの終了コード: $($p.ExitCode)"
