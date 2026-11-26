using System;
using System.IO;
using System.Text;

namespace DefenderControlRebuild.Core
{
    public static class Logger
    {
        private static readonly object Sync = new object();
        private static string _path;
        private const long MaxLogBytes = 512 * 1024;
        private const long TrimTargetBytes = 384 * 1024;

        public static void Init(string path)
        {
            _path = path;
        }

        public static void Log(string message)
        {
            if (string.IsNullOrEmpty(_path))
                return;
            try
            {
                lock (Sync)
                {
                    RotateIfNeeded();
                    string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  " + message + "\r\n";
                    File.AppendAllText(_path, line, new UTF8Encoding(false));
                }
            }
            catch
            {
                // Logging must never break the app.
            }
        }

        public static void Exception(string context, Exception ex)
        {
            if (ex == null)
            {
                Log("ERROR " + context + ": unknown exception");
                return;
            }
            Log("ERROR " + context + ": " + ex.GetType().Name + ": " + ex.Message);
            if (!string.IsNullOrEmpty(ex.StackTrace))
                Log(ex.StackTrace);
        }

        private static void RotateIfNeeded()
        {
            try
            {
                FileInfo fi = new FileInfo(_path);
                if (!fi.Exists || fi.Length < MaxLogBytes)
                    return;

                string text = File.ReadAllText(_path, Encoding.UTF8);
                if (text.Length <= TrimTargetBytes)
                    return;

                int keepChars = (int)Math.Min(text.Length, TrimTargetBytes);
                int start = text.Length - keepChars;
                int newline = text.IndexOf('\n', start);
                if (newline >= 0 && newline + 1 < text.Length)
                    start = newline + 1;

                string trimmed = "[log trimmed " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "]\r\n" +
                    text.Substring(start);
                File.WriteAllText(_path, trimmed, new UTF8Encoding(false));
            }
            catch
            {
                // Ignore rotation failures; the next append may still succeed.
            }
        }
    }
}
