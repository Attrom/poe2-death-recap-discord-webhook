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
            Run("embeds", TestEmbeds);
            Run("discord client", TestDiscord);
            Run("discord account", TestDiscordLogin);
            Run("icon", TestIcon);
            Run("death screen", TestDeathScreen);
            Run("death screen at every size", TestDeathScreenSizes);
            Run("engine end to end", TestEngine);
            Run("engine and the death screen", TestEngineDeathScreen);
            Run("engine priming", TestPriming);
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
                "\"other_players\": [\"B\", \"C\"], \"max_screenshots_per_death\": 0, \"auto_add_new_characters\": false, \"log_history_read\": \"C:\\\\x\\\\Client.txt\"}";
            string path = Path.Combine(root, "cfg", "config.json");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, json);
            Settings s = Settings.Load(path);
            Equal(2, s.Characters.Count, "duplicate names merged");
            Equal("B", s.Characters.Count > 1 ? s.Characters[1] : null, "names trimmed");
            Equal(1, s.OtherPlayers.Count, "yours wins over other player");
            Equal(750, s.CaptureDelayMs, "delay");
            Equal(1, s.MaxScreenshotsPerDeath, "max shots clamped to at least 1");
            Check(s.PostTextOnDeath && s.CaptureOnRecapClick, "defaults kept");
            s.Save(path);
            string saved = File.ReadAllText(path);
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
            Check(json.Contains("\"title\":\"\U0001F480 Hero has been slain\""), "title");
            Check(json.Contains("\"description\":\"in **Decay** (area level 65)\""), "description");
            Check(json.Contains("\"value\":\"Level 90 Ranger\""), "character field");
            Check(json.Contains("\"name\":\"Deaths this session\",\"value\":\"3\""), "count field");
            Check(json.Contains("\"color\":11674146"), "colour");
            Check(json.Contains("\"allowed_mentions\":{\"parse\":[]}"), "no mentions");
            Check(json.Contains("\"timestamp\":\"2026-12-02T16:40:18"), "timestamp");
            d.Suicide = true;
            d.AreaName = null;
            d.AreaCode = "MapSpiresOfDeshar";
            d.AreaLevel = 0;
            d.CharLevel = 0;
            json = Json.Serialize(Embeds.ForDeath(d), false);
            Check(json.Contains("died to their own damage"), "suicide title");
            Check(json.Contains("in **Spires Of Deshar**\""), "area from code, no level");
            Check(!json.Contains("\"Character\""), "no character field without a level");
            string edit = Json.Serialize(Embeds.ScreenshotEdit(SampleDeath()), false);
            Check(edit.Contains("\"image\":{\"url\":\"attachment://death-summary.png\"}"), "edit has the image");
            Check(edit.Contains("\"attachments\":[{\"id\":0,\"filename\":\"death-summary.png\"}]"), "edit lists the attachment");
            byte[] png = Embeds.TestImage();
            Check(png.Length > 100 && png[0] == 0x89 && png[1] == (byte)'P', "test image is a PNG");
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
                client.Edit("1", Embeds.ScreenshotEdit(SampleDeath()), png);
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
                    client.Edit("999", Embeds.ScreenshotEdit(SampleDeath()), png);
                }
                catch (DiscordException e)
                {
                    threw = e.Message.StartsWith("HTTP 404");
                }
                Check(threw, "HTTP errors become DiscordException");
                Check(Embeds.TestWebhook(client) == null, "test webhook flow");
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
            s.Username = "Typed";
            Equal("Typed", s.PostName(), "a name typed in Settings wins");
            Settings back = Settings.FromDictionary(s.ToDictionary());
            Check(back.DiscordLinked && back.DiscordName == "nelly" && back.DiscordAvatarUrl == plain.AvatarUrl, "kept in config.json");
            back.UnlinkDiscord();
            Check(!back.DiscordLinked && back.PostAvatar() == "" && back.PostName() == "Typed", "unlinked");

            // Which name posts are made under, said as it is.
            var named = new Settings();
            Equal("Posts are made under the webhook's own name.", named.PostNameNote("above"), "not linked, no name typed");
            named.LinkDiscord(new DiscordProfile { Id = "1", Name = "DiscordDan", AvatarUrl = "https://cdn.discordapp.com/embed/avatars/1.png" });
            Equal("", named.PostName(), "a linked name Discord refuses isn't used");
            string note = named.PostNameNote("in Settings");
            Check(note.Contains("doesn't allow your Discord name \"DiscordDan\"") && note.EndsWith("the webhook's own name."), "and the app says so: " + note);
            named.LinkDiscord(new DiscordProfile { Id = "1", Name = "Tom & Jerry", AvatarUrl = "https://cdn.discordapp.com/embed/avatars/1.png" });
            Equal("Posts are made under your Discord name, Tom & Jerry.", named.PostNameNote("above"), "the linked account's name");
            named.Username = "Exile";
            Equal("Posts are made under the name \"Exile\" typed above.", named.PostNameNote("above"), "a typed name wins, and says so");
            named.Username = "Discord Deaths";
            note = named.PostNameNote("above");
            Check(note.StartsWith("Discord doesn't allow the name \"Discord Deaths\" typed above") && note.EndsWith("your Discord name, Tom & Jerry."), "a typed name Discord refuses: said, and the linked one is used: " + note);
            named.Username = "@everyone";
            note = named.PostNameNote("above");
            Check(note.Contains("(names can't be \"everyone\" or \"here\")") && !note.Contains("clyde"), "the reason fits the name: " + note);

            // Tray balloons show at most 255 characters: which name is used comes first, and it fits.
            var worst = new Settings();
            worst.Username = "Discord " + new string('x', 90);
            worst.LinkDiscord(new DiscordProfile { Id = "1", Name = "Clyde" + new string('y', 40), AvatarUrl = "https://cdn.discordapp.com/embed/avatars/1.png" });
            string balloon = TrayApp.LinkedMessage(worst.DiscordName, worst);
            Check(balloon.Length <= 255, "the balloon after linking fits, both names refused: " + balloon.Length);
            Check(balloon.Contains("Posts are made under the webhook's own name. (Discord doesn't allow") && balloon.EndsWith("; see Settings.)"), "and says which name is used: " + balloon);
            worst.Username = new string('z', 100);
            balloon = TrayApp.LinkedMessage(worst.DiscordName, worst);
            Check(balloon.Length <= 255 && balloon.EndsWith("\"" + new string('z', 29) + "...\" typed in Settings."), "a long name is shortened: " + balloon);
            worst.Username = "Clyde " + new string('w', 90);
            string linkedName = worst.DiscordName;
            worst.UnlinkDiscord();
            balloon = TrayApp.UnlinkedMessage(linkedName, worst);
            Check(balloon.Length <= 255 && balloon.EndsWith("; see Settings.)"), "the balloon after unlinking fits: " + balloon);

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
                    for (int k = 80; k <= 125; k++)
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

                    // Text posts on: the death is posted at once, and watched from then on.
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    Check(Pump(() => server.Count == 1, 5000), "death posted");
                    Death d = engine.Deaths[engine.Deaths.Count - 1];
                    Check(engine.Armed == d && engine.HookInstalled, "watched from the death on, with no wait");
                    Pump(() => d.Status == "Posted", 2000);

                    // YOU HAVE DIED after a click: it wasn't the Death Summary button, so it keeps watching.
                    click(DeathScreen.YouHaveDied);
                    Equal(1, captures, "one screenshot for the click");
                    Check(engine.Armed == d && engine.HookInstalled, "YOU HAVE DIED: still watching");
                    Check(d.DeathScreenSeen, "the death screen was seen");
                    Equal(1, server.Count, "nothing posted");
                    Equal("Posted", d.Status, "the status doesn't change");

                    // The Death Summary: posted, and the watching stops.
                    click(DeathScreen.SummaryTitle);
                    Equal(2, captures, "one screenshot per click");
                    Check(Pump(() => server.Count == 2, 5000), "the Death Summary is posted");
                    Equal("PATCH", server.Last.Method, "added to the death's message");
                    byte[] png = server.Last.Part("files[0]");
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
                    Pump(() => false, 200);
                    Equal(2, captures, "no more screenshots for that death");

                    // Neither after a click: you resurrected, so the watching stops and nothing more is posted.
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    Check(Pump(() => server.Count == 3, 5000), "second death posted");
                    d = engine.Deaths[engine.Deaths.Count - 1];
                    Pump(() => d.Status == "Posted", 2000);
                    click(DeathScreen.YouHaveDied);
                    Check(engine.Armed == d, "still watching");
                    click(null);
                    Check(engine.Armed == null && !engine.HookInstalled, "neither: you resurrected, so the watching stops");
                    Equal(Engine.ResurrectedStatus, d.Status, "the death says so");
                    Pump(() => false, 200);
                    Equal(3, server.Count, "nothing more posted: the text was posted at the death");

                    // Right after the death, neither means the death screen isn't up yet.
                    engine.DeathAnimationMs = 60000;
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    Check(Pump(() => server.Count == 4, 5000), "third death posted");
                    d = engine.Deaths[engine.Deaths.Count - 1];
                    click(null);
                    Check(engine.Armed == d && engine.HookInstalled, "neither during the death animation: still watching");
                    click(DeathScreen.YouHaveDied);
                    // A click on the game's Death Screen Visibility box hides the death screen: not resurrecting.
                    RectangleF visBox = WhereGameDraws(DeathScreen.VisibilityBoxRef, gameRect.Width, gameRect.Height, 1);
                    view = null;
                    engine.OnClick(gameRect.Left + (int)(visBox.X + visBox.Width / 2), gameRect.Top + (int)(visBox.Y + visBox.Height / 2), false);
                    Check(Pump(() => !engine.Checking, 5000), "the click is checked");
                    Check(engine.Armed == d && engine.HookInstalled, "neither after a click on Death Screen Visibility: still watching");
                    click(null);
                    Check(engine.Armed == null, "once the death screen was seen, neither means you resurrected, however soon");
                    engine.DeathAnimationMs = 0;

                    // Clicks that don't count: software-generated, outside the game, with the game in the
                    // background, the click that brings the game to the front.
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    Check(Pump(() => server.Count == 5, 5000), "fourth death posted");
                    d = engine.Deaths[engine.Deaths.Count - 1];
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
                    Check(engine.Armed == d, "or stop the watching");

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
                    Equal(5, server.Count, "and nothing posted");
                    // One blank screenshot may be a black frame of the game. Two in a row, it's how
                    // screenshots come out (exclusive fullscreen): the Death Summary can't be seen, so the
                    // watching stops, and the app says how to fix it.
                    blank = true;
                    click(null);
                    Check(engine.Armed == d && engine.LastError == null, "a blank screenshot: still watching, nothing said yet");
                    click(null);
                    blank = false;
                    Check(engine.Armed == null && !engine.HookInstalled, "two in a row: the watching stops");
                    Equal(Engine.BlankProblem, engine.LastError, "and it says how to fix it");

                    // The next death is watched as usual. The problem is said until a screenshot isn't blank.
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    Check(Pump(() => server.Count == 6, 5000), "fifth death posted");
                    d = engine.Deaths[engine.Deaths.Count - 1];
                    Check(engine.Armed == d && engine.HookInstalled, "watched");
                    Check(Pump(() => d.Status == "Posted", 2000) && engine.LastError == Engine.BlankProblem, "the post that worked doesn't clear the screenshot problem: " + engine.LastError);
                    click(DeathScreen.YouHaveDied);
                    Check(engine.Armed == d && engine.LastError == null, "a screenshot that isn't blank clears it");

                    // The watching ends while a screenshot is being checked: its result is dropped.
                    slowMs = 400;
                    int c0 = captures;
                    view = DeathScreen.SummaryTitle;
                    engine.OnClick(x, y, false);
                    Check(Pump(() => captures > c0, 3000), "a screenshot is being taken");
                    Append(log, D + "Generating level 10 area \"G1_4\" with seed 5\n");
                    engine.PollNow();
                    Check(engine.Armed == null && !engine.Checking, "leaving the death screen stops the watching");
                    Pump(() => false, 800);
                    slowMs = 0;
                    Equal(6, server.Count, "and the late screenshot isn't posted");

                    // The text post fails, then the Death Summary is opened. While it's being posted, the
                    // death can't be posted again: that message carries the death too.
                    Append(log, P + ": Hero has been slain.\n");
                    server.FailNext = 500;
                    engine.PollNow();
                    d = engine.Deaths[engine.Deaths.Count - 1];
                    Check(Pump(() => d.Failed, 5000), "the text post failed");
                    Check(engine.LastError != null, "and it's said");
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
                    Check(server.Last.Method == "POST" && server.Last.Part("files[0]") != null && server.Last.BodyText.Contains("Hero"), "the Death Summary, with the death");
                    Check(!d.Failed && d.Status == "Posted with the Death Summary", "not failed any more: " + d.Status);
                    Check(engine.LastError == null, "and the post that worked clears the last problem");

                    // Screenshots turned off while one is being checked: the watching stops, the result is dropped.
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    Check(Pump(() => server.Count == sent + 2, 5000), "death posted");
                    d = engine.Deaths[engine.Deaths.Count - 1];
                    Pump(() => d.Status == "Posted", 2000);
                    slowMs = 400;
                    c0 = captures;
                    view = DeathScreen.SummaryTitle;
                    engine.OnClick(x, y, false);
                    Check(Pump(() => captures > c0, 3000), "a screenshot is being taken");
                    s.CaptureOnRecapClick = false;
                    engine.ApplySettings(s);
                    Check(engine.Armed == null && !engine.Checking && !engine.HookInstalled, "turning screenshots off stops the watching");
                    Pump(() => false, 800);
                    slowMs = 0;
                    Equal(sent + 2, server.Count, "and the late screenshot isn't posted");
                    s.CaptureOnRecapClick = true;
                    engine.ApplySettings(s);

                    // Text posts off: a death waits for its Death Summary, or is posted as text when it ends without one.
                    s.PostTextOnDeath = false;
                    engine.ApplySettings(s);
                    int n = server.Count;
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    d = engine.Deaths[engine.Deaths.Count - 1];
                    Pump(() => false, 300);
                    Equal(n, server.Count, "text posts off: nothing posted at the death");
                    Equal(Engine.WaitingStatus, d.Status, "it waits for the Death Summary");
                    click(DeathScreen.SummaryTitle);
                    Check(Pump(() => server.Count == n + 1, 5000), "the Death Summary is posted");
                    Equal("POST", server.Last.Method, "as the death's message");
                    Check(server.Last.Part("files[0]") != null && server.Last.BodyText.Contains("Hero"), "with the picture and the death");
                    Check(Pump(() => d.Status == "Posted with the Death Summary", 2000), "status: " + d.Status);

                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    d = engine.Deaths[engine.Deaths.Count - 1];
                    click(DeathScreen.YouHaveDied);
                    Equal(n + 1, server.Count, "still waiting on the death screen");
                    click(null);
                    Check(Pump(() => server.Count == n + 2, 5000), "resurrected without it: posted as text now");
                    Check(server.Last.Method == "POST" && server.Last.Part("files[0]") == null && server.Last.BodyText.Contains("Hero"), "a text post");
                    Check(Pump(() => d.Status == "Posted", 2000), "status: " + d.Status);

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
                    Check(server.Last.Part("files[0]") == null && server.Last.BodyText.Contains("Hero"), "a text post");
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

                    // Leaving the death screen, running out of time, the next death, a game restart: posted as text too.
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
                    Check(server.Last.BodyText.Contains("Alt") && server.Last.Part("files[0]") == null, "a text post of Alt's death");
                    Check(engine.Armed == hero && hero.Status == Engine.WaitingStatus, "Hero's death is still watched");

                    // A name not known yet dies there too (someone else, most likely), and you say it's
                    // yours: posted as text now, although text posts are off.
                    Append(log, P + ": Mystery has been slain.\n");
                    engine.PollNow();
                    Death mystery = engine.Deaths[engine.Deaths.Count - 1];
                    Pump(() => false, 200);
                    Equal(m + 1, server.Count, "not posted");
                    engine.MakeMine("Mystery", mystery);
                    Check(Pump(() => server.Count == m + 2, 5000) && server.Last.BodyText.Contains("Mystery"), "said to be yours: posted as text");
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
                    Check(server.All.GetRange(m, 2).TrueForAll(r => r.BodyText.Contains("Alt") && r.Part("files[0]") == null), "as text");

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
                    Check(server.Last.Part("files[0]") != null && alt.Status == "Posted with the Death Summary", "the Death Summary: " + alt.Status);
                    Equal(deleted, server.DeletedCount, "nothing deleted");

                    // Neither text posts nor screenshots: deaths are only listed, not posted.
                    s.CaptureOnRecapClick = false;
                    engine.ApplySettings(s);
                    m = server.Count;
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    d = engine.Deaths[engine.Deaths.Count - 1];
                    Append(log, D + "Generating level 10 area \"G1_4\" with seed 10\n");
                    engine.PollNow();
                    Pump(() => false, 300);
                    Equal(m, server.Count, "with both off, nothing is posted, even after leaving");
                    Equal("Text posts are off", d.Status, "and the death says why");
                    // Taken for another player's, then said to be yours again: still only listed. But the
                    // death you pick is posted, as the menu says.
                    s.Characters.Add("Spare");
                    engine.ApplySettings(s);
                    Append(log, P + ": Spare has been slain.\n");
                    engine.PollNow();
                    Death spare1 = engine.Deaths[engine.Deaths.Count - 1];
                    Append(log, P + ": Spare has been slain.\n");
                    engine.PollNow();
                    Death spare2 = engine.Deaths[engine.Deaths.Count - 1];
                    Check(spare1 != spare2 && spare2.Status == "Text posts are off", "Spare's deaths are listed: " + spare2.Status);
                    engine.MakeOther("Spare");
                    Check(spare1.Retracted && spare2.Retracted, "taken back");
                    engine.MakeMine("Spare", null);
                    Pump(() => false, 300);
                    Check(!spare1.Retracted && spare1.Status == "Text posts are off" && spare2.Status == "Text posts are off", "said to be yours again: listed, not posted: " + spare1.Status);
                    Equal(m, server.Count, "nothing posted");
                    engine.MakeOther("Spare");
                    engine.MakeMine("Spare", spare2);
                    Check(Pump(() => server.Count == m + 1, 5000), "the one you picked is posted");
                    Pump(() => false, 300);
                    Equal(m + 1, server.Count, "only that one");
                    Check(server.Last.BodyText.Contains("Spare") && server.Last.Part("files[0]") == null && spare1.Status == "Text posts are off", "as text; the other stays listed");
                    s.CaptureOnRecapClick = true;
                    engine.ApplySettings(s);

                    // Paused meanwhile: not posted.
                    n = server.Count;
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    d = engine.Deaths[engine.Deaths.Count - 1];
                    engine.Paused = true;
                    Pump(() => false, 300);
                    Equal(n, server.Count, "paused: not posted");
                    Equal("Text posts are off", d.Status, "and it says why");
                    engine.Paused = false;

                    // Quitting while a screenshot is being checked: nothing more is posted, nothing breaks.
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    Death w = engine.Armed;
                    Check(w != null && w.Status == Engine.WaitingStatus, "watched");
                    slowMs = 400;
                    c0 = captures;
                    view = DeathScreen.SummaryTitle;
                    engine.OnClick(x, y, false);
                    Check(Pump(() => captures > c0, 3000), "a screenshot is being taken");
                    engine.Dispose();  // quitting
                    Pump(() => false, 800);
                    slowMs = 0;
                    Equal(n, server.Count, "quit meanwhile: the late screenshot isn't posted");
                    Check(w.Shots == 0 && !w.RecapPending && w.Status == Engine.WaitingStatus, "nor looked at: " + w.Status);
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

                    Append(log, D + "Generating level 65 area \"MapDecay\" with seed 2\n" + P + "[SCENE] Set Source [Decay]\n" + P + ": Hero has been slain.\n");
                    engine.PollNow();
                    Check(Pump(() => server.Count == 1, 5000), "death posted");
                    Death d = engine.Deaths.Count > 0 ? engine.Deaths[engine.Deaths.Count - 1] : null;
                    Check(d != null && d.Character == "Hero" && d.Number == 1 && d.Owner == DeathOwner.Mine, "death recorded");
                    Check(server.Last.BodyText.Contains("in **Decay** (area level 65)"), "posted text");
                    Check(engine.Armed == d && engine.HookInstalled, "armed with the mouse hook installed");
                    Pump(() => d.Status == "Posted", 2000);
                    Equal("Posted", d.Status, "status after posting");

                    Rectangle area = gameRect;
                    int bx = area.Left + area.Width / 2, by = area.Top + area.Height / 2;
                    engine.OnClick(bx, by, true);
                    engine.OnClick(area.Right + 50, area.Top + 5, false);
                    foreground = false;
                    engine.OnClick(bx, by, false);
                    foreground = true;
                    Pump(() => false, 400);
                    Equal(1, server.Count, "injected, outside and background clicks ignored");
                    Equal(0, d.Shots, "no screenshot yet");

                    engine.OnClick(bx, by, false);
                    Check(Pump(() => server.Count == 2, 5000), "screenshot posted after a real click");
                    MockDiscord.Req r = server.Last;
                    Equal("PATCH", r.Method, "screenshot edits the death message");
                    Equal("/api/webhooks/1/tok/messages/1", r.Target, "edits the right message");
                    Check(r.BodyText.Contains("attachment://death-summary.png"), "embed shows the image");
                    byte[] png = r.Part("files[0]");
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
                    engine.OnClick(bx, by, false);
                    Pump(() => false, 300);
                    Equal(2, server.Count, "only one screenshot per death");

                    // Respawn before clicking: disarmed, nothing captured.
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    Check(Pump(() => server.Count == 3, 5000), "second death posted");
                    Check(engine.Armed != null, "armed again");
                    engine.DeathAnimationMs = 60000;
                    shows = null;
                    engine.OnClick(area.Left + 5, area.Top + 5, false);
                    Pump(() => !engine.Checking, 5000);
                    Check(engine.Armed != null, "a click right after the death, before the death screen is up, doesn't stop the watching");
                    engine.DeathAnimationMs = 0;
                    shows = DeathScreen.SummaryTitle;
                    Append(log, D + "Generating level 65 area \"MapDecay\" with seed 3\n");
                    engine.PollNow();
                    Check(engine.Armed == null && !engine.HookInstalled, "area change disarms");
                    Equal(2, engine.Deaths[engine.Deaths.Count - 1].Number, "session count");

                    // The capture is skipped if the game isn't in front when it's due.
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    Check(Pump(() => server.Count == 4, 5000), "third death posted");
                    engine.OnClick(bx, by, false);
                    foreground = false;
                    Pump(() => false, 500);
                    foreground = true;
                    Equal(4, server.Count, "no capture when the game lost focus");

                    // Resurrect: neither text is on the screenshot after the click, so the watching stops.
                    // Clicks outside the game, and the click that brings it to the front, don't count.
                    shows = null;
                    engine.OnClick(area.Right + 50, area.Top + 5, false);
                    Check(engine.Armed != null && engine.HookInstalled && !engine.Checking, "a click outside the game window doesn't count");
                    engine.OnClick(area.Left + 5, area.Top + 5, false, new IntPtr(777));
                    Check(engine.Armed != null && !engine.Checking, "nor the click that brings the game to the front");
                    engine.OnClick(area.Left + 5, area.Top + 5, false, new IntPtr(4242));
                    Check(Pump(() => engine.Armed == null && !engine.HookInstalled, 5000), "a click after which neither text is on screen (Resurrect) stops the watching");
                    Pump(() => false, 300);
                    Equal(4, server.Count, "and nothing is posted");
                    shows = DeathScreen.SummaryTitle;

                    // Edit fails: the screenshot is posted as a new message.
                    engine.Disarm("test");
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    Check(Pump(() => server.Count == 5, 5000), "fourth death posted");
                    server.FailNext = 404;
                    engine.OnClick(bx, by, false);
                    Check(Pump(() => server.Count == 7, 5000), "edit failed, then a new message");
                    Equal("POST", server.Last.Method, "fallback is a new post");
                    Check(server.Last.Part("files[0]") != null, "fallback carries the image");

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

                    // New characters are added automatically.
                    int sessionBefore = engine.SessionDeaths;
                    Append(log, D + "Generating level 1 area \"G1_1\" with seed 9\n" + P + ": Alt_Char has been slain.\n");
                    engine.PollNow();
                    Check(Pump(() => server.Count == before + 1, 5000), "new character's death posted");
                    Check(s.IsMine("Alt_Char") && s.AutoAdded.Contains("Alt_Char"), "new character added automatically");
                    Check(engine.Armed != null && engine.Armed.Character == "Alt_Char", "a new character's first death gets its screenshot too");

                    // Your character dies in the same area: the name added before it was someone else,
                    // and so is someone new dying after you.
                    Append(log, P + ": Hero has been slain.\n" + P + ": Partyguy has been slain.\n");
                    engine.PollNow();
                    Check(Pump(() => server.Count == before + 2, 5000), "your death posted");
                    Pump(() => false, 300);
                    Equal(before + 2, server.Count, "the other death isn't posted");
                    Check(engine.Armed != null && engine.Armed.Character == "Hero", "your death is the one watched");
                    Check(!s.IsMine("Partyguy") && s.IsOther("Partyguy"), "remembered as another player");
                    Equal(DeathOwner.OtherPlayer, engine.Deaths[engine.Deaths.Count - 1].Owner, "listed as another player");
                    Check(s.IsOther("Alt_Char") && !s.IsMine("Alt_Char"), "the name that died in your area before you is another player");
                    Death altDeath = engine.Deaths.Find(x => x.Character == "Alt_Char");
                    Check(Pump(() => server.DeletedCount == 1 && altDeath.Status == "Removed from Discord: another player", 5000), "and its post is deleted from Discord: " + altDeath.Status);
                    Check(altDeath.Owner == DeathOwner.OtherPlayer && altDeath.MessageId == null, "listed as another player's");
                    Equal(sessionBefore + 1, engine.SessionDeaths, "a death taken back isn't counted in the session");
                    engine.Disarm("test");

                    // A name added before, dying again: a name never seen dying right after it isn't
                    // added, since one of the two isn't you.
                    Append(log, D + "Generating level 3 area \"G1_3\" with seed 11\n" + P + ": Alt2 has been slain.\n");
                    engine.PollNow();
                    Check(Pump(() => server.Count == before + 3, 5000), "Alt2 posted");
                    Append(log, D + "Generating level 4 area \"G1_4\" with seed 12\n" + P + ": Alt2 has been slain.\n" + P + ": Mystery has been slain.\n");
                    engine.PollNow();
                    Check(Pump(() => server.Count == before + 4, 5000), "Alt2 posted again");
                    Pump(() => false, 300);
                    Equal(before + 4, server.Count, "Mystery isn't posted");
                    Death mystery = engine.Deaths[engine.Deaths.Count - 1];
                    Check(mystery.Character == "Mystery" && mystery.Owner == DeathOwner.Unsure && mystery.Status.Contains("probably another player"), "listed as unsure: " + mystery.Status);
                    Check(!s.IsMine("Mystery") && !s.IsOther("Mystery"), "and not remembered either way");
                    Check(engine.Armed != null && engine.Armed.Character == "Alt2", "Alt2's death is still the one watched");
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    Check(Pump(() => server.Count == before + 5, 5000), "your death posted");
                    Check(s.IsOther("Alt2"), "Alt2 died in the same area as your character, so it's another player");
                    Check(s.IsOther("Mystery"), "so is the name held back");
                    Check(engine.Armed != null && engine.Armed.Character == "Hero", "your death takes over the watching");
                    Check(Pump(() => server.DeletedCount == 3, 5000), "both of Alt2's posts are deleted");

                    // A quest reward: the name is yours, and the names added before it that died in this area aren't.
                    Append(log, D + "Generating level 5 area \"G1_5\" with seed 13\n" + P + ": Pal has been slain.\n");
                    engine.PollNow();
                    Check(Pump(() => server.Count == before + 6, 5000), "Pal posted");
                    Check(engine.Armed != null && engine.Armed.Character == "Pal", "Pal watched");
                    Append(log, P + ": Alt4 has received +10% to [Resistances|Cold Resistance].\n");
                    engine.PollNow();
                    Check(s.IsSure("Alt4"), "a quest reward makes the name surely yours");
                    Check(s.IsOther("Pal") && engine.Armed == null && !engine.HookInstalled, "Pal died in your area, so it's another player and isn't watched");
                    Check(Pump(() => server.DeletedCount == 4, 5000), "Pal's post is deleted");
                    Append(log, P + ": Friend has received +1 [Charm] Slot.\n");
                    engine.PollNow();
                    Check(s.IsOther("Friend") && !s.IsMine("Friend"), "a quest reward doesn't override another player");

                    // What you say from the deaths list. A death held back is posted when you say it's yours.
                    engine.MakeMine("Mystery", mystery);
                    Check(s.IsSure("Mystery") && !s.IsOther("Mystery"), "you can say a name is yours");
                    Check(Pump(() => server.Count == before + 7, 5000), "its held-back death is posted then");
                    Check(mystery.Owner == DeathOwner.Mine && server.Last.BodyText.Contains("Mystery"), "as yours");
                    Append(log, P + ": Alt4 has been slain.\n");
                    engine.PollNow();
                    Check(Pump(() => server.Count == before + 8, 5000), "Alt4 posted");
                    Check(engine.Armed != null && engine.Armed.Character == "Alt4", "Alt4 watched");
                    engine.MakeOther("Alt4");
                    Check(s.IsOther("Alt4") && !s.IsMine("Alt4"), "you can say a name isn't yours");
                    Check(engine.Armed == null && !engine.HookInstalled, "and its death isn't watched any more");
                    Check(Pump(() => server.DeletedCount == 5, 5000), "and its post is deleted");

                    // A watched new name that then joins your area was someone else: the watching stops.
                    Append(log, D + "Generating level 2 area \"G1_2\" with seed 10\n" + P + ": Newguy has been slain.\n");
                    engine.PollNow();
                    Check(Pump(() => server.Count == before + 9, 5000), "new name's death posted");
                    Check(engine.Armed != null && engine.Armed.Character == "Newguy", "new name watched");
                    Append(log, P + ": Newguy has joined the area.\n");
                    engine.PollNow();
                    Check(s.IsOther("Newguy") && engine.Armed == null && !engine.HookInstalled, "watching stops when the name turns out to be another player");
                    Check(Pump(() => server.DeletedCount == 6, 5000), "and its post is deleted");

                    // A name known from before takes the watching over from one seen for the first time.
                    Append(log, D + "Generating level 6 area \"G1_6\" with seed 14\n" + P + ": Alt5 has been slain.\n");
                    engine.PollNow();
                    Check(Pump(() => server.Count == before + 10, 5000), "Alt5 posted");
                    Append(log, D + "Generating level 7 area \"G1_7\" with seed 15\n" + P + ": Newpal has been slain.\n" + P + ": Alt5 has been slain.\n");
                    engine.PollNow();
                    Check(Pump(() => server.Count == before + 12, 5000), "both posted");
                    Check(engine.Armed != null && engine.Armed.Character == "Alt5", "the name known from before is the one watched");
                    int beforePause = server.Count;

                    // Paused: listed, not posted, not armed.
                    engine.Paused = true;
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    Pump(() => false, 300);
                    Pump(() => false, 300);
                    Equal(beforePause, server.Count, "paused: nothing posted");
                    Check(engine.Armed == null, "paused: not armed");
                    engine.Paused = false;

                    // A new game start resets the session count.
                    Append(log, "2026/12/02 18:00:00 ***** LOG FILE OPENING *****\n" + P + ": Hero has been slain.\n");
                    engine.PollNow();
                    Check(Pump(() => server.Count == beforePause + 1, 5000), "posted after restart");
                    Equal(1, engine.Deaths[engine.Deaths.Count - 1].Number, "count restarts with the game");
                    Check(engine.Armed != null, "armed after that death");
                    Append(log, "2026/12/02 18:05:00 ***** LOG FILE OPENING *****\n");
                    engine.PollNow();
                    Check(engine.Armed == null && !engine.HookInstalled, "a game restart disarms");

                    // Saying a name is yours brings back all its deaths that were taken back.
                    Check(Pump(() => server.DeletedCount == 9, 5000), "Newpal's post and both of Alt5's were deleted when your character died in their area");
                    int beforeClaim = server.Count;
                    engine.MakeMine("Alt5", null);
                    Check(Pump(() => server.Count == beforeClaim + 2, 5000), "both of Alt5's deaths are posted again");
                    Check(engine.Deaths.FindAll(x => x.Character == "Alt5").TrueForAll(x => x.Owner == DeathOwner.Mine && !x.Retracted), "and listed as yours");

                    // A Death Summary posted as its own message is taken back too, and a failed removal can be retried.
                    int b4 = server.Count, d4 = server.DeletedCount;
                    Append(log, D + "Generating level 8 area \"G1_8\" with seed 16\n" + P + ": Snapguy has been slain.\n");
                    engine.PollNow();
                    Check(Pump(() => server.Count == b4 + 1, 5000), "Snapguy posted");
                    Check(engine.Armed != null && engine.Armed.Character == "Snapguy", "Snapguy watched");
                    server.FailNext = 404;
                    engine.OnClick(bx, by, false);
                    Check(Pump(() => server.Count == b4 + 3, 5000), "the edit failed, so the recap is its own message");
                    Death snap = engine.Deaths.Find(x => x.Character == "Snapguy");
                    Check(Pump(() => snap.RecapMessageId != null, 3000), "the recap message is remembered");
                    server.FailNext = 500;
                    Append(log, P + ": Snapguy has joined the area.\n");
                    engine.PollNow();
                    Check(Pump(() => snap.Failed && snap.Status.Contains("couldn't be removed"), 5000), "a failed removal is shown: " + snap.Status);
                    Equal(d4 + 1, server.DeletedCount, "the recap message was removed");
                    engine.RetryDelete(snap);
                    Check(Pump(() => server.DeletedCount == d4 + 2 && !snap.Failed && snap.Status == "Removed from Discord: another player", 5000), "removing it again works: " + snap.Status);

                    // Webhook failure is reported.
                    server.FailNext = 500;
                    string note = null;
                    engine.Notify += (m, err) => note = m;
                    engine.Disarm("test");
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    Check(Pump(() => note != null, 5000), "failure notified");
                    Death failedDeath = engine.Deaths[engine.Deaths.Count - 1];
                    Check(failedDeath.Failed && failedDeath.Status.StartsWith("Failed: HTTP 500"), "failure shown on the death");
                    engine.Disarm("test");
                    engine.Retry(failedDeath);
                    Check(Pump(() => failedDeath.Status == "Posted", 5000), "retry posts it");

                    // Following another log file stops the watching.
                    Append(log, P + ": Hero has been slain.\n");
                    engine.PollNow();
                    Check(engine.Armed != null, "armed before switching logs");
                    string otherLog = Path.Combine(root, "engine-other.txt");
                    File.WriteAllText(otherLog, "");
                    s.LogPath = otherLog;
                    engine.ApplySettings(s);
                    Check(engine.Armed == null && !engine.HookInstalled, "switching to another log disarms");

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
                    Check(d.Failed && d.Status.Contains("no Discord webhook"), "no webhook shown");
                    Append(log, "2026/12/02 16:41:00 1 2 [INFO Client 16124] : Hero has been slain.\n");
                    engine.PollNow();
                    int listed = engine.Deaths.Count;
                    s.LogPath = log.Replace('\\', '/');
                    engine.ApplySettings(s);
                    Check(Pump(() => !engine.Priming && engine.LogPath != null, 3000), "primed again");
                    Equal(listed, engine.Deaths.Count, "reading the same log again doesn't list its deaths twice");
                }
                finally
                {
                    engine.Dispose();
                }

                var s2 = new Settings();
                s2.LogPath = Path.Combine(root, "does-not-exist.txt");
                var e2 = new Engine(s2, ui);
                e2.DetectLog = () => null;
                e2.Start();
                Equal("Game log not found", e2.Headline, "missing log reported");
                e2.DetectLog = () => log;
                e2.PollNow();
                Check(Pump(() => e2.LogPath != null, 1000) == false, "detection waits 10 s between tries");
                e2.Dispose();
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
            Installer.Uninstall(true);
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
                Check(FindText(setup, "Yours, posted (1): Hero") && FindText(setup, "never posted (1): Mate"), "setup shows the characters found in the log");
                Check(FindText(setup, "click the game's Death Summary button") && FindText(setup, "from Path of Exile 2 1.0"), "setup says how the Death Summary is caught, and from when");
                Check(FindText(setup, "After setup, you can link your Discord account from the tray icon's menu") && !FindText(setup, "right-click the tray icon"), "setup doesn't point to a tray icon that isn't there yet");
                Rectangle area = Screen.FromPoint(Cursor.Position).WorkingArea;
                Check(setup.Height <= area.Height && setup.Width <= area.Width, "the setup window fits the screen");
                setup.Close();
            }
            s.Characters.Add("Hero");
            s.WebhookUrl = "https://discord.com/api/webhooks/1/abcdefghijklmnop";
            using (var app = new TrayApp(s, false, false))
            {
                app.Engine.DetectLog = () => null;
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
                    Check(FindText(main, "right-click the tray icon and choose Link your Discord account"), "the Settings tab points to the tray icon's menu for linking");
                    tabs.ShowTab(2);
                    Pump(() => false, 500);
                    Snap(main, "main-recap");
                    Check(FindText(main, "Screenshots are on."), "the Death Summary tab says screenshots are on, with nothing to set up");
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
                rs.CaptureOnRecapClick = false;
                var engine = new Engine(rs, ui);
                engine.DetectLog = () => null;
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
