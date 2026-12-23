using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace OneDriveForceSync.Core;

/// <summary>Small dependency-free JSON reader/writer (objects → Dictionary, arrays → List, numbers → double).</summary>
public static class Json
{
    public static string Serialize(object? value)
    {
        var sb = new StringBuilder(256);
        Write(sb, value, 0);
        return sb.ToString();
    }

    static void Write(StringBuilder sb, object? value, int depth)
    {
        if (depth > 64) throw new InvalidOperationException("JSON nesting too deep");
        switch (value)
        {
            case null: sb.Append("null"); return;
            case string s: WriteString(sb, s); return;
            case bool b: sb.Append(b ? "true" : "false"); return;
            case char c: WriteString(sb, c.ToString()); return;
            case Enum e: WriteString(sb, e.ToString()); return;
            case DateTime dt: WriteString(sb, dt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)); return;
            case DateTimeOffset dto: WriteString(sb, dto.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)); return;
            case TimeSpan ts: sb.Append(ts.TotalMilliseconds.ToString("R", CultureInfo.InvariantCulture)); return;
            case double d: WriteDouble(sb, d); return;
            case float f: WriteDouble(sb, f); return;
            case decimal m: sb.Append(m.ToString(CultureInfo.InvariantCulture)); return;
            case int or long or short or byte or uint or ulong or ushort or sbyte:
                sb.Append(Convert.ToString(value, CultureInfo.InvariantCulture)); return;
            case IDictionary dict:
                sb.Append('{');
                var first = true;
                foreach (DictionaryEntry entry in dict)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    WriteString(sb, Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? "");
                    sb.Append(':');
                    Write(sb, entry.Value, depth + 1);
                }
                sb.Append('}');
                return;
            case IEnumerable list:
                sb.Append('[');
                var firstItem = true;
                foreach (var item in list)
                {
                    if (!firstItem) sb.Append(',');
                    firstItem = false;
                    Write(sb, item, depth + 1);
                }
                sb.Append(']');
                return;
            default:
                sb.Append('{');
                var firstProp = true;
                foreach (var prop in value.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (prop.GetIndexParameters().Length != 0) continue;
                    if (!firstProp) sb.Append(',');
                    firstProp = false;
                    WriteString(sb, CamelCase(prop.Name));
                    sb.Append(':');
                    Write(sb, prop.GetValue(value, null), depth + 1);
                }
                sb.Append('}');
                return;
        }
    }

    static string CamelCase(string name) =>
        name.Length == 0 || char.IsLower(name[0]) ? name : char.ToLowerInvariant(name[0]) + name.Substring(1);

    static void WriteDouble(StringBuilder sb, double d)
    {
        if (double.IsNaN(d) || double.IsInfinity(d)) { sb.Append("null"); return; }
        sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
    }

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
                    // Control chars, JS line separators and surrogates (NTFS names may hold unpaired ones) are escaped.
                    if (c < 0x20 || c == '\u2028' || c == '\u2029' || char.IsSurrogate(c)) sb.Append("\\u").Append(((int)c).ToString("x4"));
                    else sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
    }

    public static object? Parse(string text)
    {
        var p = new Parser(text);
        p.SkipWs();
        var v = p.ReadValue(0);
        p.SkipWs();
        if (!p.End) throw new FormatException("Unexpected trailing JSON content");
        return v;
    }

    sealed class Parser
    {
        readonly string _s;
        int _i;
        public Parser(string s) { _s = s; }
        public bool End => _i >= _s.Length;

        public void SkipWs()
        {
            while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++;
        }

        char Peek() => _i < _s.Length ? _s[_i] : throw new FormatException("Unexpected end of JSON");

        public object? ReadValue(int depth)
        {
            if (depth > 64) throw new FormatException("JSON nesting too deep");
            SkipWs();
            var c = Peek();
            switch (c)
            {
                case '{':
                {
                    _i++;
                    var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
                    SkipWs();
                    if (Peek() == '}') { _i++; return dict; }
                    while (true)
                    {
                        SkipWs();
                        var key = ReadString();
                        SkipWs();
                        Expect(':');
                        dict[key] = ReadValue(depth + 1);
                        SkipWs();
                        if (Peek() == ',') { _i++; continue; }
                        Expect('}');
                        return dict;
                    }
                }
                case '[':
                {
                    _i++;
                    var list = new List<object?>();
                    SkipWs();
                    if (Peek() == ']') { _i++; return list; }
                    while (true)
                    {
                        list.Add(ReadValue(depth + 1));
                        SkipWs();
                        if (Peek() == ',') { _i++; continue; }
                        Expect(']');
                        return list;
                    }
                }
                case '"': return ReadString();
                case 't': Literal("true"); return true;
                case 'f': Literal("false"); return false;
                case 'n': Literal("null"); return null;
                default: return ReadNumber();
            }
        }

        void Expect(char c)
        {
            if (Peek() != c) throw new FormatException($"Expected '{c}' at {_i}");
            _i++;
        }

        void Literal(string word)
        {
            if (string.CompareOrdinal(_s, _i, word, 0, word.Length) != 0) throw new FormatException($"Bad literal at {_i}");
            _i += word.Length;
        }

        double ReadNumber()
        {
            var start = _i;
            while (_i < _s.Length && "+-0123456789.eE".IndexOf(_s[_i]) >= 0) _i++;
            if (start == _i) throw new FormatException($"Unexpected character at {_i}");
            return double.Parse(_s.Substring(start, _i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        string ReadString()
        {
            Expect('"');
            var sb = new StringBuilder();
            while (true)
            {
                var c = Peek();
                _i++;
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                var e = Peek();
                _i++;
                switch (e)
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
                        if (_i + 4 > _s.Length) throw new FormatException("Bad unicode escape");
                        sb.Append((char)int.Parse(_s.Substring(_i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        _i += 4;
                        break;
                    default: throw new FormatException($"Bad escape at {_i}");
                }
            }
        }
    }
}

/// <summary>Typed access helpers over parsed JSON objects.</summary>
public static class JsonArgs
{
    public static string? Str(this IDictionary<string, object?>? o, string key) =>
        o != null && o.TryGetValue(key, out var v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : null;

    public static double Num(this IDictionary<string, object?>? o, string key, double fallback = 0) =>
        o != null && o.TryGetValue(key, out var v) && v is double d ? d : fallback;

    public static bool Bool(this IDictionary<string, object?>? o, string key, bool fallback = false) =>
        o != null && o.TryGetValue(key, out var v) && v is bool b ? b : fallback;

    public static IDictionary<string, object?>? Obj(this IDictionary<string, object?>? o, string key) =>
        o != null && o.TryGetValue(key, out var v) ? v as IDictionary<string, object?> : null;

    public static List<object?> List(this IDictionary<string, object?>? o, string key) =>
        o != null && o.TryGetValue(key, out var v) && v is List<object?> l ? l : new List<object?>();

    public static List<string> Strings(this IDictionary<string, object?>? o, string key)
    {
        var result = new List<string>();
        foreach (var item in o.List(key)) if (item is string s) result.Add(s);
        return result;
    }
}
