using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace DefenderControlRebuild.Core
{
    /// <summary>One INI section, preserving raw lines so unrelated content survives a rewrite.</summary>
    public class IniSection
    {
        public string Name;
        public List<string> Lines = new List<string>();

        public IniSection(string name)
        {
            Name = name;
        }
    }

    /// <summary>
    /// Small, quote-aware INI reader/writer. The original dControl.ini is UTF-16LE,
    /// so encoding and BOM are detected and preserved on save.
    /// </summary>
    public class IniDocument
    {
        private readonly List<IniSection> _sections = new List<IniSection>();
        private readonly List<string> _preamble = new List<string>();

        public IList<IniSection> Sections { get { return _sections; } }
        public Encoding Encoding { get; private set; }
        public bool HadBom { get; private set; }
        public string Path { get; private set; }

        public IniDocument()
        {
            Encoding = new UnicodeEncoding(false, true);
            HadBom = true;
        }

        public static IniDocument Load(string path)
        {
            IniDocument doc = new IniDocument();
            doc.Path = path;
            if (!File.Exists(path))
                return doc;

            byte[] bytes = File.ReadAllBytes(path);
            Encoding enc = new UTF8Encoding(false);
            int skip = 0;
            bool bom = false;

            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                enc = new UnicodeEncoding(false, true);
                skip = 2;
                bom = true;
            }
            else if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                enc = new UnicodeEncoding(true, true);
                skip = 2;
                bom = true;
            }
            else if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                enc = new UTF8Encoding(true);
                skip = 3;
                bom = true;
            }
            else if (bytes.Length >= 4 && bytes[0] != 0 && bytes[1] == 0 && bytes[2] != 0 && bytes[3] == 0)
            {
                // UTF-16LE without a BOM (common for older INI files).
                enc = new UnicodeEncoding(false, false);
            }

            string text = enc.GetString(bytes, skip, bytes.Length - skip);
            doc.Encoding = enc;
            doc.HadBom = bom;
            doc.Parse(text);
            return doc;
        }

        private void Parse(string text)
        {
            text = text.Replace("\r\n", "\n").Replace('\r', '\n');
            string[] lines = text.Split('\n');
            IniSection current = null;

            foreach (string line in lines)
            {
                string trimmed = line.Trim();
                if (trimmed.Length >= 2 && trimmed[0] == '[' && trimmed[trimmed.Length - 1] == ']')
                {
                    string name = trimmed.Substring(1, trimmed.Length - 2).Trim();
                    current = new IniSection(name);
                    _sections.Add(current);
                    continue;
                }

                if (current == null)
                    _preamble.Add(line);
                else
                    current.Lines.Add(line);
            }
        }

        public IniSection FindSection(string name)
        {
            foreach (IniSection s in _sections)
                if (string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))
                    return s;
            return null;
        }

        public IniSection GetOrAddSection(string name)
        {
            IniSection s = FindSection(name);
            if (s != null)
                return s;
            s = new IniSection(name);
            _sections.Add(s);
            return s;
        }

        public bool HasSection(string name)
        {
            return FindSection(name) != null;
        }

        public string Get(string section, string key, string defaultValue)
        {
            IniSection s = FindSection(section);
            if (s == null)
                return defaultValue;

            foreach (string raw in s.Lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == ';' || line[0] == '#')
                    continue;
                int eq = line.IndexOf('=');
                if (eq <= 0)
                    continue;
                if (string.Equals(line.Substring(0, eq).Trim(), key, StringComparison.OrdinalIgnoreCase))
                    return Unquote(line.Substring(eq + 1).Trim());
            }
            return defaultValue;
        }

        public int GetInt(string section, string key, int defaultValue)
        {
            string s = Get(section, key, null);
            int v;
            if (s != null && int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v))
                return v;
            return defaultValue;
        }

        public bool GetBool(string section, string key, bool defaultValue)
        {
            string s = Get(section, key, null);
            if (s == null)
                return defaultValue;
            s = s.Trim();
            if (s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase) || s.Equals("yes", StringComparison.OrdinalIgnoreCase))
                return true;
            if (s == "0" || s.Equals("false", StringComparison.OrdinalIgnoreCase) || s.Equals("no", StringComparison.OrdinalIgnoreCase))
                return false;
            return defaultValue;
        }

        public void Set(string section, string key, string value)
        {
            IniSection s = GetOrAddSection(section);
            string formatted = FormatValue(value);

            for (int i = 0; i < s.Lines.Count; i++)
            {
                string line = s.Lines[i].Trim();
                if (line.Length == 0 || line[0] == ';' || line[0] == '#')
                    continue;
                int eq = line.IndexOf('=');
                if (eq <= 0)
                    continue;
                if (string.Equals(line.Substring(0, eq).Trim(), key, StringComparison.OrdinalIgnoreCase))
                {
                    s.Lines[i] = key + "=" + formatted;
                    return;
                }
            }

            s.Lines.Add(key + "=" + formatted);
        }

        public void SetBool(string section, string key, bool value)
        {
            Set(section, key, value ? "1" : "0");
        }

        public void SetInt(string section, string key, int value)
        {
            Set(section, key, value.ToString(CultureInfo.InvariantCulture));
        }

        public bool Remove(string section, string key)
        {
            IniSection s = FindSection(section);
            if (s == null)
                return false;
            for (int i = 0; i < s.Lines.Count; i++)
            {
                string line = s.Lines[i].Trim();
                if (line.Length == 0 || line[0] == ';' || line[0] == '#')
                    continue;
                int eq = line.IndexOf('=');
                if (eq <= 0)
                    continue;
                if (string.Equals(line.Substring(0, eq).Trim(), key, StringComparison.OrdinalIgnoreCase))
                {
                    s.Lines.RemoveAt(i);
                    return true;
                }
            }
            return false;
        }

        public void Save()
        {
            if (string.IsNullOrEmpty(Path))
                throw new InvalidOperationException("IniDocument.Path is not set.");
            SaveAs(Path);
        }

        public void SaveAs(string path)
        {
            StringBuilder sb = new StringBuilder();
            foreach (string line in _preamble)
                sb.Append(line).Append("\r\n");

            foreach (IniSection s in _sections)
            {
                sb.Append('[').Append(s.Name).Append(']').Append("\r\n");
                foreach (string line in s.Lines)
                    sb.Append(line).Append("\r\n");
            }

            File.WriteAllText(path, sb.ToString(), Encoding);
            Path = path;
        }

        private static string Unquote(string value)
        {
            if (value.Length >= 2 && value[0] == '"' && value[value.Length - 1] == '"')
                value = value.Substring(1, value.Length - 2);
            return Unescape(value);
        }

        private static string Unescape(string value)
        {
            if (value.IndexOf('\\') < 0)
                return value;
            StringBuilder sb = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c == '\\' && i + 1 < value.Length)
                {
                    char n = value[i + 1];
                    if (n == 'n') { sb.Append('\n'); i++; continue; }
                    if (n == 'r') { sb.Append('\r'); i++; continue; }
                    if (n == 't') { sb.Append('\t'); i++; continue; }
                    if (n == '\\') { sb.Append('\\'); i++; continue; }
                    if (n == '"') { sb.Append('"'); i++; continue; }
                }
                sb.Append(c);
            }
            return sb.ToString();
        }

        private static string FormatValue(string value)
        {
            if (value == null)
                value = string.Empty;

            bool needsQuotes = value.Length > 0 &&
                (char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[value.Length - 1]) ||
                 value.IndexOf(';') >= 0 || value.IndexOf('#') >= 0 || value.IndexOf('=') >= 0 ||
                 value.IndexOf('"') >= 0 || value.IndexOf('\n') >= 0 || value.IndexOf('\r') >= 0);

            string escaped = value.Replace("\\", "\\\\").Replace("\"", "\\\"")
                                  .Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");

            return needsQuotes ? "\"" + escaped + "\"" : escaped;
        }
    }
}
