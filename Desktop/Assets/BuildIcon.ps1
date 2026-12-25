using namespace System.Windows.Media
using namespace System.Windows.Media.Imaging
using namespace System.IO
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationCore
[xml]$xaml=Get-Content -LiteralPath "$PSScriptRoot\..\MainWindow.xaml" -Raw -Encoding UTF8
$mark=$xaml.SelectSingleNode("//*[@*[local-name()='Name']='BrandMark']")
$geometry=[Geometry]::Parse($mark.Path.Data)
$fill=[SolidColorBrush]::new([ColorConverter]::ConvertFromString($mark.Background))
$sizes=16,20,24,32,40,48,64,96,128,256
$buffer=[MemoryStream]::new()
$ico=[BinaryWriter]::new($buffer)
try {
    $ico.Write([uint16]0)
    $ico.Write([uint16]1)
    $ico.Write([uint16]$sizes.Count)
    $offset=6+16*$sizes.Count
    foreach($n in $sizes){
        $visual=[DrawingVisual]::new()
        $dc=$visual.RenderOpen()
        $dc.PushTransform([ScaleTransform]::new($n/$mark.Width,$n/$mark.Height))
        $dc.DrawRoundedRectangle($fill,$null,[System.Windows.Rect]::new(0,0,$mark.Width,$mark.Height),$mark.CornerRadius,$mark.CornerRadius)
        $dc.DrawGeometry([Brushes]::White,$null,$geometry)
        $dc.Pop()
        $dc.Close()
        $bitmap=[RenderTargetBitmap]::new($n,$n,96,96,[PixelFormats]::Pbgra32)
        $bitmap.Render($visual)
        $png=[PngBitmapEncoder]::new()
        $png.Frames.Add([BitmapFrame]::Create($bitmap))
        $stream=[MemoryStream]::new()
        $png.Save($stream)
        $ico.Write([byte]($n%256))
        $ico.Write([byte]($n%256))
        $ico.Write([uint16]0)
        $ico.Write([uint16]1)
        $ico.Write([uint16]32)
        $ico.Write([int]$stream.Length)
        $ico.Write([int]$offset)
        $next=$buffer.Position
        $buffer.Position=$offset
        $ico.Write($stream.ToArray())
        $offset=$buffer.Position
        $buffer.Position=$next
        $stream.Dispose()
    }
    [File]::WriteAllBytes("$PSScriptRoot\VTool.ico",$buffer.ToArray())
} finally {
    $ico.Dispose()
    $buffer.Dispose()
}
