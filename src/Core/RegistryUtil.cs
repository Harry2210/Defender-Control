using System;
using System.Globalization;
using Microsoft.Win32;

namespace DefenderControlRebuild.Core
{
    public static class RegistryUtil
    {
        public static bool ReadValue(
            RegistryHive hive, RegistryView view, string subKey, string name,
            out object value, out bool exists, out RegistryValueKind kind)
        {
            value = null;
            exists = false;
            kind = RegistryValueKind.Unknown;

            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view))
                using (RegistryKey key = baseKey.OpenSubKey(subKey, false))
                {
                    if (key == null)
                        return true;

                    string[] names = key.GetValueNames();
                    foreach (string n in names)
                    {
                        if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase))
                        {
                            exists = true;
                            kind = key.GetValueKind(n);
                            value = key.GetValue(n, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                            return true;
                        }
                    }
                    return true;
                }
            }
            catch (Exception ex)
            {
                Logger.Exception("RegistryUtil.ReadValue " + subKey + "\\" + name, ex);
                return false;
            }
        }

        public static int ReadDword(RegistryHive hive, RegistryView view, string subKey, string name, int defaultValue)
        {
            object value;
            bool exists;
            RegistryValueKind kind;
            if (!ReadValue(hive, view, subKey, name, out value, out exists, out kind) || !exists || value == null)
                return defaultValue;
            try
            {
                if (kind == RegistryValueKind.DWord)
                    return unchecked((int)Convert.ToUInt32(value, CultureInfo.InvariantCulture));
                return Convert.ToInt32(value, CultureInfo.InvariantCulture);
            }
            catch
            {
                return defaultValue;
            }
        }

        public static string ReadString(RegistryHive hive, RegistryView view, string subKey, string name, string defaultValue)
        {
            object value;
            bool exists;
            RegistryValueKind kind;
            if (!ReadValue(hive, view, subKey, name, out value, out exists, out kind) || !exists || value == null)
                return defaultValue;
            return value.ToString();
        }

        public static bool WriteValue(
            RegistryHive hive, RegistryView view, string subKey, string name,
            object value, RegistryValueKind kind, out string error)
        {
            error = null;
            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view))
                using (RegistryKey key = baseKey.CreateSubKey(subKey))
                {
                    if (key == null)
                    {
                        error = "could not open/create key " + subKey;
                        return false;
                    }
                    key.SetValue(name, value, kind);
                    return true;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Logger.Exception("RegistryUtil.WriteValue " + subKey + "\\" + name, ex);
                return false;
            }
        }

        public static bool DeleteValue(
            RegistryHive hive, RegistryView view, string subKey, string name, out string error)
        {
            error = null;
            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view))
                using (RegistryKey key = baseKey.OpenSubKey(subKey, true))
                {
                    if (key == null)
                        return true;
                    string[] names = key.GetValueNames();
                    bool found = false;
                    foreach (string n in names)
                        if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase))
                            found = true;
                    if (found)
                        key.DeleteValue(name, false);
                    return true;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Logger.Exception("RegistryUtil.DeleteValue " + subKey + "\\" + name, ex);
                return false;
            }
        }

        public static bool KeyExists(RegistryHive hive, RegistryView view, string subKey)
        {
            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view))
                using (RegistryKey key = baseKey.OpenSubKey(subKey, false))
                    return key != null;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Deletes a key only if it has no values and no subkeys (used to clean up policy keys we created).</summary>
        public static bool DeleteKeyIfEmpty(RegistryHive hive, RegistryView view, string subKey)
        {
            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view))
                using (RegistryKey key = baseKey.OpenSubKey(subKey, true))
                {
                    if (key == null)
                        return true;
                    if (key.ValueCount != 0 || key.SubKeyCount != 0)
                        return false;
                }
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view))
                {
                    baseKey.DeleteSubKey(subKey, false);
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static string ValueToString(object value, RegistryValueKind kind)
        {
            if (value == null)
                return string.Empty;
            switch (kind)
            {
                case RegistryValueKind.DWord:
                    return Convert.ToUInt32(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
                case RegistryValueKind.QWord:
                    return Convert.ToUInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
                case RegistryValueKind.Binary:
                    return Convert.ToBase64String((byte[])value);
                case RegistryValueKind.MultiString:
                    return string.Join("\n", (string[])value);
                default:
                    return value.ToString();
            }
        }

        public static object StringToValue(string text, RegistryValueKind kind)
        {
            switch (kind)
            {
                case RegistryValueKind.DWord:
                    return unchecked((int)uint.Parse(text, CultureInfo.InvariantCulture));
                case RegistryValueKind.QWord:
                    return unchecked((long)ulong.Parse(text, CultureInfo.InvariantCulture));
                case RegistryValueKind.Binary:
                    return Convert.FromBase64String(text);
                case RegistryValueKind.MultiString:
                    return text.Length == 0 ? new string[0] : text.Split('\n');
                case RegistryValueKind.ExpandString:
                    return text;
                case RegistryValueKind.String:
                    return text;
                default:
                    return text;
            }
        }
    }
}
