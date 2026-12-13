param([Parameter(Mandatory)][string]$OutputDirectory)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore,WindowsBase

function New-IconFile($svgPath, $destination, [switch]$OutlineOnly) {
    [xml]$icon = Get-Content -LiteralPath $svgPath -Raw
    $canvas = [Windows.Media.DrawingVisual]::new()
    $drawing = $canvas.RenderOpen()
    try {
        foreach ($node in $icon.DocumentElement.ChildNodes) {
            if ($node.LocalName -eq 'path') {
                Draw-IconPath $drawing $node
                if ($OutlineOnly) { break }
            } elseif ($node.LocalName -eq 'g') {
                $transform = [regex]::Match($node.transform, '^translate\(([\d.]+) ([\d.]+)\) scale\(([\d.]+)\)$')
                if (-not $transform.Success) { throw "Unsupported icon transform in $svgPath" }
                $culture = [Globalization.CultureInfo]::InvariantCulture
                $x = [double]::Parse($transform.Groups[1].Value, $culture)
                $y = [double]::Parse($transform.Groups[2].Value, $culture)
                $scale = [double]::Parse($transform.Groups[3].Value, $culture)
                $drawing.PushTransform([Windows.Media.MatrixTransform]::new($scale, 0, 0, $scale, $x, $y))
                foreach ($path in $node.ChildNodes) { Draw-IconPath $drawing $path }
                $drawing.Pop()
            }
        }
    } finally {
        $drawing.Close()
    }

    $sizes = 16,20,24,32,40,48,64,72,80,96,128,256
    $frames = [Collections.Generic.List[byte[]]]::new()
    foreach ($size in $sizes) {
        $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($size, $size, $size * 1.5, $size * 1.5,
            [Windows.Media.PixelFormats]::Pbgra32)
        $bitmap.Render($canvas)
        $stream = [IO.MemoryStream]::new()
        try {
            $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
            $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
            $encoder.Save($stream)
            $frames.Add($stream.ToArray())
        } finally {
            $stream.Dispose()
        }
    }

    $writer = [IO.BinaryWriter]::new([IO.File]::Create($destination))
    try {
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]$sizes.Count)
        $offset = 6 + 16 * $sizes.Count
        for ($i = 0; $i -lt $sizes.Count; $i++) {
            $edge = [byte]($sizes[$i] % 256)
            $writer.Write([byte[]]@($edge,$edge,0,0))
            $writer.Write([uint16]1)
            $writer.Write([uint16]32)
            $writer.Write([uint32]$frames[$i].Length)
            $writer.Write([uint32]$offset)
            $offset += $frames[$i].Length
        }
        foreach ($frame in $frames) { $writer.Write($frame) }
    } finally {
        $writer.Dispose()
    }
}

function Draw-IconPath($drawing, $path) {
    $geometry = [Windows.Media.Geometry]::Parse('F0 ' + $path.d)
    $brush = if ($path.fill -and $path.fill -ne 'none') {
        [Windows.Media.BrushConverter]::new().ConvertFromInvariantString($path.fill)
    }
    $pen = if ($path.stroke) {
        $color = [Windows.Media.BrushConverter]::new().ConvertFromInvariantString($path.stroke)
        $width = [double]::Parse($path.'stroke-width', [Globalization.CultureInfo]::InvariantCulture)
        $line = [Windows.Media.Pen]::new($color, $width)
        $line.StartLineCap = $line.EndLineCap = [Windows.Media.PenLineCap]::Round
        $line.LineJoin = [Windows.Media.PenLineJoin]::Round
        $line
    }
    $drawing.DrawGeometry($brush, $pen, $geometry)
}

$iconSources = Join-Path $PSScriptRoot '..\assets\icons'
$eco = Join-Path $iconSources 'logo-mode-eco.svg'
New-IconFile $eco (Join-Path $OutputDirectory 'Eco.ico')
New-IconFile (Join-Path $iconSources 'logo-mode-full.svg') (Join-Path $OutputDirectory 'Full.ico')
New-IconFile $eco (Join-Path $OutputDirectory 'Neutral.ico') -OutlineOnly
foreach ($name in 'Charged','Held','Approach','Drain') {
    New-IconFile (Join-Path $iconSources ("logo-mode-" + $name.ToLowerInvariant() + ".svg")) (Join-Path $OutputDirectory "$name.ico")
}
