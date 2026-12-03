using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace DeathRecapPoster
{
    internal static class Ui
    {
        public static readonly Font Base = new Font("Segoe UI", 9f);
        public static readonly Font Bold = new Font("Segoe UI", 9f, FontStyle.Bold);
        public static readonly Font Headline = new Font("Segoe UI Semibold", 12f);
        public static readonly Color Grey = Color.FromArgb(96, 96, 96);
        public static readonly Color Good = Color.FromArgb(46, 139, 87);
        public static readonly Color Bad = Color.FromArgb(178, 34, 34);
        public static readonly Color Warn = Color.FromArgb(200, 120, 0);

        public static Label Label(string text)
        {
            var l = new Label();
            l.Text = text;
            l.AutoSize = true;
            l.Margin = new Padding(3, 7, 10, 3);
            return l;
        }

        public static Label Hint(string text, int maxWidth)
        {
            var l = new Label();
            l.Text = text;
            l.AutoSize = true;
            l.MaximumSize = new Size(maxWidth, 0);
            l.ForeColor = Grey;
            l.UseMnemonic = false;  // shows an & as it is (names can have one)
            l.Margin = new Padding(3, 0, 3, 6);
            return l;
        }

        public static Button Button(string text)
        {
            var b = new Button();
            b.Text = text;
            b.AutoSize = true;
            b.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            b.Padding = new Padding(6, 1, 6, 1);
            b.UseVisualStyleBackColor = true;
            return b;
        }

        public static CheckBox Check(string text)
        {
            var c = new CheckBox();
            c.Text = text;
            c.AutoSize = true;
            c.Margin = new Padding(3, 4, 3, 2);
            return c;
        }

        public static FlowLayoutPanel Row(params Control[] controls)
        {
            var p = new FlowLayoutPanel();
            p.AutoSize = true;
            p.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            p.WrapContents = false;
            p.Margin = new Padding(0);
            p.Controls.AddRange(controls);
            return p;
        }

        public static int Scale(Control c, int px)
        {
            return (int)Math.Round(px * c.DeviceDpi / 96.0);
        }

        /// <summary>Keeps a window within the screen's work area (the screen without the taskbar).</summary>
        public static void FitToScreen(Form f)
        {
            FitToScreen(f, Screen.FromPoint(Cursor.Position).WorkingArea);
        }

        public static void FitToScreen(Form f, Rectangle workArea)
        {
            f.MinimumSize = new Size(Math.Min(f.MinimumSize.Width, workArea.Width), Math.Min(f.MinimumSize.Height, workArea.Height));
            f.Size = new Size(Math.Min(f.Width, workArea.Width), Math.Min(f.Height, workArea.Height));
        }
    }

    /// <summary>The settings form, used in the setup window and in the main window's Settings tab.</summary>
    internal sealed class SettingsPanel : UserControl
    {
        public event EventHandler Changed;
        /// <summary>The Discord account button: link, cancel linking, or unlink (the window does it).</summary>
        public event EventHandler LinkClicked;

        readonly bool setupMode;
        readonly TextBox webhook = new TextBox();
        readonly CheckBox showWebhook;
        readonly Button testButton;
        readonly Label testResult;
        readonly Button linkButton;
        readonly Label discordInfo;
        string linkedId = "", linkedName = "", linkedAvatar = "";  // the linked Discord account, as last shown
        bool linking;                   // a Discord sign-in is running
        string linkProblem;             // why the last one failed, or null
        readonly Label characterInfo;   // the Settings tab only: setup lists no characters
        readonly CheckBox autostart;
        readonly TextBox logPath = new TextBox();
        readonly Button browseLog;
        readonly Label logHint;
        const string LogHint = "The game's logs\\Client.txt. Found automatically; change it only if it's wrong.";
        readonly TextBox saveDir = new TextBox();
        readonly Button browseSave;
        bool loading;
        string loadedLog = "";          // the game log as the app last set the box (to tell whether you edited it)
        int scanGeneration;
        Settings known;                 // what the app knows about characters
        List<SeenCharacter> scanned;    // what the game log says
        string scanNote;                // reading, not found, or an error
        string scanTyped;               // the game log box when the log was last read
        string runningTyped;            // the game log box for the scan that is running, or null
        internal static Func<string> DetectLog = () => LogLocator.Detect(new Settings());  // tests swap it

        public SettingsPanel(bool setupMode)
        {
            this.setupMode = setupMode;
            Font = Ui.Base;
            AutoScroll = true;
            Padding = new Padding(12, 10, 12, 10);
            int wide = Ui.Scale(this, 520);

            var grid = new TableLayoutPanel();
            grid.ColumnCount = 3;
            grid.AutoSize = true;
            grid.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            grid.Dock = DockStyle.Top;
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            // Discord
            webhook.UseSystemPasswordChar = true;
            webhook.Dock = DockStyle.Fill;
            webhook.Margin = new Padding(3, 4, 3, 3);
            showWebhook = Ui.Check("Show");
            showWebhook.Margin = new Padding(3, 6, 3, 2);
            showWebhook.CheckedChanged += delegate { webhook.UseSystemPasswordChar = !showWebhook.Checked; };
            AddRow(grid, "Discord webhook", webhook, showWebhook);
            testButton = Ui.Button("Send a test message");
            testButton.Click += delegate { TestWebhook(); };
            testResult = Ui.Hint("", wide);
            testResult.Margin = new Padding(6, 8, 3, 3);
            AddRow(grid, "", Ui.Row(testButton, testResult), null);
            AddRow(grid, "", Ui.Hint("In Discord: channel settings > Integrations > Webhooks > New Webhook > Copy Webhook URL. Anyone who has the URL can post to that channel, so keep it private.", wide), null);

            // Discord account: posts have its name and picture, else the webhook's own.
            linkButton = Ui.Button("Link your Discord account...");
            linkButton.Click += delegate
            {
                var h = LinkClicked;
                if (h != null) h(this, EventArgs.Empty);
            };
            linkButton.Visible = DiscordLogin.Offered;
            AddRow(grid, "Discord account", linkButton, null);
            discordInfo = Ui.Hint("", wide);
            discordInfo.Margin = new Padding(3, 2, 3, 6);
            AddRow(grid, "", discordInfo, null);

            // Characters: found in the game log, there's nothing to pick.
            if (!setupMode)
            {
                characterInfo = Ui.Hint("", wide);
                characterInfo.ForeColor = SystemColors.ControlText;
                characterInfo.Margin = new Padding(3, 7, 3, 3);
                AddRow(grid, "Characters", characterInfo, null);
                AddRow(grid, "", Ui.Hint("Found in the game log, so there's nothing to pick: the deaths of all your characters are posted, old and new ones. " +
                    "Players who join or leave your area, or die there after you, are other players and never posted. " +
                    "If the app gets one wrong, right-click its death in the Deaths list.", wide), null);
            }

            autostart = Ui.Check("Start with Windows");
            AddRow(grid, "Windows", autostart, null);

            // Files
            logPath.Dock = DockStyle.Fill;
            logPath.Margin = new Padding(3, 4, 3, 3);
            browseLog = Ui.Button("Browse...");
            browseLog.Click += delegate { BrowseLog(); };
            AddRow(grid, "Game log", logPath, browseLog);
            logHint = Ui.Hint(LogHint, wide);
            AddRow(grid, "", logHint, null);
            logPath.TextChanged += delegate
            {
                // Setup: a note that the game log wasn't found (or couldn't be read) is wrong once
                // another path is typed in. A wrong one is still caught at Install.
                if (setupMode && !loading && runningTyped == null && scanNote != null)
                {
                    scanNote = null;
                    RenderCharacters();
                }
            };
            saveDir.Dock = DockStyle.Fill;
            saveDir.Margin = new Padding(3, 4, 3, 3);
            browseSave = Ui.Button("Browse...");
            browseSave.Click += delegate { BrowseSaveDir(); };
            AddRow(grid, "Keep screenshots in", saveDir, browseSave);
            AddRow(grid, "", Ui.Hint("Optional: also save each Death Summary screenshot in this folder.", wide), null);

            foreach (Control c in new Control[] { webhook, logPath, saveDir })
            {
                c.TextChanged += delegate { RaiseChanged(); };
            }
            autostart.CheckedChanged += delegate { RaiseChanged(); };
            Controls.Add(grid);
        }

        static void AddRow(TableLayoutPanel grid, string label, Control main, Control extra)
        {
            int row = grid.RowCount++;
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            if (label.Length > 0) grid.Controls.Add(Ui.Label(label), 0, row);
            grid.Controls.Add(main, 1, row);
            if (extra != null) grid.Controls.Add(extra, 2, row);
        }

        void RaiseChanged()
        {
            if (loading) return;
            var h = Changed;
            if (h != null) h(this, EventArgs.Empty);
        }

        public bool AutostartChecked
        {
            get { return autostart.Checked; }
        }

        // --- load / save -----------------------------------------------------------------

        /// <summary>Shows s. The game log is read again unless rescan is false and its path is the same.</summary>
        public void LoadFrom(Settings s, bool autostartOn, bool rescan = true)
        {
            loading = true;
            try
            {
                webhook.Text = s.WebhookUrl;
                autostart.Checked = autostartOn;
                logPath.Text = s.LogPath;
                loadedLog = (s.LogPath ?? "").Trim();
                saveDir.Text = s.SaveDir;
            }
            finally
            {
                loading = false;
            }
            ShowCharacters(s);
            ShowDiscord(s);
            string typed = logPath.Text.Trim();
            bool needed = runningTyped != null
                ? runningTyped != typed
                : scanned == null || scanTyped != typed;
            if (rescan || needed) StartScan();
        }

        /// <summary>Whether a Discord account is linked.</summary>
        public void ShowDiscord(Settings s)
        {
            linkedId = s.DiscordUserId ?? "";
            linkedName = s.DiscordName ?? "";
            linkedAvatar = s.DiscordAvatarUrl ?? "";
            ShowDiscordState();
        }

        /// <summary>Whether a Discord sign-in is running, and why the last one failed (null if it didn't).</summary>
        public void ShowLinking(bool running, string problem)
        {
            linking = running;
            linkProblem = problem;
            ShowDiscordState();
        }

        // The linked Discord account as last shown: posts are made with its name and picture.
        Settings LinkedView()
        {
            var view = new Settings();
            view.DiscordUserId = linkedId;
            view.DiscordName = linkedName;
            view.DiscordAvatarUrl = linkedAvatar;
            return view;
        }

        /// <summary>The Discord account: linking, linked (and the name posts are made under), or not.</summary>
        void ShowDiscordState()
        {
            Settings view = LinkedView();
            discordInfo.ForeColor = Ui.Grey;
            if (!DiscordLogin.Offered)
            {
                discordInfo.Text = "Posts are made with the webhook's own name and picture.";
            }
            else if (linking)
            {
                linkButton.Text = "Cancel linking";
                discordInfo.Text = DiscordLinker.BrowserMessage;
            }
            else if (view.DiscordLinked)
            {
                linkButton.Text = "Unlink";
                discordInfo.Text = "Linked as " + linkedName + ": deaths are posted with your Discord picture. " + view.PostNameNote(false);
                if (linkProblem != null)
                {
                    // Linked, but the settings couldn't be saved: the link is lost when the app restarts.
                    discordInfo.Text = linkProblem;
                    discordInfo.ForeColor = Ui.Bad;
                }
            }
            else
            {
                linkButton.Text = "Link your Discord account...";
                discordInfo.Text = "Optional: posts then show your Discord name and picture. Without it, they show the webhook's own name and picture.";
                if (linkProblem != null)
                {
                    discordInfo.Text = linkProblem;
                    discordInfo.ForeColor = Ui.Bad;
                }
            }
        }

        /// <summary>The app learned something about characters (a new one, another player).</summary>
        public void ShowCharacters(Settings s)
        {
            known = s.Clone();
            RenderCharacters();
        }

        void RenderCharacters()
        {
            if (known == null) return;
            if (setupMode)
            {
                // Setup lists no characters: it only says when the game log can't be used.
                bool problem = scanNote != null && runningTyped == null;
                logHint.Text = problem ? scanNote : LogHint;
                logHint.ForeColor = problem ? SystemColors.ControlText : Ui.Grey;
                return;
            }
            // The same rules the app follows, applied to what the log says.
            Settings view = known.Clone();
            if (scanned != null) view.Learn(scanned);
            var mine = new List<string>();
            var others = new List<string>();
            if (scanned != null)
            {
                foreach (SeenCharacter c in scanned) (view.IsOther(c.Name) ? others : mine).Add(c.Name);
            }
            foreach (string n in view.Characters) AddName(mine, n);
            foreach (string n in view.OtherPlayers) AddName(others, n);
            mine.RemoveAll(n => view.IsOther(n));
            string text = scanNote ?? "";
            if (mine.Count + others.Count == 0)
            {
                if (text.Length == 0) text = "None in the game log yet: they're found as you play.";
            }
            else
            {
                if (text.Length > 0) text += "\n";
                text += "Yours, posted (" + mine.Count + "): " + (mine.Count > 0 ? Names(mine) : "none yet");
                if (others.Count > 0) text += "\nOther players, never posted (" + others.Count + "): " + Names(others);
            }
            characterInfo.Text = text;
        }

        static void AddName(List<string> list, string name)
        {
            if (!list.Exists(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase))) list.Add(name);
        }

        static string Names(List<string> names)
        {
            const int Shown = 25;
            if (names.Count <= Shown) return string.Join(", ", names.ToArray());
            return string.Join(", ", names.GetRange(0, Shown).ToArray()) + " and " + (names.Count - Shown) + " more";
        }

        /// <summary>
        /// The app changed the game log itself (it found or followed another one) while other
        /// edits here aren't saved yet: the box shows it, unless you edited the box.
        /// </summary>
        public void FollowLog(string path)
        {
            if (!string.Equals(logPath.Text.Trim(), loadedLog, StringComparison.OrdinalIgnoreCase)) return;
            loading = true;
            try
            {
                logPath.Text = path ?? "";
            }
            finally
            {
                loading = false;
            }
            loadedLog = (path ?? "").Trim();
        }

        public void ApplyTo(Settings s)
        {
            s.WebhookUrl = webhook.Text.Trim();
            // The game log only if you changed the box: else it's kept as the app has it, which
            // may be a log it followed since the box was filled.
            string typed = logPath.Text.Trim();
            if (!string.Equals(typed, loadedLog, StringComparison.OrdinalIgnoreCase)) s.LogPath = typed;
            loadedLog = (s.LogPath ?? "").Trim();
            s.SaveDir = saveDir.Text.Trim();
        }

        /// <summary>Checks the input. Returns null if it's fine, else what to fix.</summary>
        public string Problem(bool webhookRequired)
        {
            string url = webhook.Text.Trim();
            if (url.Length == 0 && webhookRequired) return "Paste your Discord webhook URL first.";
            if (url.Length > 0 && !DiscordClient.LooksLikeWebhook(url)) return "That doesn't look like a Discord webhook URL. It starts with https://discord.com/api/webhooks/";
            string log = logPath.Text.Trim();
            if (log.Length > 0 && !File.Exists(log)) return "The game log wasn't found at " + log + ". Clear the box to find it automatically.";
            return null;
        }

        // --- actions -------------------------------------------------------------------

        void TestWebhook()
        {
            string url = webhook.Text.Trim();
            if (!DiscordClient.LooksLikeWebhook(url))
            {
                SetTestResult("Paste a Discord webhook URL first.", Ui.Bad);
                return;
            }
            // Posted the way deaths will be: with the linked Discord account's name and picture, if any.
            Settings view = LinkedView();
            var client = new DiscordClient(url, view.PostName(), view.PostAvatar());
            testButton.Enabled = false;
            SetTestResult("Sending...", Ui.Grey);
            ThreadPool.QueueUserWorkItem(delegate
            {
                string error;
                try
                {
                    error = Embeds.TestWebhook(client);
                }
                catch (Exception e)
                {
                    error = "unexpected error: " + e.Message;
                }
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        testButton.Enabled = true;
                        if (error == null) SetTestResult("Sent. Check the channel: a test message with a red picture.", Ui.Good);
                        else SetTestResult("Failed: " + error, Ui.Bad);
                    }));
                }
                catch (InvalidOperationException)
                {
                }
            });
        }

        void SetTestResult(string text, Color color)
        {
            testResult.Text = text;
            testResult.ForeColor = color;
        }

        void StartScan()
        {
            int generation = ++scanGeneration;
            // The result comes back through the UI thread's context: it works before this panel
            // has a window handle (the Settings tab not shown yet), where BeginInvoke would fail.
            SynchronizationContext ui = SynchronizationContext.Current;
            bool emptyBox = logPath.Text.Trim().Length == 0;
            string typed = logPath.Text.Trim();
            runningTyped = typed;
            scanNote = "Reading the game log...";
            RenderCharacters();
            ThreadPool.QueueUserWorkItem(delegate
            {
                string path = null;
                List<SeenCharacter> found = null;
                string error = null;
                try
                {
                    path = typed.Length > 0 && File.Exists(typed) ? typed : DetectLog();
                    if (path != null) found = CharacterScanner.Scan(path, Engine.HistoryBytes);
                }
                catch (Exception e)
                {
                    error = e.Message;
                }
                SendOrPostCallback finish = delegate { FinishScan(generation, typed, path, found, error, emptyBox); };
                try
                {
                    if (ui != null) ui.Post(finish, null);
                    else BeginInvoke(finish, (object)null);
                }
                catch (InvalidOperationException)
                {
                }
            });
        }

        void FinishScan(int generation, string typed, string path, List<SeenCharacter> found, string error, bool fillLogPath)
        {
            if (generation != scanGeneration || IsDisposed) return;
            runningTyped = null;
            scanned = null;
            if (path == null)
            {
                scanNote = "The game log wasn't found yet. Start Path of Exile 2 once, or choose its logs\\Client.txt" + (setupMode ? " with Browse." : " below.");
                RenderCharacters();
                return;
            }
            bool filled = fillLogPath && logPath.Text.Trim().Length == 0;
            if (filled) logPath.Text = path;
            if (error != null)
            {
                scanNote = "Couldn't read the game log: " + error;
            }
            else
            {
                scanNote = null;
                scanned = found;
                // What was read, which isn't what's in the box if it was edited meanwhile.
                scanTyped = filled ? path : typed;
            }
            RenderCharacters();
        }

        void BrowseLog()
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = "Choose the game's logs\\Client.txt";
                dlg.Filter = "Client.txt|Client.txt|Text files|*.txt";
                string current = logPath.Text.Trim();
                if (current.Length > 0 && Directory.Exists(Path.GetDirectoryName(current))) dlg.InitialDirectory = Path.GetDirectoryName(current);
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    logPath.Text = dlg.FileName;
                    StartScan();
                }
            }
        }

        void BrowseSaveDir()
        {
            using (var dlg = new FolderBrowserDialog())
            {
                dlg.Description = "Folder for Death Summary screenshots";
                if (saveDir.Text.Trim().Length > 0) dlg.SelectedPath = saveDir.Text.Trim();
                if (dlg.ShowDialog(this) == DialogResult.OK) saveDir.Text = dlg.SelectedPath;
            }
        }
    }
}
