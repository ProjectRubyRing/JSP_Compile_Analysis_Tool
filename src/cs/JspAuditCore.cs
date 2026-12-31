// 調査の処理: WAR の解析、コンパイル、class の読取り、比較
// このファイルの中の並び（検索すると、その区画の見出しに移れる）
//   Model:        調査の設定、レーン（測定の列）、測定結果の型
//   Json:         JSON の読み書き
//   Archive:      WAR・JAR の安全な読取りと展開
//   WarInventory: WAR の棚卸しと web.xml の解釈
//   JspScanner:   JSP の字句の走査と文字コードの判定
//   ClassFile:    class ファイルの読取り（code_length）
//   Smap:         SMAP の読取りと、取込元ごとの内訳
//   Eap:          EAP_HOME の検査と、JSP 設定の読取り
//   EapZip:       EAP の zip から、測定に使う EAP_HOME を組み立てる
//   HelperBuilder: Java のヘルパーを、指定された JDK でコンパイルする
//   JvmProcess:   Java の検査と、子プロセスの起動・監視
//   LaneProbe:    エンジンを読み込めるかの確認
//   LaneRunner:   レーンごとの翻訳・コンパイルと、結果の取込み
//   Existing:     既存の class・ログの取込み
//   Classifier:   診断の分類
//   Comparer:     版間の比較と優先順位
//   AuditRun:     調査全体の進行

using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using Microsoft.Win32.SafeHandles;

namespace JspAudit
{
    // ============================================================================================
    // Model: 調査の設定、レーン（測定の列）、測定結果の型
    // ============================================================================================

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
                "注意 {0}% 以上（{3:N0} バイト以上）／警告 {1}% 以上（{4:N0} バイト以上）／危険 {2}% 以上（{5:N0} バイト以上）",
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
        /// <summary>*.jsp として届くページが、web.xml の jsp-file からも使われるときの servlet-name。その経路にはサーバーの JSP 設定が効かない。</summary>
        public string AlsoJspFile;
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
        public const string Static = "静的 include（<%@ include %>）";
        public const string Prelude = "include-prelude（web.xml の指定）";
        public const string Coda = "include-coda（web.xml の指定）";
        public const string Dynamic = "動的 include（<jsp:include>）";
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

    /// <summary>1 つの版に対する実測、推定、または既存生成物の読取り。</summary>
    public sealed class Lane
    {
        public const string Product = "製品";
        public const string Estimate = "推定";
        public const string Existing = "既存生成物";
        /// <summary>WAR に同梱された事前コンパイル済みの class を読む方式の Id。</summary>
        public const string Bundled = "existWar";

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
        /// <summary>ZIP 内のモジュールに合わせてビルドしたヘルパー JAR のフォルダー。</summary>
        public string HelperDir;
        /// <summary>憶測モードで使うプログラムの JAR と、API の宣言（engine\estimate）、作ったものを残すフォルダー。</summary>
        public string EstimatorJar;
        public string EstimateDir;
        public string EstimateCache;
        /// <summary>憶測モードでまねる版（「8.1.0」か「8.1.9」）。</summary>
        public string EstimateAs;
        public List<string> ModuleRoots = new List<string>();
        public List<string> ExtraJars = new List<string>();
        public List<string> ExtraModules = new List<string>();
        public List<string> SystemProperties = new List<string>();
        public List<Setting> Settings = new List<Setting>();
        public string Container = "default";
        public readonly List<SettingTrial> Trials = new List<SettingTrial>();
        internal bool IsTrial;
        /// <summary>この方式の準備で見つかった問題。並行して測定しても順番が変わらないよう、終了後に方式の順で報告へ移す。</summary>
        internal readonly List<Diagnostic> Problems = new List<Diagnostic>();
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

        private static UnitResult Preferred(UnitResult older, UnitResult newer)
        {
            if (newer != null && (newer.Max.HasValue || newer.State == State.TooLong)) { return newer; }
            if (older != null && (older.Max.HasValue || older.State == State.TooLong)) { return older; }
            return newer ?? older;
        }
        public UnitResult Focus { get { return Preferred(Old, New); } }
        public UnitResult RefFocus { get { return Preferred(RefOld, RefNew); } }
    }

    // ============================================================================================
    // Json: JSON の読み書き
    // ============================================================================================

    /// <summary>外部ライブラリに頼らない小さな JSON 読み書き。オブジェクトは Dictionary、配列は List になる。</summary>
    public static class Json
    {
        public static object Parse(string text)
        {
            int i = 0;
            object v = Value(text, ref i, 0);
            White(text, ref i);
            if (i != text.Length) { throw new FormatException("JSON の後ろに余分な文字があります（位置 " + i + "）"); }
            return v;
        }

        private static void White(string s, ref int i)
        {
            while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\r' || s[i] == '\n' || s[i] == '\uFEFF')) { i++; }
        }

        private static object Value(string s, ref int i, int depth)
        {
            if (depth > 100) { throw new FormatException("JSON の入れ子が深すぎる"); }
            White(s, ref i);
            if (i >= s.Length) { throw new FormatException("JSON が途中で終わっています"); }
            char c = s[i];
            if (c == '{')
            {
                Dictionary<string, object> d = new Dictionary<string, object>(StringComparer.Ordinal);
                i++;
                White(s, ref i);
                if (i < s.Length && s[i] == '}') { i++; return d; }
                while (true)
                {
                    White(s, ref i);
                    string k = Str(s, ref i);
                    White(s, ref i);
                    Expect(s, ref i, ':');
                    d[k] = Value(s, ref i, depth + 1);
                    White(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    Expect(s, ref i, '}');
                    return d;
                }
            }
            if (c == '[')
            {
                List<object> a = new List<object>();
                i++;
                White(s, ref i);
                if (i < s.Length && s[i] == ']') { i++; return a; }
                while (true)
                {
                    a.Add(Value(s, ref i, depth + 1));
                    White(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    Expect(s, ref i, ']');
                    return a;
                }
            }
            if (c == '"') { return Str(s, ref i); }
            if (Word(s, ref i, "true")) { return true; }
            if (Word(s, ref i, "false")) { return false; }
            if (Word(s, ref i, "null")) { return null; }
            int start = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) { i++; }
            string num = s.Substring(start, i - start);
            long l;
            if (long.TryParse(num, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out l)) { return l; }
            double x;
            if (num.Length > 0 && double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out x)) { return x; }
            throw new FormatException("JSON として解釈できない文字（位置 " + start + "）");
        }

        private static bool Word(string s, ref int i, string w)
        {
            if (string.CompareOrdinal(s, i, w, 0, w.Length) != 0) { return false; }
            i += w.Length;
            return true;
        }

        private static void Expect(string s, ref int i, char c)
        {
            if (i >= s.Length || s[i] != c) { throw new FormatException("JSON: '" + c + "' が必要（位置 " + i + "）"); }
            i++;
        }

        private static string Str(string s, ref int i)
        {
            Expect(s, ref i, '"');
            StringBuilder b = new StringBuilder();
            while (true)
            {
                if (i >= s.Length) { throw new FormatException("JSON の文字列が閉じていません"); }
                char c = s[i++];
                if (c == '"') { return b.ToString(); }
                if (c != '\\') { b.Append(c); continue; }
                if (i >= s.Length) { throw new FormatException("JSON の文字列が閉じていません"); }
                c = s[i++];
                switch (c)
                {
                    case 'n': b.Append('\n'); break;
                    case 't': b.Append('\t'); break;
                    case 'r': b.Append('\r'); break;
                    case 'b': b.Append('\b'); break;
                    case 'f': b.Append('\f'); break;
                    case 'u':
                        if (i + 4 > s.Length) { throw new FormatException("JSON の \\u が不正"); }
                        b.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
                        i += 4;
                        break;
                    default: b.Append(c); break;
                }
            }
        }

        public static void Write(TextWriter w, object v) { Write(w, v, 0); }

        public static string ToText(object v)
        {
            StringWriter w = new StringWriter(CultureInfo.InvariantCulture);
            Write(w, v, 0);
            return w.ToString();
        }

        private static void Write(TextWriter w, object v, int indent)
        {
            if (v == null) { w.Write("null"); return; }
            string s = v as string;
            if (s != null) { Quote(w, s); return; }
            if (v is bool) { w.Write((bool)v ? "true" : "false"); return; }
            if (v is int || v is long || v is short || v is byte || v is uint)
            {
                w.Write(Convert.ToInt64(v, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));
                return;
            }
            if (v is double || v is float || v is decimal)
            {
                w.Write(Convert.ToDouble(v, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture));
                return;
            }
            if (v is DateTime) { Quote(w, ((DateTime)v).ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture)); return; }
            IDictionary d = v as IDictionary;
            if (d != null)
            {
                w.Write('{');
                bool first = true;
                foreach (DictionaryEntry e in d)
                {
                    if (!first) { w.Write(','); }
                    first = false;
                    Line(w, indent + 1);
                    Quote(w, Convert.ToString(e.Key, CultureInfo.InvariantCulture));
                    w.Write(": ");
                    Write(w, e.Value, indent + 1);
                }
                if (!first) { Line(w, indent); }
                w.Write('}');
                return;
            }
            IEnumerable list = v as IEnumerable;
            if (list != null)
            {
                w.Write('[');
                bool first = true;
                foreach (object o in list)
                {
                    if (!first) { w.Write(','); }
                    first = false;
                    // 数値や短い値の並びは 1 行に詰め、オブジェクトの並びだけ改行する
                    if (o is IDictionary) { Line(w, indent + 1); }
                    Write(w, o, indent + 1);
                }
                w.Write(']');
                return;
            }
            Quote(w, v.ToString());
        }

        private static void Line(TextWriter w, int indent)
        {
            w.Write("\n");
            for (int i = 0; i < indent; i++) { w.Write(' '); }
        }

        private static void Quote(TextWriter w, string s)
        {
            w.Write('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': w.Write("\\\""); break;
                    case '\\': w.Write("\\\\"); break;
                    case '\n': w.Write("\\n"); break;
                    case '\r': w.Write("\\r"); break;
                    case '\t': w.Write("\\t"); break;
                    default:
                        if (c < 0x20 || c == 0x2028 || c == 0x2029 || char.IsSurrogate(c))
                        {
                            w.Write("\\u" + ((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else { w.Write(c); }
                        break;
                }
            }
            w.Write('"');
        }

        // ---- 解析結果を型付きで取り出す補助 ----

        public static Dictionary<string, object> Obj(object v)
        {
            return v as Dictionary<string, object> ?? new Dictionary<string, object>(StringComparer.Ordinal);
        }

        public static object Get(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) ? v : null;
        }

        public static string Str(Dictionary<string, object> d, string key)
        {
            object v = Get(d, key);
            return v == null ? null : Convert.ToString(v, CultureInfo.InvariantCulture);
        }

        public static bool Bool(Dictionary<string, object> d, string key)
        {
            object v = Get(d, key);
            return v is bool && (bool)v;
        }

        public static int? Int(Dictionary<string, object> d, string key)
        {
            object v = Get(d, key);
            return v is long ? (int?)(int)(long)v : null;
        }

        public static List<object> List(Dictionary<string, object> d, string key)
        {
            return Get(d, key) as List<object> ?? new List<object>();
        }

        public static List<string> Strings(Dictionary<string, object> d, string key)
        {
            List<string> r = new List<string>();
            foreach (object o in List(d, key)) { r.Add(Convert.ToString(o, CultureInfo.InvariantCulture)); }
            return r;
        }
    }

    // ============================================================================================
    // Archive: WAR・JAR の安全な読取りと展開
    // ============================================================================================

    /// <summary>展開量の上限。圧縮爆弾でディスクを使い切らないために置く。</summary>
    public sealed class ArchiveLimits
    {
        public int MaxEntries = 200000;
        public long MaxTotalBytes = 4L * 1024 * 1024 * 1024;
        public long MaxEntryBytes = 1024L * 1024 * 1024;
        /// <summary>この大きさを超えるエントリだけ圧縮率を見る。</summary>
        public long RatioCheckBytes = 50L * 1024 * 1024;
        public int MaxRatio = 1000;
    }

    /// <summary>ZIP（WAR / JAR）のエントリ 1 個。</summary>
    public sealed class ArchiveEntry
    {
        public int Index;
        /// <summary>アーカイブ内の完全パス。大小文字も区切りも記録どおり。</summary>
        public string Path;
        public bool IsDirectory;
        /// <summary>中央ディレクトリに記録された非圧縮サイズ（ZipArchiveEntry.Length と同じ値）。</summary>
        public long Length;
        public long CompressedLength;
        /// <summary>実際に展開して数えた長さ。未確認なら -1。</summary>
        public long ActualLength = -1;
        public string Sha256;
        public DateTime Time;
        public bool Encrypted;
        public int Method;
        /// <summary>名前に UTF-8 フラグが付いているか（または ASCII だけか）。</summary>
        public bool NameIsCertain = true;
        /// <summary>この名前では展開・翻訳に使えない理由。使えるときは null。</summary>
        public string Rejected;
        /// <summary>使えるが、注意が必要な点。</summary>
        public List<string> Notes = new List<string>();
        /// <summary>展開先の実ファイル。展開していなければ null。</summary>
        public string Physical;
    }

    /// <summary>
    /// ZIP を読取り専用で開き、名前・重複・危険なパス・大きさを自前で検査する。
    /// 中身の取り出しは .NET の ZipArchive に任せ、同じ並び順の中央ディレクトリと突き合わせる。
    /// </summary>
    public sealed class Archive : IDisposable
    {
        public readonly string FilePath;
        public readonly List<ArchiveEntry> Entries = new List<ArchiveEntry>();
        public readonly List<string> Problems = new List<string>();
        private readonly FileStream stream;
        private readonly ZipArchive zip;
        private readonly ArchiveLimits limits;

        private static readonly HashSet<string> Reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        public Archive(string path, ArchiveLimits limits)
        {
            FilePath = path;
            this.limits = limits;
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536);
            try
            {
                ReadCentralDirectory();
                stream.Position = 0;
                zip = new ZipArchive(stream, ZipArchiveMode.Read, true);
                if (zip.Entries.Count != Entries.Count)
                {
                    throw new InvalidDataException("中央ディレクトリの件数が一致しません（" + Entries.Count + " / " + zip.Entries.Count + "）");
                }
                for (int i = 0; i < Entries.Count; i++)
                {
                    if (zip.Entries[i].Length != Entries[i].Length)
                    {
                        throw new InvalidDataException("エントリ長の読み取り結果が一致しません: " + Entries[i].Path);
                    }
                }
                Inspect();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            if (zip != null) { zip.Dispose(); }
            stream.Dispose();
        }

        // ---- 中央ディレクトリ ----

        private byte[] ReadAt(long offset, int count)
        {
            byte[] b = new byte[count];
            stream.Position = offset;
            int done = 0;
            while (done < count)
            {
                int n = stream.Read(b, done, count - done);
                if (n <= 0) { throw new InvalidDataException("ZIP が途中で終わっています"); }
                done += n;
            }
            return b;
        }

        private static int U2(byte[] b, int o) { return b[o] | (b[o + 1] << 8); }
        private static long U4(byte[] b, int o) { return (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24)); }
        private static long U8(byte[] b, int o) { return U4(b, o) | (U4(b, o + 4) << 32); }

        private void ReadCentralDirectory()
        {
            long size = stream.Length;
            if (size < 22) { throw new InvalidDataException("ZIP として短すぎる（" + size + " bytes）"); }
            int tail = (int)Math.Min(size, 65557);
            byte[] end = ReadAt(size - tail, tail);
            int at = -1;
            for (int i = tail - 22; i >= 0; i--)
            {
                if (U4(end, i) == 0x06054b50L && i + 22 + U2(end, i + 20) <= tail) { at = i; break; }
            }
            if (at < 0) { throw new InvalidDataException("ZIP の終端レコードが見つかりません（WAR が壊れているか、ZIP 形式ではありません）"); }
            long count = U2(end, at + 10);
            long cdSize = U4(end, at + 12);
            long cdOffset = U4(end, at + 16);
            long eocd = size - tail + at;
            if (count == 0xFFFF || cdSize == 0xFFFFFFFFL || cdOffset == 0xFFFFFFFFL)
            {
                if (eocd >= 20)
                {
                    byte[] loc = ReadAt(eocd - 20, 20);
                    if (U4(loc, 0) == 0x07064b50L)
                    {
                        byte[] z64 = ReadAt(U8(loc, 8), 56);
                        if (U4(z64, 0) != 0x06064b50L) { throw new InvalidDataException("ZIP64 の終端レコードが不正"); }
                        count = U8(z64, 32);
                        cdSize = U8(z64, 40);
                        cdOffset = U8(z64, 48);
                    }
                }
            }
            if (count > limits.MaxEntries) { throw new InvalidDataException("エントリ数が上限を超えています（" + count + " 件）"); }
            if (cdSize > int.MaxValue || cdOffset < 0 || cdOffset + cdSize > size)
            {
                throw new InvalidDataException("中央ディレクトリの位置が不正");
            }
            byte[] cd = ReadAt(cdOffset, (int)cdSize);
            int p = 0;
            for (long i = 0; i < count; i++)
            {
                if (p + 46 > cd.Length || U4(cd, p) != 0x02014b50L) { throw new InvalidDataException("中央ディレクトリが壊れています（" + i + " 件目）"); }
                int flags = U2(cd, p + 8);
                int nameLen = U2(cd, p + 28);
                int extraLen = U2(cd, p + 30);
                int commentLen = U2(cd, p + 32);
                if (p + 46 + nameLen + extraLen + commentLen > cd.Length) { throw new InvalidDataException("中央ディレクトリが壊れています（" + i + " 件目）"); }
                ArchiveEntry e = new ArchiveEntry();
                e.Index = (int)i;
                e.Method = U2(cd, p + 10);
                e.Encrypted = (flags & 1) != 0;
                e.Time = DosTime(U2(cd, p + 12), U2(cd, p + 14));
                e.CompressedLength = U4(cd, p + 20);
                e.Length = U4(cd, p + 24);
                Zip64Extra(cd, p + 46 + nameLen, extraLen, e);
                e.Path = DecodeName(cd, p + 46, nameLen, (flags & 0x800) != 0, e);
                e.IsDirectory = e.Path.EndsWith("/", StringComparison.Ordinal);
                Entries.Add(e);
                p += 46 + nameLen + extraLen + commentLen;
            }
        }

        private static void Zip64Extra(byte[] b, int o, int len, ArchiveEntry e)
        {
            int end = o + len;
            while (o + 4 <= end)
            {
                int id = U2(b, o);
                int n = U2(b, o + 2);
                int d = o + 4;
                if (d + n > end) { return; }
                if (id == 1)
                {
                    if (e.Length == 0xFFFFFFFFL && d + 8 <= o + 4 + n) { e.Length = U8(b, d); d += 8; }
                    if (e.CompressedLength == 0xFFFFFFFFL && d + 8 <= o + 4 + n) { e.CompressedLength = U8(b, d); }
                    return;
                }
                o += 4 + n;
            }
        }

        private static DateTime DosTime(int time, int date)
        {
            try
            {
                return new DateTime(1980 + (date >> 9), Math.Max(1, (date >> 5) & 15), Math.Max(1, date & 31),
                    Math.Min(23, time >> 11), Math.Min(59, (time >> 5) & 63), Math.Min(59, (time & 31) * 2), DateTimeKind.Local);
            }
            catch (ArgumentOutOfRangeException) { return new DateTime(1980, 1, 1, 0, 0, 0, DateTimeKind.Local); }
        }

        /// <summary>UTF-8 フラグが無い非 ASCII 名は文字コードが決まらない。UTF-8 として妥当ならそれを、違えば CP932 を仮に使う。</summary>
        private static string DecodeName(byte[] b, int o, int len, bool utf8Flag, ArchiveEntry e)
        {
            bool ascii = true;
            for (int i = 0; i < len; i++) { if (b[o + i] >= 0x80) { ascii = false; break; } }
            if (ascii) { return Encoding.ASCII.GetString(b, o, len); }
            string s;
            try { s = new UTF8Encoding(false, true).GetString(b, o, len); }
            catch (DecoderFallbackException) { s = null; }
            if (utf8Flag && s != null) { return s; }
            e.NameIsCertain = false;
            if (s != null)
            {
                e.Notes.Add("名前に UTF-8 フラグがありません（UTF-8 として読みます）");
                return s;
            }
            e.Notes.Add("名前が UTF-8 ではありません（CP932 とみなして読みます。EAP では WAR を開けない可能性が高いです）");
            return Encoding.GetEncoding(932).GetString(b, o, len);
        }

        // ---- 検査 ----

        private void Inspect()
        {
            Dictionary<string, ArchiveEntry> exact = new Dictionary<string, ArchiveEntry>(StringComparer.Ordinal);
            Dictionary<string, ArchiveEntry> folded = new Dictionary<string, ArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            foreach (ArchiveEntry e in Entries)
            {
                e.Rejected = CheckPath(e.Path);
                if (e.Rejected == null && e.Encrypted) { e.Rejected = "暗号化されています"; }
                if (e.Rejected == null && e.Method != 0 && e.Method != 8) { e.Rejected = "未対応の圧縮方式（" + e.Method + "）"; }
                if (e.IsDirectory) { continue; }
                total += e.Length;
                if (e.Rejected == null && e.Length > limits.MaxEntryBytes) { e.Rejected = "1 エントリの大きさが上限を超えています（" + e.Length + " bytes）"; }
                if (e.Rejected == null && e.Length > limits.RatioCheckBytes && e.CompressedLength > 0 && e.Length / e.CompressedLength > limits.MaxRatio)
                {
                    e.Rejected = "圧縮率が異常に高い（" + e.CompressedLength + " → " + e.Length + " bytes）";
                }
                ArchiveEntry other;
                if (exact.TryGetValue(e.Path, out other))
                {
                    e.Rejected = "同じパスのエントリが重複しています（" + other.Index + " 番目と " + e.Index + " 番目。先のものを使います）";
                    other.Notes.Add("同じパスのエントリが重複しています");
                }
                else
                {
                    exact[e.Path] = e;
                    if (folded.TryGetValue(e.Path, out other))
                    {
                        string note = "大小文字だけが違うエントリがあります（Windows では同名になります）: ";
                        e.Notes.Add(note + other.Path);
                        other.Notes.Add(note + e.Path);
                    }
                    else { folded[e.Path] = e; }
                }
                WindowsNotes(e);
                if (e.Rejected != null) { Problems.Add(e.Path + " : " + e.Rejected); }
            }
            if (total > limits.MaxTotalBytes)
            {
                throw new InvalidDataException("展開後の合計が上限を超えています（" + total + " bytes）");
            }
        }

        /// <summary>展開先の外を指すパスや絶対パスを拒否する。</summary>
        public static string CheckPath(string path)
        {
            if (path.Length == 0) { return "名前が空"; }
            if (path.IndexOf('\0') >= 0) { return "名前に NUL 文字を含む"; }
            if (path.IndexOfAny(new char[] { '\t', '\r', '\n' }) >= 0) { return "ファイル名にタブまたは改行を含む"; }
            if (path[0] == '/' || path[0] == '\\') { return "絶対パス"; }
            if (path.Length >= 2 && path[1] == ':' && char.IsLetter(path[0])) { return "ドライブ指定付きの絶対パス"; }
            foreach (string part in path.Split('/', '\\'))
            {
                if (part == "..") { return "展開先の外を指すパス（..）"; }
            }
            if (path.IndexOf('\\') >= 0) { return "区切りに逆斜線を使っています（ZIP の仕様外）"; }
            return null;
        }

        private static void WindowsNotes(ArchiveEntry e)
        {
            foreach (string part in e.Path.Split('/'))
            {
                if (part.Length == 0) { continue; }
                string stem = part.IndexOf('.') >= 0 ? part.Substring(0, part.IndexOf('.')) : part;
                if (Reserved.Contains(stem)) { e.Notes.Add("Windows の予約名を含む: " + part); }
                if (part.EndsWith(".", StringComparison.Ordinal) || part.EndsWith(" ", StringComparison.Ordinal)) { e.Notes.Add("末尾が「.」か空白: " + part); }
                if (part.IndexOfAny(new char[] { '<', '>', ':', '"', '|', '?', '*' }) >= 0) { e.Notes.Add("Windows のファイル名に使えない文字を含む: " + part); }
            }
            if (e.Path.Length > 200) { e.Notes.Add("パスが長い（" + e.Path.Length + " 文字）"); }
        }

        // ---- 中身 ----

        /// <summary>1 エントリを読む。記録された長さと実際の長さを照合し、SHA-256 も求める。</summary>
        public byte[] ReadAll(ArchiveEntry e)
        {
            if (e.Length > int.MaxValue) { throw new InvalidDataException("メモリに読み込めない大きさ: " + e.Path); }
            using (MemoryStream m = new MemoryStream((int)Math.Min(e.Length, 1 << 24)))
            {
                CopyTo(e, m, CancellationToken.None);
                return m.ToArray();
            }
        }

        public void CopyTo(ArchiveEntry e, Stream target, CancellationToken cancel)
        {
            using (Stream s = zip.Entries[e.Index].Open())
            using (SHA256 sha = SHA256.Create())
            {
                // 小さな JSP ごとの 64 KB 確保を避け、空ファイルでも宣言長超過を検出できるようにする。
                byte[] buf = new byte[e.Length >= 65536 ? 65536 : (int)e.Length + 1];
                long total = 0;
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    total += n;
                    if (total > e.Length) { break; }
                    sha.TransformBlock(buf, 0, n, null, 0);
                    target.Write(buf, 0, n);
                }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                e.ActualLength = total;
                e.Sha256 = Hex(sha.Hash);
                if (total != e.Length)
                {
                    throw new InvalidDataException(string.Format(CultureInfo.InvariantCulture,
                        "記録された長さと実際の長さが違います: {0}（記録 {1} / 実際 {2}{3}）", e.Path, e.Length, total, total > e.Length ? " 以上" : ""));
                }
            }
        }

        /// <summary>安全な名前の実ファイルへ書き出し、元のエントリの時刻を付ける。</summary>
        public void Extract(ArchiveEntry e, string file, CancellationToken cancel)
        {
            using (FileStream f = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536))
            {
                CopyTo(e, f, cancel);
            }
            // JSP の依存情報に更新時刻が埋め込まれるため、EAP と同じくエントリの時刻に合わせる
            File.SetLastWriteTime(file, e.Time);
            e.Physical = file;
        }

        public static string Hex(byte[] b)
        {
            StringBuilder s = new StringBuilder(b.Length * 2);
            foreach (byte x in b) { s.Append(x.ToString("x2", CultureInfo.InvariantCulture)); }
            return s.ToString();
        }

        public static string FileSha256(string path)
        {
            using (FileStream f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20))
            using (SHA256 sha = SHA256.Create())
            {
                return Hex(sha.ComputeHash(f));
            }
        }

        public static string BytesSha256(byte[] b)
        {
            using (SHA256 sha = SHA256.Create()) { return Hex(sha.ComputeHash(b)); }
        }
    }

    // ============================================================================================
    // WarInventory: WAR の棚卸しと web.xml の解釈
    // ============================================================================================

    /// <summary>jsp-property-group 1 個。</summary>
    public sealed class PropertyGroup
    {
        public string Origin;
        public List<string> Patterns = new List<string>();
        public string PageEncoding;
        public string IsXml;
        public List<string> Prelude = new List<string>();
        public List<string> Coda = new List<string>();
    }

    /// <summary>記述子から取り出した、JSP に関係する情報。</summary>
    public sealed class WebDescriptors
    {
        public string Version;
        public bool MetadataComplete;
        public List<PropertyGroup> Groups = new List<PropertyGroup>();
        /// <summary>jsp-file → サーブレット名。</summary>
        public Dictionary<string, string> JspFiles = new Dictionary<string, string>(StringComparer.Ordinal);
        /// <summary>サーブレット名 → init-param（「名前=値」）。同じ名前は先に書かれた方を採る（EAP と同じ）。</summary>
        public Dictionary<string, List<string>> InitParams = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        /// <summary>サーブレット名 → クラス名。</summary>
        public Dictionary<string, string> ServletClasses = new Dictionary<string, string>(StringComparer.Ordinal);
        /// <summary>サーブレット名 → URL パターン。</summary>
        public Dictionary<string, List<string>> Mappings = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        public string ServletContainer;
        /// <summary>jboss-deployment-structure.xml と MANIFEST の Dependencies。</summary>
        public List<string> UserModules = new List<string>();
        public List<string> ExcludedModules = new List<string>();
        public List<string> Notes = new List<string>();
    }

    /// <summary>WAR 内にあった、JSP から生成されたと見られる class。</summary>
    public sealed class PrecompiledClass
    {
        public string Container;
        public string EntryPath;
        public byte[] Bytes;
    }

    /// <summary>
    /// WAR を読取り専用で調べ、翻訳対象・取込元・タグ・記述子を列挙する。JDK は使わない。
    /// </summary>
    public sealed class WarInventory
    {
        public string OriginalPath;
        public string FileName;
        public long Size;
        public string Sha256;
        public DateTime LastWrite;
        public int EntryCount;
        /// <summary>中に入っている WAR。EAR などを誤って選んだときの案内に使う。</summary>
        public readonly List<string> NestedWars = new List<string>();
        public WebDescriptors Web = new WebDescriptors();
        public List<SourceItem> Items = new List<SourceItem>();
        public List<IncludeRel> Passive = new List<IncludeRel>();
        public List<PrecompiledClass> Precompiled = new List<PrecompiledClass>();
        public List<Diagnostic> Problems = new List<Diagnostic>();
        /// <summary>エンジンに渡すリソース一覧（Web パス、実ファイル、時刻、出所）。</summary>
        public List<string[]> Resources = new List<string[]>();
        public List<string> AppJars = new List<string>();
        public string InputRoot;
        public bool Extracted;

        private readonly Dictionary<string, SourceItem> byWebPath = new Dictionary<string, SourceItem>(StringComparer.Ordinal);
        private int sequence;

        /// <summary>コンパイル時に読む可能性がない大きな静的ファイル。実ファイルには展開しない。</summary>
        private static readonly HashSet<string> BinaryAssets = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".ico", ".webp", ".tif", ".tiff", ".woff", ".woff2", ".ttf", ".eot", ".otf",
            ".mp3", ".mp4", ".avi", ".mov", ".wmv", ".webm", ".ogg", ".wav", ".pdf", ".zip", ".gz", ".7z", ".xls", ".xlsx",
            ".doc", ".docx", ".ppt", ".pptx", ".swf", ".exe", ".dll", ".so", ".class"
        };

        public SourceItem FindWeb(string path)
        {
            SourceItem s;
            return path != null && byWebPath.TryGetValue(path, out s) ? s : null;
        }

        /// <summary>Web パス、または「格納元!/パス」で探す（対応表の照合用）。</summary>
        public SourceItem FindAny(string path)
        {
            SourceItem s = FindWeb(path);
            if (s != null || path == null) { return s; }
            string p = path.TrimStart('/');
            return Items.Find(delegate(SourceItem x) { return x.Display.TrimStart('/') == p; });
        }

        /// <summary>WAR の中で名前が分かっているファイルの Web パスすべて。</summary>
        public IEnumerable<string> WebPaths()
        {
            foreach (string p in byWebPath.Keys) { yield return p; }
            foreach (string p in knownFiles.Keys) { yield return p; }
        }

        /// <param name="extractTo">コンパイルするときの展開先。棚卸しだけなら null（lib の JAR だけを一時展開する）。</param>
        public static WarInventory Open(string war, string workCopy, string inputRoot, bool extract, ArchiveLimits limits, Action<string> log, CancellationToken cancel)
        {
            WarInventory v = new WarInventory();
            FileInfo f = new FileInfo(war);
            if (!f.Exists) { throw new FileNotFoundException("WAR が見つかりません: " + war); }
            v.OriginalPath = f.FullName;
            v.FileName = f.Name;
            v.Size = f.Length;
            v.LastWrite = f.LastWriteTime;
            v.InputRoot = inputRoot;
            v.Extracted = extract;
            v.Sha256 = Archive.FileSha256(f.FullName);
            // 解析中に元ファイルが差し替わっても全方式が同じ入力を使えるよう、複製を固定して読む
            File.Copy(f.FullName, workCopy, false);
            File.SetAttributes(workCopy, FileAttributes.Normal);
            if (Archive.FileSha256(workCopy) != v.Sha256) { throw new IOException("WAR の複製が元のファイルと一致しません（コピー中に更新された可能性があります）"); }

            Directory.CreateDirectory(Path.Combine(inputRoot, "r"));
            Directory.CreateDirectory(Path.Combine(inputRoot, "lib"));
            using (Archive a = new Archive(workCopy, limits))
            {
                v.EntryCount = a.Entries.Count;
                v.ReadWar(a, limits, log, cancel);
                v.Finish(a, limits, cancel);
            }
            return v;
        }

        private void Problem(string phase, string target, string message, string advice)
        {
            Diagnostic d = new Diagnostic();
            d.Phase = phase;
            d.UnitKey = target;
            d.Category = "WAR 構造";
            d.Message = message;
            d.Advice = advice;
            Problems.Add(d);
        }

        private void ReadWar(Archive a, ArchiveLimits limits, Action<string> log, CancellationToken cancel)
        {
            List<ArchiveEntry> libs = new List<ArchiveEntry>();
            List<ArchiveEntry> classes = new List<ArchiveEntry>();
            foreach (ArchiveEntry e in a.Entries)
            {
                cancel.ThrowIfCancellationRequested();
                if (e.IsDirectory) { continue; }
                foreach (string n in e.Notes) { if (IsRelevant(e.Path)) { Problem("ファイル一覧の作成", "/" + e.Path, n, null); } }
                if (e.Rejected != null)
                {
                    Problem("ファイル一覧の作成", e.Path, e.Rejected, "この項目は展開にもコンパイルにも使いません。WAR の作り方を確認してください。");
                    if (Kind(e.Path) != null) { AddItem("WAR", e, null, null).UnitReason = "対象外: " + e.Rejected; }
                    continue;
                }
                if (e.Path.EndsWith(".war", StringComparison.OrdinalIgnoreCase)) { NestedWars.Add(e.Path); }
                if (e.Path.StartsWith("WEB-INF/classes/", StringComparison.Ordinal)) { classes.Add(e); }
                else if (IsLib(e.Path)) { libs.Add(e); }
                try { ReadWebEntry(a, e, cancel); }
                catch (InvalidDataException ex) { Problem("ファイル一覧の作成", "/" + e.Path, "読み取れません: " + ex.Message, "WAR を作り直すか、転送中に壊れていないか確認してください。"); }
            }
            string descriptor = "WEB-INF/web.xml";
            foreach (ArchiveEntry e in a.Entries)
            {
                if (e.Rejected != null || e.IsDirectory) { continue; }
                if (e.Path == descriptor) { ReadXml(a, e, "/" + e.Path, ReadWebXml); }
                else if (e.Path == "WEB-INF/jboss-web.xml") { ReadXml(a, e, "/" + e.Path, ReadJBossWeb); }
                else if (e.Path == "WEB-INF/jboss-deployment-structure.xml" || e.Path == "META-INF/jboss-deployment-structure.xml") { ReadXml(a, e, "/" + e.Path, ReadStructure); }
                else if (e.Path == "META-INF/MANIFEST.MF") { ReadManifest(Encoding.UTF8.GetString(a.ReadAll(e)), "WAR の MANIFEST.MF"); }
            }
            if (Extracted && classes.Count > 0) { AppJars.Add(PackClasses(a, classes, cancel)); }
            foreach (ArchiveEntry e in classes) { CollectPrecompiled(a, e, "WAR", e.Path.Substring("WEB-INF/classes/".Length)); }
            foreach (ArchiveEntry e in libs)
            {
                cancel.ThrowIfCancellationRequested();
                if (log != null) { log("JAR を確認中: " + e.Path); }
                ReadLib(a, e, limits, cancel);
            }
        }

        private static bool IsLib(string path)
        {
            // EAP が WAR のクラスパスに加えるのは WEB-INF/lib 直下の .jar だけ
            return path.StartsWith("WEB-INF/lib/", StringComparison.Ordinal) && path.EndsWith(".jar", StringComparison.Ordinal)
                && path.IndexOf('/', "WEB-INF/lib/".Length) < 0;
        }

        private static bool IsRelevant(string path)
        {
            return Kind(path) != null || path.StartsWith("WEB-INF/lib/", StringComparison.Ordinal) || path.EndsWith(".tld", StringComparison.OrdinalIgnoreCase);
        }

        public static string Kind(string path)
        {
            string p = path.ToLowerInvariant();
            if (p.EndsWith(".jsp", StringComparison.Ordinal)) { return "JSP"; }
            if (p.EndsWith(".jspx", StringComparison.Ordinal)) { return "JSPX"; }
            if (p.EndsWith(".jspf", StringComparison.Ordinal)) { return "断片（JSPF）"; }
            if (p.EndsWith(".tag", StringComparison.Ordinal)) { return "タグ（TAG）"; }
            if (p.EndsWith(".tagx", StringComparison.Ordinal)) { return "タグ（TAGX）"; }
            if (p.EndsWith(".tagf", StringComparison.Ordinal)) { return "タグ断片（TAGF）"; }
            return null;
        }

        private string NextFile(string folder, string name)
        {
            string ext = Path.GetExtension(Safe(name));
            return Path.Combine(InputRoot, folder, (++sequence).ToString("D6", CultureInfo.InvariantCulture) + ext);
        }

        private static string Safe(string name)
        {
            StringBuilder b = new StringBuilder();
            foreach (char c in name.Substring(name.LastIndexOf('/') + 1)) { b.Append(c < 128 && (char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_') ? c : '_'); }
            return b.ToString().TrimEnd('.');
        }

        private void ReadWebEntry(Archive a, ArchiveEntry e, CancellationToken cancel)
        {
            string web = "/" + e.Path;
            string kind = Kind(e.Path);
            bool isClass = e.Path.StartsWith("WEB-INF/classes/", StringComparison.Ordinal);
            if (IsLib(e.Path)) { return; }
            byte[] content = null;
            if (kind != null) { content = a.ReadAll(e); }
            string physical = "";
            if (Extracted && !BinaryAssets.Contains(Extension(e.Path)))
            {
                physical = NextFile("r", e.Path);
                if (content != null) { WriteFile(physical, content, e.Time); e.Physical = physical; }
                else { a.Extract(e, physical, cancel); }
            }
            Resources.Add(new string[] { web, physical, Millis(e.Time), "WAR" });
            if (kind != null) { AddItem("WAR", e, web, content); }
            else if (!isClass) { knownFiles[web] = e; }
        }

        private readonly Dictionary<string, ArchiveEntry> knownFiles = new Dictionary<string, ArchiveEntry>(StringComparer.Ordinal);

        private static string Extension(string path)
        {
            int dot = path.LastIndexOf('.');
            return dot > path.LastIndexOf('/') ? path.Substring(dot) : "";
        }

        private static string Millis(DateTime local)
        {
            return ((long)(local.ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds).ToString(CultureInfo.InvariantCulture);
        }

        private static void WriteFile(string path, byte[] content, DateTime time)
        {
            File.WriteAllBytes(path, content);
            File.SetLastWriteTime(path, time);
        }

        private SourceItem AddItem(string container, ArchiveEntry e, string web, byte[] content)
        {
            SourceItem s = new SourceItem();
            s.Container = container;
            s.EntryPath = e.Path;
            s.WebPath = web;
            s.Kind = Kind(e.Path) ?? "追加マッピング";
            s.Length = e.Length;
            s.ActualLength = e.ActualLength;
            s.Sha256 = e.Sha256;
            s.Physical = e.Physical;
            s.IsTag = s.Kind.StartsWith("タグ（", StringComparison.Ordinal);
            s.Notes.AddRange(e.Notes);
            if (content != null) { scans[s] = content; }
            Items.Add(s);
            if (web != null)
            {
                SourceItem first;
                if (byWebPath.TryGetValue(web, out first))
                {
                    s.HiddenBy = first.Display;
                    s.Notes.Add("同じ Web パスを " + first.Display + " が先に提供するため使われません");
                }
                else { byWebPath[web] = s; }
            }
            return s;
        }

        private readonly Dictionary<SourceItem, byte[]> scans = new Dictionary<SourceItem, byte[]>();

        private string PackClasses(Archive a, List<ArchiveEntry> classes, CancellationToken cancel)
        {
            string file = Path.Combine(InputRoot, "lib", "webinf-classes.jar");
            HashSet<string> dirs = new HashSet<string>(StringComparer.Ordinal);
            using (FileStream f = new FileStream(file, FileMode.CreateNew))
            using (ZipArchive z = new ZipArchive(f, ZipArchiveMode.Create))
            {
                foreach (ArchiveEntry e in classes)
                {
                    cancel.ThrowIfCancellationRequested();
                    string name = e.Path.Substring("WEB-INF/classes/".Length);
                    for (int i = name.IndexOf('/'); i > 0; i = name.IndexOf('/', i + 1))
                    {
                        if (dirs.Add(name.Substring(0, i + 1))) { z.CreateEntry(name.Substring(0, i + 1)); }
                    }
                    ZipArchiveEntry t = z.CreateEntry(name, CompressionLevel.Fastest);
                    try { using (Stream s = t.Open()) { a.CopyTo(e, s, cancel); } }
                    catch (InvalidDataException ex) { Problem("ファイル一覧の作成", "/" + e.Path, "読み取れません: " + ex.Message, null); }
                }
            }
            return file;
        }

        private void ReadLib(Archive a, ArchiveEntry e, ArchiveLimits limits, CancellationToken cancel)
        {
            string file = Path.Combine(InputRoot, "lib", (++sequence).ToString("D4", CultureInfo.InvariantCulture) + "_" + Safe(e.Path));
            try
            {
                a.Extract(e, file, cancel);
                AppJars.Add(file);
                Resources.Add(new string[] { "/" + e.Path, file, Millis(e.Time), "WAR" });
                using (Archive jar = new Archive(file, limits)) { ReadJar(jar, e.Path, cancel); }
            }
            catch (InvalidDataException ex)
            {
                AppJars.Remove(file);
                Problem("ファイル一覧の作成", "/" + e.Path, "JAR を読み取れません: " + ex.Message, "JAR が壊れていないか確認してください。この JAR のクラスとタグは使いません。");
            }
        }

        private void ReadJar(Archive jar, string container, CancellationToken cancel)
        {
            foreach (string p in jar.Problems) { if (p.IndexOf("META-INF/", StringComparison.Ordinal) >= 0) { Problem("ファイル一覧の作成", container, p, null); } }
            foreach (ArchiveEntry e in jar.Entries)
            {
                if (e.IsDirectory || e.Rejected != null) { continue; }
                cancel.ThrowIfCancellationRequested();
                if (e.Path.StartsWith("META-INF/resources/", StringComparison.Ordinal))
                {
                    string web = "/" + e.Path.Substring("META-INF/resources/".Length);
                    byte[] content = Kind(e.Path) != null ? jar.ReadAll(e) : null;
                    bool hidden = byWebPath.ContainsKey(web) || knownFiles.ContainsKey(web);
                    if (Extracted && !BinaryAssets.Contains(Extension(e.Path)) && !hidden)
                    {
                        string physical = NextFile("r", e.Path);
                        if (content != null) { WriteFile(physical, content, e.Time); e.Physical = physical; }
                        else { jar.Extract(e, physical, cancel); }
                        Resources.Add(new string[] { web, physical, Millis(e.Time), container });
                    }
                    else if (!hidden) { Resources.Add(new string[] { web, "", Millis(e.Time), container }); }
                    if (content != null)
                    {
                        SourceItem s = AddItem(container, e, web, content);
                        SourceItem winner = FindWeb(web);
                        if (s.HiddenBy != null && winner.Container != "WAR")
                        {
                            Problem("ファイル一覧の作成", web, "複数の JAR が同じ Web パスを提供しています: " + winner.Display + " / " + s.Display,
                                "EAP がどちらを使うかは決まっていません。片方を取り除くか、実サーバーで確認してください。");
                        }
                    }
                    else if (!hidden) { knownFiles[web] = e; }
                }
                else if (e.Path.StartsWith("META-INF/", StringComparison.Ordinal) && Kind(e.Path) != null)
                {
                    SourceItem s = AddItem(container, e, null, jar.ReadAll(e));
                    s.TagSuffix = "!/" + e.Path;
                }
                else if (e.Path == "META-INF/web-fragment.xml") { ReadXml(jar, e, container + "!/" + e.Path, ReadFragment); }
                else if (e.Path == "META-INF/MANIFEST.MF") { ReadManifest(Encoding.UTF8.GetString(jar.ReadAll(e)), container + " の MANIFEST.MF"); }
                else if (e.Path.EndsWith(".class", StringComparison.Ordinal)) { CollectPrecompiled(jar, e, container, e.Path); }
            }
        }

        private void CollectPrecompiled(Archive a, ArchiveEntry e, string container, string name)
        {
            if (!name.EndsWith(".class", StringComparison.Ordinal)) { return; }
            bool candidate = name.StartsWith("org/apache/jsp/", StringComparison.Ordinal)
                || name.IndexOf("_jsp.class", StringComparison.Ordinal) >= 0 || name.IndexOf("_jspx.class", StringComparison.Ordinal) >= 0
                || name.IndexOf("_jsp$", StringComparison.Ordinal) >= 0 || name.IndexOf("_jspx$", StringComparison.Ordinal) >= 0
                || name.IndexOf("_tag.class", StringComparison.Ordinal) >= 0 || name.IndexOf("_tag$", StringComparison.Ordinal) >= 0;
            if (!candidate)
            {
                string cn = name.Substring(0, name.Length - 6).Replace('/', '.');
                candidate = precompiledServlets.Contains(cn);
            }
            if (!candidate) { return; }
            PrecompiledClass p = new PrecompiledClass();
            p.Container = container;
            p.EntryPath = e.Path;
            try { p.Bytes = a.ReadAll(e); }
            catch (InvalidDataException ex) { Problem("ファイル一覧の作成", e.Path, "事前コンパイル済み class を読み取れません: " + ex.Message, null); return; }
            Precompiled.Add(p);
        }

        /// <summary>web.xml で JSP の URL に割り当てられているサーブレットクラス。</summary>
        private readonly HashSet<string> precompiledServlets = new HashSet<string>(StringComparer.Ordinal);

        // ---- XML ----

        /// <summary>外部実体・DTD・ネットワークを使わずに読む。</summary>
        private static XmlDocument Parse(byte[] xml)
        {
            XmlReaderSettings st = new XmlReaderSettings();
            st.DtdProcessing = DtdProcessing.Ignore;
            st.XmlResolver = null;
            XmlDocument d = new XmlDocument();
            d.XmlResolver = null;
            using (MemoryStream m = new MemoryStream(xml))
            using (XmlReader r = XmlReader.Create(m, st)) { d.Load(r); }
            return d;
        }

        /// <summary>
        /// jboss-web.xml が指定する servlet-container の名前だけを、棚卸しの前に調べる（どの JSP 設定を読むかを決めるため）。
        /// 無い、または読めないときは null。読めない理由は棚卸しで記録する。
        /// </summary>
        public static string PeekServletContainer(string war)
        {
            try
            {
                using (Archive a = new Archive(war, new ArchiveLimits()))
                {
                    ArchiveEntry e = a.Entries.Find(delegate(ArchiveEntry x) { return x.Path == "WEB-INF/jboss-web.xml" && x.Rejected == null; });
                    string name = e == null ? null : Text(Parse(a.ReadAll(e)).DocumentElement, "servlet-container");
                    return string.IsNullOrEmpty(name) ? null : name;
                }
            }
            catch (XmlException) { return null; }
            catch (InvalidDataException) { return null; }
            catch (IOException) { return null; }
        }

        private void ReadXml(Archive a, ArchiveEntry e, string display, Action<XmlDocument, string> read)
        {
            try { read(Parse(a.ReadAll(e)), display); }
            catch (XmlException ex) { Problem("ファイル一覧の作成", display, "XML を解析できません: " + ex.Message, "XML の書式を直してください。"); }
            catch (InvalidDataException ex) { Problem("ファイル一覧の作成", display, "読み取れません: " + ex.Message, null); }
        }

        private static IEnumerable<XmlElement> Children(XmlNode n, string name)
        {
            foreach (XmlNode c in n.ChildNodes)
            {
                XmlElement e = c as XmlElement;
                if (e != null && (name == null || e.LocalName == name)) { yield return e; }
            }
        }

        private static string Text(XmlNode n, string name)
        {
            foreach (XmlElement e in Children(n, name)) { return e.InnerText.Trim(); }
            return null;
        }

        private void ReadWebXml(XmlDocument d, string origin)
        {
            Web.Version = d.DocumentElement.GetAttribute("version");
            if (Web.Version.Length == 0) { Web.Version = null; }
            Web.MetadataComplete = string.Equals(d.DocumentElement.GetAttribute("metadata-complete"), "true", StringComparison.OrdinalIgnoreCase);
            ReadCommon(d.DocumentElement, origin);
            foreach (KeyValuePair<string, string> s in Web.ServletClasses)
            {
                List<string> urls;
                if (!Web.Mappings.TryGetValue(s.Key, out urls)) { continue; }
                foreach (string u in urls) { if (Kind(u) != null && u.IndexOf('*') < 0) { precompiledServlets.Add(s.Value); } }
            }
        }

        private void ReadFragment(XmlDocument d, string origin)
        {
            if (Web.MetadataComplete) { return; }
            ReadCommon(d.DocumentElement, origin);
        }

        private void ReadCommon(XmlElement root, string origin)
        {
            foreach (XmlElement c in Children(root, "jsp-config"))
            {
                foreach (XmlElement p in Children(c, "jsp-property-group"))
                {
                    PropertyGroup g = new PropertyGroup();
                    g.Origin = origin;
                    foreach (XmlElement x in Children(p, "url-pattern")) { g.Patterns.Add(x.InnerText.Trim()); }
                    foreach (XmlElement x in Children(p, "include-prelude")) { g.Prelude.Add(x.InnerText.Trim()); }
                    foreach (XmlElement x in Children(p, "include-coda")) { g.Coda.Add(x.InnerText.Trim()); }
                    g.PageEncoding = Text(p, "page-encoding");
                    g.IsXml = Text(p, "is-xml");
                    Web.Groups.Add(g);
                }
            }
            foreach (XmlElement s in Children(root, "servlet"))
            {
                string name = Text(s, "servlet-name");
                if (name == null) { continue; }
                string jsp = Text(s, "jsp-file");
                if (jsp != null) { Web.JspFiles[jsp.StartsWith("/", StringComparison.Ordinal) ? jsp : "/" + jsp] = name; }
                string cls = Text(s, "servlet-class");
                if (cls != null) { Web.ServletClasses[name] = cls; }
                List<string> init;
                if (!Web.InitParams.TryGetValue(name, out init)) { Web.InitParams[name] = init = new List<string>(); }
                foreach (XmlElement x in Children(s, "init-param"))
                {
                    string n = Text(x, "param-name");
                    if (n != null && !init.Exists(delegate(string o) { return o.StartsWith(n + "=", StringComparison.Ordinal); })) { init.Add(n + "=" + Text(x, "param-value")); }
                }
            }
            foreach (XmlElement m in Children(root, "servlet-mapping"))
            {
                string name = Text(m, "servlet-name");
                if (name == null) { continue; }
                List<string> l;
                if (!Web.Mappings.TryGetValue(name, out l)) { Web.Mappings[name] = l = new List<string>(); }
                foreach (XmlElement u in Children(m, "url-pattern")) { l.Add(u.InnerText.Trim()); }
            }
        }

        private void ReadJBossWeb(XmlDocument d, string origin)
        {
            Web.ServletContainer = Text(d.DocumentElement, "servlet-container");
        }

        private void ReadStructure(XmlDocument d, string origin)
        {
            foreach (XmlElement dep in Children(d.DocumentElement, "deployment"))
            {
                foreach (XmlElement g in Children(dep, "dependencies"))
                {
                    foreach (XmlElement m in Children(g, "module")) { AddModule(m.GetAttribute("name"), m.GetAttribute("slot"), m.GetAttribute("meta-inf") == "import", origin); }
                }
                foreach (XmlElement g in Children(dep, "exclusions"))
                {
                    foreach (XmlElement m in Children(g, "module")) { Web.ExcludedModules.Add(m.GetAttribute("name")); }
                }
                foreach (XmlElement g in Children(dep, "exclude-subsystems")) { Web.Notes.Add(origin + ": exclude-subsystems の指定があります（依存モジュールの差として再現しません）"); break; }
                foreach (XmlElement g in Children(dep, "local-last"))
                {
                    if (g.GetAttribute("value") == "true") { Web.Notes.Add(origin + ": local-last=\"true\" の指定があります（クラスローダーの順序として再現しません）"); }
                }
                foreach (XmlElement g in Children(dep, "resources"))
                {
                    foreach (XmlElement r in Children(g, "resource-root")) { Web.Notes.Add(origin + ": resource-root " + r.GetAttribute("path") + " の指定があります（必要なら追加依存 JAR で補う）"); }
                }
            }
            foreach (XmlElement s in Children(d.DocumentElement, "sub-deployment")) { Web.Notes.Add(origin + ": sub-deployment の指定があります（WAR 単体では使いません）"); break; }
        }

        private void AddModule(string name, string slot, bool metaInf, string origin)
        {
            if (name.Length == 0) { return; }
            if (slot.Length > 0 && slot != "main") { name += ":" + slot; }
            string line = name + "\t" + (metaInf ? "um" : "us") + "\t" + origin;
            if (!Web.UserModules.Contains(line)) { Web.UserModules.Add(line); }
        }

        private void ReadManifest(string text, string origin)
        {
            string joined = text.Replace("\r\n", "\n").Replace("\n ", "");
            foreach (string l in joined.Split('\n'))
            {
                if (l.Length == 0) { return; }
                if (!l.StartsWith("Dependencies:", StringComparison.OrdinalIgnoreCase)) { continue; }
                foreach (string dep in l.Substring(13).Split(','))
                {
                    string[] p = dep.Trim().Split(' ');
                    if (p[0].Length == 0) { continue; }
                    AddModule(p[0], "", Array.IndexOf(p, "meta-inf") > 0, origin);
                }
            }
        }

        // ---- 分類 ----

        public static bool Matches(string pattern, string path) { return MatchPriority(pattern, path) > 0; }

        // 推定エンジンの WebXml.find と同じく、完全一致、長いパス、拡張子の順で設定を選ぶ。
        private static int MatchPriority(string pattern, string path)
        {
            if (pattern == path) { return int.MaxValue; }
            if (pattern.EndsWith("/*", StringComparison.Ordinal))
            {
                string dir = pattern.Substring(0, pattern.Length - 1);
                return path.StartsWith(dir, StringComparison.Ordinal) ? pattern.Length : 0;
            }
            return pattern.StartsWith("*.", StringComparison.Ordinal) && path.EndsWith(pattern.Substring(1), StringComparison.Ordinal) ? 1 : 0;
        }

        /// <summary>JSP サーブレットに割り当てられる URL パターンと、その根拠。</summary>
        private List<KeyValuePair<string, string>> ExtraMappings()
        {
            List<KeyValuePair<string, string>> r = new List<KeyValuePair<string, string>>();
            foreach (PropertyGroup g in Web.Groups)
            {
                foreach (string p in g.Patterns) { r.Add(new KeyValuePair<string, string>(p, g.Origin + " の jsp-property-group（url-pattern " + p + "）")); }
            }
            List<string> urls;
            if (Web.Mappings.TryGetValue("jsp", out urls))
            {
                foreach (string p in urls) { r.Add(new KeyValuePair<string, string>(p, "web.xml の servlet-mapping（servlet-name jsp、url-pattern " + p + "）")); }
            }
            return r;
        }

        private void Finish(Archive war, ArchiveLimits limits, CancellationToken cancel)
        {
            List<KeyValuePair<string, string>> extra = ExtraMappings();
            // web-fragment.xml もすべて読んでから、追加マッピングに該当するファイルだけを読み込む。
            if (extra.Count != 0 || Web.JspFiles.Count != 0) { ReadMapped(war, limits, extra, cancel); }
            foreach (SourceItem s in Items)
            {
                if (s.UnitReason != null) { continue; }
                if (s.HiddenBy != null) { s.UnitReason = "対象外: " + s.HiddenBy + " が優先されるため使われません"; continue; }
                if (s.IsTag) { s.UnitReason = "タグファイル（使うページと一緒にコンパイルされます）"; continue; }
                if (s.WebPath == null) { s.UnitReason = "対象外: 単独ではコンパイルされないファイル"; continue; }
                if (s.Kind == "JSP" || s.Kind == "JSPX") { s.IsPage = true; s.UnitReason = "拡張子が JSP サーブレットの既定マッピング（*.jsp / *.jspx）に一致"; }
                else
                {
                    foreach (KeyValuePair<string, string> m in extra)
                    {
                        if (Matches(m.Key, s.WebPath)) { s.IsPage = true; s.UnitReason = m.Value; break; }
                    }
                    string servlet;
                    if (!s.IsPage && Web.JspFiles.TryGetValue(s.WebPath, out servlet))
                    {
                        s.IsPage = true;
                        s.JspFileServlet = servlet;
                        s.UnitReason = "web.xml の jsp-file（servlet-name " + servlet + "）。Jastow の既定値とこの servlet の init-param で翻訳します。";
                    }
                    if (!s.IsPage) { s.UnitReason = "対象外: 単独ではコンパイルされない断片（取り込む側の JSP に含めて測定）"; }
                }
            }
            foreach (string j in Web.JspFiles.Keys)
            {
                SourceItem page = FindWeb(j);
                if (page != null && page.IsPage && page.JspFileServlet == null) { page.AlsoJspFile = Web.JspFiles[j]; page.UnitReason += "。web.xml の jsp-file（servlet-name " + Web.JspFiles[j] + "）からも使われます。先にその経路で呼び出されると、サーバーの JSP 設定ではなく Jastow の既定値でコンパイルされます"; }
                if (page == null) { Problem("ファイル一覧の作成", j, "web.xml の jsp-file に書かれた JSP が WAR 内にありません（servlet-name " + Web.JspFiles[j] + "）", "パスと大文字・小文字を確認してください。"); }
            }
            ScanPassive();
            Items.Sort(delegate(SourceItem x, SourceItem y)
            {
                int c = string.CompareOrdinal(x.Container == "WAR" ? "" : x.Container, y.Container == "WAR" ? "" : y.Container);
                return c != 0 ? c : string.CompareOrdinal(x.EntryPath, y.EntryPath);
            });
            for (int i = 0; i < Items.Count; i++) { Items[i].Id = "S" + (i + 1).ToString("D5", CultureInfo.InvariantCulture); }
        }

        private void ReadMapped(Archive war, ArchiveLimits limits, List<KeyValuePair<string, string>> extra, CancellationToken cancel)
        {
            Dictionary<string, List<string[]>> selected = new Dictionary<string, List<string[]>>(StringComparer.Ordinal);
            Dictionary<string, string> jars = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string[] resource in Resources)
            {
                string path = resource[0];
                string container = resource[3];
                if (container == "WAR" && path.StartsWith("/WEB-INF/lib/", StringComparison.Ordinal) && IsLib(path.Substring(1))) { jars[path.Substring(1)] = resource[1]; }
                if (!knownFiles.ContainsKey(path)) { continue; }
                if (!Web.JspFiles.ContainsKey(path))
                {
                    if (path.StartsWith("/WEB-INF/", StringComparison.Ordinal) || path.StartsWith("/META-INF/", StringComparison.Ordinal)
                        || BinaryAssets.Contains(Extension(path)) || !extra.Exists(delegate(KeyValuePair<string, string> m) { return m.Key != "/*" && Matches(m.Key, path); })) { continue; }
                }
                List<string[]> paths;
                if (!selected.TryGetValue(container, out paths)) { selected[container] = paths = new List<string[]>(); }
                paths.Add(resource);
            }
            foreach (KeyValuePair<string, List<string[]>> group in selected)
            {
                // JAR は棚卸しだけの場合も作業用の複製を読む。コンパイル時は展開済みのファイルを再利用する。
                bool readJar = group.Key != "WAR" && group.Value.Exists(delegate(string[] r) { return knownFiles[r[0]].Physical == null; });
                using (Archive jar = readJar ? new Archive(jars[group.Key], limits) : null)
                {
                    foreach (string[] resource in group.Value)
                    {
                        cancel.ThrowIfCancellationRequested();
                        string path = resource[0];
                        ArchiveEntry entry = knownFiles[path];
                        try
                        {
                            byte[] content = entry.Physical != null ? File.ReadAllBytes(entry.Physical) : (jar ?? war).ReadAll(entry);
                            if (Extracted && entry.Physical == null)
                            {
                                // 拡張子で展開を省いたファイルも、jsp-file で明示されたときは翻訳側に渡す。
                                resource[1] = entry.Physical = NextFile("r", entry.Path);
                                WriteFile(entry.Physical, content, entry.Time);
                            }
                            AddItem(group.Key, entry, path, content);
                            knownFiles.Remove(path);
                        }
                        catch (InvalidDataException ex) { Problem("ファイル一覧の作成", path, "読み取れません: " + ex.Message, "WAR と格納元の JAR を確認してください。"); }
                    }
                }
            }
        }

        private void ScanPassive()
        {
            foreach (KeyValuePair<SourceItem, byte[]> p in scans)
            {
                SourceItem s = p.Key;
                if (s.HiddenBy != null) { continue; }
                string fallback = null, isXml = null;
                int encodingPriority = 0, xmlPriority = 0;
                if (s.WebPath != null)
                {
                    foreach (PropertyGroup g in Web.Groups)
                    {
                        int priority = 0;
                        foreach (string u in g.Patterns) { priority = Math.Max(priority, MatchPriority(u, s.WebPath)); }
                        if (priority == 0) { continue; }
                        if (g.PageEncoding != null && priority > encodingPriority) { fallback = g.PageEncoding; encodingPriority = priority; }
                        if (g.IsXml != null && priority > xmlPriority) { isXml = g.IsXml; xmlPriority = priority; }
                        if (s.IsPage)
                        {
                            foreach (string x in g.Prelude) { AddPassive(s, IncludeRel.Prelude, x, null, g.Origin + " の include-prelude"); }
                            foreach (string x in g.Coda) { AddPassive(s, IncludeRel.Coda, x, null, g.Origin + " の include-coda"); }
                        }
                    }
                }
                s.ConfigEncoding = fallback;
                bool xml = s.Kind == "JSPX" || s.Kind.Contains("TAGX") || string.Equals(isXml, "true", StringComparison.OrdinalIgnoreCase);
                JspScanner j = JspScanner.Scan(p.Value, fallback, xml);
                s.Bom = j.Bom;
                s.DeclaredEncoding = j.DeclaredEncoding;
                foreach (JspScanner.Found f in j.Items)
                {
                    if (f.Kind != "tagdir") { AddPassive(s, f.Kind, f.Value, f.Line, "JSP のソースから推定（コンパイルなし）"); }
                }
            }
            scans.Clear();
            FindCycles();
        }

        private void AddPassive(SourceItem s, string kind, string spec, int? line, string basis)
        {
            IncludeRel r = new IncludeRel();
            r.Kind = kind;
            r.Unit = s.Key;
            r.Parent = s.Key;
            r.Line = line;
            r.Spec = spec;
            r.Basis = basis;
            if (JspScanner.IsRuntimeExpression(spec)) { r.Resolution = "実行時に決まるため特定できません"; }
            else if (s.WebPath == null) { r.Resolution = "JAR 内の相対参照（未確認）"; }
            else
            {
                string path = spec;
                if (kind == IncludeRel.Dynamic || kind == IncludeRel.Forward) { path = path.Split('?', '#')[0]; }
                r.Child = JspScanner.Resolve(s.WebPath, path);
                if (r.Child == null) { r.Resolution = "解決不能（アプリケーションの外を指す）"; }
                else if (byWebPath.ContainsKey(r.Child) || knownFiles.ContainsKey(r.Child)) { r.Resolution = "解決済み"; }
                else { r.Resolution = "解決不能（WAR 内に無い）"; }
            }
            Passive.Add(r);
        }

        private readonly Dictionary<string, string> cycles = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>このファイルから静的 include をたどると循環するとき、その経路。無ければ null。</summary>
        public string CycleOf(string key)
        {
            string r;
            return cycles.TryGetValue(key, out r) ? r : null;
        }

        private void FindCycles()
        {
            Dictionary<string, List<IncludeRel>> edges = new Dictionary<string, List<IncludeRel>>(StringComparer.Ordinal);
            Dictionary<string, List<string>> parents = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (IncludeRel r in Passive)
            {
                if (r.Kind != IncludeRel.Static || r.Child == null) { continue; }
                List<IncludeRel> next;
                if (!edges.TryGetValue(r.Parent, out next)) { edges[r.Parent] = next = new List<IncludeRel>(); }
                next.Add(r);
                List<string> prev;
                if (!parents.TryGetValue(r.Child, out prev)) { parents[r.Child] = prev = new List<string>(); }
                prev.Add(r.Parent);
            }

            // 逆向き、順向きの順に深さ優先探索し、強連結成分を参照先から確定する。
            // 深い include でも再帰せず、共有断片を起点ごとにたどり直さない。
            List<string> order = new List<string>();
            Dictionary<string, int> index = new Dictionary<string, int>(StringComparer.Ordinal);
            Stack<string> stack = new Stack<string>();
            foreach (string root in edges.Keys)
            {
                if (index.ContainsKey(root)) { continue; }
                stack.Push(root);
                index[root] = 0;
                while (stack.Count > 0)
                {
                    string key = stack.Peek();
                    List<string> prev;
                    int i = index[key];
                    if (!parents.TryGetValue(key, out prev) || i == prev.Count) { order.Add(stack.Pop()); continue; }
                    index[key] = i + 1;
                    string parent = prev[i];
                    if (index.ContainsKey(parent)) { continue; }
                    index[parent] = 0;
                    stack.Push(parent);
                }
            }

            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> component = new HashSet<string>(StringComparer.Ordinal);
            for (int i = order.Count - 1; i >= 0; i--)
            {
                string root = order[i];
                if (!seen.Add(root)) { continue; }
                stack.Push(root);
                component.Clear();
                string route = null;
                while (stack.Count > 0)
                {
                    string key = stack.Pop();
                    component.Add(key);
                    foreach (IncludeRel r in edges[key])
                    {
                        if (edges.ContainsKey(r.Child) && seen.Add(r.Child)) { stack.Push(r.Child); }
                        else if (route == null) { cycles.TryGetValue(r.Child, out route); }
                    }
                }
                bool cyclic = false;
                foreach (string key in component)
                {
                    foreach (IncludeRel r in edges[key])
                    {
                        if (!component.Contains(r.Child)) { continue; }
                        r.Resolution = "循環（" + r.Child + " に戻ります）";
                        cyclic = true;
                    }
                }
                if (cyclic) { route = CyclePath(root, component, edges); }
                if (route != null) { foreach (string key in component) { cycles[key] = route; } }
            }
        }

        // 同じ成分内のどのページからも到達できる循環経路を一つだけ保存する。
        private static string CyclePath(string key, HashSet<string> component, Dictionary<string, List<IncludeRel>> edges)
        {
            Dictionary<string, int> positions = new Dictionary<string, int>(StringComparer.Ordinal);
            List<string> path = new List<string>();
            int start;
            while (!positions.TryGetValue(key, out start))
            {
                positions[key] = path.Count;
                path.Add(key);
                key = edges[key].Find(delegate(IncludeRel r) { return component.Contains(r.Child); }).Child;
            }
            path.Add(key);
            return string.Join(" → ", path.ToArray(), start, path.Count - start);
        }

        public void WriteResources(string tsv)
        {
            using (StreamWriter w = new StreamWriter(tsv, false, new UTF8Encoding(false)))
            {
                w.NewLine = "\n";
                foreach (string[] r in Resources)
                {
                    if (r[0].IndexOf('\t') >= 0 || r[0].IndexOf('\n') >= 0) { continue; }
                    w.WriteLine(string.Join("\t", r));
                }
            }
        }
    }

    // ============================================================================================
    // JspScanner: JSP の字句の走査と文字コードの判定
    // ============================================================================================

    /// <summary>
    /// 翻訳エンジンを使わずに JSP を読み、指令と標準アクションだけを拾う字句走査。
    ///
    /// JSP コメントとスクリプトレットの中は飛ばす。結果は「JSP のソースから推定（コンパイルなし）」として扱い、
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
            s.Run(false);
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
                int p = 0;
                while (p < head.Length && char.IsWhiteSpace(head[p])) { p++; }
                if (p + 5 < head.Length && string.CompareOrdinal(head, p, "<?xml", 0, 5) == 0 && char.IsWhiteSpace(head[p + 5]))
                {
                    int e = head.IndexOf("?>", p, StringComparison.Ordinal);
                    if (e > 0)
                    {
                        string v = Attribute(head.Substring(p, e - p), "encoding");
                        if (v != null) { return v; }
                    }
                }
            }
            if (head.IndexOf("pageEncoding", StringComparison.Ordinal) < 0 && head.IndexOf("contentType", StringComparison.Ordinal) < 0) { return null; }
            // 本文を復号する前も、通常の走査と同じ規則でコメント・スクリプトレットを読み飛ばす。
            JspScanner probe = new JspScanner { text = head, IsXml = xml };
            probe.Run(true);
            return probe.DeclaredEncoding;
        }

        private bool ReadEncoding(string body)
        {
            string b = body.TrimStart();
            if (!b.StartsWith("page", StringComparison.Ordinal) && !b.StartsWith("tag", StringComparison.Ordinal)) { return false; }
            string pe = Attribute(b, "pageEncoding");
            if (pe != null) { DeclaredEncoding = pe.Trim(); return true; }
            string ct = Attribute(b, "contentType");
            if (ct == null || DeclaredEncoding != null) { return false; }
            Match cs = Regex.Match(ct, @"(?:^|;)\s*charset\s*=\s*([^;\s]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (cs.Success) { DeclaredEncoding = cs.Groups[1].Value.Trim('"', '\''); }
            return false;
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
            for (; counted < pos; counted++)
            {
                char c = text[counted];
                if (c == '\r' || (c == '\n' && (counted == 0 || text[counted - 1] != '\r'))) { line++; }
            }
            return line;
        }

        private void Run(bool encodingOnly)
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
                    string body = text.Substring(p + 3, e - p - 3);
                    if (!encodingOnly) { Directive(body, p); }
                    else if (ReadEncoding(body)) { return; }
                    i = e + 2;
                    continue;
                }
                if (At(p, "<%")) { i = After(p + 2, "%>"); continue; }
                if (At(p, "<jsp:"))
                {
                    int e = TagEnd(p);
                    if (!encodingOnly) { Action(text.Substring(p, e - p), p); }
                    else if (At(p, "<jsp:directive."))
                    {
                        int start = p + "<jsp:directive.".Length;
                        if (ReadEncoding(text.Substring(start, e - start))) { return; }
                    }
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

    // ============================================================================================
    // ClassFile: class ファイルの読取り（code_length）
    // ============================================================================================

    /// <summary>クラスファイルとして解釈できないときの例外。</summary>
    public sealed class ClassFormatException : Exception
    {
        public ClassFormatException(string message) : base(message) { }
    }

    /// <summary>method_info 1 個。CodeLength は Code 属性が無いとき null。</summary>
    public sealed class MethodInfo
    {
        public string Name;
        public string Descriptor;
        public int AccessFlags;
        public long? CodeLength;
        /// <summary>(start_pc, 行番号)。LineNumberTable が無ければ空。</summary>
        public List<KeyValuePair<int, int>> Lines = new List<KeyValuePair<int, int>>();

        public bool IsAbstract { get { return (AccessFlags & 0x0400) != 0; } }
        public bool IsNative { get { return (AccessFlags & 0x0100) != 0; } }
        public string Key { get { return Name + Descriptor; } }
    }

    /// <summary>
    /// .class を実行もロードもせずに読む。JVMS SE 21 §4 に従い、ビッグエンディアンで順に解析する。
    /// メソッド長は Code 属性の max_stack・max_locals に続く u4 code_length をそのまま採る。
    /// </summary>
    public sealed class ClassFile
    {
        public const long MaxCodeLength = 65535;

        public int Major;
        public int Minor;
        public int AccessFlags;
        public string ThisClass;
        public string SuperClass;
        public List<string> Interfaces = new List<string>();
        public List<MethodInfo> Methods = new List<MethodInfo>();
        public string SourceFile;
        public string SourceDebugExtension;
        /// <summary>SourceDebugExtension 属性が占める bytes（見出し 6 bytes を含む）。無ければ 0。</summary>
        public int SmapBytes;
        /// <summary>内部クラス名 → 外側のクラス名（匿名・局所クラスは null）。</summary>
        public Dictionary<string, string> InnerClasses = new Dictionary<string, string>(StringComparer.Ordinal);
        public string EnclosingClass;
        public int ConstantPoolCount;
        public long Length;

        private byte[] data;
        private int pos;
        private byte[] tags;
        private int[] offsets;

        private ClassFile() { }

        /// <summary>集計が終わったら、大きくなりやすい行番号表を手放す。</summary>
        public void ReleaseLines()
        {
            foreach (MethodInfo m in Methods) { m.Lines = new List<KeyValuePair<int, int>>(0); }
        }

        public static ClassFile Parse(byte[] bytes)
        {
            ClassFile c = new ClassFile();
            c.data = bytes;
            c.Length = bytes.LongLength;
            c.Read();
            c.data = null;
            c.tags = null;
            c.offsets = null;
            return c;
        }

        private void Need(long count, string what)
        {
            if (count < 0 || pos + count > data.Length)
            {
                throw new ClassFormatException(string.Format(CultureInfo.InvariantCulture,
                    "ファイルが途中で終わっています（{0}、位置 {1}、必要 {2} バイト、残り {3} バイト）", what, pos, count, data.Length - pos));
            }
        }

        private int U1(string what) { Need(1, what); return data[pos++]; }

        private int U2(string what)
        {
            Need(2, what);
            int v = (data[pos] << 8) | data[pos + 1];
            pos += 2;
            return v;
        }

        private long U4(string what)
        {
            Need(4, what);
            long v = ((long)data[pos] << 24) | ((long)data[pos + 1] << 16) | ((long)data[pos + 2] << 8) | data[pos + 3];
            pos += 4;
            return v;
        }

        private void Skip(long count, string what) { Need(count, what); pos += (int)count; }

        private void Read()
        {
            if (data.Length < 4 || U4("magic") != 0xCAFEBABEL)
            {
                throw new ClassFormatException("先頭が CAFEBABE ではありません");
            }
            Minor = U2("minor_version");
            Major = U2("major_version");
            if (Major < 45)
            {
                throw new ClassFormatException("major_version が不正: " + Major);
            }
            ReadConstantPool();
            AccessFlags = U2("access_flags");
            ThisClass = ClassName(U2("this_class"), "this_class");
            int super = U2("super_class");
            SuperClass = super == 0 ? null : ClassName(super, "super_class");
            int n = U2("interfaces_count");
            for (int i = 0; i < n; i++) { Interfaces.Add(ClassName(U2("interface"), "interface")); }
            n = U2("fields_count");
            for (int i = 0; i < n; i++) { ReadField(); }
            n = U2("methods_count");
            for (int i = 0; i < n; i++) { ReadMethod(); }
            n = U2("attributes_count");
            for (int i = 0; i < n; i++) { ReadClassAttribute(); }
            if (pos != data.Length)
            {
                throw new ClassFormatException("クラスファイルの末尾に余分なデータがあります: " + (data.Length - pos) + " bytes");
            }
        }

        private void ReadConstantPool()
        {
            int count = U2("constant_pool_count");
            if (count == 0) { throw new ClassFormatException("constant_pool_count が 0"); }
            ConstantPoolCount = count;
            tags = new byte[count];
            offsets = new int[count];
            for (int i = 1; i < count; i++)
            {
                int tag = U1("cp tag");
                tags[i] = (byte)tag;
                offsets[i] = pos;
                switch (tag)
                {
                    case 1: Skip(U2("Utf8 length"), "Utf8"); break;
                    case 3: case 4: Skip(4, "Integer/Float"); break;
                    case 5: case 6:
                        Skip(8, "Long/Double");
                        i++; // 8 bytes の定数は索引を 2 個使う
                        if (i >= count) { throw new ClassFormatException("Long/Double 定数が定数プールの末尾を超えます"); }
                        break;
                    case 7: case 8: case 16: case 19: case 20: Skip(2, "cp entry"); break;
                    case 9: case 10: case 11: case 12: case 17: case 18: Skip(4, "cp entry"); break;
                    case 15: Skip(3, "MethodHandle"); break;
                    default: throw new ClassFormatException("未知の定数プールタグ " + tag + "（索引 " + i + "）");
                }
            }
        }

        private int CheckIndex(int index, int tag, string what)
        {
            if (index <= 0 || index >= tags.Length || tags[index] != tag)
            {
                throw new ClassFormatException(what + " の定数プール索引が不正: " + index);
            }
            return offsets[index];
        }

        private string ClassName(int index, string what)
        {
            int o = CheckIndex(index, 7, what);
            return Utf8((data[o] << 8) | data[o + 1], what);
        }

        private string Utf8(int index, string what)
        {
            int o = CheckIndex(index, 1, what);
            int len = (data[o] << 8) | data[o + 1];
            return ModifiedUtf8(data, o + 2, len);
        }

        /// <summary>Modified UTF-8（U+0000 は 2 bytes、補助文字はサロゲートごとに 3 bytes）を復号する。</summary>
        public static string ModifiedUtf8(byte[] b, int start, int length)
        {
            StringBuilder s = new StringBuilder(length);
            int end = start + length;
            int i = start;
            while (i < end)
            {
                int x = b[i];
                if (x < 0x80 && x != 0) { s.Append((char)x); i++; }
                // 短く表せる文字を長く符号化できるのは、NUL を C0 80 で表す場合だけ。
                else if ((x & 0xE0) == 0xC0 && i + 1 < end && (b[i + 1] & 0xC0) == 0x80
                    && (x >= 0xC2 || (x == 0xC0 && b[i + 1] == 0x80)))
                {
                    s.Append((char)(((x & 0x1F) << 6) | (b[i + 1] & 0x3F)));
                    i += 2;
                }
                else if ((x & 0xF0) == 0xE0 && i + 2 < end && (b[i + 1] & 0xC0) == 0x80 && (b[i + 2] & 0xC0) == 0x80
                    && (x != 0xE0 || b[i + 1] >= 0xA0))
                {
                    s.Append((char)(((x & 0x0F) << 12) | ((b[i + 1] & 0x3F) << 6) | (b[i + 2] & 0x3F)));
                    i += 3;
                }
                else { throw new ClassFormatException("Modified UTF-8 として不正なバイト列"); }
            }
            return s.ToString();
        }

        private void ReadField()
        {
            Skip(6, "field_info");
            int n = U2("field attributes_count");
            for (int i = 0; i < n; i++) { SkipAttribute("field attribute"); }
        }

        private void SkipAttribute(string what)
        {
            Utf8(U2(what), what);
            Skip(U4(what + " length"), what);
        }

        private void ReadMethod()
        {
            MethodInfo m = new MethodInfo();
            m.AccessFlags = U2("method access_flags");
            m.Name = Utf8(U2("method name"), "method name");
            m.Descriptor = Utf8(U2("method descriptor"), "method descriptor");
            int n = U2("method attributes_count");
            for (int i = 0; i < n; i++)
            {
                string name = Utf8(U2("method attribute"), "method attribute");
                long len = U4("method attribute length");
                Need(len, name);
                int end = pos + (int)len;
                if (name == "Code")
                {
                    if (m.CodeLength.HasValue) { throw new ClassFormatException("Code 属性が 2 個あります: " + m.Name); }
                    ReadCode(m, end);
                }
                pos = end;
            }
            bool noCode = m.IsAbstract || m.IsNative;
            if (!m.CodeLength.HasValue && !noCode)
            {
                throw new ClassFormatException("abstract でも native でもないメソッドに Code 属性がありません: " + m.Name + m.Descriptor);
            }
            if (m.CodeLength.HasValue && noCode)
            {
                throw new ClassFormatException("abstract または native のメソッドに Code 属性があります: " + m.Name + m.Descriptor);
            }
            Methods.Add(m);
        }

        private void ReadCode(MethodInfo m, int end)
        {
            Skip(4, "max_stack / max_locals");
            long length = U4("code_length");
            // JVMS §4.7.3: 0 より大きく 65536 未満
            if (length < 1 || length > MaxCodeLength)
            {
                throw new ClassFormatException(string.Format(CultureInfo.InvariantCulture,
                    "code_length が範囲外: {0}{1} = {2}（有効範囲 1～65535）", m.Name, m.Descriptor, length));
            }
            Skip(length, "code");
            m.CodeLength = length;
            Skip(8L * U2("exception_table_length"), "exception_table");
            int n = U2("Code attributes_count");
            for (int i = 0; i < n; i++)
            {
                string name = Utf8(U2("Code attribute"), "Code attribute");
                long len = U4("Code attribute length");
                Need(len, name);
                int next = pos + (int)len;
                if (name == "LineNumberTable")
                {
                    int lines = U2("line_number_table_length");
                    if (len != 2 + 4 * lines) { throw new ClassFormatException("LineNumberTable の長さと行数が一致しません: " + m.Name); }
                    for (int k = 0; k < lines; k++)
                    {
                        int start = U2("start_pc");
                        if (start >= length) { throw new ClassFormatException("LineNumberTable の start_pc がメソッドの範囲外: " + m.Name); }
                        m.Lines.Add(new KeyValuePair<int, int>(start, U2("line_number")));
                    }
                }
                pos = next;
            }
            if (pos != end) { throw new ClassFormatException("Code 属性の長さが中身と一致しません: " + m.Name); }
        }

        private void ReadClassAttribute()
        {
            string name = Utf8(U2("class attribute"), "class attribute");
            long len = U4("class attribute length");
            Need(len, name);
            int end = pos + (int)len;
            switch (name)
            {
                case "SourceFile":
                    SourceFile = Utf8(U2("SourceFile"), "SourceFile");
                    break;
                case "SourceDebugExtension":
                    // 仕様上は Modified UTF-8 だが、Jastow は通常の文字列を 1 バイトずつ書く。読めなければ UTF-8 とみなす。
                    try { SourceDebugExtension = ModifiedUtf8(data, pos, (int)len); }
                    catch (ClassFormatException) { SourceDebugExtension = Encoding.UTF8.GetString(data, pos, (int)len); }
                    SmapBytes = (int)len + 6;
                    break;
                case "InnerClasses":
                    int n = U2("InnerClasses count");
                    for (int i = 0; i < n; i++)
                    {
                        string inner = ClassName(U2("inner_class_info"), "inner_class_info");
                        int outer = U2("outer_class_info");
                        Skip(4, "inner class entry");
                        InnerClasses[inner] = outer == 0 ? null : ClassName(outer, "outer_class_info");
                    }
                    break;
                case "EnclosingMethod":
                    EnclosingClass = ClassName(U2("EnclosingMethod"), "EnclosingMethod");
                    break;
                default:
                    break;
            }
            pos = end;
        }
    }

    // ============================================================================================
    // Smap: SMAP の読取りと、取込元ごとの内訳
    // ============================================================================================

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
            public long Length { get { return (long)Repeat * Math.Max(1, Increment); } }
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
            return Num(right, out r.OutputStart) && r.Repeat > 0 && (long)r.InputStart + r.Repeat - 1 <= int.MaxValue;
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
            long best = long.MaxValue;
            foreach (Range r in ranges)
            {
                int inc = Math.Max(1, r.Increment);
                long length = r.Length;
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
        private KeyValuePair<string, int>[] Table(int maxLine, bool fillGaps)
        {
            // SMAP は外部入力。宣言された行番号を配列長に使わず、実際に参照する行までに限る。
            int last = 0;
            foreach (Range r in ranges)
            {
                if (Files.ContainsKey(r.File))
                {
                    last = Math.Max(last, (int)Math.Min(maxLine, r.OutputStart + r.Length - 1));
                }
            }
            KeyValuePair<string, int>[] t = new KeyValuePair<string, int>[last + 1];
            long[] best = new long[last + 1];
            foreach (Range r in ranges)
            {
                string f;
                if (r.OutputStart > last || !Files.TryGetValue(r.File, out f)) { continue; }
                int inc = Math.Max(1, r.Increment);
                long length = r.Length;
                int end = (int)Math.Min(last, r.OutputStart + length - 1);
                for (int j = r.OutputStart; j <= end; j++)
                {
                    if (t[j].Key == null || length < best[j])
                    {
                        t[j] = new KeyValuePair<string, int>(f, r.InputStart + (j - r.OutputStart) / inc);
                        best[j] = length;
                    }
                }
            }
            if (fillGaps)
            {
                for (int j = 1; j <= last; j++) { if (t[j].Key == null) { t[j] = t[j - 1]; } }
            }
            return t;
        }

        /// <summary>生成 Java の行数を取込元別に数える。SMAP に対応のない行は含めない。</summary>
        internal Dictionary<string, int> CountLines(int total)
        {
            Dictionary<string, int> count = new Dictionary<string, int>(StringComparer.Ordinal);
            KeyValuePair<string, int>[] table = Table(total, false);
            for (int i = 1; i < table.Length; i++)
            {
                string f = table[i].Key;
                if (f == null) { continue; }
                int n;
                count.TryGetValue(f, out n);
                count[f] = n + 1;
            }
            return count;
        }

        /// <summary>
        /// 1 メソッドの命令 bytes を、LineNumberTable と SMAP で元のファイル・行へ割り振る（原因の絞込み用の参考値）。
        /// 合計は必ず code_length に一致する。
        /// </summary>
        public static List<Contribution> Attribute(MethodInfo m, Smap map)
        {
            Dictionary<string, Contribution> by = new Dictionary<string, Contribution>(StringComparer.Ordinal);
            if (!m.CodeLength.HasValue || map == null || map.ranges.Count == 0) { return new List<Contribution>(); }
            int maxLine = 0;
            foreach (KeyValuePair<int, int> item in m.Lines) { maxLine = Math.Max(maxLine, item.Value); }
            KeyValuePair<string, int>[] table = map.Table(maxLine, true);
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

    // ============================================================================================
    // Eap: EAP_HOME の検査と、JSP 設定の読取り
    // ============================================================================================

    /// <summary>EAP_HOME を調べた結果。版はフォルダー名では決めず、製品メタデータから読む。</summary>
    public sealed class EapInfo
    {
        public string Home;
        public string Expected;
        /// <summary>「8.1.9」のように正規化した版。判定できなければ null。</summary>
        public string Version;
        public string VersionText;
        public string ManifestVersion;
        public string ModulesDir;
        public string BootJar;
        public string JastowJar;
        public string JastowVersion;
        public string EcjJar;
        public string EcjVersion;
        public List<string> Evidence = new List<string>();
        /// <summary>これがあると、この EAP_HOME では計測できない。</summary>
        public List<string> Errors = new List<string>();
        public List<string> Warnings = new List<string>();

        public bool Usable { get { return Errors.Count == 0; } }

        public static EapInfo Inspect(string home, string expected)
        {
            EapInfo e = new EapInfo();
            e.Expected = expected;
            try { e.Home = Path.GetFullPath(home.Trim().Trim('"')).TrimEnd('\\'); }
            catch (Exception ex)
            {
                if (!(ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)) { throw; }
                e.Home = home;
                e.Errors.Add("パスとして解釈できません: " + ex.Message);
                return e;
            }
            if (!Directory.Exists(e.Home)) { e.Errors.Add("フォルダーが存在しません: " + e.Home); return e; }
            e.ModulesDir = Path.Combine(e.Home, "modules");
            e.BootJar = Path.Combine(e.Home, "jboss-modules.jar");
            if (!Directory.Exists(e.ModulesDir)) { e.Errors.Add("展開先に modules フォルダーがありません"); }
            if (!File.Exists(e.BootJar)) { e.Errors.Add("展開先に jboss-modules.jar がありません"); }
            if (e.Errors.Count > 0) { return e; }
            e.ReadVersion();
            e.ReadModules();
            e.CheckManifest();
            if (e.Version == null) { e.Warnings.Add("製品の版を判定できません（版不明として扱います）"); }
            else if (expected != null && !SameUpdate(e.Version, expected))
            {
                e.Warnings.Add("選択欄は " + expected + " ですが、検出した版は " + e.Version + " です");
            }
            return e;
        }

        /// <summary>8.1.9 と 8.1.9.1（更新 9.1）は同じ更新系列とみなす。</summary>
        public static bool SameUpdate(string found, string expected)
        {
            return found == expected || found.StartsWith(expected + ".", StringComparison.Ordinal);
        }

        /// <summary>「8.1」→ 8.1.0、「8.1 Update 9.0」→ 8.1.9、「8.1 Update 9.1」→ 8.1.9.1。</summary>
        public static string Normalize(string text)
        {
            Match m = Regex.Match(text ?? "", @"(\d+)\.(\d+)(?:\.(\d+))?(?:\s+Update\s+(\d+)(?:\.(\d+))?)?", RegexOptions.IgnoreCase);
            if (!m.Success) { return null; }
            string micro = m.Groups[4].Success ? m.Groups[4].Value : (m.Groups[3].Success ? m.Groups[3].Value : "0");
            string v = m.Groups[1].Value + "." + m.Groups[2].Value + "." + micro;
            if (m.Groups[5].Success && m.Groups[5].Value != "0") { v += "." + m.Groups[5].Value; }
            return v;
        }

        private void ReadVersion()
        {
            List<string> found = new List<string>();
            string txt = Path.Combine(Home, "version.txt");
            if (File.Exists(txt))
            {
                VersionText = File.ReadAllText(txt).Trim();
                Match m = Regex.Match(VersionText, @"Version\s+(.+)$", RegexOptions.Multiline);
                string v = Normalize(m.Success ? m.Groups[1].Value : VersionText);
                Evidence.Add("version.txt: " + VersionText);
                if (v != null) { found.Add(v); }
            }
            string product = Path.Combine(ModulesDir, @"system\layers\base\org\jboss\as\product\main");
            if (Directory.Exists(product))
            {
                foreach (string jar in Directory.GetFiles(product, "*.jar"))
                {
                    Dictionary<string, string> mf = Manifest(jar);
                    string v;
                    if (mf.TryGetValue("JBoss-Product-Release-Version", out v))
                    {
                        Evidence.Add(Path.GetFileName(jar) + " の JBoss-Product-Release-Version: " + v);
                        if (Normalize(v) != null) { found.Add(Normalize(v)); }
                    }
                }
            }
            string inst = Path.Combine(Home, @".installation\manifest_version.yaml");
            if (File.Exists(inst))
            {
                string y = File.ReadAllText(inst);
                Match ver = Regex.Match(y, "version:\\s*\"?([^\"\\r\\n]+)\"?\\s*$", RegexOptions.Multiline);
                Match desc = Regex.Match(y, "description:\\s*\"?([^\"\\r\\n]+)\"?\\s*$", RegexOptions.Multiline);
                foreach (Match x in Regex.Matches(y, "version:\\s*\"?([^\"\\r\\n]+)\"?\\s*$", RegexOptions.Multiline)) { if (!x.Value.StartsWith("schema", StringComparison.Ordinal)) { ver = x; } }
                if (ver.Success)
                {
                    ManifestVersion = ver.Groups[1].Value.Trim();
                    Evidence.Add(".installation/manifest_version.yaml: " + ManifestVersion + (desc.Success ? "（" + desc.Groups[1].Value.Trim() + "）" : ""));
                }
                if (desc.Success && Normalize(desc.Groups[1].Value) != null) { found.Add(Normalize(desc.Groups[1].Value)); }
            }
            foreach (string v in found)
            {
                if (Version == null) { Version = v; }
                else if (Version != v) { Warnings.Add("製品情報の版が、ファイルによって違います: " + string.Join(" / ", found.ToArray()) + "（更新の途中か、別の版のファイルが混ざっている可能性があります）"); break; }
            }
        }

        private void ReadModules()
        {
            string conf = Path.Combine(ModulesDir, "layers.conf");
            if (File.Exists(conf)) { Evidence.Add("modules/layers.conf: " + File.ReadAllText(conf).Trim().Replace("\r\n", " ").Replace('\n', ' ')); }
            List<string> roots = Roots();
            foreach (string r in roots) { if (r.IndexOf(".overlays", StringComparison.Ordinal) >= 0) { Evidence.Add("パッチ（オーバーレイ）: " + r.Substring(Home.Length + 1)); } }
            JastowJar = Single(roots, @"io\undertow\jsp\main", "io.undertow.jsp", "jastow");
            EcjJar = Single(roots, @"org\eclipse\jdt\ecj\main", "org.eclipse.jdt.ecj", "ecj");
            if (JastowJar != null)
            {
                JastowVersion = VersionOf(JastowJar);
                Evidence.Add("Jastow: " + Path.GetFileName(JastowJar) + "（Implementation-Version " + JastowVersion + "）");
            }
            if (EcjJar != null)
            {
                EcjVersion = VersionOf(EcjJar);
                Evidence.Add("ECJ: " + Path.GetFileName(EcjJar) + "（Implementation-Version " + EcjVersion + "）");
            }
        }

        /// <summary>JBoss Modules と同じ順序のモジュールルート（レイヤーと .overlays を含む）。検査用。</summary>
        public List<string> Roots()
        {
            List<string> roots = new List<string>();
            roots.Add(ModulesDir);
            List<string> layers = new List<string>();
            string conf = Path.Combine(ModulesDir, "layers.conf");
            if (File.Exists(conf))
            {
                Match m = Regex.Match(File.ReadAllText(conf), @"^\s*layers\s*=\s*(.+)$", RegexOptions.Multiline);
                if (m.Success) { foreach (string l in m.Groups[1].Value.Split(',')) { if (l.Trim().Length > 0) { layers.Add(l.Trim()); } } }
            }
            if (!layers.Contains("base")) { layers.Add("base"); }
            foreach (string l in layers) { AddWithOverlays(Path.Combine(ModulesDir, "system", "layers", l), roots); }
            string addOns = Path.Combine(ModulesDir, @"system\add-ons");
            if (Directory.Exists(addOns)) { foreach (string a in Directory.GetDirectories(addOns)) { AddWithOverlays(a, roots); } }
            return roots;
        }

        private static void AddWithOverlays(string layer, List<string> roots)
        {
            string refs = Path.Combine(layer, @".overlays\.overlays");
            if (File.Exists(refs))
            {
                foreach (string o in File.ReadAllLines(refs)) { if (o.Trim().Length > 0) { roots.Add(Path.Combine(layer, ".overlays", o.Trim())); } }
            }
            if (Directory.Exists(layer)) { roots.Add(layer); }
        }

        private string Single(List<string> roots, string relative, string module, string prefix)
        {
            foreach (string r in roots)
            {
                string xml = Path.Combine(r, relative, "module.xml");
                if (!File.Exists(xml)) { continue; }
                List<string> jars = new List<string>();
                try
                {
                    XmlDocument d = new XmlDocument();
                    d.XmlResolver = null;
                    d.Load(xml);
                    foreach (XmlElement e in d.GetElementsByTagName("resource-root"))
                    {
                        string p = e.GetAttribute("path");
                        if (Path.GetFileName(p).StartsWith(prefix + "-", StringComparison.OrdinalIgnoreCase)) { jars.Add(Path.Combine(r, relative, p)); }
                    }
                    foreach (XmlElement e in d.GetElementsByTagName("artifact"))
                    {
                        Errors.Add(module + " の module.xml が JAR ではなく Maven 座標を参照しています: " + e.GetAttribute("name") + "（thin サーバー構成には対応していません）");
                        return null;
                    }
                }
                catch (XmlException ex) { Errors.Add(xml + " を解析できません: " + ex.Message); return null; }
                if (jars.Count == 0) { Errors.Add(module + " の module.xml に " + prefix + " の JAR がありません"); return null; }
                if (!File.Exists(jars[0])) { Errors.Add("module.xml が指す JAR が存在しません: " + jars[0]); return null; }
                string[] all = Directory.GetFiles(Path.Combine(r, relative), prefix + "-*.jar");
                if (all.Length > 1)
                {
                    List<string> names = new List<string>();
                    foreach (string f in all) { names.Add(Path.GetFileName(f)); }
                    Warnings.Add("同じモジュールに複数の " + prefix + " があります（使われるのは module.xml の " + Path.GetFileName(jars[0]) + "）: " + string.Join(", ", names.ToArray()));
                }
                return jars[0];
            }
            Errors.Add("モジュール " + module + " が見つからないため、この ZIP では JSP をコンパイルできません。");
            return null;
        }

        /// <summary>インストール管理情報に記録された版と、実際に置かれた JAR を突き合わせる。</summary>
        private void CheckManifest()
        {
            string file = Path.Combine(Home, @".installation\manifest.yaml");
            if (!File.Exists(file)) { return; }
            string y = File.ReadAllText(file);
            CheckStream(y, "io.undertow.jastow", "jastow", JastowVersion);
            CheckStream(y, "org.eclipse.jdt", "ecj", EcjVersion);
        }

        private void CheckStream(string yaml, string group, string artifact, string actual)
        {
            Match m = Regex.Match(yaml, "groupId:\\s*\"" + Regex.Escape(group) + "\"\\s+artifactId:\\s*\"" + Regex.Escape(artifact) + "\"\\s+version:\\s*\"([^\"]+)\"");
            if (!m.Success) { return; }
            string expected = m.Groups[1].Value;
            // ECJ の Bundle-Version は Maven 版にビルド日時を付けることがある。
            bool dated = artifact == "ecj" && actual != null && actual.StartsWith(expected + ".v", StringComparison.Ordinal)
                && Regex.IsMatch(actual.Substring(expected.Length), @"^\.v[0-9]{8}-[0-9]{4}$");
            if (string.IsNullOrEmpty(actual) || actual == "不明") { return; }
            if (actual != expected && !dated)
            {
                Warnings.Add(artifact + " の版がインストール記録と違います（記録 " + m.Groups[1].Value + " / 実物 " + actual + "）。別の版のファイルが混ざっている可能性があります");
            }
            else { Evidence.Add(".installation/manifest.yaml の " + artifact + ": " + m.Groups[1].Value + "（実物と一致）"); }
        }

        public static Dictionary<string, string> Manifest(string jar)
        {
            Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (FileStream f = new FileStream(jar, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (ZipArchive z = new ZipArchive(f, ZipArchiveMode.Read))
                {
                    ZipArchiveEntry e = z.GetEntry("META-INF/MANIFEST.MF");
                    if (e == null) { return d; }
                    using (StreamReader r = new StreamReader(e.Open(), Encoding.UTF8))
                    {
                        foreach (string l in r.ReadToEnd().Replace("\r\n", "\n").Replace("\n ", "").Split('\n'))
                        {
                            if (l.Length == 0) { break; }
                            int c = l.IndexOf(": ", StringComparison.Ordinal);
                            if (c > 0) { d[l.Substring(0, c)] = l.Substring(c + 2).Trim(); }
                        }
                    }
                }
            }
            catch (InvalidDataException) { d["error"] = "ZIP として読み取れません"; }
            return d;
        }

        private static string VersionOf(string jar)
        {
            Dictionary<string, string> m = Manifest(jar);
            string v;
            return m.TryGetValue("Implementation-Version", out v) || m.TryGetValue("Bundle-Version", out v) ? v : "不明";
        }
    }

    /// <summary>JSP サブシステムの設定（standalone.xml / domain.xml / jboss-cli の出力）を読む。</summary>
    public sealed class JspSettings
    {
        /// <summary>属性名, 既定値, 初期化パラメーター名, メソッド長への影響。</summary>
        public static readonly string[][] Known =
        {
            new string[] { "mapped-file", "true", "mappedfile", "あり（true なら、HTML の 1 行ごとに出力命令を作ります）" },
            new string[] { "trim-spaces", "false", "trimSpaces", "あり（true なら、空白だけの文字列を出力しません）" },
            new string[] { "generate-strings-as-char-arrays", "false", "genStringAsCharArray", "あり（true なら、HTML の文字列を static な char[] にまとめます。その分 <clinit> が長くなります）" },
            new string[] { "optimize-scriptlets", "false", "optimizeScriptlets", "あり（true なら、式 <%= %> の中の文字列連結を分けて出力します）" },
            new string[] { "tag-pooling", "true", "enablePooling", "あり（カスタムタグを取得・解放するコードが変わります）" },
            new string[] { "source-vm", "1.8", "compilerSourceVM", "影響する場合があります（Java の言語水準）" },
            new string[] { "target-vm", "1.8", "compilerTargetVM", "影響する場合があります（11 以上では、内部クラスから private を参照するコードが変わります）" },
            new string[] { "x-powered-by", "true", "xpoweredBy", "あり（応答ヘッダーを出す 1 文が増えます）" },
            new string[] { "error-on-use-bean-invalid-class-attribute", "false", "errorOnUseBeanInvalidClassAttribute", "なし（インスタンスを作れない useBean をエラーにするかどうかだけが変わります）" },
            new string[] { "java-encoding", "UTF8", "javaEncoding", "なし" },
            new string[] { "keep-generated", "true", "keepgenerated", "なし" },
            new string[] { "smap", "true", "", "なし（class 全体のサイズだけ増えます）" },
            new string[] { "dump-smap", "false", "dumpSmap", "なし" },
            new string[] { "scratch-dir", null, "", "なし" },
            new string[] { "development", "false", "development", "なし" },
            new string[] { "check-interval", "0", "", "なし" },
            new string[] { "modification-test-interval", "4", "modificationTestInterval", "なし" },
            new string[] { "recompile-on-fail", "false", "recompileOnFail", "なし" },
            new string[] { "display-source-fragment", "true", "displaySourceFragment", "なし" },
            new string[] { "disabled", "false", "", "なし（true なら JSP そのものが無効です）" }
        };

        /// <summary>生成コードに影響する Jasper のシステムプロパティ。これ以外は読まない（秘密値を収集しないため）。</summary>
        public static readonly string[] SystemPropertyPrefixes = { "org.apache.jasper.", "org.apache.el.parser." };

        public string SourceFile;
        public string Container;
        public readonly Dictionary<string, string> Values = new Dictionary<string, string>(StringComparer.Ordinal);
        public readonly Dictionary<string, string> SystemProperties = new Dictionary<string, string>(StringComparer.Ordinal);
        public readonly List<string> Notes = new List<string>();
        public bool FromFile;

        public static JspSettings Load(string file, string container)
        {
            JspSettings s = new JspSettings();
            s.SourceFile = file;
            s.Container = container;
            if (string.IsNullOrEmpty(file)) { return s; }
            string text = File.ReadAllText(file);
            s.FromFile = true;
            if (text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n').StartsWith("<", StringComparison.Ordinal)) { s.ReadXml(file); }
            else { s.ReadExport(text); }
            return s;
        }

        private void ReadXml(string file)
        {
            XmlDocument d = new XmlDocument();
            d.XmlResolver = null;
            XmlReaderSettings st = new XmlReaderSettings();
            st.DtdProcessing = DtdProcessing.Prohibit;
            st.XmlResolver = null;
            using (XmlReader r = XmlReader.Create(file, st)) { d.Load(r); }
            List<XmlElement> subsystems = new List<XmlElement>();
            foreach (XmlElement e in d.GetElementsByTagName("subsystem"))
            {
                if (e.NamespaceURI.StartsWith("urn:jboss:domain:undertow:", StringComparison.Ordinal)) { subsystems.Add(e); }
            }
            foreach (XmlElement p in d.GetElementsByTagName("property"))
            {
                if (p.ParentNode.LocalName != "system-properties") { continue; }
                string n = p.GetAttribute("name");
                foreach (string prefix in SystemPropertyPrefixes) { if (n.StartsWith(prefix, StringComparison.Ordinal)) { SystemProperties[n] = p.GetAttribute("value"); } }
            }
            if (subsystems.Count == 0) { Notes.Add("undertow サブシステムが見つかりません"); return; }
            if (subsystems.Count > 1) { Notes.Add("undertow サブシステムが " + subsystems.Count + " 個あります（domain.xml のプロファイル。先頭のものを使います）"); }
            XmlElement sub = subsystems[0];
            string name = Container;
            if (string.IsNullOrEmpty(name)) { name = sub.GetAttribute("default-servlet-container"); }
            if (name.Length == 0) { name = "default"; }
            Container = name;
            foreach (XmlNode n in sub.ChildNodes)
            {
                XmlElement c = n as XmlElement;
                if (c == null || c.LocalName != "servlet-container") { continue; }
                if (c.GetAttribute("name") != name) { Notes.Add("対象外の servlet-container: " + c.GetAttribute("name")); continue; }
                foreach (XmlNode j in c.ChildNodes)
                {
                    XmlElement jsp = j as XmlElement;
                    if (jsp == null || jsp.LocalName != "jsp-config") { continue; }
                    foreach (XmlAttribute a in jsp.Attributes) { Values[a.LocalName] = a.Value; }
                    return;
                }
                Notes.Add("servlet-container \"" + name + "\" に jsp-config がありません（製品の既定値を使います）");
                return;
            }
            Notes.Add("servlet-container \"" + name + "\" が見つかりません（製品の既定値を使います）");
        }

        /// <summary>
        /// jboss-cli の read-resource の出力（DMR 形式または JSON 形式）から、既知の属性だけを拾う。
        /// </summary>
        private void ReadExport(string text)
        {
            foreach (string[] k in Known)
            {
                Match m = Regex.Match(text, "\"" + Regex.Escape(k[0]) + "\"\\s*(?:=>|:)\\s*(?:expression\\s+)?(\"(?:[^\"\\\\]|\\\\.)*\"|[\\w.+-]+)");
                if (!m.Success) { continue; }
                string v = m.Groups[1].Value;
                if (v == "undefined" || v == "null") { continue; }
                Values[k[0]] = v.StartsWith("\"", StringComparison.Ordinal) ? v.Substring(1, v.Length - 2).Replace("\\\"", "\"").Replace("\\\\", "\\") : v;
            }
            if (Values.Count == 0) { Notes.Add("JSP 設定の属性が 1 つも見つかりません（setting=jsp:read-resource(include-defaults=true) の出力を指定してください）"); }
        }

        /// <summary>製品既定と設定ファイルを合成する。式は、既定値付きなら既定値を仮に採用して明示する。</summary>
        public List<Setting> Effective(Dictionary<string, string> productDefaults, string defaultOrigin)
        {
            List<Setting> r = new List<Setting>();
            foreach (string[] k in Known)
            {
                Setting s = new Setting();
                s.Name = k[0];
                string def;
                bool fromProduct = productDefaults != null && productDefaults.TryGetValue(k[0], out def);
                def = fromProduct ? productDefaults[k[0]] : k[1];
                string raw;
                if (Values.TryGetValue(k[0], out raw))
                {
                    s.Raw = raw;
                    s.Origin = "設定ファイル（" + Path.GetFileName(SourceFile) + (string.IsNullOrEmpty(Container) ? "。jboss-cli の書き出し" : "、servlet-container " + Container) + "）";
                    if (raw.IndexOf("${", StringComparison.Ordinal) >= 0)
                    {
                        Match m = Regex.Match(raw, @"^\$\{[^:{}]+:([^{}]*)\}$");
                        if (m.Success) { s.Value = m.Groups[1].Value; s.Note = "値が実行時に決まる式です。式に書かれた既定値を仮に使いました"; }
                        else { s.Value = def; s.Note = "値が実行時に決まる式です。製品の既定値を仮に使いました（実環境の値を確認してください）"; }
                    }
                    else { s.Value = raw; }
                }
                else
                {
                    s.Value = def;
                    s.Origin = fromProduct ? defaultOrigin : "既定値（EAP 8.1.0 / 8.1.9 実機の read-resource で確認した値）";
                    if (!FromFile) { s.Note = "設定ファイル未指定"; }
                }
                Override(s);
                r.Add(s);
            }
            return r;
        }

        private static void Override(Setting s)
        {
            string original = s.Value;
            switch (s.Name)
            {
                case "keep-generated":
                    if (original != "true") { s.Value = "true"; s.Note = "調査用に true へ変更しました（元の値 " + original + "。メソッド長には影響しません）"; }
                    break;
                case "scratch-dir":
                    s.Value = null;
                    s.Note = "調査用の作業フォルダーに変更しました" + (original == null ? "" : "（元の値 " + original + "）");
                    break;
                case "check-interval":
                    s.Note = "使いません（バックグラウンドで再コンパイルするための設定です）";
                    s.Applied = false;
                    break;
                case "disabled":
                    s.Applied = false;
                    s.Note = original == "true" ? "この servlet-container では JSP が無効です。測定のため有効として扱いました" : "この設定は使いません";
                    break;
                default: break;
            }
        }

        /// <summary>設定値を JspServlet の初期化パラメーターへ変換する（JSPConfig と同じ対応）。</summary>
        public static List<string> InitParams(List<Setting> settings)
        {
            List<string> r = new List<string>();
            foreach (Setting s in settings)
            {
                if (!s.Applied || s.Value == null) { continue; }
                if (s.Name == "smap") { r.Add("suppressSmap=" + (s.Value == "true" ? "false" : "true")); continue; }
                foreach (string[] k in Known) { if (k[0] == s.Name && k[2].Length > 0) { r.Add(k[2] + "=" + s.Value); } }
            }
            r.Add("checkInterval=0");
            return r;
        }

        public static string Impact(string name)
        {
            foreach (string[] k in Known) { if (k[0] == name) { return k[3]; } }
            return "";
        }
    }

    // ============================================================================================
    // EapZip: EAP の zip から、測定に使う EAP_HOME を組み立てる
    // ============================================================================================

    /// <summary>
    /// 利用者が渡した EAP の zip から、モジュールを取り出して EAP_HOME と同じ並びのフォルダーを作る。製品メタデータとモジュールを検査してから測定に使う。
    ///   - EAP 本体の zip（jboss-eap-8.1.0.zip）は、jboss-modules.jar と modules をそのまま取り出す
    ///   - Maven リポジトリの zip（jboss-eap-8.1.9-maven-repository.zip）は、中の Galleon 機能パックにあるモジュール定義と、チャンネルのマニフェストに書かれた版の JAR を組み合わせる
    ///   - installation-manager の zip は、版の確認と、リポジトリに無い JAR を補うために使う
    /// zip の種類はファイル名ではなく中身で見分ける。作ったものは zip の SHA-256 で区別して作業フォルダーに残し、次からはそれを使う。
    /// </summary>
    public sealed class EapZip
    {
        private const string Format = "2";
        private const string Marker = "jspaudit-zip.txt";
        private const string JspModule = "modules/system/layers/base/io/undertow/jsp/main/module.xml";

        public string Home;
        /// <summary>zip の中身から分かった版（「8.1.9」）。分からなければ null。</summary>
        public string Version;
        public readonly List<string> Evidence = new List<string>();
        public readonly List<string> Warnings = new List<string>();
        public readonly List<string> Errors = new List<string>();

        private static readonly Dictionary<string, string> Hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>これが欠けると JSP をコンパイルできないモジュール。</summary>
        private static readonly string[] Required =
        {
            "io/undertow/core", "io/undertow/servlet", "io/undertow/jsp", "org/eclipse/jdt/ecj", "jakarta/servlet/api", "jakarta/servlet/jsp/api", "jakarta/el/api", "org/jboss/logging"
        };

        /// <summary>開いた zip 1 個。</summary>
        private sealed class Source : IDisposable
        {
            public string File;
            public string Name { get { return Path.GetFileName(File); } }
            public ZipArchive Zip;
            public Dictionary<string, ZipArchiveEntry> Files = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
            /// <summary>EAP 本体なら、jboss-modules.jar のある階層（「jboss-eap-8.1/」）。</summary>
            public string Server;
            /// <summary>Maven リポジトリなら、その先頭（「…/maven-repository/」）。</summary>
            public string Repository;

            public Source(string file, Stream stream)
            {
                File = file;
                Zip = new ZipArchive(stream, ZipArchiveMode.Read, false);
                foreach (ZipArchiveEntry e in Zip.Entries)
                {
                    string n = e.FullName.Replace('\\', '/');
                    if (n.EndsWith("/", StringComparison.Ordinal)) { continue; }
                    if (Files.ContainsKey(n)) { throw new InvalidDataException("ZIP に同じ名前のファイルが複数あります: " + n); }
                    Files.Add(n, e);
                    if (n.EndsWith("/" + JspModule, StringComparison.Ordinal) || n == JspModule)
                    {
                        string root = n.Substring(0, n.Length - JspModule.Length);
                        if (Server == null || root.Length < Server.Length) { Server = root; }
                    }
                    // Maven リポジトリ直下の数万件について、同じルートを再検索しない。
                    if (Server != null || (Repository != null && n.StartsWith(Repository, StringComparison.Ordinal))) { continue; }
                    Match m = Regex.Match(n, @"^(?<root>(?:.*/)?)(?:org/jboss|io/undertow|org/wildfly|jakarta)/(?:[^/]+/)*(?<a>[^/]+)/(?<v>[^/]+)/\k<a>-\k<v>[^/]*\.(?:jar|pom|zip|yaml)$");
                    if (m.Success && (Repository == null || m.Groups["root"].Length < Repository.Length)) { Repository = m.Groups["root"].Value; }
                }
                if (Server != null && !Files.ContainsKey(Server + "jboss-modules.jar")) { Server = null; }
                if (Server != null) { Repository = null; }
            }

            public void Dispose() { Zip.Dispose(); }

            /// <summary>中身の説明。種類が違ったときの案内に使う。</summary>
            public string Describe()
            {
                if (Server != null) { return "EAP 本体（jboss-modules.jar と modules があります）"; }
                if (Repository != null) { return "Maven リポジトリ"; }
                List<string> top = new List<string>();
                foreach (string n in Files.Keys)
                {
                    string[] p = n.Split('/');
                    string t = p.Length > 2 ? p[0] + "/" + p[1] : n;
                    if (!top.Contains(t)) { top.Add(t); }
                    if (top.Count == 3) { break; }
                }
                return "EAP 本体でも Maven リポジトリでもありません（先頭のファイル: " + string.Join("、", top.ToArray()) + "）";
            }
        }

        /// <summary>
        /// main は測定する版の zip（順不同）。fallback は、JAR が足りないときに使うもう一方の版の zip（無ければ null）。
        /// 読めない、足りない、種類が違うときは Errors に理由を入れて返す。
        /// </summary>
        public static EapZip Prepare(IEnumerable<string> main, string fallback, string workRoot)
        {
            EapZip z = new EapZip();
            List<Source> open = new List<Source>();
            try
            {
                foreach (string f in main) { z.Open(f, open); }
                if (z.Errors.Count > 0) { return z; }
                Source server = open.Find(delegate(Source s) { return s.Server != null; });
                Source repository = open.Find(delegate(Source s) { return s.Repository != null; });
                if (open.FindAll(delegate(Source s) { return s.Server != null || s.Repository != null; }).Count > 1)
                {
                    z.Errors.Add("同じ版の欄に本体または Maven リポジトリの ZIP が複数あります。版ごとに 1 つだけ指定してください。");
                    return z;
                }
                if (server == null && repository == null)
                {
                    foreach (Source s in open) { z.Errors.Add(s.Name + " は " + s.Describe()); }
                    return z;
                }
                Source spare = null;
                if (repository != null && !string.IsNullOrEmpty(fallback) && File.Exists(fallback))
                {
                    // 旧版の読み取りエラーは旧版の欄で報告する。新版の単独測定を妨げない。
                    List<Source> extra = new List<Source>();
                    EapZip optional = new EapZip();
                    optional.Open(fallback, extra);
                    z.Warnings.AddRange(optional.Errors);
                    if (extra.Count > 0)
                    {
                        if (extra[0].Server != null) { spare = extra[0]; open.Add(spare); }
                        else { extra[0].Dispose(); }
                    }
                }
                // 渡す順番が違っても、同じ zip の組なら同じ名前にする
                List<string> hashes = new List<string>();
                foreach (Source s in open) { if (server == null || s == server) { hashes.Add(Hash(s.File)); } }
                hashes.Sort(StringComparer.Ordinal);
                string key = Format + "\n" + string.Join("\n", hashes.ToArray());
                string parent = Path.Combine(workRoot, "eap");
                z.Home = Path.Combine(parent, Archive.BytesSha256(Encoding.UTF8.GetBytes(key)).Substring(0, 12));
                if (z.Load()) { return z; }

                foreach (Source s in open)
                {
                    if (server == null || s == server) { z.Evidence.Add(s.Name + "（" + (s == spare ? "EAP 本体。ほかの ZIP にないものを補うために使用" : s.Server != null ? "EAP 本体" : s.Repository != null ? "Maven リポジトリ" : "その他") + "、SHA-256 " + Hash(s.File) + "）"); }
                }
                string temp = Path.Combine(parent, "t" + Guid.NewGuid().ToString("N").Substring(0, 8));
                try
                {
                    Directory.CreateDirectory(temp);
                    if (server != null) { z.CopyServer(server, temp); }
                    else { new Assembly(z, repository, open.FindAll(delegate(Source s) { return s != repository && s != spare; }), spare, temp).Run(); }
                    if (z.Errors.Count > 0) { return z; }
                    z.Save(temp);
                    z.Place(temp);
                }
                finally { Remove(temp); }
                return z;
            }
            catch (InvalidDataException e) { z.Errors.Add("ZIP の中身を読み出せません（壊れているか、ダウンロードが途中で切れています）: " + e.Message); return z; }
            catch (PathTooLongException) { z.Errors.Add("展開先のパスが長すぎます: " + workRoot + "。「作業フォルダー」に短いパスを指定してください"); return z; }
            catch (UnauthorizedAccessException e) { z.Errors.Add("ZIP を展開できません: " + e.Message); return z; }
            catch (IOException e) { z.Errors.Add("ZIP を展開できません: " + e.Message); return z; }
            finally { foreach (Source s in open) { s.Dispose(); } }
        }

        /// <summary>
        /// 組み立てたフォルダーの製品メタデータと必須モジュールを検査する。組み立てられなかったときは、その理由だけを持たせて返す。
        /// 版は、分かればチャンネルのマニフェストで決める（モジュールの JAR には、更新で変わらないものがあるため）。
        /// </summary>
        public EapInfo Inspect(string expected, string label)
        {
            EapInfo i;
            if (Errors.Count > 0) { i = new EapInfo(); i.Home = label; i.Errors.AddRange(Errors); }
            else
            {
                i = EapInfo.Inspect(Home, null);
                if (Version != null)
                {
                    if (i.Version != null && i.Version != Version) { i.Evidence.Add("版は、製品モジュールの記録（" + i.Version + "）ではなく、チャンネルのマニフェスト（" + Version + "）で決めました"); }
                    if (i.Version == null) { i.Warnings.RemoveAll(delegate(string w) { return w.StartsWith("製品版を判定できません", StringComparison.Ordinal); }); }
                    i.Version = Version;
                }
                if (i.Version != null && !EapInfo.SameUpdate(i.Version, expected)) { i.Warnings.Add("選択欄は " + expected + " ですが、検出した版は " + i.Version + " です"); }
            }
            i.Expected = expected;
            i.Evidence.InsertRange(0, Evidence);
            i.Warnings.AddRange(Warnings);
            return i;
        }

        private void Open(string file, List<Source> into)
        {
            string name = Path.GetFileName(file);
            if (!File.Exists(file)) { Errors.Add("ZIP が見つかりません: " + file); return; }
            FileStream f = null;
            try
            {
                f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 65536);
                into.Add(new Source(file, f));
                f = null;
            }
            catch (InvalidDataException e) { Errors.Add(name + " を ZIP として読み取れません（形式が不正か、ダウンロードが途中で切れている可能性があります）。" + e.Message); }
            catch (IOException e) { Errors.Add(name + " を開けません: " + e.Message); }
            catch (UnauthorizedAccessException e) { Errors.Add(name + " を開けません: " + e.Message); }
            finally { if (f != null) { f.Dispose(); } }
        }

        /// <summary>ファイルの SHA-256。大きいので、同じファイル（場所・大きさ・更新時刻）なら 2 回目は計算しない。</summary>
        private static string Hash(string file)
        {
            FileInfo i = new FileInfo(file);
            string key = i.FullName + "|" + i.Length + "|" + i.LastWriteTimeUtc.Ticks;
            lock (Hashes)
            {
                string h;
                if (!Hashes.TryGetValue(key, out h)) { h = Archive.FileSha256(file); Hashes[key] = h; }
                return h;
            }
        }

        // ---- 作ったものの保存と再利用 ----

        private bool Load()
        {
            string file = Path.Combine(Home, Marker);
            if (!File.Exists(file)) { return false; }
            foreach (string l in File.ReadAllLines(file, Encoding.UTF8))
            {
                string[] p = l.Split(new char[] { '\t' }, 2);
                if (p.Length < 2) { continue; }
                if (p[0] == "version") { Version = p[1]; }
                else if (p[0] == "evidence") { Evidence.Add(p[1]); }
                else if (p[0] == "warning") { Warnings.Add(p[1]); }
            }
            Evidence.Add("前に展開したものを使いました: " + Home);
            return true;
        }

        private void Save(string dir)
        {
            StringBuilder b = new StringBuilder();
            if (Version != null) { b.Append("version\t").Append(Version).Append("\r\n"); }
            foreach (string e in Evidence) { b.Append("evidence\t").Append(e).Append("\r\n"); }
            foreach (string w in Warnings) { b.Append("warning\t").Append(w).Append("\r\n"); }
            File.WriteAllText(Path.Combine(dir, Marker), b.ToString(), new UTF8Encoding(false));
        }

        private void Place(string temp)
        {
            for (int i = 0; ; i++)
            {
                try { Directory.Move(temp, Home); return; }
                catch (IOException)
                {
                    // 同時に動いた別の実行が先に作っていれば、それを使う。ウイルス対策ソフトが触っているだけなら、少し待つ
                    if (File.Exists(Path.Combine(Home, Marker))) { return; }
                    if (i == 20) { throw; }
                    Thread.Sleep(500);
                }
            }
        }

        private static void Remove(string dir)
        {
            try { if (Directory.Exists(dir)) { Directory.Delete(dir, true); } }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();

        private static string Target(string dir, string relative)
        {
            foreach (string p in relative.Split('/'))
            {
                if (p.Length == 0 || p.EndsWith(".", StringComparison.Ordinal) || p.EndsWith(" ", StringComparison.Ordinal) || p.IndexOfAny(InvalidNameChars) >= 0)
                {
                    throw new InvalidDataException("ZIP 内に展開できないファイル名があります: " + relative);
                }
            }
            return Path.Combine(dir, relative.Replace('/', Path.DirectorySeparatorChar));
        }

        private static void Extract(ZipArchiveEntry e, string file)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            long size;
            using (Stream i = e.Open())
            using (FileStream o = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 65536)) { i.CopyTo(o, 65536); size = o.Length; }
            if (size != e.Length) { throw new InvalidDataException(e.FullName + " の大きさが、ZIP の記録と違います"); }
        }

        private static string Text(ZipArchiveEntry e)
        {
            using (StreamReader r = new StreamReader(e.Open(), Encoding.UTF8)) { return r.ReadToEnd(); }
        }

        private void CopyServer(Source s, string dir)
        {
            int count = 0;
            foreach (KeyValuePair<string, ZipArchiveEntry> f in s.Files)
            {
                if (!f.Key.StartsWith(s.Server, StringComparison.Ordinal)) { continue; }
                string n = f.Key.Substring(s.Server.Length);
                if (n != "jboss-modules.jar" && n != "version.txt" && !n.StartsWith("modules/", StringComparison.Ordinal) && !n.StartsWith(".installation/", StringComparison.Ordinal)) { continue; }
                Extract(f.Value, Target(dir, n));
                count++;
            }
            Evidence.Add("取り出したファイル: " + count + " 個（jboss-modules.jar、version.txt、modules、.installation）");
        }

        // ---- Maven リポジトリからの組立て ----

        private sealed class Assembly
        {
            private readonly EapZip z;
            private readonly Source repository;
            private readonly List<Source> others;
            private readonly Source spare;
            private readonly string dir;
            /// <summary>「groupId:artifactId」→ 版。チャンネルのマニフェストに書かれたもの。</summary>
            private readonly Dictionary<string, string> channel = new Dictionary<string, string>(StringComparer.Ordinal);
            /// <summary>「groupId:artifactId[::classifier]」→ 版。機能パックに書かれたもの。</summary>
            private readonly Dictionary<string, string> packed = new Dictionary<string, string>(StringComparer.Ordinal);
            private readonly HashSet<string> done = new HashSet<string>(StringComparer.Ordinal);
            private readonly List<string> missing = new List<string>();
            private readonly List<string> supplied = new List<string>();
            private readonly List<string> changed = new List<string>();
            /// <summary>ほかの zip にある JAR。ファイル名で探す。</summary>
            private Dictionary<string, KeyValuePair<Source, ZipArchiveEntry>> byName;
            private Dictionary<string, List<string>> versionsByFolder;
            private int modules;
            private int jars;

            public Assembly(EapZip z, Source repository, List<Source> others, Source spare, string dir)
            {
                this.z = z;
                this.repository = repository;
                this.others = others;
                this.spare = spare;
                this.dir = dir;
            }

            public void Run()
            {
                ReadChannel();
                foreach (Source o in others)
                {
                    Match m = Regex.Match(o.Name, @"(\d+\.\d+\.\d+)");
                    if (m.Success && z.Version != null && !EapInfo.SameUpdate(z.Version, m.Groups[1].Value)) { z.Warnings.Add(o.Name + " の版が、" + repository.Name + " の版（" + z.Version + "）と違います"); }
                }
                List<Source> opened = new List<Source>();
                try
                {
                    List<Source> packs = OpenPacks(opened);
                    if (packs.Count > 0) { foreach (Source p in packs) { FromPack(p); } }
                    else if (spare != null && channel.Count > 0) { FromServer(); }
                    else
                    {
                        z.Errors.Add(repository.Name + " に、モジュールの定義（Galleon 機能パック）が" + (channel.Count == 0 ? "も、版の一覧（チャンネルのマニフェスト）も" : "") + "見つかりません。"
                            + (channel.Count == 0 ? "8.1.9 の Maven リポジトリの ZIP か確認してください" : "8.1.0 の本体の ZIP も指定すると、そのモジュール定義に 8.1.9 の JAR を当てはめて測定できます"));
                        return;
                    }
                }
                finally { foreach (Source p in opened) { p.Dispose(); } }

                string bootVersion;
                string boot = Path.Combine(dir, "jboss-modules.jar");
                if (!CopyJar("org.jboss.modules", "jboss-modules", "", boot, out bootVersion) && spare != null)
                {
                    Extract(spare.Files[spare.Server + "jboss-modules.jar"], boot);
                    supplied.Add("jboss-modules.jar");
                }
                if (!File.Exists(boot)) { z.Errors.Add("ZIP の中に jboss-modules の JAR がありません"); }
                foreach (string r in Required)
                {
                    string m = "modules/system/layers/base/" + r + "/main";
                    if (!done.Contains(m + "/module.xml")) { z.Errors.Add("JSP のコンパイルに必要なモジュールが ZIP の中にありません: " + r.Replace('/', '.')); }
                    foreach (string x in missing) { if (x.StartsWith(m + "\t", StringComparison.Ordinal)) { z.Errors.Add("JSP のコンパイルに必要な JAR が ZIP の中にありません: " + x.Split('\t')[1]); } }
                }
                z.Evidence.Add("組み立てた構成: モジュール " + modules + " 個、JAR " + jars + " 個");
                if (supplied.Count > 0) { z.Warnings.Add("Maven リポジトリにない JAR を、ほかの ZIP から補いました: " + supplied.Count + " 個（" + Some(supplied) + "）"); }
                if (changed.Count > 0) { z.Warnings.Add("マニフェストに書かれた版の JAR がないため、リポジトリにある別の版を使いました: " + changed.Count + " 個（" + Some(changed) + "）"); }
                List<string> rest = missing.ConvertAll(delegate(string x) { return x.Split('\t')[1]; });
                if (rest.Count > 0 && z.Errors.Count == 0) { z.Warnings.Add("ZIP の中に見つからず、モジュールから外した JAR: " + rest.Count + " 個（" + Some(rest) + "）。JSP のコンパイルに必要な JAR はそろっています"); }
            }

            private static string Some(List<string> list)
            {
                return string.Join("、", list.GetRange(0, Math.Min(3, list.Count)).ToArray()) + (list.Count > 3 ? " など" : "");
            }

            /// <summary>「…-manifest.yaml」のうち EAP のチャンネルのものを選び、版の一覧を読む。</summary>
            private void ReadChannel()
            {
                string best = null;
                Version top = null;
                Match at = null;
                foreach (string n in repository.Files.Keys)
                {
                    if (!n.EndsWith("-manifest.yaml", StringComparison.Ordinal)) { continue; }
                    Match m = Regex.Match(n, @"/eap-(?<line>\d+\.\d+)/(?<v>(?<n>\d+(?:\.\d+){1,3})[^/]*)/eap-[^/]*-manifest\.yaml$");
                    if (!m.Success) { continue; }
                    Match r = Regex.Match(m.Groups["v"].Value, @"redhat-0*(\d+)$");
                    string[] p = m.Groups["n"].Value.Split('.');
                    Version v;
                    if (!System.Version.TryParse(p[0] + "." + p[1] + "." + (p.Length > 2 ? p[2] : "0") + "." + (r.Success ? r.Groups[1].Value : "0"), out v))
                    {
                        throw new InvalidDataException("チャンネルのマニフェストの版番号が不正です: " + m.Groups["v"].Value);
                    }
                    if (top == null || v > top) { top = v; best = n; at = m; }
                }
                if (best == null) { z.Warnings.Add(repository.Name + " に EAP のチャンネルのマニフェストが見つかりません。版は機能パックの記録から決めました"); return; }
                foreach (Match m in Regex.Matches(Text(repository.Files[best]), "groupId:\\s*[\"']?([^\"'\\s]+)[\"']?\\s+artifactId:\\s*[\"']?([^\"'\\s]+)[\"']?\\s+version:\\s*[\"']?([^\"'\\s]+)[\"']?"))
                {
                    channel[m.Groups[1].Value + ":" + m.Groups[2].Value] = m.Groups[3].Value;
                }
                // チャンネルの版「1.9.0.GA-redhat-…」の 2 つ目の数が、EAP の更新番号になる
                z.Version = at.Groups["line"].Value + "." + top.Minor + (top.Build > 0 ? "." + top.Build : "");
                z.Evidence.Add("チャンネルのマニフェスト: " + Path.GetFileName(best) + "（EAP " + z.Version + "、" + channel.Count + " 件）");
                string file = Path.Combine(dir, ".installation", "manifest.yaml");
                Extract(repository.Files[best], file);
            }

            private List<Source> OpenPacks(List<Source> packs)
            {
                // 「groupId:artifactId」→ 版 → エントリ
                Dictionary<string, SortedDictionary<string, string>> found = new Dictionary<string, SortedDictionary<string, string>>(StringComparer.Ordinal);
                foreach (string n in repository.Files.Keys)
                {
                    if (!n.StartsWith(repository.Repository, StringComparison.Ordinal) || !n.EndsWith(".zip", StringComparison.Ordinal)
                        || (n.IndexOf("galleon-pack", StringComparison.Ordinal) < 0 && n.IndexOf("feature-pack", StringComparison.Ordinal) < 0)) { continue; }
                    string[] p = n.Substring(repository.Repository.Length).Split('/');
                    if (p.Length < 4 || p[p.Length - 1] != p[p.Length - 3] + "-" + p[p.Length - 2] + ".zip") { continue; }
                    string ga = string.Join(".", p, 0, p.Length - 3) + ":" + p[p.Length - 3];
                    if (!found.ContainsKey(ga)) { found[ga] = new SortedDictionary<string, string>(StringComparer.Ordinal); }
                    found[ga][p[p.Length - 2]] = n;
                }
                Dictionary<Source, string> text = new Dictionary<Source, string>();
                Dictionary<Source, string> name = new Dictionary<Source, string>();
                foreach (KeyValuePair<string, SortedDictionary<string, string>> f in found)
                {
                    string wanted;
                    string entry = null;
                    if (channel.TryGetValue(f.Key, out wanted)) { f.Value.TryGetValue(wanted, out entry); }
                    if (entry == null) { foreach (string v in f.Value.Values) { entry = v; } }
                    string file = Path.Combine(dir, "pack" + packs.Count + ".zip");
                    Extract(repository.Files[entry], file);
                    FileStream stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.DeleteOnClose);
                    Source s;
                    try { s = new Source(file, stream); }
                    catch { stream.Dispose(); throw; }
                    if (!s.Files.ContainsKey("feature-pack.xml")) { s.Dispose(); continue; }
                    packs.Add(s);
                    text[s] = Text(s.Files["feature-pack.xml"]);
                    name[s] = f.Key;
                    z.Evidence.Add("機能パック: " + Path.GetFileName(entry));
                    ZipArchiveEntry versions;
                    if (!s.Files.TryGetValue("resources/wildfly/artifact-versions.properties", out versions)) { continue; }
                    foreach (string l in Text(versions).Split('\n'))
                    {
                        // 「g:a[::classifier]=g:a:版:classifier:拡張子」
                        Match m = Regex.Match(l.Trim(), @"^([^=#]+)=[^:]+:[^:]+:([^:]+)");
                        if (m.Success && !packed.ContainsKey(m.Groups[1].Value)) { packed[m.Groups[1].Value] = m.Groups[2].Value; }
                    }
                }
                // ほかの機能パックの土台になっているものは後にする。同じファイルがあれば、上に載るほうを使う
                List<Source> order = new List<Source>();
                foreach (bool used in new bool[] { false, true })
                {
                    foreach (Source s in packs)
                    {
                        bool u = false;
                        foreach (Source o in packs) { u |= o != s && text[o].IndexOf(name[s], StringComparison.Ordinal) >= 0; }
                        if (u == used) { order.Add(s); }
                    }
                }
                return order;
            }

            private void FromPack(Source pack)
            {
                foreach (KeyValuePair<string, ZipArchiveEntry> f in pack.Files)
                {
                    Match m = Regex.Match(f.Key, @"^packages/[^/]+/(?:pm/wildfly/module|content)/(modules/.+)$");
                    if (!m.Success || !done.Add(m.Groups[1].Value)) { continue; }
                    string relative = m.Groups[1].Value;
                    if (!relative.EndsWith("/module.xml", StringComparison.Ordinal)) { Extract(f.Value, Target(dir, relative)); continue; }
                    Module(relative, Text(f.Value), delegate(string folder, string name)
                    {
                        Match a = Regex.Match(name, @"^\$\{([^:}?]+):([^:}?]+)(?::([^:}?]*))?(?::([^:}?]*))?(?:\?[^}]*)?\}$");
                        if (!a.Success) { return null; }
                        string version;
                        string classifier = a.Groups[4].Value;
                        string part = Path.Combine(folder, "part.jar");
                        if (!CopyJar(a.Groups[1].Value, a.Groups[2].Value, classifier, part, out version)) { return ""; }
                        return a.Groups[2].Value + "-" + version + (classifier.Length > 0 ? "-" + classifier : "") + ".jar";
                    });
                }
            }

            /// <summary>機能パックが無いとき。8.1.0 のモジュール定義を使い、JAR をマニフェストの版に差し替える。</summary>
            private void FromServer()
            {
                z.Warnings.Add(repository.Name + " に機能パックがないため、" + spare.Name + " のモジュール定義に、マニフェストの版の JAR を当てはめました");
                // artifactId → 「groupId:artifactId」。JAR のファイル名「artifactId-版.jar」から、マニフェストの行を見つける
                Dictionary<string, string> known = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (string ga in channel.Keys) { known[ga.Substring(ga.IndexOf(':') + 1)] = ga; }
                List<string> kept = new List<string>();
                string root = spare.Server + "modules/";
                foreach (KeyValuePair<string, ZipArchiveEntry> f in spare.Files)
                {
                    if (!f.Key.StartsWith(root, StringComparison.Ordinal) || f.Key.EndsWith(".jar", StringComparison.Ordinal)) { continue; }
                    string relative = f.Key.Substring(spare.Server.Length);
                    done.Add(relative);
                    if (!relative.EndsWith("/module.xml", StringComparison.Ordinal)) { Extract(f.Value, Target(dir, relative)); continue; }
                    string source = f.Key.Substring(0, f.Key.Length - "module.xml".Length);
                    Module(relative, Text(f.Value), delegate(string folder, string name)
                    {
                        ZipArchiveEntry jar;
                        if (!name.EndsWith(".jar", StringComparison.Ordinal) || !spare.Files.TryGetValue(source + name, out jar)) { return null; }
                        string part = Path.Combine(folder, "part.jar");
                        string ga = null;
                        // 「a-b-1.0-linux」なら、数字で始まる版の手前まで（a-b）を artifactId とみなす
                        for (Match m = Regex.Match(name, @"-(?=\d)"); m.Success && ga == null; m = m.NextMatch()) { known.TryGetValue(name.Substring(0, m.Index), out ga); }
                        if (ga != null)
                        {
                            string[] p = ga.Split(':');
                            string version = channel[ga];
                            Match c = Regex.Match(name, @"-(linux-[\w]+|osx-[\w]+|windows-[\w]+|jakarta|jakartaee\d+|resources)\.jar$");
                            string classifier = c.Success ? c.Groups[1].Value : "";
                            string suffix = (classifier.Length > 0 ? "-" + classifier : "") + ".jar";
                            // 版の前方一致では 1.10 を 1.1 と取り違える。
                            if (name == p[1] + "-" + version + suffix) { Extract(jar, part); return name; }
                            if (CopyJar(p[0], p[1], classifier, part, out version)) { return p[1] + "-" + version + suffix; }
                            foreach (string r in Required)
                            {
                                string module = "modules/system/layers/base/" + r + "/main";
                                if (relative == module + "/module.xml") { missing.Add(module + "\t" + p[1] + "-" + channel[ga] + suffix); }
                            }
                        }
                        kept.Add(name);
                        Extract(jar, part);
                        return name;
                    });
                }
                if (kept.Count > 0) { z.Warnings.Add(spare.Name + " の JAR をそのまま使ったもの: " + kept.Count + " 個（" + Some(kept) + "）"); }
            }

            /// <summary>
            /// module.xml の JAR の指定をファイル名に直して書き出す。
            /// place は JAR を part.jar として置き、使うファイル名を返す。JAR でなければ null、見つからなければ空文字列を返す。
            /// </summary>
            private void Module(string relative, string xml, Func<string, string, string> place)
            {
                string folder = Path.GetDirectoryName(Target(dir, relative));
                Directory.CreateDirectory(folder);
                string owner = relative.Substring(0, relative.Length - "/module.xml".Length);
                // コメントの中の指定は使われていない。残すと、置き換えたときに XML が壊れる
                xml = Regex.Replace(xml, "<!--.*?-->", "", RegexOptions.Singleline);
                string text = Regex.Replace(xml, @"<(artifact\s+name|resource-root\s+path)=(""[^""]*""|'[^']*')([^>]*?)(/?)>", delegate(Match m)
                {
                    string value = m.Groups[2].Value.Substring(1, m.Groups[2].Value.Length - 2);
                    string name = place(folder, value);
                    if (name == null) { return m.Value; }
                    if (name.Length == 0)
                    {
                        missing.Add(owner + "\t" + value.Trim('$', '{', '}'));
                        return "<!-- " + value.Replace("--", "- -") + " は ZIP の中にない -->" + (m.Groups[4].Length == 0 ? "<resource-root path=\"none\">" : "");
                    }
                    // ファイル名にはモジュール定義とマニフェストの値が含まれる。
                    if (name.IndexOf('/') >= 0) { throw new InvalidDataException("JAR 名にフォルダーを指定できません: " + name); }
                    string target = Target(folder, name);
                    if (File.Exists(target)) { File.Delete(target); }
                    File.Move(Path.Combine(folder, "part.jar"), target);
                    jars++;
                    return "<resource-root path=\"" + name + "\"" + m.Groups[3].Value + m.Groups[4].Value + ">";
                });
                text = text.Replace("</artifact>", "</resource-root>");
                // 残った「${g:a}」は版の表示（module の version 属性など）
                text = Regex.Replace(text, @"\$\{([^:}?]+:[^:}?]+)[^}]*\}", delegate(Match m) { return Find(m.Groups[1].Value, "") ?? "unknown"; });
                File.WriteAllText(Target(dir, relative), text, new UTF8Encoding(false));
                modules++;
            }

            private string Find(string ga, string classifier)
            {
                string v;
                return channel.TryGetValue(ga, out v) || packed.TryGetValue(ga + (classifier.Length > 0 ? "::" + classifier : ""), out v) || packed.TryGetValue(ga, out v) ? v : null;
            }

            /// <summary>座標の JAR を file に置く。リポジトリ、ほかの zip の順に探す。</summary>
            private bool CopyJar(string group, string artifact, string classifier, string file, out string version)
            {
                string folder = repository.Repository + group.Replace('.', '/') + "/" + artifact + "/";
                string tail = (classifier.Length > 0 ? "-" + classifier : "") + ".jar";
                List<string> wanted = new List<string>();
                string v;
                if (channel.TryGetValue(group + ":" + artifact, out v)) { wanted.Add(v); }
                v = Find(group + ":" + artifact, classifier);
                if (v != null && !wanted.Contains(v)) { wanted.Add(v); }
                if (packed.TryGetValue(group + ":" + artifact + (classifier.Length > 0 ? "::" + classifier : ""), out v) && !wanted.Contains(v)) { wanted.Add(v); }
                ZipArchiveEntry e;
                foreach (string w in wanted)
                {
                    if (!repository.Files.TryGetValue(folder + w + "/" + artifact + "-" + w + tail, out e)) { continue; }
                    Extract(e, file);
                    if (w != wanted[0]) { changed.Add(artifact + " " + wanted[0] + " → " + w); }
                    version = w;
                    return true;
                }
                foreach (string w in wanted)
                {
                    KeyValuePair<Source, ZipArchiveEntry> other;
                    if (!Others().TryGetValue(artifact + "-" + w + tail, out other)) { continue; }
                    Extract(other.Value, file);
                    supplied.Add(artifact + "-" + w + tail);
                    version = w;
                    return true;
                }
                // 記録された版の JAR がどこにもなければ、リポジトリに 1 つだけある版を使う
                string only = OnlyVersion(folder, artifact, tail);
                if (only != null)
                {
                    Extract(repository.Files[folder + only + "/" + artifact + "-" + only + tail], file);
                    changed.Add(artifact + " " + (wanted.Count > 0 ? wanted[0] : "（記録なし）") + " → " + only);
                    version = only;
                    return true;
                }
                version = null;
                return false;
            }
            // 未解決の依存ごとに全エントリを走査せず、初回に JAR のあるフォルダー別に索引を作る。
            private string OnlyVersion(string folder, string artifact, string tail)
            {
                if (versionsByFolder == null)
                {
                    versionsByFolder = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                    foreach (string n in repository.Files.Keys)
                    {
                        if (!n.EndsWith(".jar", StringComparison.Ordinal)) { continue; }
                        int end = n.LastIndexOf('/');
                        if (end <= 0) { continue; }
                        int start = n.LastIndexOf('/', end - 1) + 1;
                        string parent = n.Substring(0, start);
                        List<string> entries;
                        if (!versionsByFolder.TryGetValue(parent, out entries)) { versionsByFolder.Add(parent, entries = new List<string>()); }
                        entries.Add(n.Substring(start));
                    }
                }
                List<string> candidates;
                if (!versionsByFolder.TryGetValue(folder, out candidates)) { return null; }
                string only = null;
                foreach (string entry in candidates)
                {
                    int slash = entry.IndexOf('/');
                    string v = entry.Substring(0, slash);
                    if (entry.Substring(slash + 1) != artifact + "-" + v + tail) { continue; }
                    if (only != null) { return null; }
                    only = v;
                }
                return only;
            }


            private Dictionary<string, KeyValuePair<Source, ZipArchiveEntry>> Others()
            {
                if (byName != null) { return byName; }
                byName = new Dictionary<string, KeyValuePair<Source, ZipArchiveEntry>>(StringComparer.Ordinal);
                List<Source> all = new List<Source>(others);
                if (spare != null) { all.Add(spare); }
                foreach (Source s in all)
                {
                    foreach (KeyValuePair<string, ZipArchiveEntry> f in s.Files)
                    {
                        string n = f.Key.Substring(f.Key.LastIndexOf('/') + 1);
                        if (n.EndsWith(".jar", StringComparison.Ordinal) && !byName.ContainsKey(n)) { byName[n] = new KeyValuePair<Source, ZipArchiveEntry>(s, f.Value); }
                    }
                }
                return byName;
            }
        }
    }

    // ============================================================================================
    // HelperBuilder: Java のヘルパーを、指定された JDK でコンパイルする
    // ============================================================================================

    /// <summary>
    /// 必要な Java プログラムを src\java のソースから、測定に使う JDK の javac で作る。
    /// できた JAR は、ソースと JDK と相手の JAR が同じなら次も使う。
    /// </summary>
    public static class HelperBuilder
    {
        private static readonly string[] Modules =
        {
            "io/undertow/core", "io/undertow/servlet", "io/undertow/jsp", "org/eclipse/jdt/ecj", "org/jboss/logging", "org/jboss/xnio",
            "jakarta/servlet/api", "jakarta/servlet/jsp/api", "jakarta/servlet/jstl/api", "jakarta/el/api", "jakarta/annotation/api"
        };

        /// <summary>憶測モードのプログラムを作り、JAR のパスを返す。</summary>
        public static string Estimator(string toolRoot, string workRoot, JavaInfo java)
        {
            return Path.Combine(Build(Path.Combine(toolRoot, "src", "java", "JspAuditEstimator.java"), new List<string>(), new string[] { "estimator" }, workRoot, java), "jspaudit-estimator.jar");
        }

        /// <summary>本物の Jastow と ECJ を呼び出すヘルパーを、その EAP の JAR に対して作り、JAR のあるフォルダーを返す。</summary>
        public static string Engine(string toolRoot, string workRoot, JavaInfo java, EapInfo eap)
        {
            List<string> path = new List<string>();
            path.Add(eap.BootJar);
            foreach (string m in Modules)
            {
                foreach (string r in eap.Roots())
                {
                    string main = Path.Combine(r, m.Replace('/', Path.DirectorySeparatorChar), "main");
                    if (!File.Exists(Path.Combine(main, "module.xml"))) { continue; }
                    path.AddRange(Directory.GetFiles(main, "*.jar"));
                    break;
                }
            }
            return Build(Path.Combine(toolRoot, "src", "java", "JspAuditHelper.java"), path, new string[] { "boot", "launch", "engine" }, workRoot, java);
        }

        private static string Build(string source, List<string> classPath, string[] parts, string workRoot, JavaInfo java)
        {
            byte[] text = File.ReadAllBytes(source);
            StringBuilder key = new StringBuilder(Archive.BytesSha256(text)).Append('\n').Append(java.Runtime);
            // 同名・同サイズでも内容が異なる JAR ではヘルパーを作り直す。
            foreach (string j in classPath) { key.Append('\n').Append(Path.GetFileName(j)).Append(' ').Append(Archive.FileSha256(j)); }
            string parent = Path.Combine(workRoot, "helper");
            string target = Path.Combine(parent, Archive.BytesSha256(Encoding.UTF8.GetBytes(key.ToString())).Substring(0, 12));
            if (File.Exists(Path.Combine(target, "ok"))) { return target; }

            string temp = Path.Combine(parent, "t" + Guid.NewGuid().ToString("N").Substring(0, 8));
            try
            {
                Directory.CreateDirectory(Path.Combine(temp, "classes"));
                File.WriteAllBytes(Path.Combine(temp, Path.GetFileName(source)), text);
                StringBuilder a = new StringBuilder("--release 17 -encoding UTF-8 -Xlint:none -nowarn -proc:none -g -d classes\n");
                if (classPath.Count > 0)
                {
                    a.Append("-cp \"").Append(string.Join(Path.PathSeparator.ToString(), classPath.ToArray()).Replace('\\', '/')).Append("\"\n");
                }
                a.Append(Path.GetFileName(source)).Append('\n');
                File.WriteAllText(Path.Combine(temp, "args.txt"), a.ToString(), new UTF8Encoding(false));
                Compile(java, temp);
                foreach (string p in parts) { Pack(Path.Combine(temp, "classes"), Path.Combine(temp, "jspaudit-" + p + ".jar"), p, parts.Length == 1); }
                Directory.Delete(Path.Combine(temp, "classes"), true);
                File.WriteAllText(Path.Combine(temp, "ok"), "");
                for (int i = 0; ; i++)
                {
                    try { Directory.Move(temp, target); return target; }
                    catch (IOException)
                    {
                        if (File.Exists(Path.Combine(target, "ok"))) { return target; }
                        if (i == 20) { throw; }
                        Thread.Sleep(500);
                    }
                }
            }
            finally
            {
                try { if (Directory.Exists(temp)) { Directory.Delete(temp, true); } }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static void Compile(JavaInfo java, string dir)
        {
            using (Process x = new Process())
            {
                x.StartInfo = JvmProcess.StartInfo(java.Exe, dir, "-XX:-UsePerfData -XX:TieredStopAtLevel=1 -Dfile.encoding=UTF-8 -Dstdout.encoding=UTF-8 -Dstderr.encoding=UTF-8 -Dsun.stderr.encoding=UTF-8 -m jdk.compiler/com.sun.tools.javac.Main @args.txt");
                StringBuilder b = new StringBuilder();
                x.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) { lock (b) { b.AppendLine(e.Data); } } };
                x.OutputDataReceived += delegate(object s, DataReceivedEventArgs e) { };
                x.Start();
                x.StandardInput.Close();
                x.BeginErrorReadLine();
                x.BeginOutputReadLine();
                if (!x.WaitForExit(180000)) { x.Kill(); throw new InvalidOperationException("javac が 180 秒以内に終わりません"); }
                x.WaitForExit();
                if (x.ExitCode == 0) { return; }
                string m = b.ToString();
                if (m.IndexOf("jdk.compiler", StringComparison.Ordinal) >= 0 && m.IndexOf("Module", StringComparison.OrdinalIgnoreCase) >= 0 && m.IndexOf(".java:", StringComparison.Ordinal) < 0)
                {
                    throw new InvalidOperationException("指定した Java には javac が入っていません（JRE）。JDK を指定してください: " + java.Home);
                }
                string[] lines = m.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                throw new InvalidOperationException("javac が失敗しました（終了コード " + x.ExitCode + "）: " + string.Join(" / ", lines, 0, Math.Min(3, lines.Length)));
            }
        }

        /// <summary>ソースは 1 つでも、別々のクラスローダーで読み込めるよう、JAR はクラス名で分ける。</summary>
        private static void Pack(string classes, string jar, string part, bool all)
        {
            using (FileStream f = new FileStream(jar, FileMode.Create, FileAccess.Write))
            using (ZipArchive z = new ZipArchive(f, ZipArchiveMode.Create))
            {
                foreach (string c in Directory.GetFiles(Path.Combine(classes, "jspaudit"), "*.class"))
                {
                    string top = Path.GetFileNameWithoutExtension(c).Split('$')[0];
                    if (!all && part != (top == "Main" ? "boot" : top == "ModuleLauncher" ? "launch" : "engine")) { continue; }
                    using (Stream o = z.CreateEntry("jspaudit/" + Path.GetFileName(c), CompressionLevel.Fastest).Open())
                    {
                        byte[] b = File.ReadAllBytes(c);
                        o.Write(b, 0, b.Length);
                    }
                }
            }
        }
    }

    // ============================================================================================
    // JvmProcess: Java の検査と、子プロセスの起動・監視
    // ============================================================================================

    /// <summary>
    /// このツールが起動したプロセスだけをまとめる Job Object。
    /// 中止時に子孫ごと終了でき、親の PowerShell が異常終了しても JVM が残らない。
    /// </summary>
    public sealed class ProcessJob : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct BasicLimit
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IoCounters
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ExtendedLimit
        {
            public BasicLimit Basic;
            public IoCounters Io;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref ExtendedLimit info, int length);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateJobObject(IntPtr job, uint exitCode);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        private const int ExtendedLimitInformation = 9;
        private const uint KillOnJobClose = 0x2000;
        private IntPtr handle;

        public ProcessJob()
        {
            handle = CreateJobObject(IntPtr.Zero, null);
            if (handle == IntPtr.Zero) { throw new Win32Exception(); }
            ExtendedLimit l = new ExtendedLimit();
            l.Basic.LimitFlags = KillOnJobClose;
            if (!SetInformationJobObject(handle, ExtendedLimitInformation, ref l, Marshal.SizeOf(typeof(ExtendedLimit)))) { throw new Win32Exception(); }
        }

        public bool Add(Process p) { return AssignProcessToJobObject(handle, p.Handle); }

        public void Kill() { if (handle != IntPtr.Zero) { TerminateJobObject(handle, 1); } }

        public void Dispose()
        {
            if (handle != IntPtr.Zero) { CloseHandle(handle); handle = IntPtr.Zero; }
        }
    }

    /// <summary>ヘルパー JVM を 1 回起動する。標準出力（イベント）と標準エラー（ログ）を並行して回収する。</summary>
    public sealed class JvmProcess
    {
        /// <summary>JVM の挙動を外から変える環境変数。親の値を引き継がない。</summary>
        public static readonly string[] ClearedVariables =
        {
            "CLASSPATH", "JAVA_TOOL_OPTIONS", "_JAVA_OPTIONS", "JDK_JAVA_OPTIONS", "JAVA_OPTS", "JAVA_MODULEPATH", "JBOSS_HOME", "JBOSS_MODULEPATH"
        };

        public string JavaExe;
        public string WorkDir;
        public string BootJar;
        public string JobFile;
        public string MainClass = "jspaudit.Main";
        /// <summary>
        /// 短時間で終わる見込みのとき true。JIT を軽い方（C1）だけにして、起動直後の CPU 消費を抑える。翻訳・コンパイルの結果は変わらない。
        /// 実測: 42 ページで CPU 20 秒 → 8 秒、経過 4.0 秒 → 3.4 秒。600 ページでは逆に経過が 1 割延びるので使わない。
        /// </summary>
        public bool ShortLived;
        /// <summary>
        /// ガベージコレクションに使うスレッドの数。0 なら JVM に任せる。
        /// 短い処理を何度も繰り返すので、応答時間より処理量を優先する ParallelGC を使う（実測: 憶測モード 420 件で、既定の G1 の 52 秒 → 40 秒）。
        /// </summary>
        public int GcThreads;
        public int HeapMb = 1024;
        public string LogPath;
        /// <summary>設定を変えた測定を 1 つの JVM で続けるとき、測定の ID ごとのログの場所。測定が切り替わると、書込み先も切り替える。</summary>
        public readonly Dictionary<string, string> TrialLogs = new Dictionary<string, string>(StringComparer.Ordinal);
        public Action<Dictionary<string, object>> OnEvent;
        /// <summary>定期的に呼ばれ、true を返すと JVM を終了させる。</summary>
        public Func<bool> ShouldStop;

        public int ExitCode;
        public bool Stopped;
        public string Command;
        private const string TrialMark = "@@trial ";
        private readonly object gate = new object();
        private readonly Dictionary<string, StreamWriter> logs = new Dictionary<string, StreamWriter>(StringComparer.OrdinalIgnoreCase);
        // 標準出力と標準エラーは別々に届くので、測定の切替わりもそれぞれで判断する
        private StreamWriter eventLog;
        private StreamWriter errorLog;
        private int pid;
        private volatile int lines;

        /// <summary>設定されていて、かつ起動時に取り除いた変数の名前（値は記録しない）。</summary>
        public static List<string> ClearedNow()
        {
            List<string> r = new List<string>();
            foreach (string v in ClearedVariables) { if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(v))) { r.Add(v); } }
            return r;
        }

        public static ProcessStartInfo StartInfo(string java, string workDir, string arguments)
        {
            ProcessStartInfo i = new ProcessStartInfo(java, arguments);
            i.WorkingDirectory = workDir;
            i.UseShellExecute = false;
            i.CreateNoWindow = true;
            i.RedirectStandardOutput = true;
            i.RedirectStandardError = true;
            i.RedirectStandardInput = true;
            i.StandardOutputEncoding = Encoding.ASCII;
            i.StandardErrorEncoding = new UTF8Encoding(false);
            foreach (string v in ClearedVariables) { i.EnvironmentVariables.Remove(v); }
            string tmp = Path.Combine(workDir, "tmp");
            Directory.CreateDirectory(tmp);
            i.EnvironmentVariables["TMP"] = tmp;
            i.EnvironmentVariables["TEMP"] = tmp;
            return i;
        }

        public void Run()
        {
            // 起動用 JAR は作業フォルダーへ写し、コマンドラインを ASCII の相対パスだけにする
            string boot = Path.Combine(WorkDir, "jspaudit-boot.jar");
            File.Copy(BootJar, boot, true);
            string args = "-Xmx" + HeapMb + "m" + (ShortLived ? " -XX:TieredStopAtLevel=1" : "")
                + (GcThreads > 0 ? " -XX:+UseParallelGC -XX:ParallelGCThreads=" + GcThreads : "") + " -XX:-UsePerfData -Djava.awt.headless=true -Dfile.encoding=UTF-8 -Dstderr.encoding=UTF-8 -Dsun.stderr.encoding=UTF-8"
                + " -cp jspaudit-boot.jar " + MainClass + " " + Path.GetFileName(JobFile);
            Command = "\"" + JavaExe + "\" " + args;
            try
            {
                using (ProcessJob job = new ProcessJob())
                using (Process p = new Process())
                {
                    p.StartInfo = StartInfo(JavaExe, WorkDir, args);
                    eventLog = errorLog = OpenLog(LogPath);
                    p.Start();
                    job.Add(p);
                    pid = p.Id;
                    lock (gate) { errorLog.WriteLine("==== JVM PID " + pid); }
                    p.StandardInput.Close();
                    Exception failure = null;
                    Thread outReader = new Thread(delegate()
                    {
                        try
                        {
                            string line;
                            while ((line = p.StandardOutput.ReadLine()) != null) { Handle(line); lines++; }
                        }
                        catch (Exception e) { failure = e; job.Kill(); }
                    });
                    Thread errReader = new Thread(delegate()
                    {
                        string line;
                        try
                        {
                            while ((line = p.StandardError.ReadLine()) != null)
                            {
                                lock (gate)
                                {
                                    if (line.StartsWith(TrialMark, StringComparison.Ordinal) && TrialLogs.ContainsKey(line.Substring(TrialMark.Length))) { errorLog = OpenLog(TrialLogs[line.Substring(TrialMark.Length)]); }
                                    else { errorLog.WriteLine(line); }
                                }
                            }
                        }
                        catch (IOException) { }
                        catch (ObjectDisposedException) { }
                    });
                    outReader.IsBackground = true;
                    errReader.IsBackground = true;
                    outReader.Start();
                    errReader.Start();
                    while (!p.WaitForExit(200))
                    {
                        if (ShouldStop != null && ShouldStop())
                        {
                            Stopped = true;
                            job.Kill();
                            p.WaitForExit(10000);
                            break;
                        }
                    }
                    p.WaitForExit();
                    // JVM が終わっても、受け取った結果の解析が残っていることがある。進んでいる間は待ち、途中の結果を捨てない
                    for (int seen = -1; !outReader.Join(15000) && seen != lines; ) { seen = lines; }
                    errReader.Join(5000);
                    ExitCode = p.ExitCode;
                    lock (gate) { errorLog.WriteLine("==== 終了コード " + ExitCode + (Stopped ? "（ツールが終了させました）" : "")); }
                    if (failure != null) { throw new InvalidOperationException("ヘルパーの出力を処理できません: " + failure.Message, failure); }
                }
            }
            finally { lock (gate) { foreach (StreamWriter w in logs.Values) { w.Dispose(); } } }
        }

        private StreamWriter OpenLog(string path)
        {
            lock (gate)
            {
                StreamWriter w;
                if (logs.TryGetValue(path, out w)) { return w; }
                w = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(false));
                w.AutoFlush = true;
                logs.Add(path, w);
                w.WriteLine("==== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + Command);
                if (pid != 0) { w.WriteLine("==== JVM PID " + pid + "（同じ版の別の設定に続けて測定）"); }
                return w;
            }
        }

        private void Handle(string line)
        {
            if (line.Length == 0) { return; }
            if (line[0] != '{')
            {
                lock (gate) { eventLog.WriteLine("[stdout] " + line); }
                return;
            }
            Dictionary<string, object> e = Json.Obj(Json.Parse(line));
            string ev = Json.Str(e, "ev");
            if (ev == "log") { lock (gate) { eventLog.WriteLine("[" + Json.Str(e, "level") + "] " + Json.Str(e, "msg")); } }
            else if (ev == "trial" && TrialLogs.ContainsKey(Json.Str(e, "id"))) { eventLog = OpenLog(TrialLogs[Json.Str(e, "id")]); }
            OnEvent(e);
        }

        /// <summary>job ファイルの値。区切りに使う文字だけを逆斜線で表す。</summary>
        public static string Escape(string s)
        {
            return s.Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\r", "\\r").Replace("\n", "\\n");
        }
    }

    /// <summary>JDK / JRE 1 個。</summary>
    public sealed class JavaInfo
    {
        public string Home;
        public string Exe;
        public string Version;
        public string Runtime;
        public string Vendor;
        public int Major;
        public string Source;
        public string Error;

        public bool Usable { get { return Error == null && Major >= 17; } }

        public string Describe()
        {
            if (Error != null) { return Home + "（" + Error + "）"; }
            return "Java " + Version + "（" + Vendor + "、" + Runtime + "） " + Home;
        }

        /// <summary>java.exe を実際に起動して版とベンダーを確かめる。</summary>
        public static JavaInfo Probe(string path, string source)
        {
            JavaInfo j = new JavaInfo();
            j.Source = source;
            string p = (path ?? "").Trim().Trim('"');
            if (p.EndsWith("java.exe", StringComparison.OrdinalIgnoreCase) && File.Exists(p)) { p = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(p))); }
            j.Home = p.TrimEnd('\\');
            j.Exe = p.Length == 0 ? "" : Path.Combine(j.Home, "bin", "java.exe");
            if (p.Length == 0) { j.Error = "未指定"; return j; }
            if (!File.Exists(j.Exe)) { j.Error = "bin\\java.exe がありません"; return j; }
            string dir = Path.Combine(Path.GetTempPath(), "jspaudit-java-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                using (Process x = new Process())
                {
                    x.StartInfo = JvmProcess.StartInfo(j.Exe, dir, "-XX:-UsePerfData -XshowSettings:properties -version");
                    StringBuilder b = new StringBuilder();
                    x.ErrorDataReceived += delegate(object s, DataReceivedEventArgs a) { if (a.Data != null) { lock (b) { b.AppendLine(a.Data); } } };
                    x.OutputDataReceived += delegate(object s, DataReceivedEventArgs a) { };
                    x.Start();
                    x.StandardInput.Close();
                    x.BeginErrorReadLine();
                    x.BeginOutputReadLine();
                    if (!x.WaitForExit(30000)) { x.Kill(); j.Error = "java -version が 30 秒以内に終わりません"; return j; }
                    x.WaitForExit();
                    foreach (string raw in b.ToString().Split('\n'))
                    {
                        string l = raw.Trim();
                        int eq = l.IndexOf(" = ", StringComparison.Ordinal);
                        if (eq < 0) { continue; }
                        string v = l.Substring(eq + 3).Trim();
                        switch (l.Substring(0, eq))
                        {
                            case "java.version": j.Version = v; break;
                            case "java.runtime.version": j.Runtime = v; break;
                            case "java.vendor": j.Vendor = v; break;
                            case "java.specification.version": int.TryParse(v, out j.Major); break;
                            default: break;
                        }
                    }
                    if (j.Version == null) { j.Error = "版を取得できません（終了コード " + x.ExitCode + "）"; }
                    else if (j.Major < 17) { j.Error = "Java " + j.Version + " は使えません（17 以上が必要です。推奨は 21 です）"; }
                }
            }
            catch (Win32Exception e) { j.Error = "起動できません: " + e.Message; }
            finally
            {
                try { Directory.Delete(dir, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return j;
        }
    }

    // ============================================================================================
    // LaneProbe: エンジンを読み込めるかの確認
    // ============================================================================================

    /// <summary>
    /// 解析の前に、測定方式ごとのエンジンを実際に読み込んで確かめる。
    /// JSP のコンパイルも WAR の読取りもしないため、WAR を信頼する前でも実行できる。
    /// </summary>
    public sealed class LaneProbe
    {
        public Lane Lane;
        public bool Ok;
        public string Error;
        public Dictionary<string, object> Engine;
        /// <summary>製品の JspDefinition から読んだ既定値。推定時は null。</summary>
        public Dictionary<string, string> Defaults;
        public string DefaultsSource;

        /// <summary>複数の方式を並行して確かめる。</summary>
        public static List<LaneProbe> RunAll(IEnumerable<Lane> lanes, string toolRoot, string workRoot)
        {
            List<LaneProbe> probes = new List<LaneProbe>();
            List<Thread> threads = new List<Thread>();
            foreach (Lane l in lanes)
            {
                LaneProbe p = new LaneProbe();
                p.Lane = l;
                probes.Add(p);
                Thread t = new Thread(delegate() { p.Run(toolRoot, workRoot); });
                t.IsBackground = true;
                threads.Add(t);
                t.Start();
            }
            foreach (Thread t in threads) { t.Join(); }
            return probes;
        }

        private void Run(string toolRoot, string workRoot)
        {
            string dir = Path.Combine(workRoot, "probe-" + Lane.Id + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            try
            {
                Directory.CreateDirectory(dir);
                string job = Path.Combine(dir, "probe.tsv");
                using (StreamWriter w = new StreamWriter(job, false, new UTF8Encoding(false)))
                {
                    w.NewLine = "\n";
                    LaneRunner.WriteCommon(w, Lane);
                    foreach (string d in LaneRunner.Dependencies(toolRoot, Lane, null)) { LaneRunner.Put(w, "dep", d); }
                    LaneRunner.Put(w, "probe", "true");
                }
                JvmProcess j = new JvmProcess();
                j.JavaExe = Lane.JavaExe;
                j.WorkDir = dir;
                LaneRunner.SetProgram(j, Lane);
                j.JobFile = job;
                j.HeapMb = 256;
                j.ShortLived = true;
                j.LogPath = Path.Combine(dir, "probe.log");
                DateTime start = DateTime.UtcNow;
                j.ShouldStop = delegate() { return (DateTime.UtcNow - start).TotalSeconds > 60; };
                j.OnEvent = delegate(Dictionary<string, object> e)
                {
                    string ev = Json.Str(e, "ev");
                    if (ev == "engine") { Engine = e; }
                    else if (ev == "defaults")
                    {
                        Defaults = new Dictionary<string, string>(StringComparer.Ordinal);
                        foreach (KeyValuePair<string, object> v in Json.Obj(Json.Get(e, "values"))) { Defaults[v.Key] = v.Value == null ? null : v.Value.ToString(); }
                        DefaultsSource = Json.Str(e, "jar");
                    }
                };
                j.Run();
                Ok = j.ExitCode == 0 && Engine != null && MainError() == null;
                if (!Ok) { Error = MainError() ?? (j.Stopped ? "60 秒以内に応答しません" : FirstError(j.LogPath, j.ExitCode)); }
            }
            catch (Exception e) { Error = e.GetType().Name + ": " + e.Message; }
            finally
            {
                try { if (Directory.Exists(dir)) { Directory.Delete(dir, true); } }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private string MainError()
        {
            if (Engine == null) { return null; }
            foreach (object o in Json.List(Engine, "classes"))
            {
                Dictionary<string, object> c = Json.Obj(o);
                string role = Json.Str(c, "role");
                if ((role == "translator" || role == "ecj" || role == "jsp-runtime") && Json.Str(c, "error") != null) { return role + " を読み込めません: " + Json.Str(c, "error"); }
            }
            return null;
        }

        private static string FirstError(string log, int code)
        {
            string text = "終了コード " + code;
            try
            {
                foreach (string l in File.ReadAllLines(log, Encoding.UTF8))
                {
                    if (l.StartsWith("====", StringComparison.Ordinal) || l.Length == 0 || l[0] == '\t') { continue; }
                    if (l.IndexOf("Exception", StringComparison.Ordinal) >= 0 || l.IndexOf("Error", StringComparison.Ordinal) >= 0) { return l + "（" + text + "）"; }
                }
            }
            catch (IOException) { }
            return text;
        }
    }

    /// <summary>
    /// 260 文字以上のパスにあるファイルを読む・消す。
    /// 生成物のパスには作業フォルダーとパッケージ名が加わり、クラス名の規則で「-」などの記号が 5 文字（_002d など）に伸びるので、長くなりやすい。
    /// Java は長いパスにもそのまま書けるが、Windows PowerShell 5.1 の .NET は開けないので、Win32 の \\?\ 付きのパスで扱う。
    /// </summary>
    internal static class LongPath
    {
        private const int Max = 260;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        private static string Extended(string path)
        {
            string p = path.Replace('/', '\\');
            return p.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + p.Substring(2) : @"\\?\" + p;
        }

        public static Stream Open(string path)
        {
            if (path.Length < Max) { return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); }
            SafeFileHandle h = CreateFile(Extended(path), 0x80000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero); // GENERIC_READ、読み書きを共有、OPEN_EXISTING
            if (h.IsInvalid) { throw new IOException(new Win32Exception(Marshal.GetLastWin32Error()).Message + ": " + path); }
            return new FileStream(h, FileAccess.Read);
        }

        public static byte[] ReadAllBytes(string path)
        {
            using (Stream s = Open(path))
            {
                MemoryStream m = new MemoryStream((int)s.Length);
                s.CopyTo(m);
                return m.ToArray();
            }
        }

        /// <summary>フォルダーを中身ごと消す。長いパスが含まれて .NET で消せないときは、cmd の rd に任せる。</summary>
        public static void Delete(string folder)
        {
            try { Directory.Delete(folder, true); }
            catch (PathTooLongException) { Remove(folder); }
            catch (DirectoryNotFoundException) { Remove(folder); } // 途中のファイルの長いパスを「見つからない」と報告することがある
        }

        private static void Remove(string folder)
        {
            if (!Directory.Exists(folder)) { return; }
            using (Process p = new Process())
            {
                p.StartInfo.FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe");
                // パスの中の % や & を cmd に解釈させないよう、環境変数で渡す
                p.StartInfo.Arguments = "/d /c rd /s /q \"%JSPAUDIT_FOLDER%\"";
                p.StartInfo.EnvironmentVariables["JSPAUDIT_FOLDER"] = Extended(folder);
                p.StartInfo.UseShellExecute = false;
                p.StartInfo.CreateNoWindow = true;
                p.Start();
                p.WaitForExit(60000);
            }
            if (Directory.Exists(folder)) { throw new IOException("パスの長いファイルを消しきれません: " + folder); }
        }
    }

    // ============================================================================================
    // LaneRunner: レーンごとの翻訳・コンパイルと、結果の取込み
    // ============================================================================================

    /// <summary>
    /// 1 本の測定を、専用の作業フォルダーで最後まで実行する。
    /// 基準の測定は版ごとに専用の JVM で行い、設定を変えた測定は、同じ版のものを 1 つの JVM で続けて行う（ExecuteTogether）。
    /// </summary>
    public sealed class LaneRunner
    {
        private readonly AuditRun run;
        private readonly Lane lane;
        private readonly string dir;
        private readonly HashSet<string> finished = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> suspects = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, DateTime> active = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private readonly object gate = new object();
        private List<string> queue;
        private int launches;
        private string timedOut;
        /// <summary>まとめて測定したとき、JVM がこの設定の処理を終えたか。</summary>
        private bool ended;

        public LaneRunner(AuditRun run, Lane lane)
        {
            this.run = run;
            this.lane = lane;
            dir = Path.Combine(run.WorkDir, "lane_" + lane.Id);
        }

        public void Execute()
        {
            Prepare();
            Continue();
            Close();
        }

        /// <summary>
        /// 同じ版の、設定を変えた測定をまとめて行う。JVM の起動と、動き始めの遅い時間が 1 回で済む。
        /// JVM が途中で止まったときは、止まった設定だけを専用の JVM で最後まで測り、残りの設定は新しい JVM でまとめて続ける。
        /// </summary>
        public static void ExecuteTogether(AuditRun run, List<Lane> lanes, Action<Lane> completed)
        {
            List<LaneRunner> rest = new List<LaneRunner>();
            foreach (Lane l in lanes)
            {
                LaneRunner r = new LaneRunner(run, l);
                r.Prepare();
                rest.Add(r);
            }
            while (rest.Count > 1 && !run.Cancelled)
            {
                JvmProcess jvm = LaunchTogether(run, rest, completed);
                rest.RemoveAll(delegate(LaneRunner r) { return r.ended; });
                if (rest.Count == 0 || run.Cancelled) { break; }
                LaneRunner stopped = rest[0];
                rest.RemoveAt(0);
                stopped.lane.Started = stopped.lane.Started ?? DateTime.Now;
                if (stopped.Settle(jvm, null, 0)) { stopped.Continue(); }
                stopped.Close();
                completed(stopped.lane);
            }
            foreach (LaneRunner r in rest)
            {
                if (!run.Cancelled) { run.Progress.Begin("翻訳・コンパイル: " + r.lane.Title); }
                r.lane.Started = r.lane.Started ?? DateTime.Now;
                r.Continue();
                r.Close();
                completed(r.lane);
            }
        }

        private void Prepare()
        {
            Directory.CreateDirectory(dir);
            lane.Started = lane.IsTrial ? lane.Started : DateTime.Now;
            lane.LogPath = Path.Combine(run.LogDir, "engine_" + lane.Id + ".log");
            lane.ScratchDir = Path.Combine(dir, "scratch");
            queue = new List<string>();
            foreach (SourceItem s in run.War.Items) { if (s.IsPage) { queue.Add(s.WebPath); } }
            queue.Sort(StringComparer.Ordinal);
            foreach (string q in queue) { lane.Units[q] = NewUnit(q, run.War.FindWeb(q), false); }
            lane.Status = "実行中";
        }

        /// <summary>まだ終わっていないページを、JVM を起動し直しながら最後まで処理する。</summary>
        private void Continue()
        {
            while (queue.Count > 0 && !run.Cancelled)
            {
                int before = finished.Count;
                // 異常終了の容疑がある JSP は 1 件ずつ隔離して実行し、巻き添えの JSP を失敗にしない
                List<string> batch = new List<string>();
                foreach (string q in queue) { if (suspects.Contains(q)) { batch.Add(q); break; } }
                bool solo = batch.Count == 1;
                if (!solo) { batch.AddRange(queue); }
                timedOut = null;
                if (!Settle(Launch(batch, solo ? 1 : run.Options.Threads), solo ? batch[0] : null, before)) { break; }
            }
        }

        /// <summary>
        /// JVM が終わった後の始末。終わらなかった理由を記録し、残りを決める。続けられないときは false。
        /// solo は 1 件だけで実行したページ。before は、この JVM を起動する前に終わっていた件数。
        /// </summary>
        private bool Settle(JvmProcess jvm, string solo, int before)
        {
            // ほかの設定に続けて測ったときは、前の設定の影響でも止まり得る。原因を決めつけず、専用の JVM で測り直す
            bool shared = jvm.TrialLogs.Count > 0;
            List<string> open;
            lock (gate) { open = new List<string>(active.Keys); active.Clear(); }
            if (run.Cancelled) { return false; }
            if (lane.Engine == null)
            {
                lane.Status = "失敗";
                lane.StatusReason = "エンジンを読み込めません（終了コード " + jvm.ExitCode + "）: " + LastError();
                foreach (string q in queue) { lane.Units[q].Detail = "エンジンを読み込めなかったため未測定"; }
                return false;
            }
            if (jvm.Stopped && timedOut != null && !finished.Contains(timedOut))
            {
                Abort(timedOut, "コンパイルが " + run.Options.UnitTimeoutSeconds + " 秒以内に終わらないため打ち切りました");
            }
            else if (!jvm.Stopped && jvm.ExitCode != 0)
            {
                string why = jvm.ExitCode == 5 ? "メモリ不足（OutOfMemoryError）で JVM を終了しました" : "JVM が異常終了しました（終了コード " + jvm.ExitCode + "）";
                lane.Warnings.Add(why + "。残りの JSP は、JVM を起動し直して続けました");
                if (solo != null) { Abort(solo, why); }
                else if (open.Count == 1 && !shared) { Abort(open[0], why); }
                else { foreach (string o in open) { suspects.Add(o); } }
            }
            queue.RemoveAll(delegate(string q) { return finished.Contains(q); });
            // 隔離実行が終わったページを残すと、後続の JVM が無応答でも再起動を繰り返す。
            suspects.RemoveWhere(delegate(string q) { return finished.Contains(q); });
            if (!shared && finished.Count == before && (solo != null || suspects.Count == 0))
            {
                lane.Status = "失敗";
                lane.StatusReason = "JVM が 1 件も処理せずに終了しました（終了コード " + jvm.ExitCode + "）: " + LastError();
                foreach (string q in queue) { lane.Units[q].Detail = "エンジンが応答しないため未測定"; }
                return false;
            }
            return true;
        }

        private void Close()
        {
            if (run.Cancelled)
            {
                lane.Status = "中止";
                lane.StatusReason = "利用者が中止しました。未処理は " + queue.FindAll(delegate(string q) { return !finished.Contains(q); }).Count + " 件です";
                foreach (string q in queue) { if (!finished.Contains(q)) { lane.Units[q].Detail = "中止のため未測定"; } }
            }
            else if (lane.Status == "実行中") { lane.Status = "完了"; }
            if (lane.Started.HasValue) { lane.Elapsed = DateTime.Now - lane.Started.Value; }
        }

        private string StageOf(Dictionary<string, object> options)
        {
            if (lane.Kind == Lane.Estimate) { return "javac が作った class を、ECJ の命令の並べ方に直した推定値"; }
            return Json.Bool(options, "smap") ? "SMAP を付けた後の最終的な .class" : "ECJ が出力したままの .class（SMAP なし）";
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
                return last ?? "ログに出力がありません";
            }
            catch (IOException e) { return e.Message; }
        }

        private JvmProcess Launch(List<string> units, int threads)
        {
            string scratch = NewScratch();
            string job = Path.Combine(dir, "job" + launches + ".tsv");
            using (StreamWriter w = NewJob(job))
            {
                WriteInput(w, units, threads);
                Put(w, "scratch", scratch);
                foreach (string i in JspSettings.InitParams(lane.Settings)) { Put(w, "init", i); }
            }
            JvmProcess j = NewProcess(job, units.Count);
            j.OnEvent = OnEvent;
            j.ShouldStop = ShouldStop;
            j.Run();
            return j;
        }

        /// <summary>1 つの JVM で、複数の設定を順に測定する。届いた結果は、いま測定している設定に振り分ける。</summary>
        private static JvmProcess LaunchTogether(AuditRun run, List<LaneRunner> trials, Action<Lane> completed)
        {
            LaneRunner first = trials[0];
            string job = Path.Combine(first.dir, "job-together.tsv");
            int units = 0;
            using (StreamWriter w = NewJob(job))
            {
                first.WriteInput(w, first.queue, run.Options.Threads);
                foreach (LaneRunner r in trials)
                {
                    Put(w, "trial", r.lane.Id + "\t" + r.NewScratch());
                    foreach (string i in JspSettings.InitParams(r.lane.Settings)) { Put(w, "trialInit", r.lane.Id + "\t" + i); }
                    units += r.queue.Count;
                }
            }
            JvmProcess j = first.NewProcess(job, units);
            foreach (LaneRunner r in trials) { j.TrialLogs[r.lane.Id] = r.lane.LogPath; }
            LaneRunner current = null;
            j.OnEvent = delegate(Dictionary<string, object> e)
            {
                switch (Json.Str(e, "ev"))
                {
                    case "engine": foreach (LaneRunner r in trials) { r.OnEvent(e); } break;
                    case "trial":
                        current = trials.Find(delegate(LaneRunner r) { return r.lane.Id == Json.Str(e, "id"); });
                        current.lane.Started = DateTime.Now;
                        run.Progress.Begin("翻訳・コンパイル: " + current.lane.Title);
                        break;
                    case "trial-end":
                        LaneRunner done = current;
                        current = null;
                        if (!done.queue.TrueForAll(delegate(string q) { return done.finished.Contains(q); })) { break; }
                        done.ended = true;
                        done.Close();
                        completed(done.lane);
                        break;
                    default: if (current != null) { current.OnEvent(e); } break;
                }
            };
            j.ShouldStop = delegate()
            {
                LaneRunner r = current;
                return r == null ? run.Cancelled : r.ShouldStop();
            };
            j.Run();
            return j;
        }

        private string NewScratch()
        {
            string scratch = Path.Combine(lane.ScratchDir, "r" + (++launches));
            Directory.CreateDirectory(scratch);
            return scratch;
        }

        private static StreamWriter NewJob(string path)
        {
            StreamWriter w = new StreamWriter(path, false, new UTF8Encoding(false));
            w.NewLine = "\n";
            return w;
        }

        /// <summary>設定によらない入力（WAR の中身、対象のページ、依存）。</summary>
        private void WriteInput(StreamWriter w, List<string> units, int threads)
        {
            WriteCommon(w, lane);
            Put(w, "inputRoot", run.War.InputRoot);
            Put(w, "resources", run.ResourceList);
            Put(w, "threads", threads.ToString(CultureInfo.InvariantCulture));
            foreach (string j in run.War.AppJars) { Put(w, "appJar", j); }
            foreach (string j in lane.ExtraJars) { Put(w, "appJar", j); Put(w, "extraJar", j); }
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

        private JvmProcess NewProcess(string job, int units)
        {
            JvmProcess j = new JvmProcess();
            j.JavaExe = lane.JavaExe;
            j.WorkDir = dir;
            SetProgram(j, lane);
            j.JobFile = job;
            j.HeapMb = run.Options.HeapMb;
            // 複数の JVM が同時に動くときは CPU が先に足りなくなるので、JIT を軽くする範囲を広げる（実測: 2 つ同時なら 720 ページでほぼ同じ時間になる）。
            // 憶測モードは 1 件あたりの処理が重く、早めに元が取れる（実測: 2 つ同時で 63 件なら 16 秒 → 9 秒、420 件なら 34 秒 → 40 秒）
            j.ShortLived = units <= (lane.Kind == Lane.Estimate ? 250 : run.Parallel > 1 ? 500 : 200);
            j.GcThreads = Math.Max(1, run.Options.Threads);
            j.LogPath = lane.LogPath;
            return j;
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

        /// <summary>起動する Java のプログラムを決める。憶測モードは、翻訳エンジンを使わない別のプログラムになる。</summary>
        public static void SetProgram(JvmProcess j, Lane lane)
        {
            bool estimate = lane.Kind == Lane.Estimate;
            j.BootJar = estimate ? lane.EstimatorJar : Path.Combine(lane.HelperDir, "jspaudit-boot.jar");
            if (estimate) { j.MainClass = "jspaudit.JspAuditEstimator"; }
        }

        public static void WriteCommon(TextWriter w, Lane lane)
        {
            if (lane.Kind == Lane.Estimate)
            {
                Put(w, "estimate", lane.EstimateAs);
                Put(w, "stubs", lane.EstimateDir);
                Put(w, "shared", lane.EstimateCache);
                return;
            }
            Put(w, "bootJar", lane.BootJar);
            Put(w, "launchJar", Path.Combine(lane.HelperDir, "jspaudit-launch.jar"));
            Put(w, "engineJar", Path.Combine(lane.HelperDir, "jspaudit-engine.jar"));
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
            List<string> absent = new List<string>();
            foreach (string u in Json.Strings(e, "unresolved"))
            {
                string[] p = u.Split('\t');
                bool user = false;
                foreach (string m in run.War.Web.UserModules) { user |= m.StartsWith(p[0] + "\t", StringComparison.Ordinal); }
                foreach (string m in lane.ExtraModules) { user |= m == p[0]; }
                foreach (string j in lane.ExtraJars) { user |= j == p[0]; }
                foreach (string j in run.War.AppJars) { user |= j == p[0]; }
                if (!user) { absent.Add(p[0]); continue; }
                Diagnostic d = Diag(null, "準備");
                d.Category = Classifier.Dependency;
                d.Message = "外部モジュールまたは JAR を読み込めません: " + p[0] + (p.Length > 1 ? "（" + p[1] + "）" : "");
                d.Advice = "「追加モジュール」にモジュールの場所を指定してください。";
                ReportProblem(d);
            }
            if (absent.Count > 0) { lane.Evidence.Add("この製品構成にないモジュール（" + absent.Count + " 個）: " + string.Join("、", absent.ToArray())); }
        }

        private void ReportProblem(Diagnostic d)
        {
            if (lane.IsTrial) { lane.Warnings.Add(d.Message); }
            else { lane.Problems.Add(d); }
        }

        private void WebProblems(Dictionary<string, object> e)
        {
            foreach (string key in new string[] { "problems", "notes" })
            {
                foreach (string p in Json.Strings(e, key))
                {
                    Diagnostic d = Diag(null, "TLD / web.xml の読み取り");
                    d.Category = Classifier.Tld;
                    d.Message = p;
                    d.Advice = "該当する TLD などの定義を確認してください。そのタグを使う JSP の結果にも影響します。";
                    ReportProblem(d);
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
            run.Progress.Finished(lane.Title, u);
        }

        private void Page(Dictionary<string, object> e)
        {
            string uri = Json.Str(e, "uri");
            lock (gate) { active.Remove(uri); }
            UnitResult u;
            if (!lane.Units.TryGetValue(uri, out u) || finished.Contains(uri)) { return; }
            Fill(u, e);
            finished.Add(uri);
            run.Progress.Finished(lane.Title, u);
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
                if (d.JspLine.HasValue) { d.LineBasis = lane.Kind == Lane.Estimate ? "推定時に JSP の構文から特定" : (Json.Str(x, "src") == "ecj" ? "Jastow が JSP の構文の行範囲から対応付け" : "Jastow の診断に記載"); }
                string type = Json.Str(x, "type");
                if (string.IsNullOrEmpty(d.Message) || d.Message == "null") { d.Message = type ?? "メッセージなし"; }
                Classifier.Apply(d, Json.Str(x, "src"), type);
                string given = Json.Str(x, "category");
                if (given != null) { d.Category = given; d.Advice = Classifier.Advice(given); }
                d.Message = Clean(d.Message);
                string cycle = run.War.CycleOf(u.Key);
                if (cycle != null && (type == "java.lang.StackOverflowError" || d.Id == "JBWEB004086"))
                {
                    d.Category = Classifier.Cycle;
                    d.Message += "\n静的 include が循環しています: " + cycle;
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
                u.Detail = u.FailedTag != null ? "参照しているタグ " + u.FailedTag + " のコンパイルが失敗しました" : (first == null ? Json.Str(e, "exception") : first.Category + ": " + OneLine(first.Message));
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

        /// <summary>診断に書かれたメソッド名から決めた区分。メソッド名が分からなければ null。</summary>
        internal static string AreaFromDiagnostic(Diagnostic d, bool tag)
        {
            if (d == null || string.IsNullOrEmpty(d.Method)) { return null; }
            string name = d.Method.Split('(')[0];
            // タグの本文は、内部クラスの invoke0、invoke1 などになる
            return Areas.Describe(name, Regex.IsMatch(name, @"\Ainvoke\d+\z"), tag);
        }

        /// <summary>失敗したページでは命令のバイト数が得られない。代わりに、生成 Java の行数の内訳を取込元ごとに数える。</summary>
        private void LineShare(UnitResult u)
        {
            if (u.SmapPath == null || u.JavaPath == null) { return; }
            Smap map;
            int total = 0;
            try
            {
                using (StreamReader r = new StreamReader(LongPath.Open(u.SmapPath), Encoding.UTF8)) { map = Smap.Parse(r.ReadToEnd()); }
                if (map == null) { return; }
                using (StreamReader r = new StreamReader(LongPath.Open(u.JavaPath))) { while (r.ReadLine() != null) { total++; } }
            }
            catch (IOException) { return; } // 内訳は参考情報。生成 Java が残らない失敗もある
            Dictionary<string, int> count = map.CountLines(total);
            foreach (IncludeRel r in u.Includes)
            {
                int n;
                if (r.Child != null && count.TryGetValue(r.Child, out n)) { r.Note = "生成 Java のうち、この取込元に対応するのは " + n.ToString("N0", CultureInfo.InvariantCulture) + " 行です（参考値）。"; }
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
                r.Basis = "翻訳エンジンが読み取った JSP の構文（" + lane.Title + "）";
                bool dynamic = r.Kind == IncludeRel.Dynamic || r.Kind == IncludeRel.Forward;
                if (dynamic && u.IsTag && r.Child != null) { r.Note = "タグファイル内の相対パスは、呼び出し元の場所で決まります"; }
                if (Json.Bool(x, "exists")) { r.Resolution = "解決済み"; }
                else if (r.Child == null && dynamic) { r.Resolution = "実行時に決まるため特定できません"; }
                else { r.Resolution = "解決不能（WAR 内に無い）"; }
                if (dynamic && r.Note == null) { r.Note = "実行時に呼び出します。親のメソッド長には含まれません"; }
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
                r.Basis = "翻訳エンジンが読み取った JSP の構文（" + lane.Title + "）";
                r.Note = "別のクラスとして測定しました（親のメソッド長には含まれません）";
                u.Includes.Add(r);
            }
        }

        private void Measure(UnitResult u, Dictionary<string, object> e)
        {
            string main = Json.Str(e, "classFile");
            // 1 つの翻訳対象の class は同じフォルダーに並ぶので、ファイル名で照合する
            HashSet<string> smap = new HashSet<string>(StringComparer.Ordinal);
            foreach (string s in Json.Strings(e, "smapClasses")) { smap.Add(Path.GetFileName(s)); }
            List<string> files = Json.Strings(e, "classes");
            string javaName = Path.GetFileName(u.JavaPath);
            foreach (string f in files)
            {
                bool isMain = string.Equals(Path.GetFileName(f), Path.GetFileName(main), StringComparison.Ordinal);
                ClassRecord c = ClassReader.Read(f, lane.Id, u.Key, lane.Stage);
                c.Basis = "翻訳エンジンが返した出力先とクラス名";
                if (c.Parsed)
                {
                    if (c.File.SourceFile == javaName) { c.Basis += "＋SourceFile 一致"; }
                    else { c.Basis = "対応不明: SourceFile が " + c.File.SourceFile + "（期待 " + javaName + "）"; c.ParseState = "対応不明"; }
                    if (c.File.SmapBytes > 0) { c.Basis += "＋SMAP"; }
                    else if (smap.Contains(Path.GetFileName(f))) { c.Basis += "（SMAP 属性なし）"; }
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
            try { bytes = LongPath.ReadAllBytes(file); }
            catch (IOException e)
            {
                ClassRecord x = new ClassRecord();
                x.LaneId = laneId;
                x.UnitKey = unit;
                x.FilePath = file;
                x.Name = Path.GetFileNameWithoutExtension(file);
                x.Stage = stage;
                x.ParseState = "解析失敗";
                x.ParseError = "読み取れません: " + e.Message;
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
            if (u.MainClass == null) { gaps.Add("主クラスが見つかりません"); }
            HashSet<string> have = new HashSet<string>(StringComparer.Ordinal);
            long total = 0;
            foreach (ClassRecord c in u.Classes)
            {
                total += c.Bytes;
                have.Add(c.Name.Replace('.', '/'));
                if (!c.Parsed) { gaps.Add(c.Name + " を解析できません（" + c.ParseError + "）"); }
                else if (c.ParseState != "解析済み") { gaps.Add(c.Name + " の対応が不明です"); }
            }
            foreach (ClassRecord c in u.Classes)
            {
                if (!c.Parsed) { continue; }
                foreach (string inner in c.File.InnerClasses.Keys)
                {
                    if (u.MainClass != null && u.MainClass.Parsed && inner.StartsWith(u.MainClass.File.ThisClass + "$", StringComparison.Ordinal) && have.Add(inner)) { gaps.Add("内部クラス " + inner.Replace('/', '.') + " の .class がありません"); }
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
            u.Detail = (u.Max.HasValue ? "読み取れたクラスの中での最大値です。部分測定の理由　" : "") + string.Join("／", gaps.ToArray());
            string level = u.Max.HasValue ? t.Judge(u.Max.Value) : Level.Unknown;
            u.Level = level == Level.Normal ? Level.Unknown : level;
        }
    }

    // ============================================================================================
    // Existing: 既存の class・ログの取込み
    // ============================================================================================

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
            if (string.IsNullOrEmpty(file)) { lane.Warnings.Add("出所ファイル（" + ProvenanceFile + "）がないため、対象 WAR・製品版・実行世代を確認できません"); return false; }
            if (!File.Exists(file)) { lane.Warnings.Add("出所ファイルが見つかりません: " + file); return false; }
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
            if (string.IsNullOrEmpty(war)) { lane.Warnings.Add("出所ファイルに war.sha256 がありません"); ok = false; }
            else if (!string.Equals(war, warSha256, StringComparison.OrdinalIgnoreCase)) { lane.Warnings.Add("別の WAR から作られた生成物（war.sha256 が一致しません: " + war + "）"); ok = false; }
            else { lane.Evidence.Add("対象 WAR の SHA-256 が一致"); }
            string v = EapInfo.Normalize(version);
            if (v == null) { lane.Warnings.Add("出所ファイルに product.version がありません"); ok = false; }
            else if (input.Expected != null && !EapInfo.SameUpdate(v, input.Expected)) { lane.Warnings.Add("製品の版が指定欄と違います（出所ファイル " + version + " / 指定欄 " + input.Expected + "）"); ok = false; }
            else { lane.Evidence.Add("製品版: " + version); }
            if (string.IsNullOrEmpty(generation)) { lane.Warnings.Add("出所ファイルに generation（実行世代）がありません"); ok = false; }
            else { lane.Evidence.Add("実行世代: " + generation); }
            return ok;
        }

        public void Execute()
        {
            lane.Started = DateTime.Now;
            lane.Stage = "既存ファイルのまま（SMAP の有無などは、作られた環境によります）";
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
            d.Phase = "既存生成物の取り込み";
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
                    catch (IOException e) { Problem(f, Classifier.Environment, "読み取れません: " + e.Message); }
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
                        catch (InvalidDataException x) { Problem(e.Path, Classifier.Other, "読み取れません: " + x.Message); }
                    }
                }
            }
            else { Problem(input.Classes, Classifier.Environment, "指定した class の場所が見つかりません"); }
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
                    Problem(r.Record.Name, Classifier.Unknown, "同じ名前の class が 2 か所にあります（" + (same ? "内容は同じです" : "内容が違います。別の世代が混ざっている可能性があります") + "）。" + first.Full + " を使い、" + r.Full + " は使いません");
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
                Problem(key, Classifier.Unknown, "同じ JSP に複数の class が対応します。先に見つけた " + u.Fqcn + " を使い、" + owner + " は使いません");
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
                u.Detail = "JSP との対応を確定できません" + (candidates == null ? "" : "。候補: " + candidates);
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
                r.Note = "取込の段数と行番号は SMAP からは分かりません";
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
                Problem(owner, Classifier.Unknown, "対応表の JSP が WAR 内にありません: " + path);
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
                    string lost = real == null ? "" : "（日本語などは ? で記録されるので、文字数と残りの文字で照合しました）";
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
                    if (tags.Count > 1) { candidates = string.Join(", ", tags.ConvertAll(delegate(SourceItem x) { return x.Key; }).ToArray()) + "（同じパスのタグファイルが複数の JAR にあります。対応表で指定してください）"; }
                }
            }
            if (candidates != null) { basis = "対応不明"; return null; }
            basis = "対応不明";
            if (byName != null)
            {
                List<string> names = new List<string>();
                foreach (SourceItem s in byName) { names.Add(s.Key); }
                candidates = string.Join(", ", names.ToArray()) + "（根拠はクラス名の付け方だけです。SMAP・対応表・web.xml では確認できません）";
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
            Dictionary<string, LogHit> hits = new Dictionary<string, LogHit>(StringComparer.Ordinal);
            HashSet<string> versions = new HashSet<string>(StringComparer.Ordinal);
            using (StreamReader r = new StreamReader(new FileStream(input.Log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite), Encoding.UTF8, true))
            {
                string l;
                while ((l = r.ReadLine()) != null)
                {
                    run.CheckCancelled();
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
                        int number;
                        if (!int.TryParse((a.Success ? a : b).Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out number) || number <= 0)
                        {
                            open.LineBasis = "ログの行番号が範囲外のため、行は特定できません。";
                        }
                        else if (a.Success) { open.JspLine = number; open.LineBasis = "ログの記載"; }
                        else { open.JavaLine = number; }
                        if (a.Success) { open.JspFile = a.Groups[2].Value.Trim(); }
                        continue;
                    }
                    if (open != null && l.Trim().Length > 0)
                    {
                        count++;
                        // 失敗した JSP は、アクセスのたびに同じエラーがログへ出る。1 件にまとめ、回数と最後の時刻を添える
                        string same = open.JspFile + "\t" + open.JspLine + "\t" + open.JavaLine + "\t" + (uri == null ? "" : uri.Split('?', ';')[0]) + "\t" + l.Trim();
                        LogHit hit;
                        if (hits.TryGetValue(same, out hit)) { hit.Count++; hit.Last = stamp; open = null; continue; }
                        hits.Add(same, new LogHit { Diagnostic = open, Count = 1, First = stamp, Last = stamp });
                        open.Message = l.Trim();
                        string method;
                        open.Id = Classifier.IdFromText(l, out method);
                        open.Method = method;
                        AttachLog(open, uri);
                        open = null;
                    }
                }
            }
            foreach (LogHit h in hits.Values)
            {
                string time = h.First == null ? "" : (h.Count == 1 ? "ログの時刻 " + h.First : "。最初は " + h.First + "、最後は " + (h.Last ?? "時刻なし"));
                if (h.Count > 1) { time = "同じエラーがログに " + h.Count + " 回" + time; }
                if (time.Length > 0) { h.Diagnostic.Message += "\n（" + time + "）"; }
            }
            foreach (string v in versions)
            {
                if (v != null && input.Expected != null && !EapInfo.SameUpdate(v, input.Expected)) { lane.Warnings.Add("ログに書かれた製品の版が指定欄と違います（ログ " + v + " / 指定欄 " + input.Expected + "）"); }
                else { lane.Evidence.Add("ログに書かれた製品版: " + v); }
            }
            lane.Evidence.Add("ログから取り出したコンパイル診断: " + count + " 件" + (hits.Count < count ? "（同じ内容をまとめると " + hits.Count + " 件）" : ""));
        }

        /// <summary>ログに繰り返し出た、同じ内容のエラー。</summary>
        private sealed class LogHit
        {
            public Diagnostic Diagnostic;
            public string First;
            public string Last;
            public int Count;
        }

        private void AttachLog(Diagnostic d, string uri)
        {
            SourceItem page = d.JspFile != null ? run.War.FindWeb(d.JspFile) : null;
            string basis = "ログの JSP ファイル名";
            // 断片だけでは翻訳単位を特定できない。要求 URI からも分からなければ個別の診断として残す。
            if (page != null && !page.IsPage) { page = null; }
            if (page == null && uri != null)
            {
                // 要求 URI は「/コンテキスト/パス」。WAR 内のページのうち、最も長く後方一致するものを選ぶ
                string path = uri.Split('?', ';')[0];
                for (int slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1))
                {
                    SourceItem match = run.War.FindWeb(path.Substring(slash));
                    if (match != null && match.IsPage) { page = match; break; }
                }
                basis = "ログの要求 URI " + uri + "（動的 include 先で失敗したときは、別のページの可能性があります）";
            }
            Classifier.Apply(d, d.Id == null ? "log" : "ecj", null);
            if (page == null)
            {
                d.UnitKey = d.JspFile ?? uri;
                d.Message += "\n対応する JSP を特定できません";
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
                u.Detail = (u.Detail == null ? "" : u.Detail + "／") + "同じページのコンパイル失敗もログにあります（class とログの世代が違う可能性に注意してください）";
                return;
            }
            bool tooLong = u.Diagnostics.Exists(delegate(Diagnostic x) { return x.Category == Classifier.MethodTooLong; });
            u.State = tooLong ? State.TooLong : State.Failed;
            u.Level = tooLong ? Level.Over : Level.Unknown;
            Diagnostic first = tooLong ? u.Diagnostics.Find(delegate(Diagnostic x) { return x.Category == Classifier.MethodTooLong; }) : d;
            u.Detail = first.Category + ": " + LaneRunner.OneLine(first.Message);
            if (tooLong) { u.Area = LaneRunner.AreaFromDiagnostic(first, u.IsTag); }
        }
    }

    // ============================================================================================
    // Classifier: 診断の分類
    // ============================================================================================

    /// <summary>
    /// 診断を分類する。根拠は ECJ の診断 ID（IProblem の定数名）、Jastow のメッセージ番号（JBWEB）、
    /// 例外の型、または文言の雛形で、「65535」という数字の有無だけでは判断しない。
    /// </summary>
    public static class Classifier
    {
        public const string MethodTooLong = "メソッド長超過";
        public const string StringConstant = "文字列定数の長さ制限";
        public const string ConstantPool = "定数プールの上限";
        public const string ClassStructure = "その他のクラス構造上限";
        public const string Syntax = "構文エラー";
        public const string Dependency = "依存不足・型の解決失敗";
        public const string Tld = "TLD・タグ定義";
        public const string Encoding = "エンコード";
        public const string Include = "取込先の解決失敗";
        public const string Cycle = "取込の循環";
        public const string Semantic = "Java の記述エラー（構文以外）";
        public const string Environment = "環境";
        public const string TagFailure = "参照タグの失敗";
        public const string Abnormal = "タイムアウト・異常終了";
        public const string Unknown = "対応不明";
        public const string Other = "その他";

        private static readonly HashSet<int> TldCodes = new HashSet<int>
        {
            4058, 4064, 4065, 4066, 4067, 4068, 4074, 4075, 4081, 4092, 4108, 4111, 4112, 4113, 4114, 4115, 4125, 4134, 4151, 4154,
            4179, 4180, 4181, 4182, 4192, 4193, 4195, 4197, 4200, 4202, 4203, 4206, 4207, 4208
        };
        private static readonly HashSet<int> DependencyCodes = new HashSet<int> { 4002, 4045, 4063, 4082, 4116, 4117, 4204, 4205 };
        private static readonly HashSet<int> EncodingCodes = new HashSet<int> { 4010, 4011, 4014, 4015, 4016, 4017, 4018, 4059, 4093, 4107, 4163, 4164 };
        private static readonly HashSet<int> IncludeCodes = new HashSet<int> { 4036, 4086, 4087, 4138 };

        /// <summary>
        /// 取り込んだログには診断 ID がないため、ECJ 3.33.0 の文言表（messages.properties）と同じ雛形で照合する。
        /// 値は IProblem の定数名。
        /// </summary>
        private static readonly KeyValuePair<Regex, string>[] Known =
        {
            T(@"The code of method (.+?\(.*?\)) is exceeding the 65535 bytes limit", "BytecodeExceeds64KLimit"),
            T(@"The code for the (static initializer) is exceeding the 65535 bytes limit", "BytecodeExceeds64KLimitForClinit"),
            T(@"The code of constructor (.+?\(.*?\)) is exceeding the 65535 bytes limit", "BytecodeExceeds64KLimitForConstructor"),
            T(@"The code for the (switch table on enum .+?) is exceeding the 65535 bytes limit", "BytecodeExceeds64KLimitForSwitchTable"),
            T(@"String constant is exceeding the limit of 65535 bytes of UTF8 encoding", "StringConstantIsExceedingUtf8Limit"),
            T(@"The type generates a string that requires more than 65535 bytes to encode in Utf8 format in the constant pool", "TooManyBytesForStringConstant"),
            T(@"Too many constants, the constant pool for .+? would exceed 65536 entries", "TooManyConstantsInConstantPool"),
            T(@"Too many methods for type .+?\. Maximum is 65535", "TooManyMethods"),
            T(@"Too many fields for type .+?\. Maximum is 65535", "TooManyFields"),
            T(@"Too many local variables, local variable .+? is exceeding the limit of 65535 words", "TooManyLocalVariableSlots"),
        };

        private static KeyValuePair<Regex, string> T(string pattern, string id)
        {
            return new KeyValuePair<Regex, string>(new Regex(pattern, RegexOptions.CultureInvariant), id);
        }

        /// <summary>文言から診断 ID と対象メソッドを引く（ログ取込用）。該当しなければ null。</summary>
        public static string IdFromText(string message, out string method)
        {
            method = null;
            foreach (KeyValuePair<Regex, string> k in Known)
            {
                Match m = k.Key.Match(message);
                if (!m.Success) { continue; }
                if (m.Groups.Count > 1) { method = m.Groups[1].Value; }
                return k.Value;
            }
            return null;
        }

        public static string FromEcj(string id)
        {
            if (string.IsNullOrEmpty(id)) { return null; }
            string first = id.Split('|')[0];
            if (first.StartsWith("BytecodeExceeds64KLimit", StringComparison.Ordinal)) { return MethodTooLong; }
            switch (first)
            {
                case "StringConstantIsExceedingUtf8Limit":
                case "TooManyBytesForStringConstant": return StringConstant;
                case "TooManyConstantsInConstantPool": return ConstantPool;
                case "TooManyMethods":
                case "TooManyFields":
                case "TooManyArgumentSlots":
                case "TooManyLocalVariableSlots":
                case "TooManySyntheticArgumentSlots":
                case "TooManyParametersForSyntheticMethod":
                case "TooManyArrayDimensions": return ClassStructure;
                case "UndefinedType":
                case "ImportNotFound":
                case "CannotImportPackage": // Jastow の名前環境は、見つからない型をパッケージとして答える
                case "IsClassPathCorrect":
                case "CorruptedSignature":
                case "UndefinedImportedType": return Dependency;
                default: break;
            }
            if (first.StartsWith("Missing", StringComparison.Ordinal) && first.IndexOf("Type", StringComparison.Ordinal) > 0) { return Dependency; }
            if (first.StartsWith("Parsing", StringComparison.Ordinal) || first.StartsWith("Unterminated", StringComparison.Ordinal)
                || first.StartsWith("Invalid", StringComparison.Ordinal) || first == "EndOfSource" || first == "InvalidExpressionAsStatement") { return Syntax; }
            return null;
        }

        /// <summary>診断 1 件を分類し、対処の案内も付ける。</summary>
        public static void Apply(Diagnostic d, string source, string exceptionType)
        {
            string category = FromEcj(d.Id);
            if (category == null && source != "ecj")
            {
                int code = 0;
                foreach (Match m in Regex.Matches(d.Message ?? "", @"JBWEB00(\d{4})"))
                {
                    code = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                    if (code != 4062 && code != 4251) { break; }
                }
                if (TldCodes.Contains(code)) { category = Tld; }
                else if (DependencyCodes.Contains(code)) { category = Dependency; }
                else if (EncodingCodes.Contains(code)) { category = Encoding; }
                else if (IncludeCodes.Contains(code)) { category = Include; }
                else if (code >= 4000) { category = Syntax; }
                if (code > 0 && d.Id == null) { d.Id = "JBWEB00" + code.ToString(CultureInfo.InvariantCulture); }
                string all = (exceptionType ?? "") + " " + (d.Message ?? "");
                if (category == null || code == 4001 || code == 4002)
                {
                    if (all.IndexOf("NoClassDefFoundError", StringComparison.Ordinal) >= 0 || all.IndexOf("ClassNotFoundException", StringComparison.Ordinal) >= 0) { category = Dependency; }
                    else if (all.IndexOf("OutOfMemoryError", StringComparison.Ordinal) >= 0 || all.IndexOf("StackOverflowError", StringComparison.Ordinal) >= 0
                        || all.IndexOf("IOException", StringComparison.Ordinal) >= 0 || all.IndexOf("AccessDenied", StringComparison.Ordinal) >= 0) { category = Environment; }
                    else if (all.IndexOf("CharacterCodingException", StringComparison.Ordinal) >= 0 || all.IndexOf("MalformedInput", StringComparison.Ordinal) >= 0
                        || all.IndexOf("UnsupportedEncoding", StringComparison.Ordinal) >= 0) { category = Encoding; }
                }
            }
            d.Category = category ?? (source == "ecj" ? Semantic : Other);
            if (d.Advice == null) { d.Advice = Advice(d.Category); }
        }

        public static string Advice(string category)
        {
            switch (category)
            {
                case MethodTooLong: return "1 つのメソッドに入る処理を減らしてください。例: JSP を分割して jsp:include（動的）で呼び出す、静的 include を jsp:include に変える、繰り返し部分をタグファイルや Java クラスに移す。";
                case StringConstant: return "長い文字列を複数に分けてください。1 つの文字列の長さの制限で、メソッド長の上限とは別のものです。";
                case ConstantPool: return "ページを分割して、1 ページに含まれる文字列と参照の種類を減らしてください。";
                case ClassStructure: return "JSP 宣言部（<%! %>）のフィールド、メソッド、引数の数を減らしてください。";
                case Syntax: return "該当行の JSP または Java の記述を直してください。";
                case Dependency: return "不足しているクラスを含む JAR を「追加依存 JAR」に指定し、再実行してください。";
                case Tld: return "taglib の uri と TLD の場所を確認してください。TLD が別の JAR にある場合は、その JAR を「追加依存 JAR」に指定してください。";
                case Encoding: return "pageEncoding、BOM、web.xml の page-encoding の指定をそろえてください。";
                case Cycle: return "自分自身を直接または間接に取り込んでいる静的 include をなくしてください。";
                case Semantic: return "該当行の Java コードを直してください。親ページで宣言した変数を使う断片の場合は、親ページの結果を確認してください。";
                case Include: return "取込先のパスと大文字・小文字を確認してください。実行時に作られるファイルの場合は、WAR に含めて再実行してください。";
                case Environment: return "詳細設定のヒープ上限を上げるか、空き容量を確認してから、再実行してください。";
                case TagFailure: return "先に、参照しているタグファイルの失敗を直してください";
                case Abnormal: return "ログで直前の処理を確認してください。WAR 内のタグ検証クラスが外部への接続を待っている場合は、その処理を外して再実行してください。";
                case Unknown: return "対応表（class,jsp）を指定して、もう一度取り込んでください。";
                default: return "診断の原文と生成された Java を確認してください。";
            }
        }
    }

    // ============================================================================================
    // Comparer: 版間の比較と優先順位
    // ============================================================================================

    /// <summary>
    /// 旧版・新版・参考を同じ翻訳対象で並べ、差と優先順位を決める。
    /// 差はすべて「新 − 旧」。両側の対応が確定し、両方とも完全に測れたときだけ計算する。
    /// </summary>
    public sealed class Comparer
    {
        public const int NewlyTooLong = 1;
        public const int OtherTooLong = 2;
        public const int BecameDanger = 3;
        public const int NearLimit = 4;
        public const int Rest = 5;

        private readonly AuditRun run;
        private Dictionary<string, string> includedBy;

        public Comparer(AuditRun run) { this.run = run; }

        public static string Label(int priority)
        {
            switch (priority)
            {
                case NewlyTooLong: return "新版で新たに上限超過";
                case OtherTooLong: return "その他の上限超過";
                case BecameDanger: return "新版で新たに危険";
                case NearLimit: return "上限に近い（注意以上）";
                case Rest: return "通常";
                default: return "要確認";
            }
        }

        public void Build()
        {
            run.OldLane = Pick(Lane.Product, "old");
            run.NewLane = Pick(Lane.Product, "new");
            run.RefOldLane = Pick(Lane.Estimate, "old");
            run.RefNewLane = Pick(Lane.Estimate, "new");
            FindIncluded();
            foreach (Lane l in run.Lanes) { Complete(l); }
            Lane oldRep = Representative("old");
            Lane newRep = Representative("new");
            run.Conditions = Conditions(oldRep, newRep);
            run.RefConditions = Conditions(run.RefOldLane, run.RefNewLane);
            foreach (SourceItem s in run.War.Items)
            {
                if (s.HiddenBy != null || (!s.IsPage && !(s.IsTag && Used(s.Key)))) { continue; }
                Comparison c = new Comparison();
                c.Source = s;
                c.Key = s.Key;
                c.Old = Side("old", s.Key);
                c.New = Side("new", s.Key);
                c.RefOld = run.RefOldLane == null ? null : run.RefOldLane.Find(s.Key);
                c.RefNew = run.RefNewLane == null ? null : run.RefNewLane.Find(s.Key);
                c.Conditions = run.Conditions;
                Diff(c);
                Rank(c);
                run.Comparisons.Add(c);
            }
        }

        private Lane Pick(string kind, string side)
        {
            return run.Lanes.Find(delegate(Lane l) { return l.Kind == kind && l.Side == side; });
        }

        private static bool HasValue(UnitResult u)
        {
            return u != null && (u.State == State.Measured || u.State == State.TooLong || u.State == State.Failed || u.State == State.Partial);
        }

        /// <summary>ある版の代表値。製品での実測を優先し、無ければ由来を確認できた既存生成物を使う。</summary>
        private UnitResult Side(string side, string key)
        {
            Lane product = Pick(Lane.Product, side);
            UnitResult a = product == null ? null : product.Find(key);
            if (HasValue(a)) { return a; }
            Lane exist = Pick(Lane.Existing, side);
            UnitResult b = exist == null ? null : exist.Find(key);
            return HasValue(b) ? b : a;
        }

        private Lane Representative(string side)
        {
            Lane product = Pick(Lane.Product, side);
            if (product != null && product.Engine != null) { return product; }
            return Pick(Lane.Existing, side) ?? product;
        }

        private readonly HashSet<string> used = new HashSet<string>(StringComparer.Ordinal);

        private bool Used(string tag) { return used.Contains(tag); }

        private void FindIncluded()
        {
            includedBy = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (IncludeRel r in run.War.Passive) { NoteInclude(r); }
            foreach (Lane l in run.Lanes)
            {
                foreach (UnitResult u in l.Units.Values)
                {
                    if (u.IsTag) { used.Add(u.Key); }
                    foreach (IncludeRel r in u.Includes) { NoteInclude(r); if (r.Kind == IncludeRel.TagFile && r.Child != null) { used.Add(r.Child); } }
                }
            }
        }

        private void NoteInclude(IncludeRel r)
        {
            if ((r.Kind == IncludeRel.Static || r.Kind == IncludeRel.Prelude || r.Kind == IncludeRel.Coda) && r.Child != null && !includedBy.ContainsKey(r.Child)) { includedBy[r.Child] = r.Unit; }
        }

        /// <summary>結果が無い対象にも状態と理由を付け、状態別の合計が必ず対象数に一致するようにする。</summary>
        private void Complete(Lane l)
        {
            foreach (SourceItem s in run.War.Items)
            {
                if (s.HiddenBy != null || (!s.IsPage && !s.IsTag)) { continue; }
                UnitResult u = l.Find(s.Key);
                if (u == null)
                {
                    u = new UnitResult();
                    u.LaneId = l.Id;
                    u.Key = s.Key;
                    u.Source = s;
                    u.IsTag = s.IsTag;
                    l.Units[s.Key] = u;
                }
                if (u.State == State.NotMeasured && u.Detail == null) { u.Detail = Why(l, s, u); }
                string parent;
                if (u.State == State.Failed && !u.IsTag && u.FailedTag == null && includedBy.TryGetValue(s.Key, out parent))
                {
                    u.Detail += "／" + parent + " などに静的に取り込まれる断片の可能性があります。単独で失敗しても、親ページの結果には影響しません";
                }
            }
        }

        private string Why(Lane l, SourceItem s, UnitResult u)
        {
            if (l.Kind == Lane.Existing) { return "指定された生成物の中に、この JSP に対応すると確認できた class がありません"; }
            if (!l.Requested) { return l.StatusReason ?? l.Status; }
            if (!run.Options.Compile) { return "コンパイルは実行していません。信頼できる WAR と JDK 17 以上（推奨 21）を指定するか、既存の class を取り込んでください。"; }
            if (s.IsTag)
            {
                if (!Used(s.Key) && l.Status == "完了") { u.State = State.Excluded; return "どのページからも使われていないため、コンパイルされません"; }
                return "このタグを使うページが、タグのコンパイルより前に失敗しました";
            }
            return l.StatusReason ?? "未実行";
        }

        private static string Text(string name, string a, string b)
        {
            return a == b ? null : name + ": " + (a ?? "不明") + " → " + (b ?? "不明");
        }

        /// <summary>条件差の項目名だけを並べた短い形。値は 09_実行条件に載せる。</summary>
        public static string Brief(string conditions)
        {
            if (conditions == null || conditions.IndexOf(" → ", StringComparison.Ordinal) < 0) { return conditions; }
            List<string> names = new List<string>();
            foreach (string p in conditions.Split('／')) { names.Add(p.Split(new string[] { ": " }, StringSplitOptions.None)[0]); }
            return string.Join("、", names.ToArray()) + " が違います（値は「09_実行条件」）";
        }

        /// <summary>版以外に違う条件を列挙する。差を単独の要因に帰属させないために使う。</summary>
        public static string Conditions(Lane a, Lane b)
        {
            if (a == null || b == null || (a.Engine == null && a.Kind != Lane.Existing) || (b.Engine == null && b.Kind != Lane.Existing)) { return "片方の版が未測定のため、条件を比べられません"; }
            if (a.Kind == Lane.Existing || b.Kind == Lane.Existing) { return "既存生成物を含むため、設定・JDK・取得段階の一致は確認できません（旧は" + a.Title + "、新は" + b.Title + "）"; }
            List<string> d = new List<string>();
            Action<string> add = delegate(string t) { if (t != null) { d.Add(t); } };
            add(Text("Jastow", a.JastowVersion, b.JastowVersion));
            add(Text("ECJ", a.EcjVersion, b.EcjVersion));
            add(Text("JDK", a.JavaVersion, b.JavaVersion));
            foreach (Setting s in a.Settings)
            {
                Setting t = b.Settings.Find(delegate(Setting x) { return x.Name == s.Name; });
                if (t != null && s.Applied) { add(Text("設定 " + s.Name, s.Value, t.Value)); }
            }
            add(Text("システムプロパティ", Join(a.SystemProperties), Join(b.SystemProperties)));
            add(Text("追加依存", Join(a.ExtraJars), Join(b.ExtraJars)));
            add(Text("追加モジュール", Join(a.ExtraModules), Join(b.ExtraModules)));
            add(Text("取得段階", a.Stage, b.Stage));
            foreach (string role in new string[] { "jstl", "el-api", "el-impl", "jsp-api", "servlet-api" }) { add(Text("依存 " + role, Jar(a, role), Jar(b, role))); }
            return d.Count == 0 ? "違いはありません（Jastow・ECJ・JSP 設定・JDK・依存がすべて同じ）" : string.Join("／", d.ToArray());
        }

        private static string Join(List<string> l) { return l.Count == 0 ? "なし" : string.Join(", ", l.ToArray()); }

        private static string Jar(Lane l, string role)
        {
            foreach (object o in Json.List(l.Engine, "classes"))
            {
                Dictionary<string, object> c = Json.Obj(o);
                if (Json.Str(c, "role") != role) { continue; }
                string jar = Json.Str(c, "jar");
                return jar == null ? null : jar.Substring(jar.LastIndexOfAny(new char[] { '\\', '/' }) + 1);
            }
            return null;
        }

        private void Diff(Comparison c)
        {
            string a = Blocker(c.Old, run.OldLane, "旧版");
            string b = Blocker(c.New, run.NewLane, "新版");
            if (a == null && b == null)
            {
                c.Comparable = true;
                c.CompareNote = c.Old.LaneId == "old" && c.New.LaneId == "new" ? "比較できます" : "比較できます（既存生成物を含む）";
                c.DiffMain = c.New.MainBytes - c.Old.MainBytes;
                c.DiffService = c.New.ServiceBytes - c.Old.ServiceBytes;
                c.DiffMax = c.New.Max - c.Old.Max;
                string x = c.Old.MaxClass.Name + "." + c.Old.MaxMethod.Key;
                string y = c.New.MaxClass.Name + "." + c.New.MaxMethod.Key;
                c.MaxMoved = x == y ? "同じ" : "変わりました: " + Short(c.Old) + " → " + Short(c.New);
            }
            else { c.CompareNote = "比較できません: " + (a == null ? b : (b == null ? a : a + "／" + b)); }
            if (c.RefOld != null && c.RefNew != null && c.RefOld.State == State.Measured && c.RefNew.State == State.Measured)
            {
                c.RefComparable = true;
                c.RefDiffMax = c.RefNew.Max - c.RefOld.Max;
            }
        }

        private static string Short(UnitResult u)
        {
            return u.MaxClass == u.MainClass ? u.MaxMethod.Name : u.MaxClass.Name.Substring(u.MaxClass.Name.LastIndexOf('.') + 1) + "." + u.MaxMethod.Name;
        }

        private static string Blocker(UnitResult u, Lane lane, string side)
        {
            if (u == null || u.State == State.NotMeasured) { return side + "は" + (lane != null && lane.Status == "製品未指定" ? "製品未指定" : "未測定"); }
            switch (u.State)
            {
                case State.Measured: return null;
                case State.TooLong: return side + "は上限超過で、class を得られません";
                case State.Failed: return side + "は失敗（" + (u.Diagnostics.Count > 0 ? u.Diagnostics[0].Category : "原因不明") + "）";
                case State.Partial: return side + "は部分測定のため、差を計算しません";
                default: return side + "は" + u.State;
            }
        }

        // 要確認の理由と対処、診断行には同じ版を使う。長さの集計で使う代表値とは異なる場合がある。
        internal static UnitResult ReviewTarget(UnitResult o, UnitResult n)
        {
            return n != null && n.State != State.NotMeasured ? n : (o != null && o.State != State.NotMeasured ? o : n ?? o);
        }

        private static bool Danger(UnitResult u) { return u != null && u.Level == Level.Danger; }
        private static bool Near(UnitResult u) { return u != null && u.Max.HasValue && Level.Rank(u.Level) >= 2; }
        private static bool Over(UnitResult u) { return u != null && u.State == State.TooLong; }
        private static bool Good(UnitResult u) { return u != null && u.State == State.Measured; }

        /// <summary>優先順位。実測と推定を別々に評価する。</summary>
        public static int Priority(UnitResult o, UnitResult n)
        {
            if (Over(n) && Good(o)) { return NewlyTooLong; }
            if (Over(n) || (Over(o) && !Good(n))) { return OtherTooLong; }
            if (Danger(n) && Good(o) && !Danger(o)) { return BecameDanger; }
            if (Near(n)) { return NearLimit; }
            bool newMissing = n == null || n.State == State.NotMeasured;
            if (newMissing && Near(o)) { return NearLimit; }
            if (Good(n) || (newMissing && Good(o))) { return Rest; }
            return 0;
        }

        private void Rank(Comparison c)
        {
            c.Priority = Priority(c.Old, c.New);
            c.PriorityLabel = Label(c.Priority);
            c.Reason = Reason(c.Priority, c.Old, c.New, "旧版", "新版", c.DiffMax);
            c.RefPriority = Priority(c.RefOld, c.RefNew);
            c.RefPriorityLabel = Label(c.RefPriority);
            c.RefReason = Reason(c.RefPriority, c.RefOld, c.RefNew, "8.1.0 の推定", "8.1.9 の推定", c.RefDiffMax);
        }

        private static string N(long? v) { return v.HasValue ? v.Value.ToString("N0", CultureInfo.InvariantCulture) : "—"; }

        private static string Method(UnitResult u)
        {
            Diagnostic d = u.Diagnostics.Find(delegate(Diagnostic x) { return x.Category == Classifier.MethodTooLong; });
            return d == null || string.IsNullOrEmpty(d.Method) ? "いずれかのメソッド" : d.Method;
        }

        private static string Reason(int p, UnitResult o, UnitResult n, string on, string nn, long? diff)
        {
            string delta = diff.HasValue ? "、" + on + "との差 " + diff.Value.ToString("+#,##0;-#,##0;0", CultureInfo.InvariantCulture) + " バイト" : "";
            switch (p)
            {
                case NewlyTooLong:
                    return on + "では上限内（最大 " + N(o.Max) + " バイト、残り " + N(o.Remaining) + " バイト）でしたが、" + nn + "では " + Method(n) + " が上限を超えます。";
                case OtherTooLong:
                {
                    UnitResult u = Over(n) ? n : o;
                    return (Over(n) ? nn : on) + "では " + Method(u) + " が上限を超えます。" + (Over(o) && Over(n) ? on + "でも上限超過です。" : "");
                }
                case BecameDanger:
                    return on + "は「" + o.Level + "」、" + nn + "は「危険」です（残り " + N(n.Remaining) + " バイト" + delta + "）。";
                case NearLimit:
                {
                    UnitResult u = Near(n) ? n : o;
                    return (u == n ? nn : on) + "は「" + u.Level + "」です（最大 " + N(u.Max) + " バイト、残り " + N(u.Remaining) + " バイト" + delta + "）。" + (u.State == State.Partial ? "部分測定のため、確認できた範囲の最大値です。" : "");
                }
                case Rest:
                {
                    UnitResult u = Good(n) ? n : o;
                    return (u == n ? nn : on) + "は「通常」です（最大 " + N(u.Max) + " バイト、残り " + N(u.Remaining) + " バイト" + delta + "）。";
                }
                default:
                {
                    UnitResult u = ReviewTarget(o, n);
                    if (u == null) { return "測定していません"; }
                    string side = u == n ? nn : on;
                    string extra = u == n && Near(o) ? "。" + on + "は「" + o.Level + "」です（残り " + N(o.Remaining) + " バイト）。" : "";
                    return side + ": " + u.State + (u.Detail == null ? "" : "（" + LaneRunner.OneLine(u.Detail) + "）") + extra;
                }
            }
        }

        /// <summary>優先順位 → 残りの少ない順 → パス順。</summary>
        public static int Order(int pa, UnitResult a, string ka, int pb, UnitResult b, string kb)
        {
            int x = (pa == 0 ? 99 : pa).CompareTo(pb == 0 ? 99 : pb);
            if (x != 0) { return x; }
            long ra = a != null && a.Remaining.HasValue ? a.Remaining.Value : -1;
            long rb = b != null && b.Remaining.HasValue ? b.Remaining.Value : -1;
            x = ra.CompareTo(rb);
            return x != 0 ? x : string.CompareOrdinal(ka, kb);
        }
    }

    // ============================================================================================
    // AuditRun: 調査全体の進行
    // ============================================================================================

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
        /// <summary>版や JSP 設定の条件を同時にいくつ測定するか。0 なら、論理プロセッサ数と物理メモリから決める。</summary>
        public int ParallelLanes;
        public int HeapMb = 1024;
        public int UnitTimeoutSeconds = 300;
        public bool KeepWork;
        public bool SaveJava;
        public bool SkipSettingComparison;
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
        /// <summary>まだファイルへ書けていない行。ログを開いている別のソフトに書き込みを拒まれても、測定は止めず、次の行と一緒に書く。</summary>
        private readonly StringBuilder unwritten = new StringBuilder();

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

        internal void Finished(string title, UnitResult u)
        {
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
            }
            string value = u.Max.HasValue ? "M=" + u.Max.Value.ToString("N0", CultureInfo.InvariantCulture) + "（残り " + u.Remaining.Value.ToString("N0", CultureInfo.InvariantCulture) + "）" + u.Level : LaneRunner.OneLine(u.Detail);
            if (u.State != State.Measured || Level.Rank(u.Level) >= 2) { Log("[" + title + "] " + u.State + " " + u.Key + " " + value); }
        }

        public void Log(string line)
        {
            string l = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " " + line;
            lock (gate)
            {
                log.Enqueue(l);
                while (log.Count > 5000) { log.Dequeue(); }
                if (logFile == null) { return; }
                unwritten.Append(l).Append("\r\n");
                try { File.AppendAllText(logFile, unwritten.ToString(), new UTF8Encoding(false)); unwritten.Length = 0; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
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
        public readonly List<SettingRemedy> Remedies = new List<SettingRemedy>();
        /// <summary>新版の失敗を、どの設定で成功させられるかの判定。新版を測定していなければ null。</summary>
        public SettingSummary Summary;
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

        public void Cancel() { cancel.Cancel(); Progress.Log("中止を受け付けました。実行中の JVM を終了し、ここまでの結果を出力します"); }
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
        // 同じ WAR を同じ秒に開始しても、結果フォルダーを他の処理と共有しない。
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateDirectory(string path, IntPtr securityAttributes);

        private void PrepareFolders()
        {
            string name = "JspAudit_" + SafeName(Path.GetFileNameWithoutExtension(Options.WarPath)) + "_" + StartedAt.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            string root = Path.GetFullPath(Options.OutputRoot);
            Directory.CreateDirectory(root);
            string dir = Path.Combine(root, name);
            for (int i = 2; !CreateDirectory(dir, IntPtr.Zero); i++)
            {
                int error = Marshal.GetLastWin32Error();
                if (error != 183 && error != 80) { throw new IOException("結果フォルダーを作成できません: " + dir, new Win32Exception(error)); }
                dir = Path.Combine(root, name + "_" + i);
            }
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
                Fatal = "出力先または作業フォルダーを作れません: " + e.Message;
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
            catch (OperationCanceledException) { Progress.Log("中止しました"); }
            catch (Exception e)
            {
                Fatal = e.GetType().Name + ": " + e.Message;
                Progress.Log("想定外のエラーが起きました: " + e);
            }
            try { Finish(); }
            catch (Exception e)
            {
                Fatal = (Fatal == null ? "" : Fatal + "／") + "結果を出力できませんでした: " + e.Message;
                Progress.Log("結果を出力できませんでした: " + e);
            }
            FinishedAt = DateTime.Now;
        }

        private void Inspect()
        {
            Progress.Begin("WAR のファイル一覧を作成");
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
                Progress.Log("WAR を開けません: " + e.Message);
                Diagnostic d = new Diagnostic();
                d.Phase = "ファイル一覧の作成";
                d.UnitKey = Path.GetFileName(Options.WarPath);
                d.Category = "WAR 構造";
                d.Message = "WAR を開けません: " + e.Message;
                d.Advice = "WAR を作り直すか、転送中に壊れていないか確認してください。";
                AddProblem(d);
                return;
            }
            Problems.AddRange(War.Problems);
            int pages = War.Items.FindAll(delegate(SourceItem s) { return s.IsPage; }).Count;
            int tags = War.Items.FindAll(delegate(SourceItem s) { return s.IsTag; }).Count;
            Progress.Log(string.Format(CultureInfo.InvariantCulture, "ページ {0} 件、タグファイル {1} 件、断片など {2} 件", pages, tags, War.Items.Count - pages - tags));
            if (pages == 0)
            {
                Notices.Add("コンパイル対象の JSP が WAR 内にありません" + (War.NestedWars.Count == 0 ? ""
                    : "。中に別の WAR があります（" + string.Join("、", War.NestedWars.ToArray()) + "）。EAR などを選んだときは、中の WAR を取り出して 1 つずつ指定してください"));
            }
        }

        /// <summary>同時に測定している条件の数。</summary>
        internal int Parallel = 1;

        private void Measure()
        {
            int pages = War.Items.FindAll(delegate(SourceItem s) { return s.IsPage; }).Count;
            List<Lane> compile = Options.Compile ? Lanes.FindAll(delegate(Lane l) { return l.Requested && l.Status != "失敗" && l.Kind != Lane.Existing; }) : new List<Lane>();
            // 基準ですでに指定の値になっている属性だけの条件は、同じ入力になるので測り直さない
            List<KeyValuePair<Lane, JspVariant>> work = new List<KeyValuePair<Lane, JspVariant>>();
            if (!Options.SkipSettingComparison)
            {
                foreach (JspVariant v in JspVariant.All)
                {
                    foreach (Lane basis in compile) { if (v.Mask != 0 && v.Reduced(basis) == v) { work.Add(new KeyValuePair<Lane, JspVariant>(basis, v)); } }
                }
            }
            Progress.SetTotal(pages * (compile.Count + work.Count));
            if (War.Extracted)
            {
                ResourceList = Path.Combine(WorkDir, "resources.tsv");
                War.WriteResources(ResourceList);
            }
            foreach (Lane l in Lanes)
            {
                if (l.Kind == Lane.Existing || !l.Requested) { continue; }
                if (l.Status == "失敗") { continue; } // 環境チェックの段階で使えないと分かった方式。理由は記録済み
                if (!Options.Compile) { l.Requested = false; l.Status = "未実行"; l.StatusReason = "WAR を信頼する指定がないため、コンパイルしていません。"; }
            }
            int parallel = Parallel = ParallelLanes();
            if (compile.Count > 0) { Progress.Log("同時に測定する条件の数: " + parallel + "（1 条件あたりの並列数 " + Options.Threads + "）"); }
            RunAll(compile.Count, parallel, delegate(int i)
            {
                if (Cancelled) { compile[i].Status = "中止"; compile[i].StatusReason = "開始前に中止されました。"; }
                else { CompileLane(compile[i]); }
            });
            foreach (Lane l in compile) { Problems.AddRange(l.Problems); }
            ReadExisting();
            if (Options.SkipSettingComparison || pages == 0 || compile.Count == 0) { return; }
            // 基準の両版と既存生成物を先に確保する。追加条件の失敗は基準の判定や終了コードに混ぜない。
            SettingTrial[] done = new SettingTrial[work.Count];
            List<List<int>> groups = Groups(work, compile.Count, parallel);
            RunAll(groups.Count, parallel, delegate(int g)
            {
                List<int> members = groups[g];
                Lane basis = work[members[0]].Key;
                List<Lane> trials = members.ConvertAll(delegate(int i) { return work[i].Value.CreateLane(basis); });
                if (Cancelled || basis.Engine == null)
                {
                    foreach (Lane trial in trials) { trial.StatusReason = Cancelled ? "中止されたため測定していません。" : "変更なしの状態でエンジンを起動できなかったため、測定していません。"; }
                }
                else { CompileTrials(trials); }
                for (int k = 0; k < members.Count; k++) { done[members[k]] = new SettingTrial(work[members[k]].Value, basis, trials[k]); }
            });
            foreach (Lane basis in compile)
            {
                foreach (JspVariant variant in JspVariant.All)
                {
                    if (variant.Mask == 0) { basis.Trials.Add(new SettingTrial(variant, basis, basis)); continue; }
                    JspVariant same = variant.Reduced(basis);
                    int at = work.FindIndex(delegate(KeyValuePair<Lane, JspVariant> x) { return x.Key == basis && x.Value == same; });
                    if (same == variant) { basis.Trials.Add(done[at]); }
                    else { basis.Trials.Add(new SettingTrial(variant, basis, at < 0 ? basis.Trials[0] : done[at])); }
                }
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatus
        {
            public uint Length, Load;
            public ulong TotalPhysical, AvailablePhysical, TotalPage, AvailablePage, TotalVirtual, AvailableVirtual, AvailableExtended;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

        /// <summary>
        /// 同時に動かす JVM の数。1 つの JVM が Threads 個のページを並行して処理するので、合計が論理プロセッサ数を超えない数にする。
        /// 各 JVM がヒープの上限まで使っても、空いている物理メモリの半分に収める。並行数の指定（Threads）があるときは、負荷を抑える意図とみなして 1 つずつ動かす。
        /// </summary>
        private int ParallelLanes()
        {
            if (Options.ParallelLanes > 0) { return Options.ParallelLanes; }
            int n = Math.Max(1, Math.Min(4, Environment.ProcessorCount / Math.Max(1, Options.Threads)));
            MemoryStatus m = new MemoryStatus();
            m.Length = (uint)Marshal.SizeOf(typeof(MemoryStatus));
            if (!GlobalMemoryStatusEx(ref m)) { return 1; }
            return (int)Math.Max(1, Math.Min((ulong)n, m.AvailablePhysical / 2 / ((ulong)Options.HeapMb << 20)));
        }

        /// <summary>
        /// 設定を変えた測定を、1 つの JVM で続けて行う組に分ける。版が違えば翻訳器も違うので、必ず別の組にする。
        /// 同時に動かせる JVM の数が版の数より多いときは、同じ版をいくつかの組に分ける。
        /// </summary>
        internal static List<List<int>> Groups(List<KeyValuePair<Lane, JspVariant>> work, int lanes, int parallel)
        {
            int split = Math.Max(1, (parallel + lanes - 1) / Math.Max(1, lanes));
            List<List<int>> groups = new List<List<int>>();
            List<Lane> seen = new List<Lane>();
            foreach (KeyValuePair<Lane, JspVariant> x in work) { if (!seen.Contains(x.Key)) { seen.Add(x.Key); } }
            for (int part = 0; part < split; part++)
            {
                foreach (Lane basis in seen)
                {
                    List<int> members = new List<int>();
                    int n = 0;
                    for (int i = 0; i < work.Count; i++) { if (work[i].Key == basis && n++ % split == part) { members.Add(i); } }
                    if (members.Count > 0) { groups.Add(members); }
                }
            }
            return groups;
        }

        /// <summary>0～count-1 の仕事を、最大 parallel 個ずつ同時に実行する。始める順番は番号順。</summary>
        private static void RunAll(int count, int parallel, Action<int> body)
        {
            int next = -1;
            Exception error = null;
            ThreadStart loop = delegate
            {
                // 別スレッドの例外を放置すると、画面ごと終了する。残りの仕事を始めずに、呼び出し元へ渡す
                try { for (int i; error == null && (i = Interlocked.Increment(ref next)) < count; ) { body(i); } }
                catch (Exception e) { Interlocked.CompareExchange(ref error, e, null); }
            };
            List<Thread> threads = new List<Thread>();
            for (int i = 1; i < Math.Min(count, parallel); i++)
            {
                Thread t = new Thread(loop);
                t.IsBackground = true;
                t.Start();
                threads.Add(t);
            }
            loop();
            foreach (Thread t in threads) { t.Join(); }
            if (error is OperationCanceledException) { throw new OperationCanceledException(error.Message, error); }
            if (error != null) { throw new InvalidOperationException(error.GetType().Name + ": " + error.Message, error); }
        }

        private void CompileLane(Lane l)
        {
            Progress.Begin("翻訳・コンパイル: " + l.Title);
            try { new LaneRunner(this, l).Execute(); }
            catch (Exception e)
            {
                // 片方の版や特定の設定が失敗しても、残りは最後まで進める
                l.Status = "失敗";
                l.StatusReason = e.GetType().Name + ": " + e.Message;
                Progress.Log("[" + l.Title + "] 失敗: " + e);
            }
            Progress.Log("[" + l.Title + "] " + l.Status + (l.StatusReason == null ? "" : "（" + l.StatusReason + "）"));
        }

        /// <summary>同じ版の、設定を変えた測定をまとめて行う。</summary>
        private void CompileTrials(List<Lane> trials)
        {
            List<Lane> left = new List<Lane>(trials);
            Action<Lane> completed = delegate(Lane l)
            {
                left.Remove(l);
                Progress.Log("[" + l.Title + "] " + l.Status + (l.StatusReason == null ? "" : "（" + l.StatusReason + "）"));
                // 追加条件の class は集計後に再読しない。保持の指定がなければ、すぐに作業領域を空ける。
                if (!Options.KeepWork) { CleanFolder(l.ScratchDir); }
            };
            while (left.Count > 0)
            {
                try { LaneRunner.ExecuteTogether(this, new List<Lane>(left), completed); return; }
                catch (Exception e)
                {
                    // 特定の設定が失敗しても、残りは最後まで進める
                    Lane l = left.Find(delegate(Lane x) { return x.Started.HasValue; }) ?? left[0];
                    l.Status = "失敗";
                    l.StatusReason = e.GetType().Name + ": " + e.Message;
                    Progress.Log("[" + l.Title + "] 失敗: " + e);
                    completed(l);
                }
            }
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
                l.Method = "既存生成物の読み取り";
                l.Requested = true;
                if (i.Side == "war")
                {
                    l.Id = Lane.Bundled;
                    l.Title = "WAR 内の事前コンパイル済み";
                    l.Basis = "WAR に同梱された class です。どの製品版で作られたかは分かりません（web.xml で割り当て済みなら、どの版でも再コンパイルされず、このまま使われます）";
                }
                else
                {
                    bool verified = ExistingReader.Verify(i, War.Sha256, l) && i.Side != "any";
                    l.Id = i.Side == "old" ? "existOld" : (i.Side == "new" ? "existNew" : "existAny");
                    l.Side = verified ? i.Side : "";
                    string side = i.Side == "any" ? "" : " " + i.Expected;
                    l.Title = "既存生成物" + side + (verified ? "" : "（由来不明）");
                    l.Basis = verified ? "出所ファイルで、対象 WAR・製品版・実行世代を確認しました" : "由来を確認できないため、単体で測定しました（製品の版の集計には含めません）";
                }
                Progress.Begin("既存生成物の取り込み: " + l.Title);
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
            if (!Options.SaveJava || u.JavaPath == null) { return; }
            if (u.State == State.Measured && Level.Rank(u.Level) < 2) { return; }
            Stream java;
            try { java = LongPath.Open(u.JavaPath); }
            catch (IOException) { return; } // 翻訳の途中で失敗し、生成 Java がない
            string dir = Path.Combine(JavaDir, u.LaneId);
            string target = Path.Combine(dir, u.Fqcn + ".java");
            try
            {
                Directory.CreateDirectory(dir);
                using (Stream copy = File.Create(target)) { java.CopyTo(copy); }
            }
            catch (Exception e)
            {
                // 写しを残せなくても（パスが長すぎるなど）、測定結果には影響しない
                if (!(e is IOException || e is UnauthorizedAccessException)) { throw; }
                Progress.Log("生成 Java を保存できませんでした: " + target + "（" + e.Message + "）");
            }
            finally { java.Dispose(); }
        }

        private void Finish()
        {
            Progress.Begin("集計と出力");
            if (War != null)
            {
                new Comparer(this).Build();
                foreach (Lane newer in Lanes)
                {
                    if (newer.Side != "new" || newer.Trials.Count == 0) { continue; }
                    Lane older = newer.Kind == Lane.Estimate ? RefOldLane : OldLane;
                    if (older == null || older.Trials.Count == 0) { continue; }
                    foreach (SettingTrial t in newer.Trials)
                    {
                        SettingTrial peer = older.Trials.Find(delegate(SettingTrial x) { return x.Variant == t.Variant; });
                        if (peer != null) { t.CompareVersion(peer); }
                    }
                }
                foreach (Comparison c in Comparisons)
                {
                    UnitResult u = c.RefNew ?? c.New;
                    if (u == null || (u.State != State.TooLong && u.State != State.Failed)) { continue; }
                    Lane l = Lanes.Find(delegate(Lane x) { return x.Id == u.LaneId; });
                    if (l != null) { Remedies.Add(new SettingRemedy(l, u)); }
                }
                // 憶測モードでは推定、zip モードでは実測の新版だけを判定に使う。両方を混ぜない
                Lane target = RefNewLane ?? NewLane;
                if (target != null && target.Engine != null) { Summary = new SettingSummary(target); }
                NumberClasses();
            }
            try { WarUnchanged = War == null ? (bool?)null : Archive.FileSha256(Options.WarPath) == War.Sha256; }
            catch (IOException e) { Notices.Add("調査後に元の WAR を確認できません: " + e.Message); }
            if (WarUnchanged == false) { Notices.Add("調査中に元の WAR が変更されました。結果は開始時点の内容（SHA-256 " + War.Sha256 + "）に対するものです"); }
            FinishedAt = DateTime.Now;
            JsonPath = Path.Combine(DataDir, "result.json");
            new RawData(this).Write(JsonPath);
            string name = Path.GetFileName(OutputDir) + ".xlsx";
            ExcelPath = SaveExcel(Path.Combine(OutputDir, name));
            Progress.Log("Excel: " + ExcelPath);
            if (!Options.KeepWork) { CleanFolder(WorkDir); }
            else { Progress.Log("作業データを残しました: " + WorkDir); }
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
                if (b.Truncated > 0) { Progress.Log("Excel の 1 セルの上限を超えた文字列を " + b.Truncated + " 件短縮しました（全文は result.json）"); }
            }
            return p;
        }

        private void CleanFolder(string folder)
        {
            for (int i = 0; i < 5; i++)
            {
                try { if (Directory.Exists(folder)) { LongPath.Delete(folder); } return; }
                catch (IOException) { Thread.Sleep(300); }
                catch (UnauthorizedAccessException) { Thread.Sleep(300); }
            }
            Progress.Log("作業データを消しきれませんでした。手動で削除してください: " + folder);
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
                    foreach (UnitResult u in l.Units.Values)
                    {
                        if (u.State == State.Measured || u.State == State.Excluded) { continue; }
                        // WAR に同梱の class は自動で読むだけなので、同梱のない JSP を「未測定」とは数えない
                        if (l.Id == Lane.Bundled && u.State == State.NotMeasured) { continue; }
                        return 1;
                    }
                }
                return any || War.Items.TrueForAll(delegate(SourceItem s) { return !s.IsPage; }) ? 0 : 1;
            }
        }
    }
}
