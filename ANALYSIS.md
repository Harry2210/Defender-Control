# Reverse-engineering analysis: Sordum Defender Control v2.1

This document records the analysis that led to the C# rebuild. It covers the
target, the REA methodology, the recovered behavior, the rebuild architecture,
and the differences between the original and the new implementation.

The original is a dual-use tool. It was analyzed statically first, and the
dynamic work used a manifest-patched copy at medium integrity. The original
Defender-disabling binary was never executed directly on the live host.

---

## 1. Target identification

| Property | Value |
|---|---|
| File | `dControl.exe` |
| Size | 457,984 bytes |
| SHA-256 | `1EF6C1A4DFDC39B63BFE650CA81AB89510DE6C0D3D7C608AC5BE80033E559326` |
| Version | 2.1.0.0 |
| Company | `www.sordum.org` |
| Description | `dControl v2.1` |
| PE | PE32, machine `0x014C`, GUI subsystem, unsigned |
| Packer | UPX (`UPX!` marker) |
| Runtime | AutoIt v3 compiled script |
| Manifest | `requestedExecutionLevel level="requireAdministrator"` |
| Companion files | `dControl.ini` (87,896 bytes, UTF-16LE BOM), `ReadMe.txt`, `Defender_Settings.vbs` |

Unpacking with the UPX 3.91 binary bundled with AutoIt produced:

| Property | Value |
|---|---|
| File | `dControl_unpacked.exe` |
| Size | 798,464 bytes |
| SHA-256 | `F9756D2EBF3D768A52E5BC210C5403747EE9F220A716044B30BBF91D8AF4A67C` |

The unpacked file is still an AutoIt interpreter plus compiled script; it is not
a normal C/C++ program with a readable `SCRIPT` resource. The newer UPX
versions available in the analysis environment did not produce a clean unpack;
the AutoIt-bundled 3.91 build did.

### ReadMe changelog

The relevant entries from `ReadMe.txt`:

- **v2.1 (1 March 2022):** "Different blocking method", code improvements.
- **v2.0 (13 September 2021):** removed cmd parameter support because Defender
  Control was being used inside malware; fixed Windows 11 and "Error occurs when
  turning off Windows Defender".
- **v1.9:** added the exclusions-list feature.
- **v1.7:** fixed Tamper Protection handling and added `/q` status exit codes.
- **v1.4:** added language support.

This explains two design constraints in the rebuild:

1. No command-line enable/disable.
2. A blocking method that does not rely only on stopping the service.

---

## 2. REA methodology

### 2.1 Static triage

The first pass read the PE headers, version resource, manifest, overlay, and
companion files without running the program. The manifest's
`requireAdministrator` request, the UPX marker, and the AutoIt runtime were
identified here. The INI was parsed independently because it defines the UI
strings, settings, and service list.

### 2.2 Unpacking

UPX 3.91 unpacked the original to 798,464 bytes. The unpacked hash was recorded
so later analysis could refer to a stable artifact. The unpacked program still
contains the AutoIt interpreter and a compressed/obfuscated script payload.

### 2.3 Safe dynamic observation

To observe the AutoIt runtime without granting the original binary the ability
to change Defender, a copy was patched from `requireAdministrator` to
`asInvoker` and started at medium integrity. The process was then dumped from
private memory. The dump was processed offline to recover the AutoIt string
table.

This produced **921 unique strings**. The table, the original INI, and the
ReadMe were enough to reconstruct the workflow without a full token-stream
decompiler. The dump and string-table artifact were temporary analysis files
and are not part of this repository.

### 2.4 Behavior reconstruction

The following evidence was combined:

- recovered strings for registry paths, service names, executable names,
  PowerShell commands, UI text, and URLs;
- the 51-section `dControl.ini` (49 `[Language_*]` sections plus `[Main]` and
  `[Service_List]`);
- the original UI layout and menu order;
- controlled tests of the rebuilt implementation against the live host;
- Windows service, registry, WMI, and event-log observations.

The behavior below is therefore reconstructed from strings and observed
effects, not from a complete source-level decompilation.

### 2.5 What was not completed

A full AutoIt token-stream decompilation was not produced. The script uses
renamed identifiers, an `#OnAutoItStartRegister` entry point, and no contiguous
token stream that the available tools could recover reliably. The analysis
stopped at the string-table and behavior level because that was sufficient to
rebuild the observable feature set.

---

## 3. Original behavior

### 3.1 State model

The UI has four visible states, matching four `/q` exit codes:

| State | UI string key | `/q` exit code |
|---|---|---|
| Running | `02` | 0 |
| Turned off | `03` | 1 |
| Cannot be started | `04` | 2 |
| Service not found | `05` | 3 |
| Unknown | fallback | 4 |

The status is not a single service query. The original checks the `WinDefend`
service plus Defender policy/local flags and real-time protection. That is why a
host can have `WinDefend` running while the tool still reports Defender as
turned off.

### 3.2 Service list

The original `[Service_List]` is:

```ini
[Service_List]
WinDefend=2,4
WdFilter=0,4
WdNisDrv=3,4
WdNisSvc=3,4
```

The first number is the original start type, the second is the disabled start
type:

- `WinDefend`: Automatic -> Disabled
- `WdFilter`: Boot -> Disabled
- `WdNisDrv`: Manual -> Disabled
- `WdNisSvc`: Manual -> Disabled

This is the service set the original tries to toggle. On current Windows,
Defender protects the corresponding service keys, so the rebuild keeps the same
list but treats the writes as best-effort.

### 3.3 Disable workflow

The recovered strings and observed behavior point to this sequence:

1. Check administrator rights.
2. Check Tamper Protection. If on, ask the user to turn it off and open
   Windows Security.
3. Write Defender policy values under
   `HKLM\SOFTWARE\Policies\Microsoft\Windows Defender`:
   `DisableAntiSpyware`, `DisableAntiVirus`, the `Real-Time Protection` values,
   and the `Spynet` values.
4. Write the corresponding local values under
   `HKLM\SOFTWARE\Microsoft\Windows Defender`.
5. Use Image File Execution Options to redirect Defender UI processes to
   `C:\Windows\System32\systray.exe`. The v2.1 "different blocking method" is
   consistent with this IFEO approach.
6. Try to disable and stop the four services from `[Service_List]`.
7. Disable Security & Maintenance notifications and stop the security tray
   process if configured.
8. Call `Set-MpPreference -DisableRealtimeMonitoring $true`.
9. Re-read status.

### 3.4 Enable workflow

The inverse sequence is:

1. Restore the saved values and remove policy values.
2. Restore or remove the IFEO `Debugger` values.
3. Restore service start types and start `WinDefend`.
4. Restore notifications and the security tray.
5. Run `MpCmdRun.exe -wdenable`.
6. Call `Set-MpPreference -DisableRealtimeMonitoring $false`.
7. Re-read status.

The original does not appear to keep a full XML safety backup. The rebuild adds
one because the original workflow writes many values and modern Windows may
reject some of them.

### 3.5 IFEO targets

The recovered names and the tested behavior cover:

- `MpCmdRun.exe`
- `MSASCui.exe`
- `MSASCuiL.exe`
- `SecHealthUI.exe`
- `SecurityHealthSystray.exe`

The rebuild writes a `Debugger` value pointing at
`C:\Windows\System32\systray.exe`. On the test host, Windows blocks the
`MpCmdRun.exe` write but permits the four UI executables. The block is a
best-effort compatibility measure, not a kernel-level disable.

### 3.6 UI and settings

The INI has 49 language sections and the original UI keys `01`–`24`. The menu
order observed in the original is:

```text
Disable / Enable
Defender Settings
Open Security Center
Add to Exclusions
Hide Window on Startup
Hide When Minimized
Manage Settings Shortcut
Language
Refresh
Command Line Info
View Log
Donate
Contact
HomePage
About
Show
Exit
```

The rebuild follows this structure, with a few rebuild-only additions such as
the explicit log viewer and the safety options.

### 3.7 Tray, single instance, and shortcut

The original is a portable tray application:

- hide on startup or when minimized;
- restore from the tray;
- a single instance that activates the existing window;
- an optional Start Menu shortcut for the settings file;
- `/hide` for a tray-only start.

The rebuild implements the same behavior with a named mutex and a broadcast
window message.

---

## 4. Rebuild architecture

### 4.1 Stack

| Layer | Choice |
|---|---|
| Language | C# 5 |
| UI | WinForms, no designer files |
| Runtime | .NET Framework 4.8 |
| Compiler | `csc.exe` from the framework |
| Packaging | Portable folder; no installer, no service, no driver |
| Tests | PowerShell 5.1 + a C# test harness |

C# 5 was chosen because the test host has no .NET SDK. The source uses only
APIs available in .NET Framework 4.x.

### 4.2 Core classes

| Class | Responsibility |
|---|---|
| `Program` | CLI parsing, logging, single-instance mutex, help, self-test entry. |
| `MainForm` | Layout, shield, status labels, menus, tray, timer, window messages. |
| `MainForm.Actions` | Confirmation, tamper prompt, worker thread, language changes, exclusion link. |
| `AppSettings` | `[Main]` and `[Service_List]` values; rebuild-only safety options. |
| `IniDocument` | UTF-16/UTF-8 detection, BOM preservation, quote-aware values. |
| `LanguageManager` | `Language_*` sections, `Auto` culture matching, English fallback. |
| `ServiceControl` | SCM query, start, stop, change start type; maps errors. |
| `RegistryUtil` | Registry read/write/delete, 32/64 views, empty-key cleanup. |
| `TrustedInstaller` | SYSTEM/TrustedInstaller impersonation and child-process helper. |
| `BackupManager` | XML schema, capture, save, load, archive. |
| `DefenderStatus` | State enum, UI string key, `/q` exit code. |
| `DefenderManager` | Status, policy values, PowerShell, exclusions, `MpCmdRun`. |
| `SelfTest` | Non-destructive checks for the CLI. |
| `ShortcutManager` | `.lnk` creation through `WScript.Shell`. |
| `UiTheme` | Shield bitmap and tray icon rendering. |

### 4.3 Disable flow in the rebuild

```text
ActionClick
  -> confirm
  -> HandleTamperProtection
  -> RunOperation(false)
     -> DefenderManager.Disable
        -> BackupManager.CreateIfMissing
        -> TrustedInstaller.Run(ApplyDisableRegistry)
        -> ApplyIfeo(true)          // child cmd under TrustedInstaller token
        -> DisableServices          // best-effort
        -> SetSecurityNotifications
        -> StopSecurityHealthSystray
        -> Set-MpPreference -DisableRealtimeMonitoring $true
        -> RefreshPolicy
        -> GetStatus
```

The worker never blocks the UI thread. The form shows a marquee progress bar and
a "Please Wait ..." label, then refreshes status on completion.

### 4.4 Enable flow in the rebuild

```text
ActionClick
  -> RunOperation(true)
     -> DefenderManager.Enable
        -> BackupManager.Load
        -> TrustedInstaller.Run(ApplyEnableRegistry)
        -> RestoreIfeo(backup)      // exact Debugger values
        -> EnableServices
        -> SetSecurityNotifications
        -> StartSecurityHealthSystray
        -> MpCmdRun.exe -wdenable
        -> Set-MpPreference -DisableRealtimeMonitoring $false
        -> RefreshPolicy
        -> GetStatus
        -> BackupManager.Archive when every captured value is restored
```

### 4.5 Safety design

The rebuild adds three safeguards the original does not document:

1. **Confirmation before disable.** Default button is **No**.
2. **XML safety backup before the first write.** The backup is used for exact
   restore rather than guessing Microsoft defaults.
3. **Step-by-step log.** Every registry, service, IFEO, and PowerShell result is
   written to `DefenderControl.log`.

The restore checks the current state before writing. A value that already
matches the captured state is reported as already restored and is not rewritten;
on current Windows that avoids pointless writes to protected Defender keys. The
backup is archived only when Defender is running and every captured registry and
IFEO value was restored or already matched. If a write is denied and the value
still differs, the active backup stays in place for a retry.

The IFEO restore is intentionally precise:

- a captured `Debugger` value is restored;
- a value that did not exist is deleted;
- an IFEO key that becomes empty is removed;
- a pre-existing `Debugger` value is never deleted just because the tool ran.

### 4.6 Privileged token design

The registry and service operations are attempted under TrustedInstaller first.
The token is opened while impersonating SYSTEM because the TrustedInstaller
token DACL does not grant access to an ordinary elevated administrator. If that
fails, the code falls back to the SYSTEM token from `winlogon.exe`.

The IFEO helper uses a child `cmd.exe` with a primary TrustedInstaller token.
This was necessary because Defender's filter distinguishes a child process token
from an in-process impersonation token. The helper is run outside the
impersonation block.

---

## 5. Comparison: original vs rebuild

| Feature | Original v2.1 | Rebuild |
|---|---|---|
| Runtime | AutoIt v3 compiled | C# 5 / WinForms |
| Packer | UPX | None |
| Admin manifest | `requireAdministrator` | `requireAdministrator` |
| UI | Original shield and menu | Recreated layout and menu |
| Languages | 49 `[Language_*]` sections | Same INI, same sections |
| Status | Four states, `/q` codes | Same state model and codes |
| Disable method | Policy, local flags, IFEO, services, PowerShell | Same approach, best-effort |
| Enable method | Restore values, `MpCmdRun`, PowerShell | Same, plus XML backup |
| Safety backup | Not documented | `DefenderControl.backup.xml` |
| Confirmation | Not documented | Yes, default No |
| Logging | Not documented | Yes, per-step |
| Tamper Protection | Prompt and manual step | Prompt, WMI/registry check, opens settings |
| Exclusions | Menu action | Menu and link, PowerShell + registry fallback |
| Tray / single instance | Yes | Yes |
| Command-line disable | Removed in v2.0 | Intentionally absent |
| `/q` | Yes | Yes |
| `/hide` | Yes | Yes |
| `/help` | Not documented | Yes |
| `/selftest` | No | Yes, non-destructive |

### Deliberate differences

- The rebuild does not include the original icon artwork; it draws a shield
  bitmap and tray icon at runtime.
- The rebuild adds a log viewer and a self-test that the original does not have.
- The rebuild adds `ConfirmDisable`, `HideSecurityTray`, and
  `DisableSecurityNotifications` settings. They default to the safe behavior and
  are written to `[Main]` on first save.
- The rebuild keeps the original INI file format so existing language sections
  continue to work.

---

## 6. Verification summary

| Check | Result |
|---|---|
| `build.ps1 -Tests` | Pass |
| `/selftest` | All checks pass |
| Disable -> `/q` 1 -> Enable -> `/q` 0 | Pass |
| Policy values set/removed | Pass |
| IFEO UI blocks set/removed | Pass |
| IFEO exact restore (synthetic key) | Pass, `COMPLETE=True` |
| Restore planning (`restoreplan`: write/delete/skip) | Pass, `COMPLETE=True` |
| Exclusion add/remove | Pass |
| `/help`, `/hide`, normal start | Pass |
| German UI strings | Pass |
| INI language persistence | Pass |
| Backup XML round-trip | Pass |
| Backup archived after enable | Pass |
| No active backup after enable | Pass |
| Host baseline restore | Pass, with documented service-key limitation |

The full end-to-end transcript is in `tests/disable-enable-results.txt`.
The command-line and exclusion results are in their corresponding
`tests/*-results.txt` files. The verified language check is the INI plus
UIAutomation text inspection described in the README.

### Host baseline used for testing

```text
WinDefend       Running / Automatic
WdFilter        Running / Manual (Boot could not be restored)
WdNisDrv        Stopped / Manual
WdNisSvc        Stopped / Manual
DisableAntiSpyware=0
DisableAntiVirus=0
DisableRealtimeMonitoring=1
TamperProtection=4
Policy values   none
IFEO Debugger   none
WMI             AntivirusEnabled=True, RealTimeProtectionEnabled=False,
                IsTamperProtected=False
```

`tests/RestoreBaseline.ps1` restores this state after a test. It sets
real-time protection off, removes only the policy and IFEO values this tool
writes, restores local flags where permitted, and prints the final state.

---

## 7. Modern Windows findings

### 7.1 Service keys are protected

The `WinDefend` service SDDL gives Administrators and SYSTEM only query, start,
and read access; the service SIDs have full control. Even a SYSTEM scheduled
task and a TrustedInstaller child process receive `Access is denied` when
writing `HKLM\SYSTEM\CurrentControlSet\Services\WinDefend`.

The same is true for `WdFilter`, `WdNisDrv`, and `WdNisSvc`. The rebuild logs
the failure and continues with policy, RTP, and IFEO changes. The effective
state is still reported correctly because the status model checks the policy and
RTP flags, not only the service state.

### 7.2 WdFilter start type

The test host's `WdFilter` start type was Boot before the first disable cycle.
After the cycle it was Manual. The write to restore Boot was denied by the same
protection. The driver remained running and the RTP-off baseline was restored.
This is recorded as a known limitation, not hidden as a success.

### 7.3 IFEO protection

`MpCmdRun.exe` is protected against the IFEO `Debugger` write. The four UI
executables are not. The rebuild reports the denial for `MpCmdRun.exe` and
continues. This matches the original v2.1 "different blocking method" intent
without claiming a kernel-level block.

### 7.4 Tamper Protection

Tamper Protection is checked through WMI
(`MSFT_MpComputerStatus.IsTamperProtected`) and the
`HKLM\SOFTWARE\Microsoft\Windows Defender\Features\TamperProtection` value. If
it is on, the rebuild does not attempt a silent bypass. It asks the user to turn
it off and opens Windows Security. The registry write is best-effort and is
reported honestly if Windows blocks it.

### 7.5 PowerShell and WMI

`Set-MpPreference` and `Add-MpPreference` work on the test host when Defender is
running. They fail with `0x800106ba` when the Defender platform is in a state
where the cmdlets cannot reach it. The rebuild logs the exit code and output
instead of assuming success. `RunPowerShell` sets
`$ProgressPreference = 'SilentlyContinue'` so the log is not filled with CLIXML
progress records.

---

## 8. Limitations and future work

1. **No full AutoIt decompilation.** The behavior is reconstructed, not
   source-identical. A full token-stream decompiler would require more time and
   a different toolchain.
2. **Service writes are best-effort.** A future version could use an offline
   registry edit or a Windows recovery environment workflow, but that is outside
   a portable GUI tool's safe scope.
3. **`/q` codes 2–4 are not dynamically simulated.** The mapping is covered by
   the self-test. Simulating a missing service or a start-pending state safely
   would require a disposable VM.
4. **Language coverage is limited to the original INI.** The rebuild does not
   add new strings to all 49 sections; untranslated keys fall back to English.
5. **The original icon is not reproduced.** The rebuild draws its own shield.
6. **No installer.** The tool is portable by design, matching the original.
7. **Enable always ends with real-time protection on.** The captured local
   `Disable*` flags are intentionally not restored because
   `Set-MpPreference -DisableRealtimeMonitoring $false` runs at the end of
   Enable. A host whose pre-disable baseline had RTP off must turn it off again
   after validating the enable.
8. **The active backup can remain by design.** When Windows denies a write and
   the current value still differs, the backup is retained for a retry instead
   of being archived. The result text lists the differing values.

---

## 9. Conclusion

The original Defender Control v2.1 is a UPX-packed AutoIt application that
combines Defender policy/local flags, IFEO blocking, service changes, and
PowerShell calls. Its central design idea is not a single "disable service"
operation; it is a layered state change with a status model that tolerates
partial success.

The rebuild preserves that layered design, the UI/state model, the INI language
format, the tray behavior, and the `/q` contract. It adds a safety backup,
confirmation, and detailed logging, and it documents where modern Windows
blocks the original approach. On the test host, the rebuild successfully moves
between the recorded running and turned-off states, restores its policy and
IFEO changes, archives the completed backup, and returns the expected `/q` exit
codes. The one recorded exception is the protected `WdFilter` start type, which
remained Manual.
