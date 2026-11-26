$ErrorActionPreference = 'SilentlyContinue'

"=== Services ==="
foreach ($s in @('WinDefend','WdFilter','WdNisDrv','WdNisSvc','SecurityHealthService','wscsvc')) {
    $k = "HKLM:\SYSTEM\CurrentControlSet\Services\$s"
    if (Test-Path $k) {
        $p = Get-ItemProperty $k
        "{0,-24} Start={1} Type={2} ImagePath={3}" -f $s, $p.Start, $p.Type, $p.ImagePath
    } else {
        "{0,-24} MISSING" -f $s
    }
}

"`n=== Defender policy ==="
Get-ChildItem 'HKLM:\SOFTWARE\Policies\Microsoft\Windows Defender' -Recurse | ForEach-Object {
    $props = Get-ItemProperty $_.PSPath
    $props.PSObject.Properties | Where-Object { $_.Name -notlike 'PS*' } | ForEach-Object {
        "{0} = {1}" -f $_.Name, $_.Value
    }
}

"`n=== Local Defender values ==="
foreach ($sub in @('','\Real-Time Protection','\Features','\Spynet')) {
    $k = "HKLM:\SOFTWARE\Microsoft\Windows Defender$sub"
    if (Test-Path $k) {
        "[$k]"
        $props = Get-ItemProperty $k
        $props.PSObject.Properties | Where-Object { $_.Name -notlike 'PS*' } | ForEach-Object {
            "{0} = {1}" -f $_.Name, $_.Value
        }
    }
}

"`n=== IFEO ==="
Get-ChildItem 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options' |
    Where-Object { $_.PSChildName -match 'MpCmdRun|MSASCui|SecHealth|SecurityHealth' } |
    ForEach-Object {
        "[$($_.PSChildName)]"
        $props = Get-ItemProperty $_.PSPath
        $props.PSObject.Properties | Where-Object { $_.Name -notlike 'PS*' } | ForEach-Object {
            "{0} = {1}" -f $_.Name, $_.Value
        }
    }

"`n=== WSC providers ==="
Get-ChildItem 'HKLM:\SOFTWARE\Microsoft\Security Center\Provider\Av' |
    ForEach-Object {
        "[$($_.PSChildName)]"
        $props = Get-ItemProperty $_.PSPath
        $props.PSObject.Properties | Where-Object { $_.Name -notlike 'PS*' } | ForEach-Object {
            "{0} = {1}" -f $_.Name, $_.Value
        }
    }

"`n=== Defender processes ==="
Get-Process MsMpEng,SecHealthUI,SecurityHealthSystray,MpCmdRun -ErrorAction SilentlyContinue |
    Select-Object Id, ProcessName, Path | Format-Table -AutoSize

"`n=== Service ACLs ==="
foreach ($s in @('WinDefend','WdFilter','WdNisDrv','WdNisSvc')) {
    $sc = "HKLM:\SYSTEM\CurrentControlSet\Services\$s"
    if (Test-Path $sc) {
        $acl = Get-Acl $sc
        "{0}: owner={1} sddl={2}" -f $s, $acl.Owner, $acl.Sddl
    }
}
