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
        public static OperationResult Disable(AppSettings settings)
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
                    if (RunAsTrustedInstallerWorker(settings, false, out workerResult))
                        return workerResult;
                }

                r.Add("=== Disable Windows Defender ===");
                if (!IsAdmin())
                {
                    r.Summary = "Administrator rights are required.";
                    r.Add("ABORT " + r.Summary);
                    return r;
                }

                Privilege.EnableStandardSet();
                r.Add("Execution context: " + (TrustedInstaller.IsSystemToken() ? "TrustedInstaller primary token" : "Administrator (fallback)"));
                r.Add("Safety backup creation skipped (disabled by configuration).");

                string psOut;
                int psCode = RunPowerShell("Set-MpPreference -DisableRealtimeMonitoring $true", 30000, out psOut);
                r.Add("Set-MpPreference disable exit=" + psCode + (psOut.Length > 0 ? ": " + psOut : string.Empty));

                if (TrustedInstaller.IsSystemToken())
                {
                    ApplyDisableRegistry(r, true);
                }
                else
                {
                    string tiError;
                    bool tiOk = TrustedInstaller.Run(delegate
                    {
                        ApplyDisableRegistry(r, true);
                    }, out tiError);

                    if (!tiOk)
                    {
                        r.Add("WARN TrustedInstaller context unavailable: " + tiError + " (falling back to admin)");
                        ApplyDisableRegistry(r, true);
                    }
                    else
                    {
                        r.Add("Policy registry changes applied under the TrustedInstaller token.");
                    }
                }

                // Update Local Group Policy (Machine\Registry.pol + gpt.ini) and stop wscsvc
                // before RefreshPolicyEx, matching Sordum dControl v2.1.
                GroupPolicyUtil.ApplyDefenderPolicy(true, r);
                StopWscService(r);
                RefreshPolicy();
                System.Threading.Thread.Sleep(1500);

                ServiceInfo wdInfo = ServiceControl.Query(WinDefend);
                if (wdInfo.Exists && wdInfo.IsRunning)
                {
                    StopWscService(r);
                    string stopErr;
                    if (ServiceControl.Stop(WinDefend, 3000, out stopErr))
                        r.Add("Stopped WinDefend via SCM.");
                    else
                        r.Add("SCM stop WinDefend: " + stopErr);

                    wdInfo = ServiceControl.Query(WinDefend);
                    if (wdInfo.Exists && wdInfo.IsRunning)
                    {
                        string mpOut;
                        if (RunMpCmdRunDisable(out mpOut))
                            r.Add("MpCmdRun.exe -DisableService succeeded" + (mpOut.Length > 0 ? ": " + mpOut.Replace("\r", " ").Replace("\n", " ") : "."));
                        else
                            r.Add("WARN MpCmdRun.exe -DisableService: " + mpOut);
                    }
                }

                // WdFilter typically takes ~8-9s to unload after WinDefend begins shutting down.
                WaitForServiceStopped(WinDefend, 15000);
                WaitForServiceStopped("WdFilter", 10000);

                if (TrustedInstaller.IsSystemToken())
                {
                    ApplyDisableRegistry(r, false);
                }
                else
                {
                    string tiError;
                    bool tiOk = TrustedInstaller.Run(delegate
                    {
                        ApplyDisableRegistry(r, false);
                    }, out tiError);

                    if (!tiOk)
                    {
                        r.Add("WARN TrustedInstaller context unavailable for local keys: " + tiError + " (falling back to admin)");
                        ApplyDisableRegistry(r, false);
                    }
                    else
                    {
                        r.Add("Local registry changes applied under the TrustedInstaller token.");
                    }
                }

                // The IFEO helper starts its own TrustedInstaller child process.
                // Run it outside the impersonation block so the token swap is clean.
                if (settings.BlockMpcmdrun)
                    BlockMpCmdRun(r);
                else
                    r.Add("IFEO blocking skipped (BlockMpcmdrun=0); existing Debugger values were left untouched.");

                DisableServices(settings, r);

                StartWscService(r);

                if (settings.DisableSecurityNotifications)
                    SetSecurityNotifications(r, true, null);
                else
                    r.Add("Security notification change skipped (DisableSecurityNotifications=0).");

                if (settings.HideSecurityTray)
                    StopSecurityHealthSystray(r);
                else
                    r.Add("SecurityHealthSystray change skipped (HideSecurityTray=0).");

                RefreshPolicy();

                DefenderStatus st = GetStatus();
                r.Add("Post-check: " + st.StateName + " (" + st.Detail + ")");

                if (st.State == DefenderState.Running || st.ServiceRunning)
                {
                    r.Success = false;
                    r.Summary = "Windows Defender service is still running. Tamper Protection or an enforced policy may be blocking the change.";
                }
                else
                {
                    r.Success = true;
                    r.Summary = "Windows Defender has been disabled.";
                    if (st.State == DefenderState.CannotStart)
                        r.Summary += " Some driver changes take effect after a reboot.";
                }
                return r;
            }
            catch (Exception ex)
            {
                r.Success = false;
                r.Summary = "Disable failed: " + ex.Message;
                r.Add("EXCEPTION " + ex);
                Logger.Exception("DefenderManager.Disable", ex);
                return r;
            }
        }

        private static void ApplyDisableRegistry(OperationResult r, bool policyOnly)
        {
            foreach (RegSpec spec in DisableSpecs)
            {
                bool isPolicy = spec.SubKey.StartsWith(PolicyRoot, StringComparison.OrdinalIgnoreCase);
                if (isPolicy != policyOnly)
                    continue;

                string error;
                if (RegistryUtil.WriteValue(spec.Hive, spec.View, spec.SubKey, spec.Name,
                        spec.DisableValue, RegistryValueKind.DWord, out error))
                {
                    r.Add("Set " + ShortName(spec) + " = " + spec.DisableValue);
                }
                else
                {
                    r.Add("WARN set " + ShortName(spec) + ": " + error);
                }
            }
        }

        private static void DisableServices(AppSettings settings, OperationResult r)
        {
            List<KeyValuePair<string, uint>> targets = new List<KeyValuePair<string, uint>>();
            foreach (ServiceSetting ss in settings.Services)
                targets.Add(new KeyValuePair<string, uint>(ss.Name, (uint)ss.DisabledStart));
            SetServiceStartTypes(targets, r);

            // Stop the user-mode services first, then the drivers.
            string[] order = { "WdNisSvc", "WinDefend", "WdNisDrv", "WdFilter" };
            foreach (string name in order)
            {
                ServiceInfo info = ServiceControl.Query(name);
                if (!info.Exists)
                    continue;
                if (info.IsStopped)
                {
                    r.Add("Already stopped " + name);
                    continue;
                }

                string error;
                if (ServiceControl.Stop(name, 20000, out error))
                    r.Add("Stopped " + name);
                else
                    r.Add("WARN stop " + name + ": " + error);
            }
        }

        private static void BlockMpCmdRun(OperationResult r)
        {
            ApplyIfeo(true, r);
        }

        private static void UnblockMpCmdRun(OperationResult r)
        {
            ApplyIfeo(false, r);
        }

        /// <summary>
        /// Writes/removes IFEO Debugger values through a child process that has the
        /// TrustedInstaller token as its primary token. On current Windows builds
        /// Defender protects MpCmdRun.exe itself, but the UI processes can still be
        /// redirected. The original Defender Control uses the same blocking method.
        /// </summary>
        private static void ApplyIfeo(bool block, OperationResult r)
        {
            bool isTI = TrustedInstaller.IsSystemToken();
            string[] targets = block ? BackupManager.BlockIfeoExes : BackupManager.IfeoExes;

            if (isTI)
            {
                // Direct registry path — already running with TI primary token.
                foreach (string exe in targets)
                {
                    string subKey = IfeoBase + exe;

                    if (!block)
                    {
                        string existing = RegistryUtil.ReadString(
                            RegistryHive.LocalMachine, RegistryView.Registry64,
                            subKey, "Debugger", null);

                        if (existing == null)
                        {
                            r.Add("IFEO already absent: " + exe);
                            continue;
                        }
                        if (!string.Equals(existing, SystrayExe, StringComparison.OrdinalIgnoreCase))
                        {
                            r.Add("IFEO left unchanged: " + exe + " (Debugger=" + existing + ")");
                            continue;
                        }

                        string delErr;
                        if (RegistryUtil.DeleteValue(RegistryHive.LocalMachine, RegistryView.Registry64,
                                subKey, "Debugger", out delErr))
                        {
                            r.Add("IFEO unblocked: " + exe);
                        }
                        else
                        {
                            r.Add("WARN IFEO unblock failed: " + exe + " (" + delErr + ")");
                        }
                    }
                    else
                    {
                        string wrErr;
                        if (RegistryUtil.WriteValue(RegistryHive.LocalMachine, RegistryView.Registry64,
                                subKey, "Debugger", SystrayExe,
                                RegistryValueKind.String, out wrErr))
                        {
                            r.Add("IFEO blocked: " + exe);
                        }
                        else
                        {
                            r.Add("WARN IFEO block failed: " + exe + " (" + wrErr + ")");
                        }
                    }
                }

                if (!block)
                    RemoveEmptyIfeoKeys(r);
                return;
            }

            // Non-TI path: spawn cmd.exe via RunCommandAsTrustedInstaller.
            StringBuilder commands = new StringBuilder();
            foreach (string exe in targets)
            {
                string key = @"HKLM\" + IfeoBase + exe;

                if (!block)
                {
                    string existing = RegistryUtil.ReadString(
                        RegistryHive.LocalMachine, RegistryView.Registry64,
                        IfeoBase + exe, "Debugger", null);

                    if (existing == null)
                    {
                        r.Add("IFEO already absent: " + exe);
                        continue;
                    }
                    if (!string.Equals(existing, SystrayExe, StringComparison.OrdinalIgnoreCase))
                    {
                        r.Add("IFEO left unchanged: " + exe + " (Debugger=" + existing + ")");
                        continue;
                    }
                }

                commands.AppendLine("echo === " + exe + " ===");
                if (block)
                {
                    commands.AppendLine("reg add \"" + key + "\" /v Debugger /t REG_SZ /d \"" +
                        SystrayExe + "\" /f /reg:64");
                }
                else
                {
                    // Remove only the value this tool wrote, not the whole IFEO key.
                    commands.AppendLine("reg delete \"" + key + "\" /v Debugger /f /reg:64");
                }
            }

            if (commands.Length == 0)
            {
                r.Add("IFEO helper not needed; no values required a change.");
                return;
            }

            int exitCode;
            string output;
            string error;
            bool ok = TrustedInstaller.RunCommandAsTrustedInstaller(
                commands.ToString(), out exitCode, out output, out error);

            Logger.Log("IFEO helper block=" + block + " ok=" + ok + " exit=" + exitCode +
                " outputLen=" + (output == null ? 0 : output.Length) + " error=" + error);
            if (!string.IsNullOrEmpty(output))
                Logger.Log("IFEO raw output: " +
                    output.Replace("\r", "\\r").Replace("\n", "\\n"));

            if (!ok)
            {
                r.Add("WARN IFEO " + (block ? "block" : "unblock") + " helper: " + error);
                return;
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
                    r.Add("IFEO " + (block ? "blocked" : "unblocked") + ": " + (current ?? "?"));
                }
                else if (line.IndexOf("unable to find", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (!block)
                        r.Add("IFEO already absent: " + (current ?? "?"));
                    else
                        r.Add("WARN IFEO block missing: " + (current ?? "?"));
                }
                else if (line.IndexOf("Access is denied", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    r.Add("WARN IFEO " + (block ? "block" : "unblock") + " denied: " +
                        (current ?? "?") + " (protected by Windows Defender)");
                }
            }

            if (!block)
                RemoveEmptyIfeoKeys(r);
        }

        /// <summary>Removes IFEO keys that became empty after the Debugger value was deleted.</summary>
        private static void RemoveEmptyIfeoKeys(OperationResult r)
        {
            foreach (string exe in BackupManager.IfeoExes)
            {
                foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    string sub = IfeoBase + exe;
                    if (!RegistryUtil.KeyExists(RegistryHive.LocalMachine, view, sub))
                        continue;
                    if (RegistryUtil.DeleteKeyIfEmpty(RegistryHive.LocalMachine, view, sub))
                        r.Add("Removed empty IFEO key: " + exe + " (" + view + ")");
                }
            }
        }

        private static void SetSecurityNotifications(OperationResult r, bool disable, BackupData backup)
        {
            string error;
            if (disable)
            {
                if (RegistryUtil.WriteValue(RegistryHive.CurrentUser, RegistryView.Default,
                        BackupManager.ToastKey, "Enabled", 0, RegistryValueKind.DWord, out error))
                    r.Add("Security & Maintenance toast notifications disabled.");
                else
                    r.Add("WARN disabling security toast: " + error);
            }
            else
            {
                bool ok;
                if (backup != null && backup.ToastExists)
                    ok = RegistryUtil.WriteValue(RegistryHive.CurrentUser, RegistryView.Default,
                        BackupManager.ToastKey, "Enabled", backup.ToastValue, RegistryValueKind.DWord, out error);
                else
                    ok = RegistryUtil.DeleteValue(RegistryHive.CurrentUser, RegistryView.Default,
                        BackupManager.ToastKey, "Enabled", out error);

                if (ok)
                    r.Add("Security & Maintenance toast setting restored.");
                else
                    r.Add("WARN restoring security toast: " + error);
            }
        }

        private static void StopSecurityHealthSystray(OperationResult r)
        {
            int killed = 0;
            try
            {
                foreach (Process p in Process.GetProcessesByName("SecurityHealthSystray"))
                {
                    using (p)
                    {
                        try
                        {
                            p.Kill();
                            killed++;
                        }
                        catch (Exception ex)
                        {
                            r.Add("WARN kill SecurityHealthSystray pid " + p.Id + ": " + ex.Message);
                        }
                    }
                }
                r.Add(killed > 0
                    ? "Stopped " + killed + " SecurityHealthSystray process(es)."
                    : "SecurityHealthSystray was not running.");
            }
            catch (Exception ex)
            {
                r.Add("WARN enumerating SecurityHealthSystray: " + ex.Message);
            }
        }

        private static string ShortName(RegSpec spec)
        {
            string sub = spec.SubKey;
            if (sub.StartsWith(@"SOFTWARE\", StringComparison.OrdinalIgnoreCase))
                sub = sub.Substring(9);
            return sub + @"\" + spec.Name;
        }
    }
}
