# Run with pwsh -STA after changing the launcher mark.
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationCore,PresentationFramework,WindowsBase
$mark = [Windows.Markup.XamlReader]::Parse((Get-Content -Raw -LiteralPath "$PSScriptRoot/../config/Mark.xaml"))
$sizes = @(16,24,32,48,64,128,256)
$images = foreach ($size in $sizes) {
    $drawing = [Windows.Media.DrawingVisual]::new()
    $context = $drawing.RenderOpen()
    $context.DrawRoundedRectangle([Windows.Media.BrushConverter]::new().ConvertFromString('#202023'),
        $null,[Windows.Rect]::new(0,0,$size,$size),$size*0.19,$size*0.19)
    $context.DrawImage($mark,[Windows.Rect]::new($size*0.14,$size*0.13,$size*0.72,$size*0.74))
    $context.Close()
    $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($size,$size,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($drawing)
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = [IO.MemoryStream]::new()
    $encoder.Save($stream)
    [PSCustomObject]@{Size=$size;Bytes=$stream.ToArray()}
    $stream.Dispose()
}
$writer = [IO.BinaryWriter]::new([IO.File]::Create("$PSScriptRoot/../config/Hub.ico"))
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Count)
    $offset = 6+16*$sizes.Count
    foreach($img in $images) {
        $writer.Write([byte]($img.Size%256))
        $writer.Write([byte]($img.Size%256))
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([int]$img.Bytes.Length)
        $writer.Write([int]$offset)
        $offset += $img.Bytes.Length
    }
    foreach($img in $images) { $writer.Write($img.Bytes) }
} finally { $writer.Dispose() }
