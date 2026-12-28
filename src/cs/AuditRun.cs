using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace JspAudit
{
    /// <summary>1 回の調査の指定。GUI と CLI のどちらからも、これだけを渡す。</summary>
    public sealed class AuditOptions
    {
        public string WarPath;
        public string OutputRoot;
        public string WorkRoot;
        public string ToolRoot;
        public string ToolVersion;
        public string OldVersion = "8.1.0";
        public string NewVersion = "8.1.9";
        public List<Lane> Lanes = new List<Lane>();
        public List<ExistingInput> Existing = new List<ExistingInput>();
        /// <summary>利用者が WAR を信頼すると明示したときだけ true。false なら受動的な棚卸しだけを行う。</summary>
        public bool Compile;
        public Thresholds Thresholds = new Thresholds();
        public int Threads = Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2));
        public int HeapMb = 1024;
        public int UnitTimeoutSeconds = 300;
        public bool KeepWork;
        public bool SaveJava;
        public string ModeLabel;
        public List<string> ModeReasons = new List<string>();
        /// <summary>報告用の実行環境（OS、PowerShell など）。</summary>
        public List<KeyValuePair<string, string>> Environments = new List<KeyValuePair<string, string>>();
        public List<string> Unconfirmed = new List<string>();
        public ArchiveLimits Limits = new ArchiveLimits();

        public void AddEnvironment(string name, string value) { Environments.Add(new KeyValuePair<string, string>(name, value)); }
    }

    /// <summary>別スレッドから安全に読める進捗。</summary>
    public sealed class AuditProgress
    {
        private readonly object gate = new object();
        private readonly Queue<string> log = new Queue<string>();
        private string phase = "準備中";
        private string lane = "";
        private string unit = "";
        private int total;
        private int done;
        private int ok;
        private int tooLong;
        private int failed;
        private int partial;
        private string logFile;

        public string Phase { get { lock (gate) { return phase; } } }
        public string LaneTitle { get { lock (gate) { return lane; } } }
        public string Unit { get { lock (gate) { return unit; } } }
        public int Total { get { lock (gate) { return total; } } }
        public int Done { get { lock (gate) { return done; } } }
        public int Succeeded { get { lock (gate) { return ok; } } }
        public int TooLong { get { lock (gate) { return tooLong; } } }
        public int Failed { get { lock (gate) { return failed; } } }
        public int Partial { get { lock (gate) { return partial; } } }

        internal void OpenLog(string file) { lock (gate) { logFile = file; } }
        internal void SetTotal(int n) { lock (gate) { total = n; } }
        internal void Begin(string p) { lock (gate) { phase = p; unit = ""; } Log(p); }
        internal void Current(string l, string u) { lock (gate) { lane = l; unit = u; } }

        internal void Finished(UnitResult u)
        {
            string mark;
            lock (gate)
            {
                done++;
                switch (u.State)
                {
                    case State.Measured: ok++; break;
                    case State.TooLong: tooLong++; break;
                    case State.Partial: partial++; break;
                    default: failed++; break;
                }
                mark = lane;
            }
            string value = u.Max.HasValue ? "M=" + u.Max.Value.ToString("N0", CultureInfo.InvariantCulture) + "（残り " + u.Remaining.Value.ToString("N0", CultureInfo.InvariantCulture) + "）" + u.Level : LaneRunner.OneLine(u.Detail);
            if (u.State != State.Measured || Level.Rank(u.Level) >= 2) { Log("[" + mark + "] " + u.State + " " + u.Key + " " + value); }
        }

        public void Log(string line)
        {
            string l = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " " + line;
            lock (gate)
            {
                log.Enqueue(l);
                while (log.Count > 5000) { log.Dequeue(); }
                if (logFile != null) { File.AppendAllText(logFile, l + "\r\n", new UTF8Encoding(false)); }
            }
        }

        /// <summary>前回以降のログ行を取り出す。</summary>
        public string[] TakeLog()
        {
            lock (gate)
            {
                string[] r = log.ToArray();
                log.Clear();
                return r;
            }
        }
    }

    /// <summary>1 回の調査。Start で専用スレッドが動き、画面側は Progress を読むだけでよい。</summary>
    public sealed class AuditRun
    {
        public readonly AuditOptions Options;
        public readonly AuditProgress Progress = new AuditProgress();
        public readonly string RunId;
        public readonly DateTime StartedAt = DateTime.Now;
        public DateTime FinishedAt;
        public string OutputDir;
        public string WorkDir;
        public string LogDir;
        public string DataDir;
        public string JavaDir;
        public string ResourceList;
        public WarInventory War;
        public string WarError;
        public List<Lane> Lanes = new List<Lane>();
        public List<Diagnostic> Problems = new List<Diagnostic>();
        public List<Comparison> Comparisons = new List<Comparison>();
        public Lane OldLane;
        public Lane NewLane;
        public Lane RefOldLane;
        public Lane RefNewLane;
        public string Conditions;
        public string RefConditions;
        public bool? WarUnchanged;
        public string ExcelPath;
        public string JsonPath;
        /// <summary>処理全体を続けられなかった理由。個々の JSP の失敗では設定しない。</summary>
        public string Fatal;
        public List<string> Notices = new List<string>();

        private readonly CancellationTokenSource cancel = new CancellationTokenSource();
        private readonly ManualResetEvent finished = new ManualResetEvent(false);
        private readonly object gate = new object();

        public AuditRun(AuditOptions options)
        {
            Options = options;
            RunId = StartedAt.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 6);
        }

        public bool Cancelled { get { return cancel.IsCancellationRequested; } }
        public bool IsFinished { get { return finished.WaitOne(0); } }
        public string ToolRoot { get { return Options.ToolRoot; } }

        public void Cancel() { cancel.Cancel(); Progress.Log("中止を受け付けた。実行中の JVM を終了し、ここまでの結果を出力する"); }
        internal void CheckCancelled() { cancel.Token.ThrowIfCancellationRequested(); }
        public bool Wait(int milliseconds) { return finished.WaitOne(milliseconds); }

        public void Start()
        {
            Thread t = new Thread(delegate() { try { Execute(); } finally { finished.Set(); } });
            t.IsBackground = true;
            t.Name = "JspAudit";
            t.Start();
        }

        internal void AddProblem(Diagnostic d) { lock (gate) { Problems.Add(d); } }

        /// <summary>エンジンが使うタグのキー（Web パスまたは jar:file: URL）から WAR 内の資源を引く。</summary>
        internal SourceItem FindTag(string key)
        {
            if (key == null) { return null; }
            SourceItem s = War.FindWeb(key);
            if (s != null) { return s; }
            if (!key.StartsWith("jar:file:", StringComparison.Ordinal)) { return null; }
            int bang = key.IndexOf("!/", StringComparison.Ordinal);
            if (bang < 0) { return null; }
            string jar = new Uri(key.Substring(4, bang - 4)).LocalPath;
            string container = null;
            foreach (string[] r in War.Resources) { if (string.Equals(r[1], jar, StringComparison.OrdinalIgnoreCase)) { container = r[0].TrimStart('/'); } }
            string entry = key.Substring(bang + 2).TrimStart('/');
            return War.Items.Find(delegate(SourceItem i) { return i.Container == container && i.EntryPath == entry; });
        }

        /// <summary>構文木に書かれたタグファイルのパス（JAR 内なら /META-INF/...）から引く。</summary>
        internal SourceItem FindTagFile(string path, string uri)
        {
            SourceItem s = War.FindWeb(path);
            if (s != null) { return s; }
            List<SourceItem> hits = War.Items.FindAll(delegate(SourceItem i) { return i.IsTag && i.Container != "WAR" && "/" + i.EntryPath == path; });
            return hits.Count == 1 ? hits[0] : null;
        }

        private static string SafeName(string s)
        {
            StringBuilder b = new StringBuilder();
            foreach (char c in s) { b.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 ? '_' : c); }
            string r = b.ToString().Trim('.', ' ');
            return r.Length > 60 ? r.Substring(0, 60) : (r.Length == 0 ? "war" : r);
        }

        /// <summary>同名があれば連番を付けて新しいフォルダーを作る。書込めないときは理由を付けて失敗させる。</summary>
        private void PrepareFolders()
        {
            string name = "JspAudit_" + SafeName(Path.GetFileNameWithoutExtension(Options.WarPath)) + "_" + StartedAt.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            string root = Path.GetFullPath(Options.OutputRoot);
            Directory.CreateDirectory(root);
            string dir = Path.Combine(root, name);
            for (int i = 2; Directory.Exists(dir) || File.Exists(dir); i++) { dir = Path.Combine(root, name + "_" + i); }
            Directory.CreateDirectory(dir);
            OutputDir = dir;
            LogDir = Path.Combine(dir, "logs");
            DataDir = Path.Combine(dir, "data");
            JavaDir = Path.Combine(dir, "generated-java");
            Directory.CreateDirectory(LogDir);
            Directory.CreateDirectory(DataDir);
            WorkDir = Path.Combine(Path.GetFullPath(Options.WorkRoot), RunId);
            Directory.CreateDirectory(WorkDir);
            Progress.OpenLog(Path.Combine(LogDir, "audit.log"));
        }

        private void Execute()
        {
            try { PrepareFolders(); }
            catch (Exception e)
            {
                if (!(e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is NotSupportedException)) { throw; }
                Fatal = "出力先または作業フォルダーを作れない: " + e.Message;
                Progress.Log(Fatal);
                FinishedAt = DateTime.Now;
                return;
            }
            try
            {
                Progress.Log("実行 ID " + RunId);
                Lanes.AddRange(Options.Lanes);
                Inspect();
                if (War != null) { Measure(); }
            }
            catch (OperationCanceledException) { Progress.Log("中止した"); }
            catch (Exception e)
            {
                Fatal = e.GetType().Name + ": " + e.Message;
                Progress.Log("想定外の失敗: " + e);
            }
            try { Finish(); }
            catch (Exception e)
            {
                Fatal = (Fatal == null ? "" : Fatal + "／") + "結果の出力に失敗: " + e.Message;
                Progress.Log("結果の出力に失敗: " + e);
            }
            FinishedAt = DateTime.Now;
        }

        private void Inspect()
        {
            Progress.Begin("WAR の棚卸し");
            string input = Path.Combine(WorkDir, "input");
            Directory.CreateDirectory(input);
            bool extract = Options.Compile && Lanes.Exists(delegate(Lane l) { return l.Requested && l.Kind != Lane.Existing; });
            try
            {
                War = WarInventory.Open(Options.WarPath, Path.Combine(WorkDir, "input.war"), input, extract, Options.Limits, Progress.Log, cancel.Token);
            }
            catch (Exception e)
            {
                if (!(e is IOException || e is InvalidDataException || e is UnauthorizedAccessException)) { throw; }
                WarError = e.Message;
                Progress.Log("WAR を開けない: " + e.Message);
                Diagnostic d = new Diagnostic();
                d.Phase = "棚卸し";
                d.UnitKey = Path.GetFileName(Options.WarPath);
                d.Category = "WAR 構造";
                d.Message = "WAR を開けない: " + e.Message;
                d.Advice = "WAR を作り直すか、転送時の破損を確認する";
                AddProblem(d);
                return;
            }
            Problems.AddRange(War.Problems);
            int pages = War.Items.FindAll(delegate(SourceItem s) { return s.IsPage; }).Count;
            int tags = War.Items.FindAll(delegate(SourceItem s) { return s.IsTag; }).Count;
            Progress.Log(string.Format(CultureInfo.InvariantCulture, "ページ {0} 件、タグファイル {1} 件、断片など {2} 件", pages, tags, War.Items.Count - pages - tags));
            if (pages == 0)
            {
                Notices.Add("翻訳対象の JSP が WAR 内にない" + (War.NestedWars.Count == 0 ? ""
                    : "。中に別の WAR がある（" + string.Join("、", War.NestedWars.ToArray()) + "）。EAR などを選んだときは、中の WAR を取り出して 1 つずつ指定する"));
            }
        }

        private void Measure()
        {
            int pages = War.Items.FindAll(delegate(SourceItem s) { return s.IsPage; }).Count;
            List<Lane> compile = Options.Compile ? Lanes.FindAll(delegate(Lane l) { return l.Requested && l.Kind != Lane.Existing; }) : new List<Lane>();
            Progress.SetTotal(pages * compile.Count);
            if (War.Extracted)
            {
                ResourceList = Path.Combine(WorkDir, "resources.tsv");
                War.WriteResources(ResourceList);
            }
            foreach (Lane l in Lanes)
            {
                if (l.Kind == Lane.Existing || !l.Requested) { continue; }
                if (l.Status == "失敗") { continue; } // 環境チェックの段階で使えないと分かった方式。理由は記録済み
                if (!Options.Compile) { l.Status = "未実行"; l.StatusReason = "WAR を信頼する指定がないため、コンパイルしない"; continue; }
                if (Cancelled) { l.Status = "中止"; l.StatusReason = "開始前に中止された"; continue; }
                Progress.Begin("翻訳・コンパイル: " + l.Title);
                try { new LaneRunner(this, l).Execute(); }
                catch (Exception e)
                {
                    // 片方の方式が失敗しても、残りの方式は最後まで進める
                    l.Status = "失敗";
                    l.StatusReason = e.GetType().Name + ": " + e.Message;
                    Progress.Log("[" + l.Title + "] 失敗: " + e);
                }
                Progress.Log("[" + l.Title + "] " + l.Status + (l.StatusReason == null ? "" : "（" + l.StatusReason + "）"));
            }
            ReadExisting();
        }

        private void ReadExisting()
        {
            List<ExistingInput> inputs = new List<ExistingInput>(Options.Existing);
            if (War.Precompiled.Count > 0)
            {
                ExistingInput w = new ExistingInput();
                w.Side = "war";
                inputs.Add(w);
            }
            foreach (ExistingInput i in inputs)
            {
                if (i.Side != "war" && i.IsEmpty) { continue; }
                CheckCancelled();
                Lane l = new Lane();
                l.Kind = Lane.Existing;
                l.Method = "既存生成物の読取り";
                l.Requested = true;
                if (i.Side == "war")
                {
                    l.Id = "existWar";
                    l.Title = "WAR 内の事前コンパイル済み";
                    l.Basis = "WAR に同梱された class。どの製品版で作られたかは不明（web.xml で割り当て済みなら、どの版でも再コンパイルされず、このまま使われる）";
                }
                else
                {
                    bool verified = ExistingReader.Verify(i, War.Sha256, l) && i.Side != "any";
                    l.Id = i.Side == "old" ? "existOld" : (i.Side == "new" ? "existNew" : "existAny");
                    l.Side = verified ? i.Side : "";
                    string side = i.Side == "any" ? "" : " " + i.Expected;
                    l.Title = "既存生成物" + side + (verified ? "" : "（由来不明）");
                    l.Basis = verified ? "出所ファイルで対象 WAR・製品版・実行世代を確認" : "由来を確認できないため単体で計測（製品版の集計には含めない）";
                }
                Progress.Begin("既存生成物の取込: " + l.Title);
                Lanes.Add(l);
                try { new ExistingReader(this, i, l).Execute(); }
                catch (Exception e)
                {
                    if (!(e is IOException || e is InvalidDataException || e is UnauthorizedAccessException)) { throw; }
                    l.Status = "失敗";
                    l.StatusReason = e.Message;
                    Progress.Log("[" + l.Title + "] 失敗: " + e.Message);
                }
            }
        }

        /// <summary>調査に使う生成 Java を残す。失敗と注意以上は、指定があれば結果フォルダーへ写す。</summary>
        internal void KeepJava(UnitResult u)
        {
            if (!Options.SaveJava || u.JavaPath == null || !File.Exists(u.JavaPath)) { return; }
            if (u.State == State.Measured && Level.Rank(u.Level) < 2) { return; }
            string dir = Path.Combine(JavaDir, u.LaneId);
            Directory.CreateDirectory(dir);
            string target = Path.Combine(dir, u.Fqcn + ".java");
            File.Copy(u.JavaPath, target, true);
            File.SetLastWriteTime(target, DateTime.Now);
        }

        private void Finish()
        {
            Progress.Begin("集計と出力");
            if (War != null)
            {
                new Comparer(this).Build();
                NumberClasses();
            }
            try { WarUnchanged = War == null ? (bool?)null : Archive.FileSha256(Options.WarPath) == War.Sha256; }
            catch (IOException e) { Notices.Add("調査後に元の WAR を確認できない: " + e.Message); }
            if (WarUnchanged == false) { Notices.Add("調査中に元の WAR が変更された。結果は開始時点の内容（SHA-256 " + War.Sha256 + "）に対するもの"); }
            FinishedAt = DateTime.Now;
            JsonPath = Path.Combine(DataDir, "result.json");
            new RawData(this).Write(JsonPath);
            string name = Path.GetFileName(OutputDir) + ".xlsx";
            ExcelPath = SaveExcel(Path.Combine(OutputDir, name));
            Progress.Log("Excel: " + ExcelPath);
            if (!Options.KeepWork) { CleanWork(); }
            else { Progress.Log("作業データを残した: " + WorkDir); }
        }

        /// <summary>出力先が開かれているなどで書けないときは、別名で保存する。</summary>
        private string SaveExcel(string path)
        {
            string dir = Path.Combine(WorkDir, "xlsx");
            string p = path;
            for (int i = 2; File.Exists(p); i++) { p = Path.Combine(Path.GetDirectoryName(path), Path.GetFileNameWithoutExtension(path) + "_" + i + ".xlsx"); }
            using (Workbook b = new Workbook(dir))
            {
                new Report(this, b).Build();
                b.Save(p);
                if (b.Truncated > 0) { Progress.Log("Excel の 1 セルの上限を超えた文字列を " + b.Truncated + " 件短縮した（全文は result.json）"); }
            }
            return p;
        }

        private void CleanWork()
        {
            for (int i = 0; i < 5; i++)
            {
                try { if (Directory.Exists(WorkDir)) { Directory.Delete(WorkDir, true); } return; }
                catch (IOException) { Thread.Sleep(300); }
                catch (UnauthorizedAccessException) { Thread.Sleep(300); }
            }
            Progress.Log("作業データを消しきれなかった。手動で削除できる: " + WorkDir);
        }

        private void NumberClasses()
        {
            int n = 0;
            foreach (Lane l in Lanes)
            {
                List<string> keys = new List<string>(l.Units.Keys);
                keys.Sort(StringComparer.Ordinal);
                foreach (string k in keys) { foreach (ClassRecord c in l.Units[k].Classes) { c.Id = "C" + (++n).ToString("D6", CultureInfo.InvariantCulture); } }
            }
        }

        /// <summary>
        /// 終了コード: 0 = 対象をすべて測定できた、1 = 完了したが上限超過・失敗・部分測定・未測定がある、2 = 続行不能、3 = 中止。
        /// </summary>
        public int ExitCode
        {
            get
            {
                if (Fatal != null || WarError != null) { return 2; }
                if (Cancelled) { return 3; }
                bool any = false;
                foreach (Lane l in Lanes)
                {
                    if (!l.Requested) { continue; }
                    any = true;
                    if (l.Status == "失敗") { return 1; }
                    foreach (UnitResult u in l.Units.Values) { if (u.State != State.Measured && u.State != State.Excluded) { return 1; } }
                }
                return any || War.Items.TrueForAll(delegate(SourceItem s) { return !s.IsPage; }) ? 0 : 1;
            }
        }
    }
}
