using System;
using System.Drawing;
using System.Windows.Forms;
using DefenderControlRebuild.Core;

namespace DefenderControlRebuild
{
    public partial class MainForm : Form
    {
        private readonly AppSettings _settings;
        private LanguageManager _lang;
        private DefenderStatus _status;
        private readonly bool _startHidden;
        private bool _busy;
        private bool _balloonShown;
        private DefenderState _lastDrawnState = (DefenderState)(-1);
        private DefenderState _lastIconState = (DefenderState)(-1);
        private Icon _appIcon;
        private Icon _smallIcon;

        private PictureBox _shield;
        private Label _statusLabel;
        private Label _subLabel;
        private Label _footer;
        private Button _actionButton;
        private Button _menuButton;
        private LinkLabel _exclusionLink;
        private ProgressBar _progress;
        private ContextMenuStrip _menu;
        private ContextMenuStrip _trayMenu;
        private NotifyIcon _tray;
        private Timer _timer;

        private ToolStripMenuItem _miTrayAction;
        private ToolTip _tip;

        private static readonly uint ShowMessage =
            NativeMethods.RegisterWindowMessage(Program.ShowMessageName);

        public MainForm(AppSettings settings, LanguageManager lang, bool startHidden)
        {
            _settings = settings;
            _lang = lang;
            _startHidden = startHidden;

            Text = Program.AppTitle;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = true;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(560, 300);
            MinimumSize = new Size(576, 339);
            BackColor = Color.White;
            Font = new Font("Segoe UI", 9f);
            KeyPreview = true;

            _appIcon = UiTheme.CreateAppIcon();
            Icon = _appIcon;

            BuildUi();
            BuildMenus();
            BuildTray();
            RefreshStatus(true);

            _timer = new Timer();
            _timer.Interval = 5000;
            _timer.Tick += delegate
            {
                if (!_busy)
                    RefreshStatus(true);
            };
            _timer.Start();
        }

        // ---------------------------------------------------------------- layout

        private void BuildUi()
        {
            SuspendLayout();

            _tip = new ToolTip();
            _tip.ShowAlways = true;
            _tip.InitialDelay = 350;
            _tip.ReshowDelay = 100;
            _tip.AutoPopDelay = 15000;

            _shield = new PictureBox();
            _shield.Location = new Point(24, 26);
            _shield.Size = new Size(100, 100);
            _shield.SizeMode = PictureBoxSizeMode.StretchImage;
            _shield.BackColor = Color.Transparent;
            _shield.TabStop = false;
            Controls.Add(_shield);

            _statusLabel = new Label();
            _statusLabel.Location = new Point(142, 34);
            _statusLabel.Size = new Size(392, 32);
            _statusLabel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _statusLabel.Font = new Font("Segoe UI", 14f, FontStyle.Bold);
            _statusLabel.ForeColor = UiTheme.RunningColor;
            _statusLabel.Text = Program.AppTitle;
            _statusLabel.AutoEllipsis = true;
            Controls.Add(_statusLabel);

            _subLabel = new Label();
            _subLabel.Location = new Point(145, 70);
            _subLabel.Size = new Size(385, 44);
            _subLabel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _subLabel.ForeColor = Color.DimGray;
            _subLabel.AutoEllipsis = true;
            Controls.Add(_subLabel);

            _actionButton = new Button();
            _actionButton.Location = new Point(142, 122);
            _actionButton.Size = new Size(200, 38);
            _actionButton.FlatStyle = FlatStyle.System;
            _actionButton.TabIndex = 0;
            _actionButton.Click += ActionClick;
            Controls.Add(_actionButton);

            _menuButton = new Button();
            _menuButton.Location = new Point(352, 122);
            _menuButton.Size = new Size(160, 38);
            _menuButton.FlatStyle = FlatStyle.System;
            _menuButton.TabIndex = 1;
            _menuButton.Click += delegate
            {
                if (_menu != null)
                    _menu.Show(_menuButton, new Point(0, _menuButton.Height));
            };
            Controls.Add(_menuButton);

            _exclusionLink = new LinkLabel();
            _exclusionLink.Location = new Point(24, 190);
            _exclusionLink.AutoSize = true;
            _exclusionLink.TabIndex = 2;
            _exclusionLink.Text = _lang.Get("14");
            _exclusionLink.LinkClicked += ExclusionLinkClick;
            Controls.Add(_exclusionLink);

            _progress = new ProgressBar();
            _progress.Location = new Point(24, 220);
            _progress.Size = new Size(512, 10);
            _progress.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _progress.Style = ProgressBarStyle.Marquee;
            _progress.Visible = false;
            Controls.Add(_progress);

            _footer = new Label();
            _footer.Location = new Point(24, 252);
            _footer.Size = new Size(512, 24);
            _footer.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            _footer.ForeColor = Color.Gray;
            _footer.Font = new Font("Segoe UI", 8f);
            _footer.AutoEllipsis = true;
            Controls.Add(_footer);

            AcceptButton = _actionButton;
            ResumeLayout(false);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (Pen pen = new Pen(Color.FromArgb(224, 224, 224)))
                e.Graphics.DrawLine(pen, 20, 242, ClientSize.Width - 20, 242);
        }

        // ---------------------------------------------------------------- menus

        private void BuildMenus()
        {
            if (_menu != null)
            {
                _menuButton.ContextMenuStrip = null;
                _menu.Dispose();
            }

            _menu = new ContextMenuStrip();
            _menu.ShowImageMargin = false;
            _menu.ShowCheckMargin = true;

            ToolStripMenuItem securityCenter = new ToolStripMenuItem(_lang.Get("09"));
            securityCenter.Click += delegate { DefenderManager.OpenDefenderSettings(); };
            _menu.Items.Add(securityCenter);

            ToolStripMenuItem tamperSettings = new ToolStripMenuItem("Tamper Protection Settings");
            tamperSettings.Click += delegate { DefenderManager.OpenSecurityCenter(); };
            _menu.Items.Add(tamperSettings);

            ToolStripMenuItem exclusions = new ToolStripMenuItem(_lang.Get("14"));
            exclusions.Click += delegate { RunExclusion(); };
            _menu.Items.Add(exclusions);

            _menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem language = new ToolStripMenuItem("Language");
            ToolStripMenuItem auto = new ToolStripMenuItem("Auto (system)");
            auto.Tag = "Auto";
            auto.Checked = string.Equals(_settings.Language, "Auto", StringComparison.OrdinalIgnoreCase);
            auto.Click += LanguageClick;
            language.DropDownItems.Add(auto);
            language.DropDownItems.Add(new ToolStripSeparator());

            foreach (LanguageInfo li in LanguageManager.GetAvailable(_settings.Document))
            {
                ToolStripMenuItem item = new ToolStripMenuItem(li.DisplayName);
                item.Tag = li.Suffix;
                item.Checked = string.Equals(_settings.Language, li.Suffix, StringComparison.OrdinalIgnoreCase);
                item.Click += LanguageClick;
                language.DropDownItems.Add(item);
            }
            _menu.Items.Add(language);

            _menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem about = new ToolStripMenuItem(_lang.Get("20"));
            about.Click += delegate
            {
                using (AboutForm f = new AboutForm(_lang))
                    f.ShowDialog(this);
            };
            _menu.Items.Add(about);

            _menuButton.ContextMenuStrip = _menu;
            _menuButton.Text = _lang.Get("10");
        }

        private void BuildTrayMenu()
        {
            if (_trayMenu != null)
                _trayMenu.Dispose();

            _trayMenu = new ContextMenuStrip();
            _trayMenu.ShowImageMargin = false;

            ToolStripMenuItem show = new ToolStripMenuItem(_lang.Get("21"));
            show.Click += delegate { ShowFromTray(); };
            _trayMenu.Items.Add(show);

            _miTrayAction = new ToolStripMenuItem(ActionText());
            _miTrayAction.Enabled = !_busy;
            _miTrayAction.Click += delegate
            {
                ShowFromTray();
                ActionClick(_miTrayAction, EventArgs.Empty);
            };
            _trayMenu.Items.Add(_miTrayAction);

            ToolStripMenuItem refresh = new ToolStripMenuItem(_lang.Get("15"));
            refresh.Click += delegate { RefreshStatus(true); };
            _trayMenu.Items.Add(refresh);

            _trayMenu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem exit = new ToolStripMenuItem(_lang.Get("22"));
            exit.Click += delegate { Close(); };
            _trayMenu.Items.Add(exit);

            if (_tray != null)
                _tray.ContextMenuStrip = _trayMenu;
        }

        private void BuildTray()
        {
            _tray = new NotifyIcon();
            _tray.Icon = _appIcon;
            _tray.Text = Program.AppTitle;
            _tray.Visible = true;
            _tray.DoubleClick += delegate { ShowFromTray(); };
            BuildTrayMenu();
        }

        private string ActionText()
        {
            if (_status != null && _status.State == DefenderState.Running)
                return _lang.Get("07");
            return _lang.Get("08");
        }

        // ---------------------------------------------------------------- status

        private void RefreshStatus(bool updateUi)
        {
            try
            {
                _status = DefenderManager.GetStatus();
            }
            catch (Exception ex)
            {
                Logger.Exception("RefreshStatus", ex);
                _status = new DefenderStatus();
                _status.State = DefenderState.Unknown;
                _status.Detail = ex.Message;
            }

            if (updateUi)
                UpdateUi();
        }

        private void UpdateUi()
        {
            if (_status == null)
                return;

            _statusLabel.Text = _lang.Get(_status.StatusKey);
            _statusLabel.ForeColor = UiTheme.ColorFor(_status.State);

            if (_lastDrawnState != _status.State)
            {
                Image oldImage = _shield.Image;
                _shield.Image = UiTheme.CreateShieldBitmap(100, _status.State);
                if (oldImage != null)
                    oldImage.Dispose();
                _lastDrawnState = _status.State;
            }

            if (_lastIconState != _status.State)
            {
                ApplyWindowIcons(_status.State);
                _lastIconState = _status.State;
            }

            string sub = string.Empty;
            if (_status.State == DefenderState.Running && _status.RealTimeProtectionOff)
                sub = _lang.Get("06");
            if (_status.TamperProtectionOn)
                sub += (sub.Length > 0 ? "  \u2022  " : string.Empty) + "Tamper Protection is on";
            _subLabel.Text = sub;

            _actionButton.Text = ActionText();
            _actionButton.Enabled = !_busy;
            _menuButton.Enabled = !_busy;
            _exclusionLink.Enabled = !_busy;

            _footer.Text = "Defender control  \u2022  " +
                (DefenderManager.IsAdmin() ? "Administrator" : "Standard user") +
                "  \u2022  " + _lang.DisplayName;

            if (_miTrayAction != null)
            {
                _miTrayAction.Text = ActionText();
                _miTrayAction.Enabled = !_busy;
            }

            if (_tip != null)
            {
                string detail = _status.Detail;
                if (string.IsNullOrEmpty(detail))
                    detail = _lang.Get(_status.StatusKey);
                _tip.SetToolTip(_statusLabel, detail);
                _tip.SetToolTip(_shield, detail);
                _tip.SetToolTip(_subLabel, sub.Length > 0 ? sub : detail);
            }

            if (_tray != null)
            {
                string tip = "Defender Control - " + _lang.Get(_status.StatusKey);
                if (tip.Length > 63)
                    tip = tip.Substring(0, 63);
                _tray.Text = tip;
            }
        }

        private void SetBusy(bool busy, string message)
        {
            _busy = busy;
            _progress.Visible = busy;
            UseWaitCursor = busy;
            _actionButton.Enabled = !busy;
            _menuButton.Enabled = !busy;
            _exclusionLink.Enabled = !busy;
            if (_miTrayAction != null)
                _miTrayAction.Enabled = !busy;

            if (busy)
            {
                _statusLabel.Text = message;
                _statusLabel.ForeColor = Color.DimGray;
                _subLabel.Text = string.Empty;
                if (_tray != null)
                    _tray.Text = "Defender Control - Please Wait ...";
            }
            else
            {
                RefreshStatus(true);
            }
        }

        // ---------------------------------------------------------------- window / tray

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);

            string error;
            ShortcutManager.Ensure(_settings, out error);
            if (error != null)
                Logger.Log("WARN shortcut: " + error);

            if (_startHidden || _settings.HideWindowOnStartup)
                BeginInvoke(new Action(HideToTray));
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (WindowState == FormWindowState.Minimized && _settings.HideWhenMinimized)
                HideToTray();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_timer != null)
                _timer.Stop();
            if (_tray != null)
            {
                _tray.Visible = false;
                _tray.Dispose();
                _tray = null;
            }
            base.OnFormClosing(e);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.F5)
            {
                if (!_busy)
                    RefreshStatus(true);
                return true;
            }
            if (keyData == Keys.Escape)
            {
                HideToTray();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == (int)ShowMessage)
            {
                ShowFromTray();
                return;
            }
            base.WndProc(ref m);
        }

        private void ShowFromTray()
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action(ShowFromTray));
                return;
            }
            Show();
            ShowInTaskbar = true;
            WindowState = FormWindowState.Normal;
            Activate();
            BringToFront();
            if (!_busy)
                RefreshStatus(true);
        }

        private void HideToTray()
        {
            if (!Visible)
                return;
            Hide();
            ShowInTaskbar = false;
            if (!_balloonShown && _tray != null)
            {
                _balloonShown = true;
                _tray.BalloonTipTitle = Program.AppTitle;
                _tray.BalloonTipText = "Defender Control is still running in the notification area.";
                _tray.BalloonTipIcon = ToolTipIcon.Info;
                _tray.ShowBalloonTip(3000);
            }
        }

        private void SaveSettings()
        {
            try { _settings.Save(); }
            catch (Exception ex)
            {
                Logger.Exception("SaveSettings", ex);
                MessageBox.Show(this, "Could not save dControl.ini:\n\n" + ex.Message,
                    Program.AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void OpenUrl(string url)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url)
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, Program.AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void ApplyWindowIcons(DefenderState state)
        {
            Icon oldBig = _appIcon;
            Icon oldSmall = _smallIcon;

            // Keep the application PNG as the window/taskbar icon.  The Defender
            // state is already represented by the shield in the window, so changing
            // this icon on every refresh makes Windows show a state icon instead of
            // the application's identity in the taskbar.
            _appIcon = UiTheme.CreateAppIcon();
            _smallIcon = UiTheme.CreateAppIcon();

            Icon = _appIcon;
            if (_tray != null)
                _tray.Icon = _smallIcon;

            if (IsHandleCreated)
            {
                NativeMethods.SendMessage(Handle, NativeMethods.WM_SETICON, NativeMethods.ICON_BIG, _appIcon.Handle);
                NativeMethods.SendMessage(Handle, NativeMethods.WM_SETICON, NativeMethods.ICON_SMALL, _smallIcon.Handle);
            }

            if (oldBig != null) oldBig.Dispose();
            if (oldSmall != null) oldSmall.Dispose();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (_appIcon != null)
                NativeMethods.SendMessage(Handle, NativeMethods.WM_SETICON, NativeMethods.ICON_BIG, _appIcon.Handle);
            if (_smallIcon != null)
                NativeMethods.SendMessage(Handle, NativeMethods.WM_SETICON, NativeMethods.ICON_SMALL, _smallIcon.Handle);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_timer != null) _timer.Dispose();
                if (_tray != null) _tray.Dispose();
                if (_appIcon != null) _appIcon.Dispose();
                if (_smallIcon != null) _smallIcon.Dispose();
                if (_shield != null && _shield.Image != null) _shield.Image.Dispose();
                if (_menu != null) _menu.Dispose();
                if (_trayMenu != null) _trayMenu.Dispose();
                if (_tip != null) _tip.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
