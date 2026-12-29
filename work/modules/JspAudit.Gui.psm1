# 日本語の画面（WPF）。解析は C# の専用スレッドで動き、画面側は 0.3 秒ごとに進捗を読むだけにする。
Set-StrictMode -Version 2.0
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase, System.Windows.Forms

$script:Xaml = @'
<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Title="JSP 65,535 バイト上限調査" Width="1040" Height="800" MinWidth="860" MinHeight="620" WindowStartupLocation="CenterScreen"
        FontFamily="Meiryo UI" FontSize="12.5" Background="White">
  <Window.Resources>
    <Style TargetType="Button">
      <Setter Property="Padding" Value="12,4"/><Setter Property="Margin" Value="6,2,0,2"/><Setter Property="MinHeight" Value="28"/>
    </Style>
    <Style TargetType="TextBox"><Setter Property="Margin" Value="0,2"/><Setter Property="Padding" Value="3,3"/><Setter Property="VerticalContentAlignment" Value="Center"/></Style>
    <Style TargetType="CheckBox"><Setter Property="Margin" Value="0,4,16,4"/><Setter Property="VerticalContentAlignment" Value="Center"/></Style>
    <Style TargetType="Expander"><Setter Property="Margin" Value="0,4,0,0"/></Style>
    <Style x:Key="L" TargetType="TextBlock"><Setter Property="VerticalAlignment" Value="Center"/><Setter Property="Margin" Value="0,2,8,2"/></Style>
    <Style x:Key="Note" TargetType="TextBlock"><Setter Property="Foreground" Value="#595959"/><Setter Property="TextWrapping" Value="Wrap"/><Setter Property="Margin" Value="0,2"/></Style>
  </Window.Resources>
  <DockPanel Margin="14,10">
    <!-- 下部: 実行と結果 -->
    <Border DockPanel.Dock="Bottom" BorderBrush="#BFBFBF" BorderThickness="0,1,0,0" Padding="0,8,0,0">
      <DockPanel>
        <StackPanel DockPanel.Dock="Right" Orientation="Horizontal">
          <Button x:Name="OpenExcel" Content="Excel を開く" IsEnabled="False"/>
          <Button x:Name="OpenFolder" Content="出力先を開く" IsEnabled="False"/>
        </StackPanel>
        <StackPanel Orientation="Horizontal">
          <Button x:Name="Check" Content="環境チェック" Margin="0,2,0,2"/>
          <Button x:Name="Start" Content="解析開始" FontWeight="Bold" IsEnabled="False"/>
          <Button x:Name="Cancel" Content="中止" IsEnabled="False"/>
          <TextBlock x:Name="Hint" AutomationProperties.LiveSetting="Polite" Style="{StaticResource Note}" VerticalAlignment="Center" Margin="12,0,0,0" MaxWidth="420"/>
        </StackPanel>
      </DockPanel>
    </Border>
    <Grid>
      <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
      <!-- 上部: 基本の指定 -->
      <Grid x:Name="Basic">
        <Grid.ColumnDefinitions><ColumnDefinition Width="96"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
        <Grid.RowDefinitions><RowDefinition/><RowDefinition/><RowDefinition/><RowDefinition/></Grid.RowDefinitions>
        <TextBlock Style="{StaticResource L}" Text="WAR" FontWeight="Bold"/>
        <TextBox x:Name="War" Grid.Column="1" AllowDrop="True" AutomationProperties.Name="WAR"/>
        <Button x:Name="WarBrowse" Grid.Column="2" Content="選択..." AutomationProperties.Name="WAR を選択"/>
        <TextBlock Grid.Row="1" Style="{StaticResource L}" Text="出力先"/>
        <TextBox x:Name="OutDir" Grid.Row="1" Grid.Column="1" AutomationProperties.Name="出力先"/>
        <Button x:Name="OutDirBrowse" Grid.Row="1" Grid.Column="2" Content="選択..."/>
        <TextBlock Grid.Row="2" Style="{StaticResource L}" Text="測定方式"/>
        <StackPanel Grid.Row="2" Grid.Column="1" Grid.ColumnSpan="2" Orientation="Horizontal">
          <ComboBox x:Name="Mode" Width="330" Margin="0,2" AutomationProperties.Name="測定方式">
            <ComboBoxItem Tag="Auto" Content="自動（推奨）" IsSelected="True" ToolTip="EAP の zip があれば zip モード、EAP_HOME があれば製品、どちらもなければ base64 モードで測定する"/>
            <ComboBoxItem Tag="Base64" Content="base64 モード（同梱の公開版 JAR を復元）" ToolTip="同梱の Base64 から公開版の JAR を復元して測定する。EAP_HOME を指定した版は製品で測定する"/>
            <ComboBoxItem Tag="Zip" Content="zip モード（EAP の zip を使う）" ToolTip="「製品・既存生成物」タブで指定した EAP の zip から、モジュールを取り出して測定する"/>
            <ComboBoxItem Tag="Estimate" Content="推測モード（JDK だけ。推定値）" ToolTip="EAP の JAR も同梱の Base64 も使わず、「詳細設定」タブの JDK だけで大きさを推定する。実測ではない"/>
            <ComboBoxItem Tag="Product" Content="製品（指定した EAP_HOME だけ）"/>
            <ComboBoxItem Tag="Public" Content="公開版（EAP なしの参考測定）"/>
            <ComboBoxItem Tag="All" Content="製品と公開版"/>
            <ComboBoxItem Tag="Passive" Content="棚卸しのみ（コンパイルしない）"/>
          </ComboBox>
          <TextBlock x:Name="ModeNote" Style="{StaticResource Note}" Text="" VerticalAlignment="Center" Margin="12,0,0,0" MaxWidth="540"/>
        </StackPanel>
        <CheckBox x:Name="Trust" Grid.Row="3" Grid.Column="1" Grid.ColumnSpan="2" AutomationProperties.Name="この WAR は信頼できる">
          <TextBlock TextWrapping="Wrap" Text="この WAR は信頼できる（コンパイル中に、WAR 内のタグ検証クラスなどが動くことがある。確認しない場合は、棚卸しと既存 class の読取りだけを行う）"/>
        </CheckBox>
      </Grid>
      <Border x:Name="RefBand" Grid.Row="1" Background="#404040" Margin="0,6,0,0" Padding="8,4" Visibility="Collapsed">
        <TextBlock x:Name="RefText" Foreground="White" FontWeight="Bold" TextWrapping="Wrap"/>
      </Border>
      <TabControl x:Name="Tabs" Grid.Row="2" Margin="0,8,0,8" Background="White">
        <TabItem Header="環境チェック" x:Name="TabCheck">
          <DockPanel Margin="8">
            <TextBlock x:Name="PlanText" DockPanel.Dock="Top" TextWrapping="Wrap" Margin="0,0,0,6" Text="WAR を選択して「環境チェック」を押すと、採用する測定方式とその根拠、不足しているものを表示する。"/>
            <DataGrid x:Name="Checks" AutoGenerateColumns="False" IsReadOnly="True" HeadersVisibility="Column" GridLinesVisibility="Horizontal" HorizontalGridLinesBrush="#D9D9D9"
                      AlternatingRowBackground="#F2F2F2" BorderBrush="#BFBFBF" CanUserSortColumns="False" RowHeaderWidth="0" AutomationProperties.Name="環境チェックの結果">
              <DataGrid.Columns>
                <DataGridTextColumn Header="結果" Binding="{Binding 結果}" Width="56"/>
                <DataGridTextColumn Header="項目" Binding="{Binding 項目}" Width="190"><DataGridTextColumn.ElementStyle><Style TargetType="TextBlock"><Setter Property="TextWrapping" Value="Wrap"/></Style></DataGridTextColumn.ElementStyle></DataGridTextColumn>
                <DataGridTextColumn Header="内容" Binding="{Binding 内容}" Width="*"><DataGridTextColumn.ElementStyle><Style TargetType="TextBlock"><Setter Property="TextWrapping" Value="Wrap"/></Style></DataGridTextColumn.ElementStyle></DataGridTextColumn>
                <DataGridTextColumn Header="対処" Binding="{Binding 対処}" Width="250"><DataGridTextColumn.ElementStyle><Style TargetType="TextBlock"><Setter Property="TextWrapping" Value="Wrap"/></Style></DataGridTextColumn.ElementStyle></DataGridTextColumn>
              </DataGrid.Columns>
            </DataGrid>
          </DockPanel>
        </TabItem>
        <TabItem Header="製品・既存生成物" x:Name="TabProduct">
          <ScrollViewer VerticalScrollBarVisibility="Auto"><StackPanel x:Name="ProductPanel" Margin="8"/></ScrollViewer>
        </TabItem>
        <TabItem Header="詳細設定" x:Name="TabDetail">
          <ScrollViewer VerticalScrollBarVisibility="Auto"><StackPanel x:Name="DetailPanel" Margin="8"/></ScrollViewer>
        </TabItem>
        <TabItem Header="進捗とログ" x:Name="TabProgress">
          <DockPanel Margin="8">
            <Grid DockPanel.Dock="Top">
              <Grid.RowDefinitions><RowDefinition/><RowDefinition/><RowDefinition/></Grid.RowDefinitions>
              <TextBlock x:Name="PhaseText" FontWeight="Bold" Text="待機中" AutomationProperties.LiveSetting="Polite"/>
              <ProgressBar x:Name="Bar" Grid.Row="1" Height="16" Margin="0,4" Foreground="#595959" AutomationProperties.Name="進捗"/>
              <TextBlock x:Name="CountText" Grid.Row="2" Text="" TextWrapping="Wrap"/>
            </Grid>
            <TextBox x:Name="Log" IsReadOnly="True" AcceptsReturn="True" TextWrapping="NoWrap" VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Auto"
                     VerticalContentAlignment="Top" FontSize="11.5" Margin="0,6,0,0" AutomationProperties.Name="ログ"/>
          </DockPanel>
        </TabItem>
      </TabControl>
    </Grid>
  </DockPanel>
</Window>
'@

function Show-JspAuditWindow {
    <#
    .SYNOPSIS
        調査の画面を開き、閉じるまで待つ。戻り値は終了コード。
    #>
    param([hashtable]$Values = @{})

    $request = New-JspAuditRequest $Values
    $window = [Windows.Markup.XamlReader]::Parse($script:Xaml)
    $ui = @{}
    foreach ($n in [regex]::Matches($script:Xaml, 'x:Name="(\w+)"')) { $ui[$n.Groups[1].Value] = $window.FindName($n.Groups[1].Value) }
    $fields = @{}
    $state = @{ Run = $null; Plan = $null; Exit = 0; Closing = $false }

    # --- 部品 ---
    $newRow = {
        param($Panel, [string]$Label, [string]$Key, [string]$Kind, [string]$Filter, [string]$Tip)
        $g = New-Object Windows.Controls.Grid
        foreach ($w in '190', '*', 'Auto') { $c = New-Object Windows.Controls.ColumnDefinition; $c.Width = [Windows.GridLength](New-Object Windows.GridLengthConverter).ConvertFromString($w); $g.ColumnDefinitions.Add($c) }
        $t = New-Object Windows.Controls.TextBlock; $t.Text = $Label; $t.VerticalAlignment = 'Center'; $t.TextWrapping = 'Wrap'; $t.Margin = '0,2,8,2'
        $b = New-Object Windows.Controls.TextBox; $b.Text = [string]$request[$Key]
        [Windows.Automation.AutomationProperties]::SetName($b, $Label)
        if ($Tip) { $b.ToolTip = $Tip; $t.ToolTip = $Tip }
        [Windows.Controls.Grid]::SetColumn($b, 1)
        [void]$g.Children.Add($t); [void]$g.Children.Add($b)
        if ($Kind) {
            $btn = New-Object Windows.Controls.Button; $btn.Content = '選択...'; [Windows.Controls.Grid]::SetColumn($btn, 2)
            $pick = $browse
            $btn.Add_Click({ & $pick $b $Kind $Filter }.GetNewClosure())
            [void]$g.Children.Add($btn)
        }
        [void]$Panel.Children.Add($g)
        $fields[$Key] = $b
    }
    $browse = {
        param($Box, [string]$Kind, [string]$Filter)
        if ($Kind -eq 'folder') {
            $d = New-Object System.Windows.Forms.FolderBrowserDialog
            $d.Description = 'フォルダーを選択してください'
            if (Test-Path -LiteralPath $Box.Text -PathType Container) { $d.SelectedPath = $Box.Text }
            if ($d.ShowDialog() -eq 'OK') { $Box.Text = $d.SelectedPath }
        } else {
            $d = New-Object Microsoft.Win32.OpenFileDialog
            $d.Filter = $Filter
            if ($d.ShowDialog($window)) { $Box.Text = $d.FileName }
        }
    }
    $newGroup = {
        param($Panel, [string]$Title, [bool]$Open, [string]$Note)
        $e = New-Object Windows.Controls.Expander; $e.Header = $Title; $e.IsExpanded = $Open
        $s = New-Object Windows.Controls.StackPanel; $s.Margin = '18,2,0,6'
        if ($Note) { $x = New-Object Windows.Controls.TextBlock; $x.Text = $Note; $x.TextWrapping = 'Wrap'; $x.Foreground = '#595959'; $x.Margin = '0,2,0,4'; [void]$s.Children.Add($x) }
        $e.Content = $s
        [void]$Panel.Children.Add($e)
        return $s
    }
    $newCheck = {
        param($Panel, [string]$Label, [string]$Key)
        $c = New-Object Windows.Controls.CheckBox; $c.Content = $Label; $c.IsChecked = [bool]$request[$Key]
        [void]$Panel.Children.Add($c)
        $fields[$Key] = $c
    }

    # --- 製品・既存生成物 ---
    foreach ($s in @(@('Old', $request.OldVersion, '旧版'), @('New', $request.NewVersion, '新版'))) {
        $p = & $newGroup $ui.ProductPanel "製品 $($s[1])（$($s[2])）" $true '持っている方だけの指定でよい。指定しなければ「製品未指定」になる。EAP_HOME と zip は読み取るだけで変更しない。'
        & $newRow $p 'EAP_HOME' "$($s[0])Home" 'folder' '' 'jboss-modules.jar と modules があるフォルダー'
        if ($s[0] -eq 'Old') { & $newRow $p 'EAP 本体の zip' 'OldZip' 'file' 'zip|*.zip|すべて|*.*' "zip モードで使う。jboss-eap-$($s[1]).zip" }
        else {
            & $newRow $p 'maven-repository の zip' 'NewZip' 'file' 'zip|*.zip|すべて|*.*' "zip モードで使う。jboss-eap-$($s[1])-maven-repository.zip"
            & $newRow $p 'installation-manager の zip' 'NewManagerZip' 'file' 'zip|*.zip|すべて|*.*' "zip モードで使う。jboss-eap-$($s[1])-installation-manager.zip"
        }
        & $newRow $p '設定ファイル（任意）' "$($s[0])Config" 'file' '設定ファイル|*.xml;*.txt;*.json;*.dmr|すべて|*.*' '実環境の standalone.xml / domain.xml、または jboss-cli で setting=jsp を read-resource した出力'
        & $newRow $p '対象の servlet-container（任意）' "$($s[0])Container" '' '' '設定ファイルに複数あるときの名前。空欄なら default-servlet-container を使う'
        & $newRow $p '追加モジュールの置き場所（任意）' "$($s[0])Modules" 'folder' '' '標準の modules とは別の場所にあるモジュール。複数は「;」で区切る'
        & $newRow $p 'この版だけの追加依存 JAR（任意）' "$($s[0])Jars" 'file' 'JAR|*.jar|すべて|*.*' 'JAR またはフォルダー。複数は「;」で区切る'
        $q = & $newGroup $ui.ProductPanel "既存生成物 $($s[1])（EAP 本体がなくても取り込める）" $false '出所ファイル（対象 WAR の SHA-256・製品版・実行世代）で確認できたものだけを、この版の結果として比較に使う。確認できなければ単体で計測する。'
        & $newRow $q 'class のフォルダーまたは ZIP' "$($s[0])Classes" 'folder' '' 'standalone\tmp\（WAR 名）の下など'
        & $newRow $q '出所ファイル' "$($s[0])Provenance" 'file' 'テキスト|*.txt|すべて|*.*' 'class のフォルダーに provenance.txt があれば自動で使う'
        & $newRow $q '対応表 CSV（class,jsp）' "$($s[0])ClassMap" 'file' 'CSV|*.csv|すべて|*.*' ''
        & $newRow $q 'コンパイルログ（server.log など）' "$($s[0])Log" 'file' 'ログ|*.log;*.txt|すべて|*.*' ''
    }
    $p = & $newGroup $ui.ProductPanel '由来が分からない class（単体で計測）' $false ''
    & $newRow $p 'class のフォルダーまたは ZIP' 'AnyClasses' 'folder' '' ''
    & $newRow $p '対応表 CSV（class,jsp）' 'AnyClassMap' 'file' 'CSV|*.csv|すべて|*.*' ''
    & $newRow $p 'コンパイルログ（server.log など）' 'AnyLog' 'file' 'ログ|*.log;*.txt|すべて|*.*' ''

    # --- 詳細設定 ---
    $p = & $newGroup $ui.DetailPanel 'Java と依存' $true ''
    & $newRow $p 'JDK' 'Java' 'folder' '' '空欄なら JAVA_HOME やインストール先から探す（Java 21 を優先）'
    & $newRow $p '共通の追加依存 JAR（任意）' 'ExtraJars' 'file' 'JAR|*.jar|すべて|*.*' 'すべての測定方式に加える。JAR またはフォルダー。複数は「;」で区切る'
    $p = & $newGroup $ui.DetailPanel 'しきい値（65,535 bytes に対する %）' $true '0 < 注意 < 警告 < 危険 ≦ 100。JVM の上限 65,535 は変更できない。'
    & $newRow $p '注意' 'Notice'; & $newRow $p '警告' 'Warning'; & $newRow $p '危険' 'Danger'
    $p = & $newGroup $ui.DetailPanel '実行条件' $false ''
    & $newRow $p 'ヒープ上限（MB）' 'HeapMb'; & $newRow $p '並列数（0 は自動）' 'Threads'; & $newRow $p '1 ページの制限時間（秒）' 'TimeoutSeconds'
    & $newRow $p '作業フォルダー' 'WorkDir' 'folder'
    & $newCheck $p '失敗・注意以上の JSP の生成 Java を結果フォルダーに残す' 'SaveJava'
    & $newCheck $p '作業データ（展開した WAR、生成 Java、class）を消さずに残す' 'KeepWork'
    & $newCheck $p '製品を測定するときも、公開版の参考測定を併走させる' 'IncludePublic'
    & $newCheck $p '検出した版が欄と違っても、その欄の製品として測定する（版の不一致を許可）' 'AllowVersionMismatch'

    $ui.War.Text = $request.War
    $ui.OutDir.Text = $request.OutDir
    $ui.Trust.IsChecked = [bool]$request.TrustWar
    foreach ($i in $ui.Mode.Items) { if ($i.Tag -eq $request.Mode) { $i.IsSelected = $true } }
    if (-not $request.Java) {
        $found = @(Find-JspAuditJava)
        if ($found.Count) { $fields.Java.Text = $found[0].Home }
    }

    # --- 動作 ---
    $collect = {
        $v = @{ War = $ui.War.Text; OutDir = $ui.OutDir.Text; TrustWar = [bool]$ui.Trust.IsChecked; Mode = [string]$ui.Mode.SelectedItem.Tag; OldVersion = $request.OldVersion; NewVersion = $request.NewVersion }
        foreach ($k in $fields.Keys) {
            $f = $fields[$k]
            if ($f -is [Windows.Controls.CheckBox]) { $v[$k] = [bool]$f.IsChecked; continue }
            $text = $f.Text.Trim()
            if ($k -in 'Notice', 'Warning', 'Danger') {
                $d = [decimal]0
                if (-not [decimal]::TryParse($text, [Globalization.NumberStyles]::Number, [Globalization.CultureInfo]::InvariantCulture, [ref]$d)) { throw "しきい値に数値ではない値があります: $text" }
                $v[$k] = $d
            } elseif ($k -in 'HeapMb', 'Threads', 'TimeoutSeconds') {
                $n = 0
                if (-not [int]::TryParse($text, [ref]$n)) { throw "実行条件に整数ではない値があります: $text" }
                $v[$k] = $n
            } else { $v[$k] = $text }
        }
        return New-JspAuditRequest $v
    }
    $setBusy = {
        param([bool]$Busy)
        $ui.Basic.IsEnabled = -not $Busy; $ui.ProductPanel.IsEnabled = -not $Busy; $ui.DetailPanel.IsEnabled = -not $Busy
        $ui.Check.IsEnabled = -not $Busy
        if ($Busy) { $ui.Start.IsEnabled = $false }
    }
    $doEvents = {
        $f = New-Object Windows.Threading.DispatcherFrame
        [void]$window.Dispatcher.BeginInvoke([Windows.Threading.DispatcherPriority]::Background, [Action] { $f.Continue = $false }.GetNewClosure())
        [Windows.Threading.Dispatcher]::PushFrame($f)
    }
    $runCheck = {
        $ui.Hint.Text = if ("$($fields.OldZip.Text)$($fields.NewZip.Text)$($fields.NewManagerZip.Text)".Trim()) { '環境を確認しています（zip を初めて使うときは、取り出しに時間がかかります）...' } else { '環境を確認しています...' }
        & $setBusy $true
        $window.Cursor = [Windows.Input.Cursors]::Wait
        & $doEvents
        try {
            $plan = New-JspAuditPlan (& $collect)
            $state.Plan = $plan
            $ui.Checks.ItemsSource = $plan.Checks
            $label = if ($plan.NeedsTrust) { "$($plan.TrustedLabel)`n（開始時に WAR の信頼を確認する。確認しない場合は、棚卸しと既存 class の読取りだけを行う）" } else { $plan.Options.ModeLabel }
            $ui.PlanText.Text = "採用する測定方式: $label`n" + (($plan.Reasons | ForEach-Object { "・$_" }) -join "`n")
            $ui.RefText.Text = $plan.Reference
            $ui.RefBand.Visibility = if ($plan.Reference) { 'Visible' } else { 'Collapsed' }
            $ui.Tabs.SelectedItem = $ui.TabCheck
            $ui.Start.IsEnabled = $plan.CanRun
            $ui.Hint.Text = if ($plan.CanRun) { '「解析開始」で実行します。指定を変えたときは、もう一度チェックします。' } else { '「不可」の項目を直してください。' }
            return $plan
        } catch {
            $ui.Hint.Text = $_.Exception.GetBaseException().Message
            $ui.Start.IsEnabled = $false
            return $null
        } finally {
            & $setBusy $false
            if ($null -ne $state.Plan) { $ui.Start.IsEnabled = $state.Plan.CanRun }
            $window.Cursor = $null
        }
    }
    $modeNotes = @{
        Auto = '指定に合わせて選ぶ（EAP の zip → EAP_HOME → 同梱の公開版 = base64 モード）'
        Base64 = '同梱の Base64 から公開版の JAR を復元して測定する。EAP_HOME を指定した版は製品で測定する'
        Zip = '「製品・既存生成物」タブで EAP の zip を指定する。同梱の Base64 は使わない'
        Estimate = '「詳細設定」タブの JDK 21 だけで大きさを推定する。値は実測ではない'
        Product = '指定した EAP_HOME だけで測定する'; Public = '同梱の公開版だけで測定する'; All = '指定した EAP_HOME と、同梱の公開版の両方で測定する'; Passive = 'WAR の中身と、既存の class だけを調べる'
    }
    $showNote = { $ui.ModeNote.Text = $modeNotes[[string]$ui.Mode.SelectedItem.Tag] }
    & $showNote
    $stale = { $state.Plan = $null; $ui.Start.IsEnabled = [bool]$ui.War.Text.Trim(); $ui.Hint.Text = '' }
    foreach ($b in @($ui.War, $ui.OutDir) + @($fields.Values | Where-Object { $_ -is [Windows.Controls.TextBox] })) { $b.Add_TextChanged({ & $stale }.GetNewClosure()) }
    foreach ($c in @($ui.Trust) + @($fields.Values | Where-Object { $_ -is [Windows.Controls.CheckBox] })) { $c.Add_Click({ & $stale }.GetNewClosure()) }
    $ui.Mode.Add_SelectionChanged({ & $stale; & $showNote }.GetNewClosure())
    $ui.Start.IsEnabled = [bool]$ui.War.Text.Trim()

    $ui.WarBrowse.Add_Click({ & $browse $ui.War 'file' 'WAR|*.war|すべて|*.*' }.GetNewClosure())
    $ui.OutDirBrowse.Add_Click({ & $browse $ui.OutDir 'folder' '' }.GetNewClosure())
    $ui.War.Add_PreviewDragOver({ param($s, $e) $e.Effects = 'Copy'; $e.Handled = $true })
    $ui.War.Add_Drop({ param($s, $e) $f = $e.Data.GetData([Windows.DataFormats]::FileDrop); if ($f) { $s.Text = $f[0] } })
    $ui.Check.Add_Click({ [void](& $runCheck) }.GetNewClosure())

    $timer = New-Object Windows.Threading.DispatcherTimer
    $timer.Interval = [TimeSpan]::FromMilliseconds(300)
    $refresh = {
        $r = $state.Run
        if ($null -eq $r) { return }
        $g = $r.Progress
        $lines = $g.TakeLog()
        if ($lines.Length) {
            if ($ui.Log.Text.Length -gt 400000) { $ui.Log.Text = $ui.Log.Text.Substring(200000) }
            $ui.Log.AppendText(($lines -join "`r`n") + "`r`n")
            $ui.Log.ScrollToEnd()
        }
        $ui.PhaseText.Text = if ($g.Unit) { "$($g.Phase)　$($g.Unit)" } else { $g.Phase }
        $ui.Bar.Maximum = [Math]::Max(1, $g.Total)
        $ui.Bar.Value = $g.Done
        $ui.CountText.Text = "処理 $($g.Done) / $($g.Total)　完全測定 $($g.Succeeded)　上限超過 $($g.TooLong)　その他の失敗 $($g.Failed)　部分測定 $($g.Partial)"
        if (-not $r.IsFinished) { return }
        $timer.Stop()
        foreach ($l in $g.TakeLog()) { $ui.Log.AppendText("$l`r`n") }
        $state.Exit = $r.ExitCode
        $ui.Cancel.IsEnabled = $false
        & $setBusy $false
        $ui.Start.IsEnabled = $true
        $ui.OpenExcel.IsEnabled = [bool]$r.ExcelPath
        $ui.OpenFolder.IsEnabled = [bool]$r.OutputDir
        $text = if ($r.Fatal) { "続行できませんでした: $($r.Fatal)" } elseif ($r.WarError) { "WAR を開けませんでした: $($r.WarError)" } elseif ($r.Cancelled) { '中止しました。ここまでの結果を出力しました。' } else { '完了しました。' }
        $ui.PhaseText.Text = $text
        $ui.Hint.Text = if ($r.ExcelPath) { "$text Excel を開いて「01_調査概要」から確認してください。" } else { $text }
        if ($state.Closing) { $window.Close() }
    }.GetNewClosure()
    $timer.Add_Tick($refresh)

    $ui.Start.Add_Click({
        if ($null -ne $state.Run -and -not $state.Run.IsFinished) { return }  # 二重実行を防ぐ
        $plan = $state.Plan
        if ($null -eq $plan) { $plan = & $runCheck }
        if ($null -eq $plan -or -not $plan.CanRun) { return }
        if ($plan.NeedsTrust) {
            $a = [Windows.MessageBox]::Show($window, "この WAR は信頼できますか？`n`nコンパイル中に、WAR 内のタグ検証クラスなどが動くことがあります。別のプロセスで動かしますが、完全な隔離ではありません。`n`n［はい］信頼できるので、コンパイルして測定する`n［いいえ］コンパイルせず、棚卸しと既存 class の読取りだけを行う", 'WAR の信頼確認', 'YesNoCancel', 'Question', 'No')
            if ($a -eq 'Cancel') { return }
            if ($a -eq 'Yes') {
                $ui.Trust.IsChecked = $true
                $plan = & $runCheck
                if ($null -eq $plan -or -not $plan.CanRun) { return }
            }
        }
        $state.Plan = $null
        # 信頼しない（コンパイルしない）と答えたときは、公開版でも測定しない
        if (-not $plan.Options.Compile) { $ui.RefBand.Visibility = 'Collapsed' }
        $ui.Log.Clear()
        $ui.OpenExcel.IsEnabled = $false; $ui.OpenFolder.IsEnabled = $false
        $ui.Hint.Text = '実行中です。この画面を閉じると中止します。'
        & $setBusy $true
        $ui.Cancel.IsEnabled = $true
        $ui.Tabs.SelectedItem = $ui.TabProgress
        $state.Run = New-Object JspAudit.AuditRun($plan.Options)
        $state.Run.Start()
        $timer.Start()
    }.GetNewClosure())
    $ui.Cancel.Add_Click({ if ($null -ne $state.Run) { $ui.Cancel.IsEnabled = $false; $ui.Hint.Text = '中止しています...'; $state.Run.Cancel() } }.GetNewClosure())
    $ui.OpenExcel.Add_Click({
        try { Start-Process -FilePath $state.Run.ExcelPath }
        catch { $ui.Hint.Text = "Excel を開けません（$($_.Exception.Message)）。ファイル: $($state.Run.ExcelPath)" }
    }.GetNewClosure())
    $ui.OpenFolder.Add_Click({ Start-Process -FilePath explorer.exe -ArgumentList ('"{0}"' -f $state.Run.OutputDir) }.GetNewClosure())
    $window.Add_Closing({
        param($s, $e)
        if ($null -eq $state.Run -or $state.Run.IsFinished) { return }
        $e.Cancel = $true
        if ($state.Closing) { return }
        $a = [Windows.MessageBox]::Show($window, '解析の途中です。中止して閉じますか？ ここまでの結果は出力されます。', '終了の確認', 'YesNo', 'Question', 'No')
        if ($a -eq 'Yes') { $state.Closing = $true; $ui.Hint.Text = '中止しています...'; $state.Run.Cancel() }
    }.GetNewClosure())

    # 画面の処理で想定外の例外が出ても、内容を示して画面を残す
    $window.Dispatcher.Add_UnhandledException({ param($s, $e) $ui.Hint.Text = "画面の処理で失敗: $($e.Exception.GetBaseException().Message)"; $e.Handled = $true }.GetNewClosure())

    [void]$window.ShowDialog()
    $timer.Stop()
    return [int]$state.Exit
}

Export-ModuleMember -Function Show-JspAuditWindow
