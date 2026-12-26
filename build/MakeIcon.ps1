# Draw an original activity line in a rounded tile. Emit a multi-size PNG ICO.
Add-Type -AssemblyName System.Drawing
$icons = @()
foreach ($side in 16,24,32,48,64,128,256) {
    $bmp = [Drawing.Bitmap]::new($side,$side)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.ScaleTransform($side/64,$side/64)
    $shape = [Drawing.Drawing2D.GraphicsPath]::new()
    foreach ($arc in @(@(2,2,180),@(32,2,270),@(32,32,0),@(2,32,90))) {
        $shape.AddArc($arc[0],$arc[1],30,30,$arc[2],90)
    }
    $shape.CloseFigure()
    $brush = [Drawing.Drawing2D.LinearGradientBrush]::new([Drawing.Point]::new(6,2),[Drawing.Point]::new(57,59),[Drawing.Color]::FromArgb(24,173,165),[Drawing.Color]::FromArgb(9,103,123))
    $g.FillPath($brush,$shape)
    $pen = [Drawing.Pen]::new([Drawing.Color]::White,5.5)
    $pen.LineJoin = $pen.StartCap = $pen.EndCap = 2
    $pen.LineJoin = [Drawing.Drawing2D.LineJoin]::Round
    $points = [Drawing.Point[]]@([Drawing.Point]::new(11,34),[Drawing.Point]::new(21,34),[Drawing.Point]::new(28,17),[Drawing.Point]::new(37,46),[Drawing.Point]::new(44,29),[Drawing.Point]::new(53,29))
    $g.DrawLines($pen,$points)
    $stream = [IO.MemoryStream]::new()
    $bmp.Save($stream,[Drawing.Imaging.ImageFormat]::Png)
    $icons += [pscustomobject]@{Size=$side;Bytes=$stream.ToArray()}
    $stream.Dispose()
    $pen.Dispose()
    $brush.Dispose()
    $shape.Dispose()
    $g.Dispose()
    $bmp.Dispose()
}
$writer = [IO.BinaryWriter]::new([IO.File]::Create((Join-Path $PSScriptRoot 'WinOpt.ico')))
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$icons.Count)
    $offset=6+16*$icons.Count
    foreach($icon in $icons){
        $writer.Write([byte]($icon.Size % 256))
        $writer.Write([byte]($icon.Size % 256))
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([int]$icon.Bytes.Length)
        $writer.Write([int]$offset)
        $offset += $icon.Bytes.Length
    }
    foreach($icon in $icons){$writer.Write([byte[]]$icon.Bytes)}
} finally {$writer.Dispose()}
