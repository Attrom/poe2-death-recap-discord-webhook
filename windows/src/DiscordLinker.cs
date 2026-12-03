using System;

namespace DeathRecapPoster
{
    /// <summary>
    /// Linking a Discord account, from setup, the Settings tab or the tray menu. A click links
    /// one, cancels the sign-in while it runs, or unlinks the linked one. One sign-in at a time.
    /// </summary>
    internal sealed class DiscordLinker : IDisposable
    {
        public const string BrowserMessage = "Finish in your browser: sign in to Discord if asked, then click Authorize.";

        readonly Settings settings;
        readonly Action<Action> onUi;
        DiscordLogin login;
        bool disposed;

        /// <summary>Makes the sign-in (tests swap it).</summary>
        public Func<DiscordLogin> NewLogin = () => new DiscordLogin();
        /// <summary>The account was linked or unlinked in the settings: saves them. Returns null, or the error.</summary>
        public Func<string> Save = () => null;
        /// <summary>After each step, on the UI thread: what to tell the person, and whether it's a problem.</summary>
        public Action<string, bool> Updated = delegate { };

        /// <summary>onUi runs an action on the UI thread (the sign-in finishes on another one).</summary>
        public DiscordLinker(Settings settings, Action<Action> onUi)
        {
            this.settings = settings;
            this.onUi = onUi;
        }

        public bool Linking
        {
            get { return login != null; }
        }

        public void Click()
        {
            if (disposed) return;
            if (login != null)
            {
                login.Dispose();
                login = null;
                Updated("Linking your Discord account was cancelled.", false);
                return;
            }
            if (settings.DiscordLinked)
            {
                string name = settings.DiscordName;
                settings.UnlinkDiscord();
                string error = Save();
                Updated(error ?? UnlinkedMessage(name), error != null);
                return;
            }
            DiscordLogin l = NewLogin();
            string problem = l.Start((profile, why) => onUi(() => Finished(l, profile, why)));
            if (problem != null)
            {
                Updated(problem, true);
                return;
            }
            login = l;
            Updated(BrowserMessage, false);
        }

        void Finished(DiscordLogin l, DiscordProfile profile, string problem)
        {
            if (login != l || disposed) return; // cancelled meanwhile
            login = null;
            if (problem != null)
            {
                Updated("Your Discord account wasn't linked: " + problem, true);
                return;
            }
            settings.LinkDiscord(profile);
            string error = Save();
            AppLog.Write("Linked a Discord account.");
            Updated(error ?? LinkedMessage(profile.Name, settings), error != null);
        }

        internal static string Shorten(string s, int max)
        {
            s = s ?? "";
            return s.Length > max ? s.Substring(0, max - 3) + "..." : s;
        }

        /// <summary>Said after linking (at most 255 characters, all a tray balloon shows).</summary>
        internal static string LinkedMessage(string name, Settings s)
        {
            return "Linked to Discord as " + Shorten(name, 32) + ". Your deaths are posted with your Discord picture. " + s.PostNameNote(true);
        }

        /// <summary>Said after unlinking.</summary>
        internal static string UnlinkedMessage(string name)
        {
            return "Unlinked " + Shorten(name, 32) + ". Deaths are posted with the webhook's own name and picture again.";
        }

        /// <summary>Cancels a sign-in that is running.</summary>
        public void Dispose()
        {
            disposed = true;
            if (login != null)
            {
                login.Dispose();
                login = null;
            }
        }
    }
}
