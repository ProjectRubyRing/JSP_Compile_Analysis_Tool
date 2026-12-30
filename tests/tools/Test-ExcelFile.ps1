<#
.SYNOPSIS
    結果の .xlsx を実物の Excel で開き、修復の有無・フォント・結合・固定・フィルター・印刷設定を確かめる（Microsoft Excel が必要）。
.DESCRIPTION
    修復は、開いたときに %TEMP% へ error*.xml が増えるかどうかで検出する。-Pdf を付けると印刷結果を PDF に書き出す。
    問題がなければ終了コード 0。
#>
param([Parameter(Mandatory = $true)][string]$Path, [string]$Pdf)
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$Path = (Resolve-Path -LiteralPath $Path).ProviderPath
$before = @(Get-ChildItem -Path $env:TEMP -Filter 'error*.xml' -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName })
$ng = New-Object System.Collections.ArrayList
try { $xl = New-Object -ComObject Excel.Application }
catch {
    # ブックを開く前の起動失敗だけを、実機を利用できない場合と区別して返す。
    if ($_.Exception.GetBaseException().HResult -eq -2146959355) {
        Write-Output 'Excel.Application could not start (0x80080005)'
        exit 2
    }
    throw
}
try {
    $xl.Visible = $false
    $xl.DisplayAlerts = $false
    $wb = $xl.Workbooks.Open($Path, 0, $true)
    "Excel $($xl.Version) で開いた: $($wb.Name)（$($wb.Worksheets.Count) シート）"
    foreach ($st in $wb.Styles) { if ($st.Name -eq 'Normal') { if ($st.Font.Name -ne 'Meiryo UI') { [void]$ng.Add("標準スタイルのフォントが $($st.Font.Name)") } } }
    foreach ($ws in $wb.Worksheets) {
        $u = $ws.UsedRange
        $ws.Activate()
        $w = $xl.ActiveWindow
        $font = $u.Font.Name
        $merged = $u.MergeCells
        $formula = $u.HasFormula
        $ps = $ws.PageSetup
        $errors = 0
        '{0}: 範囲 {1} / フォント {2} / 結合 {3} / 数式 {4} / 固定 {5},{6} / フィルター {7} / リンク {8} / 用紙 {9} 向き {10} 見出し {11} {12} / ページ {13}' -f $ws.Name, $u.Address($false, $false), $font, $merged, $formula,
            $w.SplitRow, $w.SplitColumn, $ws.AutoFilterMode, $ws.Hyperlinks.Count, $ps.PaperSize, $ps.Orientation, $ps.PrintTitleRows, $ps.PrintTitleColumns, $ps.Pages.Count
        if ($font -isnot [string] -or $font -ne 'Meiryo UI') { [void]$ng.Add("$($ws.Name): Meiryo UI 以外のフォントがある") }
        if ($merged -isnot [bool] -or $merged) { [void]$ng.Add("$($ws.Name): 結合セルがある") }
        if ($formula -isnot [bool] -or $formula) { [void]$ng.Add("$($ws.Name): 数式として解釈されたセルがある") }
        if ($ps.PaperSize -ne 9) { [void]$ng.Add("$($ws.Name): 用紙が A4 ではない") }
        # 11 は表が途中から始まるため、行は固定せず、対象の JSP の列だけを固定する
        $fixed = if ($ws.Name -like '11_*') { $w.SplitColumn } else { $w.SplitRow }
        if ($ws.Index -gt 1 -and ($fixed -lt 1 -or -not $ws.AutoFilterMode -or -not $ps.PrintTitleRows)) { [void]$ng.Add("$($ws.Name): 固定・フィルター・印刷見出しのいずれかがない") }
        if ($ws.Index -eq 1 -and $ps.Pages.Count -gt 2) { [void]$ng.Add("$($ws.Name): 概要が A4 2 枚に収まらない（$($ps.Pages.Count) ページ）") }
        # 列幅が足りず ##### になる数値がないか、先頭 200 行を調べる
        $rows = [Math]::Min(200, $u.Rows.Count)
        $values = $ws.Range($ws.Cells.Item(1, 1), $ws.Cells.Item($rows, $u.Columns.Count)).Value2
        for ($c = 1; $c -le $u.Columns.Count; $c++) {
            for ($r = 1; $r -le $rows; $r++) {
                if ($values[$r, $c] -is [double]) { if ([string]$ws.Cells.Item($r, $c).Text -like '#*') { $errors++ }; if ($r -gt 40) { break } }
            }
        }
        if ($errors) { [void]$ng.Add("$($ws.Name): 列幅が足りず ##### になる数値が $errors 個ある") }
    }
    $wb.Worksheets.Item(1).Activate()
    if ($Pdf) { $wb.ExportAsFixedFormat(0, $Pdf); "PDF: $Pdf" }
    $wb.Close($false)
} finally {
    $xl.Quit()
    [void][Runtime.InteropServices.Marshal]::ReleaseComObject($xl)
    [GC]::Collect()
}
$after = @(Get-ChildItem -Path $env:TEMP -Filter 'error*.xml' -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName } | Where-Object { $before -notcontains $_ })
foreach ($f in $after) { [void]$ng.Add("Excel が修復した: $(Get-Content -LiteralPath $f -Raw)") }
if ($ng.Count) { $ng | ForEach-Object { "NG: $_" }; exit 1 }
'OK: 修復なし。全シートが Meiryo UI、結合・数式なし、A4、固定・フィルター・印刷見出しあり'
