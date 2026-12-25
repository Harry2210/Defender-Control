using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace DefenderControlRebuild.Core
{
    public class ServiceSetting
    {
        public string Name;
        public int OriginalStart;
        public int DisabledStart;

        public ServiceSetting(string name, int originalStart, int disabledStart)
        {
            Name = name;
            OriginalStart = originalStart;
            DisabledStart = disabledStart;
        }
    }

    /// <summary>Reads/writes [Main] and [Service_List] while preserving all language sections.</summary>
    public class AppSettings
    {
        public string IniPath;
        public IniDocument Document;

        public string Language = "Auto";
        public bool HideWindowOnStartup;
        public bool HideWhenMinimized;
        public bool ManageSettingsShortcut = false;
        public int TamperVersion = 1;
        public bool BlockMpcmdrun = true;

        // Rebuild-only safety options (written to [Main] on first save).
        public bool ConfirmDisable = false;
        public bool HideSecurityTray = true;
        public bool DisableSecurityNotifications = true;

        public List<ServiceSetting> Services = new List<ServiceSetting>();

        public string BaseDir
        {
            get { return Path.GetDirectoryName(IniPath); }
        }

        public static AppSettings Load(string path)
        {
            AppSettings s = new AppSettings();
            s.IniPath = path;
            s.Document = IniDocument.Load(path);

            s.Language = s.Document.Get("Main", "Language", "Auto");
            s.HideWindowOnStartup = s.Document.GetBool("Main", "HideWindowOnStartup", false);
            s.HideWhenMinimized = s.Document.GetBool("Main", "HideWhenMinimized", false);
            s.ManageSettingsShortcut = s.Document.GetBool("Main", "ManageSettingsShortcut", true);
            s.TamperVersion = s.Document.GetInt("Main", "TamperVersion", 1);
            s.BlockMpcmdrun = s.Document.GetBool("Main", "BlockMpcmdrun", true);
            s.ConfirmDisable = s.Document.GetBool("Main", "ConfirmDisable", true);
            s.HideSecurityTray = s.Document.GetBool("Main", "HideSecurityTray", true);
            s.DisableSecurityNotifications = s.Document.GetBool("Main", "DisableSecurityNotifications", true);

            s.Services = ParseServices(s.Document);
            if (s.Services.Count == 0)
                s.Services = DefaultServices();

            return s;
        }

        public void Save()
        {
            Document.Set("Main", "Language", Language);
            Document.SetBool("Main", "HideWindowOnStartup", HideWindowOnStartup);
            Document.SetBool("Main", "HideWhenMinimized", HideWhenMinimized);
            Document.SetBool("Main", "ManageSettingsShortcut", ManageSettingsShortcut);
            Document.SetInt("Main", "TamperVersion", TamperVersion);
            Document.SetBool("Main", "BlockMpcmdrun", BlockMpcmdrun);
            Document.SetBool("Main", "ConfirmDisable", ConfirmDisable);
            Document.SetBool("Main", "HideSecurityTray", HideSecurityTray);
            Document.SetBool("Main", "DisableSecurityNotifications", DisableSecurityNotifications);

            IniSection svc = Document.FindSection("Service_List");
            if (svc == null)
            {
                svc = Document.GetOrAddSection("Service_List");
                foreach (ServiceSetting ss in Services)
                    svc.Lines.Add(ss.Name + "=" + ss.OriginalStart + "," + ss.DisabledStart);
            }

            Document.Save();
        }

        public static List<ServiceSetting> DefaultServices()
        {
            List<ServiceSetting> list = new List<ServiceSetting>();
            list.Add(new ServiceSetting("WinDefend", 2, 4));
            list.Add(new ServiceSetting("WdFilter", 0, 4));
            list.Add(new ServiceSetting("WdNisDrv", 3, 4));
            list.Add(new ServiceSetting("WdNisSvc", 3, 4));
            return list;
        }

        private static List<ServiceSetting> ParseServices(IniDocument doc)
        {
            List<ServiceSetting> list = new List<ServiceSetting>();
            IniSection s = doc.FindSection("Service_List");
            if (s == null)
                return list;

            foreach (string raw in s.Lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == ';' || line[0] == '#')
                    continue;
                int eq = line.IndexOf('=');
                if (eq <= 0)
                    continue;
                string name = line.Substring(0, eq).Trim();
                string value = line.Substring(eq + 1).Trim();
                string[] parts = value.Split(',');
                if (parts.Length < 2)
                    continue;
                int original, disabled;
                if (!int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out original))
                    continue;
                if (!int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out disabled))
                    continue;
                if (name.Length == 0)
                    continue;
                list.Add(new ServiceSetting(name, original, disabled));
            }

            // Ensure the core service is always present.
            bool hasWinDefend = false;
            foreach (ServiceSetting ss in list)
                if (string.Equals(ss.Name, "WinDefend", StringComparison.OrdinalIgnoreCase))
                    hasWinDefend = true;
            if (!hasWinDefend)
                list.Insert(0, new ServiceSetting("WinDefend", 2, 4));

            return list;
        }

        /// <summary>Creates a self-contained INI with English strings when the original file is absent.</summary>
        public static void CreateDefaultIni(string path)
        {
            IniDocument doc = new IniDocument();
            doc.GetOrAddSection("Main");
            doc.Set("Main", "Language", "Auto");
            doc.SetBool("Main", "HideWindowOnStartup", false);
            doc.SetBool("Main", "HideWhenMinimized", false);
            doc.SetBool("Main", "ManageSettingsShortcut", true);
            doc.SetInt("Main", "TamperVersion", 1);
            doc.SetBool("Main", "BlockMpcmdrun", true);
            doc.SetBool("Main", "ConfirmDisable", true);
            doc.SetBool("Main", "HideSecurityTray", true);
            doc.SetBool("Main", "DisableSecurityNotifications", true);

            IniSection svc = doc.GetOrAddSection("Service_List");
            foreach (ServiceSetting ss in DefaultServices())
                svc.Lines.Add(ss.Name + "=" + ss.OriginalStart + "," + ss.DisabledStart);

            doc.GetOrAddSection(LanguageManager.EnglishSection);
            doc.Set(LanguageManager.EnglishSection, "Translator", "BlueLife");
            foreach (KeyValuePair<string, string> kv in LanguageManager.GetEnglishDefaults())
                doc.Set(LanguageManager.EnglishSection, kv.Key, kv.Value);

            doc.SaveAs(path);
        }
    }
}
