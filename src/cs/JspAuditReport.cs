// 結果の出力: 元データと Excel の報告書
// このファイルの中の並び（検索すると、その区画の見出しに移れる）
//   RawData:      元データ（result.json）の出力
//   Report:       報告書の各シートの組立て
//   Xlsx:         Excel ファイル（xlsx）の書出し

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace JspAudit
{
    // ============================================================================================
    // RawData: 元データ（result.json）の出力
    // ============================================================================================

    /// <summary>帳票の値を再検算できるよう、計測した元データをすべて JSON に残す。</summary>
    public sealed class RawData
    {
        private readonly AuditRun run;

        public RawData(AuditRun run) { this.run = run; }

        private static Dictionary<string, object> Map(params object[] kv)
        {
            Dictionary<string, object> d = new Dictionary<string, object>(StringComparer.Ordinal);
            for (int i = 0; i + 1 < kv.Length; i += 2) { d[(string)kv[i]] = kv[i + 1]; }
            return d;
        }

        public void Write(string path)
        {
            using (StreamWriter w = new StreamWriter(path, false, new UTF8Encoding(false), 1 << 16)) { Json.Write(w, Root()); }
        }

        private Dictionary<string, object> Root()
        {
            Thresholds t = run.Options.Thresholds;
            List<object> env = new List<object>();
            foreach (KeyValuePair<string, string> e in run.Options.Environments) { env.Add(Map("name", e.Key, "value", e.Value)); }
            return Map(
                "schema", 1, "tool", "JspAudit", "toolVersion", run.Options.ToolVersion, "runId", run.RunId,
                "startedAt", run.StartedAt, "finishedAt", run.FinishedAt, "mode", run.Options.ModeLabel, "compile", run.Options.Compile,
                "limit", Thresholds.Limit,
                "thresholds", Map("notice", t.Notice, "warning", t.Warning, "danger", t.Danger,
                    "noticeBytes", Thresholds.MinBytes(t.Notice), "warningBytes", Thresholds.MinBytes(t.Warning), "dangerBytes", Thresholds.MinBytes(t.Danger)),
                "environment", env, "war", War(), "warError", run.WarError, "cancelled", run.Cancelled, "notices", run.Notices,
                "conditions", run.Conditions, "refConditions", run.RefConditions,
                "lanes", Lanes(), "comparisons", Comparisons(), "problems", Diagnostics(run.Problems),
                "skipSettingComparison", run.Options.SkipSettingComparison, "settingTrials", SettingTrials(), "newVersionRemedies", Remedies(), "settingSummary", Summary());
        }

        private IEnumerable<object> SettingTrials()
        {
            foreach (Lane l in run.Lanes)
            {
                foreach (SettingTrial t in l.Trials)
                {
                    yield return Map("id", t.Id, "lane", l.Id, "kind", l.Kind, "variant", t.Variant.Label, "overrides", t.Variant.Overrides,
                        "container", l.Container, "commands", t.Commands, "sameAs", t.SameAs, "status", t.Status, "reason", t.Reason, "log", t.LogPath, "warnings", t.Warnings,
                        "pages", t.Pages, "succeeded", t.Succeeded, "failed", t.Failed, "regressions", t.Regressions, "units", TrialUnits(t));
                }
            }
        }

        private static IEnumerable<object> TrialUnits(SettingTrial trial)
        {
            List<string> keys = new List<string>(trial.Units.Keys);
            keys.Sort(StringComparer.Ordinal);
            foreach (string key in keys)
            {
                SettingResult r = trial.Units[key];
                yield return Map("key", key, "state", r.State, "compiled", r.Compiled, "detail", r.Detail, "effective", JspVariant.EffectiveValues(r.Effective),
                    "max", r.Max, "maxMethod", r.MaxName, "remaining", r.Remaining, "jspService", r.Service, "mainBytes", r.Main, "totalBytes", r.Total,
                    "initializerBytes", r.InitializerBytes, "tagHelperBytes", r.TagHelperBytes,
                    "estimatedOverLimit", r.EstimatedOverLimit, "explanation", r.Explanation, "effects", r.Effects,
                    "generatedJava", r.Generated == null ? null : Map("writes", r.Generated.Writes, "arrayWrites", r.Generated.ArrayWrites,
                        "poolGets", r.Generated.PoolGets, "reuseChecks", r.Generated.ReuseChecks, "tagCreates", r.Generated.TagCreates),
                    "diffMax", r.DiffMax, "diffJspService", r.DiffService, "diffMainBytes", r.DiffMain, "diffTotalBytes", r.DiffTotal, "newMinusOldMax", r.DiffVersions);
            }
        }

        private IEnumerable<object> Remedies()
        {
            foreach (SettingRemedy r in run.Remedies)
            {
                SettingTrial best = r.Best;
                SettingResult result = best == null ? null : best.Find(r.Failure.Key);
                yield return Map("key", r.Failure.Key, "lane", r.Lane.Id, "kind", r.Lane.Kind, "state", r.Failure.State,
                    "candidates", r.Candidates, "recommended", best == null ? null : best.Variant.Label, "commands", best == null ? null : best.Commands,
                    "max", result == null ? null : result.Max, "remaining", result == null ? null : result.Remaining, "advice", r.Advice);
            }
        }

        private static List<string> Keys(List<UnitResult> l) { return l.ConvertAll(delegate(UnitResult u) { return u.Key; }); }

        /// <summary>01 と 11 に載せる「どの設定で全件成功するか」の判定。</summary>
        private object Summary()
        {
            SettingSummary m = run.Summary;
            if (m == null) { return null; }
            List<object> outcomes = new List<object>();
            foreach (SettingOutcome o in m.Outcomes)
            {
                outcomes.Add(Map("variant", o.Trial.Variant.Label, "fixed", o.Fixed, "stillFailing", o.Left, "newlyFailing", o.Broken, "unknown", o.Unknown,
                    "tightest", o.Tightest == null ? null : o.Tightest.Key, "remaining", o.Tightest == null ? null : o.Tightest.Remaining));
            }
            return Map("lane", m.Lane.Id, "kind", m.Lane.Kind, "verdict", m.Verdict, "succeeded", m.Compiled, "unmeasured", m.Unmeasured,
                "targets", Keys(m.Targets), "neverFixed", Keys(m.Never), "undecided", Keys(m.Undecided), "otherCauses", Keys(m.Others), "jspFileOnly", Keys(m.Outside),
                "recommended", m.Best == null ? null : m.Best.Trial.Variant.Label, "commands", m.Best == null ? null : m.Best.Trial.Commands,
                "minimal", m.Minimal.ConvertAll(delegate(SettingOutcome o) { return o.Trial.Variant.Label; }), "outcomes", outcomes);
        }

        private object War()
        {
            WarInventory v = run.War;
            if (v == null) { return null; }
            List<object> items = new List<object>();
            foreach (SourceItem s in v.Items)
            {
                items.Add(Map("id", s.Id, "container", s.Container, "path", s.EntryPath, "webPath", s.WebPath, "key", s.Key, "kind", s.Kind,
                    "bytes", s.Length, "sha256", s.Sha256, "isPage", s.IsPage, "isTag", s.IsTag, "reason", s.UnitReason, "hiddenBy", s.HiddenBy,
                    "bom", s.Bom, "declaredEncoding", s.DeclaredEncoding, "configEncoding", s.ConfigEncoding, "notes", s.Notes));
            }
            List<object> passive = new List<object>();
            foreach (IncludeRel r in v.Passive) { passive.Add(Include(r)); }
            return Map("path", v.OriginalPath, "name", v.FileName, "bytes", v.Size, "sha256", v.Sha256, "lastWrite", v.LastWrite, "entries", v.EntryCount,
                "unchanged", run.WarUnchanged, "webXmlVersion", v.Web.Version, "items", items, "passiveIncludes", passive);
        }

        private static object Include(IncludeRel r)
        {
            return Map("kind", r.Kind, "unit", r.Unit, "parent", r.Parent, "line", r.Line, "spec", r.Spec, "child", r.Child, "resolution", r.Resolution,
                "basis", r.Basis, "note", r.Note, "count", r.Count, "bytesInMaxMethod", r.Bytes);
        }

        private static List<object> Diagnostics(List<Diagnostic> l)
        {
            List<object> o = new List<object>();
            foreach (Diagnostic d in l)
            {
                o.Add(Map("lane", d.LaneId, "unit", d.UnitKey, "phase", d.Phase, "id", d.Id, "category", d.Category, "method", d.Method, "message", d.Message,
                    "javaFile", d.JavaFile, "javaLine", d.JavaLine, "jspFile", d.JspFile, "jspLine", d.JspLine, "lineBasis", d.LineBasis, "advice", d.Advice, "log", d.LogPath));
            }
            return o;
        }

        private List<object> Lanes()
        {
            List<object> o = new List<object>();
            foreach (Lane l in run.Lanes)
            {
                List<object> settings = new List<object>();
                foreach (Setting s in l.Settings) { settings.Add(Map("name", s.Name, "raw", s.Raw, "value", s.Value, "origin", s.Origin, "applied", s.Applied, "note", s.Note)); }
                List<string> keys = new List<string>(l.Units.Keys);
                keys.Sort(StringComparer.Ordinal);
                List<object> units = new List<object>();
                foreach (string k in keys) { units.Add(Unit(l.Units[k])); }
                o.Add(Map("id", l.Id, "title", l.Title, "kind", l.Kind, "side", l.Side, "method", l.Method, "basis", l.Basis, "requested", l.Requested,
                    "status", l.Status, "statusReason", l.StatusReason, "seconds", Math.Round(l.Elapsed.TotalSeconds, 1), "java", l.JavaExe, "stage", l.Stage,
                    "eapHome", l.Eap == null ? null : l.Eap.Home, "eapVersion", l.Eap == null ? null : l.Eap.Version,
                    "moduleRoots", l.ModuleRoots, "extraJars", l.ExtraJars, "extraModules", l.ExtraModules, "systemProperties", l.SystemProperties,
                    "settings", settings, "evidence", l.Evidence, "warnings", l.Warnings, "engine", l.Engine, "options", l.Options, "jspFileOptions", l.JspFileOptions, "webapp", l.WebApp, "units", units));
            }
            return o;
        }

        private static object Unit(UnitResult u)
        {
            List<object> classes = new List<object>();
            foreach (ClassRecord c in u.Classes)
            {
                List<object> methods = new List<object>();
                if (c.Parsed)
                {
                    foreach (MethodInfo m in c.File.Methods) { methods.Add(Map("name", m.Name, "descriptor", m.Descriptor, "codeLength", m.CodeLength)); }
                }
                classes.Add(Map("id", c.Id, "name", c.Name, "role", c.Role, "file", c.FilePath, "bytes", c.Bytes, "sha256", c.Sha256, "stage", c.Stage, "basis", c.Basis,
                    "parseState", c.ParseState, "parseError", c.ParseError, "majorVersion", c.Parsed ? (object)c.File.Major : null,
                    "smapBytes", c.Parsed ? (object)c.File.SmapBytes : null, "methods", methods));
            }
            List<object> includes = new List<object>();
            foreach (IncludeRel r in u.Includes) { includes.Add(Include(r)); }
            List<object> parts = new List<object>();
            foreach (Contribution c in u.Contributions) { parts.Add(Map("file", c.File, "bytes", c.Bytes)); }
            return Map("key", u.Key, "isTag", u.IsTag, "state", u.State, "level", u.Level, "detail", u.Detail, "class", u.Fqcn,
                "mainBytes", u.MainBytes, "totalBytes", u.TotalBytes, "classCount", u.Classes.Count, "jspService", u.ServiceBytes, "max", u.Max, "remaining", u.Remaining,
                "maxClass", u.MaxClass == null ? null : u.MaxClass.Name, "maxMethod", u.MaxMethod == null ? null : u.MaxMethod.Name, "maxDescriptor", u.MaxMethod == null ? null : u.MaxMethod.Descriptor,
                "maxTies", u.MaxTies, "estimatedOverLimit", u.EstimatedOverLimit, "area", u.Area, "failedTag", u.FailedTag, "ms", u.Millis, "contributions", parts, "includes", includes,
                "diagnostics", Diagnostics(u.Diagnostics), "classes", classes);
        }

        private List<object> Comparisons()
        {
            List<object> o = new List<object>();
            foreach (Comparison c in run.Comparisons)
            {
                o.Add(Map("source", c.Source.Id, "key", c.Key, "comparable", c.Comparable, "note", c.CompareNote, "diffMainBytes", c.DiffMain, "diffJspService", c.DiffService,
                    "diffMax", c.DiffMax, "maxMoved", c.MaxMoved, "priority", c.Priority, "priorityLabel", c.PriorityLabel, "reason", c.Reason,
                    "refComparable", c.RefComparable, "refDiffMax", c.RefDiffMax, "refPriority", c.RefPriority, "refPriorityLabel", c.RefPriorityLabel, "refReason", c.RefReason));
            }
            return o;
        }
    }

    // ============================================================================================
    // Report: 報告書の各シートの組立て
    // ============================================================================================

    /// <summary>計測結果を帳票にする。データ部でも概要でもセル結合は使わない。</summary>
    public sealed class Report
    {
        public const string S1 = "01_調査概要";
        public const string S2 = "02_版間比較";
        public const string S3 = "03_優先調査";
        public const string S4 = "04_JSP一覧";
        public const string S5 = "05_クラス明細";
        public const string S6 = "06_メソッド明細";
        public const string S7 = "07_取込関係";
        public const string S8 = "08_エラー・未測定";
        public const string S9 = "09_実行条件";
        public const string S10 = "10_設定別比較";
        public const string S11 = "11_新版の失敗対策";
        public const string S12 = "12_設定別の詳細";
        public const string S13 = "13_バイト数の増減理由";

        private const string Ink = "000000";
        private const string Dark = "262626";
        private const string Mid = "595959";
        private const string Pale = "F2F2F2";
        private const string Soft = "D9D9D9";
        private const string Line = "BFBFBF";
        private const string Count = "#,##0";
        private const string Signed = "+#,##0;-#,##0;0";
        private const string Percent = "0.00%";

        private readonly AuditRun run;
        private readonly Workbook book;
        private readonly Dictionary<string, Lane> lanes = new Dictionary<string, Lane>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> rowOf04 = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> rowOf02 = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> rowOf05 = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly List<KeyValuePair<SourceItem, UnitResult>> rows04 = new List<KeyValuePair<SourceItem, UnitResult>>();
        private List<Comparison> ranked;
        private List<Comparison> refRanked;
        private bool product;
        private bool reference;
        private const string EstimateNote = "「推定」と記したメソッド長は、JDK の javac を使った推定値です。";
        private readonly string ov;
        private readonly string nv;

        public Report(AuditRun run, Workbook book)
        {
            this.run = run;
            this.book = book;
            book.Title = "JSP 65,535 バイト上限調査　" + Path.GetFileName(run.Options.WarPath);
            foreach (Lane l in run.Lanes) { lanes[l.Id] = l; }
            ov = run.Options.OldVersion;
            nv = run.Options.NewVersion;
        }

        public void Build()
        {
            product = Ran(run.OldLane) || Ran(run.NewLane) || run.Lanes.Exists(delegate(Lane l) { return l.Kind == Lane.Existing && l.Side.Length > 0; });
            reference = Ran(run.RefOldLane) || Ran(run.RefNewLane);
            ranked = new List<Comparison>(run.Comparisons);
            ranked.Sort(delegate(Comparison a, Comparison b) { return Comparer.Order(a.Priority, Tie(a), a.Key, b.Priority, Tie(b), b.Key); });
            refRanked = reference ? new List<Comparison>(run.Comparisons) : new List<Comparison>();
            refRanked.Sort(delegate(Comparison a, Comparison b) { return Comparer.Order(a.RefPriority, RefTie(a), a.Key, b.RefPriority, RefTie(b), b.Key); });
            PlanRows();
            Overview();
            CompareSheet();
            PrioritySheet();
            ListSheet();
            ClassSheet();
            MethodSheet();
            IncludeSheet();
            ErrorSheet();
            ConditionSheet();
            // 10 と 13 は対象の並びをそろえ、10 の各行から説明の先頭へ直接移動できるようにする。
            Sheet settings = NewSettingSheet(1);
            RemedySheet();
            SettingDetailSheet();
            SettingSheet(settings);
        }

        private static bool Ran(Lane l) { return l != null && l.Engine != null; }
        private static UnitResult Tie(Comparison c) { return c.Priority == Comparer.NewlyTooLong ? c.Old : c.Focus; }
        private static UnitResult RefTie(Comparison c) { return c.RefPriority == Comparer.NewlyTooLong ? c.RefOld : c.RefFocus; }
        private static string N(long? v) { return v.HasValue ? v.Value.ToString("N0", CultureInfo.InvariantCulture) : "—"; }
        private Lane LaneOf(string id) { Lane l; return id != null && lanes.TryGetValue(id, out l) ? l : null; }
        private string LaneTitle(string id) { Lane l = LaneOf(id); return l == null ? (id == null ? "共通" : id) : l.Title; }

        // ---- 共通の書式 ----

        private static CellStyle Cell(bool alt)
        {
            CellStyle s = CellStyle.Default;
            s.Border = Line;
            s.Fill = alt ? Pale : null;
            s.Wrap = true;
            return s;
        }

        private static CellStyle Head()
        {
            CellStyle s = CellStyle.Default;
            s.Fill = Dark;
            s.Color = "FFFFFF";
            s.Bold = true;
            s.H = 'c';
            s.V = 'c';
            s.Wrap = true;
            s.Border = Line;
            return s;
        }

        /// <summary>判定語は太字と濃さで区別し、白黒印刷でも読めるようにする。</summary>
        private static CellStyle Verdict(CellStyle s, string word)
        {
            s.H = 'c';
            s.Wrap = true;
            switch (word)
            {
                case Level.Over: case State.TooLong: case "旧成功→新メソッド長超過": case "その他のメソッド長超過":
                    s.Fill = Dark; s.Color = "FFFFFF"; s.Bold = true; break;
                case Level.Danger: case "新版で危険域に移行":
                    s.Fill = Mid; s.Color = "FFFFFF"; s.Bold = true; break;
                case Level.Warning: case State.Partial: case State.Failed:
                    s.Fill = Line; s.Bold = true; break;
                case Level.Notice:
                    s.Fill = Soft; s.Bold = true; break;
                default: break;
            }
            return s;
        }

        private double Height(Sheet s, string[] texts, double size)
        {
            int lines = 1;
            for (int i = 0; i < texts.Length && i < s.Columns.Count; i++)
            {
                if (!string.IsNullOrEmpty(texts[i])) { lines = Math.Max(lines, book.Measure.Lines(texts[i], s.Columns[i].Width, size, false)); }
            }
            return Math.Min(lines, 28) * TextMeasure.LineHeight(size) + 3;
        }

        /// <summary>見出し 2 段（列グループ、列名）を書き、固定・フィルター・印刷見出しを設定する。</summary>
        private void Header(Sheet s, string note, string[] groups, int freezeCols)
        {
            s.TitleCols = freezeCols;
            s.Paginate(68);
            if (s.BreakAfter > 0) { s.ColumnBreaks.Clear(); s.ColumnBreaks.Add(s.BreakAfter); }
            CellStyle t = CellStyle.Default;
            t.Bold = true;
            t.Size = 12;
            s.Begin();
            s.Text(s.Name.Substring(3), t);
            s.End(20);
            CellStyle n = CellStyle.Default;
            n.Color = Mid;
            foreach (string line in (note + (reference ? "　" + EstimateNote : "")).Split('\n'))
            {
                s.Begin();
                s.Text(line, n);
                s.End(14);
            }
            CellStyle g = Head();
            g.Fill = g.Border = Mid;
            g.H = 'l';
            g.Wrap = false;
            if (groups != null)
            {
                s.Begin();
                string last = null;
                for (int k = 0; k < groups.Length; k++)
                {
                    // 印刷でグループの途中から次のページになるときも、どの版の列かが分かるようにする
                    string x = groups[k];
                    if (x != null && x != last) { s.Text(x, g); }
                    else if (x != null && s.ColumnBreaks.Contains(k)) { s.Text(x + "（続き）", g); }
                    else { s.Blank(g); }
                    last = x;
                }
                s.End(15);
            }
            s.Begin();
            List<string> heads = new List<string>();
            foreach (Sheet.Column c in s.Columns) { heads.Add(c.Header); s.Text(c.Header, Head()); }
            s.End(Math.Max(28, Height(s, heads.ToArray(), 9.6) + 4));
            s.HeaderRow = s.RowCount;
            s.FreezeRow = s.RowCount;
            s.FreezeCol = freezeCols;
            s.Filter = true;
        }

        private void Empty(Sheet s, string text)
        {
            s.Begin();
            s.Text(text, CellStyle.Default);
            for (int i = 1; i < s.Columns.Count; i++) { s.Blank(CellStyle.Default); }
            s.End(15);
        }

        private void LinkTo04(Sheet s, string laneId, string key)
        {
            int r;
            if (rowOf04.TryGetValue((laneId ?? "") + "\n" + key, out r) || rowOf04.TryGetValue("\n" + key, out r)) { s.Link(S4, "B" + r); }
        }

        // ---- 01 ----

        private const double A4Width = 106;
        private const string NoLineStart = "。、，．）」』】〕！？ー…〉》〟ぁぃぅぇぉっゃゅょァィゥェォッャュョ,.)]}%:;";
        private const string NoLineEnd = "（「『【〔〈《([{";

        /// <summary>行頭に句読点や閉じ括弧、行末に開き括弧が来ず、英数字の語の途中でも切れない位置まで戻す。</summary>
        private static int BreakAt(string t, int start, int cut)
        {
            // 補助漢字などを表すサロゲートペアを別々のセルに分断しない。
            if (char.IsSurrogatePair(t, cut - 1)) { cut += cut == start + 1 ? 1 : -1; }
            if (cut == t.Length) { return cut; }
            int c = cut;
            for (int i = 0; i < 40 && c > start + 1; i++, c--)
            {
                if (char.IsSurrogatePair(t, c - 1)) { continue; }
                bool word = Ascii(t[c - 1]) && Ascii(t[c]);
                if (!word && NoLineStart.IndexOf(t[c]) < 0 && NoLineEnd.IndexOf(t[c - 1]) < 0) { return c; }
            }
            return cut;
        }

        private static bool Ascii(char c) { return c > ' ' && c < 0x7F; }

        private void Lines(Sheet s, string text, CellStyle st, int indent) { Lines(s, text, st, indent, A4Width); }

        private void Lines(Sheet s, string text, CellStyle st, int indent, double width)
        {
            // 結合を使わずに長文を置くため、印刷幅で折り返した 1 行ずつを別の行に書き、右の空セルへはみ出させる
            double usable = (width - 2 - indent * 2) * 7;
            foreach (string p in (text ?? "").Split('\n'))
            {
                int start = 0;
                do
                {
                    int cut = p.Length;
                    double w = 0;
                    for (int i = start; i < p.Length; i++)
                    {
                        w += book.Measure.CharWidth(p[i], st.Size, st.Bold) * 1.03;
                        if (w > usable) { cut = BreakAt(p, start, Math.Max(start + 1, i)); break; }
                    }
                    s.Begin();
                    CellStyle x = st;
                    x.Indent = indent;
                    s.Text(p.Substring(start, cut - start), x);
                    s.End(13.2);
                    start = cut;
                } while (start < p.Length);
            }
        }

        private void Section(Sheet s, string title)
        {
            CellStyle h = CellStyle.Default;
            h.Fill = Dark;
            h.Color = "FFFFFF";
            h.Bold = true;
            h.V = 'c';
            s.Begin();
            s.Text(title, h);
            for (int i = 1; i < s.Columns.Count; i++) { s.Blank(h); }
            s.End(15);
        }

        private void Overview()
        {
            Sheet s = book.Add(S1);
            s.Landscape = false;
            s.FitOnePage = true;
            s.FitTall = 2;
            s.FitWidth = false;
            s.Col(null, 29);
            for (int i = 0; i < 9; i++) { s.Col(null, 8.6); }
            CellStyle title = CellStyle.Default;
            title.Bold = true;
            title.Size = 14;
            s.Begin();
            s.Text("JSP のメソッド長と上限（65,535 バイト）までの余裕", title);
            s.End(22);
            CellStyle p = CellStyle.Default;
            CellStyle b = p.AsBold();
            Lines(s, "WAR: " + Path.GetFileName(run.Options.WarPath) + "　調査日時: " + run.StartedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "　実行 ID: " + run.RunId, p, 0);

            Section(s, !product && reference ? "メソッド長の推定結果" : "調査方法と比較できた範囲");
            Lines(s, "調査方法　" + (run.Options.ModeLabel ?? "—"), b, 0);
            if (run.Comparisons.Count > 0) { Lines(s, Comparability(), p, 0); }
            if (reference) { Lines(s, EstimateNote + "上限に近い JSP は、対象版の EAP の ZIP を使って実測してください。", b, 0); }
            foreach (string n in run.Notices) { Lines(s, "注意: " + n, b, 0); }
            if (run.WarError != null)
            {
                Lines(s, "WAR を開けなかったため、測定結果はありません。" + run.WarError, b, 0);
                Lines(s, "対象の WAR を作り直すか、転送中にファイルが破損していないか確認してください。", p, 0);
            }
            else if (run.War != null && run.Comparisons.Count == 0)
            {
                Lines(s, "比較対象の JSP はありません。ファイルの一覧は「04_JSP一覧」で確認できます。", p, 0);
            }
            if (run.Cancelled) { Lines(s, "調査を途中で中止しました。未処理の件数は集計表の「未測定」欄で確認してください。", b, 0); }

            if (run.Comparisons.Count > 0)
            {
                if (Ran(run.NewLane) || Ran(run.RefNewLane) || Ran(run.OldLane))
                {
                    SettingAnswer(s, p, b);
                }
                if (product || reference)
                {
                    Section(s, "優先して確認する JSP とその理由");
                    FirstLook(s, p, b);
                    Section(s, "調査結果と次の確認事項");
                    Answers(s, p, b);
                }
                else
                {
                    Section(s, "版別に測定できなかった理由と確認方法");
                    foreach (string g in Gaps()) { Lines(s, g, p, 0); }
                    Lines(s, "対象ファイルと既存の class の情報は「04_JSP一覧」、個別の理由は「08_エラー・未測定」で確認できます。", p, 0);
                }

                Section(s, "測定方式別の集計（完全測定率 ＝ 完全測定件数 ÷ 対象数）");
                Totals(s);
                Top10(s);
            }

            Section(s, "対象と判定基準");
            if (run.War != null)
            {
                Lines(s, "WAR のサイズ　" + N(run.War.Size) + " バイト　SHA-256 " + run.War.Sha256 + (run.WarUnchanged == true ? "　（調査後も変更なし）" : ""), p, 0);
            }
            Lines(s, "1 メソッドの上限は 65,535 バイトです（code_length、JVMS §4.7.3）。65,535 バイトちょうどなら上限内です。" + run.Options.Thresholds.Describe(), p, 0);
            s.FooterNote = "詳細は 02～13 の各シート。元データは data\\result.json";
        }

        // ---- 01・10・11 で共通の、設定の判定 ----

        private const string SettingTitle = " で JSP のコンパイルを成功させる設定";

        private static string Kinds(List<UnitResult> l)
        {
            bool page = l.Exists(delegate(UnitResult u) { return !u.IsTag; }), tag = l.Exists(delegate(UnitResult u) { return u.IsTag; });
            return page && tag ? "JSP・共有タグ" : tag ? "共有タグ" : "JSP";
        }

        private static string Names(List<UnitResult> l, int max)
        {
            List<string> p = new List<string>();
            for (int i = 0; i < l.Count && i < max; i++) { p.Add(l[i].Key); }
            return string.Join("、", p.ToArray()) + (l.Count > max ? " ほか " + (l.Count - max) + " 件" : "");
        }

        /// <summary>「①だけ」「①と③の両方」「①②③のすべて」。</summary>
        private static string Pick(JspVariant v)
        {
            List<string> m = new List<string>();
            for (int i = 0; i < JspVariant.Marks.Length; i++) { if (v.Has(i)) { m.Add(JspVariant.Marks[i]); } }
            return m.Count == 1 ? m[0] + "だけ" : m.Count == 2 ? m[0] + "と" + m[1] + "の両方" : "①②③のすべて";
        }

        /// <summary>基準にした設定の出所。設定ファイルの指定がなければ、実環境と違う可能性がある。</summary>
        private static bool FromConfig(Lane l) { return !l.Settings.Exists(delegate(Setting x) { return x.Note == "設定ファイル未指定"; }); }

        /// <summary>
        /// 「何を設定すれば、新版で対象の JSP がコンパイルできるか」への答え。先頭の 1 文が結論で、残りは条件と補足。
        /// </summary>
        private List<string> SettingConclusion()
        {
            List<string> r = new List<string>();
            SettingSummary m = run.Summary;
            if (m == null)
            {
                Lane l = run.NewLane;
                r.Add(l != null && l.Requested ? nv + " の測定を始められなかったため、どの設定で成功するかは判定できません。原因は「" + S9 + "」を確認してください。"
                    : nv + " を測定していないため、どの設定で成功するかは判定できません。" + nv + " の EAP の ZIP を指定して、もう一度調査してください。");
                return r;
            }
            bool est = m.Lane.Kind == Lane.Estimate;
            string success = est ? "成功する見込みです（推定）。" : "成功します（実測）。";
            List<UnitResult> twice = m.Targets.FindAll(delegate(UnitResult u) { return u.Source != null && u.Source.AlsoJspFile != null; });
            int failures = m.Targets.Count + m.Others.Count + m.Outside.Count;
            SettingOutcome best = m.Best;
            if (failures == 0)
            {
                r.Add(m.Compiled == 0 ? nv + " のコンパイル結果を得られなかったため、どの設定で成功するかは判定できません。"
                    : nv + " では、現在の設定で" + (m.Unmeasured > 0 ? "測定できた " : " ") + m.Compiled + " 件すべてのコンパイルに" + success + (m.Unmeasured > 0 ? "未測定の対象は別途確認してください。" : "①②③の変更は必要ありません。"));
            }
            else if (m.Verdict == SettingSummary.NotCompared)
            {
                r.Add(nv + " で " + failures + " 件が失敗しましたが、設定ごとの比較をしていないため、どの設定で成功するかは判定できません。"
                    + (run.Options.SkipSettingComparison ? "「基準だけを測定する」（-SkipSettingComparison）の指定を外して、もう一度調査してください。" : ""));
            }
            else if (m.Verdict == SettingSummary.Unrelated)
            {
                r.Add(nv + " で失敗した " + failures + " 件について、①②③による改善を確認できませんでした。"
                    + (m.Others.Count > 0 ? "構文エラーや依存不足など、失敗の原因を「" + S8 + "」で確認してください。" : "web.xml の jsp-file 専用のため、サーバーの JSP 設定は適用されません。"));
            }
            else if (m.Verdict == SettingSummary.All)
            {
                r.Add(best.Trial.Variant.Words(" と ") + " を設定すると、" + nv + " で失敗していた " + Kinds(m.Targets) + " " + m.Targets.Count + " 件が" + (m.Targets.Count > 1 ? "すべて" : "") + success
                    + (twice.Count > 0 ? "ただし、web.xml の jsp-file から使う経路を除きます。" : ""));
                if (m.Minimal.Count > 1)
                {
                    List<string> choice = new List<string>();
                    foreach (SettingOutcome o in m.Minimal) { choice.Add(Pick(o.Trial.Variant)); }
                    r.Add("これ以上設定を減らすと全件成功しなくなる組み合わせは、" + string.Join("、", choice.ToArray()) + " の " + choice.Count + " 通りです。このうち、設定の数が少なく、上限までの残りが多いものを勧めています。");
                }
            }
            else if (best != null)
            {
                r.Add(best.Trial.Variant.Words(" と ") + " を設定すると、" + nv + " で失敗した " + Kinds(m.Targets) + " " + m.Targets.Count + " 件のうち " + best.Fixed + " 件が" + success
                    + (m.Outcomes.Exists(delegate(SettingOutcome o) { return o.Unknown > 0; }) ? "測定できていない組み合わせがあるため、全件が成功する組み合わせがあるかは判定できません。" : "全件が成功する組み合わせはありません。"));
            }
            else if (m.Verdict == SettingSummary.Some)
            {
                r.Add("成功に変わる対象はありますが、新たな失敗や未測定の対象を含めると、WAR 全体で改善を確認できる設定はありません。");
            }
            else
            {
                r.Add(m.Undecided.Count > 0 ? "①②③の組み合わせで成功を確認できた JSP はありません。測定できなかった組み合わせがあるため、" + m.Undecided.Count + " 件は成功する設定がないとは言い切れません。"
                    : "①②③のどの組み合わせでも、" + nv + " で失敗した " + Kinds(m.Targets) + " " + m.Targets.Count + " 件は成功しません。JSP 側の修正（分割など）が必要です。");
            }

            if (best != null)
            {
                if (best.Broken.Count > 0)
                {
                    r.Add("ただし、この設定にすると、いま成功している " + best.Broken.Count + " 件が新しく失敗します: " + string.Join("、", best.Broken.GetRange(0, Math.Min(3, best.Broken.Count)).ToArray()) + (best.Broken.Count > 3 ? " など" : "") + "。");
                }
                List<string> harm = new List<string>();
                List<string> hurt = new List<string>();
                foreach (SettingOutcome o in m.Outcomes)
                {
                    if (o == best || o.Broken.Count == 0) { continue; }
                    harm.Add(o.Trial.Variant.Label);
                    foreach (string k in o.Broken) { if (!hurt.Contains(k)) { hurt.Add(k); } }
                }
                if (harm.Count > 0) { r.Add((best.Broken.Count > 0 ? "ほかの組み合わせ " : "") + string.Join("、", harm.ToArray()) + " では、いま成功している " + string.Join("、", hurt.GetRange(0, Math.Min(2, hurt.Count)).ToArray()) + (hurt.Count > 2 ? " など " + hurt.Count + " 件" : "") + " が新しく失敗します。"); }
                if (best.Unknown > 0) { r.Add("変更前または設定後の測定結果が不足し、" + best.Unknown + " 件の改善・悪化を判定できません。"); }
                SettingResult near = best.Tightest;
                if (near != null && Level.Rank(run.Options.Thresholds.Judge(near.Max.Value)) >= Level.Rank(Level.Warning))
                {
                    r.Add("この設定で最も上限に近いのは " + near.Key + " で、残りは " + N(near.Remaining) + " バイトです。"
                        + (m.Widest != null && m.Widest != best && m.Widest.Tightest.Remaining > near.Remaining
                            ? "余裕を優先するなら、" + Pick(m.Widest.Trial.Variant) + "を設定すると残りが " + N(m.Widest.Tightest.Remaining) + " バイトに増えます。" : "")
                        + (est && near.Remaining < Thresholds.Limit * 2 / 100 ? "推定の誤差で結果が変わる範囲なので、zip モードで実測してください。" : ""));
                }
            }
            if (m.Verdict == SettingSummary.Some && m.Never.Count > 0) { r.Add("どの設定でも成功しない " + m.Never.Count + " 件は、JSP 側の修正（分割など）が必要です: " + Names(m.Never, 3) + "。"); }
            if (m.Verdict == SettingSummary.Some && m.Undecided.Count > 0) { r.Add("測定できなかった組み合わせがあるため、" + m.Undecided.Count + " 件は成功する設定があるか判定できません: " + Names(m.Undecided, 3) + "。"); }
            if (twice.Count > 0) { r.Add(Names(twice, 2) + " は web.xml の jsp-file からも使われます。その経路にはサーバーの JSP 設定が効かないため、設定を変えても失敗が残ります。"); }
            if (m.Targets.Count > 0 && m.Others.Count > 0) { r.Add("このほか " + m.Others.Count + " 件は、構文エラーや依存不足など設定とは別の原因で失敗しており、①②③では直りません（「" + S8 + "」）。"); }
            if (failures > m.Outside.Count && m.Outside.Count > 0) { r.Add("このほか " + m.Outside.Count + " 件は web.xml の jsp-file 専用のページです。サーバーの JSP 設定が効かないため、①②③では直りません。"); }
            if (m.Unmeasured > 0) { r.Add("変更前に測定できなかった対象が " + m.Unmeasured + " 件あります（「" + S8 + "」）。"); }
            return r;
        }

        private const string Success = "○", Failure = "×";

        /// <summary>○ は成功、× は失敗、― は未測定。</summary>
        private static string Mark(SettingResult r) { return r == null || !r.Compiled.HasValue ? "―" : r.Compiled.Value ? Success : Failure; }

        private static CellStyle MarkStyle(CellStyle st, string mark)
        {
            st.H = 'c';
            st.Wrap = false;
            if (mark == Failure) { st.Fill = Dark; st.Color = "FFFFFF"; st.Bold = true; }
            else if (mark == Success) { st.Bold = true; }
            return st;
        }

        private static string Judge(SettingSummary m, SettingOutcome o)
        {
            if (o.Trial.SameAs == JspVariant.All[0].Label) { return "設定済み"; }
            if (m.Targets.Count == 0) { return o.Broken.Count > 0 ? "新規失敗" : o.Unknown > 0 ? "測定不足" : "変化なし"; }
            if (o.Remaining == 0) { return "全件成功"; }
            if (o.Unknown > 0) { return "一部未測定"; }
            if (o.Fixed == 0) { return o.Broken.Count > 0 ? "新規失敗" : "効果なし"; }
            return o.Left == 0 ? "新規失敗" : "一部成功";
        }

        /// <summary>翻訳器が返した、変更なしのときの①②③の値。jsp-file 専用のページの値は使わない。</summary>
        private static Dictionary<string, bool> Now(SettingSummary m) { return JspVariant.EffectiveValues(m.Lane.Options == null ? null : JspVariant.Effective(m.Lane.Options)); }

        /// <summary>01 の「何を設定すれば成功するか」。設定の意味、組み合わせごとの成否、失敗した JSP ごとの成否を 1 か所に置く。</summary>
        private void SettingAnswer(Sheet s, CellStyle p, CellStyle b)
        {
            Section(s, nv + SettingTitle + (reference ? "（推定）" : ""));
            List<string> answer = SettingConclusion();
            for (int i = 0; i < answer.Count; i++) { Lines(s, (i == 0 ? "結論　" : "") + answer[i], i == 0 ? b : p, i == 0 ? 0 : 1); }
            SettingSummary m = run.Summary;
            if (m == null || m.Outcomes.Count == 0) { return; }

            Dictionary<string, bool> now = Now(m);
            TableHead(s, 15, s.Columns.Count, true, "変える設定", "いまの値", "変えるとどうなるか");
            for (int i = 0; i < JspVariant.Names.Length; i++)
            {
                CellStyle c = Cell(i % 2 == 1);
                // 長い設定名は列に収まらないため、単語の区切りで折り返す
                string name = JspVariant.Marks[i] + " " + JspVariant.Assignment(i).Replace("strings-as-char", "strings-as-\nchar"), value = now == null ? "—" : now[JspVariant.Names[i]] ? "true" : "false";
                s.Begin();
                s.Text(name, c.AsBold());
                c.H = 'c';
                s.Text(value, c);
                CellStyle wide = CellStyle.Default;
                s.Text(JspVariant.ShortMeanings[i], wide);
                s.End(Height(s, new string[] { name }, 9));
            }

            string[] head = new string[8];
            head[0] = "設定の組み合わせ";
            for (int i = 1; i < head.Length; i++) { head[i] = m.Outcomes[i].Trial.Variant.Label; }
            TableHead(s, 15, head.Length, false, head);
            int row = 0;
            Action<string, Func<SettingOutcome, string>, bool> words = delegate(string name, Func<SettingOutcome, string> f, bool strong)
            {
                CellStyle c = Cell(row++ % 2 == 1);
                List<string> all = new List<string> { name };
                s.Begin();
                s.Text(name, c.AsBold());
                for (int i = 1; i < m.Outcomes.Count; i++)
                {
                    string v = f(m.Outcomes[i]);
                    all.Add(v);
                    CellStyle x = strong && v == "全件成功" ? c.With(Soft).AsBold() : c;
                    x.H = 'c';
                    s.Text(v, x);
                }
                s.End(Height(s, all.ToArray(), 9));
            };
            Action<string, Func<SettingOutcome, double?>> numbers = delegate(string name, Func<SettingOutcome, double?> f)
            {
                CellStyle c = Cell(row++ % 2 == 1);
                s.Begin();
                s.Text(name, c.AsBold());
                for (int i = 1; i < m.Outcomes.Count; i++) { s.Number(f(m.Outcomes[i]), c.As(Count, 'r')); }
                s.End(13.2);
            };
            words("判定", delegate(SettingOutcome o) { return Judge(m, o); }, true);
            if (m.Targets.Count > 0) { numbers("成功に変わる件数（" + m.Targets.Count + " 件中）", delegate(SettingOutcome o) { return o.Fixed; }); }
            numbers("新しく失敗する件数", delegate(SettingOutcome o) { return o.Broken.Count; });
            numbers("成功した中で最少の残り", delegate(SettingOutcome o) { return o.Tightest == null ? null : (double?)o.Tightest.Remaining; });
            const int max = 8;
            List<UnitResult> shown = new List<UnitResult>(m.Targets);
            foreach (UnitResult u in m.Lane.Units.Values) { if (m.Outcomes.Exists(delegate(SettingOutcome o) { return o.Broken.Contains(u.Key); })) { shown.Add(u); } }
            for (int k = 0; k < shown.Count && k < max; k++)
            {
                UnitResult u = shown[k];
                if (k == m.Targets.Count) { Lines(s, "いまは成功していて、設定を変えると失敗する JSP", b, 0); }
                CellStyle c = Cell(row++ % 2 == 1);
                s.Begin();
                s.Text(u.Key, c.Link());
                LinkTo04(s, u.LaneId, u.Key);
                for (int i = 1; i < m.Outcomes.Count; i++)
                {
                    string mark = Mark(m.Outcomes[i].Trial.Find(u.Key));
                    s.Text(mark, MarkStyle(c, mark));
                }
                s.End(Height(s, new string[] { u.Key }, 9));
            }
            Lines(s, (shown.Count > 0 ? "○は成功、×は失敗、―は未測定です。" : "") + "「①②」は①と②の両方を設定した結果です。設定は servlet-container 全体に効くため、ほかの JSP への影響も数えています。残りの単位はバイトです。", p, 0);
            Lines(s, "比較の基準は、" + (FromConfig(m.Lane) ? "指定した設定ファイルの値です。" : "製品の既定値です。実環境で JSP 設定を変えている場合は、standalone.xml などを指定して再調査してください。"), p, 0);
            Lines(s, (shown.Count > max ? "表に載せていない " + (shown.Count - max) + " 件の成否と、" : "") + "設定するコマンドと JSP ごとの対策は「" + S11 + "」にあります。", b, 0);
            s.Link(S11, "A1");
        }

        private string Comparability()
        {
            List<string> results = new List<string>();
            if (product)
            {
                int ok = run.Comparisons.FindAll(delegate(Comparison c) { return c.Comparable; }).Count;
                results.Add(ok == 0 ? "両版の実測値がそろった対象がなく、差を計算できません。"
                    : "実測値の差（" + nv + " − " + ov + "）を " + ok + " 件で計算しました。実行条件　" + Comparer.Brief(run.Conditions));
            }
            if (reference)
            {
                int count = run.Comparisons.FindAll(delegate(Comparison c) { return c.RefComparable; }).Count;
                results.Add(count == 0 ? "両版の推定値がそろった対象がなく、差を計算できません。"
                    : "推定値の差（" + nv + " − " + ov + "）を " + count + " 件で計算しました。");
            }
            return results.Count == 0 ? "比較できる版別の結果がありません。" : string.Join("　", results.ToArray());
        }

        private void FirstLook(Sheet s, CellStyle p, CellStyle b)
        {
            bool useRef = !ranked.Exists(delegate(Comparison c) { return c.Priority >= 1 && c.Priority <= 4; }) && refRanked.Exists(delegate(Comparison c) { return c.RefPriority >= 1 && c.RefPriority <= 4; });
            List<Comparison> l = useRef ? refRanked : ranked;
            int n = 0;
            foreach (Comparison c in l)
            {
                int pr = useRef ? c.RefPriority : c.Priority;
                if (pr < 1 || pr > 4) { continue; }
                n++;
                Lines(s, n + ". " + c.Key + "　【" + (useRef ? "推定・" + c.RefPriorityLabel : c.PriorityLabel) + "】", b, 0);
                int row;
                if (rowOf02.TryGetValue(c.Key, out row)) { s.Link(S2, "B" + row); }
                Lines(s, useRef ? c.RefReason : c.Reason, p, 1);
                if (n == 3) { break; }
            }
            if (n > 0) { return; }
            int measured = 0;
            foreach (Lane x in run.Lanes) { foreach (UnitResult u in x.Units.Values) { if (u.State == State.Measured) { measured++; } } }
            Lines(s, measured == 0 ? "メソッド長を確認できた対象がないため、優先順位を付けられません。「未測定・失敗の理由と再調査の方法」を確認してください。"
                : "優先順位を判定できた対象の中に、注意以上のものはありません。未測定や失敗の詳細は「08_エラー・未測定」を確認してください。", p, 0);
        }

        private static string Paths(List<Comparison> l, int max)
        {
            List<string> p = new List<string>();
            for (int i = 0; i < l.Count && i < max; i++) { p.Add(l[i].Key); }
            return string.Join("、", p.ToArray()) + (l.Count > max ? " ほか " + (l.Count - max) + " 件" : "");
        }

        private void Answers(Sheet s, CellStyle p, CellStyle b)
        {
            Lines(s, "1. 旧版では上限内に収まり、新版で上限を超える JSP", b, 0);
            if (product || !reference) { Lines(s, NewOverSummary(ranked, false), p, 1); }
            if (reference) { Lines(s, NewOverSummary(refRanked, true), p, 1); }

            Lines(s, "2. 上限までの残りと、版による増減", b, 0);
            if (product || !reference) { Lines(s, NearSummary(ranked, false), p, 1); }
            if (reference) { Lines(s, NearSummary(refRanked, true), p, 1); }

            Lines(s, "3. 注意以上のメソッドの場所と主な取込元", b, 0);
            Lines(s, AreaSummary(), p, 1);

            if (reference)
            {
                Lines(s, "4. 推定結果を実測で確認したい JSP", b, 0);
                List<Comparison> verify = refRanked.FindAll(delegate(Comparison c) { return c.RefPriority >= 1 && c.RefPriority <= 4; });
                if (verify.Count > 0)
                {
                    Lines(s, verify.Count + " 件　" + Paths(verify, 3) + "（「03_優先調査」の「区分」が「推定」の行を参照）", p, 1);
                }
                else
                {
                    bool any = refRanked.Exists(delegate(Comparison c) { return c.RefFocus != null && c.RefFocus.Max.HasValue; });
                    Lines(s, any ? "推定結果に基づいて優先的に実測を勧める対象はありません。"
                        : "メソッド長を推定できた対象がありません。原因は「08_エラー・未測定」で確認してください。", p, 1);
                }
            }
            Lines(s, (reference ? "5. " : "4. ") + "未測定・失敗の理由と再調査の方法", b, 0);
            foreach (string g in Gaps()) { Lines(s, g, p, 1); }
        }

        private static string NewOverSummary(List<Comparison> list, bool estimated)
        {
            int checkedCount = 0;
            List<Comparison> over = new List<Comparison>();
            foreach (Comparison c in list)
            {
                if ((estimated ? c.RefPriority : c.Priority) == Comparer.NewlyTooLong) { over.Add(c); checkedCount++; }
                else if (estimated ? c.RefComparable : c.Comparable) { checkedCount++; }
            }
            string label = estimated ? "推定" : "実測";
            if (checkedCount == 0) { return label + "で判定できる対象がありません。両版の結果を確認してください。"; }
            return label + "で判定できた " + checkedCount + " 件のうち " + over.Count + " 件が該当します。" + (over.Count > 0 ? "　" + Paths(over, 3) : "");
        }

        private string NearSummary(List<Comparison> l, bool r)
        {
            string head = r ? "推定　" : "実測　";
            if (!r && !product) { return "版別のメソッド長が得られなかったため、残りを計算できません。"; }
            int danger = 0, warn = 0, notice = 0;
            UnitResult min = null;
            Comparison grow = null;
            foreach (Comparison c in l)
            {
                UnitResult u = r ? c.RefFocus : c.Focus;
                if (u == null || !u.Max.HasValue) { continue; }
                if (u.Level == Level.Danger) { danger++; } else if (u.Level == Level.Warning) { warn++; } else if (u.Level == Level.Notice) { notice++; }
                if (min == null || u.Remaining < min.Remaining) { min = u; }
                long? d = r ? c.RefDiffMax : c.DiffMax;
                long? g = grow == null ? null : (r ? grow.RefDiffMax : grow.DiffMax);
                if (d.HasValue && d.Value > 0 && (!g.HasValue || d > g)) { grow = c; }
            }
            if (min == null) { return head + "残りを計算できる対象がありません。"; }
            string t = head + "危険 " + danger + " 件、警告 " + warn + " 件、注意 " + notice + " 件。上限に最も近いのは " + min.Key + "（" + LaneTitle(min.LaneId) + "、残り " + N(min.Remaining) + " バイト）です。";
            if (grow != null) { t += "新版で最も増えたのは " + grow.Key + " です（+" + N(r ? grow.RefDiffMax : grow.DiffMax) + " バイト）。"; }
            return t;
        }

        private string AreaSummary()
        {
            Dictionary<string, int> area = new Dictionary<string, int>(StringComparer.Ordinal);
            Dictionary<string, long> from = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (Comparison c in run.Comparisons)
            {
                foreach (UnitResult u in new UnitResult[] { c.Focus, c.RefFocus })
                {
                    if (u == null || u.Area == null || !(u.State == State.TooLong || Level.Rank(u.Level) >= 2)) { continue; }
                    int n;
                    area.TryGetValue(u.Area, out n);
                    area[u.Area] = n + 1;
                    UnitResult w = Breakdown(c, u);
                    if (w != null) { foreach (Contribution k in w.Contributions) { if (k.File != Smap.Unmapped) { long v; from.TryGetValue(k.File, out v); from[k.File] = Math.Max(v, k.Bytes); } } }
                    break;
                }
            }
            if (area.Count == 0)
            {
                return "注意以上のメソッドで、場所を特定できたものはありません。";
            }
            List<string> a = new List<string>();
            foreach (KeyValuePair<string, int> k in area) { a.Add(k.Key + " " + k.Value + " 件"); }
            List<KeyValuePair<string, long>> f = new List<KeyValuePair<string, long>>(from);
            f.Sort(delegate(KeyValuePair<string, long> x, KeyValuePair<string, long> y) { return y.Value.CompareTo(x.Value); });
            List<string> t = new List<string>();
            for (int i = 0; i < f.Count && i < 2; i++) { t.Add(f[i].Key + "（" + N(f[i].Value) + " バイト分）"); }
            return string.Join("、", a.ToArray()) + "。" + (t.Count > 0 ? "命令が多い取込元: " + string.Join("、", t.ToArray()) + "。" : "");
        }

        private List<string> Gaps()
        {
            List<string> r = new List<string>();
            List<string> missing = new List<string>();
            foreach (Lane l in new Lane[] { run.OldLane, run.NewLane })
            {
                if (l == null || Ran(l)) { continue; }
                if (!l.Requested && l.StatusReason == "製品未指定")
                {
                    if (!run.Lanes.Exists(delegate(Lane x) { return x.Kind == Lane.Existing && x.Side == l.Side && x.Status != "失敗"; })) { missing.Add(l.Title); }
                }
                else { r.Add(l.Title + ": " + (l.StatusReason ?? l.Status).TrimEnd('。') + "。"); }
            }
            if (missing.Count > 0) { r.Insert(0, string.Join("、", missing.ToArray()) + " の ZIP が未指定です。比較には該当する ZIP または出所を確認できる既存 class が必要です。"); }
            if (!run.Options.Compile)
            {
                r.Add(run.Lanes.Exists(delegate(Lane l) { return l.Kind == Lane.Existing; })
                    ? "今回は既存の class やログを使いました。再コンパイルするには、信頼できる WAR と JDK 17 以上を指定してください。"
                    : Requirement);
            }
            foreach (Lane main in run.Lanes)
            {
                if (!Ran(main) && main.Kind != Lane.Existing)
                {
                    if (main.Kind == Lane.Estimate && main.Requested && main.StatusReason != null) { r.Add(main.Title + "　" + main.StatusReason); }
                    continue;
                }
                if (main.Kind == Lane.Existing && main.Status == "失敗") { r.Add(main.Title + " を読み込めませんでした。" + main.StatusReason); continue; }
                Dictionary<string, int> n = new Dictionary<string, int>(StringComparer.Ordinal);
                int total = 0;
                foreach (UnitResult u in main.Units.Values)
                {
                    if (u.State != State.Failed && u.State != State.Partial && u.State != State.NotMeasured) { continue; }
                    string k = u.State == State.Failed && u.Diagnostics.Count > 0 ? u.Diagnostics[0].Category : u.State;
                    int v;
                    n.TryGetValue(k, out v);
                    n[k] = v + 1;
                    total++;
                }
                if (total > 0)
                {
                    List<KeyValuePair<string, int>> w = new List<KeyValuePair<string, int>>(n);
                    w.Sort(delegate(KeyValuePair<string, int> a, KeyValuePair<string, int> b) { int x = b.Value.CompareTo(a.Value); return x != 0 ? x : string.CompareOrdinal(a.Key, b.Key); });
                    List<string> t = new List<string>();
                    foreach (KeyValuePair<string, int> k in w) { t.Add(k.Key + " " + k.Value + " 件"); }
                    r.Add(main.Title + " で測定を完了できなかった対象は " + total + " 件です（" + string.Join("、", t.ToArray()) + "）。対処方法は「08_エラー・未測定」を参照してください。");
                    if (n.ContainsKey(Classifier.Dependency) || n.ContainsKey(Classifier.Tld)) { r.Add("不足しているクラスや TLD を含む JAR を「追加依存 JAR」に指定し、再測定してください。"); }
                }
            }
            if (r.Count == 0) { r.Add("未測定・部分測定の対象はなく、上限超過以外のエラーもありません。上限超過の件数は下の集計表で確認できます。"); }
            return r;
        }

        private void TableHead(Sheet s, params string[] h) { TableHead(s, 26, s.Columns.Count, false, h); }

        /// <summary>columns は塗る列数。last なら、最後の見出しを右の空いた列まではみ出させる（説明文の列）。</summary>
        private void TableHead(Sheet s, double height, int columns, bool last, params string[] h)
        {
            s.Begin();
            CellStyle g = Head();
            g.Fill = Soft;
            g.Color = Ink;
            CellStyle open = g;
            open.H = 'l';
            open.Wrap = false;
            open.Border = null;
            for (int i = 0; i < columns; i++)
            {
                if (i < h.Length) { s.Text(h[i], last && i == h.Length - 1 ? open : g); }
                else { s.Blank(last ? open : g); }
            }
            s.End(height);
        }

        private void Totals(Sheet s)
        {
            TableHead(s, "測定方式／対象", "対象数", "完全測定", "完全測定率", "上限超過", "その他の失敗", "部分測定", "未測定", "対象外", "合計");
            bool alt = false;
            foreach (Lane l in run.Lanes)
            {
                foreach (bool tag in new bool[] { false, true })
                {
                    if (run.War == null) { continue; }
                    int target = run.War.Items.FindAll(delegate(SourceItem i) { return i.HiddenBy == null && (tag ? i.IsTag : i.IsPage); }).Count;
                    if (tag && target == 0) { continue; }
                    if (!l.Requested && tag) { continue; }
                    Dictionary<string, int> n = new Dictionary<string, int>(StringComparer.Ordinal);
                    foreach (string st in State.All) { n[st] = 0; }
                    foreach (UnitResult u in l.Units.Values) { if (u.Source != null && u.Source.HiddenBy == null && (tag ? u.Source.IsTag : u.Source.IsPage)) { n[u.State]++; } }
                    int sum = 0;
                    foreach (int v in n.Values) { sum += v; }
                    CellStyle c = Cell(alt);
                    c.Wrap = false;
                    CellStyle num = c.As(Count, 'r');
                    s.Begin();
                    s.Text(l.Title + (tag ? "・共有タグ" : "・ページ"), c);
                    s.Number(target, num);
                    s.Number(n[State.Measured], num);
                    s.Number(target == 0 ? (double?)null : (double)n[State.Measured] / target, c.As("0.0%", 'r'));
                    s.Number(n[State.TooLong], n[State.TooLong] > 0 ? Verdict(num, Level.Over).As(Count, 'r') : num);
                    s.Number(n[State.Failed], num);
                    s.Number(n[State.Partial], num);
                    s.Number(n[State.NotMeasured], num);
                    s.Number(n[State.Excluded], num);
                    s.Number(sum, sum == target ? num : num.AsBold());
                    s.End(13.2);
                    alt = !alt;
                }
            }
            bool any = false;
            TableHead(s, "危険度（ページ＋共有タグ）", Level.Over, Level.Danger, Level.Warning, Level.Notice, Level.Normal, Level.Unknown, "最小の残り");
            foreach (Lane l in run.Lanes)
            {
                if (!l.Requested || l.Units.Count == 0) { continue; }
                Dictionary<string, int> n = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (string v in Level.All) { n[v] = 0; }
                long? min = null;
                foreach (UnitResult u in l.Units.Values)
                {
                    if (u.State == State.Excluded) { continue; }
                    n[u.Level]++;
                    if (u.Remaining.HasValue && (!min.HasValue || u.Remaining < min)) { min = u.Remaining; }
                }
                CellStyle c = Cell(alt);
                c.Wrap = false;
                CellStyle num = c.As(Count, 'r');
                s.Begin();
                s.Text(l.Title, c);
                foreach (string v in Level.All) { s.Number(n[v], n[v] > 0 && Level.Rank(v) >= 2 ? Verdict(num, v).As(Count, 'r') : num); }
                s.Number(min, num);
                s.Blank(c);
                s.Blank(c);
                s.End(13.2);
                alt = !alt;
                any = true;
            }
            if (!any) { Lines(s, "メソッド長を測定していないため、危険度は判定できません。", CellStyle.Default, 0); }
        }

        /// <summary>同じ JSP を版ごとに重複させず、注目する版（製品なら新版、無ければ旧版）の値で並べる。</summary>
        private void Top10(Sheet s)
        {
            bool r = !product && reference;
            List<KeyValuePair<UnitResult, long?>> all = new List<KeyValuePair<UnitResult, long?>>();
            foreach (Comparison c in run.Comparisons)
            {
                UnitResult u = r ? c.RefFocus : c.Focus;
                if (u != null && u.Max.HasValue) { all.Add(new KeyValuePair<UnitResult, long?>(u, r ? c.RefDiffMax : c.DiffMax)); }
            }
            if (all.Count == 0)
            {
                // 由来不明の既存 class だけを測ったとき
                foreach (Lane l in run.Lanes) { if (l.Kind == Lane.Existing) { foreach (UnitResult u in l.Units.Values) { if (u.Max.HasValue) { all.Add(new KeyValuePair<UnitResult, long?>(u, null)); } } } }
            }
            if (all.Count > 0)
            {
                Section(s, "上限までの残りが少ない JSP（上位 10 件" + (r ? "・推定値" : "") + "）");
                TableHead(s, "測定方式", "残り", "最大メソッド", "使用率", "危険度", "旧版との差", "JSP");
            }
            all.Sort(delegate(KeyValuePair<UnitResult, long?> a, KeyValuePair<UnitResult, long?> b)
            {
                int x = a.Key.Remaining.Value.CompareTo(b.Key.Remaining.Value);
                x = x != 0 ? x : string.CompareOrdinal(a.Key.Key, b.Key.Key);
                return x != 0 ? x : string.CompareOrdinal(a.Key.LaneId, b.Key.LaneId);
            });
            for (int i = 0; i < all.Count && i < 10; i++)
            {
                UnitResult u = all[i].Key;
                CellStyle c = Cell(i % 2 == 1);
                c.Wrap = false;
                s.Begin();
                s.Text(LaneTitle(u.LaneId), c);
                s.Number(u.Remaining, c.As(Count, 'r'));
                s.Number(u.Max, c.As(Count, 'r'));
                s.Number(u.Usage, c.As(Percent, 'r'));
                s.Text(u.Level, Verdict(c, u.Level));
                s.Number(all[i].Value, c.As(Signed, 'r'));
                CellStyle path = c;
                path.Border = null;
                path.Fill = null;
                s.Text(u.Key + (u.State == State.Partial ? "（部分測定・観測最大値）" : ""), path.Link());
                LinkTo04(s, u.LaneId, u.Key);
                s.End(13.2);
            }
            if (all.Count > 0) { return; }
            foreach (Lane l in run.Lanes)
            {
                foreach (UnitResult u in l.Units.Values)
                {
                    if (u.State != State.TooLong) { continue; }
                    Lines(s, "上限超過を検出しました。最大メソッド長を取得できないため、残りバイト数の順位は表示できません。詳細は「08_エラー・未測定」で確認してください。", CellStyle.Default, 0);
                    return;
                }
            }
            Lines(s, "メソッド長を取得できなかったため、上限を超えるか判定できません。", CellStyle.Default, 0);
            // 原本の大きさはメソッド長と比例しない。手掛かりがほかに無いときだけ、参考と明記して載せる
            List<SourceItem> big = run.War.Items.FindAll(delegate(SourceItem x) { return x.IsPage && x.HiddenBy == null; });
            big.Sort(delegate(SourceItem a, SourceItem b) { int x = b.Length.CompareTo(a.Length); return x != 0 ? x : string.CompareOrdinal(a.Key, b.Key); });
            Section(s, "参考: 原本の大きい順（メソッド長の大小を示すものではない）");
            TableHead(s, "種別", "原本（バイト）", "JSP");
            for (int i = 0; i < big.Count && i < 10; i++)
            {
                CellStyle c = Cell(i % 2 == 1);
                c.Wrap = false;
                s.Begin();
                s.Text(big[i].Kind, c);
                s.Number(big[i].Length, c.As(Count, 'r'));
                CellStyle path = c;
                path.Border = null;
                path.Fill = null;
                s.Text(big[i].Key, path.Link());
                LinkTo04(s, null, big[i].Key);
                s.End(13.2);
            }
        }

        // ---- 02 ----

        private void PlanRows()
        {
            int r = 5;
            foreach (Comparison c in !product && reference ? refRanked : ranked) { rowOf02[c.Key] = r++; }
            r = 4;
            if (run.War == null) { return; }
            foreach (SourceItem s in run.War.Items)
            {
                bool any = false;
                if (s.HiddenBy == null && (s.IsPage || s.IsTag))
                {
                    foreach (Lane l in run.Lanes)
                    {
                        UnitResult u = l.Find(s.Key);
                        if (u == null || !l.Requested) { continue; }
                        rows04.Add(new KeyValuePair<SourceItem, UnitResult>(s, u));
                        rowOf04[l.Id + "\n" + s.Key] = r++;
                        any = true;
                    }
                }
                if (!any) { rows04.Add(new KeyValuePair<SourceItem, UnitResult>(s, null)); rowOf04["\n" + s.Key] = r++; }
            }
            foreach (Lane l in run.Lanes)
            {
                List<string> keys = new List<string>(l.Units.Keys);
                keys.Sort(StringComparer.Ordinal);
                foreach (string k in keys)
                {
                    if (l.Units[k].Source != null) { continue; }
                    rows04.Add(new KeyValuePair<SourceItem, UnitResult>(null, l.Units[k]));
                    rowOf04[l.Id + "\n" + k] = r++;
                }
            }
        }

        private void UnitCells(Sheet s, UnitResult u, CellStyle c, bool detail)
        {
            CellStyle num = c.As(Count, 'r');
            s.Text(u == null ? "—" : u.State, Verdict(c, u == null ? "" : u.State));
            s.Text(u == null ? "—" : u.Level, Verdict(c, u == null ? "" : u.Level));
            s.Number(u == null ? null : u.Max, num);
            s.Number(u == null ? null : u.Remaining, num);
            if (!detail) { return; }
            s.Number(u == null ? null : u.ServiceBytes, num);
            s.Number(u == null ? null : u.MainBytes, num);
            s.Text(u == null ? null : (u.MaxName ?? FailedMethod(u)), c);
        }

        private static string FailedMethod(UnitResult u)
        {
            Diagnostic d = u.State == State.TooLong ? u.Diagnostics.Find(delegate(Diagnostic x) { return x.Category == Classifier.MethodTooLong; }) : null;
            return d == null || d.Method == null ? null : "超過: " + d.Method;
        }

        /// <summary>
        /// 列グループの先頭列だけを常に表示し、残りを開閉できるようにする。
        /// 推定だけのときは推定値を先頭に表示し、実測値とは分ける。
        /// </summary>
        private void CompareSheet()
        {
            Sheet s = book.Add(S2);
            bool refFirst = !product && reference;
            List<string> g = new List<string>();
            Action<string, string[], double[]> group = delegate(string name, string[] heads, double[] widths)
            {
                for (int k = 0; k < heads.Length; k++) { s.Col(heads[k], widths[k], k == 0 || name == "対象" || name.StartsWith("判定", StringComparison.Ordinal) ? 0 : 1); g.Add(name); }
            };
            string[] side = { "測定状態", "危険度", "最大メソッド長", "残り", "_jspService", "主 class 全体", "最大メソッドの場所" };
            double[] sideW = { 13, 9, 10, 9, 11, 10.5, 32 };
            const string refTitle = "推定値（JDK の javac を使用）";
            Action judge = delegate { group("判定（製品 " + ov + " → " + nv + "）", new string[] { "優先区分", "新−旧 最大メソッド", "新 残り", "判定理由" }, new double[] { 15, 10.5, 9, 40 }); };
            Action refs = delegate
            {
                group(refTitle, new string[] { "推定の優先区分", "推定の差（新版 − 旧版）", "推定の判定理由", "8.1.0 測定状態", "8.1.0 危険度", "8.1.0 推定の最大メソッド長", "8.1.0 残り", "8.1.9 測定状態", "8.1.9 危険度", "8.1.9 推定の最大メソッド長", "8.1.9 残り" },
                    new double[] { 15, 13, 40, 13, 9, 10, 9, 13, 9, 10, 9 });
            };
            group("対象", new string[] { "順位", "対象パス" }, new double[] { 5.5, 36 });
            if (refFirst) { refs(); }
            else { judge(); }
            group("原本", new string[] { "原本（バイト）", "種別" }, new double[] { 10, 10 });
            if (!refFirst)
            {
                group("製品 " + ov, side, sideW);
                group("製品 " + nv, side, sideW);
                group("差の内訳（" + nv + " − " + ov + "）", new string[] { "新−旧 _jspService", "新−旧 主 class 全体", "最大メソッドの変更", "比較可否", "条件差（版を含む）" }, new double[] { 11, 11, 26, 28, 38 });
            }
            if (product && reference) { refs(); }
            Header(s, "差は " + nv + " − " + ov + " です。両版の値がそろった場合だけ計算します。上限の判定には最大メソッド長を使います。左上の [+]／[−] で列を開閉できます。", g.ToArray(), 2);
            int i = 0;
            foreach (Comparison c in refFirst ? refRanked : ranked)
            {
                CellStyle st = Cell(i % 2 == 1);
                List<string> h = new List<string>();
                s.Begin();
                s.Number(++i, st.As(Count, 'r'));
                h.Add(null);
                s.Text(c.Key, st.Link());
                h.Add(c.Key);
                UnitResult to = refFirst ? c.RefFocus : c.Focus;
                LinkTo04(s, to == null ? null : to.LaneId, c.Key);
                if (refFirst) { RefCells(s, c, st, h); }
                if (!refFirst)
                {
                    s.Text(c.PriorityLabel, Verdict(st, c.PriorityLabel));
                    s.Number(c.DiffMax, st.As(Signed, 'r').AsBold());
                    s.Number(c.New == null ? null : c.New.Remaining, st.As(Count, 'r'));
                    s.Text(c.Reason, st);
                    h.AddRange(new string[] { c.PriorityLabel, null, null, c.Reason });
                }
                s.Number(c.Source.Length, st.As(Count, 'r'));
                s.Text(c.Source.Kind, st);
                h.AddRange(new string[] { null, c.Source.Kind });
                if (!refFirst)
                {
                    foreach (UnitResult u in new UnitResult[] { c.Old, c.New })
                    {
                        UnitCells(s, u, st, true);
                        h.AddRange(new string[] { u == null ? null : u.State, u == null ? null : u.Level, null, null, null, null, u == null ? null : u.MaxName ?? FailedMethod(u) });
                    }
                    s.Number(c.DiffService, st.As(Signed, 'r'));
                    s.Number(c.DiffMain, st.As(Signed, 'r'));
                    s.Text(c.MaxMoved, st);
                    s.Text(c.CompareNote, st);
                    s.Text(c.Comparable ? Comparer.Brief(c.Conditions) : null, st);
                    h.AddRange(new string[] { null, null, c.MaxMoved, c.CompareNote, c.Comparable ? Comparer.Brief(c.Conditions) : null });
                }
                if (product && reference) { RefCells(s, c, st, h); }
                s.End(Height(s, h.ToArray(), 9));
            }
            if (i == 0) { Empty(s, run.War == null ? "WAR を開けなかったため、比較できません。" : "翻訳対象の JSP はありません。"); }
        }

        private void RefCells(Sheet s, Comparison c, CellStyle st, List<string> h)
        {
            string label = reference ? c.RefPriorityLabel : null;
            string reason = reference ? c.RefReason : null;
            s.Text(label, Verdict(st, label ?? ""));
            s.Number(c.RefDiffMax, st.As(Signed, 'r').AsBold());
            s.Text(reason, st);
            UnitCells(s, reference ? c.RefOld : null, st, false);
            UnitCells(s, reference ? c.RefNew : null, st, false);
            h.AddRange(new string[] { label, null, reason, c.RefOld == null ? null : c.RefOld.State, null, null, null, c.RefNew == null ? null : c.RefNew.State, null, null, null });
        }

        // ---- 03 ----

        private void PrioritySheet()
        {
            Sheet s = book.Add(S3);
            s.Col("区分", 9).Col("順位", 5.5).Col("対象パス", 36).Col("優先区分", 14).Col("調査理由", 46).Col("測定方式", 18).Col("該当メソッド", 32)
                .Col("箇所", 15).Col("最大メソッド長", 9.5).Col("残り", 8.5).Col("主な取込元（最大メソッド内の命令のバイト数・参考）", 40).Col("次に確認する箇所", 46);
            Header(s, "上限を超えた対象と、上限に近い対象を優先しています。「残り」はメソッド長の上限までのバイト数です。", null, 3);
            int n = 0;
            if (product) { n += Rows03(s, "実測", ranked, false, n); }
            if (reference) { n += Rows03(s, "推定", refRanked, true, n); }
            foreach (Comparison c in ranked)
            {
                bool any = product && c.Priority == 0 || reference && c.RefPriority == 0;
                if (!any && (product || reference)) { continue; }
                bool useRef = !(product && c.Priority == 0) && reference;
                UnitResult u = useRef ? Comparer.ReviewTarget(c.RefOld, c.RefNew) : Comparer.ReviewTarget(c.Old, c.New);
                Row03(s, "要確認", null, c, useRef ? c.RefPriorityLabel : c.PriorityLabel, useRef ? c.RefReason : c.Reason, u, n++ % 2 == 1);
            }
            if (n == 0) { Empty(s, "掲載する対象はありません。"); }
        }

        private int Rows03(Sheet s, string kind, List<Comparison> l, bool useRef, int offset)
        {
            int rank = 0;
            foreach (Comparison c in l)
            {
                int p = useRef ? c.RefPriority : c.Priority;
                if (p < 1 || p > 4) { continue; }
                rank++;
                Row03(s, kind, rank, c, useRef ? c.RefPriorityLabel : c.PriorityLabel, useRef ? c.RefReason : c.Reason, useRef ? c.RefFocus : c.Focus, (offset + rank - 1) % 2 == 1);
            }
            return rank;
        }

        private void Row03(Sheet s, string kind, int? rank, Comparison c, string label, string reason, UnitResult u, bool alt)
        {
            CellStyle st = Cell(alt);
            string from = Sources(c, u);
            string next = Next(c, u);
            string method = u == null ? null : u.MaxName ?? FailedMethod(u);
            string lane = u == null ? "—" : LaneTitle(u.LaneId);
            s.Begin();
            s.Text(kind, st.AsBold());
            s.Number(rank, st.As(Count, 'r'));
            s.Text(c.Key, st.Link());
            int row;
            if (rowOf02.TryGetValue(c.Key, out row)) { s.Link(S2, "B" + row); }
            s.Text(label, Verdict(st, label));
            s.Text(reason, st);
            s.Text(lane, st);
            s.Text(method, st);
            s.Text(u == null ? null : u.Area, st);
            s.Number(u == null ? null : u.Max, st.As(Count, 'r'));
            s.Number(u == null ? null : u.Remaining, st.As(Count, 'r'));
            s.Text(from, st);
            s.Text(next, st);
            s.End(Height(s, new string[] { null, null, c.Key, label, reason, lane, method, u == null ? null : u.Area, null, null, from, next }, 9));
        }

        /// <summary>上限超過で内訳がない場合に限り、同じ測定方式で成功したもう一方の版を参考にする。</summary>
        private static UnitResult Breakdown(Comparison c, UnitResult u)
        {
            if (u == null || u.Contributions.Count > 0 || u.State != State.TooLong) { return u; }
            UnitResult other = u == c.RefNew ? c.RefOld : u == c.RefOld ? c.RefNew : u == c.New ? c.Old : c.New;
            return other != null && other.State == State.Measured ? other : null;
        }

        private string Sources(Comparison c, UnitResult u)
        {
            UnitResult w = Breakdown(c, u);
            if (w == null || w.Contributions.Count == 0) { return null; }
            List<string> p = new List<string>();
            for (int i = 0; i < w.Contributions.Count && i < 4; i++)
            {
                Contribution k = w.Contributions[i];
                p.Add(k.File + " " + N(k.Bytes) + "（" + (100.0 * k.Bytes / w.Max.Value).ToString("0.0", CultureInfo.InvariantCulture) + "%）");
            }
            string note = w == u ? "" : "参考　" + LaneTitle(w.LaneId) + " の内訳\n";
            return note + string.Join("\n", p.ToArray());
        }

        private string Next(Comparison c, UnitResult u)
        {
            if (u == null) { return Requirement; }
            if (u.State == State.Failed || u.State == State.NotMeasured || u.State == State.Partial)
            {
                Diagnostic d = u.Diagnostics.Count > 0 ? u.Diagnostics[0] : null;
                string where = d != null && d.JspFile != null ? d.JspFile + (d.JspLine.HasValue ? " の " + d.JspLine + " 行目。" : "。") : "";
                return where + (d != null ? d.Advice : (u.State == State.NotMeasured ? "「08_エラー・未測定」の「対処・必要条件」を確認し、再測定してください。" : "不足している class を補ってください。"));
            }
            UnitResult w = Breakdown(c, u);
            string big = "";
            if (w != null)
            {
                Contribution k = w.Contributions.Find(delegate(Contribution x) { return x.File != Smap.Unmapped && x.Lines.Count > 0; });
                if (k != null)
                {
                    int best = 0;
                    long bytes = 0;
                    foreach (KeyValuePair<int, long> l in k.Lines) { if (l.Value > bytes) { best = l.Key; bytes = l.Value; } }
                    string range = k.Lines.Count == 1 ? "" : First(k) + "～" + Last(k) + " 行目のうち、";
                    big = (w == u ? "" : "参考　" + LaneTitle(w.LaneId) + " の結果では、") + k.File + " の " + range
                        + best + " 行目に約 " + N(bytes) + " バイト分の命令が対応します。";
                }
            }
            string how = u.Area != null && u.Area.StartsWith(Areas.Service, StringComparison.Ordinal) ? "_jspService を短くするには、静的 include を動的 include に変更する方法や、繰り返し部分をタグにまとめる方法があります。"
                : (u.Area != null && u.Area.StartsWith(Areas.Helper, StringComparison.Ordinal) ? "カスタムタグの本文を、入れ子のタグや固定文字列ごとに分割してください。"
                : (u.Area != null && u.Area.StartsWith(Areas.Tag, StringComparison.Ordinal) ? "このタグファイルの分割を検討してください。変更は利用するすべてのページに影響します。"
                : (u.Area != null && u.Area.StartsWith(Areas.Declared, StringComparison.Ordinal) ? "JSP 宣言部（<%! %>）のメソッドを Java クラスに移すことを検討してください。" : "このメソッドの生成元になった JSP の記述を確認してください。")));
            return big + how;
        }

        private static int First(Contribution c) { foreach (int k in c.Lines.Keys) { return k; } return 0; }
        private static int Last(Contribution c) { int r = 0; foreach (int k in c.Lines.Keys) { r = k; } return r; }

        // ---- 04 ----

        private void ListSheet()
        {
            Sheet s = book.Add(S4);
            s.Col("ID", 8).Col("完全パス（大小文字は WAR のとおり）", 40).Col("測定方式", 20).Col("測定状態", 12).Col("危険度", 8.5).Col("最大メソッド長", 9).Col("残り", 8.5).Col("使用率", 8)
                .Col("_jspService", 11).Col("最大メソッド", 32).Col("記述子", 26).Col("箇所", 15).Col("格納元", 20).Col("種別", 10).Col("原本（バイト）", 9.5)
                .Col("主クラス名", 32).Col("主 class（バイト）", 9.5).Col("class 数", 6.5).Col("class 合計（バイト）", 10).Col("既存 class との差", 10).Col("文字コード（BOM／宣言／web.xml）", 20).Col("翻訳単位の根拠", 34).Col("状態の詳細", 42).Col("測定・推定の根拠", 40);
            Header(s, "ファイルと測定方式ごとに 1 行で表示します。最大メソッド長は、そのファイルから生成された全クラスの中で最も長いメソッドの命令のバイト数です。残りは、65,535 バイトから最大メソッド長を引いた値です。", null, 2);
            int i = 0;
            foreach (KeyValuePair<SourceItem, UnitResult> r in rows04)
            {
                SourceItem x = r.Key;
                UnitResult u = r.Value;
                Lane l = u == null ? null : LaneOf(u.LaneId);
                CellStyle st = Cell(i++ % 2 == 1);
                CellStyle num = st.As(Count, 'r');
                string path = x == null ? u.Key : x.Display;
                string state = u != null ? u.State : (NotRun(x) ? State.NotMeasured : State.Excluded);
                string enc = x == null ? null : (x.Bom ?? "BOM なし") + "／" + (x.DeclaredEncoding ?? "宣言なし") + "／" + (x.ConfigEncoding ?? "指定なし");
                string detail = u != null ? u.Detail : (NotRun(x) ? Requirement : x.UnitReason);
                if (x != null && x.Notes.Count > 0) { detail = (detail == null ? "" : detail + "\n") + string.Join("\n", x.Notes.ToArray()); }
                string main = u == null || u.MainClass == null ? (u == null ? null : u.Fqcn) : u.MainClass.Name;
                string maxName = u == null ? null : u.MaxName == null ? FailedMethod(u) : u.MaxName + (u.MaxTies > 1 ? "（同じ長さが " + u.MaxTies + " 個）" : "");
                string basis = l == null ? null : l.BasisShort ?? l.Basis;
                s.Begin();
                s.Text(x == null ? "—" : x.Id, st);
                s.Text(path, st);
                s.Text(l == null ? "—" : l.Title, st);
                s.Text(state, Verdict(st, state));
                s.Text(u == null ? "—" : u.Level, Verdict(st, u == null ? "" : u.Level));
                s.Number(u == null ? null : u.Max, num);
                s.Number(u == null ? null : u.Remaining, num);
                s.Number(u == null ? null : u.Usage, st.As(Percent, 'r'));
                s.Number(u == null ? null : u.ServiceBytes, num);
                s.Text(maxName, u != null && u.MaxClass != null ? st.Link() : st);
                int row;
                if (u != null && u.MaxClass != null && rowOf05Plan(u.MaxClass, out row)) { s.Link(S5, "A" + row); }
                s.Text(u == null || u.MaxMethod == null ? null : u.MaxMethod.Descriptor, st);
                s.Text(u == null ? null : u.Area, st);
                s.Text(x == null ? "—" : x.Container, st);
                s.Text(x == null ? "—" : x.Kind, st);
                s.Number(x == null ? (double?)null : x.Length, num);
                s.Text(main, st);
                s.Number(u == null ? null : u.MainBytes, num);
                s.Number(u == null || u.Classes.Count == 0 ? (double?)null : u.Classes.Count, num);
                s.Number(u == null ? null : u.TotalBytes, num);
                s.Number(ExistingDiff(l, u), st.As(Signed, 'r'));
                s.Text(enc, st);
                s.Text(x == null ? null : x.UnitReason, st);
                s.Text(detail, st);
                s.Text(basis, st);
                s.End(Height(s, new string[] { null, path, l == null ? null : l.Title, state, null, null, null, null, null, maxName, u == null || u.MaxMethod == null ? null : u.MaxMethod.Descriptor, u == null ? null : u.Area,
                    x == null ? null : x.Container, x == null ? null : x.Kind, null, main, null, null, null, null, enc, x == null ? null : x.UnitReason, detail, basis }, 9));
            }
            if (i == 0) { Empty(s, run.War == null ? "WAR を開けなかったため、ファイルの一覧を取得できません。" : "WAR に JSP・タグ・断片はありません。"); }
        }

        private const string Requirement = "メソッド長は未測定です。信頼できる WAR でコンパイルを許可し、JDK 17 以上（推奨 21）を指定するか、既存の class を取り込んでください。";

        /// <summary>翻訳対象なのに、どの測定方式も実行していない。</summary>
        private static bool NotRun(SourceItem x) { return x.HiddenBy == null && (x.IsPage || x.IsTag); }

        /// <summary>再コンパイルの M − 既存 class の M。同じ版の既存生成物、無ければ WAR 内の事前コンパイル済みと比べる。</summary>
        private double? ExistingDiff(Lane l, UnitResult u)
        {
            if (l == null || l.Kind != Lane.Product || u == null || u.State != State.Measured) { return null; }
            foreach (Lane e in run.Lanes)
            {
                if (e.Kind != Lane.Existing || !(e.Id == "existWar" || (e.Side == l.Side && e.Side.Length > 0))) { continue; }
                UnitResult x = e.Find(u.Key);
                if (x != null && x.State == State.Measured) { return u.Max.Value - x.Max.Value; }
            }
            return null;
        }

        private bool rowOf05Plan(ClassRecord c, out int row) { return rowOf05.TryGetValue(c.Id, out row) || PlanClasses().TryGetValue(c.Id, out row); }

        private bool planned;

        private Dictionary<string, int> PlanClasses()
        {
            if (planned) { return rowOf05; }
            planned = true;
            int r = 4;
            foreach (ClassRecord c in AllClasses()) { rowOf05[c.Id] = r++; }
            return rowOf05;
        }

        private IEnumerable<ClassRecord> AllClasses()
        {
            foreach (Lane l in run.Lanes)
            {
                List<string> keys = new List<string>(l.Units.Keys);
                keys.Sort(StringComparer.Ordinal);
                foreach (string k in keys) { foreach (ClassRecord c in l.Units[k].Classes) { yield return c; } }
            }
        }

        // ---- 05 / 06 ----

        private void ClassSheet()
        {
            Sheet s = book.Add(S5);
            s.Col("クラス ID", 9.5).Col("完全修飾名", 44).Col("区分", 11).Col("測定方式", 20).Col("生成元", 36).Col("class（バイト）", 10).Col("うち SMAP（バイト）", 9.5).Col("版（major）", 7)
                .Col("最大メソッド長", 10).Col("メソッド数", 8).Col("解析状態", 10).Col("取得段階", 26).Col("対応根拠", 34).Col("SHA-256", 40);
            Header(s, "「class（バイト）」はクラスファイル全体のサイズです。上限の判定にはメソッドの命令長を使います。共有タグはページと別に集計します。", null, 2);
            int i = 0;
            foreach (ClassRecord c in AllClasses())
            {
                if (s.RowCount >= Sheet.MaxRows - 1)
                {
                    // 黙って打ち切らない。全件は元データにある
                    Empty(s, "Excel の行数の上限に達したため、残りの class は data\\result.json だけに記録しました。");
                    break;
                }
                CellStyle st = Cell(i++ % 2 == 1);
                long? max = null;
                int methods = 0;
                if (c.Parsed) { foreach (MethodInfo m in c.File.Methods) { methods++; if (m.CodeLength.HasValue && (!max.HasValue || m.CodeLength > max)) { max = m.CodeLength; } } }
                string parse = c.ParseState + (c.ParseError == null ? "" : ": " + c.ParseError);
                s.Begin();
                s.Text(c.Id, st);
                s.Text(c.Name, st);
                s.Text(c.Role, st);
                s.Text(LaneTitle(c.LaneId), st);
                s.Text(c.UnitKey, st.Link());
                LinkTo04(s, c.LaneId, c.UnitKey);
                s.Number(c.Bytes, st.As(Count, 'r'));
                s.Number(c.Parsed ? (double?)c.File.SmapBytes : null, st.As(Count, 'r'));
                s.Number(c.Parsed ? (double?)c.File.Major : null, st.As("0", 'r'));
                s.Number(max, st.As(Count, 'r'));
                s.Number(c.Parsed ? (double?)methods : null, st.As(Count, 'r'));
                s.Text(parse, Verdict(st, c.Parsed ? "" : State.Failed));
                s.Text(c.Stage, st);
                s.Text(c.Basis, st);
                s.Text(c.Sha256, st);
                s.End(Height(s, new string[] { null, c.Name, c.Role, LaneTitle(c.LaneId), c.UnitKey, null, null, null, null, null, parse, c.Stage, c.Basis, c.Sha256 }, 9));
            }
            if (i == 0) { Empty(s, "測定できた class はありません。"); }
        }

        private Sheet NewMethodSheet(int part)
        {
            Sheet s = book.Add(part == 1 ? S6 : S6 + "(" + part + ")");
            s.Col("クラス ID", 9.5).Col("メソッド名", 26).Col("記述子", 24).Col("メソッド長（バイト）", 12).Col("残り", 9).Col("使用率", 8.5).Col("判定", 8.5).Col("最大", 6)
                .Col("箇所", 18).Col("測定方式", 24).Col("生成元", 28).Col("版間差（新 − 旧）", 11).Col("版間の追加・消失", 13);
            Header(s, "メソッド長は、メソッドの命令のバイト数（code_length）です。abstract と native は対象外です。ページ内で最も長いメソッドすべてに ● を付けています。", null, 2);
            return s;
        }

        private void MethodSheet()
        {
            int part = 1;
            Sheet s = NewMethodSheet(part);
            int i = 0;
            foreach (Lane l in run.Lanes)
            {
                Lane other = l.Kind == Lane.Existing ? null : (l == run.OldLane ? run.NewLane : (l == run.NewLane ? run.OldLane : (l == run.RefOldLane ? run.RefNewLane : (l == run.RefNewLane ? run.RefOldLane : null))));
                bool isNew = l == run.NewLane || l == run.RefNewLane;
                List<string> keys = new List<string>(l.Units.Keys);
                keys.Sort(StringComparer.Ordinal);
                foreach (string k in keys)
                {
                    UnitResult u = l.Units[k];
                    UnitResult pair = other == null ? null : other.Find(k);
                    Dictionary<string, long> peer = pair != null && pair.State == State.Measured && u.State == State.Measured ? Index(pair) : null;
                    foreach (ClassRecord c in u.Classes)
                    {
                        if (!c.Parsed) { continue; }
                        foreach (MethodInfo m in c.File.Methods)
                        {
                            if (s.RowCount >= Sheet.MaxRows - 1) { s = NewMethodSheet(++part); }
                            CellStyle st = Cell(i++ % 2 == 1);
                            CellStyle num = st.As(Count, 'r');
                            s.Begin();
                            s.Text(c.Id, st);
                            s.Text(m.Name, st);
                            s.Text(m.Descriptor, st);
                            s.Number(m.CodeLength, num);
                            s.Number(m.CodeLength.HasValue ? (double?)(Thresholds.Limit - m.CodeLength.Value) : null, num);
                            s.Number(m.CodeLength.HasValue ? (double?)m.CodeLength.Value / Thresholds.Limit : null, st.As(Percent, 'r'));
                            string judge = m.CodeLength.HasValue ? run.Options.Thresholds.Judge(m.CodeLength.Value) : "対象外（Code なし）";
                            CellStyle v = Verdict(st, judge);
                            s.Text(judge, v);
                            CellStyle center = st.AsBold();
                            center.H = 'c';
                            s.Text(m.CodeLength.HasValue && m.CodeLength == u.Max ? "●" : null, center);
                            string area = Areas.Short(m.Name, c != u.MainClass, u.IsTag);
                            s.Text(area, st);
                            s.Text(l.Title, st);
                            s.Text(k, st);
                            long p;
                            string key = c.Name + "." + m.Key;
                            if (peer == null || !m.CodeLength.HasValue) { s.Blank(st); s.Text(other != null && m.CodeLength.HasValue && peer == null ? "比較不能" : null, st); }
                            else if (peer.TryGetValue(key, out p)) { s.Number(isNew ? m.CodeLength.Value - p : p - m.CodeLength.Value, st.As(Signed, 'r')); s.Text("両方にある", st); }
                            else { s.Blank(st); s.Text(isNew ? "新版側で追加" : "新版側で消失", st.AsBold()); }
                            s.End(Height(s, new string[] { null, m.Name, m.Descriptor, null, null, null, judge, null, area, l.Title, k }, 9));
                        }
                    }
                }
            }
            if (i == 0) { Empty(s, "測定できたメソッドはありません。"); }
        }

        private static Dictionary<string, long> Index(UnitResult u)
        {
            Dictionary<string, long> d = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (ClassRecord c in u.Classes) { if (c.Parsed) { foreach (MethodInfo m in c.File.Methods) { if (m.CodeLength.HasValue) { d[c.Name + "." + m.Key] = m.CodeLength.Value; } } } }
            return d;
        }

        // ---- 07 ----

        private void IncludeSheet()
        {
            Sheet s = book.Add(S7);
            s.Col("翻訳単位（最上位）", 34).Col("取込種別", 18).Col("書かれているファイル", 34).Col("参照行", 7).Col("記述", 28).Col("取込先", 34).Col("解決状態", 18)
                .Col("最大メソッド内の命令 bytes（参考）", 12).Col("件数", 6).Col("取込先を使う翻訳単位の数", 9).Col("判定根拠", 30).Col("備考", 40);
            Header(s, "静的 include の内容は親のメソッドに含まれます。動的 include、forward、タグファイルの呼び出し先は別に測定します。", null, 1);
            List<IncludeRel> all = Relations();
            Dictionary<string, HashSet<string>> users = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (IncludeRel r in all)
            {
                if (r.Child == null) { continue; }
                HashSet<string> h;
                if (!users.TryGetValue(r.Child, out h)) { users[r.Child] = h = new HashSet<string>(StringComparer.Ordinal); }
                h.Add(r.Unit);
            }
            int i = 0;
            foreach (IncludeRel r in all)
            {
                CellStyle st = Cell(i++ % 2 == 1);
                s.Begin();
                s.Text(r.Unit, st.Link());
                LinkTo04(s, r.LaneId, r.Unit);
                s.Text(r.Kind, st);
                s.Text(r.Parent, st);
                s.Number(r.Line, st.As("0", 'r'));
                s.Text(r.Spec, st);
                s.Text(r.Child, r.Kind == IncludeRel.TagFile ? st.Link() : st);
                if (r.Kind == IncludeRel.TagFile && r.Child != null) { LinkTo04(s, r.LaneId, r.Child); }
                s.Text(r.Resolution, Verdict(st, r.Resolution != null && r.Resolution.StartsWith("解決不能", StringComparison.Ordinal) || r.Resolution != null && r.Resolution.StartsWith("循環", StringComparison.Ordinal) ? State.Failed : ""));
                s.Number(r.Bytes, st.As(Count, 'r'));
                s.Number(r.Count, st.As(Count, 'r'));
                s.Number(r.Child == null ? (double?)null : users[r.Child].Count, st.As(Count, 'r'));
                s.Text(r.Basis, st);
                s.Text(r.Note, st);
                s.End(Height(s, new string[] { r.Unit, r.Kind, r.Parent, null, r.Spec, r.Child, r.Resolution, null, null, null, r.Basis, r.Note }, 9));
            }
            if (i == 0) { Empty(s, "取込関係はありません。"); }
        }

        /// <summary>同じ取込関係は実測、推定の順で一度だけ載せる。結果がなければ受動走査を使う。</summary>
        private List<IncludeRel> Relations()
        {
            List<IncludeRel> all = new List<IncludeRel>();
            HashSet<string> done = new HashSet<string>(StringComparer.Ordinal);
            List<Lane> order = new List<Lane>();
            foreach (Lane l in new Lane[] { run.NewLane, run.OldLane, run.RefNewLane, run.RefOldLane }) { if (l != null) { order.Add(l); } }
            foreach (Lane l in run.Lanes) { if (!order.Contains(l)) { order.Add(l); } }
            foreach (Lane l in order)
            {
                foreach (UnitResult u in l.Units.Values)
                {
                    if (u.Includes.Count == 0 || !done.Add(u.Key)) { continue; }
                    all.AddRange(u.Includes);
                }
            }
            if (run.War != null) { foreach (IncludeRel r in run.War.Passive) { if (!done.Contains(r.Unit)) { all.Add(r); } } }
            all.Sort(delegate(IncludeRel a, IncludeRel b)
            {
                int x = string.CompareOrdinal(a.Unit, b.Unit);
                if (x == 0) { x = string.CompareOrdinal(a.Parent, b.Parent); }
                if (x == 0) { x = (a.Line ?? 0).CompareTo(b.Line ?? 0); }
                return x != 0 ? x : string.CompareOrdinal(a.Spec, b.Spec);
            });
            return all;
        }

        // ---- 08 ----

        private void ErrorSheet()
        {
            Sheet s = book.Add(S8);
            s.Col("測定方式", 20).Col("対象", 34).Col("測定状態", 12).Col("分類", 17).Col("診断 ID", 24).Col("メソッド", 22).Col("原文（診断・理由）", 50).Col("処理段階", 16)
                .Col("JSP／断片", 26).Col("JSP 行", 6.5).Col("行の根拠", 22).Col("生成 Java", 20).Col("Java 行", 7).Col("対処・必要条件", 40).Col("詳細ログ", 24);
            Header(s, "「分類」と「対処・必要条件」で原因と次の作業を確認してください。上限超過は診断 ID やメッセージの内容から判定します。", null, 2);
            int i = 0;
            if (run.War != null && !run.Lanes.Exists(delegate(Lane l) { return l.Requested; }))
            {
                foreach (SourceItem x in run.War.Items)
                {
                    if (!NotRun(x)) { continue; }
                    Diagnostic d = new Diagnostic();
                    d.UnitKey = x.Key;
                    d.Phase = "—";
                    d.Category = State.NotMeasured;
                    d.Message = "コンパイルを実行していないため、メソッド長は未測定です。";
                    d.Advice = Requirement;
                    Row08(s, d, State.NotMeasured, i++);
                }
            }
            foreach (Lane l in run.Lanes)
            {
                if (!l.Requested) { continue; }
                List<string> keys = new List<string>(l.Units.Keys);
                keys.Sort(StringComparer.Ordinal);
                foreach (string k in keys)
                {
                    UnitResult u = l.Units[k];
                    if (u.State == State.Measured && u.Diagnostics.Count == 0) { continue; }
                    if (u.Diagnostics.Count == 0)
                    {
                        Diagnostic d = new Diagnostic();
                        d.LaneId = l.Id;
                        d.UnitKey = k;
                        d.Phase = "—";
                        d.Category = u.State;
                        d.Message = u.Detail;
                        d.Advice = u.State == State.Excluded ? "対処は不要です。" : (l.Kind == Lane.Existing
                            ? "対応する class と内部クラスがそろっているか、対応表のパスが正しいか確認してください。"
                            : "「09_実行条件」の状態と詳細ログを確認し、原因を解消して再実行してください。");
                        d.LogPath = u.LogPath;
                        Row08(s, d, u.State, i++);
                    }
                    foreach (Diagnostic d in u.Diagnostics) { Row08(s, d, u.State, i++); }
                }
            }
            foreach (Diagnostic d in run.Problems) { Row08(s, d, "—", i++); }
            if (i == 0) { Empty(s, "失敗・未測定・警告はありません。"); }
        }

        private void Row08(Sheet s, Diagnostic d, string state, int i)
        {
            CellStyle st = Cell(i % 2 == 1);
            string log = d.LogPath;
            if (log != null && run.OutputDir != null && log.StartsWith(run.OutputDir, StringComparison.OrdinalIgnoreCase)) { log = log.Substring(run.OutputDir.Length + 1); }
            s.Begin();
            s.Text(LaneTitle(d.LaneId), st);
            s.Text(d.UnitKey, st);
            s.Text(state, Verdict(st, state));
            s.Text(d.Category, d.Category == Classifier.MethodTooLong ? st.AsBold() : st);
            s.Text(d.Id, st);
            s.Text(d.Method, st);
            s.Text(d.Message, st);
            s.Text(d.Phase, st);
            s.Text(d.JspFile, st);
            s.Number(d.JspLine, st.As("0", 'r'));
            s.Text(d.LineBasis, st);
            s.Text(d.JavaFile, st);
            s.Number(d.JavaLine, st.As("0", 'r'));
            s.Text(d.Advice, st);
            s.Text(log, st);
            s.End(Height(s, new string[] { LaneTitle(d.LaneId), d.UnitKey, state, d.Category, d.Id, d.Method, d.Message, d.Phase, d.JspFile, null, d.LineBasis, d.JavaFile, null, d.Advice, log }, 9));
        }

        // ---- 09 ----

        private void ConditionSheet()
        {
            Sheet s = book.Add(S9);
            s.Col("分類", 22).Col("項目", 34).Col("値", 60).Col("出所・補足", 60);
            Header(s, "再現に必要な設定と未確認事項を示します。子プロセスに渡さなかった環境変数は名前のみ、対象の Jasper プロパティは設定値も記載します。", null, 2);
            int i = 0;
            Action<string, string, string, string> row = delegate(string a, string b, string c, string d)
            {
                CellStyle st = Cell(i++ % 2 == 1);
                s.Begin();
                s.Text(a, st.AsBold());
                s.Text(b, st);
                s.Text(c, st);
                s.Text(d, st);
                s.End(Height(s, new string[] { a, b, c, d }, 9));
            };
            row("ツール", "版", run.Options.ToolVersion, null);
            row("ツール", "実行 ID", run.RunId, null);
            row("ツール", "解析開始／集計完了", run.StartedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " ～ " + run.FinishedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                "所要 " + (run.FinishedAt - run.StartedAt).TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " 秒（JSON・Excel の出力時間を除く）");
            row("ツール", "測定方式", run.Options.ModeLabel, string.Join("\n", run.Options.ModeReasons.ToArray()));
            row("ツール", "しきい値", run.Options.Thresholds.Describe(), "割合は丸める前の値で判定しています。JVM の上限 65,535 バイトは変えられません。");
            row("ツール", "WAR 内コードの実行", run.Options.Compile ? "あり（WAR を信頼する指定で実行）" : "コンパイルなし（ファイル一覧の作成、既存 class・ログの読み取り）", "コンパイル中に、WAR 内のタグ検証クラスなどが動く可能性があります。別の JVM で実行しますが、完全な隔離ではありません。");
            foreach (KeyValuePair<string, string> e in run.Options.Environments) { row("実行環境", e.Key, e.Value, null); }
            row("WAR", "パス", run.Options.WarPath, "読み取り専用で開きました。");
            if (run.War != null)
            {
                row("WAR", "SHA-256", run.War.Sha256, run.WarUnchanged == true ? "調査の前後で変わっていません。" : (run.WarUnchanged == false ? "調査中に変更されました。もう一度調査してください。" : "調査後に変わっていないかは確認できませんでした。"));
                row("WAR", "大きさ／更新日時／エントリ数", N(run.War.Size) + " バイト／" + run.War.LastWrite.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "／" + N(run.War.EntryCount), null);
                row("WAR", "web.xml の版", run.War.Web.Version ?? "指定なし", run.War.Web.MetadataComplete ? "metadata-complete=\"true\"" : null);
                foreach (string n in run.War.Web.Notes) { row("WAR", "再現していない指定", n, null); }
            }
            if (product) { row("版間の条件差", "実測 " + ov + " → " + nv, run.Conditions, "条件が複数異なる場合、増減の原因は特定できません。"); }
            if (reference) { row("版間の条件差", "推定 " + ov + " → " + nv, run.RefConditions, "推定に使った設定の違い"); }
            foreach (Lane l in run.Lanes) { LaneRows(l, row); }
            foreach (Lane l in run.Lanes)
            {
                foreach (SettingTrial t in l.Trials)
                {
                    int other = t.Pages - t.Succeeded - t.Failed;
                    string counts = "JSP " + t.Pages + " 件: 成功 " + t.Succeeded + " 件、失敗 " + t.Failed + " 件" + (t.Regressions > 0 ? "（うち、変更なしなら成功するもの " + t.Regressions + " 件）" : "")
                        + (other > 0 ? "、未測定など " + other + " 件" : "");
                    string item = "設定の比較　" + t.Variant.Heading;
                    row(l.Title, item + (t.Status == "完了" ? "" : "　" + t.Status), counts + (t.Reason == null ? "" : "\n" + t.Reason),
                        t.Variant.Mask == 0 ? "上に挙げた JSP 設定のまま測定した結果です。ほかの組み合わせは、この結果と比べます。"
                            : t.SameAs != null ? "①②③の値が「" + (t.SameAs == JspVariant.All[0].Label ? JspVariant.All[0].Heading : t.SameAs) + "」と同じになるため、その結果を使いました。"
                            : t.Variant.Words("、") + (t.LogPath == null ? "" : "\nログ　" + Path.GetFileName(t.LogPath)));
                    if (t.Variant.Mask != 0) { foreach (string warning in t.Warnings) { row(l.Title, item + "　警告", warning, null); } }
                }
            }
            foreach (string u in run.Options.Unconfirmed) { row("未確認事項", "—", u, null); }
        }

        // ---- 10 ----

        private Lane OldTrials { get { Lane l = reference ? run.RefOldLane : run.OldLane; return l != null && l.Trials.Count > 0 ? l : null; } }
        private Lane NewTrials { get { Lane l = reference ? run.RefNewLane : run.NewLane; return l != null && l.Trials.Count > 0 ? l : null; } }

        private static SettingTrial TrialOf(Lane l, JspVariant v) { return l == null ? null : l.Trials.Find(delegate(SettingTrial t) { return t.Variant == v; }); }

        private string NoTrials()
        {
            return run.Options.SkipSettingComparison ? "「基準だけを測定する」（-SkipSettingComparison）が指定されたため、設定を変えた結果はありません。"
                : "設定を変えた結果はありません。比較するには、JDK と信頼できる WAR を指定してください。実測には対象版の EAP の ZIP も必要です。";
        }

        private Sheet NewSettingSheet(int part)
        {
            Lane main = NewTrials ?? OldTrials, other = NewTrials == null ? null : OldTrials;
            Sheet s = book.Add(part == 1 ? S10 : S10 + "(" + part + ")");
            string v = NewTrials != null || main == null ? nv : ov;
            s.Col("対象の JSP", 40).Col(v + " の結果のまとめ", 40);
            List<string> groups = new List<string> { null, null };
            foreach (Lane l in other == null ? new Lane[] { main } : new Lane[] { main, other })
            {
                string version = l == main ? v : ov;
                foreach (JspVariant x in JspVariant.All) { s.Col(version + "\n" + x.Heading, 11); groups.Add(version + " の最大メソッド長（バイト）"); }
                if (l == main && other != null) { s.Col(ov + " からの増減", 11); groups.Add("変更なし"); }
            }
            string note = "JSP・共有タグごとの最大メソッド長です。上限は 65,535 バイトです。「結果のまとめ」をクリックすると「" + S13 + "」の該当箇所に移動します。"
                + "\n「上限超過」と「エラー」は失敗です。濃い枠で囲んだ太字の数値は、その設定で失敗から成功に変わったことを示します。"
                + "\n① mapped-file=false　② generate-strings-as-char-arrays=true　③ tag-pooling=false　「①②」は両方を設定した結果です。設定の選び方は「" + S11 + "」にあります。";
            // 版の途中で改ページせず、旧版の 8 列をまとめて次のページに送る
            if (other != null) { s.BreakAfter = 2 + JspVariant.All.Length + 1; }
            Header(s, note, groups.ToArray(), 1);
            return s;
        }

        /// <summary>1 つの JSP について、設定を変えたときの成否と長さの変化を 1 文にする。</summary>
        /// <remarks>Key は並べる順番。設定で成否が変わるものを先に、設定と関係のない失敗を最後にする。</remarks>
        private KeyValuePair<int, string> SettingText(Lane lane, string key)
        {
            UnitResult unit = lane.Find(key);
            SettingResult basis = lane.Trials[0].Find(key);
            if (basis == null || !basis.Compiled.HasValue) { return new KeyValuePair<int, string>(6, "測定できていません"); }
            bool outside = basis.JspFileOnly;
            List<JspVariant> good = new List<JspVariant>(), bad = new List<JspVariant>();
            SettingTrial shortest = null;
            int known = 0, partial = 0;
            foreach (SettingTrial t in lane.Trials)
            {
                if (t.Variant.Mask == 0) { continue; }
                SettingResult r = t.Find(key);
                if (r == null || !r.Compiled.HasValue) { continue; }
                known++;
                if (r.Compiled.Value && !r.Complete) { partial++; }
                if (SettingRemedy.Fixes(t, basis, r)) { good.Add(t.Variant); }
                if (!r.Compiled.Value) { bad.Add(t.Variant); }
                if (r.Complete && (shortest == null || r.Max < shortest.Find(key).Max)) { shortest = t; }
            }
            int missing = JspVariant.All.Length - 1 - known;
            string s = (missing > 0 ? "（未測定 " + missing + " 通り）" : "") + (partial > 0 ? "（部分測定 " + partial + " 通り）" : "") + (reference ? "（推定）" : "");
            if (!basis.Compiled.Value)
            {
                if (outside) { return new KeyValuePair<int, string>(2, "失敗。jsp-file 専用で設定が効かない" + s); }
                if (good.Count == 0)
                {
                    string cause = basis.State == State.TooLong ? "メソッド長の上限超過" : unit != null && unit.Diagnostics.Count > 0 ? unit.Diagnostics[0].Category : "エラー";
                    return new KeyValuePair<int, string>(unit != null && SettingSummary.Limit(lane, unit, 0) ? 1 : 5, (bad.Count == JspVariant.All.Length - 1 ? "どの設定でも失敗（" : "変更前は失敗。改善を確認できず（") + cause + "）" + s);
                }
                // 部分集合で成功するものだけを残す（①で成功するなら、①②は挙げない）
                List<string> least = new List<string>();
                foreach (JspVariant v in good) { if (!good.Exists(delegate(JspVariant x) { return x != v && (x.Mask & v.Mask) == x.Mask; })) { least.Add(Pick(v)); } }
                return new KeyValuePair<int, string>(0, "成功に変わる: " + string.Join("、または ", least.ToArray()) + s);
            }
            if (outside) { return new KeyValuePair<int, string>(4, "成功。jsp-file 専用で設定は効かない" + s); }
            if (bad.Count > 0)
            {
                List<string> l = bad.ConvertAll(delegate(JspVariant v) { return v.Label; });
                return new KeyValuePair<int, string>(3, "いまは成功。" + string.Join("、", l.ToArray()) + " にすると失敗" + s);
            }
            long? change = shortest == null ? null : shortest.Find(key).DiffMax;
            string status = missing == 0 ? "どの設定でも成功" : known == 0 ? "変更前は成功" : "測定できた設定ではすべて成功";
            return new KeyValuePair<int, string>(4, status + (change < 0 ? (partial + missing == 0 ? "。最短は " : "。完全測定の範囲で最短は ") + shortest.Variant.Label + "（" + N(-change) + " バイト減）" : "") + s);
        }

        private void LengthCell(Sheet s, SettingResult r, SettingTrial trial, SettingResult basis, CellStyle st)
        {
            if (r == null || !r.Compiled.HasValue) { CellStyle x = st; x.H = 'c'; s.Text(State.NotMeasured, x); return; }
            if (!r.Compiled.Value)
            {
                bool over = r.State == State.TooLong;
                s.Text(over ? Level.Over : "エラー", Verdict(st, over ? Level.Over : State.Failed));
                return;
            }
            CellStyle n = st.As(Count, 'r');
            if (trial.Variant.Mask != 0 && SettingRemedy.Fixes(trial, basis, r)) { n = n.With(Soft).AsBold(); n.Border = Ink; }
            else if (trial.Variant.Mask == 0) { n = n.AsBold(); }
            if (r.Complete) { s.Number(r.Max, n); }
            else { n = st; n.H = 'r'; s.Text("一部 " + N(r.Max), n); }
        }

        private void SettingSheet(Sheet s)
        {
            Lane main = NewTrials ?? OldTrials, other = NewTrials == null ? null : OldTrials;
            int part = 1, count = 0;
            int reasonPart = 1;
            Sheet reasons = NewReasonSheet(reasonPart);
            if (main == null) { Empty(s, NoTrials()); Empty(reasons, NoTrials()); return; }
            List<KeyValuePair<Comparison, KeyValuePair<int, string>>> list = new List<KeyValuePair<Comparison, KeyValuePair<int, string>>>();
            foreach (Comparison c in reference ? refRanked : ranked) { list.Add(new KeyValuePair<Comparison, KeyValuePair<int, string>>(c, SettingText(main, c.Key))); }
            List<KeyValuePair<Comparison, string>> sorted = new List<KeyValuePair<Comparison, string>>();
            for (int k = 0; k <= 6; k++)
            {
                foreach (KeyValuePair<Comparison, KeyValuePair<int, string>> x in list) { if (x.Value.Key == k) { sorted.Add(new KeyValuePair<Comparison, string>(x.Key, x.Value.Value)); } }
            }
            foreach (KeyValuePair<Comparison, string> pair in sorted)
            {
                Comparison c = pair.Key;
                if (s.RowCount + 1 > Sheet.MaxRows) { s = NewSettingSheet(++part); }
                if (reasons.RowCount + (JspVariant.All.Length - 1) * (other == null ? 1 : 2) > Sheet.MaxRows)
                {
                    reasons = NewReasonSheet(++reasonPart);
                }
                CellStyle st = Cell(count++ % 2 == 1);
                string text = pair.Value;
                s.Begin();
                s.Text(c.Key, st.Link());
                LinkTo04(s, main.Id, c.Key);
                s.Text(text, (text.StartsWith("成功に変わる", StringComparison.Ordinal) ? st.AsBold() : st).Link());
                s.Link(reasons.Name, "A" + (reasons.RowCount + 1));
                foreach (Lane l in new Lane[] { main, other })
                {
                    if (l == null) { continue; }
                    ReasonRows(reasons, l, c.Key);
                    SettingResult basis = l.Trials[0].Find(c.Key);
                    foreach (JspVariant v in JspVariant.All) { SettingTrial t = TrialOf(l, v); LengthCell(s, t.Find(c.Key), t, basis, st); }
                    if (l == main && other != null) { s.Number(basis == null ? null : basis.DiffVersions, st.As(Signed, 'r')); }
                }
                s.End(Height(s, new string[] { c.Key, text }, 9));
            }
            if (count == 0) { Empty(s, "比較する JSP はありません。"); Empty(reasons, "比較する JSP はありません。"); }
        }

        // ---- 11 ----

        private const double LandscapeWidth = 196;

        private static CellStyle Plain(bool bold)
        {
            CellStyle s = CellStyle.Default;
            s.Bold = bold;
            return s;
        }

        private void RemedySheet()
        {
            Sheet s = book.Add(S11);
            SettingSummary m = run.Summary;
            bool compared = m != null && m.Outcomes.Count > 0;
            s.Col("対象の JSP", 40).Col("失敗の原因", 18).Col("設定で直るか", 12).Col("勧める設定", 30).Col("設定後の\nメソッド長", 11).Col("設定後の\n残り", 10);
            foreach (JspVariant v in JspVariant.All) { if (v.Mask != 0) { s.Col(v.Label, v.Overrides.Count == 3 ? 7 : 5.5); } }
            s.Col("次にすること", 40);
            s.TitleCols = 1;
            s.Paginate(68);
            CellStyle title = Plain(true);
            title.Size = 12;
            s.Begin();
            s.Text(nv + " で失敗した JSP の対策", title);
            s.End(20);
            if (reference) { CellStyle n = Plain(false); n.Color = Mid; s.Begin(); s.Text(EstimateNote, n); s.End(14); }

            Section(s, "1. 結論");
            List<string> answer = SettingConclusion();
            for (int i = 0; i < answer.Count; i++) { Lines(s, answer[i], Plain(i == 0), i == 0 ? 0 : 1, LandscapeWidth); }

            if (compared)
            {
                Section(s, "2. ①②③の意味");
                TableHead(s, 15, s.Columns.Count, true, "設定", "変更前の値", "設定の働きと注意点");
                Dictionary<string, bool> now = Now(m);
                for (int i = 0; i < JspVariant.Names.Length; i++)
                {
                    CellStyle c = Cell(i % 2 == 1);
                    s.Begin();
                    s.Text(JspVariant.Marks[i] + " " + JspVariant.Assignment(i), c.AsBold());
                    c.H = 'c';
                    s.Text(now == null ? "—" : now[JspVariant.Names[i]] ? "true" : "false", c);
                    s.Text(JspVariant.Meanings[i], Plain(false));
                    s.End(13.2);
                }

                Section(s, "3. 設定の組み合わせごとの結果（WAR 全体）");
                TableHead(s, 28, 6, false, "設定の組み合わせ", "判定", "成功に変わる件数", "成功した中で上限に最も近い対象", "その残り\n（バイト）", "新しく失敗する件数");
                for (int i = 0; i < m.Outcomes.Count; i++)
                {
                    SettingOutcome o = m.Outcomes[i];
                    bool first = o.Trial.Variant.Mask == 0;
                    string name = first ? "変更なし（" + (FromConfig(m.Lane) ? "指定した設定ファイルの値" : "製品の既定値") + "）" : o.Trial.Variant.Words("\n");
                    string judge = first ? "いまの状態" : Judge(m, o);
                    CellStyle c = Cell(i % 2 == 1);
                    CellStyle num = c.As(Count, 'r'), mid = judge == "全件成功" ? c.With(Soft).AsBold() : c;
                    mid.H = 'c';
                    s.Begin();
                    s.Text(name, o == m.Best ? c.AsBold() : c);
                    s.Text(judge + (o == m.Best ? "\n（推奨）" : ""), mid);
                    s.Number(first ? (double?)null : o.Fixed, num);
                    string near = o.Tightest == null ? "—" : o.Tightest.Key;
                    s.Text(near, c);
                    s.Number(o.Tightest == null ? null : (double?)o.Tightest.Remaining, num);
                    s.Number(first ? (double?)null : o.Broken.Count, num);
                    s.End(Height(s, new string[] { name, judge + (o == m.Best ? "\n（推奨）" : ""), null, near }, 9));
                }
                Lines(s, (m.Targets.Count > 0 ? "「成功に変わる件数」は、" + nv + " で失敗した " + m.Targets.Count + " 件のうち何件が成功するかです" + (m.Others.Count + m.Outside.Count > 0 ? "（構文エラーなど、設定とは別の原因の " + (m.Others.Count + m.Outside.Count) + " 件を除く）" : "") + "。" : "")
                    + "設定は servlet-container 全体に効くため、1 つの組み合わせを WAR 全体に使ったときの結果を示します。", Plain(false), 0, LandscapeWidth);

                Section(s, "4. 設定するコマンド（jboss-cli）");
                Lines(s, "適用する番号のコマンドだけを実行し、最後に :reload で設定を反映してください。", Plain(false), 0, LandscapeWidth);
                JspVariant all = JspVariant.All[JspVariant.All.Length - 1];
                string[] commands = all.Commands(m.Lane.Container).Split('\n');
                int? already = JspVariant.MaskOf(m.Lane.Settings);
                for (int i = 0; i < commands.Length; i++)
                {
                    bool done = already.HasValue && (already.Value & (1 << i)) != 0;
                    s.Begin();
                    s.Text(JspVariant.Marks[i] + (m.Best != null && m.Best.Trial.Variant.Has(i) ? "（推奨）" : done ? "（設定済み）" : ""), Plain(true));
                    s.Text(commands[i], Plain(false));
                    s.End(13.2);
                }
                s.Begin();
                s.Text("反映", Plain(true));
                s.Text(":reload", Plain(false));
                s.End(13.2);
            }

            Section(s, (compared ? "5. " : "2. ") + "失敗した JSP ごとの対策");
            if (compared) { Lines(s, "「勧める設定」は、WAR 全体に勧める設定で成功するならその設定、そうでなければこの JSP が成功する最も少ない設定です。○は成功、×は失敗、―は未測定です。", Plain(false), 0, LandscapeWidth); }
            s.Begin();
            List<string> heads = new List<string>();
            foreach (Sheet.Column c in s.Columns) { heads.Add(c.Header); s.Text(c.Header, Head()); }
            s.End(Math.Max(28, Height(s, heads.ToArray(), 9.6) + 4));
            s.HeaderRow = s.TitleTop = s.RowCount;
            s.FreezeCol = 1;
            s.Filter = true;

            List<SettingRemedy> list = new List<SettingRemedy>(run.Remedies);
            // 設定で直るもの、設定で直らない上限超過、別の原因の順に並べる
            Func<SettingRemedy, int> kind = delegate(SettingRemedy x) { return x.Best != null ? 0 : m != null && (m.Never.Contains(x.Failure) || m.Undecided.Contains(x.Failure)) ? 1 : m != null && m.Outside.Contains(x.Failure) ? 2 : 3; };
            list.Sort(delegate(SettingRemedy x, SettingRemedy y) { int d = kind(x).CompareTo(kind(y)); return d != 0 ? d : string.CompareOrdinal(x.Failure.Key, y.Failure.Key); });
            int row = 0;
            foreach (SettingRemedy remedy in list)
            {
                UnitResult u = remedy.Failure;
                SettingTrial best = remedy.Best;
                // 設定は WAR 全体で 1 つしか選べない。全体に勧める設定で成功するなら、JSP ごとに別の設定を挙げない
                if (best != null && m != null && m.Best != null && remedy.Candidates.Contains(m.Best.Trial.Variant.Label)) { best = m.Best.Trial; }
                SettingResult result = best == null ? null : best.Find(u.Key);
                string why = (u.State == State.TooLong ? "メソッド長の上限超過" : u.Diagnostics.Count == 0 ? u.State : u.Diagnostics[0].Category) + (u.FailedTag == null ? "" : "\n" + u.FailedTag);
                string cure = !compared ? "比較なし" : best != null ? "直る" : kind(remedy) == 2 ? "設定が効かない" : m != null && m.Undecided.Contains(u) ? "判定できない" : "直らない";
                string choice = best == null ? "—" : best.Variant.Words("\n");
                CellStyle st = Cell(row++ % 2 == 1);
                CellStyle center = best != null ? st.With(Soft).AsBold() : st;
                center.H = 'c';
                s.Begin();
                s.Text(u.Key, st.Link());
                LinkTo04(s, u.LaneId, u.Key);
                s.Text(why, u.State == State.TooLong ? st.AsBold() : st);
                s.Text(cure, center);
                s.Text(choice, st);
                s.Number(result == null ? null : result.Max, st.As(Count, 'r'));
                s.Number(result == null ? null : result.Remaining, st.As(Count, 'r'));
                foreach (JspVariant v in JspVariant.All)
                {
                    if (v.Mask == 0) { continue; }
                    SettingTrial t = TrialOf(remedy.Lane, v);
                    string mark = Mark(t == null ? null : t.Find(u.Key));
                    s.Text(mark, MarkStyle(st, mark));
                }
                string advice = remedy.AdviceFor(best);
                s.Text(advice, st);
                List<string> h = new List<string> { u.Key, why, cure, choice, null, null };
                for (int i = 1; i < JspVariant.All.Length; i++) { h.Add(null); }
                h.Add(advice);
                s.End(Height(s, h.ToArray(), 9));
            }
            if (row == 0) { Empty(s, Ran(run.NewLane) || Ran(run.RefNewLane) ? nv + " で失敗した JSP はありません。" : nv + " のコンパイル結果がありません。"); }
        }

        // ---- 12 ----

        private Sheet NewDetailSheet(int part)
        {
            Sheet s = book.Add(part == 1 ? S12 : S12 + "(" + part + ")");
            s.Col("対象の JSP", 34).Col("設定", 10);
            foreach (string version in new string[] { nv, ov })
            {
                s.Col(version + " 結果", 15).Col(version + " 最大メソッド長", 11).Col(version + " 変更なしとの差", 11).Col(version + " 残り", 11);
            }
            s.Col("版の差（" + nv + " − " + ov + "）", 11);
            foreach (string version in new string[] { nv, ov })
            {
                s.Col(version + " 最大メソッドの場所", 34).Col(version + " _jspService の長さ", 13).Col(version + " _jspService の差", 13)
                    .Col(version + " 主 class のサイズ", 13).Col(version + " 主 class の差", 13)
                    .Col(version + " class 合計サイズ", 13).Col(version + " class 合計の差", 13)
                    .Col(version + " 翻訳器が使った値（mapped-file / 文字列の配列化 / tag-pooling）", 24).Col(version + " 補足", 50);
            }
            Header(s, "「10_設定別比較」の元になった値です。1 行が、1 つの JSP と 1 つの設定の組み合わせです。長さとサイズの単位はバイト、差は「設定後 − 変更なし」です。\n① mapped-file=false　② generate-strings-as-char-arrays=true　③ tag-pooling=false", null, 2);
            return s;
        }

        private static string CompileLabel(SettingResult r)
        {
            if (r == null || !r.Compiled.HasValue) { return State.NotMeasured; }
            if (r.Compiled.Value) { return r.Complete ? "成功" : "成功（一部だけ測定）"; }
            return r.State == State.TooLong ? "失敗（上限超過）" : "失敗（エラー）";
        }

        private void SettingDetailSheet()
        {
            int part = 1, count = 0;
            Sheet s = NewDetailSheet(part);
            Lane old = OldTrials, newer = NewTrials;
            if (old == null && newer == null) { Empty(s, NoTrials()); return; }
            foreach (Comparison c in reference ? refRanked : ranked)
            {
                if (s.RowCount + JspVariant.All.Length > Sheet.MaxRows) { s = NewDetailSheet(++part); }
                foreach (JspVariant v in JspVariant.All)
                {
                    SettingTrial a = TrialOf(newer, v), b = TrialOf(old, v);
                    SettingResult[] pair = { a == null ? null : a.Find(c.Key), b == null ? null : b.Find(c.Key) };
                    CellStyle st = Cell(count++ % 2 == 1);
                    if (v.Mask == 0) { st = st.With(Soft).AsBold(); }
                    CellStyle num = st.As(Count, 'r'), diff = st.As(Signed, 'r');
                    List<string> h = new List<string> { c.Key, v.Heading };
                    s.Begin();
                    s.Text(c.Key, st.Link());
                    LinkTo04(s, (newer ?? old).Id, c.Key);
                    s.Text(v.Heading, st.AsBold());
                    foreach (SettingResult r in pair)
                    {
                        string label = (reference && r != null && r.Compiled.HasValue ? "推定" : "") + CompileLabel(r);
                        s.Text(label, Verdict(st, r == null ? "" : r.State));
                        s.Number(r == null ? null : r.Max, num);
                        s.Number(r == null ? null : r.DiffMax, diff.AsBold());
                        s.Number(r == null ? null : r.Remaining, num);
                        h.AddRange(new string[] { label, null, null, null });
                    }
                    s.Number(pair[0] == null ? null : pair[0].DiffVersions, diff);
                    h.Add(null);
                    CellStyle one = st;
                    one.Wrap = false;
                    foreach (SettingResult r in pair)
                    {
                        string flags = r == null ? null : JspVariant.Flags(r.Effective);
                        string method = r == null ? null : r.MaxName;
                        s.Text(method, st);
                        s.Number(r == null ? null : r.Service, num);
                        s.Number(r == null ? null : r.DiffService, diff);
                        s.Number(r == null ? null : r.Main, num);
                        s.Number(r == null ? null : r.DiffMain, diff);
                        s.Number(r == null ? null : r.Total, num);
                        s.Number(r == null ? null : r.DiffTotal, diff);
                        s.Text(flags, st);
                        // 長い診断文で行が高くなり、数値を見比べにくくなるのを防ぐ。全文は 08 にある
                        s.Text(r == null ? "測定していません。「" + S9 + "」を確認してください。" : r.Detail, one);
                        h.AddRange(new string[] { method, null, null, null, null, null, null, flags, null });
                    }
                    s.End(Height(s, h.ToArray(), 9));
                }
            }
            if (count == 0) { Empty(s, "比較する JSP はありません。"); }
        }

        // ---- 13 ----

        private Sheet NewReasonSheet(int part)
        {
            Sheet s = book.Add(part == 1 ? S13 : S13 + "(" + part + ")");
            s.Col("対象の JSP", 30).Col("版", 10).Col("設定", 9).Col("設定後の結果", 16)
                .Col("変更前", 12).Col("設定後", 12).Col("差", 11)
                .Col("最大メソッド長の変化", 39).Col("ほかの設定を固定して 1 つだけ追加したときの違い", 62);
            Header(s, "変更前・設定後は最大メソッド長（バイト）です。差は「設定後 − 変更前」で、マイナスなら短くなっています。両方を完全に測定できた場合だけ差を示します。"
                + "\n① 複数行をまとめて出力　② 文字配列で出力　③ タグの再利用を停止。右端は各設定を外した条件と比べます。効果が重なるため、各差は足し合わせられません。"
                + "\n「書き出し」は生成 Java 全体で固定文字列などを出力する文（out.write）の箇所数です。コードの変化は参考情報です。"
                + (reference ? "\n上限超過時に長さを推定できた場合は、その値も示します。" : ""), null, 3);
            return s;
        }

        private void ReasonRows(Sheet s, Lane lane, string key)
        {
            SettingResult basis = lane.Trials[0].Find(key);
            string version = lane.Side == "new" ? nv : ov;
            foreach (SettingTrial t in lane.Trials)
            {
                if (t.Variant.Mask == 0) { continue; }
                SettingResult r = t.Find(key);
                string result = (reference ? "推定・" : "") + CompileLabel(r);
                string summary = r == null ? "この条件では測定できませんでした。" : r.Explanation;
                string effects = r == null ? null : r.Effects;
                CellStyle st = Cell(s.RowCount % 2 == 1);
                CellStyle num = st.As(Count, 'r');
                s.Begin();
                s.Text(key, st.Link());
                LinkTo04(s, lane.Id, key);
                s.Text(version, st);
                s.Text(t.Variant.Label, st.AsBold());
                s.Text(result, Verdict(st, r == null ? "" : r.State));
                s.Number(DisplayLength(basis), num);
                s.Number(DisplayLength(r), num.AsBold());
                s.Number(r == null ? null : r.DiffMax, st.As(Signed, 'r'));
                s.Text(summary, st);
                s.Text(effects, st);
                s.End(Height(s, new string[] { key, version, null, result, null, null, null, summary, effects }, 9));
            }
        }

        private static long? DisplayLength(SettingResult r)
        {
            return r == null ? null : r.Complete ? r.Max : (long?)r.EstimatedOverLimit;
        }

        private void LaneRows(Lane l, Action<string, string, string, string> row)
        {
            string t = l.Title;
            row(t, "状態", l.Status + (l.StatusReason == null ? "" : "（" + l.StatusReason + "）"), l.Requested ? "所要 " + l.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " 秒" : null);
            if (!l.Requested) { return; }
            row(t, "測定・推定の根拠", l.Basis, l.Method);
            foreach (string w in l.Warnings) { row(t, "警告", w, null); }
            foreach (string e in l.Evidence) { row(t, "確認した事実", e, null); }
            if (l.Engine != null)
            {
                Dictionary<string, object> j = Json.Obj(Json.Get(l.Engine, "java"));
                row(t, "JDK", Json.Str(j, "runtime") + "（" + Json.Str(j, "vendor") + "、" + Json.Str(j, "vm") + "）", Json.Str(j, "home"));
                if (l.Kind == Lane.Estimate) { row(t, "推定に使ったもの", "JDK の javac と、engine\\estimate にある API の宣言", "Jastow、ECJ、Undertow、EAP の JAR は使っていません。"); }
                else { row(t, "Jastow／ECJ／Undertow", l.JastowVersion + "／" + l.EcjVersion + "／" + Json.Str(l.Engine, "undertowVersion"), "実際に読み込んだクラスから取得した版です。"); }
                foreach (object o in Json.List(l.Engine, "classes"))
                {
                    Dictionary<string, object> c = Json.Obj(o);
                    row(t, "読込み元: " + Json.Str(c, "role"), Json.Str(c, "error") ?? Json.Str(c, "jar"), Json.Str(c, "class") + "　" + (Json.Str(c, "Implementation-Version") ?? Json.Str(c, "Bundle-Version")) + "　SHA-256 " + Json.Str(c, "sha256"));
                }
                if (l.Kind != Lane.Estimate) { row(t, "実効モジュールパス", Json.Str(l.Engine, "moduleFinder"), "JBoss Modules がレイヤー、アドオン、オーバーレイを解決した結果です。"); }
            }
            foreach (Setting s in l.Settings)
            {
                string note = s.Origin + (s.Raw != null && s.Raw != s.Value ? "　記述: " + s.Raw : "") + (s.Note == null ? "" : "　" + s.Note);
                row(t, "JSP 設定: " + s.Name, (s.Value ?? "（未設定）") + (s.Applied ? "" : "（使いません）"), note + "　メソッド長への影響: " + JspSettings.Impact(s.Name));
            }
            foreach (KeyValuePair<string, Dictionary<string, object>> p in l.JspFileOptions)
            {
                List<string> diff = new List<string>();
                foreach (KeyValuePair<string, object> o in p.Value)
                {
                    if (o.Key == "ev" || o.Key == "servlet" || o.Key == "scratch-dir" || o.Key == "tag-hook" || o.Key == "ecj-messages") { continue; }
                    string mine = Convert.ToString(o.Value, CultureInfo.InvariantCulture).ToLowerInvariant();
                    if (l.Options == null || Convert.ToString(Json.Get(l.Options, o.Key), CultureInfo.InvariantCulture).ToLowerInvariant() != mine) { diff.Add(o.Key + "=" + mine); }
                }
                row(t, "JSP 設定（jsp-file のサーブレット " + p.Key + "）", diff.Count == 0 ? "上の JSP 設定と同じ値" : "上の JSP 設定と違う値: " + string.Join("、", diff.ToArray()),
                    "EAP は、web.xml の jsp-file のサーブレットにはサーバーの JSP 設定を渡しません。Jastow の既定値と、その servlet の init-param だけが効きます。");
            }
            foreach (string p in l.SystemProperties) { row(t, "システムプロパティ", p, "生成コードに影響する可能性のある Jasper の設定だけを使いました。"); }
            foreach (string p in l.ExtraJars) { row(t, "追加依存", p, null); }
            foreach (string p in l.ExtraModules) { row(t, "追加モジュール", p, null); }
            if (l.WebApp != null) { row(t, "Servlet の版（JSP の既定動作に影響）", Json.Str(l.WebApp, "servletVersion"), Json.Str(l.WebApp, "versionBasis")); }
            if (l.Stage != null) { row(t, "測定した段階", l.Stage, null); }
        }
    }

    // ============================================================================================
    // Xlsx: Excel ファイル（xlsx）の書出し
    // ============================================================================================

    /// <summary>セルの見た目。色は白・黒・灰だけを使う。</summary>
    public struct CellStyle : IEquatable<CellStyle>
    {
        public string Fill;      // RRGGBB。null は塗りなし
        public string Color;     // 文字色
        public bool Bold;
        public bool Underline;
        public double Size;
        public string Format;    // 表示形式。null は標準、"@" は文字列
        public char H;           // l c r
        public char V;           // t c
        public bool Wrap;
        public string Border;    // 罫線色。null は罫線なし
        public int Indent;

        public static CellStyle Default
        {
            get
            {
                CellStyle s = new CellStyle();
                s.Color = "000000";
                s.Size = 9;
                s.H = 'l';
                s.V = 't';
                return s;
            }
        }

        public CellStyle With(string fill) { CellStyle s = this; s.Fill = fill; return s; }
        public CellStyle AsBold() { CellStyle s = this; s.Bold = true; return s; }
        public CellStyle As(string format, char h) { CellStyle s = this; s.Format = format; s.H = h; s.Wrap = false; return s; }
        public CellStyle Link() { CellStyle s = this; s.Underline = true; return s; }

        public bool Equals(CellStyle o)
        {
            return Fill == o.Fill && Color == o.Color && Bold == o.Bold && Underline == o.Underline && Size == o.Size && Format == o.Format
                && H == o.H && V == o.V && Wrap == o.Wrap && Border == o.Border && Indent == o.Indent;
        }

        public override bool Equals(object o) { return o is CellStyle && Equals((CellStyle)o); }

        public override int GetHashCode()
        {
            int h = (Fill ?? "").GetHashCode() * 31 + (Color ?? "").GetHashCode();
            h = h * 31 + (Format ?? "").GetHashCode();
            h = h * 31 + (Border ?? "").GetHashCode();
            return h * 31 + (Bold ? 1 : 0) + (Underline ? 2 : 0) + (Wrap ? 4 : 0) + H * 8 + V * 1024 + (int)(Size * 10) + Indent * 7;
        }
    }

    /// <summary>Meiryo UI の文字幅を測り、折返し後の行数と行高を見積もる。</summary>
    public sealed class TextMeasure : IDisposable
    {
        public const string FontName = "Meiryo UI";
        private readonly Bitmap bitmap = new Bitmap(1, 1);
        private readonly Graphics g;
        private readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();
        private readonly Dictionary<string, Dictionary<char, float>> widths = new Dictionary<string, Dictionary<char, float>>();
        private readonly bool available;
        // 同じフォントの文字が続く間は、サイズの文字列化と辞書の再検索を省く。
        private double lastSize;
        private bool lastBold;
        private string lastKey;
        private Dictionary<char, float> lastWidths;
        private readonly StringFormat format = new StringFormat(StringFormat.GenericTypographic);

        public TextMeasure()
        {
            g = Graphics.FromImage(bitmap);
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
            using (Font f = new Font(FontName, 9f)) { available = string.Equals(f.Name, FontName, StringComparison.OrdinalIgnoreCase); }
        }

        public void Dispose()
        {
            foreach (Font f in fonts.Values) { f.Dispose(); }
            format.Dispose();
            g.Dispose();
            bitmap.Dispose();
        }

        internal float CharWidth(char c, double size, bool bold)
        {
            if (lastWidths == null || lastSize != size || lastBold != bold)
            {
                lastSize = size;
                lastBold = bold;
                lastKey = size.ToString("R", CultureInfo.InvariantCulture) + (bold ? "b" : "");
                if (!widths.TryGetValue(lastKey, out lastWidths)) { widths[lastKey] = lastWidths = new Dictionary<char, float>(); }
            }
            float w;
            if (lastWidths.TryGetValue(c, out w)) { return w; }
            float em = (float)(size * 96 / 72);
            if (!available) { w = c < 0x2E80 && !(c >= 0x2000 && c < 0x2C00) ? em * 0.62f : em * 1.02f; }
            else
            {
                Font f;
                if (!fonts.TryGetValue(lastKey, out f)) { fonts[lastKey] = f = new Font(FontName, em, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel); }
                w = g.MeasureString(c.ToString(), f, 1000, format).Width;
            }
            lastWidths[c] = w;
            return w;
        }

        public float Width(string s, double size, bool bold)
        {
            float w = 0;
            foreach (char c in s) { w += CharWidth(c, size, bold); }
            return w;
        }

        /// <summary>
        /// 列幅（Excel の単位）で折り返したときの行数。Excel と同じく英数字の語は途中で切らず、次の行へ送る。
        /// 印刷時は文字が広がるため余裕を見る。
        /// </summary>
        public int Lines(string s, double columnWidth, double size, bool bold)
        {
            double usable = Math.Max(10, columnWidth * 7 - 4);
            int lines = 0;
            foreach (string p in s.Replace("\r\n", "\n").Split('\n'))
            {
                double x = 0;
                int n = 1;
                int i = 0;
                while (i < p.Length)
                {
                    int end = i + 1;
                    if (p[i] > ' ' && p[i] < 0x7F) { while (end < p.Length && p[end] > ' ' && p[end] < 0x7F) { end++; } }
                    double w = 0;
                    for (int k = i; k < end; k++) { w += CharWidth(p[k], size, bold) * 1.10; }
                    if (w > usable)
                    {
                        // 1 行に収まらない長い語は、文字単位で切れる
                        if (x > 0) { n++; x = 0; }
                        for (int k = i; k < end; k++)
                        {
                            double c = CharWidth(p[k], size, bold) * 1.10;
                            if (x + c > usable && x > 0) { n++; x = 0; }
                            x += c;
                        }
                    }
                    else
                    {
                        if (x + w > usable && x > 0) { n++; x = 0; }
                        x += w;
                    }
                    i = end;
                }
                lines += n;
            }
            return lines;
        }

        public static double LineHeight(double size) { return size * 1.45; }
    }

    /// <summary>シート 1 枚。行を追加するたびに一時ファイルへ書き出すので、行数が多くてもメモリを使い切らない。</summary>
    public sealed class Sheet
    {
        public const int MaxRows = 1048576;
        public const int MaxLinks = 60000;

        public sealed class Column
        {
            public double Width;
            public int Outline;
            public string Header;
        }

        public readonly string Name;
        public readonly List<Column> Columns = new List<Column>();
        public int FreezeRow;
        public int FreezeCol;
        public int HeaderRow;
        public bool Filter;
        public bool Landscape = true;
        public bool FitOnePage;
        /// <summary>FitOnePage のときの縦のページ数。</summary>
        public int FitTall = 1;
        /// <summary>印刷の各ページで繰り返す見出しの先頭行。</summary>
        public int TitleTop = 1;
        public bool FitWidth = true;
        public int Scale = 100;
        public List<int> ColumnBreaks = new List<int>();
        /// <summary>0 でなければ、印刷の改ページをこの列の後だけに置く。</summary>
        public int BreakAfter;
        public int TitleCols;
        public string FooterNote;
        public int RowCount { get { return row; } }
        public int CellCount;
        public readonly List<string[]> Links = new List<string[]>();

        internal readonly string TempFile;
        private readonly StreamWriter w;
        private readonly Workbook book;
        private int row;
        private int col;
        private StringBuilder cells;

        internal Sheet(Workbook book, string name, string temp)
        {
            this.book = book;
            Name = name;
            TempFile = temp;
            w = new StreamWriter(temp, false, new UTF8Encoding(false), 1 << 16);
        }

        internal void Close() { w.Dispose(); }

        public Sheet Col(string header, double width) { return Col(header, width, 0); }

        public Sheet Col(string header, double width, int outline)
        {
            Column c = new Column();
            c.Header = header;
            c.Width = width;
            c.Outline = outline;
            Columns.Add(c);
            return this;
        }

        /// <summary>
        /// 読める大きさ（scale %）を保ったまま A4 横に分割する。見出し列は各ページに繰り返されるので、その幅も見込む。
        /// 1 ページに収まるときは改ページを入れない。
        /// </summary>
        public void Paginate(int scale)
        {
            FitWidth = false;
            Scale = scale;
            ColumnBreaks.Clear();
            // A4 横の印字幅は、Meiryo UI・倍率 68% の実測で列幅の合計およそ 204 文字分。端数で 1 列だけこぼれないよう少し余裕を取る
            double usable = 202.0 * 68 / scale;
            double title = 0;
            for (int i = 0; i < TitleCols; i++) { title += Columns[i].Width; }
            double x = title;
            for (int i = TitleCols; i < Columns.Count; i++)
            {
                double w = Columns[i].Width;
                if (x + w > usable && x > title) { ColumnBreaks.Add(i); x = title; }
                x += w;
            }
        }

        public static string Letter(int c)
        {
            string s = "";
            while (c > 0) { s = (char)('A' + (c - 1) % 26) + s; c = (c - 1) / 26; }
            return s;
        }

        public int Begin()
        {
            row++;
            col = 0;
            cells = new StringBuilder();
            return row;
        }

        public void Skip() { col++; }

        public void Blank(CellStyle s)
        {
            col++;
            cells.Append("<c r=\"").Append(Letter(col)).Append(row).Append("\" s=\"").Append(book.StyleId(s)).Append("\"/>");
            CellCount++;
        }

        /// <summary>文字列。外部由来の値も必ず文字列型で書き、数式としては解釈させない。</summary>
        public void Text(string value, CellStyle s)
        {
            if (string.IsNullOrEmpty(value)) { Blank(s); return; }
            col++;
            char f = value[0];
            bool quote = f == '=' || f == '+' || f == '-' || f == '@';
            cells.Append("<c r=\"").Append(Letter(col)).Append(row).Append("\" s=\"").Append(book.StyleId(s, quote)).Append("\" t=\"s\"><v>")
                .Append(book.StringId(value)).Append("</v></c>");
            CellCount++;
        }

        public void Number(double? value, CellStyle s)
        {
            if (!value.HasValue) { Blank(s); return; }
            col++;
            cells.Append("<c r=\"").Append(Letter(col)).Append(row).Append("\" s=\"").Append(book.StyleId(s)).Append("\"><v>")
                .Append(value.Value.ToString("R", CultureInfo.InvariantCulture)).Append("</v></c>");
            CellCount++;
        }

        /// <summary>同じブックの中へのリンクを、直前に書いたセルに付ける。</summary>
        public void Link(string sheet, string cell)
        {
            if (Links.Count >= MaxLinks) { return; }
            Links.Add(new string[] { Letter(col) + row.ToString(CultureInfo.InvariantCulture), "'" + sheet.Replace("'", "''") + "'!" + cell });
        }

        public void End(double height)
        {
            if (row > MaxRows) { throw new InvalidOperationException("Excel の行数上限を超えた: " + Name); }
            w.Write("<row r=\"");
            w.Write(row.ToString(CultureInfo.InvariantCulture));
            if (height > 0)
            {
                w.Write("\" ht=\"");
                w.Write(Math.Min(409, Math.Round(height, 2)).ToString("R", CultureInfo.InvariantCulture));
                w.Write("\" customHeight=\"1");
            }
            w.Write("\">");
            w.Write(cells.ToString());
            w.Write("</row>");
            cells = null;
        }
    }

    /// <summary>マクロなしの .xlsx を Open XML で直接作る。</summary>
    public sealed class Workbook : IDisposable
    {
        public const int MaxCellChars = 32767;
        private readonly string tempDir;
        private readonly List<Sheet> sheets = new List<Sheet>();
        private readonly Dictionary<string, int> stringIds = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly List<string> strings = new List<string>();
        private long stringRefs;
        private readonly Dictionary<CellStyle, int> styleIds = new Dictionary<CellStyle, int>();
        private readonly List<KeyValuePair<CellStyle, bool>> styles = new List<KeyValuePair<CellStyle, bool>>();
        private readonly Dictionary<CellStyle, int> quotedIds = new Dictionary<CellStyle, int>();
        public readonly TextMeasure Measure = new TextMeasure();
        public string Title = "";

        /// <summary>ヘッダーは書式を含めて 255 文字まで。超えると Excel がファイルを壊れていると判断するため、長い WAR 名を縮める。</summary>
        private string HeaderTitle() { return Title.Length <= 100 ? Title : Title.Substring(0, char.IsHighSurrogate(Title[98]) ? 98 : 99) + "…"; }
        public int Truncated;

        public Workbook(string tempDir)
        {
            this.tempDir = tempDir;
            Directory.CreateDirectory(tempDir);
            StyleId(CellStyle.Default);
        }

        public List<Sheet> Sheets { get { return sheets; } }

        public Sheet Add(string name)
        {
            foreach (Sheet s in sheets) { if (string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)) { throw new ArgumentException("シート名が重複: " + name); } }
            Sheet n = new Sheet(this, name, Path.Combine(tempDir, "sheet" + (sheets.Count + 1) + ".tmp"));
            sheets.Add(n);
            return n;
        }

        public void Dispose()
        {
            // Build の途中で失敗したときも一時ファイルのハンドルを解放する。
            foreach (Sheet s in sheets) { s.Close(); }
            Measure.Dispose();
        }

        internal int StyleId(CellStyle s) { return StyleId(s, false); }

        internal int StyleId(CellStyle s, bool quote)
        {
            Dictionary<CellStyle, int> d = quote ? quotedIds : styleIds;
            int id;
            if (!d.TryGetValue(s, out id)) { d[s] = id = styles.Count; styles.Add(new KeyValuePair<CellStyle, bool>(s, quote)); }
            return id;
        }

        internal int StringId(string s)
        {
            stringRefs++;
            if (s.Length > MaxCellChars)
            {
                const string mark = "\n…（長いため省略。全文はデータ JSON とログを参照）";
                int cut = MaxCellChars - mark.Length;
                if (char.IsHighSurrogate(s[cut - 1])) { cut--; }
                s = s.Substring(0, cut) + mark;
                Truncated++;
            }
            int id;
            if (!stringIds.TryGetValue(s, out id)) { stringIds[s] = id = strings.Count; strings.Add(s); }
            return id;
        }

        /// <summary>XML に書けない文字を Open XML の _xHHHH_ 表記に変える。改行は LF に揃える。</summary>
        public static string Escape(string s)
        {
            StringBuilder b = new StringBuilder(s.Length + 16);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                switch (c)
                {
                    case '&': b.Append("&amp;"); continue;
                    case '<': b.Append("&lt;"); continue;
                    case '>': b.Append("&gt;"); continue;
                    case '"': b.Append("&quot;"); continue;
                    case '\r': if (i + 1 < s.Length && s[i + 1] == '\n') { continue; } b.Append('\n'); continue;
                    case '\n': case '\t': b.Append(c); continue;
                    default: break;
                }
                if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { b.Append(c).Append(s[++i]); continue; }
                if (c < 0x20 || c >= 0xFFFE || char.IsSurrogate(c)) { b.Append("_x").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture)).Append('_'); continue; }
                // 元の文字列に「_x0041_」のような並びがあると制御文字の表記と解釈されるため、先頭の _ を退避する
                if (c == '_' && i + 6 < s.Length && s[i + 1] == 'x' && s[i + 6] == '_' && Hex(s, i + 2)) { b.Append("_x005F_"); continue; }
                b.Append(c);
            }
            return b.ToString();
        }

        private static bool Hex(string s, int at)
        {
            for (int i = 0; i < 4; i++) { if (!Uri.IsHexDigit(s[at + i])) { return false; } }
            return true;
        }

        public void Save(string path)
        {
            foreach (Sheet s in sheets) { s.Close(); }
            string part = path + ".part";
            using (FileStream f = new FileStream(part, FileMode.Create, FileAccess.Write))
            using (ZipArchive z = new ZipArchive(f, ZipArchiveMode.Create))
            {
                Put(z, "[Content_Types].xml", ContentTypes());
                Put(z, "_rels/.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
                    + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>"
                    + "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties\" Target=\"docProps/core.xml\"/>"
                    + "<Relationship Id=\"rId3\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/extended-properties\" Target=\"docProps/app.xml\"/></Relationships>");
                Put(z, "docProps/core.xml", "<cp:coreProperties xmlns:cp=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:dcterms=\"http://purl.org/dc/terms/\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><dc:title>"
                    + Escape(Title) + "</dc:title><dc:creator>JspAudit</dc:creator><dcterms:created xsi:type=\"dcterms:W3CDTF\">" + DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) + "</dcterms:created></cp:coreProperties>");
                Put(z, "docProps/app.xml", "<Properties xmlns=\"http://schemas.openxmlformats.org/officeDocument/2006/extended-properties\"><Application>JspAudit</Application></Properties>");
                Put(z, "xl/workbook.xml", WorkbookXml());
                StringBuilder rels = new StringBuilder("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
                for (int i = 1; i <= sheets.Count; i++)
                {
                    rels.Append("<Relationship Id=\"rId").Append(i).Append("\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet").Append(i).Append(".xml\"/>");
                }
                rels.Append("<Relationship Id=\"rId").Append(sheets.Count + 1).Append("\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>");
                rels.Append("<Relationship Id=\"rId").Append(sheets.Count + 2).Append("\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/sharedStrings\" Target=\"sharedStrings.xml\"/></Relationships>");
                Put(z, "xl/_rels/workbook.xml.rels", rels.ToString());
                Put(z, "xl/styles.xml", StylesXml());
                WriteStrings(z);
                for (int i = 0; i < sheets.Count; i++) { WriteSheet(z, i); }
            }
            File.Move(part, path);
            foreach (Sheet s in sheets) { File.Delete(s.TempFile); }
        }

        private const string Head = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n";

        private static void Put(ZipArchive z, string name, string xml)
        {
            using (StreamWriter w = new StreamWriter(z.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false))) { w.Write(Head); w.Write(xml); }
        }

        private string ContentTypes()
        {
            StringBuilder b = new StringBuilder("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/>");
            b.Append("<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>");
            for (int i = 1; i <= sheets.Count; i++) { b.Append("<Override PartName=\"/xl/worksheets/sheet").Append(i).Append(".xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>"); }
            b.Append("<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>");
            b.Append("<Override PartName=\"/xl/sharedStrings.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sharedStrings+xml\"/>");
            b.Append("<Override PartName=\"/docProps/core.xml\" ContentType=\"application/vnd.openxmlformats-package.core-properties+xml\"/>");
            b.Append("<Override PartName=\"/docProps/app.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.extended-properties+xml\"/></Types>");
            return b.ToString();
        }

        private string WorkbookXml()
        {
            StringBuilder b = new StringBuilder("<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><bookViews><workbookView xWindow=\"0\" yWindow=\"0\" windowWidth=\"28800\" windowHeight=\"15000\" tabRatio=\"850\"/></bookViews><sheets>");
            for (int i = 0; i < sheets.Count; i++) { b.Append("<sheet name=\"").Append(Escape(sheets[i].Name)).Append("\" sheetId=\"").Append(i + 1).Append("\" r:id=\"rId").Append(i + 1).Append("\"/>"); }
            b.Append("</sheets><definedNames>");
            StringBuilder filters = new StringBuilder();
            StringBuilder areas = new StringBuilder();
            StringBuilder titles = new StringBuilder();
            for (int i = 0; i < sheets.Count; i++)
            {
                Sheet s = sheets[i];
                string q = "'" + Escape(s.Name.Replace("'", "''")) + "'!";
                if (s.Filter) { filters.Append("<definedName name=\"_xlnm._FilterDatabase\" localSheetId=\"").Append(i).Append("\" hidden=\"1\">").Append(q).Append("$A$").Append(s.HeaderRow).Append(":$").Append(Sheet.Letter(s.Columns.Count)).Append('$').Append(Math.Max(s.RowCount, s.HeaderRow)).Append("</definedName>"); }
                if (s.RowCount > 0) { areas.Append("<definedName name=\"_xlnm.Print_Area\" localSheetId=\"").Append(i).Append("\">").Append(q).Append("$A$1:$").Append(Sheet.Letter(s.Columns.Count)).Append('$').Append(s.RowCount).Append("</definedName>"); }
                if (s.HeaderRow > 0 && !s.FitOnePage)
                {
                    titles.Append("<definedName name=\"_xlnm.Print_Titles\" localSheetId=\"").Append(i).Append("\">");
                    if (s.TitleCols > 0) { titles.Append(q).Append("$A:$").Append(Sheet.Letter(s.TitleCols)).Append(','); }
                    titles.Append(q).Append('$').Append(s.TitleTop).Append(":$").Append(s.HeaderRow).Append("</definedName>");
                }
            }
            // definedName は名前順に並べる（Excel の出力と同じ）
            b.Append(filters).Append(areas).Append(titles).Append("</definedNames><calcPr calcId=\"191029\"/></workbook>");
            return b.ToString().Replace("<definedNames></definedNames>", "");
        }

        private string StylesXml()
        {
            List<string> fonts = new List<string>();
            List<string> fills = new List<string> { "<fill><patternFill patternType=\"none\"/></fill>", "<fill><patternFill patternType=\"gray125\"/></fill>" };
            List<string> borders = new List<string> { "<border><left/><right/><top/><bottom/><diagonal/></border>" };
            List<string> formats = new List<string>();
            StringBuilder xfs = new StringBuilder();
            foreach (KeyValuePair<CellStyle, bool> p in styles)
            {
                CellStyle s = p.Key;
                string font = "<font>" + (s.Bold ? "<b/>" : "") + (s.Underline ? "<u/>" : "") + "<sz val=\"" + s.Size.ToString("R", CultureInfo.InvariantCulture)
                    + "\"/><color rgb=\"FF" + s.Color + "\"/><name val=\"" + TextMeasure.FontName + "\"/><family val=\"3\"/><charset val=\"128\"/></font>";
                int fi = Index(fonts, font);
                int fl = s.Fill == null ? 0 : Index(fills, "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF" + s.Fill + "\"/><bgColor indexed=\"64\"/></patternFill></fill>");
                int bi = 0;
                if (s.Border != null)
                {
                    string c = " style=\"thin\"><color rgb=\"FF" + s.Border + "\"/></";
                    bi = Index(borders, "<border><left" + c + "left><right" + c + "right><top" + c + "top><bottom" + c + "bottom><diagonal/></border>");
                }
                int nf = s.Format == null ? 0 : (s.Format == "@" ? 49 : 164 + Index(formats, s.Format));
                xfs.Append("<xf numFmtId=\"").Append(nf).Append("\" fontId=\"").Append(fi).Append("\" fillId=\"").Append(fl).Append("\" borderId=\"").Append(bi)
                    .Append("\" xfId=\"0\"").Append(p.Value ? " quotePrefix=\"1\"" : "").Append(" applyNumberFormat=\"1\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment horizontal=\"")
                    .Append(s.H == 'c' ? "center" : (s.H == 'r' ? "right" : "left")).Append("\" vertical=\"").Append(s.V == 'c' ? "center" : "top").Append('"')
                    .Append(s.Wrap ? " wrapText=\"1\"" : "").Append(s.Indent > 0 ? " indent=\"" + s.Indent + "\"" : "").Append("/></xf>");
            }
            StringBuilder b = new StringBuilder("<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");
            if (formats.Count > 0)
            {
                b.Append("<numFmts count=\"").Append(formats.Count).Append("\">");
                for (int i = 0; i < formats.Count; i++) { b.Append("<numFmt numFmtId=\"").Append(164 + i).Append("\" formatCode=\"").Append(Escape(formats[i])).Append("\"/>"); }
                b.Append("</numFmts>");
            }
            b.Append("<fonts count=\"").Append(fonts.Count).Append("\">").Append(string.Concat(fonts.ToArray())).Append("</fonts>");
            b.Append("<fills count=\"").Append(fills.Count).Append("\">").Append(string.Concat(fills.ToArray())).Append("</fills>");
            b.Append("<borders count=\"").Append(borders.Count).Append("\">").Append(string.Concat(borders.ToArray())).Append("</borders>");
            b.Append("<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>");
            b.Append("<cellXfs count=\"").Append(styles.Count).Append("\">").Append(xfs).Append("</cellXfs>");
            b.Append("<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles><dxfs count=\"0\"/></styleSheet>");
            return b.ToString();
        }

        private static int Index(List<string> l, string v)
        {
            int i = l.IndexOf(v);
            if (i >= 0) { return i; }
            l.Add(v);
            return l.Count - 1;
        }

        private void WriteStrings(ZipArchive z)
        {
            using (StreamWriter w = new StreamWriter(z.CreateEntry("xl/sharedStrings.xml", CompressionLevel.Optimal).Open(), new UTF8Encoding(false)))
            {
                w.Write(Head);
                w.Write("<sst xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" count=\"" + stringRefs + "\" uniqueCount=\"" + strings.Count + "\">");
                foreach (string s in strings) { w.Write("<si><t xml:space=\"preserve\">"); w.Write(Escape(s)); w.Write("</t></si>"); }
                w.Write("</sst>");
            }
        }

        private void WriteSheet(ZipArchive z, int index)
        {
            Sheet s = sheets[index];
            using (StreamWriter w = new StreamWriter(z.CreateEntry("xl/worksheets/sheet" + (index + 1) + ".xml", CompressionLevel.Optimal).Open(), new UTF8Encoding(false), 1 << 16))
            {
                w.Write(Head);
                w.Write("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">");
                w.Write("<sheetPr><outlinePr summaryRight=\"0\"/>" + (s.FitOnePage || s.FitWidth ? "<pageSetUpPr fitToPage=\"1\"/>" : "") + "</sheetPr>");
                w.Write("<dimension ref=\"A1:" + Sheet.Letter(Math.Max(1, s.Columns.Count)) + Math.Max(1, s.RowCount) + "\"/>");
                w.Write("<sheetViews><sheetView showGridLines=\"0\"" + (index == 0 ? " tabSelected=\"1\"" : "") + " workbookViewId=\"0\">");
                if (s.FreezeRow > 0 || s.FreezeCol > 0)
                {
                    string cell = Sheet.Letter(s.FreezeCol + 1) + (s.FreezeRow + 1);
                    string pane = s.FreezeRow > 0 && s.FreezeCol > 0 ? "bottomRight" : (s.FreezeRow > 0 ? "bottomLeft" : "topRight");
                    w.Write("<pane" + (s.FreezeCol > 0 ? " xSplit=\"" + s.FreezeCol + "\"" : "") + (s.FreezeRow > 0 ? " ySplit=\"" + s.FreezeRow + "\"" : "")
                        + " topLeftCell=\"" + cell + "\" activePane=\"" + pane + "\" state=\"frozen\"/>");
                    if (s.FreezeRow > 0 && s.FreezeCol > 0) { w.Write("<selection pane=\"topRight\"/><selection pane=\"bottomLeft\"/>"); }
                    w.Write("<selection pane=\"" + pane + "\" activeCell=\"" + cell + "\" sqref=\"" + cell + "\"/>");
                }
                w.Write("</sheetView></sheetViews>");
                int outline = 0;
                foreach (Sheet.Column c in s.Columns) { outline = Math.Max(outline, c.Outline); }
                w.Write("<sheetFormatPr defaultRowHeight=\"13.5\"" + (outline > 0 ? " outlineLevelCol=\"" + outline + "\"" : "") + "/>");
                if (s.Columns.Count > 0)
                {
                    int normal = StyleId(CellStyle.Default);
                    w.Write("<cols>");
                    for (int i = 0; i < s.Columns.Count; i++)
                    {
                        w.Write("<col min=\"" + (i + 1) + "\" max=\"" + (i + 1) + "\" width=\"" + s.Columns[i].Width.ToString("R", CultureInfo.InvariantCulture) + "\" style=\"" + normal + "\" customWidth=\"1\""
                            + (s.Columns[i].Outline > 0 ? " outlineLevel=\"" + s.Columns[i].Outline + "\"" : "") + "/>");
                    }
                    w.Write("</cols>");
                }
                w.Write("<sheetData>");
                w.Flush();
                using (FileStream t = new FileStream(s.TempFile, FileMode.Open, FileAccess.Read)) { t.CopyTo(w.BaseStream); }
                w.Write("</sheetData>");
                if (s.Filter) { w.Write("<autoFilter ref=\"A" + s.HeaderRow + ":" + Sheet.Letter(s.Columns.Count) + Math.Max(s.RowCount, s.HeaderRow) + "\"/>"); }
                if (s.Links.Count > 0)
                {
                    w.Write("<hyperlinks>");
                    foreach (string[] l in s.Links) { w.Write("<hyperlink ref=\"" + l[0] + "\" location=\"" + Escape(l[1]) + "\" display=\"\"/>"); }
                    w.Write("</hyperlinks>");
                }
                w.Write("<printOptions horizontalCentered=\"1\"/><pageMargins left=\"0.4\" right=\"0.4\" top=\"0.55\" bottom=\"0.55\" header=\"0.25\" footer=\"0.25\"/>");
                w.Write("<pageSetup paperSize=\"9\"" + (s.FitOnePage || s.FitWidth ? "" : " scale=\"" + s.Scale + "\"") + (s.FitOnePage ? " fitToWidth=\"1\" fitToHeight=\"" + s.FitTall + "\"" : (s.FitWidth ? " fitToWidth=\"1\" fitToHeight=\"0\"" : ""))
                    + (s.ColumnBreaks.Count > 0 ? " pageOrder=\"overThenDown\"" : "") + " orientation=\"" + (s.Landscape ? "landscape" : "portrait") + "\"/>");
                // サイズ（&8）の直後に数字で始まる文字列を置くと「&801」のように読まれるため、サイズを先、フォント名を後に書く
                string f = "&amp;8&amp;\"" + TextMeasure.FontName + ",標準\"";
                w.Write("<headerFooter><oddHeader>&amp;L" + f + Escape(HeaderTitle()).Replace("&amp;", "&amp;&amp;") + "&amp;R" + f + Escape(s.Name) + "</oddHeader><oddFooter>&amp;L" + f + Escape(s.FooterNote ?? "") + "&amp;R" + f + "&amp;P / &amp;N</oddFooter></headerFooter>");
                if (s.ColumnBreaks.Count > 0)
                {
                    w.Write("<colBreaks count=\"" + s.ColumnBreaks.Count + "\" manualBreakCount=\"" + s.ColumnBreaks.Count + "\">");
                    foreach (int c in s.ColumnBreaks) { w.Write("<brk id=\"" + c + "\" max=\"1048575\" man=\"1\"/>"); }
                    w.Write("</colBreaks>");
                }
                w.Write("</worksheet>");
            }
        }
    }
}
