using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace DeathRecapPoster
{
    /// <summary>The Discord account linked to the app: the name and picture its posts use.</summary>
    internal sealed class DiscordProfile
    {
        public string Id = "";
        public string Name = "";
        public string AvatarUrl = "";
    }

    /// <summary>
    /// Links a Discord account. Discord's own sign-in page opens in the browser; when you click
    /// Authorize, Discord sends the browser back to a small page this class serves on this PC
    /// (http://127.0.0.1:PORT/discord). The code it brings is exchanged for a token with PKCE, so
    /// the app needs no client secret, and the token reads your name and picture once. Only the
    /// identify scope is asked for (no email, servers or messages), and the token isn't kept.
    /// </summary>
    internal sealed class DiscordLogin : IDisposable
    {
        /// <summary>The app's Discord application. Not a secret. Empty: linking isn't offered.</summary>
        public const string DefaultClientId = "1577907211269709917";
        /// <summary>
        /// The local page's ports, tried in order: each needs its Redirect in the Discord
        /// application (OAuth2 > Redirects), http://127.0.0.1:PORT/discord. The first two are below
        /// Windows' dynamic port range (49152 and up), where Hyper-V, WSL and Docker reserve blocks.
        /// </summary>
        public static readonly int[] DefaultPorts = { 43134, 33134, 53134 };
        public const string CallbackPath = "/discord";
        const string Issuer = "https://discord.com";

        public string ClientId = DefaultClientId;
        public string AuthorizeUrl = "https://discord.com/oauth2/authorize";
        public string ApiBase = "https://discord.com/api";
        public int[] Ports = DefaultPorts;
        /// <summary>The port the local page listens on, once Start found a free one.</summary>
        public int Port { get; private set; }
        public int TimeoutMs = 5 * 60 * 1000;
        /// <summary>How long one connection to the local page may take to send its request.</summary>
        public int RequestTimeoutMs = 3000;
        public Action<string> OpenBrowser = url => Process.Start(url);

        TcpListener listener;
        volatile bool cancelled;

        public static bool Offered
        {
            get { return DefaultClientId.Length > 0; }
        }

        public static string RedirectUri(int port)
        {
            return "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + CallbackPath;
        }

        /// <summary>
        /// Opens Discord's sign-in page. Returns null when linking started (then done(profile,
        /// error) is called once, on another thread, unless it's cancelled with Dispose), or why
        /// it couldn't start.
        /// </summary>
        public string Start(Action<DiscordProfile, string> done)
        {
            if (string.IsNullOrEmpty(ClientId)) return "Linking a Discord account isn't set up in this version.";
            listener = null;
            foreach (int port in Ports)
            {
                try
                {
                    var l = new TcpListener(IPAddress.Loopback, port);
                    l.Start();
                    listener = l;
                    Port = port;
                    break;
                }
                catch (SocketException)
                {
                    // Used by another program, or reserved by Windows: try the next one.
                }
            }
            if (listener == null)
            {
                return (Ports.Length == 1 ? "Port " + ListPorts() + " on this PC is" : "Ports " + ListPorts() + " on this PC are all") +
                    " used by another program or reserved by Windows, so Discord can't send you back to the app. Close other programs or restart the PC, then try again.";
            }
            string verifier = RandomText(48);
            string state = RandomText(24);
            string url = AuthorizeUrl +
                "?response_type=code" +
                "&client_id=" + Uri.EscapeDataString(ClientId) +
                "&scope=identify" +
                "&redirect_uri=" + Uri.EscapeDataString(RedirectUri(Port)) +
                "&state=" + state +
                "&code_challenge=" + Challenge(verifier) +
                "&code_challenge_method=S256";
            try
            {
                OpenBrowser(url);
            }
            catch (Exception e)
            {
                StopListening();
                return "The browser couldn't be opened: " + e.Message;
            }
            var thread = new Thread(() => Run(verifier, state, done));
            thread.IsBackground = true;
            thread.Name = "Discord login";
            thread.Start();
            return null;
        }

        string ListPorts()
        {
            var parts = new List<string>();
            foreach (int p in Ports) parts.Add(p.ToString(CultureInfo.InvariantCulture));
            if (parts.Count < 2) return string.Join("", parts);
            return string.Join(", ", parts.GetRange(0, parts.Count - 1)) + " and " + parts[parts.Count - 1];
        }

        void Run(string verifier, string state, Action<DiscordProfile, string> done)
        {
            DiscordProfile profile = null;
            string error = null;
            TcpListener waiting = listener;
            var clock = Stopwatch.StartNew();
            try
            {
                while (!cancelled)
                {
                    if (clock.ElapsedMilliseconds > TimeoutMs)
                    {
                        error = "Discord didn't send you back to the app in time. Try again.";
                        break;
                    }
                    if (!waiting.Pending())
                    {
                        Thread.Sleep(50);
                        continue;
                    }
                    TcpClient c = waiting.AcceptTcpClient();
                    try
                    {
                        DiscordProfile p;
                        string e;
                        if (Serve(c, verifier, state, out p, out e))
                        {
                            profile = p;
                            error = e;
                            break;
                        }
                    }
                    catch (IOException)
                    {
                        // A connection that sent nothing in time, was reset or closed early (a
                        // browser's spare connection, another program): the real answer may still come.
                    }
                    catch (SocketException)
                    {
                    }
                    catch (ObjectDisposedException)
                    {
                        if (cancelled) break;
                    }
                    finally
                    {
                        c.Close();
                    }
                }
            }
            catch (Exception e)
            {
                if (!cancelled) error = "Linking failed: " + e.Message;
            }
            finally
            {
                StopListening();
            }
            if (cancelled) return;
            if (error != null) profile = null;
            done(profile, error);
        }

        /// <summary>
        /// One request to the local page. True when it was Discord's answer: then profile or error
        /// is set, and stays so even if the page can't be shown (the browser closed the tab).
        /// </summary>
        bool Serve(TcpClient c, string verifier, string state, out DiscordProfile profile, out string error)
        {
            profile = null;
            error = null;
            c.ReceiveTimeout = RequestTimeoutMs;
            c.SendTimeout = 5000;
            Stream stream = c.GetStream();
            string target = ReadTarget(stream, RequestTimeoutMs);
            Dictionary<string, string> query;
            if (target == null || !IsCallback(target, out query))
            {
                Respond(stream, 404, Page("Not found", "Nothing here."));
                return false;
            }
            string got;
            if (!query.TryGetValue("state", out got) || got != state)
            {
                // An old tab or someone else's request: keep waiting for the real answer.
                Respond(stream, 400, Page("Not linked", "This page is from an older attempt. Use the newest Discord tab, or start linking again from the app."));
                return false;
            }
            error = Finish(query, verifier, out profile);
            try
            {
                if (error == null) Respond(stream, 200, Page("Linked", "Linked to Discord as <b>" + Html(profile.Name) + "</b>.<br>You can close this tab."));
                else Respond(stream, 200, Page("Not linked", "Your Discord account wasn't linked: " + Html(error)));
            }
            catch (IOException)
            {
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            return true;
        }

        /// <summary>The answer Discord sent the browser back with. Null, or what went wrong.</summary>
        string Finish(Dictionary<string, string> query, string verifier, out DiscordProfile profile)
        {
            profile = null;
            string value;
            if (query.TryGetValue("iss", out value) && value != Issuer) return "the answer didn't come from Discord.";
            if (query.TryGetValue("error", out value))
            {
                if (value == "access_denied") return "you cancelled in Discord.";
                string description;
                query.TryGetValue("error_description", out description);
                return "Discord said: " + (string.IsNullOrEmpty(description) ? value : description);
            }
            string code;
            if (!query.TryGetValue("code", out code) || code.Length == 0) return "Discord didn't send a code back.";
            try
            {
                string form = "grant_type=authorization_code" +
                              "&code=" + Uri.EscapeDataString(code) +
                              "&redirect_uri=" + Uri.EscapeDataString(RedirectUri(Port)) +
                              "&client_id=" + Uri.EscapeDataString(ClientId) +
                              "&code_verifier=" + Uri.EscapeDataString(verifier);
                Dictionary<string, object> token = Call("POST", ApiBase + "/oauth2/token", "application/x-www-form-urlencoded", Encoding.ASCII.GetBytes(form), null);
                string access = Json.GetString(token, "access_token", "");
                if (access.Length == 0) return "Discord didn't give the app a token.";
                profile = ParseProfile(Call("GET", ApiBase + "/v10/users/@me", null, null, access));
                if (profile.Id.Length == 0) return "Discord didn't say who you are.";
                return null;
            }
            catch (DiscordException e)
            {
                profile = null;
                return e.Message;
            }
        }

        /// <summary>The name and picture in a user object from GET /users/@me.</summary>
        public static DiscordProfile ParseProfile(Dictionary<string, object> user)
        {
            var p = new DiscordProfile();
            p.Id = Json.GetString(user, "id", "");
            string global = Json.GetString(user, "global_name", "");
            p.Name = global.Trim().Length > 0 ? global.Trim() : Json.GetString(user, "username", "").Trim();
            string avatar = Json.GetString(user, "avatar", "");
            if (p.Id.Length == 0) return p;
            p.AvatarUrl = avatar.Length > 0
                ? "https://cdn.discordapp.com/avatars/" + p.Id + "/" + avatar + ".png?size=256"
                : DefaultAvatar(p.Id, Json.GetString(user, "discriminator", "0"));
            return p;
        }

        /// <summary>Discord's own picture for an account without one.</summary>
        public static string DefaultAvatar(string id, string discriminator)
        {
            int index = 0;
            int tag;
            ulong snowflake;
            if (!string.IsNullOrEmpty(discriminator) && discriminator != "0" && int.TryParse(discriminator, NumberStyles.None, CultureInfo.InvariantCulture, out tag)) index = tag % 5;
            else if (ulong.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out snowflake)) index = (int)((snowflake >> 22) % 6);
            return "https://cdn.discordapp.com/embed/avatars/" + index.ToString(CultureInfo.InvariantCulture) + ".png";
        }

        /// <summary>
        /// A name Discord accepts for a webhook post, or "" if it wouldn't: up to 80 characters,
        /// without "discord" or "clyde", and without @ # : ` (not allowed in Discord names).
        /// </summary>
        public static string WebhookName(string name)
        {
            string s = Clean(name);
            if (WhyRefused(s) != null) return "";
            if (s.Length > 80) s = s.Substring(0, 80).Trim();
            return s;
        }

        /// <summary>Why Discord wouldn't take this name for a post (see WebhookName), or null if it would.</summary>
        public static string WhyRefused(string name)
        {
            string s = Clean(name);
            string low = s.ToLowerInvariant();
            if (s.Length == 0) return "names can't be only @ # : ` and spaces";
            if (low.Contains("discord") || low.Contains("clyde")) return "names can't contain \"discord\" or \"clyde\"";
            if (low == "everyone" || low == "here") return "names can't be \"everyone\" or \"here\"";
            return null;
        }

        // A name without @ # : ` and control characters, its spaces tidied.
        static string Clean(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            var sb = new StringBuilder();
            foreach (char ch in name)
            {
                if (ch != '@' && ch != '#' && ch != ':' && ch != '`' && !char.IsControl(ch)) sb.Append(ch);
            }
            return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
        }

        // --- the local page ------------------------------------------------------------------

        /// <summary>The path asked for in an HTTP request, or null. At most timeoutMs in all.</summary>
        static string ReadTarget(Stream s, int timeoutMs)
        {
            var head = new MemoryStream();
            var clock = Stopwatch.StartNew();
            int matched = 0;
            while (matched < 4)
            {
                if (clock.ElapsedMilliseconds > timeoutMs) return null;
                int b = s.ReadByte();
                if (b < 0 || head.Length > 16384) return null;
                head.WriteByte((byte)b);
                matched = (b == "\r\n\r\n"[matched]) ? matched + 1 : (b == '\r' ? 1 : 0);
            }
            string first = Encoding.ASCII.GetString(head.ToArray()).Split('\r')[0];
            string[] parts = first.Split(' ');
            if (parts.Length < 2 || parts[0] != "GET") return null;
            return parts[1];
        }

        static bool IsCallback(string target, out Dictionary<string, string> query)
        {
            query = new Dictionary<string, string>();
            int q = target.IndexOf('?');
            string path = q >= 0 ? target.Substring(0, q) : target;
            if (path != CallbackPath) return false;
            if (q < 0) return true;
            foreach (string pair in target.Substring(q + 1).Split('&'))
            {
                if (pair.Length == 0) continue;
                int eq = pair.IndexOf('=');
                string key = Unescape(eq >= 0 ? pair.Substring(0, eq) : pair);
                string value = eq >= 0 ? Unescape(pair.Substring(eq + 1)) : "";
                if (!query.ContainsKey(key)) query[key] = value;
            }
            return true;
        }

        static string Unescape(string s)
        {
            return Uri.UnescapeDataString(s.Replace('+', ' '));
        }

        static void Respond(Stream s, int status, string html)
        {
            byte[] body = new UTF8Encoding(false).GetBytes(html);
            string reason = status == 200 ? "OK" : status == 400 ? "Bad Request" : "Not Found";
            string head = "HTTP/1.1 " + status + " " + reason + "\r\n" +
                          "Content-Type: text/html; charset=utf-8\r\n" +
                          "Content-Length: " + body.Length + "\r\n" +
                          "Cache-Control: no-store\r\n" +
                          "Referrer-Policy: no-referrer\r\n" +
                          "Connection: close\r\n\r\n";
            byte[] h = Encoding.ASCII.GetBytes(head);
            s.Write(h, 0, h.Length);
            s.Write(body, 0, body.Length);
            s.Flush();
        }

        static string Page(string title, string message)
        {
            return "<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>" + Html(AppInfo.Name) + ": " + Html(title) + "</title>" +
                   "<style>body{font-family:Segoe UI,sans-serif;background:#2b2d31;color:#f2f3f5;display:flex;align-items:center;justify-content:center;height:90vh;margin:0}" +
                   "div{max-width:520px;padding:28px 32px;background:#313338;border-radius:10px;font-size:17px;line-height:1.5}h1{font-size:20px;margin:0 0 10px}</style></head>" +
                   "<body><div><h1>" + Html(AppInfo.Name) + "</h1>" + message + "</div></body></html>";
        }

        static string Html(string s)
        {
            return (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }

        // --- Discord's API -------------------------------------------------------------------

        static Dictionary<string, object> Call(string method, string url, string contentType, byte[] body, string bearer)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.UserAgent = "DeathRecapPoster/" + AppInfo.Version;
            req.Accept = "application/json";
            req.Timeout = 20000;
            req.ReadWriteTimeout = 20000;
            if (bearer != null) req.Headers[HttpRequestHeader.Authorization] = "Bearer " + bearer;
            try
            {
                if (body != null)
                {
                    req.ContentType = contentType;
                    req.ContentLength = body.Length;
                    using (Stream s = req.GetRequestStream()) s.Write(body, 0, body.Length);
                }
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    return Json.ParseObject(reader.ReadToEnd());
                }
            }
            catch (WebException e)
            {
                var resp = e.Response as HttpWebResponse;
                if (resp == null) throw new DiscordException("network error: " + e.Message);
                int code = (int)resp.StatusCode;
                string text = "";
                using (resp)
                {
                    try
                    {
                        using (var reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) text = reader.ReadToEnd();
                    }
                    catch (Exception)
                    {
                    }
                }
                string why = text;
                try
                {
                    Dictionary<string, object> d = Json.ParseObject(text);
                    why = Json.GetString(d, "error_description", Json.GetString(d, "message", Json.GetString(d, "error", text)));
                }
                catch (Exception)
                {
                }
                throw new DiscordException(code, "Discord answered HTTP " + code + ": " + (why.Length > 200 ? why.Substring(0, 200) : why));
            }
            catch (FormatException)
            {
                throw new DiscordException("the reply wasn't from Discord (not JSON)");
            }
            catch (IOException e)
            {
                throw new DiscordException("network error: " + e.Message);
            }
        }

        // --- PKCE ----------------------------------------------------------------------------

        static string RandomText(int bytes)
        {
            var data = new byte[bytes];
            using (var rng = new RNGCryptoServiceProvider()) rng.GetBytes(data);
            return Base64Url(data);
        }

        public static string Challenge(string verifier)
        {
            using (var sha = SHA256.Create()) return Base64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
        }

        static string Base64Url(byte[] data)
        {
            return Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        void StopListening()
        {
            TcpListener l = listener;
            listener = null;
            if (l == null) return;
            try
            {
                l.Stop();
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Cancels linking and frees the port: done isn't called.</summary>
        public void Dispose()
        {
            cancelled = true;
            StopListening();
        }
    }
}
