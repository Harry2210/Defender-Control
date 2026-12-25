# Defender Control

A portable Windows Defender management tool for Windows 10/11. Quickly disable or enable Windows Defender with a single click.


## Features

- **One-click disable/enable** — Disables Windows Defender via Group Policy, services, and IFEO in one operation
- **Portable** — Single EXE, no installation required. Icons and settings are embedded
- **Status monitoring** — Real-time status display with auto-refresh
- **System tray** — Minimize to tray for background monitoring
- **Multi-language** — Supports 30+ languages via `dControl.ini`
- **Exclusion helper** — Quick link to add Defender exclusions
- **Tamper Protection awareness** — Warns when Tamper Protection is enabled

## Requirements

- Windows 10/11
- .NET Framework 4.x (pre-installed on Windows 10/11)
- Administrator privileges

## Usage

1. Download `DefenderControl.exe` from [Releases](https://github.com/Harry2210/Defender-Control/releases)
2. Right-click → Run as Administrator
3. Click **Disable Windows Defender** or **Enable Windows Defender**

## How It Works

1. **Elevates to TrustedInstaller** — Required to modify Defender's protected services
2. **Sets Group Policy** — Writes `DisableAntiSpyware` and `DisableAntiVirus` to `Registry.pol`
3. **Disables services** — Sets WinDefend, WdFilter, WdNisSvc, WdNisDrv start type to Disabled
4. **IFEO blocking** — Prevents `MpCmdRun.exe` from running while disabled
5. **Policy refresh** — Calls `RefreshPolicyEx` to apply changes immediately

After disabling, Windows Security shows *"Your Virus & threat protection is managed by your organization"*.

> **Note:** A reboot may be required after enabling for services to fully restart.

## Credits

Created by Harry. 

## License

This project is provided for educational and research purposes.
