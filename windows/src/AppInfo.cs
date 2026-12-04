using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.Versioning;
using System.Text;

[assembly: AssemblyTitle("Death Recap Poster")]
[assembly: AssemblyProduct("Death Recap Poster")]
[assembly: AssemblyDescription("Posts your Path of Exile 2 deaths to Discord. Not affiliated with or endorsed by Grinding Gear Games.")]
[assembly: AssemblyVersion("0.9.1.0")]
[assembly: AssemblyFileVersion("0.9.1.0")]
[assembly: AssemblyInformationalVersion("0.9.1")]
// Makes the runtime use .NET 4.8 defaults (for example the system's TLS settings).
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace DeathRecapPoster
{
    internal static class AppInfo
    {
        public const string Name = "Death Recap Poster";
        public const string Version = "0.9.1";
        public const string NotAffiliated = "This product isn't affiliated with or endorsed by Grinding Gear Games in any way.";

        public static Version AssemblyVersion
        {
            get { return typeof(AppInfo).Assembly.GetName().Version; }
        }
    }

    /// <summary>
    /// Where things live. Setting the DRP_TEST_ROOT environment variable moves every
    /// file, registry key and named object somewhere harmless, for tests.
    /// </summary>
    internal static class AppPaths
    {
        public static string TestRoot
        {
            get { return Environment.GetEnvironmentVariable("DRP_TEST_ROOT"); }
        }

        public static bool TestMode
        {
            get { return !string.IsNullOrEmpty(TestRoot); }
        }

        public static string InstallDir
        {
            get
            {
                if (TestMode) return Path.Combine(TestRoot, "install");
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppInfo.Name);
            }
        }

        public static string InstalledExe
        {
            get { return Path.Combine(InstallDir, "DeathRecapPoster.exe"); }
        }

        public static string ConfigDir
        {
            get
            {
                if (TestMode) return Path.Combine(TestRoot, "config");
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppInfo.Name);
            }
        }

        public static string ConfigFile
        {
            get { return Path.Combine(ConfigDir, "config.json"); }
        }

        public static string LogFile
        {
            get { return Path.Combine(ConfigDir, "poster.log"); }
        }

        public static string StartMenuShortcut
        {
            get
            {
                string dir = TestMode ? Path.Combine(TestRoot, "startmenu") : Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                return Path.Combine(dir, AppInfo.Name + ".lnk");
            }
        }

        public static string RunKey
        {
            get { return TestMode ? @"Software\DeathRecapPosterTest\Run" : @"Software\Microsoft\Windows\CurrentVersion\Run"; }
        }

        public static string StartupApprovedKey
        {
            get { return TestMode ? @"Software\DeathRecapPosterTest\StartupApproved" : @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"; }
        }

        public static string UninstallKey
        {
            get { return TestMode ? @"Software\DeathRecapPosterTest\Uninstall\DeathRecapPoster" : @"Software\Microsoft\Windows\CurrentVersion\Uninstall\DeathRecapPoster"; }
        }

        public static string NameSuffix
        {
            get { return TestMode ? ".test" : ""; }
        }
    }

    /// <summary>A small log file next to the settings, for troubleshooting. Never holds the webhook URL.</summary>
    internal static class AppLog
    {
        static readonly object Gate = new object();
        public static void Write(string message)
        {
            try
            {
                lock (Gate)
                {
                    string path = AppPaths.LogFile;
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    var info = new FileInfo(path);
                    if (info.Exists && info.Length > 1024 * 1024)
                    {
                        string old = path + ".1";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(path, old);
                    }
                    File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "  " + message + Environment.NewLine, new UTF8Encoding(false));
                }
            }
            catch (Exception)
            {
                // Logging must never break the app.
            }
        }
    }
}
