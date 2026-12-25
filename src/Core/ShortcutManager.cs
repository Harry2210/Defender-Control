using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DefenderControlRebuild.Core
{
    /// <summary>
    /// Manages the optional Start Menu folder. The original exposes
    /// ManageSettingsShortcut; we interpret it as a shortcut to the Defender
    /// settings page plus a launcher for this tool.
    /// </summary>
    public static class ShortcutManager
    {
        public const string FolderName = "DefenderControl";
        public const string AppShortcutName = "Defender control.lnk";
        public const string SettingsShortcutName = "Windows Defender Settings.lnk";

        public static string StartMenuFolder
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Programs), FolderName);
            }
        }

        public static bool Ensure(AppSettings settings, out string error)
        {
            error = null;
            try
            {
                string dir = StartMenuFolder;
                string exe = Application.ExecutablePath;

                if (!Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                string appLnk = Path.Combine(dir, AppShortcutName);
                if (!File.Exists(appLnk))
                {
                    CreateShortcut(appLnk, exe, string.Empty, Path.GetDirectoryName(exe),
                        "Defender control", exe + ",0");
                    Logger.Log("Shortcut created: " + appLnk);
                }

                string settingsLnk = Path.Combine(dir, SettingsShortcutName);
                if (settings.ManageSettingsShortcut)
                {
                    if (!File.Exists(settingsLnk))
                    {
                        string explorer = Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                        CreateShortcut(settingsLnk, explorer, "ms-settings:windowsdefender", null,
                            "Open Windows Defender settings", null);
                        Logger.Log("Shortcut created: " + settingsLnk);
                    }
                }
                else if (File.Exists(settingsLnk))
                {
                    File.Delete(settingsLnk);
                    Logger.Log("Shortcut removed: " + settingsLnk);
                }

                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Logger.Exception("ShortcutManager.Ensure", ex);
                return false;
            }
        }

        public static bool RemoveAll(out string error)
        {
            error = null;
            try
            {
                string dir = StartMenuFolder;
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, true);
                    Logger.Log("Shortcut folder removed: " + dir);
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Logger.Exception("ShortcutManager.RemoveAll", ex);
                return false;
            }
        }

        public static void CreateShortcut(
            string shortcutPath, string targetPath, string arguments,
            string workingDirectory, string description, string iconLocation)
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null)
                throw new InvalidOperationException("WScript.Shell is not available.");

            object shell = null;
            object shortcut = null;
            try
            {
                shell = Activator.CreateInstance(shellType);
                shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod,
                    null, shell, new object[] { shortcutPath });

                Type st = shortcut.GetType();
                st.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { targetPath });
                if (!string.IsNullOrEmpty(arguments))
                    st.InvokeMember("Arguments", BindingFlags.SetProperty, null, shortcut, new object[] { arguments });
                if (!string.IsNullOrEmpty(workingDirectory))
                    st.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, new object[] { workingDirectory });
                if (!string.IsNullOrEmpty(description))
                    st.InvokeMember("Description", BindingFlags.SetProperty, null, shortcut, new object[] { description });
                if (!string.IsNullOrEmpty(iconLocation))
                    st.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcut, new object[] { iconLocation });
                st.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
            }
            finally
            {
                if (shortcut != null && Marshal.IsComObject(shortcut))
                    Marshal.ReleaseComObject(shortcut);
                if (shell != null && Marshal.IsComObject(shell))
                    Marshal.ReleaseComObject(shell);
            }
        }
    }
}
