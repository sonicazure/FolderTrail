$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$iconDirectory = Join-Path (Split-Path -Parent $PSScriptRoot) 'src\FolderTrail.App\Assets'
New-Item -ItemType Directory -Path $iconDirectory -Force | Out-Null
function RoundedPath([single]$x, [single]$y, [single]$width, [single]$height, [single]$radius) {
    $path = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $diameter = $radius * 2
    $path.AddArc($x, $y, $diameter, $diameter, 180, 90)
    $path.AddArc($x + $width - $diameter, $y, $diameter, $diameter, 270, 90)
    $path.AddArc($x + $width - $diameter, $y + $height - $diameter, $diameter, $diameter, 0, 90)
    $path.AddArc($x, $y + $height - $diameter, $diameter, $diameter, 90, 90)
    $path.CloseFigure()
    return $path
}
$images = [System.Collections.Generic.List[byte[]]]::new()
$sizes = @(16, 24, 32, 48, 64, 128, 256)
foreach ($size in $sizes) {
    $bitmap = [System.Drawing.Bitmap]::new($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $graphics.ScaleTransform($size / 256.0, $size / 256.0)
    $back = RoundedPath 32 66 192 146 18
    $tab = RoundedPath 32 44 91 68 16
    $front = RoundedPath 32 92 192 120 18
    $folderBrush = [System.Drawing.SolidBrush]::new([System.Drawing.ColorTranslator]::FromHtml('#DDA23C'))
    $frontBrush = [System.Drawing.SolidBrush]::new([System.Drawing.ColorTranslator]::FromHtml('#F6C65B'))
    $cardBrush = [System.Drawing.SolidBrush]::new([System.Drawing.ColorTranslator]::FromHtml('#FFF8EA'))
    $lineBrush = [System.Drawing.SolidBrush]::new([System.Drawing.ColorTranslator]::FromHtml('#BEA078'))
    $stripeBrush = [System.Drawing.SolidBrush]::new([System.Drawing.ColorTranslator]::FromHtml('#E6AE43'))
    $edge = [System.Drawing.Pen]::new([System.Drawing.ColorTranslator]::FromHtml('#BD8326'), 4)
    try {
        $graphics.FillPath($folderBrush, $tab); $graphics.FillPath($folderBrush, $back); $graphics.FillPath($frontBrush, $front)
        foreach ($position in @(@(61, 108), @(128, 148))) {
            $card = RoundedPath $position[0] $position[1] 91 62 10
            try { $graphics.FillPath($cardBrush, $card); $graphics.DrawPath($edge, $card) } finally { $card.Dispose() }
            $graphics.FillRectangle($stripeBrush, $position[0] + 11, $position[1] + 11, 5, 40)
            $graphics.FillRectangle($lineBrush, $position[0] + 27, $position[1] + 14, 49, 5)
            $graphics.FillRectangle($lineBrush, $position[0] + 27, $position[1] + 28, 37, 5)
        }
        $stream = [System.IO.MemoryStream]::new()
        try { $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png); $images.Add($stream.ToArray()) } finally { $stream.Dispose() }
        if ($size -eq 256) { $bitmap.Save((Join-Path $iconDirectory 'FolderTrail.png'), [System.Drawing.Imaging.ImageFormat]::Png) }
    }
    finally { $graphics.Dispose(); $bitmap.Dispose(); $back.Dispose(); $tab.Dispose(); $front.Dispose(); $folderBrush.Dispose(); $frontBrush.Dispose(); $cardBrush.Dispose(); $lineBrush.Dispose(); $stripeBrush.Dispose(); $edge.Dispose() }
}
$output = [System.IO.File]::Create((Join-Path $iconDirectory 'FolderTrail.ico'))
$writer = [System.IO.BinaryWriter]::new($output)
try {
    $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
    $offset = 6 + $sizes.Count * 16
    for ($index = 0; $index -lt $sizes.Count; $index++) {
        $dimension = if ($sizes[$index] -eq 256) { 0 } else { $sizes[$index] }
        $writer.Write([byte]$dimension); $writer.Write([byte]$dimension); $writer.Write([byte]0); $writer.Write([byte]0)
        $writer.Write([uint16]1); $writer.Write([uint16]32); $writer.Write([uint32]$images[$index].Length); $writer.Write([uint32]$offset)
        $offset += $images[$index].Length
    }
    foreach ($bytes in $images) { $writer.Write($bytes) }
}
finally { $writer.Dispose(); $output.Dispose() }
Write-Output 'Created FolderTrail.ico with 7 sizes.'
