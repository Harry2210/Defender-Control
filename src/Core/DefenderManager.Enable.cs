using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace DefenderControlRebuild.Core
{
    public static partial class DefenderManager
    {
        public static OperationResult Enable(AppSettings settings)
        {
            OperationResult r = new OperationResult();
            try
            {
                if (!TrustedInstaller.IsSystemToken())
                {
                    if (!IsAdmin())
                    {
                        r.Summary = "Administrator rights are required.";
                        r.Add("ABORT " + r.Summary);
                        return r;
                    }

                    OperationResult workerResult;
                    if (RunAsTrustedInstallerWorker(settings, true, out workerResult))
                        return workerResult;
                }

                r.Add("=== Enable Windows Defender ===");
                if (!IsAdmin())
                {
                    r.Summary = "Administrator rights are required.";
                    r.Add("ABORT " + r.Summary);
                    return r;
                }

                Privilege.EnableStandardSet();
                r.Add("Execution context: " + (TrustedInstaller.IsSystemToken() ? "TrustedInstaller primary token" : "Administrator (fallback)"));

                BackupData backup = null;
                try
                {
                    backup = BackupManager.Load(settings.BaseDir);
                }
                catch (Exception ex)
                {
                    r.Add("WARN existing backup is unreadable: " + ex.Message);
                }

                if (backup != null)
                    r.Add("Loaded safety backup: " + BackupManager.PathFor(settings.BaseDir));
                else
                    r.Add("No safety backup found; using Microsoft defaults and the INI service list.");

                if (TrustedInstaller.IsSystemToken())
                {
                    ApplyEnableRegistry(r, backup);
                }
                else
                {
                    string tiError;
                    bool tiOk = TrustedInstaller.Run(delegate
                    {
                        ApplyEnableRegistry(r, backup);
                    }, out tiError);

                    if (!tiOk)
                    {
                        r.Add("WARN TrustedInstaller context unavailable: " + tiError + " (falling back to admin)");
                        ApplyEnableRegistry(r, backup);
                    }
                    else
                    {
                        r.Add("Registry changes applied under the TrustedInstaller token.");
                    }
                }

                // Clear Defender entries from Local GPO Registry.pol and refresh policy immediately
                // so MpCmdRun.exe -wdenable is not blocked by Group Policy (0x800704ec).
                GroupPolicyUtil.ApplyDefenderPolicy(false, r);
                RefreshPolicy();

                RestoreIfeo(backup, r);

                EnableServices(settings, backup, r);
                StartWscService(r);
                SetSecurityNotifications(r, false, backup);
                StartSecurityHealthSystray(r, backup);

                ServiceInfo winDefAfterEnable = ServiceControl.Query("WinDefend");
                if (winDefAfterEnable.IsRunning)
                {
                    string mpOut;
                    if (RunMpCmdRunEnable(out mpOut))
                        r.Add("MpCmdRun.exe -wdenable succeeded.");
                    else
                        r.Add("WARN MpCmdRun.exe -wdenable: " + mpOut);

                    string psOut;
                    int psCode = RunPowerShell("Set-MpPreference -DisableRealtimeMonitoring $false", 30000, out psOut);
                    r.Add("Set-MpPreference enable exit=" + psCode + (psOut.Length > 0 ? ": " + psOut : string.Empty));
                }
                else
                {
                    r.Add("Skipped MpCmdRun -wdenable and Set-MpPreference because WinDefend is not running yet (reboot required to reload service Start types).");
                }

                RefreshPolicy();

                DefenderStatus st = GetStatus();
                r.Add("Post-check: " + st.StateName + " (" + st.Detail + ")");

                if (st.State == DefenderState.Running)
                {
                    r.Success = true;
                    r.Summary = "Windows Defender is running.";
                    if (st.RealTimeProtectionOff)
                        r.Summary += " Real-time protection is still reported off; a reboot or policy refresh may be required.";
                }
                else if (st.State == DefenderState.CannotStart)
                {
                    r.Success = false;
                    r.Summary = "Windows Defender settings and services have been restored, but a Windows restart is required to finish starting Defender.";
                }
                else
                {
                    r.Success = false;
                    r.Summary = "Windows Defender is still turned off. Check DefenderControl.log for details.";
                }

                if (r.Success && backup != null)
                {
                    // Check the final state, not just whether each individual write
                    // succeeded. PowerShell or a service refresh may have converged a
                    // value after the registry pass.
                    if (VerifyRestoreComplete(backup, r))
                    {
                        string archived;
                        if (BackupManager.Archive(settings.BaseDir, out archived))
                            r.Add("Backup archived: " + archived);
                    }
                    else
                    {
                        // Keep the captured values available for a retry. Windows may
                        // deny some writes on one run and allow them after a reboot.
                        r.Add("Safety backup kept at " + BackupManager.PathFor(settings.BaseDir) +
                            " because some values still differ; fix the warning and run Enable again.");
                    }
                }
                return r;
            }
            catch (Exception ex)
            {
                r.Success = false;
                r.Summary = "Enable failed: " + ex.Message;
                r.Add("EXCEPTION " + ex);
                Logger.Exception("DefenderManager.Enable", ex);
                return r;
            }
        }

        /// <summary>Returns false when any captured value could not be restored.</summary>
        private static bool ApplyEnableRegistry(OperationResult r, BackupData backup)
        {
            bool complete = true;
            if (backup != null && backup.Registry != null && backup.Registry.Count > 0)
            {
                foreach (RegBackup rb in backup.Registry)
                {
                    try
                    {
                        RegistryHive hive = BackupManager.ParseHive(rb.Hive);
                        RegistryView view = BackupManager.ParseView(rb.View);
                        RegistryValueKind kind = BackupManager.ParseKind(rb.Kind);
                        string error;
                        bool ok;

                        if (IsRealtimeProtectionOverride(rb))
                        {
                            r.Add("Enable keeps real-time protection on; captured " +
                                rb.Name + "=" + rb.Value + " is not restored.");
                            continue;
                        }

                        object current;
                        bool currentExists;
                        RegistryValueKind currentKind;
                        RegistryUtil.ReadValue(hive, view, rb.SubKey, rb.Name,
                            out current, out currentExists, out currentKind);

                        if (rb.Exists && rb.Value != null)
                        {
                            object value = RegistryUtil.StringToValue(rb.Value, kind);
                            if (currentExists && current != null &&
                                string.Equals(RegistryUtil.ValueToString(current, currentKind), rb.Value,
                                    StringComparison.Ordinal))
                            {
                                // Avoid a protected write that would change nothing.
                                r.Add("Already restored " + rb.SubKey + "\\" + rb.Name + "=" + rb.Value);
                                continue;
                            }

                            ok = RegistryUtil.WriteValue(hive, view, rb.SubKey, rb.Name, value, kind, out error);
                            r.Add((ok ? "Restored " : "WARN restore ") + rb.SubKey + "\\" + rb.Name + "=" + rb.Value);
                        }
                        else
                        {
                            if (!currentExists)
                            {
                                r.Add("Already absent " + rb.SubKey + "\\" + rb.Name);
                                continue;
                            }

                            ok = RegistryUtil.DeleteValue(hive, view, rb.SubKey, rb.Name, out error);
                            r.Add((ok ? "Removed " : "WARN remove ") + rb.SubKey + "\\" + rb.Name);
                        }

                        if (!ok)
                        {
                            complete = false;
                            r.Add("WARN registry detail: " + error);
                        }
                    }
                    catch (Exception ex)
                    {
                        complete = false;
                        r.Add("WARN restoring " + rb.SubKey + "\\" + rb.Name + ": " + ex.Message);
                    }
                }
            }
            else
            {
                foreach (RegSpec spec in DisableSpecs)
                {
                    if (spec.SkipOnEnableWithoutBackup)
                    {
                        r.Add("Skip (no backup): " + ShortName(spec));
                        continue;
                    }

                    string error;
                    bool ok;
                    if (spec.EnableValue == null)
                    {
                        ok = RegistryUtil.DeleteValue(spec.Hive, spec.View, spec.SubKey, spec.Name, out error);
                        r.Add((ok ? "Removed " : "WARN remove ") + ShortName(spec));
                    }
                    else
                    {
                        ok = RegistryUtil.WriteValue(spec.Hive, spec.View, spec.SubKey, spec.Name,
                            spec.EnableValue, RegistryValueKind.DWord, out error);
                        r.Add((ok ? "Set " : "WARN set ") + ShortName(spec) + " = " + spec.EnableValue);
                    }
                    if (!ok)
                    {
                        complete = false;
                        r.Add("WARN registry detail: " + error);
                    }
                }

                foreach (RegSpec spec in LegacyPolicyCleanupSpecs)
                {
                    string error;
                    RegistryUtil.DeleteValue(spec.Hive, spec.View, spec.SubKey, spec.Name, out error);
                }
            }

            // Remove policy subkeys we may have created, but only when they are empty.
            string[] policyKeys = { PolicyRtp, PolicySpynet, PolicyRoot };
            foreach (string sub in policyKeys)
            {
                if (RegistryUtil.DeleteKeyIfEmpty(RegistryHive.LocalMachine, RegistryView.Registry64, sub))
                    r.Add("Removed empty policy key: " + sub);
            }

            return complete;
        }

        /// <summary>
        /// Restores the exact IFEO Debugger values captured before disable. If an
        /// older backup has no IFEO section, remove only the value this tool wrote.
        /// </summary>
        /// <summary>
        /// The Enable action always turns real-time protection on. The captured
        /// pre-disable "Disable*" flags under the local Real-Time Protection key
        /// are therefore intentionally not restored; our enable would immediately
        /// undo them again through Set-MpPreference.
        /// </summary>
        private static bool IsRealtimeProtectionOverride(RegBackup rb)
        {
            return string.Equals(rb.Hive, "LocalMachine", StringComparison.OrdinalIgnoreCase)
                && string.Equals(rb.SubKey,
                    @"SOFTWARE\Microsoft\Windows Defender\Real-Time Protection",
                    StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrEmpty(rb.Name)
                && rb.Name.StartsWith("Disable", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Compares the current registry and IFEO state with the captured backup.
        /// Used to decide whether the safety backup can be archived.
        /// </summary>
        private static bool VerifyRestoreComplete(BackupData backup, OperationResult r)
        {
            bool complete = true;

            if (backup.Registry != null)
            {
                foreach (RegBackup rb in backup.Registry)
                {
                    try
                    {
                        if (IsRealtimeProtectionOverride(rb))
                        {
                            Logger.Log("VerifyRestoreComplete: ignoring " + rb.SubKey + "\\" +
                                rb.Name + " because Enable turns real-time protection on.");
                            continue;
                        }

                        RegistryHive hive = BackupManager.ParseHive(rb.Hive);
                        RegistryView view = BackupManager.ParseView(rb.View);
                        object value;
                        bool exists;
                        RegistryValueKind kind;
                        RegistryUtil.ReadValue(hive, view, rb.SubKey, rb.Name,
                            out value, out exists, out kind);

                        bool matches;
                        if (rb.Exists && rb.Value != null)
                        {
                            matches = exists && value != null &&
                                string.Equals(RegistryUtil.ValueToString(value, kind), rb.Value,
                                    StringComparison.Ordinal);
                        }
                        else
                        {
                            matches = !exists;
                        }

                        if (!matches)
                        {
                            complete = false;
                            r.Add("Not restored yet: " + rb.SubKey + "\\" + rb.Name +
                                " expected " + (rb.Exists ? rb.Value : "<absent>") +
                                " current " + (exists ? RegistryUtil.ValueToString(value, kind) : "<absent>"));
                        }
                    }
                    catch (Exception ex)
                    {
                        complete = false;
                        r.Add("Not verified: " + rb.SubKey + "\\" + rb.Name + ": " + ex.Message);
                    }
                }
            }

            if (backup.Ifeo != null)
            {
                foreach (IfeoBackup ib in backup.Ifeo)
                {
                    if (ib == null || string.IsNullOrEmpty(ib.Exe))
                        continue;

                    bool is32 = string.Equals(ib.View, "Registry32", StringComparison.OrdinalIgnoreCase);
                    RegistryView view = is32 ? RegistryView.Registry32 : RegistryView.Registry64;
                    string current = RegistryUtil.ReadString(RegistryHive.LocalMachine, view,
                        IfeoBase + ib.Exe, "Debugger", null);

                    bool matches;
                    if (ib.Exists && !string.IsNullOrEmpty(ib.Debugger))
                        matches = string.Equals(current, ib.Debugger, StringComparison.OrdinalIgnoreCase);
                    else
                        matches = current == null;

                    if (!matches)
                    {
                        complete = false;
                        r.Add("Not restored yet: IFEO " + ib.Exe + " [" + ib.View + "] expected " +
                            (ib.Exists && !string.IsNullOrEmpty(ib.Debugger) ? ib.Debugger : "<absent>") +
                            " current " + (current ?? "<absent>"));
                    }
                }
            }

            return complete;
        }

        private static bool RestoreIfeo(BackupData backup, OperationResult r)
        {
            if (backup == null || backup.Ifeo == null || backup.Ifeo.Count == 0)
            {
                r.Add("No IFEO backup entries; removing only Defender Control's Debugger values.");
                UnblockMpCmdRun(r);
                return true;
            }

            bool isTI = TrustedInstaller.IsSystemToken();
            bool complete = true;

            if (isTI)
            {
                // Direct registry path — already running with TI primary token.
                foreach (IfeoBackup ib in backup.Ifeo)
                {
                    if (ib == null || string.IsNullOrEmpty(ib.Exe))
                        continue;

                    bool is32 = string.Equals(ib.View, "Registry32", StringComparison.OrdinalIgnoreCase);
                    RegistryView view = is32 ? RegistryView.Registry32 : RegistryView.Registry64;
                    string subKey = IfeoBase + ib.Exe;

                    string currentDebugger = RegistryUtil.ReadString(
                        RegistryHive.LocalMachine, view, subKey, "Debugger", null);

                    if (ib.Exists && !string.IsNullOrEmpty(ib.Debugger))
                    {
                        if (string.Equals(currentDebugger, ib.Debugger, StringComparison.OrdinalIgnoreCase))
                        {
                            r.Add("IFEO already restored: " + ib.Exe + " [" + ib.View + "]");
                            continue;
                        }
                        string wrErr;
                        if (RegistryUtil.WriteValue(RegistryHive.LocalMachine, view,
                                subKey, "Debugger", ib.Debugger,
                                RegistryValueKind.String, out wrErr))
                        {
                            r.Add("IFEO restored: " + ib.Exe + " [" + ib.View + "]");
                        }
                        else
                        {
                            complete = false;
                            r.Add("WARN IFEO restore failed: " + ib.Exe + " [" + ib.View + "] (" + wrErr + ")");
                        }
                    }
                    else
                    {
                        if (currentDebugger == null)
                        {
                            r.Add("IFEO already absent: " + ib.Exe + " [" + ib.View + "]");
                            continue;
                        }
                        string delErr;
                        if (RegistryUtil.DeleteValue(RegistryHive.LocalMachine, view,
                                subKey, "Debugger", out delErr))
                        {
                            r.Add("IFEO restored (removed): " + ib.Exe + " [" + ib.View + "]");
                        }
                        else
                        {
                            complete = false;
                            r.Add("WARN IFEO restore delete failed: " + ib.Exe + " [" + ib.View + "] (" + delErr + ")");
                        }
                    }
                }

                RemoveEmptyIfeoKeys(r);
                return complete;
            }

            // Non-TI path: spawn cmd.exe via RunCommandAsTrustedInstaller.
            StringBuilder commands = new StringBuilder();
            foreach (IfeoBackup ib in backup.Ifeo)
            {
                if (ib == null || string.IsNullOrEmpty(ib.Exe))
                    continue;

                string key = @"HKLM\" + IfeoBase + ib.Exe;
                bool is32 = string.Equals(ib.View, "Registry32", StringComparison.OrdinalIgnoreCase);
                string regView = is32 ? " /reg:32" : " /reg:64";
                RegistryView view = is32 ? RegistryView.Registry32 : RegistryView.Registry64;

                string currentDebugger = RegistryUtil.ReadString(RegistryHive.LocalMachine, view,
                    IfeoBase + ib.Exe, "Debugger", null);

                // Avoid a protected write that would change nothing.
                if (ib.Exists && !string.IsNullOrEmpty(ib.Debugger))
                {
                    if (string.Equals(currentDebugger, ib.Debugger, StringComparison.OrdinalIgnoreCase))
                    {
                        r.Add("IFEO already restored: " + ib.Exe + " [" + ib.View + "]");
                        continue;
                    }
                }
                else if (currentDebugger == null)
                {
                    r.Add("IFEO already absent: " + ib.Exe + " [" + ib.View + "]");
                    continue;
                }

                // Avoid parentheses here: this text is emitted inside a cmd.exe
                // parenthesized block, where an unquoted ')' would close the block.
                commands.AppendLine("echo === " + ib.Exe + " [" + ib.View + "] ===");
                if (ib.Exists && !string.IsNullOrEmpty(ib.Debugger))
                {
                    string data = ib.Debugger.Replace("\"", "\\\"");
                    commands.AppendLine("reg add \"" + key + "\" /v Debugger /t REG_SZ /d \"" +
                        data + "\" /f" + regView);
                }
                else
                {
                    commands.AppendLine("reg delete \"" + key + "\" /v Debugger /f" + regView);
                }
            }

            if (commands.Length == 0)
            {
                r.Add("IFEO backup contained no usable entries.");
                return true;
            }

            int exitCode;
            string output;
            string error;
            bool ok = TrustedInstaller.RunCommandAsTrustedInstaller(
                commands.ToString(), out exitCode, out output, out error);

            Logger.Log("IFEO restore helper ok=" + ok + " exit=" + exitCode +
                " outputLen=" + (output == null ? 0 : output.Length) + " error=" + error);
            if (!string.IsNullOrEmpty(output))
                Logger.Log("IFEO restore raw output: " +
                    output.Replace("\r", "\\r").Replace("\n", "\\n"));

            if (!ok)
            {
                r.Add("WARN IFEO restore helper: " + error);
                return false;
            }

            string current = null;
            foreach (string raw in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = raw.Trim();
                if (line.StartsWith("===", StringComparison.Ordinal))
                {
                    current = line.Trim('=', ' ');
                    continue;
                }
                if (line.IndexOf("completed successfully", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    r.Add("IFEO restored: " + (current ?? "?"));
                }
                else if (line.IndexOf("unable to find", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    r.Add("IFEO already absent: " + (current ?? "?"));
                }
                else if (line.IndexOf("Access is denied", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    complete = false;
                    r.Add("WARN IFEO restore denied: " + (current ?? "?") +
                        " (protected by Windows Defender)");
                }
            }

            RemoveEmptyIfeoKeys(r);
            return complete;
        }

        private static void EnableServices(AppSettings settings, BackupData backup, OperationResult r)
        {
            List<KeyValuePair<string, uint>> targets = new List<KeyValuePair<string, uint>>();
            foreach (ServiceSetting ss in settings.Services)
            {
                uint target = (uint)ss.OriginalStart;
                if (backup != null && backup.Services != null)
                {
                    foreach (ServiceBackup sb in backup.Services)
                    {
                        if (string.Equals(sb.Name, ss.Name, StringComparison.OrdinalIgnoreCase))
                        {
                            target = sb.StartType;
                            break;
                        }
                    }
                }
                targets.Add(new KeyValuePair<string, uint>(ss.Name, target));
            }
            SetServiceStartTypes(targets, r);

            // Start WdFilter before WinDefend so WinDefend does not hang in InitTPState
            // waiting on the minifilter when Defender was previously unloaded.
            ServiceInfo wdFilterInfo = ServiceControl.Query("WdFilter");
            if (wdFilterInfo.Exists && !wdFilterInfo.IsRunning)
            {
                string fltErr;
                if (ServiceControl.Start("WdFilter", 15000, out fltErr))
                    r.Add("Started WdFilter.");
                else
                    r.Add("WARN start WdFilter: " + fltErr);
            }

            string err;
            if (ServiceControl.Start("WinDefend", 30000, out err))
                r.Add("Started WinDefend.");
            else
                r.Add("WARN start WinDefend: " + err);

            if (backup != null && backup.Services != null)
            {
                foreach (ServiceBackup sb in backup.Services)
                {
                    if (!sb.WasRunning)
                        continue;
                    if (string.Equals(sb.Name, "WinDefend", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (string.Equals(sb.Name, "WdFilter", StringComparison.OrdinalIgnoreCase))
                        continue; // boot driver cannot be started at runtime

                    string startError;
                    if (ServiceControl.Start(sb.Name, 20000, out startError))
                        r.Add("Started " + sb.Name + " (was running before disable).");
                    else
                        r.Add("WARN start " + sb.Name + ": " + startError);
                }
            }
        }

        private static void StartSecurityHealthSystray(OperationResult r, BackupData backup)
        {
            if (backup == null || !backup.SecurityHealthSystrayRunning)
            {
                r.Add("SecurityHealthSystray was not running before disable; not starting it.");
                return;
            }

            try
            {
                if (Process.GetProcessesByName("SecurityHealthSystray").Length > 0)
                {
                    r.Add("SecurityHealthSystray is already running.");
                    return;
                }
            }
            catch { }

            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                "SecurityHealthSystray.exe");
            if (!File.Exists(path))
            {
                r.Add("WARN SecurityHealthSystray.exe not found at " + path);
                return;
            }

            try
            {
                Process.Start(path);
                r.Add("Started SecurityHealthSystray.");
            }
            catch (Exception ex)
            {
                r.Add("WARN starting SecurityHealthSystray: " + ex.Message);
            }
        }
    }
}
