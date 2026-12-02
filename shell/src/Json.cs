using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace GamePet
{
    /// <summary>
    /// The smallest JSON reader/writer that covers the bridge messages.
    /// Objects become Dictionary&lt;string, object&gt;, arrays List&lt;object&gt;,
    /// numbers double, and null is the null reference.
    /// </summary>
    internal static class Json
    {
        public static object Parse(string text)
        {
            if (text == null) return null;
            int index = 0;
            object value = ParseValue(text, ref index);
            SkipWhitespace(text, ref index);
            return value;
        }

        public static object TryParse(string text)
        {
            try
            {
                return Parse(text);
            }
            catch
            {
                return null;
            }
        }

        private static void SkipWhitespace(string text, ref int index)
        {
            while (index < text.Length)
            {
                char c = text[index];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n') index++;
                else break;
            }
        }

        private static object ParseValue(string text, ref int index)
        {
            SkipWhitespace(text, ref index);
            if (index >= text.Length) throw new FormatException("unexpected end of JSON");
            char c = text[index];
            if (c == '{') return ParseObject(text, ref index);
            if (c == '[') return ParseArray(text, ref index);
            if (c == '"') return ParseString(text, ref index);
            if (c == 't') { Expect(text, ref index, "true"); return true; }
            if (c == 'f') { Expect(text, ref index, "false"); return false; }
            if (c == 'n') { Expect(text, ref index, "null"); return null; }
            return ParseNumber(text, ref index);
        }

        private static void Expect(string text, ref int index, string literal)
        {
            if (index + literal.Length > text.Length) throw new FormatException("truncated literal");
            if (string.CompareOrdinal(text, index, literal, 0, literal.Length) != 0) throw new FormatException("bad literal");
            index += literal.Length;
        }

        private static Dictionary<string, object> ParseObject(string text, ref int index)
        {
            Dictionary<string, object> result = new Dictionary<string, object>(StringComparer.Ordinal);
            index++; // {
            SkipWhitespace(text, ref index);
            if (index < text.Length && text[index] == '}')
            {
                index++;
                return result;
            }
            while (true)
            {
                SkipWhitespace(text, ref index);
                string key = ParseString(text, ref index);
                SkipWhitespace(text, ref index);
                if (index >= text.Length || text[index] != ':') throw new FormatException("expected ':'");
                index++;
                object value = ParseValue(text, ref index);
                result[key] = value;
                SkipWhitespace(text, ref index);
                if (index >= text.Length) throw new FormatException("unterminated object");
                if (text[index] == ',') { index++; continue; }
                if (text[index] == '}') { index++; return result; }
                throw new FormatException("expected ',' or '}'");
            }
        }

        private static List<object> ParseArray(string text, ref int index)
        {
            List<object> result = new List<object>();
            index++; // [
            SkipWhitespace(text, ref index);
            if (index < text.Length && text[index] == ']')
            {
                index++;
                return result;
            }
            while (true)
            {
                object value = ParseValue(text, ref index);
                result.Add(value);
                SkipWhitespace(text, ref index);
                if (index >= text.Length) throw new FormatException("unterminated array");
                if (text[index] == ',') { index++; continue; }
                if (text[index] == ']') { index++; return result; }
                throw new FormatException("expected ',' or ']'");
            }
        }

        private static string ParseString(string text, ref int index)
        {
            if (index >= text.Length || text[index] != '"') throw new FormatException("expected a string");
            index++;
            StringBuilder builder = new StringBuilder();
            while (true)
            {
                if (index >= text.Length) throw new FormatException("unterminated string");
                char c = text[index++];
                if (c == '"') return builder.ToString();
                if (c != '\\')
                {
                    builder.Append(c);
                    continue;
                }
                if (index >= text.Length) throw new FormatException("unterminated escape");
                char escape = text[index++];
                switch (escape)
                {
                    case '"': builder.Append('"'); break;
                    case '\\': builder.Append('\\'); break;
                    case '/': builder.Append('/'); break;
                    case 'b': builder.Append('\b'); break;
                    case 'f': builder.Append('\f'); break;
                    case 'n': builder.Append('\n'); break;
                    case 'r': builder.Append('\r'); break;
                    case 't': builder.Append('\t'); break;
                    case 'u':
                        if (index + 4 > text.Length) throw new FormatException("truncated \\u escape");
                        builder.Append((char)int.Parse(text.Substring(index, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        index += 4;
                        break;
                    default: throw new FormatException("unknown escape");
                }
            }
        }

        private static double ParseNumber(string text, ref int index)
        {
            int start = index;
            while (index < text.Length)
            {
                char c = text[index];
                if ((c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E') index++;
                else break;
            }
            if (index == start) throw new FormatException("expected a number");
            return double.Parse(text.Substring(start, index - start), CultureInfo.InvariantCulture);
        }

        public static string Quote(string value)        {
            if (value == null) return "null";
            StringBuilder builder = new StringBuilder(value.Length + 16);
            builder.Append('"');
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                switch (c)
                {
                    case '"': builder.Append("\\\""); break;
                    case '\\': builder.Append("\\\\"); break;
                    case '\b': builder.Append("\\b"); break;
                    case '\f': builder.Append("\\f"); break;
                    case '\n': builder.Append("\\n"); break;
                    case '\r': builder.Append("\\r"); break;
                    case '\t': builder.Append("\\t"); break;
                    default:
                        if (c < ' ' || c == '\u2028' || c == '\u2029')
                        {
                            builder.Append("\\u");
                            builder.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else builder.Append(c);
                        break;
                }
            }
            builder.Append('"');
            return builder.ToString();
        }

        /// <summary>Re-serialize a parsed value (used to forward the chat history verbatim).</summary>
        public static string Serialize(object value)
        {
            if (value == null) return "null";
            string text = value as string;
            if (text != null) return Quote(text);
            if (value is bool) return ((bool)value) ? "true" : "false";
            if (value is double) return ((double)value).ToString("R", CultureInfo.InvariantCulture);
            Dictionary<string, object> map = value as Dictionary<string, object>;
            if (map != null)
            {
                StringBuilder builder = new StringBuilder();
                builder.Append('{');
                bool first = true;
                foreach (KeyValuePair<string, object> pair in map)
                {
                    if (!first) builder.Append(',');
                    first = false;
                    builder.Append(Quote(pair.Key)).Append(':').Append(Serialize(pair.Value));
                }
                builder.Append('}');
                return builder.ToString();
            }
            List<object> list = value as List<object>;
            if (list != null)
            {
                StringBuilder builder = new StringBuilder();
                builder.Append('[');
                for (int i = 0; i < list.Count; i++)
                {
                    if (i > 0) builder.Append(',');
                    builder.Append(Serialize(list[i]));
                }
                builder.Append(']');
                return builder.ToString();
            }
            return Quote(value.ToString());
        }

        public static Dictionary<string, object> AsObject(object value)
        {
            return value as Dictionary<string, object>;
        }

        public static List<object> AsArray(object value)
        {
            return value as List<object>;
        }

        public static object Get(object container, string key)
        {
            Dictionary<string, object> map = container as Dictionary<string, object>;
            if (map == null) return null;
            object found;
            return map.TryGetValue(key, out found) ? found : null;
        }

        public static string GetString(object container, string key, string fallback)
        {
            object value = Get(container, key);
            string text = value as string;
            return text == null ? fallback : text;
        }

        public static double GetNumber(object container, string key, double fallback)
        {
            object value = Get(container, key);
            if (value is double) return (double)value;
            return fallback;
        }

        public static int GetInt(object container, string key, int fallback)
        {
            object value = Get(container, key);
            if (value is double) return (int)Math.Round((double)value);
            return fallback;
        }

        public static bool GetBool(object container, string key, bool fallback)
        {
            object value = Get(container, key);
            if (value is bool) return (bool)value;
            return fallback;
        }
    }
}
