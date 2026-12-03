using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DeathRecapPoster
{
    /// <summary>The running app: tray icon, engine, and the window when it's open.</summary>
    internal sealed class TrayApp : ApplicationContext
    {
        readonly Control marshal = new Control();
        readonly NotifyIcon tray = new NotifyIcon();
        readonly ToolStripMenuItem pauseItem;
        readonly ToolStripMenuItem discordItem;
        readonly DiscordLinker linker;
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
        bool unsaved;  // the last save of config.json failed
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
            // At quitting, when the game log was read further: see SaveAtQuit.
            engine.ReadToChanged += SaveAtQuit;
            engine.Notify += (message, error) => Balloon(message, error);

            linker = new DiscordLinker(settings, OnUi);
            linker.Save = DiscordSettingsChanged;
            linker.Updated = (message, problem) =>
            {
                Balloon(message, problem);
                if (form != null && !form.IsDisposed) form.DiscordLinkUpdated(linker.Linking, problem ? message : null);
            };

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
            SystemEvents.SessionEnded += OnSessionEnded;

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
            if (linker.Linking) discordItem.Text = "Linking your Discord account... (click to cancel)";
            // An & would be taken for a keyboard shortcut in a menu item: doubled to show as typed.
            else if (settings.DiscordLinked) discordItem.Text = "Unlink Discord account (" + Shorten(settings.DiscordName, 32).Replace("&", "&&") + ")";
            else discordItem.Text = "Link your Discord account...";
        }

        static string Shorten(string s, int max)
        {
            return DiscordLinker.Shorten(s, max);
        }

        /// <summary>Link a Discord account, cancel linking, or unlink (tray menu, Settings tab).</summary>
        public void DiscordClicked()
        {
            if (!Quitting) linker.Click();
        }

        public bool LinkingDiscord
        {
            get { return linker.Linking; }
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
                unsaved = false;
            }
            catch (Exception e)
            {
                error = "Couldn't save the settings: " + e.Message;
                AppLog.Write(error);
                unsaved = true;
            }
            if (apply) engine.ApplySettings(settings);
            return error;
        }

        /// <summary>
        /// Windows is shutting down or you sign out (ended, not just asked: that can be cancelled):
        /// quit properly, so a death still waiting for its Death Summary is posted as text.
        /// </summary>
        void OnSessionEnded(object sender, SessionEndedEventArgs e)
        {
            try
            {
                if (marshal.InvokeRequired) marshal.Invoke(new Action(Quit));
                else Quit();
            }
            catch (InvalidOperationException)
            {
            }
        }

        public void Quit()
        {
            if (Quitting) return;
            Quitting = true;
            SystemEvents.SessionEnded -= OnSessionEnded;
            AppLog.Write("Quitting.");
            linker.Dispose();
            showWait.Unregister(null);
            quitWait.Unregister(null);
            if (form != null && !form.IsDisposed) form.Close();
            tray.Visible = false;
            // A full save that failed is tried again, also if the game log wasn't read further.
            if (unsaved) SaveAtQuit();
            engine.Dispose();
            ExitThread();
        }

        /// <summary>
        /// At quitting. If the last full save failed, all the settings are saved (they're newer than
        /// the file); else only how far the game log was read, so a hand edit of config.json made
        /// meanwhile is kept. config.json is never written over in place: if it can't be replaced in
        /// one step, it's left as it was.
        /// </summary>
        void SaveAtQuit()
        {
            try
            {
                if (unsaved)
                {
                    settings.SaveReplacing(AppPaths.ConfigFile);
                    unsaved = false;
                }
                else Settings.SaveReadTo(AppPaths.ConfigFile, settings);
            }
            catch (Exception e)
            {
                AppLog.Write("Couldn't save the settings at quitting: " + e.Message);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                SystemEvents.SessionEnded -= OnSessionEnded;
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
