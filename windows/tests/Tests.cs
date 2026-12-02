using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DeathRecapPoster.Tests
{
    /// <summary>
    /// Console test runner. Usage: tests.exe [path to a real Client.txt] [path to a Python config.json]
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
            string realLog = rest.Count > 0 ? rest[0] : null;
            string pythonConfig = rest.Count > 1 ? rest[1] : null;

            Run("parser", TestParser);
            Run("tailer", TestTailer);
            Run("read tail", TestReadTail);
            Run("geometry", TestFrac);
            Run("json and settings", TestSettings);
            Run("character bookkeeping", TestCharacters);
            Run("embeds", TestEmbeds);
            Run("discord client", TestDiscord);
            Run("icon", TestIcon);
            Run("engine end to end", TestEngine);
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
            if (pythonConfig != null) Run("python config", () => TestPythonConfig(pythonConfig));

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

        // --- geometry -----------------------------------------------------------------------

        static void TestFrac()
        {
            var client = new Rectangle(100, 50, 1000, 500);
            double[] r = { 0.2, 0.4, 0.3, 0.6 };
            Check(Frac.Valid(r), "valid rect");
            Check(!Frac.Valid(new double[] { 0.2, 0.4, 0.2005, 0.6 }), "too thin");
            Check(!Frac.Valid(new double[] { 0.2, 0.4, 1.3, 0.6 }), "out of range");
            Check(!Frac.Valid(null) && !Frac.Valid(new double[] { 1, 2 }), "wrong shape");
            Check(Frac.Contains(r, client, 350, 300), "inside");
            Check(!Frac.Contains(r, client, 450, 300), "outside x");
            Check(!Frac.Contains(r, client, 350, 400), "outside y");
            Check(Frac.Contains(new double[] { 0.3, 0.6, 0.2, 0.4 }, client, 350, 300), "corners in any order");
            Check(!Frac.Contains(r, Rectangle.Empty, 350, 300), "empty window");
            Equal(new Rectangle(300, 250, 100, 100), Frac.ToScreen(r, client), "to screen");
        }

        // --- settings -----------------------------------------------------------------------

        static void TestSettings()
        {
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
            Check(Frac.Valid(s.ButtonRect) && s.ButtonRect[3] == 0.4, "button rect read");
            Check(s.CaptureRect == null, "null capture rect");
            Equal(750, s.CaptureDelayMs, "delay");
            Equal(1, s.MaxScreenshotsPerDeath, "max shots clamped to at least 1");
            Check(s.PostTextOnDeath && s.CaptureOnRecapClick, "defaults kept");
            s.Save(path);
            string saved = File.ReadAllText(path);
            Check(saved.Contains("\"future_key\""), "unknown key kept");
            Check(saved.Contains("\"auto_add_new_characters\": false"), "the old auto-add option is kept for the Python version");
            Equal(@"C:\x\Client.txt", s.HistoryRead, "history marker read");
            Check(saved.Contains("\n  \"webhook_url\""), "pretty printed");
            Settings again = Settings.Load(path);
            Equal(s.WebhookUrl, again.WebhookUrl, "round trip");
            Equal(0.3, again.ButtonRect[2], "round trip rect");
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
            Check(edit.Contains("\"image\":{\"url\":\"attachment://death-recap.png\"}"), "edit has the image");
            Check(edit.Contains("\"attachments\":[{\"id\":0,\"filename\":\"death-recap.png\"}]"), "edit lists the attachment");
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
                Check(r.BodyText.Contains("name=\"files[0]\"; filename=\"death-recap.png\""), "file part");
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
                Rectangle crop = Frac.ToScreen(new double[] { 0.5, 0, 1, 1 }, client);
                using (Bitmap half = ScreenCapture.Capture(crop, 0))
                {
                    Color c = half.GetPixel(5, 5);
                    Check(half.Width == 200 && c.R > 200 && c.B < 50, "crop to a fraction of the window");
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

        // --- engine -------------------------------------------------------------------------

        static void TestEngine()
        {
            using (var server = new MockDiscord())
            using (var ui = new Control())
            {
                IntPtr force = ui.Handle;
                // A pretend game window: no real window or screen capture is involved here
                // (TestCapture covers real captures).
                var gameRect = new Rectangle(1000, 500, 500, 300);
                var captured = new List<Rectangle>();
                string log = Path.Combine(root, "engine-client.txt");
                File.WriteAllText(log, D + "Generating level 10 area \"G1_4\" with seed 1\n");
                var s = new Settings();
                s.WebhookUrl = server.Url + "/api/webhooks/1/tok";
                s.Characters.Add("Hero");
                s.LogPath = log;
                s.ButtonRect = new double[] { 0.4, 0.4, 0.6, 0.6 };
                s.CaptureRect = new double[] { 0.0, 0.0, 0.5, 1.0 };
                s.CaptureDelayMs = 150;
                var engine = new Engine(s, ui);
                bool foreground = true;
                engine.FindGameWindow = () => new IntPtr(4242);
                engine.IsForeground = h => foreground && h == new IntPtr(4242);
                engine.ClientRect = h => gameRect;
                engine.CaptureScreen = (region, maxWidth) =>
                {
                    captured.Add(region);
                    var bmp = new Bitmap(region.Width, region.Height, PixelFormat.Format24bppRgb);
                    using (Graphics g = Graphics.FromImage(bmp)) g.Clear(Color.FromArgb(0, 0, 255));
                    return bmp;
                };
                engine.DetectLog = () => null;
                engine.ClickElsewhereGraceMs = 0;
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
                Check(r.BodyText.Contains("attachment://death-recap.png"), "embed shows the image");
                byte[] png = r.Part("files[0]");
                Check(png != null && png.Length > 0, "png part present");
                if (png != null)
                {
                    using (var bmp = new Bitmap(new MemoryStream(png)))
                    {
                        Equal(250, bmp.Width, "image is the left half of the game window");
                        Color c = bmp.GetPixel(125, 150);
                        Check(c.B > 200 && c.G < 60, "image has the captured pixels, got " + c);
                    }
                }
                Equal(1, captured.Count, "one capture");
                Equal(new Rectangle(1000, 500, 250, 300), captured.Count > 0 ? captured[0] : Rectangle.Empty, "captured the calibrated panel area");
                Check(engine.Armed == null && !engine.HookInstalled, "disarmed after the screenshot, hook removed");
                Pump(() => d.Status == "Posted with the Death Recap", 2000);
                Equal("Posted with the Death Recap", d.Status, "status after the screenshot");
                engine.OnClick(bx, by, false);
                Pump(() => false, 300);
                Equal(2, server.Count, "only one screenshot per death");

                // Respawn before clicking: disarmed, nothing captured.
                Append(log, P + ": Hero has been slain.\n");
                engine.PollNow();
                Check(Pump(() => server.Count == 3, 5000), "second death posted");
                Check(engine.Armed != null, "armed again");
                engine.ClickElsewhereGraceMs = 60000;
                engine.OnClick(area.Left + 5, area.Top + 5, false);
                Check(engine.Armed != null, "clicks right after the death (death animation) don't disarm");
                engine.ClickElsewhereGraceMs = 0;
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

                // A click elsewhere in the game (Resurrect) stops the watching; clicks outside the game don't.
                engine.OnClick(area.Right + 50, area.Top + 5, false);
                Check(engine.Armed != null && engine.HookInstalled, "a click outside the game window doesn't disarm");
                engine.OnClick(area.Left + 5, area.Top + 5, false, new IntPtr(777));
                Check(engine.Armed != null, "the click that brings the game to the front doesn't disarm");
                engine.OnClick(area.Left + 5, area.Top + 5, false, new IntPtr(4242));
                Check(engine.Armed == null && !engine.HookInstalled, "a click elsewhere in the game disarms");
                Pump(() => false, 300);
                Equal(4, server.Count, "and takes no screenshot");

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

                // A Death Recap posted as its own message is taken back too, and a failed removal can be retried.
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

                engine.Dispose();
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
                engine.Dispose();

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
                setup.Close();
            }
            s.Characters.Add("Hero");
            s.WebhookUrl = "https://discord.com/api/webhooks/1/abcdefghijklmnop";
            s.ButtonRect = new double[] { 0.4, 0.4, 0.6, 0.6 };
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
                    tabs.ShowTab(2);
                    Pump(() => false, 500);
                    Snap(main, "main-recap");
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

        static void TestPythonConfig(string path)
        {
            Settings s = Settings.Load(path);
            Check(DiscordClient.LooksLikeWebhook(s.WebhookUrl), "webhook read from the Python config");
            Check(s.Characters.Count > 0, "characters read from the Python config");
            Check(s.LogPath.EndsWith("Client.txt"), "log path read");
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
