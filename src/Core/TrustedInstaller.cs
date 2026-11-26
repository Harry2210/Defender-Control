using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace DefenderControlRebuild.Core
{
    public static class Privilege
    {
        public static bool Enable(string name)
        {
            IntPtr token = IntPtr.Zero;
            try
            {
                if (!NativeMethods.OpenProcessToken(
                        NativeMethods.GetCurrentProcess(),
                        NativeMethods.TOKEN_ADJUST_PRIVILEGES | NativeMethods.TOKEN_QUERY,
                        out token))
                    return false;

                NativeMethods.LUID luid;
                if (!NativeMethods.LookupPrivilegeValue(null, name, out luid))
                    return false;

                NativeMethods.TOKEN_PRIVILEGES tp = new NativeMethods.TOKEN_PRIVILEGES();
                tp.PrivilegeCount = 1;
                tp.Privilege.Luid = luid;
                tp.Privilege.Attributes = NativeMethods.SE_PRIVILEGE_ENABLED;

                if (!NativeMethods.AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero))
                    return false;

                return Marshal.GetLastWin32Error() == 0;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (token != IntPtr.Zero)
                    NativeMethods.CloseHandle(token);
            }
        }

        public static void EnableStandardSet()
        {
            Enable("SeDebugPrivilege");
            Enable("SeTakeOwnershipPrivilege");
            Enable("SeRestorePrivilege");
            Enable("SeBackupPrivilege");
            Enable("SeLoadDriverPrivilege");
            Enable("SeImpersonatePrivilege");
        }
    }

    /// <summary>
    /// Runs protected registry/service operations under a higher-privileged token.
    /// Tries TrustedInstaller first, then the SYSTEM token from winlogon.exe.
    /// The original Defender Control used the same winlogon/SYSTEM technique.
    /// </summary>
    public static class TrustedInstaller
    {
        public static bool IsSystemToken()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    return id != null && id.User != null &&
                        string.Equals(id.User.Value, "S-1-5-18", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool RunExecutableAsTrustedInstaller(
            string exePath, string arguments, int timeoutMs, out int exitCode, out string error)
        {
            exitCode = -1;
            error = null;

            if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
            {
                error = "executable not found: " + exePath;
                return false;
            }

            string commandLine = "\"" + exePath + "\"" +
                (string.IsNullOrEmpty(arguments) ? string.Empty : " " + arguments);

            return SpawnWithTrustedInstallerToken(
                exePath, commandLine, Path.GetDirectoryName(exePath), timeoutMs, out exitCode, out error);
        }

        public static bool Run(Action action, out string error)
        {
            error = null;
            if (action == null)
                return false;

            string tiError;
            if (RunAsTrustedInstaller(action, out tiError))
            {
                Logger.Log("Privileged context: TrustedInstaller");
                return true;
            }

            string systemError;
            if (RunAsSystem(action, out systemError))
            {
                Logger.Log("Privileged context: SYSTEM (winlogon)");
                return true;
            }

            error = "TrustedInstaller failed (" + tiError + "); SYSTEM failed (" + systemError + ")";
            Logger.Log("WARN privileged context: " + error);
            return false;
        }

        /// <summary>
        /// Runs a batch of shell commands through cmd.exe under a primary
        /// TrustedInstaller token. A child process has the token as its primary
        /// token, which some Defender registry filters distinguish from an
        /// in-process impersonation token.
        /// </summary>
        public static bool RunCommandAsTrustedInstaller(
            string commandText, out int exitCode, out string output, out string error)
        {
            exitCode = -1;
            output = string.Empty;
            error = null;

            string scriptPath = Path.Combine(Path.GetTempPath(),
                "dc_priv_" + Guid.NewGuid().ToString("N") + ".cmd");
            string logPath = Path.Combine(Path.GetTempPath(),
                "dc_priv_" + Guid.NewGuid().ToString("N") + ".log");

            try
            {
                StringBuilder script = new StringBuilder();
                script.AppendLine("@echo off");
                script.AppendLine("(");
                script.AppendLine(commandText);
                script.AppendLine(") > \"" + logPath + "\" 2>&1");
                File.WriteAllText(scriptPath, script.ToString(), Encoding.Default);

                string cmdExe = Path.Combine(Environment.GetFolderPath(
                    Environment.SpecialFolder.System), "cmd.exe");
                string commandLine = "/c \"" + scriptPath + "\"";

                bool ok = SpawnWithTrustedInstallerToken(
                    cmdExe, commandLine, Path.GetTempPath(), 120000, out exitCode, out error);

                if (File.Exists(logPath))
                    output = File.ReadAllText(logPath, Encoding.Default).Trim();
                return ok;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                try { if (File.Exists(scriptPath)) File.Delete(scriptPath); } catch { }
                try { if (File.Exists(logPath)) File.Delete(logPath); } catch { }
            }
        }

        private static bool SpawnWithTrustedInstallerToken(
            string applicationName, string commandLine, string workingDirectory,
            int timeoutMs, out int exitCode, out string error)
        {
            exitCode = -1;
            error = null;

            Privilege.Enable("SeDebugPrivilege");
            Privilege.Enable("SeImpersonatePrivilege");
            Privilege.Enable("SeAssignPrimaryTokenPrivilege");
            Privilege.Enable("SeIncreaseQuotaPrivilege");

            try
            {
                string startError;
                ServiceControl.Start("TrustedInstaller", 10000, out startError);

                Process ti = FindProcess("TrustedInstaller", 5000);
                if (ti == null)
                {
                    error = "TrustedInstaller process not found";
                    return false;
                }

                IntPtr primary = IntPtr.Zero;
                try
                {
                    if (!OpenTokenAsSystem(ti, NativeMethods.TokenPrimary, out primary, out error))
                        return false;

                    NativeMethods.STARTUPINFO si = new NativeMethods.STARTUPINFO();
                    si.cb = Marshal.SizeOf(typeof(NativeMethods.STARTUPINFO));
                    NativeMethods.PROCESS_INFORMATION pi;

                    if (!NativeMethods.CreateProcessWithTokenW(
                            primary, NativeMethods.LOGON_WITH_PROFILE,
                            applicationName, commandLine,
                            NativeMethods.CREATE_NO_WINDOW | NativeMethods.CREATE_UNICODE_ENVIRONMENT,
                            IntPtr.Zero, workingDirectory, ref si, out pi))
                    {
                        error = "CreateProcessWithTokenW failed: " + NativeMethods.LastError();
                        return false;
                    }

                    try
                    {
                        uint wait = NativeMethods.WaitForSingleObject(pi.hProcess, (uint)timeoutMs);
                        if (wait != 0)
                        {
                            try
                            {
                                using (Process child = Process.GetProcessById(pi.dwProcessId))
                                    child.Kill();
                            }
                            catch { }
                            error = "process timed out after " + timeoutMs + " ms";
                            return false;
                        }
                        uint code;
                        if (NativeMethods.GetExitCodeProcess(pi.hProcess, out code))
                            exitCode = unchecked((int)code);
                        return true;
                    }
                    finally
                    {
                        if (pi.hThread != IntPtr.Zero) NativeMethods.CloseHandle(pi.hThread);
                        if (pi.hProcess != IntPtr.Zero) NativeMethods.CloseHandle(pi.hProcess);
                    }
                }
                finally
                {
                    if (primary != IntPtr.Zero) NativeMethods.CloseHandle(primary);
                    ti.Dispose();
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static bool OpenTokenAsSystem(
            Process target, int tokenType, out IntPtr duplicate, out string error)
        {
            IntPtr result = IntPtr.Zero;
            string systemError;
            bool ok = RunAsSystem(delegate
            {
                string inner;
                if (!OpenTokenWithType(target, tokenType, out result, out inner))
                    throw new InvalidOperationException(inner);
            }, out systemError);

            duplicate = result;
            if (!ok || duplicate == IntPtr.Zero)
            {
                error = "could not open " + target.ProcessName +
                    " token as SYSTEM: " + systemError;
                return false;
            }
            error = null;
            return true;
        }

        private static bool OpenTokenWithType(
            Process proc, int tokenType, out IntPtr duplicate, out string error)
        {
            duplicate = IntPtr.Zero;
            error = null;
            IntPtr hProcess = IntPtr.Zero;
            IntPtr hToken = IntPtr.Zero;

            try
            {
                hProcess = NativeMethods.OpenProcess(
                    NativeMethods.PROCESS_QUERY_INFORMATION, false, proc.Id);
                if (hProcess == IntPtr.Zero)
                    hProcess = NativeMethods.OpenProcess(
                        NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, proc.Id);
                if (hProcess == IntPtr.Zero)
                {
                    error = "OpenProcess(" + proc.ProcessName + ") failed: " + NativeMethods.LastError();
                    return false;
                }

                if (!NativeMethods.OpenProcessToken(
                        hProcess,
                        NativeMethods.TOKEN_DUPLICATE | NativeMethods.TOKEN_QUERY |
                        NativeMethods.TOKEN_IMPERSONATE | NativeMethods.TOKEN_ASSIGN_PRIMARY,
                        out hToken))
                {
                    error = "OpenProcessToken(" + proc.ProcessName + ") failed: " + NativeMethods.LastError();
                    return false;
                }

                if (!NativeMethods.DuplicateTokenEx(
                        hToken, NativeMethods.TOKEN_ALL_ACCESS, IntPtr.Zero,
                        NativeMethods.SecurityImpersonation, tokenType, out duplicate))
                {
                    error = "DuplicateTokenEx(" + proc.ProcessName + ") failed: " + NativeMethods.LastError();
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                if (hToken != IntPtr.Zero) NativeMethods.CloseHandle(hToken);
                if (hProcess != IntPtr.Zero) NativeMethods.CloseHandle(hProcess);
            }
        }

        private static bool RunAsTrustedInstaller(Action action, out string error)
        {
            error = null;
            Privilege.Enable("SeDebugPrivilege");
            Privilege.Enable("SeImpersonatePrivilege");

            try
            {
                string startError;
                ServiceControl.Start("TrustedInstaller", 10000, out startError);

                Process proc = FindProcess("TrustedInstaller", 5000);
                if (proc == null)
                {
                    error = "TrustedInstaller process not found";
                    return false;
                }

                // The TrustedInstaller token DACL does not grant token access to a
                // normal elevated administrator. Open it while impersonating SYSTEM.
                IntPtr tiToken = IntPtr.Zero;
                string systemError = null;
                bool opened = RunAsSystem(delegate
                {
                    string inner;
                    if (!OpenTokenForImpersonation(proc, out tiToken, out inner))
                        throw new InvalidOperationException(inner);
                }, out systemError);

                if (!opened || tiToken == IntPtr.Zero)
                {
                    error = "could not open TrustedInstaller token as SYSTEM: " + systemError;
                    return false;
                }

                try { return RunWithTokenHandle(tiToken, action, out error); }
                finally
                {
                    NativeMethods.CloseHandle(tiToken);
                    proc.Dispose();
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static bool RunAsSystem(Action action, out string error)
        {
            error = null;
            Privilege.Enable("SeDebugPrivilege");
            Privilege.Enable("SeImpersonatePrivilege");

            Process proc = FindProcess("winlogon", 2000);
            if (proc == null)
            {
                error = "winlogon.exe not found";
                return false;
            }

            try { return RunWithToken(proc, action, out error); }
            finally { proc.Dispose(); }
        }

        private static bool RunWithToken(Process proc, Action action, out string error)
        {
            IntPtr dup = IntPtr.Zero;
            if (!OpenTokenForImpersonation(proc, out dup, out error))
                return false;

            try { return RunWithTokenHandle(dup, action, out error); }
            finally { NativeMethods.CloseHandle(dup); }
        }

        /// <summary>Opens a process token and returns a duplicate usable for impersonation.</summary>
        private static bool OpenTokenForImpersonation(Process proc, out IntPtr duplicate, out string error)
        {
            duplicate = IntPtr.Zero;
            error = null;
            IntPtr hProcess = IntPtr.Zero;
            IntPtr hToken = IntPtr.Zero;

            try
            {
                hProcess = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_INFORMATION, false, proc.Id);
                if (hProcess == IntPtr.Zero)
                    hProcess = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, proc.Id);
                if (hProcess == IntPtr.Zero)
                {
                    error = "OpenProcess(" + proc.ProcessName + ") failed: " + NativeMethods.LastError();
                    return false;
                }

                if (!NativeMethods.OpenProcessToken(
                        hProcess,
                        NativeMethods.TOKEN_DUPLICATE | NativeMethods.TOKEN_QUERY | NativeMethods.TOKEN_IMPERSONATE,
                        out hToken))
                {
                    error = "OpenProcessToken(" + proc.ProcessName + ") failed: " + NativeMethods.LastError();
                    return false;
                }

                if (!NativeMethods.DuplicateTokenEx(
                        hToken,
                        NativeMethods.TOKEN_QUERY | NativeMethods.TOKEN_IMPERSONATE | NativeMethods.TOKEN_DUPLICATE,
                        IntPtr.Zero,
                        NativeMethods.SecurityImpersonation,
                        NativeMethods.TokenImpersonation,
                        out duplicate))
                {
                    error = "DuplicateTokenEx(" + proc.ProcessName + ") failed: " + NativeMethods.LastError();
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                if (hToken != IntPtr.Zero) NativeMethods.CloseHandle(hToken);
                if (hProcess != IntPtr.Zero) NativeMethods.CloseHandle(hProcess);
            }
        }

        private static bool RunWithTokenHandle(IntPtr token, Action action, out string error)
        {
            error = null;
            bool impersonating = false;
            try
            {
                if (!NativeMethods.ImpersonateLoggedOnUser(token))
                {
                    error = "ImpersonateLoggedOnUser failed: " + NativeMethods.LastError();
                    return false;
                }
                impersonating = true;

                Exception actionError = null;
                try { action(); }
                catch (Exception ex) { actionError = ex; }

                if (actionError != null)
                {
                    error = actionError.Message;
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                if (impersonating)
                    NativeMethods.RevertToSelf();
            }
        }

        private static Process FindProcess(string name, int timeoutMs)
        {
            int waited = 0;
            while (waited <= timeoutMs)
            {
                try
                {
                    Process[] all = Process.GetProcessesByName(name);
                    if (all.Length > 0)
                    {
                        Process chosen = all[0];
                        for (int i = 1; i < all.Length; i++)
                            all[i].Dispose();
                        return chosen;
                    }
                }
                catch
                {
                    // Ignore and retry.
                }
                Thread.Sleep(250);
                waited += 250;
            }
            return null;
        }
    }
}
