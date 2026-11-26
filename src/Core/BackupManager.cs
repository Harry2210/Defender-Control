using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Xml;
using System.Xml.Serialization;
using Microsoft.Win32;

namespace DefenderControlRebuild.Core
{
    /// <summary>A registry value the disable/enable workflow touches.</summary>
    public class RegSpec
    {
        public RegistryHive Hive;
        public RegistryView View;
        public string SubKey;
        public string Name;
        public object DisableValue;
        public object EnableValue; // null means "delete" when no backup exists
        public bool SkipOnEnableWithoutBackup;

        public RegSpec(RegistryHive hive, RegistryView view, string subKey, string name,
                       object disableValue, object enableValue, bool skipOnEnableWithoutBackup)
        {
            Hive = hive;
            View = view;
            SubKey = subKey;
            Name = name;
            DisableValue = disableValue;
            EnableValue = enableValue;
            SkipOnEnableWithoutBackup = skipOnEnableWithoutBackup;
        }
    }

    public class ServiceBackup
    {
        public string Name;
        public uint StartType;
        public bool WasRunning;
    }

    public class RegBackup
    {
        public string Hive;
        public string View;
        public string SubKey;
        public string Name;
        public bool Exists;
        public string Kind;
        public string Value;
    }

    public class IfeoBackup
    {
        public string View;
        public string Exe;
        public bool Exists;
        public string Debugger;
    }

    [XmlRoot("DefenderControlBackup")]
    public class BackupData
    {
        public string CreatedUtc;
        public string Version;
        public List<ServiceBackup> Services = new List<ServiceBackup>();
        public List<RegBackup> Registry = new List<RegBackup>();
        public List<IfeoBackup> Ifeo = new List<IfeoBackup>();
        public bool ToastExists;
        public int ToastValue;
        public bool SecurityHealthSystrayRunning;
    }

    /// <summary>
    /// Captures the pre-disable state so "Enable" can restore exactly what was there,
    /// rather than guessing Microsoft defaults.
    /// </summary>
    public static class BackupManager
    {
        public const string BackupFileName = "DefenderControl.backup.xml";
        public const string RestoredFileName = "DefenderControl.backup.restored.xml";

        public const string ToastKey =
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Notifications\Settings\Windows.SystemToast.SecurityAndMaintenance";

        public static readonly string[] BlockIfeoExes =
        {
            "MpCmdRun.exe"
        };

        public static readonly string[] IfeoExes =
        {
            "MpCmdRun.exe",
            "MSASCui.exe",
            "MSASCuiL.exe",
            "SecHealthUI.exe",
            "SecurityHealthSystray.exe"
        };

        public static string PathFor(string baseDir)
        {
            return Path.Combine(baseDir, BackupFileName);
        }

        public static string ArchivePathFor(string baseDir)
        {
            return Path.Combine(baseDir, RestoredFileName);
        }

        public static bool Exists(string baseDir)
        {
            return File.Exists(PathFor(baseDir));
        }

        public static bool CreateIfMissing(
            string baseDir, AppSettings settings, IList<RegSpec> specs,
            out BackupData data, out bool created, out string error)
        {
            data = null;
            created = false;
            error = null;

            string path = PathFor(baseDir);
            if (File.Exists(path))
            {
                try
                {
                    data = Load(baseDir);
                    return data != null;
                }
                catch (Exception ex)
                {
                    error = "existing backup is unreadable: " + ex.Message;
                    return false;
                }
            }

            try
            {
                data = new BackupData();
                data.CreatedUtc = DateTime.UtcNow.ToString("o");
                data.Version = "1.0";

                foreach (ServiceSetting ss in settings.Services)
                {
                    ServiceInfo info = ServiceControl.Query(ss.Name);
                    ServiceBackup sb = new ServiceBackup();
                    sb.Name = ss.Name;
                    sb.StartType = (info.Exists && info.StartType != 0xFFFFFFFF)
                        ? info.StartType : (uint)ss.OriginalStart;
                    sb.WasRunning = info.IsRunning;
                    data.Services.Add(sb);
                }

                HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (RegSpec spec in specs)
                {
                    string id = spec.Hive + "|" + spec.View + "|" + spec.SubKey + "|" + spec.Name;
                    if (!seen.Add(id))
                        continue;

                    object value;
                    bool exists;
                    RegistryValueKind kind;
                    RegistryUtil.ReadValue(spec.Hive, spec.View, spec.SubKey, spec.Name,
                        out value, out exists, out kind);

                    RegBackup rb = new RegBackup();
                    rb.Hive = spec.Hive.ToString();
                    rb.View = spec.View.ToString();
                    rb.SubKey = spec.SubKey;
                    rb.Name = spec.Name;
                    rb.Exists = exists;
                    rb.Kind = kind.ToString();
                    rb.Value = exists ? RegistryUtil.ValueToString(value, kind) : null;
                    data.Registry.Add(rb);
                }

                foreach (string exe in IfeoExes)
                {
                    foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                    {
                        string sub = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\" + exe;
                        object value;
                        bool exists;
                        RegistryValueKind kind;
                        RegistryUtil.ReadValue(RegistryHive.LocalMachine, view, sub, "Debugger",
                            out value, out exists, out kind);

                        IfeoBackup ib = new IfeoBackup();
                        ib.View = view.ToString();
                        ib.Exe = exe;
                        ib.Exists = exists;
                        ib.Debugger = exists && value != null ? value.ToString() : null;
                        data.Ifeo.Add(ib);
                    }
                }

                object toastValue;
                bool toastExists;
                RegistryValueKind toastKind;
                RegistryUtil.ReadValue(RegistryHive.CurrentUser, RegistryView.Default, ToastKey, "Enabled",
                    out toastValue, out toastExists, out toastKind);
                data.ToastExists = toastExists;
                data.ToastValue = 0;
                if (toastExists)
                {
                    try { data.ToastValue = Convert.ToInt32(toastValue); }
                    catch { data.ToastValue = 0; }
                }

                try { data.SecurityHealthSystrayRunning = Process.GetProcessesByName("SecurityHealthSystray").Length > 0; }
                catch { data.SecurityHealthSystrayRunning = false; }

                Save(path, data);
                created = true;
                Logger.Log("Backup created: " + path);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Logger.Exception("BackupManager.CreateIfMissing", ex);
                data = null;
                return false;
            }
        }

        public static BackupData Load(string baseDir)
        {
            string path = PathFor(baseDir);
            if (!File.Exists(path))
                return null;

            using (FileStream fs = File.OpenRead(path))
            {
                XmlSerializer ser = new XmlSerializer(typeof(BackupData));
                return (BackupData)ser.Deserialize(fs);
            }
        }

        public static void Save(string path, BackupData data)
        {
            string temp = path + ".tmp";
            XmlWriterSettings ws = new XmlWriterSettings();
            ws.Indent = true;
            ws.Encoding = new UTF8Encoding(false);

            using (XmlWriter writer = XmlWriter.Create(temp, ws))
            {
                XmlSerializer ser = new XmlSerializer(typeof(BackupData));
                ser.Serialize(writer, data);
            }

            File.Copy(temp, path, true);
            File.Delete(temp);
        }

        public static bool Archive(string baseDir, out string archivedPath)
        {
            archivedPath = null;
            try
            {
                string source = PathFor(baseDir);
                if (!File.Exists(source))
                    return false;
                string dest = ArchivePathFor(baseDir);
                File.Copy(source, dest, true);
                File.Delete(source);
                archivedPath = dest;
                return true;
            }
            catch (Exception ex)
            {
                Logger.Exception("BackupManager.Archive", ex);
                return false;
            }
        }

        public static RegistryHive ParseHive(string text)
        {
            return (RegistryHive)Enum.Parse(typeof(RegistryHive), text, true);
        }

        public static RegistryView ParseView(string text)
        {
            return (RegistryView)Enum.Parse(typeof(RegistryView), text, true);
        }

        public static RegistryValueKind ParseKind(string text)
        {
            if (string.IsNullOrEmpty(text))
                return RegistryValueKind.String;
            try { return (RegistryValueKind)Enum.Parse(typeof(RegistryValueKind), text, true); }
            catch { return RegistryValueKind.String; }
        }
    }
}
