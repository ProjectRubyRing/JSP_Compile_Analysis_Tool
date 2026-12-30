// Undertow の JSP 設定を変えた場合の再コンパイルと、新版で失敗したページの対策。
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace JspAudit
{
    /// <summary>各ビットは「基準に対してこの属性を書き込む」を表す。未選択の属性は版ごとの設定を継承する。</summary>
    public sealed class JspVariant
    {
        private static readonly string[] Names = { "mapped-file", "generate-strings-as-char-arrays", "tag-pooling" };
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
            // 読取り専用の入力だけを共有し、JVM・出力先・実効値・診断・タグの計測結果を分離する。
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
            if (servlet != null) { Detail = "jsp-file 専用。サーバーの JSP 設定は適用されません。" + Detail; }
        }
    }

    public sealed class SettingTrial
    {
        public readonly JspVariant Variant;
        public readonly string Id, Status, Reason, LogPath, Commands;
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
                    if (original != null && original.State == State.Measured) { Regressions++; }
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
                if (!r.Complete || r.Max > Thresholds.Limit || basis == null || !basis.Effective.HasValue ||
                    r.Effective == basis.Effective || r.Effective != (basis.Effective.Value | t.Variant.Mask)) { continue; }
                Candidates.Add(t.Variant.Label);
                // 基準で成功した他のページへの影響、設定数、最大メソッドの短さの順。最後は表の掲載順。
                if (Best == null || t.Regressions < Best.Regressions ||
                    (t.Regressions == Best.Regressions && (t.Variant.Overrides.Count < Best.Variant.Overrides.Count ||
                    (t.Variant.Overrides.Count == Best.Variant.Overrides.Count && r.Max < Best.Find(failure.Key).Max)))) { Best = t; }
            }
            if (Best != null)
            {
                Advice = lane.Kind == JspAudit.Lane.Estimate ? "推定上の候補です。対象版の ZIP で実測してください。" : "この対象でコンパイル成功。";
                if (Best.Regressions > 0) { Advice += "基準で成功した別の JSP が " + Best.Regressions + " 件失敗します。"; }
                Advice += "適用前にほかの JSP と動作・性能を確認してください。";
                return;
            }
            Diagnostic d = failure.Diagnostics.Find(delegate(Diagnostic x) { return x.Category == Classifier.MethodTooLong; });
            if (d == null && failure.Diagnostics.Count > 0) { d = failure.Diagnostics[0]; }
            string reason = lane.Trials.Count == 0 ? "設定比較は未実施です。"
                : failure.Source != null && failure.Source.JspFileServlet != null ? "jsp-file 専用のためサーバー設定は適用されません。"
                : failed == JspVariant.All.Length - 1 ? "7 通りすべてで失敗しました。"
                : "実効値の変更と完全測定を確認できた候補がありません。10 の結果を確認してください。";
            Advice = reason + (d == null || string.IsNullOrEmpty(d.Advice) ? "08 の診断を確認してください。" : d.Advice);
        }
    }
}
