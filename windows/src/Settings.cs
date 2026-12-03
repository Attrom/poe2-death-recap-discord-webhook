using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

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
        public string LogPath = "";
        public string HistoryRead = "";  // the log whose history was read for characters
        public string Username = "";
        public string DiscordUserId = "";     // the linked Discord account (from the tray menu), or ""
        public string DiscordName = "";
        public string DiscordAvatarUrl = "";
        public bool PostTextOnDeath = true;
        public bool CaptureOnRecapClick = true;
        public int CaptureDelayMs = 400;
        public int MaxScreenshotsPerDeath = 1;
        public int ArmTimeoutS = 600;
        public int MaxImageWidth = 1920;
        public string SaveDir = "";
        public string WindowClass = "POEWindowClass";
        public string WindowTitle = "";
        public int PollIntervalMs = 250;

        Dictionary<string, object> extra = new Dictionary<string, object>();

        static readonly string[] KnownKeys =
        {
            "webhook_url", "characters", "other_players", "auto_added_characters", "log_history_read",
            "log_path", "username", "post_text_on_death", "capture_on_recap_click",
            "capture_delay_ms", "max_screenshots_per_death", "arm_timeout_s", "max_image_width", "save_dir",
            "window_class", "window_title", "poll_interval_ms", "discord_user_id", "discord_name", "discord_avatar_url",
        };

        public bool DiscordLinked
        {
            get { return !string.IsNullOrEmpty(DiscordUserId); }
        }

        /// <summary>The name posts are made under: the one typed in, else the linked Discord account's. "" = the webhook's own.</summary>
        public string PostName()
        {
            string typed = DiscordLogin.WebhookName(Username);
            if (typed.Length > 0) return typed;
            return DiscordLinked ? DiscordLogin.WebhookName(DiscordName) : "";
        }

        /// <summary>
        /// Which name posts are made under, in a sentence, and why when a name Discord doesn't
        /// allow was left out. typedWhere: where the typed name is, as seen from the reader.
        /// </summary>
        public string PostNameNote(string typedWhere)
        {
            return PostNameNote(typedWhere, false);
        }

        /// <summary>
        /// brief: for a tray balloon, which shows at most 255 characters: which name is used first,
        /// long names shortened, and a name left out only named (Settings says why).
        /// </summary>
        public string PostNameNote(string typedWhere, bool brief)
        {
            string typed = (Username ?? "").Trim();
            string linked = DiscordLinked ? (DiscordName ?? "").Trim() : "";
            string fromTyped = DiscordLogin.WebhookName(typed);
            string fromLinked = DiscordLogin.WebhookName(linked);
            bool typedRefused = typed.Length > 0 && fromTyped.Length == 0;
            // The linked name only matters when no typed name is used.
            bool linkedRefused = fromTyped.Length == 0 && linked.Length > 0 && fromLinked.Length == 0;
            string outcome;
            if (fromTyped.Length > 0) outcome = "Posts are made under the name \"" + Shown(fromTyped, brief) + "\" typed " + typedWhere + ".";
            else if (fromLinked.Length > 0) outcome = "Posts are made under your Discord name, " + Shown(fromLinked, brief) + ".";
            else outcome = "Posts are made under the webhook's own name.";
            if (brief)
            {
                if (typedRefused && linkedRefused) return outcome + " (Discord doesn't allow \"" + Shown(typed, true) + "\" or \"" + Shown(linked, true) + "\"; see Settings.)";
                if (typedRefused || linkedRefused) return outcome + " (Discord doesn't allow \"" + Shown(typedRefused ? typed : linked, true) + "\"; see Settings.)";
                return outcome;
            }
            string note = "";
            if (typedRefused) note = "Discord doesn't allow the name \"" + typed + "\" typed " + typedWhere + " (" + DiscordLogin.WhyRefused(typed) + "), so it isn't used. ";
            if (linkedRefused)
            {
                return note + "Discord doesn't allow your Discord name \"" + linked + "\" for posts (" + DiscordLogin.WhyRefused(linked) + "), so posts are made under the webhook's own name.";
            }
            return note + outcome;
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
        /// one of yours (with no loading screen between) is someone else, since you can't switch
        /// characters without one. Names that only died are left for later: they're added when
        /// they die while the app runs. Returns true if anything changed.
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
            d["log_history_read"] = HistoryRead ?? "";
            d["log_path"] = LogPath ?? "";
            d["username"] = Username ?? "";
            d["post_text_on_death"] = PostTextOnDeath;
            d["capture_on_recap_click"] = CaptureOnRecapClick;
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
            s.LogPath = Json.GetString(d, "log_path", s.LogPath);
            s.Username = Json.GetString(d, "username", s.Username);
            s.PostTextOnDeath = Json.GetBool(d, "post_text_on_death", s.PostTextOnDeath);
            s.CaptureOnRecapClick = Json.GetBool(d, "capture_on_recap_click", s.CaptureOnRecapClick);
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
            return FromDictionary(parsed);
        }

        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, Json.Serialize(ToDictionary(), true) + "\n", new UTF8Encoding(false));
            if (!File.Exists(path))
            {
                File.Move(tmp, path);
                return;
            }
            try
            {
                File.Replace(tmp, path, null);
            }
            catch (IOException)
            {
                File.Copy(tmp, path, true);
                File.Delete(tmp);
            }
        }
    }
}
