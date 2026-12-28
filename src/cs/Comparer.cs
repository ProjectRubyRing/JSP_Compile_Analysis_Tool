using System;
using System.Collections.Generic;
using System.Globalization;

namespace JspAudit
{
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
                case NewlyTooLong: return "旧成功→新メソッド長超過";
                case OtherTooLong: return "その他のメソッド長超過";
                case BecameDanger: return "新版で危険域に移行";
                case NearLimit: return "危険・警告・注意";
                case Rest: return "その他";
                default: return "要確認";
            }
        }

        public void Build()
        {
            run.OldLane = Pick(Lane.Product, "old");
            run.NewLane = Pick(Lane.Product, "new");
            run.RefOldLane = Pick(Lane.Public, "old");
            run.RefNewLane = Pick(Lane.Public, "new");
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
                    u.Detail += "／" + parent + " などに静的に取り込まれる断片の可能性がある。単独で失敗しても、親ページの結果とは別に扱う";
                }
            }
        }

        private string Why(Lane l, SourceItem s, UnitResult u)
        {
            if (l.Kind == Lane.Existing) { return "指定された生成物の中に、この JSP に対応すると確認できた class がない"; }
            if (!l.Requested) { return l.StatusReason ?? l.Status; }
            if (!run.Options.Compile) { return "コンパイルを許可していない。必要条件: WAR を信頼する指定と JDK 21、または既存 class の取込"; }
            if (s.IsTag)
            {
                if (!Used(s.Key) && l.Status == "完了") { u.State = State.Excluded; return "どのページからも参照されていないため、コンパイルされない"; }
                return "このタグを使うページが、タグのコンパイルより前に失敗した";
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
            return string.Join("、", names.ToArray()) + " が異なる（値は 09_実行条件）";
        }

        /// <summary>版以外に違う条件を列挙する。差を単独の要因に帰属させないために使う。</summary>
        public static string Conditions(Lane a, Lane b)
        {
            if (a == null || b == null || (a.Engine == null && a.Kind != Lane.Existing) || (b.Engine == null && b.Kind != Lane.Existing)) { return "片側が未測定のため、条件を比較できない"; }
            if (a.Kind == Lane.Existing || b.Kind == Lane.Existing) { return "既存生成物を含むため、設定・JDK・取得段階の一致は確認できない（旧は" + a.Title + "、新は" + b.Title + "）"; }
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
            return d.Count == 0 ? "条件差なし（翻訳器・コンパイラ・設定・JDK・依存がすべて同じ）" : string.Join("／", d.ToArray());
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
                c.CompareNote = c.Old.LaneId == "old" && c.New.LaneId == "new" ? "比較可" : "比較可（既存生成物を含む）";
                c.DiffMain = c.New.MainBytes - c.Old.MainBytes;
                c.DiffService = c.New.ServiceBytes - c.Old.ServiceBytes;
                c.DiffMax = c.New.Max - c.Old.Max;
                string x = c.Old.MaxClass.Name + "." + c.Old.MaxMethod.Key;
                string y = c.New.MaxClass.Name + "." + c.New.MaxMethod.Key;
                c.MaxMoved = x == y ? "同じ" : "入替り: " + Short(c.Old) + " → " + Short(c.New);
            }
            else { c.CompareNote = "比較不能: " + (a == null ? b : (b == null ? a : a + "／" + b)); }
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
            if (u == null || u.State == State.NotMeasured) { return side + "は" + (lane != null && !lane.Requested ? "製品未指定" : "未測定"); }
            switch (u.State)
            {
                case State.Measured: return null;
                case State.TooLong: return side + "はメソッド長超過で class が得られない";
                case State.Failed: return side + "は失敗（" + (u.Diagnostics.Count > 0 ? u.Diagnostics[0].Category : "原因不明") + "）";
                case State.Partial: return side + "は部分測定（観測最大値のため差を出さない）";
                default: return side + "は" + u.State;
            }
        }

        private static bool Danger(UnitResult u) { return u != null && u.Level == Level.Danger; }
        private static bool Near(UnitResult u) { return u != null && u.Max.HasValue && Level.Rank(u.Level) >= 2; }
        private static bool Over(UnitResult u) { return u != null && u.State == State.TooLong; }
        private static bool Good(UnitResult u) { return u != null && u.State == State.Measured; }

        /// <summary>優先順位。製品どうし、参考どうしで別々に使う。</summary>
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
            c.RefReason = Reason(c.RefPriority, c.RefOld, c.RefNew, "8.1.0 対応構成", "8.1.9 対応構成", c.RefDiffMax);
        }

        private static string N(long? v) { return v.HasValue ? v.Value.ToString("N0", CultureInfo.InvariantCulture) : "—"; }

        private static string Method(UnitResult u)
        {
            Diagnostic d = u.Diagnostics.Find(delegate(Diagnostic x) { return x.Category == Classifier.MethodTooLong; });
            return d == null ? "" : (d.Method ?? "") + "（" + d.Id + "）";
        }

        private static string Reason(int p, UnitResult o, UnitResult n, string on, string nn, long? diff)
        {
            string delta = diff.HasValue ? "、" + on + "との差 " + diff.Value.ToString("+#,##0;-#,##0;0", CultureInfo.InvariantCulture) : "";
            switch (p)
            {
                case NewlyTooLong:
                    return on + "は成功（最大 " + N(o.Max) + "、残り " + N(o.Remaining) + "）、" + nn + "は " + Method(n) + " が上限超過";
                case OtherTooLong:
                {
                    UnitResult u = Over(n) ? n : o;
                    return (Over(n) ? nn : on) + "で " + Method(u) + " が上限超過" + (Over(o) && Over(n) ? "（" + on + "も超過）" : "");
                }
                case BecameDanger:
                    return on + "は" + o.Level + "、" + nn + "は危険（残り " + N(n.Remaining) + delta + "）";
                case NearLimit:
                {
                    UnitResult u = Near(n) ? n : o;
                    return (u == n ? nn : on) + "で" + u.Level + "（最大 " + N(u.Max) + "、残り " + N(u.Remaining) + delta + "）" + (u.State == State.Partial ? "。部分測定のため観測最大値" : "");
                }
                case Rest:
                {
                    UnitResult u = Good(n) ? n : o;
                    return (u == n ? nn : on) + "で通常（最大 " + N(u.Max) + "、残り " + N(u.Remaining) + delta + "）";
                }
                default:
                {
                    UnitResult u = n != null && n.State != State.NotMeasured ? n : (o != null && o.State != State.NotMeasured ? o : n ?? o);
                    if (u == null) { return "測定していない"; }
                    string side = u == n ? nn : on;
                    string extra = u == n && Near(o) ? "。" + on + "では" + o.Level + "（残り " + N(o.Remaining) + "）" : "";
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
}
