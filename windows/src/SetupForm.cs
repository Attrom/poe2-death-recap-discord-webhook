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
        readonly DiscordLinker linker;

        public SetupForm(Settings settings, bool install)
        {
            this.settings = settings;
            this.install = install;
            Text = "Set up " + AppInfo.Name;
            Font = Ui.Base;
            Icon = AppIcon.Create(32);
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(Ui.Scale(this, 820), Ui.Scale(this, 540));
            MinimumSize = new Size(Ui.Scale(this, 600), Ui.Scale(this, 420));
            Ui.FitToScreen(this);

            panel = new SettingsPanel(true);
            panel.Dock = DockStyle.Fill;

            // A Discord account linked here is saved with the other settings.
            linker = new DiscordLinker(settings, OnUi);
            linker.Updated = (message, problem) =>
            {
                panel.ShowDiscord(settings);
                panel.ShowLinking(linker.Linking, problem ? message : null);
            };
            panel.LinkClicked += delegate { linker.Click(); };
            FormClosed += delegate { linker.Dispose(); };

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

            panel.LoadFrom(settings, true);
        }

        void OnUi(Action a)
        {
            try
            {
                if (!IsDisposed) BeginInvoke(a);
            }
            catch (InvalidOperationException)
            {
            }
        }

        void Finish()
        {
            if (linker.Linking)
            {
                // Closing now would stop the sign-in, and the account wouldn't be linked.
                MessageBox.Show(this, "Your Discord account isn't linked yet: click Authorize in your browser, or click Cancel linking to go on without it.",
                    AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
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
