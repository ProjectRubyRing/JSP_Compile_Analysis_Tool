using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace JspAudit
{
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
                "lanes", Lanes(), "comparisons", Comparisons(), "problems", Diagnostics(run.Problems));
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
                "maxTies", u.MaxTies, "area", u.Area, "failedTag", u.FailedTag, "ms", u.Millis, "contributions", parts, "includes", includes,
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
}
