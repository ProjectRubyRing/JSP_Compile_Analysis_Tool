using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace JspAudit
{
    /// <summary>Jastow の JspUtil と同じ規則で、JSP のパスから生成クラス名を作る（対応付けの照合用）。</summary>
    public static class JspNames
    {
        private static readonly HashSet<string> Keywords = new HashSet<string>(StringComparer.Ordinal)
        {
            "abstract", "assert", "boolean", "break", "byte", "case", "catch", "char", "class", "const", "continue", "default", "do", "double",
            "else", "enum", "extends", "final", "finally", "float", "for", "goto", "if", "implements", "import", "instanceof", "int", "interface",
            "long", "native", "new", "package", "private", "protected", "public", "return", "short", "static", "strictfp", "super", "switch",
            "synchronized", "this", "throw", "throws", "transient", "try", "void", "volatile", "while"
        };

        private static bool Start(char c)
        {
            switch (char.GetUnicodeCategory(c))
            {
                case UnicodeCategory.UppercaseLetter:
                case UnicodeCategory.LowercaseLetter:
                case UnicodeCategory.TitlecaseLetter:
                case UnicodeCategory.ModifierLetter:
                case UnicodeCategory.OtherLetter:
                case UnicodeCategory.LetterNumber:
                case UnicodeCategory.CurrencySymbol:
                case UnicodeCategory.ConnectorPunctuation: return true;
                default: return false;
            }
        }

        private static bool Part(char c)
        {
            if (Start(c)) { return true; }
            switch (char.GetUnicodeCategory(c))
            {
                case UnicodeCategory.DecimalDigitNumber:
                case UnicodeCategory.NonSpacingMark:
                case UnicodeCategory.SpacingCombiningMark:
                case UnicodeCategory.Format: return true;
                default: return c <= 8 || (c >= 0x0E && c <= 0x1B) || (c >= 0x7F && c <= 0x9F);
            }
        }

        public static string Identifier(string s)
        {
            StringBuilder b = new StringBuilder();
            if (!Start(s[0])) { b.Append('_'); }
            foreach (char c in s)
            {
                if (c == '.') { b.Append('_'); }
                else if (Part(c) && c != '_') { b.Append(c); }
                else { b.Append('_').Append(((int)c).ToString("x4", CultureInfo.InvariantCulture)); }
            }
            string r = b.ToString();
            return Keywords.Contains(r) ? r + "_" : r;
        }

        /// <summary>「/view/a.jsp」→「org.apache.jsp.view.a_jsp」。</summary>
        public static string ClassOf(string webPath)
        {
            string[] p = webPath.Trim('/').Split('/');
            StringBuilder b = new StringBuilder("org.apache.jsp");
            foreach (string s in p) { if (s.Length > 0) { b.Append('.').Append(Identifier(s)); } }
            return b.ToString();
        }
    }

    /// <summary>利用者が指定した既存の生成物 1 組。</summary>
    public sealed class ExistingInput
    {
        /// <summary>「old」「new」「any」「war」。</summary>
        public string Side;
        public string Classes;
        public string MapCsv;
        public string Log;
        public string Provenance;
        public string Expected;

        public bool IsEmpty { get { return string.IsNullOrEmpty(Classes) && string.IsNullOrEmpty(Log); } }
    }

    /// <summary>
    /// 既存の .class・対応表・コンパイルログを取り込む。
    /// 対象 WAR・製品版・実行世代が出所ファイルで確認できたものだけを、該当版の結果として比較に使う。
    /// </summary>
    public sealed class ExistingReader
    {
        private sealed class Raw
        {
            public string Name;
            public string Full;
            public byte[] Bytes;
            public ClassRecord Record;
        }

        private readonly AuditRun run;
        private readonly ExistingInput input;
        private readonly Lane lane;
        private readonly Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.Ordinal);
        private Dictionary<string, List<SourceItem>> byClass;

        public ExistingReader(AuditRun run, ExistingInput input, Lane lane)
        {
            this.run = run;
            this.input = input;
            this.lane = lane;
        }

        public const string ProvenanceFile = "provenance.txt";

        /// <summary>出所ファイルを検査し、該当版の結果として扱ってよいかを決める。</summary>
        public static bool Verify(ExistingInput input, string warSha256, Lane lane)
        {
            string file = input.Provenance;
            if (string.IsNullOrEmpty(file) && !string.IsNullOrEmpty(input.Classes) && Directory.Exists(input.Classes) && File.Exists(Path.Combine(input.Classes, ProvenanceFile)))
            {
                file = Path.Combine(input.Classes, ProvenanceFile);
            }
            if (string.IsNullOrEmpty(file)) { lane.Warnings.Add("出所ファイル（" + ProvenanceFile + "）がないため、対象 WAR・製品版・実行世代を確認できない"); return false; }
            if (!File.Exists(file)) { lane.Warnings.Add("出所ファイルが見つからない: " + file); return false; }
            Dictionary<string, string> p = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string l in File.ReadAllLines(file, Encoding.UTF8))
            {
                int eq = l.IndexOf('=');
                if (eq > 0 && !l.StartsWith("#", StringComparison.Ordinal)) { p[l.Substring(0, eq).Trim()] = l.Substring(eq + 1).Trim(); }
            }
            string war, version, generation;
            p.TryGetValue("war.sha256", out war);
            p.TryGetValue("product.version", out version);
            p.TryGetValue("generation", out generation);
            lane.Evidence.Add("出所ファイル: " + file);
            bool ok = true;
            if (string.IsNullOrEmpty(war)) { lane.Warnings.Add("出所ファイルに war.sha256 がない"); ok = false; }
            else if (!string.Equals(war, warSha256, StringComparison.OrdinalIgnoreCase)) { lane.Warnings.Add("別の WAR から作られた生成物（war.sha256 が一致しない: " + war + "）"); ok = false; }
            else { lane.Evidence.Add("対象 WAR の SHA-256 が一致"); }
            string v = EapInfo.Normalize(version);
            if (v == null) { lane.Warnings.Add("出所ファイルに product.version がない"); ok = false; }
            else if (input.Expected != null && !EapInfo.SameUpdate(v, input.Expected)) { lane.Warnings.Add("製品版が指定欄と違う（出所 " + version + " / 欄 " + input.Expected + "）"); ok = false; }
            else { lane.Evidence.Add("製品版: " + version); }
            if (string.IsNullOrEmpty(generation)) { lane.Warnings.Add("出所ファイルに generation（実行世代）がない"); ok = false; }
            else { lane.Evidence.Add("実行世代: " + generation); }
            return ok;
        }

        public void Execute()
        {
            lane.Started = DateTime.Now;
            lane.Stage = "既存ファイルそのまま（SMAP やエージェント加工の有無は由来による）";
            BuildNames();
            ReadMap();
            List<Raw> raws = new List<Raw>();
            if (input.Side == "war")
            {
                foreach (PrecompiledClass c in run.War.Precompiled) { raws.Add(NewRaw(c.EntryPath, c.Container + "!/" + c.EntryPath, c.Bytes)); }
            }
            else if (!string.IsNullOrEmpty(input.Classes)) { Collect(raws); }
            Group(raws);
            if (!string.IsNullOrEmpty(input.Log)) { ReadLog(); }
            lane.Status = "完了";
            lane.Elapsed = DateTime.Now - lane.Started.Value;
        }

        private static Raw NewRaw(string name, string full, byte[] bytes)
        {
            Raw r = new Raw();
            r.Name = name;
            r.Full = full;
            r.Bytes = bytes;
            return r;
        }

        private void BuildNames()
        {
            byClass = new Dictionary<string, List<SourceItem>>(StringComparer.Ordinal);
            foreach (SourceItem s in run.War.Items)
            {
                if (s.WebPath == null || s.IsTag || s.HiddenBy != null) { continue; }
                string n = JspNames.ClassOf(s.WebPath);
                List<SourceItem> l;
                if (!byClass.TryGetValue(n, out l)) { byClass[n] = l = new List<SourceItem>(); }
                l.Add(s);
            }
        }

        private void Problem(string target, string category, string message)
        {
            Diagnostic d = new Diagnostic();
            d.LaneId = lane.Id;
            d.UnitKey = target;
            d.Phase = "既存生成物の取込";
            d.Category = category;
            d.Message = message;
            d.Advice = Classifier.Advice(category);
            run.AddProblem(d);
        }

        /// <summary>対応表: 1 行 1 組の CSV（class,jsp）。見出し行と # 行は読み飛ばす。</summary>
        private void ReadMap()
        {
            if (string.IsNullOrEmpty(input.MapCsv)) { return; }
            foreach (string l in File.ReadAllLines(input.MapCsv, Encoding.UTF8))
            {
                string[] p = l.Trim().Split(',');
                if (p.Length < 2 || p[0].StartsWith("#", StringComparison.Ordinal) || string.Equals(p[0].Trim('"', ' '), "class", StringComparison.OrdinalIgnoreCase)) { continue; }
                string c = p[0].Trim('"', ' ').Replace('/', '.');
                if (c.EndsWith(".class", StringComparison.Ordinal)) { c = c.Substring(0, c.Length - 6); }
                string j = p[1].Trim('"', ' ');
                map[c] = j.StartsWith("/", StringComparison.Ordinal) ? j : "/" + j;
            }
            lane.Evidence.Add("対応表: " + input.MapCsv + "（" + map.Count + " 件）");
        }

        private void Collect(List<Raw> raws)
        {
            if (Directory.Exists(input.Classes))
            {
                string root = Path.GetFullPath(input.Classes).TrimEnd('\\');
                foreach (string f in Directory.GetFiles(root, "*.class", SearchOption.AllDirectories))
                {
                    run.CheckCancelled();
                    try { raws.Add(NewRaw(f.Substring(root.Length + 1).Replace('\\', '/'), f, File.ReadAllBytes(f))); }
                    catch (IOException e) { Problem(f, Classifier.Environment, "読み取れない: " + e.Message); }
                }
            }
            else if (File.Exists(input.Classes))
            {
                using (Archive a = new Archive(input.Classes, new ArchiveLimits()))
                {
                    foreach (ArchiveEntry e in a.Entries)
                    {
                        if (e.IsDirectory || e.Rejected != null || !e.Path.EndsWith(".class", StringComparison.Ordinal)) { continue; }
                        run.CheckCancelled();
                        try { raws.Add(NewRaw(e.Path, input.Classes + "!/" + e.Path, a.ReadAll(e))); }
                        catch (InvalidDataException x) { Problem(e.Path, Classifier.Other, "読み取れない: " + x.Message); }
                    }
                }
            }
            else { Problem(input.Classes, Classifier.Environment, "指定した class の場所が見つからない"); }
        }

        private void Group(List<Raw> raws)
        {
            raws.Sort(delegate(Raw a, Raw b) { return string.CompareOrdinal(a.Name, b.Name); });
            Dictionary<string, List<Raw>> groups = new Dictionary<string, List<Raw>>(StringComparer.Ordinal);
            Dictionary<string, Raw> names = new Dictionary<string, Raw>(StringComparer.Ordinal);
            foreach (Raw r in raws)
            {
                r.Record = ClassReader.Read(r.Bytes, r.Full, lane.Id, null, lane.Stage);
                if (!r.Record.Parsed) { r.Record.Name = Strip(r.Name); }
                Raw first;
                if (names.TryGetValue(r.Record.Name, out first))
                {
                    // 二重に数えない。中身が違えば、別の世代が混ざっている
                    bool same = first.Record.Sha256 == r.Record.Sha256;
                    Problem(r.Record.Name, Classifier.Unknown, "同じ名前の class が 2 か所にある（" + (same ? "内容は同じ" : "内容が異なる。別の世代が混ざっている可能性") + "）。" + first.Full + " を採用し、" + r.Full + " は使わない");
                    r.Record = null;
                    continue;
                }
                names[r.Record.Name] = r;
            }
            foreach (Raw r in raws)
            {
                if (r.Record == null) { continue; }
                // 「$」より前の名前のクラスが実在するときだけ、その内部クラスとみなす
                string owner = r.Record.Name;
                for (int i = owner.LastIndexOf('$'); i > 0; i = owner.LastIndexOf('$', i - 1)) { if (names.ContainsKey(owner.Substring(0, i))) { owner = owner.Substring(0, i); } }
                List<Raw> l;
                if (!groups.TryGetValue(owner, out l)) { groups[owner] = l = new List<Raw>(); }
                l.Add(r);
            }
            foreach (KeyValuePair<string, List<Raw>> g in groups) { AddUnit(g.Key, g.Value); }
        }

        private static string Strip(string name)
        {
            return name.Substring(0, name.Length - 6).Replace('/', '.');
        }

        private void AddUnit(string owner, List<Raw> list)
        {
            Raw main = list.Find(delegate(Raw r) { return r.Record.Name == owner; }) ?? list[0];
            string basis;
            string candidates;
            SourceItem s = Resolve(owner, main.Record, out basis, out candidates);
            bool looksJsp = main.Record.Parsed && (main.Record.File.SuperClass == "org/apache/jasper/runtime/HttpJspBase" || main.Record.File.Interfaces.Contains("org/apache/jasper/runtime/JspSourceDependent"));
            if (s == null && candidates == null && main.Record.Parsed && !looksJsp) { return; } // JSP とは無関係な通常の class
            string key = s != null ? s.Key : "（対応不明）" + owner;
            UnitResult u = lane.Find(key);
            if (u != null)
            {
                Problem(key, Classifier.Unknown, "同じ JSP に複数の class が対応する。先に見つけた " + u.Fqcn + " を採用し、" + owner + " は使わない");
                return;
            }
            u = new UnitResult();
            u.LaneId = lane.Id;
            u.Key = key;
            u.Source = s;
            u.IsTag = s != null ? s.IsTag : owner.EndsWith("_tag", StringComparison.Ordinal);
            u.Fqcn = owner;
            foreach (Raw r in list)
            {
                r.Record.UnitKey = key;
                r.Record.Basis = basis;
                r.Record.Role = ClassReader.RoleOf(Simple(r.Record.Name), Simple(owner), u.IsTag);
                if (r == main) { u.MainClass = r.Record; }
                u.Classes.Add(r.Record);
            }
            ClassReader.Summarize(u, run.Options.Thresholds, run.War);
            if (s == null)
            {
                u.Detail = "JSP との対応を確定できない" + (candidates == null ? "" : "。候補: " + candidates);
                Problem(owner, Classifier.Unknown, u.Detail);
            }
            else if (main.Record.File != null && main.Record.File.SourceDebugExtension != null) { AddIncludes(u, main.Record.File); }
            lane.Units[key] = u;
        }

        /// <summary>タグの class 名は、ファイル名を識別子に直したもので終わる（box.tag → webbox_tag、panel.tag → panel_tag）。</summary>
        private static bool IsClassOfTag(string owner, SourceItem tag)
        {
            return owner.StartsWith("org.apache.jsp.tag.", StringComparison.Ordinal) && owner.EndsWith(JspNames.Identifier(tag.EntryPath.Substring(tag.EntryPath.LastIndexOf('/') + 1)), StringComparison.Ordinal);
        }

        private static string Simple(string name) { return name.Substring(name.LastIndexOf('.') + 1); }

        /// <summary>SMAP の取込元一覧から、静的取込の親子関係を補う。</summary>
        private void AddIncludes(UnitResult u, ClassFile f)
        {
            Smap m = Smap.Parse(f.SourceDebugExtension);
            if (m == null) { return; }
            ClassReader.RestoreNames(m, u, run.War);
            foreach (string file in m.Files.Values)
            {
                if (file == u.Key || (u.Source != null && file == "/" + u.Source.EntryPath)) { continue; }
                IncludeRel r = new IncludeRel();
                r.Kind = IncludeRel.Static;
                r.Unit = u.Key;
                r.LaneId = lane.Id;
                r.Parent = u.Key;
                r.Child = file;
                r.Spec = file;
                r.Resolution = run.War.FindWeb(file) != null ? "解決済み" : "解決不能（WAR 内に無い）";
                r.Basis = "既存 class の SMAP";
                r.Note = "取込の段数と行番号は SMAP からは分からない";
                foreach (Contribution c in u.Contributions) { if (c.File == file) { r.Bytes = c.Bytes; } }
                u.Includes.Add(r);
            }
        }

        private SourceItem Resolve(string owner, ClassRecord c, out string basis, out string candidates)
        {
            candidates = null;
            string path;
            if (map.TryGetValue(owner, out path))
            {
                SourceItem s = run.War.FindAny(path);
                if (s != null) { basis = "対応表"; return s; }
                Problem(owner, Classifier.Unknown, "対応表の JSP が WAR 内に無い: " + path);
            }
            foreach (KeyValuePair<string, string> sv in run.War.Web.ServletClasses)
            {
                List<string> urls;
                if (sv.Value != owner || !run.War.Web.Mappings.TryGetValue(sv.Key, out urls)) { continue; }
                foreach (string url in urls)
                {
                    SourceItem s = run.War.FindWeb(url);
                    if (s != null) { basis = "web.xml の servlet-class と url-pattern"; return s; }
                }
            }
            List<SourceItem> byName;
            byClass.TryGetValue(owner, out byName);
            Smap m = c.Parsed ? Smap.Parse(c.File.SourceDebugExtension) : null;
            if (m != null)
            {
                foreach (string raw in m.Files.Values)
                {
                    string real = Smap.Original(raw, byName == null ? new List<string>() : byName.ConvertAll(delegate(SourceItem x) { return x.WebPath; }), run.War.WebPaths());
                    string lost = real == null ? "" : "（日本語などは ? で記録されるので、文字数と残りの文字で照合）";
                    string file = real ?? raw;
                    SourceItem s = run.War.FindWeb(file);
                    if (s != null && byName != null && byName.Contains(s)) { basis = "SMAP の JSP パスとクラス命名規則の両方に一致" + lost; return s; }
                    if (s != null && s.IsTag && IsClassOfTag(owner, s)) { basis = "SMAP のタグファイルのパスとクラス名に一致" + lost; return s; }
                    // JAR の中のタグファイルは、SMAP に JAR の中のパスしか残らない
                    List<SourceItem> tags = run.War.Items.FindAll(delegate(SourceItem x)
                    {
                        return x.IsTag && x.Container != "WAR" && ("/" + x.EntryPath == raw || Smap.SameButLost(raw, "/" + x.EntryPath)) && IsClassOfTag(owner, x);
                    });
                    if (tags.Count == 1) { basis = "SMAP の JAR 内パスとクラス名に一致（該当するタグファイルは 1 つだけ）"; return tags[0]; }
                    if (tags.Count > 1) { candidates = string.Join(", ", tags.ConvertAll(delegate(SourceItem x) { return x.Key; }).ToArray()) + "（同じパスのタグファイルが複数の JAR にある。対応表で指定する）"; }
                }
            }
            if (candidates != null) { basis = "対応不明"; return null; }
            basis = "対応不明";
            if (byName != null)
            {
                List<string> names = new List<string>();
                foreach (SourceItem s in byName) { names.Add(s.Key); }
                candidates = string.Join(", ", names.ToArray()) + "（根拠はクラス命名規則だけ。SMAP・対応表・web.xml の裏付けがない）";
            }
            return null;
        }

        // ---- コンパイルログ ----

        private static readonly Regex Request = new Regex(@"Exception handling request to (\S+?):?(?:\s|$)", RegexOptions.CultureInvariant);
        private static readonly Regex InJsp = new Regex(@"An error occurred at line: \[?(\d+)\]? in the jsp file: \[?(.+?)\]?\s*$", RegexOptions.CultureInvariant);
        private static readonly Regex InJava = new Regex(@"An error occurred at line: \[?(\d+)\]? in the generated java file", RegexOptions.CultureInvariant);
        private static readonly Regex Product = new Regex(@"JBoss EAP (\d+\.\d+(?:\.\d+)?(?: Update [\d.]+)?)", RegexOptions.CultureInvariant);
        private static readonly Regex Stamp = new Regex(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}", RegexOptions.CultureInvariant);

        private void ReadLog()
        {
            lane.Evidence.Add("コンパイルログ: " + input.Log);
            string uri = null;
            string stamp = null;
            bool block = false;
            Diagnostic open = null;
            int count = 0;
            HashSet<string> versions = new HashSet<string>(StringComparer.Ordinal);
            using (StreamReader r = new StreamReader(new FileStream(input.Log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite), Encoding.UTF8, true))
            {
                string l;
                while ((l = r.ReadLine()) != null)
                {
                    Match v = Product.Match(l);
                    if (v.Success) { versions.Add(EapInfo.Normalize(v.Groups[1].Value)); }
                    Match st = Stamp.Match(l);
                    if (st.Success) { stamp = st.Value; uri = null; block = false; }
                    Match q = Request.Match(l);
                    if (q.Success) { uri = q.Groups[1].Value; }
                    if (l.IndexOf("Unable to compile class for JSP", StringComparison.Ordinal) >= 0) { block = true; open = null; continue; }
                    if (!block) { continue; }
                    if (l.StartsWith("Stacktrace:", StringComparison.Ordinal) || l.StartsWith("\tat ", StringComparison.Ordinal)) { block = false; continue; }
                    Match a = InJsp.Match(l);
                    Match b = InJava.Match(l);
                    if (a.Success || b.Success)
                    {
                        open = new Diagnostic();
                        open.LaneId = lane.Id;
                        open.Phase = "コンパイル（取り込んだログ）";
                        open.LogPath = input.Log;
                        if (a.Success) { open.JspLine = int.Parse(a.Groups[1].Value, CultureInfo.InvariantCulture); open.JspFile = a.Groups[2].Value.Trim(); open.LineBasis = "ログの記載"; }
                        else { open.JavaLine = int.Parse(b.Groups[1].Value, CultureInfo.InvariantCulture); }
                        continue;
                    }
                    if (open != null && l.Trim().Length > 0)
                    {
                        open.Message = l.Trim() + (stamp == null ? "" : "\n（ログの時刻 " + stamp + "）");
                        string method;
                        open.Id = Classifier.IdFromText(l, out method);
                        open.Method = method;
                        AttachLog(open, uri);
                        open = null;
                        count++;
                    }
                }
            }
            foreach (string v in versions)
            {
                if (v != null && input.Expected != null && !EapInfo.SameUpdate(v, input.Expected)) { lane.Warnings.Add("ログに書かれた製品版が指定欄と違う（ログ " + v + " / 欄 " + input.Expected + "）"); }
                else { lane.Evidence.Add("ログに書かれた製品版: " + v); }
            }
            lane.Evidence.Add("ログから取り出したコンパイル診断: " + count + " 件");
        }

        private void AttachLog(Diagnostic d, string uri)
        {
            SourceItem page = d.JspFile != null ? run.War.FindWeb(d.JspFile) : null;
            string basis = "ログの JSP ファイル名";
            if ((page == null || !page.IsPage) && uri != null)
            {
                // 要求 URI は「/コンテキスト/パス」。WAR 内のページのうち、最も長く後方一致するものを選ぶ
                string path = uri.Split('?', ';')[0];
                SourceItem best = null;
                foreach (SourceItem s in run.War.Items)
                {
                    if (s.IsPage && path.EndsWith(s.WebPath, StringComparison.Ordinal) && (best == null || s.WebPath.Length > best.WebPath.Length)) { best = s; }
                }
                page = best;
                basis = "ログの要求 URI " + uri + "（動的 include 先の失敗なら別のページの可能性がある）";
            }
            Classifier.Apply(d, d.Id == null ? "log" : "ecj", null);
            if (page == null)
            {
                d.UnitKey = d.JspFile ?? uri;
                d.Message += "\n対応する JSP を特定できない";
                run.AddProblem(d);
                return;
            }
            d.UnitKey = page.Key;
            d.LineBasis = (d.LineBasis == null ? "" : d.LineBasis + "／") + "対応の根拠: " + basis;
            UnitResult u = lane.Find(page.Key);
            if (u == null)
            {
                u = new UnitResult();
                u.LaneId = lane.Id;
                u.Key = page.Key;
                u.Source = page;
                lane.Units[page.Key] = u;
            }
            u.LogPath = input.Log;
            u.Diagnostics.Add(d);
            if (u.State == State.Measured || u.State == State.Partial)
            {
                u.Detail = (u.Detail == null ? "" : u.Detail + "／") + "同じページのコンパイル失敗もログにある（世代の違いに注意）";
                return;
            }
            bool tooLong = u.Diagnostics.Exists(delegate(Diagnostic x) { return x.Category == Classifier.MethodTooLong; });
            u.State = tooLong ? State.TooLong : State.Failed;
            u.Level = tooLong ? Level.Over : Level.Unknown;
            Diagnostic first = tooLong ? u.Diagnostics.Find(delegate(Diagnostic x) { return x.Category == Classifier.MethodTooLong; }) : d;
            u.Detail = first.Category + ": " + LaneRunner.OneLine(first.Message);
            if (tooLong) { u.Area = Areas.Describe(first.Method == null ? "" : first.Method.Split('(')[0], false, u.IsTag); }
        }
    }
}
