param(
    [switch]$KeepLog
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$log = Join-Path $root 'tests\restore-baseline-results.txt'
$systray = 'C:\Windows\System32\systray.exe'

function Write-Log([string]$text) {
    Add-Content -Path $log -Value $text -Encoding UTF8
    Write-Host $text
}

function Test-Admin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    return (New-Object Security.Principal.WindowsPrincipal($id)).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator)
}

if (-not $KeepLog -and (Test-Path $log)) { Remove-Item $log -Force }
Write-Log ("Restore baseline started: " + (Get-Date -Format 'o'))
Write-Log ("Elevated: " + (Test-Admin))

if (-not (Test-Admin)) {
    Write-Log 'ERROR: run this script from an elevated PowerShell window.'
    exit 1
}

# 1. Put real-time protection back into the recorded host baseline (off).
Write-Log ''
Write-Log '--- setting real-time protection off ---'
$out = & powershell.exe -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass `
    -Command "Set-MpPreference -DisableRealtimeMonitoring `$true; (Get-MpPreference).DisableRealtimeMonitoring" 2>&1
Write-Log ($out | Out-String)

$deadline = (Get-Date).AddSeconds(45)
do {
    Start-Sleep -Seconds 2
    $wmi = Get-CimInstance -Namespace 'root/Microsoft/Windows/Defender' `
        -ClassName MSFT_MpComputerStatus -ErrorAction SilentlyContinue
    $nis = Get-Service WdNisSvc -ErrorAction SilentlyContinue
    $drv = Get-Service WdNisDrv -ErrorAction SilentlyContinue
} while (($wmi.RealTimeProtectionEnabled -ne $false -or
          $nis.Status -ne 'Stopped' -or
          $drv.Status -ne 'Stopped') -and (Get-Date) -lt $deadline)

# 2. Remove only the policy values this tool writes.
Write-Log ''
Write-Log '--- removing Defender Control policy values ---'
$policyRoot = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows Defender'
$policyMap = @{
    $policyRoot = @('DisableAntiSpyware', 'DisableAntiVirus')
    "$policyRoot\Real-Time Protection" = @(
        'DisableRealtimeMonitoring', 'DisableBehaviorMonitoring',
        'DisableOnAccessProtection', 'DisableScanOnRealtimeEnable')
    "$policyRoot\Spynet" = @('SubmitSamplesConsent', 'SpynetReporting')
}
foreach ($key in $policyMap.Keys) {
    foreach ($name in $policyMap[$key]) {
        if (Get-ItemProperty -Path $key -Name $name -ErrorAction SilentlyContinue) {
            Remove-ItemProperty -Path $key -Name $name -ErrorAction SilentlyContinue
            Write-Log ("Removed policy value: {0}\{1}" -f $key, $name)
        }
    }
    if ($key -ne $policyRoot -and (Test-Path $key)) {
        $item = Get-Item $key
        if ($item.Property.Count -eq 0 -and $item.SubKeyCount -eq 0) {
            Remove-Item $key -Force -ErrorAction SilentlyContinue
            Write-Log ("Removed empty policy key: " + $key)
        }
    }
}

# 3. Remove only the IFEO Debugger values this tool wrote.
Write-Log ''
Write-Log '--- removing Defender Control IFEO values ---'
$ifeoBase = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options'
foreach ($exe in @('MpCmdRun.exe', 'MSASCui.exe', 'MSASCuiL.exe', 'SecHealthUI.exe', 'SecurityHealthSystray.exe')) {
    $key = Join-Path $ifeoBase $exe
    if (-not (Test-Path $key)) { continue }
    $dbg = (Get-ItemProperty -Path $key -Name 'Debugger' -ErrorAction SilentlyContinue).Debugger
    if ($dbg -and $dbg -ieq $systray) {
        Remove-ItemProperty -Path $key -Name 'Debugger' -Force -ErrorAction SilentlyContinue
        Write-Log ("Removed IFEO Debugger: " + $exe)
    } elseif ($dbg) {
        Write-Log ("Left pre-existing IFEO Debugger: {0}={1}" -f $exe, $dbg)
    }
    $item = Get-Item $key -ErrorAction SilentlyContinue
    if ($item -and $item.Property.Count -eq 0 -and $item.SubKeyCount -eq 0) {
        Remove-Item $key -Force -ErrorAction SilentlyContinue
        Write-Log ("Removed empty IFEO key: " + $exe)
    }
}

# 4. Restore the local Defender flags recorded on this host.
Write-Log ''
Write-Log '--- restoring local Defender flags ---'
$localSets = @(
    @{ Path = 'HKLM:\SOFTWARE\Microsoft\Windows Defender'; Name = 'DisableAntiSpyware'; Value = 0 },
    @{ Path = 'HKLM:\SOFTWARE\Microsoft\Windows Defender'; Name = 'DisableAntiVirus'; Value = 0 },
    @{ Path = 'HKLM:\SOFTWARE\Microsoft\Windows Defender\Real-Time Protection'; Name = 'DisableRealtimeMonitoring'; Value = 1 },
    @{ Path = 'HKLM:\SOFTWARE\Microsoft\Windows Defender\Features'; Name = 'TamperProtection'; Value = 4 }
)
foreach ($s in $localSets) {
    try {
        Set-ItemProperty -Path $s.Path -Name $s.Name -Value $s.Value -Type DWord -Force -ErrorAction Stop
        Write-Log ("Set {0}\{1}={2}" -f $s.Path, $s.Name, $s.Value)
    } catch {
        Write-Log ("WARN could not set {0}\{1}: {2}" -f $s.Path, $s.Name, $_.Exception.Message)
    }
}

# 5. Report the final state.
Write-Log ''
Write-Log '--- final state ---'
$wmi = Get-CimInstance -Namespace 'root/Microsoft/Windows/Defender' `
    -ClassName MSFT_MpComputerStatus -ErrorAction SilentlyContinue
Write-Log ("WMI: AntivirusEnabled={0} RealTimeProtectionEnabled={1} IsTamperProtected={2}" -f
    $wmi.AntivirusEnabled, $wmi.RealTimeProtectionEnabled, $wmi.IsTamperProtected)
foreach ($name in @('WinDefend', 'WdFilter', 'WdNisDrv', 'WdNisSvc')) {
    $svc = Get-Service $name -ErrorAction SilentlyContinue
    if ($svc) {
        Write-Log ("{0}: state={1} start={2}" -f $name, $svc.Status, $svc.StartType)
    } else {
        Write-Log ("{0}: not found" -f $name)
    }
}
$rt = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows Defender\Real-Time Protection' `
    -ErrorAction SilentlyContinue).DisableRealtimeMonitoring
Write-Log ("RTP registry DisableRealtimeMonitoring=" + $rt)
$pol = Get-Item $policyRoot -ErrorAction SilentlyContinue
Write-Log ("Policy root values=" + (($pol.Property -join ',')))
$backups = Get-ChildItem (Join-Path $root 'bin\DefenderControl.backup*.xml') -ErrorAction SilentlyContinue
Write-Log ("Backups: " + (($backups | ForEach-Object { $_.Name }) -join ', '))
Write-Log ("Restore baseline finished: " + (Get-Date -Format 'o'))
