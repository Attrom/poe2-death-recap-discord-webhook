using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace DeathRecapPoster
{
    internal enum DeathOwner
    {
        Mine,
        Unsure,       // died right after another name in the same area: one of the two isn't you
        OtherPlayer,
    }

    internal sealed class Death
    {
        public string Character;
        public bool Suicide;
        public DateTime When;
        public string AreaCode;
        public string AreaName;
        public int AreaLevel;
        public string CharClass;
        public int CharLevel;
        public int Number;
        public DeathOwner Owner;
        public bool Earlier;      // happened before the app started; never posted
        public long ArmedAtMs;
        public int Shots;
        public bool DeathScreenSeen;       // a screenshot after a click showed the death screen (UI thread only)
        public bool TextHeld;              // not posted yet: posted with its Death Summary, or as text if you resurrect without it (UI thread only)
        public bool Resurrected;           // you resurrected without opening the Death Summary (UI thread only)
        public int BlankShots;             // screenshots after a click in a row that came out blank (UI thread only)
        public bool RecapPending;          // its Death Summary screenshot is queued or being posted (UI thread only)
        public bool JustAdded;             // the first death seen of this name
        public volatile bool Retracted;    // turned out to be someone else's: its post is taken back
        public volatile bool PostPending;  // its text post is queued or being sent
        public volatile DiscordClient PostedBy;    // the webhook its text post went to
        public volatile string RecapMessageId;     // a Death Summary screenshot posted as its own message
        public volatile DiscordClient RecapBy;     // the webhook that message went to
        public int Session;                        // the game session it was counted in
        public volatile string MessageId;  // set by the posting thread
        public volatile bool WasOnDiscord; // a message of it was posted (set by the posting thread)
        public string Status = "";         // UI thread only
        public bool Failed;                // UI thread only
    }

    internal sealed class AreaChange
    {
        public string Code;
        public int Level;
    }

    internal sealed class PlayerSeen
    {
        public string Name;
    }

    /// <summary>
    /// "Name has received +10% to Cold Resistance." and other quest rewards. The game writes
    /// these only for your own character, never for party members.
    /// </summary>
    internal sealed class Reward
    {
        public string Name;
    }

    internal sealed class LevelUp
    {
        public string Name;
        public string Class;
        public int Level;
        public DateTime When;
    }

    internal sealed class GameStarted
    {
        public static readonly GameStarted Instance = new GameStarted();
    }

    /// <summary>Follows the current area and character levels; turns log lines into events.</summary>
    internal sealed class GameState
    {
        // Each pattern starts right after the first "]" of the line, the end of the
        // "[INFO Client 1234]" tag. System messages have an empty sender there ("] : "),
        // chat lines have a name ("] #Name: ..."), so nothing typed in chat can match.
        const string Tag = @"^[^\]]*\]";
        static readonly Regex ReTime = new Regex(@"^(\d{4}/\d{2}/\d{2} \d{2}:\d{2}:\d{2})", RegexOptions.CultureInvariant);
        static readonly Regex ReGenerating = new Regex(Tag + " Generating level (?<lvl>[0-9]+) area \"(?<code>[^\"]+)\"", RegexOptions.CultureInvariant);
        static readonly Regex ReScene = new Regex(Tag + @" \[SCENE\] Set Source \[(?<name>.*)\]\s*$", RegexOptions.CultureInvariant);
        static readonly Regex ReDeath = new Regex(Tag + @" : (?<name>[^\s:]+) has (?<kind>been slain|committed suicide)\.?\s*$", RegexOptions.CultureInvariant);
        static readonly Regex ReLevel = new Regex(Tag + @" : (?<name>[^\s:]+) \((?<cls>[^)]+)\) is now level (?<lvl>[0-9]+)", RegexOptions.CultureInvariant);
        // The marker line has no tag: "2026/12/02 16:39:41 ***** LOG FILE OPENING *****".
        static readonly Regex ReOpening = new Regex(@"^﻿?[0-9]{4}/[0-9]{2}/[0-9]{2} [0-9]{2}:[0-9]{2}:[0-9]{2} \*{5} LOG FILE OPENING \*{5}\s*$", RegexOptions.CultureInvariant);
        static readonly Regex RePlayer = new Regex(Tag + @" : (?<name>[^\s:]+) has (?:joined|left) the area\.?\s*$", RegexOptions.CultureInvariant);
        static readonly Regex ReReward = new Regex(Tag + @" : (?<name>[^\s:]+) has received \S", RegexOptions.CultureInvariant);

        public string AreaCode;
        public string AreaName;
        public int AreaLevel;
        bool wantName;
        readonly Dictionary<string, string> classes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, int> levels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Returns an event object (Death, AreaChange, PlayerSeen, Reward, LevelUp, GameStarted) or null.</summary>
        public object Feed(string line)
        {
            if (string.IsNullOrEmpty(line)) return null;
            if (line.IndexOf("***** LOG FILE OPENING *****", StringComparison.Ordinal) >= 0 && ReOpening.IsMatch(line.TrimStart('\0'))) return GameStarted.Instance;
            Match m;
            if (line.IndexOf(" Generating level ", StringComparison.Ordinal) >= 0)
            {
                m = ReGenerating.Match(line);
                if (m.Success)
                {
                    AreaCode = m.Groups["code"].Value;
                    AreaLevel = ParseInt(m.Groups["lvl"].Value);
                    AreaName = null;
                    wantName = true;
                    var area = new AreaChange();
                    area.Code = AreaCode;
                    area.Level = AreaLevel;
                    return area;
                }
            }
            if (line.IndexOf("[SCENE] Set Source [", StringComparison.Ordinal) >= 0)
            {
                m = ReScene.Match(line);
                if (m.Success)
                {
                    string name = m.Groups["name"].Value.Trim();
                    if (wantName && name.Length > 0 && name != "(null)" && name != "(unknown)")
                    {
                        AreaName = name;
                        wantName = false;
                    }
                }
                return null;
            }
            if (line.IndexOf("] : ", StringComparison.Ordinal) < 0) return null;
            if (line.IndexOf(" is now level ", StringComparison.Ordinal) >= 0)
            {
                m = ReLevel.Match(line);
                if (!m.Success) return null;
                var up = new LevelUp();
                up.Name = m.Groups["name"].Value;
                up.Class = m.Groups["cls"].Value;
                up.Level = ParseInt(m.Groups["lvl"].Value);
                up.When = ParseTime(line);
                classes[up.Name] = up.Class;
                levels[up.Name] = up.Level;
                return up;
            }
            if (line.IndexOf(" has received ", StringComparison.Ordinal) >= 0)
            {
                m = ReReward.Match(line);
                if (!m.Success) return null;
                var reward = new Reward();
                reward.Name = m.Groups["name"].Value;
                return reward;
            }
            if (line.IndexOf(" the area", StringComparison.Ordinal) >= 0)
            {
                m = RePlayer.Match(line);
                if (!m.Success) return null;
                var seen = new PlayerSeen();
                seen.Name = m.Groups["name"].Value;
                return seen;
            }
            if (line.IndexOf(" has been slain", StringComparison.Ordinal) >= 0 || line.IndexOf(" has committed suicide", StringComparison.Ordinal) >= 0)
            {
                m = ReDeath.Match(line);
                if (!m.Success) return null;
                var d = new Death();
                d.Character = m.Groups["name"].Value;
                d.Suicide = m.Groups["kind"].Value != "been slain";
                d.When = ParseTime(line);
                d.AreaCode = AreaCode;
                d.AreaName = AreaName;
                d.AreaLevel = AreaLevel;
                string cls;
                int lvl;
                if (classes.TryGetValue(d.Character, out cls)) d.CharClass = cls;
                if (levels.TryGetValue(d.Character, out lvl)) d.CharLevel = lvl;
                return d;
            }
            return null;
        }

        static int ParseInt(string s)
        {
            int v;
            return int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out v) ? v : 0;
        }

        public static DateTime ParseTime(string line)
        {
            Match m = ReTime.Match(line);
            DateTime t;
            if (m.Success && DateTime.TryParseExact(m.Groups[1].Value, "yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out t))
            {
                return DateTime.SpecifyKind(t, DateTimeKind.Local);
            }
            return DateTime.Now;
        }

        public static string PrettyArea(string code)
        {
            if (string.IsNullOrEmpty(code)) return null;
            string name = code.StartsWith("Map", StringComparison.Ordinal) && code.Length > 3 ? code.Substring(3) : code;
            return Regex.Replace(name, "(?<=[a-z])(?=[A-Z])", " ");
        }

        public static string Where(Death d)
        {
            return d.AreaName ?? PrettyArea(d.AreaCode) ?? "an unknown area";
        }
    }

    internal static class LogFiles
    {
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, false);

        public static FileStream OpenShared(string path)
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        }

        public const int HeadBytes = 512;

        /// <summary>
        /// A fingerprint of the file's first HeadBytes ("" while it's shorter). They don't change
        /// while the file only grows, so another value means it was replaced.
        /// </summary>
        public static string Head(string path)
        {
            using (FileStream fs = OpenShared(path))
            {
                if (fs.Length < HeadBytes) return "";
                byte[] data = ReadUpTo(fs, HeadBytes);
                if (data.Length < HeadBytes) return "";
                using (var sha = System.Security.Cryptography.SHA1.Create())
                {
                    return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "");
                }
            }
        }

        public static byte[] ReadUpTo(Stream s, int count)
        {
            var buf = new byte[Math.Max(0, count)];
            int n = 0;
            while (n < buf.Length)
            {
                int r = s.Read(buf, n, buf.Length - n);
                if (r <= 0) break;
                n += r;
            }
            if (n < buf.Length) Array.Resize(ref buf, n);
            return buf;
        }

        public static string Decode(byte[] b, int start, int length)
        {
            if (length > 0 && b[start + length - 1] == (byte)'\r') length--;
            return Utf8.GetString(b, start, length);
        }

        /// <summary>
        /// The complete lines in the last maxBytes of the file. endOffset is the position just
        /// after the last newline, so following the file from there loses and repeats nothing.
        /// </summary>
        public static List<string> ReadTail(string path, int maxBytes, out long endOffset)
        {
            using (FileStream fs = OpenShared(path))
            {
                long size = fs.Length;
                long start = Math.Max(0, size - maxBytes);
                fs.Seek(start, SeekOrigin.Begin);
                byte[] data = ReadUpTo(fs, (int)(size - start));
                var lines = new List<string>();
                int lineStart = 0;
                int lastNewline = -1;
                for (int i = 0; i < data.Length; i++)
                {
                    if (data[i] != (byte)'\n') continue;
                    lines.Add(Decode(data, lineStart, i - lineStart));
                    lineStart = i + 1;
                    lastNewline = i;
                }
                endOffset = start + lastNewline + 1;
                if (start > 0 && lines.Count > 0) lines.RemoveAt(0); // probably cut in half
                return lines;
            }
        }
    }

    /// <summary>Reads lines appended to a growing text file (survives truncation).</summary>
    internal sealed class LogTailer
    {
        public const int MaxChunk = 4 * 1024 * 1024;
        public readonly string Path;
        long pos = -1;
        byte[] partial = new byte[0];

        public LogTailer(string path)
        {
            Path = path;
        }

        public long Position
        {
            get { return pos; }
        }

        /// <summary>Where the lines returned so far end (a line read only in part isn't counted).</summary>
        public long LinesEnd
        {
            get { return pos < 0 ? pos : pos - partial.Length; }
        }

        public void StartAt(long offset)
        {
            pos = offset;
            partial = new byte[0];
        }

        public void StartAtEnd()
        {
            pos = Size();
            partial = new byte[0];
        }

        long Size()
        {
            try
            {
                var info = new FileInfo(Path);
                return info.Exists ? info.Length : -1;
            }
            catch (Exception)
            {
                return -1;
            }
        }

        public List<string> Poll()
        {
            var lines = new List<string>();
            long size = Size();
            if (size < 0) return lines;
            if (pos < 0)
            {
                pos = size;
                return lines;
            }
            if (size < pos)
            {
                pos = 0; // truncated or replaced
                partial = new byte[0];
            }
            if (size == pos) return lines;
            byte[] data;
            try
            {
                using (FileStream fs = LogFiles.OpenShared(Path))
                {
                    fs.Seek(pos, SeekOrigin.Begin);
                    data = LogFiles.ReadUpTo(fs, (int)Math.Min(size - pos, MaxChunk));
                }
            }
            catch (IOException)
            {
                return lines;
            }
            catch (UnauthorizedAccessException)
            {
                return lines;
            }
            pos += data.Length;
            byte[] buf = data;
            if (partial.Length > 0)
            {
                buf = new byte[partial.Length + data.Length];
                Buffer.BlockCopy(partial, 0, buf, 0, partial.Length);
                Buffer.BlockCopy(data, 0, buf, partial.Length, data.Length);
            }
            int start = 0;
            for (int i = 0; i < buf.Length; i++)
            {
                if (buf[i] != (byte)'\n') continue;
                lines.Add(LogFiles.Decode(buf, start, i - start));
                start = i + 1;
            }
            int rest = buf.Length - start;
            partial = rest > MaxChunk ? new byte[0] : new byte[rest];
            if (partial.Length > 0) Buffer.BlockCopy(buf, start, partial, 0, rest);
            return lines;
        }
    }

    internal sealed class SeenCharacter
    {
        public string Name;
        public string Class;
        public int Level;
        public int Deaths;
        public DateTime LastSeen;
        public bool OtherPlayer;  // joined or left your area
        public bool Rewarded;     // got a quest reward, so it's yours
        // Names that died in the same area as this one, or there before it got a quest reward,
        // with no loading screen between.
        public readonly HashSet<string> DiedNear = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public string Describe()
        {
            var parts = new List<string>();
            if (OtherPlayer) parts.Add("other player");
            if (Level > 0) parts.Add(("Level " + Level + " " + (Class ?? "")).Trim());
            if (Deaths > 0) parts.Add(Deaths == 1 ? "1 death" : Deaths + " deaths");
            if (LastSeen > DateTime.MinValue) parts.Add("last seen " + LastSeen.ToString("d MMM", CultureInfo.InvariantCulture));
            return string.Join(", ", parts.ToArray());
        }
    }

    internal static class CharacterScanner
    {
        /// <summary>Characters in the last maxBytes of the log, most recently seen first.</summary>
        public static List<SeenCharacter> Scan(string path, long maxBytes)
        {
            return Scan(path, maxBytes, -1);
        }

        /// <summary>The same, from offset from on if that's further back (-1: not used).</summary>
        public static List<SeenCharacter> Scan(string path, long maxBytes, long from)
        {
            var map = new Dictionary<string, SeenCharacter>(StringComparer.OrdinalIgnoreCase);
            using (FileStream fs = LogFiles.OpenShared(path))
            {
                long start = Math.Max(0, fs.Length - maxBytes);
                if (from >= 0 && from < start) start = from;
                // A line cut in half is skipped; one that starts right there isn't cut.
                bool cut = false;
                if (start > 0)
                {
                    fs.Seek(start - 1, SeekOrigin.Begin);
                    cut = fs.ReadByte() != '\n';
                }
                fs.Seek(start, SeekOrigin.Begin);
                using (var reader = new StreamReader(fs, new UTF8Encoding(false, false), false, 1 << 16))
                {
                    if (cut) reader.ReadLine();
                    var state = new GameState();
                    var diedHere = new List<string>();
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        object ev = state.Feed(line);
                        if (ev == null) continue;
                        if (ev is AreaChange || ev is GameStarted)
                        {
                            diedHere.Clear();
                            continue;
                        }
                        var up = ev as LevelUp;
                        if (up != null)
                        {
                            SeenCharacter c = Get(map, up.Name);
                            c.Class = up.Class;
                            c.Level = up.Level;
                            if (up.When > c.LastSeen) c.LastSeen = up.When;
                            continue;
                        }
                        var d = ev as Death;
                        if (d != null)
                        {
                            SeenCharacter c = Get(map, d.Character);
                            c.Deaths++;
                            if (d.When > c.LastSeen) c.LastSeen = d.When;
                            bool listed = false;
                            foreach (string n in diedHere)
                            {
                                if (string.Equals(n, d.Character, StringComparison.OrdinalIgnoreCase))
                                {
                                    listed = true;
                                    continue;
                                }
                                c.DiedNear.Add(n);
                                Get(map, n).DiedNear.Add(d.Character);
                            }
                            if (!listed) diedHere.Add(d.Character);
                            continue;
                        }
                        var seen = ev as PlayerSeen;
                        if (seen != null)
                        {
                            Get(map, seen.Name).OtherPlayer = true;
                            continue;
                        }
                        var reward = ev as Reward;
                        if (reward != null)
                        {
                            SeenCharacter rc = Get(map, reward.Name);
                            rc.Rewarded = true;
                            // As the app does when it runs (Engine.OthersDiedHere): the names that died
                            // in this area before it got its reward aren't it.
                            foreach (string n in diedHere)
                            {
                                if (!string.Equals(n, reward.Name, StringComparison.OrdinalIgnoreCase)) rc.DiedNear.Add(n);
                            }
                        }
                    }
                }
            }
            var result = new List<SeenCharacter>(map.Values);
            result.Sort((a, b) => b.LastSeen.CompareTo(a.LastSeen));
            return result;
        }

        static SeenCharacter Get(Dictionary<string, SeenCharacter> map, string name)
        {
            SeenCharacter c;
            if (!map.TryGetValue(name, out c))
            {
                c = new SeenCharacter();
                c.Name = name;
                map[name] = c;
            }
            return c;
        }
    }

    internal static class LogLocator
    {
        /// <summary>The game's logs\Client.txt: from the running game, else the newest known install.</summary>
        public static string Detect(Settings s)
        {
            // Every game window: Path of Exile 1's on top doesn't hide Path of Exile 2's.
            foreach (IntPtr hwnd in GameWindow.FindAll(s))
            {
                string p = OfRunningGame(s, GameWindow.Title(hwnd), GameWindow.ProcessExe(hwnd));
                if (p != null) return p;
            }
            var candidates = new List<string>();
            var programFiles = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                @"C:\Program Files (x86)",
                @"C:\Program Files",
            };
            foreach (string pf in programFiles)
            {
                if (string.IsNullOrEmpty(pf)) continue;
                string ggg = System.IO.Path.Combine(pf, "Grinding Gear Games");
                try
                {
                    if (!Directory.Exists(ggg)) continue;
                    foreach (string dir in Directory.GetDirectories(ggg, "Path of Exile 2*"))
                    {
                        candidates.Add(System.IO.Path.Combine(dir, "logs", "Client.txt"));
                    }
                }
                catch (Exception)
                {
                }
            }
            foreach (string lib in SteamLibraries())
            {
                candidates.Add(System.IO.Path.Combine(lib, "steamapps", "common", "Path of Exile 2", "logs", "Client.txt"));
            }
            // Only the PC's own drives: on a network drive that's gone, File.Exists can hang for
            // seconds, and this also runs on the app's window thread.
            foreach (string drive in LocalDriveRoots())
            {
                foreach (string steam in new[] { @"Program Files (x86)\Steam", "SteamLibrary", "Steam", @"Games\Steam" })
                {
                    candidates.Add(drive + steam + @"\steamapps\common\Path of Exile 2\logs\Client.txt");
                }
            }
            string best = null;
            DateTime bestTime = DateTime.MinValue;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string c in candidates)
            {
                if (!seen.Add(c)) continue;
                try
                {
                    if (!File.Exists(c)) continue;
                    DateTime t = File.GetLastWriteTimeUtc(c);
                    if (best == null || t > bestTime)
                    {
                        best = c;
                        bestTime = t;
                    }
                }
                catch (Exception)
                {
                }
            }
            return best;
        }

        /// <summary>
        /// The log of the game window found (title, exe): OfGame(exe) if the window is Path of
        /// Exile 2's (see IsPoe2); else null.
        /// </summary>
        public static string OfRunningGame(Settings s, string title, string exe)
        {
            return IsPoe2(s, title, exe) ? OfGame(exe) : null;
        }

        /// <summary>
        /// Whether a game window is Path of Exile 2's. Path of Exile 1's has the same class and
        /// writes the same lines to its own log, where its deaths would be taken for yours. Path
        /// of Exile 2's window is titled "Path of Exile 2" (1's: "Path of Exile"). Also counted:
        /// a window with the title set in the settings (the window looked for is that one), and
        /// an exe in a "Path of Exile 2" folder (as both installs have it), if the title says
        /// something else or can't be read.
        /// </summary>
        public static bool IsPoe2(Settings s, string title, string exe)
        {
            if (!string.IsNullOrEmpty(title))
            {
                if (title.StartsWith("Path of Exile 2", StringComparison.OrdinalIgnoreCase)) return true;
                if (!string.IsNullOrEmpty(s.WindowTitle) && string.Equals(title, s.WindowTitle, StringComparison.OrdinalIgnoreCase)) return true;
            }
            if (string.IsNullOrEmpty(exe)) return false;
            try
            {
                string folder = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(exe));
                return folder != null && folder.IndexOf("Path of Exile 2", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>The logs\Client.txt next to the game's exe, if it's there; else null.</summary>
        public static string OfGame(string exe)
        {
            if (string.IsNullOrEmpty(exe)) return null;
            try
            {
                string p = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(exe), "logs", "Client.txt");
                return File.Exists(p) ? p : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>The roots (C:\ and so on) of the PC's own drives: not network, CD/DVD or RAM drives.</summary>
        internal static List<string> LocalDriveRoots()
        {
            var roots = new List<string>();
            try
            {
                foreach (DriveInfo d in DriveInfo.GetDrives())
                {
                    try
                    {
                        if (d.DriveType == DriveType.Fixed || d.DriveType == DriveType.Removable) roots.Add(d.Name);
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
            return roots;
        }

        static List<string> SteamLibraries()
        {
            var result = new List<string>();
            try
            {
                string steam = null;
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                {
                    if (key != null) steam = key.GetValue("SteamPath") as string;
                }
                if (string.IsNullOrEmpty(steam)) return result;
                steam = steam.Replace('/', '\\');
                result.Add(steam);
                string vdf = System.IO.Path.Combine(steam, "steamapps", "libraryfolders.vdf");
                if (File.Exists(vdf))
                {
                    foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                    {
                        result.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
                    }
                }
            }
            catch (Exception)
            {
            }
            return result;
        }
    }
}
