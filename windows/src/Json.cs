using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace DeathRecapPoster
{
    /// <summary>
    /// JSON writing (with optional indentation, UTF-8 friendly) and parsing. Objects are
    /// Dictionary&lt;string, object&gt;, arrays are lists or object[].
    /// </summary>
    internal static class Json
    {
        public static string Serialize(object value, bool indent)
        {
            var sb = new StringBuilder();
            Write(sb, value, indent, 0);
            return sb.ToString();
        }

        /// <summary>Throws FormatException for bad JSON, with a message that never contains the text itself.</summary>
        public static object Parse(string text)
        {
            var serializer = new JavaScriptSerializer();
            serializer.MaxJsonLength = int.MaxValue;
            // JavaScriptSerializer turns a string written "\/Date(n)\/" into a date, which can't be
            // written back as it was. \u002F is the same '/', so the string stays a string.
            if (text != null) text = text.Replace("\"\\/Date(", "\"\\u002FDate(");
            try
            {
                return serializer.DeserializeObject(text);
            }
            catch (ArgumentException e)
            {
                // JavaScriptSerializer's messages repeat the whole input, which can hold the webhook URL.
                throw new FormatException("not valid JSON" + Where(text, e.Message));
            }
            catch (FormatException)
            {
                // A \u that isn't followed by 4 hex digits, e.g. "C:\users" with single backslashes.
                throw new FormatException("not valid JSON (write each \\ in a path as \\\\)");
            }
            catch (Exception)
            {
                throw new FormatException("not valid JSON");
            }
        }

        static string Where(string text, string message)
        {
            Match m = Regex.Match(message ?? "", @"^[^(]*\(([0-9]+)\):");
            int index;
            if (!m.Success || !int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out index)) return "";
            index = Math.Max(0, Math.Min(index, text.Length));
            int line = 1;
            for (int i = 0; i < index; i++)
            {
                if (text[i] == '\n') line++;
            }
            return " (near line " + line + ")";
        }

        public static Dictionary<string, object> ParseObject(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Trim().Length == 0) return new Dictionary<string, object>();
            var result = Parse(text) as Dictionary<string, object>;
            return result ?? new Dictionary<string, object>();
        }

        static void Newline(StringBuilder sb, bool indent, int depth)
        {
            if (!indent) return;
            sb.Append('\n');
            sb.Append(' ', depth * 2);
        }

        static void Write(StringBuilder sb, object v, bool indent, int depth)
        {
            if (v == null)
            {
                sb.Append("null");
                return;
            }
            string s = v as string;
            if (s != null)
            {
                WriteString(sb, s);
                return;
            }
            if (v is bool)
            {
                sb.Append((bool)v ? "true" : "false");
                return;
            }
            if (v is int || v is long || v is short || v is byte || v is uint || v is ulong || v is ushort || v is sbyte)
            {
                sb.Append(Convert.ToString(v, CultureInfo.InvariantCulture));
                return;
            }
            if (v is decimal)
            {
                // Exactly as read (through double it could lose digits).
                sb.Append(((decimal)v).ToString(CultureInfo.InvariantCulture));
                return;
            }
            if (v is double || v is float)
            {
                double d = Convert.ToDouble(v, CultureInfo.InvariantCulture);
                if (double.IsNaN(d) || double.IsInfinity(d)) sb.Append("null");
                else sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
                return;
            }
            var dict = v as IDictionary<string, object>;
            if (dict != null)
            {
                if (dict.Count == 0)
                {
                    sb.Append("{}");
                    return;
                }
                sb.Append('{');
                bool first = true;
                foreach (KeyValuePair<string, object> kv in dict)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    Newline(sb, indent, depth + 1);
                    WriteString(sb, kv.Key);
                    sb.Append(indent ? ": " : ":");
                    Write(sb, kv.Value, indent, depth + 1);
                }
                Newline(sb, indent, depth);
                sb.Append('}');
                return;
            }
            var list = v as IEnumerable;
            if (list != null)
            {
                var items = new List<object>();
                foreach (object item in list) items.Add(item);
                if (items.Count == 0)
                {
                    sb.Append("[]");
                    return;
                }
                bool simple = true;
                foreach (object item in items)
                {
                    if (item is IDictionary<string, object> || (item is IEnumerable && !(item is string))) simple = false;
                }
                sb.Append('[');
                for (int i = 0; i < items.Count; i++)
                {
                    if (i > 0) sb.Append(simple && indent ? ", " : ",");
                    if (!simple) Newline(sb, indent, depth + 1);
                    Write(sb, items[i], indent, depth + 1);
                }
                if (!simple) Newline(sb, indent, depth);
                sb.Append(']');
                return;
            }
            WriteString(sb, Convert.ToString(v, CultureInfo.InvariantCulture));
        }

        static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < 0x20 || c == (char)0x2028 || c == (char)0x2029) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        // Helpers for reading parsed values.

        public static string GetString(Dictionary<string, object> d, string key, string fallback)
        {
            object v;
            if (d.TryGetValue(key, out v) && v is string) return (string)v;
            return fallback;
        }

        public static bool GetBool(Dictionary<string, object> d, string key, bool fallback)
        {
            object v;
            if (d.TryGetValue(key, out v) && v is bool) return (bool)v;
            return fallback;
        }

        public static int GetInt(Dictionary<string, object> d, string key, int fallback)
        {
            object v;
            if (!d.TryGetValue(key, out v) || v == null || v is string || v is bool) return fallback;
            try
            {
                double x = Convert.ToDouble(v, CultureInfo.InvariantCulture);
                if (double.IsNaN(x) || x > int.MaxValue || x < int.MinValue) return fallback;
                return (int)Math.Round(x);
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        public static long GetLong(Dictionary<string, object> d, string key, long fallback)
        {
            object v;
            if (!d.TryGetValue(key, out v) || v == null || v is string || v is bool) return fallback;
            try
            {
                double x = Convert.ToDouble(v, CultureInfo.InvariantCulture);
                if (double.IsNaN(x) || Math.Abs(x) > 9e18) return fallback;
                return (long)Math.Round(x);
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        public static List<string> GetStringList(Dictionary<string, object> d, string key)
        {
            var result = new List<string>();
            object v;
            if (!d.TryGetValue(key, out v)) return result;
            var items = v as IEnumerable;
            if (items == null || v is string) return result;
            foreach (object item in items)
            {
                string s = item as string;
                if (s != null && s.Trim().Length > 0) result.Add(s.Trim());
            }
            return result;
        }
    }
}
