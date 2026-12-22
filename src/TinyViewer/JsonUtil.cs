using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace TinyViewer
{
    internal static class JsonUtil
    {
        internal static object Parse(string text) => SimpleJson.Parse(text);

        internal static string EscapeJson(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            var sb = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }

        private ref struct SimpleJson
        {
            private readonly string text;
            private int pos;

            private SimpleJson(string text)
            {
                this.text = text;
                pos = 0;
            }

            internal static object Parse(string text)
            {
                if (string.IsNullOrEmpty(text)) return null;
                var parser = new SimpleJson(text);
                return parser.ReadValue(0);
            }

            private void SkipWs()
            {
                while (pos < text.Length && char.IsWhiteSpace(text[pos])) pos++;
            }

            private object ReadValue(int depth)
            {
                SkipWs();
                if (pos >= text.Length) return null;
                char c = text[pos];
                if (depth >= 32 && (c == '{' || c == '[')) throw new FormatException();
                if (c == '{') return ReadObject(depth + 1);
                if (c == '[') return ReadArray(depth + 1);
                if (c == '"') return ReadString();
                if (c == 't' && Match("true")) return true;
                if (c == 'f' && Match("false")) return false;
                if (c == 'n' && Match("null")) return null;
                if (c == '-' || (c >= '0' && c <= '9')) return ReadNumber();
                return null;
            }

            private Dictionary<string, object> ReadObject(int depth)
            {
                var dict = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                pos++; // '{'
                SkipWs();
                if (pos < text.Length && text[pos] == '}') { pos++; return dict; }
                while (pos < text.Length)
                {
                    SkipWs();
                    if (pos >= text.Length || text[pos] != '"') return null;
                    string key = ReadString();
                    if (key == null) return null;
                    SkipWs();
                    if (pos >= text.Length || text[pos] != ':') return null;
                    pos++;
                    object value = ReadValue(depth);
                    dict[key] = value;
                    SkipWs();
                    if (pos < text.Length && text[pos] == ',') { pos++; continue; }
                    if (pos < text.Length && text[pos] == '}') { pos++; return dict; }
                    return null;
                }
                return null;
            }

            private List<object> ReadArray(int depth)
            {
                var list = new List<object>();
                pos++; // '['
                SkipWs();
                if (pos < text.Length && text[pos] == ']') { pos++; return list; }
                while (pos < text.Length)
                {
                    list.Add(ReadValue(depth));
                    SkipWs();
                    if (pos < text.Length && text[pos] == ',') { pos++; continue; }
                    if (pos < text.Length && text[pos] == ']') { pos++; return list; }
                    return null;
                }
                return null;
            }

            private string ReadString()
            {
                pos++; // '"'
                var sb = new StringBuilder();
                while (pos < text.Length)
                {
                    char c = text[pos++];
                    if (c == '"') return sb.ToString();
                    if (c == '\\')
                    {
                        if (pos >= text.Length) return null;
                        char esc = text[pos++];
                        switch (esc)
                        {
                            case '"': sb.Append('"'); break;
                            case '\\': sb.Append('\\'); break;
                            case '/': sb.Append('/'); break;
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case 'u':
                                if (pos + 4 > text.Length) return null;
                                if (!ushort.TryParse(text.Substring(pos, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort code))
                                    return null;
                                sb.Append((char)code);
                                pos += 4;
                                break;
                            default: return null;
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                return null;
            }

            private object ReadNumber()
            {
                int start = pos;
                if (text[pos] == '-') pos++;
                while (pos < text.Length && char.IsDigit(text[pos])) pos++;
                if (pos < text.Length && text[pos] == '.')
                {
                    pos++;
                    while (pos < text.Length && char.IsDigit(text[pos])) pos++;
                }
                if (pos < text.Length && (text[pos] == 'e' || text[pos] == 'E'))
                {
                    pos++;
                    if (pos < text.Length && (text[pos] == '+' || text[pos] == '-')) pos++;
                    while (pos < text.Length && char.IsDigit(text[pos])) pos++;
                }
                string slice = text.Substring(start, pos - start);
                return double.TryParse(slice, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : null;
            }

            private bool Match(string literal)
            {
                if (pos + literal.Length > text.Length) return false;
                for (int i = 0; i < literal.Length; i++)
                {
                    if (text[pos + i] != literal[i]) return false;
                }
                pos += literal.Length;
                return true;
            }
        }
    }
}
