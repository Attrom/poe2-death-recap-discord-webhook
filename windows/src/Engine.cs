using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace DeathRecapPoster
{
    /// <summary>Runs Discord requests one after another on a background thread.</summary>
    internal sealed class PostWorker : IDisposable
    {
        readonly BlockingCollection<Action> jobs = new BlockingCollection<Action>();
        readonly Thread thread;

        public PostWorker()
        {
            thread = new Thread(Run);
            thread.IsBackground = true;
            thread.Name = "poster";
        }

        public void Start()
        {
            thread.Start();
        }

        public void Submit(Action job)
        {
            try
            {
                jobs.Add(job);
            }
            catch (InvalidOperationException)
            {
                // shutting down
            }
        }

        void Run()
        {
            foreach (Action job in jobs.GetConsumingEnumerable())
            {
                try
                {
                    job();
                }
                catch (Exception e)
                {
                    AppLog.Write("Posting failed: " + e);
                }
            }
        }

        /// <summary>Lets queued posts finish (for a few seconds at most), then stops.</summary>
        public void Dispose()
        {
            jobs.CompleteAdding();
            if (thread.IsAlive) thread.Join(8000);
        }
    }

    /// <summary>
    /// Follows the game log and posts deaths. Lives on the UI thread: the log is polled with a
    /// UI timer and the mouse hook calls back on the UI thread. Discord requests run on the
    /// posting thread, and each screenshot is taken and checked on a pool thread, so the mouse
    /// never waits for it.
    /// </summary>
    internal sealed class Engine : IDisposable
    {
        public const int MaxListed = 200;
        public const int PrimeBytes = 4000000;
        public const long HistoryBytes = 256L * 1024 * 1024;  // read once per log, to learn who's who
        public const int EarlierShown = 10;

        public event Action<Death> DeathAdded;
        public event Action<Death> DeathChanged;
        public event Action StatusChanged;
        public event Action SettingsChanged;
        public event Action<string, bool> Notify;

        readonly Control ui;
        readonly PostWorker worker = new PostWorker();
        readonly MouseHook hook;
        readonly System.Windows.Forms.Timer pollTimer = new System.Windows.Forms.Timer();
        readonly System.Windows.Forms.Timer captureTimer = new System.Windows.Forms.Timer();
        readonly Stopwatch clock = Stopwatch.StartNew();
        Settings settings;
        GameState state = new GameState();
        LogTailer tailer;
        string openPath;
        volatile DiscordClient discord;
        Death armed;
        // Your last death in the current area (null after an area change): while it's set,
        // a new name that dies is someone else, since you haven't left your death screen or revived.
        Death lastOwnDeath;
        readonly List<string> diedHere = new List<string>();  // names that died since the last loading screen
        // The death whose click is being looked at: from the click, through the wait and the
        // screenshot, until it's known what the screenshot shows. Clicks meanwhile are ignored.
        Death pending;
        long pendingClickMs;
        Point pendingClickAt;  // where in the game window
        Size pendingWindow;    // the game window's size then
        int captureId;  // changes with every screenshot and every Disarm, so a late result is dropped
        bool priming;
        int primeGeneration;
        long lastDetectMs = -1000000;
        bool started;
        bool disposed;
        bool paused;

        public readonly List<Death> Deaths = new List<Death>();
        public int SessionDeaths;
        int sessionId;  // changes when SessionDeaths starts over
        // The last problem of each kind, until it's over: posting to Discord, watching for the Death
        // Summary (the mouse or screenshots), reading the game log. One kind doesn't clear another.
        string postError, watchError, logError;

        /// <summary>The problem to show, or null. A failed post first: deaths aren't getting to Discord.</summary>
        public string LastError
        {
            get { return postError ?? watchError ?? logError; }
        }
        /// <summary>
        /// The death screen only comes up after the death animation. Until it has been seen, a
        /// screenshot this soon after the death that shows neither text means the animation is
        /// still playing, not that you resurrected.
        /// </summary>
        public int DeathAnimationMs = 2000;

        public const string WaitingStatus = "Waiting for the Death Summary (posted as text if you resurrect without it)";
        public const string ResurrectedStatus = "Posted; you resurrected without opening the Death Summary";
        /// <summary>LastError when screenshots of the game keep coming out blank.</summary>
        public const string BlankProblem = "Screenshots of the game come out blank. Play in windowed or borderless windowed mode for the Death Summary screenshot.";
        const string ScreenshotFailed = "Screenshot failed: ";
        const string WatchFailed = "Couldn't watch for the Death Summary click.";

        // Replaceable in tests.
        public Func<IntPtr> FindGameWindow;
        public Func<IntPtr, bool> IsForeground = GameWindow.IsForeground;
        public Func<IntPtr, Rectangle> ClientRect = GameWindow.ClientRect;
        public Func<Rectangle, int, Bitmap> CaptureScreen = ScreenCapture.Capture;
        public Func<string> DetectLog;

        public Engine(Settings settings, Control ui)
        {
            this.settings = settings;
            this.ui = ui;
            hook = new MouseHook(ui, OnClick);
            FindGameWindow = () => GameWindow.Find(this.settings);
            DetectLog = () => LogLocator.Detect(this.settings);
            pollTimer.Tick += delegate { PollNow(); };
            captureTimer.Tick += delegate { CaptureDue(); };
        }

        // --- state for the UI --------------------------------------------------------

        public Settings Settings
        {
            get { return settings; }
        }

        public string LogPath
        {
            get { return tailer != null ? tailer.Path : null; }
        }

        public bool Priming
        {
            get { return priming; }
        }

        public Death Armed
        {
            get { return armed; }
        }

        public bool HookInstalled
        {
            get { return hook.Installed; }
        }

        /// <summary>A click is being looked at: waiting for its screenshot, or for what it shows.</summary>
        public bool Checking
        {
            get { return pending != null; }
        }

        public bool HasWebhook
        {
            get { return discord != null; }
        }

        public bool Paused
        {
            get { return paused; }
            set
            {
                paused = value;
                if (value) Disarm("paused");
                RaiseStatus();
            }
        }

        public bool CaptureReady
        {
            get { return settings.CaptureOnRecapClick && !paused; }
        }

        public string Headline
        {
            get
            {
                if (priming) return "Reading the game log...";
                if (tailer == null) return "Game log not found";
                if (paused) return "Paused: deaths aren't posted";
                if (discord == null) return "No Discord webhook set";
                if (armed != null) return "Watching your death screen for the Death Summary";
                return "Watching for deaths";
            }
        }

        public bool Healthy
        {
            get { return !priming && tailer != null && !paused && discord != null && LastError == null; }
        }

        // One screenshot per death, as the window promises (max_screenshots_per_death in
        // config.json is read but not used).
        const int MaxShots = 1;

        static bool SameName(string a, string b)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        // --- lifecycle ---------------------------------------------------------------

        public void Start()
        {
            if (started) return;
            started = true;
            worker.Start();
            discord = MakeClient(settings);
            pollTimer.Interval = Math.Max(50, settings.PollIntervalMs);
            OpenLog();
            pollTimer.Start();
            RaiseStatus();
        }

        static DiscordClient MakeClient(Settings s)
        {
            return DiscordClient.LooksLikeWebhook(s.WebhookUrl) ? new DiscordClient(s.WebhookUrl, s.PostName(), s.PostAvatar()) : null;
        }

        static bool SamePath(string a, string b)
        {
            return string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Call after the settings were edited and saved.</summary>
        public void ApplySettings(Settings s)
        {
            settings = s;
            discord = MakeClient(s);
            postError = watchError = logError = null;
            pollTimer.Interval = Math.Max(50, s.PollIntervalMs);
            if (armed != null && !CaptureReady) Disarm("screenshots are off");
            else if (armed != null && !settings.IsMine(armed.Character)) Disarm(armed.Character + " isn't one of your characters any more");
            if (started && !SamePath(openPath, s.LogPath)) OpenLog();
            RaiseStatus();
        }

        void OpenLog()
        {
            Disarm("reading the game log again");
            ForgetArea();
            primeGeneration++;
            tailer = null;
            priming = false;
            string path = settings.LogPath;
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                lastDetectMs = clock.ElapsedMilliseconds;
                string found = DetectLog();
                if (found == null)
                {
                    openPath = path;
                    RaiseStatus();
                    return;
                }
                if (!SamePath(found, path))
                {
                    settings.LogPath = found;
                    RaiseSettingsChanged();
                }
                path = found;
            }
            openPath = path;
            priming = true;
            RaiseStatus();
            int generation = primeGeneration;
            // The first time a log is read, far back, to learn your characters and other players.
            bool history = !SamePath(settings.HistoryRead, path);
            ThreadPool.QueueUserWorkItem(delegate
            {
                PrimeResult result = Prime(path, history);
                OnUi(() => FinishPriming(generation, path, history, result));
            });
        }

        sealed class PrimeResult
        {
            public GameState State = new GameState();
            public long End;
            public readonly List<Death> Deaths = new List<Death>();
            public List<SeenCharacter> Seen = new List<SeenCharacter>();
            public bool HistoryRead;
            public int SessionStart;
            public Exception Error;
        }

        /// <summary>
        /// Reads the end of the log to learn the current area and levels, and who's who. Runs on
        /// a pool thread.
        /// </summary>
        static PrimeResult Prime(string path, bool history)
        {
            var result = new PrimeResult();
            try
            {
                foreach (string line in LogFiles.ReadTail(path, PrimeBytes, out result.End))
                {
                    object ev = result.State.Feed(line);
                    if (ev == null) continue;
                    if (ev is GameStarted)
                    {
                        result.SessionStart = result.Deaths.Count;
                        continue;
                    }
                    var d = ev as Death;
                    if (d != null) result.Deaths.Add(d);
                }
            }
            catch (Exception e)
            {
                result.Error = e;
                return result;
            }
            // Who's who. If this fails the log is still followed; the history is read next time.
            try
            {
                result.Seen = CharacterScanner.Scan(path, history ? HistoryBytes : PrimeBytes);
                result.HistoryRead = history;
            }
            catch (Exception e)
            {
                AppLog.Write("Couldn't read the game log's history: " + e.Message);
            }
            return result;
        }

        void FinishPriming(int generation, string path, bool history, PrimeResult result)
        {
            if (disposed || generation != primeGeneration) return;
            priming = false;
            if (result.Error != null)
            {
                logError = "Couldn't read the game log: " + result.Error.Message;
                AppLog.Write(logError);
                lastDetectMs = clock.ElapsedMilliseconds;
                RaiseStatus();
                return;
            }
            logError = null;
            state = result.State;
            bool changed = settings.Learn(result.Seen);
            if (result.HistoryRead)
            {
                settings.HistoryRead = path;
                changed = true;
                AppLog.Write("Read the game log's history: " + settings.Characters.Count + " of your characters known so far, " + settings.OtherPlayers.Count + " other players.");
            }
            if (changed) RaiseSettingsChanged();
            ForgetOthers();
            // "Deaths this session" counts from the game's start, also when the app starts later.
            SessionDeaths = 0;
            sessionId++;
            for (int i = result.SessionStart; i < result.Deaths.Count; i++)
            {
                if (!settings.IsOther(result.Deaths[i].Character)) SessionDeaths++;
            }
            // Deaths already listed (the log was opened again) aren't listed twice.
            var known = new List<Death>(Deaths);
            for (int i = Math.Max(0, result.Deaths.Count - EarlierShown); i < result.Deaths.Count; i++)
            {
                Death d = result.Deaths[i];
                if (Listed(known, d)) continue;
                d.Earlier = true;
                d.Owner = Classify(d.Character);
                d.Status = "Before the app started";
                AddDeath(d);
            }
            tailer = new LogTailer(path);
            tailer.StartAt(result.End);
            AppLog.Write("Following " + path + ".");
            RaiseStatus();
        }

        static bool Listed(List<Death> known, Death d)
        {
            foreach (Death x in known)
            {
                if (x.When == d.When && SameName(x.Character, d.Character)) return true;
            }
            return false;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            pollTimer.Stop();
            pollTimer.Dispose();
            captureTimer.Stop();
            captureTimer.Dispose();
            hook.Dispose();
            worker.Dispose();
        }

        // --- the loop ----------------------------------------------------------------

        public void PollNow()
        {
            if (disposed || !started) return;
            if (armed != null && clock.ElapsedMilliseconds - armed.ArmedAtMs > settings.ArmTimeoutS * 1000L)
            {
                Disarm("no Death Summary in time", true);
            }
            if (tailer == null)
            {
                if (!priming && clock.ElapsedMilliseconds - lastDetectMs > 10000)
                {
                    lastDetectMs = clock.ElapsedMilliseconds;
                    string found = DetectLog();
                    if (found != null)
                    {
                        if (!SamePath(found, settings.LogPath))
                        {
                            settings.LogPath = found;
                            RaiseSettingsChanged();
                        }
                        OpenLog();
                    }
                }
                return;
            }
            foreach (string line in tailer.Poll())
            {
                Handle(state.Feed(line));
            }
        }

        void Handle(object ev)
        {
            if (ev == null) return;
            if (ev is GameStarted)
            {
                SessionDeaths = 0;
                sessionId++;
                ForgetArea();
                if (armed != null) Disarm("the game started again", true);
                RaiseStatus();
                return;
            }
            if (ev is AreaChange)
            {
                ForgetArea();
                if (armed != null) Disarm("left the death screen", true);
                return;
            }
            var seen = ev as PlayerSeen;
            if (seen != null)
            {
                if (settings.MarkOtherPlayer(seen.Name)) RaiseSettingsChanged();
                // A name added automatically that joins your area was someone else all along.
                ForgetOthers();
                return;
            }
            var reward = ev as Reward;
            if (reward != null)
            {
                bool changed = settings.ConfirmMine(reward.Name);
                if (changed) AppLog.Write(reward.Name + " got a quest reward, so it's one of your characters.");
                // You're playing it, so the other names that died in this area aren't you.
                if (settings.IsSure(reward.Name)) changed |= OthersDiedHere(reward.Name);
                if (changed) RaiseSettingsChanged();
                ForgetOthers();
                return;
            }
            var d = ev as Death;
            if (d != null) OnDeath(d);
        }

        void ForgetArea()
        {
            lastOwnDeath = null;
            diedHere.Clear();
        }

        /// <summary>
        /// Deaths that turned out to be someone else's: stops watching for them or counting on
        /// them, and takes back their posts.
        /// </summary>
        void ForgetOthers()
        {
            if (armed != null && !settings.IsMine(armed.Character)) Disarm(armed.Character + " is another player");
            if (lastOwnDeath != null && !settings.IsMine(lastOwnDeath.Character)) lastOwnDeath = null;
            foreach (Death d in Deaths)
            {
                if (d.Owner == DeathOwner.Mine && !d.Earlier && settings.IsOther(d.Character)) Retract(d);
            }
        }

        /// <summary>
        /// A posted death was someone else's (a party member): its Discord messages are deleted,
        /// after any post of it still queued (the posting thread runs jobs in order).
        /// </summary>
        void Retract(Death d)
        {
            d.Owner = DeathOwner.OtherPlayer;
            d.Retracted = true;
            d.Failed = false;
            if (d.Number > 0 && d.Session == sessionId && SessionDeaths > 0)
            {
                SessionDeaths--;
                RaiseStatus();
            }
            bool posted = d.MessageId != null || d.PostPending || d.RecapMessageId != null || d.RecapPending;
            d.Status = posted ? "Removing from Discord: another player" : "Other player, not posted";
            RaiseDeathChanged(d);
            worker.Submit(() => DeletePost(d));
        }

        /// <summary>Tries again to delete the messages of a death taken back.</summary>
        public void RetryDelete(Death d)
        {
            if (!d.Retracted || !d.Failed || (d.MessageId == null && d.RecapMessageId == null)) return;
            d.Failed = false;
            d.Status = "Removing from Discord: another player";
            RaiseDeathChanged(d);
            worker.Submit(() => DeletePost(d));
        }

        /// <summary>Deletes one message. Returns null when it's gone (404: deleted already), else the error.</summary>
        static string TryDelete(DiscordClient client, string id)
        {
            try
            {
                client.Delete(id);
                return null;
            }
            catch (DiscordException e)
            {
                return e.Message.StartsWith("HTTP 404", StringComparison.Ordinal) ? null : e.Message;
            }
        }

        void DeletePost(Death d)
        {
            if (!d.Retracted) return;  // you said it's yours before it was deleted
            bool removed = false;
            string error = null;
            string id = d.MessageId;
            DiscordClient by = d.PostedBy ?? discord;
            if (id != null && by != null)
            {
                error = TryDelete(by, id);
                if (error == null)
                {
                    d.MessageId = null;
                    removed = true;
                }
            }
            string recap = d.RecapMessageId;
            DiscordClient recapBy = d.RecapBy ?? discord;
            if (recap != null && recapBy != null)
            {
                string e = TryDelete(recapBy, recap);
                if (e == null)
                {
                    d.RecapMessageId = null;
                    removed = true;
                }
                else if (error == null) error = e;
            }
            if (removed) AppLog.Write("Removed " + d.Character + "'s death from Discord: another player.");
            if (error != null) AppLog.Write("Couldn't remove " + d.Character + "'s death from Discord: " + error);
            OnUi(() =>
            {
                if (!d.Retracted)
                {
                    // You said it's yours while it was being deleted: post it again (as text, even
                    // with text posts off: it was on Discord, and its screenshot may be gone).
                    if (removed && d.MessageId == null && !d.PostPending) SubmitPost(d, true);
                    RaiseDeathChanged(d);
                    return;
                }
                if (error != null)
                {
                    d.Status = "Other player, but its post couldn't be removed: " + error;
                    d.Failed = true;
                    RaiseNotify("Couldn't remove " + d.Character + "'s death from Discord: " + error, true);
                }
                else if (removed) d.Status = "Removed from Discord: another player";
                else if (d.Status.StartsWith("Removing", StringComparison.Ordinal)) d.Status = "Other player, not posted";
                RaiseDeathChanged(d);
            });
        }

        /// <summary>
        /// You can't switch characters without a loading screen, so names that die in one area
        /// are different players. When sure is surely yours, the other names that died in this
        /// area (guessed, held back or new) are someone else's. Returns true if any was moved.
        /// </summary>
        bool OthersDiedHere(string sure)
        {
            bool changed = false;
            foreach (string n in diedHere)
            {
                if (SameName(n, sure) || settings.IsSure(n)) continue;
                if (settings.MarkOtherPlayer(n))
                {
                    changed = true;
                    AppLog.Write(n + " died in the same area as " + sure + ", so it's another player.");
                }
            }
            return changed;
        }

        /// <summary>A name other than this one, surely yours, that died in this area; or null.</summary>
        string SureDiedHere(string name)
        {
            foreach (string n in diedHere)
            {
                if (!SameName(n, name) && settings.IsSure(n)) return n;
            }
            return null;
        }

        DeathOwner Classify(string name)
        {
            return settings.IsOther(name) ? DeathOwner.OtherPlayer : DeathOwner.Mine;
        }

        void OnDeath(Death d)
        {
            string name = d.Character;
            bool changed = false;
            string sure;
            if (settings.IsSure(name))
            {
                changed |= OthersDiedHere(name);
            }
            else if (!settings.IsOther(name) && (sure = SureDiedHere(name)) != null)
            {
                // One of your characters died in this area, so this is someone else: a party member,
                // maybe one who was here before you, or is in another area.
                changed |= settings.MarkOtherPlayer(name);
                AppLog.Write(name + " died in the same area as " + sure + ", so it's another player.");
            }
            DeathOwner owner = Classify(name);
            bool justAdded = false;
            string after = null;
            if (owner == DeathOwner.Mine && !settings.IsMine(name))
            {
                // A name not seen before: a new character of yours, unless one of your characters
                // just died in this area (then it's probably a party member).
                Death mine = lastOwnDeath;
                if (mine != null && !SameName(mine.Character, name))
                {
                    owner = DeathOwner.Unsure;
                    after = mine.Character;
                    AppLog.Write(name + " died after " + mine.Character + " in the same area, so it isn't added as yours.");
                }
                else
                {
                    settings.AddCharacter(name, true);
                    changed = true;
                    justAdded = true;
                    AppLog.Write("New character " + name + ": its deaths are posted from now on.");
                    RaiseNotify("New character " + name + ": its deaths are posted from now on.", false);
                }
            }
            if (!diedHere.Exists(n => SameName(n, name))) diedHere.Add(name);
            if (changed) RaiseSettingsChanged();
            ForgetOthers();
            d.Owner = owner;
            if (owner == DeathOwner.OtherPlayer)
            {
                d.Status = "Other player, not posted";
                AddDeath(d);
                return;
            }
            if (owner == DeathOwner.Unsure)
            {
                d.Status = "Not posted: died right after " + after + " in the same area, so probably another player";
                AddDeath(d);
                return;
            }
            d.JustAdded = justAdded;
            if (!justAdded) lastOwnDeath = d;
            CountDeath(d);
            AppLog.Write(d.Character + " died in " + GameState.Where(d) + " (death " + d.Number + " this session).");
            SubmitPost(d);
            if (CaptureReady && ShouldWatch(d)) Arm(d);
            if (d.TextHeld && armed == d) d.Status = WaitingStatus;
            // Text posts are off, but this death's Death Summary can't be watched for (another
            // death is watched, or the mouse can't be): posted as text, so it still gets to Discord.
            else if (d.TextHeld && settings.CaptureOnRecapClick) PostHeldText(d);
            AddDeath(d);
            RaiseStatus();
        }

        void CountDeath(Death d)
        {
            SessionDeaths++;
            d.Number = SessionDeaths;
            d.Session = sessionId;
        }

        void SubmitPost(Death d)
        {
            SubmitPost(d, false);
        }

        /// <summary>Queues d's text post. held: posted although text posts are off (see PostHeldText).</summary>
        void SubmitPost(Death d, bool held)
        {
            DiscordClient client = discord;
            d.TextHeld = false;
            if (paused)
            {
                d.Status = "Not posted (paused)";
            }
            else if (!settings.PostTextOnDeath && !held)
            {
                d.Status = "Text posts are off";
                d.TextHeld = true;
            }
            else if (client == null)
            {
                d.Status = "Not posted: no Discord webhook";
                d.Failed = true;
            }
            else
            {
                d.Status = "Posting...";
                d.PostPending = true;
                d.PostedBy = client;
                worker.Submit(() => PostDeath(client, d));
            }
        }

        /// <summary>
        /// With text posts off, a death is posted with its Death Summary screenshot. When there's
        /// none (you resurrected or moved on without opening it), it's posted as text now, so the
        /// death still gets to Discord.
        /// </summary>
        void PostHeldText(Death d)
        {
            if (!d.TextHeld || d.Shots > 0 || d.Retracted || d.Owner != DeathOwner.Mine || d.Earlier || paused) return;
            SubmitPost(d, true);
            RaiseDeathChanged(d);
        }

        /// <summary>
        /// Whether d's Death Summary should be watched for, replacing the death watched now.
        /// Another character's death doesn't replace yours, unless the watched one was only added
        /// automatically (it could be a party member) and d is surely yours.
        /// </summary>
        bool ShouldWatch(Death d)
        {
            if (armed == null || SameName(armed.Character, d.Character) || !settings.IsMine(armed.Character)) return true;
            if (!settings.IsAutoAdded(armed.Character)) return false;
            // The watched death is only a guess. A name known from before also takes over from one
            // seen for the first time in this area, which is more likely the party member.
            return !settings.IsAutoAdded(d.Character) || (armed.JustAdded && !d.JustAdded);
        }

        void AddDeath(Death d)
        {
            Deaths.Add(d);
            if (Deaths.Count > MaxListed) Deaths.RemoveRange(0, Deaths.Count - MaxListed);
            var h = DeathAdded;
            if (h != null) h(d);
        }

        /// <summary>Tries a failed text post again.</summary>
        public void Retry(Death d)
        {
            DiscordClient client = discord;
            // Not while its Death Summary is being posted: that message carries the death too.
            if (d.Owner != DeathOwner.Mine || d.Earlier || client == null || d.MessageId != null || d.PostPending || d.RecapPending) return;
            d.Status = "Posting...";
            d.Failed = false;
            d.PostPending = true;
            d.PostedBy = client;
            RaiseDeathChanged(d);
            worker.Submit(() => PostDeath(client, d));
        }

        /// <summary>
        /// You say the character is yours (from the deaths list). heldBack, the death of it you
        /// picked, is posted now if it wasn't: as text, even with text posts off (it isn't watched
        /// for its Death Summary, so there's no other way it would get to Discord).
        /// </summary>
        public void MakeMine(string name, Death heldBack)
        {
            bool changed = settings.SetMine(name);
            if (diedHere.Exists(n => SameName(n, name))) changed |= OthersDiedHere(name);
            if (changed) RaiseSettingsChanged();
            ForgetOthers();
            // Its deaths taken back as someone else's come back: kept if not deleted yet, else posted again.
            foreach (Death d in new List<Death>(Deaths))
            {
                if (d.Retracted && !d.Earlier && SameName(d.Character, name)) Restore(d, d == heldBack);
            }
            if (heldBack != null && !heldBack.Retracted && heldBack.Owner != DeathOwner.Mine && !heldBack.Earlier && SameName(heldBack.Character, name))
            {
                heldBack.Owner = DeathOwner.Mine;
                heldBack.Failed = false;
                CountDeath(heldBack);
                SubmitPost(heldBack, true);
                RaiseDeathChanged(heldBack);
            }
            RaiseStatus();
        }

        /// <summary>A death taken back as someone else's is yours after all. picked: the one you picked in the list.</summary>
        void Restore(Death d, bool picked)
        {
            d.Owner = DeathOwner.Mine;
            d.Retracted = false;
            d.Failed = false;
            if (d.Number > 0 && d.Session == sessionId) SessionDeaths++;
            if (d.MessageId != null || d.RecapMessageId != null) d.Status = "Posted";
            else if (d.PostPending) d.Status = "Posting...";
            else if (d.RecapPending) d.Status = "Adding the Death Summary...";  // that message carries the death
            // Its messages were deleted, or you asked for it: posted as text, as text posts are off or not.
            else if (picked || d.WasOnDiscord) SubmitPost(d, true);
            else
            {
                // Never on Discord: the usual rules. It can't be watched for its Death Summary any more,
                // so with screenshots on, a death held back for it is posted as text (as in OnDeath).
                SubmitPost(d);
                if (d.TextHeld && settings.CaptureOnRecapClick) SubmitPost(d, true);
            }
            RaiseDeathChanged(d);
        }

        /// <summary>You say the character isn't yours (from the deaths list).</summary>
        public void MakeOther(string name)
        {
            if (settings.SetOther(name)) RaiseSettingsChanged();
            ForgetOthers();
        }

        // --- the death screen: clicks and screenshots ---------------------------------

        void Arm(Death d)
        {
            if (armed != null) Disarm("new death", true);
            if (!hook.Install())
            {
                watchError = WatchFailed;
                RaiseStatus();
                return;
            }
            if (watchError == WatchFailed) watchError = null;
            d.ArmedAtMs = clock.ElapsedMilliseconds;
            armed = d;
            RaiseStatus();
        }

        public void Disarm(string why)
        {
            Disarm(why, false);
        }

        /// <summary>
        /// Stops watching the death screen. movedOn: you resurrected or left the death screen
        /// without opening the Death Summary, so a death held back for it is posted as text now.
        /// </summary>
        void Disarm(string why, bool movedOn)
        {
            Death d = armed;
            bool was = armed != null || pending != null || hook.Installed;
            armed = null;
            pending = null;
            captureId++;
            captureTimer.Stop();
            hook.Uninstall();
            if (!was) return;
            AppLog.Write("Stopped watching the death screen (" + why + ").");
            if (d != null)
            {
                if (movedOn) PostHeldText(d);
                if (d.Status == WaitingStatus)
                {
                    d.Status = "Text posts are off";
                    RaiseDeathChanged(d);
                }
            }
            RaiseStatus();
        }

        /// <summary>A click as if the window in front now was also in front at the press (for tests).</summary>
        public void OnClick(int x, int y, bool injected)
        {
            IntPtr game = FindGameWindow();
            OnClick(x, y, injected, game != IntPtr.Zero && IsForeground(game) ? game : IntPtr.Zero);
        }

        /// <summary>
        /// A left click somewhere on screen while watching, reported at the release.
        /// foregroundAtPress is the window that was in front when the button went down. Each of
        /// your clicks in the game gets one screenshot a moment later, which tells what it did.
        /// </summary>
        public void OnClick(int x, int y, bool injected, IntPtr foregroundAtPress)
        {
            Death d = armed;
            if (d == null || pending != null || d.Shots >= MaxShots) return;
            if (injected)
            {
                AppLog.Write("Ignored a software-generated click.");
                return;
            }
            // Only clicks in the game while it's in front. Not the click that brings it to the
            // front: the game may not be showing again yet when the screenshot is taken.
            IntPtr hwnd = FindGameWindow();
            if (hwnd == IntPtr.Zero || !IsForeground(hwnd) || foregroundAtPress != hwnd) return;
            Rectangle client = ClientRect(hwnd);
            if (!client.Contains(x, y)) return;
            pending = d;
            pendingClickMs = clock.ElapsedMilliseconds;
            pendingClickAt = new Point(x - client.X, y - client.Y);
            pendingWindow = client.Size;
            captureTimer.Interval = Math.Max(1, settings.CaptureDelayMs);
            captureTimer.Start();
        }

        /// <summary>
        /// The wait after a click is over: one screenshot of the game window, taken and checked
        /// on a pool thread. Clicks are ignored until it's known what it shows.
        /// </summary>
        void CaptureDue()
        {
            captureTimer.Stop();
            Death d = pending;
            if (d == null || disposed) return;
            IntPtr hwnd = FindGameWindow();
            if (hwnd == IntPtr.Zero || !IsForeground(hwnd))
            {
                pending = null;
                AppLog.Write("Skipped the screenshot: the game wasn't the active window any more.");
                return;
            }
            Rectangle client = ClientRect(hwnd);
            int id = ++captureId;
            long clickMs = pendingClickMs;
            Point clickAt = pendingClickAt;
            Size window = pendingWindow;
            int maxWidth = settings.MaxImageWidth;
            Func<Rectangle, int, Bitmap> capture = CaptureScreen;
            ThreadPool.QueueUserWorkItem(delegate
            {
                DeathScreenShot shot = null;
                Exception error = null;
                try
                {
                    shot = DeathScreen.Take(capture, client, maxWidth, false);
                }
                catch (Exception e)
                {
                    error = e;
                }
                if (!OnUi(() => Checked(id, d, clickMs, clickAt, window, shot, error)) && shot != null) shot.Dispose();
            });
        }

        /// <summary>
        /// What the screenshot after a click showed (back on the UI thread). The Death Summary is
        /// posted; YOU HAVE DIED means the click was something else, so the watching goes on; neither
        /// means you resurrected, so it stops. When it can't tell (a text partly covered, a blank
        /// screenshot), nothing is concluded and the watching goes on; but screenshots that keep
        /// coming out blank end it, as the Death Summary can't be seen. clickAt: where the click
        /// was in the game window, which had size window.
        /// </summary>
        void Checked(int id, Death d, long clickMs, Point clickAt, Size window, DeathScreenShot shot, Exception error)
        {
            if (disposed || id != captureId || d != armed || pending != d)
            {
                // The watching stopped (or started over) meanwhile.
                if (shot != null) shot.Dispose();
                return;
            }
            pending = null;
            if (error != null)
            {
                watchError = ScreenshotFailed + error.Message;
                AppLog.Write(watchError);
                RaiseStatus();
                return;
            }
            AppLog.Write("Screenshot after a click: " + shot.Describe() + ".");
            if (shot.Blank)
            {
                shot.Dispose();
                d.BlankShots++;
                // Once could be a black frame of the game. Twice in a row, it's how screenshots come
                // out (the game in exclusive fullscreen?): the Death Summary can't be seen, so the
                // watching stops as if you resurrected, and a death held back for it is posted as text.
                if (d.BlankShots < 2)
                {
                    AppLog.Write("The screenshot is blank (a black frame of the game?). Still watching.");
                    return;
                }
                watchError = BlankProblem;
                Disarm("screenshots come out blank, so the Death Summary can't be seen", true);
                return;
            }
            d.BlankShots = 0;
            if (watchError != null)
            {
                watchError = null;  // the mouse is watched and screenshots work
                RaiseStatus();
            }
            if (shot.View == DeathView.Summary)
            {
                Bitmap bmp = shot.Image;
                shot.Image = null;
                shot.Dispose();
                d.DeathScreenSeen = true;
                d.Shots++;
                AppLog.Write("Death Summary screenshot taken (" + bmp.Width + "x" + bmp.Height + ").");
                DiscordClient client = discord;
                string saveDir = settings.SaveDir;
                d.Status = "Adding the Death Summary...";
                d.RecapPending = true;
                RaiseDeathChanged(d);
                worker.Submit(() => PostScreenshot(client, d, bmp, saveDir));
                Disarm("Death Summary screenshot taken");
                return;
            }
            shot.Dispose();
            if (shot.View == DeathView.YouHaveDied)
            {
                d.DeathScreenSeen = true;
                AppLog.Write("Still on the death screen: that click wasn't on the Death Summary button. Still watching.");
                return;
            }
            if (shot.View == DeathView.Unclear)
            {
                AppLog.Write("Can't tell what the screenshot shows (something over the text?). Still watching.");
                return;
            }
            if (!d.DeathScreenSeen && clickMs - d.ArmedAtMs < DeathAnimationMs)
            {
                AppLog.Write("The death screen isn't up yet (death animation). Still watching.");
                return;
            }
            if (DeathScreen.OnVisibilityBox(clickAt, window))
            {
                AppLog.Write("That click was on the game's Death Screen Visibility box, which hides the death screen while you're dead. Still watching.");
                return;
            }
            if (d.Status == "Posted")
            {
                d.Status = ResurrectedStatus;
                RaiseDeathChanged(d);
            }
            Disarm("you resurrected", true);
        }

        // --- posting (on the posting thread) -----------------------------------------

        void PostDeath(DiscordClient client, Death d)
        {
            if (d.Retracted)
            {
                d.PostPending = false;  // found to be someone else's before it was sent
                return;
            }
            try
            {
                d.MessageId = client.Send(Embeds.DeathMessage(d), null);
                d.WasOnDiscord = true;
                d.PostPending = false;
                AppLog.Write("Posted " + d.Character + "'s death.");
                OnUi(() =>
                {
                    if (d.Status == "Posting...") d.Status = "Posted";
                    d.Failed = false;
                    postError = null;
                    RaiseDeathChanged(d);
                    RaiseStatus();
                });
            }
            catch (Exception e)
            {
                d.PostPending = false;
                string msg = e.Message;
                AppLog.Write("Couldn't post " + d.Character + "'s death: " + msg);
                OnUi(() =>
                {
                    d.Status = "Failed: " + msg;
                    d.Failed = true;
                    postError = msg;
                    RaiseDeathChanged(d);
                    RaiseStatus();
                    RaiseNotify("Couldn't post " + d.Character + "'s death to Discord: " + msg, true);
                });
            }
        }

        void PostScreenshot(DiscordClient client, Death d, Bitmap bmp, string saveDir)
        {
            if (d.Retracted)
            {
                bmp.Dispose();
                OnUi(() =>
                {
                    d.RecapPending = false;
                    // Said to be yours again meanwhile: the picture is gone, so it's posted as text.
                    if (!d.Retracted && d.Owner == DeathOwner.Mine && d.MessageId == null && d.RecapMessageId == null && !d.PostPending)
                    {
                        SubmitPost(d, true);
                        RaiseDeathChanged(d);
                    }
                });
                return;
            }
            byte[] png;
            try
            {
                png = ScreenCapture.Png(bmp);
            }
            catch (Exception e)
            {
                string msg = e.Message;
                AppLog.Write("Couldn't prepare the Death Summary picture: " + msg);
                OnUi(() =>
                {
                    d.RecapPending = false;
                    d.Status = "Death Summary failed: " + msg;
                    d.Failed = true;  // "Post it again" posts it as text, if it has no message yet
                    postError = msg;
                    RaiseDeathChanged(d);
                    RaiseStatus();
                    RaiseNotify("Couldn't post the Death Summary to Discord: " + msg, true);
                });
                return;
            }
            finally
            {
                bmp.Dispose();
            }
            SaveLocal(d, png, saveDir);
            if (client == null)
            {
                OnUi(() =>
                {
                    d.RecapPending = false;
                    d.Status = "Death Summary not posted: no Discord webhook";
                    RaiseDeathChanged(d);
                });
                return;
            }
            string id = d.MessageId;
            if (id != null)
            {
                try
                {
                    client.Edit(id, Embeds.ScreenshotEdit(d), png);
                    AppLog.Write("Added the Death Summary to the death message.");
                    OnUi(() =>
                    {
                        d.RecapPending = false;
                        d.Status = "Posted with the Death Summary";
                        d.Failed = false;
                        postError = null;
                        RaiseDeathChanged(d);
                        RaiseStatus();
                    });
                    return;
                }
                catch (Exception e)
                {
                    AppLog.Write("Couldn't edit the death message (" + e.Message + "); posting the Death Summary separately.");
                }
            }
            try
            {
                d.RecapBy = client;
                d.RecapMessageId = client.Send(Embeds.ScreenshotMessage(d), png);
                d.WasOnDiscord = true;
                AppLog.Write("Posted the Death Summary.");
                // Without a text message (text posts are off), this is the death's only message.
                bool separate = id != null;
                OnUi(() =>
                {
                    d.RecapPending = false;
                    d.Status = separate ? "Posted, Death Summary in a separate message" : "Posted with the Death Summary";
                    d.Failed = false;
                    postError = null;
                    RaiseDeathChanged(d);
                    RaiseStatus();
                });
            }
            catch (Exception e)
            {
                string msg = e.Message;
                AppLog.Write("Couldn't post the Death Summary: " + msg);
                OnUi(() =>
                {
                    d.RecapPending = false;
                    d.Status = "Death Summary failed: " + msg;
                    d.Failed = true;
                    postError = msg;
                    RaiseDeathChanged(d);
                    RaiseStatus();
                    RaiseNotify("Couldn't post the Death Summary to Discord: " + msg, true);
                });
            }
        }

        static void SaveLocal(Death d, byte[] png, string folder)
        {
            if (string.IsNullOrEmpty(folder)) return;
            try
            {
                Directory.CreateDirectory(folder);
                string name = d.When.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture) + "_" + d.Character + ".png";
                foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
                File.WriteAllBytes(Path.Combine(folder, name), png);
            }
            catch (Exception e)
            {
                AppLog.Write("Couldn't save the screenshot: " + e.Message);
            }
        }

        // --- events ------------------------------------------------------------------

        /// <summary>Runs a on the UI thread later. False if it can't (shutting down).</summary>
        bool OnUi(Action a)
        {
            try
            {
                if (!disposed || ui.IsHandleCreated)
                {
                    ui.BeginInvoke(a);
                    return true;
                }
            }
            catch (InvalidOperationException)
            {
                // the window is gone (shutting down)
            }
            return false;
        }

        void RaiseStatus()
        {
            var h = StatusChanged;
            if (h != null) h();
        }

        void RaiseDeathChanged(Death d)
        {
            var h = DeathChanged;
            if (h != null) h(d);
        }

        void RaiseSettingsChanged()
        {
            var h = SettingsChanged;
            if (h != null) h();
        }

        void RaiseNotify(string message, bool error)
        {
            var h = Notify;
            if (h != null) h(message, error);
        }
    }
}
