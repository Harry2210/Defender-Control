using System;
using System.Collections.Generic;
using System.Globalization;

namespace DefenderControlRebuild.Core
{
    public class LanguageInfo
    {
        public string Suffix;      // e.g. "German_German"
        public string SectionName; // e.g. "Language_German_German"
        public string DisplayName; // e.g. "German German"
        public string Translator;
    }

    /// <summary>
    /// Loads UI strings from [Language_*] sections. Missing keys fall back to English.
    /// The original file ships 50 language sections; we keep that format.
    /// </summary>
    public class LanguageManager
    {
        public const string EnglishSection = "Language_English";

        private readonly Dictionary<string, string> _values =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _fallback =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public string SectionName { get; private set; }
        public string DisplayName { get; private set; }
        public string Translator { get; private set; }

        // The 24 strings used by the original UI, in English.
        private static readonly string[] EnglishKeys =
        {
            "01","02","03","04","05","06","07","08","09","10","11","12",
            "13","14","15","16","17","18","19","20","21","22","23","24"
        };

        private static readonly string[] EnglishText =
        {
            "Turn Windows Defender off or on with administrator rights",
            "Windows Defender is running",
            "Windows Defender is turned off",
            "Windows Defender cannot be started",
            "Windows Defender service not found",
            "Real-time protection is turned off",
            "&Disable Windows Defender",
            "&Enable Windows Defender",
            "&Open Security Center",
            "&Menu ...",
            "&Defender Settings",
            "&Hide Window on Startup",
            "&Hide When Minimized",
            "Add it to the &Exclusions List",
            "&Refresh",
            "&Command Line Info",
            "&Donate",
            "&Contact",
            "&HomePage",
            "&About",
            "&Show Defender Control",
            "&Exit Defender Control",
            "Please Wait ...",
            "In order to continue processing, you have to manually turn off the tamper protection.\n Do you want to turn off it?"
        };

        public static Dictionary<string, string> GetEnglishDefaults()
        {
            Dictionary<string, string> d =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < EnglishKeys.Length; i++)
                d[EnglishKeys[i]] = EnglishText[i];
            return d;
        }

        public static LanguageManager Load(IniDocument doc, string setting)
        {
            LanguageManager lm = new LanguageManager();
            lm._fallback.Clear();
            foreach (KeyValuePair<string, string> kv in GetEnglishDefaults())
                lm._fallback[kv.Key] = kv.Value;

            List<LanguageInfo> available = GetAvailable(doc);
            LanguageInfo chosen = null;

            if (!string.IsNullOrEmpty(setting) && !setting.Equals("Auto", StringComparison.OrdinalIgnoreCase))
            {
                foreach (LanguageInfo li in available)
                {
                    if (string.Equals(li.Suffix, setting, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(li.SectionName, setting, StringComparison.OrdinalIgnoreCase))
                    {
                        chosen = li;
                        break;
                    }
                }
            }

            if (chosen == null)
                chosen = MatchCulture(available, CultureInfo.CurrentUICulture);

            if (chosen == null)
            {
                foreach (LanguageInfo li in available)
                {
                    if (string.Equals(li.SectionName, EnglishSection, StringComparison.OrdinalIgnoreCase))
                    {
                        chosen = li;
                        break;
                    }
                }
            }

            if (chosen == null)
            {
                lm.SectionName = EnglishSection;
                lm.DisplayName = "English";
                lm.Translator = "BlueLife";
                lm._values.Clear();
                foreach (KeyValuePair<string, string> kv in lm._fallback)
                    lm._values[kv.Key] = kv.Value;
                return lm;
            }

            lm.SectionName = chosen.SectionName;
            lm.DisplayName = chosen.DisplayName;
            lm.Translator = chosen.Translator;
            lm.LoadSection(doc, chosen.SectionName);
            return lm;
        }

        private void LoadSection(IniDocument doc, string section)
        {
            _values.Clear();
            foreach (string key in EnglishKeys)
            {
                string v = doc.Get(section, key, null);
                if (v == null)
                    v = _fallback.ContainsKey(key) ? _fallback[key] : string.Empty;
                _values[key] = v;
            }
            string tr = doc.Get(section, "Translator", null);
            if (tr != null)
                Translator = tr;
        }

        public string Get(string key)
        {
            string v;
            if (_values.TryGetValue(key, out v) && !string.IsNullOrEmpty(v))
                return v;
            if (_fallback.TryGetValue(key, out v))
                return v;
            return "[" + key + "]";
        }

        public string Format(string key, params object[] args)
        {
            try { return string.Format(Get(key), args); }
            catch { return Get(key); }
        }

        public static List<LanguageInfo> GetAvailable(IniDocument doc)
        {
            List<LanguageInfo> list = new List<LanguageInfo>();
            foreach (IniSection s in doc.Sections)
            {
                if (!s.Name.StartsWith("Language_", StringComparison.OrdinalIgnoreCase))
                    continue;
                LanguageInfo li = new LanguageInfo();
                li.SectionName = s.Name;
                li.Suffix = s.Name.Substring("Language_".Length);
                li.DisplayName = li.Suffix.Replace('_', ' ');
                li.Translator = doc.Get(s.Name, "Translator", string.Empty);
                list.Add(li);
            }

            list.Sort(delegate(LanguageInfo a, LanguageInfo b)
            {
                if (string.Equals(a.Suffix, "English", StringComparison.OrdinalIgnoreCase)) return -1;
                if (string.Equals(b.Suffix, "English", StringComparison.OrdinalIgnoreCase)) return 1;
                return string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase);
            });
            return list;
        }

        private static LanguageInfo MatchCulture(List<LanguageInfo> available, CultureInfo ci)
        {
            if (available == null || available.Count == 0 || ci == null)
                return null;

            string english = StripRegion(ci.EnglishName); // "German (Germany)" -> "German"
            string native = StripRegion(ci.NativeName);   // "Deutsch (Deutschland)" -> "Deutsch"
            string two = ci.TwoLetterISOLanguageName;

            // 1) Exact English-language prefix, preferring a native-name match.
            LanguageInfo best = null;
            int bestScore = -1;
            foreach (LanguageInfo li in available)
            {
                int score = -1;
                string suffix = li.Suffix;
                if (StartsWithWord(suffix, english)) score = 50;
                else if (StartsWithWord(suffix, native)) score = 45;
                else if (suffix.IndexOf(english, StringComparison.OrdinalIgnoreCase) >= 0) score = 20;

                if (score >= 0)
                {
                    // Prefer a section that also carries the native name.
                    if (native.Length > 0 && suffix.IndexOf(native, StringComparison.OrdinalIgnoreCase) >= 0)
                        score += 10;
                    // Prefer exact "German_German" over "German_German_2".
                    if (string.Equals(suffix, english + "_" + english, StringComparison.OrdinalIgnoreCase))
                        score += 5;
                }
                if (score > bestScore)
                {
                    bestScore = score;
                    best = li;
                }
            }
            if (best != null)
                return best;

            // 2) Two-letter code aliases for languages whose section names differ.
            string alias = null;
            switch (two)
            {
                case "zh": alias = "Chinese"; break;
                case "pt": alias = "Portuguese"; break;
                case "cs": alias = "Czech"; break;
                case "da": alias = "Danish"; break;
                case "el": alias = "Greek"; break;
                case "fa": alias = "Persian"; break;
                case "he": alias = "Hebrew"; break;
                case "ja": alias = "Japanese"; break;
                case "ko": alias = "Korean"; break;
                case "uk": alias = "Ukrainian"; break;
                case "vi": alias = "Vietnamese"; break;
                case "id": alias = "Indonesian"; break;
                case "sr": alias = "Serbian"; break;
                case "hr": alias = "Croatian"; break;
                case "sk": alias = "Slovak"; break;
                case "sl": alias = "Slovenian"; break;
                case "bg": alias = "Bulgarian"; break;
                case "ro": alias = "Romanian"; break;
                case "hu": alias = "Hungarian"; break;
                case "fi": alias = "Finnish"; break;
                case "no": alias = "Norwegian"; break;
                case "nl": alias = "Dutch"; break;
                case "pl": alias = "Polish"; break;
                case "ar": alias = "Arabic"; break;
                case "th": alias = "Thai"; break;
            }
            if (alias != null)
            {
                foreach (LanguageInfo li in available)
                    if (li.Suffix.StartsWith(alias, StringComparison.OrdinalIgnoreCase))
                        return li;
            }
            return null;
        }

        private static string StripRegion(string name)
        {
            if (string.IsNullOrEmpty(name))
                return string.Empty;
            int p = name.IndexOf(" (", StringComparison.Ordinal);
            return p > 0 ? name.Substring(0, p) : name;
        }

        private static bool StartsWithWord(string text, string word)
        {
            if (string.IsNullOrEmpty(word))
                return false;
            if (!text.StartsWith(word, StringComparison.OrdinalIgnoreCase))
                return false;
            return text.Length == word.Length || text[word.Length] == '_' || text[word.Length] == ' ';
        }
    }
}
