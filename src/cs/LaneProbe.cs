using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace JspAudit
{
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
        /// <summary>製品の JspDefinition から読んだ既定値。公開版では null。</summary>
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
                    LaneRunner.WriteCommon(w, toolRoot, Lane);
                    foreach (string d in LaneRunner.Dependencies(toolRoot, Lane, null)) { LaneRunner.Put(w, "dep", d); }
                    LaneRunner.Put(w, "probe", "true");
                }
                JvmProcess j = new JvmProcess();
                j.JavaExe = Lane.JavaExe;
                j.WorkDir = dir;
                j.BootJar = Path.Combine(toolRoot, @"engine\helper\jspaudit-boot.jar");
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
                if (!Ok) { Error = MainError() ?? (j.Stopped ? "60 秒以内に応答しない" : FirstError(j.LogPath, j.ExitCode)); }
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
                if ((role == "translator" || role == "ecj" || role == "jsp-runtime") && Json.Str(c, "error") != null) { return role + " を読み込めない: " + Json.Str(c, "error"); }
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
}
