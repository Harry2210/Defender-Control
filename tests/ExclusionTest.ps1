$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$bin = Join-Path $root 'bin'
$harness = Join-Path $bin 'TestHarness.exe'
$log = Join-Path $root 'tests\exclusion-results.txt'
$folder = $bin

function Write-Log([string]$text) {
    Add-Content -Path $log -Value $text -Encoding UTF8
    Write-Host $text
}

if (Test-Path $log) { Remove-Item $log -Force }
Write-Log ("Test started: " + (Get-Date -Format 'o'))
Write-Log ("Folder: " + $folder)

& $harness exclusion-add | Out-Null
Write-Log ("add exit=" + $LASTEXITCODE)
$pref = Get-MpPreference
$paths = @($pref.ExclusionPath)
Write-Log ("after add: " + ($paths -join '; '))
$added = $paths -contains $folder
Write-Log ("contains folder after add=" + $added)

& $harness exclusion-remove | Out-Null
Write-Log ("remove exit=" + $LASTEXITCODE)
$pref = Get-MpPreference
$paths = @($pref.ExclusionPath)
Write-Log ("after remove: " + ($paths -join '; '))
$stillThere = $paths -contains $folder
$removed = -not $stillThere
Write-Log ("contains folder after remove=" + $stillThere)

if ($added -and $removed) {
    Write-Log "RESULT=PASS"
    exit 0
} else {
    Write-Log "RESULT=FAIL"
    exit 1
}
