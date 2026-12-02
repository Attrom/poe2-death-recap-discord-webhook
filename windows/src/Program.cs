using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace DeathRecapPoster
{
    internal static class Program
    {
        /// <summary>
        /// DeathRecapPoster.exe            first run: setup and install; installed: open the window
        /// DeathRecapPoster.exe --background   start in the tray without a window (used at Windows start)
        /// DeathRecapPoster.exe --uninstall    remove it (used by Settings > Apps)
        /// </summary>
        [STAThread]
        static int Main(string[] args)
        {
            Native.SetDpiAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            DiscordClient.ConfigureNetworking();
            Application.ThreadException += (s, e) =>
            {
                AppLog.Write("Unexpected error: " + e.Exception);
                MessageBox.Show("Something went wrong: " + e.Exception.Message + "\nDetails are in the app's log.", AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            };
            AppDomain.CurrentDomain.UnhandledException += (s, e) => AppLog.Write("Unexpected error: " + e.ExceptionObject);

            bool background = Has(args, "--background");
            bool justInstalled = Has(args, "--installed");
            if (Has(args, "--uninstall")) return Uninstall();
            if (!Installer.RunningInstalled) return RunFromElsewhere();
            return RunInstalled(background, justInstalled);
        }

        static bool Has(string[] args, string flag)
        {
            foreach (string a in args)
            {
                if (string.Equals(a, flag, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>Started from Downloads or similar: install (or update), then start the installed copy.</summary>
        static int RunFromElsewhere()
        {
            if (Installer.IsInstalled)
            {
                Version installed = Installer.InstalledVersion();
                Version mine = AppInfo.AssemblyVersion;
                if (mine > installed)
                {
                    DialogResult answer = MessageBox.Show(
                        "Update the installed " + AppInfo.Name + " from version " + Short(installed) + " to " + Short(mine) + "? Your settings are kept.",
                        AppInfo.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (answer != DialogResult.Yes) return 1;
                    try
                    {
                        Installer.Install(Installer.CurrentExe, Installer.IsAutostartOn());
                    }
                    catch (Exception e)
                    {
                        MessageBox.Show("Updating failed: " + e.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return 1;
                    }
                    Installer.StartInstalled("--installed");
                    return 0;
                }
                Installer.StartInstalled(""); // already installed: open it (or the running copy)
                return 0;
            }
            Settings settings = LoadOrNew();
            using (var setup = new SetupForm(settings, true))
            {
                if (setup.ShowDialog() != DialogResult.OK) return 1;
            }
            Installer.StartInstalled("--installed");
            return 0;
        }

        static int RunInstalled(bool background, bool justInstalled)
        {
            using (var instance = new SingleInstance())
            {
                if (!instance.TryAcquire())
                {
                    // Already running: show its window instead (unless this is the start-up launch).
                    if (!background)
                    {
                        Native.AllowSetForegroundWindow(Native.ASFW_ANY);
                        try
                        {
                            using (EventWaitHandle show = Signals.ShowEvent()) show.Set();
                        }
                        catch (UnauthorizedAccessException)
                        {
                            MessageBox.Show(AppInfo.Name + " is already running as administrator. Open it from its tray icon.",
                                AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
                        }
                    }
                    return 0;
                }
                Settings settings = LoadOrNew();
                if (!File.Exists(AppPaths.ConfigFile))
                {
                    using (var setup = new SetupForm(settings, false))
                    {
                        if (setup.ShowDialog() != DialogResult.OK) return 1;
                    }
                }
                using (var app = new TrayApp(settings, !background, justInstalled))
                {
                    Application.Run(app);
                }
                return 0;
            }
        }

        static Settings LoadOrNew()
        {
            try
            {
                return Settings.Load(AppPaths.ConfigFile) ?? new Settings();
            }
            catch (Exception e)
            {
                // Settings.Load keeps the file's text (and so the webhook URL) out of its messages.
                AppLog.Write("Couldn't read config.json: " + e.Message);
                string broken = AppPaths.ConfigFile + ".broken";
                try
                {
                    File.Copy(AppPaths.ConfigFile, broken, true);
                }
                catch (Exception)
                {
                }
                MessageBox.Show("The settings file couldn't be read: " + e.Message.TrimEnd('.') + ".\nA copy was kept as config.json.broken; starting with new settings.",
                    AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return new Settings();
            }
        }

        static int Uninstall()
        {
            if (MessageBox.Show("Remove " + AppInfo.Name + " from this PC?", AppInfo.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return 1;
            bool deleteSettings = MessageBox.Show(
                "Also delete your settings (the Discord webhook and your characters)?\nChoose No to keep them for a later install.",
                AppInfo.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
            bool self = Installer.RunningInstalled;
            try
            {
                Installer.Uninstall(deleteSettings);
            }
            catch (Exception e)
            {
                MessageBox.Show("Removing failed: " + e.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 1;
            }
            MessageBox.Show(AppInfo.Name + " was removed.", AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
            // Last: the exe can only be deleted once this process has exited.
            if (self)
            {
                try
                {
                    Installer.ScheduleSelfDelete();
                }
                catch (Exception)
                {
                    // cmd.exe couldn't start (blocked by a policy). The exe stays; nothing else can be done.
                }
            }
            return 0;
        }

        static string Short(Version v)
        {
            return v.Major + "." + v.Minor + "." + Math.Max(0, v.Build);
        }
    }
}
