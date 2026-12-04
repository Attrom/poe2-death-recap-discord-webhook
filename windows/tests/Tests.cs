using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DeathRecapPoster.Tests
{
    /// <summary>
    /// Console test runner. Usage: tests.exe [path to a real Client.txt] [--visual] [--frames DIR]
    /// Runs everything in a temporary DRP_TEST_ROOT: no real startup entry, shortcut or settings are touched.
    /// </summary>
    internal static class TestProgram
    {
        static int passed, failed;
        static string root;

        [STAThread]
        static int Main(string[] args)
        {
            root = Path.Combine(Path.GetTempPath(), "drp-tests-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(root);
            // Must be set before AppPaths is first used.
            Environment.SetEnvironmentVariable("DRP_TEST_ROOT", root);
            if (AppPaths.TestRoot != root) throw new Exception("AppPaths was read before the test root was set");
            Native.SetDpiAware();
            Application.EnableVisualStyles();
            DiscordClient.ConfigureNetworking();
            WebRequest.DefaultWebProxy = null;
            // --visual also runs the tests that show windows on screen (they can take focus from a game).
            var rest = new List<string>(args);
            bool visual = rest.Remove("--visual");
            // --frames DIR checks frames of the game's death screen (see TestFrames).
            string frames = null;
            int f = rest.IndexOf("--frames");
            if (f >= 0 && f + 1 < rest.Count)
            {
                frames = rest[f + 1];
                rest.RemoveRange(f, 2);
            }
            string realLog = rest.Count > 0 ? rest[0] : null;

            Run("parser", TestParser);
            Run("tailer", TestTailer);
            Run("read tail", TestReadTail);
            Run("json and settings", TestSettings);
            Run("version", TestVersion);
            Run("character bookkeeping", TestCharacters);
            Run("future characters while the app runs", TestFutureWhileRunning);
            Run("future characters across restarts", TestFutureAcrossRestarts);
            Run("game log moves", TestLogMoves);
            Run("embeds", TestEmbeds);
            Run("discord client", TestDiscord);
            Run("discord account", TestDiscordLogin);
            Run("icon", TestIcon);
            Run("death screen", TestDeathScreen);
            Run("death screen at every size", TestDeathScreenSizes);
            Run("engine end to end", TestEngine);
            Run("engine and the death screen", TestEngineDeathScreen);
            Run("engine priming", TestPriming);
            Run("quitting the app saves config.json safely", TestQuitApp);
            Run("app log keeps settings out", TestAppLogPrivate);
            Run("install and uninstall", TestInstall);
            Run("single instance", TestSingleInstance);
            if (visual)
            {
                Run("screen capture", TestCapture);
                Run("windows render", TestWindows);
            }
            else Console.WriteLine("(screen capture and window tests skipped; pass --visual to run them)");
            if (realLog != null) Run("real log", () => TestRealLog(realLog));
            if (frames != null) Run("game frames", () => TestFrames(frames));

            try
            {
                Directory.Delete(root, true);
            }
            catch (Exception)
            {
            }
            Console.WriteLine();
            Console.WriteLine(passed + " checks passed, " + failed + " failed.");
            return failed == 0 ? 0 : 1;
        }

        static void Run(string name, Action test)
        {
            Console.WriteLine("== " + name);
            try
            {
                test();
            }
            catch (Exception e)
            {
                failed++;
                Console.WriteLine("  FAIL (exception) " + e);
            }
        }

        static void Check(bool ok, string what)
        {
            if (ok) passed++;
            else
            {
                failed++;
                Console.WriteLine("  FAIL " + what);
            }
        }

        static void Equal<T>(T expected, T actual, string what)
        {
            bool ok = EqualityComparer<T>.Default.Equals(expected, actual);
            if (ok) passed++;
            else
            {
                failed++;
                Console.WriteLine("  FAIL " + what + ": expected [" + expected + "], got [" + actual + "]");
            }
        }

        static bool Pump(Func<bool> until, int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                Application.DoEvents();
                if (until()) return true;
                Thread.Sleep(10);
            }
            Application.DoEvents();
            return until();
        }

        /// <summary>The game windows the engine sees are only the one its FindGameWindow fake returns.</summary>
        static void OneWindow(Engine e)
        {
            e.FindGameWindows = () =>
            {
                IntPtr w = e.FindGameWindow();
                return w == IntPtr.Zero ? new List<IntPtr>() : new List<IntPtr> { w };
            };
        }

        const string P = "2026/12/02 16:40:18 47871734 3ef23348 [INFO Client 16124] ";
        const string D = "2026/12/02 16:40:08 47861046 2caa22f9 [DEBUG Client 16124] ";

        // --- parser -------------------------------------------------------------------------

        static void TestParser()
        {
            var g = new GameState();
            Check(g.Feed("2026/12/02 16:39:41 ***** LOG FILE OPENING *****") is GameStarted, "log opening line");
            var area = g.Feed(D + "Generating level 65 area \"MapDecay\" with seed 12345") as AreaChange;
            Check(area != null && area.Code == "MapDecay" && area.Level == 65, "generating line");
            Check(g.Feed(P + "[SCENE] Set Source [(null)]") == null, "null scene ignored");
            Check(g.Feed(P + "[SCENE] Set Source [(unknown)]") == null, "unknown scene ignored");
            g.Feed(P + "[SCENE] Set Source [Decay]");
            g.Feed(P + "[SCENE] Set Source [Something Else]");
            Equal("Decay", g.AreaName, "first real scene name is the area name");
            var up = g.Feed(P + ": Hero (Mercenary) is now level 28") as LevelUp;
            Check(up != null && up.Name == "Hero" && up.Class == "Mercenary" && up.Level == 28, "level up");
            var d = g.Feed(P + ": Hero has been slain.") as Death;
            Check(d != null, "death line");
            if (d != null)
            {
                Equal("Hero", d.Character, "death name");
                Check(!d.Suicide, "slain is not suicide");
                Equal("Decay", d.AreaName, "death area name");
                Equal(65, d.AreaLevel, "death area level");
                Equal("Mercenary", d.CharClass, "death class");
                Equal(28, d.CharLevel, "death level");
                Equal(new DateTime(2026, 12, 2, 16, 40, 18), d.When, "death time");
                Equal(DateTimeKind.Local, d.When.Kind, "death time is local");
            }
            var s = g.Feed(P + ": Hero has committed suicide.") as Death;
            Check(s != null && s.Suicide, "suicide line");
            var seen = g.Feed(P + ": Partymember has joined the area.") as PlayerSeen;
            Check(seen != null && seen.Name == "Partymember", "joined the area");
            Check(g.Feed(P + ": Partymember has left the area.") is PlayerSeen, "left the area");

            // Chat can't fake any of these.
            string[] spoofs =
            {
                P + "#Bob: Hero has been slain.",
                P + "#Bob: : Hero has been slain.",
                P + "#Bob: lol ] : Hero has been slain.",
                P + "@From Bob: ] : Hero has been slain.",
                P + "Bob: ] : Hero has committed suicide.",
                P + "%Bob: ] : Hero (Monk) is now level 99",
                P + "#Bob: ] : Hero has joined the area.",
            };
            foreach (string line in spoofs) Check(g.Feed(line) == null, "chat spoof ignored: " + line.Substring(P.Length));
            string before = g.AreaCode;
            Check(g.Feed(P + "#Bob: ] Generating level 83 area \"Fake\" with seed 1") == null, "chat can't fake an area change");
            Equal(before, g.AreaCode, "area unchanged by chat");
            Check(g.Feed(P + ": Hero has been slain. extra") == null, "trailing text rejected");
            Check(g.Feed(P + "#Troll: ***** LOG FILE OPENING *****") == null, "chat can't fake a game start");
            var reward = g.Feed(P + ": Hero has received +10% to [Resistances|Cold Resistance].") as Reward;
            Check(reward != null && reward.Name == "Hero", "quest reward names your character");
            Check(g.Feed(P + ": You have received 2 Passive Skill Points.") == null, "\"You have received\" names nobody");
            Check(g.Feed(P + "#Troll: Hero has received +10% to [Resistances|Cold Resistance].") == null, "chat can't fake a quest reward");
            Check(g.Feed("\uFEFF2026/12/02 16:39:41 ***** LOG FILE OPENING *****") is GameStarted, "game start at the top of a file with a BOM");
            Check(g.Feed("\0\0\0\02026/12/02 16:39:41 ***** LOG FILE OPENING *****") is GameStarted, "game start after NUL padding left by a crash");
            Check(g.Feed("") == null && g.Feed(null) == null, "empty lines");

            Equal("Decay", GameState.PrettyArea("MapDecay"), "pretty area strips Map");
            Equal("Spires Of Deshar", GameState.PrettyArea("SpiresOfDeshar"), "pretty area splits words");
            Equal("G1_4", GameState.PrettyArea("G1_4"), "pretty area keeps codes");
            var unknown = new Death();
            Equal("an unknown area", GameState.Where(unknown), "unknown area text");
        }

        // --- tailer -------------------------------------------------------------------------

        static void Append(string path, string text)
        {
            using (var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
            {
                byte[] b = Encoding.UTF8.GetBytes(text);
                fs.Write(b, 0, b.Length);
            }
        }

        static void TestTailer()
        {
            string path = Path.Combine(root, "tail.txt");
            File.WriteAllText(path, "old line\r\n");
            var t = new LogTailer(path);
            t.StartAtEnd();
            Equal(0, t.Poll().Count, "nothing new at the start");
            Append(path, "one\r\ntw");
            List<string> lines = t.Poll();
            Equal(1, lines.Count, "one complete line");
            Equal("one", lines.Count > 0 ? lines[0] : null, "CR stripped");
            Append(path, "o\nthree é\n");
            lines = t.Poll();
            Equal(2, lines.Count, "partial line completed");
            Equal("two", lines.Count > 0 ? lines[0] : null, "joined partial line");
            Equal("three é", lines.Count > 1 ? lines[1] : null, "utf-8 decoded");
            File.WriteAllText(path, "new\n");
            lines = t.Poll();
            Equal(1, lines.Count, "truncated file read from the start");
            Equal("new", lines.Count > 0 ? lines[0] : null, "after truncation");
            var missing = new LogTailer(Path.Combine(root, "nope.txt"));
            missing.StartAtEnd();
            Equal(0, missing.Poll().Count, "missing file is quiet");
        }

        static void TestReadTail()
        {
            string path = Path.Combine(root, "readtail.txt");
            File.WriteAllText(path, "aaaa\nbbbb\ncccc\npartial");
            long end;
            List<string> lines = LogFiles.ReadTail(path, 1000, out end);
            Equal(3, lines.Count, "complete lines only");
            Equal(15L, end, "end offset after the last newline");
            var t = new LogTailer(path);
            t.StartAt(end);
            Append(path, " done\n");
            List<string> next = t.Poll();
            Equal("partial done", next.Count > 0 ? next[0] : null, "nothing lost between priming and following");
            // File is now "aaaa\nbbbb\ncccc\npartial done\n" (28 bytes); the last 15 start inside "cccc".
            lines = LogFiles.ReadTail(path, 15, out end);
            Equal(1, lines.Count, "first cut line dropped when starting mid-file");
            Equal("partial done", lines.Count > 0 ? lines[0] : null, "only whole lines");
            Equal(28L, end, "end offset at the end of the file");

            // Where the characters scan starts (from: how far the log was read, backed up): a line
            // starting right there is read, one cut in half isn't (also in a CRLF or in a
            // 2-byte character).
            string scan = Path.Combine(root, "scan.txt");
            string la = P + ": Alpha_One (Warrior) is now level 2\r\n";
            string lb = P + ": Beta_Two (Witch) is now level 3\r\n";
            string lc = P + ": Gamma_Thrée (Monk) is now level 5\r\n";
            string ld = P + ": Delta_Four (Ranger) is now level 4\r\n";
            Func<string, int> size = text => Encoding.UTF8.GetByteCount(text);
            File.WriteAllBytes(scan, Encoding.UTF8.GetBytes(la + lb + lc + ld));
            long b0 = size(la), c0 = b0 + size(lb), d0 = c0 + size(lc), all = d0 + size(ld);
            Func<long, long, string> names = (maxBytes, from) =>
            {
                List<string> n = CharacterScanner.Scan(scan, maxBytes, from).ConvertAll(c => c.Name);
                n.Sort(StringComparer.Ordinal);
                return string.Join(",", n.ToArray());
            };
            Equal("Alpha_One,Beta_Two,Delta_Four,Gamma_Thrée", names(1 << 20, -1), "scan: the whole log");
            Equal("Delta_Four", names(all - d0, -1), "scan: the last bytes start at a line: it's read");
            Equal("Beta_Two,Delta_Four,Gamma_Thrée", names(0, b0), "scan: from a line's start: that line is read");
            Equal("Beta_Two,Delta_Four,Gamma_Thrée", names(0, b0 - 1), "scan: from the \\n of a CRLF: the next line is read");
            Equal("Beta_Two,Delta_Four,Gamma_Thrée", names(0, b0 - 2), "scan: from the \\r of a CRLF: the next line is read");
            Equal("Delta_Four,Gamma_Thrée", names(0, b0 + 5), "scan: from inside a line: it's skipped");
            Equal("Delta_Four", names(0, c0 + size(P + ": Gamma_Thr") + 1), "scan: from inside a 2-byte character: that line is skipped");
            Equal("Alpha_One,Beta_Two,Delta_Four,Gamma_Thrée", names(1 << 20, d0), "scan: from further on than the last bytes: not used");
            Equal("", names(0, all), "scan: from the end: nothing");
            Equal("", names(0, -1), "scan: no bytes: nothing");
            File.WriteAllBytes(scan, new byte[0]);
            Equal("", names(1000, 0), "scan: an empty log: nothing");
        }

        // --- settings -----------------------------------------------------------------------

        static void TestSettings()
        {
            string systemDrive = Path.GetPathRoot(Environment.SystemDirectory);
            Check(LogLocator.LocalDriveRoots().Exists(r => string.Equals(r, systemDrive, StringComparison.OrdinalIgnoreCase)), "the game log is looked for on the system drive");

            // Windows no taller or wider than the screen's work area. (Small sizes: WinForms itself
            // caps a window at about the size of this PC's desktop.)
            using (var big = new Form())
            {
                big.MinimumSize = new Size(400, 300);
                big.Size = new Size(700, 600);
                Ui.FitToScreen(big, new Rectangle(0, 0, 1920, 500));
                Check(big.Height == 500 && big.Width == 700, "a window taller than the screen is cut to it: " + big.Size);
                Ui.FitToScreen(big, new Rectangle(0, 0, 350, 250));
                Check(big.Width == 350 && big.Height == 250 && big.MinimumSize.Height == 250, "even below its smallest size: " + big.Size + " " + big.MinimumSize);
            }
            string json = "{\"webhook_url\": \"https://discord.com/api/webhooks/1/abc\", \"characters\": [\"A\", \"a\", \" B \"], " +
                "\"button_rect\": [0.1, 0.2, 0.3, 0.4], \"capture_rect\": null, \"capture_delay_ms\": 750, \"future_key\": {\"x\": [1, 2]}, " +
                "\"other_players\": [\"B\", \"C\"], \"max_screenshots_per_death\": 0, \"auto_add_new_characters\": false, \"log_history_read\": \"C:\\\\x\\\\Client.txt\", " +
                "\"username\": \"Typed\", \"post_text_on_death\": true, \"capture_on_recap_click\": false}";
            string path = Path.Combine(root, "cfg", "config.json");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, json);
            Settings s = Settings.Load(path);
            Equal(2, s.Characters.Count, "duplicate names merged");
            Equal("B", s.Characters.Count > 1 ? s.Characters[1] : null, "names trimmed");
            Equal(1, s.OtherPlayers.Count, "yours wins over other player");
            Equal(750, s.CaptureDelayMs, "delay");
            Equal(1, s.MaxScreenshotsPerDeath, "max shots clamped to at least 1");
            Equal("", s.PostName(), "a name typed in an older version isn't used: posts have the webhook's own name");
            s.Save(path);
            string saved = File.ReadAllText(path);
            Check(saved.Contains("\"username\": \"Typed\"") && saved.Contains("\"post_text_on_death\": true") && saved.Contains("\"capture_on_recap_click\": false"),
                "older versions' options are kept as they were, unused");
            Check(saved.Contains("\"future_key\""), "unknown key kept");
            Check(saved.Contains("\"auto_add_new_characters\": false"), "the old auto-add option is kept");
            Check(saved.Contains("\"button_rect\""), "an old setup's button position is kept as it was");
            Equal(@"C:\x\Client.txt", s.HistoryRead, "history marker read");
            Check(saved.Contains("\n  \"webhook_url\""), "pretty printed");
            Settings again = Settings.Load(path);
            Equal(s.WebhookUrl, again.WebhookUrl, "round trip");
            Check(Settings.Load(Path.Combine(root, "missing.json")) == null, "missing file");
            File.WriteAllText(path, "[1, 2]");
            bool threw = false;
            try
            {
                Settings.Load(path);
            }
            catch (InvalidDataException)
            {
                threw = true;
            }
            Check(threw, "non-object config rejected");
            string[] broken =
            {
                "{\"webhook_url\": \"https://discord.com/api/webhooks/1/SECRETTOKEN\", \"characters\": [\"A\",],}",
                "{\"webhook_url\": \"https://discord.com/api/webhooks/1/SECRETTOKEN\"\n\"characters\": []}",
                "{\"webhook_url\": \"https://discord.com/api/webhooks/1/SECRETTOKEN\",\n\"save_dir\": \"C:\\Recaps\"}",
                "{\"webhook_url\": \"https://discord.com/api/webhooks/1/SECRETTOKEN",
                "{\"webhook_url\": https://discord.com/api/webhooks/1/SECRETTOKEN}",
                "{\"webhook_url\": \"https://discord.com/api/webhooks/1/SECRETTOKEN\", \"save_dir\": \"D:\\uploads\"}",
                "{\"webhook_url\": \"https://discord.com/api/webhooks/1/SECRETTOKEN\", \"__type\": {}}",
            };
            foreach (string text in broken)
            {
                File.WriteAllText(path, text);
                string message = null;
                try
                {
                    Settings.Load(path);
                }
                catch (InvalidDataException e)
                {
                    message = e.ToString();
                }
                Check(message != null, "broken config rejected: " + text.Substring(text.Length - 12).Replace("\n", " "));
                Check(message != null && !message.Contains("SECRETTOKEN") && !message.Contains("webhooks"), "error doesn't repeat the file: " + message);
                Check(message != null && message.Contains("config.json is not valid JSON"), "error says what's wrong: " + message);
            }
            // How far the game log was read: a size past 4 GB is kept, a value that isn't a size is 0.
            foreach (long v in new[] { 3000000123L, 5000000000L })
            {
                var r = new Settings();
                r.HistoryRead = @"C:\x\Client.txt";
                r.HistoryReadTo = v;
                r.Save(path);
                Equal(v, Settings.Load(path).HistoryReadTo, "log_read_to " + v + ": round trip");
                Equal(v, r.Clone().HistoryReadTo, "log_read_to " + v + ": copied");
            }
            foreach (string v in new[] { "-5", "\"12\"", "1e30", "null", "[1]", "true", "{}" })
            {
                File.WriteAllText(path, "{\"log_read_to\": " + v + ", \"future_key\": 1}");
                Settings r = Settings.Load(path);
                Equal(0L, r.HistoryReadTo, "log_read_to " + v + ": read as 0");
                r.Save(path);
                Check(File.ReadAllText(path).Contains("\"future_key\""), "log_read_to " + v + ": unknown key still kept");
            }
            File.WriteAllText(path, "{\"future_key\": 1}");
            Equal(0L, Settings.Load(path).HistoryReadTo, "log_read_to missing: 0");
            Equal("", Settings.Load(path).HistoryHead, "log_head missing: unknown");
            {
                var r = new Settings();
                r.HistoryHead = "0123456789ABCDEF0123456789ABCDEF01234567";
                r.Save(path);
                Equal(r.HistoryHead, Settings.Load(path).HistoryHead, "log_head: round trip");
                Equal(r.HistoryHead, r.Clone().HistoryHead, "log_head: copied");
            }

            // A config.json written by 0.3.0: none of the new keys. It loads with everything else as
            // it was; the log is read as before (its last bytes). Saving it adds the new keys, and the
            // keys 0.3.1 no longer has are kept as they were.
            {
                File.WriteAllText(path, "{\n" +
                    "  \"webhook_url\": \"https://discord.com/api/webhooks/1/old\",\n" +
                    "  \"characters\": [\"Old_Main\", \"Old_Guess\"],\n" +
                    "  \"other_players\": [\"Old_Pal\"],\n" +
                    "  \"auto_added_characters\": [\"Old_Guess\"],\n" +
                    "  \"log_history_read\": \"C:\\\\Games\\\\PoE2\\\\logs\\\\Client.txt\",\n" +
                    "  \"log_path\": \"C:\\\\Games\\\\PoE2\\\\logs\\\\Client.txt\",\n" +
                    "  \"username\": \"Old name\",\n" +
                    "  \"post_text_on_death\": false,\n" +
                    "  \"capture_on_recap_click\": true,\n" +
                    "  \"capture_delay_ms\": 450,\n" +
                    "  \"max_screenshots_per_death\": 2,\n" +
                    "  \"arm_timeout_s\": 77,\n" +
                    "  \"max_image_width\": 1600,\n" +
                    "  \"save_dir\": \"C:\\\\Shots\",\n" +
                    "  \"window_class\": \"OldClass\",\n" +
                    "  \"window_title\": \"Old title\",\n" +
                    "  \"poll_interval_ms\": 333,\n" +
                    "  \"discord_user_id\": \"123456789012345678\",\n" +
                    "  \"discord_name\": \"Old Discord\",\n" +
                    "  \"discord_avatar_url\": \"https://cdn.discordapp.com/avatars/123456789012345678/abc.png\"\n" +
                    "}\n");
                Settings o = Settings.Load(path);
                Equal(0L, o.HistoryReadTo, "0.3.0 config: log_read_to is 0 (the log's last bytes are read, as before)");
                Equal("", o.HistoryHead, "0.3.0 config: log_head unknown");
                Equal(0, o.AutoAddedAt.Count, "0.3.0 config: no auto_added_at");
                Equal("https://discord.com/api/webhooks/1/old", o.WebhookUrl, "0.3.0 config: webhook");
                Equal("Old_Main,Old_Guess", string.Join(",", o.Characters), "0.3.0 config: characters");
                Equal("Old_Pal", string.Join(",", o.OtherPlayers), "0.3.0 config: other players");
                Check(o.IsAutoAdded("Old_Guess") && !o.IsAutoAdded("Old_Main"), "0.3.0 config: guesses");
                Equal(@"C:\Games\PoE2\logs\Client.txt", o.HistoryRead, "0.3.0 config: log_history_read");
                Equal(@"C:\Games\PoE2\logs\Client.txt", o.LogPath, "0.3.0 config: log_path");
                Equal(450, o.CaptureDelayMs, "0.3.0 config: capture_delay_ms");
                Equal(2, o.MaxScreenshotsPerDeath, "0.3.0 config: max_screenshots_per_death");
                Equal(77, o.ArmTimeoutS, "0.3.0 config: arm_timeout_s");
                Equal(1600, o.MaxImageWidth, "0.3.0 config: max_image_width");
                Equal(@"C:\Shots", o.SaveDir, "0.3.0 config: save_dir");
                Equal("OldClass", o.WindowClass, "0.3.0 config: window_class");
                Equal("Old title", o.WindowTitle, "0.3.0 config: window_title");
                Equal(333, o.PollIntervalMs, "0.3.0 config: poll_interval_ms");
                Equal("123456789012345678", o.DiscordUserId, "0.3.0 config: discord_user_id");
                Equal("Old Discord", o.DiscordName, "0.3.0 config: discord_name");
                Equal("https://cdn.discordapp.com/avatars/123456789012345678/abc.png", o.DiscordAvatarUrl, "0.3.0 config: discord_avatar_url");
                o.HistoryReadTo = 4242;
                o.Save(path);
                string savedOld = File.ReadAllText(path);
                Check(savedOld.Contains("\"log_read_to\": 4242"), "0.3.0 config: saving adds log_read_to");
                Check(savedOld.Contains("\"log_head\""), "0.3.0 config: saving adds log_head");
                Check(savedOld.Contains("\"username\": \"Old name\"") && savedOld.Contains("\"post_text_on_death\": false") && savedOld.Contains("\"capture_on_recap_click\": true"),
                    "0.3.0 config: keys 0.3.1 doesn't use are kept");
                Settings oldBack = Settings.Load(path);
                Equal(4242L, oldBack.HistoryReadTo, "0.3.0 config: log_read_to read back");
                Equal("Old_Main,Old_Guess", string.Join(",", oldBack.Characters), "0.3.0 config: characters read back");
            }

            // The death that added each guess: kept for guesses only.
            {
                var r = new Settings();
                var when = new DateTime(2026, 12, 2, 16, 40, 18);
                r.AddCharacter("Guess_A", true);
                r.AddCharacter("Sure_B", false);
                r.NoteAddedAt("Guess_A", when.AddMinutes(-1));
                r.NoteAddedAt("guess_a", when);  // the same name: replaced
                r.NoteAddedAt("Sure_B", when);
                Equal(true, r.AddedAt("Guess_A", when), "auto_added_at: the death that added it");
                Equal(false, r.AddedAt("Guess_A", when.AddSeconds(1)), "auto_added_at: another death");
                Equal(null, r.AddedAt("Unknown_C", when), "auto_added_at: a name not noted isn't known");
                r.Save(path);
                Settings back = Settings.Load(path);
                Equal(1, back.AutoAddedAt.Count, "auto_added_at: saved once, for the guess only: " + string.Join(", ", back.AutoAddedAt));
                Equal(true, back.AddedAt("Guess_A", when), "auto_added_at: round trip");
                Equal(null, back.AddedAt("Sure_B", when), "auto_added_at: not for a sure name");
                File.WriteAllText(path, "{\"characters\": [\"Guess_A\", \"Sure_B\"], \"auto_added_characters\": [\"Guess_A\"], \"auto_added_at\": [\"2026/12/02 16:40:18 Guess_A\", \"2026/12/02 16:40:18 Sure_B\", \"2026/12/02 16:40:18 Gone_D\", \"junk\", 5]}");
                back = Settings.Load(path);
                Equal(1, back.AutoAddedAt.Count, "auto_added_at: entries that aren't for a guess are dropped when read: " + string.Join(", ", back.AutoAddedAt));
                Equal(true, back.AddedAt("Guess_A", when), "auto_added_at: the guess's entry is kept");
            }

            // At quitting only how far the log was read is written: hand edits are kept, a file
            // that's gone isn't made again, nor one about another log changed.
            {
                var now = new Settings();
                now.WebhookUrl = "https://discord.com/api/webhooks/1/abc";
                now.HistoryRead = @"C:\x\Client.txt";
                now.HistoryReadTo = 100;
                now.Save(path);
                Settings edited = Settings.Load(path);
                edited.WebhookUrl = "https://discord.com/api/webhooks/2/edited";
                edited.Characters.Add("Hand_Added");
                edited.Save(path);
                now.HistoryReadTo = 5000000000L;
                now.HistoryHead = "ABCDEF";
                Settings.SaveReadTo(path, now);
                Settings merged = Settings.Load(path);
                Equal(5000000000L, merged.HistoryReadTo, "SaveReadTo: how far the log was read is written");
                Equal("ABCDEF", merged.HistoryHead, "SaveReadTo: and its head");
                Equal("https://discord.com/api/webhooks/2/edited", merged.WebhookUrl, "SaveReadTo: a webhook edited by hand is kept");
                Check(merged.IsMine("Hand_Added"), "SaveReadTo: a character added by hand is kept");
                var other = new Settings();
                other.HistoryRead = @"D:\y\Client.txt";
                other.HistoryReadTo = 7;
                Settings.SaveReadTo(path, other);
                Equal(5000000000L, Settings.Load(path).HistoryReadTo, "SaveReadTo: not into a file about another log");
                File.Delete(path);
                Settings.SaveReadTo(path, now);
                Check(!File.Exists(path), "SaveReadTo: a config.json that's gone isn't made again");
            }

            // Starting the app: a config.json that can't be read never turns into new settings that
            // would then be saved over the only copy of the webhook.
            {
                string sdir = Path.Combine(root, "start-load");
                Directory.CreateDirectory(sdir);
                string scfg = Path.Combine(sdir, "config.json");
                const string hook = "https://discord.com/api/webhooks/5/startToken";
                string msg;

                Settings fresh = Settings.LoadForStart(scfg, out msg);
                Check(fresh != null && msg == null && fresh.WebhookUrl == "", "start: no config.json: new settings, nothing to say");

                var good = new Settings();
                good.WebhookUrl = hook;
                good.Save(scfg);
                Settings loaded = Settings.LoadForStart(scfg, out msg);
                Check(loaded != null && msg == null && loaded.WebhookUrl == hook, "start: a good config.json loads");

                // Cut short (a crash while an old version copied over it): kept as .broken, and the
                // webhook is still found in it. The message doesn't repeat it.
                string text = File.ReadAllText(scfg);
                File.WriteAllText(scfg, text.Substring(0, text.Length - 5));
                Settings salvaged = Settings.LoadForStart(scfg, out msg);
                Check(salvaged != null && salvaged.WebhookUrl == hook, "start: broken config.json: new settings with its webhook: " + (salvaged == null ? "null" : salvaged.WebhookUrl));
                Check(msg != null && msg.Contains("config.json.broken") && msg.Contains("webhook") && !msg.Contains("startToken"), "start: broken: it says so, without the webhook: " + msg);
                Check(File.Exists(scfg + ".broken") && File.ReadAllText(scfg + ".broken") == text.Substring(0, text.Length - 5), "start: broken: a copy is kept as config.json.broken");
                File.Delete(scfg + ".broken");

                File.WriteAllText(scfg, "{\"webhook_url\": \"https:\\/\\/discord.com\\/api\\/webhooks\\/5\\/startToken\", \"characters\": [");
                Equal(hook, Settings.LoadForStart(scfg, out msg).WebhookUrl, "start: broken, the webhook written with \\/: found");
                File.WriteAllText(scfg, "{\"webhook_url\": \"https://example.com/x\", ");
                Settings noHook = Settings.LoadForStart(scfg, out msg);
                Check(noHook != null && noHook.WebhookUrl == "" && msg != null && !msg.Contains("webhook from it"), "start: broken, no webhook in it: new settings without one");
                Equal("", Settings.FindWebhook(""), "FindWebhook: nothing");
                Equal("", Settings.FindWebhook("\"webhook_url\": \"not a url\""), "FindWebhook: not a webhook");
                File.Delete(scfg + ".broken");

                // Can't be opened (another program has it open without sharing): tried again, then
                // the app doesn't start, and the file is left as it was.
                good.Save(scfg);
                string before = File.ReadAllText(scfg);
                int attempts = Settings.OpenAttempts, wait = Settings.OpenRetryMs;
                Settings.OpenAttempts = 3;
                Settings.OpenRetryMs = 20;
                try
                {
                    Settings locked;
                    using (var hold = new FileStream(scfg, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    {
                        locked = Settings.LoadForStart(scfg, out msg);
                    }
                    Check(locked == null, "start: config.json can't be opened: the app doesn't start");
                    Check(msg != null && msg.Contains("can't be opened") && !msg.Contains("startToken"), "start: can't be opened: it says so: " + msg);
                    Equal(before, File.ReadAllText(scfg), "start: can't be opened: config.json is as it was");
                    Check(!File.Exists(scfg + ".broken"), "start: can't be opened: it isn't taken as broken");

                    // Held only for a moment: it's waited for.
                    Settings.OpenAttempts = 40;
                    var brief = new FileStream(scfg, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                    var release = new Thread(() =>
                    {
                        Thread.Sleep(200);
                        brief.Dispose();
                    });
                    release.Start();
                    Settings waited = Settings.LoadForStart(scfg, out msg);
                    release.Join();
                    Check(waited != null && msg == null && waited.WebhookUrl == hook, "start: held open for a moment: loads once it's let go");
                }
                finally
                {
                    Settings.OpenAttempts = attempts;
                    Settings.OpenRetryMs = wait;
                }

                // A save stopped midway left config.json gone and its backup there: the backup is used.
                File.Move(scfg, Settings.BackupOf(scfg));
                Settings fromBak = Settings.LoadForStart(scfg, out msg);
                Check(fromBak != null && fromBak.WebhookUrl == hook, "start: only config.json.bak there: its settings");
                fromBak.Save(scfg);
                Check(File.Exists(scfg) && !File.Exists(Settings.BackupOf(scfg)), "start: saved again, config.json is back and the backup gone");
            }

            // At quitting, config.json (which holds the webhook) is never written in place: the new
            // text goes to config.json.tmp, which then replaces it in one step. Every other key and
            // value comes back unchanged, and a file that can't be read or parsed is left alone.
            {
                string qdir = Path.Combine(root, "quit-save");
                Directory.CreateDirectory(qdir);
                string qcfg = Path.Combine(qdir, "config.json");
                string qtmp = qcfg + ".tmp";
                var qnow = new Settings();
                qnow.HistoryRead = @"C:\x\Client.txt";
                qnow.HistoryReadTo = 1234;
                qnow.HistoryHead = "0123456789ABCDEF0123456789ABCDEF01234567";
                Func<string, bool> left = what =>
                {
                    Check(!File.Exists(qtmp) && !Directory.Exists(qtmp) && !File.Exists(Settings.BackupOf(qcfg)), "quit save, " + what + ": nothing left beside config.json");
                    return true;
                };

                // Edited by hand: values the app would clamp, ignore or tidy, and keys it doesn't know.
                string hand = "{\n" +
                    "  \"webhook_url\": \"https://discord.com/api/webhooks/3/hand\",\n" +
                    "  \"characters\": [\"Dup_Name\", \"dup_name\", \" Spaced \", \"\", 7],\n" +
                    "  \"other_players\": [\"Dup_Name\"],\n" +
                    "  \"auto_added_characters\": [\"Not_Mine\"],\n" +
                    "  \"auto_added_at\": [\"junk\", 5],\n" +
                    "  \"log_history_read\": \"C:\\\\x\\\\Client.txt\",\n" +
                    "  \"log_read_to\": 99,\n" +
                    "  \"poll_interval_ms\": 1,\n" +
                    "  \"arm_timeout_s\": 999999999,\n" +
                    "  \"capture_delay_ms\": \"fast\",\n" +
                    "  \"max_image_width\": 1.50,\n" +
                    "  \"window_title\": null,\n" +
                    "  \"username\": \"Old name\",\n" +
                    "  \"post_text_on_death\": false,\n" +
                    "  \"future_object\": {\"a\": [1, {\"b\": null}], \"c\": \"\\u00e9\\\"\\\\\\n\"},\n" +
                    "  \"future_decimal\": 0.12345678901234567890123456,\n" +
                    "  \"future_big\": 123456789012345678901234567,\n" +
                    "  \"future_double\": 1e300,\n" +
                    "  \"future_empty\": [],\n" +
                    "  \"future_when\": \"\\/Date(1000+0100)\\/\",\n" +
                    "  \"zz_last\": true\n" +
                    "}\n";
                File.WriteAllText(qcfg, hand);
                Dictionary<string, object> before = Json.ParseObject(hand);
                Settings.SaveReadTo(qcfg, qnow);
                left("hand edits");
                Dictionary<string, object> after = Json.ParseObject(File.ReadAllText(qcfg));
                Equal(1234L, Json.GetLong(after, "log_read_to", -1), "quit save: log_read_to written");
                Equal(qnow.HistoryHead, Json.GetString(after, "log_head", null), "quit save: log_head written");
                Equal(string.Join(",", before.Keys) + ",log_head", string.Join(",", after.Keys), "quit save: the same keys, in the same order");
                foreach (string k in before.Keys)
                {
                    if (k == "log_read_to") continue;
                    object av;
                    after.TryGetValue(k, out av);
                    Check(SameJson(before[k], av), "quit save: " + k + " unchanged (" + Json.Serialize(before[k], false) + " -> " + Json.Serialize(av, false) + ")");
                }
                Equal("/Date(1000+0100)/", Json.GetString(after, "future_when", null), "quit save: a string written \\/Date(n)\\/ stays that string");
                Check(Settings.Load(qcfg) != null, "quit save: the file still loads");

                // The new text can't be written (a full disk, say): config.json is as it was.
                qnow.HistoryReadTo = 5678;
                string good = File.ReadAllText(qcfg);
                Directory.CreateDirectory(qtmp);  // config.json.tmp can't be made as a file
                bool qthrew = false;
                try
                {
                    Settings.SaveReadTo(qcfg, qnow);
                }
                catch (Exception)
                {
                    qthrew = true;
                }
                Directory.Delete(qtmp);
                Check(qthrew, "quit save, the new text can't be written: it says so");
                Equal(good, File.ReadAllText(qcfg), "quit save, the new text can't be written: config.json is as it was");
                left("the new text can't be written");

                // config.json can't be replaced (held open by another program that doesn't let it be
                // deleted): it isn't written over in place instead.
                qthrew = false;
                using (var hold = new FileStream(qcfg, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    try
                    {
                        Settings.SaveReadTo(qcfg, qnow);
                    }
                    catch (Exception)
                    {
                        qthrew = true;
                    }
                }
                Check(qthrew, "quit save, config.json can't be replaced: it says so");
                Equal(good, File.ReadAllText(qcfg), "quit save, config.json can't be replaced: it's as it was");
                left("config.json can't be replaced");

                // The same for a full save at quitting (SaveReplacing), and for an ordinary full save
                // (Save): before 0.3.1 it copied over the file in place.
                Settings qfull = Settings.Load(qcfg);
                qfull.Characters.Add("Full_Save");
                qthrew = false;
                using (var hold = new FileStream(qcfg, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    try
                    {
                        qfull.SaveReplacing(qcfg);
                    }
                    catch (Exception)
                    {
                        qthrew = true;
                    }
                }
                Check(qthrew, "full save at quitting, config.json can't be replaced: it says so");
                Equal(good, File.ReadAllText(qcfg), "full save at quitting, config.json can't be replaced: it's as it was");
                left("full save at quitting, config.json can't be replaced");
                qthrew = false;
                using (var hold = new FileStream(qcfg, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    try
                    {
                        qfull.Save(qcfg);
                    }
                    catch (Exception)
                    {
                        qthrew = true;
                    }
                }
                Check(qthrew, "ordinary full save, config.json can't be replaced: it says so");
                Equal(good, File.ReadAllText(qcfg), "ordinary full save, config.json can't be replaced: it's as it was, not copied over");
                left("ordinary full save, config.json can't be replaced");

                // Held open only for a moment (antivirus, OneDrive): the save at quitting waits, then
                // replaces it. (An ordinary save doesn't wait: it runs on the thread that watches clicks.)
                var brief = new FileStream(qcfg, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var release = new Thread(() =>
                {
                    Thread.Sleep(150);
                    brief.Dispose();
                });
                release.Start();
                Exception briefError = null;
                try
                {
                    qfull.SaveReplacing(qcfg);
                }
                catch (Exception ex)
                {
                    briefError = ex;
                }
                release.Join();
                Check(briefError == null && Settings.Load(qcfg).IsMine("Full_Save"), "full save at quitting, config.json held open for a moment: saved once it's let go" + (briefError == null ? "" : ": " + briefError.Message));
                left("held open for a moment");
                File.WriteAllText(qcfg, good);

                // Replace fails after it moved config.json aside (Windows' ERROR_UNABLE_TO_MOVE_REPLACEMENT_2,
                // the old file under a random name): the new text, which is whole, takes its place.
                Action<string, string> replace = Settings.ReplaceFile;
                string aside = qcfg + "~RF0001.TMP";
                try
                {
                    Settings.ReplaceFile = (written, p) =>
                    {
                        File.Move(p, aside);
                        throw new IOException("Unable to move the replacement file to the file to be replaced (test).");
                    };
                    File.WriteAllText(qcfg, good);
                    qnow.HistoryReadTo = 8888;
                    Exception qex = null;
                    try
                    {
                        Settings.SaveReadTo(qcfg, qnow);
                    }
                    catch (Exception ex)
                    {
                        qex = ex;
                    }
                    Check(qex == null, "quit save, moved aside: no error: " + (qex == null ? "" : qex.Message));
                    Dictionary<string, object> moved = File.Exists(qcfg) ? Json.ParseObject(File.ReadAllText(qcfg)) : new Dictionary<string, object>();
                    Equal(8888L, Json.GetLong(moved, "log_read_to", -1), "quit save, moved aside: the new text is in config.json's place");
                    Equal("https://discord.com/api/webhooks/3/hand", Json.GetString(moved, "webhook_url", null), "quit save, moved aside: with the webhook");
                    left("moved aside");
                    File.Delete(aside);
                    Settings qs = Settings.Load(qcfg);
                    qs.Characters.Add("Moved_Aside");
                    qex = null;
                    try
                    {
                        qs.SaveReplacing(qcfg);
                    }
                    catch (Exception ex)
                    {
                        qex = ex;
                    }
                    Check(qex == null && File.Exists(qcfg) && Settings.Load(qcfg).IsMine("Moved_Aside"), "full save at quitting, moved aside: saved in config.json's place");
                    left("full save at quitting, moved aside");
                    File.Delete(aside);
                }
                finally
                {
                    Settings.ReplaceFile = replace;
                }
                File.WriteAllText(qcfg, good);

                // The real replace keeps the old file as config.json.bak while it swaps: gone after.
                File.WriteAllText(Settings.BackupOf(qcfg), "{\"webhook_url\": \"https://discord.com/api/webhooks/9/stale\"}");
                Settings.Load(qcfg).Save(qcfg);
                Check(!File.Exists(Settings.BackupOf(qcfg)), "full save: no config.json.bak left (an old one is deleted too)");
                File.WriteAllText(qcfg, good);
                qnow.HistoryReadTo = 4321;
                Settings.SaveReadTo(qcfg, qnow);
                Check(!File.Exists(Settings.BackupOf(qcfg)), "quit save: no config.json.bak left");
                File.WriteAllText(qcfg, good);

                // config.json can't be read or parsed: it's left alone, never written as a file of
                // two keys. The error doesn't repeat the file (it holds the webhook).
                string[] qbroken =
                {
                    good.Substring(0, good.Length / 2),  // cut short
                    "[1, 2]",
                    "\"text\"",
                    "",
                    "   \n",
                    "{\"webhook_url\": \"https://discord.com/api/webhooks/4/secret\", \"log_history_read\": \"C:\\\\x\\\\Client.txt\",}x",
                };
                for (int i = 0; i < qbroken.Length; i++)
                {
                    File.WriteAllText(qcfg, qbroken[i]);
                    string message = null;
                    try
                    {
                        Settings.SaveReadTo(qcfg, qnow);
                    }
                    catch (Exception e)
                    {
                        message = e.Message;
                    }
                    Check(message != null, "quit save, unreadable config.json " + i + ": it says so");
                    Check(message == null || (!message.Contains("webhooks") && !message.Contains("secret")), "quit save, unreadable config.json " + i + ": the error doesn't repeat it: " + message);
                    Equal(qbroken[i], File.ReadAllText(qcfg), "quit save, unreadable config.json " + i + ": left alone");
                    left("unreadable config.json " + i);
                }
                File.WriteAllText(qcfg, good);
                qthrew = false;
                using (var hold = new FileStream(qcfg, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    try
                    {
                        Settings.SaveReadTo(qcfg, qnow);
                    }
                    catch (Exception)
                    {
                        qthrew = true;
                    }
                }
                Check(qthrew, "quit save, config.json locked: it says so");
                Equal(good, File.ReadAllText(qcfg), "quit save, config.json locked: left alone");
                left("config.json locked");
                File.WriteAllText(qcfg, "{}");
                Settings.SaveReadTo(qcfg, qnow);
                Equal("{}", File.ReadAllText(qcfg), "quit save: a config.json about no log is left alone");
                var empty = new Settings();
                empty.HistoryReadTo = 7;
                File.WriteAllText(qcfg, good);
                Settings.SaveReadTo(qcfg, empty);
                Equal(good, File.ReadAllText(qcfg), "quit save: nothing is written when no log's history was read");
                left("no log");
                File.WriteAllText(qcfg, "{\"webhook_url\": \"https://discord.com/api/webhooks/3/hand\", \"log_history_read\": \"\"}");
                string noLog = File.ReadAllText(qcfg);
                Settings.SaveReadTo(qcfg, empty);
                Equal(noLog, File.ReadAllText(qcfg), "quit save: nothing is written into a config.json about no log either");
            }

            // log_head is a fingerprint (SHA-1, 40 hex digits) of the game log's first bytes, not
            // text from it: no character name gets into config.json through it.
            {
                string hlog = Path.Combine(root, "head-check", "Client.txt");
                Directory.CreateDirectory(Path.GetDirectoryName(hlog));
                File.WriteAllText(hlog, "2026/12/01 20:00:00 ***** LOG FILE OPENING *****\n" + P + ": Secret_Hero has joined the area.\n");
                Equal("", LogFiles.Head(hlog), "log_head: none while the log is under " + LogFiles.HeadBytes + " bytes");
                File.AppendAllText(hlog, new string('x', LogFiles.HeadBytes) + "\n");
                string h = LogFiles.Head(hlog);
                Check(System.Text.RegularExpressions.Regex.IsMatch(h, "^[0-9A-F]{40}$"), "log_head: 40 hex digits: " + h);
                Check(h.IndexOf("Secret", StringComparison.OrdinalIgnoreCase) < 0, "log_head: no text from the log");
                File.AppendAllText(hlog, P + ": Secret_Hero has been slain.\n");
                Equal(h, LogFiles.Head(hlog), "log_head: the same while the log grows");
            }
            Equal("{\"a\":\"x\\\"y\\n\\u0001é\",\"b\":[1,2.5,true,null]}", Json.Serialize(Embeds.Obj("a", "x\"y\n\u0001é", "b", new object[] { 1, 2.5, true, null }), false), "json writer");
        }

        static void TestCharacters()
        {
            var s = new Settings();
            Check(s.AddCharacter("Hero", false), "add");
            Check(!s.AddCharacter("hero", false), "add is case-insensitive");
            Check(!s.MarkOtherPlayer("Hero"), "a name you added isn't turned into another player");
            Check(s.IsMine("HERO"), "still mine");
            Check(s.AddCharacter("Newbie", true), "auto add");
            Check(s.MarkOtherPlayer("newbie"), "auto-added character who joins the area is another player");
            Check(!s.IsMine("Newbie") && s.IsOther("Newbie"), "moved to other players");
            Check(s.MarkOtherPlayer("Stranger"), "stranger marked");
            Check(!s.MarkOtherPlayer("Stranger"), "only once");
            Check(s.AddCharacter("Stranger", false) && s.IsMine("Stranger") && !s.IsOther("Stranger"), "adding it yourself moves it back");

            // Sure, guessed, and what you say.
            s = new Settings();
            s.AddCharacter("Guess", true);
            Check(s.IsMine("Guess") && !s.IsSure("Guess"), "a name added because it died is only a guess");
            Check(s.ConfirmMine("guess") && s.IsSure("Guess"), "a quest reward makes it sure");
            Check(!s.MarkOtherPlayer("Guess"), "a sure name isn't moved by a join line");
            Check(s.ConfirmMine("Fresh") && s.IsSure("Fresh"), "a quest reward adds a name not seen before");
            s.MarkOtherPlayer("Friend");
            Check(!s.ConfirmMine("Friend") && s.IsOther("Friend") && !s.IsMine("Friend"), "a quest reward doesn't override another player");
            Check(s.SetMine("Friend") && s.IsSure("Friend") && !s.IsOther("Friend"), "you can say it's yours");
            Check(s.SetOther("Guess") && s.IsOther("Guess") && !s.IsMine("Guess") && !s.IsAutoAdded("Guess"), "you can say it isn't");
            s.AddCharacter("Maybe", true);
            Check(s.SetMine("Maybe") && s.IsSure("Maybe"), "saying it's yours makes a guess sure");

            // Learning from the log's history.
            var hero = new SeenCharacter { Name = "Hero", Rewarded = true };
            var mate = new SeenCharacter { Name = "Mate", OtherPlayer = true };
            var buddy = new SeenCharacter { Name = "Buddy" };
            var alt = new SeenCharacter { Name = "Alt" };
            var both = new SeenCharacter { Name = "Both", OtherPlayer = true, Rewarded = true };
            hero.DiedNear.Add("Buddy");
            buddy.DiedNear.Add("Hero");
            s = new Settings();
            s.AddCharacter("Mine", false);
            var mine = new SeenCharacter { Name = "Mine", OtherPlayer = true };
            Check(s.Learn(new[] { hero, mate, buddy, alt, both, mine }), "learned something");
            Check(s.IsSure("Hero"), "a name with a quest reward is yours");
            Check(s.IsOther("Mate"), "a name that joined your area is another player");
            Check(s.IsOther("Buddy"), "a name that died in the same area as yours is another player");
            Check(!s.IsMine("Alt") && !s.IsOther("Alt"), "a name that only died is left until it dies again");
            Check(s.IsOther("Both") && !s.IsMine("Both"), "joined your area and got a reward: another player");
            Check(s.IsSure("Mine") && !s.IsOther("Mine"), "a name you said is yours stays yours");
            Check(!s.Learn(new[] { hero, mate, buddy, alt, both, mine }), "learning the same again changes nothing");
        }

        /// <summary>
        /// Characters created while the app runs, playing solo: from its first death on, each one's
        /// deaths are posted (held until the death ends, like every death of yours), it's never
        /// taken for another player when you switch characters, and it's saved for the next start.
        /// </summary>
        static void TestFutureWhileRunning()
        {
            using (var server = new MockDiscord())
            using (var ui = new Control())
            {
                IntPtr force = ui.Handle;
                var game = new IntPtr(4242);
                var gameRect = new Rectangle(1000, 500, 1280, 720);
                int x = gameRect.Left + 640, y = gameRect.Top + 600;
                ScreenMark view = null;  // what the pretend game shows after a click
                string log = Path.Combine(root, "future-running-client.txt");
                string cfg = Path.Combine(root, "future-running", "config.json");
                int seed = 1;
                // A loading screen: the game generates the area, then names it.
                Func<int, string, string, string> enter = (level, code, name) =>
                    D + "Generating level " + level + " area \"" + code + "\" with seed " + (seed++) + "\n" + P + "[SCENE] Set Source [" + name + "]\n";
                Func<string> town = () => enter(15, "G1_town", "Clearfell Encampment");
                Func<string, int, string> inArea = (name, level) => "fell in " + name;
                File.WriteAllText(log, town());
                var s = new Settings();
                s.WebhookUrl = server.Url + "/api/webhooks/1/tok";
                s.Characters.Add("Old_Hero");  // the character you had before (sure: it was in your list)
                s.LogPath = log;
                s.CaptureDelayMs = 50;
                var notices = new List<string>();
                int saves = 0;
                Func<Settings, Engine> make = st =>
                {
                    var e = new Engine(st, ui);
                    e.FindGameWindow = () => game;
                    OneWindow(e);  // and only that window, never a real one
                    e.IsForeground = h => h == game;
                    e.ClientRect = h => gameRect;
                    e.CaptureScreen = (region, maxWidth) =>
                    {
                        using (Bitmap screen = DeathScreenOf(gameRect.Width, gameRect.Height, view, 1, false))
                        {
                            return screen.Clone(new Rectangle(region.X - gameRect.X, region.Y - gameRect.Y, region.Width, region.Height), PixelFormat.Format24bppRgb);
                        }
                    };
                    e.DetectLog = () => null;
                    e.DeathAnimationMs = 0;
                    e.Notify += (message, error) => notices.Add(message);
                    // As the tray app does: config.json is written each time the engine changes the settings.
                    e.SettingsChanged += () =>
                    {
                        saves++;
                        st.Save(cfg);
                    };
                    e.ReadToChanged += () => Settings.SaveReadTo(cfg, st);  // and at quitting, how far the log was read
                    return e;
                };
                Engine engine = make(s);
                Engine first = engine;
                try
                {
                    engine.Start();
                    Check(Pump(() => !engine.Priming && engine.LogPath != null, 3000), "priming finished");
                    Check(File.Exists(cfg) && Settings.Load(cfg).HistoryRead == log, "the log's history was read, and that's saved");
                    Equal(0, engine.Deaths.Count, "no deaths before the app started");
                    int sent = 0;  // messages the pretend Discord should have by now

                    Action<string> feed = text =>
                    {
                        Append(log, text);
                        engine.PollNow();
                    };
                    Func<Death> last = () => engine.Deaths[engine.Deaths.Count - 1];
                    Func<string, int> told = name => notices.FindAll(m => m == "New character " + name + ": its deaths are posted from now on.").Count;
                    Action<ScreenMark> click = shows =>
                    {
                        view = shows;
                        engine.OnClick(x, y, false);
                        Check(Pump(() => !engine.Checking, 5000), "the click is checked");
                    };
                    // A death of yours just read from the log: held, its death screen watched, nothing posted.
                    Action<Death, string> held = (dd, what) =>
                    {
                        Check(engine.Armed == dd && engine.HookInstalled, what + ": its death screen is watched");
                        Check(dd.Owner == DeathOwner.Mine && !dd.Retracted && !dd.Earlier, what + ": yours");
                        Check(dd.TextHeld && !dd.PostPending && dd.MessageId == null && dd.RecapMessageId == null && !dd.RecapPending, what + ": held, not posted at the death");
                        Equal(Engine.WaitingStatus, dd.Status, what + ": status");
                        Pump(() => false, 250);
                        Equal(sent, server.Count, what + ": nothing posted at the death");
                    };
                    // The message just posted: the name, the area, and the level and class when known.
                    Action<string, string, string, string> says = (what, name, where, level) =>
                    {
                        string text = server.Last.BodyText;
                        Check(text.Contains(name + " fell"), what + ": names " + name);
                        Check(text.Contains(where), what + ": says " + where);
                        if (level != null) Check(text.Contains("Level " + level + "."), what + ": says Level " + level);
                        else Check(!text.Contains("Level "), what + ": no level, as none is known");
                    };
                    // The death ended without its Death Summary: posted now, as one text message, and its
                    // status says so (Engine.ResurrectedStatus after a resurrect click, else "Posted").
                    Action<Death, string, string, string, string, string> postedTextAs = (dd, what, name, where, level, status) =>
                    {
                        sent++;
                        Check(Pump(() => server.Count >= sent, 5000), what + ": posted once the death ended");
                        Pump(() => false, 250);  // a late duplicate would show up by now
                        Equal(sent, server.Count, what + ": one message");
                        Check(server.Last.Method == "POST" && server.Last.Shot == null, what + ": as text");
                        says(what, name, where, level);
                        Check(Pump(() => dd.Status == status, 2000), what + ": status " + dd.Status);
                        Check(engine.Armed != dd, what + ": not watched any more");
                    };
                    Action<Death, string, string, string, string> postedText = (dd, what, name, where, level) =>
                        postedTextAs(dd, what, name, where, level, "Posted");
                    // The Death Summary is opened: the death and its screenshot, as one message.
                    Action<Death, string, string, string, string> postedPicture = (dd, what, name, where, level) =>
                    {
                        click(DeathScreen.SummaryTitle);
                        sent++;
                        Check(Pump(() => server.Count >= sent, 5000), what + ": posted when the Death Summary is opened");
                        Pump(() => false, 250);  // a late duplicate would show up by now
                        Equal(sent, server.Count, what + ": one message");
                        Check(server.Last.Method == "POST" && server.Last.Shot != null, what + ": with the screenshot");
                        says(what, name, where, level);
                        Check(Pump(() => dd.Status == "Posted with the Death Summary", 2000), what + ": status " + dd.Status);
                        Check(engine.Armed == null && !engine.HookInstalled, what + ": not watched any more");
                    };

                    // 1. A character made while the app runs. Its first death: a new character of yours (a
                    // guess, as nothing else is known about it), said so, saved, and held until the death
                    // ends: then posted as text, with its class and level from the level-up line, and the area.
                    int savesBefore = saves;
                    feed(enter(1, "G1_1", "Clearfell") + P + ": Fresh_One (Mercenary) is now level 2\n" + P + ": Fresh_One has been slain.\n");
                    Death fresh = last();
                    Equal("Fresh_One", fresh.Character, "the new character's death is listed");
                    Check(s.IsMine("Fresh_One") && s.IsAutoAdded("Fresh_One") && !s.IsSure("Fresh_One") && !s.IsOther("Fresh_One"), "Fresh_One: a new character of yours, a guess");
                    Check(fresh.JustAdded && fresh.Number == 1, "its first death, the first this session");
                    Equal(1, told("Fresh_One"), "\"New character Fresh_One\" is said");
                    Equal(1, notices.Count, "and nothing else");
                    Check(saves > savesBefore && Settings.Load(cfg).IsAutoAdded("Fresh_One"), "saved at once, as a guess");
                    held(fresh, "Fresh_One's first death");
                    feed(town());
                    postedText(fresh, "Fresh_One's first death, ended by an area change", "Fresh_One", inArea("Clearfell", 1), "2 Mercenary");

                    // 1b. Another new character, its first death posted with its Death Summary screenshot.
                    feed(town() + enter(1, "G1_1", "Clearfell") + P + ": Newer_Two (Sorceress) is now level 3\n" + P + ": Newer_Two has been slain.\n");
                    Death newer = last();
                    Check(newer.Character == "Newer_Two" && newer.JustAdded && s.IsAutoAdded("Newer_Two") && !s.IsOther("Newer_Two"), "Newer_Two: a new character of yours, a guess");
                    Equal(1, told("Newer_Two"), "\"New character Newer_Two\" is said");
                    held(newer, "Newer_Two's first death");
                    click(DeathScreen.YouHaveDied);
                    Check(engine.Armed == newer && newer.TextHeld, "a click that wasn't on the Death Summary button: still held");
                    postedPicture(newer, "Newer_Two's first death, Death Summary opened", "Newer_Two", inArea("Clearfell", 1), "3 Sorceress");
                    Equal(2, notices.Count, "two notices so far, one per new character");

                    // 2. Fresh_One's later deaths: posted the same way, with no second "new character" notice.
                    int noticesBefore = notices.Count;
                    // Newer_Two's death ends with the area change on its own: already posted, so nothing more.
                    feed(town());
                    Pump(() => false, 250);
                    Equal(sent, server.Count, "Newer_Two's death isn't posted again when it ends");
                    feed(enter(3, "G1_3", "Grelwood") + P + ": Fresh_One has been slain.\n");
                    Death fresh2 = last();
                    Check(fresh2.Character == "Fresh_One" && !fresh2.JustAdded && fresh2.Number == 3, "Fresh_One's second death: not new any more, death 3 this session");
                    held(fresh2, "Fresh_One's second death");
                    click(DeathScreen.YouHaveDied);
                    Equal(sent, server.Count, "still on the death screen: nothing posted");
                    click(null);  // Resurrect at checkpoint: neither text on screen
                    postedTextAs(fresh2, "Fresh_One's second death, resurrected without the Death Summary", "Fresh_One", inArea("Grelwood", 3), "2 Mercenary", Engine.ResurrectedStatus);
                    // Again in the same area (resurrected at the checkpoint, no loading screen).
                    feed(P + ": Fresh_One has been slain.\n");
                    Death fresh3 = last();
                    Check(fresh3.Character == "Fresh_One" && !fresh3.JustAdded && fresh3.Number == 4, "Fresh_One's third death");
                    held(fresh3, "Fresh_One's third death");
                    postedPicture(fresh3, "Fresh_One's third death, Death Summary opened", "Fresh_One", inArea("Grelwood", 3), "2 Mercenary");
                    // Levels later, in another area: ended by the game restarting.
                    feed(town() + enter(4, "G1_4", "Red Vale") + P + ": Fresh_One (Mercenary) is now level 5\n" + P + ": Fresh_One has been slain.\n");
                    Death fresh4 = last();
                    Check(fresh4.Character == "Fresh_One" && !fresh4.JustAdded && fresh4.Number == 5, "Fresh_One's fourth death");
                    held(fresh4, "Fresh_One's fourth death");
                    feed("2026/12/02 18:00:00 ***** LOG FILE OPENING *****\n");
                    postedText(fresh4, "Fresh_One's fourth death, ended by the game restarting", "Fresh_One", inArea("Red Vale", 4), "5 Mercenary");
                    Equal(noticesBefore, notices.Count, "no second \"new character\" notice, nor anything else said");
                    Equal(1, told("Fresh_One"), "Fresh_One was said to be new once");
                    Check(s.IsMine("Fresh_One") && s.IsAutoAdded("Fresh_One") && !s.IsOther("Fresh_One"), "Fresh_One: still yours, still a guess");

                    // 3. A quest reward before the first death makes a new character surely yours: its first
                    // death is posted with no "new character" guess.
                    feed(town() + enter(1, "G1_1", "Clearfell") + P + ": Quester (Ranger) is now level 2\n" + P + ": Quester has received +10% to [Resistances|Cold Resistance].\n");
                    Check(s.IsSure("Quester") && !s.IsAutoAdded("Quester") && !s.IsOther("Quester"), "a quest reward: Quester is surely yours before it ever died");
                    Check(Settings.Load(cfg).IsSure("Quester"), "and that's saved");
                    feed(P + ": Quester has been slain.\n");
                    Death quester = last();
                    Check(quester.Character == "Quester" && !quester.JustAdded && quester.Number == 1, "Quester's first death: not a guess, the first death since the game started");
                    Equal(noticesBefore, notices.Count, "no \"new character\" notice for it");
                    Equal(0, told("Quester"), "not said to be new");
                    held(quester, "Quester's first death");
                    feed(town());
                    postedText(quester, "Quester's first death", "Quester", inArea("Clearfell", 1), "2 Ranger");

                    // A reward after the first death turns the guess into sure; what was posted stays posted.
                    feed(town() + enter(2, "G1_2", "Mud Burrow") + P + ": Later_Sure (Witch) is now level 4\n" + P + ": Later_Sure has been slain.\n");
                    Death later = last();
                    Check(later.Character == "Later_Sure" && later.JustAdded && s.IsAutoAdded("Later_Sure"), "Later_Sure's first death: a new character, a guess");
                    Equal(1, told("Later_Sure"), "\"New character Later_Sure\" is said");
                    held(later, "Later_Sure's first death");
                    click(null);  // resurrected at the checkpoint
                    postedTextAs(later, "Later_Sure's first death, resurrected", "Later_Sure", inArea("Mud Burrow", 2), "4 Witch", Engine.ResurrectedStatus);
                    feed(P + ": Later_Sure has received +1 [Charm] Slot.\n");
                    Check(s.IsSure("Later_Sure") && !s.IsAutoAdded("Later_Sure") && !s.IsOther("Later_Sure"), "the reward turns Later_Sure's guess into sure");
                    Check(Settings.Load(cfg).IsSure("Later_Sure") && !Settings.Load(cfg).IsAutoAdded("Later_Sure"), "and that's saved");
                    Check(later.Owner == DeathOwner.Mine && !later.Retracted && later.Status == Engine.ResurrectedStatus, "its posted death stays posted: " + later.Status);
                    feed(P + ": Later_Sure has been slain.\n");
                    Death later2 = last();
                    Check(later2.Character == "Later_Sure" && !later2.JustAdded, "Later_Sure's second death");
                    held(later2, "Later_Sure's second death");
                    postedPicture(later2, "Later_Sure's second death, Death Summary opened", "Later_Sure", inArea("Mud Burrow", 2), "4 Witch");
                    Equal(1, told("Later_Sure"), "Later_Sure was said to be new once");
                    Equal(noticesBefore + 1, notices.Count, "only Later_Sure was said to be new");
                    Equal(0, server.DeletedCount, "nothing taken back from Discord");

                    // The most common real case: a new character, still a guess, dies twice in its first
                    // area (resurrected at the checkpoint, no loading screen between). The second death is
                    // yours too, with no second notice, held and posted once.
                    noticesBefore = notices.Count;
                    feed(town() + enter(1, "G1_1", "Clearfell") + P + ": Twice_New (Monk) is now level 2\n" + P + ": Twice_New has been slain.\n");
                    Death twice = last();
                    Check(twice.Character == "Twice_New" && twice.JustAdded, "Twice_New's first death: a new character");
                    Check(s.IsMine("Twice_New") && s.IsAutoAdded("Twice_New") && !s.IsSure("Twice_New") && !s.IsOther("Twice_New"), "Twice_New: yours, a guess");
                    Equal(1, told("Twice_New"), "\"New character Twice_New\" is said");
                    Equal(noticesBefore + 1, notices.Count, "and nothing else");
                    held(twice, "Twice_New's first death");
                    click(null);  // resurrected at the checkpoint
                    postedTextAs(twice, "Twice_New's first death, resurrected", "Twice_New", inArea("Clearfell", 1), "2 Monk", Engine.ResurrectedStatus);
                    feed(P + ": Twice_New has been slain.\n");  // the same area: no loading screen
                    Death twice2 = last();
                    Check(twice2 != twice && twice2.Character == "Twice_New" && twice2.Owner == DeathOwner.Mine && !twice2.JustAdded, "Twice_New's second death in its first area: yours, not new");
                    Equal(twice.Number + 1, twice2.Number, "counted as your next death");
                    Check(s.IsMine("Twice_New") && s.IsAutoAdded("Twice_New") && !s.IsSure("Twice_New") && !s.IsOther("Twice_New"), "Twice_New: still yours, still a guess");
                    Equal(1, told("Twice_New"), "no second \"new character\" notice");
                    Equal(noticesBefore + 1, notices.Count, "nor anything else said");
                    held(twice2, "Twice_New's second death");
                    postedPicture(twice2, "Twice_New's second death, Death Summary opened", "Twice_New", inArea("Clearfell", 1), "2 Monk");
                    Check(twice.Owner == DeathOwner.Mine && !twice.Retracted && twice.Status == Engine.ResurrectedStatus, "its first death stays posted: " + twice.Status);
                    Equal(0, server.DeletedCount, "nothing taken back from Discord");

                    // 4. Switching between the character you had and the new ones, with the loading screen
                    // the game requires between them: all posted, none taken for another player.
                    noticesBefore = notices.Count;
                    feed(town() + enter(60, "MapDecay", "Decay") + P + ": Old_Hero (Warrior) is now level 61\n" + P + ": Old_Hero has been slain.\n");
                    Death old1 = last();
                    Check(old1.Character == "Old_Hero" && !old1.JustAdded && s.IsSure("Old_Hero"), "Old_Hero's death: the character you had");
                    held(old1, "Old_Hero's death");
                    feed(enter(60, "HideoutFelled", "Felled Hideout"));
                    postedText(old1, "Old_Hero's death", "Old_Hero", inArea("Decay", 60), "61 Warrior");
                    // Old_Hero dies, and with its death screen up you log out and play a new character: its
                    // first loading screen ends Old_Hero's death, and the new one's death is its own.
                    feed(enter(60, "MapDecay", "Decay") + P + ": Old_Hero has been slain.\n");
                    Death old2 = last();
                    held(old2, "Old_Hero's death just before the switch");
                    feed(enter(1, "G1_1", "Clearfell"));
                    postedText(old2, "Old_Hero's death, ended by the new character's loading screen", "Old_Hero", inArea("Decay", 60), "61 Warrior");
                    feed(P + ": Switch_New has been slain.\n");
                    Death sw = last();
                    Check(sw.Character == "Switch_New" && sw.Owner == DeathOwner.Mine && sw.JustAdded, "the new character dies right after Old_Hero died in the area before: yours, not unsure");
                    Check(s.IsMine("Switch_New") && s.IsAutoAdded("Switch_New") && !s.IsOther("Switch_New"), "Switch_New: a new character of yours, a guess");
                    Equal(1, told("Switch_New"), "\"New character Switch_New\" is said");
                    held(sw, "Switch_New's first death");
                    // And back: Old_Hero logs in (a loading screen) with Switch_New's death screen up, and dies.
                    feed(enter(60, "MapDecay", "Decay"));
                    postedText(sw, "Switch_New's death, ended by Old_Hero's loading screen", "Switch_New", inArea("Clearfell", 1), null);
                    feed(P + ": Old_Hero has been slain.\n");
                    Death old3 = last();
                    held(old3, "Old_Hero's death right after the switch back");
                    Check(s.IsMine("Switch_New") && s.IsAutoAdded("Switch_New") && !s.IsOther("Switch_New"), "Switch_New, which died in the area before, isn't taken for another player");
                    Check(sw.Owner == DeathOwner.Mine && !sw.Retracted && sw.Status == "Posted", "and its death stays posted: " + sw.Status);
                    // Switching through a game restart: Fresh_One plays after the game is started again.
                    feed("2026/12/02 18:30:00 ***** LOG FILE OPENING *****\n");
                    postedText(old3, "Old_Hero's death, ended by the game restarting", "Old_Hero", inArea("Decay", 60), "61 Warrior");
                    feed(town() + enter(3, "G1_3", "Grelwood") + P + ": Fresh_One has been slain.\n");
                    Death fresh5 = last();
                    Check(fresh5.Character == "Fresh_One" && !fresh5.JustAdded && fresh5.Number == 1, "Fresh_One's death after the restart: the first this session");
                    held(fresh5, "Fresh_One's death after switching back");
                    feed(town());
                    postedText(fresh5, "Fresh_One's death after switching back", "Fresh_One", inArea("Grelwood", 3), "5 Mercenary");
                    Equal(noticesBefore + 1, notices.Count, "only Switch_New was said to be new");
                    Check(s.IsSure("Old_Hero") && s.IsAutoAdded("Fresh_One") && s.IsAutoAdded("Newer_Two") && s.IsAutoAdded("Switch_New") && s.IsSure("Quester") && s.IsSure("Later_Sure"), "everyone is still yours, as sure or as a guess");
                    Equal(0, s.OtherPlayers.Count, "no other players");
                    Equal(0, server.DeletedCount, "nothing taken back from Discord");

                    // 4b. A new character whose name contains the one you had (Old_Hero_II after Old_Hero):
                    // a separate new character of yours (a guess, said once, posted once), and Old_Hero is
                    // untouched.
                    noticesBefore = notices.Count;
                    int charsBeforeHeir = s.Characters.Count, autoBeforeHeir = s.AutoAdded.Count;
                    feed(town() + enter(60, "MapDecay", "Decay") + P + ": Old_Hero has been slain.\n");
                    Death oldBeforeHeir = last();
                    held(oldBeforeHeir, "Old_Hero's death before Old_Hero_II is made");
                    feed(enter(1, "G1_1", "Clearfell"));  // you log out and play Old_Hero_II: its first loading screen
                    postedText(oldBeforeHeir, "Old_Hero's death, ended by Old_Hero_II's loading screen", "Old_Hero", inArea("Decay", 60), "61 Warrior");
                    feed(P + ": Old_Hero_II (Warrior) is now level 2\n" + P + ": Old_Hero_II has been slain.\n");
                    Death heir = last();
                    Check(heir.Character == "Old_Hero_II" && heir.Owner == DeathOwner.Mine && heir.JustAdded, "Old_Hero_II's first death: under its own name, a new character");
                    Check(s.IsMine("Old_Hero_II") && s.IsAutoAdded("Old_Hero_II") && !s.IsSure("Old_Hero_II") && !s.IsOther("Old_Hero_II"), "Old_Hero_II: yours, a guess");
                    Equal(1, told("Old_Hero_II"), "\"New character Old_Hero_II\" is said");
                    Equal(noticesBefore + 1, notices.Count, "and nothing else");
                    Equal(charsBeforeHeir + 1, s.Characters.Count, "one more character");
                    Equal(autoBeforeHeir + 1, s.AutoAdded.Count, "one more guess");
                    held(heir, "Old_Hero_II's first death");
                    feed(town());
                    postedText(heir, "Old_Hero_II's first death, ended by an area change", "Old_Hero_II", inArea("Clearfell", 1), "2 Warrior");
                    // Old_Hero is untouched: still surely yours, its deaths its own, at its own level.
                    Check(s.IsSure("Old_Hero") && !s.IsAutoAdded("Old_Hero") && !s.IsOther("Old_Hero"), "Old_Hero: still surely yours");
                    feed(enter(60, "MapDecay", "Decay") + P + ": Old_Hero has been slain.\n");
                    Death oldAfterHeir = last();
                    Check(oldAfterHeir.Character == "Old_Hero" && !oldAfterHeir.JustAdded, "Old_Hero's death after Old_Hero_II's: Old_Hero's, not new");
                    held(oldAfterHeir, "Old_Hero's death after Old_Hero_II's");
                    postedPicture(oldAfterHeir, "Old_Hero's death after Old_Hero_II's, Death Summary opened", "Old_Hero", inArea("Decay", 60), "61 Warrior");
                    Check(!server.Last.BodyText.Contains("Old_Hero_II"), "and doesn't name Old_Hero_II");
                    Check(s.IsSure("Old_Hero") && !s.IsAutoAdded("Old_Hero") && s.IsAutoAdded("Old_Hero_II") && !s.IsSure("Old_Hero_II"), "two characters: Old_Hero sure, Old_Hero_II a guess");
                    Equal(1, told("Old_Hero_II"), "Old_Hero_II was said to be new once");
                    Equal(0, told("Old_Hero"), "Old_Hero was never said to be new");
                    Equal(noticesBefore + 1, notices.Count, "nothing more said");
                    Equal(charsBeforeHeir + 1, s.Characters.Count, "still one more character");
                    Equal(0, s.OtherPlayers.Count, "no other players");
                    Equal(0, server.DeletedCount, "nothing taken back from Discord");

                    // 6. Many new characters over time, each in its own area: all posted, the list grows.
                    int charsBefore = s.Characters.Count, autoBefore = s.AutoAdded.Count;
                    noticesBefore = notices.Count;
                    string[] areas = { "Vastiri Outskirts", "Traitors Passage", "Halani Gates", "Keth", "Valley of the Titans" };
                    var rookies = new List<Death>();
                    for (int i = 1; i <= 5; i++)
                    {
                        string rookie = "Rookie_" + i;
                        string where = inArea(areas[i - 1], 20 + i);
                        string level = (10 + i) + " Monk";
                        feed(town() + enter(20 + i, "G2_" + i, areas[i - 1]) + P + ": " + rookie + " (Monk) is now level " + (10 + i) + "\n" + P + ": " + rookie + " has been slain.\n");
                        Death rk = last();
                        rookies.Add(rk);
                        Check(rk.Character == rookie && rk.JustAdded && s.IsAutoAdded(rookie) && !s.IsOther(rookie), rookie + ": a new character of yours, a guess");
                        Equal(1, told(rookie), "\"New character " + rookie + "\" is said");
                        Equal(charsBefore + i, s.Characters.Count, "the list grows with " + rookie);
                        held(rk, rookie + "'s first death");
                        if (i % 2 == 0) postedPicture(rk, rookie + "'s first death, Death Summary opened", rookie, where, level);
                        else
                        {
                            feed(town());
                            postedText(rk, rookie + "'s first death, ended by an area change", rookie, where, level);
                        }
                    }
                    Equal(noticesBefore + 5, notices.Count, "five notices, one per new character");
                    Equal(charsBefore + 5, s.Characters.Count, "five more characters");
                    Equal(autoBefore + 5, s.AutoAdded.Count, "all five are guesses");
                    Equal(0, s.OtherPlayers.Count, "still no other players");
                    Check(rookies.TrueForAll(r => r.Owner == DeathOwner.Mine && !r.Retracted), "all five deaths are yours");
                    // Nothing else breaks: the characters from before are still posted, the new ones kept.
                    feed(town() + enter(60, "MapDecay", "Decay") + P + ": Old_Hero has been slain.\n");
                    Death old4 = last();
                    held(old4, "Old_Hero's death after the five new characters");
                    feed(enter(60, "HideoutFelled", "Felled Hideout"));
                    postedText(old4, "Old_Hero's death after the five new characters", "Old_Hero", inArea("Decay", 60), "61 Warrior");
                    feed(town() + enter(4, "G1_4", "Red Vale") + P + ": Newer_Two has been slain.\n");
                    Death newer2 = last();
                    held(newer2, "Newer_Two's second death");
                    feed(town());
                    postedText(newer2, "Newer_Two's second death", "Newer_Two", inArea("Red Vale", 4), "3 Sorceress");
                    Check(rookies.TrueForAll(r => s.IsAutoAdded(r.Character)), "the new characters are kept");
                    Equal(noticesBefore + 5, notices.Count, "nothing more said");
                    Equal(0, server.DeletedCount, "nothing taken back from Discord");
                    Check(engine.LastError == null, "no problem shown: " + engine.LastError);
                    Equal("Watching for deaths", engine.Headline, "headline");
                    Check(engine.Deaths.TrueForAll(r => r.Owner == DeathOwner.Mine && !r.Retracted && !r.Earlier), "every death listed is yours");

                    // 5. Saved: config.json, written on the engine's SettingsChanged as the tray app does, has
                    // the new characters as they are (guesses, sure ones), and a new Engine on the same log
                    // (the app started again) keeps them.
                    Settings saved = Settings.Load(cfg);
                    Equal(string.Join(",", s.Characters.ToArray()), string.Join(",", saved.Characters.ToArray()), "saved: your characters");
                    Equal(string.Join(",", s.AutoAdded.ToArray()), string.Join(",", saved.AutoAdded.ToArray()), "saved: which ones are guesses");
                    Equal(13, saved.Characters.Count, "saved: Old_Hero and the 12 new characters");
                    Equal(10, saved.AutoAdded.Count, "saved: 10 of them guesses");
                    Equal(0, saved.OtherPlayers.Count, "saved: no other players");
                    Equal(log, saved.HistoryRead, "saved: the log's history was read");
                    Check(saved.IsSure("Old_Hero") && saved.IsSure("Quester") && saved.IsSure("Later_Sure"), "saved: the sure ones are sure");
                    Check(saved.IsAutoAdded("Fresh_One") && saved.IsAutoAdded("Newer_Two") && saved.IsAutoAdded("Switch_New") && saved.IsAutoAdded("Twice_New") && saved.IsAutoAdded("Old_Hero_II") && saved.IsAutoAdded("Rookie_1") && saved.IsAutoAdded("Rookie_5"), "saved: the guesses are guesses");
                    string savedMine = string.Join(",", saved.Characters.ToArray()), savedAuto = string.Join(",", saved.AutoAdded.ToArray());
                    engine.Dispose();  // quitting
                    Pump(() => false, 100);
                    Equal(sent, server.Count, "quitting posts nothing");
                    int savesAtStart = saves;
                    Settings s2 = Settings.Load(cfg);
                    engine = make(s2);
                    engine.Start();
                    Check(Pump(() => !engine.Priming && engine.LogPath != null, 3000), "the app started again: primed");
                    Equal(savesAtStart, saves, "reading the same log again changes nothing to save");
                    Equal(savedMine, string.Join(",", s2.Characters.ToArray()), "after the restart: the same characters");
                    Equal(savedAuto, string.Join(",", s2.AutoAdded.ToArray()), "after the restart: the same guesses");
                    Equal(0, s2.OtherPlayers.Count, "after the restart: no other players");
                    Equal(Engine.EarlierShown, engine.Deaths.Count, "the last deaths are listed");
                    Check(engine.Deaths.TrueForAll(r => r.Earlier && r.Owner == DeathOwner.Mine && r.Status == "Before the app started"), "as yours, from before the app started");
                    Pump(() => false, 250);
                    Equal(sent, server.Count, "and not posted");
                    noticesBefore = notices.Count;
                    // The guess dies again: known, posted, no notice.
                    feed(town() + enter(3, "G1_3", "Grelwood") + P + ": Fresh_One has been slain.\n");
                    Death again = last();
                    Check(again.Character == "Fresh_One" && !again.JustAdded && !again.Earlier, "Fresh_One dies after the restart: known, not new");
                    held(again, "Fresh_One's death after the restart");
                    feed(town());
                    postedText(again, "Fresh_One's death after the restart", "Fresh_One", inArea("Grelwood", 3), "5 Mercenary");
                    Check(s2.IsMine("Fresh_One") && s2.IsAutoAdded("Fresh_One"), "still yours, still a guess");
                    // The one made sure by a reward: still sure.
                    feed(town() + enter(2, "G1_2", "Mud Burrow") + P + ": Later_Sure has been slain.\n");
                    Death later3 = last();
                    Check(later3.Character == "Later_Sure" && !later3.JustAdded, "Later_Sure dies after the restart: known");
                    held(later3, "Later_Sure's death after the restart");
                    postedPicture(later3, "Later_Sure's death after the restart, Death Summary opened", "Later_Sure", inArea("Mud Burrow", 2), "4 Witch");
                    Check(s2.IsSure("Later_Sure"), "still sure");
                    Equal(noticesBefore, notices.Count, "no notice for characters known from before the restart");
                    Equal(1, told("Fresh_One"), "Fresh_One was said to be new once, over both runs");
                    // A character made after the restart: new, as before.
                    feed(town() + enter(5, "G1_5", "Ogham Farmlands") + P + ": Brand_New (Huntress) is now level 6\n" + P + ": Brand_New has been slain.\n");
                    Death brand = last();
                    Check(brand.Character == "Brand_New" && brand.JustAdded && s2.IsAutoAdded("Brand_New") && !s2.IsOther("Brand_New"), "Brand_New: a new character of yours, a guess");
                    Equal(1, told("Brand_New"), "\"New character Brand_New\" is said");
                    Check(Settings.Load(cfg).IsAutoAdded("Brand_New"), "and saved");
                    held(brand, "Brand_New's first death");
                    // Quitting while Brand_New's first death is still held: it's posted as text before
                    // quitting finishes, once, and Brand_New stays saved as a guess of yours.
                    int savesAtQuit = saves;
                    server.DelayMs = 600;  // Discord is slow to answer
                    engine.Dispose();  // quitting
                    server.DelayMs = 0;
                    Check(brand.MessageId != null, "quitting: Discord's answer is waited for");
                    sent++;
                    Equal(sent, server.Count, "quitting: Brand_New's held death is sent before quitting finishes");
                    Check(server.Last.Method == "POST" && server.Last.Shot == null, "Brand_New's first death, quitting: as text");
                    says("Brand_New's first death, quitting", "Brand_New", inArea("Ogham Farmlands", 5), "6 Huntress");
                    Check(engine.Armed == null && !engine.HookInstalled, "Brand_New's first death, quitting: not watched any more");
                    Check(Pump(() => brand.Status == "Posted", 2000), "Brand_New's first death, quitting: status " + brand.Status);
                    Pump(() => false, 250);
                    Equal(sent, server.Count, "Brand_New's first death, quitting: one message");
                    Equal(savesAtQuit, saves, "quitting changes nothing to save");
                    Settings afterQuit = Settings.Load(cfg);
                    Check(afterQuit.IsMine("Brand_New") && afterQuit.IsAutoAdded("Brand_New") && !afterQuit.IsSure("Brand_New") && !afterQuit.IsOther("Brand_New"), "saved after quitting: Brand_New is a guess of yours");
                    Equal(string.Join(",", s2.Characters.ToArray()), string.Join(",", afterQuit.Characters.ToArray()), "saved after quitting: your characters");
                    Equal(string.Join(",", s2.AutoAdded.ToArray()), string.Join(",", afterQuit.AutoAdded.ToArray()), "saved after quitting: which ones are guesses");
                    Equal(14, afterQuit.Characters.Count, "saved after quitting: 14 characters now");
                    Equal(11, afterQuit.AutoAdded.Count, "saved after quitting: 11 of them guesses");
                    Equal(0, afterQuit.OtherPlayers.Count, "saved after quitting: no other players");
                    Equal(14, s2.Characters.Count, "14 characters now");
                    Equal(0, s2.OtherPlayers.Count, "no other players");
                    Equal(0, server.DeletedCount, "nothing taken back from Discord");
                }
                finally
                {
                    first.Dispose();
                    engine.Dispose();
                }
            }
        }

        /// <summary>
        /// Characters made while the app wasn't running (or after the game restarted, or in another
        /// install's log): each is recognised, and its deaths after the start are posted once the
        /// death ends. There's no game window here, so no click can count: a loading screen in the
        /// log ends each death. config.json is only written when the engine says the settings
        /// changed (as in the app), and each start reads it back.
        /// </summary>
        static void TestFutureAcrossRestarts()
        {
            using (var server = new MockDiscord())
            using (var ui = new Control())
            {
                IntPtr force = ui.Handle;
                string dir = Path.Combine(root, "future-restarts");
                Directory.CreateDirectory(dir);
                string cfg = Path.Combine(dir, "config.json");
                string webhook = server.Url + "/api/webhooks/7/future";
                var notes = new List<string>();
                int seed = 0;
                // As the setup leaves it. historyRead: as an earlier version left it, having read the
                // log's history (without saying how far).
                Func<string, bool, Settings> install = (path, historyRead) =>
                {
                    var st = new Settings();
                    st.WebhookUrl = webhook;
                    st.Characters.Add("Hero");
                    st.LogPath = path;
                    if (historyRead) st.HistoryRead = path;
                    st.Save(cfg);
                    return Settings.Load(cfg);
                };
                // Starting again: the settings as the app last saved them.
                Func<Settings> load = () => Settings.Load(cfg);
                Func<Settings, Func<string>, Engine> startApp = (st, detect) =>
                {
                    if (detect == null) detect = () => null;
                    var e = new Engine(st, ui);
                    e.FindGameWindow = () => IntPtr.Zero;  // no game window: no real click can count
                    OneWindow(e);  // nor any real one
                    e.DetectLog = detect;
                    e.DeathAnimationMs = 0;
                    e.Notify += (m, error) => notes.Add(m);
                    e.SettingsChanged += () => st.Save(cfg);  // as the app does
                    e.ReadToChanged += () => Settings.SaveReadTo(cfg, st);  // and at quitting
                    e.Start();
                    return e;
                };
                // The Settings tab's Save: the settings are saved, then applied.
                Action<Engine, Settings> userSaves = (e, st) =>
                {
                    st.Save(cfg);
                    e.ApplySettings(st);
                };
                Func<Engine, bool> primed = e => Pump(() => !e.Priming && e.LogPath != null, 10000);
                Func<Engine, Death> lastDeath = e => e.Deaths.Count > 0 ? e.Deaths[e.Deaths.Count - 1] : null;
                Func<Death, string> status = d => d == null ? "(no death)" : d.Status;
                Action quiet = () => Pump(() => false, 300);
                Func<string, string> newChar = n => "New character " + n + ": its deaths are posted from now on.";
                Action<string[], string> notesAre = (expected, what) => Equal(string.Join(" | ", expected), string.Join(" | ", notes.ToArray()), what);
                Func<int, string> sentText = i =>
                {
                    List<MockDiscord.Req> all = server.All;
                    return i >= 0 && i < all.Count ? all[i].BodyText : "";
                };
                // How many times the app log says the game log's history was read since a mark.
                Func<string> mark = AppLogMark;
                Func<string, int> historyReads = HistoryReadsSince;
                Func<string, string> opening = when => when + " ***** LOG FILE OPENING *****\n";
                Func<int, string, string> area = (lvl, code) => D + "Generating level " + lvl + " area \"" + code + "\" with seed " + (++seed) + "\n";
                Func<string, string> line = text => P + ": " + text + "\n";
                // More log than is read at each start (Engine.PrimeBytes), with nothing in it about anyone.
                Func<string> filler = () =>
                {
                    var f = new StringBuilder();
                    string junk = D + "[STREAMLINE] frame pacing sample, nothing about any character\n";
                    while (f.Length < Engine.PrimeBytes + 100000) f.Append(junk);
                    return f.ToString();
                };

                // 1. Made while the app was off, and died then: that death is listed, never posted.
                // Its first death after the start makes it a new character, posted once the death ends.
                {
                    string log = Path.Combine(dir, "s1-client.txt");
                    File.WriteAllText(log, opening("2026/12/01 20:00:00") + area(40, "G2_1") + line("Hero (Mercenary) is now level 40") + line("Hero has received +1 [Charm] Slot."));
                    Settings s = install(log, false);
                    string m = mark();
                    Engine e = startApp(s, null);
                    try
                    {
                        Check(primed(e), "1: an earlier run follows the log");
                        Equal(log, load().HistoryRead, "1: it read the log's history, and saved that at once");
                    }
                    finally
                    {
                        e.Dispose();
                    }
                    s = load();
                    Equal(log, s.HistoryRead, "1: the earlier run read the log's history");
                    Equal(1, historyReads(m), "1: once");
                    Equal(new FileInfo(log).Length, s.HistoryReadTo, "1: and saved how far it read the log");
                    // The app is off: the game starts again, a new character is made, and dies.
                    Append(log, opening("2026/12/02 16:39:41") + area(1, "G1_1") + line("Fresh_One (Witch) is now level 2") + line("Fresh_One has been slain."));
                    notes.Clear();
                    int n0 = server.Count;
                    e = startApp(s, null);
                    try
                    {
                        Check(primed(e), "1: primed");
                        List<Death> earlier = e.Deaths.FindAll(x => x.Character == "Fresh_One");
                        Check(earlier.Count == 1 && earlier[0].Earlier && earlier[0].Status == "Before the app started",
                            "1: its death before the start is listed as before the app started: " + earlier.Count + " " + (earlier.Count > 0 ? earlier[0].Status : ""));
                        Check(!s.IsMine("Fresh_One") && !s.IsOther("Fresh_One"), "1: a name that only died before the start is left for later");
                        Equal(1, e.SessionDeaths, "1: that death counts in this game session");
                        quiet();
                        Equal(n0, server.Count, "1: nothing posted at the start");
                        notesAre(new string[0], "1: no notice at the start");
                        // It dies again in the same area (back at the checkpoint: no loading screen).
                        Append(log, line("Fresh_One has been slain."));
                        e.PollNow();
                        Death d = lastDeath(e);
                        // (Not JustAdded: as with the app running, it's its second death seen in this area.)
                        Check(d != null && d.Character == "Fresh_One" && !d.Earlier && d.Owner == DeathOwner.Mine && !d.JustAdded, "1: its first death after the start is yours");
                        Check(s.IsMine("Fresh_One") && s.IsAutoAdded("Fresh_One") && !s.IsOther("Fresh_One"), "1: added as a new character");
                        notesAre(new[] { newChar("Fresh_One") }, "1: the new character is announced");
                        Check(load().IsAutoAdded("Fresh_One"), "1: and saved at once");
                        Equal(2, d != null ? d.Number : -1, "1: death 2 of this game session");
                        Check(d != null && e.Armed == d && d.Status == Engine.WaitingStatus, "1: held while its death screen is watched: " + status(d));
                        quiet();
                        Equal(n0, server.Count, "1: not posted before the death ends");
                        Append(log, area(1, "G1_1"));
                        e.PollNow();
                        Check(Pump(() => server.Count == n0 + 1, 5000), "1: posted once the death ends (a loading screen)");
                        quiet();
                        Equal(n0 + 1, server.Count, "1: one message");
                        Check(sentText(n0).Contains("Fresh_One fell in") && sentText(n0).Contains("Level 2 Witch"), "1: Fresh_One's death, with its level from before the start");
                        Check(d != null && Pump(() => d.Status == "Posted", 2000), "1: status: " + status(d));
                    }
                    finally
                    {
                        e.Dispose();
                    }
                    // Started once more: still yours, posted without another notice.
                    s = load();
                    Check(s.IsMine("Fresh_One") && s.IsAutoAdded("Fresh_One") && !s.IsOther("Fresh_One"), "1: still one of your characters after the next restart");
                    notes.Clear();
                    e = startApp(s, null);
                    try
                    {
                        Check(primed(e), "1: primed again");
                        Append(log, line("Fresh_One has been slain.") + area(2, "G1_2"));
                        e.PollNow();
                        Check(Pump(() => server.Count == n0 + 2, 5000), "1: its next death is posted");
                        quiet();
                        Equal(n0 + 2, server.Count, "1: once");
                        Check(sentText(n0 + 1).Contains("Fresh_One fell in"), "1: Fresh_One's death");
                        notesAre(new string[0], "1: no new-character notice the second time");
                    }
                    finally
                    {
                        e.Dispose();
                    }
                }

                // 3. The history was read by an earlier run. A character made afterwards, only in the
                // newer part of the log, is still recognised at its first death after the start. 3b:
                // what was written while the app was off further back than the end read at the start
                // (more than Engine.PrimeBytes before the end of the log) is learned too.
                {
                    string log = Path.Combine(dir, "s3-client.txt");
                    File.WriteAllText(log, opening("2026/12/01 08:00:00") + area(40, "G2_1") + line("Hero (Mercenary) is now level 40") + line("Old_Pal has joined the area."));
                    Settings s = install(log, false);
                    Engine e = startApp(s, null);
                    try
                    {
                        Check(primed(e), "3: an earlier run follows the log");
                    }
                    finally
                    {
                        e.Dispose();
                    }
                    s = load();
                    Equal(log, s.HistoryRead, "3: the earlier run read the log's history");
                    Check(s.IsOther("Old_Pal"), "3: and learned from it");
                    Equal(new FileInfo(log).Length, s.HistoryReadTo, "3: and saved how far it read the log");
                    // The app is off: right away Gap_Friend joins the area (the line just after the end
                    // read). Then a long session: Gap_Char is made and gets a quest reward; more than
                    // 4 MB of log later, Later_Char is made, levels up and dies.
                    Append(log, line("Gap_Friend has joined the area.")
                        + opening("2026/12/01 10:00:00") + area(1, "G1_1") + line("Gap_Char (Druid) is now level 2") + line("Gap_Char has received +1 [Charm] Slot.")
                        + filler()
                        + opening("2026/12/02 16:39:41") + area(2, "G1_2") + line("Later_Char (Ranger) is now level 4") + line("Later_Char has been slain.") + area(3, "G1_3"));
                    notes.Clear();
                    int n0 = server.Count;
                    string m = mark();
                    e = startApp(s, null);
                    try
                    {
                        Check(primed(e), "3: primed");
                        Equal(0, historyReads(m), "3: the log's history isn't read again");
                        Check(s.IsSure("Gap_Char"), "3b: a quest reward since the last run, more than " + Engine.PrimeBytes + " bytes before the end of the log, makes Gap_Char surely yours (it's "
                            + (s.IsOther("Gap_Char") ? "another player" : s.IsMine("Gap_Char") ? "a guess" : "unknown") + ")");
                        Check(s.IsOther("Gap_Friend") && !s.IsMine("Gap_Friend"), "3b: a name that joined your area since the last run, as far back: another player");
                        Settings saved = load();
                        Check(saved.IsSure("Gap_Char") && saved.IsOther("Gap_Friend"), "3b: and that's saved at once");
                        List<Death> earlier = e.Deaths.FindAll(x => x.Character == "Later_Char");
                        Check(earlier.Count == 1 && earlier[0].Earlier && earlier[0].Status == "Before the app started",
                            "3: its death before the start is listed as before the app started: " + earlier.Count + " " + (earlier.Count > 0 ? earlier[0].Status : ""));
                        Check(!s.IsMine("Later_Char") && !s.IsOther("Later_Char"), "3: a name that only died before the start is left for later");
                        quiet();
                        Equal(n0, server.Count, "3: nothing posted at the start");
                        notesAre(new string[0], "3: no notice at the start");
                        Append(log, line("Later_Char has been slain."));
                        e.PollNow();
                        Death d = lastDeath(e);
                        Check(d != null && d.Character == "Later_Char" && !d.Earlier && d.Owner == DeathOwner.Mine && d.JustAdded, "3: its first death after the start is yours");
                        Check(s.IsMine("Later_Char") && s.IsAutoAdded("Later_Char"), "3: added as a new character");
                        notesAre(new[] { newChar("Later_Char") }, "3: the new character is announced");
                        Check(d != null && e.Armed == d && d.Status == Engine.WaitingStatus, "3: held while its death screen is watched: " + status(d));
                        quiet();
                        Equal(n0, server.Count, "3: not posted before the death ends");
                        Append(log, area(3, "G1_3"));
                        e.PollNow();
                        Check(Pump(() => server.Count == n0 + 1, 5000), "3: posted once the death ends");
                        quiet();
                        Equal(n0 + 1, server.Count, "3: one message");
                        Check(sentText(n0).Contains("Later_Char fell in") && sentText(n0).Contains("Level 4 Ranger"), "3: Later_Char's death");

                        // 3b. Gap_Char is surely yours. So when a name never seen dies in its area and
                        // then Gap_Char does, that name is a party member, and only Gap_Char's death is posted.
                        notes.Clear();
                        int n1 = server.Count;
                        Append(log, area(5, "G1_5") + line("Gap_Mate has been slain.") + line("Gap_Char has been slain.") + area(5, "G1_5"));
                        e.PollNow();
                        Check(Pump(() => server.Count >= n1 + 1, 5000), "3b: a death is posted");
                        quiet();
                        List<MockDiscord.Req> sent = server.All.GetRange(n1, server.Count - n1);
                        Check(sent.Exists(r => r.BodyText.Contains("Gap_Char fell in")), "3b: Gap_Char's death is posted");
                        Equal(n1 + 1, server.Count, "3b: only Gap_Char's death is posted, not that of the party member who died in its area before it");
                        Check(!sent.Exists(r => r.BodyText.Contains("Gap_Mate")), "3b: Gap_Mate's death isn't posted");
                        Check(s.IsOther("Gap_Mate") && !s.IsMine("Gap_Mate"), "3b: Gap_Mate is another player");
                        notesAre(new[] { newChar("Gap_Mate") }, "3b: Gap_Char isn't announced as a new character (only Gap_Mate is, before Gap_Char dies)");

                        // 3b, the other order: Gap_Char dies, then a name never seen in its area: that's
                        // a party member at once (not added, not announced, not posted).
                        notes.Clear();
                        int n2 = server.Count;
                        Append(log, area(6, "G1_6") + line("Gap_Char has been slain.") + line("Gap_Stranger has been slain."));
                        e.PollNow();
                        Death gap = e.Deaths.FindLast(x => x.Character == "Gap_Char");
                        Death stranger = lastDeath(e);
                        Check(gap != null && gap.Owner == DeathOwner.Mine && !gap.JustAdded && e.Armed == gap && gap.Status == Engine.WaitingStatus, "3b: Gap_Char's death is yours, held: " + status(gap));
                        Check(stranger != null && stranger.Character == "Gap_Stranger" && stranger.Owner == DeathOwner.OtherPlayer && stranger.Status == "Other player, not posted",
                            "3b: a name never seen that dies in Gap_Char's area after it is another player's death: " + status(stranger));
                        Check(s.IsOther("Gap_Stranger") && !s.IsMine("Gap_Stranger"), "3b: and remembered as another player");
                        notesAre(new string[0], "3b: nobody is announced as a new character");
                        Append(log, area(6, "G1_6"));
                        e.PollNow();
                        Check(Pump(() => server.Count == n2 + 1, 5000), "3b: Gap_Char's death is posted once it ends");
                        quiet();
                        Equal(n2 + 1, server.Count, "3b: only Gap_Char's");
                        Check(sentText(n2).Contains("Gap_Char fell in"), "3b: Gap_Char's death");
                    }
                    finally
                    {
                        e.Dispose();
                    }
                    Equal(new FileInfo(log).Length, load().HistoryReadTo, "3: on quitting, how far the log was read is saved");
                }

                // 4. The game restarts while the app runs, and a character made after that plays.
                {
                    string log = Path.Combine(dir, "s4-client.txt");
                    File.WriteAllText(log, opening("2026/12/02 16:00:00") + area(40, "G2_1") + line("Hero (Mercenary) is now level 40"));
                    Settings s = install(log, false);
                    notes.Clear();
                    int n0 = server.Count;
                    Engine e = startApp(s, null);
                    try
                    {
                        Check(primed(e), "4: primed");
                        Append(log, line("Hero has been slain."));
                        e.PollNow();
                        Death hero = lastDeath(e);
                        Check(hero != null && hero.Character == "Hero" && e.Armed == hero && hero.Status == Engine.WaitingStatus, "4: Hero's death is held: " + status(hero));
                        // The game is restarted on the death screen: that ends the death.
                        Append(log, opening("2026/12/02 17:00:00"));
                        e.PollNow();
                        Check(Pump(() => server.Count == n0 + 1, 5000), "4: the game restart ends Hero's death: posted");
                        Check(sentText(n0).Contains("Hero fell in"), "4: Hero's death");
                        Equal(0, e.SessionDeaths, "4: the session count starts over with the game");
                        Append(log, area(1, "G1_1") + line("Restart_Char (Sorceress) is now level 2") + line("Restart_Char has been slain."));
                        e.PollNow();
                        Death d = lastDeath(e);
                        Check(d != null && d.Character == "Restart_Char" && d.Owner == DeathOwner.Mine && d.JustAdded, "4: the new character's death is yours");
                        Equal(1, d != null ? d.Number : -1, "4: death 1 of the new game session");
                        Check(s.IsMine("Restart_Char") && s.IsAutoAdded("Restart_Char"), "4: added as a new character");
                        notesAre(new[] { newChar("Restart_Char") }, "4: the new character is announced");
                        Check(d != null && e.Armed == d && d.Status == Engine.WaitingStatus, "4: held while its death screen is watched: " + status(d));
                        quiet();
                        Equal(n0 + 1, server.Count, "4: not posted before the death ends");
                        Append(log, area(1, "G1_1"));
                        e.PollNow();
                        Check(Pump(() => server.Count == n0 + 2, 5000), "4: posted once the death ends");
                        quiet();
                        Equal(n0 + 2, server.Count, "4: one message for it");
                        Check(sentText(n0 + 1).Contains("Restart_Char fell in") && sentText(n0 + 1).Contains("Level 2 Sorceress"), "4: Restart_Char's death");
                        Check(d != null && Pump(() => d.Status == "Posted", 2000), "4: status: " + status(d));
                        Check(load().IsMine("Restart_Char"), "4: saved as one of your characters");
                    }
                    finally
                    {
                        e.Dispose();
                    }
                }

                // 7. The app starts in the middle of an area where one of your characters died just
                // before: a name never seen that dies there next is someone else (as it is when the
                // app runs all along), not a new character of yours.
                {
                    string log = Path.Combine(dir, "s7-client.txt");
                    File.WriteAllText(log, opening("2026/12/02 16:39:41") + area(30, "G2_3") + line("Hero (Mercenary) is now level 30") + line("Hero has been slain."));
                    Settings s = install(log, true);
                    notes.Clear();
                    int n0 = server.Count;
                    Engine e = startApp(s, null);
                    try
                    {
                        Check(primed(e), "7: primed");
                        Death hero = lastDeath(e);
                        Check(hero != null && hero.Character == "Hero" && hero.Earlier && hero.Status == "Before the app started", "7: Hero's death just before the start is listed as before");
                        // Hero is back at the checkpoint (no loading screen); a party member who was in
                        // the area already dies.
                        Append(log, line("Party_Ghost has been slain."));
                        e.PollNow();
                        Death g = lastDeath(e);
                        Check(!s.IsMine("Party_Ghost"), "7: a name never seen dying where Hero just died isn't added as yours");
                        Check(g != null && g.Character == "Party_Ghost" && g.Owner == DeathOwner.OtherPlayer && s.IsOther("Party_Ghost"), "7: it's another player, as with the app running: " + status(g));
                        Check(load().IsOther("Party_Ghost"), "7: and that's saved");
                        Append(log, area(30, "G2_3"));
                        e.PollNow();
                        quiet();
                        Equal(n0, server.Count, "7: and it isn't posted");
                        notesAre(new string[0], "7: nor announced as a new character");
                        // The same with the app running all along: Hero dies, then a name never seen.
                        int n1 = server.Count;
                        Append(log, line("Hero has been slain.") + line("Ghost_Two has been slain."));
                        e.PollNow();
                        Death two = lastDeath(e);
                        Check(two != null && two.Character == "Ghost_Two" && two.Owner == DeathOwner.OtherPlayer && s.IsOther("Ghost_Two"), "7: with the app running, that name is another player: " + status(two));
                        Append(log, area(31, "G2_4"));
                        e.PollNow();
                        Check(Pump(() => server.Count == n1 + 1, 5000), "7: Hero's death is posted");
                        quiet();
                        Equal(n1 + 1, server.Count, "7: only Hero's");
                        Check(sentText(n1).Contains("Hero fell in"), "7: Hero's death");
                    }
                    finally
                    {
                        e.Dispose();
                    }

                    // 7b. Started where a name never seen died twice just before (a new character of
                    // yours, as far as the app could tell): a name never seen that dies next is held back,
                    // as with the app running, and the first one is still added at its next death.
                    Append(log, area(32, "G2_5") + line("Twice_Char has been slain.") + line("Twice_Char has been slain."));
                    s = load();
                    notes.Clear();
                    n0 = server.Count;
                    e = startApp(s, null);
                    try
                    {
                        Check(primed(e), "7b: primed");
                        Check(!s.IsMine("Twice_Char") && !s.IsOther("Twice_Char"), "7b: a name that only died before the start is left for later");
                        Append(log, line("Unseen_Pal has been slain."));
                        e.PollNow();
                        Death pal = lastDeath(e);
                        Check(pal != null && pal.Character == "Unseen_Pal" && pal.Owner == DeathOwner.Unsure && !s.IsMine("Unseen_Pal"),
                            "7b: a name never seen that dies next is held back, as with the app running: " + status(pal));
                        Append(log, line("Twice_Char has been slain."));
                        e.PollNow();
                        Death twice = lastDeath(e);
                        Check(twice != null && twice.Character == "Twice_Char" && twice.Owner == DeathOwner.Mine && s.IsAutoAdded("Twice_Char"), "7b: the name that died before is added at its next death");
                        notesAre(new[] { newChar("Twice_Char") }, "7b: only it is announced");
                        Append(log, area(32, "G2_5"));
                        e.PollNow();
                        Check(Pump(() => server.Count == n0 + 1, 5000), "7b: its death is posted");
                        quiet();
                        Equal(n0 + 1, server.Count, "7b: only its death");
                        Check(sentText(n0).Contains("Twice_Char fell in"), "7b: Twice_Char's death");
                    }
                    finally
                    {
                        e.Dispose();
                    }
                }

                // 8. The log was replaced by a shorter one at the same path: how far the old one was
                // read doesn't count, so all of the new one is read (it was all written while the app
                // was off), and how far it was read starts over. 8b and 8c: with a new log longer than
                // what's read at each start.
                {
                    string log = Path.Combine(dir, "s8-client.txt");
                    File.WriteAllText(log, opening("2026/12/01 20:00:00") + area(40, "G2_1") + line("Hero (Mercenary) is now level 40") + filler());
                    Settings s = install(log, false);
                    Engine e = startApp(s, null);
                    try
                    {
                        Check(primed(e), "8: an earlier run follows the long log");
                    }
                    finally
                    {
                        e.Dispose();
                    }
                    s = load();
                    Check(s.HistoryReadTo > Engine.PrimeBytes, "8: and saved how far it read it: " + s.HistoryReadTo);
                    File.WriteAllText(log, opening("2026/12/02 16:39:41") + area(1, "G1_1") + line("Short_Char (Monk) is now level 2")
                        + line("Short_Char has received +1 [Charm] Slot.") + area(2, "G1_2"));
                    string m = mark();
                    e = startApp(s, null);
                    try
                    {
                        Check(primed(e), "8: primed");
                        Equal(0, historyReads(m), "8: the same log: its history isn't read again");
                        Check(s.IsSure("Short_Char"), "8: a quest reward in the new log is learned");
                    }
                    finally
                    {
                        e.Dispose();
                    }
                    Equal(new FileInfo(log).Length, load().HistoryReadTo, "8: how far the log was read starts over with it");
                }

                // 9. A line the game has written only in part when the app quits isn't counted as
                // read: the next start reads it whole, even after more than Engine.PrimeBytes since.
                {
                    string log = Path.Combine(dir, "s9-client.txt");
                    File.WriteAllText(log, opening("2026/12/02 16:39:41") + area(40, "G2_1") + line("Hero (Mercenary) is now level 40"));
                    long whole = new FileInfo(log).Length;
                    Settings s = install(log, false);
                    Engine e = startApp(s, null);
                    try
                    {
                        Check(primed(e), "9: primed");
                        Append(log, line("Half_Char has received +1 [Charm] Slot.").TrimEnd('\n'));  // no newline yet
                        e.PollNow();
                        Check(!s.IsMine("Half_Char"), "9: a line written only in part isn't read yet");
                    }
                    finally
                    {
                        e.Dispose();
                    }
                    Check(whole < new FileInfo(log).Length, "9: the line was written in part");
                    Equal(whole, load().HistoryReadTo, "9: on quitting, how far the log was read stops before the line written only in part");
                    // The game finishes the line, then writes more than the end of the log read at each start.
                    Append(log, "\n" + filler());
                    s = load();
                    notes.Clear();
                    int n0 = server.Count;
                    e = startApp(s, null);
                    try
                    {
                        Check(primed(e), "9: primed again");
                        Check(s.IsSure("Half_Char"), "9: the line finished after the app quit is read whole: Half_Char's quest reward makes it surely yours");
                        quiet();
                        Equal(n0, server.Count, "9: nothing posted");
                        notesAre(new string[0], "9: no notice");
                    }
                    finally
                    {
                        e.Dispose();
                    }
                    Equal(new FileInfo(log).Length, load().HistoryReadTo, "9: and on quitting, how far the log was read is saved");
                }
            }
        }

        /// <summary>
        /// The game log moves (another install, Steam instead of standalone, a reinstall): the log
        /// the running game writes to is followed, and a followed log that's gone is looked for
        /// again. Each new log is saved in the settings (the Settings tab's game log box follows
        /// SettingsChanged). The game window is only looked for every LogCheckMs, not at every poll.
        /// Path of Exile 1 (same window class, the same lines in its own log) is left out.
        /// </summary>
        static void TestLogMoves()
        {
            // Which game window is Path of Exile 2's (by its title, else by its exe's folder).
            var plain = new Settings();
            Check(LogLocator.IsPoe2(plain, "Path of Exile 2", @"D:\Games\PoE\PathOfExile.exe"), "a window titled Path of Exile 2 is the game's");
            Check(LogLocator.IsPoe2(plain, "path of exile 2", null), "whatever the case");
            Check(!LogLocator.IsPoe2(plain, "Path of Exile", @"D:\Games\Path of Exile\PathOfExile.exe"), "Path of Exile 1's window isn't");
            Check(!LogLocator.IsPoe2(plain, "Path of Exile", @"D:\Games\PoE\PathOfExile.exe"), "nor one titled Path of Exile, wherever its exe is");
            Check(!LogLocator.IsPoe2(plain, "", @"D:\Games\Path of Exile\PathOfExile.exe"), "a title that can't be read, with Path of Exile 1's folder: no");
            Check(!LogLocator.IsPoe2(plain, null, @"D:\Path of Exile 2 stuff\Path of Exile\PathOfExile.exe"), "only the exe's own folder counts");
            Check(LogLocator.IsPoe2(plain, "", @"C:\Program Files (x86)\Steam\steamapps\common\Path of Exile 2\PathOfExileSteam.exe"), "a title that can't be read, with the exe in a Path of Exile 2 folder: yes");
            Check(LogLocator.IsPoe2(plain, "Some Other Title", @"C:\Program Files (x86)\Grinding Gear Games\Path of Exile 2\PathOfExile.exe"), "another title, with the exe in a Path of Exile 2 folder: yes");
            Check(!LogLocator.IsPoe2(plain, null, null), "nothing known: no");
            Check(!LogLocator.IsPoe2(plain, "My Game", @"D:\x\Game.exe"), "a title not set in the settings: no");
            var custom = new Settings();
            custom.WindowTitle = "My Game";
            Check(LogLocator.IsPoe2(custom, "My Game", @"D:\x\Game.exe"), "the window title set in the settings: yes");
            Check(!LogLocator.IsPoe2(custom, "Path of Exile", @"D:\Games\Path of Exile\PathOfExile.exe"), "with a title set, Path of Exile 1's window still isn't");

            using (var server = new MockDiscord())
            using (var ui = new Control())
            {
                IntPtr force = ui.Handle;
                string dir = Path.Combine(root, "log-moves");
                string oldLog = Path.Combine(dir, "standalone", "logs", "Client.txt");
                string steamExe = Path.Combine(dir, "steam", "PathOfExileSteam.exe");
                string steamLog = Path.Combine(dir, "steam", "logs", "Client.txt");
                string freshExe = Path.Combine(dir, "fresh", "PathOfExile.exe");  // no log there yet
                string thirdLog = Path.Combine(dir, "reinstall", "logs", "Client.txt");
                string poe1Exe = Path.Combine(dir, "Path of Exile", "PathOfExile.exe");
                string poe1Log = Path.Combine(dir, "Path of Exile", "logs", "Client.txt");
                Directory.CreateDirectory(Path.GetDirectoryName(oldLog));
                Directory.CreateDirectory(Path.GetDirectoryName(steamLog));
                Directory.CreateDirectory(Path.GetDirectoryName(thirdLog));
                Directory.CreateDirectory(Path.GetDirectoryName(poe1Log));
                string cfg = Path.Combine(dir, "config.json");
                int seed = 0;
                Func<string, string> opening = when => when + " ***** LOG FILE OPENING *****\n";
                Func<int, string, string> area = (lvl, code) => D + "Generating level " + lvl + " area \"" + code + "\" with seed " + (++seed) + "\n";
                Func<string, string> line = text => P + ": " + text + "\n";
                File.WriteAllText(oldLog, opening("2026/12/01 20:00:00") + area(40, "G2_1") + line("Hero (Mercenary) is now level 40"));

                var s = new Settings();
                s.WebhookUrl = server.Url + "/api/webhooks/8/moves";
                s.Characters.Add("Hero");
                s.LogPath = oldLog;
                s.Save(cfg);
                var e = new Engine(s, ui);
                IntPtr game = IntPtr.Zero;  // the game isn't running
                string exe = null;
                string title = null;
                int windowLooks = 0;
                string detected = null;
                var changes = new List<string>();  // the game log in the settings at each change
                var followed = new List<string>();  // and the one followed then
                e.FindGameWindow = () =>
                {
                    windowLooks++;
                    return game;
                };
                OneWindow(e);  // and only that window, never a real one
                e.GameExe = h => h != IntPtr.Zero && h == game ? exe : null;
                e.GameTitle = h => h != IntPtr.Zero && h == game ? title : null;
                e.DetectLog = () => detected;
                e.DeathAnimationMs = 0;
                e.SettingsChanged += () =>
                {
                    s.Save(cfg);  // as the app does
                    changes.Add(s.LogPath);
                    followed.Add(e.LogPath);
                };
                e.ReadToChanged += () => Settings.SaveReadTo(cfg, s);  // as the app does at quitting
                // Polls until the condition holds (a check only runs once LogCheckMs has passed).
                Func<Func<bool>, bool> pollUntil = until => Pump(() =>
                {
                    e.PollNow();
                    return until();
                }, 10000);
                e.Start();
                try
                {
                    Check(Pump(() => !e.Priming && e.LogPath != null, 10000), "primed");
                    Equal(oldLog, e.LogPath, "the log in the settings is followed");
                    windowLooks = 0;
                    for (int i = 0; i < 20; i++) e.PollNow();
                    Check(windowLooks <= 1, "the game window isn't looked for at every poll: " + windowLooks + " times in 20 polls");

                    // The game runs from the install whose log is followed: nothing changes.
                    game = new IntPtr(777);
                    title = "Path of Exile 2";
                    exe = Path.Combine(dir, "standalone", "PathOfExile.exe");
                    e.LogCheckMs = 0;
                    windowLooks = 0;
                    Check(pollUntil(() => windowLooks > 0), "the game window is looked for");
                    Equal(oldLog, e.LogPath, "the game writes to the followed log: it's still followed");
                    Check(!e.Priming, "and isn't read again");
                    // A game with no log next to it yet (just installed): nothing changes either.
                    exe = freshExe;
                    windowLooks = 0;
                    Check(pollUntil(() => windowLooks > 0), "the game window is looked for again");
                    Equal(oldLog, e.LogPath, "a game with no log yet: the old one is still followed");

                    // Path of Exile 1 runs instead (the same window class, the same lines in its own
                    // log), and one of its characters dies: its log isn't followed, and nothing changes.
                    File.WriteAllText(poe1Log, opening("2026/12/02 12:00:00") + area(60, "1_1_1") + line("Exile_One (Duelist) is now level 60")
                        + line("Exile_One has received +1 Passive Skill Point."));
                    game = new IntPtr(778);
                    title = "Path of Exile";
                    exe = poe1Exe;
                    int changesBefore = changes.Count;
                    int posts = server.Count;
                    windowLooks = 0;
                    Check(pollUntil(() => windowLooks >= 2), "Path of Exile 1's window is looked at");
                    Append(poe1Log, line("Exile_One has been slain.") + line("Exile_Two has been slain."));
                    windowLooks = 0;
                    Check(pollUntil(() => windowLooks >= 2), "and again after deaths in its log");
                    // Its title can't be read: its exe isn't in a Path of Exile 2 folder, so still no.
                    title = null;
                    windowLooks = 0;
                    Check(pollUntil(() => windowLooks >= 2), "and with a title that can't be read");
                    Pump(() => false, 300);
                    Equal(oldLog, e.LogPath, "Path of Exile 1's log isn't followed");
                    Check(!e.Priming, "the followed log isn't read again");
                    Equal(oldLog, s.LogPath, "nor put in the settings");
                    Equal(oldLog, Settings.Load(cfg).LogPath, "nor saved");
                    Equal(changesBefore, changes.Count, "the settings didn't change");
                    Equal(posts, server.Count, "nothing posted");
                    Check(!e.Deaths.Exists(x => x.Character.StartsWith("Exile_", StringComparison.Ordinal)), "its deaths aren't listed");
                    Check(!s.IsMine("Exile_One") && !s.IsOther("Exile_One") && !s.IsMine("Exile_Two"), "nor its characters learned");

                    // The game is installed again with Steam and runs from there.
                    File.WriteAllText(steamLog, opening("2026/11/20 20:00:00") + area(1, "G1_1") + line("Steam_Main (Warrior) is now level 2")
                        + line("Steam_Main has received +1 [Charm] Slot.") + line("Steam_Pal has joined the area.") + area(2, "G1_2"));
                    game = new IntPtr(777);
                    title = "Path of Exile 2";
                    exe = steamExe;
                    e.LogCheckMs = 10000;
                    for (int i = 0; i < 5; i++) e.PollNow();
                    Equal(oldLog, e.LogPath, "not before the next check (every 10 s)");
                    e.LogCheckMs = 0;
                    int before = changes.Count;
                    Check(pollUntil(() => e.LogPath == steamLog), "the running game's log is followed");
                    Check(Pump(() => !e.Priming && e.LogPath != null, 10000), "primed");
                    Equal(steamLog, e.LogPath, "the Steam log is followed");
                    Equal(steamLog, s.LogPath, "it's the game log in the settings");
                    Check(changes.Count > before && changes[before] == steamLog && followed[before] == oldLog,
                        "the settings changed as soon as the move was seen, not only once the new log was read (the Settings tab's game log box follows)");
                    Equal(steamLog, Settings.Load(cfg).LogPath, "and were saved");
                    Equal(steamLog, s.HistoryRead, "its history is read, as a new log's");
                    Check(s.IsSure("Steam_Main") && s.IsOther("Steam_Pal"), "and learned from");
                    Equal("Watching for deaths", e.Headline, "headline");
                    // A death in the game's log is posted; one written to the old log isn't seen.
                    int n0 = server.Count;
                    Append(oldLog, line("Hero has been slain.") + area(40, "G2_1"));
                    Append(steamLog, line("Steam_Main has been slain.") + area(3, "G1_3"));
                    e.PollNow();
                    Check(Pump(() => server.Count == n0 + 1, 5000), "a death in the game's log is posted");
                    Pump(() => false, 300);
                    Equal(n0 + 1, server.Count, "one message");
                    Check(server.Count > n0 && server.All[n0].BodyText.Contains("Steam_Main fell in"), "Steam_Main's death");

                    // The game is closed and uninstalled: its log is gone, and no other is found.
                    game = IntPtr.Zero;
                    File.Delete(steamLog);
                    Check(pollUntil(() => e.LogPath == null), "a log that's gone isn't followed");
                    Equal("Game log not found", e.Headline, "the headline says so");
                    Check(!e.Healthy, "and the app isn't shown as working");
                    // The log is back where it was (the game makes a new one after it's deleted to
                    // shrink it), and looking for one finds nothing: the one in the settings is followed.
                    File.WriteAllText(steamLog, opening("2026/12/03 09:00:00") + area(3, "G1_3") + line("Steam_Main (Mercenary) is now level 4"));
                    Check(pollUntil(() => !e.Priming && e.LogPath == steamLog), "a log that's back where it was is followed again");
                    Equal(steamLog, s.LogPath, "it's still the game log in the settings");
                    Equal("Watching for deaths", e.Headline, "headline once it's back");
                    n0 = server.Count;
                    Append(steamLog, line("Steam_Main has been slain.") + area(4, "G1_4"));
                    e.PollNow();
                    Check(Pump(() => server.Count == n0 + 1, 5000), "a death written to it is posted");
                    Check(server.Count > n0 && server.All[n0].BodyText.Contains("Steam_Main fell in"), "Steam_Main's death, from the log that's back");
                    File.Delete(steamLog);
                    Check(pollUntil(() => e.LogPath == null), "gone again: not followed");
                    // The game is installed again: its log is found, followed and saved.
                    File.WriteAllText(thirdLog, opening("2026/12/03 10:00:00") + area(1, "G1_1") + line("Third_Char (Witch) is now level 2")
                        + line("Third_Char has received +1 [Charm] Slot.") + area(2, "G1_2"));
                    detected = thirdLog;
                    before = changes.Count;
                    Check(pollUntil(() => !e.Priming && e.LogPath == thirdLog), "the log found is followed");
                    Equal(thirdLog, s.LogPath, "it's the game log in the settings");
                    Check(changes.Count > before && changes[before] == thirdLog, "the settings changed with it");
                    Equal(thirdLog, Settings.Load(cfg).LogPath, "and were saved");
                    Check(s.IsSure("Third_Char") && s.IsSure("Steam_Main"), "its history is read, and what was learned before is kept");
                    Equal("Watching for deaths", e.Headline, "headline once found");
                }
                finally
                {
                    e.Dispose();
                }
            }
        }

        /// <summary>All of the app's log (it starts a new file at 1 MB).</summary>
        static string AppLogText()
        {
            var text = new StringBuilder();
            foreach (string f in new[] { AppPaths.LogFile + ".1", AppPaths.LogFile })
            {
                if (!File.Exists(f)) continue;
                using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var r = new StreamReader(fs, Encoding.UTF8)) text.Append(r.ReadToEnd());
            }
            return text.ToString();
        }

        /// <summary>The app's log from the mark on (see AppLogMark), or "" if the mark isn't there.</summary>
        static string AppLogSince(string mark)
        {
            string all = AppLogText();
            int at = all.LastIndexOf(mark, StringComparison.Ordinal);
            return at < 0 ? "" : all.Substring(at);
        }

        /// <summary>
        /// Quitting the app (TrayApp) saves config.json safely: a hand edit made while it ran is
        /// kept; a config.json that can't be read is left alone, and the app log says so without
        /// repeating it; a full save that failed is done at quitting, also when the game log wasn't
        /// read further; config.json is never written over in place; quitting while the game log
        /// is still being read changes nothing.
        /// </summary>
        static void TestQuitApp()
        {
            string dir = Path.Combine(root, "quit-app");
            string log = Path.Combine(dir, "logs", "Client.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(log));
            var lines = new StringBuilder("2026/12/03 10:00:00 ***** LOG FILE OPENING *****\n");
            for (int i = 0; i < 30; i++) lines.Append("2026/12/03 10:00:01 1 2 [INFO Client 1] filler line " + i + "\n");
            File.WriteAllText(log, lines.ToString());
            Directory.CreateDirectory(AppPaths.ConfigDir);
            string cfg = AppPaths.ConfigFile;
            string tmp = cfg + ".tmp";
            const string hook = "https://discord.com/api/webhooks/77/quit-secret";
            byte[] appConfig = File.Exists(cfg) ? File.ReadAllBytes(cfg) : null;  // the test root's, put back after
            Func<long, string, string> config = (readTo, head) =>
            {
                var d = new Dictionary<string, object>();
                d["webhook_url"] = hook;
                d["characters"] = new List<string> { "Hero" };
                d["log_path"] = log;
                d["log_history_read"] = log;
                d["log_read_to"] = readTo;
                d["log_head"] = head;
                d["unknown_key"] = new Dictionary<string, object> { { "x", new List<object> { 1, 2.50m } } };
                return Json.Serialize(d, true) + "\n";
            };
            Action<string> grow = what => File.AppendAllText(log, "2026/12/03 10:05:00 1 2 [INFO Client 1] " + what + "\n");
            Func<Dictionary<string, object>> read = () => Json.ParseObject(File.ReadAllText(cfg));
            Func<Settings, TrayApp> start = s =>
            {
                var app = new TrayApp(s, false, false);
                app.Engine.FindGameWindow = () => IntPtr.Zero;
                OneWindow(app.Engine);
                app.Engine.GameExe = h => null;
                app.Engine.GameTitle = h => null;
                app.Engine.DetectLog = () => null;
                return app;
            };
            try
            {
                // A: an ordinary quit after the log was read further; config.json was edited by hand meanwhile.
                {
                    File.WriteAllText(cfg, config(0, ""));
                    using (TrayApp app = start(Settings.Load(cfg)))
                    {
                        Check(Pump(() => !app.Engine.Priming && app.Engine.LogPath != null, 5000), "quit A: primed");
                        Dictionary<string, object> d = read();
                        d["hand_key"] = "kept";
                        d["characters"] = new object[] { "Hero", "Hand_Char" };
                        File.WriteAllText(cfg, Json.Serialize(d, true));
                        grow("a");
                        app.Engine.PollNow();
                        app.Quit();
                    }
                    Dictionary<string, object> after = read();
                    Equal(hook, Json.GetString(after, "webhook_url", null), "quit A: the webhook is kept");
                    Equal("kept", Json.GetString(after, "hand_key", null), "quit A: a key added by hand is kept");
                    Check(Json.GetStringList(after, "characters").Contains("Hand_Char"), "quit A: a character added by hand is kept");
                    Equal(new FileInfo(log).Length, Json.GetLong(after, "log_read_to", -1), "quit A: log_read_to is where the log ends");
                    Check(!File.Exists(tmp), "quit A: nothing left beside config.json");
                }

                // B: config.json can't be read at quitting (locked by another program, or broken by
                // hand): it's left alone, and the app log says so without repeating it.
                foreach (string mode in new[] { "locked", "broken" })
                {
                    File.WriteAllText(cfg, config(0, ""));
                    string mark = AppLogMark();
                    string before = null;
                    using (TrayApp app = start(Settings.Load(cfg)))
                    {
                        Check(Pump(() => !app.Engine.Priming && app.Engine.LogPath != null, 5000), "quit B " + mode + ": primed");
                        grow("b");
                        app.Engine.PollNow();
                        if (mode == "broken")
                        {
                            string whole = File.ReadAllText(cfg);
                            File.WriteAllText(cfg, whole.Substring(0, whole.Length / 2));
                        }
                        before = File.ReadAllText(cfg);
                        if (mode == "locked")
                        {
                            using (var hold = new FileStream(cfg, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) app.Quit();
                        }
                        else app.Quit();
                    }
                    string logged = AppLogSince(mark);
                    Check(logged.Contains("Couldn't save the settings at quitting"), "quit B " + mode + ": the app log says so");
                    Check(!logged.Contains("webhooks") && !logged.Contains("quit-secret") && !logged.Contains("unknown_key"), "quit B " + mode + ": without repeating config.json");
                    Equal(before, File.ReadAllText(cfg), "quit B " + mode + ": config.json left alone");
                    Check(!File.Exists(tmp), "quit B " + mode + ": nothing left beside config.json");
                }

                // C, D: a full save failed (config.json was locked), and the app quits after the log
                // was read further (C) or not (D): the settings are saved at quitting.
                foreach (bool further in new[] { true, false })
                {
                    string tag = further ? "quit C" : "quit D";
                    File.WriteAllText(cfg, further ? config(0, "") : config(new FileInfo(log).Length, LogFiles.Head(log)));
                    Settings s = Settings.Load(cfg);
                    using (TrayApp app = start(s))
                    {
                        Check(Pump(() => !app.Engine.Priming && app.Engine.LogPath != null, 5000), tag + ": primed");
                        s.Characters.Add("Unsaved_Char");
                        string err;
                        using (var hold = new FileStream(cfg, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) err = app.SaveSettings(false);
                        Check(err != null, tag + ": the full save failed");
                        if (further)
                        {
                            grow("c");
                            app.Engine.PollNow();
                        }
                        app.Quit();
                    }
                    Dictionary<string, object> after = read();
                    Check(Json.GetStringList(after, "characters").Contains("Unsaved_Char"), tag + ": the settings that weren't saved are saved at quitting");
                    Equal(hook, Json.GetString(after, "webhook_url", null), tag + ": with the webhook");
                    Equal(new FileInfo(log).Length, Json.GetLong(after, "log_read_to", -1), tag + ": and how far the log was read");
                    Check(!File.Exists(tmp), tag + ": nothing left beside config.json");
                }

                // E: a full save failed, and at quitting config.json is held open by a program that lets
                // it be read and written but not deleted: it isn't written over in place.
                {
                    File.WriteAllText(cfg, config(0, ""));
                    Settings s = Settings.Load(cfg);
                    string mark = AppLogMark();
                    string before = null;
                    string seen = null;
                    using (TrayApp app = start(s))
                    {
                        Check(Pump(() => !app.Engine.Priming && app.Engine.LogPath != null, 5000), "quit E: primed");
                        s.Characters.Add("Unsaved_Char");
                        string err;
                        using (var hold = new FileStream(cfg, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) err = app.SaveSettings(false);
                        Check(err != null, "quit E: the full save failed");
                        grow("e");
                        app.Engine.PollNow();
                        before = File.ReadAllText(cfg);
                        using (var hold = new FileStream(cfg, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        {
                            app.Quit();
                            hold.Position = 0;
                            seen = new StreamReader(hold, Encoding.UTF8).ReadToEnd();
                        }
                    }
                    Equal(before, seen, "quit E: config.json isn't written over in place");
                    Equal(before, File.ReadAllText(cfg), "quit E: it's as it was");
                    Check(!File.Exists(tmp), "quit E: nothing left beside config.json");
                    Check(AppLogSince(mark).Contains("Couldn't save the settings at quitting"), "quit E: the app log says so");
                }

                // F: quitting while the game log is still being read changes nothing.
                {
                    File.WriteAllText(cfg, config(0, ""));
                    byte[] before = File.ReadAllBytes(cfg);
                    using (TrayApp app = start(Settings.Load(cfg)))
                    {
                        app.Quit();
                        Pump(() => false, 500);
                    }
                    Equal(Convert.ToBase64String(before), Convert.ToBase64String(File.ReadAllBytes(cfg)), "quit F: quitting while the log is read leaves config.json as it was");
                    Check(!File.Exists(tmp), "quit F: nothing left beside config.json");
                }
            }
            finally
            {
                if (File.Exists(tmp)) File.Delete(tmp);
                if (appConfig != null) File.WriteAllBytes(cfg, appConfig);
                else if (File.Exists(cfg)) File.Delete(cfg);
            }
        }

        /// <summary>Whether two parsed JSON values are the same (objects key by key, in order).</summary>
        static bool SameJson(object a, object b)
        {
            if (a == null || b == null) return a == null && b == null;
            var da = a as IDictionary<string, object>;
            var db = b as IDictionary<string, object>;
            if (da != null || db != null)
            {
                if (da == null || db == null || da.Count != db.Count) return false;
                var ka = new List<string>(da.Keys);
                var kb = new List<string>(db.Keys);
                for (int i = 0; i < ka.Count; i++)
                {
                    if (ka[i] != kb[i] || !SameJson(da[ka[i]], db[kb[i]])) return false;
                }
                return true;
            }
            var la = a as System.Collections.IEnumerable;
            var lb = b as System.Collections.IEnumerable;
            if ((la != null && !(a is string)) || (lb != null && !(b is string)))
            {
                if (la == null || lb == null || a is string || b is string) return false;
                var ia = new List<object>();
                var ib = new List<object>();
                foreach (object x in la) ia.Add(x);
                foreach (object x in lb) ib.Add(x);
                if (ia.Count != ib.Count) return false;
                for (int i = 0; i < ia.Count; i++)
                {
                    if (!SameJson(ia[i], ib[i])) return false;
                }
                return true;
            }
            if (a is decimal && b is decimal) return ((decimal)a).ToString(CultureInfo.InvariantCulture) == ((decimal)b).ToString(CultureInfo.InvariantCulture);
            return a.GetType() == b.GetType() && a.Equals(b);
        }

        /// <summary>
        /// After every engine run above: the app's log has none of the settings that say how far the
        /// game log was read or when a guess was added (they're only in config.json), and no webhook.
        /// </summary>
        static void TestAppLogPrivate()
        {
            string all = AppLogText();
            Check(all.Contains("Read the game log's history"), "the app log was written by the engines (" + all.Length + " characters)");
            foreach (string key in new[] { "log_read_to", "log_head", "auto_added_at", "HistoryReadTo", "HistoryHead", "AutoAddedAt" })
                Check(!all.Contains(key), "the app log doesn't name " + key);
            System.Text.RegularExpressions.Match head = System.Text.RegularExpressions.Regex.Match(all, "\\b[0-9A-Fa-f]{40}\\b");
            Check(!head.Success, "the app log has no log_head fingerprint" + (head.Success ? ": " + head.Value : ""));
            Check(!all.Contains("/api/webhooks/"), "the app log has no webhook");
        }

        /// <summary>A line in the app's log to count from (see HistoryReadsSince).</summary>
        static string AppLogMark()
        {
            string m = "test mark " + Guid.NewGuid().ToString("N");
            AppLog.Write(m);
            return m;
        }

        /// <summary>How many times the app log says the game log's history was read since the mark.</summary>
        static int HistoryReadsSince(string mark)
        {
            var text = new StringBuilder();
            foreach (string f in new[] { AppPaths.LogFile + ".1", AppPaths.LogFile })  // it starts a new file at 1 MB
            {
                if (!File.Exists(f)) continue;
                using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var r = new StreamReader(fs, Encoding.UTF8)) text.Append(r.ReadToEnd());
            }
            string all = text.ToString();
            int at = all.LastIndexOf(mark, StringComparison.Ordinal);
            if (at < 0) return -1;
            int n = 0;
            while ((at = all.IndexOf("Read the game log's history", at, StringComparison.Ordinal)) >= 0)
            {
                n++;
                at++;
            }
            return n;
        }

        static object PrivateField(object o, string name)
        {
            return o.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(o);
        }

        static void SetPrivateField(object o, string name, object value)
        {
            o.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).SetValue(o, value);
        }

        // --- discord ------------------------------------------------------------------------

        static Death SampleDeath()
        {
            var d = new Death();
            d.Character = "Hero";
            d.When = new DateTime(2026, 12, 2, 16, 40, 18, DateTimeKind.Local);
            d.AreaName = "Decay";
            d.AreaLevel = 65;
            d.CharClass = "Ranger";
            d.CharLevel = 90;
            d.Number = 3;
            return d;
        }

        static void TestEmbeds()
        {
            Death d = SampleDeath();
            string json = Json.Serialize(Embeds.DeathMessage(d), false);
            Check(json.Contains("\"content\":\"Hero fell in Decay\""), "the headline: " + json);
            Check(json.Contains("\"description\":\"Hero fell in Decay. Level 90 Ranger. 3rd death this session.\""), "the card's alt text: who, where, the count");
            Check(json.Contains("\"image\":{\"url\":\"attachment://death-card.png\"}") && json.Contains("\"filename\":\"death-card.png\""), "the card is the picture");
            Check(!json.Contains("\"title\""), "no title");
            Check(json.Contains("\"color\":8038458"), "the class colour (Ranger) as the side bar");
            Check(json.Contains("\"allowed_mentions\":{\"parse\":[]}"), "no mentions");
            Check(!json.Contains("\"footer\"") && !json.Contains("\"timestamp\"") && !json.Contains("\"fields\""), "no footer, time or fields");
            Equal("1st 2nd 3rd 4th 11th 12th 13th 21st 22nd 111th", string.Join(" ", Array.ConvertAll(new[] { 1, 2, 3, 4, 11, 12, 13, 21, 22, 111 }, Embeds.Ordinal)), "ordinals");
            Equal("I II IV VII IX XII XL XCIX MMXXVI 4000", string.Join(" ", Array.ConvertAll(new[] { 1, 2, 4, 7, 9, 12, 40, 99, 2026, 4000 }, DeathCard.Roman)), "the count on the tombstone, in Roman numerals");
            d.Number = 1;
            d.Suicide = true;
            d.AreaName = null;
            d.AreaCode = "MapSpiresOfDeshar";
            d.AreaLevel = 0;
            d.CharLevel = 0;
            json = Json.Serialize(Embeds.DeathMessage(d), false);
            Check(json.Contains("\"content\":\"Hero fell to their own hand in Spires Of Deshar\""), "suicide, area from code: " + json);
            Check(!json.Contains("Level") && !json.Contains("death this session"), "no level, and a first death has no count");
            json = Json.Serialize(Embeds.TextMessage(SampleDeath()), false);
            Check(json.Contains("Hero fell in Decay") && json.Contains("**Level 90 Ranger**") && json.Contains("3rd death this session") && !json.Contains("attachment://"), "without a card: the same in text");
            string shot = Json.Serialize(Embeds.ScreenshotMessage(SampleDeath(), true), false);
            Check(shot.Contains("attachment://death-card.png") && shot.Contains("\"id\":1,\"filename\":\"death-summary.png\""), "the Death Summary message: the card, then the screenshot as a second picture");
            string noCard = Json.Serialize(Embeds.ScreenshotMessage(SampleDeath(), false), false);
            Check(noCard.Contains("**Level 90 Ranger**") && noCard.Contains("\"id\":0,\"filename\":\"death-summary.png\"") && !noCard.Contains("death-card"), "without a card: the death in text, with the screenshot");
            Check(shot.Contains("\"image\":{\"url\":\"attachment://death-summary.png\"}") && shot.Contains("\"allowed_mentions\""), "the Death Summary message has the image, and pings no one");
            byte[] png = Embeds.TestImage();
            Check(png.Length > 100 && png[0] == 0x89 && png[1] == (byte)'P', "test image is a PNG");
        }

        // An edit that adds a picture to a message, as the test webhook message does.
        static Dictionary<string, object> ImageEdit()
        {
            return Embeds.Obj(
                "embeds", new List<object> { Embeds.Obj("title", "x", "image", Embeds.Obj("url", "attachment://" + DiscordClient.ImageName)) },
                "attachments", new List<object> { Embeds.Obj("id", 0, "filename", DiscordClient.ImageName) });
        }

        static void TestDiscord()
        {
            using (var server = new MockDiscord())
            {
                string url = server.Url + "/api/webhooks/123/token?thread_id=777&wait=false";
                Check(DiscordClient.LooksLikeWebhook("https://discord.com/api/webhooks/123/abcdefghijkl"), "real webhook accepted");
                Check(!DiscordClient.LooksLikeWebhook("https://example.com/api/webhooks/123/abc"), "other site rejected");
                Check(!DiscordClient.LooksLikeWebhook("https://discord.com/api/webhooks/"), "incomplete rejected");
                var client = new DiscordClient(url, "Poster Bot");
                string id = client.Send(Embeds.DeathMessage(SampleDeath()), null);
                Equal("1", id, "message id returned");
                MockDiscord.Req r = server.Last;
                Equal("POST", r.Method, "post");
                Equal("/api/webhooks/123/token?thread_id=777&wait=true", r.Target, "thread_id kept, wait=true");
                Check(r.ContentType.StartsWith("application/json"), "json body");
                Check(r.BodyText.Contains("\"username\":\"Poster Bot\""), "username set");
                Check(r.UserAgent.StartsWith("DeathRecapPoster/"), "user agent");

                byte[] png = Embeds.TestImage();
                client.Edit("1", ImageEdit(), png);
                r = server.Last;
                Equal("PATCH", r.Method, "patch");
                Equal("/api/webhooks/123/token/messages/1?thread_id=777", r.Target, "edit url");
                Check(r.ContentType.StartsWith("multipart/form-data; boundary="), "multipart");
                Check(r.BodyText.Contains("Content-Disposition: form-data; name=\"payload_json\""), "payload part");
                Check(r.BodyText.Contains("name=\"files[0]\"; filename=\"death-summary.png\""), "file part");
                Check(!r.BodyText.Contains("\"username\""), "no username on edit");
                Check(IndexOf(r.Body, png) > 0, "png bytes in the body unchanged");

                server.RateLimitNext = 1;
                var sw = Stopwatch.StartNew();
                Equal("3", client.Send(Embeds.DeathMessage(SampleDeath()), null), "retried after 429");
                Check(sw.ElapsedMilliseconds >= 100, "waited for retry_after");

                server.FailNext = 404;
                bool threw = false;
                try
                {
                    client.Edit("999", ImageEdit(), png);
                }
                catch (DiscordException e)
                {
                    threw = e.Message.StartsWith("HTTP 404");
                }
                Check(threw, "HTTP errors become DiscordException");
                Check(Embeds.TestWebhook(client) == null, "test webhook flow");
                MockDiscord.Req testEdit = server.Last;
                Check(testEdit.Method == "PATCH" && testEdit.Target.Contains("/messages/"), "the test message is edited to add the picture: " + testEdit.Method + " " + testEdit.Target);
                byte[] testJson = testEdit.Part("payload_json");
                string testPayload = testJson != null ? Encoding.UTF8.GetString(testJson) : "";
                Check(testPayload.Contains("\"attachments\":[{\"id\":0,\"filename\":\"death-summary.png\"}]") && testPayload.Contains("attachment://death-summary.png"), "the edit lists the attachment and shows it");
                Check(testPayload.Contains("with a screenshot of the Death Summary"), "and says deaths come with a Death Summary screenshot");
                byte[] testPng = testEdit.Part("files[0]");
                Check(testPng != null && testPng.Length > 100 && testPng[0] == 0x89, "the picture is sent with it");
                server.HtmlNext = true;
                bool notJson = false;
                try
                {
                    client.Send(Embeds.DeathMessage(SampleDeath()), null);
                }
                catch (DiscordException e)
                {
                    notJson = e.Message.Contains("not JSON");
                }
                Check(notJson, "a reply that isn't JSON becomes DiscordException");
                server.HtmlNext = true;
                string testError = Embeds.TestWebhook(client);
                Check(testError != null && testError.Contains("not JSON"), "test button reports it instead of throwing");
            }
            var dead = new DiscordClient("http://localhost:1/api/webhooks/1/x", "");
            bool netError = false;
            try
            {
                dead.Send(Embeds.DeathMessage(SampleDeath()), null);
            }
            catch (DiscordException e)
            {
                netError = e.Message.StartsWith("network error");
            }
            Check(netError, "network errors become DiscordException");
        }

        static int IndexOf(byte[] haystack, byte[] needle)
        {
            for (int i = 0; i + needle.Length <= haystack.Length; i++)
            {
                int j = 0;
                while (j < needle.Length && haystack[i + j] == needle[j]) j++;
                if (j == needle.Length) return i;
            }
            return -1;
        }

        // --- capture ------------------------------------------------------------------------

        sealed class ColourForm : Form
        {
            protected override bool ShowWithoutActivation
            {
                get { return true; }
            }

            public ColourForm(Color c, Rectangle bounds)
            {
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                Bounds = bounds;
                BackColor = c;
                TopMost = true;
                ShowInTaskbar = false;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                using (var b = new SolidBrush(Color.FromArgb(0, 0, 255))) e.Graphics.FillRectangle(b, 0, 0, Width / 2, Height);
            }
        }

        static void TestCapture()
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            var bounds = new Rectangle(wa.Left + 40, wa.Top + 40, 400, 200);
            using (var f = new ColourForm(Color.FromArgb(255, 0, 0), bounds))
            {
                f.Show();
                Pump(() => false, 400);
                Rectangle client = GameWindow.ClientRect(f.Handle);
                Equal(bounds, client, "client rect on screen");
                using (Bitmap b = ScreenCapture.Capture(client, 0))
                {
                    Equal(400, b.Width, "capture width");
                    Color left = b.GetPixel(100, 100), right = b.GetPixel(300, 100);
                    Check(left.B > 200 && left.R < 50, "left half blue, got " + left);
                    Check(right.R > 200 && right.B < 50, "right half red, got " + right);
                    byte[] png = ScreenCapture.Png(b);
                    Check(png[0] == 0x89 && png[1] == (byte)'P', "png header");
                }
                using (Bitmap small = ScreenCapture.Capture(client, 100))
                {
                    Equal(100, small.Width, "scaled width");
                    Equal(50, small.Height, "scaled height");
                    Color c = small.GetPixel(75, 25);
                    Check(c.R > 200 && c.B < 60, "scaled colours, got " + c);
                }
                var crop = new Rectangle(client.X + client.Width / 2, client.Y, client.Width / 2, client.Height);
                using (Bitmap half = ScreenCapture.Capture(crop, 0))
                {
                    Color c = half.GetPixel(5, 5);
                    Check(half.Width == 200 && c.R > 200 && c.B < 50, "crop to part of the window");
                }
            }
        }

        static void TestIcon()
        {
            using (var ms = new MemoryStream())
            {
                AppIcon.WriteIco(ms, new[] { 16, 32, 256 });
                ms.Position = 0;
                using (var icon = new Icon(ms, 32, 32)) Equal(32, icon.Width, "icon loads");
            }
            using (Icon small = AppIcon.Create(16)) Equal(16, small.Width, "small icon");
            using (Bitmap b = AppIcon.Draw(64))
            {
                Check(b.GetPixel(0, 0).A == 0, "transparent corner");
                Check(b.GetPixel(32, 20).R > 240, "white skull in the middle");
            }
        }

        /// <summary>The version numbers agree: the installed copy is updated by comparing them.</summary>
        static void TestVersion()
        {
            Assembly a = typeof(AppInfo).Assembly;
            var info = (AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(a, typeof(AssemblyInformationalVersionAttribute));
            var file = (AssemblyFileVersionAttribute)Attribute.GetCustomAttribute(a, typeof(AssemblyFileVersionAttribute));
            Equal(AppInfo.Version, info.InformationalVersion, "the version shown is the assembly's");
            Equal(AppInfo.Version + ".0", file.Version, "the file version, read when updating, is the same number");
            Equal(file.Version, AppInfo.AssemblyVersion.ToString(), "and so is the assembly version it's compared with");
            string manifest = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "app.manifest");
            Check(File.Exists(manifest) && File.ReadAllText(manifest).Contains("version=\"" + file.Version + "\""), "and the manifest's");
        }

        // --- Discord account ----------------------------------------------------------------

        static int FreePort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }

        static bool PortFree(int port)
        {
            try
            {
                var l = new TcpListener(IPAddress.Loopback, port);
                l.Start();
                l.Stop();
                return true;
            }
            catch (SocketException)
            {
                return false;
            }
        }

        static Dictionary<string, string> QueryOf(string url)
        {
            var d = new Dictionary<string, string>();
            int q = url.IndexOf('?');
            foreach (string pair in url.Substring(q + 1).Split('&'))
            {
                if (pair.Length == 0) continue;
                int eq = pair.IndexOf('=');
                d[Uri.UnescapeDataString(pair.Substring(0, eq))] = Uri.UnescapeDataString(pair.Substring(eq + 1).Replace('+', ' '));
            }
            return d;
        }

        /// <summary>What the browser does when Discord sends it back: opens the local page.</summary>
        static string Browse(string url, out int status)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Timeout = 10000;
            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var r = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    status = (int)resp.StatusCode;
                    return r.ReadToEnd();
                }
            }
            catch (WebException e)
            {
                var resp = e.Response as HttpWebResponse;
                if (resp == null)
                {
                    status = 0;
                    return e.Message;
                }
                using (resp)
                using (var r = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    status = (int)resp.StatusCode;
                    return r.ReadToEnd();
                }
            }
        }

        static void TestDiscordLogin()
        {
            // Names and pictures.
            Equal("Nelly", DiscordLogin.WebhookName("  Nelly  "), "name trimmed");
            Equal("", DiscordLogin.WebhookName("My Discord Name"), "Discord refuses names with discord in them, so they aren't used");
            Equal("", DiscordLogin.WebhookName("Clyde"), "nor clyde");
            Equal("", DiscordLogin.WebhookName("everyone"), "nor everyone");
            Equal("abcde", DiscordLogin.WebhookName("a@b#c:d`e"), "characters Discord doesn't allow in names are dropped");
            Equal(80, DiscordLogin.WebhookName(new string('x', 100)).Length, "at most 80 characters");
            Equal("", DiscordLogin.WebhookName("@ @"), "nor a name of only those");
            Check(DiscordLogin.WhyRefused("Nelly") == null, "nothing against a name Discord takes");
            Check(DiscordLogin.WhyRefused("My Discord Name").Contains("\"discord\" or \"clyde\""), "why: discord or clyde");
            Check(DiscordLogin.WhyRefused("@here").Contains("\"everyone\" or \"here\""), "why: everyone or here");
            Check(DiscordLogin.WhyRefused("@@@").Contains("only @"), "why: nothing left");

            const string Me = "{\"id\": \"80351110224678912\", \"username\": \"nelly\", \"global_name\": \"Nelly\", \"avatar\": \"8342729096ea3675442027381ff50dfe\", \"discriminator\": \"0\"}";
            DiscordProfile p = DiscordLogin.ParseProfile(Json.ParseObject(Me));
            Equal("80351110224678912", p.Id, "id");
            Equal("Nelly", p.Name, "the display name");
            Equal("https://cdn.discordapp.com/avatars/80351110224678912/8342729096ea3675442027381ff50dfe.png?size=256", p.AvatarUrl, "the avatar picture");
            DiscordProfile plain = DiscordLogin.ParseProfile(Json.ParseObject("{\"id\": \"80351110224678912\", \"username\": \"nelly\", \"global_name\": null, \"avatar\": null, \"discriminator\": \"0\"}"));
            Equal("nelly", plain.Name, "the username when there's no display name");
            Equal("https://cdn.discordapp.com/embed/avatars/" + ((80351110224678912UL >> 22) % 6) + ".png", plain.AvatarUrl, "Discord's default picture without an avatar");
            Equal("https://cdn.discordapp.com/embed/avatars/2.png", DiscordLogin.DefaultAvatar("80351110224678912", "1337"), "the default picture for an old Discord tag");

            // Settings.
            var s = new Settings();
            Equal("", s.PostName(), "not linked: the webhook's own name");
            Equal("", s.PostAvatar(), "and picture");
            s.LinkDiscord(plain);
            Check(s.DiscordLinked, "linked");
            Equal("nelly", s.PostName(), "the linked account's name");
            Equal(plain.AvatarUrl, s.PostAvatar(), "and picture");
            Settings back = Settings.FromDictionary(s.ToDictionary());
            Check(back.DiscordLinked && back.DiscordName == "nelly" && back.DiscordAvatarUrl == plain.AvatarUrl, "kept in config.json");
            back.UnlinkDiscord();
            Check(!back.DiscordLinked && back.PostAvatar() == "" && back.PostName() == "", "unlinked: the webhook's own name and picture again");

            // Which name posts are made under, said as it is.
            var named = new Settings();
            Equal("Posts are made under the webhook's own name.", named.PostNameNote(false), "not linked");
            named.LinkDiscord(new DiscordProfile { Id = "1", Name = "DiscordDan", AvatarUrl = "https://cdn.discordapp.com/embed/avatars/1.png" });
            Equal("", named.PostName(), "a linked name Discord refuses isn't used");
            string note = named.PostNameNote(false);
            Check(note.Contains("doesn't allow your Discord name \"DiscordDan\"") && note.EndsWith("the webhook's own name."), "and the app says so: " + note);
            named.LinkDiscord(new DiscordProfile { Id = "1", Name = "@everyone", AvatarUrl = "https://cdn.discordapp.com/embed/avatars/1.png" });
            note = named.PostNameNote(false);
            Check(note.Contains("(names can't be \"everyone\" or \"here\")") && !note.Contains("clyde"), "the reason fits the name: " + note);
            named.LinkDiscord(new DiscordProfile { Id = "1", Name = "Tom & Jerry", AvatarUrl = "https://cdn.discordapp.com/embed/avatars/1.png" });
            Equal("Posts are made under your Discord name, Tom & Jerry.", named.PostNameNote(false), "the linked account's name");

            // Tray balloons show at most 255 characters: which name is used comes first, and it fits.
            var worst = new Settings();
            worst.LinkDiscord(new DiscordProfile { Id = "1", Name = "Clyde" + new string('y', 200), AvatarUrl = "https://cdn.discordapp.com/embed/avatars/1.png" });
            string balloon = DiscordLinker.LinkedMessage(worst.DiscordName, worst);
            Check(balloon.Length <= 255, "the balloon after linking fits, the name refused: " + balloon.Length);
            Check(balloon.Contains("Posts are made under the webhook's own name. (Discord doesn't allow") && balloon.EndsWith("; see Settings.)"), "and says which name is used: " + balloon);
            worst.LinkDiscord(new DiscordProfile { Id = "1", Name = new string('z', 200), AvatarUrl = "https://cdn.discordapp.com/embed/avatars/1.png" });
            balloon = DiscordLinker.LinkedMessage(worst.DiscordName, worst);
            Check(balloon.Length <= 255 && balloon.EndsWith("your Discord name, " + new string('z', 29) + "...."), "a long name is shortened: " + balloon);
            string linkedName = worst.DiscordName;
            worst.UnlinkDiscord();
            balloon = DiscordLinker.UnlinkedMessage(linkedName);
            Check(balloon.Length <= 255 && balloon.StartsWith("Unlinked " + new string('z', 29) + "...") && balloon.EndsWith("the webhook's own name and picture again."), "the balloon after unlinking fits: " + balloon);

            using (var server = new MockDiscord())
            {
                // New posts carry the name and picture; edits can't change them.
                var client = new DiscordClient(server.Url + "/api/webhooks/1/tok", "Nelly", p.AvatarUrl);
                string id = client.Send(Embeds.Obj("content", "hi"), null);
                string sent = server.Last.BodyText;
                Check(sent.Contains("\"avatar_url\"") && sent.Contains("8342729096ea3675442027381ff50dfe.png") && sent.Contains("\"username\":\"Nelly\""), "a post has your Discord name and picture: " + sent);
                client.Edit(id, Embeds.Obj("content", "edited"), null);
                Check(!server.Last.BodyText.Contains("avatar_url") && !server.Last.BodyText.Contains("username"), "edits don't carry them");
                int before = server.Count;
                server.FailNext = 400;
                client.Send(Embeds.Obj("content", "again"), null);
                Equal(before + 2, server.Count, "refused by Discord, then posted again");
                Check(!server.Last.BodyText.Contains("avatar_url") && !server.Last.BodyText.Contains("Nelly"), "with the webhook's own name and picture");
                var bare = new DiscordClient(server.Url + "/api/webhooks/1/tok", "", "");
                server.FailNext = 400;
                int status400 = 0;
                try
                {
                    bare.Send(Embeds.Obj("content", "x"), null);
                }
                catch (DiscordException e)
                {
                    status400 = e.Status;
                }
                Equal(400, status400, "without a name or picture, a refusal is an error as before");

                // Linking, as the browser would do it.
                int port = FreePort();
                string opened = null;
                DiscordProfile linked = null;
                string problem = null;
                int calls = 0;
                Func<DiscordLogin> make = () =>
                {
                    var l = new DiscordLogin();
                    l.ClientId = "1234567890";
                    l.ApiBase = server.Url + "/api";
                    l.Ports = new[] { port };
                    l.OpenBrowser = url => opened = url;
                    return l;
                };
                Action<DiscordProfile, string> done = (profile, error) =>
                {
                    linked = profile;
                    problem = error;
                    Interlocked.Increment(ref calls);
                };
                string home = "http://127.0.0.1:" + port + "/discord";
                int status;

                DiscordLogin login = make();
                Check(login.Start(done) == null, "linking starts");
                Check(opened != null && opened.StartsWith("https://discord.com/oauth2/authorize?"), "Discord's own page opens in the browser");
                Dictionary<string, string> q = QueryOf(opened);
                Equal("code", q["response_type"], "authorization code");
                Equal("1234567890", q["client_id"], "for the app's Discord application");
                Equal("identify", q["scope"], "only your name and picture are asked for");
                Equal(home, q["redirect_uri"], "Discord sends the browser back to this PC");
                Equal("S256", q["code_challenge_method"], "with PKCE");
                string state = q["state"];
                Check(state.Length >= 20, "and a random state");
                string page = Browse(home + "?code=abc&state=wrong", out status);
                Equal(400, status, "an answer for another attempt is refused");
                Equal(0, calls, "and linking goes on");
                Browse("http://127.0.0.1:" + port + "/favicon.ico", out status);
                Equal(404, status, "other pages aren't there");
                page = Browse(home + "?code=abc&state=" + Uri.EscapeDataString(state) + "&iss=https%3A%2F%2Fdiscord.com", out status);
                Equal(200, status, "the real answer");
                Check(page.Contains("Linked to Discord as <b>Nelly</b>"), "the page says it's linked");
                Check(Pump(() => calls == 1, 3000), "done is called once");
                Check(problem == null && linked != null && linked.Name == "Nelly" && linked.AvatarUrl.Contains("8342729096ea3675442027381ff50dfe"), "with your name and picture: " + problem);
                MockDiscord.Req tokenReq = server.All.Find(r => r.Target.StartsWith("/api/oauth2/token"));
                Check(tokenReq != null && tokenReq.ContentType.StartsWith("application/x-www-form-urlencoded"), "the code is exchanged as a form");
                if (tokenReq != null)
                {
                    Dictionary<string, string> form = QueryOf("?" + tokenReq.BodyText);
                    Equal("authorization_code", form["grant_type"], "grant type");
                    Equal("abc", form["code"], "the code Discord sent back");
                    Equal("1234567890", form["client_id"], "the app's id");
                    Check(!form.ContainsKey("client_secret"), "and no client secret");
                    Equal(q["code_challenge"], DiscordLogin.Challenge(form["code_verifier"]), "the verifier matches the challenge");
                    Equal(home, form["redirect_uri"], "the same address");
                }
                MockDiscord.Req meReq = server.All.Find(r => r.Target.StartsWith("/api/v10/users/@me"));
                Check(meReq != null && meReq.Authorization == "Bearer tok-123", "your profile is read with the token");
                Check(PortFree(port), "the port is free again afterwards");
                Check(DiscordLogin.DefaultPorts.Length >= 2 && DiscordLogin.DefaultPorts[0] < 49152 && DiscordLogin.DefaultPorts[1] < 49152,
                    "the first ports tried are below Windows' dynamic range, where Hyper-V, WSL and Docker reserve blocks");

                // The first port is taken (or reserved by Windows): the next one is used, both in
                // the address Discord is given and in the code exchange.
                int port2 = FreePort();
                while (port2 == port) port2 = FreePort();
                var taken = new TcpListener(IPAddress.Loopback, port);
                taken.Start();
                try
                {
                    calls = 0;
                    linked = null;
                    problem = null;
                    login = make();
                    login.Ports = new[] { port, port2 };
                    Check(login.Start(done) == null && login.Port == port2, "the first port taken: linking starts on the next one");
                    string home2 = "http://127.0.0.1:" + port2 + "/discord";
                    Equal(home2, QueryOf(opened)["redirect_uri"], "and Discord is told that address");
                    page = Browse(home2 + "?code=abc&state=" + Uri.EscapeDataString(QueryOf(opened)["state"]), out status);
                    Check(status == 200 && Pump(() => calls == 1, 3000) && problem == null && linked != null && linked.Name == "Nelly", "linked through the next port: " + problem);
                    MockDiscord.Req tokenReq2 = server.All.FindLast(r => r.Target.StartsWith("/api/oauth2/token"));
                    Check(tokenReq2 != null && QueryOf("?" + tokenReq2.BodyText)["redirect_uri"] == home2, "the code exchange names the same address");
                    Check(PortFree(port2), "the next port is free again");

                    // Every port taken: says which, and what to do.
                    var taken2 = new TcpListener(IPAddress.Loopback, port2);
                    taken2.Start();
                    try
                    {
                        calls = 0;
                        login = make();
                        login.Ports = new[] { port, port2 };
                        string all = login.Start(done);
                        Check(all != null && all.Contains("Ports " + port + " and " + port2) && all.Contains("reserved by Windows") && all.Contains("restart the PC"), "all ports taken: says so: " + all);
                    }
                    finally
                    {
                        taken2.Stop();
                    }
                }
                finally
                {
                    taken.Stop();
                }
                calls = 0;

                // Cancel in Discord.
                calls = 0;
                login = make();
                login.Start(done);
                page = Browse(home + "?error=access_denied&error_description=The+resource+owner+denied+the+request&state=" + Uri.EscapeDataString(QueryOf(opened)["state"]), out status);
                Check(Pump(() => calls == 1, 3000) && linked == null && problem != null && problem.Contains("cancelled"), "cancelled in Discord: not linked: " + problem);
                Check(page.Contains("wasn't linked"), "and the page says so");

                // Discord refuses the code.
                calls = 0;
                server.TokenFails = true;
                login = make();
                login.Start(done);
                Browse(home + "?code=old&state=" + Uri.EscapeDataString(QueryOf(opened)["state"]), out status);
                Check(Pump(() => calls == 1, 3000) && linked == null && problem != null && problem.Contains("400"), "a refused code: not linked: " + problem);
                server.TokenFails = false;

                // An answer that says it's from somewhere else.
                calls = 0;
                login = make();
                login.Start(done);
                Browse(home + "?code=abc&state=" + Uri.EscapeDataString(QueryOf(opened)["state"]) + "&iss=https%3A%2F%2Fexample.com", out status);
                Check(Pump(() => calls == 1, 3000) && linked == null && problem != null && problem.Contains("didn't come from Discord"), "a wrong issuer: not linked: " + problem);

                // No answer at all.
                calls = 0;
                login = make();
                login.TimeoutMs = 300;
                login.Start(done);
                Check(Pump(() => calls == 1, 3000) && problem != null && problem.Contains("in time"), "no answer: it stops waiting: " + problem);
                Check(PortFree(port), "and frees the port");

                // Cancelled from the tray menu.
                calls = 0;
                login = make();
                login.Start(done);
                login.Dispose();
                Pump(() => false, 300);
                Equal(0, calls, "cancelled: done isn't called");
                Check(PortFree(port), "and the port is free");

                // Stray connections to the local page (a browser's spare connection that sends
                // nothing, one reset) don't end linking: the real answer still links.
                calls = 0;
                linked = null;
                problem = null;
                login = make();
                login.RequestTimeoutMs = 400;
                login.Start(done);
                using (var idle = new TcpClient())
                {
                    idle.Connect(IPAddress.Loopback, port);
                    using (var reset = new TcpClient())
                    {
                        reset.Connect(IPAddress.Loopback, port);
                        reset.LingerState = new LingerOption(true, 0);
                    }
                    page = Browse(home + "?code=abc&state=" + Uri.EscapeDataString(QueryOf(opened)["state"]), out status);
                }
                Check(status == 200 && page.Contains("Linked to Discord as <b>Nelly</b>"), "after an idle and a reset connection, the real answer is served: " + status);
                Check(Pump(() => calls == 1, 3000) && problem == null && linked != null && linked.Name == "Nelly", "and links: " + problem);
                Check(PortFree(port), "the port is free again");

                // The browser goes away before the page is shown: the account is linked anyway.
                calls = 0;
                linked = null;
                problem = null;
                login = make();
                login.Start(done);
                server.DelayMs = 300;
                using (var gone = new TcpClient())
                {
                    gone.Connect(IPAddress.Loopback, port);
                    byte[] ask = Encoding.ASCII.GetBytes("GET /discord?code=abc&state=" + Uri.EscapeDataString(QueryOf(opened)["state"]) + " HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n");
                    gone.GetStream().Write(ask, 0, ask.Length);
                    gone.LingerState = new LingerOption(true, 0);
                }
                Check(Pump(() => calls == 1, 5000) && problem == null && linked != null && linked.Name == "Nelly", "the tab closed before the page was shown: linked anyway: " + problem);
                server.DelayMs = 0;
                Check(PortFree(port), "and the port is free");
                calls = 0;

                // Can't start.
                var busy = new TcpListener(IPAddress.Loopback, port);
                busy.Start();
                try
                {
                    string err = make().Start(done);
                    Check(err != null && err.Contains("Port " + port + " on this PC is used") && err.Contains("reserved by Windows"), "the port is taken: says so: " + err);
                }
                finally
                {
                    busy.Stop();
                }
                login = make();
                login.OpenBrowser = url => { throw new InvalidOperationException("no browser"); };
                string noBrowser = login.Start(done);
                Check(noBrowser != null && noBrowser.Contains("browser") && PortFree(port), "no browser: says so and frees the port");
                login = make();
                login.ClientId = "";
                Check(login.Start(done) != null && PortFree(port), "no Discord application: doesn't start");
                Pump(() => false, 200);
                Equal(0, calls, "none of those call done");

                // The link button (setup, the Settings tab, the tray menu): link, cancel, unlink.
                var ls = new Settings();
                var said = new List<string>();
                bool lastProblem = false;
                int saves = 0;
                using (var ui = new Control())
                {
                    IntPtr uiHandle = ui.Handle;
                    var linker = new DiscordLinker(ls, a => ui.BeginInvoke(a));
                    linker.NewLogin = make;
                    linker.Save = () => { saves++; return null; };
                    linker.Updated = (message, isProblem) => { said.Add(message); lastProblem = isProblem; };
                    linker.Click();
                    Check(linker.Linking && said.Count == 1 && said[0] == DiscordLinker.BrowserMessage && !lastProblem, "a click starts linking in the browser");
                    linker.Click();
                    Check(!linker.Linking && said[said.Count - 1].Contains("cancelled") && !lastProblem && Pump(() => PortFree(port), 1000), "a second click cancels it");
                    linker.Click();
                    page = Browse(home + "?code=abc&state=" + Uri.EscapeDataString(QueryOf(opened)["state"]), out status);
                    Check(Pump(() => ls.DiscordLinked, 3000) && !linker.Linking && ls.DiscordName == "Nelly" && saves == 1, "Authorize in the browser: linked and saved");
                    Check(said[said.Count - 1].StartsWith("Linked to Discord as Nelly") && !lastProblem, "and said: " + said[said.Count - 1]);
                    linker.Click();
                    Check(!ls.DiscordLinked && saves == 2 && said[said.Count - 1].StartsWith("Unlinked Nelly") && !lastProblem, "a click on a linked account unlinks it: " + said[said.Count - 1]);
                    linker.Click();
                    Browse(home + "?error=access_denied&state=" + Uri.EscapeDataString(QueryOf(opened)["state"]), out status);
                    Check(Pump(() => !linker.Linking, 3000) && !ls.DiscordLinked && lastProblem && said[said.Count - 1].StartsWith("Your Discord account wasn't linked"),
                        "cancelled in Discord: said as a problem: " + said[said.Count - 1]);
                    Equal(2, saves, "nothing saved when it isn't linked");
                    var busy2 = new TcpListener(IPAddress.Loopback, port);
                    busy2.Start();
                    try
                    {
                        linker.Click();
                        Check(!linker.Linking && lastProblem && said[said.Count - 1].Contains("Port " + port), "can't start: says why: " + said[said.Count - 1]);
                    }
                    finally
                    {
                        busy2.Stop();
                    }
                    linker.Click();
                    Check(linker.Linking, "linking again");
                    linker.Dispose();
                    Check(!linker.Linking && Pump(() => PortFree(port), 1000), "closing the window cancels it");
                    int count = said.Count;
                    linker.Click();
                    Check(said.Count == count && !linker.Linking, "and nothing more happens");

                    // Linked, but the settings can't be saved: said as a problem, and the Settings tab
                    // shows it rather than just "Linked as".
                    var unsaved = new DiscordLinker(ls, a => ui.BeginInvoke(a));
                    unsaved.NewLogin = make;
                    unsaved.Save = () => "Couldn't save the settings: the disk is full.";
                    unsaved.Updated = (message, isProblem) => { said.Add(message); lastProblem = isProblem; };
                    unsaved.Click();
                    Check(unsaved.Linking, "linking");
                    Browse(home + "?code=abc&state=" + Uri.EscapeDataString(QueryOf(opened)["state"]), out status);
                    Check(Pump(() => !unsaved.Linking, 3000) && ls.DiscordLinked && lastProblem && said[said.Count - 1] == "Couldn't save the settings: the disk is full.",
                        "linked but not saved: said as a problem: " + said[said.Count - 1]);
                    unsaved.Dispose();
                    using (var panel = new SettingsPanel(false))
                    {
                        panel.ShowDiscord(ls);
                        panel.ShowLinking(false, said[said.Count - 1]);
                        Check(FindText(panel, "Unlink") && FindText(panel, "the disk is full") && !FindText(panel, "Linked as Nelly"), "the Settings tab: linked, and the save problem");
                        panel.ShowLinking(true, null);
                        Check(FindText(panel, "Cancel linking") && FindText(panel, DiscordLinker.BrowserMessage), "while linking: Cancel linking, and what to do in the browser");
                        panel.ShowLinking(false, null);
                        Check(FindText(panel, "Unlink") && FindText(panel, "Linked as Nelly") && !FindText(panel, "the disk is full"), "linked: Unlink, and the name");
                        ls.UnlinkDiscord();
                        panel.ShowDiscord(ls);
                        panel.ShowLinking(false, "Your Discord account wasn't linked: access denied");
                        Check(FindText(panel, "Link your Discord account...") && FindText(panel, "wasn't linked: access denied") && !FindText(panel, "Unlink"), "not linked after a problem: the button, and the problem");
                        panel.ShowLinking(false, null);
                        Check(FindText(panel, "Without it, they show the webhook's own name and picture."), "not linked: what's posted without one");
                    }
                }
            }
        }

        // --- the death screen ---------------------------------------------------------------

        /// <summary>A made-up panel title (not the game's): gold text on a dark, textured bar.</summary>
        static Bitmap FakeTitle(int width, int height, string text, float brightness)
        {
            var bmp = new Bitmap(width, height, PixelFormat.Format24bppRgb);
            using (Graphics g = Graphics.FromImage(bmp))
            using (var bar = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, width, height), Color.FromArgb(40, 30, 20), Color.FromArgb(70, 55, 35), 90f))
            using (var font = new Font("Georgia", height * 0.45f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var gold = new SolidBrush(Color.FromArgb(230, 200, 140)))
            using (var edge = new Pen(Color.FromArgb(150, 120, 70), Math.Max(1, height / 15)))
            using (var fmt = new StringFormat())
            {
                fmt.Alignment = StringAlignment.Center;
                fmt.LineAlignment = StringAlignment.Center;
                g.FillRectangle(bar, 0, 0, width, height);
                g.DrawRectangle(edge, 1, 1, width - 3, height - 3);
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                g.DrawString(text, font, gold, new RectangleF(0, 0, width, height), fmt);
            }
            if (brightness != 1f)
            {
                var dim = new Bitmap(width, height, PixelFormat.Format24bppRgb);
                using (Graphics g = Graphics.FromImage(dim))
                using (var attrs = new ImageAttributes())
                {
                    var m = new ColorMatrix();
                    m.Matrix00 = brightness;
                    m.Matrix11 = brightness;
                    m.Matrix22 = brightness;
                    m.Matrix40 = 0.04f;
                    m.Matrix41 = 0.04f;
                    m.Matrix42 = 0.04f;
                    attrs.SetColorMatrix(m);
                    g.DrawImage(bmp, new Rectangle(0, 0, width, height), 0, 0, width, height, GraphicsUnit.Pixel, attrs);
                }
                bmp.Dispose();
                bmp = dim;
            }
            return bmp;
        }

        /// <summary>A pretend game screen: a busy background, with a picture pasted at a spot.</summary>
        static Bitmap FakeScreen(int width, int height, Bitmap paste, Point at)
        {
            var bmp = new Bitmap(width, height, PixelFormat.Format24bppRgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                var rnd = new Random(7);
                g.Clear(Color.FromArgb(20, 25, 30));
                for (int i = 0; i < 300; i++)
                {
                    using (var b = new SolidBrush(Color.FromArgb(rnd.Next(256), rnd.Next(256), rnd.Next(256))))
                    {
                        g.FillEllipse(b, rnd.Next(width), rnd.Next(height), rnd.Next(5, 60), rnd.Next(5, 60));
                    }
                }
                if (paste != null) g.DrawImage(paste, at.X, at.Y, paste.Width, paste.Height);
            }
            return bmp;
        }

        static string F2(double v)
        {
            return v.ToString("0.00", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// A pretend game window: a busy background with a text of the game's death screen (or
        /// none) drawn where the game puts it. ui: the interface's size compared with the one it
        /// has at this height. anchor: where it's kept then (0 the middle, -1 the top, 1 the
        /// bottom). dim darkens everything.
        /// </summary>
        static Bitmap DeathScreenOf(int width, int height, ScreenMark mark, double ui, bool dim, int anchor = 0)
        {
            Bitmap bmp = FakeScreen(width, height, null, Point.Empty);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                if (mark != null)
                {
                    using (Bitmap picture = mark.LoadBitmap())
                    {
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                        g.DrawImage(picture, WhereGameDraws(mark.Where, width, height, ui, anchor));
                    }
                }
                if (dim)
                {
                    using (var shade = new SolidBrush(Color.FromArgb(110, 0, 0, 0))) g.FillRectangle(shade, 0, 0, width, height);
                }
            }
            return bmp;
        }

        /// <summary>
        /// Where the game draws a part of the reference frame in a window this size: centered
        /// across, and kept in the middle (anchor 0), at the top (-1) or at the bottom (1).
        /// </summary>
        static RectangleF WhereGameDraws(Rectangle part, int width, int height, double ui, int anchor = 0)
        {
            double s = height / (double)DeathScreen.RefHeight * ui;
            double x = width / 2.0 + (part.X - DeathScreen.RefWidth / 2.0) * s;
            double y = anchor < 0 ? part.Y * s
                     : anchor > 0 ? height - (DeathScreen.RefHeight - part.Y) * s
                     : height / 2.0 + (part.Y - DeathScreen.RefHeight / 2.0) * s;
            return new RectangleF((float)x, (float)y, (float)(part.Width * s), (float)(part.Height * s));
        }

        static bool Near(Rectangle a, RectangleF b, double tolerance)
        {
            return Off(a, b) <= tolerance;
        }

        /// <summary>How far apart the edges of two rectangles are, at most.</summary>
        static double Off(Rectangle a, RectangleF b)
        {
            return Math.Max(Math.Max(Math.Abs(a.Left - b.Left), Math.Abs(a.Top - b.Top)), Math.Max(Math.Abs(a.Right - b.Right), Math.Abs(a.Bottom - b.Bottom)));
        }

        /// <summary>Paints over the right part (a fraction) of a spot on the screen, as a tooltip would.</summary>
        static Bitmap Covered(Bitmap screen, RectangleF where, double part)
        {
            using (Graphics g = Graphics.FromImage(screen))
            using (var dark = new SolidBrush(Color.FromArgb(15, 15, 15)))
            {
                float w = (float)(where.Width * part);
                g.FillRectangle(dark, where.Right - w, where.Y - 2, w + 2, where.Height + 4);
            }
            return screen;
        }

        /// <summary>Keeps the lowest likeness of a text that's there and the highest of one that isn't.</summary>
        sealed class Margins
        {
            public double WorstFound = 1, BestWrong = -1;

            public void Add(DeathScreenShot shot, DeathView truth)
            {
                double summary = shot.Summary.Score, died = shot.Died.Score;
                if (truth == DeathView.Summary)
                {
                    WorstFound = Math.Min(WorstFound, summary);
                    BestWrong = Math.Max(BestWrong, died);
                }
                else if (truth == DeathView.YouHaveDied)
                {
                    WorstFound = Math.Min(WorstFound, died);
                    BestWrong = Math.Max(BestWrong, summary);
                }
                else BestWrong = Math.Max(BestWrong, Math.Max(summary, died));
            }

            public void Report()
            {
                Console.WriteLine("    lowest likeness of a text that's there " + F2(WorstFound) + ", highest of one that isn't " + F2(BestWrong) +
                                  " (" + F2(DeathScreen.Threshold) + " needed)");
                Check(WorstFound > DeathScreen.Threshold + 0.1 && BestWrong < DeathScreen.Threshold - 0.1, "a clear margin either side of the threshold");
            }
        }

        static void TestDeathScreen()
        {
            // The pictures of the two texts come with the app.
            GrayImage title = DeathScreen.SummaryTitle.Picture, died = DeathScreen.YouHaveDied.Picture;
            Equal(new Size(202, 28), new Size(title.Width, title.Height), "the DEATH SUMMARY picture is built in");
            Equal(new Size(323, 39), new Size(died.Width, died.Height), "the YOU HAVE DIED picture is built in");

            // Looked for from 0.8 to 1.25 times the size the interface has at the window's height,
            // and, narrower than 16:9, at the width's.
            List<double> sizes = DeathScreen.Sizes(1920, 1080);
            Check(Math.Abs(sizes[0] - 0.8 * 0.96) < 1e-9 && Math.Abs(sizes[sizes.Count - 1] - 1.25 * 0.96) < 1e-9, "sizes looked at for 1920x1080");
            Check(sizes.Exists(x => Math.Abs(x - 0.96) < 0.02), "including the window's own");
            Check(DeathScreen.Sizes(1600, 1200)[0] <= 0.8 * 0.8 + 1e-9, "a 4:3 window is also looked at by its width");

            var margins = new Margins();
            var windows = new[]
            {
                new Size(2000, 1125), new Size(1280, 720), new Size(1920, 1080), new Size(2560, 1440), new Size(3840, 2160),
                new Size(3440, 1440), new Size(1920, 1200), new Size(1600, 1200),
            };
            foreach (Size size in windows)
            {
                string at = size.Width + "x" + size.Height + ": ";
                using (Bitmap screen = DeathScreenOf(size.Width, size.Height, DeathScreen.SummaryTitle, 1, false))
                using (DeathScreenShot shot = DeathScreen.Analyze(screen, 0, false))
                {
                    margins.Add(shot, DeathView.Summary);
                    Equal(DeathView.Summary, shot.View, at + "the Death Summary is recognized (" + shot.Describe() + ")");
                    RectangleF panel = WhereGameDraws(DeathScreen.PanelRef, size.Width, size.Height, 1);
                    Check(Near(shot.PanelArea, panel, 2 + panel.Width * 0.01), at + "the panel is cut where it is: " + shot.PanelArea + " for " + panel);
                    Check(shot.Image != null && shot.Image.Size == shot.PanelArea.Size, at + "the picture to post is the panel");
                }
                using (Bitmap screen = DeathScreenOf(size.Width, size.Height, DeathScreen.YouHaveDied, 1, false))
                using (DeathScreenShot shot = DeathScreen.Analyze(screen, 0, false))
                {
                    margins.Add(shot, DeathView.YouHaveDied);
                    Equal(DeathView.YouHaveDied, shot.View, at + "YOU HAVE DIED is recognized (" + shot.Describe() + ")");
                    Check(shot.Image == null, at + "and nothing is cut out to post");
                }
                using (Bitmap screen = DeathScreenOf(size.Width, size.Height, null, 1, false))
                using (DeathScreenShot shot = DeathScreen.Analyze(screen, 0, false))
                {
                    margins.Add(shot, DeathView.Neither);
                    Equal(DeathView.Neither, shot.View, at + "neither on a screen without them (" + shot.Describe() + ")");
                }
            }

            // The game's interface scale; a darker screen.
            foreach (double ui in new[] { 0.85, 1.2 })
            {
                foreach (ScreenMark mark in new[] { DeathScreen.SummaryTitle, DeathScreen.YouHaveDied })
                {
                    DeathView truth = mark == DeathScreen.SummaryTitle ? DeathView.Summary : DeathView.YouHaveDied;
                    using (Bitmap screen = DeathScreenOf(1920, 1080, mark, ui, false))
                    using (DeathScreenShot shot = DeathScreen.Analyze(screen, 0, false))
                    {
                        margins.Add(shot, truth);
                        Equal(truth, shot.View, mark.Name + " found with the interface at " + F2(ui) + " times its size (" + shot.Describe() + ")");
                    }
                }
            }
            using (Bitmap screen = DeathScreenOf(1920, 1080, DeathScreen.SummaryTitle, 1, true))
            using (DeathScreenShot shot = DeathScreen.Analyze(screen, 0, false))
            {
                margins.Add(shot, DeathView.Summary);
                Equal(DeathView.Summary, shot.View, "found on a darker screen (" + shot.Describe() + ")");
            }

            // Not taken for it: another panel's title where DEATH SUMMARY goes; the title elsewhere on screen.
            Point titleAt = Point.Round(WhereGameDraws(DeathScreen.SummaryTitle.Where, 1920, 1080, 1).Location);
            using (Bitmap other = FakeTitle(194, 27, "INVENTORY", 1f))
            using (Bitmap screen = FakeScreen(1920, 1080, other, titleAt))
            using (DeathScreenShot shot = DeathScreen.Analyze(screen, 0, false))
            {
                margins.Add(shot, DeathView.Neither);
                Equal(DeathView.Neither, shot.View, "another panel's title isn't taken for it (" + shot.Describe() + ")");
            }
            using (Bitmap picture = DeathScreen.SummaryTitle.LoadBitmap())
            using (Bitmap screen = FakeScreen(1920, 1080, picture, new Point(40, 40)))
            using (DeathScreenShot shot = DeathScreen.Analyze(screen, 0, false))
            {
                Equal(DeathView.Neither, shot.View, "only looked for where the game draws it (" + shot.Describe() + ")");
            }
            margins.Report();

            // Partly covered (a tooltip, an overlay): still found a third covered. Half covered, it
            // can't tell, which is never taken for "neither" (that would end the watching).
            foreach (ScreenMark mark in new[] { DeathScreen.SummaryTitle, DeathScreen.YouHaveDied })
            {
                DeathView truth = mark == DeathScreen.SummaryTitle ? DeathView.Summary : DeathView.YouHaveDied;
                RectangleF where = WhereGameDraws(mark.Where, 1920, 1080, 1);
                using (Bitmap screen = Covered(DeathScreenOf(1920, 1080, mark, 1, false), where, 0.3))
                using (DeathScreenShot shot = DeathScreen.Analyze(screen, 0, false))
                {
                    Equal(truth, shot.View, mark.Name + " a third covered is still found (" + shot.Describe() + ")");
                }
                using (Bitmap screen = Covered(DeathScreenOf(1920, 1080, mark, 1, false), where, 0.5))
                using (DeathScreenShot shot = DeathScreen.Analyze(screen, 0, false))
                {
                    Equal(DeathView.Unclear, shot.View, mark.Name + " half covered: can't tell (" + shot.Describe() + ")");
                    Check(!shot.Blank, "which isn't a blank screenshot");
                    string said = RecapPage.Explain(shot, "The screenshot");
                    Check(said.Contains("partly") && said.Contains("next click"), "the Death Summary tab says so: " + said);
                }
            }

            // A blank screenshot (the game in exclusive fullscreen): can't tell, not "neither".
            foreach (Color c in new[] { Color.Black, Color.FromArgb(128, 128, 128) })
            {
                using (var screen = new Bitmap(1920, 1080, PixelFormat.Format24bppRgb))
                {
                    using (Graphics g = Graphics.FromImage(screen)) g.Clear(c);
                    using (DeathScreenShot shot = DeathScreen.Analyze(screen, 0, false))
                    {
                        Check(shot.View == DeathView.Unclear && shot.Blank, "a plain screenshot (" + c.R + " gray) is blank: can't tell (" + shot.Describe() + ")");
                        Check(shot.Describe().Contains("blank") && RecapPage.Explain(shot, "The screenshot").Contains("blank"), "and it's said");
                    }
                }
            }

            // The game's Death Screen Visibility box, under the death screen: a click there isn't resurrecting.
            foreach (Size win in new[] { new Size(1920, 1080), new Size(1280, 720), new Size(1600, 1200), new Size(2560, 1080) })
            {
                foreach (double ui in new[] { 0.8, 1, 1.25 })
                {
                    for (int anchor = 0; anchor <= 1; anchor++)
                    {
                        RectangleF box = WhereGameDraws(DeathScreen.VisibilityBoxRef, win.Width, win.Height, ui, anchor);
                        if (box.Bottom > win.Height) continue;
                        var mid = new Point((int)(box.X + box.Width / 2), (int)(box.Y + box.Height / 2));
                        Check(DeathScreen.OnVisibilityBox(mid, win), "a click on the Death Screen Visibility box, " + win.Width + "x" + win.Height + " ui " + ui + " anchor " + anchor);
                        Check(DeathScreen.OnVisibilityBox(new Point((int)box.Left + 2, (int)box.Bottom - 2), win), "its corner too");
                    }
                }
                Check(!DeathScreen.OnVisibilityBox(new Point(win.Width / 2, win.Height / 2), win), "not a click in the middle, " + win.Width + "x" + win.Height);
                Check(!DeathScreen.OnVisibilityBox(new Point(win.Width / 4, win.Height - win.Height / 30), win), "nor one beside it");
            }

            // What the Death Summary tab says for the other answers.
            using (Bitmap screen = DeathScreenOf(1920, 1080, DeathScreen.SummaryTitle, 1, false))
            using (DeathScreenShot shot = DeathScreen.Analyze(screen, 300, false))
            {
                string said = RecapPage.Explain(shot, "The screenshot");
                Check(said.Contains("shows the Death Summary") && said.Contains("300 x "), "the Death Summary: " + said);
            }
            using (Bitmap screen = DeathScreenOf(1920, 1080, DeathScreen.YouHaveDied, 1, false))
            using (DeathScreenShot shot = DeathScreen.Analyze(screen, 0, false))
            {
                string said = RecapPage.Explain(shot, "The screenshot");
                Check(said.Contains("still on the death screen"), "YOU HAVE DIED: " + said);
            }
            using (Bitmap screen = DeathScreenOf(1920, 1080, null, 1, false))
            using (DeathScreenShot shot = DeathScreen.Analyze(screen, 0, false))
            {
                string said = RecapPage.Explain(shot, "The screenshot");
                Check(said.Contains("you resurrected"), "neither: " + said);
            }

            // Take: one capture of the whole window, at full size; the panel is scaled down to post.
            var client = new Rectangle(300, 200, 3840, 2160);
            var calls = new List<string>();
            using (Bitmap screen = DeathScreenOf(client.Width, client.Height, DeathScreen.SummaryTitle, 1, false))
            {
                Func<Rectangle, int, Bitmap> capture = (r, maxWidth) =>
                {
                    calls.Add(r + " " + maxWidth);
                    return screen.Clone(new Rectangle(r.X - client.X, r.Y - client.Y, r.Width, r.Height), PixelFormat.Format24bppRgb);
                };
                var watch = Stopwatch.StartNew();
                using (DeathScreenShot shot = DeathScreen.Take(capture, client, 500, false))
                {
                    long ms = watch.ElapsedMilliseconds;
                    Console.WriteLine("    a 4K screenshot taken and checked in " + ms + " ms");
                    Check(ms < 1500, "checked quickly");
                    Equal(1, calls.Count, "one capture");
                    Equal(client + " 0", calls[0], "of the whole game window, at full size");
                    Equal(DeathView.Summary, shot.View, "the Death Summary found on 4K");
                    Check(shot.Image != null && shot.Image.Width == 500, "the panel scaled down to the maximum width");
                    Check(shot.Screen == null, "the whole screenshot isn't kept unless asked");
                }
                using (DeathScreenShot shot = DeathScreen.Take(capture, client, 0, true))
                {
                    Check(shot.Screen != null && shot.Screen.Width == 1600, "asked for: a small copy of the whole screenshot");
                }
                bool refused = false;
                try
                {
                    DeathScreen.Take((r, maxWidth) => new Bitmap(10, 10), client, 0, false).Dispose();
                }
                catch (InvalidOperationException)
                {
                    refused = true;
                }
                Check(refused, "a screenshot of the wrong size is refused");
            }
        }

        /// <summary>
        /// The texts at every interface size from 0.8 to 1.25 times the window's own (not only
        /// those the search starts from), kept in the middle, at the top or at the bottom; small
        /// and tall windows; and the comparison itself.
        /// </summary>
        static void TestDeathScreenSizes()
        {
            foreach (Size size in new[] { new Size(1280, 720), new Size(1920, 1080) })
            {
                foreach (ScreenMark mark in new[] { DeathScreen.SummaryTitle, DeathScreen.YouHaveDied })
                {
                    DeathView truth = mark == DeathScreen.SummaryTitle ? DeathView.Summary : DeathView.YouHaveDied;
                    double worst = 1, worstAt = 0, edge = 0;
                    int missed = 0;
                    for (int k = 80; k <= 125; k += 5)  // every 5% of interface size
                    {
                        double ui = k / 100.0;
                        using (Bitmap screen = DeathScreenOf(size.Width, size.Height, mark, ui, false))
                        using (DeathScreenShot shot = DeathScreen.Analyze(screen, 0, false))
                        {
                            double score = truth == DeathView.Summary ? shot.Summary.Score : shot.Died.Score;
                            if (score < worst)
                            {
                                worst = score;
                                worstAt = ui;
                            }
                            if (shot.View != truth) missed++;
                            if (shot.View == DeathView.Summary)
                            {
                                // How far the cut is from the panel, compared with the margin around it (8 reference pixels or more).
                                RectangleF panel = WhereGameDraws(DeathScreen.PanelRef, size.Width, size.Height, ui);
                                double margin = 8 * size.Height / (double)DeathScreen.RefHeight * ui;
                                edge = Math.Max(edge, Off(shot.PanelArea, panel) / margin);
                            }
                        }
                    }
                    string at = size.Width + "x" + size.Height + " " + mark.Name;
                    Console.WriteLine("    " + at + ": lowest likeness " + F2(worst) + " (interface at " + F2(worstAt) + ")" +
                                      (truth == DeathView.Summary ? "; the cut is off by at most " + Math.Round(edge * 100) + "% of the margin around the panel" : ""));
                    Equal(0, missed, at + ": recognized at every size");
                    Check(worst > 0.82, at + ": the likeness stays high between the sizes searched");
                    if (truth == DeathView.Summary) Check(edge < 1, at + ": the panel's edges are never cut off");
                }
            }

            // Kept at the top or the bottom of the window when its size isn't the window's own.
            foreach (Size size in new[] { new Size(1920, 1080), new Size(1600, 1200) })
            {
                foreach (int anchor in new[] { -1, 1 })
                {
                    foreach (double ui in new[] { 0.8, 1.25 })
                    {
                        foreach (ScreenMark mark in new[] { DeathScreen.SummaryTitle, DeathScreen.YouHaveDied })
                        {
                            DeathView truth = mark == DeathScreen.SummaryTitle ? DeathView.Summary : DeathView.YouHaveDied;
                            using (Bitmap screen = DeathScreenOf(size.Width, size.Height, mark, ui, false, anchor))
                            using (DeathScreenShot shot = DeathScreen.Analyze(screen, 0, false))
                            {
                                Equal(truth, shot.View, size.Width + "x" + size.Height + " " + mark.Name + " at " + F2(ui) + ", kept at the " + (anchor < 0 ? "top" : "bottom") + " (" + shot.Describe() + ")");
                            }
                        }
                    }
                }
            }

            // Small windows.
            foreach (Size size in new[] { new Size(800, 600), new Size(1024, 768), new Size(1366, 768) })
            {
                foreach (ScreenMark mark in new[] { DeathScreen.SummaryTitle, DeathScreen.YouHaveDied, null })
                {
                    DeathView truth = mark == null ? DeathView.Neither : mark == DeathScreen.SummaryTitle ? DeathView.Summary : DeathView.YouHaveDied;
                    using (Bitmap screen = DeathScreenOf(size.Width, size.Height, mark, 1, false))
                    using (DeathScreenShot shot = DeathScreen.Analyze(screen, 0, false))
                    {
                        Equal(truth, shot.View, size.Width + "x" + size.Height + ": " + (mark == null ? "neither" : mark.Name) + " (" + shot.Describe() + ")");
                    }
                }
            }

            // Where it's looked for; a tall window is checked quickly too (clicks wait for a check).
            Equal(1, DeathScreen.SearchAreas(DeathScreen.SummaryTitle, 0.96, 1920, 1080).Count, "16:9 at the window's own size: one place to look");
            Equal(3, DeathScreen.SearchAreas(DeathScreen.SummaryTitle, 0.45, 1080, 1920).Count, "a tall window, a small interface: the top, the middle and the bottom, apart");
            using (Bitmap tall = DeathScreenOf(1080, 1920, null, 1, false))
            {
                var watch = Stopwatch.StartNew();
                using (DeathScreenShot shot = DeathScreen.Analyze(tall, 0, false))
                {
                    long ms = watch.ElapsedMilliseconds;
                    Console.WriteLine("    a 1080x1920 (portrait) screenshot checked in " + ms + " ms");
                    Check(ms < 1500, "checked quickly");
                }
            }

            // The comparison: an exact copy is found where it is; a plain picture is like nothing.
            var rnd = new Random(3);
            var area = new GrayImage(40, 20);
            for (int i = 0; i < area.Px.Length; i++) area.Px[i] = rnd.Next(256);
            GrayImage part = area.Crop(new Rectangle(11, 6, 12, 5));
            Point at2;
            double best = DeathScreen.BestMatch(part, area, out at2);
            Check(best > 0.999 && at2 == new Point(11, 6), "an exact copy is found where it is: " + F2(best) + " at " + at2);
            Equal(0.0, DeathScreen.BestMatch(new GrayImage(12, 5), area, out at2), "a plain picture is like nothing");
            Check(DeathScreen.BestMatch(part, new GrayImage(40, 20), out at2) <= -1, "and there's nothing to compare on a plain screen");
        }

        static Bitmap LoadPicture(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var img = Image.FromStream(stream))
            {
                return new Bitmap(img);
            }
        }

        /// <summary>src drawn at (x, y), w x h, on a black canvas of cw x ch.</summary>
        static Bitmap Canvas(Bitmap src, int cw, int ch, int x, int y, int w, int h)
        {
            var b = new Bitmap(cw, ch, PixelFormat.Format24bppRgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.Clear(Color.Black);
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                g.DrawImage(src, x, y, w, h);
            }
            return b;
        }

        static Bitmap Jpeg(Bitmap src, long quality)
        {
            ImageCodecInfo codec = Array.Find(ImageCodecInfo.GetImageEncoders(), c => c.FormatID == ImageFormat.Jpeg.Guid);
            using (var p = new EncoderParameters(1))
            using (var ms = new MemoryStream())
            {
                p.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
                src.Save(ms, codec, p);
                ms.Position = 0;
                using (var img = Image.FromStream(ms)) return new Bitmap(img);
            }
        }

        /// <summary>
        /// tests.exe --frames DIR: 1.png to 5.png, frames of the game's death screen (not kept in
        /// the repository, 2000 x 1125). 1, 2 and 5 show YOU HAVE DIED, 3 and 4 the Death Summary.
        /// 2 and 3 are also checked at other sizes and shapes of window, and compressed.
        /// </summary>
        static void TestFrames(string dir)
        {
            var truth = new Dictionary<int, DeathView>
            {
                { 1, DeathView.YouHaveDied }, { 2, DeathView.YouHaveDied }, { 3, DeathView.Summary }, { 4, DeathView.Summary }, { 5, DeathView.YouHaveDied },
            };
            var margins = new Margins();
            // ui: the interface's size in that picture compared with the one it has at its height.
            Action<string, Bitmap, DeathView, double> look = (what, screen, expected, ui) =>
            {
                using (DeathScreenShot shot = DeathScreen.Analyze(screen, 0, false))
                {
                    Console.WriteLine("    " + what + ": " + shot.Describe());
                    margins.Add(shot, expected);
                    Equal(expected, shot.View, what);
                    if (expected == DeathView.Summary)
                    {
                        RectangleF panel = WhereGameDraws(DeathScreen.PanelRef, screen.Width, screen.Height, ui);
                        Check(Near(shot.PanelArea, panel, 3 + panel.Width * 0.01), what + ": the panel is cut where it is: " + shot.PanelArea + " for " + panel);
                    }
                }
            };
            for (int i = 1; i <= 5; i++)
            {
                string path = Path.Combine(dir, i + ".png");
                if (!File.Exists(path))
                {
                    Check(false, path + " is there");
                    continue;
                }
                using (Bitmap frame = LoadPicture(path))
                {
                    look("frame " + i, frame, truth[i], 1);
                    if (i != 2 && i != 3) continue;
                    foreach (Size size in new[] { new Size(1280, 720), new Size(1920, 1080), new Size(2560, 1440), new Size(3840, 2160) })
                    {
                        using (Bitmap b = Canvas(frame, size.Width, size.Height, 0, 0, size.Width, size.Height)) look("frame " + i + " at " + size.Width + "x" + size.Height, b, truth[i], 1);
                    }
                    // Other shapes: the frame centered, with black around it.
                    using (Bitmap b = Canvas(frame, 2560, 1080, 320, 0, 1920, 1080)) look("frame " + i + " ultrawide", b, truth[i], 1);
                    using (Bitmap b = Canvas(frame, 1920, 1200, 0, 60, 1920, 1080)) look("frame " + i + " 16:10", b, truth[i], 1080 / 1200.0);
                    using (Bitmap b = Canvas(frame, 1600, 1200, 0, 150, 1600, 900)) look("frame " + i + " 4:3", b, truth[i], 900 / 1200.0);
                    // The game's interface scale: everything bigger or smaller around the middle.
                    using (Bitmap b = Canvas(frame, 2000, 1125, -150, -84, 2300, 1294)) look("frame " + i + " interface 1.15x", b, truth[i], 1.15);
                    using (Bitmap b = Canvas(frame, 2000, 1125, 130, 73, 1740, 979)) look("frame " + i + " interface 0.87x", b, truth[i], 0.87);
                    using (Bitmap b = Jpeg(frame, 40)) look("frame " + i + " as a poor JPEG", b, truth[i], 1);
                    if (i == 2)
                    {
                        // The death screen gone: the banner painted over.
                        using (var b = new Bitmap(frame))
                        {
                            using (Graphics g = Graphics.FromImage(b))
                            using (var brush = new SolidBrush(Color.FromArgb(25, 12, 10))) g.FillRectangle(brush, 600, 700, 800, 130);
                            look("frame 2 without the banner", b, DeathView.Neither, 1);
                        }
                    }
                }
            }

            // Frames 2 and 3 at every interface size from 0.8 to 1.25 times the window's own.
            foreach (int i in new[] { 2, 3 })
            {
                string path = Path.Combine(dir, i + ".png");
                if (!File.Exists(path)) continue;
                using (Bitmap frame = LoadPicture(path))
                {
                    double worst = 1, worstAt = 0;
                    int missed = 0;
                    for (int k = 80; k <= 125; k++)
                    {
                        double ui = k / 100.0;
                        int w = (int)Math.Round(1920 * ui), h = (int)Math.Round(1080 * ui);
                        using (Bitmap b = Canvas(frame, 1920, 1080, (1920 - w) / 2, (1080 - h) / 2, w, h))
                        using (DeathScreenShot shot = DeathScreen.Analyze(b, 0, false))
                        {
                            margins.Add(shot, truth[i]);
                            double score = truth[i] == DeathView.Summary ? shot.Summary.Score : shot.Died.Score;
                            if (score < worst)
                            {
                                worst = score;
                                worstAt = ui;
                            }
                            if (shot.View != truth[i]) missed++;
                            if (shot.View == DeathView.Summary && truth[i] == DeathView.Summary)
                            {
                                RectangleF panel = WhereGameDraws(DeathScreen.PanelRef, 1920, 1080, ui);
                                Check(Near(shot.PanelArea, panel, 3 + panel.Width * 0.01), "frame " + i + " at " + F2(ui) + ": the panel is cut where it is: " + shot.PanelArea + " for " + panel);
                            }
                        }
                    }
                    Console.WriteLine("    frame " + i + " at every interface size: lowest likeness " + F2(worst) + " (at " + F2(worstAt) + ")");
                    Equal(0, missed, "frame " + i + " recognized at every interface size");
                }
            }
            margins.Report();
        }

        static void TestEngineDeathScreen()
        {
            using (var server = new MockDiscord())
            using (var ui = new Control())
            {
                IntPtr force = ui.Handle;
                var game = new IntPtr(4242);
                var gameRect = new Rectangle(1000, 500, 1280, 720);
                ScreenMark view = null;  // what the pretend game shows
                bool front = true;
                int captures = 0;
                int slowMs = 0;
                bool failCapture = false;
                bool blank = false;  // screenshots come out black
                double cover = 0;    // this much of the text is covered
                string log = Path.Combine(root, "engine-screen-client.txt");
                File.WriteAllText(log, D + "Generating level 10 area \"G1_4\" with seed 1\n");
                var s = new Settings();
                s.WebhookUrl = server.Url + "/api/webhooks/1/tok";
                s.Characters.Add("Hero");
                s.Characters.Add("Alt");
                s.LogPath = log;
                s.CaptureDelayMs = 50;
                var engine = new Engine(s, ui);
                try
                {
                    engine.FindGameWindow = () => game;
                    OneWindow(engine);  // and only that window, never a real one
                    engine.GameExe = h => null;  // a pretend window: no real game install behind it
                    engine.IsForeground = h => front && h == game;
                    engine.ClientRect = h => gameRect;
                    engine.CaptureScreen = (region, maxWidth) =>
                    {
                        Interlocked.Increment(ref captures);
                        if (slowMs > 0) Thread.Sleep(slowMs);
                        if (failCapture) throw new InvalidOperationException("no screen");
                        if (blank) return new Bitmap(region.Width, region.Height, PixelFormat.Format24bppRgb);
                        using (Bitmap screen = DeathScreenOf(gameRect.Width, gameRect.Height, view, 1, false))
                        {
                            if (cover > 0 && view != null) Covered(screen, WhereGameDraws(view.Where, gameRect.Width, gameRect.Height, 1), cover);
                            return screen.Clone(new Rectangle(region.X - gameRect.X, region.Y - gameRect.Y, region.Width, region.Height), PixelFormat.Format24bppRgb);
                        }
                    };
                    engine.DetectLog = () => null;
                    engine.DeathAnimationMs = 0;
                    engine.Start();
                    Check(Pump(() => !engine.Priming && engine.LogPath != null, 3000), "priming finished");
                    int x = gameRect.Left + 640, y = gameRect.Top + 600;
                    Action<ScreenMark> click = shows =>
                    {
                        view = shows;
                        engine.OnClick(x, y, false);
                        Check(Pump(() => !engine.Checking, 5000), "the click is checked");
                    };

                    // A death of yours isn't posted at the death: it's held until it's known how it ends,
                    // and its death screen is watched from the death on.
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    Death d = engine.Deaths[engine.Deaths.Count - 1];
                    Check(engine.Armed == d && engine.HookInstalled, "watched from the death on, with no wait");
                    Check(d.TextHeld && d.Status == Engine.WaitingStatus, "held, waiting for the Death Summary: " + d.Status);
                    Pump(() => false, 300);
                    Equal(0, server.Count, "nothing posted at the death");

                    // YOU HAVE DIED after a click: it wasn't the Death Summary button, so it keeps watching.
                    click(DeathScreen.YouHaveDied);
                    Equal(1, captures, "one screenshot for the click");
                    Check(engine.Armed == d && engine.HookInstalled, "YOU HAVE DIED: still watching");
                    Check(d.DeathScreenSeen, "the death screen was seen");
                    Pump(() => false, 200);
                    Equal(0, server.Count, "nothing posted");
                    Equal(Engine.WaitingStatus, d.Status, "the status doesn't change");

                    // The Death Summary: the death is posted with it, in one message, and the watching stops.
                    click(DeathScreen.SummaryTitle);
                    Equal(2, captures, "one screenshot per click");
                    Check(Pump(() => server.Count == 1, 5000), "the Death Summary is posted");
                    Equal("POST", server.Last.Method, "as the death's message");
                    Check(server.Last.BodyText.Contains("Hero fell in"), "which carries the death");
                    Check(server.Last.Part("files[0]") != null, "with the card");
                    byte[] png = server.Last.Shot;
                    Check(png != null, "with the picture");
                    if (png != null)
                    {
                        using (var bmp = new Bitmap(new MemoryStream(png)))
                        {
                            RectangleF panel = WhereGameDraws(DeathScreen.PanelRef, gameRect.Width, gameRect.Height, 1);
                            Check(Math.Abs(bmp.Width - panel.Width) <= 3 && Math.Abs(bmp.Height - panel.Height) <= 3, "the picture is the Death Summary panel: " + bmp.Width + "x" + bmp.Height);
                        }
                    }
                    Check(engine.Armed == null && !engine.HookInstalled, "watching stops after the Death Summary");
                    Check(Pump(() => d.Status == "Posted with the Death Summary", 2000), "status: " + d.Status);
                    engine.OnClick(x, y, false);
                    Pump(() => false, 300);
                    Equal(2, captures, "no more screenshots for that death");
                    Equal(1, server.Count, "and nothing more posted: one message for the death");

                    // Neither after a click: you resurrected without opening the Death Summary, so the
                    // watching stops and the death is posted as text now.
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    d = engine.Deaths[engine.Deaths.Count - 1];
                    Check(engine.Armed == d && d.Status == Engine.WaitingStatus, "second death watched: " + d.Status);
                    click(DeathScreen.YouHaveDied);
                    Check(engine.Armed == d, "still watching");
                    Pump(() => false, 200);
                    Equal(1, server.Count, "not posted while on the death screen");
                    click(null);
                    Check(engine.Armed == null && !engine.HookInstalled, "neither: you resurrected, so the watching stops");
                    Check(Pump(() => server.Count == 2, 5000), "and the death is posted now");
                    Check(server.Last.Method == "POST" && server.Last.Shot == null && server.Last.BodyText.Contains("Hero fell in"), "as text");
                    Check(Pump(() => d.Status == Engine.ResurrectedStatus, 2000), "the death says so, and why there's no Death Summary: " + d.Status);
                    Pump(() => false, 200);
                    Equal(2, server.Count, "posted once");

                    // Right after the death, neither means the death screen isn't up yet.
                    engine.DeathAnimationMs = 60000;
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    d = engine.Deaths[engine.Deaths.Count - 1];
                    Check(engine.Armed == d, "third death watched");
                    click(null);
                    Check(engine.Armed == d && engine.HookInstalled, "neither during the death animation: still watching");
                    Check(d.Status == Engine.WaitingStatus, "and not posted: " + d.Status);
                    click(DeathScreen.YouHaveDied);
                    // A click on the game's Death Screen Visibility box hides the death screen: not resurrecting.
                    RectangleF visBox = WhereGameDraws(DeathScreen.VisibilityBoxRef, gameRect.Width, gameRect.Height, 1);
                    view = null;
                    engine.OnClick(gameRect.Left + (int)(visBox.X + visBox.Width / 2), gameRect.Top + (int)(visBox.Y + visBox.Height / 2), false);
                    Check(Pump(() => !engine.Checking, 5000), "the click is checked");
                    Check(engine.Armed == d && engine.HookInstalled, "neither after a click on Death Screen Visibility: still watching");
                    Check(d.Status == Engine.WaitingStatus, "and not posted: " + d.Status);
                    Equal(2, server.Count, "nothing posted meanwhile");
                    click(null);
                    Check(engine.Armed == null, "once the death screen was seen, neither means you resurrected, however soon");
                    Check(Pump(() => server.Count == 3, 5000) && server.Last.Shot == null && server.Last.BodyText.Contains("Hero"), "and the death is posted as text");
                    engine.DeathAnimationMs = 0;

                    // Clicks that don't count: software-generated, outside the game, with the game in the
                    // background, the click that brings the game to the front.
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    d = engine.Deaths[engine.Deaths.Count - 1];
                    Check(engine.Armed == d && d.Status == Engine.WaitingStatus, "fourth death watched: " + d.Status);
                    int before = captures;
                    view = null;
                    engine.OnClick(x, y, true);
                    engine.OnClick(gameRect.Right + 50, y, false);
                    engine.OnClick(x, y, false, new IntPtr(777));
                    front = false;
                    engine.OnClick(x, y, false);
                    front = true;
                    Pump(() => false, 300);
                    Equal(before, captures, "none of those take a screenshot");
                    Check(engine.Armed == d && d.Status == Engine.WaitingStatus, "or stop the watching, or post the death");

                    // Clicks while one is being looked at don't take more screenshots.
                    s.CaptureDelayMs = 300;
                    view = DeathScreen.YouHaveDied;
                    engine.OnClick(x, y, false);
                    engine.OnClick(x, y, false);
                    engine.OnClick(x, y, false);
                    Pump(() => !engine.Checking, 5000);
                    Equal(before + 1, captures, "one screenshot for three quick clicks");
                    s.CaptureDelayMs = 50;

                    // The game isn't in front any more when the screenshot is due: skipped, still watching.
                    engine.OnClick(x, y, false);
                    front = false;
                    Pump(() => !engine.Checking, 5000);
                    front = true;
                    Equal(before + 1, captures, "no screenshot when the game lost focus");
                    Check(engine.Armed == d, "still watching");

                    // A screenshot that fails: said so, still watching, and the next click tries again.
                    failCapture = true;
                    click(DeathScreen.SummaryTitle);
                    failCapture = false;
                    Check(engine.LastError != null && engine.LastError.StartsWith("Screenshot failed"), "a failed screenshot is reported: " + engine.LastError);
                    Check(engine.Armed == d, "still watching after it");
                    click(DeathScreen.YouHaveDied);
                    Check(engine.LastError == null, "the next screenshot that works clears it: " + engine.LastError);

                    // Can't tell: nothing is concluded, the watching goes on. DEATH SUMMARY half hidden (a
                    // tooltip over it) isn't taken for resurrecting, nor posted.
                    cover = 0.5;
                    click(DeathScreen.SummaryTitle);
                    cover = 0;
                    Check(engine.Armed == d && engine.HookInstalled && d.Shots == 0 && !d.RecapPending, "DEATH SUMMARY half hidden: still watching, no screenshot kept");
                    Pump(() => false, 200);
                    Equal(3, server.Count, "and nothing posted");
                    Equal(Engine.WaitingStatus, d.Status, "the death still waits");
                    // One blank screenshot may be a black frame of the game. Two in a row, it's how
                    // screenshots come out (exclusive fullscreen): the Death Summary can't be seen, so the
                    // watching stops, the death is posted as text, and the app says how to fix it.
                    blank = true;
                    click(null);
                    Check(engine.Armed == d && engine.LastError == null && d.Status == Engine.WaitingStatus, "a blank screenshot: still watching, nothing said yet");
                    click(null);
                    blank = false;
                    Check(engine.Armed == null && !engine.HookInstalled, "two in a row: the watching stops");
                    Equal(Engine.BlankProblem, engine.LastError, "and it says how to fix it");
                    Check(Pump(() => server.Count == 4, 5000) && server.Last.Shot == null && server.Last.BodyText.Contains("Hero"), "the death is posted as text");
                    Check(Pump(() => d.Status == "Posted", 2000) && engine.LastError == Engine.BlankProblem, "the post that worked doesn't clear the screenshot problem: " + engine.LastError);

                    // The next death is watched as usual. The problem is said until a screenshot isn't blank.
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    d = engine.Deaths[engine.Deaths.Count - 1];
                    Check(engine.Armed == d && engine.HookInstalled, "watched");
                    Equal(Engine.BlankProblem, engine.LastError, "a new death doesn't clear the screenshot problem");
                    click(DeathScreen.YouHaveDied);
                    Check(engine.Armed == d && engine.LastError == null, "a screenshot that isn't blank clears it");

                    // The watching ends while a screenshot is being checked: its result is dropped, and the
                    // death, which left the death screen without its Death Summary, is posted as text.
                    slowMs = 400;
                    int c0 = captures;
                    view = DeathScreen.SummaryTitle;
                    engine.OnClick(x, y, false);
                    Check(Pump(() => captures > c0, 3000), "a screenshot is being taken");
                    Append(log, D + "Generating level 10 area \"G1_4\" with seed 5\n");
                    engine.PollNow();
                    Check(engine.Armed == null && !engine.Checking, "leaving the death screen stops the watching");
                    Check(Pump(() => server.Count == 5, 5000), "left the death screen: the death is posted");
                    Pump(() => false, 800);
                    slowMs = 0;
                    Equal(5, server.Count, "and the late screenshot isn't posted");
                    Check(server.Last.Shot == null && d.Shots == 0 && d.Status == "Posted", "the death is a text post: " + d.Status);

                    // The death's text post (when you resurrect) fails: said.
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    Death failedText = engine.Deaths[engine.Deaths.Count - 1];
                    Check(engine.Armed == failedText && failedText.TextHeld && failedText.Status == Engine.WaitingStatus, "held and watched: " + failedText.Status);
                    int f0 = server.Count;
                    Pump(() => false, 300);
                    Equal(f0, server.Count, "nothing posted at the death");
                    server.FailNext = 500;
                    click(null);
                    Check(Pump(() => failedText.Failed, 5000), "the text post failed");
                    Check(engine.LastError != null && failedText.Status.StartsWith("Failed"), "and it's said: " + failedText.Status);
                    Pump(() => false, 300);
                    Equal(f0 + 1, server.Count, "one text post tried");
                    Check(server.Last.Shot == null && server.Last.BodyText.Contains("Hero"), "the failed post was the death's text");
                    // The next death's Death Summary is opened. While it's being posted, the death can't be
                    // posted again: that message carries the death.
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    d = engine.Deaths[engine.Deaths.Count - 1];
                    int sent = server.Count;
                    server.DelayMs = 500;
                    click(DeathScreen.SummaryTitle);
                    Check(d.RecapPending && d.Status == "Adding the Death Summary...", "the Death Summary is being posted: " + d.Status);
                    engine.Retry(d);
                    Check(!d.PostPending, "Post it again does nothing meanwhile");
                    Check(Pump(() => !d.RecapPending, 5000), "the Death Summary is posted");
                    server.DelayMs = 0;
                    Pump(() => false, 300);
                    Equal(sent + 1, server.Count, "one message for that death");
                    Check(server.Last.Method == "POST" && server.Last.Shot != null && server.Last.BodyText.Contains("Hero"), "the Death Summary, with the death");
                    Check(!d.Failed && d.Status == "Posted with the Death Summary", "status: " + d.Status);
                    Check(engine.LastError == null, "and the post that worked clears the last problem");
                    // Post it again: the failed death is posted as text.
                    engine.Retry(failedText);
                    Check(Pump(() => server.Count == sent + 2, 5000) && server.Last.Shot == null && server.Last.BodyText.Contains("Hero"), "Post it again: posted as text");
                    Check(Pump(() => failedText.Status == Engine.ResurrectedStatus, 2000) && !failedText.Failed, "not failed any more: " + failedText.Status);

                    // The death's one message, with its Death Summary, fails: said, and Post it again posts
                    // the death as text.
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    d = engine.Deaths[engine.Deaths.Count - 1];
                    sent = server.Count;
                    server.FailNext = 500;
                    click(DeathScreen.SummaryTitle);
                    Check(Pump(() => d.Failed, 5000) && d.Status.StartsWith("Failed: HTTP 500"), "the Death Summary post failed: " + d.Status);
                    Check(engine.LastError != null && engine.Armed == null, "said, and the watching is over");
                    Pump(() => false, 300);
                    Equal(sent + 1, server.Count, "tried once");
                    engine.Retry(d);
                    Check(Pump(() => server.Count == sent + 2, 5000) && server.Last.Shot == null && server.Last.BodyText.Contains("Hero"), "Post it again: posted as text");
                    Check(Pump(() => d.Status == "Posted", 2000) && !d.Failed && engine.LastError == null, "posted, the problem cleared: " + d.Status);

                    // The watched character is removed from your characters while a screenshot is being
                    // checked: the watching stops, the late screenshot is dropped, and the death, no
                    // longer yours, isn't posted as text either.
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    d = engine.Deaths[engine.Deaths.Count - 1];
                    Check(engine.Armed == d && d.Status == Engine.WaitingStatus, "watched: " + d.Status);
                    int k = server.Count;
                    slowMs = 400;
                    c0 = captures;
                    view = DeathScreen.SummaryTitle;
                    engine.OnClick(x, y, false);
                    Check(Pump(() => captures > c0, 3000), "a screenshot is being taken");
                    s.Characters.Remove("Hero");
                    engine.ApplySettings(s);
                    Check(engine.Armed == null && !engine.Checking && !engine.HookInstalled, "no longer your character: the watching stops");
                    Pump(() => false, 800);
                    slowMs = 0;
                    Equal(k, server.Count, "neither the late screenshot nor the text is posted");
                    Check(d.Shots == 0 && !d.RecapPending && d.Status == "Not posted", "and it says so: " + d.Status);
                    s.Characters.Add("Hero");
                    engine.ApplySettings(s);

                    // A death waits for its Death Summary, or is posted as text when it ends without one.
                    int n = server.Count;
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    d = engine.Deaths[engine.Deaths.Count - 1];
                    Pump(() => false, 300);
                    Equal(n, server.Count, "nothing posted at the death");
                    Equal(Engine.WaitingStatus, d.Status, "it waits for the Death Summary");
                    click(DeathScreen.SummaryTitle);
                    Check(Pump(() => server.Count == n + 1, 5000), "the Death Summary is posted");
                    Equal("POST", server.Last.Method, "as the death's message");
                    Check(server.Last.Shot != null && server.Last.BodyText.Contains("Hero"), "with the picture and the death");
                    Check(Pump(() => d.Status == "Posted with the Death Summary", 2000), "status: " + d.Status);

                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    d = engine.Deaths[engine.Deaths.Count - 1];
                    click(DeathScreen.YouHaveDied);
                    Equal(n + 1, server.Count, "still waiting on the death screen");
                    click(null);
                    Check(Pump(() => server.Count == n + 2, 5000), "resurrected without it: posted as text now");
                    Check(server.Last.Method == "POST" && server.Last.Shot == null && server.Last.BodyText.Contains("Hero"), "a text post");
                    Check(Pump(() => d.Status == Engine.ResurrectedStatus, 2000), "status: " + d.Status);

                    // Screenshots come out blank: the Death Summary can't be seen, so after two in a row the
                    // death is posted as text at once, and the problem is still said after that post.
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    d = engine.Deaths[engine.Deaths.Count - 1];
                    blank = true;
                    click(null);
                    Check(engine.Armed == d && server.Count == n + 2, "one blank screenshot: still waiting");
                    click(null);
                    Check(Pump(() => server.Count == n + 3, 5000), "two: posted as text now");
                    Check(server.Last.Shot == null && server.Last.BodyText.Contains("Hero"), "a text post");
                    Check(Pump(() => d.Status == "Posted", 2000) && engine.Armed == null, "and not watched any more: " + d.Status);
                    Equal(Engine.BlankProblem, engine.LastError, "the post that worked doesn't hide the screenshot problem");
                    // The next death, screenshots still blank and the problem already said: the same.
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    d = engine.Deaths[engine.Deaths.Count - 1];
                    click(null);
                    click(null);
                    blank = false;
                    Check(Pump(() => server.Count == n + 4, 5000) && engine.Armed == null, "the next death too");
                    n += 2;

                    // Leaving the death screen, running out of time, the next death, a game restart, reading
                    // the game log again: posted as text too.
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    Append(log, D + "Generating level 10 area \"G1_4\" with seed 6\n");
                    engine.PollNow();
                    Check(Pump(() => server.Count == n + 3, 5000), "left the death screen: posted as text");
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    s.ArmTimeoutS = 0;
                    Pump(() => false, 30);
                    engine.PollNow();
                    s.ArmTimeoutS = 600;
                    Check(Pump(() => server.Count == n + 4, 5000) && engine.Armed == null, "no Death Summary in time: posted as text");
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    Death first = engine.Deaths[engine.Deaths.Count - 1];
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    Check(Pump(() => server.Count == n + 5, 5000), "the next death: the one before is posted as text");
                    Check(Pump(() => first.Status == "Posted", 2000) && engine.Armed != null && engine.Armed != first, "and the new one is watched");
                    Append(log, "2026/12/02 18:05:00 ***** LOG FILE OPENING *****\n");
                    engine.PollNow();
                    Check(Pump(() => server.Count == n + 6, 5000), "a game restart: posted as text");
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    d = engine.Deaths[engine.Deaths.Count - 1];
                    Check(engine.Armed == d && d.Status == Engine.WaitingStatus, "watched");
                    string log2 = Path.Combine(root, "engine-screen-client-2.txt");
                    File.Copy(log, log2, true);
                    s.LogPath = log2;
                    engine.ApplySettings(s);
                    Check(engine.Armed == null && !engine.HookInstalled, "another game log chosen: the watching stops");
                    Check(Pump(() => server.Count == n + 7, 5000) && server.Last.Shot == null && server.Last.BodyText.Contains("Hero"), "reading the game log again: posted as text");
                    Check(Pump(() => !engine.Priming && engine.LogPath == log2, 3000), "and the other log is followed");
                    Check(Pump(() => d.Status == "Posted", 2000), "status: " + d.Status);
                    log = log2;

                    // Another of your characters dies while one death is watched: its Death Summary can't
                    // be watched for too, so it's posted as text at once.
                    Append(log, D + "Generating level 10 area \"G1_4\" with seed 8\n");
                    engine.PollNow();
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    Death hero = engine.Deaths[engine.Deaths.Count - 1];
                    Check(engine.Armed == hero && hero.Status == Engine.WaitingStatus, "Hero's death is watched");
                    int m = server.Count;
                    Append(log, P + ": Alt has been slain.\n");
                    engine.PollNow();
                    Check(Pump(() => server.Count == m + 1, 5000), "Alt's death is posted as text at once");
                    Check(server.Last.BodyText.Contains("Alt") && server.Last.Shot == null, "a text post of Alt's death");
                    Check(engine.Armed == hero && hero.Status == Engine.WaitingStatus, "Hero's death is still watched");

                    // A name not known yet dies there too (someone else, most likely), and you say it's
                    // yours: posted as text now, as it isn't watched for its Death Summary.
                    Append(log, P + ": Mystery has been slain.\n");
                    engine.PollNow();
                    Death mystery = engine.Deaths[engine.Deaths.Count - 1];
                    Pump(() => false, 200);
                    Equal(m + 1, server.Count, "not posted");
                    engine.MakeMine("Mystery", mystery);
                    Check(Pump(() => server.Count == m + 2, 5000) && server.Last.BodyText.Contains("Mystery"), "said to be yours: posted as text");
                    Check(engine.Armed == hero, "Hero's death is still the one watched");
                    click(null);
                    Check(Pump(() => server.Count == m + 3, 5000) && server.Last.BodyText.Contains("Hero"), "and Hero's, resurrected without the Death Summary, as text");

                    // A death whose Death Summary was its only message, taken back as another player's,
                    // then said to be yours again: posted again, as text (the screenshot is gone).
                    Append(log, D + "Generating level 10 area \"G1_4\" with seed 9\n");
                    engine.PollNow();
                    Append(log, P + ": Alt has been slain.\n");
                    engine.PollNow();
                    Death alt = engine.Deaths[engine.Deaths.Count - 1];
                    Check(engine.Armed == alt, "Alt's death is watched");
                    click(DeathScreen.SummaryTitle);
                    Check(Pump(() => alt.Status == "Posted with the Death Summary", 5000), "its Death Summary is its message: " + alt.Status);
                    int deleted = server.DeletedCount;
                    engine.MakeOther("Alt");
                    // Both of Alt's deaths are taken back: the text post above, and this one.
                    Check(Pump(() => alt.Status == "Removed from Discord: another player" && server.DeletedCount == deleted + 2, 5000), "said to be another player's: taken back: " + alt.Status);
                    m = server.Count;
                    engine.MakeMine("Alt", null);
                    Check(Pump(() => server.Count == m + 2, 5000), "said to be yours again: both posted again");
                    Check(server.All.GetRange(m, 2).TrueForAll(r => r.BodyText.Contains("Alt") && r.Shot == null), "as text");

                    // Taken back and said to be yours again while its Death Summary is being posted: that
                    // message carries the death, so it isn't posted again as text.
                    Append(log, D + "Generating level 10 area \"G1_4\" with seed 11\n");
                    engine.PollNow();
                    Append(log, P + ": Alt has been slain.\n");
                    engine.PollNow();
                    alt = engine.Deaths[engine.Deaths.Count - 1];
                    Check(engine.Armed == alt, "Alt's death is watched");
                    Pump(() => false, 300);
                    m = server.Count;
                    deleted = server.DeletedCount;
                    server.DelayMs = 500;
                    click(DeathScreen.SummaryTitle);
                    Check(alt.RecapPending && Pump(() => server.Count == m + 1, 3000), "its Death Summary is being sent");
                    engine.MakeOther("Alt");
                    engine.MakeMine("Alt", alt);
                    Equal("Adding the Death Summary...", alt.Status, "said to be yours again meanwhile");
                    Check(Pump(() => !alt.RecapPending, 5000), "the Death Summary is posted");
                    server.DelayMs = 0;
                    Pump(() => false, 500);
                    Equal(m + 1, server.Count, "one message for that death");
                    Check(server.Last.Shot != null && alt.Status == "Posted with the Death Summary", "the Death Summary: " + alt.Status);
                    Equal(deleted, server.DeletedCount, "nothing deleted");

                    // A death not on Discord yet (watched for its Death Summary) taken back as another
                    // player's: the watching stops, and there's nothing to remove. Said to be yours again:
                    // posted as text right away, as it isn't watched any more.
                    s.Characters.Add("Spare");
                    engine.ApplySettings(s);
                    Append(log, D + "Generating level 10 area \"G1_4\" with seed 12\n");
                    engine.PollNow();
                    Append(log, P + ": Spare has been slain.\n");
                    engine.PollNow();
                    Death spare = engine.Deaths[engine.Deaths.Count - 1];
                    Check(engine.Armed == spare && spare.Status == Engine.WaitingStatus, "Spare's death is watched: " + spare.Status);
                    m = server.Count;
                    deleted = server.DeletedCount;
                    engine.MakeOther("Spare");
                    Check(spare.Retracted && engine.Armed == null && !engine.HookInstalled, "taken back: the watching stops");
                    Pump(() => false, 300);
                    Check(spare.Status == "Other player, not posted" && server.Count == m && server.DeletedCount == deleted, "nothing posted or removed: " + spare.Status);
                    engine.MakeMine("Spare", null);
                    Check(!spare.Retracted && engine.Armed == null, "said to be yours again: not watched again");
                    Check(Pump(() => server.Count == m + 1, 5000) && server.Last.BodyText.Contains("Spare") && server.Last.Shot == null, "posted as text right away");
                    Check(Pump(() => spare.Status == "Posted", 2000), "status: " + spare.Status);
                    Pump(() => false, 300);
                    Equal(m + 1, server.Count, "once");

                    // Taken back as another player's while its Death Summary is being sent, and the send
                    // fails: it's another player's death that never got to Discord, not a failed post.
                    s.Characters.Add("Lender");
                    engine.ApplySettings(s);
                    Append(log, D + "Generating level 10 area \"G1_4\" with seed 13\n");
                    engine.PollNow();
                    Append(log, P + ": Lender has been slain.\n");
                    engine.PollNow();
                    Death lender = engine.Deaths[engine.Deaths.Count - 1];
                    Check(engine.Armed == lender && lender.Character == "Lender", "Lender's death is watched");
                    Pump(() => false, 300);
                    m = server.Count;
                    deleted = server.DeletedCount;
                    string failNote = null;
                    Action<string, bool> onNote = (message, isError) => { if (isError) failNote = message; };
                    engine.Notify += onNote;
                    server.DelayMs = 500;
                    server.FailNext = 500;
                    click(DeathScreen.SummaryTitle);
                    Check(lender.RecapPending && Pump(() => server.Count == m + 1, 3000), "its Death Summary is being sent");
                    engine.MakeOther("Lender");
                    Check(Pump(() => !lender.RecapPending, 5000) && Pump(() => lender.Status == "Other player, not posted", 3000), "the send failed meanwhile: another player's, not posted: " + lender.Status);
                    server.DelayMs = 0;
                    engine.Notify -= onNote;
                    Check(!lender.Failed && failNote == null && (engine.LastError == null || !engine.LastError.Contains("HTTP 500")), "not a failed post: no red row, no balloon, no last problem");
                    Equal(deleted, server.DeletedCount, "nothing to remove");
                    engine.MakeMine("Lender", null);
                    Check(Pump(() => server.Count == m + 2, 5000) && server.Last.Shot == null && server.Last.BodyText.Contains("Lender"), "said to be yours again: posted as text");
                    Check(Pump(() => lender.Status == "Posted", 2000), "status: " + lender.Status);

                    // The same with its text post: you resurrected without opening the Death Summary, and
                    // the death is taken back while its text is being sent, which fails.
                    s.Characters.Add("Borrower");
                    engine.ApplySettings(s);
                    Append(log, D + "Generating level 10 area \"G1_4\" with seed 14\n");
                    engine.PollNow();
                    Append(log, P + ": Borrower has been slain.\n");
                    engine.PollNow();
                    Death borrower = engine.Deaths[engine.Deaths.Count - 1];
                    Check(engine.Armed == borrower && borrower.Character == "Borrower", "Borrower's death is watched");
                    Pump(() => false, 300);
                    m = server.Count;
                    deleted = server.DeletedCount;
                    failNote = null;
                    engine.Notify += onNote;
                    server.DelayMs = 500;
                    server.FailNext = 500;
                    click(null);
                    Check(Pump(() => server.Count == m + 1, 3000) && borrower.PostPending && server.Last.Shot == null, "you resurrected: its text is being sent");
                    engine.MakeOther("Borrower");
                    Check(Pump(() => !borrower.PostPending, 5000) && Pump(() => borrower.Status == "Other player, not posted", 3000), "the send failed meanwhile: another player's, not posted: " + borrower.Status);
                    server.DelayMs = 0;
                    engine.Notify -= onNote;
                    Check(!borrower.Failed && failNote == null && (engine.LastError == null || !engine.LastError.Contains("HTTP 500")), "not a failed post: no red row, no balloon, no last problem");
                    Equal(deleted, server.DeletedCount, "nothing to remove");

                    // No webhook: a death is still watched, and says it isn't posted. Opening its Death
                    // Summary leaves it failed, so Post it again posts it as text once there's a webhook.
                    string savedHook = s.WebhookUrl;
                    s.WebhookUrl = "";
                    engine.ApplySettings(s);
                    n = server.Count;
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    d = engine.Deaths[engine.Deaths.Count - 1];
                    Check(engine.Armed == d && d.TextHeld && !d.Failed && d.Status == Engine.NoWebhookStatus, "no webhook: watched, and it says it isn't posted: " + d.Status);
                    s.WebhookUrl = savedHook;
                    engine.ApplySettings(s);
                    Check(engine.Armed == d && d.Status == Engine.WaitingStatus, "a webhook set while it's watched: it waits for the Death Summary: " + d.Status);
                    s.WebhookUrl = "";
                    engine.ApplySettings(s);
                    Check(engine.Armed == d && d.Status == Engine.NoWebhookStatus, "and cleared again: " + d.Status);
                    click(DeathScreen.SummaryTitle);
                    Check(Pump(() => d.Failed, 5000) && d.Status == Engine.NoWebhookStatus && engine.Armed == null && !d.RecapPending, "the Death Summary opened: not posted, and failed: " + d.Status);
                    Pump(() => false, 300);
                    Equal(n, server.Count, "nothing sent without a webhook");
                    s.WebhookUrl = savedHook;
                    engine.ApplySettings(s);
                    engine.Retry(d);
                    Check(Pump(() => server.Count == n + 1 && d.Status == "Posted", 5000) && !d.Failed, "Post it again once there's a webhook: posted: " + d.Status);
                    Check(server.Last.Shot == null && server.Last.BodyText.Contains("Hero"), "as text");

                    // No webhook, and paused while the death is watched: it says it isn't posted because of
                    // the pause, as it does with a webhook.
                    s.WebhookUrl = "";
                    engine.ApplySettings(s);
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    d = engine.Deaths[engine.Deaths.Count - 1];
                    Check(engine.Armed == d && d.Status == Engine.NoWebhookStatus, "no webhook: watched: " + d.Status);
                    engine.Paused = true;
                    Check(engine.Armed == null && d.Status == "Not posted (paused)" && !d.Failed, "paused: it says so: " + d.Status);
                    engine.Paused = false;
                    s.WebhookUrl = savedHook;
                    engine.ApplySettings(s);

                    // Paused while a death is watched: the watching stops, and it isn't posted.
                    n = server.Count;
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    d = engine.Deaths[engine.Deaths.Count - 1];
                    Check(engine.Armed == d, "watched");
                    engine.Paused = true;
                    Check(engine.Armed == null && !engine.HookInstalled, "pausing stops the watching");
                    Pump(() => false, 300);
                    Equal(n, server.Count, "paused: not posted");
                    Equal("Not posted (paused)", d.Status, "and it says why");
                    // A death while paused: neither watched nor posted.
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    Death whilePaused = engine.Deaths[engine.Deaths.Count - 1];
                    Check(whilePaused != d && engine.Armed == null && !engine.HookInstalled, "a death while paused isn't watched");
                    Pump(() => false, 300);
                    Check(server.Count == n && whilePaused.Status == "Not posted (paused)", "nor posted: " + whilePaused.Status);
                    engine.Paused = false;
                    Pump(() => false, 300);
                    Check(server.Count == n && engine.Armed == null, "unpausing doesn't post the deaths of the pause");

                    // Quitting while a screenshot is being checked: the screenshot is dropped, and the death
                    // is posted as text before the app ends, so it still gets to Discord.
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    Death w = engine.Armed;
                    Check(w != null && w.Status == Engine.WaitingStatus, "watched");
                    slowMs = 400;
                    c0 = captures;
                    view = DeathScreen.SummaryTitle;
                    engine.OnClick(x, y, false);
                    Check(Pump(() => captures > c0, 3000), "a screenshot is being taken");
                    server.DelayMs = 600;  // Discord is slow to answer
                    engine.Dispose();  // quitting
                    server.DelayMs = 0;
                    Equal(n + 1, server.Count, "quit meanwhile: the death is sent before quitting finishes");
                    Check(w.MessageId != null, "and Discord's answer is waited for");
                    Check(server.Last.Shot == null && server.Last.BodyText.Contains("Hero"), "as text");
                    Pump(() => false, 800);
                    slowMs = 0;
                    Equal(n + 1, server.Count, "and the late screenshot isn't posted");
                    Check(w.Shots == 0 && !w.RecapPending && !w.TextHeld, "nor looked at: " + w.Status);
                }
                finally
                {
                    engine.Dispose();
                }
            }
        }

        // --- engine -------------------------------------------------------------------------

        static void TestEngine()
        {
            using (var server = new MockDiscord())
            using (var ui = new Control())
            {
                IntPtr force = ui.Handle;
                // A pretend game window: no real window or screen capture is involved here
                // (TestCapture covers real captures).
                var gameRect = new Rectangle(1000, 500, 1280, 720);
                var captured = new List<Rectangle>();
                ScreenMark shows = DeathScreen.SummaryTitle;  // what the pretend game shows after a click
                string log = Path.Combine(root, "engine-client.txt");
                File.WriteAllText(log, D + "Generating level 10 area \"G1_4\" with seed 1\n");
                var s = new Settings();
                s.WebhookUrl = server.Url + "/api/webhooks/1/tok";
                s.Characters.Add("Hero");
                s.LogPath = log;
                s.CaptureDelayMs = 150;
                var engine = new Engine(s, ui);
                try
                {
                    bool foreground = true;
                    engine.FindGameWindow = () => new IntPtr(4242);
                    OneWindow(engine);  // and only that window, never a real one
                    engine.GameExe = h => null;  // a pretend window: no real game install behind it
                    engine.IsForeground = h => foreground && h == new IntPtr(4242);
                    engine.ClientRect = h => gameRect;
                    engine.CaptureScreen = (region, maxWidth) =>
                    {
                        lock (captured) captured.Add(region);
                        using (Bitmap screen = DeathScreenOf(gameRect.Width, gameRect.Height, shows, 1, false))
                        {
                            return screen.Clone(new Rectangle(region.X - gameRect.X, region.Y - gameRect.Y, region.Width, region.Height), PixelFormat.Format24bppRgb);
                        }
                    };
                    engine.DetectLog = () => null;
                    engine.DeathAnimationMs = 0;
                    int settingsChanges = 0;
                    engine.SettingsChanged += () => settingsChanges++;
                    engine.Start();
                    Check(Pump(() => !engine.Priming && engine.LogPath != null, 3000), "priming finished");
                    Equal("Watching for deaths", engine.Headline, "headline");
                    // A text post (no picture) of a character's death, as the last message.
                    Func<string, bool> textPost = name => server.Last != null && server.Last.Method == "POST" && server.Last.Shot == null && server.Last.BodyText.Contains(name);

                    // A death of yours isn't posted at the death: it waits to see how the death ends.
                    Append(log, D + "Generating level 65 area \"MapDecay\" with seed 2\n" + P + "[SCENE] Set Source [Decay]\n" + P + ": Hero has been slain.\n");
                    engine.PollNow();
                    Death d = engine.Deaths.Count > 0 ? engine.Deaths[engine.Deaths.Count - 1] : null;
                    Check(d != null && d.Character == "Hero" && d.Number == 1 && d.Owner == DeathOwner.Mine, "death recorded");
                    Check(engine.Armed == d && engine.HookInstalled, "armed with the mouse hook installed");
                    Pump(() => false, 300);
                    Equal(0, server.Count, "nothing posted at the death");
                    Check(d.TextHeld && d.Status == Engine.WaitingStatus, "it waits for the Death Summary: " + d.Status);
                    Equal("Watching your death screen for the Death Summary", engine.Headline, "headline while watching");

                    Rectangle area = gameRect;
                    int bx = area.Left + area.Width / 2, by = area.Top + area.Height / 2;
                    engine.OnClick(bx, by, true);
                    engine.OnClick(area.Right + 50, area.Top + 5, false);
                    foreground = false;
                    engine.OnClick(bx, by, false);
                    foreground = true;
                    Pump(() => false, 400);
                    Equal(0, server.Count, "injected, outside and background clicks ignored");
                    Equal(0, d.Shots, "no screenshot yet");

                    // The Death Summary opened: the death is posted then, as one message with the screenshot.
                    engine.OnClick(bx, by, false);
                    Check(Pump(() => server.Count == 1, 5000), "posted after a real click on the Death Summary button");
                    MockDiscord.Req r = server.Last;
                    Equal("POST", r.Method, "one new message, not an edit");
                    Equal("/api/webhooks/1/tok?wait=true", r.Target, "to the webhook");
                    Check(r.BodyText.Contains("fell in Decay"), "the message carries the death's text");
                    Check(r.BodyText.Contains("attachment://death-summary.png"), "embed shows the image");
                    byte[] png = r.Shot;
                    Check(png != null && png.Length > 0, "png part present");
                    if (png != null)
                    {
                        using (var bmp = new Bitmap(new MemoryStream(png)))
                        {
                            RectangleF panel = WhereGameDraws(DeathScreen.PanelRef, gameRect.Width, gameRect.Height, 1);
                            Check(Math.Abs(bmp.Width - panel.Width) <= 3, "the image is the Death Summary panel: " + bmp.Width);
                        }
                    }
                    Equal(1, captured.Count, "one capture");
                    Equal(gameRect, captured.Count > 0 ? captured[0] : Rectangle.Empty, "of the whole game window");
                    Check(engine.Armed == null && !engine.HookInstalled, "disarmed after the screenshot, hook removed");
                    Pump(() => d.Status == "Posted with the Death Summary", 2000);
                    Equal("Posted with the Death Summary", d.Status, "status after the screenshot");
                    Check(d.RecapMessageId != null && d.MessageId == null, "that message is the death's only one");
                    engine.OnClick(bx, by, false);
                    Pump(() => false, 300);
                    Equal(1, server.Count, "only one screenshot per death, and one message");

                    // Respawn before clicking: disarmed, nothing captured; the death is posted as text then.
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    d = engine.Deaths[engine.Deaths.Count - 1];
                    Check(engine.Armed == d, "armed again");
                    engine.DeathAnimationMs = 60000;
                    shows = null;
                    engine.OnClick(area.Left + 5, area.Top + 5, false);
                    Pump(() => !engine.Checking, 5000);
                    Check(engine.Armed == d, "a click right after the death, before the death screen is up, doesn't stop the watching");
                    engine.DeathAnimationMs = 0;
                    shows = DeathScreen.SummaryTitle;
                    Pump(() => false, 300);
                    Equal(1, server.Count, "second death not posted while it's watched");
                    Append(log, D + "Generating level 65 area \"MapDecay\" with seed 3\n");
                    engine.PollNow();
                    Check(engine.Armed == null && !engine.HookInstalled, "area change disarms");
                    Check(Pump(() => server.Count == 2, 5000), "and the death is posted then");
                    Check(textPost("Hero"), "as text");
                    Check(Pump(() => d.Status == "Posted", 2000), "status: " + d.Status);
                    Equal(2, engine.Deaths[engine.Deaths.Count - 1].Number, "session count");

                    // The capture is skipped if the game isn't in front when it's due.
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    d = engine.Deaths[engine.Deaths.Count - 1];
                    Check(engine.Armed == d, "third death watched");
                    engine.OnClick(bx, by, false);
                    foreground = false;
                    Pump(() => false, 500);
                    foreground = true;
                    Equal(2, server.Count, "no capture when the game lost focus, and nothing posted");
                    Check(engine.Armed == d && d.Shots == 0, "still watching");

                    // Resurrect: neither text is on the screenshot after the click, so the watching stops
                    // and the death is posted as text. Clicks outside the game, and the click that brings
                    // it to the front, don't count.
                    shows = null;
                    engine.OnClick(area.Right + 50, area.Top + 5, false);
                    Check(engine.Armed != null && engine.HookInstalled && !engine.Checking, "a click outside the game window doesn't count");
                    engine.OnClick(area.Left + 5, area.Top + 5, false, new IntPtr(777));
                    Check(engine.Armed != null && !engine.Checking, "nor the click that brings the game to the front");
                    engine.OnClick(area.Left + 5, area.Top + 5, false, new IntPtr(4242));
                    Check(Pump(() => engine.Armed == null && !engine.HookInstalled, 5000), "a click after which neither text is on screen (Resurrect) stops the watching");
                    Check(Pump(() => server.Count == 3, 5000), "and the death is posted then");
                    Check(textPost("Hero"), "as text");
                    Check(Pump(() => d.Status == Engine.ResurrectedStatus, 2000), "status: " + d.Status);
                    Pump(() => false, 300);
                    Equal(3, server.Count, "once");
                    shows = DeathScreen.SummaryTitle;

                    // The message with the Death Summary fails: the death says so, and posting it again
                    // posts it as text (the screenshot is gone).
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    d = engine.Deaths[engine.Deaths.Count - 1];
                    Check(engine.Armed == d, "fourth death watched");
                    Pump(() => false, 300);
                    Equal(3, server.Count, "fourth death not posted at the death");
                    server.FailNext = 500;
                    engine.OnClick(bx, by, false);
                    Check(Pump(() => d.Failed, 5000), "the message with the Death Summary failed");
                    Check(server.Count == 4 && server.Last.Method == "POST" && server.Last.Shot != null, "it was one new message, with the picture");
                    Check(d.Status.StartsWith("Failed: HTTP 500") && engine.LastError != null, "said on the death and as the last problem: " + d.Status);
                    Check(engine.Armed == null && !engine.HookInstalled, "the watching stopped with the screenshot");
                    Pump(() => false, 300);
                    Equal(4, server.Count, "not posted again by itself");
                    Check(d.Failed && d.Status.StartsWith("Failed: "), "still failed until you post it again: " + d.Status);
                    engine.Retry(d);
                    Check(Pump(() => server.Count == 5 && d.Status == "Posted", 5000), "posting it again works: " + d.Status);
                    Check(textPost("Hero"), "as text");
                    Check(!d.Failed && engine.LastError == null, "not failed any more");

                    // Other people.
                    int before = server.Count;
                    int changesBefore = settingsChanges;
                    Append(log, P + ": Stranger has been slain.\n" + P + ": Friend has joined the area.\n" + P + ": Friend has been slain.\n");
                    engine.PollNow();
                    Pump(() => false, 400);
                    Equal(before, server.Count, "deaths of others aren't posted");
                    Check(s.IsOther("Friend"), "a player who joined is another player");
                    Check(s.IsOther("Stranger"), "a name that died in the same area as your character is another player");
                    Check(settingsChanges > changesBefore, "settings change reported");
                    Death last = engine.Deaths[engine.Deaths.Count - 1];
                    Equal(DeathOwner.OtherPlayer, last.Owner, "listed as other player");
                    Check(engine.Armed == null, "and not watched");

                    // New characters are added automatically.
                    int sessionBefore = engine.SessionDeaths;
                    Append(log, D + "Generating level 1 area \"G1_1\" with seed 9\n" + P + ": Alt_Char has been slain.\n");
                    engine.PollNow();
                    Check(s.IsMine("Alt_Char") && s.AutoAdded.Contains("Alt_Char"), "new character added automatically");
                    Check(engine.Armed != null && engine.Armed.Character == "Alt_Char", "a new character's first death gets its screenshot too");
                    Pump(() => false, 300);
                    Equal(before, server.Count, "new character's death not posted at the death");

                    // Your character dies in the same area: the name added before it was someone else,
                    // and so is someone new dying after you.
                    Append(log, P + ": Hero has been slain.\n" + P + ": Partyguy has been slain.\n");
                    engine.PollNow();
                    Pump(() => false, 300);
                    Equal(before, server.Count, "neither your death nor the other one is posted at the death");
                    Check(engine.Armed != null && engine.Armed.Character == "Hero", "your death is the one watched");
                    Check(!s.IsMine("Partyguy") && s.IsOther("Partyguy"), "remembered as another player");
                    Equal(DeathOwner.OtherPlayer, engine.Deaths[engine.Deaths.Count - 1].Owner, "listed as another player");
                    Check(s.IsOther("Alt_Char") && !s.IsMine("Alt_Char"), "the name that died in your area before you is another player");
                    Death altDeath = engine.Deaths.Find(x => x.Character == "Alt_Char");
                    Check(altDeath.Owner == DeathOwner.OtherPlayer && altDeath.Retracted && altDeath.MessageId == null && altDeath.RecapMessageId == null, "listed as another player's");
                    Pump(() => false, 300);
                    Check(altDeath.Status == "Other player, not posted" && server.DeletedCount == 0, "it was never posted, so nothing is deleted: " + altDeath.Status);
                    Equal(sessionBefore + 1, engine.SessionDeaths, "a death taken back isn't counted in the session");

                    // A name added before, dying again: a name never seen dying right after it isn't
                    // added, since one of the two isn't you. Leaving the area ends your death above.
                    Append(log, D + "Generating level 3 area \"G1_3\" with seed 11\n" + P + ": Alt2 has been slain.\n");
                    engine.PollNow();
                    Check(Pump(() => server.Count == before + 1, 5000), "leaving the area: your death is posted");
                    Check(textPost("Hero"), "as text");
                    Check(engine.Armed != null && engine.Armed.Character == "Alt2", "Alt2 watched");
                    Death alt2First = engine.Armed;
                    Pump(() => false, 300);
                    Equal(before + 1, server.Count, "Alt2 not posted at the death");
                    Append(log, D + "Generating level 4 area \"G1_4\" with seed 12\n" + P + ": Alt2 has been slain.\n" + P + ": Mystery has been slain.\n");
                    engine.PollNow();
                    Check(Pump(() => server.Count == before + 2, 5000), "leaving the area: Alt2's first death is posted");
                    Check(textPost("Alt2"), "as text");
                    Check(Pump(() => alt2First.Status == "Posted" && alt2First.MessageId != null, 2000), "status: " + alt2First.Status);
                    string alt2Message = alt2First.MessageId;
                    Pump(() => false, 300);
                    Equal(before + 2, server.Count, "Alt2's second death isn't posted at the death, and Mystery isn't posted");
                    Death mystery = engine.Deaths[engine.Deaths.Count - 1];
                    Check(mystery.Character == "Mystery" && mystery.Owner == DeathOwner.Unsure && mystery.Status.Contains("probably another player"), "listed as unsure: " + mystery.Status);
                    Check(!s.IsMine("Mystery") && !s.IsOther("Mystery"), "and not remembered either way");
                    Check(engine.Armed != null && engine.Armed.Character == "Alt2" && engine.Armed != alt2First, "Alt2's death is still the one watched");
                    Death alt2Second = engine.Armed;
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    Check(s.IsOther("Alt2"), "Alt2 died in the same area as your character, so it's another player");
                    Check(s.IsOther("Mystery"), "so is the name held back");
                    Check(engine.Armed != null && engine.Armed.Character == "Hero", "your death takes over the watching");
                    Check(Pump(() => server.DeletedCount == 1, 5000), "Alt2's posted death is deleted");
                    Pump(() => false, 300);
                    Equal(1, server.DeletedCount, "only that one: Alt2's watched death was never posted");
                    lock (server.Deleted) Check(server.Deleted.Contains(alt2Message), "its text message is the one deleted");
                    Check(Pump(() => alt2First.Status == "Removed from Discord: another player", 5000) && alt2First.Retracted && alt2First.MessageId == null, "and it says so: " + alt2First.Status);
                    Check(alt2Second.Retracted && alt2Second.Status == "Other player, not posted", "and isn't posted now: " + alt2Second.Status);
                    Equal(before + 2, server.Count, "nor is your death yet");

                    // A quest reward: the name is yours, and the names added before it that died in this area
                    // aren't: a death of them that's on Discord is deleted, one watched isn't watched any more.
                    Append(log, D + "Generating level 5 area \"G1_5\" with seed 13\n" + P + ": Pal has been slain.\n");
                    engine.PollNow();
                    Check(Pump(() => server.Count == before + 3, 5000), "leaving the area: your death is posted");
                    Check(textPost("Hero"), "as text");
                    Check(engine.Armed != null && engine.Armed.Character == "Pal", "Pal watched");
                    Death pal = engine.Armed;
                    shows = null;
                    engine.OnClick(area.Left + 5, area.Top + 5, false);
                    Check(Pump(() => engine.Armed == null && server.Count == before + 4, 5000), "Pal resurrected: its death is posted");
                    Check(textPost("Pal") && Pump(() => pal.Status == Engine.ResurrectedStatus && pal.MessageId != null, 2000), "as text: " + pal.Status);
                    shows = DeathScreen.SummaryTitle;
                    string palMessage = pal.MessageId;
                    Append(log, P + ": Pal2 has been slain.\n");
                    engine.PollNow();
                    Check(s.IsMine("Pal2") && engine.Armed != null && engine.Armed.Character == "Pal2", "Pal2 added and watched");
                    Death pal2 = engine.Armed;
                    Pump(() => false, 300);
                    Equal(before + 4, server.Count, "Pal2 not posted at the death");
                    Append(log, P + ": Alt4 has received +10% to [Resistances|Cold Resistance].\n");
                    engine.PollNow();
                    Check(s.IsSure("Alt4"), "a quest reward makes the name surely yours");
                    Check(s.IsOther("Pal") && s.IsOther("Pal2"), "Pal and Pal2 died in your area, so they're other players");
                    Check(engine.Armed == null && !engine.HookInstalled, "and Pal2's death isn't watched any more");
                    Check(Pump(() => server.DeletedCount == 2 && pal.Status == "Removed from Discord: another player", 5000) && pal.Retracted && pal.MessageId == null, "Pal's posted death is deleted: " + pal.Status);
                    lock (server.Deleted) Check(server.Deleted.Contains(palMessage), "its message is the one deleted");
                    Pump(() => false, 300);
                    Check(pal2.Retracted && pal2.Status == "Other player, not posted", "Pal2's death was never posted: " + pal2.Status);
                    Check(server.Count == before + 4 && server.DeletedCount == 2, "so nothing is posted or deleted for it");
                    Append(log, P + ": Friend has received +1 [Charm] Slot.\n");
                    engine.PollNow();
                    Check(s.IsOther("Friend") && !s.IsMine("Friend"), "a quest reward doesn't override another player");

                    // What you say from the deaths list. A death held back is posted when you say it's yours.
                    engine.MakeMine("Mystery", mystery);
                    Check(s.IsSure("Mystery") && !s.IsOther("Mystery"), "you can say a name is yours");
                    Check(Pump(() => server.Count == before + 5, 5000), "its held-back death is posted then");
                    Check(mystery.Owner == DeathOwner.Mine && textPost("Mystery"), "as yours, as text");
                    Append(log, P + ": Alt4 has been slain.\n");
                    engine.PollNow();
                    Check(engine.Armed != null && engine.Armed.Character == "Alt4", "Alt4 watched");
                    Death alt4 = engine.Armed;
                    Pump(() => false, 300);
                    Equal(before + 5, server.Count, "Alt4 not posted at the death");
                    engine.MakeOther("Alt4");
                    Check(s.IsOther("Alt4") && !s.IsMine("Alt4"), "you can say a name isn't yours");
                    Check(engine.Armed == null && !engine.HookInstalled, "and its death isn't watched any more");
                    Pump(() => false, 300);
                    Check(alt4.Retracted && alt4.Status == "Other player, not posted", "nor posted: " + alt4.Status);
                    Check(server.Count == before + 5 && server.DeletedCount == 2, "so nothing is posted or deleted for it");

                    // A watched new name that then joins your area was someone else: the watching stops.
                    Append(log, D + "Generating level 2 area \"G1_2\" with seed 10\n" + P + ": Newguy has been slain.\n");
                    engine.PollNow();
                    Check(engine.Armed != null && engine.Armed.Character == "Newguy", "new name watched");
                    Death newguy = engine.Armed;
                    Pump(() => false, 300);
                    Equal(before + 5, server.Count, "new name's death not posted at the death");
                    Append(log, P + ": Newguy has joined the area.\n");
                    engine.PollNow();
                    Check(s.IsOther("Newguy") && engine.Armed == null && !engine.HookInstalled, "watching stops when the name turns out to be another player");
                    Pump(() => false, 300);
                    Check(newguy.Retracted && newguy.Status == "Other player, not posted", "and its death isn't posted: " + newguy.Status);
                    Check(server.Count == before + 5 && server.DeletedCount == 2, "so nothing is posted or deleted for it");

                    // A name known from before takes the watching over from one seen for the first time;
                    // the death it takes over from is posted as text then.
                    Append(log, D + "Generating level 6 area \"G1_6\" with seed 14\n" + P + ": Alt5 has been slain.\n");
                    engine.PollNow();
                    Check(engine.Armed != null && engine.Armed.Character == "Alt5", "Alt5 watched");
                    Death alt5First = engine.Armed;
                    Pump(() => false, 300);
                    Equal(before + 5, server.Count, "Alt5 not posted at the death");
                    // Another new name dying in the same area can't take the watching over (neither is
                    // known from before), so its death is posted as text at once.
                    Append(log, P + ": Newbie has been slain.\n");
                    engine.PollNow();
                    Check(s.IsMine("Newbie"), "Newbie added");
                    Check(engine.Armed == alt5First, "Alt5's death is still the one watched");
                    Check(Pump(() => server.Count == before + 6, 5000), "Newbie can't be watched, so it's posted as text at once");
                    Check(textPost("Newbie"), "as text");
                    Death newbie = engine.Deaths.Find(x => x.Character == "Newbie");
                    Check(newbie != null && Pump(() => newbie.Status == "Posted", 2000), "status: " + (newbie != null ? newbie.Status : "not listed"));
                    Append(log, D + "Generating level 7 area \"G1_7\" with seed 15\n" + P + ": Newpal has been slain.\n" + P + ": Alt5 has been slain.\n");
                    engine.PollNow();
                    Check(Pump(() => server.Count == before + 8, 5000), "both posted: Alt5's first death when leaving the area, Newpal's when Alt5's took over");
                    var both = server.All;
                    Check(both.Count >= before + 8 && both[before + 6].BodyText.Contains("Alt5") && both[before + 7].BodyText.Contains("Newpal")
                        && both[before + 6].Shot == null && both[before + 7].Shot == null, "as text, in that order");
                    Check(Pump(() => alt5First.Status == "Posted", 2000), "Alt5's first death's status: " + alt5First.Status);
                    Death newpal = engine.Deaths.Find(x => x.Character == "Newpal");
                    Check(newpal != null && Pump(() => newpal.Status == "Posted", 2000), "Newpal's status: " + (newpal != null ? newpal.Status : "not listed"));
                    Check(engine.Armed != null && engine.Armed.Character == "Alt5", "the name known from before is the one watched");
                    Death alt5Second = engine.Armed;
                    Pump(() => false, 300);
                    Equal(before + 8, server.Count, "Alt5's second death isn't posted at the death");
                    int beforePause = server.Count;

                    // Paused: the watched death isn't posted; a death meanwhile is listed, not posted, not armed.
                    engine.Paused = true;
                    Check(engine.Armed == null && !engine.HookInstalled, "pausing stops the watching");
                    Equal("Not posted (paused)", alt5Second.Status, "and the watched death says why it isn't posted");
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    Death pausedDeath = engine.Deaths[engine.Deaths.Count - 1];
                    Pump(() => false, 300);
                    Pump(() => false, 300);
                    Equal(beforePause, server.Count, "paused: nothing posted");
                    Check(engine.Armed == null, "paused: not armed");
                    Equal("Not posted (paused)", pausedDeath.Status, "paused: the death says why");
                    engine.Paused = false;
                    Pump(() => false, 300);
                    Equal(beforePause, server.Count, "and nothing is posted once unpaused");

                    // A new game start resets the session count; a game restart ends the death watched.
                    Append(log, "2026/12/02 18:00:00 ***** LOG FILE OPENING *****\n" + P + ": Hero has been slain.\n");
                    engine.PollNow();
                    d = engine.Deaths[engine.Deaths.Count - 1];
                    Equal(1, d.Number, "count restarts with the game");
                    Check(engine.Armed == d, "armed after that death");
                    Pump(() => false, 300);
                    Equal(beforePause, server.Count, "not posted at the death");
                    Append(log, "2026/12/02 18:05:00 ***** LOG FILE OPENING *****\n");
                    engine.PollNow();
                    Check(engine.Armed == null && !engine.HookInstalled, "a game restart disarms");
                    Check(Pump(() => server.Count == beforePause + 1, 5000), "and the death is posted then");
                    Check(textPost("Hero"), "as text");
                    Check(Pump(() => d.Status == "Posted", 2000), "status: " + d.Status);

                    // Saying a name is yours brings back all its deaths that were taken back.
                    Check(Pump(() => server.DeletedCount == 4, 5000), "Newpal's post and Alt5's posted death were deleted when your character died in their area");
                    int beforeClaim = server.Count;
                    engine.MakeMine("Alt5", null);
                    Check(Pump(() => server.Count == beforeClaim + 2, 5000), "both of Alt5's deaths are posted: the one deleted again, and the one never posted");
                    Check(server.All.GetRange(beforeClaim, 2).TrueForAll(x => x.BodyText.Contains("Alt5") && x.Shot == null), "as text, right away");
                    List<Death> alt5Deaths = engine.Deaths.FindAll(x => x.Character == "Alt5");
                    Check(alt5Deaths.Count == 2 && alt5Deaths.TrueForAll(x => x.Owner == DeathOwner.Mine && !x.Retracted), "and listed as yours");
                    Check(Pump(() => alt5Deaths.TrueForAll(x => x.Status == "Posted" && x.MessageId != null), 2000), "both say posted");

                    // Saying a name isn't yours deletes its deaths that are on Discord.
                    var alt5Messages = alt5Deaths.ConvertAll(x => x.MessageId);
                    int dd = server.DeletedCount;
                    engine.MakeOther("Alt5");
                    Check(Pump(() => server.DeletedCount == dd + 2 && alt5Deaths.TrueForAll(x => x.Retracted && x.Status == "Removed from Discord: another player"), 5000), "saying a name isn't yours deletes its posted deaths");
                    Check(alt5Deaths.TrueForAll(x => x.Owner == DeathOwner.OtherPlayer && x.MessageId == null), "listed as another player's");
                    lock (server.Deleted) Check(alt5Messages.TrueForAll(m => server.Deleted.Contains(m)), "their messages are the ones deleted");
                    Pump(() => false, 300);
                    Equal(beforeClaim + 2, server.Count, "and nothing is posted for them");

                    // A death posted with its Death Summary is taken back too, and a failed removal can be retried.
                    int b4 = server.Count, d4 = server.DeletedCount;
                    Append(log, D + "Generating level 8 area \"G1_8\" with seed 16\n" + P + ": Snapguy has been slain.\n");
                    engine.PollNow();
                    Check(engine.Armed != null && engine.Armed.Character == "Snapguy", "Snapguy watched");
                    Pump(() => false, 300);
                    Equal(b4, server.Count, "Snapguy not posted at the death");
                    engine.OnClick(bx, by, false);
                    Check(Pump(() => server.Count == b4 + 1, 5000), "the Death Summary is posted");
                    Check(server.Last.Method == "POST" && server.Last.Shot != null && server.Last.BodyText.Contains("Snapguy"), "as one message, with the death");
                    Death snap = engine.Deaths.Find(x => x.Character == "Snapguy");
                    Check(Pump(() => snap.RecapMessageId != null && snap.Status == "Posted with the Death Summary", 3000) && snap.MessageId == null, "the message is remembered: " + snap.Status);
                    string snapMessage = snap.RecapMessageId;
                    server.FailNext = 500;
                    Append(log, P + ": Snapguy has joined the area.\n");
                    engine.PollNow();
                    Check(Pump(() => snap.Failed && snap.Status.Contains("couldn't be removed"), 5000), "a failed removal is shown: " + snap.Status);
                    Equal(d4, server.DeletedCount, "nothing was removed");
                    engine.RetryDelete(snap);
                    Check(Pump(() => server.DeletedCount == d4 + 1 && !snap.Failed && snap.Status == "Removed from Discord: another player", 5000), "removing it again works: " + snap.Status);
                    Check(server.Deleted.Contains(snapMessage), "the message with the Death Summary is the one removed");

                    // Webhook failure is reported.
                    string note = null;
                    engine.Notify += (m, err) => note = m;
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    Death failedDeath = engine.Deaths[engine.Deaths.Count - 1];
                    Check(engine.Armed == failedDeath, "watched");
                    server.FailNext = 500;
                    Append(log, D + "Generating level 9 area \"G1_9\" with seed 17\n");
                    engine.PollNow();
                    Check(Pump(() => note != null, 5000), "failure notified");
                    Check(failedDeath.Failed && failedDeath.Status.StartsWith("Failed: HTTP 500"), "failure shown on the death");
                    engine.Retry(failedDeath);
                    Check(Pump(() => failedDeath.Status == "Posted", 5000), "retry posts it");

                    // Following another log file stops the watching, and the death watched is posted as text.
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    d = engine.Deaths[engine.Deaths.Count - 1];
                    Check(engine.Armed == d, "armed before switching logs");
                    int beforeSwitch = server.Count;
                    string otherLog = Path.Combine(root, "engine-other.txt");
                    File.WriteAllText(otherLog, "");
                    s.LogPath = otherLog;
                    engine.ApplySettings(s);
                    Check(engine.Armed == null && !engine.HookInstalled, "switching to another log disarms");
                    Check(Pump(() => server.Count == beforeSwitch + 1, 5000), "and the death is posted then");
                    Check(textPost("Hero") && Pump(() => d.Status == "Posted", 2000), "as text: " + d.Status);

                }
                finally
                {
                    engine.Dispose();
                }
                Check(!engine.HookInstalled, "hook removed on exit");
            }
        }

        static void TestPriming()
        {
            using (var ui = new Control())
            {
                IntPtr force = ui.Handle;
                string log = Path.Combine(root, "prime-client.txt");
                var sb = new StringBuilder();
                sb.Append(P + ": Hero has been slain.\n");
                sb.Append("2026/12/02 16:39:41 ***** LOG FILE OPENING *****\n");
                sb.Append(P + ": Hero has been slain.\n");
                sb.Append(P + ": Mate has joined the area.\n");
                sb.Append(P + ": Hero has been slain.\n");
                sb.Append(P + ": Buddy has been slain.\n");
                sb.Append(P + ": Alt has received +1 [Charm] Slot.\n");
                sb.Append(D + "Generating level 70 area \"MapCrypt\" with seed 5\n");
                sb.Append(P + "[SCENE] Set Source [Crypt]\n");
                File.WriteAllText(log, sb.ToString());
                var s = new Settings();
                s.Characters.Add("Hero");
                s.LogPath = log;
                var engine = new Engine(s, ui);
                try
                {
                    engine.DetectLog = () => null;
                    engine.GameExe = h => null;  // never the real game's log
                    engine.Start();
                    Check(Pump(() => !engine.Priming && engine.LogPath != null, 3000), "primed");
                    Equal(2, engine.SessionDeaths, "session count from the last game start");
                    Equal(4, engine.Deaths.Count, "earlier deaths listed");
                    Check(engine.Deaths.TrueForAll(x => x.Earlier), "marked as earlier");
                    Check(s.IsOther("Mate"), "other players learned from the log");
                    Check(s.IsOther("Buddy"), "a name that died in the same area as yours is learned as another player");
                    Equal(DeathOwner.OtherPlayer, engine.Deaths[engine.Deaths.Count - 1].Owner, "and listed as one");
                    Check(s.IsSure("Alt"), "a name with a quest reward is learned as yours");
                    Equal(log, s.HistoryRead, "the log's history is read once");
                    Equal("No Discord webhook set", engine.Headline, "headline without webhook");
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    Death d = engine.Deaths[engine.Deaths.Count - 1];
                    Equal("Crypt", d.AreaName, "area known from priming");
                    Equal(3, d.Number, "count continues");
                    // Nothing is posted at the death: it's watched for its Death Summary, and says the webhook is missing.
                    Check(!d.Failed && d.TextHeld && d.Status == Engine.NoWebhookStatus, "nothing posted at the death, and it says the webhook is missing: " + d.Status);
                    Check(engine.Armed == d && engine.HookInstalled, "its death screen is watched");
                    Equal("No Discord webhook set", engine.Headline, "the headline still says what's missing while it's watched");
                    // It ends without a Death Summary (left the death screen): posted as text then, so the missing webhook shows.
                    Append(log, D + "Generating level 70 area \"MapCrypt\" with seed 6\n");
                    engine.PollNow();
                    Check(d.Failed && d.Status.Contains("no Discord webhook"), "no webhook shown once the death ends: " + d.Status);
                    Check(!d.TextHeld && engine.Armed == null && !engine.HookInstalled, "and the watching stopped");
                    Append(log, "2026/12/02 16:41:00 1 2 [INFO Client 16124] : Hero has been slain.\n");
                    engine.PollNow();
                    Death d2 = engine.Deaths[engine.Deaths.Count - 1];
                    Check(d2 != d && d2.Number == 4 && !d2.Failed && d2.TextHeld && d2.Status == Engine.NoWebhookStatus && engine.Armed == d2, "the next death waits too: " + d2.Status);
                    int listed = engine.Deaths.Count;
                    s.LogPath = log.Replace('\\', '/');
                    engine.ApplySettings(s);
                    // Reading the game log again ends the watching: the death is posted as text then.
                    Check(d2.Failed && d2.Status.Contains("no Discord webhook") && !d2.TextHeld, "reading the log again ends its watching, so it's posted as text: " + d2.Status);
                    Check(engine.Armed == null && !engine.HookInstalled, "and nothing is watched");
                    Check(Pump(() => !engine.Priming && engine.LogPath != null, 3000), "primed again");
                    Equal(listed, engine.Deaths.Count, "reading the same log again doesn't list its deaths twice");
                    Check(engine.Deaths.TrueForAll(x => !x.Earlier || (!x.Failed && !x.TextHeld && x.Status == "Before the app started")), "earlier deaths are never posted");
                }
                finally
                {
                    engine.Dispose();
                }

                var s2 = new Settings();
                s2.LogPath = Path.Combine(root, "does-not-exist.txt");
                var e2 = new Engine(s2, ui);
                e2.DetectLog = () => null;
                e2.GameExe = h => null;
                e2.Start();
                Equal("Game log not found", e2.Headline, "missing log reported");
                e2.DetectLog = () => log;
                e2.PollNow();
                Check(Pump(() => e2.LogPath != null, 1000) == false, "detection waits 10 s between tries");
                e2.Dispose();

                // H. A death written while a big log is read at the start is listed once: in the
                // part read then, or as it happens after. At the first start, then at the next one
                // (which reads on from where the first stopped).
                string big = Path.Combine(root, "prime-big.txt");
                var f = new StringBuilder();
                f.Append("2026/12/02 16:00:00 ***** LOG FILE OPENING *****\n");
                f.Append(D + "Generating level 70 area \"MapCrypt\" with seed 7\n");
                f.Append(P + ": Hero (Mercenary) is now level 70\n");
                string junk = D + "[STREAMLINE] frame pacing sample, nothing about any character\n";
                while (f.Length < 2 * Engine.PrimeBytes) f.Append(junk);
                File.WriteAllText(big, f.ToString());
                var sh = new Settings();
                sh.Characters.Add("Hero");
                sh.LogPath = big;
                for (int round = 0; round < 2; round++)
                {
                    var eh = new Engine(sh, ui);
                    eh.DetectLog = () => null;
                    eh.GameExe = h => null;
                    string when = "2026/12/02 17:0" + round + ":00";
                    DateTime at = DateTime.ParseExact(when, "yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture);
                    try
                    {
                        eh.Start();
                        Append(big, when + " 1 2 [INFO Client 16124] : Hero has been slain.\n");
                        Check(Pump(() => !eh.Priming && eh.LogPath != null, 10000), "H" + round + ": primed");
                        eh.PollNow();
                        Equal(1, eh.Deaths.FindAll(x => x.When == at).Count, "H" + round + ": a death written while the log was read is listed once");
                        if (round == 1) Check(sh.HistoryReadTo > 2 * Engine.PrimeBytes, "H1: how far the log was read is known at the next start: " + sh.HistoryReadTo);
                    }
                    finally
                    {
                        eh.Dispose();
                    }
                }
            }
        }

        // --- install ------------------------------------------------------------------------

        static void TestInstall()
        {
            string exe = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "dist", "DeathRecapPoster.exe"));
            Check(File.Exists(exe), "built exe exists at " + exe);
            if (!File.Exists(exe)) return;
            Check(AppPaths.InstallDir.StartsWith(root) && AppPaths.ConfigDir.StartsWith(root), "test paths are sandboxed");
            Check(AppPaths.RunKey.Contains("DeathRecapPosterTest") && AppPaths.UninstallKey.Contains("DeathRecapPosterTest"), "test registry keys are sandboxed");
            Check(!Installer.IsInstalled, "not installed at first");
            Check(File.Exists(Installer.CurrentExe), "this exe's own path is found");

            Installer.Install(exe, true);
            Check(File.Exists(AppPaths.InstalledExe), "exe copied");
            Equal(new FileInfo(exe).Length, new FileInfo(AppPaths.InstalledExe).Length, "same size");
            Check(Installer.IsAutostartOn(), "autostart on");
            using (RegistryKey run = Registry.CurrentUser.OpenSubKey(AppPaths.RunKey))
            {
                Equal("\"" + AppPaths.InstalledExe + "\" --background", run.GetValue(Installer.RunValueName) as string, "autostart command");
            }
            using (RegistryKey un = Registry.CurrentUser.OpenSubKey(AppPaths.UninstallKey))
            {
                Check(un != null, "Apps & features entry");
                if (un != null)
                {
                    Equal(AppInfo.Name, un.GetValue("DisplayName") as string, "display name");
                    Equal("\"" + AppPaths.InstalledExe + "\" --uninstall", un.GetValue("UninstallString") as string, "uninstall command");
                }
            }
            Check(File.Exists(AppPaths.StartMenuShortcut), "shortcut created");
            Check(Installer.SamePath(Installer.ShortcutTarget(AppPaths.StartMenuShortcut), AppPaths.InstalledExe), "shortcut points to the exe");
            Equal(AppInfo.AssemblyVersion, Installer.InstalledVersion(), "installed version readable");

            // Disabled in Task Manager counts as off; ticking the box enables it again.
            using (RegistryKey approved = Registry.CurrentUser.CreateSubKey(AppPaths.StartupApprovedKey))
            {
                approved.SetValue(Installer.RunValueName, new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
            }
            Check(!Installer.IsAutostartOn(), "disabled in Task Manager is off");
            Installer.SetAutostart(true);
            Check(Installer.IsAutostartOn(), "turning it on clears the Task Manager flag");
            Installer.SetAutostart(false);
            Check(!Installer.IsAutostartOn(), "autostart off");

            // Installing again over an existing copy works.
            Installer.Install(exe, true);
            Check(File.Exists(AppPaths.InstalledExe) && !File.Exists(AppPaths.InstalledExe + ".new"), "reinstall replaces the exe");

            new Settings().Save(AppPaths.ConfigFile);
            AppLog.Write("test");
            Installer.Uninstall(false);
            Check(!File.Exists(AppPaths.InstalledExe), "exe removed");
            Check(!Directory.Exists(AppPaths.InstallDir), "install folder removed");
            Check(!File.Exists(AppPaths.StartMenuShortcut), "shortcut removed");
            Check(!Installer.IsAutostartOn(), "autostart removed");
            using (RegistryKey un = Registry.CurrentUser.OpenSubKey(AppPaths.UninstallKey)) Check(un == null, "Apps & features entry removed");
            Check(File.Exists(AppPaths.ConfigFile), "settings kept when asked");

            Installer.Install(exe, false);
            File.WriteAllText(AppPaths.ConfigFile + ".broken", "{\"webhook_url\": \"x\"");
            File.WriteAllText(AppPaths.ConfigFile + ".bak", "{\"webhook_url\": \"x\"}");
            File.WriteAllText(Path.Combine(AppPaths.ConfigDir, "~RF1a2b3c.TMP"), "{\"webhook_url\": \"x\"}");
            Installer.Uninstall(true);
            Check(!File.Exists(AppPaths.ConfigFile + ".bak") && !File.Exists(Path.Combine(AppPaths.ConfigDir, "~RF1a2b3c.TMP")), "the backups of config.json are deleted too");
            Check(!File.Exists(AppPaths.ConfigFile) && !File.Exists(AppPaths.LogFile), "settings deleted when asked");
            Check(!File.Exists(AppPaths.ConfigFile + ".broken"), "the kept copy of a broken config is deleted too");
            Check(!Directory.Exists(AppPaths.ConfigDir), "settings folder removed");
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\DeathRecapPosterTest", false);

            // The uninstaller deletes its own exe after it exits: retried while the file is in use.
            string dir = Path.Combine(root, "self delete & (co)");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "Death Recap Poster.exe");
            File.WriteAllBytes(file, new byte[] { 1, 2, 3 });
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Installer.ScheduleDelete(file, dir);
                Thread.Sleep(2500);
                Check(File.Exists(file), "not deleted while in use");
            }
            var sw = Stopwatch.StartNew();
            while (Directory.Exists(dir) && sw.ElapsedMilliseconds < 8000) Thread.Sleep(100);
            Check(!File.Exists(file) && !Directory.Exists(dir), "deleted once free, then its empty folder");

            foreach (string name in new[] { "50%iron", "q%OS%q", "p%~nxi", "x!OS!y ^z" })
            {
                string odd = Path.Combine(root, name);
                Directory.CreateDirectory(odd);
                string oddFile = Path.Combine(odd, "DeathRecapPoster.exe");
                File.WriteAllBytes(oddFile, new byte[] { 1 });
                Installer.ScheduleDelete(oddFile, odd);
                sw = Stopwatch.StartNew();
                while (Directory.Exists(odd) && sw.ElapsedMilliseconds < 8000) Thread.Sleep(100);
                Check(!Directory.Exists(odd), "deleted from a folder named " + name);
            }

            string dir2 = Path.Combine(root, "self-delete-2");
            Directory.CreateDirectory(dir2);
            string file2 = Path.Combine(dir2, "DeathRecapPoster.exe");
            string keep = Path.Combine(dir2, "keep.txt");
            File.WriteAllBytes(file2, new byte[] { 1 });
            File.WriteAllText(keep, "mine");
            Installer.ScheduleDelete(file2, dir2);
            sw = Stopwatch.StartNew();
            while (File.Exists(file2) && sw.ElapsedMilliseconds < 8000) Thread.Sleep(100);
            Thread.Sleep(1500);
            Check(!File.Exists(file2), "exe deleted");
            Check(File.Exists(keep) && Directory.Exists(dir2), "other files and their folder are left alone");
        }

        static void TestSingleInstance()
        {
            var acquired = new ManualResetEvent(false);
            var released = new ManualResetEvent(false);
            var running = new Thread(() =>
            {
                using (var instance = new SingleInstance())
                using (EventWaitHandle quit = Signals.QuitEvent())
                {
                    if (!instance.TryAcquire()) return;
                    quit.Reset();
                    acquired.Set();
                    quit.WaitOne(10000);
                }
                released.Set();
            });
            running.Start();
            Check(acquired.WaitOne(3000), "first copy runs");
            using (var second = new SingleInstance())
            {
                Check(!second.TryAcquire(), "a second copy can't run");
            }
            Check(Installer.StopRunningInstance(5000), "a running copy is asked to quit and does");
            Check(released.WaitOne(3000), "the first copy released it");
            using (var third = new SingleInstance())
            {
                Check(third.TryAcquire(), "free again afterwards");
            }
            Check(Installer.StopRunningInstance(100), "nothing running: nothing to stop");
        }

        // --- UI -----------------------------------------------------------------------------

        static bool FindText(Control c, string part)
        {
            if (c.Text != null && c.Text.Contains(part)) return true;
            foreach (Control child in c.Controls)
            {
                if (FindText(child, part)) return true;
            }
            return false;
        }

        static void Snap(Form f, string name)
        {
            string dir = Environment.GetEnvironmentVariable("DRP_SNAPSHOTS");
            if (string.IsNullOrEmpty(dir)) return;
            Directory.CreateDirectory(dir);
            using (var bmp = new Bitmap(f.Width, f.Height))
            {
                f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                bmp.Save(Path.Combine(dir, name + ".png"), ImageFormat.Png);
            }
        }

        static void TestWindows()
        {
            string log = Path.Combine(root, "ui-client.txt");
            File.WriteAllText(log, P + ": Hero (Ranger) is now level 12\n" + P + ": Hero has been slain.\n" + P + ": Mate has joined the area.\n" + P + ": Mate has been slain.\n");
            var s = new Settings();
            s.LogPath = log;
            using (var setup = new SetupForm(s, true))
            {
                setup.StartPosition = FormStartPosition.Manual;
                setup.Location = new Point(-20000, -20000);
                setup.Show();
                Pump(() => false, 1500);
                Snap(setup, "setup");
                Check(!FindText(setup, "Yours, posted") && !FindText(setup, "never posted") && !FindText(setup, "Characters"), "setup lists no characters");
                Check(!FindText(setup, "posts your Path of Exile 2 deaths") && !FindText(setup, "installs for your Windows user"), "setup has no text at the top");
                Check(FindText(setup, "Link your Discord account...") && !FindText(setup, "Name in Discord") && !FindText(setup, "tray icon"), "setup links a Discord account right there, with no name box");
                Check(FindText(setup, "Without it, they show the webhook's own name and picture."), "and says what's posted without one");
                Check(!FindText(setup, "Post a message as soon as you die") && !FindText(setup, "Add a screenshot"), "posting isn't an option");
                Check(FindText(setup, "Start with Windows") && !FindText(setup, "runs in the tray"), "Start with Windows, without the tray details");
                Check(FindText(setup, "Found automatically; change it only if it's wrong."), "the game log found: the usual hint");
                Rectangle area = Screen.FromPoint(Cursor.Position).WorkingArea;
                Check(setup.Height <= area.Height && setup.Width <= area.Width, "the setup window fits the screen");
                setup.Close();
            }
            // No game log on this PC: setup says so under the game log box.
            Func<string> detect = SettingsPanel.DetectLog;
            SettingsPanel.DetectLog = () => null;
            try
            {
                using (var setup = new SetupForm(new Settings(), true))
                {
                    setup.StartPosition = FormStartPosition.Manual;
                    setup.Location = new Point(-20000, -20000);
                    setup.Show();
                    Check(Pump(() => FindText(setup, "The game log wasn't found yet. Start Path of Exile 2 once, or choose its logs\\Client.txt with Browse."), 3000),
                        "no game log: setup says so, under the game log box");
                    setup.Close();
                }
            }
            finally
            {
                SettingsPanel.DetectLog = detect;
            }
            s.Characters.Add("Hero");
            s.WebhookUrl = "https://discord.com/api/webhooks/1/abcdefghijklmnop";
            using (var app = new TrayApp(s, false, false))
            {
                app.Engine.DetectLog = () => null;
                app.Engine.GameExe = h => null;
                Pump(() => !app.Engine.Priming, 3000);
                app.ShowWindow();
                Form main = null;
                foreach (Form f in Application.OpenForms)
                {
                    if (f is MainForm) main = f;
                }
                Check(main != null, "main window opens");
                if (main != null)
                {
                    main.Location = new Point(-20000, -20000);
                    Pump(() => false, 800);
                    Snap(main, "main-deaths");
                    var tabs = (MainForm)main;
                    tabs.ShowTab(1);
                    Pump(() => false, 800);
                    Snap(main, "main-settings");
                    Check(Pump(() => FindText(main, "Yours, posted (1): Hero") && !FindText(main, "Reading the game log"), 3000), "the Settings tab shows the characters found in the log");
                    Check(FindText(main, "Link your Discord account...") && !FindText(main, "Name in Discord") && !FindText(main, "Post a message as soon as you die"), "the Settings tab links a Discord account, with no name box or posting options");
                    tabs.ShowTab(2);
                    Pump(() => false, 500);
                    Snap(main, "main-recap");
                    Check(FindText(main, "Ready for your next death."), "the Death Summary tab says it's ready, with nothing to set up");
                    main.Close();
                    Check(!main.IsDisposed && !main.Visible, "closing the window hides it to the tray");
                }
                app.Quit();
                Check(app.Quitting, "quit");
            }
        }

        // --- real data ----------------------------------------------------------------------

        static void TestRealLog(string path)
        {
            List<SeenCharacter> found = CharacterScanner.Scan(path, 256L * 1024 * 1024);
            Console.WriteLine("  characters in the log: " + found.Count);
            foreach (SeenCharacter c in found) Console.WriteLine("    " + c.Name + "  (" + c.Describe() + ")");
            Check(found.Count > 0, "characters found");
            // Yours by the app's own rules, applied to the whole log.
            var learned = new Settings();
            learned.Learn(found);
            var mine = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (SeenCharacter c in found)
            {
                if (!learned.IsOther(c.Name)) mine.Add(c.Name);
            }
            int deaths = 0;
            var g = new GameState();
            using (var reader = new StreamReader(LogFiles.OpenShared(path), Encoding.UTF8))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    var d = g.Feed(line) as Death;
                    if (d != null && mine.Contains(d.Character)) deaths++;
                }
            }
            Console.WriteLine("  deaths of your characters in the log: " + deaths);
            Check(deaths > 0, "deaths of your characters found");

            // A first start, with nothing picked: the log alone tells who's who.
            var fresh = new Settings();
            fresh.Learn(found);
            Console.WriteLine("  learned: sure " + string.Join(", ", fresh.Characters.ToArray()) + "; other players " + string.Join(", ", fresh.OtherPlayers.ToArray()));
            foreach (SeenCharacter c in found)
            {
                if (c.OtherPlayer && !c.Rewarded) Check(fresh.IsOther(c.Name), c.Name + " joined or left your area: another player");
                if (c.Rewarded && !c.OtherPlayer) Check(fresh.IsSure(c.Name), c.Name + " got a quest reward: yours");
            }

            // The whole log replayed as if the app had run all along, starting with nothing known.
            using (var ui = new Control())
            {
                IntPtr force = ui.Handle;
                string replay = Path.Combine(root, "replay-client.txt");
                File.WriteAllText(replay, "");
                var rs = new Settings();
                rs.LogPath = replay;
                var engine = new Engine(rs, ui);
                engine.DetectLog = () => null;
                engine.GameExe = h => null;
                int posted = 0, total = 0;
                var heldBack = new List<string>();
                var gone = new List<Death>();
                engine.DeathChanged += d =>
                {
                    if (d.Retracted && !gone.Contains(d)) gone.Add(d);
                };
                engine.DeathAdded += d =>
                {
                    total++;
                    if (d.Owner == DeathOwner.Mine) posted++;
                    else
                    {
                        Console.WriteLine("    not posted: " + d.Character + " " + d.When.ToString("dd MMM HH:mm", CultureInfo.InvariantCulture) + ": " + d.Status);
                        if (mine.Contains(d.Character)) heldBack.Add(d.Character);
                    }
                };
                engine.Start();
                Check(Pump(() => !engine.Priming && engine.LogPath != null, 3000), "replay started");
                using (var reader = new StreamReader(LogFiles.OpenShared(path), Encoding.UTF8))
                using (var w = new StreamWriter(replay, true, new UTF8Encoding(false)))
                {
                    string line;
                    int n = 0;
                    while ((line = reader.ReadLine()) != null)
                    {
                        w.Write(line + "\n");
                        if (++n % 5000 == 0)
                        {
                            w.Flush();
                            engine.PollNow();
                        }
                    }
                    w.Flush();
                }
                for (int i = 0; i < 20; i++) engine.PollNow();
                int retracted = gone.Count;
                Console.WriteLine("  replay: " + total + " deaths, " + posted + " posted, " + retracted + " of those taken back; sure " + string.Join(", ", rs.Characters.FindAll(x => rs.IsSure(x)).ToArray()) + "; other players " + string.Join(", ", rs.OtherPlayers.ToArray()));
                Check(posted - retracted >= deaths - 2, "the replay posts (nearly) all deaths of your characters: " + (posted - retracted) + " of " + deaths);
                Check(heldBack.Count == 0, "none of your characters' deaths is held back: " + string.Join(", ", heldBack.ToArray()));
                Check(gone.TrueForAll(d => !mine.Contains(d.Character)), "none of your characters' posts is taken back");
                engine.Dispose();
            }
        }
    }

    /// <summary>A tiny HTTP server that answers like a Discord webhook. Records every request.</summary>
    internal sealed class MockDiscord : IDisposable
    {
        public sealed class Req
        {
            public string Method;
            public string Target;
            public string ContentType = "";
            public string UserAgent = "";
            public string Authorization = "";
            public byte[] Body = new byte[0];

            public string BodyText
            {
                get { return Encoding.UTF8.GetString(Body); }
            }

            /// <summary>The Death Summary screenshot posted after the card (files[1]), or null for a post of the card alone.</summary>
            public byte[] Shot
            {
                get { return Part("files[1]"); }
            }

            public byte[] Part(string name)
            {
                string boundary = ContentType.Contains("boundary=") ? ContentType.Substring(ContentType.IndexOf("boundary=") + 9) : null;
                if (boundary == null) return null;
                string text = Encoding.GetEncoding(28591).GetString(Body); // 1 byte per char, so offsets match
                int start = text.IndexOf("name=\"" + name + "\"");
                if (start < 0) return null;
                int data = text.IndexOf("\r\n\r\n", start) + 4;
                int end = text.IndexOf("\r\n--" + boundary, data);
                if (data < 4 || end < 0) return null;
                var result = new byte[end - data];
                Buffer.BlockCopy(Body, data, result, 0, result.Length);
                return result;
            }
        }

        readonly TcpListener listener;
        readonly Thread thread;
        readonly List<Req> requests = new List<Req>();
        int nextId;
        public volatile int RateLimitNext;
        public volatile int FailNext;
        public volatile bool HtmlNext;
        public volatile bool TokenFails;
        public volatile int DelayMs;  // waits this long before each answer
        public string Profile = "{\"id\": \"80351110224678912\", \"username\": \"nelly\", \"global_name\": \"Nelly\", \"avatar\": \"8342729096ea3675442027381ff50dfe\", \"discriminator\": \"0\"}";

        public List<Req> All
        {
            get
            {
                lock (requests) return new List<Req>(requests);
            }
        }
        public readonly List<string> Deleted = new List<string>();

        public int DeletedCount
        {
            get { lock (Deleted) return Deleted.Count; }
        }
        public readonly string Url;

        public MockDiscord()
        {
            listener = new TcpListener(IPAddress.IPv6Any, 0);
            listener.Server.DualMode = true;
            listener.Start();
            Url = "http://localhost:" + ((IPEndPoint)listener.LocalEndpoint).Port;
            thread = new Thread(Serve);
            thread.IsBackground = true;
            thread.Start();
        }

        public int Count
        {
            get
            {
                lock (requests) return requests.Count;
            }
        }

        public Req Last
        {
            get
            {
                lock (requests) return requests.Count > 0 ? requests[requests.Count - 1] : null;
            }
        }

        void Serve()
        {
            while (true)
            {
                TcpClient c;
                try
                {
                    c = listener.AcceptTcpClient();
                }
                catch (Exception)
                {
                    return;
                }
                try
                {
                    Handle(c);
                }
                catch (Exception)
                {
                }
                finally
                {
                    c.Close();
                }
            }
        }

        void Handle(TcpClient c)
        {
            NetworkStream s = c.GetStream();
            var head = new MemoryStream();
            int matched = 0;
            while (matched < 4)
            {
                int b = s.ReadByte();
                if (b < 0) return;
                head.WriteByte((byte)b);
                matched = (b == "\r\n\r\n"[matched]) ? matched + 1 : (b == '\r' ? 1 : 0);
            }
            string[] lines = Encoding.ASCII.GetString(head.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.None);
            string[] first = lines[0].Split(' ');
            var req = new Req();
            req.Method = first[0];
            req.Target = first[1];
            int length = 0;
            foreach (string line in lines)
            {
                int colon = line.IndexOf(':');
                if (colon < 0) continue;
                string key = line.Substring(0, colon).Trim().ToLowerInvariant();
                string value = line.Substring(colon + 1).Trim();
                if (key == "content-length") length = int.Parse(value);
                else if (key == "content-type") req.ContentType = value;
                else if (key == "user-agent") req.UserAgent = value;
                else if (key == "authorization") req.Authorization = value;
            }
            req.Body = new byte[length];
            int read = 0;
            while (read < length)
            {
                int r = s.Read(req.Body, read, length - read);
                if (r <= 0) break;
                read += r;
            }
            int status = 200;
            string body;
            string contentType = "application/json";
            if (HtmlNext)
            {
                // A proxy or antivirus answering in Discord's place.
                HtmlNext = false;
                body = "<html><body>Blocked</body></html>";
                contentType = "text/html";
                lock (requests) requests.Add(req);
            }
            else if (RateLimitNext > 0)
            {
                RateLimitNext--;
                status = 429;
                body = "{\"message\": \"You are being rate limited.\", \"retry_after\": 0.15, \"global\": false}";
            }
            else if (FailNext > 0)
            {
                status = FailNext;
                FailNext = 0;
                body = "{\"message\": \"Unknown Message\", \"code\": 10008}";
                lock (requests) requests.Add(req);
            }
            else if (req.Target.StartsWith("/api/oauth2/token"))
            {
                lock (requests) requests.Add(req);
                if (TokenFails)
                {
                    status = 400;
                    body = "{\"error\": \"invalid_grant\", \"error_description\": \"Invalid code in request.\"}";
                }
                else body = "{\"token_type\": \"Bearer\", \"access_token\": \"tok-123\", \"expires_in\": 604800, \"scope\": \"identify\"}";
            }
            else if (req.Target.StartsWith("/api/v10/users/@me"))
            {
                lock (requests) requests.Add(req);
                if (req.Authorization == "Bearer tok-123") body = Profile;
                else
                {
                    status = 401;
                    body = "{\"message\": \"401: Unauthorized\", \"code\": 0}";
                }
            }
            else if (req.Method == "DELETE")
            {
                status = 204;
                body = "";
                int m = req.Target.IndexOf("/messages/");
                lock (Deleted) Deleted.Add(req.Target.Substring(m + 10).Split('?')[0]);
            }
            else
            {
                string id;
                if (req.Method == "POST") id = (Interlocked.Increment(ref nextId)).ToString();
                else
                {
                    int m = req.Target.IndexOf("/messages/");
                    id = req.Target.Substring(m + 10).Split('?')[0];
                }
                body = "{\"id\": \"" + id + "\", \"channel_id\": \"42\"}";
                lock (requests) requests.Add(req);
            }
            if (status == 429) Interlocked.Increment(ref nextId);
            if (DelayMs > 0) Thread.Sleep(DelayMs);
            byte[] payload = Encoding.UTF8.GetBytes(body);
            string response = "HTTP/1.1 " + status + " X\r\nContent-Type: " + contentType + "\r\nContent-Length: " + payload.Length + "\r\nConnection: close\r\n\r\n";
            byte[] h = Encoding.ASCII.GetBytes(response);
            s.Write(h, 0, h.Length);
            s.Write(payload, 0, payload.Length);
            s.Flush();
        }

        public void Dispose()
        {
            listener.Stop();
        }
    }
}
