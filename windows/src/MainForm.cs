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
            Ui.FitToScreen(this);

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
            settingsPanel.LinkClicked += delegate { app.DiscordClicked(); };
            settingsPanel.ShowLinking(app.LinkingDiscord, null);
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

            // Tab 3: Death Summary screenshot
            var recapTab = new TabPage("Death Summary screenshot");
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
            string detail = "Deaths this session: " + engine.SessionDeaths;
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
            if (d.Failed && !d.Earlier && d.Owner == DeathOwner.Mine && d.MessageId == null && !d.PostPending && !d.RecapPending)
            {
                menu.Items.Add(d.Shots > 0 ? "Post it again (as text)" : "Post it again", null, delegate { engine.Retry(d); });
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
            settingsPanel.ShowDiscord(engine.Settings);
            if (!settingsDirty) LoadSettings(false);
            // Unsaved edits are kept; the game log box still follows a log the app found.
            else settingsPanel.FollowLog(engine.Settings.LogPath);
        }

        /// <summary>A Discord sign-in started or stopped (from the Settings tab or the tray menu). problem: why it failed, or null.</summary>
        public void DiscordLinkUpdated(bool linking, string problem)
        {
            settingsPanel.ShowLinking(linking, problem);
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
            // Saved, the linked account too: a link that couldn't be saved before is over.
            settingsPanel.ShowLinking(app.LinkingDiscord, null);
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

    /// <summary>The "Death Summary screenshot" tab: how it works, the wait after a click, and tests.</summary>
    internal sealed class RecapPage : UserControl
    {
        readonly TrayApp app;
        readonly Engine engine;
        readonly Form owner;
        readonly Label state;
        readonly NumericUpDown delay = new NumericUpDown();
        readonly Button previewButton;
        readonly Button fileButton;
        readonly Label previewLabel;
        readonly PictureBox preview = new PictureBox();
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
                "After you die, open the Death Summary in the game (the button left of Resurrect at Checkpoint). A moment later one screenshot is taken, " +
                "and the death is posted to Discord with it. If you resurrect without opening it, the death is posted as text. There's nothing to set up.\n\n" +
                "After each of your clicks in the game while you're dead, the app looks for two texts the game always shows the same way. " +
                "The title DEATH SUMMARY: the panel is open, so it's posted. The red YOU HAVE DIED: you're still on the death screen, so it waits for your next click. " +
                "Neither: you resurrected, so it stops watching (not after a click on the game's Death Screen Visibility box, which hides the death screen). " +
                "If it can't tell (a text half hidden, a blank screenshot), it waits for your next click. After two blank screenshots in a row it stops, as the Death Summary can't be seen.\n\n" +
                "To follow GGG's rules for tools, the mouse is only watched from your death until then, each of your own clicks gives at most one screenshot, " +
                "and only one is posted per death. Nothing is ever clicked or typed into the game.\n\n" +
                "Needs the Death Summary in the game (Path of Exile 2 1.0, December 11, 2026). Play in windowed or borderless windowed mode: exclusive fullscreen can give black screenshots.",
                wide);
            intro.ForeColor = SystemColors.ControlText;
            intro.Margin = new Padding(3, 3, 3, 12);
            stack.Controls.Add(intro);

            state = Ui.Label("");
            state.Font = Ui.Bold;
            state.Margin = new Padding(3, 0, 3, 8);
            stack.Controls.Add(state);

            delay.Minimum = 100;
            delay.Maximum = 5000;
            delay.Increment = 100;
            delay.Width = Ui.Scale(this, 80);
            delay.ValueChanged += delegate { DelayChanged(); };
            var delayLabel = Ui.Label("Wait after a click:");
            var ms = Ui.Label("ms, so the Death Summary is open when the screenshot is taken");
            stack.Controls.Add(Ui.Row(delayLabel, delay, ms));

            previewButton = Ui.Button("Take a test screenshot");
            previewButton.Click += delegate { TakePreview(); };
            int beside = wide - Ui.Scale(this, 230); // room for the button
            var previewHint = Ui.Hint("Switches to the game and takes one screenshot. Nothing is posted.", beside);
            previewHint.Margin = new Padding(6, 8, 3, 3);
            stack.Controls.Add(Ui.Row(previewButton, previewHint));
            fileButton = Ui.Button("Check a saved screenshot...");
            fileButton.Click += delegate { CheckFile(); };
            var fileHint = Ui.Hint("A picture of the whole game window (PNG, JPG or BMP), such as one taken with the game's screenshot key. Nothing is posted.", beside);
            fileHint.Margin = new Padding(6, 8, 3, 3);
            stack.Controls.Add(Ui.Row(fileButton, fileHint));
            previewLabel = Ui.Hint("", wide);
            previewLabel.ForeColor = SystemColors.ControlText;
            previewLabel.Margin = new Padding(3, 8, 3, 3);
            stack.Controls.Add(previewLabel);
            preview.SizeMode = PictureBoxSizeMode.Zoom;
            preview.Size = new Size(Ui.Scale(this, 480), Ui.Scale(this, 300));
            preview.BorderStyle = BorderStyle.FixedSingle;
            preview.Visible = false;
            stack.Controls.Add(preview);

            Controls.Add(stack);
            UpdateState();
        }

        public void UpdateState()
        {
            if (IsDisposed) return;
            Settings s = engine.Settings;
            loading = true;
            delay.Value = Math.Max(delay.Minimum, Math.Min(delay.Maximum, s.CaptureDelayMs));
            loading = false;
            Color color = Ui.Good;
            if (engine.Paused)
            {
                state.Text = "Posting is paused.";
                color = Ui.Grey;
            }
            else if (!engine.HasWebhook)
            {
                state.Text = "Nothing is posted until a Discord webhook is set in the Settings tab.";
                color = Ui.Bad;
            }
            else if (engine.Armed != null) state.Text = "Watching your death screen now.";
            else if (engine.Priming)
            {
                state.Text = "Reading the game log...";
                color = Ui.Grey;
            }
            else if (engine.LogPath == null)
            {
                state.Text = "Not ready: see the problem at the top of the window.";
                color = Ui.Bad;
            }
            else state.Text = "Ready for your next death.";
            // A post that failed, or screenshots that came out blank: the next death is still watched.
            if (color == Ui.Good && engine.LastError != null)
            {
                state.Text += " The last problem is shown at the top of the window.";
                color = Ui.Warn;
            }
            state.ForeColor = color;
        }

        void DelayChanged()
        {
            if (loading) return;
            engine.Settings.CaptureDelayMs = (int)delay.Value;
            app.SaveSettings(true);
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
                Rectangle client = GameWindow.ClientRect(game);
                int maxWidth = engine.Settings.MaxImageWidth;
                RunCheck(() => DeathScreen.Take(ScreenCapture.Capture, client, maxWidth, true), "The screenshot", () =>
                {
                    previewButton.Enabled = true;
                    app.ShowWindow();
                });
            };
            timer.Start();
        }

        /// <summary>Checks a picture saved earlier, as if it had been taken after a click. Nothing is posted.</summary>
        void CheckFile()
        {
            string path;
            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = "Check a saved screenshot";
                dlg.Filter = "Pictures (*.png, *.jpg, *.bmp)|*.png;*.jpg;*.jpeg;*.bmp|All files|*.*";
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                path = dlg.FileName;
            }
            fileButton.Enabled = false;
            int maxWidth = engine.Settings.MaxImageWidth;
            RunCheck(() =>
            {
                using (Bitmap picture = LoadPicture(path)) return DeathScreen.Analyze(picture, maxWidth, true);
            }, "\"" + Path.GetFileName(path) + "\"", () => fileButton.Enabled = true);
        }

        static Bitmap LoadPicture(string path)
        {
            using (var stream = File.OpenRead(path))
            {
                Image img;
                try
                {
                    img = Image.FromStream(stream);
                }
                catch (ArgumentException)
                {
                    throw new InvalidOperationException("it isn't a picture this app can read (PNG, JPG or BMP).");
                }
                using (img) return new Bitmap(img);
            }
        }

        /// <summary>Runs a check on a pool thread (it takes a moment) and shows the result here.</summary>
        void RunCheck(Func<DeathScreenShot> work, string what, Action done)
        {
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                DeathScreenShot shot = null;
                Exception error = null;
                try
                {
                    shot = work();
                }
                catch (Exception e)
                {
                    error = e;
                }
                try
                {
                    BeginInvoke(new Action(() => ShowResult(shot, error, what, done)));
                }
                catch (InvalidOperationException)
                {
                    if (shot != null) shot.Dispose();
                }
            });
        }

        void ShowResult(DeathScreenShot shot, Exception error, string what, Action done)
        {
            done();
            if (IsDisposed)
            {
                if (shot != null) shot.Dispose();
                return;
            }
            if (error != null)
            {
                previewLabel.Text = "The check failed: " + error.Message;
                return;
            }
            try
            {
                previewLabel.Text = "Test only, nothing posted. " + Explain(shot, what);
                Bitmap show;
                if (shot.View == DeathView.Summary)
                {
                    show = shot.Image;
                    shot.Image = null;
                }
                else
                {
                    show = shot.Screen;
                    shot.Screen = null;
                }
                Image old = preview.Image;
                preview.Image = show;
                if (old != null) old.Dispose();
                preview.Visible = show != null;
            }
            finally
            {
                shot.Dispose();
            }
        }

        internal static string Explain(DeathScreenShot shot, string what)
        {
            string summary = DeathScreenShot.Likeness(shot.Summary.Score), died = DeathScreenShot.Likeness(shot.Died.Score);
            if (shot.View == DeathView.Summary)
            {
                return what + " shows the Death Summary (likeness " + summary + "), so this is the picture that would be posted, " +
                       shot.Image.Width + " x " + shot.Image.Height + " pixels.";
            }
            if (shot.View == DeathView.YouHaveDied)
            {
                return what + " shows YOU HAVE DIED (likeness " + died + "), not the Death Summary (" + summary + "). " +
                       "After a click, that means you're still on the death screen, so the app would wait for your next click.";
            }
            string needed = DeathScreenShot.Likeness(DeathScreen.Threshold);
            if (shot.View == DeathView.Unclear && shot.Blank)
            {
                return what + " is blank, so the app can't tell what it shows. After a click it would wait for the next one, and stop watching if that's blank too. " +
                       "If the game is in exclusive fullscreen, switch it to windowed or borderless windowed.";
            }
            if (shot.View == DeathView.Unclear)
            {
                return what + " shows something only partly like DEATH SUMMARY (likeness " + summary + ") or YOU HAVE DIED (" + died + "); " +
                       needed + " is needed. Something may be over the text, so the app can't tell and would wait for your next click.";
            }
            return what + " shows neither DEATH SUMMARY (likeness " + summary + ") nor YOU HAVE DIED (" + died + "); " +
                   needed + " is needed. After a click, that means you resurrected, so the app would stop watching.";
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && preview.Image != null) preview.Image.Dispose();
            base.Dispose(disposing);
        }
    }
}
