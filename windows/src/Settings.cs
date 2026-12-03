using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace DeathRecapPoster
{
    /// <summary>
    /// The settings in config.json. Unknown keys are kept when saving.
    /// </summary>
    internal sealed class Settings
    {
        public string WebhookUrl = "";
        public List<string> Characters = new List<string>();
        public List<string> OtherPlayers = new List<string>();
        public List<string> AutoAdded = new List<string>();
        public List<string> AutoAddedAt = new List<string>();  // "yyyy/MM/dd HH:mm:ss Name": the death that added each guess
        public string LogPath = "";
        public string HistoryRead = "";  // the log whose history was read for characters
        public long HistoryReadTo;       // how far that log was read (bytes): the next start reads on from there, 0 = unknown
        public string HistoryHead = "";  // LogFiles.Head of that log then, to tell it was replaced since ("" = unknown)
        public string DiscordUserId = "";     // the linked Discord account, or ""
        public string DiscordName = "";
        public string DiscordAvatarUrl = "";
        public int CaptureDelayMs = 400;
        public int MaxScreenshotsPerDeath = 1;
        public int ArmTimeoutS = 600;
        public int MaxImageWidth = 1920;
        public string SaveDir = "";
        public string WindowClass = "POEWindowClass";
        public string WindowTitle = "";
        public int PollIntervalMs = 250;

        Dictionary<string, object> extra = new Dictionary<string, object>();

        // Keys of older versions, no longer read, are kept as they are like any unknown key:
        // username (posts have the linked Discord account's name, else the webhook's own),
        // post_text_on_death and capture_on_recap_click (a death is always posted once it's known
        // how it ended: with its Death Summary screenshot if you open it, else as text).
        static readonly string[] KnownKeys =
        {
            "webhook_url", "characters", "other_players", "auto_added_characters", "auto_added_at", "log_history_read",
            "log_read_to", "log_head", "log_path",
            "capture_delay_ms", "max_screenshots_per_death", "arm_timeout_s", "max_image_width", "save_dir",
            "window_class", "window_title", "poll_interval_ms", "discord_user_id", "discord_name", "discord_avatar_url",
        };

        public bool DiscordLinked
        {
            get { return !string.IsNullOrEmpty(DiscordUserId); }
        }

        /// <summary>The name posts are made under: the linked Discord account's. "" = the webhook's own.</summary>
        public string PostName()
        {
            return DiscordLinked ? DiscordLogin.WebhookName(DiscordName) : "";
        }

        /// <summary>
        /// Which name posts are made under, in a sentence, and why when Discord doesn't allow the
        /// linked account's name. brief: for a tray balloon, which shows at most 255 characters:
        /// a long name shortened, and a refused name only named (Settings says why).
        /// </summary>
        public string PostNameNote(bool brief)
        {
            string linked = DiscordLinked ? (DiscordName ?? "").Trim() : "";
            string allowed = DiscordLogin.WebhookName(linked);
            if (allowed.Length > 0) return "Posts are made under your Discord name, " + Shown(allowed, brief) + ".";
            if (linked.Length == 0) return "Posts are made under the webhook's own name.";
            if (brief) return "Posts are made under the webhook's own name. (Discord doesn't allow \"" + Shown(linked, true) + "\"; see Settings.)";
            return "Discord doesn't allow your Discord name \"" + linked + "\" for posts (" + DiscordLogin.WhyRefused(linked) + "), so posts are made under the webhook's own name.";
        }

        // A name as said: shortened in a balloon.
        static string Shown(string name, bool brief)
        {
            return brief && name.Length > 32 ? name.Substring(0, 29) + "..." : name;
        }

        /// <summary>The picture posts are made with: the linked Discord account's, else "" (the webhook's own).</summary>
        public string PostAvatar()
        {
            return DiscordLinked ? (DiscordAvatarUrl ?? "") : "";
        }

        public void LinkDiscord(DiscordProfile p)
        {
            DiscordUserId = p.Id ?? "";
            DiscordName = p.Name ?? "";
            DiscordAvatarUrl = p.AvatarUrl ?? "";
        }

        public void UnlinkDiscord()
        {
            DiscordUserId = "";
            DiscordName = "";
            DiscordAvatarUrl = "";
        }

        // --- characters ------------------------------------------------------------------
        //
        // Nobody picks characters: every name that dies in the game log is yours, unless the log
        // shows it's someone else. Characters holds the names whose deaths are posted, OtherPlayers
        // the ones that never are. AutoAdded is the part of Characters that is only a guess (seen
        // dying, nothing more); the rest is sure: you said so, or the name got a quest reward.

        static int IndexOf(List<string> list, string name)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i].Trim(), (name ?? "").Trim(), StringComparison.OrdinalIgnoreCase)) return i;
            }
            return -1;
        }

        static bool Remove(List<string> list, string name)
        {
            bool removed = false;
            int i;
            while ((i = IndexOf(list, name)) >= 0)
            {
                list.RemoveAt(i);
                removed = true;
            }
            return removed;
        }

        public bool IsMine(string name)
        {
            return IndexOf(Characters, name) >= 0;
        }

        public bool IsOther(string name)
        {
            return IndexOf(OtherPlayers, name) >= 0;
        }

        /// <summary>True for names added because they died, with nothing else known about them.</summary>
        public bool IsAutoAdded(string name)
        {
            return IndexOf(AutoAdded, name) >= 0;
        }

        /// <summary>Surely yours: you said so, or it got a quest reward.</summary>
        public bool IsSure(string name)
        {
            return IsMine(name) && !IsAutoAdded(name);
        }

        /// <summary>You say the character is yours: its deaths are always posted.</summary>
        public bool SetMine(string name)
        {
            bool changed = Remove(OtherPlayers, name);
            changed |= Remove(AutoAdded, name);
            if (!IsMine(name))
            {
                Characters.Add(name);
                changed = true;
            }
            return changed;
        }

        /// <summary>You say the character isn't yours: its deaths are never posted.</summary>
        public bool SetOther(string name)
        {
            bool changed = Remove(Characters, name);
            Remove(AutoAdded, name);
            if (!IsOther(name))
            {
                OtherPlayers.Add(name);
                changed = true;
            }
            return changed;
        }

        /// <summary>
        /// The character got a quest reward, so it's yours. A name already known to be someone
        /// else's stays that way.
        /// </summary>
        public bool ConfirmMine(string name)
        {
            if (IsOther(name)) return false;
            bool changed = Remove(AutoAdded, name);
            if (!IsMine(name))
            {
                Characters.Add(name);
                changed = true;
            }
            return changed;
        }

        /// <summary>
        /// Learns from what the game log says: players who joined or left your area are someone
        /// else, names with quest rewards are yours, and a name that died in the same area as
        /// one of yours, or there before one of yours got a quest reward (with no loading screen
        /// between), is someone else, since you can't switch characters without one. Names that
        /// only died are left for later: they're added when they die while the app runs. Returns
        /// true if anything changed.
        /// </summary>
        public bool Learn(IEnumerable<SeenCharacter> seen)
        {
            bool changed = false;
            foreach (SeenCharacter c in seen)
            {
                if (c.OtherPlayer) changed |= MarkOtherPlayer(c.Name);
            }
            foreach (SeenCharacter c in seen)
            {
                if (c.Rewarded) changed |= ConfirmMine(c.Name);
            }
            foreach (SeenCharacter c in seen)
            {
                if (!IsSure(c.Name)) continue;
                foreach (string n in c.DiedNear)
                {
                    if (!IsSure(n)) changed |= MarkOtherPlayer(n);
                }
            }
            return changed;
        }

        const string AddedAtFormat = "yyyy/MM/dd HH:mm:ss";

        /// <summary>Remembers the death that added a guess (its log line's time).</summary>
        public void NoteAddedAt(string name, DateTime when)
        {
            string n = (name ?? "").Trim();
            AutoAddedAt.RemoveAll(e => AddedAtName(e) != null && string.Equals(AddedAtName(e), n, StringComparison.OrdinalIgnoreCase));
            AutoAddedAt.Add(when.ToString(AddedAtFormat, CultureInfo.InvariantCulture) + " " + n);
        }

        /// <summary>Whether the guess name was added by its death at when; null if that isn't known.</summary>
        public bool? AddedAt(string name, DateTime when)
        {
            string n = (name ?? "").Trim();
            foreach (string e in AutoAddedAt)
            {
                if (AddedAtName(e) != null && string.Equals(AddedAtName(e), n, StringComparison.OrdinalIgnoreCase))
                {
                    return e.Substring(0, AddedAtFormat.Length) == when.ToString(AddedAtFormat, CultureInfo.InvariantCulture);
                }
            }
            return null;
        }

        // The name in an AutoAddedAt entry, or null if it isn't one.
        static string AddedAtName(string entry)
        {
            return entry != null && entry.Length > AddedAtFormat.Length + 1 ? entry.Substring(AddedAtFormat.Length + 1) : null;
        }

        /// <summary>Adds a character as yours. Returns true if anything changed.</summary>
        public bool AddCharacter(string name, bool automatic)
        {
            bool changed = Remove(OtherPlayers, name);
            if (!IsMine(name))
            {
                Characters.Add(name);
                if (automatic && IndexOf(AutoAdded, name) < 0) AutoAdded.Add(name);
                changed = true;
            }
            return changed;
        }

        /// <summary>
        /// Called when the log shows that X is someone else ("X has joined the area"). Names that
        /// are surely yours are left alone; ones added automatically are moved.
        /// </summary>
        public bool MarkOtherPlayer(string name)
        {
            if (IsOther(name)) return false;
            if (IsMine(name))
            {
                if (IndexOf(AutoAdded, name) < 0) return false;
                Remove(Characters, name);
                Remove(AutoAdded, name);
            }
            OtherPlayers.Add(name);
            return true;
        }

        // --- persistence -----------------------------------------------------------------

        public Dictionary<string, object> ToDictionary()
        {
            var d = new Dictionary<string, object>();
            d["webhook_url"] = WebhookUrl ?? "";
            d["characters"] = new List<string>(Characters);
            d["other_players"] = new List<string>(OtherPlayers);
            d["auto_added_characters"] = new List<string>(AutoAdded);
            d["auto_added_at"] = AutoAddedAt.FindAll(e => AddedAtName(e) != null && IsAutoAdded(AddedAtName(e)));
            d["log_history_read"] = HistoryRead ?? "";
            d["log_read_to"] = HistoryReadTo;
            d["log_head"] = HistoryHead ?? "";
            d["log_path"] = LogPath ?? "";
            d["capture_delay_ms"] = CaptureDelayMs;
            d["max_screenshots_per_death"] = MaxScreenshotsPerDeath;
            d["arm_timeout_s"] = ArmTimeoutS;
            d["max_image_width"] = MaxImageWidth;
            d["save_dir"] = SaveDir ?? "";
            d["window_class"] = WindowClass ?? "";
            d["window_title"] = WindowTitle ?? "";
            d["poll_interval_ms"] = PollIntervalMs;
            d["discord_user_id"] = DiscordUserId ?? "";
            d["discord_name"] = DiscordName ?? "";
            d["discord_avatar_url"] = DiscordAvatarUrl ?? "";
            foreach (KeyValuePair<string, object> kv in extra)
            {
                if (!d.ContainsKey(kv.Key)) d[kv.Key] = kv.Value;
            }
            return d;
        }

        public static Settings FromDictionary(Dictionary<string, object> d)
        {
            var s = new Settings();
            s.WebhookUrl = Json.GetString(d, "webhook_url", s.WebhookUrl).Trim();
            s.Characters = Dedupe(Json.GetStringList(d, "characters"));
            s.OtherPlayers = Dedupe(Json.GetStringList(d, "other_players"));
            s.AutoAdded = Dedupe(Json.GetStringList(d, "auto_added_characters"));
            s.HistoryRead = Json.GetString(d, "log_history_read", s.HistoryRead);
            s.HistoryReadTo = Math.Max(0, Json.GetLong(d, "log_read_to", 0));
            s.HistoryHead = Json.GetString(d, "log_head", "");
            s.LogPath = Json.GetString(d, "log_path", s.LogPath);
            s.CaptureDelayMs = Clamp(Json.GetInt(d, "capture_delay_ms", s.CaptureDelayMs), 0, 10000);
            s.MaxScreenshotsPerDeath = Clamp(Json.GetInt(d, "max_screenshots_per_death", s.MaxScreenshotsPerDeath), 1, 10);
            s.ArmTimeoutS = Clamp(Json.GetInt(d, "arm_timeout_s", s.ArmTimeoutS), 10, 86400);
            s.MaxImageWidth = Clamp(Json.GetInt(d, "max_image_width", s.MaxImageWidth), 200, 7680);
            s.SaveDir = Json.GetString(d, "save_dir", s.SaveDir);
            s.WindowClass = Json.GetString(d, "window_class", s.WindowClass);
            s.WindowTitle = Json.GetString(d, "window_title", s.WindowTitle);
            s.PollIntervalMs = Clamp(Json.GetInt(d, "poll_interval_ms", s.PollIntervalMs), 50, 5000);
            s.DiscordUserId = Json.GetString(d, "discord_user_id", s.DiscordUserId).Trim();
            s.DiscordName = Json.GetString(d, "discord_name", s.DiscordName);
            s.DiscordAvatarUrl = Json.GetString(d, "discord_avatar_url", s.DiscordAvatarUrl).Trim();
            // A character can't be both yours and someone else's: yours wins.
            foreach (string c in s.Characters) Remove(s.OtherPlayers, c);
            s.AutoAdded.RemoveAll(n => !s.IsMine(n));
            s.AutoAddedAt = Json.GetStringList(d, "auto_added_at");
            s.AutoAddedAt.RemoveAll(e => AddedAtName(e) == null || !s.IsAutoAdded(AddedAtName(e)));
            foreach (KeyValuePair<string, object> kv in d)
            {
                if (Array.IndexOf(KnownKeys, kv.Key) < 0) s.extra[kv.Key] = kv.Value;
            }
            return s;
        }

        static List<string> Dedupe(List<string> names)
        {
            var result = new List<string>();
            foreach (string n in names)
            {
                if (IndexOf(result, n) < 0) result.Add(n.Trim());
            }
            return result;
        }

        static int Clamp(int v, int lo, int hi)
        {
            return Math.Max(lo, Math.Min(hi, v));
        }

        public Settings Clone()
        {
            return FromDictionary(Json.ParseObject(Json.Serialize(ToDictionary(), false)));
        }

        /// <summary>Returns null if the file doesn't exist.</summary>
        public static Settings Load(string path)
        {
            Dictionary<string, object> d = ReadObject(path);
            return d == null ? null : FromDictionary(d);
        }

        /// <summary>
        /// The settings the app starts with. A config.json that can't be parsed is kept as
        /// config.json.broken and gives new settings, with its webhook if it can still be found in it.
        /// One that can't be opened (another program has it open, say) is tried again for a few
        /// seconds, then gives null, as does a broken one that can't be copied: the app mustn't start
        /// then, or new settings would soon be saved over the only copy of the webhook. message says
        /// what happened (never with the file's text), or is null. A config.json that's gone while its
        /// backup (path.bak, from a save stopped midway) is there gives the backup's settings.
        /// </summary>
        public static Settings LoadForStart(string path, out string message)
        {
            message = null;
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    Settings s = Load(path);
                    if (s == null && File.Exists(BackupOf(path))) s = Load(BackupOf(path));
                    return s ?? new Settings();
                }
                catch (InvalidDataException e)
                {
                    return Salvage(path, e.Message, out message);
                }
                catch (Exception e)
                {
                    if (attempt < OpenAttempts)
                    {
                        Thread.Sleep(OpenRetryMs);
                        continue;
                    }
                    message = "The settings file can't be opened: " + e.Message.TrimEnd('.') + ".\nClose any program that has config.json open, then start the app again.";
                    return null;
                }
            }
        }

        /// <summary>How often, and how far apart, a config.json that can't be opened is tried (tests lower them).</summary>
        internal static int OpenAttempts = 20, OpenRetryMs = 250;

        static Settings Salvage(string path, string problem, out string message)
        {
            string text;
            try
            {
                text = File.ReadAllText(path, Encoding.UTF8);
                File.Copy(path, path + ".broken", true);
            }
            catch (Exception e)
            {
                message = "The settings file couldn't be read (" + problem.TrimEnd('.') + "), and no copy of it could be kept: " + e.Message.TrimEnd('.') + ".\nStart the app again later.";
                return null;
            }
            var s = new Settings();
            s.WebhookUrl = FindWebhook(text);
            message = "The settings file couldn't be read: " + problem.TrimEnd('.') + ".\nA copy was kept as config.json.broken; starting with new settings" +
                (s.WebhookUrl.Length > 0 ? ", with your Discord webhook from it." : ".");
            return s;
        }

        /// <summary>The webhook_url in a config.json that can't be parsed, if it can still be found there; else "".</summary>
        public static string FindWebhook(string text)
        {
            Match m = Regex.Match(text ?? "", "\"webhook_url\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\/)*)\"");
            if (!m.Success) return "";
            string url = m.Groups[1].Value.Replace("\\/", "/").Trim();
            return DiscordClient.LooksLikeWebhook(url) ? url : "";
        }

        /// <summary>
        /// The file's JSON object as it is, or null if the file doesn't exist. Throws if it can't be
        /// read, or isn't a JSON object (InvalidDataException, without the file's text in it).
        /// </summary>
        static Dictionary<string, object> ReadObject(string path)
        {
            if (!File.Exists(path)) return null;
            string text = File.ReadAllText(path, Encoding.UTF8);
            object raw;
            try
            {
                raw = Json.Parse(text);
            }
            catch (FormatException e)
            {
                throw new InvalidDataException("config.json is " + e.Message);
            }
            var parsed = raw as Dictionary<string, object>;
            if (parsed == null) throw new InvalidDataException("config.json doesn't contain a JSON object");
            return parsed;
        }

        /// <summary>
        /// Writes only how far the game log was read (log_read_to, log_head, from now) into the
        /// file: everything else is saved when it changes, and the file may have been edited by
        /// hand while the app ran. The file is read as it is, not as settings, so every other key
        /// and value is written back unchanged (none is checked, clamped or dropped). Nothing is
        /// written if the file is gone or is about another log; if it can't be read or isn't a JSON
        /// object, or can't be replaced in one step, this throws and the file is left as it was.
        /// </summary>
        public static void SaveReadTo(string path, Settings now)
        {
            Dictionary<string, object> disk = ReadObject(path);
            if (disk == null) return;
            string read = (now.HistoryRead ?? "").Trim();
            if (read.Length == 0 || !string.Equals(Json.GetString(disk, "log_history_read", "").Trim(), read, StringComparison.OrdinalIgnoreCase)) return;
            string head = now.HistoryHead ?? "";
            if (Json.GetLong(disk, "log_read_to", -1) == now.HistoryReadTo && Json.GetString(disk, "log_head", null) == head) return;
            disk["log_read_to"] = now.HistoryReadTo;
            disk["log_head"] = head;
            WriteReplacing(path, Json.Serialize(disk, true) + "\n", ReplaceAttempts);
        }

        /// <summary>
        /// Saves all the settings. The file is never written over in place: if it can't be replaced
        /// in one step, this throws and the file is left as it was (the app saves again later). It
        /// doesn't wait: it runs on the thread that watches your clicks in the game.
        /// </summary>
        public void Save(string path)
        {
            WriteReplacing(path, Json.Serialize(ToDictionary(), true) + "\n", 1);
        }

        /// <summary>As Save, but a file held open by another program is waited for a moment (at quitting, see TrayApp).</summary>
        public void SaveReplacing(string path)
        {
            WriteReplacing(path, Json.Serialize(ToDictionary(), true) + "\n", ReplaceAttempts);
        }

        /// <summary>Where the old file is kept while the new one takes its place (deleted after).</summary>
        public static string BackupOf(string path)
        {
            return path + ".bak";
        }

        /// <summary>Puts the written file (first argument) in the place of the second (tests swap it).</summary>
        internal static Action<string, string> ReplaceFile = (written, path) => File.Replace(written, path, BackupOf(path));

        /// <summary>How often, and how far apart, replacing a file that's held open is tried (tests lower them).</summary>
        internal static int ReplaceAttempts = 4, ReplaceRetryMs = 100;

        /// <summary>
        /// Writes text to a file beside path, on the disk, then puts it in path's place in one step,
        /// so a crash, a power cut or a full disk midway leaves the old file whole. If another program
        /// holds path open, that step is tried up to attempts times; if it still fails, this throws and
        /// path is left as it was. Never written over in place.
        /// </summary>
        static void WriteReplacing(string path, string text, int attempts)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp = path + ".tmp";
            try
            {
                byte[] bytes = new UTF8Encoding(false).GetBytes(text);
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);  // on the disk before it takes path's place
                }
            }
            catch (Exception)
            {
                TryDelete(tmp);
                throw;
            }
            string bak = BackupOf(path);
            if (!File.Exists(path))
            {
                File.Move(tmp, path);
                TryDelete(bak);
                return;
            }
            TryDelete(bak);
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    ReplaceFile(tmp, path);
                    break;
                }
                catch (Exception e)
                {
                    // Replace can fail after it moved path aside (ERROR_UNABLE_TO_MOVE_REPLACEMENT_2): the
                    // old file is then the backup. The new text is whole: it goes in path's place.
                    if (!File.Exists(path) && File.Exists(tmp))
                    {
                        File.Move(tmp, path);
                        break;
                    }
                    // Held open by another program (antivirus, OneDrive, an editor): wait a little.
                    if (attempt < attempts &&(e is IOException || e is UnauthorizedAccessException) && File.Exists(tmp) && File.Exists(path))
                    {
                        Thread.Sleep(ReplaceRetryMs);
                        continue;
                    }
                    TryDelete(tmp);
                    throw;
                }
            }
            TryDelete(bak);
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
    }
}
