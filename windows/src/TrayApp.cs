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
            menu.Items.Add(open);
            menu.Items.Add(pauseItem);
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
            tray.ShowBalloonTip(6000, AppInfo.Name, message, error ? ToolTipIcon.Warning : ToolTipIcon.Info);
        }

        void UpdateTray()
        {
            string text = AppInfo.Name + ": " + engine.Headline;
            tray.Text = text.Length > 63 ? text.Substring(0, 60) + "..." : text;
            pauseItem.Checked = engine.Paused;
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
