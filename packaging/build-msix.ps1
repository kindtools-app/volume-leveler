# Builds the Microsoft Store package (MSIX) from an already published VolumeLeveler.exe.
# Usage (normally called by ..\publish.ps1):
#   powershell -NoProfile -ExecutionPolicy Bypass -File packaging\build-msix.ps1 -Exe dist\1.0.0\VolumeLeveler.exe -Version 1.0.0 -OutDir dist\1.0.0
# The package is unsigned: Partner Center signs Store submissions. For a local test install see README ("Store package").
param(
    [Parameter(Mandatory)][string]$Exe,
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$OutDir
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

# --- makeappx.exe from the Microsoft.Windows.SDK.BuildTools NuGet package (no Windows SDK install needed)
dotnet restore (Join-Path $PSScriptRoot 'Packaging.csproj') | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Restoring Microsoft.Windows.SDK.BuildTools failed' }
$nuget = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
$makeappx = Get-ChildItem (Join-Path $nuget 'microsoft.windows.sdk.buildtools') -Recurse -Filter makeappx.exe |
    Where-Object { $_.FullName -match '\\x64\\' } | Sort-Object FullName -Descending | Select-Object -First 1
if (-not $makeappx) { throw 'makeappx.exe not found in the BuildTools package' }

# --- identity (Partner Center -> Product identity)
$identity = Get-Content (Join-Path $PSScriptRoot 'store-identity.json') -Raw -Encoding UTF8 | ConvertFrom-Json
if ($identity.IdentityName -like '*PLACEHOLDER*') {
    Write-Warning 'store-identity.json still has placeholder values: this package is for local tests only, not for the Store.'
}

# --- layout: exe, license, privacy, images, manifest
$layout = Join-Path $OutDir 'msix-layout'
if (Test-Path $layout) { Remove-Item $layout -Recurse -Force }   # temporary folder of this build only
New-Item -ItemType Directory -Force (Join-Path $layout 'Assets') | Out-Null
Copy-Item $Exe (Join-Path $layout 'VolumeLeveler.exe')
Copy-Item (Join-Path $root 'LICENSE') (Join-Path $layout 'LICENSE.txt')
Copy-Item (Join-Path $root 'PRIVACY.md') (Join-Path $layout 'PRIVACY.md')

. (Join-Path $root 'tools\LevelerGlyph.ps1')
function New-Logo([int]$width, [int]$height, [string]$path, [double]$scale = 1.0) {
    $bmp = New-Object System.Drawing.Bitmap $width, $height
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.TextRenderingHint = 'AntiAliasGridFit'
    $g.Clear([System.Drawing.Color]::Transparent)
    $size = [int]([Math]::Min($width, $height) * $scale)
    $x = [int](($width - $size) / 2); $y = [int](($height - $size) / 2)
    $r = [Math]::Max(3, [int]($size * 0.22)); $d = $r * 2; $w = $size - 1
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $p.AddArc($x, $y, $d, $d, 180, 90); $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $w - $d, $d, $d, 0, 90); $p.AddArc($x, $y + $w - $d, $d, $d, 90, 90); $p.CloseFigure()
    $rect = New-Object System.Drawing.Rectangle $x, $y, $size, $size
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 0, 120, 212)), ([System.Drawing.Color]::FromArgb(255, 0, 90, 170)), 90
    $g.FillPath($brush, $p)
    $m = $size * 0.12
    Draw-LevelerGlyph $g ($x + $m) ($y + $m) ($size - 2 * $m)
    $g.Dispose()
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}
$assets = Join-Path $layout 'Assets'
New-Logo 50 50 (Join-Path $assets 'StoreLogo.png')
New-Logo 44 44 (Join-Path $assets 'Square44x44Logo.png')
New-Logo 150 150 (Join-Path $assets 'Square150x150Logo.png') 0.6
New-Logo 310 150 (Join-Path $assets 'Wide310x150Logo.png') 0.6

$manifest = Get-Content (Join-Path $PSScriptRoot 'AppxManifest.template.xml') -Raw -Encoding UTF8
$manifest = $manifest.Replace('{{IdentityName}}', $identity.IdentityName).
    Replace('{{Publisher}}', [System.Security.SecurityElement]::Escape($identity.Publisher)).
    Replace('{{PublisherDisplayName}}', [System.Security.SecurityElement]::Escape($identity.PublisherDisplayName)).
    Replace('{{Version}}', "$Version.0")
[System.IO.File]::WriteAllText((Join-Path $layout 'AppxManifest.xml'), $manifest, (New-Object System.Text.UTF8Encoding $false))

# --- pack
$msix = Join-Path $OutDir "KindtoolsVolumeLeveler-$Version.msix"
& $makeappx.FullName pack /o /d $layout /p $msix | Out-Null
if ($LASTEXITCODE -ne 0) { throw "makeappx failed ($LASTEXITCODE)" }
Remove-Item $layout -Recurse -Force
