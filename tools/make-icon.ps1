# Genera src/OmniSync.App/Assets/omnisync.ico: dos flechas en círculo sobre un cuadrado azul.
# Se dibuja cada tamaño por separado para que se vea nítido también en pequeño.
Add-Type -AssemblyName System.Drawing

$target = Join-Path $PSScriptRoot '..\src\OmniSync.App\Assets\omnisync.ico'
New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null

function New-IconImage([int]$size) {
    $bitmap = New-Object System.Drawing.Bitmap $size, $size
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.SmoothingMode = 'AntiAlias'
    $graphics.PixelOffsetMode = 'HighQuality'
    $graphics.ScaleTransform($size / 256.0, $size / 256.0)

    $square = New-Object System.Drawing.Drawing2D.GraphicsPath
    $square.AddArc(8, 8, 112, 112, 180, 90)
    $square.AddArc(136, 8, 112, 112, 270, 90)
    $square.AddArc(136, 136, 112, 112, 0, 90)
    $square.AddArc(8, 136, 112, 112, 90, 90)
    $square.CloseFigure()
    $blue = New-Object System.Drawing.SolidBrush ([System.Drawing.ColorTranslator]::FromHtml('#1463C9'))
    $graphics.FillPath($blue, $square)

    # En tamaños pequeños el trazo se engrosa para que no desaparezca.
    $width = if ($size -le 24) { 30 } else { 24 }
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), $width
    $radius = 66.0
    foreach ($start in 200, 20) {
        $graphics.DrawArc($pen, [single](128 - $radius), [single](128 - $radius), [single](2 * $radius), [single](2 * $radius), $start, 120)

        # Punta de flecha al final de cada arco, siguiendo la dirección del giro.
        $angle = ($start + 120) * [Math]::PI / 180
        $cos = [Math]::Cos($angle)
        $sin = [Math]::Sin($angle)
        $x = 128 + $radius * $cos
        $y = 128 + $radius * $sin
        $points = [System.Drawing.PointF[]]@(
            (New-Object System.Drawing.PointF ($x + 34 * $cos), ($y + 34 * $sin)),
            (New-Object System.Drawing.PointF ($x - 34 * $cos), ($y - 34 * $sin)),
            (New-Object System.Drawing.PointF ($x - 46 * $sin), ($y + 46 * $cos))
        )
        $graphics.FillPolygon([System.Drawing.Brushes]::White, $points)
    }

    $stream = New-Object System.IO.MemoryStream
    if ($size -ge 256) {
        $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    }
    else {
        # Los tamaños pequeños van como mapa de bits clásico: hay componentes que no leen PNG ahí.
        $dib = New-Object System.IO.BinaryWriter $stream
        $dib.Write([uint32]40); $dib.Write([int]$size); $dib.Write([int](2 * $size))
        $dib.Write([uint16]1); $dib.Write([uint16]32)
        foreach ($i in 1..6) { $dib.Write([uint32]0) }
        for ($y = $size - 1; $y -ge 0; $y--) {
            for ($x = 0; $x -lt $size; $x++) { $dib.Write([int]$bitmap.GetPixel($x, $y).ToArgb()) }
        }
        # Máscara vacía: la transparencia ya va en el canal alfa.
        $maskRow = [int][Math]::Floor(($size + 31) / 32) * 4
        $dib.Write((New-Object byte[] ($maskRow * $size)))
        $dib.Flush()
    }

    $graphics.Dispose()
    $bitmap.Dispose()
    return , $stream.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$images = foreach ($size in $sizes) { , (New-IconImage $size) }

# Formato ICO: cabecera, una entrada por tamaño y después las imágenes.
$output = New-Object System.IO.MemoryStream
$writer = New-Object System.IO.BinaryWriter $output
$writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $side = [byte]($sizes[$i] % 256)
    $writer.Write($side); $writer.Write($side); $writer.Write([byte]0); $writer.Write([byte]0)
    $writer.Write([uint16]1); $writer.Write([uint16]32)
    $writer.Write([uint32]$images[$i].Length); $writer.Write([uint32]$offset)
    $offset += $images[$i].Length
}
foreach ($image in $images) { $writer.Write([byte[]]$image) }
[System.IO.File]::WriteAllBytes($target, $output.ToArray())
