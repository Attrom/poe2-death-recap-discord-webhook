using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;

namespace DeathRecapPoster
{
    internal sealed class DiscordException : Exception
    {
        /// <summary>The HTTP status Discord answered with, or 0 if there was no answer.</summary>
        public readonly int Status;

        public DiscordException(string message) : base(message)
        {
        }

        public DiscordException(int status, string message) : base(message)
        {
            Status = status;
        }
    }

    /// <summary>Posts and edits messages through a Discord webhook. Calls block; use them off the UI thread.</summary>
    internal sealed class DiscordClient
    {
        public const string ImageName = "death-summary.png";
        public const string CardName = "death-card.png";
        static readonly string[] Prefixes =
        {
            "https://discord.com/api/webhooks/",
            "https://discordapp.com/api/webhooks/",
            "https://ptb.discord.com/api/webhooks/",
            "https://canary.discord.com/api/webhooks/",
        };

        readonly string basePath;
        readonly List<string> query = new List<string>();
        readonly string username;
        readonly string avatarUrl;

        /// <summary>username and avatarUrl (optional) replace the webhook's own name and picture on new posts.</summary>
        public DiscordClient(string webhookUrl, string username, string avatarUrl = null)
        {
            this.avatarUrl = (avatarUrl ?? "").Trim();
            string url = (webhookUrl ?? "").Trim();
            int hash = url.IndexOf('#');
            if (hash >= 0) url = url.Substring(0, hash);
            int q = url.IndexOf('?');
            basePath = (q >= 0 ? url.Substring(0, q) : url).TrimEnd('/');
            if (q >= 0)
            {
                // Keeps thread_id when the webhook posts into a thread.
                foreach (string part in url.Substring(q + 1).Split('&'))
                {
                    if (part.Length > 0 && !part.StartsWith("wait=", StringComparison.OrdinalIgnoreCase)) query.Add(part);
                }
            }
            this.username = (username ?? "").Trim();
        }

        public static bool LooksLikeWebhook(string url)
        {
            url = (url ?? "").Trim();
            foreach (string p in Prefixes)
            {
                if (url.StartsWith(p, StringComparison.OrdinalIgnoreCase) && url.Length > p.Length + 10) return true;
            }
            if (AppPaths.TestMode && url.StartsWith("http://localhost:", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public static void ConfigureNetworking()
        {
            ServicePointManager.Expect100Continue = false;
            SecurityProtocolType p = ServicePointManager.SecurityProtocol;
            if (p != 0 && (p & SecurityProtocolType.Tls12) == 0) ServicePointManager.SecurityProtocol = p | SecurityProtocolType.Tls12;
        }

        string Url(string suffix, bool wait)
        {
            var parts = new List<string>(query);
            if (wait) parts.Add("wait=true");
            return basePath + suffix + (parts.Count > 0 ? "?" + string.Join("&", parts.ToArray()) : "");
        }

        /// <summary>
        /// Posts a message and returns its id. The PNGs (null ones skipped) are sent as files[0],
        /// files[1] ..., named as the payload's "attachments" give them.
        /// </summary>
        public string Send(Dictionary<string, object> payload, params byte[][] png)
        {
            var p = new Dictionary<string, object>(payload);
            bool profile = false;
            if (username.Length > 0 && !p.ContainsKey("username"))
            {
                p["username"] = username;
                profile = true;
            }
            if (avatarUrl.Length > 0 && !p.ContainsKey("avatar_url"))
            {
                p["avatar_url"] = avatarUrl;
                profile = true;
            }
            Dictionary<string, object> response;
            try
            {
                response = Request("POST", Url("", true), p, png);
            }
            catch (DiscordException e)
            {
                // Discord refuses some names and picture links: post with the webhook's own instead.
                if (!profile || e.Status != 400) throw;
                AppLog.Write("Discord refused the name or picture (" + e.Message + "); posting with the webhook's own.");
                p = new Dictionary<string, object>(payload);
                response = Request("POST", Url("", true), p, png);
            }
            object id;
            if (response.TryGetValue("id", out id) && id != null) return Convert.ToString(id, CultureInfo.InvariantCulture);
            return null;
        }

        public void Edit(string messageId, Dictionary<string, object> payload, params byte[][] png)
        {
            Request("PATCH", Url("/messages/" + Uri.EscapeDataString(messageId), false), payload, png);
        }

        /// <summary>Deletes a message this webhook posted.</summary>
        public void Delete(string messageId)
        {
            Request("DELETE", Url("/messages/" + Uri.EscapeDataString(messageId), false), null, null);
        }

        static byte[] Multipart(string boundary, Dictionary<string, object> payload, List<byte[]> files)
        {
            using (var ms = new MemoryStream())
            {
                var utf8 = new UTF8Encoding(false);
                byte[] head = utf8.GetBytes(
                    "--" + boundary + "\r\nContent-Disposition: form-data; name=\"payload_json\"\r\n" +
                    "Content-Type: application/json\r\n\r\n" + Json.Serialize(payload, false));
                ms.Write(head, 0, head.Length);
                for (int i = 0; i < files.Count; i++)
                {
                    byte[] part = utf8.GetBytes(
                        "\r\n--" + boundary + "\r\nContent-Disposition: form-data; name=\"files[" + i + "]\"; filename=\"" + FileName(payload, i) + "\"\r\n" +
                        "Content-Type: image/png\r\n\r\n");
                    ms.Write(part, 0, part.Length);
                    ms.Write(files[i], 0, files[i].Length);
                }
                byte[] tail = utf8.GetBytes("\r\n--" + boundary + "--\r\n");
                ms.Write(tail, 0, tail.Length);
                return ms.ToArray();
            }
        }

        /// <summary>The name of file i, as the payload's "attachments" give it; death-summary.png if they don't.</summary>
        static string FileName(Dictionary<string, object> payload, int i)
        {
            object list;
            if (payload.TryGetValue("attachments", out list) && list is List<object>)
            {
                foreach (object o in (List<object>)list)
                {
                    var a = o as Dictionary<string, object>;
                    object id, name;
                    if (a != null && a.TryGetValue("id", out id) && Convert.ToInt32(id, CultureInfo.InvariantCulture) == i && a.TryGetValue("filename", out name) && name != null)
                        return Convert.ToString(name, CultureInfo.InvariantCulture);
                }
            }
            return ImageName;
        }

        Dictionary<string, object> Request(string method, string url, Dictionary<string, object> payload, byte[][] png)
        {
            var files = new List<byte[]>();
            if (png != null)
            {
                foreach (byte[] f in png)
                {
                    if (f != null) files.Add(f);
                }
            }
            byte[] body;
            string contentType;
            if (payload == null)
            {
                body = null;
                contentType = null;
            }
            else if (files.Count == 0)
            {
                string json = Json.Serialize(payload, false);
                body = new UTF8Encoding(false).GetBytes(json);
                contentType = "application/json";
            }
            else
            {
                string boundary = Guid.NewGuid().ToString("N");
                body = Multipart(boundary, payload, files);
                contentType = "multipart/form-data; boundary=" + boundary;
            }
            for (int attempt = 0; attempt < 4; attempt++)
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = method;
                req.UserAgent = "DeathRecapPoster/" + AppInfo.Version;
                req.Timeout = 30000;
                req.ReadWriteTimeout = 30000;
                if (body != null)
                {
                    req.ContentType = contentType;
                    req.ContentLength = body.Length;
                }
                try
                {
                    if (body != null)
                    {
                        using (Stream s = req.GetRequestStream()) s.Write(body, 0, body.Length);
                    }
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    {
                        string reply = ReadAll(resp);
                        if (resp.StatusCode == HttpStatusCode.NoContent) return new Dictionary<string, object>();
                        try
                        {
                            return Json.ParseObject(reply);
                        }
                        catch (FormatException)
                        {
                            throw new DiscordException("the reply wasn't from Discord (HTTP " + (int)resp.StatusCode + ", not JSON)");
                        }
                    }
                }
                catch (WebException e)
                {
                    var resp = e.Response as HttpWebResponse;
                    if (resp == null) throw new DiscordException("network error: " + e.Message);
                    int code;
                    string text;
                    string retryHeader;
                    using (resp)
                    {
                        code = (int)resp.StatusCode;
                        retryHeader = resp.Headers["Retry-After"];
                        try
                        {
                            text = ReadAll(resp);
                        }
                        catch (IOException)
                        {
                            text = "";
                        }
                        catch (WebException)
                        {
                            text = "";
                        }
                    }
                    if (code == 429)
                    {
                        double wait = RetryAfter(text, retryHeader);
                        Thread.Sleep((int)(Math.Min(wait, 30) * 1000) + 100);
                        continue;
                    }
                    throw new DiscordException(code, "HTTP " + code + ": " + (text.Length > 300 ? text.Substring(0, 300) : text));
                }
                catch (IOException e)
                {
                    throw new DiscordException("network error: " + e.Message);
                }
            }
            throw new DiscordException("still rate-limited after several retries");
        }

        static string ReadAll(HttpWebResponse resp)
        {
            using (Stream s = resp.GetResponseStream())
            {
                if (s == null) return "";
                using (var reader = new StreamReader(s, Encoding.UTF8)) return reader.ReadToEnd();
            }
        }

        static double RetryAfter(string body, string header)
        {
            try
            {
                Dictionary<string, object> d = Json.ParseObject(body);
                object v;
                if (d.TryGetValue("retry_after", out v) && v != null && !(v is string) && !(v is bool))
                {
                    double x = Convert.ToDouble(v, CultureInfo.InvariantCulture);
                    if (x >= 0) return x;
                }
            }
            catch (Exception)
            {
            }
            double h;
            if (header != null && double.TryParse(header, NumberStyles.Float, CultureInfo.InvariantCulture, out h) && h >= 0) return h;
            return 1.0;
        }
    }

    internal static class Embeds
    {
        public const int DeathColor = 0xB22222;
        public const int TestColor = 0x2E8B57;
        const string Skull = "\U0001F480";
        const string Check = "✅";

        public static Dictionary<string, object> Obj(params object[] keysAndValues)
        {
            var d = new Dictionary<string, object>();
            for (int i = 0; i + 1 < keysAndValues.Length; i += 2) d[(string)keysAndValues[i]] = keysAndValues[i + 1];
            return d;
        }

        static List<object> One(object item)
        {
            var list = new List<object>();
            list.Add(item);
            return list;
        }

        static Dictionary<string, object> NoMentions()
        {
            return Obj("parse", new List<object>());
        }

        /// <summary>The one line of text above the card: what a phone notification shows.</summary>
        public static string Headline(Death d)
        {
            return d.Character + (d.Suicide ? " fell to their own hand in " : " fell in ") + GameState.Where(d);
        }

        /// <summary>
        /// The death's embed: the card (DeathCard, with the Death Summary under it if any) as its
        /// picture, and the class's colour as its side bar. Discord shows the time.
        /// </summary>
        public static Dictionary<string, object> ForDeath(Death d)
        {
            return WithImage(Obj("color", Colour(d)), DiscordClient.CardName);
        }

        static int Colour(Death d)
        {
            return ClassArt.ColorOf(d.CharClass).ToArgb() & 0xFFFFFF;
        }

        /// <summary>
        /// Without a card (it couldn't be drawn): the same in text, who died, their level and
        /// class, and where; the count from the second death of the session.
        /// </summary>
        public static Dictionary<string, object> TextMessage(Death d)
        {
            string who = d.CharLevel > 0 ? ("Level " + d.CharLevel + " " + (d.CharClass ?? "")).Trim() : "";
            string desc = who.Length > 0 ? "**" + who + "**" : "";
            if (d.Number > 1) desc += (desc.Length > 0 ? "\n" : "") + Ordinal(d.Number) + " death this session";
            var embed = Obj("color", Colour(d));
            if (desc.Length > 0) embed["description"] = desc;
            return Obj("content", Skull + " " + Headline(d), "embeds", One(embed), "allowed_mentions", NoMentions());
        }

        /// <summary>1st, 2nd, 3rd, 4th ... 11th, 12th, 13th ... 21st.</summary>
        public static string Ordinal(int n)
        {
            string s = n.ToString(CultureInfo.InvariantCulture);
            int teen = n % 100;
            if (teen >= 11 && teen <= 13) return s + "th";
            switch (n % 10)
            {
                case 1: return s + "st";
                case 2: return s + "nd";
                case 3: return s + "rd";
                default: return s + "th";
            }
        }

        /// <summary>The death's message: its headline, and its card (sent with it as the picture).</summary>
        public static Dictionary<string, object> DeathMessage(Death d)
        {
            return Obj("content", Headline(d), "embeds", One(ForDeath(d)), "attachments", One(CardFile(d)), "allowed_mentions", NoMentions());
        }

        static Dictionary<string, object> CardFile(Death d)
        {
            return Obj("id", 0, "filename", DiscordClient.CardName, "description", CardText(d));
        }

        /// <summary>The card's alt text: what it shows, for screen readers.</summary>
        public static string CardText(Death d)
        {
            string text = Headline(d) + ".";
            if (d.CharLevel > 0) text += (" Level " + d.CharLevel.ToString(CultureInfo.InvariantCulture) + " " + (d.CharClass ?? "")).TrimEnd() + ".";
            if (d.Number > 1) text += " " + Ordinal(d.Number) + " death this session.";
            return text;
        }

        static Dictionary<string, object> WithImage(Dictionary<string, object> embed)
        {
            return WithImage(embed, DiscordClient.ImageName);
        }

        static Dictionary<string, object> WithImage(Dictionary<string, object> embed, string file)
        {
            embed["image"] = Obj("url", "attachment://" + file);
            return embed;
        }

        /// <summary>
        /// The death's message with its Death Summary: the card (files[0]) and the screenshot
        /// (files[1]) as two pictures, so Discord shows each at its own size. Without a card, the
        /// death in text with the screenshot (files[0]).
        /// </summary>
        public static Dictionary<string, object> ScreenshotMessage(Death d, bool withCard)
        {
            var summary = Obj("id", withCard ? 1 : 0, "filename", DiscordClient.ImageName, "description", d.Character + "'s Death Summary");
            if (!withCard)
            {
                Dictionary<string, object> text = TextMessage(d);
                text["embeds"] = One(WithImage((Dictionary<string, object>)((List<object>)text["embeds"])[0], DiscordClient.ImageName));
                text["attachments"] = One(summary);
                return text;
            }
            return Obj("content", Headline(d),
                "embeds", new List<object> { ForDeath(d), WithImage(Obj("color", Colour(d)), DiscordClient.ImageName) },
                "attachments", new List<object> { CardFile(d), summary },
                "allowed_mentions", NoMentions());
        }

        /// <summary>The card as a PNG, or null if it couldn't be drawn (then the post is text).</summary>
        public static byte[] CardPng(Death d)
        {
            try
            {
                using (Bitmap card = DeathCard.Render(d)) return ScreenCapture.Png(card);
            }
            catch (Exception e)
            {
                AppLog.Write("Couldn't draw the death's card: " + e.Message);
                return null;
            }
        }

        public static byte[] TestImage()
        {
            using (var bmp = new Bitmap(240, 60, PixelFormat.Format24bppRgb))
            {
                for (int y = 0; y < 60; y++)
                {
                    for (int x = 0; x < 240; x++) bmp.SetPixel(x, y, Color.FromArgb(178, 255 * x / 240 / 3, 255 * y / 60 / 3));
                }
                using (var ms = new MemoryStream())
                {
                    bmp.Save(ms, ImageFormat.Png);
                    return ms.ToArray();
                }
            }
        }

        /// <summary>Posts a test message, then edits a picture into it. Returns null on success, else the error.</summary>
        public static string TestWebhook(DiscordClient client)
        {
            var embed = Obj(
                "title", Check + " " + AppInfo.Name + " is connected",
                "description", "Deaths will be posted here.",
                "color", TestColor);
            try
            {
                string id = client.Send(Obj("embeds", One(embed), "allowed_mentions", NoMentions()), null);
                if (string.IsNullOrEmpty(id)) return "Discord didn't return a message id.";
                embed["description"] = "Deaths will be posted here, with a screenshot of the Death Summary like this picture when you open it in the game.";
                WithImage(embed);
                client.Edit(id, Obj("embeds", One(embed), "attachments", One(Obj("id", 0, "filename", DiscordClient.ImageName))), TestImage());
                return null;
            }
            catch (DiscordException e)
            {
                return e.Message;
            }
            catch (Exception e)
            {
                return "unexpected error: " + e.Message;
            }
        }
    }
}
