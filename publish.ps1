# Builds, tests and publishes a release into .\dist\<version>\ (older versions are never touched):
#   VolumeLeveler.exe                             self-contained single-file exe
#   KindtoolsVolumeLeveler-<version>-portable.zip exe + Data folder (settings stay next to the exe) + license + privacy policy
#   KindtoolsVolumeLeveler-<version>.msix         Microsoft Store package (unsigned; Partner Center signs it)
#   SHA256SUMS.txt                            checksums to publish with the GitHub release
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File publish.ps1 [-SkipTests] [-SkipMsix]
param([switch]$SkipTests, [switch]$SkipMsix)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

if (-not (Test-Path 'external\kindtools-common\src\Kindtools.Common\Kindtools.Common.csproj')) {
    throw 'Shared code missing: run "git submodule update --init" first.'
}

if (-not $SkipTests) {
    dotnet test external/kindtools-common/tests/Kindtools.Common.Tests -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Kindtools.Common tests failed' }
}

$version = ([xml](Get-Content Directory.Build.props)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$out = Join-Path 'dist' $version
if (Test-Path $out) { throw "$out already exists. Bump <Version> in Directory.Build.props (old builds are kept)." }

if (-not $SkipTests) {
    dotnet test tests/VolumeLeveler.Tests -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed' }
}

$staging = Join-Path $out 'publish'
dotnet publish src/VolumeLeveler.App/VolumeLeveler.csproj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o $staging
if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }
$exe = Join-Path $out 'VolumeLeveler.exe'
Move-Item (Join-Path $staging 'VolumeLeveler.exe') $exe
Remove-Item $staging -Recurse -Force

# Portable zip: the Data folder next to the exe is where settings and the log go.
$zipRoot = Join-Path $out 'zip\Volume Leveler'
New-Item -ItemType Directory -Force (Join-Path $zipRoot 'Data') | Out-Null
Copy-Item $exe $zipRoot
Copy-Item LICENSE (Join-Path $zipRoot 'LICENSE.txt')
Copy-Item PRIVACY.md $zipRoot
Set-Content (Join-Path $zipRoot 'Data\README.txt') -Encoding UTF8 -Value @(
    'Volume Leveler keeps its settings (settings.json), crash journal (volume-journal.json) and log (log.txt) in this folder.',
    'Move the whole "Volume Leveler" folder to take your settings with you.')
$zip = Join-Path $out "KindtoolsVolumeLeveler-$version-portable.zip"
Compress-Archive -Path (Join-Path $out 'zip\Volume Leveler') -DestinationPath $zip
Remove-Item (Join-Path $out 'zip') -Recurse -Force

if (-not $SkipMsix) {
    & (Join-Path $PSScriptRoot 'packaging\build-msix.ps1') -Exe $exe -Version $version -OutDir $out
}

Get-ChildItem $out -File | Where-Object Name -ne 'SHA256SUMS.txt' | ForEach-Object {
    '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name
} | Set-Content (Join-Path $out 'SHA256SUMS.txt') -Encoding ASCII
Get-ChildItem $out -File | Select-Object Name, Length
