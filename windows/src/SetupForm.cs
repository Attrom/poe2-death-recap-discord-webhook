using System;
using System.Drawing;
using System.Windows.Forms;

namespace DeathRecapPoster
{
    /// <summary>The first window: settings, then install for this Windows user and start.</summary>
    internal sealed class SetupForm : Form
    {
        readonly Settings settings;
        readonly bool install;
        readonly SettingsPanel panel;
        readonly Button ok;

        public SetupForm(Settings settings, bool install)
        {
            this.settings = settings;
            this.install = install;
            Text = "Set up " + AppInfo.Name;
            Font = Ui.Base;
            Icon = AppIcon.Create(32);
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(Ui.Scale(this, 820), Ui.Scale(this, 700));
            MinimumSize = new Size(Ui.Scale(this, 600), Ui.Scale(this, 480));
            Ui.FitToScreen(this);

            var intro = new Label();
            intro.AutoSize = true;
            intro.MaximumSize = new Size(Ui.Scale(this, 760), 0);
            intro.Padding = new Padding(14, 12, 14, 4);
            intro.Dock = DockStyle.Top;
            intro.Text = AppInfo.Name + " posts your Path of Exile 2 deaths to a Discord channel. After a death, click the game's " +
                "Death Summary button and a screenshot of it is added to the post (from Path of Exile 2 1.0, December 11).\n" +
                (install
                    ? "It installs for your Windows user only (no admin rights needed) and runs in the tray. You can remove it in Settings > Apps."
                    : "Fill in the settings to start.");

            panel = new SettingsPanel(true);
            panel.Dock = DockStyle.Fill;

            var buttons = new FlowLayoutPanel();
            buttons.Dock = DockStyle.Bottom;
            buttons.AutoSize = true;
            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.Padding = new Padding(10, 6, 10, 10);
            ok = Ui.Button(install ? "Install and start" : "Save and start");
            ok.Click += delegate { Finish(); };
            var cancel = Ui.Button("Cancel");
            cancel.DialogResult = DialogResult.Cancel;
            var note = Ui.Hint(AppInfo.NotAffiliated, Ui.Scale(this, 480));
            note.Margin = new Padding(3, 8, 12, 3);
            buttons.Controls.Add(ok);
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(note);
            AcceptButton = ok;
            CancelButton = cancel;

            Controls.Add(panel);
            Controls.Add(buttons);
            Controls.Add(intro);

            panel.LoadFrom(settings, true);
        }

        void Finish()
        {
            string problem = panel.Problem(true);
            if (problem != null)
            {
                MessageBox.Show(this, problem, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            panel.ApplyTo(settings);
            ok.Enabled = false;
            Cursor = Cursors.WaitCursor;
            try
            {
                settings.Save(AppPaths.ConfigFile);
                if (install) Installer.Install(Installer.CurrentExe, panel.AutostartChecked);
                else if (Installer.RunningInstalled || AppPaths.TestMode) Installer.SetAutostart(panel.AutostartChecked);
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception e)
            {
                AppLog.Write("Setup failed: " + e);
                MessageBox.Show(this, (install ? "Installing failed: " : "Saving failed: ") + e.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                Cursor = Cursors.Default;
                ok.Enabled = true;
            }
        }
    }
}
