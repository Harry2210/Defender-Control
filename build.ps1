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
# Embed PNGs as managed resources for portable single-EXE mode
$resources = @()
foreach ($png in @('app.png','icon_on.png','icon_off.png')) {
    $pngPath = Join-Path $root $png
    if (Test-Path $pngPath) {
        $resources += ('/resource:' + $pngPath + ',' + $png)
    }
}

$cscArgs = @(
    '/nologo',
    '/target:winexe',
    '/platform:anycpu',
    '/optimize+',
    '/debug:pdbonly',
    ('/out:' + $out),
    ('/win32manifest:' + (Join-Path $root 'app.manifest')),
    ('/win32icon:' + (Join-Path $root 'app.ico'))
) + $resources + $references + $sources

Write-Host "Compiling $($sources.Count) source files..."
& $csc @cscArgs
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

Copy-Item (Join-Path $root 'dControl.ini') $bin -Force
# Copy PNG files to bin so UiTheme loads them directly at runtime
foreach ($f in @('app.png','icon_on.png','icon_off.png')) {
    $p = Join-Path $root $f
    if (Test-Path $p) { Copy-Item $p $bin -Force }
}
foreach ($doc in @('README.md', 'ANALYSIS.md')) {
    $p = Join-Path $root $doc
    if (Test-Path $p) { Copy-Item $p $bin -Force }
}
$docs = Join-Path $root 'docs'
if (Test-Path $docs) {
    $destDocs = Join-Path $bin 'docs'
    New-Item -ItemType Directory -Force -Path $destDocs | Out-Null
    Copy-Item (Join-Path $docs '*') $destDocs -Recurse -Force
}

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
