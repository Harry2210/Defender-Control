param(
    [switch]$SkipRestoreBaseline
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$bin = Join-Path $root 'bin'
$harness = Join-Path $bin 'TestHarness.exe'
$log = Join-Path $root 'tests\disable-enable-results.txt'
$hostLog = Join-Path $bin 'DefenderControl.log'

function Write-Log([string]$text) {
    Add-Content -Path $log -Value $text -Encoding UTF8
    Write-Host $text
}

function Run-Harness([string]$command) {
    Write-Log ""
    Write-Log "=== harness $command ==="
    $harnessLog = Join-Path $bin 'harness.log'
    if (Test-Path $harnessLog) { Remove-Item $harnessLog -Force }
    & $harness $command | Out-Null
    Write-Log ("exit=" + $LASTEXITCODE)
    if (Test-Path $harnessLog) {
        Get-Content $harnessLog -Encoding UTF8 | ForEach-Object { Write-Log $_ }
    }
}

function Run-Query {
    $exe = Join-Path $bin 'DefenderControl.exe'
    $p = Start-Process -FilePath $exe -ArgumentList '/q' -Wait -PassThru
    Write-Log ("/q exit=" + $p.ExitCode)
    return $p.ExitCode
}

function Snapshot([string]$label) {
    Write-Log ""
    Write-Log "--- snapshot: $label ---"
    foreach ($name in @('WinDefend','WdFilter','WdNisDrv','WdNisSvc')) {
        $svc = Get-Service $name -ErrorAction SilentlyContinue
        if ($svc) {
            $start = (Get-CimInstance Win32_Service -Filter "Name='$name'" -ErrorAction SilentlyContinue).StartMode
            Write-Log ("{0}: state={1} start={2}" -f $name, $svc.Status, $start)
        } else {
            Write-Log ("{0}: not found" -f $name)
        }
    }
    $rtp = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows Defender\Real-Time Protection' -ErrorAction SilentlyContinue).DisableRealtimeMonitoring
    $as = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows Defender' -ErrorAction SilentlyContinue).DisableAntiSpyware
    $tp = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows Defender\Features' -ErrorAction SilentlyContinue).TamperProtection
    Write-Log ("registry: DisableRealtimeMonitoring={0} DisableAntiSpyware={1} TamperProtection={2}" -f $rtp, $as, $tp)
    $wmi = Get-CimInstance -Namespace 'root/Microsoft/Windows/Defender' -ClassName MSFT_MpComputerStatus -ErrorAction SilentlyContinue
    Write-Log ("wmi: AntivirusEnabled={0} RealTimeProtectionEnabled={1} IsTamperProtected={2}" -f $wmi.AntivirusEnabled, $wmi.RealTimeProtectionEnabled, $wmi.IsTamperProtected)
    $policy = Test-Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows Defender'
    Write-Log ("policyKey={0}" -f $policy)
    foreach ($exe in @('MpCmdRun.exe','MSASCui.exe','MSASCuiL.exe','SecHealthUI.exe','SecurityHealthSystray.exe')) {
        $p = "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\$exe"
        $dbg = (Get-ItemProperty $p -ErrorAction SilentlyContinue).Debugger
        Write-Log ("ifeo {0}: key={1} debugger={2}" -f $exe, (Test-Path $p), $dbg)
    }
    $backup = Get-ChildItem (Join-Path $bin 'DefenderControl.backup*.xml') -ErrorAction SilentlyContinue
    if ($backup) {
        Write-Log ("backups: " + (($backup | ForEach-Object { $_.Name }) -join ', '))
    } else {
        Write-Log "backups: none"
    }
}

if (Test-Path $log) { Remove-Item $log -Force }
Write-Log ("Test started: " + (Get-Date -Format 'o'))
Write-Log ("User: " + [Security.Principal.WindowsIdentity]::GetCurrent().Name)
Write-Log ("Elevated: " + (New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator))

# Record the host baseline before touching anything.
$baselineRtp = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows Defender\Real-Time Protection' -ErrorAction SilentlyContinue).DisableRealtimeMonitoring
Write-Log ("Baseline DisableRealtimeMonitoring=" + $baselineRtp)
Snapshot 'before'

Run-Harness 'status'
$qBefore = Run-Query
Run-Harness 'disable'
Snapshot 'after disable'
Run-Harness 'status'
$qOff = Run-Query
Run-Harness 'services'
Run-Harness 'tamper'
Run-Harness 'backup'

Run-Harness 'enable'
Snapshot 'after enable'
Run-Harness 'status'
$qAfter = Run-Query
Run-Harness 'services'
Run-Harness 'tamper'
Run-Harness 'backup'

# The host baseline had real-time protection off. Restore that after the test.
if (-not $SkipRestoreBaseline -and $baselineRtp -eq 1) {
    Write-Log ""
    Write-Log "--- restoring host baseline: real-time protection off ---"
    $out = & powershell.exe -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -Command "Set-MpPreference -DisableRealtimeMonitoring `$true; (Get-MpPreference).DisableRealtimeMonitoring" 2>&1
    Write-Log ($out | Out-String)

    # Give Defender time to settle, then verify the baseline was restored.
    $deadline = (Get-Date).AddSeconds(30)
    do {
        Start-Sleep -Seconds 2
        $wmi = Get-CimInstance -Namespace 'root/Microsoft/Windows/Defender' -ClassName MSFT_MpComputerStatus -ErrorAction SilentlyContinue
        $nis = Get-Service WdNisSvc -ErrorAction SilentlyContinue
    } while (($wmi.RealTimeProtectionEnabled -ne $false -or $nis.Status -ne 'Stopped') -and (Get-Date) -lt $deadline)
    Write-Log ("baseline restore check: RTP={0} WdNisSvc={1}" -f $wmi.RealTimeProtectionEnabled, $nis.Status)
}

Snapshot 'final'

Write-Log ""
Write-Log ("=== exit-code checks: before={0} off={1} after={2} ===" -f $qBefore, $qOff, $qAfter)
if ($qBefore -ne 0 -or $qOff -ne 1 -or $qAfter -ne 0) {
    Write-Log "EXIT-CODE RESULT=FAIL"
} else {
    Write-Log "EXIT-CODE RESULT=PASS"
}

Write-Log ""
Write-Log "=== DefenderControl.log tail (last 120 lines) ==="
if (Test-Path $hostLog) {
    Get-Content $hostLog -Tail 120 | ForEach-Object { Write-Log $_ }
}

Write-Log ("Test finished: " + (Get-Date -Format 'o'))
