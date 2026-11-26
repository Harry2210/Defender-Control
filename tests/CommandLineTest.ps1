$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$exe = Join-Path $root 'bin\DefenderControl.exe'
$log = Join-Path $root 'tests\commandline-results.txt'

Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class Win32Vis {
    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hWnd);
}
"@

function Write-Log([string]$text) {
    Add-Content -Path $log -Value $text -Encoding UTF8
    Write-Host $text
}

if (Test-Path $log) { Remove-Item $log -Force }
Write-Log ("Test started: " + (Get-Date -Format 'o'))

# /q is covered separately; record it here for completeness.
$q = Start-Process -FilePath $exe -ArgumentList '/q' -Verb RunAs -Wait -PassThru
Write-Log ("/q exit=" + $q.ExitCode)

# /help shows a modal message box and exits after it is dismissed.
$h = Start-Process -FilePath $exe -ArgumentList '/help' -Verb RunAs -PassThru
Start-Sleep -Seconds 2
$h.Refresh()
Write-Log ("/help running=" + (-not $h.HasExited) + " title='" + $h.MainWindowTitle + "' handle=" + $h.MainWindowHandle)
$helpVisible = (-not $h.HasExited) -and ($h.MainWindowHandle -ne 0)
if (-not $h.HasExited) { $h.Kill() }
$h.WaitForExit()
Write-Log ("/help visible=" + $helpVisible)

# /hide starts minimized to the tray; the main window must not be visible.
$m = Start-Process -FilePath $exe -ArgumentList '/hide' -Verb RunAs -PassThru
Start-Sleep -Seconds 3
$m.Refresh()
$visible = $false
if (-not $m.HasExited -and $m.MainWindowHandle -ne 0) {
    $visible = [Win32Vis]::IsWindowVisible($m.MainWindowHandle)
}
Write-Log ("/hide running=" + (-not $m.HasExited) + " handle=" + $m.MainWindowHandle + " visible=" + $visible)
if (-not $m.HasExited) { $m.Kill() }
$m.WaitForExit()

# A normal start must show the main window.
$n = Start-Process -FilePath $exe -Verb RunAs -PassThru
Start-Sleep -Seconds 3
$n.Refresh()
$normalVisible = $false
if (-not $n.HasExited -and $n.MainWindowHandle -ne 0) {
    $normalVisible = [Win32Vis]::IsWindowVisible($n.MainWindowHandle)
}
Write-Log ("normal running=" + (-not $n.HasExited) + " handle=" + $n.MainWindowHandle + " visible=" + $normalVisible + " title='" + $n.MainWindowTitle + "'")
if (-not $n.HasExited) { $n.Kill() }
$n.WaitForExit()

if ($q.ExitCode -eq 0 -and $helpVisible -and (-not $visible) -and $normalVisible) {
    Write-Log "RESULT=PASS"
    exit 0
} else {
    Write-Log "RESULT=FAIL"
    exit 1
}
