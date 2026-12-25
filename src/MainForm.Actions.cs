using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using DefenderControlRebuild.Core;

namespace DefenderControlRebuild
{
    public partial class MainForm
    {
        private void ActionClick(object sender, EventArgs e)
        {
            if (_busy)
                return;

            RefreshStatus(false);
            if (_status == null)
                return;

            if (_status.State == DefenderState.ServiceNotFound)
            {
                MessageBox.Show(this, _lang.Get("05"), Program.AppTitle,
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            if (_status.State == DefenderState.Running)
            {
                if (_settings.ConfirmDisable)
                {
                    string text = "Disable Microsoft Defender antivirus";
                    DialogResult answer = MessageBox.Show(this, text, Program.AppTitle,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                    if (answer != DialogResult.Yes)
                        return;
                }

                if (!HandleTamperProtection())
                    return;

                RunOperation(false);
            }
            else
            {
                RunOperation(true);
            }
        }

        private bool HandleTamperProtection()
        {
            bool tamper;
            string wmiError;
            if (!DefenderManager.QueryTamperProtectionWmi(out tamper, out wmiError))
                tamper = DefenderManager.IsTamperProtectionOnRegistry();

            if (!tamper)
                return true;

            DialogResult answer = MessageBox.Show(this, _lang.Get("24"), "Tamper Protection",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (answer != DialogResult.Yes)
                return false;

            UseWaitCursor = true;
            string error;
            bool turnedOff = DefenderManager.TryDisableTamperProtection(out error);
            UseWaitCursor = false;

            DefenderManager.OpenSecurityCenter();
            MessageBox.Show(this,
                "Turn off Tamper Protection in Windows Security, then click OK to continue.\r\n\r\n" +
                (turnedOff ? "The registry flag was cleared." : "Windows did not allow the change: " + error),
                "Tamper Protection", MessageBoxButtons.OK, MessageBoxIcon.Information);

            if (DefenderManager.IsTamperProtectionEnabled())
            {
                MessageBox.Show(this,
                    "Tamper Protection is still enabled. Defender Control will not continue.",
                    Program.AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            return true;
        }

        private void RunOperation(bool enable)
        {
            SetBusy(true, _lang.Get("23"));
            ThreadPool.QueueUserWorkItem(delegate
            {
                OperationResult result;
                try
                {
                    result = enable
                        ? DefenderManager.Enable(_settings)
                        : DefenderManager.Disable(_settings);
                }
                catch (Exception ex)
                {
                    result = new OperationResult();
                    result.Success = false;
                    result.Summary = "Operation failed: " + ex.Message;
                    result.Add(ex.ToString());
                    Logger.Exception("RunOperation", ex);
                }

                try
                {
                    BeginInvoke(new Action(delegate { OnOperationComplete(result, enable); }));
                }
                catch
                {
                    // The form may have been closed while the worker was running.
                }
            });
        }

        private void OnOperationComplete(OperationResult result, bool enable)
        {
            SetBusy(false, null);

            if (result.Success)
            {
                if (_tray != null)
                    _tray.ShowBalloonTip(2500, Program.AppTitle, result.Summary, ToolTipIcon.Info);
                return;
            }

            string details = BuildDetails(result);
            MessageBox.Show(this,
                result.Summary + (details.Length > 0 ? "\r\n\r\n" + details : string.Empty) +
                "\r\n\r\nFull log: " + Program.LogPath,
                Program.AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void RunExclusion()
        {
            RunTask("Adding exclusion...", delegate
            {
                return DefenderManager.AddExclusion(_settings.BaseDir);
            });
        }

        private void RunTask(string busyText, Func<OperationResult> task)
        {
            if (_busy)
                return;

            SetBusy(true, busyText);
            ThreadPool.QueueUserWorkItem(delegate
            {
                OperationResult result;
                try
                {
                    result = task();
                }
                catch (Exception ex)
                {
                    result = new OperationResult();
                    result.Success = false;
                    result.Summary = "Operation failed: " + ex.Message;
                    result.Add(ex.ToString());
                    Logger.Exception("RunTask", ex);
                }

                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        SetBusy(false, null);
                        string details = result.Success ? string.Empty : BuildDetails(result);
                        MessageBox.Show(this,
                            result.Summary + (details.Length > 0 ? "\r\n\r\n" + details : string.Empty),
                            Program.AppTitle, MessageBoxButtons.OK,
                            result.Success ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                    }));
                }
                catch { }
            });
        }

        private string BuildDetails(OperationResult result)
        {
            if (result == null || result.Steps == null || result.Steps.Count == 0)
                return string.Empty;

            int start = Math.Max(0, result.Steps.Count - 10);
            string[] lines = new string[result.Steps.Count - start];
            for (int i = start; i < result.Steps.Count; i++)
                lines[i - start] = result.Steps[i];
            return string.Join("\r\n", lines);
        }

        private void ExclusionLinkClick(object sender, LinkLabelLinkClickedEventArgs e)
        {
            RunExclusion();
        }

        private void LanguageClick(object sender, EventArgs e)
        {
            ToolStripMenuItem item = sender as ToolStripMenuItem;
            if (item == null)
                return;
            string suffix = item.Tag as string;
            if (string.IsNullOrEmpty(suffix))
                return;

            // Rebuilding the open menu while handling its click is unsafe; defer it.
            BeginInvoke(new Action(delegate { ChangeLanguage(suffix); }));
        }

        private void ChangeLanguage(string suffix)
        {
            _settings.Language = suffix;
            SaveSettings();
            _lang = LanguageManager.Load(_settings.Document, _settings.Language);
            if (_exclusionLink != null)
                _exclusionLink.Text = _lang.Get("14");
            BuildMenus();
            BuildTrayMenu();
            UpdateUi();
        }

        private void ShowCommandLineInfo()
        {
            string text =
                Program.AppTitle + "\r\n\r\n" +
                "DefenderControl.exe /q\r\n" +
                "    Query status and exit with a code:\r\n" +
                "    0 = running\r\n" +
                "    1 = turned off\r\n" +
                "    2 = cannot be started\r\n" +
                "    3 = service not found\r\n" +
                "    4 = unknown\r\n\r\n" +
                "DefenderControl.exe /hide\r\n" +
                "    Start minimized to the notification area.\r\n\r\n" +
                "Command-line enable/disable was removed by the original\r\n" +
                "author in v2.0 because malware abused it. This rebuild\r\n" +
                "keeps that restriction; use the GUI buttons instead.";
            MessageBox.Show(this, text, _lang.Get("16"),
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}
