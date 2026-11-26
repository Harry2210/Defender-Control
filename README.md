# Defender Control

A portable Windows Defender management tool for Windows 10/11. Quickly disable or enable Windows Defender with a single click.

![Screenshot](docs/screenshot-main.png)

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

### Command Line

```
DefenderControl.exe /q       Query status (exit code: 0=running, 1=off, 2=cannot start)
DefenderControl.exe /hide    Start minimized to notification area
DefenderControl.exe /help    Show help
```

## Building from Source

```powershell
# Build the project
.\build.ps1

# Build with test harness
.\build.ps1 -Tests
```

Requires the .NET Framework 4.x C# compiler (`csc.exe`), which is included with Windows.

## Project Structure

```
├── src/
│   ├── Program.cs                      # Entry point, CLI parsing
│   ├── MainForm.cs                     # Main window UI
│   ├── MainForm.Actions.cs             # Button/menu action handlers
│   ├── AboutForm.cs                    # About dialog
│   └── Core/
│       ├── DefenderManager.cs          # Defender status detection
│       ├── DefenderManager.Disable.cs  # Disable logic (Group Policy, services, IFEO)
│       ├── DefenderManager.Enable.cs   # Enable logic (restore services, clear policies)
│       ├── GroupPolicyUtil.cs           # Local GPO Registry.pol manipulation
│       ├── TrustedInstaller.cs         # TrustedInstaller token elevation
│       ├── ServiceControl.cs           # Windows service management
│       ├── BackupManager.cs            # Service start-type backup/restore
│       ├── UiTheme.cs                  # Icons, colors, shield rendering
│       ├── AppSettings.cs              # INI-based settings
│       ├── LanguageManager.cs          # Multi-language support
│       └── ...
├── tests/                              # Test scripts
├── docs/                               # Documentation assets
├── app.png                             # Application icon (PNG)
├── icon_on.png                         # Defender running shield icon
├── icon_off.png                        # Defender disabled shield icon
├── app.ico                             # Compile-time PE icon
├── app.manifest                        # UAC manifest (requireAdministrator)
├── dControl.ini                        # Language strings and settings
└── build.ps1                           # Build script
```

## How It Works

1. **Elevates to TrustedInstaller** — Required to modify Defender's protected services
2. **Sets Group Policy** — Writes `DisableAntiSpyware` and `DisableAntiVirus` to `Registry.pol`
3. **Disables services** — Sets WinDefend, WdFilter, WdNisSvc, WdNisDrv start type to Disabled
4. **IFEO blocking** — Prevents `MpCmdRun.exe` from running while disabled
5. **Policy refresh** — Calls `RefreshPolicyEx` to apply changes immediately

After disabling, Windows Security shows *"Your Virus & threat protection is managed by your organization"*.

> **Note:** A reboot may be required after enabling for services to fully restart.

## Credits

Created by Harry. Inspired by [dControl](https://www.sordum.org/) by Sordum.

## License

This project is provided for educational and research purposes.
