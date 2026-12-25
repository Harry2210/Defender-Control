using System;
using System.Drawing;
using System.Windows.Forms;
using DefenderControlRebuild.Core;

namespace DefenderControlRebuild
{
    public class AboutForm : Form
    {
        public AboutForm(LanguageManager lang)
        {
            Text = "About Defender control";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(420, 220);
            BackColor = Color.White;
            Font = new Font("Segoe UI", 9f);

            try
            {
                Icon = UiTheme.CreateAppIcon();
            }
            catch
            {
            }

            Label title = new Label();
            title.Text = "Defender control";
            title.Font = new Font("Segoe UI", 16f, FontStyle.Bold);
            title.ForeColor = Color.FromArgb(32, 32, 32);
            title.AutoSize = true;
            title.Location = new Point(24, 24);
            Controls.Add(title);

            Label body = new Label();
            body.Text =
                "Defender Control helps you quickly check and manage\r\n" +
                "Microsoft Defender status, open Security Center,\r\n" +
                "add exclusions, and switch language.";
            body.AutoSize = false;
            body.Size = new Size(372, 72);
            body.Location = new Point(26, 72);
            body.ForeColor = Color.FromArgb(48, 48, 48);
            Controls.Add(body);

            Label creator = new Label();
            creator.Text = "Created by Harry";
            creator.AutoSize = true;
            creator.Location = new Point(26, 150);
            creator.ForeColor = Color.DimGray;
            Controls.Add(creator);

            Button ok = new Button();
            ok.Text = "OK";
            ok.Size = new Size(90, 30);
            ok.Location = new Point(306, 170);
            ok.DialogResult = DialogResult.OK;
            ok.FlatStyle = FlatStyle.System;
            Controls.Add(ok);
            AcceptButton = ok;
            CancelButton = ok;
        }
    }
}
