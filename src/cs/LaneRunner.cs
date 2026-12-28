using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace JspAudit
{
    /// <summary>1 本の測定方式を、専用の JVM と作業フォルダーで最後まで実行する。</summary>
    public sealed class LaneRunner
    {
        private readonly AuditRun run;
        private readonly Lane lane;
        private readonly string dir;
        private readonly HashSet<string> finished = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, DateTime> active = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private readonly object gate = new object();
        private int launches;
        private string timedOut;

        public LaneRunner(AuditRun run, Lane lane)
        {
            this.run = run;
            this.lane = lane;
            dir = Path.Combine(run.WorkDir, "lane_" + lane.Id);
        }

        public void Execute()
        {
            lane.Started = DateTime.Now;
            Directory.CreateDirectory(dir);
            lane.LogPath = Path.Combine(run.LogDir, "engine_" + lane.Id + ".log");
            lane.ScratchDir = Path.Combine(dir, "scratch");
            List<string> queue = new List<string>();
            foreach (SourceItem s in run.War.Items) { if (s.IsPage) { queue.Add(s.WebPath); } }
            queue.Sort(StringComparer.Ordinal);
            foreach (string q in queue) { lane.Units[q] = NewUnit(q, run.War.FindWeb(q), false); }
            HashSet<string> suspects = new HashSet<string>(StringComparer.Ordinal);
            lane.Status = "実行中";
            while (queue.Count > 0 && !run.Cancelled)
            {
                int before = finished.Count;
                // 異常終了の容疑がある JSP は 1 件ずつ隔離して実行し、巻き添えの JSP を失敗にしない
                List<string> batch = new List<string>();
                foreach (string q in queue) { if (suspects.Contains(q)) { batch.Add(q); break; } }
                bool solo = batch.Count == 1;
                if (!solo) { batch.AddRange(queue); }
                JvmProcess jvm = Launch(batch, solo ? 1 : run.Options.Threads);
                List<string> open;
                lock (gate) { open = new List<string>(active.Keys); active.Clear(); }
                if (run.Cancelled) { break; }
                if (lane.Engine == null)
                {
                    lane.Status = "失敗";
                    lane.StatusReason = "エンジンを読み込めない（終了コード " + jvm.ExitCode + "）: " + LastError();
                    foreach (string q in queue) { lane.Units[q].Detail = "エンジンの読込み失敗のため未測定"; }
                    break;
                }
                if (jvm.Stopped && timedOut != null)
                {
                    Abort(timedOut, "コンパイルが " + run.Options.UnitTimeoutSeconds + " 秒以内に終わらないため打ち切った");
                    timedOut = null;
                }
                else if (jvm.ExitCode != 0)
                {
                    string why = jvm.ExitCode == 5 ? "メモリ不足（OutOfMemoryError）で JVM を終了した" : "JVM が異常終了した（終了コード " + jvm.ExitCode + "）";
                    lane.Warnings.Add(why + "。残りの JSP は JVM を起動し直して続行");
                    if (solo) { Abort(batch[0], why); }
                    else if (open.Count == 1) { Abort(open[0], why); }
                    else { foreach (string o in open) { suspects.Add(o); } }
                }
                queue.RemoveAll(delegate(string q) { return finished.Contains(q); });
                if (finished.Count == before && suspects.Count == 0)
                {
                    lane.Status = "失敗";
                    lane.StatusReason = "JVM が 1 件も処理せずに終了した（終了コード " + jvm.ExitCode + "）: " + LastError();
                    foreach (string q in queue) { lane.Units[q].Detail = "エンジンが応答しないため未測定"; }
                    break;
                }
            }
            if (run.Cancelled)
            {
                lane.Status = "中止";
                lane.StatusReason = "利用者が中止した。未処理 " + queue.FindAll(delegate(string q) { return !finished.Contains(q); }).Count + " 件";
                foreach (string q in queue) { if (!finished.Contains(q)) { lane.Units[q].Detail = "中止のため未測定"; } }
            }
            else if (lane.Status == "実行中") { lane.Status = "完了"; }
            lane.Elapsed = DateTime.Now - lane.Started.Value;
        }

        private static string StageOf(Dictionary<string, object> options)
        {
            return Json.Bool(options, "smap") ? "SMAP 付加後の最終 .class" : "ECJ 出力そのまま（SMAP 抑止）";
        }

        private UnitResult NewUnit(string key, SourceItem source, bool tag)
        {
            UnitResult u = new UnitResult();
            u.LaneId = lane.Id;
            u.Key = key;
            u.Source = source;
            u.IsTag = tag;
            u.LogPath = lane.LogPath;
            return u;
        }

        private string LastError()
        {
            try
            {
                string last = null;
                foreach (string l in File.ReadAllLines(lane.LogPath, Encoding.UTF8))
                {
                    if (l.Length > 0 && !l.StartsWith("\t", StringComparison.Ordinal) && !l.StartsWith("====", StringComparison.Ordinal) && !l.StartsWith("SLF4J", StringComparison.Ordinal)
                        && (l.IndexOf("Exception", StringComparison.Ordinal) >= 0 || l.IndexOf("Error", StringComparison.Ordinal) >= 0 || last == null)) { last = l; }
                }
                return last ?? "ログに出力がない";
            }
            catch (IOException e) { return e.Message; }
        }

        private JvmProcess Launch(List<string> units, int threads)
        {
            launches++;
            string scratch = Path.Combine(lane.ScratchDir, "r" + launches);
            Directory.CreateDirectory(scratch);
            string job = Path.Combine(dir, "job" + launches + ".tsv");
            using (StreamWriter w = new StreamWriter(job, false, new UTF8Encoding(false)))
            {
                w.NewLine = "\n";
                WriteCommon(w, run.ToolRoot, lane);
                Put(w, "scratch", scratch);
                Put(w, "inputRoot", run.War.InputRoot);
                Put(w, "resources", run.ResourceList);
                Put(w, "threads", threads.ToString(CultureInfo.InvariantCulture));
                foreach (string j in run.War.AppJars) { Put(w, "appJar", j); }
                foreach (string j in lane.ExtraJars) { Put(w, "appJar", j); Put(w, "extraJar", j); }
                foreach (string i in JspSettings.InitParams(lane.Settings)) { Put(w, "init", i); }
                foreach (string p in lane.SystemProperties) { Put(w, "sysprop", p); }
                foreach (string d in Dependencies(run.ToolRoot, lane, run.War.Web)) { Put(w, "dep", d); }
                HashSet<string> servlets = new HashSet<string>(StringComparer.Ordinal);
                foreach (string u in units)
                {
                    string servlet = lane.Units[u].Source.JspFileServlet;
                    if (servlet == null) { Put(w, "unit", u); continue; }
                    Put(w, "named", servlet + "\t" + u);
                    if (servlets.Add(servlet)) { foreach (string p in run.War.Web.InitParams[servlet]) { Put(w, "namedInit", servlet + "\t" + p); } }
                }
            }
            JvmProcess j2 = new JvmProcess();
            j2.JavaExe = lane.JavaExe;
            j2.WorkDir = dir;
            j2.BootJar = Path.Combine(run.ToolRoot, @"engine\helper\jspaudit-boot.jar");
            j2.JobFile = job;
            j2.HeapMb = run.Options.HeapMb;
            j2.ShortLived = units.Count <= 200;
            j2.LogPath = lane.LogPath;
            j2.OnEvent = OnEvent;
            j2.ShouldStop = ShouldStop;
            j2.Run();
            return j2;
        }

        private bool ShouldStop()
        {
            if (run.Cancelled) { return true; }
            lock (gate)
            {
                foreach (KeyValuePair<string, DateTime> a in active)
                {
                    if ((DateTime.UtcNow - a.Value).TotalSeconds > run.Options.UnitTimeoutSeconds) { timedOut = a.Key; return true; }
                }
            }
            return false;
        }

        public static void WriteCommon(TextWriter w, string toolRoot, Lane lane)
        {
            Put(w, "bootJar", lane.BootJar);
            Put(w, "launchJar", Path.Combine(toolRoot, @"engine\helper\jspaudit-launch.jar"));
            Put(w, "engineJar", Path.Combine(toolRoot, @"engine\helper\jspaudit-engine.jar"));
            foreach (string r in lane.ModuleRoots) { Put(w, "moduleRoot", r); }
        }

        public static void Put(TextWriter w, string key, string value)
        {
            // dep の値は「名前 TAB フラグ」。エスケープされるので job の区切りとは混ざらない
            w.WriteLine(key + "\t" + JvmProcess.Escape(value));
        }

        /// <summary>WAR のモジュールに付ける依存。除外指定（exclusions）は EAP と同じく自動追加分だけに効く。</summary>
        public static List<string> Dependencies(string toolRoot, Lane lane, WebDescriptors web)
        {
            List<string> r = new List<string>();
            if (lane.Kind == Lane.Product)
            {
                foreach (string l in File.ReadAllLines(Path.Combine(toolRoot, @"engine\eap-implicit-modules.tsv"), Encoding.UTF8))
                {
                    if (l.Length == 0 || l[0] == '#') { continue; }
                    string name = l.Split('\t')[0];
                    if (web != null && web.ExcludedModules.Contains(name)) { continue; }
                    r.Add(l);
                }
            }
            else
            {
                r.AddRange(new string[]
                {
                    "java.se", "jakarta.servlet.api\ts", "jakarta.servlet.jsp.api\ts", "jakarta.servlet.jstl.api", "jakarta.annotation.api\ts",
                    "io.undertow.core\ts", "io.undertow.servlet\ts", "io.undertow.jsp\ts", "org.jboss.logging", "jakarta.platform.api\toj"
                });
            }
            foreach (string m in lane.ExtraModules) { r.Add(m + "\tum"); }
            if (web != null)
            {
                foreach (string m in web.UserModules)
                {
                    string[] p = m.Split('\t');
                    r.Add(p[0] + "\t" + p[1]);
                }
            }
            return r;
        }

        // ---- イベント ----

        private void OnEvent(Dictionary<string, object> e)
        {
            switch (Json.Str(e, "ev"))
            {
                case "engine": if (lane.Engine == null) { lane.Engine = e; Unresolved(e); } break;
                case "options":
                    string servlet = Json.Str(e, "servlet");
                    if (servlet != null) { lane.JspFileOptions[servlet] = e; }
                    else if (lane.Options == null) { lane.Options = e; }
                    if (servlet == null || lane.Stage == null) { lane.Stage = StageOf(e); }
                    break;
                case "webapp": if (lane.WebApp == null) { lane.WebApp = e; WebProblems(e); } break;
                case "start":
                    lock (gate) { active[Json.Str(e, "uri")] = DateTime.UtcNow; }
                    run.Progress.Current(lane.Title, Json.Str(e, "uri"));
                    break;
                case "tag": Tag(e); break;
                case "unit": Page(e); break;
                default: break;
            }
        }

        private void Unresolved(Dictionary<string, object> e)
        {
            foreach (string u in Json.Strings(e, "unresolved"))
            {
                string[] p = u.Split('\t');
                bool user = false;
                foreach (string m in run.War.Web.UserModules) { user |= m.StartsWith(p[0] + "\t", StringComparison.Ordinal); }
                foreach (string m in lane.ExtraModules) { user |= m == p[0]; }
                foreach (string j in lane.ExtraJars) { user |= j == p[0]; }
                foreach (string j in run.War.AppJars) { user |= j == p[0]; }
                if (!user) { lane.Evidence.Add("この製品構成に無いモジュール: " + p[0]); continue; }
                Diagnostic d = Diag(null, "準備");
                d.Category = Classifier.Dependency;
                d.Message = "外部モジュールまたは JAR を読み込めない: " + p[0] + (p.Length > 1 ? "（" + p[1] + "）" : "");
                d.Advice = lane.Kind == Lane.Public ? "公開版には製品モジュールが無い。必要なクラスの JAR を「追加依存」に指定する" : "「追加モジュール」にモジュールの置き場所を指定する";
                run.AddProblem(d);
            }
        }

        private void WebProblems(Dictionary<string, object> e)
        {
            foreach (string key in new string[] { "problems", "notes" })
            {
                foreach (string p in Json.Strings(e, key))
                {
                    Diagnostic d = Diag(null, "TLD / web.xml の読取り");
                    d.Category = Classifier.Tld;
                    d.Message = p;
                    d.Advice = "該当する記述子を確認する。影響するタグを使う JSP の結果に注意する";
                    run.AddProblem(d);
                }
            }
        }

        private Diagnostic Diag(string unit, string phase)
        {
            Diagnostic d = new Diagnostic();
            d.LaneId = lane.Id;
            d.UnitKey = unit;
            d.Phase = phase;
            d.LogPath = lane.LogPath;
            return d;
        }

        private void Abort(string key, string why)
        {
            UnitResult u = lane.Units[key];
            u.State = State.Failed;
            u.Detail = why;
            Diagnostic d = Diag(key, "コンパイル");
            d.Category = Classifier.Abnormal;
            d.Message = why;
            d.Advice = Classifier.Advice(d.Category);
            u.Diagnostics.Add(d);
            finished.Add(key);
            run.Progress.Finished(u);
        }

        private void Page(Dictionary<string, object> e)
        {
            string uri = Json.Str(e, "uri");
            lock (gate) { active.Remove(uri); }
            UnitResult u;
            if (!lane.Units.TryGetValue(uri, out u) || finished.Contains(uri)) { return; }
            Fill(u, e);
            finished.Add(uri);
            run.Progress.Finished(u);
        }

        private void Tag(Dictionary<string, object> e)
        {
            string raw = Json.Str(e, "key");
            SourceItem s = run.FindTag(raw);
            string key = s != null ? s.Key : raw;
            UnitResult old = lane.Find(key);
            // JVM を起動し直すとタグも再コンパイルされる。成功した最初の結果を残す
            if (old != null && (old.State == State.Measured || !Json.Bool(e, "ok"))) { return; }
            UnitResult u = NewUnit(key, s, true);
            Fill(u, e);
            lane.Units[key] = u;
        }

        private void Fill(UnitResult u, Dictionary<string, object> e)
        {
            u.Fqcn = Json.Str(e, "fqcn");
            u.JavaPath = Json.Str(e, "java");
            u.SmapPath = Json.Str(e, "smap");
            long ms = 0;
            object msv = Json.Get(e, "ms");
            if (msv is long) { ms = (long)msv; }
            u.Millis = ms;
            string failedTag = Json.Str(e, "failedTag");
            if (failedTag != null)
            {
                SourceItem t = run.FindTag(failedTag);
                u.FailedTag = t != null ? t.Key : failedTag;
            }
            ReadIncludes(u, e);
            string phase = Json.Str(e, "phase") == "translate" ? "翻訳（JSP → Java）" : (Json.Str(e, "phase") == "compile" ? "コンパイル（Java → class）" : "準備");
            foreach (object o in Json.List(e, "diags"))
            {
                Dictionary<string, object> x = Json.Obj(o);
                Diagnostic d = Diag(u.Key, phase);
                d.Id = Json.Str(x, "name");
                d.Message = Json.Str(x, "msg");
                List<string> args = Json.Strings(x, "args");
                if (args.Count > 0 && d.Id != null && d.Id.StartsWith("BytecodeExceeds64KLimit", StringComparison.Ordinal))
                {
                    d.Method = d.Id == "BytecodeExceeds64KLimitForSwitchTable" ? "switch table on " + args[0] : args[0] + "(" + (args.Count > 1 ? args[1] : "") + ")";
                }
                if (d.Id == "BytecodeExceeds64KLimitForClinit") { d.Method = "<clinit>"; }
                string cause = Json.Str(x, "cause");
                if (cause != null && d.Message != null && d.Message.IndexOf(cause, StringComparison.Ordinal) < 0) { d.Message += "\n原因: " + cause; }
                d.JavaFile = Json.Str(x, "java");
                if (d.JavaFile != null) { d.JavaFile = Path.GetFileName(d.JavaFile); }
                d.JavaLine = Positive(Json.Int(x, "javaLine"));
                d.JspFile = Json.Str(x, "jsp");
                d.JspLine = Positive(Json.Int(x, "jspLine"));
                if (d.JspLine.HasValue) { d.LineBasis = Json.Str(x, "src") == "ecj" ? "Jastow が構文木の行範囲から対応付け" : "Jastow の診断に記載"; }
                string type = Json.Str(x, "type");
                if (string.IsNullOrEmpty(d.Message) || d.Message == "null") { d.Message = type ?? "メッセージなし"; }
                Classifier.Apply(d, Json.Str(x, "src"), type);
                d.Message = Clean(d.Message);
                string cycle = run.War.CycleOf(u.Key);
                if (cycle != null && (type == "java.lang.StackOverflowError" || d.Id == "JBWEB004086"))
                {
                    d.Category = Classifier.Cycle;
                    d.Message += "\n静的 include が循環している: " + cycle;
                    d.Advice = Classifier.Advice(Classifier.Cycle);
                }
                if (u.FailedTag != null)
                {
                    d.Category = Classifier.TagFailure;
                    d.Advice = Classifier.Advice(Classifier.TagFailure) + ": " + u.FailedTag;
                }
                u.Diagnostics.Add(d);
            }
            if (Json.Bool(e, "ok")) { Measure(u, e); }
            else
            {
                bool tooLong = u.FailedTag == null && u.Diagnostics.Exists(delegate(Diagnostic d) { return d.Category == Classifier.MethodTooLong; });
                u.State = tooLong ? State.TooLong : State.Failed;
                u.Level = tooLong ? Level.Over : Level.Unknown;
                Diagnostic first = u.Diagnostics.Count > 0 ? u.Diagnostics.Find(delegate(Diagnostic d) { return !tooLong || d.Category == Classifier.MethodTooLong; }) : null;
                u.Detail = u.FailedTag != null ? "参照しているタグ " + u.FailedTag + " のコンパイル失敗" : (first == null ? Json.Str(e, "exception") : first.Category + ": " + OneLine(first.Message));
                if (tooLong) { u.Area = AreaFromDiagnostic(first, u.IsTag); LineShare(u); }
            }
            run.KeepJava(u);
        }

        /// <summary>Jastow が付ける末尾の「Stacktrace:」と連続する空行を取り除く（全文はログに残る）。</summary>
        private static string Clean(string s)
        {
            string t = s.Replace("\r\n", "\n").Trim();
            if (t.EndsWith("Stacktrace:", StringComparison.Ordinal)) { t = t.Substring(0, t.Length - 11).TrimEnd(); }
            while (t.IndexOf("\n\n", StringComparison.Ordinal) >= 0) { t = t.Replace("\n\n", "\n"); }
            return t;
        }

        private static int? Positive(int? v) { return v.HasValue && v.Value > 0 ? v : null; }

        public static string OneLine(string s)
        {
            if (s == null) { return ""; }
            s = s.Replace("\r", " ").Replace("\n", " ");
            return s.Length > 300 ? s.Substring(0, 300) + "…" : s;
        }

        private static string AreaFromDiagnostic(Diagnostic d, bool tag)
        {
            string m = d == null || d.Method == null ? "" : d.Method;
            string name = m.IndexOf('(') > 0 ? m.Substring(0, m.IndexOf('(')) : m;
            return Areas.Describe(name, false, tag);
        }

        /// <summary>失敗したページでは命令 bytes が得られない。代わりに、生成 Java の行数の内訳を取込元ごとに数える。</summary>
        private void LineShare(UnitResult u)
        {
            if (u.SmapPath == null || !File.Exists(u.SmapPath) || !File.Exists(u.JavaPath)) { return; }
            Smap map = Smap.Parse(File.ReadAllText(u.SmapPath, Encoding.UTF8));
            if (map == null) { return; }
            int total = 0;
            using (StreamReader r = new StreamReader(u.JavaPath)) { while (r.ReadLine() != null) { total++; } }
            Dictionary<string, int> count = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 1; i <= total; i++)
            {
                string f;
                int l;
                if (!map.Find(i, out f, out l)) { continue; }
                int n;
                count.TryGetValue(f, out n);
                count[f] = n + 1;
            }
            foreach (IncludeRel r in u.Includes)
            {
                int n;
                if (r.Child != null && count.TryGetValue(r.Child, out n)) { r.Note = "生成 Java のうちこの取込元に対応する行: " + n.ToString("N0", CultureInfo.InvariantCulture) + " 行（bytes ではない）"; }
            }
            List<KeyValuePair<string, int>> top = new List<KeyValuePair<string, int>>(count);
            top.Sort(delegate(KeyValuePair<string, int> a, KeyValuePair<string, int> b) { return b.Value.CompareTo(a.Value); });
            List<string> parts = new List<string>();
            for (int i = 0; i < top.Count && i < 3; i++) { parts.Add(top[i].Key + " " + top[i].Value.ToString("N0", CultureInfo.InvariantCulture) + " 行"); }
            u.Detail += parts.Count > 0 ? "／生成 Java の行数内訳（参考）: " + string.Join("、", parts.ToArray()) : "";
        }

        private void ReadIncludes(UnitResult u, Dictionary<string, object> e)
        {
            foreach (object o in Json.List(e, "includes"))
            {
                Dictionary<string, object> x = Json.Obj(o);
                IncludeRel r = new IncludeRel();
                switch (Json.Str(x, "type"))
                {
                    case "static": r.Kind = IncludeRel.Static; break;
                    case "prelude": r.Kind = IncludeRel.Prelude; break;
                    case "coda": r.Kind = IncludeRel.Coda; break;
                    case "forward": r.Kind = IncludeRel.Forward; break;
                    default: r.Kind = IncludeRel.Dynamic; break;
                }
                r.Unit = u.Key;
                r.LaneId = lane.Id;
                r.Parent = Json.Str(x, "from");
                r.Line = Json.Int(x, "line");
                r.Spec = Json.Str(x, "spec");
                r.Child = Json.Str(x, "to");
                r.Basis = "翻訳エンジンの構文木（" + lane.Title + "）";
                bool dynamic = r.Kind == IncludeRel.Dynamic || r.Kind == IncludeRel.Forward;
                if (dynamic && u.IsTag && r.Child != null) { r.Note = "タグファイル内の相対パスは呼出し元で決まる"; }
                if (Json.Bool(x, "exists")) { r.Resolution = "解決済み"; }
                else if (r.Child == null && dynamic) { r.Resolution = "実行時に決まるため解決不能"; }
                else { r.Resolution = "解決不能（WAR 内に無い）"; }
                if (dynamic && r.Note == null) { r.Note = "実行時の呼出し。親のメソッド長には含まれない"; }
                u.Includes.Add(r);
            }
            foreach (object o in Json.List(e, "tags"))
            {
                Dictionary<string, object> x = Json.Obj(o);
                string file = Json.Str(x, "tagFile");
                if (file == null) { continue; }
                IncludeRel r = new IncludeRel();
                r.Kind = IncludeRel.TagFile;
                r.Unit = u.Key;
                r.LaneId = lane.Id;
                r.Parent = Json.Str(x, "from");
                r.Line = Json.Int(x, "line");
                r.Count = Json.Int(x, "count") ?? 1;
                r.Spec = "<" + Json.Str(x, "qname") + ">";
                SourceItem t = run.FindTagFile(file, Json.Str(x, "uri"));
                r.Child = t != null ? t.Key : file;
                r.Resolution = "解決済み";
                r.Basis = "翻訳エンジンの構文木（" + lane.Title + "）";
                r.Note = "独立したクラスとして計測（親のメソッド長には含まれない）";
                u.Includes.Add(r);
            }
        }

        private void Measure(UnitResult u, Dictionary<string, object> e)
        {
            string main = Json.Str(e, "classFile");
            HashSet<string> smap = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string s in Json.Strings(e, "smapClasses")) { smap.Add(Path.GetFullPath(s)); }
            List<string> files = Json.Strings(e, "classes");
            string javaName = Path.GetFileName(u.JavaPath);
            foreach (string f in files)
            {
                bool isMain = string.Equals(Path.GetFileName(f), Path.GetFileName(main), StringComparison.Ordinal);
                ClassRecord c = ClassReader.Read(f, lane.Id, u.Key, lane.Stage);
                c.Basis = "翻訳コンテキストの出力先とクラス名";
                if (c.Parsed)
                {
                    if (c.File.SourceFile == javaName) { c.Basis += "＋SourceFile 一致"; }
                    else { c.Basis = "対応不明: SourceFile が " + c.File.SourceFile + "（期待 " + javaName + "）"; c.ParseState = "対応不明"; }
                    if (c.File.SmapBytes > 0) { c.Basis += "＋SMAP"; }
                    else if (smap.Contains(Path.GetFullPath(f))) { c.Basis += "（SMAP 属性なし）"; }
                }
                c.Role = ClassReader.RoleOf(Path.GetFileNameWithoutExtension(f), Path.GetFileNameWithoutExtension(main), u.IsTag);
                if (isMain) { u.MainClass = c; }
                u.Classes.Add(c);
            }
            ClassReader.Summarize(u, run.Options.Thresholds, run.War);
        }
    }

    /// <summary>最大メソッドがどこにあるかの区分。</summary>
    public static class Areas
    {
        public const string Service = "_jspService";
        public const string Helper = "補助メソッド（_jspx_meth_*）";
        public const string Inner = "内部クラス";
        public const string Tag = "共有タグ";
        public const string Init = "初期化（<init> / <clinit>）";
        public const string Declared = "JSP 宣言部のメソッド";
        public const string Generated = "その他の生成メソッド";

        private static readonly HashSet<string> GeneratedNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "_jspInit", "_jspDestroy", "getDependants", "getPackageImports", "getClassImports", "getErrorOnELNotFound", "_jsp_getExpressionFactory", "_jsp_getInstanceManager",
            "_jsp_getExtendedProxy", "getServletInfo", "setJspContext", "getJspContext", "setDynamicAttribute", "doTag"
        };

        public static string Describe(string method, bool inner, bool tag)
        {
            string a;
            if (method == "_jspService") { a = Service; }
            else if (method == "<clinit>" || method == "<init>") { a = Init; }
            else if (inner) { a = Inner; }
            else if (method.StartsWith("_jspx_meth_", StringComparison.Ordinal)) { a = Helper; }
            else if (tag && method == "doTag") { return Tag + "（doTag）"; }
            else if (GeneratedNames.Contains(method)) { a = Generated; }
            // タグファイルの属性ごとに get / set が生成される。宣言部に同じ形の名前を書くこともでき、名前だけでは区別できない
            else if (tag && method.Length > 3 && (method.StartsWith("get", StringComparison.Ordinal) || method.StartsWith("set", StringComparison.Ordinal)) && !char.IsLower(method[3])) { return Tag + "の属性（get / set）または宣言部"; }
            else { a = Declared; }
            return tag ? Tag + "の" + a : a;
        }

        /// <summary>メソッド名とタグのパスが隣の列にある明細用。重なる説明を省く。</summary>
        public static string Short(string method, bool inner, bool tag)
        {
            string a = Describe(method, inner, tag);
            if (tag && a.StartsWith(Tag + "の", StringComparison.Ordinal)) { a = a.Substring(Tag.Length + 1); }
            return a == Init ? "初期化" : (a == Helper ? "補助メソッド" : a);
        }
    }

    /// <summary>.class の読取りと、翻訳対象ごとの集計。</summary>
    public static class ClassReader
    {
        public static ClassRecord Read(string file, string laneId, string unit, string stage)
        {
            byte[] bytes;
            try { bytes = File.ReadAllBytes(file); }
            catch (IOException e)
            {
                ClassRecord x = new ClassRecord();
                x.LaneId = laneId;
                x.UnitKey = unit;
                x.FilePath = file;
                x.Name = Path.GetFileNameWithoutExtension(file);
                x.Stage = stage;
                x.ParseState = "解析失敗";
                x.ParseError = "読み取れない: " + e.Message;
                return x;
            }
            return Read(bytes, file, laneId, unit, stage);
        }

        public static ClassRecord Read(byte[] bytes, string file, string laneId, string unit, string stage)
        {
            ClassRecord c = new ClassRecord();
            c.LaneId = laneId;
            c.UnitKey = unit;
            c.FilePath = file;
            c.Bytes = bytes.LongLength;
            c.Sha256 = Archive.BytesSha256(bytes);
            c.Stage = stage;
            c.Name = Path.GetFileNameWithoutExtension(file);
            try
            {
                c.File = ClassFile.Parse(bytes);
                c.Name = c.File.ThisClass.Replace('/', '.');
                c.ParseState = "解析済み";
            }
            catch (ClassFormatException e)
            {
                c.ParseState = "解析失敗";
                c.ParseError = e.Message;
            }
            return c;
        }

        public static string RoleOf(string simple, string main, bool tag)
        {
            if (simple == main) { return tag ? "タグ" : "主クラス"; }
            string rest = simple.StartsWith(main + "$", StringComparison.Ordinal) ? simple.Substring(main.Length + 1) : simple;
            bool digits = rest.Length > 0;
            foreach (char c in rest) { digits &= c >= '0' && c <= '9'; }
            return (tag ? "タグの" : "") + (digits ? "匿名クラス" : "内部クラス");
        }

        /// <summary>class の SMAP で「?」になったファイル名を、この翻訳単位 → WAR 全体の順に照合して戻す。</summary>
        public static void RestoreNames(Smap map, UnitResult u, WarInventory war)
        {
            List<string> own = new List<string>();
            if (u.Source != null) { own.Add(u.Source.WebPath ?? "/" + u.Source.EntryPath); }
            foreach (IncludeRel r in u.Includes) { own.Add(r.Child); }
            map.Restore(own, war == null ? new List<string>() : war.WebPaths());
        }

        /// <summary>
        /// ページ単位の値を決める。1 個でも読めない class や、参照されているのに見つからない内部クラスがあれば、
        /// 「部分測定・観測最大値」とし、通常判定は与えない（観測した危険値は残す）。
        /// </summary>
        public static void Summarize(UnitResult u, Thresholds t, WarInventory war)
        {
            List<string> gaps = new List<string>();
            if (u.MainClass == null) { gaps.Add("主クラスが見つからない"); }
            HashSet<string> have = new HashSet<string>(StringComparer.Ordinal);
            long total = 0;
            foreach (ClassRecord c in u.Classes)
            {
                total += c.Bytes;
                have.Add(c.Name.Replace('.', '/'));
                if (!c.Parsed) { gaps.Add(c.Name + " を解析できない（" + c.ParseError + "）"); }
                else if (c.ParseState != "解析済み") { gaps.Add(c.Name + " の対応が不明"); }
            }
            foreach (ClassRecord c in u.Classes)
            {
                if (!c.Parsed) { continue; }
                foreach (string inner in c.File.InnerClasses.Keys)
                {
                    if (u.MainClass != null && u.MainClass.Parsed && inner.StartsWith(u.MainClass.File.ThisClass + "$", StringComparison.Ordinal) && have.Add(inner)) { gaps.Add("内部クラス " + inner.Replace('/', '.') + " の .class がない"); }
                }
                foreach (MethodInfo m in c.File.Methods)
                {
                    if (!m.CodeLength.HasValue) { continue; }
                    if (c == u.MainClass && m.Name == "_jspService") { u.ServiceBytes = m.CodeLength; }
                    if (!u.Max.HasValue || m.CodeLength.Value > u.Max.Value) { u.Max = m.CodeLength; u.MaxClass = c; u.MaxMethod = m; u.MaxTies = 1; }
                    else if (m.CodeLength.Value == u.Max.Value) { u.MaxTies++; }
                }
            }
            u.MainBytes = u.MainClass == null ? null : (long?)u.MainClass.Bytes;
            u.TotalBytes = u.Classes.Count == 0 ? null : (long?)total;
            if (u.Max.HasValue)
            {
                u.Area = Areas.Describe(u.MaxMethod.Name, u.MainClass != null && u.MaxClass != u.MainClass, u.IsTag);
                string sde = u.MaxClass.File.SourceDebugExtension ?? (u.MainClass != null && u.MainClass.Parsed ? u.MainClass.File.SourceDebugExtension : null);
                Smap map = Smap.Parse(sde);
                if (map != null)
                {
                    RestoreNames(map, u, war);
                    u.Contributions = Smap.Attribute(u.MaxMethod, map);
                }
                foreach (Contribution c in u.Contributions) { foreach (IncludeRel r in u.Includes) { if (r.Child == c.File && r.Kind != IncludeRel.Dynamic && r.Kind != IncludeRel.Forward && r.Kind != IncludeRel.TagFile) { r.Bytes = c.Bytes; } } }
            }
            foreach (ClassRecord c in u.Classes) { if (c.Parsed) { c.File.ReleaseLines(); } }
            if (gaps.Count == 0 && u.Max.HasValue)
            {
                u.State = State.Measured;
                u.Level = t.Judge(u.Max.Value);
                return;
            }
            u.State = u.Max.HasValue ? State.Partial : State.NotMeasured;
            u.Detail = (u.Max.HasValue ? "観測できた範囲の最大値: " : "") + string.Join("／", gaps.ToArray());
            string level = u.Max.HasValue ? t.Judge(u.Max.Value) : Level.Unknown;
            u.Level = level == Level.Normal ? Level.Unknown : level;
        }
    }
}
