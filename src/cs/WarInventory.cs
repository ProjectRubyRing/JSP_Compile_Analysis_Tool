using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Xml;

namespace JspAudit
{
    /// <summary>jsp-property-group 1 個。</summary>
    public sealed class PropertyGroup
    {
        public string Origin;
        public List<string> Patterns = new List<string>();
        public string PageEncoding;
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
            }
            v.Finish();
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
                foreach (string n in e.Notes) { if (IsRelevant(e.Path)) { Problem("棚卸し", "/" + e.Path, n, null); } }
                if (e.Rejected != null)
                {
                    Problem("棚卸し", e.Path, e.Rejected, "このエントリは展開・翻訳に使わない。WAR の作り方を確認する");
                    if (Kind(e.Path) != null) { AddItem("WAR", e, null, null).UnitReason = "対象外: " + e.Rejected; }
                    continue;
                }
                if (e.Path.EndsWith(".war", StringComparison.OrdinalIgnoreCase)) { NestedWars.Add(e.Path); }
                if (e.Path.StartsWith("WEB-INF/classes/", StringComparison.Ordinal)) { classes.Add(e); }
                else if (IsLib(e.Path)) { libs.Add(e); }
                try { ReadWebEntry(a, e, cancel); }
                catch (InvalidDataException ex) { Problem("棚卸し", "/" + e.Path, "読み取れない: " + ex.Message, "WAR を作り直すか、転送時の破損を確認する"); }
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
                    s.Notes.Add("同じ Web パスを " + first.Display + " が先に提供するため使われない");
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
                    catch (InvalidDataException ex) { Problem("棚卸し", "/" + e.Path, "読み取れない: " + ex.Message, null); }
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
                Problem("棚卸し", "/" + e.Path, "JAR を読めない: " + ex.Message, "JAR が壊れていないか確認する。この JAR のクラスとタグは使われない");
            }
        }

        private void ReadJar(Archive jar, string container, CancellationToken cancel)
        {
            foreach (string p in jar.Problems) { if (p.IndexOf("META-INF/", StringComparison.Ordinal) >= 0) { Problem("棚卸し", container, p, null); } }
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
                            Problem("棚卸し", web, "複数の JAR が同じ Web パスを提供している: " + winner.Display + " / " + s.Display,
                                "EAP はどちらを使うかを保証しない（HashSet で保持するため）。片方を取り除くか、実サーバーで確認する");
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
            catch (InvalidDataException ex) { Problem("棚卸し", e.Path, "事前コンパイル済み class を読めない: " + ex.Message, null); return; }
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
            catch (XmlException ex) { Problem("棚卸し", display, "XML を解析できない: " + ex.Message, "XML の書式を直す"); }
            catch (InvalidDataException ex) { Problem("棚卸し", display, "読み取れない: " + ex.Message, null); }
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
                foreach (XmlElement g in Children(dep, "exclude-subsystems")) { Web.Notes.Add(origin + ": exclude-subsystems の指定がある（依存モジュールの差として再現しない）"); break; }
                foreach (XmlElement g in Children(dep, "local-last"))
                {
                    if (g.GetAttribute("value") == "true") { Web.Notes.Add(origin + ": local-last=\"true\" の指定がある（クラスローダーの順序として再現しない）"); }
                }
                foreach (XmlElement g in Children(dep, "resources"))
                {
                    foreach (XmlElement r in Children(g, "resource-root")) { Web.Notes.Add(origin + ": resource-root " + r.GetAttribute("path") + " の指定がある（必要なら追加依存 JAR で補う）"); }
                }
            }
            foreach (XmlElement s in Children(d.DocumentElement, "sub-deployment")) { Web.Notes.Add(origin + ": sub-deployment の指定がある（WAR 単体では使わない）"); break; }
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

        public static bool Matches(string pattern, string path)
        {
            if (pattern == path) { return true; }
            if (pattern.EndsWith("/*", StringComparison.Ordinal))
            {
                string dir = pattern.Substring(0, pattern.Length - 1);
                return path.StartsWith(dir, StringComparison.Ordinal);
            }
            if (pattern.StartsWith("*.", StringComparison.Ordinal)) { return path.EndsWith(pattern.Substring(1), StringComparison.Ordinal); }
            return false;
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

        private void Finish()
        {
            List<KeyValuePair<string, string>> extra = ExtraMappings();
            foreach (SourceItem s in Items)
            {
                if (s.UnitReason != null) { continue; }
                if (s.HiddenBy != null) { s.UnitReason = "対象外: " + s.HiddenBy + " に隠されている"; continue; }
                if (s.IsTag) { s.UnitReason = "タグファイル（利用するページの翻訳時にコンパイルされる）"; continue; }
                if (s.WebPath == null) { s.UnitReason = "対象外: 単独では翻訳されない資源"; continue; }
                if (s.Kind == "JSP" || s.Kind == "JSPX") { s.IsPage = true; s.UnitReason = "拡張子が JSP サーブレットの既定マッピング（*.jsp / *.jspx）に一致"; }
                else
                {
                    foreach (KeyValuePair<string, string> m in extra)
                    {
                        if (Matches(m.Key, s.WebPath)) { s.IsPage = true; s.UnitReason = m.Value; break; }
                    }
                    if (!s.IsPage) { s.UnitReason = "対象外: 単独翻訳の対象にならない断片（取込元の親ページで計測）"; }
                }
            }
            foreach (KeyValuePair<string, ArchiveEntry> f in knownFiles)
            {
                string reason = null;
                string servlet;
                if (Web.JspFiles.TryGetValue(f.Key, out servlet)) { reason = "web.xml の jsp-file（servlet-name " + servlet + "）"; }
                else
                {
                    foreach (KeyValuePair<string, string> m in extra)
                    {
                        if (m.Key != "/*" && !f.Key.StartsWith("/WEB-INF/", StringComparison.Ordinal) && !f.Key.StartsWith("/META-INF/", StringComparison.Ordinal)
                            && Matches(m.Key, f.Key) && !BinaryAssets.Contains(Extension(f.Key))) { reason = m.Value; break; }
                    }
                }
                if (reason == null) { continue; }
                SourceItem s = AddItem("WAR", f.Value, f.Key, null);
                s.IsPage = true;
                s.UnitReason = reason;
                if (servlet != null && !extra.Exists(delegate(KeyValuePair<string, string> m) { return Matches(m.Key, s.WebPath); }))
                {
                    s.JspFileServlet = servlet;
                    s.UnitReason += "。EAP はサーバーの JSP 設定を適用せず、Jastow の既定値とこの servlet の init-param で翻訳する（同じ条件で測定）";
                }
            }
            foreach (string j in Web.JspFiles.Keys)
            {
                SourceItem page = FindWeb(j);
                if (page != null && page.IsPage && page.JspFileServlet == null) { page.UnitReason += "。web.xml の jsp-file（servlet-name " + Web.JspFiles[j] + "）からも使われる。先にそちらから翻訳されると、サーバーの JSP 設定ではなく Jastow の既定値になる"; }
                if (page == null) { Problem("棚卸し", j, "web.xml の jsp-file が WAR 内に無い（servlet-name " + Web.JspFiles[j] + "）", "パスと大小文字を確認する"); }
            }
            ScanPassive();
            Items.Sort(delegate(SourceItem x, SourceItem y)
            {
                int c = string.CompareOrdinal(x.Container == "WAR" ? "" : x.Container, y.Container == "WAR" ? "" : y.Container);
                return c != 0 ? c : string.CompareOrdinal(x.EntryPath, y.EntryPath);
            });
            for (int i = 0; i < Items.Count; i++) { Items[i].Id = "S" + (i + 1).ToString("D5", CultureInfo.InvariantCulture); }
        }

        private void ScanPassive()
        {
            foreach (KeyValuePair<SourceItem, byte[]> p in scans)
            {
                SourceItem s = p.Key;
                string fallback = null;
                if (s.WebPath != null)
                {
                    foreach (PropertyGroup g in Web.Groups)
                    {
                        bool hit = false;
                        foreach (string u in g.Patterns) { hit |= Matches(u, s.WebPath); }
                        if (!hit) { continue; }
                        if (g.PageEncoding != null) { fallback = g.PageEncoding; }
                        if (s.IsPage)
                        {
                            foreach (string x in g.Prelude) { AddPassive(s, IncludeRel.Prelude, x, null, g.Origin + " の include-prelude"); }
                            foreach (string x in g.Coda) { AddPassive(s, IncludeRel.Coda, x, null, g.Origin + " の include-coda"); }
                        }
                    }
                }
                s.ConfigEncoding = fallback;
                JspScanner j = JspScanner.Scan(p.Value, fallback, s.Kind == "JSPX" || s.Kind.Contains("TAGX"));
                s.Bom = j.Bom;
                s.DeclaredEncoding = j.DeclaredEncoding;
                foreach (JspScanner.Found f in j.Items)
                {
                    if (f.Kind != "tagdir") { AddPassive(s, f.Kind, f.Value, f.Line, "受動走査（推定）"); }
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
            if (JspScanner.IsRuntimeExpression(spec)) { r.Resolution = "実行時に決まるため解決不能"; }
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
            foreach (IncludeRel r in Passive)
            {
                if (r.Kind != IncludeRel.Static || r.Child == null) { continue; }
                List<IncludeRel> l;
                if (!edges.TryGetValue(r.Parent, out l)) { edges[r.Parent] = l = new List<IncludeRel>(); }
                l.Add(r);
            }
            foreach (string start in new List<string>(edges.Keys)) { Walk(start, edges, new List<string>(), new HashSet<string>(StringComparer.Ordinal), start); }
        }

        private void Walk(string at, Dictionary<string, List<IncludeRel>> edges, List<string> path, HashSet<string> done, string start)
        {
            int seen = path.IndexOf(at);
            if (seen >= 0)
            {
                List<string> loop = path.GetRange(seen, path.Count - seen);
                loop.Add(at);
                if (!cycles.ContainsKey(start)) { cycles[start] = string.Join(" → ", loop.ToArray()); }
                return;
            }
            if (!done.Add(at)) { return; }
            path.Add(at);
            List<IncludeRel> l;
            if (edges.TryGetValue(at, out l))
            {
                foreach (IncludeRel r in l)
                {
                    if (path.Contains(r.Child)) { r.Resolution = "循環（" + r.Child + " に戻る）"; }
                    Walk(r.Child, edges, path, done, start);
                }
            }
            path.RemoveAt(path.Count - 1);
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
}
