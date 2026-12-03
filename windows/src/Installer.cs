using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DeathRecapPoster
{
    /// <summary>Names of the objects running copies use to talk to each other.</summary>
    internal static class Signals
    {
        static string Name(string what)
        {
            return @"Local\DeathRecapPoster." + what + AppPaths.NameSuffix;
        }

        public static string MutexName
        {
            get { return Name("Instance"); }
        }

        /// <summary>Set by a second launch: the running copy shows its window.</summary>
        public static EventWaitHandle ShowEvent()
        {
            return new EventWaitHandle(false, EventResetMode.AutoReset, Name("Show"));
        }

        /// <summary>Set by an update or uninstall: the running copy quits.</summary>
        public static EventWaitHandle QuitEvent()
        {
            return new EventWaitHandle(false, EventResetMode.AutoReset, Name("Quit"));
        }
    }

    /// <summary>Makes sure only one copy runs, so no death is posted twice.</summary>
    internal sealed class SingleInstance : IDisposable
    {
        Mutex mutex;
        bool owned;

        /// <summary>
        /// True if this is the only copy. False if another copy runs, also when that copy was
        /// started as administrator and this one isn't allowed to open its objects.
        /// </summary>
        public bool TryAcquire()
        {
            try
            {
                mutex = new Mutex(false, Signals.MutexName);
            }
            catch (UnauthorizedAccessException)
            {
                mutex = null;
                owned = false;
                return false;
            }
            try
            {
                owned = mutex.WaitOne(0, false);
            }
            catch (AbandonedMutexException)
            {
                owned = true; // the previous copy crashed
            }
            return owned;
        }

        public void Dispose()
        {
            if (mutex == null) return;
            if (owned)
            {
                try
                {
                    mutex.ReleaseMutex();
                }
                catch (ApplicationException)
                {
                }
            }
            mutex.Dispose();
            mutex = null;
        }
    }

    /// <summary>
    /// Installs for the current Windows user only (no admin rights): the exe goes to
    /// %LOCALAPPDATA%\Programs\Death Recap Poster, plus a Start menu shortcut, an entry in
    /// Apps &amp; features and, if wanted, a "start with Windows" entry.
    /// </summary>
    internal static class Installer
    {
        public const string RunValueName = AppInfo.Name;

        public static string CurrentExe
        {
            get { return Path.GetFullPath(typeof(Installer).Assembly.Location); }
        }

        public static bool IsInstalled
        {
            get { return File.Exists(AppPaths.InstalledExe); }
        }

        public static bool RunningInstalled
        {
            get { return SamePath(CurrentExe, AppPaths.InstalledExe); }
        }

        public static bool SamePath(string a, string b)
        {
            try
            {
                return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static Version InstalledVersion()
        {
            try
            {
                FileVersionInfo v = FileVersionInfo.GetVersionInfo(AppPaths.InstalledExe);
                return new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart, v.FilePrivatePart);
            }
            catch (Exception)
            {
                return new Version(0, 0, 0, 0);
            }
        }

        /// <summary>Copies sourceExe into place (stopping a running copy first) and registers it.</summary>
        public static void Install(string sourceExe, bool autostart)
        {
            Directory.CreateDirectory(AppPaths.InstallDir);
            string target = AppPaths.InstalledExe;
            if (!SamePath(sourceExe, target))
            {
                if (!StopRunningInstance(10000))
                {
                    throw new IOException("The running " + AppInfo.Name + " didn't close. Quit it from its tray icon and try again.");
                }
                CopyFresh(sourceExe, target);
            }
            CreateShortcut(AppPaths.StartMenuShortcut, target, AppInfo.Name + ": posts your Path of Exile 2 deaths to Discord.");
            WriteUninstallEntry(target);
            SetAutostart(autostart);
            AppLog.Write("Installed version " + AppInfo.Version + " to " + target + ".");
        }

        /// <summary>
        /// Writes a new copy of the file (rather than copying it with File.Copy), retrying for a
        /// few seconds while an old copy is still closing.
        /// </summary>
        static void CopyFresh(string source, string target)
        {
            byte[] bytes = File.ReadAllBytes(source);
            string tmp = target + ".new";
            File.WriteAllBytes(tmp, bytes);
            Exception last = null;
            for (int i = 0; i < 40; i++)
            {
                try
                {
                    if (File.Exists(target)) File.Delete(target);
                    File.Move(tmp, target);
                    return;
                }
                catch (IOException e)
                {
                    last = e;
                }
                catch (UnauthorizedAccessException e)
                {
                    last = e;
                }
                Thread.Sleep(250);
            }
            try
            {
                File.Delete(tmp);
            }
            catch (Exception)
            {
            }
            throw new IOException("Couldn't replace " + target + ": " + (last != null ? last.Message : "unknown error"));
        }

        public static void SetAutostart(bool on)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(AppPaths.RunKey))
            {
                if (on) key.SetValue(RunValueName, "\"" + AppPaths.InstalledExe + "\" --background");
                else key.DeleteValue(RunValueName, false);
            }
            // Ticking the box also undoes "Disabled" in Task Manager's Startup apps.
            using (RegistryKey approved = Registry.CurrentUser.OpenSubKey(AppPaths.StartupApprovedKey, true))
            {
                if (approved != null) approved.DeleteValue(RunValueName, false);
            }
        }

        public static bool IsAutostartOn()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(AppPaths.RunKey))
            {
                if (key == null || key.GetValue(RunValueName) == null) return false;
            }
            using (RegistryKey approved = Registry.CurrentUser.OpenSubKey(AppPaths.StartupApprovedKey))
            {
                var data = approved == null ? null : approved.GetValue(RunValueName) as byte[];
                if (data != null && data.Length > 0 && (data[0] & 1) == 1) return false; // disabled in Task Manager
            }
            return true;
        }

        static void WriteUninstallEntry(string exe)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(AppPaths.UninstallKey))
            {
                key.SetValue("DisplayName", AppInfo.Name);
                key.SetValue("DisplayVersion", AppInfo.Version);
                key.SetValue("DisplayIcon", exe + ",0");
                key.SetValue("InstallLocation", AppPaths.InstallDir);
                key.SetValue("UninstallString", "\"" + exe + "\" --uninstall");
                key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                key.SetValue("EstimatedSize", (int)(new FileInfo(exe).Length / 1024) + 1, RegistryValueKind.DWord);
            }
        }

        /// <summary>Asks a running copy to quit and waits for it. True if none is running any more.</summary>
        public static bool StopRunningInstance(int timeoutMs)
        {
            Mutex opened;
            try
            {
                opened = new Mutex(false, Signals.MutexName);
            }
            catch (UnauthorizedAccessException)
            {
                throw new InvalidOperationException(AppInfo.Name + " is running as administrator. Quit it from its tray icon, then try again.");
            }
            using (Mutex m = opened)
            {
                if (Take(m, 0))
                {
                    m.ReleaseMutex();
                    return true;
                }
                using (EventWaitHandle quit = Signals.QuitEvent()) quit.Set();
                if (Take(m, timeoutMs))
                {
                    m.ReleaseMutex();
                    return true;
                }
                return false;
            }
        }

        static bool Take(Mutex m, int timeoutMs)
        {
            try
            {
                return m.WaitOne(timeoutMs, false);
            }
            catch (AbandonedMutexException)
            {
                return true;
            }
        }

        public static void StartInstalled(string arguments)
        {
            var psi = new ProcessStartInfo(AppPaths.InstalledExe, arguments ?? "");
            psi.UseShellExecute = false;
            psi.WorkingDirectory = AppPaths.InstallDir;
            Process.Start(psi);
        }

        /// <summary>Removes everything Install added. The settings only if deleteSettings.</summary>
        public static void Uninstall(bool deleteSettings)
        {
            if (!StopRunningInstance(10000))
            {
                throw new IOException("the running " + AppInfo.Name + " didn't close. Quit it from its tray icon, then try again.");
            }
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(AppPaths.RunKey, true))
            {
                if (key != null) key.DeleteValue(RunValueName, false);
            }
            using (RegistryKey approved = Registry.CurrentUser.OpenSubKey(AppPaths.StartupApprovedKey, true))
            {
                if (approved != null) approved.DeleteValue(RunValueName, false);
            }
            TryDelete(AppPaths.StartMenuShortcut);
            Registry.CurrentUser.DeleteSubKeyTree(AppPaths.UninstallKey, false);
            if (deleteSettings)
            {
                foreach (string name in new[] { "config.json", "config.json.tmp", "config.json.bak", "config.json.broken", "poster.log", "poster.log.1" })
                {
                    TryDelete(Path.Combine(AppPaths.ConfigDir, name));
                }
                try
                {
                    // Windows' copies of an old config.json from a save stopped midway (before 0.3.1).
                    foreach (string rf in Directory.GetFiles(AppPaths.ConfigDir, "~RF*.TMP")) TryDelete(rf);
                }
                catch (Exception)
                {
                }
                TryRemoveEmptyDir(AppPaths.ConfigDir);
            }
            TryDelete(AppPaths.InstalledExe + ".new");
            if (!RunningInstalled)
            {
                // A copy that just quit keeps its exe in use for a moment after releasing the mutex.
                for (int i = 0; i < 40 && File.Exists(AppPaths.InstalledExe); i++)
                {
                    TryDelete(AppPaths.InstalledExe);
                    if (File.Exists(AppPaths.InstalledExe)) Thread.Sleep(250);
                }
                TryRemoveEmptyDir(AppPaths.InstallDir);
            }
            // Else the caller calls ScheduleSelfDelete() as the very last thing before exiting.
        }

        /// <summary>
        /// A running exe can't delete itself, so a hidden command deletes the installed exe once
        /// this process has exited, then the folder if it's empty. Call it right before exiting.
        /// </summary>
        public static void ScheduleSelfDelete()
        {
            ScheduleDelete(AppPaths.InstalledExe, AppPaths.InstallDir);
        }

        /// <summary>
        /// Deletes the file, retrying for about 30 seconds while it's in use, then removes the folder
        /// if it's empty. Only that one file: nothing recursive.
        /// </summary>
        public static void ScheduleDelete(string file, string folder)
        {
            // The paths are passed in environment variables and read with delayed expansion (!name!),
            // which cmd never parses again, so %, ^, &, ( and ) in them can't change the command.
            // /e:on and /v:on set the parsing mode whatever the Command Processor registry values say.
            const string args = "/d /e:on /v:on /c for /l %i in (1,1,30) do @(ping -n 2 127.0.0.1 >nul & del /f /q \"!DRP_DELETE_FILE!\" 2>nul" +
                " & if not exist \"!DRP_DELETE_FILE!\" (rmdir \"!DRP_DELETE_DIR!\" 2>nul & exit))";
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), args);
            psi.CreateNoWindow = true;
            psi.UseShellExecute = false;
            psi.WorkingDirectory = Environment.SystemDirectory;
            psi.EnvironmentVariables["DRP_DELETE_FILE"] = file;
            psi.EnvironmentVariables["DRP_DELETE_DIR"] = folder;
            Process.Start(psi);
        }

        static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception)
            {
            }
        }

        static void TryRemoveEmptyDir(string path)
        {
            try
            {
                if (Directory.Exists(path) && Directory.GetFileSystemEntries(path).Length == 0) Directory.Delete(path, false);
            }
            catch (Exception)
            {
            }
        }

        // --- Start menu shortcut (IShellLink) ------------------------------------------

        [ComImport]
        [Guid("00021401-0000-0000-C000-000000000046")]
        class ShellLink
        {
        }

        [ComImport]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("000214F9-0000-0000-C000-000000000046")]
        interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, int fFlags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
            void GetHotkey(out short pwHotkey);
            void SetHotkey(short wHotkey);
            void GetShowCmd(out int piShowCmd);
            void SetShowCmd(int iShowCmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
            void Resolve(IntPtr hwnd, int fFlags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
        }

        public static void CreateShortcut(string linkPath, string target, string description)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(linkPath));
            var link = (IShellLinkW)new ShellLink();
            try
            {
                link.SetPath(target);
                link.SetWorkingDirectory(Path.GetDirectoryName(target));
                link.SetDescription(description);
                link.SetIconLocation(target, 0);
                ((IPersistFile)link).Save(linkPath, true);
            }
            finally
            {
                Marshal.ReleaseComObject(link);
            }
        }

        public static string ShortcutTarget(string linkPath)
        {
            var link = (IShellLinkW)new ShellLink();
            try
            {
                ((IPersistFile)link).Load(linkPath, 0);
                var sb = new StringBuilder(1024);
                link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                return sb.ToString();
            }
            finally
            {
                Marshal.ReleaseComObject(link);
            }
        }
    }
}
