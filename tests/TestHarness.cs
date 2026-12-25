using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using DefenderControlRebuild.Core;
using Microsoft.Win32;

internal static class TestHarness
{
    private static int Main(string[] args)
    {
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        string ini = Path.Combine(baseDir, "dControl.ini");
        Logger.Init(Path.Combine(baseDir, "DefenderControl.log"));
        StringBuilder sb = new StringBuilder();
        int rc = 0;

        try
        {
            string cmd = args.Length > 0 ? args[0].Trim().ToLowerInvariant() : "status";
            AppSettings settings = AppSettings.Load(ini);

            switch (cmd)
            {
                case "settings":
                {
                    sb.AppendLine("LANGUAGE=" + settings.Language);
                    sb.AppendLine("HIDEWINDOWONSTARTUP=" + settings.HideWindowOnStartup);
                    sb.AppendLine("HIDEWHENMINIMIZED=" + settings.HideWhenMinimized);
                    sb.AppendLine("MANAGESETTINGSSHORTCUT=" + settings.ManageSettingsShortcut);
                    sb.AppendLine("TAMPERVERSION=" + settings.TamperVersion);
                    sb.AppendLine("BLOCKMPCMDRUN=" + settings.BlockMpcmdrun);
                    sb.AppendLine("CONFIRMDISABLE=" + settings.ConfirmDisable);
                    sb.AppendLine("HIDESECURITYTRAY=" + settings.HideSecurityTray);
                    sb.AppendLine("DISABLESECURITYNOTIFICATIONS=" + settings.DisableSecurityNotifications);
                    foreach (ServiceSetting ss in settings.Services)
                        sb.AppendLine("SERVICE=" + ss.Name + " " + ss.OriginalStart + "," + ss.DisabledStart);
                    break;
                }
                case "setlang":
                {
                    if (args.Length < 2)
                    {
                        sb.AppendLine("usage: setlang <suffix>");
                        rc = 2;
                        break;
                    }
                    settings.Language = args[1];
                    settings.Save();
                    sb.AppendLine("LANGUAGE=" + settings.Language);
                    break;
                }
                case "status":
                {
                    DefenderStatus st = DefenderManager.GetStatus();
                    sb.AppendLine("STATE=" + st.StateName);
                    sb.AppendLine("EXIT=" + st.ExitCode);
                    sb.AppendLine("DETAIL=" + st.Detail);
                    break;
                }
                case "disable":
                {
                    OperationResult r = DefenderManager.Disable(settings);
                    Append(r, sb);
                    rc = r.Success ? 0 : 1;
                    break;
                }
                case "enable":
                {
                    OperationResult r = DefenderManager.Enable(settings);
                    Append(r, sb);
                    rc = r.Success ? 0 : 1;
                    break;
                }
                case "exclusion-add":
                {
                    OperationResult r = DefenderManager.AddExclusion(baseDir);
                    Append(r, sb);
                    rc = r.Success ? 0 : 1;
                    break;
                }
                case "exclusion-remove":
                {
                    OperationResult r = DefenderManager.RemoveExclusion(baseDir);
                    Append(r, sb);
                    rc = r.Success ? 0 : 1;
                    break;
                }
                case "tamper":
                {
                    bool value;
                    string error;
                    bool ok = DefenderManager.QueryTamperProtectionWmi(out value, out error);
                    sb.AppendLine("WMI_OK=" + ok);
                    sb.AppendLine("WMI_VALUE=" + value);
                    sb.AppendLine("WMI_ERROR=" + error);
                    sb.AppendLine("REGISTRY_VALUE=" + DefenderManager.IsTamperProtectionOnRegistry());
                    break;
                }
                case "backup":
                {
                    string path = BackupManager.PathFor(baseDir);
                    sb.AppendLine("PATH=" + path);
                    sb.AppendLine("EXISTS=" + File.Exists(path));
                    if (File.Exists(path))
                    {
                        BackupData d = BackupManager.Load(baseDir);
                        sb.AppendLine("CREATED=" + d.CreatedUtc);
                        sb.AppendLine("SERVICES=" + d.Services.Count);
                        sb.AppendLine("REGISTRY=" + d.Registry.Count);
                        sb.AppendLine("IFEO=" + d.Ifeo.Count);
                    }
                    break;
                }
                case "services":
                {
                    foreach (string name in new[] { "WinDefend", "WdFilter", "WdNisDrv", "WdNisSvc" })
                    {
                        ServiceInfo si = ServiceControl.Query(name);
                        sb.AppendLine(name + " exists=" + si.Exists +
                            " state=" + ServiceControl.StateName(si.State) +
                            " start=" + ServiceControl.StartTypeName(si.StartType));
                    }
                    break;
                }
                case "privtest":
                {
                    StringBuilder steps = new StringBuilder();
                    steps.AppendLine("SeDebug=" + Privilege.Enable("SeDebugPrivilege"));
                    steps.AppendLine("SeImpersonate=" + Privilege.Enable("SeImpersonatePrivilege"));
                    steps.AppendLine("SeTakeOwnership=" + Privilege.Enable("SeTakeOwnershipPrivilege"));

                    string error;
                    bool ok = TrustedInstaller.Run(delegate
                    {
                        string writeError;
                        if (!RegistryUtil.WriteValue(Microsoft.Win32.RegistryHive.LocalMachine,
                                Microsoft.Win32.RegistryView.Registry64,
                                @"SOFTWARE\Microsoft\Windows Defender",
                                "RebuildPrivTest", 1234, Microsoft.Win32.RegistryValueKind.DWord,
                                out writeError))
                            throw new InvalidOperationException("write: " + writeError);
                        steps.AppendLine("defender key write: OK");

                        int read = RegistryUtil.ReadDword(Microsoft.Win32.RegistryHive.LocalMachine,
                            Microsoft.Win32.RegistryView.Registry64,
                            @"SOFTWARE\Microsoft\Windows Defender", "RebuildPrivTest", -1);
                        steps.AppendLine("defender key read: " + read);

                        if (!RegistryUtil.DeleteValue(Microsoft.Win32.RegistryHive.LocalMachine,
                                Microsoft.Win32.RegistryView.Registry64,
                                @"SOFTWARE\Microsoft\Windows Defender", "RebuildPrivTest",
                                out writeError))
                            throw new InvalidOperationException("delete: " + writeError);
                        steps.AppendLine("defender key delete: OK");

                        string svcKey = @"SYSTEM\CurrentControlSet\Services\WinDefend";
                        int start = RegistryUtil.ReadDword(Microsoft.Win32.RegistryHive.LocalMachine,
                            Microsoft.Win32.RegistryView.Registry64, svcKey, "Start", -1);
                        steps.AppendLine("WinDefend Start read: " + start);
                        if (start < 0)
                            throw new InvalidOperationException("could not read service Start");

                        if (!RegistryUtil.WriteValue(Microsoft.Win32.RegistryHive.LocalMachine,
                                Microsoft.Win32.RegistryView.Registry64, svcKey, "Start", start,
                                Microsoft.Win32.RegistryValueKind.DWord, out writeError))
                            throw new InvalidOperationException("service Start write: " + writeError);
                        steps.AppendLine("WinDefend Start no-op write: OK");

                        string policy = @"SOFTWARE\Policies\Microsoft\Windows Defender";
                        if (!RegistryUtil.WriteValue(Microsoft.Win32.RegistryHive.LocalMachine,
                                Microsoft.Win32.RegistryView.Registry64, policy,
                                "RebuildPrivTest", 1, Microsoft.Win32.RegistryValueKind.DWord,
                                out writeError))
                            throw new InvalidOperationException("policy write: " + writeError);
                        steps.AppendLine("policy key write: OK");
                        if (!RegistryUtil.DeleteValue(Microsoft.Win32.RegistryHive.LocalMachine,
                                Microsoft.Win32.RegistryView.Registry64, policy,
                                "RebuildPrivTest", out writeError))
                            throw new InvalidOperationException("policy delete: " + writeError);
                        RegistryUtil.DeleteKeyIfEmpty(Microsoft.Win32.RegistryHive.LocalMachine,
                            Microsoft.Win32.RegistryView.Registry64, policy);
                        steps.AppendLine("policy key delete: OK");

                        ServiceInfo svc = ServiceControl.Query("WinDefend");
                        steps.AppendLine("service query: exists=" + svc.Exists +
                            " start=" + ServiceControl.StartTypeName(svc.StartType));
                    }, out error);

                    sb.AppendLine("PRIV_OK=" + ok);
                    sb.AppendLine("PRIV_ERROR=" + error);
                    sb.Append(steps);
                    rc = ok ? 0 : 1;
                    break;
                }
                case "tiproc":
                {
                    string ifeo = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
                    string cmds = string.Empty;
                    foreach (string exe in new[] {
                        "DcTest.exe", "MSASCui.exe", "MSASCuiL.exe",
                        "SecHealthUI.exe", "SecurityHealthSystray.exe", "MpCmdRun.exe" })
                    {
                        cmds +=
                            "echo === " + exe + " ===\r\n" +
                            "reg add \"" + ifeo + "\\" + exe + "\" /v Debugger /t REG_SZ /d systray.exe /f\r\n" +
                            "reg query \"" + ifeo + "\\" + exe + "\" /v Debugger\r\n" +
                            "reg delete \"" + ifeo + "\\" + exe + "\" /f\r\n";
                    }

                    int code;
                    string output;
                    string error;
                    bool ok = TrustedInstaller.RunCommandAsTrustedInstaller(
                        cmds, out code, out output, out error);

                    sb.AppendLine("TIPROC_OK=" + ok);
                    sb.AppendLine("TIPROC_EXIT=" + code);
                    sb.AppendLine("TIPROC_ERROR=" + error);
                    sb.AppendLine("TIPROC_OUTPUT:");
                    sb.AppendLine(output);
                    rc = ok ? 0 : 1;
                    break;
                }
                case "ifeotest":
                {
                    MethodInfo mi = typeof(DefenderManager).GetMethod(
                        "ApplyIfeo", BindingFlags.NonPublic | BindingFlags.Static);
                    if (mi == null)
                    {
                        sb.AppendLine("NO_METHOD");
                        rc = 2;
                        break;
                    }

                    OperationResult r = new OperationResult();
                    mi.Invoke(null, new object[] { true, r });
                    Append(r, sb);

                    sb.AppendLine("--- immediately after block ---");
                    DumpIfeo(sb);

                    Thread.Sleep(3000);
                    sb.AppendLine("--- after 3 seconds ---");
                    DumpIfeo(sb);

                    OperationResult r2 = new OperationResult();
                    mi.Invoke(null, new object[] { false, r2 });
                    Append(r2, sb);

                    sb.AppendLine("--- after unblock ---");
                    DumpIfeo(sb);
                    break;
                }
                case "ifeorestore":
                {
                    MethodInfo mi = typeof(DefenderManager).GetMethod(
                        "RestoreIfeo", BindingFlags.NonPublic | BindingFlags.Static);
                    if (mi == null)
                    {
                        sb.AppendLine("NO_METHOD");
                        rc = 2;
                        break;
                    }

                    string sub1 = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\DcRestoreTest.exe";
                    string sub2 = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\DcRestoreAbsent.exe";
                    CleanIfeo(sub1, sb);
                    CleanIfeo(sub2, sb);

                    BackupData data = new BackupData();
                    IfeoBackup a = new IfeoBackup();
                    a.View = "Registry64";
                    a.Exe = "DcRestoreTest.exe";
                    a.Exists = true;
                    a.Debugger = @"C:\Windows\System32\notepad.exe";
                    data.Ifeo.Add(a);

                    IfeoBackup b = new IfeoBackup();
                    b.View = "Registry64";
                    b.Exe = "DcRestoreAbsent.exe";
                    b.Exists = false;
                    data.Ifeo.Add(b);

                    OperationResult r = new OperationResult();
                    object complete = mi.Invoke(null, new object[] { data, r });
                    sb.AppendLine("COMPLETE=" + complete);
                    Append(r, sb);

                    string restored = ReadIfeo(sub1);
                    string absent = ReadIfeo(sub2);
                    sb.AppendLine("RESTORED=" + restored);
                    sb.AppendLine("ABSENT=" + absent);

                    CleanIfeo(sub1, sb);
                    CleanIfeo(sub2, sb);
                    rc = (restored == a.Debugger && absent == null &&
                          Convert.ToBoolean(complete)) ? 0 : 1;
                    break;
                }
                case "restoreplan":
                {
                    MethodInfo mi = typeof(DefenderManager).GetMethod(
                        "ApplyEnableRegistry", BindingFlags.NonPublic | BindingFlags.Static);
                    if (mi == null)
                    {
                        sb.AppendLine("NO_METHOD");
                        rc = 2;
                        break;
                    }

                    string testKey = @"SOFTWARE\DefenderControlRebuildTest";
                    string error;
                    RegistryUtil.DeleteValue(RegistryHive.CurrentUser, RegistryView.Default,
                        testKey, "Probe", out error);
                    RegistryUtil.DeleteValue(RegistryHive.CurrentUser, RegistryView.Default,
                        testKey, "ProbeDelete", out error);

                    RegistryUtil.WriteValue(RegistryHive.CurrentUser, RegistryView.Default,
                        testKey, "Probe", 456, RegistryValueKind.DWord, out error);
                    RegistryUtil.WriteValue(RegistryHive.CurrentUser, RegistryView.Default,
                        testKey, "ProbeDelete", 1, RegistryValueKind.DWord, out error);

                    BackupData data = new BackupData();
                    RegBackup probe = new RegBackup();
                    probe.Hive = "CurrentUser";
                    probe.View = "Default";
                    probe.SubKey = testKey;
                    probe.Name = "Probe";
                    probe.Exists = true;
                    probe.Kind = "DWord";
                    probe.Value = "123";
                    data.Registry.Add(probe);

                    RegBackup del = new RegBackup();
                    del.Hive = "CurrentUser";
                    del.View = "Default";
                    del.SubKey = testKey;
                    del.Name = "ProbeDelete";
                    del.Exists = false;
                    del.Kind = "DWord";
                    data.Registry.Add(del);

                    // A protected value that is already at the captured state must
                    // be reported as restored without attempting a write.
                    RegBackup local = new RegBackup();
                    local.Hive = "LocalMachine";
                    local.View = "Registry64";
                    local.SubKey = @"SOFTWARE\Microsoft\Windows Defender";
                    local.Name = "DisableAntiSpyware";
                    local.Exists = true;
                    local.Kind = "DWord";
                    local.Value = RegistryUtil.ReadString(RegistryHive.LocalMachine,
                        RegistryView.Registry64, local.SubKey, local.Name, "0");
                    data.Registry.Add(local);

                    OperationResult r = new OperationResult();
                    object complete = mi.Invoke(null, new object[] { r, data });
                    sb.AppendLine("COMPLETE=" + complete);
                    Append(r, sb);

                    int probeValue = RegistryUtil.ReadDword(RegistryHive.CurrentUser,
                        RegistryView.Default, testKey, "Probe", -1);
                    string deleted = RegistryUtil.ReadString(RegistryHive.CurrentUser,
                        RegistryView.Default, testKey, "ProbeDelete", null);
                    sb.AppendLine("PROBE=" + probeValue);
                    sb.AppendLine("DELETED=" + (deleted == null));

                    RegistryUtil.DeleteKeyIfEmpty(RegistryHive.CurrentUser,
                        RegistryView.Default, testKey);
                    rc = (Convert.ToBoolean(complete) && probeValue == 123 &&
                          deleted == null) ? 0 : 1;
                    break;
                }
                case "svcwrite":
                {
                    string cmds =
                        "echo === WdFilter reg add ===\r\n" +
                        "reg add \"HKLM\\SYSTEM\\CurrentControlSet\\Services\\WdFilter\" /v Start /t REG_DWORD /d 0 /f\r\n" +
                        "echo === WdFilter reg query ===\r\n" +
                        "reg query \"HKLM\\SYSTEM\\CurrentControlSet\\Services\\WdFilter\" /v Start\r\n" +
                        "echo === WdFilter sc config ===\r\n" +
                        "sc config WdFilter start= boot\r\n" +
                        "echo === WdFilter sc qc ===\r\n" +
                        "sc qc WdFilter\r\n";

                    int code;
                    string output;
                    string error;
                    bool ok = TrustedInstaller.RunCommandAsTrustedInstaller(
                        cmds, out code, out output, out error);

                    sb.AppendLine("SVCWRITE_OK=" + ok);
                    sb.AppendLine("SVCWRITE_EXIT=" + code);
                    sb.AppendLine("SVCWRITE_ERROR=" + error);
                    sb.AppendLine("SVCWRITE_OUTPUT:");
                    sb.AppendLine(output);
                    rc = ok ? 0 : 1;
                    break;
                }
                case "ticmd":
                {
                    if (args.Length < 2)
                    {
                        sb.AppendLine("usage: ticmd <base64-command-text>");
                        rc = 2;
                        break;
                    }

                    string cmds = Encoding.UTF8.GetString(Convert.FromBase64String(args[1]));
                    int code;
                    string output;
                    string error;
                    bool ok = TrustedInstaller.RunCommandAsTrustedInstaller(
                        cmds, out code, out output, out error);

                    sb.AppendLine("TICMD_OK=" + ok);
                    sb.AppendLine("TICMD_EXIT=" + code);
                    sb.AppendLine("TICMD_ERROR=" + error);
                    sb.AppendLine("TICMD_OUTPUT:");
                    sb.AppendLine(output);
                    rc = ok ? 0 : 1;
                    break;
                }
                case "defwrite":
                {
                    string cmds =
                        "echo === DisableAntiSpyware ===\r\n" +
                        "reg add \"HKLM\\SOFTWARE\\Microsoft\\Windows Defender\" /v DisableAntiSpyware /t REG_DWORD /d 0 /f\r\n" +
                        "echo === DisableAntiVirus ===\r\n" +
                        "reg add \"HKLM\\SOFTWARE\\Microsoft\\Windows Defender\" /v DisableAntiVirus /t REG_DWORD /d 0 /f\r\n" +
                        "echo === DisableRealtimeMonitoring ===\r\n" +
                        "reg add \"HKLM\\SOFTWARE\\Microsoft\\Windows Defender\\Real-Time Protection\" /v DisableRealtimeMonitoring /t REG_DWORD /d 0 /f\r\n" +
                        "echo === TamperProtection ===\r\n" +
                        "reg add \"HKLM\\SOFTWARE\\Microsoft\\Windows Defender\\Features\" /v TamperProtection /t REG_DWORD /d 4 /f\r\n" +
                        "echo === SpynetReporting ===\r\n" +
                        "reg add \"HKLM\\SOFTWARE\\Microsoft\\Windows Defender\\Spynet\" /v SpynetReporting /t REG_DWORD /d 0 /f\r\n" +
                        "echo === SubmitSamplesConsent ===\r\n" +
                        "reg add \"HKLM\\SOFTWARE\\Microsoft\\Windows Defender\\Spynet\" /v SubmitSamplesConsent /t REG_DWORD /d 0 /f\r\n";

                    int code;
                    string output;
                    string error;
                    bool ok = TrustedInstaller.RunCommandAsTrustedInstaller(
                        cmds, out code, out output, out error);

                    sb.AppendLine("DEFWRITE_OK=" + ok);
                    sb.AppendLine("DEFWRITE_EXIT=" + code);
                    sb.AppendLine("DEFWRITE_ERROR=" + error);
                    sb.AppendLine("DEFWRITE_OUTPUT:");
                    sb.AppendLine(output);
                    rc = ok ? 0 : 1;
                    break;
                }
                default:
                    sb.AppendLine("Unknown command: " + cmd);
                    rc = 2;
                    break;
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine("EXCEPTION " + ex);
            rc = 2;
        }

        try
        {
            File.WriteAllText(Path.Combine(baseDir, "harness.log"), sb.ToString(), new UTF8Encoding(false));
        }
        catch { }

        return rc;
    }

    private static string ReadIfeo(string sub)
    {
        object value;
        bool exists;
        RegistryValueKind kind;
        RegistryUtil.ReadValue(RegistryHive.LocalMachine, RegistryView.Registry64,
            sub, "Debugger", out value, out exists, out kind);
        return exists && value != null ? value.ToString() : null;
    }

    private static void CleanIfeo(string sub, StringBuilder sb)
    {
        string error;
        RegistryUtil.DeleteValue(RegistryHive.LocalMachine, RegistryView.Registry64,
            sub, "Debugger", out error);
        bool keyRemoved = RegistryUtil.DeleteKeyIfEmpty(RegistryHive.LocalMachine,
            RegistryView.Registry64, sub);
        sb.AppendLine("CLEAN " + sub + " error=" + (error ?? "") +
            " emptyKeyRemoved=" + keyRemoved);
    }

    private static void DumpIfeo(StringBuilder sb)
    {
        foreach (string exe in BackupManager.IfeoExes)
        {
            string sub = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\" + exe;
            object value;
            bool exists;
            Microsoft.Win32.RegistryValueKind kind;
            RegistryUtil.ReadValue(Microsoft.Win32.RegistryHive.LocalMachine,
                Microsoft.Win32.RegistryView.Registry64, sub, "Debugger",
                out value, out exists, out kind);
            sb.AppendLine("ifeo " + exe + " exists=" + exists + " value=" + (exists ? value : ""));
        }
    }

    private static void Append(OperationResult r, StringBuilder sb)
    {
        sb.AppendLine("SUCCESS=" + r.Success);
        sb.AppendLine("SUMMARY=" + r.Summary);
        foreach (string step in r.Steps)
            sb.AppendLine(step);
    }
}
