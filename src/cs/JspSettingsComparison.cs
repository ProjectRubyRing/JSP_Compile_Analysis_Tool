// Undertow の JSP 設定を変えた場合の再コンパイルと、新版で失敗したページの対策。
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace JspAudit
{
    /// <summary>各ビットは「基準に対してこの属性を書き込む」を表す。未選択の属性は版ごとの設定を継承する。</summary>
    public sealed class JspVariant
    {
        public static readonly string[] Marks = { "①", "②", "③" };
        public static readonly string[] Names = { "mapped-file", "generate-strings-as-char-arrays", "tag-pooling" };
        /// <summary>報告書に載せる、設定 1 つずつの説明。</summary>
        public static readonly string[] Meanings = {
            "HTML を 1 行ずつ出力する命令を、複数行まとめて出力する命令に変えます。HTML の行数が多い JSP で短くなります。",
            "HTML の文字列を char 配列にまとめて持ち、出力命令の数を減らします。HTML の量が多い JSP で短くなります。",
            "JSTL などのカスタムタグの使い回しをやめ、使うたびに作ります。タグの多い JSP で短くなることがありますが、タグの種類や版によっては長くなります。"
        };
        /// <summary>01 の狭い欄に 1 行で収まる説明。</summary>
        public static readonly string[] ShortMeanings = {
            "HTML を複数行まとめて出力します。HTML の行数が多い JSP で短くなります。",
            "HTML を char 配列にまとめます。HTML の量が多い JSP で短くなります。",
            "JSTL などのタグの使い回しをやめます。タグの多い JSP で効くことがあります。"
        };
        private static readonly bool[] Values = { false, true, false };
        public static readonly JspVariant[] All = {
            new JspVariant(0, "基準"), new JspVariant(1, "①"), new JspVariant(2, "②"), new JspVariant(4, "③"),
            new JspVariant(3, "①②"), new JspVariant(5, "①③"), new JspVariant(6, "②③"), new JspVariant(7, "①②③")
        };

        public readonly int Mask;
        public readonly string Label;
        public readonly Dictionary<string, string> Overrides = new Dictionary<string, string>(StringComparer.Ordinal);

        private JspVariant(int mask, string label)
        {
            Mask = mask;
            Label = label;
            for (int i = 0; i < Names.Length; i++)
            {
                if ((mask & (1 << i)) != 0) { Overrides.Add(Names[i], Values[i] ? "true" : "false"); }
            }
        }

        /// <summary>「mapped-file=false」。</summary>
        public static string Assignment(int i) { return Names[i] + "=" + (Values[i] ? "true" : "false"); }

        public bool Has(int i) { return (Mask & (1 << i)) != 0; }

        /// <summary>「① mapped-file=false と ③ tag-pooling=false」。設定を変えないときは「変更なし」。</summary>
        public string Words(string separator)
        {
            List<string> parts = new List<string>();
            for (int i = 0; i < Names.Length; i++) { if (Has(i)) { parts.Add(Marks[i] + " " + Assignment(i)); } }
            return parts.Count == 0 ? "変更なし" : string.Join(separator, parts.ToArray());
        }

        /// <summary>報告書の見出し。JSON の variant は「基準」のままにする。</summary>
        public string Heading { get { return Mask == 0 ? "変更なし" : Label; } }

        /// <summary>設定ファイルや製品既定で、すでに指定の値になっている属性。値を読めなければ null。</summary>
        internal static int? MaskOf(List<Setting> settings)
        {
            int mask = 0;
            for (int i = 0; i < Names.Length; i++)
            {
                Setting s = settings.Find(delegate(Setting x) { return x.Name == Names[i]; });
                bool value;
                if (s == null || !bool.TryParse(s.Value, out value)) { return null; }
                if (value == Values[i]) { mask |= 1 << i; }
            }
            return mask;
        }

        /// <summary>
        /// この条件と同じ値になる、最も少ない変更。基準ですでに指定の値になっている属性は、書き込んでも結果が変わらない。
        /// 同じ入力をもう一度コンパイルせず、その条件の結果を使う。
        /// </summary>
        internal JspVariant Reduced(Lane basis)
        {
            int? already = MaskOf(basis.Settings);
            int mask = already.HasValue ? Mask & ~already.Value : Mask;
            return Array.Find(All, delegate(JspVariant v) { return v.Mask == mask; });
        }

        public string Commands(string container)
        {
            // WAR や設定ファイルに含まれる任意の文字列を、コピーして実行するコマンドに埋め込まない。
            if (!Regex.IsMatch(container, @"\A[A-Za-z0-9_.-]+\z")) { container = "<対象のコンテナー名>"; }
            List<string> lines = new List<string>();
            foreach (string name in Names)
            {
                string value;
                if (Overrides.TryGetValue(name, out value))
                {
                    lines.Add("/subsystem=undertow/servlet-container=" + container + "/setting=jsp:write-attribute(name=" + name + ", value=" + value + ")");
                }
            }
            return string.Join("\n", lines.ToArray());
        }

        internal Lane CreateLane(Lane basis)
        {
            // 読取り専用の入力だけを共有し、出力先・実効値・診断・タグの計測結果を分離する。
            Lane trial = new Lane {
                Id = basis.Id + "-" + Mask, Title = basis.Title + " " + Label, Kind = basis.Kind, Side = basis.Side,
                Requested = true, IsTrial = true, JavaExe = basis.JavaExe, BootJar = basis.BootJar, HelperDir = basis.HelperDir,
                EstimatorJar = basis.EstimatorJar, EstimateDir = basis.EstimateDir, EstimateCache = basis.EstimateCache,
                EstimateAs = basis.EstimateAs, ModuleRoots = basis.ModuleRoots, ExtraJars = basis.ExtraJars,
                ExtraModules = basis.ExtraModules, SystemProperties = basis.SystemProperties, Container = basis.Container
            };
            foreach (Setting s in basis.Settings)
            {
                string value;
                trial.Settings.Add(Overrides.TryGetValue(s.Name, out value) ? new Setting { Name = s.Name, Value = value, Origin = Label } : s);
            }
            return trial;
        }

        // 入力ではなく、翻訳器が返した実効値で確認する。各ビットが 1 なら指定の値と一致。
        internal static int? Effective(Dictionary<string, object> options)
        {
            int value = 0;
            for (int i = 0; i < Names.Length; i++)
            {
                object flag = Json.Get(options, Names[i]);
                if (!(flag is bool)) { return null; }
                if ((bool)flag == Values[i]) { value |= 1 << i; }
            }
            return value;
        }

        public static string Flags(int? effective)
        {
            if (!effective.HasValue) { return null; }
            string[] flags = new string[Names.Length];
            for (int i = 0; i < Names.Length; i++)
            {
                flags[i] = Flag(effective.Value, i) ? "true" : "false";
            }
            return string.Join(" / ", flags);
        }

        private static bool Flag(int effective, int i) { return ((effective & (1 << i)) != 0) == Values[i]; }

        internal static Dictionary<string, bool> EffectiveValues(int? effective)
        {
            if (!effective.HasValue) { return null; }
            Dictionary<string, bool> values = new Dictionary<string, bool>();
            for (int i = 0; i < Names.Length; i++) { values.Add(Names[i], Flag(effective.Value, i)); }
            return values;
        }
    }

    /// <summary>追加条件では class や行ごとの内訳を保持せず、比較に必要な値だけを残す。</summary>
    public sealed class SettingResult
    {
        public readonly string Key, State, Detail, MaxName;
        public readonly long? Max, Service, Main, Total, DiffMax, DiffService, DiffMain, DiffTotal;
        public readonly int? Effective;
        public readonly bool? Compiled;
        public long? DiffVersions;
        public bool Complete { get { return State == JspAudit.State.Measured && Max.HasValue; } }
        public long? Remaining { get { return Thresholds.Limit - Max; } }

        /// <summary>同じ値になる別の条件の結果を写す。版間の差は条件ごとに計算し直すため、共有しない。</summary>
        internal SettingResult(SettingResult r, bool basis)
        {
            Key = r.Key; State = r.State; Detail = r.Detail; MaxName = r.MaxName;
            Max = r.Max; Service = r.Service; Main = r.Main; Total = r.Total;
            // 基準と同じ値になる条件なら、測れた長さの差はどれも 0
            DiffMax = basis && r.Complete ? 0 : r.DiffMax;
            DiffService = basis && r.Complete && r.Service.HasValue ? 0 : r.DiffService;
            DiffMain = basis && r.Complete ? 0 : r.DiffMain;
            DiffTotal = basis && r.Complete ? 0 : r.DiffTotal;
            Effective = r.Effective; Compiled = r.Compiled;
        }

        internal SettingResult(UnitResult basis, UnitResult u, Lane lane)
        {
            Key = u.Key;
            State = u.State;
            Max = u.Max;
            MaxName = u.MaxName;
            Service = u.ServiceBytes;
            Main = u.MainBytes;
            Total = u.TotalBytes;
            if (Complete || State == JspAudit.State.Partial) { Compiled = true; }
            else if (State == JspAudit.State.TooLong || State == JspAudit.State.Failed) { Compiled = false; }
            if (lane.IsTrial && Complete && basis != null && basis.State == JspAudit.State.Measured)
            {
                DiffMax = Max - basis.Max;
                DiffService = Service - basis.ServiceBytes;
                DiffMain = Main - basis.MainBytes;
                DiffTotal = Total - basis.TotalBytes;
            }
            Dictionary<string, object> options = lane.Options;
            string servlet = u.Source == null ? null : u.Source.JspFileServlet;
            if (servlet != null) { lane.JspFileOptions.TryGetValue(servlet, out options); }
            Effective = JspVariant.Effective(options);
            Detail = LaneRunner.OneLine(u.Detail);
            if (servlet != null) { Detail = "web.xml の jsp-file 専用のページです。サーバーの JSP 設定は効きません。" + Detail; }
        }
    }

    public sealed class SettingTrial
    {
        public readonly JspVariant Variant;
        public readonly string Id, Status, Reason, LogPath, Commands;
        /// <summary>再実行せずに結果を使った条件。基準と同じなら「基準」。自分で実行したときは null。</summary>
        public readonly string SameAs;
        public readonly List<string> Warnings;
        public readonly Dictionary<string, SettingResult> Units = new Dictionary<string, SettingResult>(StringComparer.Ordinal);
        public readonly int Pages, Succeeded, Failed, Regressions;

        internal SettingTrial(JspVariant variant, Lane basis, Lane trial)
        {
            Variant = variant;
            Id = trial.Id;
            Status = trial.Status;
            Reason = trial.StatusReason;
            LogPath = trial.LogPath;
            Warnings = trial.Warnings;
            Commands = variant.Commands(basis.Container);
            foreach (UnitResult u in trial.Units.Values)
            {
                UnitResult original = basis.Find(u.Key);
                SettingResult result = new SettingResult(original, u, trial);
                Units.Add(u.Key, result);
                if (u.IsTag) { continue; }
                Pages++;
                if (result.Complete) { Succeeded++; }
                if (result.Compiled == false)
                {
                    Failed++;
                    if (original != null && (original.State == State.Measured || original.State == State.Partial)) { Regressions++; }
                }
            }
            if (trial != basis)
            {
                foreach (UnitResult u in basis.Units.Values)
                {
                    if (Units.ContainsKey(u.Key)) { continue; }
                    UnitResult missing = new UnitResult { Key = u.Key, Source = u.Source, Detail = Reason ?? "この条件では翻訳されませんでした。" };
                    Units.Add(u.Key, new SettingResult(u, missing, trial));
                    if (!u.IsTag) { Pages++; }
                }
            }
        }

        internal SettingTrial(JspVariant variant, Lane basis, SettingTrial same)
        {
            Variant = variant;
            Id = basis.Id + "-" + variant.Mask;
            SameAs = same.Variant.Label;
            Status = same.Status;
            Reason = same.Reason;
            LogPath = same.LogPath;
            Warnings = same.Warnings;
            Commands = variant.Commands(basis.Container);
            foreach (SettingResult r in same.Units.Values) { Units.Add(r.Key, new SettingResult(r, same.Variant.Mask == 0)); }
            Pages = same.Pages;
            Succeeded = same.Succeeded;
            Failed = same.Failed;
            Regressions = same.Regressions;
        }

        public SettingResult Find(string key)
        {
            SettingResult result;
            return Units.TryGetValue(key, out result) ? result : null;
        }

        internal void CompareVersion(SettingTrial old)
        {
            foreach (SettingResult newer in Units.Values)
            {
                SettingResult older = old.Find(newer.Key);
                if (older != null && older.Complete && newer.Complete) { newer.DiffVersions = newer.Max - older.Max; }
            }
        }
    }

    /// <summary>新版で失敗した同一の翻訳対象について、実効値の変更と成功を確認できた条件だけを候補にする。</summary>
    public sealed class SettingRemedy
    {
        public readonly Lane Lane;
        public readonly UnitResult Failure;
        public readonly List<string> Candidates = new List<string>();
        public readonly SettingTrial Best;
        public readonly string Advice;

        /// <summary>基準で失敗した対象が、この条件で成功したか。翻訳器が返した実効値も、指定どおりに変わっている必要がある。</summary>
        internal static bool Fixes(SettingTrial trial, SettingResult basis, SettingResult r)
        {
            return trial.Variant.Mask != 0 && r != null && r.Complete && r.Max <= Thresholds.Limit && basis != null && basis.Compiled == false && basis.Effective.HasValue
                && r.Effective != basis.Effective && r.Effective == (basis.Effective.Value | trial.Variant.Mask);
        }

        internal SettingRemedy(Lane lane, UnitResult failure)
        {
            Lane = lane;
            Failure = failure;
            SettingResult basis = lane.Trials.Count == 0 ? null : lane.Trials[0].Find(failure.Key);
            int failed = 0;
            foreach (SettingTrial t in lane.Trials)
            {
                if (t.Variant.Mask == 0) { continue; }
                SettingResult r = t.Find(failure.Key);
                if (r == null) { continue; }
                if (r.Compiled == false) { failed++; }
                if (!Fixes(t, basis, r)) { continue; }
                Candidates.Add(t.Variant.Label);
                // 基準で成功した他のページへの影響、設定数、最大メソッドの短さの順。最後は表の掲載順。
                if (Best == null || t.Regressions < Best.Regressions ||
                    (t.Regressions == Best.Regressions && (t.Variant.Overrides.Count < Best.Variant.Overrides.Count ||
                    (t.Variant.Overrides.Count == Best.Variant.Overrides.Count && r.Max < Best.Find(failure.Key).Max)))) { Best = t; }
            }
            if (Best != null) { Advice = AdviceFor(Best); return; }
            Diagnostic d = failure.Diagnostics.Find(delegate(Diagnostic x) { return x.Category == Classifier.MethodTooLong; });
            if (d == null && failure.Diagnostics.Count > 0) { d = failure.Diagnostics[0]; }
            string reason = lane.Trials.Count == 0 ? "設定ごとの比較をしていません。"
                : failure.Source != null && failure.Source.JspFileServlet != null ? "web.xml の jsp-file 専用のページなので、サーバーの JSP 設定は効きません。"
                : failed == JspVariant.All.Length - 1 ? "7 通りのどの設定でも失敗しました。"
                : "成功を確認できた設定はありません（測定できなかった設定があります）。";
            Advice = reason + (d == null || string.IsNullOrEmpty(d.Advice) ? "「08_エラー・未測定」の診断を確認してください。" : d.Advice);
        }

        /// <summary>この対象に trial の設定を勧めるときの、確認事項。</summary>
        internal string AdviceFor(SettingTrial trial)
        {
            return (Lane.Kind == JspAudit.Lane.Estimate ? "推定では成功します。対象版の ZIP で実測してから適用してください。" : "この設定で成功することを実測しました。")
                + (trial.Regressions > 0 ? "ただし、いま成功している別の JSP が " + trial.Regressions + " 件失敗します。" : "")
                + "適用前に、ほかの JSP の動作と性能も確認してください。"
                + (Failure.Source != null && Failure.Source.AlsoJspFile != null ? "web.xml の jsp-file から使う経路には設定が効かず、失敗が残ります。" : "");
        }
    }

    /// <summary>1 つの条件を WAR 全体に適用したときの成否。</summary>
    public sealed class SettingOutcome
    {
        public readonly SettingTrial Trial;
        /// <summary>基準で失敗し、この条件で成功した件数。</summary>
        public int Fixed;
        /// <summary>設定で直る見込みのある失敗のうち、この条件でも失敗した件数。</summary>
        public int Left;
        /// <summary>基準で成功し、この条件で失敗する対象。</summary>
        public readonly List<string> Broken = new List<string>();
        /// <summary>この条件の結果を得られなかった件数。成功とも失敗とも数えない。</summary>
        public int Unknown;
        /// <summary>この条件で成功した中で、上限に最も近い対象。</summary>
        public SettingResult Tightest;

        internal SettingOutcome(SettingTrial trial) { Trial = trial; }

        /// <summary>この条件にしても残る問題の数。0 なら、失敗していた対象がすべて成功し、新しい失敗もない。</summary>
        public int Remaining { get { return Left + Broken.Count + Unknown; } }
    }

    /// <summary>
    /// 失敗した対象を 1 つの設定で全部成功させられるかを、WAR 全体で判定する。
    /// JSP 設定は servlet-container 全体に効くため、対象ごとの候補ではなく、同じ条件での全対象の結果で決める。
    /// </summary>
    public sealed class SettingSummary
    {
        public const string NotCompared = "比較なし";
        public const string NoFailure = "失敗なし";
        public const string Unrelated = "設定とは別の原因だけ";
        public const string All = "全件成功";
        public const string Some = "一部成功";
        public const string None = "成功なし";

        public readonly Lane Lane;
        public readonly string Verdict;
        /// <summary>設定で直る見込みを調べる失敗（上限による失敗と、いずれかの設定で成功に変わった失敗）。</summary>
        public readonly List<UnitResult> Targets = new List<UnitResult>();
        /// <summary>Targets のうち、7 通りすべてで失敗を確認したもの。</summary>
        public readonly List<UnitResult> Never = new List<UnitResult>();
        /// <summary>Targets のうち、成功を確認できず、結果を得られなかった条件が残るもの。</summary>
        public readonly List<UnitResult> Undecided = new List<UnitResult>();
        /// <summary>構文エラーや依存不足など、設定とは別の原因で失敗したもの。</summary>
        public readonly List<UnitResult> Others = new List<UnitResult>();
        /// <summary>web.xml の jsp-file 専用で、サーバーの JSP 設定が効かない失敗。</summary>
        public readonly List<UnitResult> Outside = new List<UnitResult>();
        public readonly List<SettingOutcome> Outcomes = new List<SettingOutcome>();
        /// <summary>全件成功し、新しい失敗もない条件のうち、これ以上減らせない組み合わせ。</summary>
        public readonly List<SettingOutcome> Minimal = new List<SettingOutcome>();
        /// <summary>勧める条件。残る問題が最も少なく、変更数が少なく、余裕が大きいもの。改善しなければ null。</summary>
        public readonly SettingOutcome Best;
        /// <summary>Best と同じだけ問題を解消する条件のうち、上限までの余裕が最も大きいもの。</summary>
        public readonly SettingOutcome Widest;
        public readonly int Compiled;
        /// <summary>基準の結果を得られなかった件数。0 でなければ「全件」とは言えない。</summary>
        public readonly int Unmeasured;

        public SettingSummary(Lane lane)
        {
            Lane = lane;
            SettingTrial basis = lane.Trials.Count == 0 ? null : lane.Trials[0];
            List<UnitResult> units = new List<UnitResult>();
            foreach (UnitResult u in lane.Units.Values) { if (u.State != State.Excluded) { units.Add(u); } }
            units.Sort(delegate(UnitResult a, UnitResult b) { return string.CompareOrdinal(a.Key, b.Key); });
            HashSet<string> targets = new HashSet<string>(StringComparer.Ordinal);
            foreach (UnitResult u in units)
            {
                if (u.State == State.Measured || u.State == State.Partial) { Compiled++; continue; }
                if (u.State == State.NotMeasured) { Unmeasured++; }
                if (u.State != State.TooLong && u.State != State.Failed) { continue; }
                SettingResult before = basis == null ? null : basis.Find(u.Key);
                bool fixable = lane.Trials.Exists(delegate(SettingTrial t) { return SettingRemedy.Fixes(t, before, t.Find(u.Key)); });
                if (fixable) { Targets.Add(u); targets.Add(u.Key); }
                else if (u.Source != null && u.Source.JspFileServlet != null) { Outside.Add(u); }
                else if (Limit(lane, u, 0))
                {
                    Targets.Add(u);
                    targets.Add(u.Key);
                    if (basis == null) { continue; }
                    bool all = lane.Trials.TrueForAll(delegate(SettingTrial t) { SettingResult r = t.Find(u.Key); return r != null && r.Compiled == false; });
                    (all ? Never : Undecided).Add(u);
                }
                else { Others.Add(u); }
            }
            if (basis == null) { Verdict = NotCompared; return; }
            foreach (SettingTrial t in lane.Trials)
            {
                SettingOutcome o = new SettingOutcome(t);
                Outcomes.Add(o);
                foreach (UnitResult u in units)
                {
                    SettingResult r = t.Find(u.Key);
                    bool before = u.State == State.Measured || u.State == State.Partial;
                    if (targets.Contains(u.Key))
                    {
                        if (t.Variant.Mask != 0 && SettingRemedy.Fixes(t, basis.Find(u.Key), r)) { o.Fixed++; }
                        else if (r != null && r.Compiled == false) { o.Left++; }
                        else { o.Unknown++; }
                    }
                    else if (before && (r == null || !r.Compiled.HasValue)) { o.Unknown++; }
                    else if (before && !r.Compiled.Value) { o.Broken.Add(u.Key); }
                    if (r != null && r.Complete && (o.Tightest == null || r.Max > o.Tightest.Max)) { o.Tightest = r; }
                }
            }
            foreach (SettingOutcome o in Outcomes)
            {
                if (o.Trial.Variant.Mask == 0 || o.Fixed == 0) { continue; }
                if (o.Remaining < Targets.Count && (Best == null || Better(o, Best))) { Best = o; }
                if (o.Remaining != 0) { continue; }
                int mask = o.Trial.Variant.Mask;
                if (!Outcomes.Exists(delegate(SettingOutcome x)
                {
                    int less = x.Trial.Variant.Mask;
                    return less != 0 && less != mask && (less & mask) == less && x.Fixed > 0 && x.Remaining == 0;
                })) { Minimal.Add(o); }
            }
            foreach (SettingOutcome o in Outcomes)
            {
                if (Best != null && o.Trial.Variant.Mask != 0 && o.Remaining == Best.Remaining && (Widest == null || Room(o) > Room(Widest))) { Widest = o; }
            }
            Verdict = Targets.Count == 0 ? (Others.Count + Outside.Count == 0 ? NoFailure : Unrelated) : Minimal.Count > 0 ? All : Targets.Count > Never.Count + Undecided.Count ? Some : None;
        }

        private static bool Better(SettingOutcome a, SettingOutcome b)
        {
            if (a.Remaining != b.Remaining) { return a.Remaining < b.Remaining; }
            if (a.Broken.Count != b.Broken.Count) { return a.Broken.Count < b.Broken.Count; }
            int x = a.Trial.Variant.Overrides.Count, y = b.Trial.Variant.Overrides.Count;
            return x != y ? x < y : Room(a) > Room(b);
        }

        private static long Room(SettingOutcome o) { return o.Tightest == null ? 0 : o.Tightest.Remaining.Value; }

        /// <summary>class の大きさの制限による失敗か。タグの失敗に巻き込まれたページは、タグ側の原因で決める。</summary>
        internal static bool Limit(Lane lane, UnitResult u, int depth)
        {
            if (u.State == State.TooLong) { return true; }
            if (u.FailedTag != null)
            {
                UnitResult tag = lane.Find(u.FailedTag);
                return tag != null && tag != u && depth < 8 && Limit(lane, tag, depth + 1);
            }
            return u.Diagnostics.Exists(delegate(Diagnostic d)
            {
                return d.Category == Classifier.MethodTooLong || d.Category == Classifier.StringConstant || d.Category == Classifier.ConstantPool || d.Category == Classifier.ClassStructure;
            });
        }
    }
}
