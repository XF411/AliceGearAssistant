using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace AliceGearAssistant
{
    /// <summary>
    /// 够用的小型 JSON。对象是 Dictionary&lt;string, object&gt;，数组是 List&lt;object&gt;，
    /// 数字读出来是 double，其余是 string、bool、null。
    /// </summary>
    public static class Json
    {
        const int MaxDepth = 32;

        public static string Write(object value)
        {
            var sb = new StringBuilder();
            Write(sb, value);
            return sb.ToString();
        }

        static void Write(StringBuilder sb, object v)
        {
            switch (v)
            {
                case null: sb.Append("null"); break;
                case string s: WriteString(sb, s); break;
                case bool b: sb.Append(b ? "true" : "false"); break;
                case float f: WriteNumber(sb, f); break;
                case double d: WriteNumber(sb, d); break;
                case IDictionary map:
                    sb.Append('{');
                    var first = true;
                    foreach (DictionaryEntry e in map)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        WriteString(sb, e.Key.ToString());
                        sb.Append(':');
                        Write(sb, e.Value);
                    }
                    sb.Append('}');
                    break;
                case IEnumerable list:
                    sb.Append('[');
                    var head = true;
                    foreach (var item in list)
                    {
                        if (!head) sb.Append(',');
                        head = false;
                        Write(sb, item);
                    }
                    sb.Append(']');
                    break;
                case int _: case long _: case uint _: case short _: case byte _:
                    sb.Append(((IFormattable)v).ToString(null, CultureInfo.InvariantCulture));
                    break;
                default: throw new ArgumentException("写不成 JSON 的类型：" + v.GetType());
            }
        }

        static void WriteNumber(StringBuilder sb, double d) =>
            sb.Append(double.IsNaN(d) || double.IsInfinity(d) ? "null" : d.ToString("0.###", CultureInfo.InvariantCulture));

        static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (var c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < ' ' || char.IsSurrogate(c)) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        /// <summary>格式不对时抛 FormatException。</summary>
        public static object Parse(string text)
        {
            var i = 0;
            var v = Read(text, ref i, 0);
            Skip(text, ref i);
            if (i != text.Length) throw Bad(i);
            return v;
        }

        static FormatException Bad(int i) => new FormatException("JSON 第 " + (i + 1) + " 个字符不对");

        static void Skip(string s, ref int i)
        {
            while (i < s.Length && (s[i] == ' ' || s[i] == '\n' || s[i] == '\r' || s[i] == '\t')) i++;
        }

        static bool Take(string s, ref int i, char c)
        {
            Skip(s, ref i);
            if (i >= s.Length || s[i] != c) return false;
            i++;
            return true;
        }

        static object Read(string s, ref int i, int depth)
        {
            if (depth > MaxDepth) throw new FormatException("JSON 嵌套太深");
            Skip(s, ref i);
            if (i >= s.Length) throw Bad(i);
            switch (s[i])
            {
                case '{':
                    i++;
                    var map = new Dictionary<string, object>();
                    if (Take(s, ref i, '}')) return map;
                    do
                    {
                        Skip(s, ref i);
                        var key = ReadString(s, ref i);
                        if (!Take(s, ref i, ':')) throw Bad(i);
                        map[key] = Read(s, ref i, depth + 1);
                    } while (Take(s, ref i, ','));
                    if (!Take(s, ref i, '}')) throw Bad(i);
                    return map;
                case '[':
                    i++;
                    var list = new List<object>();
                    if (Take(s, ref i, ']')) return list;
                    do list.Add(Read(s, ref i, depth + 1)); while (Take(s, ref i, ','));
                    if (!Take(s, ref i, ']')) throw Bad(i);
                    return list;
                case '"': return ReadString(s, ref i);
                case 't': return Word(s, ref i, "true", true);
                case 'f': return Word(s, ref i, "false", false);
                case 'n': return Word(s, ref i, "null", null);
                default:
                    var start = i;
                    while (i < s.Length && "+-.0123456789eE".IndexOf(s[i]) >= 0) i++;
                    if (!double.TryParse(s.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) throw Bad(start);
                    return d;
            }
        }

        static object Word(string s, ref int i, string word, object value)
        {
            if (string.CompareOrdinal(s, i, word, 0, word.Length) != 0) throw Bad(i);
            i += word.Length;
            return value;
        }

        static string ReadString(string s, ref int i)
        {
            if (i >= s.Length || s[i] != '"') throw Bad(i);
            i++;
            var sb = new StringBuilder();
            while (i < s.Length)
            {
                var c = s[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (i >= s.Length) break;
                c = s[i++];
                switch (c)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u':
                        if (i + 4 > s.Length || !ushort.TryParse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var u)) throw Bad(i);
                        sb.Append((char)u);
                        i += 4;
                        break;
                    case '"': case '\\': case '/': sb.Append(c); break;
                    default: throw Bad(i - 1);
                }
            }
            throw Bad(i);
        }
    }
}
