# Microsoft Store screenshots (1920x1080 PNG) for every language, from the --demo instance (made-up apps).
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File packaging\store-screenshots.ps1 -Exe <VolumeLeveler.exe> -Out dist\store
#        add -ArtOnly to make only the Store logos (app tile icon 300x300, box art 2160x2160, poster art 1440x2160).
param(
    [string]$Exe,
    [Parameter(Mandatory)][string]$Out,
    [switch]$ArtOnly
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
. (Join-Path $PSScriptRoot '..\tools\LevelerGlyph.ps1')

$captions = @{
    en = 'Every app at the same loudness, automatically', 'Works in light and dark, follows Windows', 'Fine-tune the leveling or leave the defaults'
    pl = 'Każda aplikacja równie głośno, automatycznie', 'Jasny i ciemny motyw, zgodnie z Windows', 'Dostrój wyrównywanie albo zostaw ustawienia domyślne'
    de = 'Jede App gleich laut, ganz automatisch', 'Hell oder dunkel, passend zu Windows', 'Ausgleich feinjustieren oder Standards behalten'
    fr = 'Toutes les applis au même volume, automatiquement', 'Thème clair ou sombre, comme Windows', 'Ajustez le nivellement ou gardez les réglages par défaut'
    es = 'Todas las apps al mismo volumen, automáticamente', 'Tema claro u oscuro, como Windows', 'Ajusta la nivelación o deja los valores predeterminados'
    it = 'Ogni app allo stesso volume, automaticamente', 'Tema chiaro o scuro, come Windows', 'Regola il livellamento o lascia le impostazioni predefinite'
}
$shots = @(
    @{ Arg = '--render-main'; Theme = 'Dark' },
    @{ Arg = '--render-main'; Theme = 'Light' },
    @{ Arg = '--render-settings'; Theme = 'Dark' }
)

# ---- Store logos ---------------------------------------------------------------------------------------------
function New-Art([int]$w, [int]$h, [string]$path, [bool]$withName) {
    $bmp = New-Object System.Drawing.Bitmap $w, $h
    $g = [System.Drawing.Graphics]::FromImage($bmp); $g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAliasGridFit'
    $rect = New-Object System.Drawing.Rectangle 0, 0, $w, $h
    if ($withName) {
        $br = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 0, 120, 212)), ([System.Drawing.Color]::FromArgb(255, 10, 38, 82)), 90
        $g.FillRectangle($br, $rect)
        $m = [Math]::Min($w, $h) * 0.46
        Draw-LevelerGlyph $g (($w - $m) / 2) ($h * 0.5 - $m * 0.75) $m
        $fmt = New-Object System.Drawing.StringFormat; $fmt.Alignment = 'Center'
        $f = New-Object System.Drawing.Font 'Segoe UI Semibold', ([float]($w * 0.085)), ([System.Drawing.FontStyle]::Regular), ([System.Drawing.GraphicsUnit]::Pixel)
        $g.DrawString('Volume Leveler', $f, [System.Drawing.Brushes]::White, (New-Object System.Drawing.RectangleF 0, ($h * 0.5 + $m * 0.38), $w, ($w * 0.2)), $fmt)
        $f2 = New-Object System.Drawing.Font 'Segoe UI', ([float]($w * 0.04)), ([System.Drawing.FontStyle]::Regular), ([System.Drawing.GraphicsUnit]::Pixel)
        $g.DrawString('Kindtools', $f2, (New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(220, 255, 255, 255))), (New-Object System.Drawing.RectangleF 0, ($h * 0.5 + $m * 0.38 + $w * 0.12), $w, ($w * 0.1)), $fmt)
    }
    else {
        $br = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 0, 120, 212)), ([System.Drawing.Color]::FromArgb(255, 0, 90, 170)), 90
        $g.FillRectangle($br, $rect)
        Draw-LevelerGlyph $g ($w * 0.2) ($h * 0.2) ($w * 0.6)
    }
    $g.Dispose(); $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    $path
}
New-Item -ItemType Directory -Force $Out | Out-Null
New-Art 300 300 (Join-Path $Out 'app-tile-icon-300x300.png') $false
New-Art 2160 2160 (Join-Path $Out 'box-art-2160x2160.png') $true
New-Art 1440 2160 (Join-Path $Out 'poster-art-1440x2160.png') $true
if ($ArtOnly) { return }
if (-not $Exe) { throw '-Exe is required for screenshots' }

$work = Join-Path $Out '_renders'
New-Item -ItemType Directory -Force $work | Out-Null

function New-Render([string]$lang, $shot, [int]$index) {
    $data = Join-Path $work "data-$lang-$index"
    New-Item -ItemType Directory -Force $data | Out-Null
    Set-Content (Join-Path $data 'settings.json') -Encoding UTF8 -Value ('{"language":"' + $lang + '","theme":"' + $shot.Theme + '","checkForUpdates":false}')
    $png = Join-Path $work "$lang-$index.png"
    $env:VOLUMELEVELER_DATA = $data
    try {
        $p = Start-Process $Exe -ArgumentList '--demo', $shot.Arg, "`"$png`"" -PassThru
        if (-not $p.WaitForExit(30000)) { $p.Kill(); throw "render timed out: $lang $index" }
    }
    finally { Remove-Item Env:VOLUMELEVELER_DATA -ErrorAction SilentlyContinue }
    if (-not (Test-Path $png)) { throw "render failed: $lang $index" }
    return $png
}

function New-Screenshot([string]$renderPath, [string]$caption, [string]$path, [bool]$lightTaskbar) {
    $W = 1920; $H = 1080; $taskbar = 48
    $bmp = New-Object System.Drawing.Bitmap $W, $H
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAliasGridFit'; $g.InterpolationMode = 'HighQualityBicubic'

    # desktop: calm blue gradient
    $rect = New-Object System.Drawing.Rectangle 0, 0, $W, $H
    $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 10, 38, 82)), ([System.Drawing.Color]::FromArgb(255, 0, 110, 160)), 35
    $g.FillRectangle($bg, $rect)

    # taskbar with the tray icon
    $barColor = if ($lightTaskbar) { [System.Drawing.Color]::FromArgb(240, 238, 238, 238) } else { [System.Drawing.Color]::FromArgb(240, 28, 28, 28) }
    $g.FillRectangle((New-Object System.Drawing.SolidBrush $barColor), 0, ($H - $taskbar), $W, $taskbar)

    # the window, bottom-right above the taskbar
    $shot = [System.Drawing.Image]::FromFile($renderPath)
    $x = $W - $shot.Width - 24; $y = $H - $taskbar - $shot.Height - 12
    if ($y -lt 24) { $y = 24 }
    $g.DrawImage($shot, $x, $y, $shot.Width, $shot.Height)
    $shot.Dispose()

    # brand and caption on the left
    $mark = New-Object System.Drawing.Bitmap 96, 96
    $mg = [System.Drawing.Graphics]::FromImage($mark); $mg.SmoothingMode = 'AntiAlias'
    $mg.FillEllipse((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 0, 120, 212))), 0, 0, 96, 96)
    Draw-LevelerGlyph $mg 14 14 68; $mg.Dispose()
    $g.DrawImage($mark, 120, 300, 96, 96); $mark.Dispose()
    $title = New-Object System.Drawing.Font 'Segoe UI Semibold', 30, ([System.Drawing.FontStyle]::Regular), ([System.Drawing.GraphicsUnit]::Pixel)
    $g.DrawString('Kindtools Volume Leveler', $title, [System.Drawing.Brushes]::White, 236, 322)
    $font = New-Object System.Drawing.Font 'Segoe UI Semibold', 56, ([System.Drawing.FontStyle]::Regular), ([System.Drawing.GraphicsUnit]::Pixel)
    $box = New-Object System.Drawing.RectangleF 120, 430, ($x - 120 - 80), 400
    $g.DrawString($caption, $font, [System.Drawing.Brushes]::White, $box)

    $g.Dispose()
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}

foreach ($lang in 'en', 'pl', 'de', 'fr', 'es', 'it') {
    $dir = Join-Path $Out $lang
    New-Item -ItemType Directory -Force $dir | Out-Null
    for ($i = 0; $i -lt $shots.Count; $i++) {
        $render = New-Render $lang $shots[$i] $i
        $file = Join-Path $dir ("{0}-{1}.png" -f ($i + 1), $lang)
        New-Screenshot $render $captions[$lang][$i] $file ($shots[$i].Theme -eq 'Light')
        $file
    }
}
Remove-Item $work -Recurse -Force   # temporary renders of this run only
