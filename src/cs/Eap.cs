using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace JspAudit
{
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
                e.Errors.Add("パスとして解釈できない: " + ex.Message);
                return e;
            }
            if (!Directory.Exists(e.Home)) { e.Errors.Add("フォルダーが存在しない: " + e.Home); return e; }
            e.ModulesDir = Path.Combine(e.Home, "modules");
            e.BootJar = Path.Combine(e.Home, "jboss-modules.jar");
            if (!Directory.Exists(e.ModulesDir)) { e.Errors.Add("modules フォルダーがない（EAP_HOME の直下を指定する）"); }
            if (!File.Exists(e.BootJar)) { e.Errors.Add("jboss-modules.jar がない（EAP_HOME の直下を指定する）"); }
            if (e.Errors.Count > 0) { return e; }
            e.ReadVersion();
            e.ReadModules();
            e.CheckManifest();
            if (e.Version == null) { e.Warnings.Add("製品版を判定できない（版不明として扱う）"); }
            else if (expected != null && !SameUpdate(e.Version, expected))
            {
                e.Warnings.Add("選択欄は " + expected + " だが、検出した版は " + e.Version);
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
                else if (Version != v) { Warnings.Add("製品メタデータどうしで版が一致しない: " + string.Join(" / ", found.ToArray()) + "（更新の途中、または別版のファイルが混入した可能性）"); break; }
            }
        }

        private void ReadModules()
        {
            string conf = Path.Combine(ModulesDir, "layers.conf");
            if (File.Exists(conf)) { Evidence.Add("modules/layers.conf: " + File.ReadAllText(conf).Trim().Replace("\r\n", " ").Replace('\n', ' ')); }
            List<string> roots = Roots();
            foreach (string r in roots) { if (r.IndexOf(".overlays", StringComparison.Ordinal) >= 0) { Evidence.Add("パッチのオーバーレイ: " + r.Substring(Home.Length + 1)); } }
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
                        Errors.Add(module + " の module.xml が JAR ではなく Maven 座標を参照している: " + e.GetAttribute("name") + "（thin サーバー構成には未対応）");
                        return null;
                    }
                }
                catch (XmlException ex) { Errors.Add(xml + " を解析できない: " + ex.Message); return null; }
                if (jars.Count == 0) { Errors.Add(module + " の module.xml に " + prefix + " の JAR がない"); return null; }
                if (!File.Exists(jars[0])) { Errors.Add("module.xml が指す JAR が存在しない: " + jars[0]); return null; }
                string[] all = Directory.GetFiles(Path.Combine(r, relative), prefix + "-*.jar");
                if (all.Length > 1)
                {
                    List<string> names = new List<string>();
                    foreach (string f in all) { names.Add(Path.GetFileName(f)); }
                    Warnings.Add("同じモジュールに複数の " + prefix + " がある（使われるのは module.xml の " + Path.GetFileName(jars[0]) + "）: " + string.Join(", ", names.ToArray()));
                }
                return jars[0];
            }
            Errors.Add("モジュール " + module + " が見つからない（この EAP_HOME では JSP をコンパイルできない）");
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
            if (actual != null && actual != m.Groups[1].Value)
            {
                Warnings.Add(artifact + " の版がインストール記録と違う（記録 " + m.Groups[1].Value + " / 実物 " + actual + "）。別版のファイルが混入した可能性がある");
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
            catch (InvalidDataException) { d["error"] = "ZIP として読めない"; }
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
            new string[] { "mapped-file", "true", "mappedfile", "あり（true はテンプレートの 1 行ごとに出力命令を生成する）" },
            new string[] { "trim-spaces", "false", "trimSpaces", "あり（空白だけのテンプレート文字列を出力しない）" },
            new string[] { "generate-strings-as-char-arrays", "false", "genStringAsCharArray", "あり（テンプレート文字列を static な char[] へ移す。<clinit> が大きくなる）" },
            new string[] { "optimize-scriptlets", "false", "optimizeScriptlets", "あり（式 <%= %> の中の文字列連結を分割して出力する）" },
            new string[] { "tag-pooling", "true", "enablePooling", "あり（カスタムタグの取得・解放の生成コードが変わる）" },
            new string[] { "source-vm", "1.8", "compilerSourceVM", "あり得る（言語水準）" },
            new string[] { "target-vm", "1.8", "compilerTargetVM", "あり得る（11 以上では内部クラスからの private 参照の生成方法が変わる）" },
            new string[] { "x-powered-by", "true", "xpoweredBy", "あり（応答ヘッダーを出す 1 文）" },
            new string[] { "error-on-use-bean-invalid-class-attribute", "false", "errorOnUseBeanInvalidClassAttribute", "なし（生成できない useBean を翻訳エラーにするかだけが変わる）" },
            new string[] { "java-encoding", "UTF8", "javaEncoding", "なし" },
            new string[] { "keep-generated", "true", "keepgenerated", "なし" },
            new string[] { "smap", "true", "", "なし（class 全体 bytes だけ増える）" },
            new string[] { "dump-smap", "false", "dumpSmap", "なし" },
            new string[] { "scratch-dir", null, "", "なし" },
            new string[] { "development", "false", "development", "なし" },
            new string[] { "check-interval", "0", "", "なし" },
            new string[] { "modification-test-interval", "4", "modificationTestInterval", "なし" },
            new string[] { "recompile-on-fail", "false", "recompileOnFail", "なし" },
            new string[] { "display-source-fragment", "true", "displaySourceFragment", "なし" },
            new string[] { "disabled", "false", "", "なし（true なら JSP 自体が無効）" }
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
            if (subsystems.Count == 0) { Notes.Add("undertow サブシステムが見つからない"); return; }
            if (subsystems.Count > 1) { Notes.Add("undertow サブシステムが " + subsystems.Count + " 個ある（domain.xml のプロファイル。先頭を使用）"); }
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
                Notes.Add("servlet-container \"" + name + "\" に jsp-config がない（製品既定を使う）");
                return;
            }
            Notes.Add("servlet-container \"" + name + "\" が見つからない（製品既定を使う）");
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
            if (Values.Count == 0) { Notes.Add("既知の JSP 属性が 1 つも見つからない（setting=jsp:read-resource(include-defaults=true) の出力を指定する）"); }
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
                        if (m.Success) { s.Value = m.Groups[1].Value; s.Note = "未解決の式。式に書かれた既定値を仮に採用"; }
                        else { s.Value = def; s.Note = "未解決の式。製品既定を仮に採用（実環境の値を確認する）"; }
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
                    if (original != "true") { s.Value = "true"; s.Note = "ツールによる変更: 証跡を残すため true（元の値 " + original + "。命令列には影響しない）"; }
                    break;
                case "scratch-dir":
                    s.Value = null;
                    s.Note = "ツールによる変更: 実行ごとの作業フォルダーを使う" + (original == null ? "" : "（元の値 " + original + "）");
                    break;
                case "check-interval":
                    s.Note = "適用しない（バックグラウンド再コンパイルの設定）";
                    s.Applied = false;
                    break;
                case "disabled":
                    s.Applied = false;
                    s.Note = original == "true" ? "この servlet-container では JSP が無効。計測のため有効とみなす" : "適用しない";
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
}
