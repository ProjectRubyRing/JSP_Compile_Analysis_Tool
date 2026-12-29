<#
.SYNOPSIS
    Windows 標準の Windows.Data.Pdf で PDF を PNG に変換する（目視確認用。追加ソフト不要）。
#>
param([Parameter(Mandatory = $true)][string]$Pdf, [Parameter(Mandatory = $true)][string]$OutDir, [int[]]$Pages, [int]$Width = 1400)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Runtime.WindowsRuntime
[void][Windows.Storage.StorageFile, Windows.Storage, ContentType = WindowsRuntime]
[void][Windows.Data.Pdf.PdfDocument, Windows.Data.Pdf, ContentType = WindowsRuntime]
[void][Windows.Storage.Streams.InMemoryRandomAccessStream, Windows.Storage.Streams, ContentType = WindowsRuntime]
$ext = [System.WindowsRuntimeSystemExtensions].GetMethods()
$asOp = @($ext | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0]
$asAct = @($ext | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncAction' })[0]
function Await($Op, [type]$Type) { $t = $asOp.MakeGenericMethod($Type).Invoke($null, @($Op)); [void]$t.Wait(-1); $t.Result }
$Pdf = (Resolve-Path -LiteralPath $Pdf).ProviderPath
[void][IO.Directory]::CreateDirectory($OutDir)
$file = Await ([Windows.Storage.StorageFile]::GetFileFromPathAsync($Pdf)) ([Windows.Storage.StorageFile])
$doc = Await ([Windows.Data.Pdf.PdfDocument]::LoadFromFileAsync($file)) ([Windows.Data.Pdf.PdfDocument])
"$($doc.PageCount) ページ"
for ($i = 0; $i -lt $doc.PageCount; $i++) {
    if ($Pages -and $Pages -notcontains ($i + 1)) { continue }
    $page = $doc.GetPage($i)
    $stream = New-Object Windows.Storage.Streams.InMemoryRandomAccessStream
    $opt = New-Object Windows.Data.Pdf.PdfPageRenderOptions
    $opt.DestinationWidth = $Width
    [void]$asAct.Invoke($null, @($page.RenderToStreamAsync($stream, $opt))).Wait(-1)
    $net = [System.IO.WindowsRuntimeStreamExtensions]::AsStreamForRead($stream.GetInputStreamAt(0))
    $out = Join-Path $OutDir ('p{0:D3}.png' -f ($i + 1))
    $fs = [IO.File]::Create($out)
    $net.CopyTo($fs); $fs.Dispose(); $net.Dispose(); $page.Dispose()
    $out
}
