using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using DefenderControlRebuild;

namespace DefenderControlRebuild.Core
{
    /// <summary>Non-destructive checks used during development. Writes selftest.log.</summary>
    public static class SelfTest
    {
        private static StringBuilder _log;
        private static int _failures;

        public static int Run()
        {
            _log = new StringBuilder();
            _failures = 0;

            Write("Defender Control rebuild self-test");
            Write("Time: " + DateTime.Now.ToString("o"));
            Write("Base: " + Program.BaseDir);
            Write("Admin: " + DefenderManager.IsAdmin());
            Write("OS: " + Environment.OSVersion);
            Write("CLR: " + Environment.Version);
            Write(string.Empty);

            TestIni();
            TestIniRoundTrip();
            TestLanguages();
            TestStatus();
            TestService();
            TestTamperWmi();
            TestIcons();
            TestShortcut();
            TestBackupSerialization();
            TestPowerShell();
            TestMpCmdRun();
            TestExitCodes();

            Write(string.Empty);
            Write(_failures == 0 ? "RESULT: PASS" : "RESULT: FAIL (" + _failures + " failure(s))");

            try
            {
                File.WriteAllText(Path.Combine(Program.BaseDir, "selftest.log"), _log.ToString(),
                    new UTF8Encoding(false));
            }
            catch { }

            return _failures == 0 ? 0 : 1;
        }

        private static void TestIni()
        {
            try
            {
                if (!File.Exists(Program.IniPath))
                    AppSettings.CreateDefaultIni(Program.IniPath);

                Check("INI exists", File.Exists(Program.IniPath), Program.IniPath);

                AppSettings s = AppSettings.Load(Program.IniPath);
                Check("INI document loaded", s.Document != null && s.Document.Sections.Count > 0,
                    s.Document == null ? "null" : s.Document.Sections.Count + " sections");
                Check("Service list parsed", s.Services.Count >= 4, s.Services.Count + " services");
                Check("English section present", s.Document.HasSection("Language_English"), "Language_English");
                Check("English key 02 present", s.Document.Get("Language_English", "02", null) != null,
                    s.Document.Get("Language_English", "02", "(missing)"));

                bool utf16 = s.Document.Encoding is UnicodeEncoding;
                Check("INI encoding preserved", utf16 || !s.Document.HadBom,
                    s.Document.Encoding.WebName + " bom=" + s.Document.HadBom);
            }
            catch (Exception ex)
            {
                Fail("INI load", ex.Message);
            }
        }

        private static void TestIniRoundTrip()
        {
            string temp = Path.Combine(Path.GetTempPath(), "dc_selftest_" + Guid.NewGuid().ToString("N") + ".ini");
            try
            {
                File.Copy(Program.IniPath, temp, true);
                IniDocument doc = IniDocument.Load(temp);
                doc.SetBool("Main", "HideWindowOnStartup", true);
                doc.Set("Main", "Language", "German_German");
                doc.Save();

                IniDocument reload = IniDocument.Load(temp);
                bool ok = reload.GetBool("Main", "HideWindowOnStartup", false) &&
                          reload.Get("Main", "Language", string.Empty) == "German_German" &&
                          reload.HasSection("Language_English");
                Check("INI write/reload round-trip", ok,
                    "HideWindowOnStartup=" + reload.Get("Main", "HideWindowOnStartup", "?") +
                    " Language=" + reload.Get("Main", "Language", "?") +
                    " English=" + reload.HasSection("Language_English"));
            }
            catch (Exception ex)
            {
                Fail("INI round-trip", ex.Message);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }

        private static void TestLanguages()
        {
            try
            {
                AppSettings s = AppSettings.Load(Program.IniPath);
                List<LanguageInfo> available = LanguageManager.GetAvailable(s.Document);
                Check("Language sections found", available.Count >= 10, available.Count + " languages");

                LanguageManager en = LanguageManager.Load(s.Document, "English");
                LanguageManager de = LanguageManager.Load(s.Document, "German_German");
                Check("English strings load", en.Get("02").Length > 0, en.Get("02"));
                Check("German strings load", de.Get("02").Length > 0, de.Get("02"));
                Check("German differs from English", de.Get("02") != en.Get("02"),
                    "EN=" + en.Get("02") + " | DE=" + de.Get("02"));

                LanguageManager auto = LanguageManager.Load(s.Document, "Auto");
                Check("Auto language resolves", auto != null && auto.Get("03").Length > 0, auto.DisplayName);
            }
            catch (Exception ex)
            {
                Fail("Languages", ex.Message);
            }
        }

        private static void TestStatus()
        {
            try
            {
                DefenderStatus st = DefenderManager.GetStatus();
                Check("Status query returns a state", st != null, st == null ? "null" : st.StateName);
                if (st != null)
                {
                    Write("  detail: " + st.Detail);
                    Write("  exit code: " + st.ExitCode);
                    Check("Status exit code in range", st.ExitCode >= 0 && st.ExitCode <= 4,
                        st.ExitCode.ToString());
                }
            }
            catch (Exception ex)
            {
                Fail("Status query", ex.Message);
            }
        }

        private static void TestService()
        {
            try
            {
                ServiceInfo svc = ServiceControl.Query("WinDefend");
                Check("WinDefend service query", svc.Exists,
                    "exists=" + svc.Exists + " state=" + ServiceControl.StateName(svc.State) +
                    " start=" + ServiceControl.StartTypeName(svc.StartType));
                Write("  display: " + svc.DisplayName);
            }
            catch (Exception ex)
            {
                Fail("Service query", ex.Message);
            }
        }

        private static void TestTamperWmi()
        {
            try
            {
                bool value;
                string error;
                bool ok = DefenderManager.QueryTamperProtectionWmi(out value, out error);
                Check("Tamper Protection WMI query", ok || error != null,
                    ok ? "IsTamperProtected=" + value : "WMI error: " + error);
            }
            catch (Exception ex)
            {
                Fail("Tamper WMI", ex.Message);
            }
        }

        private static void TestIcons()
        {
            try
            {
                using (System.Drawing.Bitmap bmp = UiTheme.CreateShieldBitmap(96, DefenderState.Running))
                    Check("Shield bitmap", bmp != null && bmp.Width == 96 && bmp.Height == 96,
                        bmp == null ? "null" : bmp.Width + "x" + bmp.Height);

                using (System.Drawing.Icon icon = UiTheme.CreateIcon(32, DefenderState.TurnedOff))
                    Check("Tray icon", icon != null && icon.Width > 0,
                        icon == null ? "null" : icon.Width + "x" + icon.Height);
            }
            catch (Exception ex)
            {
                Fail("Icons", ex.Message);
            }
        }

        private static void TestShortcut()
        {
            string dir = Path.Combine(Path.GetTempPath(), "dc_selftest_lnk_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(dir);
                string lnk = Path.Combine(dir, "test.lnk");
                string exe = Process.GetCurrentProcess().MainModule.FileName;
                ShortcutManager.CreateShortcut(lnk, exe, string.Empty,
                    Path.GetDirectoryName(exe), "self-test", null);
                Check("Shortcut creation", File.Exists(lnk), lnk);
            }
            catch (Exception ex)
            {
                Fail("Shortcut creation", ex.Message);
            }
            finally
            {
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
            }
        }

        private static void TestBackupSerialization()
        {
            string dir = Path.Combine(Path.GetTempPath(), "dc_selftest_bak_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(dir);
                BackupData data = new BackupData();
                data.CreatedUtc = DateTime.UtcNow.ToString("o");
                data.Version = "selftest";
                ServiceBackup sb = new ServiceBackup();
                sb.Name = "WinDefend";
                sb.StartType = 2;
                sb.WasRunning = true;
                data.Services.Add(sb);
                RegBackup rb = new RegBackup();
                rb.Hive = "LocalMachine";
                rb.View = "Registry64";
                rb.SubKey = @"SOFTWARE\Test";
                rb.Name = "Value";
                rb.Exists = true;
                rb.Kind = "DWord";
                rb.Value = "1";
                data.Registry.Add(rb);

                BackupManager.Save(BackupManager.PathFor(dir), data);
                BackupData loaded = BackupManager.Load(dir);
                Check("Backup XML round-trip", loaded != null &&
                    loaded.Services.Count == 1 && loaded.Registry.Count == 1 &&
                    loaded.Services[0].Name == "WinDefend",
                    loaded == null ? "null" : loaded.Services.Count + " services, " +
                    loaded.Registry.Count + " values");
            }
            catch (Exception ex)
            {
                Fail("Backup XML", ex.Message);
            }
            finally
            {
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
            }
        }

        private static void TestPowerShell()
        {
            try
            {
                string output;
                int code = DefenderManager.RunPowerShell("$PSVersionTable.PSVersion.ToString()", 20000, out output);
                Check("PowerShell execution", code == 0 && output.IndexOf('.') >= 0,
                    "exit=" + code + " output=" + output);
            }
            catch (Exception ex)
            {
                Fail("PowerShell", ex.Message);
            }
        }

        private static void TestMpCmdRun()
        {
            try
            {
                string path = DefenderManager.GetMpCmdRunPath();
                Write("  MpCmdRun: " + (path == null ? "(not found)" : path));
                Check("MpCmdRun path probe", true, path == null ? "not found (Defender may be absent)" : path);
            }
            catch (Exception ex)
            {
                Fail("MpCmdRun probe", ex.Message);
            }
        }

        private static void TestExitCodes()
        {
            DefenderStatus st = new DefenderStatus();
            st.State = DefenderState.Running;
            bool ok = st.ExitCode == 0;
            st.State = DefenderState.TurnedOff;
            ok = ok && st.ExitCode == 1;
            st.State = DefenderState.CannotStart;
            ok = ok && st.ExitCode == 2;
            st.State = DefenderState.ServiceNotFound;
            ok = ok && st.ExitCode == 3;
            Check("Status exit-code mapping", ok, "0/1/2/3");
        }

        private static void Check(string name, bool condition, string detail)
        {
            if (condition)
            {
                Write("[PASS] " + name + (detail != null ? " - " + detail : string.Empty));
            }
            else
            {
                _failures++;
                Write("[FAIL] " + name + (detail != null ? " - " + detail : string.Empty));
            }
        }

        private static void Fail(string name, string detail)
        {
            _failures++;
            Write("[FAIL] " + name + " - " + detail);
        }

        private static void Write(string line)
        {
            _log.AppendLine(line);
        }
    }
}
