// Undertow の JSP 設定を変えた場合の再コンパイルと、新版で失敗したページの対策。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace JspAudit
{
    /// <summary>各ビットは「基準に対してこの属性を書き込む」を表す。未選択の属性は版ごとの設定を継承する。</summary>
    public sealed class JspVariant
    {
        public static readonly string[] Marks = { "①", "②", "③" };
        public static readonly string[] Names = { "mapped-file", "generate-strings-as-char-arrays", "tag-pooling" };
        /// <summary>報告書に載せる、設定 1 つずつの働き。</summary>
        public static readonly string[] Meanings = {
            "HTML などの固定文を、複数行まとめて書き出す",
            "HTML などの固定文を、文字配列に置いて書き出す",
            "カスタムタグを使い回さず、毎回作って破棄する"
        };
        /// <summary>メソッド長への影響。</summary>
        public static readonly string[] Influences = {
            "1 行ずつ書き出す命令が減り、メソッドが短くなります。",
            "書き出す命令が減り、メソッドが短くなります。代わりに、配列を作る初期化処理（<clinit>）が長くなります。",
            "タグの種類と版によって、メソッドが短くなる場合と長くなる場合があります。"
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

        /// <summary>この設定を変えたときの値。</summary>
        public static bool Value(int i) { return Values[i]; }

        /// <summary>「mapped-file=false」。</summary>
        public static string Assignment(int i) { return Names[i] + "=" + (Values[i] ? "true" : "false"); }

        public bool Has(int i) { return (Mask & (1 << i)) != 0; }

        /// <summary>「① mapped-file=false と ③ tag-pooling=false」。</summary>
        public string Words(string separator)
        {
            List<string> parts = new List<string>();
            for (int i = 0; i < Names.Length; i++) { if (Has(i)) { parts.Add(Marks[i] + " " + Assignment(i)); } }
            return parts.Count == 0 ? Before : string.Join(separator, parts.ToArray());
        }

        /// <summary>設定を変えていない状態の、報告書での呼び方。JSON の variant は「基準」のままにする。</summary>
        public const string Before = "変更前";

        /// <summary>「①」「①と②」「①と②と③」。</summary>
        public string Joined
        {
            get
            {
                List<string> parts = new List<string>();
                for (int i = 0; i < Names.Length; i++) { if (Has(i)) { parts.Add(Marks[i]); } }
                return string.Join("と", parts.ToArray());
            }
        }

        /// <summary>報告書の見出し。「変更前」「①だけ」「①と②」「①②③」。</summary>
        public string Heading { get { return Mask == 0 ? Before : Overrides.Count == 1 ? Label + "だけ" : Overrides.Count == 2 ? Joined : Label; } }

        /// <summary>JSON の呼び方（「基準」「①②」）から、報告書の見出しを得る。</summary>
        public static string HeadingOf(string label) { return Array.Find(All, delegate(JspVariant v) { return v.Label == label; }).Heading; }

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

        public string Commands(string container) { return Commands(container, null); }

        /// <param name="profile">domain.xml のプロファイル名。standalone.xml のときは null。</param>
        public string Commands(string container, string profile)
        {
            string at = (string.IsNullOrEmpty(profile) ? "" : "/profile=" + Name(profile, "<対象のプロファイル名>"))
                + "/subsystem=undertow/servlet-container=" + Name(container, "<対象のコンテナー名>") + "/setting=jsp:write-attribute(name=";
            List<string> lines = new List<string>();
            foreach (string name in Names)
            {
                string value;
                if (Overrides.TryGetValue(name, out value)) { lines.Add(at + name + ", value=" + value + ")"); }
            }
            return string.Join("\n", lines.ToArray());
        }

        /// <summary>変更した設定を反映するコマンド。ドメインモードでは、全サーバーを再読み込みする。</summary>
        public static string Reload(string profile) { return string.IsNullOrEmpty(profile) ? ":reload" : ":reload-servers"; }

        /// <summary>WAR や設定ファイルに含まれる任意の文字列を、コピーして実行するコマンドに埋め込まない。</summary>
        private static string Name(string name, string otherwise) { return Regex.IsMatch(name ?? "", @"\A[A-Za-z0-9_.-]+\z") ? name : otherwise; }

        internal Lane CreateLane(Lane basis)
        {
            // 読取り専用の入力だけを共有し、JVM・出力先・実効値・診断・タグの計測結果を分離する。
            Lane trial = new Lane {
                Id = basis.Id + "-" + Mask, Title = basis.Title + " " + Label, Kind = basis.Kind, Side = basis.Side,
                Requested = true, IsTrial = true, Variant = Label, JavaExe = basis.JavaExe, BootJar = basis.BootJar, HelperDir = basis.HelperDir,
                EstimatorJar = basis.EstimatorJar, EstimateDir = basis.EstimateDir, EstimateCache = basis.EstimateCache,
                EstimateAs = basis.EstimateAs, ModuleRoots = basis.ModuleRoots, ExtraJars = basis.ExtraJars,
                ExtraModules = basis.ExtraModules, SystemProperties = basis.SystemProperties, Container = basis.Container, Profile = basis.Profile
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

    /// <summary>生成 Java 全体の定型的な出力文とタグ処理の箇所数。実行回数やバイト数とは区別する。</summary>
    internal sealed class GeneratedJava
    {
        internal int Lines, Writes, ArrayWrites, PoolGets, ReuseChecks, TagCreates;

        internal static GeneratedJava Read(UnitResult u, Lane lane)
        {
            if (u.JavaPath == null || !File.Exists(u.JavaPath)) { return null; }
            string name = Json.Str(lane.OptionsFor(u), "java-encoding");
            Encoding encoding = Encoding.UTF8;
            if (!string.IsNullOrEmpty(name) && !name.Equals("UTF8", StringComparison.OrdinalIgnoreCase))
            {
                try { encoding = Encoding.GetEncoding(name); }
                catch (ArgumentException) { lane.Warnings.Add(u.Key + " の生成 Java の文字コードを認識できません（" + name + "）。"); return null; }
            }
            GeneratedJava counts = new GeneratedJava();
            try
            {
                using (StreamReader reader = new StreamReader(u.JavaPath, encoding))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        counts.Lines++;
                        string s = line.TrimStart();
                        if (s.StartsWith("out.write(", StringComparison.Ordinal))
                        {
                            if (s.StartsWith("out.write(_jspx_char_array_", StringComparison.Ordinal)) { counts.ArrayWrites++; }
                            else if (!s.StartsWith("out.write(\"", StringComparison.Ordinal) && !s.StartsWith("out.write('", StringComparison.Ordinal)) { continue; }
                            counts.Writes++;
                        }
                        else if (s.StartsWith("if (!_jspx_th_", StringComparison.Ordinal) && s.EndsWith("_reused) {", StringComparison.Ordinal)) { counts.ReuseChecks++; }
                        else if (s.StartsWith("_jsp_instancemanager.newInstance(_jspx_th_", StringComparison.Ordinal)) { counts.TagCreates++; }
                        else if (s.IndexOf("tagPool_", StringComparison.Ordinal) >= 0 && s.IndexOf(".get(", StringComparison.Ordinal) >= 0
                            && s.EndsWith(".class);", StringComparison.Ordinal)) { counts.PoolGets++; }
                    }
                }
            }
            catch (IOException e) { lane.Warnings.Add(u.Key + " の生成 Java を集計できません。" + e.Message); return null; }
            catch (UnauthorizedAccessException e) { lane.Warnings.Add(u.Key + " の生成 Java を集計できません。" + e.Message); return null; }
            return counts.Lines == 0 ? null : counts;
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
        internal readonly GeneratedJava Generated;
        internal readonly int? EstimatedOverLimit;
        internal readonly long? InitializerBytes, TagHelperBytes;
        internal readonly bool JspFileOnly;
        internal readonly string FailedTag, Cause;
        internal string Explanation, Effects;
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
            DiffMain = basis && r.Complete && r.Main.HasValue ? 0 : r.DiffMain;
            DiffTotal = basis && r.Complete && r.Total.HasValue ? 0 : r.DiffTotal;
            Effective = r.Effective; Compiled = r.Compiled;
            Generated = r.Generated; EstimatedOverLimit = r.EstimatedOverLimit;
            InitializerBytes = r.InitializerBytes; TagHelperBytes = r.TagHelperBytes;
            JspFileOnly = r.JspFileOnly; FailedTag = r.FailedTag; Cause = r.Cause;
        }

        internal SettingResult(UnitResult basis, UnitResult u, Lane lane)
        {
            Key = u.Key;
            State = u.State;
            Generated = u.Generated;
            EstimatedOverLimit = u.EstimatedOverLimit;
            FailedTag = u.FailedTag;
            Cause = u.Diagnostics.Count == 0 ? null : u.Diagnostics[0].Category;
            JspFileOnly = u.Source != null && u.Source.JspFileServlet != null;
            Max = u.Max;
            MaxName = u.MaxName;
            Service = u.ServiceBytes;
            Main = u.MainBytes;
            Total = u.TotalBytes;
            if (Complete && u.MainClass != null && u.MainClass.Parsed)
            {
                // 出力先やタグの処理が変わっても、最長のメソッドが同じ長さのままの場合がある。
                foreach (MethodInfo m in u.MainClass.File.Methods)
                {
                    if (m.Name == "<clinit>") { InitializerBytes = m.CodeLength; }
                    if (m.Name.StartsWith("_jspx_meth_", StringComparison.Ordinal) && m.CodeLength.HasValue)
                    {
                        TagHelperBytes = (TagHelperBytes ?? 0) + m.CodeLength;
                    }
                }
            }
            if (Complete || State == JspAudit.State.Partial) { Compiled = true; }
            else if (State == JspAudit.State.TooLong || State == JspAudit.State.Failed) { Compiled = false; }
            if (lane.IsTrial && Complete && basis != null && basis.State == JspAudit.State.Measured)
            {
                DiffMax = Max - basis.Max;
                DiffService = Service - basis.ServiceBytes;
                DiffMain = Main - basis.MainBytes;
                DiffTotal = Total - basis.TotalBytes;
            }
            Effective = JspVariant.Effective(lane.OptionsFor(u));
            Detail = LaneRunner.OneLine(u.Detail);
            if (JspFileOnly) { Detail = "web.xml の jsp-file 専用のページです。サーバーの JSP 設定は適用されません。" + Detail; }
        }
    }

    /// <summary>同じ版・同じ対象で、ほかの設定を固定して 1 項目だけ変えた結果を照合する。</summary>
    internal static class SettingExplanation
    {
        private static string N(long n) { return n.ToString("N0", CultureInfo.InvariantCulture); }

        private static string Change(long difference)
        {
            return difference == 0 ? "増減なし" : N(Math.Abs(difference)) + (difference < 0 ? " バイト減" : " バイト増");
        }

        private static string Method(SettingResult r)
        {
            return r.MaxName == null ? "最大メソッド" : r.MaxName.Substring(r.MaxName.LastIndexOf('.') + 1);
        }

        private static string Result(SettingResult r)
        {
            if (r == null || !r.Compiled.HasValue) { return "未測定"; }
            if (r.Complete) { return N(r.Max.Value) + " バイト"; }
            if (r.Compiled.Value) { return "部分測定"; }
            return r.State == State.TooLong ? "上限超過" : r.Cause ?? "コンパイル失敗";
        }

        private static string Summary(SettingResult basis, SettingResult r, SettingTrial trial, UnitResult original)
        {
            if (basis == null) { return "変更前の結果がないため、増減は分かりません。"; }
            if (r.JspFileOnly) { return "web.xml の jsp-file 専用のため、①②③は適用されません。"; }
            if (!r.Compiled.HasValue) { return "変更後は未測定です。" + r.Detail; }
            if (trial.SameAs == JspVariant.All[0].Label) { return "変更前から同じ設定のため、長さは変わりません。"; }
            if (!r.Complete)
            {
                return "変更後は" + Result(r) + "です。" + (r.FailedTag == null ? "" : "参照先の " + r.FailedTag + " が失敗しました。")
                    + (r.EstimatedOverLimit.HasValue ? "超過したメソッドの推定値です。" : "") + "増減は計算できません。";
            }
            if (!basis.Complete)
            {
                string cause = basis.FailedTag != null ? "参照先の " + basis.FailedTag + " が失敗" : Result(basis);
                string why = basis.EstimatedOverLimit.HasValue ? "変更前は上限超過時の推定値のため、差は計算していません。"
                    : "変更前の長さを確定できないため、削減量は不明です。";
                return "変更前は" + cause + "。変更後は成功し、最長は " + Method(r) + " です。" + why;
            }
            string method = Method(r);
            long diff = r.Max.Value - basis.Max.Value;
            string text = diff == 0 ? "最大メソッド長は変わりません。"
                : "最大メソッド長は " + N(Math.Abs(diff)) + (diff < 0 ? " バイト短くなりました。" : " バイト長くなりました。");
            if (basis.MaxName != r.MaxName)
            {
                text += "最長のメソッドが " + Method(basis) + " から " + method + " に変わりました。";
            }
            else if (original != null && original.Area == Areas.Declared) { text += "最長は JSP 宣言部の " + method + " です。"; }
            else { text += "最長は " + method + " です。"; }
            if (original != null && original.Contributions.Count > 0)
            {
                Contribution top = original.Contributions[0];
                if (top.File != r.Key && top.File != Smap.Unmapped && top.Bytes > basis.Max.Value / 2)
                {
                    text += "変更前の最長メソッドのうち、約 " + N(top.Bytes) + " バイトが " + top.File + " に対応します。";
                }
            }
            if (method != "_jspService" && r.DiffService.HasValue && r.DiffService.Value != 0)
            {
                text += "ページ本体（_jspService）は " + Change(r.DiffService.Value) + "。";
            }
            if (trial.SameAs != null) { text += "設定値が「" + JspVariant.HeadingOf(trial.SameAs) + "」と同じになるため、その結果を載せています。"; }
            return text;
        }

        private static string Evidence(int i, SettingResult before, SettingResult after)
        {
            GeneratedJava a = before.Generated, b = after.Generated;
            if (a == null || b == null) { return "生成 Java がそろわず、処理の違いは確認できません。"; }
            if (i == 2)
            {
                if (a.PoolGets == 0 && b.PoolGets == 0) { return "プールからタグを取得するコードは見つかりません。"; }
                if (a.PoolGets == b.PoolGets) { return "プールからの取得はどちらも " + N(a.PoolGets) + " か所です。"; }
                return "プールからの取得は " + N(a.PoolGets) + " か所から " + N(b.PoolGets) + " か所に変わりました。"
                    + (a.ReuseChecks > b.ReuseChecks ? "返却済みかを判定する分岐が " + N(a.ReuseChecks - b.ReuseChecks) + " か所減りました。"
                        : b.TagCreates > a.TagCreates ? "代わりにタグを個別に生成・解放する命令が必要になります。" : "");
            }
            if (i == 0 && a.ArrayWrites > 0 && a.ArrayWrites == b.ArrayWrites && a.Writes == b.Writes)
            {
                return "②ですでに文字配列にまとめているため、①を加えても書き出しは " + N(b.Writes) + " か所のままです。";
            }
            if (i == 1 && b.ArrayWrites == 0) { return "文字配列を使った書き出しは見つかりません。"; }
            if (a.Writes == b.Writes)
            {
                return i == 0 ? "行単位の出力をやめても、書き出しは " + N(b.Writes) + " か所のままです。"
                    : "書き出しは " + N(b.Writes) + " か所のままです。文字配列を参照する命令や初期化の分だけ長くなることがあります。";
            }
            return (i == 0 ? "複数行をまとめて出力し、" : "固定の文字列を文字配列に移し、")
                + "書き出しが " + N(a.Writes) + " か所から " + N(b.Writes) + " か所に" + (a.Writes > b.Writes ? "減り、出力の呼び出し命令を省けます。" : "増えました。");
        }

        private static string Compare(int i, SettingTrial previous, SettingTrial current, SettingResult r)
        {
            SettingResult before = previous.Find(r.Key);
            string mark = JspVariant.Marks[i];
            string title = previous.Variant.Mask == 0 ? mark + "だけ" : previous.Variant.Joined + "に" + mark + "を追加";
            if (before == null || !before.Compiled.HasValue || !r.Compiled.HasValue) { return title + "　未測定の条件があり、比較できません。"; }
            if (!before.Effective.HasValue || !r.Effective.HasValue) { return title + "　実際に使われた設定値を確認できません。"; }
            int bit = 1 << i;
            if (before.Effective == r.Effective && (before.Effective.Value & bit) != 0) { return title + "　変更前から設定済みです。"; }
            if (before.Effective == r.Effective || (before.Effective.Value | bit) != r.Effective)
            {
                return title + "　実際の設定値が指定と異なるため、効果を判定できません。";
            }
            string difference = before.Complete && r.Complete ? Change(r.Max.Value - before.Max.Value)
                : Result(before) + " → " + Result(r);
            if (r.State == State.Failed && before.State == State.Failed && r.Cause == before.Cause)
            {
                return title + "　どちらも" + Result(r) + "のため、長さを比較できません。";
            }
            string prefix = title + "　" + difference + "。";
            if (before.FailedTag != null)
            {
                SettingResult oldTag = previous.Find(before.FailedTag), tag = current.Find(before.FailedTag);
                if (oldTag != null && tag != null && tag.Complete)
                {
                    return prefix + "参照先のタグが成功しました。" + Evidence(i, oldTag, tag);
                }
            }
            string extra = "";
            if (i == 1 && before.InitializerBytes.HasValue && r.InitializerBytes > before.InitializerBytes)
            {
                extra = "配列などの初期化（<clinit>）は " + Change(r.InitializerBytes.Value - before.InitializerBytes.Value) + "。";
            }
            if (i == 2 && before.Max == r.Max && before.TagHelperBytes.HasValue && r.TagHelperBytes.HasValue && before.TagHelperBytes != r.TagHelperBytes)
            {
                extra = "タグ用の補助メソッドの合計は " + Change(r.TagHelperBytes.Value - before.TagHelperBytes.Value) + "。";
            }
            return prefix + Evidence(i, before, r) + extra;
        }

        internal static void Build(Lane lane)
        {
            SettingTrial[] byMask = new SettingTrial[JspVariant.All.Length];
            foreach (SettingTrial t in lane.Trials) { byMask[t.Variant.Mask] = t; }
            SettingTrial basis = byMask[0];
            foreach (SettingTrial t in lane.Trials)
            {
                if (t == basis) { continue; }
                foreach (SettingResult r in t.Units.Values)
                {
                    r.Explanation = Summary(basis.Find(r.Key), r, t, lane.Find(r.Key));
                    if (r.JspFileOnly) { r.Effects = "サーバーの JSP 設定の対象外です。"; continue; }
                    List<string> lines = new List<string>();
                    for (int i = 0; i < JspVariant.Names.Length; i++)
                    {
                        if (!t.Variant.Has(i)) { continue; }
                        int mask = t.Variant.Mask & ~(1 << i);
                        lines.Add(Compare(i, byMask[mask], t, r));
                    }
                    r.Effects = string.Join("\n", lines.ToArray());
                }
            }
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
            Commands = variant.Commands(basis.Container, basis.Profile);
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
            Commands = variant.Commands(basis.Container, basis.Profile);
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
            return trial.Variant.Mask != 0 && r != null && !r.JspFileOnly && r.Complete && r.Max <= Thresholds.Limit && basis != null && basis.Compiled == false && basis.Effective.HasValue
                && r.Effective != basis.Effective && r.Effective == (basis.Effective.Value | trial.Variant.Mask);
        }

        /// <summary>
        /// この対象を成功させる組み合わせのうち、これ以上減らせないもの。①だけで成功するなら、①を含むほかの組み合わせは挙げない。
        /// </summary>
        internal static List<JspVariant> Least(Lane lane, string key)
        {
            List<JspVariant> good = new List<JspVariant>();
            SettingResult basis = lane.Trials.Count == 0 ? null : lane.Trials[0].Find(key);
            foreach (SettingTrial t in lane.Trials) { if (Fixes(t, basis, t.Find(key))) { good.Add(t.Variant); } }
            return good.FindAll(delegate(JspVariant v) { return !good.Exists(delegate(JspVariant x) { return x != v && (x.Mask & v.Mask) == x.Mask; }); });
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
            if (Best != null)
            {
                Advice = (lane.Kind == JspAudit.Lane.Estimate ? "推定では成功します。対象版の ZIP で実測してから適用してください。" : "この設定で成功することを実測しました。")
                    + (Best.Regressions > 0 ? "ただし、変更前は成功している別の JSP が " + Best.Regressions + " 件失敗します。" : "")
                    + "適用前に、ほかの JSP の動作と性能も確認してください。"
                    + (failure.Source != null && failure.Source.AlsoJspFile != null ? "web.xml の jsp-file から使う経路には設定が効かず、失敗が残ります。" : "");
                return;
            }
            Diagnostic d = failure.Diagnostics.Find(delegate(Diagnostic x) { return x.Category == Classifier.MethodTooLong; });
            if (d == null && failure.Diagnostics.Count > 0) { d = failure.Diagnostics[0]; }
            string reason = lane.Trials.Count == 0 ? "設定を変えた測定をしていません。"
                : failure.Source != null && failure.Source.JspFileServlet != null ? "web.xml の jsp-file 専用のページなので、サーバーの JSP 設定は効きません。"
                : failed == JspVariant.All.Length - 1 ? "7 通りのどの設定でも失敗しました。"
                : "成功を確認できた設定はありません（測定できなかった設定があります）。";
            Advice = reason + (d == null || string.IsNullOrEmpty(d.Advice) ? "「08_エラー・未測定」の診断を確認してください。" : d.Advice);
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
        /// <summary>変更前の結果はあるが、この条件の結果を得られなかった件数。成功とも失敗とも数えない。</summary>
        public int Unknown;
        /// <summary>この条件でコンパイルに成功した件数。</summary>
        public int Succeeded;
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
        /// <summary>変更前の結果を得られなかった件数。設定を変えた効果は分からないため、条件ごとの件数には含めず、別に示す。</summary>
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
                    if (r != null && r.Compiled == true) { o.Succeeded++; }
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
                if (Best != null && o.Trial.Variant.Mask != 0 && o.Remaining == Best.Remaining && o.Broken.Count == Best.Broken.Count && o.Unknown == Best.Unknown && (Widest == null || Room(o) > Room(Widest))) { Widest = o; }
            }
            Verdict = Targets.Count == 0 ? (Others.Count + Outside.Count == 0 ? NoFailure : Unrelated)
                : Minimal.Count > 0 ? All : Targets.Count > Never.Count + Undecided.Count ? Some : None;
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
