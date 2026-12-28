using System;
using System.Collections.Generic;
using System.Globalization;

namespace JspAudit
{
    /// <summary>
    /// JSR-45 の SMAP（SourceDebugExtension）。生成 Java の行番号から、元の JSP・断片の行を引く。
    /// 上限の判定には使わず、原因の絞込みと対応付けの裏付けにだけ使う。
    /// </summary>
    public sealed class Smap
    {
        private struct Range
        {
            public int File;
            public int InputStart;
            public int Repeat;
            public int OutputStart;
            public int Increment;
        }

        public string OutputFile;
        public readonly SortedDictionary<int, string> Files = new SortedDictionary<int, string>();
        private readonly List<Range> ranges = new List<Range>();

        /// <summary>JSP 層を読む。JSP 層が無い、または書式が違うときは null。</summary>
        public static Smap Parse(string text)
        {
            if (string.IsNullOrEmpty(text)) { return null; }
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            if (lines.Length < 4 || lines[0] != "SMAP") { return null; }
            Smap m = new Smap();
            m.OutputFile = lines[1];
            int i = 3;
            while (i < lines.Length && lines[i] != "*S JSP") { i++; }
            if (i >= lines.Length) { return null; }
            i++;
            int file = 0;
            string section = "";
            for (; i < lines.Length; i++)
            {
                string l = lines[i];
                if (l == "*E" || l.StartsWith("*S", StringComparison.Ordinal)) { break; }
                if (l.StartsWith("*", StringComparison.Ordinal)) { section = l; continue; }
                if (l.Length == 0) { continue; }
                if (section == "*F")
                {
                    bool abs = l.StartsWith("+ ", StringComparison.Ordinal);
                    string body = abs ? l.Substring(2) : l;
                    int sp = body.IndexOf(' ');
                    int id;
                    if (sp <= 0 || !int.TryParse(body.Substring(0, sp), NumberStyles.None, CultureInfo.InvariantCulture, out id)) { return null; }
                    string name = body.Substring(sp + 1);
                    // 「+」付きは次の行に完全パスがある。先頭の / は規格に従って省かれている
                    if (abs && i + 1 < lines.Length) { name = lines[++i]; }
                    m.Files[id] = name.StartsWith("/", StringComparison.Ordinal) || name.IndexOf(':') > 0 ? name : "/" + name;
                }
                else if (section == "*L")
                {
                    Range r = new Range();
                    if (!ParseLine(l, ref file, ref r)) { return null; }
                    m.ranges.Add(r);
                }
            }
            return m;
        }

        /// <summary>
        /// Jastow は SMAP を ISO-8859-1 で class に書き込むので、日本語などのファイル名は 1 文字ずつ「?」になる。
        /// 候補の並び（この翻訳単位のファイル、次に WAR 全体）を順に見て、1 つに決まるときだけ元の名前へ戻す。
        /// </summary>
        public void Restore(params IEnumerable<string>[] candidates)
        {
            foreach (int id in new List<int>(Files.Keys)) { Files[id] = Original(Files[id], candidates) ?? Files[id]; }
        }

        /// <summary>失われた文字を含む名前の、元の名前。失われていない、または 1 つに決まらないときは null。</summary>
        public static string Original(string name, params IEnumerable<string>[] candidates)
        {
            if (name.IndexOf('?') < 0 && name.IndexOf('\uFFFD') < 0) { return null; }
            foreach (IEnumerable<string> list in candidates)
            {
                HashSet<string> hit = new HashSet<string>(StringComparer.Ordinal);
                foreach (string c in list) { if (c != null && SameButLost(name, c)) { hit.Add(c); } }
                foreach (string c in hit) { if (hit.Count == 1) { return c; } }
                if (hit.Count > 1) { return null; }
            }
            return null;
        }

        /// <summary>ASCII の部分がすべて同じで、それ以外の文字が 1 文字ずつ「?」に置き換わった名前か。</summary>
        public static bool SameButLost(string lost, string real)
        {
            int i = 0;
            for (int j = 0; j < real.Length; j++, i++)
            {
                if (i >= lost.Length) { return false; }
                if (real[j] < 0x80) { if (lost[i] != real[j]) { return false; } continue; }
                if (lost[i] != '?' && lost[i] != '\uFFFD' && lost[i] != real[j]) { return false; }
                if (char.IsHighSurrogate(real[j]) && lost[i] != real[j]) { j++; } // サロゲートペアは 2 つで 1 文字分
            }
            return i == lost.Length;
        }

        /// <summary>InputStartLine[#FileId][,Repeat]:OutputStart[,Increment]</summary>
        private static bool ParseLine(string l, ref int file, ref Range r)
        {
            int colon = l.IndexOf(':');
            if (colon <= 0) { return false; }
            string left = l.Substring(0, colon);
            string right = l.Substring(colon + 1);
            r.Repeat = 1;
            r.Increment = 1;
            int comma = left.IndexOf(',');
            if (comma >= 0)
            {
                if (!Num(left.Substring(comma + 1), out r.Repeat)) { return false; }
                left = left.Substring(0, comma);
            }
            int hash = left.IndexOf('#');
            if (hash >= 0)
            {
                if (!Num(left.Substring(hash + 1), out file)) { return false; }
                left = left.Substring(0, hash);
            }
            if (!Num(left, out r.InputStart)) { return false; }
            comma = right.IndexOf(',');
            if (comma >= 0)
            {
                if (!Num(right.Substring(comma + 1), out r.Increment)) { return false; }
                right = right.Substring(0, comma);
            }
            r.File = file;
            return Num(right, out r.OutputStart);
        }

        private static bool Num(string s, out int v)
        {
            return int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out v);
        }

        /// <summary>生成 Java の行 → 元のファイルと行。複数に一致するときは、範囲が最も狭いものを採る。</summary>
        public bool Find(int javaLine, out string file, out int line)
        {
            file = null;
            line = 0;
            int best = int.MaxValue;
            foreach (Range r in ranges)
            {
                int inc = Math.Max(1, r.Increment);
                int length = r.Repeat * inc;
                if (javaLine < r.OutputStart || javaLine >= r.OutputStart + length || length >= best) { continue; }
                string f;
                if (!Files.TryGetValue(r.File, out f)) { continue; }
                best = length;
                file = f;
                line = r.InputStart + (javaLine - r.OutputStart) / inc;
            }
            return file != null;
        }

        public const string Unmapped = "（ページの前後処理など、元の行に対応しない部分）";

        /// <summary>
        /// 生成 Java の行 → 元の位置の表。終了タグの処理のように SMAP に載らない行は、直前に対応が取れた行の続きとみなす。
        /// 最初の対応より前と最後の対応より後（ページの前処理・後処理）は、対応なしのまま残す。
        /// </summary>
        private KeyValuePair<string, int>[] Table()
        {
            int first = int.MaxValue;
            int last = 0;
            foreach (Range r in ranges)
            {
                first = Math.Min(first, r.OutputStart);
                last = Math.Max(last, r.OutputStart + r.Repeat * Math.Max(1, r.Increment) - 1);
            }
            KeyValuePair<string, int>[] t = new KeyValuePair<string, int>[last + 1];
            int[] best = new int[last + 1];
            foreach (Range r in ranges)
            {
                string f;
                if (!Files.TryGetValue(r.File, out f)) { continue; }
                int inc = Math.Max(1, r.Increment);
                int length = r.Repeat * inc;
                for (int k = 0; k < length; k++)
                {
                    int j = r.OutputStart + k;
                    // 複数の範囲が重なるときは、最も狭い範囲（より内側の要素）を採る
                    if (t[j].Key == null || length < best[j]) { t[j] = new KeyValuePair<string, int>(f, r.InputStart + k / inc); best[j] = length; }
                }
            }
            for (int j = first + 1; j <= last; j++) { if (t[j].Key == null) { t[j] = t[j - 1]; } }
            return t;
        }

        /// <summary>
        /// 1 メソッドの命令 bytes を、LineNumberTable と SMAP で元のファイル・行へ割り振る（原因の絞込み用の参考値）。
        /// 合計は必ず code_length に一致する。
        /// </summary>
        public static List<Contribution> Attribute(MethodInfo m, Smap map)
        {
            Dictionary<string, Contribution> by = new Dictionary<string, Contribution>(StringComparer.Ordinal);
            if (!m.CodeLength.HasValue || map == null || map.ranges.Count == 0) { return new List<Contribution>(); }
            KeyValuePair<string, int>[] table = map.Table();
            List<KeyValuePair<int, int>> t = new List<KeyValuePair<int, int>>(m.Lines);
            t.Sort(delegate(KeyValuePair<int, int> a, KeyValuePair<int, int> b) { return a.Key.CompareTo(b.Key); });
            long pos = 0;
            for (int i = 0; i <= t.Count; i++)
            {
                long end = i < t.Count ? t[i].Key : m.CodeLength.Value;
                if (end <= pos) { continue; }
                string file = Unmapped;
                int line = 0;
                if (i > 0)
                {
                    int java = t[i - 1].Value;
                    if (java < table.Length && table[java].Key != null) { file = table[java].Key; line = table[java].Value; }
                }
                Contribution c;
                if (!by.TryGetValue(file, out c)) { by[file] = c = new Contribution(); c.File = file; }
                c.Bytes += end - pos;
                if (line > 0)
                {
                    long old;
                    c.Lines.TryGetValue(line, out old);
                    c.Lines[line] = old + end - pos;
                }
                pos = end;
            }
            List<Contribution> r = new List<Contribution>(by.Values);
            r.Sort(delegate(Contribution a, Contribution b) { int x = b.Bytes.CompareTo(a.Bytes); return x != 0 ? x : string.CompareOrdinal(a.File, b.File); });
            return r;
        }
    }
}
