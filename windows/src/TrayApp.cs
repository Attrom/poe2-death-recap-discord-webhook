using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace DeathRecapPoster
{
    /// <summary>The running app: tray icon, engine, and the window when it's open.</summary>
    internal sealed class TrayApp : ApplicationContext
    {
        readonly Control marshal = new Control();
        readonly NotifyIcon tray = new NotifyIcon();
        readonly ToolStripMenuItem pauseItem;
        readonly ToolStripMenuItem discordItem;
        DiscordLogin login;
        readonly Engine engine;
        readonly Settings settings;
        readonly EventWaitHandle showEvent;
        readonly EventWaitHandle quitEvent;
        readonly RegisteredWaitHandle showWait;
        readonly RegisteredWaitHandle quitWait;
        readonly Icon trayIcon;
        readonly Icon windowIcon;
        MainForm form;
        bool toldAboutTray;
        public bool Quitting;

        public TrayApp(Settings settings, bool showWindow, bool justInstalled)
        {
            this.settings = settings;
            IntPtr force = marshal.Handle; // a window handle, so other threads can reach the UI thread
            trayIcon = AppIcon.Create(SystemInformation.SmallIconSize.Width);
            windowIcon = AppIcon.Create(32);

            engine = new Engine(settings, marshal);
            engine.StatusChanged += UpdateTray;
            engine.SettingsChanged += delegate
            {
                SaveSettings(false);
                if (form != null && !form.IsDisposed) form.SettingsChangedOutside();
            };
            engine.Notify += (message, error) => Balloon(message, error);

            var menu = new ContextMenuStrip();
            var open = new ToolStripMenuItem("Open " + AppInfo.Name, null, delegate { ShowWindow(); });
            open.Font = new Font(menu.Font, FontStyle.Bold);
            pauseItem = new ToolStripMenuItem("Pause posting", null, delegate
            {
                engine.Paused = !engine.Paused;
                pauseItem.Checked = engine.Paused;
            });
            discordItem = new ToolStripMenuItem("Link your Discord account...", null, delegate { DiscordClicked(); });
            discordItem.Visible = DiscordLogin.Offered;
            menu.Opening += delegate { UpdateDiscordItem(); };
            menu.Items.Add(open);
            menu.Items.Add(pauseItem);
            menu.Items.Add(discordItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Quit", null, delegate { Quit(); }));
            tray.ContextMenuStrip = menu;
            tray.Icon = trayIcon;
            tray.Text = AppInfo.Name;
            tray.MouseClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Left) ShowWindow();
            };
            tray.BalloonTipClicked += delegate { ShowWindow(); };
            tray.Visible = true;

            // Another launch asks us to show the window; an update or uninstall asks us to quit.
            showEvent = Signals.ShowEvent();
            quitEvent = Signals.QuitEvent();
            showEvent.Reset();
            quitEvent.Reset();
            showWait = ThreadPool.RegisterWaitForSingleObject(showEvent, delegate { OnUi(ShowWindow); }, null, -1, false);
            quitWait = ThreadPool.RegisterWaitForSingleObject(quitEvent, delegate { OnUi(Quit); }, null, -1, false);

            engine.Start();
            UpdateTray();
            AppLog.Write(AppInfo.Name + " " + AppInfo.Version + " started.");
            if (showWindow) ShowWindow();
            if (justInstalled)
            {
                Balloon(AppInfo.Name + " is running. It lives here in the tray: click the icon to open it.", false);
                toldAboutTray = true;
            }
        }

        public Icon WindowIcon
        {
            get { return windowIcon; }
        }

        public Engine Engine
        {
            get { return engine; }
        }

        void OnUi(Action a)
        {
            try
            {
                marshal.BeginInvoke(a);
            }
            catch (InvalidOperationException)
            {
            }
        }

        public void ShowWindow()
        {
            if (Quitting) return;
            if (form == null || form.IsDisposed) form = new MainForm(this, engine);
            if (!form.Visible) form.Show();
            if (form.WindowState == FormWindowState.Minimized) form.WindowState = FormWindowState.Normal;
            form.Activate();
            form.BringToFront();
        }

        /// <summary>The first time the window is closed, explain that the app keeps running.</summary>
        public void HiddenToTray()
        {
            if (toldAboutTray) return;
            toldAboutTray = true;
            Balloon("Still running in the tray, posting your deaths. Right-click the icon to quit.", false);
        }

        void Balloon(string message, bool error)
        {
            // Windows shows at most 255 characters: a longer text is cut where it shows.
            if (message.Length > 255) message = message.Substring(0, 252) + "...";
            tray.ShowBalloonTip(6000, AppInfo.Name, message, error ? ToolTipIcon.Warning : ToolTipIcon.Info);
        }

        void UpdateTray()
        {
            string text = AppInfo.Name + ": " + engine.Headline;
            tray.Text = text.Length > 63 ? text.Substring(0, 60) + "..." : text;
            pauseItem.Checked = engine.Paused;
        }

        // --- Discord account ---------------------------------------------------------------

        void UpdateDiscordItem()
        {
            if (login != null) discordItem.Text = "Linking your Discord account... (click to cancel)";
            // An & would be taken for a keyboard shortcut in a menu item: doubled to show as typed.
            else if (settings.DiscordLinked) discordItem.Text = "Unlink Discord account (" + Shorten(settings.DiscordName, 32).Replace("&", "&&") + ")";
            else discordItem.Text = "Link your Discord account...";
        }

        static string Shorten(string s, int max)
        {
            s = s ?? "";
            return s.Length > max ? s.Substring(0, max - 3) + "..." : s;
        }

        /// <summary>The balloon after linking a Discord account (at most 255 characters, all a balloon shows).</summary>
        internal static string LinkedMessage(string name, Settings s)
        {
            return "Linked to Discord as " + Shorten(name, 32) + ". Your deaths are posted with its picture. " + s.PostNameNote("in Settings", true);
        }

        /// <summary>The balloon after unlinking it.</summary>
        internal static string UnlinkedMessage(string name, Settings s)
        {
            return "Unlinked " + Shorten(name, 32) + ". Deaths are posted with the webhook's own picture again. " + s.PostNameNote("in Settings", true);
        }

        void DiscordClicked()
        {
            if (login != null)
            {
                login.Dispose();
                login = null;
                Balloon("Linking your Discord account was cancelled.", false);
                return;
            }
            if (settings.DiscordLinked)
            {
                string name = settings.DiscordName;
                settings.UnlinkDiscord();
                DiscordSettingsChanged();
                Balloon(UnlinkedMessage(name, settings), false);
                return;
            }
            var l = new DiscordLogin();
            string error = l.Start((profile, problem) => OnUi(() => Linked(l, profile, problem)));
            if (error != null)
            {
                Balloon(error, true);
                return;
            }
            login = l;
            Balloon("Finish in your browser: sign in to Discord if asked, then click Authorize.", false);
        }

        void Linked(DiscordLogin l, DiscordProfile profile, string problem)
        {
            if (login != l || Quitting) return; // cancelled meanwhile
            login = null;
            if (problem != null)
            {
                Balloon("Your Discord account wasn't linked: " + problem, true);
                return;
            }
            settings.LinkDiscord(profile);
            string error = DiscordSettingsChanged();
            AppLog.Write("Linked a Discord account.");
            Balloon(error ?? LinkedMessage(profile.Name, settings), error != null);
        }

        string DiscordSettingsChanged()
        {
            string error = SaveSettings(true);
            if (form != null && !form.IsDisposed) form.SettingsChangedOutside();
            return error;
        }

        /// <summary>Writes config.json. Returns null, or the error. Applies the settings to the engine if asked.</summary>
        public string SaveSettings(bool apply)
        {
            string error = null;
            try
            {
                settings.Save(AppPaths.ConfigFile);
            }
            catch (Exception e)
            {
                error = "Couldn't save the settings: " + e.Message;
                AppLog.Write(error);
            }
            if (apply) engine.ApplySettings(settings);
            return error;
        }

        public void Quit()
        {
            if (Quitting) return;
            Quitting = true;
            AppLog.Write("Quitting.");
            if (login != null)
            {
                login.Dispose();
                login = null;
            }
            showWait.Unregister(null);
            quitWait.Unregister(null);
            if (form != null && !form.IsDisposed) form.Close();
            tray.Visible = false;
            engine.Dispose();
            ExitThread();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                tray.Dispose();
                showEvent.Dispose();
                quitEvent.Dispose();
                trayIcon.Dispose();
                windowIcon.Dispose();
                marshal.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
