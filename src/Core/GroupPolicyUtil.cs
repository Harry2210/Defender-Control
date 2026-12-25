using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace DefenderControlRebuild.Core
{
    /// <summary>
    /// Reads and updates Local Group Policy files (Machine\Registry.pol and gpt.ini)
    /// so RefreshPolicyEx applies or removes Defender policies as genuine local GPOs,
    /// matching Sordum Defender Control v2.1.
    /// </summary>
    public static class GroupPolicyUtil
    {
        private static readonly byte[] PolHeader = new byte[] { 0x50, 0x52, 0x65, 0x67, 0x01, 0x00, 0x00, 0x00 };

        private const string PolicySubKey = @"Software\Policies\Microsoft\Windows Defender";
        private const string UserExtGuids = "[{35378EAC-683F-11D2-A89A-00C04FBBCFA2}{0F6B957E-509E-11D1-A7CC-0000F87571E3}]";
        private const string MachineExtGuids = "[{35378EAC-683F-11D2-A89A-00C04FBBCFA2}{00000000-0000-0000-0000-000000000000}{0F6B957F-509E-11D1-A7CC-0000F87571E3}]";

        private class PolEntry
        {
            public string Key;
            public string Value;
            public uint Type;
            public byte[] Data;
        }

        public static bool ApplyDefenderPolicy(bool disable, OperationResult r)
        {
            try
            {
                string sys32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
                string gpDir = Path.Combine(sys32, "GroupPolicy");
                string machineDir = Path.Combine(gpDir, "Machine");
                string userDir = Path.Combine(gpDir, "User");
                string machinePol = Path.Combine(machineDir, "Registry.pol");
                string gptIni = Path.Combine(gpDir, "gpt.ini");

                EnsureDirectoryNormal(gpDir);
                EnsureDirectoryNormal(machineDir);
                EnsureDirectoryNormal(userDir);
                ClearFileAttributes(machinePol);
                ClearFileAttributes(gptIni);

                List<PolEntry> entries = ReadPol(machinePol);
                entries = FilterOutDefenderEntries(entries);

                if (disable)
                {
                    entries.Add(MakeDwordEntry(PolicySubKey, "DisableAntiSpyware", 1));
                    entries.Add(MakeDwordEntry(PolicySubKey, "DisableAntiVirus", 1));
                }

                WritePol(machinePol, entries);
                uint newVersion = UpdateGptIni(gptIni);

                try
                {
                    FileAttributes dirAttrs = File.GetAttributes(gpDir);
                    File.SetAttributes(gpDir, dirAttrs | FileAttributes.Hidden);
                }
                catch { }

                if (r != null)
                {
                    r.Add("Updated Local GPO Machine\\Registry.pol (" +
                        (disable ? "DisableAntiSpyware/DisableAntiVirus=1" : "cleared Defender entries") +
                        ", gpt.ini Version=" + newVersion + ")");
                }
                return true;
            }
            catch (Exception ex)
            {
                if (r != null)
                    r.Add("WARN Local GPO update failed: " + ex.Message);
                Logger.Exception("GroupPolicyUtil.ApplyDefenderPolicy", ex);
                return false;
            }
        }

        private static PolEntry MakeDwordEntry(string key, string value, int dword)
        {
            PolEntry e = new PolEntry();
            e.Key = key;
            e.Value = value;
            e.Type = 4; // REG_DWORD
            e.Data = BitConverter.GetBytes((uint)dword);
            return e;
        }

        private static List<PolEntry> FilterOutDefenderEntries(List<PolEntry> entries)
        {
            List<PolEntry> filtered = new List<PolEntry>();
            foreach (PolEntry e in entries)
            {
                if (string.Equals(e.Key, PolicySubKey, StringComparison.OrdinalIgnoreCase) &&
                    (string.Equals(e.Value, "DisableAntiSpyware", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(e.Value, "DisableAntiVirus", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(e.Value, "**del.DisableAntiSpyware", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(e.Value, "**del.DisableAntiVirus", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }
                filtered.Add(e);
            }
            return filtered;
        }

        private static List<PolEntry> ReadPol(string path)
        {
            List<PolEntry> list = new List<PolEntry>();
            if (!File.Exists(path))
                return list;

            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length < 8)
                return list;
            for (int i = 0; i < 8; i++)
            {
                if (bytes[i] != PolHeader[i])
                    return list;
            }

            int pos = 8;
            while (pos + 2 <= bytes.Length)
            {
                // Expect '[' (0x005B)
                if (BitConverter.ToUInt16(bytes, pos) != 0x005B)
                    break;
                pos += 2;

                string key = ReadUtf16Z(bytes, ref pos);
                if (!ExpectWchar(bytes, ref pos, 0x003B)) break;

                string val = ReadUtf16Z(bytes, ref pos);
                if (!ExpectWchar(bytes, ref pos, 0x003B)) break;

                if (pos + 4 > bytes.Length) break;
                uint type = BitConverter.ToUInt32(bytes, pos);
                pos += 4;
                if (!ExpectWchar(bytes, ref pos, 0x003B)) break;

                if (pos + 4 > bytes.Length) break;
                uint size = BitConverter.ToUInt32(bytes, pos);
                pos += 4;
                if (!ExpectWchar(bytes, ref pos, 0x003B)) break;

                if (size > int.MaxValue || pos + (int)size > bytes.Length) break;
                byte[] data = new byte[(int)size];
                Buffer.BlockCopy(bytes, pos, data, 0, (int)size);
                pos += (int)size;

                if (!ExpectWchar(bytes, ref pos, 0x005D)) break; // ']'

                PolEntry entry = new PolEntry();
                entry.Key = key;
                entry.Value = val;
                entry.Type = type;
                entry.Data = data;
                list.Add(entry);
            }

            return list;
        }

        private static void WritePol(string path, List<PolEntry> entries)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                ms.Write(PolHeader, 0, PolHeader.Length);
                byte[] openBracket = BitConverter.GetBytes((ushort)0x005B);
                byte[] closeBracket = BitConverter.GetBytes((ushort)0x005D);
                byte[] semi = BitConverter.GetBytes((ushort)0x003B);
                byte[] nul = new byte[] { 0, 0 };

                foreach (PolEntry e in entries)
                {
                    ms.Write(openBracket, 0, 2);
                    byte[] k = Encoding.Unicode.GetBytes(e.Key ?? string.Empty);
                    ms.Write(k, 0, k.Length);
                    ms.Write(nul, 0, 2);
                    ms.Write(semi, 0, 2);

                    byte[] v = Encoding.Unicode.GetBytes(e.Value ?? string.Empty);
                    ms.Write(v, 0, v.Length);
                    ms.Write(nul, 0, 2);
                    ms.Write(semi, 0, 2);

                    byte[] t = BitConverter.GetBytes(e.Type);
                    ms.Write(t, 0, 4);
                    ms.Write(semi, 0, 2);

                    byte[] data = e.Data ?? new byte[0];
                    byte[] s = BitConverter.GetBytes((uint)data.Length);
                    ms.Write(s, 0, 4);
                    ms.Write(semi, 0, 2);

                    if (data.Length > 0)
                        ms.Write(data, 0, data.Length);
                    ms.Write(closeBracket, 0, 2);
                }

                File.WriteAllBytes(path, ms.ToArray());
            }
        }

        private static uint UpdateGptIni(string gptIniPath)
        {
            uint version = 65536;
            string userExt = UserExtGuids;
            string machineExt = MachineExtGuids;

            if (File.Exists(gptIniPath))
            {
                try
                {
                    string[] lines = File.ReadAllLines(gptIniPath, Encoding.UTF8);
                    foreach (string raw in lines)
                    {
                        string line = raw.Trim();
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        string k = line.Substring(0, eq).Trim();
                        string v = line.Substring(eq + 1).Trim();
                        if (string.Equals(k, "Version", StringComparison.OrdinalIgnoreCase))
                        {
                            uint parsed;
                            if (uint.TryParse(v, out parsed))
                                version = parsed;
                        }
                        else if (string.Equals(k, "gPCUserExtensionNames", StringComparison.OrdinalIgnoreCase) && v.Length > 0)
                        {
                            userExt = v;
                        }
                        else if (string.Equals(k, "gPCMachineExtensionNames", StringComparison.OrdinalIgnoreCase) && v.Length > 0)
                        {
                            machineExt = v;
                        }
                    }
                }
                catch { }
            }

            if (userExt.IndexOf("35378EAC-683F-11D2-A89A-00C04FBBCFA2", StringComparison.OrdinalIgnoreCase) < 0)
                userExt = UserExtGuids;
            if (machineExt.IndexOf("35378EAC-683F-11D2-A89A-00C04FBBCFA2", StringComparison.OrdinalIgnoreCase) < 0)
                machineExt = MachineExtGuids;

            uint hi = (version >> 16) & 0xFFFF;
            uint lo = version & 0xFFFF;
            if (hi == 0) hi = 1;
            lo = (lo + 1) & 0xFFFF;
            if (lo == 0) lo = 1;
            uint nextVersion = (hi << 16) | lo;

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("[General]");
            sb.AppendLine("gPCUserExtensionNames=" + userExt);
            sb.AppendLine("gPCMachineExtensionNames=" + machineExt);
            sb.AppendLine("Version=" + nextVersion);
            File.WriteAllText(gptIniPath, sb.ToString(), new UTF8Encoding(false));
            return nextVersion;
        }

        private static string ReadUtf16Z(byte[] bytes, ref int pos)
        {
            int start = pos;
            while (pos + 2 <= bytes.Length)
            {
                if (bytes[pos] == 0 && bytes[pos + 1] == 0)
                {
                    string s = Encoding.Unicode.GetString(bytes, start, pos - start);
                    pos += 2;
                    return s;
                }
                pos += 2;
            }
            return string.Empty;
        }

        private static bool ExpectWchar(byte[] bytes, ref int pos, ushort expected)
        {
            if (pos + 2 > bytes.Length) return false;
            ushort actual = BitConverter.ToUInt16(bytes, pos);
            if (actual != expected) return false;
            pos += 2;
            return true;
        }

        private static void EnsureDirectoryNormal(string path)
        {
            if (!Directory.Exists(path))
                Directory.CreateDirectory(path);
            try
            {
                FileAttributes attrs = File.GetAttributes(path);
                File.SetAttributes(path, attrs & ~(FileAttributes.ReadOnly | FileAttributes.System | FileAttributes.Hidden));
            }
            catch { }
        }

        private static void ClearFileAttributes(string path)
        {
            if (!File.Exists(path)) return;
            try
            {
                File.SetAttributes(path, FileAttributes.Normal);
            }
            catch { }
        }
    }
}
