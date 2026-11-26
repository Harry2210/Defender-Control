using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using DefenderControlRebuild.Core;

[assembly: AssemblyTitle("Defender control")]
[assembly: AssemblyDescription("Defender control")]
[assembly: AssemblyProduct("Defender control")]
[assembly: AssemblyCompany("")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace DefenderControlRebuild
{
    internal static class Program
    {
        public const string AppTitle = "Defender control";
        public const string VersionText = "1.0.0.0";
        public const string ShowMessageName = "DefenderControlRebuild.Show";

        public static readonly string BaseDir = AppDomain.CurrentDomain.BaseDirectory;

        public static string IniPath { get { return Path.Combine(BaseDir, "dControl.ini"); } }
        public static string LogPath { get { return Path.Combine(BaseDir, "DefenderControl.log"); } }

        [STAThread]
        private static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e)
            {
                Logger.Exception("UI thread", e.Exception);
                MessageBox.Show(e.Exception.Message, AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e)
            {
                Logger.Exception("AppDomain", e.ExceptionObject as Exception);
            };

            Logger.Init(LogPath);
            Logger.Log("Starting " + AppTitle + " " + VersionText);

            bool query = false;
            bool hide = false;
            bool selfTest = false;
            bool help = false;
            string tiMode = null;
            string tiOutPath = null;

            for (int i = 0; i < args.Length; i++)
            {
                string raw = args[i] ?? string.Empty;
                string a = raw.Trim().ToLowerInvariant();
                if (a == "/q" || a == "-q" || a == "/query") query = true;
                else if (a == "/hide" || a == "-hide") hide = true;
                else if (a == "/selftest" || a == "-selftest") selfTest = true;
                else if (a == "/?" || a == "/help" || a == "-h" || a == "--help") help = true;
                else if ((a == "/ti-disable" || a == "/ti-enable") && i + 1 < args.Length)
                {
                    tiMode = a;
                    tiOutPath = args[++i];
                }
            }

            if (tiMode != null)
            {
                if (!TrustedInstaller.IsSystemToken())
                {
                    Logger.Log("ABORT " + tiMode + " rejected: requires TrustedInstaller/SYSTEM primary token.");
                    return 5;
                }
                return RunTrustedInstallerWorker(tiMode == "/ti-enable", tiOutPath);
            }

            if (help)
            {
                ShowHelp();
                return 0;
            }

            if (selfTest)
                return SelfTest.Run();

            if (query)
            {
                DefenderStatus st = DefenderManager.GetStatus();
                Logger.Log("Query: " + st.StateName + " exit=" + st.ExitCode + " (" + st.Detail + ")");
                return st.ExitCode;
            }

            if (!File.Exists(IniPath))
            {
                try { ExtractEmbeddedIni(IniPath); }
                catch (Exception ex) { Logger.Exception("ExtractEmbeddedIni", ex); }
            }

            bool created;
            using (Mutex mutex = new Mutex(true, @"Local\DefenderControlRebuild", out created))
            {
                if (!created)
                {
                    uint msg = NativeMethods.RegisterWindowMessage(ShowMessageName);
                    NativeMethods.PostMessage(NativeMethods.HWND_BROADCAST, msg, IntPtr.Zero, IntPtr.Zero);
                    return 0;
                }

                if (!DefenderManager.IsAdmin())
                {
                    MessageBox.Show(
                        "To start this software you must have Administrator rights!",
                        AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return 5;
                }

                try
                {
                    AppSettings settings = AppSettings.Load(IniPath);
                    LanguageManager lang = LanguageManager.Load(settings.Document, settings.Language);
                    Application.Run(new MainForm(settings, lang, hide));
                }
                catch (Exception ex)
                {
                    Logger.Exception("Main", ex);
                    MessageBox.Show("Defender Control failed to start:\n\n" + ex.Message,
                        AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return 1;
                }
            }

            Logger.Log("Exiting normally");
            return 0;
        }

        private static int RunTrustedInstallerWorker(bool enable, string outPath)
        {
            OperationResult result;
            try
            {
                if (!File.Exists(IniPath))
                {
                    try { AppSettings.CreateDefaultIni(IniPath); }
                    catch (Exception ex) { Logger.Exception("CreateDefaultIni(TI)", ex); }
                }
                AppSettings settings = AppSettings.Load(IniPath);
                result = enable ? DefenderManager.Enable(settings) : DefenderManager.Disable(settings);
            }
            catch (Exception ex)
            {
                result = new OperationResult();
                result.Success = false;
                result.Summary = (enable ? "Enable" : "Disable") + " worker failed: " + ex.Message;
                result.Add("EXCEPTION " + ex);
                Logger.Exception("RunTrustedInstallerWorker", ex);
            }

            try
            {
                if (!string.IsNullOrEmpty(outPath))
                    result.Save(outPath);
            }
            catch (Exception ex)
            {
                Logger.Exception("RunTrustedInstallerWorker.Save", ex);
            }
            return result.Success ? 0 : 1;
        }

        private static void ExtractEmbeddedIni(string targetPath)
        {
            string directory = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            using (Stream source = Assembly.GetExecutingAssembly()
                .GetManifestResourceStream("dControl.ini"))
            {
                if (source == null)
                {
                    AppSettings.CreateDefaultIni(targetPath);
                    return;
                }

                using (FileStream destination = new FileStream(targetPath, FileMode.Create,
                    FileAccess.Write, FileShare.None))
                {
                    source.CopyTo(destination);
                }
            }
        }

        private static void ShowHelp()
        {
            string text =
                AppTitle + " " + VersionText + "\r\n\r\n" +
                "Usage: DefenderControl.exe [option]\r\n\r\n" +
                "/q          Query status and exit. Exit codes:\r\n" +
                "            0 = Windows Defender is running\r\n" +
                "            1 = Windows Defender is turned off\r\n" +
                "            2 = Windows Defender cannot be started\r\n" +
                "            3 = Windows Defender service not found\r\n" +
                "            4 = unknown\r\n\r\n" +
                "/hide       Start minimized to the notification area\r\n" +
                "/selftest   Run non-destructive self-tests and write selftest.log\r\n" +
                "/help, /?   Show this help\r\n\r\n" +
                "Command-line enable/disable is intentionally not supported.\r\n" +
                "The original v2.0 removed it because malware abused it.\r\n" +
                "Use the GUI to change Defender state.\r\n\r\n" +
                "Original tool: BlueLife / Velociraptor, sordum.org\r\n" +
                "This is an independent clean-room rebuild for research.";
            MessageBox.Show(text, AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}
