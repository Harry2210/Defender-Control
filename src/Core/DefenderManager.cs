using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Management;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace DefenderControlRebuild.Core
{
    public static partial class DefenderManager
    {
        public const string WinDefend = "WinDefend";

        public const string PolicyRoot = @"SOFTWARE\Policies\Microsoft\Windows Defender";
        public const string PolicyRtp = PolicyRoot + @"\Real-Time Protection";
        public const string PolicySpynet = PolicyRoot + @"\Spynet";
        public const string LocalRoot = @"SOFTWARE\Microsoft\Windows Defender";
        public const string LocalRtp = LocalRoot + @"\Real-Time Protection";
        public const string LocalFeatures = LocalRoot + @"\Features";
        public const string LocalSpynet = LocalRoot + @"\Spynet";
        public const string ExclusionsPaths = LocalRoot + @"\Exclusions\Paths";
        public const string IfeoBase = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\";

        private const string SystrayExe = @"C:\Windows\System32\systray.exe";

        /// <summary>Values written when disabling, matching dControl.exe.</summary>
        public static readonly RegSpec[] DisableSpecs = new[]
        {
            new RegSpec(RegistryHive.LocalMachine, RegistryView.Registry64, PolicyRoot, "DisableAntiSpyware", 1, null, false),
            new RegSpec(RegistryHive.LocalMachine, RegistryView.Registry64, PolicyRoot, "DisableAntiVirus", 1, null, false),

            new RegSpec(RegistryHive.LocalMachine, RegistryView.Registry64, LocalRoot, "DisableAntiSpyware", 1, 0, false),
            new RegSpec(RegistryHive.LocalMachine, RegistryView.Registry64, LocalRoot, "DisableAntiVirus", 1, 0, false),
            new RegSpec(RegistryHive.LocalMachine, RegistryView.Registry64, LocalRtp, "DisableRealtimeMonitoring", 1, 0, false)
        };

        /// <summary>Additional legacy policy values cleaned up during Enable when no backup exists.</summary>
        public static readonly RegSpec[] LegacyPolicyCleanupSpecs = new[]
        {
            new RegSpec(RegistryHive.LocalMachine, RegistryView.Registry64, PolicyRoot, "DisableRoutinelyTakingAction", 1, null, false),
            new RegSpec(RegistryHive.LocalMachine, RegistryView.Registry64, PolicyRtp, "DisableRealtimeMonitoring", 1, null, false),
            new RegSpec(RegistryHive.LocalMachine, RegistryView.Registry64, PolicyRtp, "DisableBehaviorMonitoring", 1, null, false),
            new RegSpec(RegistryHive.LocalMachine, RegistryView.Registry64, PolicyRtp, "DisableOnAccessProtection", 1, null, false),
            new RegSpec(RegistryHive.LocalMachine, RegistryView.Registry64, PolicyRtp, "DisableScanOnRealtimeEnable", 1, null, false),
            new RegSpec(RegistryHive.LocalMachine, RegistryView.Registry64, PolicySpynet, "SubmitSamplesConsent", 2, null, false),
            new RegSpec(RegistryHive.LocalMachine, RegistryView.Registry64, PolicySpynet, "SpynetReporting", 0, null, false)
        };

        // ---------------------------------------------------------------- status

        public static DefenderStatus GetStatus()
        {
            DefenderStatus st = new DefenderStatus();
            ServiceInfo svc = ServiceControl.Query(WinDefend);

            st.ServiceExists = svc.Exists;
            if (!svc.Exists)
            {
                st.State = DefenderState.ServiceNotFound;
                st.Detail = svc.Error != null ? svc.Error : "WinDefend service not found";
                return st;
            }

            st.ServiceState = svc.State;
            st.ServiceStartType = svc.StartType;
            st.ServiceRunning = svc.IsRunning;
            st.ServiceDisabled = svc.IsDisabled;
            st.ServicePending = svc.IsPending;
            st.RealTimeProtectionOff = IsRealTimeProtectionDisabled();
            st.TamperProtectionOn = IsTamperProtectionOnRegistry();

            bool antiSpywareOff = IsAntiSpywareDisabled();

            if (st.ServicePending)
                st.State = DefenderState.CannotStart;
            else if (st.ServiceDisabled)
                st.State = DefenderState.TurnedOff;
            else if (st.ServiceRunning && !antiSpywareOff)
                st.State = DefenderState.Running;
            else if (antiSpywareOff)
                st.State = DefenderState.TurnedOff;
            else if (!st.ServiceRunning)
            {
                if (svc.StartType == NativeMethods.SERVICE_AUTO_START ||
                    svc.StartType == NativeMethods.SERVICE_BOOT_START ||
                    svc.StartType == NativeMethods.SERVICE_SYSTEM_START)
                    st.State = DefenderState.CannotStart;
                else
                    st.State = DefenderState.TurnedOff;
            }
            else
            {
                st.State = DefenderState.Running;
            }

            st.Detail = string.Format(CultureInfo.InvariantCulture,
                "state={0} start={1} service={2} antiSpywareOff={3} rtpOff={4} tamperReg={5}",
                ServiceControl.StateName(svc.State), ServiceControl.StartTypeName(svc.StartType),
                st.StateName, antiSpywareOff, st.RealTimeProtectionOff, st.TamperProtectionOn);
            return st;
        }

        public static bool IsAntiSpywareDisabled()
        {
            if (RegistryUtil.ReadDword(RegistryHive.LocalMachine, RegistryView.Registry64,
                    LocalRoot, "DisableAntiSpyware", 0) == 1) return true;
            if (RegistryUtil.ReadDword(RegistryHive.LocalMachine, RegistryView.Registry64,
                    LocalRoot, "DisableAntiVirus", 0) == 1) return true;
            if (RegistryUtil.ReadDword(RegistryHive.LocalMachine, RegistryView.Registry64,
                    PolicyRoot, "DisableAntiSpyware", 0) == 1) return true;
            if (RegistryUtil.ReadDword(RegistryHive.LocalMachine, RegistryView.Registry64,
                    PolicyRoot, "DisableAntiVirus", 0) == 1) return true;
            return false;
        }

        public static bool IsRealTimeProtectionDisabled()
        {
            if (RegistryUtil.ReadDword(RegistryHive.LocalMachine, RegistryView.Registry64,
                    LocalRtp, "DisableRealtimeMonitoring", 0) == 1) return true;
            if (RegistryUtil.ReadDword(RegistryHive.LocalMachine, RegistryView.Registry64,
                    PolicyRtp, "DisableRealtimeMonitoring", 0) == 1) return true;
            return false;
        }

        public static bool IsTamperProtectionOnRegistry()
        {
            int v = RegistryUtil.ReadDword(RegistryHive.LocalMachine, RegistryView.Registry64,
                LocalFeatures, "TamperProtection", 0);
            // Observed values: 4 = off, 5 = on, 1 = on. Treat the low bit as the flag.
            return (v & 1) == 1;
        }

        public static bool IsTamperProtectionEnabled()
        {
            bool wmiValue;
            string error;
            if (QueryTamperProtectionWmi(out wmiValue, out error))
                return wmiValue;
            return IsTamperProtectionOnRegistry();
        }

        public static bool QueryTamperProtectionWmi(out bool value, out string error)
        {
            value = false;
            error = null;
            try
            {
                EnumerationOptions options = new EnumerationOptions();
                options.Timeout = TimeSpan.FromSeconds(5);
                options.ReturnImmediately = true;

                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                    new ManagementScope(@"\\.\root\Microsoft\Windows\Defender"), new ObjectQuery(
                        "SELECT IsTamperProtected FROM MSFT_MpComputerStatus"), options))
                using (ManagementObjectCollection results = searcher.Get())
                {
                    foreach (ManagementObject mo in results)
                    {
                        using (mo)
                        {
                            object v = mo["IsTamperProtected"];
                            if (v != null)
                            {
                                value = Convert.ToBoolean(v, CultureInfo.InvariantCulture);
                                return true;
                            }
                        }
                    }
                }
                error = "MSFT_MpComputerStatus returned no IsTamperProtected value";
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        /// <summary>Best-effort registry attempt; Windows normally blocks this while TP is on.</summary>
        public static bool TryDisableTamperProtection(out string error)
        {
            error = null;
            string inner = null;
            bool ok = TrustedInstaller.Run(delegate
            {
                string writeError;
                if (!RegistryUtil.WriteValue(RegistryHive.LocalMachine, RegistryView.Registry64,
                        LocalFeatures, "TamperProtection", 0, RegistryValueKind.DWord, out writeError))
                    throw new InvalidOperationException(writeError);
            }, out inner);

            if (!ok)
            {
                error = inner;
                return false;
            }
            if (IsTamperProtectionEnabled())
            {
                error = "Windows is still enforcing Tamper Protection.";
                return false;
            }
            return true;
        }

        // ---------------------------------------------------------------- helpers

        public static bool IsAdmin()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        public static bool OpenDefenderSettings()
        {
            return OpenUri("windowsdefender:", "ms-settings:windowsdefender");
        }

        public static bool OpenSecurityCenter()
        {
            return OpenUri("windowsdefender://threatsettings", "windowsdefender:");
        }

        private static bool OpenUri(string uri, string fallback)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(uri);
                psi.UseShellExecute = true;
                Process.Start(psi);
                return true;
            }
            catch (Exception ex)
            {
                Logger.Exception("OpenUri " + uri, ex);
                try
                {
                    string explorer = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                    ProcessStartInfo psi = new ProcessStartInfo(explorer, uri);
                    psi.UseShellExecute = false;
                    Process.Start(psi);
                    return true;
                }
                catch (Exception ex2)
                {
                    Logger.Exception("OpenUri explorer " + uri, ex2);
                }

                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo(fallback);
                    psi.UseShellExecute = true;
                    Process.Start(psi);
                    return true;
                }
                catch (Exception ex3)
                {
                    Logger.Exception("OpenUri fallback " + fallback, ex3);
                    return false;
                }
            }
        }

        public static void RefreshPolicy()
        {
            try { NativeMethods.RefreshPolicyEx(true, NativeMethods.RP_FORCE); }
            catch (Exception ex) { Logger.Exception("RefreshPolicyEx(machine)", ex); }
            try { NativeMethods.RefreshPolicyEx(false, NativeMethods.RP_FORCE); }
            catch (Exception ex) { Logger.Exception("RefreshPolicyEx(user)", ex); }
            try { NativeMethods.RefreshPolicy(true); }
            catch (Exception ex) { Logger.Exception("RefreshPolicy(machine)", ex); }
            try { NativeMethods.RefreshPolicy(false); }
            catch (Exception ex) { Logger.Exception("RefreshPolicy(user)", ex); }
        }

        public static void ForceGroupPolicyUpdate(OperationResult r, bool waitForCompletion)
        {
            RefreshPolicy();
            string gpArgs = waitForCompletion ? "/force" : "/force /wait:0";
            string gpOut;
            int gpCode = RunProcess("gpupdate.exe", gpArgs, 30000, out gpOut);
            if (r != null)
                r.Add("gpupdate " + gpArgs + " exit=" + gpCode);
        }

        public static bool RunAsTrustedInstallerWorker(
            AppSettings settings, bool enable, out OperationResult result)
        {
            result = null;
            if (TrustedInstaller.IsSystemToken())
                return false;

            string exe = null;
            if (settings != null && !string.IsNullOrEmpty(settings.BaseDir))
            {
                string candidate = Path.Combine(settings.BaseDir, "DefenderControl.exe");
                if (File.Exists(candidate))
                    exe = candidate;
            }
            if (exe == null)
            {
                try
                {
                    System.Reflection.Assembly entry = System.Reflection.Assembly.GetEntryAssembly();
                    if (entry != null && !string.IsNullOrEmpty(entry.Location) &&
                        string.Equals(Path.GetFileName(entry.Location), "DefenderControl.exe", StringComparison.OrdinalIgnoreCase) &&
                        File.Exists(entry.Location))
                    {
                        exe = entry.Location;
                    }
                }
                catch { }
            }
            if (exe == null)
                return false;

            string outPath = Path.Combine(Path.GetTempPath(),
                "dc_op_" + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                string arg = (enable ? "/ti-enable" : "/ti-disable") + " \"" + outPath + "\"";
                int exitCode;
                string error;
                bool ok = TrustedInstaller.RunExecutableAsTrustedInstaller(
                    exe, arg, 120000, out exitCode, out error);
                if (!ok)
                {
                    Logger.Log("WARN TrustedInstaller worker launch failed: " + error);
                    return false;
                }
                if (!File.Exists(outPath))
                {
                    Logger.Log("WARN TrustedInstaller worker exited=" + exitCode + " without output file.");
                    return false;
                }
                result = OperationResult.Load(outPath);
                return result != null;
            }
            catch (Exception ex)
            {
                Logger.Exception("RunAsTrustedInstallerWorker", ex);
                return false;
            }
            finally
            {
                try { if (File.Exists(outPath)) File.Delete(outPath); } catch { }
            }
        }

        public static bool StopWscService(OperationResult r)
        {
            ServiceInfo before = ServiceControl.Query("wscsvc");
            if (!before.Exists || before.IsStopped)
                return true;

            string err;
            if (TrustedInstaller.IsSystemToken() && ServiceControl.Stop("wscsvc", 4000, out err))
            {
                if (r != null) r.Add("Stopped wscsvc.");
                return true;
            }

            int exitCode;
            string output;
            string tiError;
            bool ok = TrustedInstaller.RunCommandAsTrustedInstaller(
                "sc stop wscsvc", out exitCode, out output, out tiError);

            bool stopped = WaitForServiceStopped("wscsvc", 4000);
            if (r != null)
            {
                r.Add("Stop wscsvc ok=" + ok + " exit=" + exitCode + " stopped=" + stopped +
                    (string.IsNullOrEmpty(tiError) ? string.Empty : " error=" + tiError));
            }
            return stopped;
        }

        public static void StartWscService(OperationResult r)
        {
            ServiceInfo info = ServiceControl.Query("wscsvc");
            if (!info.Exists || info.IsRunning)
                return;

            string error;
            if (ServiceControl.Start("wscsvc", 10000, out error))
            {
                if (r != null) r.Add("Restarted wscsvc.");
                return;
            }

            int exitCode;
            string output;
            string tiError;
            TrustedInstaller.RunCommandAsTrustedInstaller(
                "sc start wscsvc", out exitCode, out output, out tiError);
            if (r != null)
                r.Add("Start wscsvc fallback exit=" + exitCode);
        }

        public static string EscapePowerShellSingle(string text)
        {
            return text == null ? string.Empty : text.Replace("'", "''");
        }

        public static int RunPowerShell(string command, int timeoutMs, out string output)
        {
            // Keep progress records out of captured output; they otherwise arrive as CLIXML.
            string wrapped = "$ProgressPreference = 'SilentlyContinue'; " + command;
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(wrapped));
            string args = "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded;
            return RunProcess("powershell.exe", args, timeoutMs, out output);
        }

        public static int RunProcess(string fileName, string arguments, int timeoutMs, out string output)
        {
            output = string.Empty;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(fileName, arguments);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;

                StringBuilder stdout = new StringBuilder();
                StringBuilder stderr = new StringBuilder();

                using (Process p = new Process())
                {
                    p.StartInfo = psi;
                    p.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e)
                    {
                        if (e.Data != null) stdout.AppendLine(e.Data);
                    };
                    p.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
                    {
                        if (e.Data != null) stderr.AppendLine(e.Data);
                    };

                    p.Start();
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();

                    if (!p.WaitForExit(timeoutMs))
                    {
                        try { p.Kill(); } catch { }
                        output = "timed out after " + timeoutMs + " ms";
                        return -1;
                    }
                    p.WaitForExit();

                    string so = stdout.ToString().Trim();
                    string se = stderr.ToString().Trim();
                    if (so.Length > 0 && se.Length > 0)
                        output = so + Environment.NewLine + se;
                    else if (so.Length > 0)
                        output = so;
                    else
                        output = se;
                    return p.ExitCode;
                }
            }
            catch (Exception ex)
            {
                output = ex.Message;
                Logger.Exception("RunProcess " + fileName, ex);
                return -1;
            }
        }

        public static string GetMpCmdRunPath()
        {
            try
            {
                string install = RegistryUtil.ReadString(RegistryHive.LocalMachine, RegistryView.Registry64,
                    LocalRoot, "InstallLocation", null);
                if (!string.IsNullOrEmpty(install))
                {
                    string candidate = Path.Combine(install.TrimEnd('\\'), "MpCmdRun.exe");
                    if (File.Exists(candidate))
                        return candidate;
                }
            }
            catch { }

            string pf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                @"Windows Defender\MpCmdRun.exe");
            if (File.Exists(pf))
                return pf;

            try
            {
                string platform = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    @"Microsoft\Windows Defender\Platform");
                if (Directory.Exists(platform))
                {
                    string[] dirs = Directory.GetDirectories(platform);
                    Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
                    for (int i = dirs.Length - 1; i >= 0; i--)
                    {
                        string candidate = Path.Combine(dirs[i], "MpCmdRun.exe");
                        if (File.Exists(candidate))
                            return candidate;
                    }
                }
            }
            catch { }

            return null;
        }

        public static bool RunMpCmdRunEnable(out string output)
        {
            return RunMpCmdRun("-wdenable", out output);
        }

        public static bool RunMpCmdRunDisable(out string output)
        {
            if (TrustedInstaller.IsSystemToken())
                return RunMpCmdRun("-DisableService", out output);

            string path = GetMpCmdRunPath();
            if (path == null)
            {
                output = "MpCmdRun.exe not found";
                return false;
            }
            int exitCode;
            string tiError;
            if (TrustedInstaller.RunCommandAsTrustedInstaller(
                    "\"" + path + "\" -DisableService", out exitCode, out output, out tiError))
            {
                return exitCode == 0;
            }
            return RunMpCmdRun("-DisableService", out output);
        }

        private static bool RunMpCmdRun(string arguments, out string output)
        {
            string path = GetMpCmdRunPath();
            if (path == null)
            {
                output = "MpCmdRun.exe not found";
                return false;
            }
            int code = RunProcess(path, arguments, 30000, out output);
            return code == 0;
        }

        public static bool WaitForServiceStopped(string name, int timeoutMs)
        {
            int waited = 0;
            while (waited < timeoutMs)
            {
                ServiceInfo info = ServiceControl.Query(name);
                if (!info.Exists || info.IsStopped)
                    return true;
                System.Threading.Thread.Sleep(250);
                waited += 250;
            }
            ServiceInfo finalInfo = ServiceControl.Query(name);
            return !finalInfo.Exists || finalInfo.IsStopped;
        }

        /// <summary>
        /// Sets service Start types via SCM first, falling back to direct registry
        /// writes under a primary TrustedInstaller token when SCM denies access.
        /// </summary>
        public static void SetServiceStartTypes(List<KeyValuePair<string, uint>> targets, OperationResult r)
        {
            // When already running as S-1-5-18 (TI worker), write directly via
            // RegistryUtil — no need to spawn another cmd.exe child process.
            bool isTI = TrustedInstaller.IsSystemToken();

            List<KeyValuePair<string, uint>> fallback = new List<KeyValuePair<string, uint>>();
            foreach (KeyValuePair<string, uint> kv in targets)
            {
                string error;
                if (ServiceControl.SetStartType(kv.Key, kv.Value, out error))
                {
                    r.Add("Service " + kv.Key + " start type -> " + ServiceControl.StartTypeName(kv.Value));
                }
                else
                {
                    r.Add("SCM start type failed for " + kv.Key + " (" + error + "); trying registry fallback.");
                    fallback.Add(kv);
                }
            }

            if (fallback.Count == 0)
                return;

            if (isTI)
            {
                // Direct registry path — we already have the TrustedInstaller primary token.
                foreach (KeyValuePair<string, uint> kv in fallback)
                {
                    string subKey = @"SYSTEM\CurrentControlSet\Services\" + kv.Key;
                    string regError;
                    bool wrote = RegistryUtil.WriteValue(
                        RegistryHive.LocalMachine, RegistryView.Registry64,
                        subKey, "Start", (int)kv.Value,
                        RegistryValueKind.DWord, out regError);
                    if (wrote)
                    {
                        r.Add("Service " + kv.Key + " registry Start -> " +
                            ServiceControl.StartTypeName(kv.Value));
                    }
                    else
                    {
                        r.Add("WARN " + kv.Key + " registry Start write failed: " + regError);
                    }
                }
                return;
            }

            StringBuilder commands = new StringBuilder();
            foreach (KeyValuePair<string, uint> kv in fallback)
            {
                string key = @"HKLM\SYSTEM\CurrentControlSet\Services\" + kv.Key;
                commands.AppendLine("echo === " + kv.Key + " ===");
                commands.AppendLine("reg add \"" + key + "\" /v Start /t REG_DWORD /d " +
                    kv.Value.ToString(CultureInfo.InvariantCulture) + " /f /reg:64");
            }

            int exitCode;
            string output;
            string tiError;
            bool ok = TrustedInstaller.RunCommandAsTrustedInstaller(
                commands.ToString(), out exitCode, out output, out tiError);

            Logger.Log("Service Start registry helper ok=" + ok + " exit=" + exitCode +
                " error=" + (tiError ?? string.Empty));
            if (!string.IsNullOrEmpty(output))
                Logger.Log("Service Start raw output: " +
                    output.Replace("\r", "\\r").Replace("\n", "\\n"));

            if (!ok)
            {
                r.Add("WARN service registry fallback failed: " + tiError);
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
                    r.Add("Service " + (current ?? "?") + " registry Start updated.");
                }
                else if (line.IndexOf("Access is denied", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    r.Add("WARN " + (current ?? "?") + " registry Start denied (protected by Windows Defender)");
                }
            }
        }

        // ---------------------------------------------------------------- exclusions

        public static OperationResult AddExclusion(string folder)
        {
            OperationResult r = new OperationResult();
            string path = (folder ?? string.Empty).TrimEnd('\\');
            if (path.Length == 0)
            {
                r.Summary = "No folder supplied.";
                return r;
            }

            r.Add("Adding exclusion: " + path);

            string ps = "Add-MpPreference -ExclusionPath '" + EscapePowerShellSingle(path) + "' -ErrorAction Stop";
            string output;
            int code = RunPowerShell(ps, 30000, out output);
            r.Add("PowerShell Add-MpPreference exit=" + code + (output.Length > 0 ? ": " + output : string.Empty));

            bool regOk = false;
            string regError;
            bool ti = TrustedInstaller.Run(delegate
            {
                string inner;
                if (!RegistryUtil.WriteValue(RegistryHive.LocalMachine, RegistryView.Registry64,
                        ExclusionsPaths, path, 0, RegistryValueKind.DWord, out inner))
                    throw new InvalidOperationException(inner);
            }, out regError);
            if (ti)
            {
                regOk = true;
                r.Add("Registry exclusion written: HKLM\\" + ExclusionsPaths + "\\" + path);
            }
            else
            {
                r.Add("WARN registry exclusion failed: " + regError);
            }

            r.Success = code == 0 || regOk;
            r.Summary = r.Success
                ? "The folder was added to the Defender exclusions list."
                : "Could not add the exclusion. Defender may be disabled or tamper-protected.";
            return r;
        }

        public static OperationResult RemoveExclusion(string folder)
        {
            OperationResult r = new OperationResult();
            string path = (folder ?? string.Empty).TrimEnd('\\');
            if (path.Length == 0)
            {
                r.Summary = "No folder supplied.";
                return r;
            }

            r.Add("Removing exclusion: " + path);

            string ps = "Remove-MpPreference -ExclusionPath '" + EscapePowerShellSingle(path) + "' -ErrorAction SilentlyContinue";
            string output;
            int code = RunPowerShell(ps, 30000, out output);
            r.Add("PowerShell Remove-MpPreference exit=" + code + (output.Length > 0 ? ": " + output : string.Empty));

            string regError;
            bool regOk = TrustedInstaller.Run(delegate
            {
                string inner;
                if (!RegistryUtil.DeleteValue(RegistryHive.LocalMachine, RegistryView.Registry64,
                        ExclusionsPaths, path, out inner))
                    throw new InvalidOperationException(inner);
            }, out regError);
            r.Add(regOk ? "Registry exclusion removed." : "WARN registry removal failed: " + regError);

            r.Success = code == 0 || regOk;
            r.Summary = r.Success
                ? "The exclusion entry was removed."
                : "Could not remove the exclusion. Defender may be disabled or tamper-protected.";
            return r;
        }
    }
}
