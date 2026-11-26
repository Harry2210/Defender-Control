param(
    [switch]$Tests
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$src = Join-Path $root 'src'
$bin = Join-Path $root 'bin'
$framework = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'

if (-not (Test-Path (Join-Path $framework 'csc.exe'))) {
    $framework = 'C:\Windows\Microsoft.NET\Framework\v4.0.30319'
}
$csc = Join-Path $framework 'csc.exe'
if (-not (Test-Path $csc)) {
    throw "csc.exe not found. Install .NET Framework 4.x."
}

New-Item -ItemType Directory -Force -Path $bin | Out-Null

# csc needs an .ico file for the executable resource. Generate it from the
# canonical PNG so the file, taskbar, and window icons always share app.png.
$appPng = Join-Path $root 'app.png'
$buildIcon = Join-Path $bin 'app-build.ico'
if (-not (Test-Path $appPng)) {
    throw "Required application icon not found: $appPng"
}
Add-Type -AssemblyName System.Drawing
$sourceBitmap = $null
$iconStream = $null
$iconWriter = $null
try {
    # Write a multi-resolution, 32-bit ICO from app.png. csc requires ICO
    # input for /win32icon, and Windows requests the smaller versions for
    # taskbar and title-bar rendering.
    $sourceBitmap = [System.Drawing.Bitmap]::new($appPng)
    $iconSizes = @(16, 32, 48, 256)
    $entrySizes = @()
    foreach ($size in $iconSizes) {
        $pixelBytes = $size * $size * 4
        $maskBytes = ((($size + 31) / 32) -as [int]) * 4 * $size
        $entrySizes += 40 + $pixelBytes + $maskBytes
    }
    $iconStream = [System.IO.File]::Open($buildIcon, [System.IO.FileMode]::Create)
    $iconWriter = [System.IO.BinaryWriter]::new($iconStream)
    $iconWriter.Write([UInt16]0)       # ICONDIR.reserved
    $iconWriter.Write([UInt16]1)       # ICONDIR.type (icon)
    $iconWriter.Write([UInt16]$iconSizes.Count)
    $offset = 6 + (16 * $iconSizes.Count)
    for ($i = 0; $i -lt $iconSizes.Count; $i++) {
        $size = $iconSizes[$i]
        $iconWriter.Write([byte]$(if ($size -eq 256) { 0 } else { $size }))
        $iconWriter.Write([byte]$(if ($size -eq 256) { 0 } else { $size }))
        $iconWriter.Write([byte]0)
        $iconWriter.Write([byte]0)
        $iconWriter.Write([UInt16]1)
        $iconWriter.Write([UInt16]32)
        $iconWriter.Write([UInt32]$entrySizes[$i])
        $iconWriter.Write([UInt32]$offset)
        $offset += $entrySizes[$i]
    }
    foreach ($size in $iconSizes) {
        $iconBitmap = $null
        $graphics = $null
        try {
            $iconBitmap = [System.Drawing.Bitmap]::new($size, $size,
                [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
            $graphics = [System.Drawing.Graphics]::FromImage($iconBitmap)
            $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $graphics.DrawImage($sourceBitmap, 0, 0, $size, $size)
            $pixelBytes = $size * $size * 4
            $maskStride = ((($size + 31) / 32) -as [int]) * 4
            $maskBytes = $maskStride * $size
            $iconWriter.Write([UInt32]40)
            $iconWriter.Write([Int32]$size)
            $iconWriter.Write([Int32]($size * 2))
            $iconWriter.Write([UInt16]1)
            $iconWriter.Write([UInt16]32)
            $iconWriter.Write([UInt32]0)
            $iconWriter.Write([UInt32]$pixelBytes)
            $iconWriter.Write([Int32]0)
            $iconWriter.Write([Int32]0)
            $iconWriter.Write([UInt32]0)
            $iconWriter.Write([UInt32]0)
            for ($y = $size - 1; $y -ge 0; $y--) {
                for ($x = 0; $x -lt $size; $x++) {
                    $pixel = $iconBitmap.GetPixel($x, $y)
                    $iconWriter.Write([byte]$pixel.B)
                    $iconWriter.Write([byte]$pixel.G)
                    $iconWriter.Write([byte]$pixel.R)
                    $iconWriter.Write([byte]$pixel.A)
                }
            }
            $iconWriter.Write([byte[]]::new($maskBytes))
        }
        finally {
            if ($graphics) { $graphics.Dispose() }
            if ($iconBitmap) { $iconBitmap.Dispose() }
        }
    }
}
finally {
    if ($iconWriter) { $iconWriter.Dispose() }
    elseif ($iconStream) { $iconStream.Dispose() }
    if ($sourceBitmap) { $sourceBitmap.Dispose() }
}

$references = @(
    'System.dll',
    'System.Core.dll',
    'System.Drawing.dll',
    'System.Windows.Forms.dll',
    'System.Management.dll',
    'System.Xml.dll'
) | ForEach-Object { '/r:' + (Join-Path $framework $_) }

$sources = Get-ChildItem -Path $src -Recurse -Filter *.cs | ForEach-Object { $_.FullName }
if ($sources.Count -eq 0) {
    throw "No C# sources found under $src"
}

$out = Join-Path $bin 'DefenderControl.exe'
# Embed PNGs and INI as managed resources for portable single-EXE mode
$resources = @()
foreach ($res in @('app.png','icon_on.png','icon_off.png','dControl.ini')) {
    $resPath = Join-Path $root $res
    if (Test-Path $resPath) {
        $resources += ('/resource:' + $resPath + ',' + $res)
    }
}

$cscArgs = @(
    '/nologo',
    '/target:winexe',
    '/platform:anycpu',
    '/optimize+',
    ('/out:' + $out),
    ('/win32manifest:' + (Join-Path $root 'app.manifest')),
    ('/win32icon:' + $buildIcon)
) + $resources + $references + $sources

Write-Host "Compiling $($sources.Count) source files..."
& $csc @cscArgs
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

Remove-Item -LiteralPath $buildIcon -Force -ErrorAction SilentlyContinue

if ($Tests) {
    $harness = Join-Path $bin 'TestHarness.exe'
    $testArgs = @(
        '/nologo',
        '/target:exe',
        '/platform:anycpu',
        '/optimize+',
        ('/out:' + $harness),
        ('/r:' + $out),
        ('/r:' + (Join-Path $framework 'System.dll')),
        ('/r:' + (Join-Path $framework 'System.Core.dll')),
        (Join-Path $root 'tests\TestHarness.cs')
    )
    Write-Host "Compiling TestHarness.exe..."
    & $csc @testArgs
    if ($LASTEXITCODE -ne 0) {
        throw "Test harness compilation failed with exit code $LASTEXITCODE"
    }
}

Write-Host ""
Write-Host "Build complete: $out"
Get-ChildItem $bin | Select-Object Name, Length, LastWriteTime
