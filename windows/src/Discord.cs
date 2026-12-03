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

        /// <summary>Posts a message (with an optional PNG) and returns its id.</summary>
        public string Send(Dictionary<string, object> payload, byte[] png)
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

        public void Edit(string messageId, Dictionary<string, object> payload, byte[] png)
        {
            Request("PATCH", Url("/messages/" + Uri.EscapeDataString(messageId), false), payload, png);
        }

        /// <summary>Deletes a message this webhook posted.</summary>
        public void Delete(string messageId)
        {
            Request("DELETE", Url("/messages/" + Uri.EscapeDataString(messageId), false), null, null);
        }

        static byte[] Multipart(string boundary, string json, byte[] png)
        {
            using (var ms = new MemoryStream())
            {
                var utf8 = new UTF8Encoding(false);
                byte[] head = utf8.GetBytes(
                    "--" + boundary + "\r\nContent-Disposition: form-data; name=\"payload_json\"\r\n" +
                    "Content-Type: application/json\r\n\r\n" + json + "\r\n" +
                    "--" + boundary + "\r\nContent-Disposition: form-data; name=\"files[0]\"; filename=\"" + ImageName + "\"\r\n" +
                    "Content-Type: image/png\r\n\r\n");
                byte[] tail = utf8.GetBytes("\r\n--" + boundary + "--\r\n");
                ms.Write(head, 0, head.Length);
                ms.Write(png, 0, png.Length);
                ms.Write(tail, 0, tail.Length);
                return ms.ToArray();
            }
        }

        Dictionary<string, object> Request(string method, string url, Dictionary<string, object> payload, byte[] png)
        {
            byte[] body;
            string contentType;
            if (payload == null)
            {
                body = null;
                contentType = null;
            }
            else if (png == null)
            {
                string json = Json.Serialize(payload, false);
                body = new UTF8Encoding(false).GetBytes(json);
                contentType = "application/json";
            }
            else
            {
                string boundary = Guid.NewGuid().ToString("N");
                body = Multipart(boundary, Json.Serialize(payload, false), png);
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

        public static Dictionary<string, object> ForDeath(Death d)
        {
            string desc = "in **" + GameState.Where(d) + "**" + (d.AreaLevel > 0 ? " (area level " + d.AreaLevel + ")" : "");
            string title = Skull + " " + d.Character + (d.Suicide ? " died to their own damage" : " has been slain");
            var fields = new List<object>();
            if (d.CharLevel > 0)
            {
                fields.Add(Obj("name", "Character", "value", ("Level " + d.CharLevel + " " + (d.CharClass ?? "")).Trim(), "inline", true));
            }
            fields.Add(Obj("name", "Deaths this session", "value", (d.Number > 0 ? d.Number : 1).ToString(CultureInfo.InvariantCulture), "inline", true));
            return Obj(
                "title", title,
                "description", desc,
                "color", DeathColor,
                "fields", fields,
                "timestamp", d.When.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture),
                "footer", Obj("text", AppInfo.Name));
        }

        public static Dictionary<string, object> DeathMessage(Death d)
        {
            return Obj("embeds", One(ForDeath(d)), "allowed_mentions", NoMentions());
        }

        static Dictionary<string, object> WithImage(Dictionary<string, object> embed)
        {
            embed["image"] = Obj("url", "attachment://" + DiscordClient.ImageName);
            return embed;
        }

        /// <summary>For editing the death's message: same embed, plus the screenshot.</summary>
        public static Dictionary<string, object> ScreenshotEdit(Death d)
        {
            return Obj(
                "embeds", One(WithImage(ForDeath(d))),
                "attachments", One(Obj("id", 0, "filename", DiscordClient.ImageName)));
        }

        /// <summary>For a new message, when the death's message can't be edited.</summary>
        public static Dictionary<string, object> ScreenshotMessage(Death d)
        {
            return Obj("embeds", One(WithImage(ForDeath(d))), "allowed_mentions", NoMentions());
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
                "color", TestColor,
                "footer", Obj("text", AppInfo.Name));
            try
            {
                string id = client.Send(Obj("embeds", One(embed), "allowed_mentions", NoMentions()), null);
                if (string.IsNullOrEmpty(id)) return "Discord didn't return a message id.";
                embed["description"] = "Deaths will be posted here.\nThis image was added by editing the message, like a Death Summary screenshot.";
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
