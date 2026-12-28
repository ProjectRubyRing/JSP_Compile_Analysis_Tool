using System;
using System.Collections.Generic;
using System.Globalization;

namespace JspAudit
{
    /// <summary>計測状態。互いに排他で、合計は必ず対象数に一致する。</summary>
    public static class State
    {
        public const string Measured = "完全測定";
        public const string Partial = "部分測定";
        public const string TooLong = "上限超過・コンパイル失敗";
        public const string Failed = "その他の失敗";
        public const string NotMeasured = "未測定";
        public const string Excluded = "対象外";
        public static readonly string[] All = { Measured, TooLong, Failed, Partial, NotMeasured, Excluded };
    }

    /// <summary>危険度。計測状態とは別の列にする。</summary>
    public static class Level
    {
        public const string Normal = "通常";
        public const string Notice = "注意";
        public const string Warning = "警告";
        public const string Danger = "危険";
        public const string Over = "上限超過";
        public const string Unknown = "判定不可";
        public static readonly string[] All = { Over, Danger, Warning, Notice, Normal, Unknown };

        public static int Rank(string level)
        {
            switch (level)
            {
                case Over: return 5;
                case Danger: return 4;
                case Warning: return 3;
                case Notice: return 2;
                case Normal: return 1;
                default: return 0;
            }
        }
    }

    /// <summary>
    /// 調査用のしきい値。65,535 に対する百分率で持ち、丸め前の値で判定する。
    /// 既定の 80 / 90 / 95 % では、注意 52,428、警告 58,982、危険 62,259 bytes 以上になる。
    /// </summary>
    public sealed class Thresholds
    {
        public const long Limit = ClassFile.MaxCodeLength;
        public readonly decimal Notice;
        public readonly decimal Warning;
        public readonly decimal Danger;

        public Thresholds() : this(80m, 90m, 95m) { }

        public Thresholds(decimal notice, decimal warning, decimal danger)
        {
            string e = Validate(notice, warning, danger);
            if (e != null) { throw new ArgumentException(e); }
            Notice = notice;
            Warning = warning;
            Danger = danger;
        }

        public static string Validate(decimal notice, decimal warning, decimal danger)
        {
            if (!(0m < notice && notice < warning && warning < danger && danger <= 100m))
            {
                return "しきい値は 0 < 注意 < 警告 < 危険 ≦ 100 の範囲で指定してください";
            }
            return null;
        }

        /// <summary>その百分率以上になる最小の bytes。</summary>
        public static long MinBytes(decimal percent)
        {
            return (long)Math.Ceiling(Limit * percent / 100m);
        }

        public string Judge(long bytes)
        {
            if (bytes < 1 || bytes > Limit) { throw new ArgumentOutOfRangeException("bytes", "code_length は 1～65535: " + bytes); }
            decimal used = bytes * 100m;
            if (used >= Danger * Limit) { return Level.Danger; }
            if (used >= Warning * Limit) { return Level.Warning; }
            if (used >= Notice * Limit) { return Level.Notice; }
            return Level.Normal;
        }

        public string Describe()
        {
            return string.Format(CultureInfo.InvariantCulture,
                "注意 {0}%以上（{3:N0} bytes～）／警告 {1}%以上（{4:N0} bytes～）／危険 {2}%以上（{5:N0} bytes～）",
                Notice, Warning, Danger, MinBytes(Notice), MinBytes(Warning), MinBytes(Danger));
        }
    }

    /// <summary>WAR 内の JSP・断片・タグなど 1 個。</summary>
    public sealed class SourceItem
    {
        public string Id;
        /// <summary>「WAR」または「WEB-INF/lib/xxx.jar」。</summary>
        public string Container;
        /// <summary>格納元の中での完全パス。</summary>
        public string EntryPath;
        /// <summary>アプリケーションから見えるパス。無ければ null。</summary>
        public string WebPath;
        public string Kind;
        public long Length;
        public long ActualLength;
        public string Sha256;
        /// <summary>それ自身がページとして翻訳される単位か。</summary>
        public bool IsPage;
        public bool IsTag;
        /// <summary>翻訳対象とした、または対象外とした根拠。</summary>
        public string UnitReason;
        /// <summary>
        /// web.xml の jsp-file からしか届かないページのとき、そのサーブレット名。
        /// EAP はこのサーブレットへサーバーの JSP 設定を渡さないので、翻訳条件が他のページと違う。
        /// </summary>
        public string JspFileServlet;
        /// <summary>同じ Web パスの別の資源に隠されているとき、その相手。</summary>
        public string HiddenBy;
        public string Bom;
        public string DeclaredEncoding;
        public string ConfigEncoding;
        public string Physical;
        public List<string> Notes = new List<string>();
        /// <summary>タグファイルのとき、エンジンが使うキー（パスまたは jar: URL）との照合用。</summary>
        public string TagSuffix;

        public string Display { get { return Container == "WAR" ? "/" + EntryPath : Container + "!/" + EntryPath; } }
        public string Key { get { return WebPath ?? Display; } }
    }

    /// <summary>取込関係 1 件。</summary>
    public sealed class IncludeRel
    {
        public const string Static = "静的include（指令）";
        public const string Prelude = "暗黙のprelude";
        public const string Coda = "暗黙のcoda";
        public const string Dynamic = "動的include（jsp:include）";
        public const string Forward = "forward（jsp:forward）";
        public const string TagFile = "タグファイル";

        public string Kind;
        /// <summary>この関係が属する翻訳単位（最上位のページまたはタグ）。受動走査では書かれていたファイル。</summary>
        public string Unit;
        public string Parent;
        public int? Line;
        public string Spec;
        public string Child;
        public string Resolution;
        public string Basis;
        public string LaneId;
        public string Note;
        public int Count = 1;
        /// <summary>最大メソッドの中で、この取込元に対応付いた命令 bytes（参考値）。</summary>
        public long? Bytes;
    }

    /// <summary>診断 1 件。</summary>
    public sealed class Diagnostic
    {
        public string LaneId;
        public string UnitKey;
        public string Phase;
        public string Id;
        public string Category;
        public string Message;
        public string Method;
        public string JavaFile;
        public int? JavaLine;
        public string JspFile;
        public int? JspLine;
        public string LineBasis;
        public string Advice;
        public string LogPath;
    }

    /// <summary>計測した .class 1 個。</summary>
    public sealed class ClassRecord
    {
        public string Id;
        public string LaneId;
        public string UnitKey;
        public string FilePath;
        public string Name;
        public string Role;
        public long Bytes;
        public string Sha256;
        public string Stage;
        public string Basis;
        public string ParseState;
        public string ParseError;
        public ClassFile File;

        public bool Parsed { get { return File != null; } }
    }

    /// <summary>最大メソッドの命令を、元のファイルごとに集計したもの（参考値）。</summary>
    public sealed class Contribution
    {
        public string File;
        public long Bytes;
        /// <summary>行番号 → bytes。</summary>
        public SortedDictionary<int, long> Lines = new SortedDictionary<int, long>();
    }

    /// <summary>ある測定方式での、翻訳対象 1 個の結果。</summary>
    public sealed class UnitResult
    {
        public string LaneId;
        public string Key;
        public bool IsTag;
        public SourceItem Source;
        public string State = JspAudit.State.NotMeasured;
        public string Detail;
        public string Level = JspAudit.Level.Unknown;
        public string Fqcn;
        public string JavaPath;
        public string SmapPath;
        public string FailedTag;
        public string LogPath;
        public long Millis;
        public List<ClassRecord> Classes = new List<ClassRecord>();
        public List<Diagnostic> Diagnostics = new List<Diagnostic>();
        public List<IncludeRel> Includes = new List<IncludeRel>();
        public List<Contribution> Contributions = new List<Contribution>();

        public ClassRecord MainClass;
        public long? MainBytes;
        public long? TotalBytes;
        public long? ServiceBytes;
        public long? Max;
        public ClassRecord MaxClass;
        public MethodInfo MaxMethod;
        public int MaxTies;
        public string Area;

        public long? Remaining { get { return Max.HasValue ? (long?)(Thresholds.Limit - Max.Value) : null; } }
        public double? Usage { get { return Max.HasValue ? (double?)((double)Max.Value / Thresholds.Limit) : null; } }
        public string MaxName
        {
            get { return MaxMethod == null ? null : MaxClass.Name + "." + MaxMethod.Name; }
        }
    }

    /// <summary>設定値 1 個と、その出どころ。</summary>
    public sealed class Setting
    {
        public string Name;
        public string Raw;
        public string Value;
        public string Origin;
        public string Note;
        public bool Applied = true;
    }

    /// <summary>測定方式（製品 8.1.0、製品 8.1.9、公開版など）1 本。</summary>
    public sealed class Lane
    {
        public const string Product = "製品";
        public const string Public = "公開版";
        public const string Existing = "既存生成物";

        public string Id;
        public string Title;
        public string Kind;
        /// <summary>「old」「new」または空。</summary>
        public string Side = "";
        /// <summary>測定方式の表示名。</summary>
        public string Method;
        /// <summary>製品との対応根拠。</summary>
        public string Basis;
        /// <summary>一覧に載せる短い根拠。</summary>
        public string BasisShort;
        public bool Requested;
        public string Status = "未実行";
        public string StatusReason;
        public DateTime? Started;
        public TimeSpan Elapsed;
        public string JavaExe;
        public string BootJar;
        /// <summary>復元したヘルパー JAR（jspaudit-*.jar）のあるフォルダー。</summary>
        public string HelperDir;
        public List<string> ModuleRoots = new List<string>();
        public List<string> ExtraJars = new List<string>();
        public List<string> ExtraModules = new List<string>();
        public List<string> SystemProperties = new List<string>();
        public List<Setting> Settings = new List<Setting>();
        public List<string> Evidence = new List<string>();
        public List<string> Warnings = new List<string>();
        public EapInfo Eap;
        public string LogPath;
        public string ScratchDir;
        public string Stage;

        public Dictionary<string, object> Engine;
        public Dictionary<string, object> Options;
        /// <summary>jsp-file だけから届くページの翻訳に使った設定（サーブレット名 → 実際に効いた値）。</summary>
        public Dictionary<string, Dictionary<string, object>> JspFileOptions = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
        public Dictionary<string, object> WebApp;
        public Dictionary<string, UnitResult> Units = new Dictionary<string, UnitResult>(StringComparer.Ordinal);

        public string JavaVersion { get { return Engine == null ? null : Json.Str(Json.Obj(Json.Get(Engine, "java")), "runtime"); } }
        public string JastowVersion { get { return Engine == null ? null : Json.Str(Engine, "jastowVersion"); } }
        public string EcjVersion { get { return Engine == null ? null : Json.Str(Engine, "ecjVersion"); } }

        public UnitResult Find(string key)
        {
            UnitResult r;
            return key != null && Units.TryGetValue(key, out r) ? r : null;
        }
    }

    /// <summary>旧・新と参考を並べた比較 1 行。</summary>
    public sealed class Comparison
    {
        public SourceItem Source;
        public string Key;
        public UnitResult Old;
        public UnitResult New;
        public UnitResult RefOld;
        public UnitResult RefNew;
        /// <summary>製品どうしの差を計算してよいか。</summary>
        public bool Comparable;
        public string CompareNote;
        public long? DiffMain;
        public long? DiffService;
        public long? DiffMax;
        public string MaxMoved;
        public string Conditions;
        public bool RefComparable;
        public long? RefDiffMax;
        /// <summary>製品側の優先順位（1 が最優先）。0 は順位なし。</summary>
        public int Priority;
        public string PriorityLabel;
        public string Reason;
        public int RefPriority;
        public string RefPriorityLabel;
        public string RefReason;

        public UnitResult Focus { get { return New != null && (New.Max.HasValue || New.State == State.TooLong) ? New : (Old != null && (Old.Max.HasValue || Old.State == State.TooLong) ? Old : New ?? Old); } }
        public UnitResult RefFocus { get { return RefNew != null && (RefNew.Max.HasValue || RefNew.State == State.TooLong) ? RefNew : (RefOld ?? RefNew); } }
    }
}
