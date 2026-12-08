# The Volume Leveler mark (a "V" whose right arm ends in a dot), for icons and Store logos.
# Same shape as src\VolumeLeveler.App\Services\LevelerGlyph.cs. Dot-source this file, then call Draw-LevelerGlyph.
Add-Type -AssemblyName System.Drawing

# Draws the mark in white into the square ($x, $y, $size) of graphics $g. Small sizes: draw large and scale down.
function Draw-LevelerGlyph($g, [float]$x, [float]$y, [float]$size) {
    $u = [Math]::Max(256, [int][Math]::Ceiling($size))   # never upscale: large art stays sharp
    $big = New-Object System.Drawing.Bitmap $u, $u
    $bg = [System.Drawing.Graphics]::FromImage($big)
    $bg.SmoothingMode = 'AntiAlias'; $bg.PixelOffsetMode = 'HighQuality'
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), (0.115 * $u)
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'
    $points = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF (0.19 * $u), (0.25 * $u)),
        (New-Object System.Drawing.PointF (0.47 * $u), (0.81 * $u)),
        (New-Object System.Drawing.PointF (0.68 * $u), (0.39 * $u)))
    $bg.DrawLines($pen, $points)
    $r = 0.11 * $u
    $bg.FillEllipse([System.Drawing.Brushes]::White, (0.751 * $u - $r), (0.247 * $u - $r), (2 * $r), (2 * $r))
    $bg.Dispose(); $pen.Dispose()
    $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'
    $g.DrawImage($big, $x, $y, $size, $size)
    $big.Dispose()
}
