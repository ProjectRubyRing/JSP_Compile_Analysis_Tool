using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace JspAudit
{
    /// <summary>外部ライブラリに頼らない小さな JSON 読み書き。オブジェクトは Dictionary、配列は List になる。</summary>
    public static class Json
    {
        public static object Parse(string text)
        {
            int i = 0;
            object v = Value(text, ref i, 0);
            White(text, ref i);
            if (i != text.Length) { throw new FormatException("JSON の後ろに余分な文字がある（位置 " + i + "）"); }
            return v;
        }

        private static void White(string s, ref int i)
        {
            while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\r' || s[i] == '\n' || s[i] == '\uFEFF')) { i++; }
        }

        private static object Value(string s, ref int i, int depth)
        {
            if (depth > 100) { throw new FormatException("JSON の入れ子が深すぎる"); }
            White(s, ref i);
            if (i >= s.Length) { throw new FormatException("JSON が途中で終わっている"); }
            char c = s[i];
            if (c == '{')
            {
                Dictionary<string, object> d = new Dictionary<string, object>(StringComparer.Ordinal);
                i++;
                White(s, ref i);
                if (i < s.Length && s[i] == '}') { i++; return d; }
                while (true)
                {
                    White(s, ref i);
                    string k = Str(s, ref i);
                    White(s, ref i);
                    Expect(s, ref i, ':');
                    d[k] = Value(s, ref i, depth + 1);
                    White(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    Expect(s, ref i, '}');
                    return d;
                }
            }
            if (c == '[')
            {
                List<object> a = new List<object>();
                i++;
                White(s, ref i);
                if (i < s.Length && s[i] == ']') { i++; return a; }
                while (true)
                {
                    a.Add(Value(s, ref i, depth + 1));
                    White(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    Expect(s, ref i, ']');
                    return a;
                }
            }
            if (c == '"') { return Str(s, ref i); }
            if (Word(s, ref i, "true")) { return true; }
            if (Word(s, ref i, "false")) { return false; }
            if (Word(s, ref i, "null")) { return null; }
            int start = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) { i++; }
            string num = s.Substring(start, i - start);
            long l;
            if (long.TryParse(num, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out l)) { return l; }
            double x;
            if (num.Length > 0 && double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out x)) { return x; }
            throw new FormatException("JSON として解釈できない文字（位置 " + start + "）");
        }

        private static bool Word(string s, ref int i, string w)
        {
            if (string.CompareOrdinal(s, i, w, 0, w.Length) != 0) { return false; }
            i += w.Length;
            return true;
        }

        private static void Expect(string s, ref int i, char c)
        {
            if (i >= s.Length || s[i] != c) { throw new FormatException("JSON: '" + c + "' が必要（位置 " + i + "）"); }
            i++;
        }

        private static string Str(string s, ref int i)
        {
            Expect(s, ref i, '"');
            StringBuilder b = new StringBuilder();
            while (true)
            {
                if (i >= s.Length) { throw new FormatException("JSON の文字列が閉じていない"); }
                char c = s[i++];
                if (c == '"') { return b.ToString(); }
                if (c != '\\') { b.Append(c); continue; }
                if (i >= s.Length) { throw new FormatException("JSON の文字列が閉じていない"); }
                c = s[i++];
                switch (c)
                {
                    case 'n': b.Append('\n'); break;
                    case 't': b.Append('\t'); break;
                    case 'r': b.Append('\r'); break;
                    case 'b': b.Append('\b'); break;
                    case 'f': b.Append('\f'); break;
                    case 'u':
                        if (i + 4 > s.Length) { throw new FormatException("JSON の \\u が不正"); }
                        b.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
                        i += 4;
                        break;
                    default: b.Append(c); break;
                }
            }
        }

        public static void Write(TextWriter w, object v) { Write(w, v, 0); }

        public static string ToText(object v)
        {
            StringWriter w = new StringWriter(CultureInfo.InvariantCulture);
            Write(w, v, 0);
            return w.ToString();
        }

        private static void Write(TextWriter w, object v, int indent)
        {
            if (v == null) { w.Write("null"); return; }
            string s = v as string;
            if (s != null) { Quote(w, s); return; }
            if (v is bool) { w.Write((bool)v ? "true" : "false"); return; }
            if (v is int || v is long || v is short || v is byte || v is uint)
            {
                w.Write(Convert.ToInt64(v, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));
                return;
            }
            if (v is double || v is float || v is decimal)
            {
                w.Write(Convert.ToDouble(v, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture));
                return;
            }
            if (v is DateTime) { Quote(w, ((DateTime)v).ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture)); return; }
            IDictionary d = v as IDictionary;
            if (d != null)
            {
                w.Write('{');
                bool first = true;
                foreach (DictionaryEntry e in d)
                {
                    if (!first) { w.Write(','); }
                    first = false;
                    Line(w, indent + 1);
                    Quote(w, Convert.ToString(e.Key, CultureInfo.InvariantCulture));
                    w.Write(": ");
                    Write(w, e.Value, indent + 1);
                }
                if (!first) { Line(w, indent); }
                w.Write('}');
                return;
            }
            IEnumerable list = v as IEnumerable;
            if (list != null)
            {
                w.Write('[');
                bool first = true;
                foreach (object o in list)
                {
                    if (!first) { w.Write(','); }
                    first = false;
                    // 数値や短い値の並びは 1 行に詰め、オブジェクトの並びだけ改行する
                    if (o is IDictionary) { Line(w, indent + 1); }
                    Write(w, o, indent + 1);
                }
                w.Write(']');
                return;
            }
            Quote(w, v.ToString());
        }

        private static void Line(TextWriter w, int indent)
        {
            w.Write("\n");
            for (int i = 0; i < indent; i++) { w.Write(' '); }
        }

        private static void Quote(TextWriter w, string s)
        {
            w.Write('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': w.Write("\\\""); break;
                    case '\\': w.Write("\\\\"); break;
                    case '\n': w.Write("\\n"); break;
                    case '\r': w.Write("\\r"); break;
                    case '\t': w.Write("\\t"); break;
                    default:
                        if (c < 0x20 || c == 0x2028 || c == 0x2029 || char.IsSurrogate(c))
                        {
                            w.Write("\\u" + ((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else { w.Write(c); }
                        break;
                }
            }
            w.Write('"');
        }

        // ---- 解析結果を型付きで取り出す補助 ----

        public static Dictionary<string, object> Obj(object v)
        {
            return v as Dictionary<string, object> ?? new Dictionary<string, object>(StringComparer.Ordinal);
        }

        public static object Get(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) ? v : null;
        }

        public static string Str(Dictionary<string, object> d, string key)
        {
            object v = Get(d, key);
            return v == null ? null : Convert.ToString(v, CultureInfo.InvariantCulture);
        }

        public static bool Bool(Dictionary<string, object> d, string key)
        {
            object v = Get(d, key);
            return v is bool && (bool)v;
        }

        public static int? Int(Dictionary<string, object> d, string key)
        {
            object v = Get(d, key);
            return v is long ? (int?)(int)(long)v : null;
        }

        public static List<object> List(Dictionary<string, object> d, string key)
        {
            return Get(d, key) as List<object> ?? new List<object>();
        }

        public static List<string> Strings(Dictionary<string, object> d, string key)
        {
            List<string> r = new List<string>();
            foreach (object o in List(d, key)) { r.Add(Convert.ToString(o, CultureInfo.InvariantCulture)); }
            return r;
        }
    }
}
