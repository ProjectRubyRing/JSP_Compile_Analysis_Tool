using System;
using System.Collections.Generic;
using System.Text;

namespace JspAudit
{
    /// <summary>
    /// 翻訳エンジンを使わずに JSP を読み、指令と標準アクションだけを拾う字句走査。
    ///
    /// JSP コメントとスクリプトレットの中は飛ばす。結果は「受動走査（推定）」として扱い、
    /// 翻訳エンジンの構文木が得られたときは必ずそちらを優先する。
    /// </summary>
    public sealed class JspScanner
    {
        /// <summary>見つけた指令・アクション 1 個。</summary>
        public sealed class Found
        {
            public string Kind;
            public string Value;
            public int Line;
        }

        public string Bom;
        public string DeclaredEncoding;
        public string UsedEncoding;
        public bool IsXml;
        public readonly List<Found> Items = new List<Found>();

        private string text;
        private int line;
        private int counted;

        public static JspScanner Scan(byte[] bytes, string fallbackEncoding, bool xml)
        {
            JspScanner s = new JspScanner();
            s.IsXml = xml;
            int skip;
            Encoding enc = DetectBom(bytes, out s.Bom, out skip);
            if (enc == null)
            {
                // 指令は ASCII だけで書かれるので、ISO-8859-1 で読めば宣言は必ず拾える
                string head = Encoding.GetEncoding(28591).GetString(bytes, 0, Math.Min(bytes.Length, 65536));
                s.DeclaredEncoding = FindDeclared(head, xml);
                enc = Resolve(s.DeclaredEncoding) ?? Resolve(fallbackEncoding) ?? Encoding.GetEncoding(xml ? 65001 : 28591);
            }
            else
            {
                s.DeclaredEncoding = FindDeclared(enc.GetString(bytes, skip, Math.Min(bytes.Length - skip, 65536)), xml);
            }
            s.UsedEncoding = enc.WebName;
            s.text = enc.GetString(bytes, skip, bytes.Length - skip);
            s.Run();
            s.text = null;
            return s;
        }

        public static Encoding DetectBom(byte[] b, out string name, out int length)
        {
            name = null;
            length = 0;
            if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) { name = "UTF-8"; length = 3; return new UTF8Encoding(false); }
            if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) { name = "UTF-16LE"; length = 2; return Encoding.Unicode; }
            if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) { name = "UTF-16BE"; length = 2; return Encoding.BigEndianUnicode; }
            return null;
        }

        private static Encoding Resolve(string name)
        {
            if (string.IsNullOrEmpty(name)) { return null; }
            string n = name.Trim();
            // Java 名と .NET 名が違うもの
            if (string.Equals(n, "Windows-31J", StringComparison.OrdinalIgnoreCase) || string.Equals(n, "MS932", StringComparison.OrdinalIgnoreCase)) { return Encoding.GetEncoding(932); }
            try { return Encoding.GetEncoding(n); }
            catch (ArgumentException) { return null; }
        }

        private static string FindDeclared(string head, bool xml)
        {
            if (xml)
            {
                int p = head.IndexOf("<?xml", StringComparison.Ordinal);
                if (p >= 0)
                {
                    int e = head.IndexOf("?>", p, StringComparison.Ordinal);
                    if (e > 0)
                    {
                        string v = Attribute(head.Substring(p, e - p), "encoding");
                        if (v != null) { return v; }
                    }
                }
            }
            int at = 0;
            string fromContentType = null;
            while (true)
            {
                int a = head.IndexOf("<%@", at, StringComparison.Ordinal);
                int b = head.IndexOf("<jsp:directive.", at, StringComparison.Ordinal);
                if (a < 0 && b < 0) { return fromContentType; }
                int start = a < 0 ? b : (b < 0 ? a : Math.Min(a, b));
                int end = head.IndexOf(start == a ? "%>" : ">", start, StringComparison.Ordinal);
                if (end < 0) { return fromContentType; }
                string d = head.Substring(start, end - start);
                string pe = Attribute(d, "pageEncoding");
                if (pe != null) { return pe; }
                string ct = Attribute(d, "contentType");
                if (ct != null && fromContentType == null)
                {
                    int cs = ct.IndexOf("charset=", StringComparison.OrdinalIgnoreCase);
                    if (cs >= 0) { fromContentType = ct.Substring(cs + 8).Trim(' ', '"', '\'', ';'); }
                }
                at = end;
            }
        }

        /// <summary>タグの文字列から属性値を取り出す。名前の直前が空白で、= と引用符が続くものだけを見る。</summary>
        public static string Attribute(string tag, string name)
        {
            int at = 0;
            while (true)
            {
                int p = tag.IndexOf(name, at, StringComparison.Ordinal);
                if (p < 0) { return null; }
                at = p + name.Length;
                if (p == 0 || !char.IsWhiteSpace(tag[p - 1])) { continue; }
                int q = at;
                while (q < tag.Length && char.IsWhiteSpace(tag[q])) { q++; }
                if (q >= tag.Length || tag[q] != '=') { continue; }
                q++;
                while (q < tag.Length && char.IsWhiteSpace(tag[q])) { q++; }
                if (q >= tag.Length || (tag[q] != '"' && tag[q] != '\'')) { continue; }
                int e = tag.IndexOf(tag[q], q + 1);
                return e < 0 ? null : tag.Substring(q + 1, e - q - 1);
            }
        }

        private int LineAt(int pos)
        {
            for (; counted < pos; counted++) { if (text[counted] == '\n') { line++; } }
            return line;
        }

        private void Run()
        {
            line = 1;
            counted = 0;
            int i = 0;
            while (i < text.Length)
            {
                int p = text.IndexOf('<', i);
                if (p < 0) { return; }
                if (At(p, "<%--")) { i = After(p + 4, "--%>"); continue; }
                if (IsXml && At(p, "<!--")) { i = After(p + 4, "-->"); continue; }
                if (IsXml && At(p, "<![CDATA[")) { i = After(p + 9, "]]>"); continue; }
                if (At(p, "<%@"))
                {
                    int e = text.IndexOf("%>", p, StringComparison.Ordinal);
                    if (e < 0) { return; }
                    Directive(text.Substring(p + 3, e - p - 3), p);
                    i = e + 2;
                    continue;
                }
                if (At(p, "<%")) { i = After(p + 2, "%>"); continue; }
                if (At(p, "<jsp:"))
                {
                    int e = TagEnd(p);
                    Action(text.Substring(p, e - p), p);
                    i = e;
                    continue;
                }
                i = p + 1;
            }
        }

        private bool At(int p, string s) { return string.CompareOrdinal(text, p, s, 0, s.Length) == 0; }

        private int After(int from, string end)
        {
            int e = text.IndexOf(end, from, StringComparison.Ordinal);
            return e < 0 ? text.Length : e + end.Length;
        }

        /// <summary>引用符の中の「&gt;」を無視してタグの終わりを探す。</summary>
        private int TagEnd(int p)
        {
            char quote = '\0';
            for (int i = p; i < text.Length; i++)
            {
                char c = text[i];
                if (quote != '\0') { if (c == quote) { quote = '\0'; } }
                else if (c == '"' || c == '\'') { quote = c; }
                else if (c == '>') { return i + 1; }
            }
            return text.Length;
        }

        private void Directive(string body, int pos)
        {
            string b = body.TrimStart();
            if (b.StartsWith("include", StringComparison.Ordinal)) { Add(IncludeRel.Static, Attribute(b, "file"), pos); }
            else if (b.StartsWith("taglib", StringComparison.Ordinal)) { Add("tagdir", Attribute(b, "tagdir"), pos); }
        }

        private void Action(string tag, int pos)
        {
            if (tag.StartsWith("<jsp:directive.include", StringComparison.Ordinal)) { Add(IncludeRel.Static, Attribute(tag, "file"), pos); }
            else if (tag.StartsWith("<jsp:include", StringComparison.Ordinal)) { Add(IncludeRel.Dynamic, Attribute(tag, "page"), pos); }
            else if (tag.StartsWith("<jsp:forward", StringComparison.Ordinal)) { Add(IncludeRel.Forward, Attribute(tag, "page"), pos); }
        }

        private void Add(string kind, string value, int pos)
        {
            if (value == null) { return; }
            Found f = new Found();
            f.Kind = kind;
            f.Value = value;
            f.Line = LineAt(pos);
            Items.Add(f);
        }

        /// <summary>「.」「..」を解決する。アプリケーションの外を指すときは null。</summary>
        public static string Normalize(string path)
        {
            List<string> parts = new List<string>();
            foreach (string s in path.Replace('\\', '/').Split('/'))
            {
                if (s.Length == 0 || s == ".") { continue; }
                if (s == "..")
                {
                    if (parts.Count == 0) { return null; }
                    parts.RemoveAt(parts.Count - 1);
                }
                else { parts.Add(s); }
            }
            return "/" + string.Join("/", parts.ToArray());
        }

        public static string Resolve(string baseFile, string spec)
        {
            if (spec.StartsWith("/", StringComparison.Ordinal)) { return Normalize(spec); }
            return Normalize(baseFile.Substring(0, baseFile.LastIndexOf('/') + 1) + spec);
        }

        public static bool IsRuntimeExpression(string spec)
        {
            return spec.IndexOf("${", StringComparison.Ordinal) >= 0 || spec.IndexOf("#{", StringComparison.Ordinal) >= 0
                || spec.IndexOf("<%", StringComparison.Ordinal) >= 0 || spec.StartsWith("%=", StringComparison.Ordinal);
        }
    }
}
