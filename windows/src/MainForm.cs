using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

namespace DeathRecapPoster
{
    /// <summary>The window that opens from the tray icon.</summary>
    internal sealed class MainForm : Form
    {
        readonly TrayApp app;
        readonly Engine engine;
        readonly Panel dot = new Panel();
        readonly Label headline = new Label();
        readonly Label subline = new Label();
        readonly TabControl tabs = new TabControl();
        readonly ListView deaths = new ListView();
        readonly Label emptyHint;
        readonly SettingsPanel settingsPanel;
        readonly Button saveButton;
        readonly Button revertButton;
        readonly Label saveStatus;
        readonly RecapPage recapPage;
        bool settingsDirty;

        public MainForm(TrayApp app, Engine engine)
        {
            this.app = app;
            this.engine = engine;
            Text = AppInfo.Name;
            Font = Ui.Base;
            Icon = app.WindowIcon;
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(Ui.Scale(this, 860), Ui.Scale(this, 640));
            MinimumSize = new Size(Ui.Scale(this, 620), Ui.Scale(this, 460));

            // Header: status
            var header = new TableLayoutPanel();
            header.Dock = DockStyle.Top;
            header.AutoSize = true;
            header.ColumnCount = 2;
            header.Padding = new Padding(12, 10, 12, 6);
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            int dotSize = Ui.Scale(this, 14);
            dot.Size = new Size(dotSize, dotSize);
            dot.Margin = new Padding(0, Ui.Scale(this, 8), 8, 0);
            dot.Paint += PaintDot;
            headline.Font = Ui.Headline;
            headline.AutoSize = true;
            headline.Margin = new Padding(0, 2, 0, 0);
            subline.AutoSize = true;
            subline.ForeColor = Ui.Grey;
            subline.Margin = new Padding(0, 2, 0, 0);
            header.Controls.Add(dot, 0, 0);
            header.Controls.Add(headline, 1, 0);
            header.Controls.Add(subline, 1, 1);

            // Tab 1: deaths
            var deathsPage = new TabPage("Deaths");
            deaths.Dock = DockStyle.Fill;
            deaths.View = View.Details;
            deaths.FullRowSelect = true;
            deaths.HideSelection = false;
            deaths.MultiSelect = false;
            deaths.Columns.Add("When", Ui.Scale(this, 110));
            deaths.Columns.Add("Character", Ui.Scale(this, 140));
            deaths.Columns.Add("Where", Ui.Scale(this, 210));
            deaths.Columns.Add("Discord", Ui.Scale(this, 330));
            deaths.ContextMenuStrip = new ContextMenuStrip();
            deaths.ContextMenuStrip.Opening += DeathsMenuOpening;
            emptyHint = Ui.Hint("No deaths yet. New deaths of your characters show up here and in Discord.", Ui.Scale(this, 600));
            emptyHint.Dock = DockStyle.Bottom;
            emptyHint.Padding = new Padding(6);
            deathsPage.Controls.Add(deaths);
            deathsPage.Controls.Add(emptyHint);

            // Tab 2: settings
            var settingsPage = new TabPage("Settings");
            settingsPanel = new SettingsPanel(false);
            settingsPanel.Dock = DockStyle.Fill;
            settingsPanel.Changed += delegate
            {
                settingsDirty = true;
                UpdateSaveButtons();
            };
            var buttons = new FlowLayoutPanel();
            buttons.Dock = DockStyle.Bottom;
            buttons.AutoSize = true;
            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.Padding = new Padding(8, 6, 8, 8);
            saveButton = Ui.Button("Save");
            saveButton.Click += delegate { SaveSettings(); };
            revertButton = Ui.Button("Undo changes");
            revertButton.Click += delegate { LoadSettings(); };
            saveStatus = Ui.Hint("", Ui.Scale(this, 420));
            saveStatus.Margin = new Padding(3, 8, 12, 3);
            buttons.Controls.Add(saveButton);
            buttons.Controls.Add(revertButton);
            buttons.Controls.Add(saveStatus);
            settingsPage.Controls.Add(settingsPanel);
            settingsPage.Controls.Add(buttons);

            // Tab 3: Death Recap screenshot
            var recapTab = new TabPage("Death Recap screenshot");
            recapPage = new RecapPage(app, engine, this);
            recapPage.Dock = DockStyle.Fill;
            recapTab.Controls.Add(recapPage);

            tabs.Dock = DockStyle.Fill;
            tabs.TabPages.Add(deathsPage);
            tabs.TabPages.Add(settingsPage);
            tabs.TabPages.Add(recapTab);
            tabs.Padding = new Point(12, 4);

            // Footer
            var footer = new FlowLayoutPanel();
            footer.Dock = DockStyle.Bottom;
            footer.AutoSize = true;
            footer.Padding = new Padding(10, 4, 10, 6);
            var about = Ui.Hint("v" + AppInfo.Version + ". " + AppInfo.NotAffiliated, Ui.Scale(this, 600));
            about.Margin = new Padding(3, 3, 12, 3);
            var openLog = new LinkLabel();
            openLog.Text = "Open the app's log";
            openLog.AutoSize = true;
            openLog.Margin = new Padding(3, 3, 12, 3);
            openLog.LinkClicked += delegate { OpenAppLog(); };
            var quit = new LinkLabel();
            quit.Text = "Quit";
            quit.AutoSize = true;
            quit.Margin = new Padding(3, 3, 3, 3);
            quit.LinkClicked += delegate { app.Quit(); };
            footer.Controls.Add(about);
            footer.Controls.Add(openLog);
            footer.Controls.Add(quit);

            Controls.Add(tabs);
            Controls.Add(footer);
            Controls.Add(header);

            foreach (Death d in engine.Deaths) AddDeathItem(d);
            engine.DeathAdded += OnDeathAdded;
            engine.DeathChanged += OnDeathChanged;
            engine.StatusChanged += UpdateStatus;
            LoadSettings();
            UpdateStatus();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing && !app.Quitting)
            {
                e.Cancel = true;
                if (recapPage.Calibrating) recapPage.CancelCalibration();
                Hide();
                app.HiddenToTray();
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            engine.DeathAdded -= OnDeathAdded;
            engine.DeathChanged -= OnDeathChanged;
            engine.StatusChanged -= UpdateStatus;
            recapPage.CancelCalibration();
            base.OnFormClosed(e);
        }

        public void ShowTab(int index)
        {
            if (index >= 0 && index < tabs.TabPages.Count) tabs.SelectedIndex = index;
        }

        // --- status ----------------------------------------------------------------------

        void PaintDot(object sender, PaintEventArgs e)
        {
            Color c = engine.Healthy ? Ui.Good : (engine.Paused || engine.Priming ? Ui.Warn : Ui.Bad);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(c)) e.Graphics.FillEllipse(b, 1, 1, dot.Width - 3, dot.Height - 3);
        }

        void UpdateStatus()
        {
            if (IsDisposed) return;
            // The engine started following a log: the Settings tab reads it too if it couldn't yet.
            if (engine.LogPath != lastEngineLog)
            {
                lastEngineLog = engine.LogPath;
                if (lastEngineLog != null && !settingsDirty) LoadSettings(false);
            }
            headline.Text = engine.Headline;
            string log = engine.LogPath ?? engine.Settings.LogPath;
            string detail = "Deaths posted this session: " + engine.SessionDeaths;
            if (!string.IsNullOrEmpty(log)) detail += "    Game log: " + log;
            if (engine.LastError != null) detail = "Last problem: " + engine.LastError + "\n" + detail;
            subline.Text = detail;
            dot.Invalidate();
            emptyHint.Visible = deaths.Items.Count == 0;
            recapPage.UpdateState();
        }

        // --- deaths list -------------------------------------------------------------------

        void OnDeathAdded(Death d)
        {
            AddDeathItem(d);
            emptyHint.Visible = false;
        }

        void AddDeathItem(Death d)
        {
            var item = new ListViewItem(new[] { "", "", "", "" });
            item.Tag = d;
            Fill(item, d);
            deaths.Items.Insert(0, item);
            while (deaths.Items.Count > Engine.MaxListed) deaths.Items.RemoveAt(deaths.Items.Count - 1);
        }

        void OnDeathChanged(Death d)
        {
            foreach (ListViewItem item in deaths.Items)
            {
                if (item.Tag == d)
                {
                    Fill(item, d);
                    return;
                }
            }
        }

        static void Fill(ListViewItem item, Death d)
        {
            string when = d.When.Date == DateTime.Today ? d.When.ToString("HH:mm:ss") : d.When.ToString("d MMM HH:mm", CultureInfo.InvariantCulture);
            item.SubItems[0].Text = when;
            item.SubItems[1].Text = d.Character + (d.CharLevel > 0 ? " (" + d.CharLevel + ")" : "");
            item.SubItems[2].Text = GameState.Where(d) + (d.AreaLevel > 0 ? ", level " + d.AreaLevel : "");
            item.SubItems[3].Text = d.Status;
            if (d.Failed && !d.Earlier) item.ForeColor = Ui.Bad;
            else if (d.Earlier || d.Owner != DeathOwner.Mine) item.ForeColor = Ui.Grey;
            else item.ForeColor = SystemColors.WindowText;
        }

        void DeathsMenuOpening(object sender, System.ComponentModel.CancelEventArgs e)
        {
            ContextMenuStrip menu = deaths.ContextMenuStrip;
            menu.Items.Clear();
            Death d = deaths.SelectedItems.Count > 0 ? deaths.SelectedItems[0].Tag as Death : null;
            if (d == null)
            {
                e.Cancel = true;
                return;
            }
            Settings s = engine.Settings;
            if (d.Failed && !d.Earlier && d.Owner == DeathOwner.Mine && d.MessageId == null && !d.PostPending)
            {
                menu.Items.Add("Post it again", null, delegate { engine.Retry(d); });
            }
            if (d.Retracted && d.Failed && (d.MessageId != null || d.RecapMessageId != null))
            {
                menu.Items.Add("Remove it from Discord again", null, delegate { engine.RetryDelete(d); });
            }
            bool postNow = d.Owner != DeathOwner.Mine && !d.Earlier;
            if (!s.IsSure(d.Character) || postNow)
            {
                string text = s.IsSure(d.Character)
                    ? "Post this death (" + d.Character + " is my character)"
                    : d.Character + " is my character: " + (postNow ? "post this death and the next ones" : "always post its deaths");
                menu.Items.Add(text, null, delegate { engine.MakeMine(d.Character, d); });
            }
            if (!s.IsOther(d.Character))
            {
                menu.Items.Add(d.Character + " isn't mine: remove its posts and don't post its deaths", null, delegate { engine.MakeOther(d.Character); });
            }
            menu.Items.Add("Copy", null, delegate
            {
                Clipboard.SetText(d.When.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "  " + d.Character + "  " + GameState.Where(d) + "  " + d.Status);
            });
        }

        // --- settings ----------------------------------------------------------------------

        string lastEngineLog;

        public void LoadSettings(bool rescan = true)
        {
            settingsPanel.LoadFrom(engine.Settings, Installer.IsAutostartOn(), rescan);
            settingsDirty = false;
            saveStatus.Text = "";
            UpdateSaveButtons();
        }

        /// <summary>The app changed the settings itself (new character, other player, log found).</summary>
        public void SettingsChangedOutside()
        {
            settingsPanel.ShowCharacters(engine.Settings);
            if (!settingsDirty) LoadSettings(false);
        }

        void UpdateSaveButtons()
        {
            saveButton.Enabled = settingsDirty;
            revertButton.Enabled = settingsDirty;
            if (settingsDirty) saveStatus.Text = "";
        }

        void SaveSettings()
        {
            string problem = settingsPanel.Problem(false);
            if (problem != null)
            {
                MessageBox.Show(this, problem, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Settings s = engine.Settings;
            settingsPanel.ApplyTo(s);
            string error = app.SaveSettings(true);
            if (error == null)
            {
                try
                {
                    if (Installer.RunningInstalled || AppPaths.TestMode) Installer.SetAutostart(settingsPanel.AutostartChecked);
                }
                catch (Exception e)
                {
                    error = "Couldn't change the Windows start-up setting: " + e.Message;
                }
            }
            if (error != null)
            {
                MessageBox.Show(this, error, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            settingsDirty = false;
            UpdateSaveButtons();
            saveStatus.Text = "Saved.";
            saveStatus.ForeColor = Ui.Good;
        }

        void OpenAppLog()
        {
            try
            {
                if (!File.Exists(AppPaths.LogFile)) AppLog.Write("Log opened.");
                Process.Start(new ProcessStartInfo(AppPaths.LogFile) { UseShellExecute = true });
            }
            catch (Exception e)
            {
                MessageBox.Show(this, "Couldn't open the log: " + e.Message, AppInfo.Name);
            }
        }
    }

    /// <summary>The "Death Recap screenshot" tab: calibration, delay and a preview.</summary>
    internal sealed class RecapPage : UserControl
    {
        readonly TrayApp app;
        readonly Engine engine;
        readonly Form owner;
        readonly Label buttonState;
        readonly Label areaState;
        readonly Button calibrateButton;
        readonly Button cancelButton;
        readonly Label prompt;
        readonly NumericUpDown delay = new NumericUpDown();
        readonly Button previewButton;
        readonly Label previewLabel;
        readonly PictureBox preview = new PictureBox();
        Calibrator calibrator;
        HintOverlay overlay;
        bool loading;

        public RecapPage(TrayApp app, Engine engine, Form owner)
        {
            this.app = app;
            this.engine = engine;
            this.owner = owner;
            Font = Ui.Base;
            AutoScroll = true;
            Padding = new Padding(14, 10, 14, 10);
            int wide = Ui.Scale(this, 700);

            var stack = new FlowLayoutPanel();
            stack.FlowDirection = FlowDirection.TopDown;
            stack.WrapContents = false;
            stack.AutoSize = true;
            stack.Dock = DockStyle.Top;

            var intro = Ui.Hint(
                "After you die, click the Death Recap button in the game. A moment later one screenshot of the recap is taken and added to that death's Discord message.\n\n" +
                "To follow GGG's rules for tools, the mouse is only watched from your death until you click elsewhere in the game or change area, only your own click on the button counts, " +
                "and at most one screenshot is taken per death. Nothing is ever clicked or typed into the game.\n\n" +
                "Needs Death Recap in the game (Path of Exile 2 1.0, December 11, 2026). Play in windowed or borderless windowed mode: exclusive fullscreen can give black screenshots.",
                wide);
            intro.ForeColor = SystemColors.ControlText;
            intro.Margin = new Padding(3, 3, 3, 12);
            stack.Controls.Add(intro);

            buttonState = Ui.Label("");
            buttonState.Font = Ui.Bold;
            areaState = Ui.Label("");
            areaState.Margin = new Padding(3, 0, 3, 8);
            stack.Controls.Add(buttonState);
            stack.Controls.Add(areaState);

            calibrateButton = Ui.Button("Set up the Death Recap button...");
            calibrateButton.Click += delegate { StartCalibration(); };
            cancelButton = Ui.Button("Cancel");
            cancelButton.Visible = false;
            cancelButton.Click += delegate { CancelCalibration(); };
            stack.Controls.Add(Ui.Row(calibrateButton, cancelButton));
            stack.Controls.Add(Ui.Hint("Die in the game and stay on the death screen first. You'll hover over the corners of the button and of the recap panel, pressing Ctrl+Alt+M at each.", wide));
            prompt = Ui.Label("");
            prompt.Font = Ui.Bold;
            prompt.ForeColor = Ui.Bad;
            prompt.MaximumSize = new Size(wide, 0);
            prompt.Visible = false;
            stack.Controls.Add(prompt);

            delay.Minimum = 100;
            delay.Maximum = 5000;
            delay.Increment = 100;
            delay.Width = Ui.Scale(this, 80);
            delay.ValueChanged += delegate { DelayChanged(); };
            var delayLabel = Ui.Label("Wait after the click:");
            var ms = Ui.Label("ms, so the recap is open when the screenshot is taken");
            stack.Controls.Add(Ui.Row(delayLabel, delay, ms));

            previewButton = Ui.Button("Take a test screenshot");
            previewButton.Click += delegate { TakePreview(); };
            previewLabel = Ui.Hint("Shows what would be captured. It isn't posted.", wide);
            previewLabel.Margin = new Padding(6, 8, 3, 3);
            stack.Controls.Add(Ui.Row(previewButton, previewLabel));
            preview.SizeMode = PictureBoxSizeMode.Zoom;
            preview.Size = new Size(Ui.Scale(this, 480), Ui.Scale(this, 200));
            preview.BorderStyle = BorderStyle.FixedSingle;
            preview.Visible = false;
            stack.Controls.Add(preview);

            Controls.Add(stack);
            UpdateState();
        }

        public bool Calibrating
        {
            get { return calibrator != null; }
        }

        public void UpdateState()
        {
            if (IsDisposed) return;
            Settings s = engine.Settings;
            loading = true;
            delay.Value = Math.Max(delay.Minimum, Math.Min(delay.Maximum, s.CaptureDelayMs));
            loading = false;
            if (!s.CaptureOnRecapClick) buttonState.Text = "Screenshots are turned off in Settings.";
            else if (Frac.Valid(s.ButtonRect)) buttonState.Text = "The Death Recap button is set up. Screenshots are on.";
            else buttonState.Text = "The Death Recap button isn't set up yet, so no screenshots are taken.";
            buttonState.ForeColor = s.CaptureOnRecapClick && Frac.Valid(s.ButtonRect) ? Ui.Good : Ui.Grey;
            areaState.Text = Frac.Valid(s.ButtonRect)
                ? "Screenshot area: " + (Frac.Valid(s.CaptureRect) ? "the recap panel" : "the whole game window")
                : "";
        }

        void DelayChanged()
        {
            if (loading) return;
            engine.Settings.CaptureDelayMs = (int)delay.Value;
            app.SaveSettings(true);
        }

        void StartCalibration()
        {
            if (calibrator != null) return;
            var c = new Calibrator(engine.FindGameWindow);
            string error = c.Start();
            if (error != null)
            {
                ShowPrompt(error);
                return;
            }
            calibrator = c;
            engine.Calibrating = true;
            c.Prompt += ShowPrompt;
            c.Finished += CalibrationFinished;
            calibrateButton.Enabled = false;
            cancelButton.Visible = true;
            overlay = new HintOverlay();
            ShowPrompt(c.CurrentStep);
        }

        void ShowPrompt(string text)
        {
            prompt.Text = text;
            prompt.Visible = text.Length > 0;
            if (overlay != null && !overlay.IsDisposed) overlay.ShowText(text, engine.FindGameWindow());
        }

        void CalibrationFinished(double[] button, double[] capture, string error)
        {
            EndCalibration();
            if (error != null)
            {
                ShowPrompt(error);
                return;
            }
            engine.Settings.ButtonRect = button;
            engine.Settings.CaptureRect = capture;
            string saveError = app.SaveSettings(true);
            ShowPrompt(saveError ?? "Done. The next time you click Death Recap after a death, a screenshot is posted.");
            prompt.ForeColor = saveError == null ? Ui.Good : Ui.Bad;
            UpdateState();
        }

        public void CancelCalibration()
        {
            if (calibrator == null) return;
            EndCalibration();
            ShowPrompt("Cancelled. Nothing was changed.");
        }

        void EndCalibration()
        {
            if (calibrator != null)
            {
                calibrator.Prompt -= ShowPrompt;
                calibrator.Finished -= CalibrationFinished;
                calibrator.Dispose();
                calibrator = null;
            }
            if (overlay != null)
            {
                overlay.Close();
                overlay.Dispose();
                overlay = null;
            }
            engine.Calibrating = false;
            calibrateButton.Enabled = true;
            cancelButton.Visible = false;
            prompt.ForeColor = Ui.Bad;
        }

        /// <summary>One capture, on this button click, shown here and never posted.</summary>
        void TakePreview()
        {
            IntPtr game = engine.FindGameWindow();
            if (game == IntPtr.Zero)
            {
                previewLabel.Text = "The game window wasn't found. Start Path of Exile 2 first.";
                return;
            }
            previewButton.Enabled = false;
            owner.Hide();
            if (Native.IsIconic(game)) Native.ShowWindow(game, Native.SW_RESTORE);
            Native.SetForegroundWindow(game);
            var timer = new Timer();
            timer.Interval = 500;
            timer.Tick += delegate
            {
                timer.Stop();
                timer.Dispose();
                string text;
                try
                {
                    Settings s = engine.Settings;
                    Rectangle area = GameWindow.ClientRect(game);
                    Rectangle region = Frac.Valid(s.CaptureRect) ? Frac.ToScreen(s.CaptureRect, area) : area;
                    Bitmap bmp = ScreenCapture.Capture(region, s.MaxImageWidth);
                    Image old = preview.Image;
                    preview.Image = bmp;
                    if (old != null) old.Dispose();
                    preview.Visible = true;
                    text = "Preview only, not posted: " + bmp.Width + " x " + bmp.Height + " pixels of " + (Frac.Valid(s.CaptureRect) ? "the recap panel." : "the game window.");
                }
                catch (Exception e)
                {
                    text = "The test screenshot failed: " + e.Message;
                }
                previewLabel.Text = text;
                previewButton.Enabled = true;
                app.ShowWindow();
            };
            timer.Start();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                CancelCalibration();
                if (preview.Image != null) preview.Image.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
