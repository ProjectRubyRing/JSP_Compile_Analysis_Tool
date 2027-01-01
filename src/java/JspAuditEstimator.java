/*
 * 憶測モードの処理。JDK の javac で JSP のメソッド長を推定する。
 *
 *   1. JSP を読み、Jastow が書き出すものと同じ形の Java ソースを組み立てる（同じ命令の並びになることを目標にした、独自の実装）
 *   2. Servlet・JSP・EL・JSTL などの API は、宣言だけの代用品を作ってコンパイルする（下の Stubs。中身がないので実行はできない）
 *   3. JDK の javac でコンパイルし、できた class の code_length を親プロセスが読む
 *
 * 実際の EAP では ECJ を使うため、推定値と実測値には JSP の書き方に応じて差が生じる。
 * 組み立てる Java の形は、Jastow（Apache Tomcat Jasper が元。Apache License 2.0）が書き出すものに合わせている。
 * このファイルは、測定のときに利用者の JDK でコンパイルする（JspAuditCore.cs の HelperBuilder）。job とイベントの書式は JspAuditHelper と同じ。
 *
 * このファイルの中の並び
 *   JspAuditEstimator  入口。job の読取り、並列実行、同じ Java になった条件の結果の使い回し、進捗イベント
 *   Unit               1 ページ・1 タグファイルの翻訳からコンパイルまで
 *   War, WebXml, Xml   WAR の中身、web.xml の jsp-config、XML の読取り
 *   Taglibs            TLD、タグファイル、JSTL の定義
 *   Node, Page         構文木と、ページ全体の設定
 *   Parser, XmlParser  標準構文と XML 構文（JSPX）の解析
 *   El                 EL の切出しと関数の対応表
 *   Analyzer           翻訳前の下準備（テキストの連結、スクリプトレットの有無、変数の宣言位置）
 *   Generator, Out     Java ソースの組立てと、JSP の行との対応
 *   Javac, Unused      コンパイルと診断の分類、読まれない変数の除去
 *   Reshape, ClassPatch  javac の class を ECJ の形へ寄せる、SMAP の付加
 *   Stubs              API の宣言だけの代用品と、JSTL のタグの一覧
 */
package jspaudit;

import java.beans.IntrospectionException;
import java.beans.Introspector;
import java.beans.PropertyDescriptor;
import java.io.ByteArrayInputStream;
import java.io.ByteArrayOutputStream;
import java.io.DataInputStream;
import java.io.DataOutputStream;
import java.io.File;
import java.io.FileDescriptor;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.PrintStream;
import java.io.StringReader;
import java.io.StringWriter;
import java.lang.reflect.Constructor;
import java.lang.reflect.Modifier;
import java.net.URL;
import java.net.URLClassLoader;
import java.nio.charset.Charset;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayDeque;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collections;
import java.util.Deque;
import java.util.HashMap;
import java.util.HashSet;
import java.util.Hashtable;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;
import java.util.jar.JarEntry;
import java.util.jar.JarFile;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

import com.sun.source.tree.AssignmentTree;
import com.sun.source.tree.BlockTree;
import com.sun.source.tree.BreakTree;
import com.sun.source.tree.CaseTree;
import com.sun.source.tree.ClassTree;
import com.sun.source.tree.CompilationUnitTree;
import com.sun.source.tree.DoWhileLoopTree;
import com.sun.source.tree.ExpressionStatementTree;
import com.sun.source.tree.ExpressionTree;
import com.sun.source.tree.IdentifierTree;
import com.sun.source.tree.IfTree;
import com.sun.source.tree.LambdaExpressionTree;
import com.sun.source.tree.LiteralTree;
import com.sun.source.tree.MemberReferenceTree;
import com.sun.source.tree.MemberSelectTree;
import com.sun.source.tree.MethodInvocationTree;
import com.sun.source.tree.MethodTree;
import com.sun.source.tree.NewArrayTree;
import com.sun.source.tree.NewClassTree;
import com.sun.source.tree.StatementTree;
import com.sun.source.tree.Tree;
import com.sun.source.tree.VariableTree;
import com.sun.source.util.JavacTask;
import com.sun.source.util.SourcePositions;
import com.sun.source.util.TreeScanner;
import com.sun.source.util.Trees;

import javax.tools.Diagnostic;
import javax.tools.DiagnosticCollector;
import javax.tools.JavaCompiler;
import javax.tools.JavaFileObject;
import javax.tools.StandardJavaFileManager;
import javax.tools.ToolProvider;
import javax.xml.parsers.SAXParserFactory;

import org.xml.sax.Attributes;
import org.xml.sax.InputSource;
import org.xml.sax.Locator;
import org.xml.sax.SAXException;
import org.xml.sax.SAXParseException;
import org.xml.sax.XMLReader;
import org.xml.sax.ext.DefaultHandler2;

/** 憶測モードの入口。job で指定された JSP を並列に処理し、結果を 1 行 1 JSON で標準出力へ書く。 */
public final class JspAuditEstimator {

    static final String CAT_TOO_LONG = "メソッド長超過";
    static final String CAT_STRING = "文字列定数の長さ制限";
    static final String CAT_POOL = "定数プールの上限";
    static final String CAT_STRUCTURE = "その他のクラス構造上限";
    static final String CAT_SYNTAX = "構文エラー";
    static final String CAT_DEPENDENCY = "依存不足・型の解決失敗";
    static final String CAT_TLD = "TLD・タグ定義";
    static final String CAT_ENCODING = "エンコード";
    static final String CAT_INCLUDE = "取込先の解決失敗";
    static final String CAT_CYCLE = "取込の循環";
    static final String CAT_SEMANTIC = "Java の記述エラー（構文以外）";
    static final String CAT_OTHER = "その他";

    private final Map<String, List<String>> job;
    private final PrintStream events;
    private File shared;
    War war;
    WebXml web;
    Taglibs taglibs;
    ClassLoader loader;
    List<File> classPath;
    private final Map<String, Lane> lanes = new LinkedHashMap<>();
    /** 「キー TAB 生成 Java の値」 → 前の条件での結果。条件が変わっても、同じ Java からは同じ class ができる。 */
    private final Map<String, Past> past = new ConcurrentHashMap<>();
    /** 別の JVM で先に測った条件の生成物。[条件, キー, Java, SMAP]。まだ読んでいないものだけを持つ。 */
    private final Map<String, List<String[]>> earlier = new ConcurrentHashMap<>();
    /** JSP に書かれたコードに型の間違いがないことを、どれかの条件で確かめたページとタグ。 */
    private final Set<String> checked = ConcurrentHashMap.newKeySet();
    /** 明細を求めず、前の条件と同じ結果なら、その条件の名前だけを返すか。 */
    private boolean brief;

    /** 1 つの条件（版と JSP 設定）。 */
    static final class Lane {
        final String id;
        /** 出力先のフォルダー名。条件が 1 つだけなら null。 */
        final String folder;
        /** 8.1.9 の書き方（カスタムタグの後始末を 2 か所に出力する）で組み立てるか。 */
        final boolean doubleCleanup;
        final List<String> init = new ArrayList<>();
        /** タグファイル（key）→ 単独のコンパイル結果。 */
        final Map<String, Unit> tagUnits = new ConcurrentHashMap<>();

        Lane(String id, String version, String folder) {
            this.id = id;
            this.folder = folder;
            this.doubleCleanup = "8.1.9".equals(version);
        }

        File dir(File scratch) {
            return folder == null ? scratch : new File(scratch, folder);
        }
    }

    /** 前の条件での結果。別の JVM で測ったものなら unit は null（成功したものだけを使う）。 */
    static final class Past {
        final String lane;
        final Unit unit;

        Past(String lane, Unit unit) {
            this.lane = lane;
            this.unit = unit;
        }
    }

    private JspAuditEstimator(Map<String, List<String>> job, PrintStream events) {
        this.job = job;
        this.events = events;
    }

    public static void main(String[] args) throws Exception {
        PrintStream events = new PrintStream(new FileOutputStream(FileDescriptor.out), true, StandardCharsets.US_ASCII);
        System.setOut(System.err);
        int code;
        try {
            code = new JspAuditEstimator(readJob(Path.of(args[0])), events).run();
        } catch (OutOfMemoryError e) {
            code = 5;
        } catch (Throwable t) {
            t.printStackTrace(System.err);
            code = 4;
        }
        events.flush();
        System.err.flush();
        // WAR のクラス（TagExtraInfo）が残したスレッドに引きずられないよう、明示的に終了する
        Runtime.getRuntime().halt(code);
    }

    private int run() throws Exception {
        if (ToolProvider.getSystemJavaCompiler() == null) {
            throw new IllegalStateException("javac がない Java（JRE）が指定されている。JDK を指定する: " + System.getProperty("java.home"));
        }
        shared = new File(one("shared"));
        File api = Stubs.prepare(new File(one("stubs")), new File(shared, "api"));
        String version = System.getProperty("java.version");
        emit(map("ev", "engine",
            "java", map("version", version, "runtime", System.getProperty("java.runtime.version"), "vendor", System.getProperty("java.vendor"),
                "vendorVersion", System.getProperty("java.vendor.version"), "vm", System.getProperty("java.vm.name"), "home", System.getProperty("java.home"),
                "encoding", System.getProperty("file.encoding"), "locale", String.valueOf(Locale.getDefault()),
                "maxMemory", Runtime.getRuntime().maxMemory(), "arch", System.getProperty("os.arch")),
            "jastowVersion", "使わない（同じ形の Java を独自に組立て）", "ecjVersion", "使わない（javac " + version + "）", "undertowVersion", "使わない",
            "classes", List.of(), "appView", List.of(), "resolved", List.of(), "unresolved", List.of(), "moduleFinder", null));
        if (!list("probe").isEmpty()) {
            emit(map("ev", "end", "done", 0));
            return 0;
        }

        for (String s : list("lane")) {
            String[] p = s.split("\t", -1);
            lanes.put(p[0], new Lane(p[0], p[1], list("lane").size() == 1 ? null : String.valueOf(lanes.size())));
        }
        brief = !list("brief").isEmpty();
        for (String s : list("earlier")) {
            String[] p = s.split("\t", -1);
            earlier.computeIfAbsent(p[1], k -> new ArrayList<>()).add(p);
            checked.add(p[1]);
        }
        war = new War(Path.of(one("resources")));
        web = new WebXml(war);
        List<URL> urls = new ArrayList<>();
        List<File> jars = new ArrayList<>();
        for (String j : list("appJar")) {
            jars.add(new File(j));
        }
        // WAR に JSTL などの実物が入っていればそれを使い、無いものだけを代用品で補う。API は常に代用品が先
        List<File> path = new ArrayList<>(List.of(new File(api, "api.jar")));
        path.addAll(jars);
        path.add(new File(api, "jstl.jar"));
        for (File f : path) {
            urls.add(f.toURI().toURL());
        }
        loader = new URLClassLoader(urls.toArray(new URL[0]), ClassLoader.getPlatformClassLoader());
        classPath = List.copyOf(path);
        taglibs = new Taglibs(this, list("extraJar"));
        emit(map("ev", "webapp", "servletVersion", web.version(), "versionBasis", web.versionBasis, "metadataComplete", web.metadataComplete,
            "jspConfig", web.hasJspConfig, "groups", web.describe(), "tlds", taglibs.report(), "notes", web.notes, "problems", taglibs.problems));

        for (String s : list("init")) {
            int tab = s.indexOf('\t');
            lanes.get(s.substring(0, tab)).init.add(s.substring(tab + 1));
        }
        // jsp-file のサーブレット名（通常のページでは空） → ページ → そのページを処理する条件
        Map<String, Map<String, List<Lane>>> work = new LinkedHashMap<>();
        for (String s : list("unit")) {
            String[] p = s.split("\t", 3);
            work.computeIfAbsent(p[1], k -> new LinkedHashMap<>()).computeIfAbsent(p[2], k -> new ArrayList<>()).add(lanes.get(p[0]));
        }
        Map<String, List<String>> named = new HashMap<>();
        for (String s : list("namedInit")) {
            int tab = s.indexOf('\t');
            named.computeIfAbsent(s.substring(0, tab), k -> new ArrayList<>()).add(s.substring(tab + 1));
        }
        File scratch = new File(one("scratch"));
        int count = 0;
        for (Map.Entry<String, Map<String, List<Lane>>> e : work.entrySet()) {
            String servlet = e.getKey().isEmpty() ? null : e.getKey();
            compileAll(servlet, named.getOrDefault(e.getKey(), List.of()), e.getValue(), scratch, servlet == null ? "p" : "n" + count);
            count += e.getValue().size();
        }
        emit(map("ev", "end", "done", count));
        return 0;
    }

    /**
     * 同じ種類のページを、条件ごとに処理する。並列化はページ単位で行い、1 ページの全条件は 1 つのスレッドで順に処理する。
     * Windows で同じファイル名になる（大小文字だけが違う）ページは、別の出力先に分ける。
     */
    private void compileAll(String servlet, List<String> init, Map<String, List<Lane>> uris, File scratch, String folder) throws Exception {
        Map<Lane, Options> options = new HashMap<>();
        for (Lane lane : lanes.values()) {
            if (uris.values().stream().anyMatch(l -> l.contains(lane))) {
                Options o = new Options(servlet == null ? lane.init : init);
                options.put(lane, o);
                emit(o.describe(lane.id, servlet));
            }
        }
        Map<String, Integer> used = new HashMap<>();
        ExecutorService pool = Executors.newFixedThreadPool(Math.max(1, Integer.parseInt(one("threads"))));
        List<Future<?>> futures = new ArrayList<>();
        for (Map.Entry<String, List<Lane>> e : uris.entrySet()) {
            List<Unit> units = new ArrayList<>();
            for (Lane lane : e.getValue()) {
                Unit u = Unit.page(this, lane, options.get(lane), e.getKey(), null);
                int n = used.merge(lane.id + "\t" + u.className.toLowerCase(Locale.ENGLISH), 1, Integer::sum);
                u.dir = new File(new File(lane.dir(scratch), folder), "b" + n);
                units.add(u);
            }
            futures.add(pool.submit(() -> units.forEach(this::compile)));
        }
        pool.shutdown();
        for (Future<?> f : futures) {
            f.get();
        }
    }

    private void compile(Unit u) {
        emit(map("ev", "start", "lane", u.lane.id, "uri", u.uri));
        u.compile();
        // 使っているタグファイルを（そこから使われるものも含めて）コンパイルし、失敗があれば、このページも失敗として扱う
        String failed = compileTags(u);
        if (failed != null && u.phase != null && !"init".equals(u.phase)) {
            u.failedTag = failed;
            u.ok = false;
            u.same = null;
            Unit t = u.lane.tagUnits.get(failed);
            u.diags.clear();
            u.diags.addAll(t.diags);
            u.exception = t.exception;
        }
        finish(u);
    }

    /** 結果を出し、後の条件で使えるように覚える。ほかの条件がこの結果を指すとき、親プロセスが必ず先に受け取っているよう、この順にする。 */
    private void finish(Unit u) {
        emit(u.toEvent());
        if (u.digest != null && u.same == null && u.failedTag == null) {
            past.putIfAbsent(u.key() + "\t" + u.digest, new Past(u.lane.id, u));
        }
    }

    /** 生成された Java と SMAP が同じだった、前の条件の結果。なければ null。 */
    Past same(Unit u, String source, String smap) throws IOException {
        // javac の版の指定も結果に効く
        String options = u.options.source + "\t" + u.options.target;
        u.digest = digest(source, smap, options);
        // 先に測った条件の生成物は、そのページに初めて当たったときに読む。読み終わるまで、同じキーのほかのスレッドは待つ
        earlier.computeIfPresent(u.key(), (key, list) -> {
            for (String[] p : list) {
                try {
                    String digest = digest(Files.readString(Path.of(p[2])), p[3].isEmpty() ? null : Files.readString(Path.of(p[3])), options);
                    past.putIfAbsent(key + "\t" + digest, new Past(p[0], null));
                } catch (IOException e) {
                    // 読めなければ、このページは普通にコンパイルする
                }
            }
            return null;
        });
        return past.get(u.key() + "\t" + u.digest);
    }

    private static String digest(String source, String smap, String options) throws IOException {
        try {
            java.security.MessageDigest md = java.security.MessageDigest.getInstance("SHA-256");
            for (String s : new String[] {source, smap == null ? "" : smap, options}) {
                md.update(s.getBytes(StandardCharsets.UTF_8));
                md.update((byte) 0);
            }
            return new java.math.BigInteger(1, md.digest()).toString(16);
        } catch (java.security.NoSuchAlgorithmException e) {
            throw new IOException(e);
        }
    }

    private String compileTags(Unit u) {
        String failed = null;
        Deque<TagFile> queue = new ArrayDeque<>(u.tagFiles.values());
        Set<String> seen = new HashSet<>();
        while (!queue.isEmpty()) {
            TagFile f = queue.poll();
            if (!seen.add(f.key)) {
                continue;
            }
            Unit t = u.lane.tagUnits.computeIfAbsent(f.key, k -> Unit.tag(this, u.lane, u.options, f, new File(u.lane.dir(new File(one("scratch"))), "tags")));
            t.compileOnce(this);
            if (!t.ok && failed == null) {
                failed = f.key;
            }
            queue.addAll(t.tagFiles.values());
        }
        return failed;
    }

    // ---- job とイベント ----

    /** 1 行 = 「キー TAB 値」。値の \\ \t \n \r は逆斜線で表す。 */
    private static Map<String, List<String>> readJob(Path file) throws IOException {
        Map<String, List<String>> out = new LinkedHashMap<>();
        for (String line : Files.readAllLines(file, StandardCharsets.UTF_8)) {
            int tab = line.indexOf('\t');
            if (tab <= 0 || line.charAt(0) == '#') {
                continue;
            }
            StringBuilder b = new StringBuilder();
            for (int i = tab + 1; i < line.length(); i++) {
                char c = line.charAt(i);
                if (c == '\\' && i + 1 < line.length()) {
                    char n = line.charAt(++i);
                    b.append(n == 't' ? '\t' : n == 'n' ? '\n' : n == 'r' ? '\r' : n);
                } else {
                    b.append(c);
                }
            }
            out.computeIfAbsent(line.substring(0, tab), k -> new ArrayList<>()).add(b.toString());
        }
        return out;
    }

    private List<String> list(String key) {
        return job.getOrDefault(key, List.of());
    }

    private String one(String key) {
        List<String> v = list(key);
        if (v.size() != 1) {
            throw new IllegalArgumentException("job: " + key + " must appear exactly once");
        }
        return v.get(0);
    }

    static Map<String, Object> map(Object... kv) {
        Map<String, Object> m = new LinkedHashMap<>();
        for (int i = 0; i + 1 < kv.length; i += 2) {
            m.put((String) kv[i], kv[i + 1]);
        }
        return m;
    }

    void emit(Map<String, Object> event) {
        StringBuilder b = new StringBuilder(256);
        json(b, event);
        synchronized (events) {
            events.print(b.append('\n'));
            events.flush();
        }
    }

    private static final char[] HEX = "0123456789abcdef".toCharArray();

    private static void json(StringBuilder b, Object v) {
        if (v == null || v instanceof Number || v instanceof Boolean) {
            b.append(v);
        } else if (v instanceof Map) {
            b.append('{');
            String sep = "";
            for (Map.Entry<?, ?> e : ((Map<?, ?>) v).entrySet()) {
                b.append(sep);
                json(b, String.valueOf(e.getKey()));
                b.append(':');
                json(b, e.getValue());
                sep = ",";
            }
            b.append('}');
        } else if (v instanceof Iterable) {
            b.append('[');
            String sep = "";
            for (Object o : (Iterable<?>) v) {
                b.append(sep);
                json(b, o);
                sep = ",";
            }
            b.append(']');
        } else {
            b.append('"');
            String s = v.toString();
            for (int i = 0; i < s.length(); i++) {
                char c = s.charAt(i);
                if (c == '"' || c == '\\') {
                    b.append('\\').append(c);
                } else if (c < 0x20 || c > 0x7e) {
                    b.append("\\u").append(HEX[c >> 12]).append(HEX[c >> 8 & 15]).append(HEX[c >> 4 & 15]).append(HEX[c & 15]);
                } else {
                    b.append(c);
                }
            }
            b.append('"');
        }
    }

    // ---- 名前の付け方（Jastow の規則と同じ結果になるようにする） ----

    private static final Set<String> KEYWORDS = new HashSet<>(Arrays.asList(("abstract assert boolean break byte case catch char class const continue default do double else "
        + "enum extends final finally float for goto if implements import instanceof int interface long native new package private protected public return short static strictfp "
        + "super switch synchronized this throw throws transient try void volatile while").split(" ")));

    static String identifier(String s, boolean dotToUnderscore) {
        StringBuilder b = new StringBuilder();
        if (!Character.isJavaIdentifierStart(s.charAt(0))) {
            b.append('_');
        }
        for (char c : s.toCharArray()) {
            if (Character.isJavaIdentifierPart(c) && (c != '_' || !dotToUnderscore)) {
                b.append(c);
            } else if (c == '.' && dotToUnderscore) {
                b.append('_');
            } else {
                b.append(String.format("_%04x", (int) c));
            }
        }
        return KEYWORDS.contains(b.toString()) ? b.append('_').toString() : b.toString();
    }

    static String identifier(String s) {
        return identifier(s, true);
    }

    /** 「/a/b c.jsp」のようなパスを、区切りごとに識別子へ直して「.」でつなぐ。 */
    static String packageName(String path) {
        StringBuilder b = new StringBuilder();
        for (String p : path.split("/")) {
            if (!p.isEmpty()) {
                b.append(b.length() == 0 ? "" : ".").append(identifier(p));
            }
        }
        return b.toString();
    }

    static String quote(String s) {
        if (s == null) {
            return "null";
        }
        StringBuilder b = new StringBuilder(s.length() + 2).append('"');
        for (int i = 0; i < s.length(); i++) {
            char c = s.charAt(i);
            switch (c) {
                case '"': b.append("\\\""); break;
                case '\\': b.append("\\\\"); break;
                case '\n': b.append("\\n"); break;
                case '\r': b.append("\\r"); break;
                case '\t': b.append("\\t"); break;
                default: b.append(c); break;
            }
        }
        return b.append('"').toString();
    }

    static String resolve(String base, String path) {
        String p = path.startsWith("/") ? path : base.substring(0, base.lastIndexOf('/') + 1) + path;
        Deque<String> parts = new ArrayDeque<>();
        for (String s : p.split("/")) {
            if (s.isEmpty() || s.equals(".")) {
                continue;
            }
            if (!s.equals("..")) {
                parts.addLast(s);
            } else if (parts.pollLast() == null) {
                return null;
            }
        }
        return "/" + String.join("/", parts);
    }

    /** 翻訳を続けられない JSP の誤り。 */
    static final class JspError extends RuntimeException {
        private static final long serialVersionUID = 1L;
        final String category;
        final String file;
        final int line;

        JspError(String category, String file, int line, String message) {
            super(message);
            this.category = category;
            this.file = file;
            this.line = line;
        }

        JspError(String category, Node at, String message) {
            this(category, at == null ? null : at.file, at == null ? 0 : at.line, message);
        }
    }

    /** JspServlet の初期化パラメーターとして渡された JSP 設定。 */
    static final class Options {
        final Map<String, String> init = new HashMap<>();
        final boolean mappedFile;
        final boolean trimSpaces;
        final boolean charArrays;
        final boolean splitExpressions;
        final boolean pooling;
        final boolean poweredBy;
        final boolean smap;
        final String source;
        final String target;

        Options(List<String> params) {
            for (String s : params) {
                int eq = s.indexOf('=');
                init.put(s.substring(0, eq), s.substring(eq + 1));
            }
            mappedFile = flag("mappedfile", true);
            trimSpaces = flag("trimSpaces", false);
            charArrays = flag("genStringAsCharArray", false);
            splitExpressions = flag("optimizeScriptlets", false);
            pooling = flag("enablePooling", true);
            poweredBy = flag("xpoweredBy", false);
            smap = !flag("suppressSmap", false);
            source = init.getOrDefault("compilerSourceVM", "1.8");
            target = init.getOrDefault("compilerTargetVM", "1.8");
        }

        private boolean flag(String name, boolean otherwise) {
            String v = init.get(name);
            return v == null ? otherwise : v.equalsIgnoreCase("true");
        }

        Map<String, Object> describe(String lane, String servlet) {
            return map("ev", "options", "lane", lane, "servlet", servlet, "mapped-file", mappedFile, "trim-spaces", trimSpaces, "generate-strings-as-char-arrays", charArrays,
                "optimize-scriptlets", splitExpressions, "tag-pooling", pooling, "java-encoding", "UTF8", "source-vm", source, "target-vm", target,
                "keep-generated", true, "smap", smap, "x-powered-by", poweredBy);
        }
    }

    // ================================================================================================
    // Unit: 1 ページ・1 タグファイル
    // ================================================================================================

    static final class Unit {
        final JspAuditEstimator tool;
        final Lane lane;
        final Options options;
        final String uri;
        final TagFile tag;
        final String packageName;
        final String className;
        File dir;
        String phase = "init";
        boolean ok;
        String exception;
        String failedTag;
        /** 生成された Java が同じだった、前の条件。コンパイルしたときは null。 */
        String same;
        /** 生成された Java の内容を表す値。コンパイルに進まなければ null。 */
        String digest;
        private boolean finished;
        private long millis;
        private File java;
        private File smap;
        final List<String> classes = new ArrayList<>();
        final List<Object> diags = new ArrayList<>();
        final List<Object> includes = new ArrayList<>();
        private final Map<String, Map<String, Object>> tags = new LinkedHashMap<>();
        /** このページが直接使うタグファイル。 */
        final Map<String, TagFile> tagFiles = new LinkedHashMap<>();

        private Unit(JspAuditEstimator tool, Lane lane, Options options, String uri, TagFile tag, String fqcn) {
            this.tool = tool;
            this.lane = lane;
            this.options = options;
            this.uri = uri;
            this.tag = tag;
            int dot = fqcn.lastIndexOf('.');
            packageName = fqcn.substring(0, dot);
            className = fqcn.substring(dot + 1);
        }

        static Unit page(JspAuditEstimator tool, Lane lane, Options options, String uri, TagFile tag) {
            int slash = uri.lastIndexOf('/');
            String pkg = packageName(uri.substring(0, slash + 1));
            return new Unit(tool, lane, options, uri, tag, "org.apache.jsp." + (pkg.isEmpty() ? "" : pkg + ".") + identifier(uri.substring(slash + 1)));
        }

        static Unit tag(JspAuditEstimator tool, Lane lane, Options options, TagFile f, File dir) {
            Unit u = new Unit(tool, lane, options, f.path, f, f.info.handler);
            u.dir = dir;
            return u;
        }

        synchronized void compileOnce(JspAuditEstimator t) {
            if (!finished) {
                compile();
                finished = true;
                t.finish(this);
            }
        }

        /** 翻訳対象の呼び名。タグファイルは、同じパスでも格納元の JAR で区別する。 */
        String key() {
            return tag == null ? uri : tag.key;
        }

        void compile() {
            long start = System.nanoTime();
            try {
                phase = "translate";
                Page page = new Page(this);
                Out out = Generator.generate(this, page);
                File folder = new File(dir, packageName.replace('.', File.separatorChar));
                Files.createDirectories(folder.toPath());
                java = new File(folder, className + ".java");
                String source = out.text();
                Files.writeString(java.toPath(), source);
                String map = options.smap ? out.smap(className + ".java") : null;
                if (map != null) {
                    smap = new File(folder, className + ".java.smap");
                    Files.writeString(smap.toPath(), map);
                }
                phase = "compile";
                Past past = tool.same(this, source, map);
                if (past != null && (tool.brief || past.unit != null)) {
                    same = tool.brief ? past.lane : null;
                    if (past.unit != null) {
                        classes.addAll(past.unit.classes);
                        diags.addAll(past.unit.diags);
                    }
                } else {
                    Map<String, ByteArrayOutputStream> compiled = Javac.compile(this, java, out, source);
                    if (diags.isEmpty()) {
                        collect(folder, map, compiled);
                    }
                }
                if (diags.isEmpty()) {
                    ok = true;
                    phase = "done";
                }
            } catch (JspError e) {
                exception = e.getMessage();
                diags.add(map("src", "estimate", "category", e.category, "msg", e.getMessage(), "jsp", e.file, "jspLine", e.line));
            } catch (OutOfMemoryError e) {
                Runtime.getRuntime().halt(5);
            } catch (StackOverflowError e) {
                fail(CAT_OTHER, "入れ子が深すぎて解析できない: " + e);
            } catch (Exception | LinkageError e) {
                e.printStackTrace(System.err);
                fail(CAT_OTHER, "憶測モードで扱えない: " + e);
            }
            millis = (System.nanoTime() - start) / 1_000_000L;
        }

        private void fail(String category, String message) {
            exception = message;
            diags.add(map("src", "estimate", "category", category, "msg", message));
        }

        private void collect(File folder, String map, Map<String, ByteArrayOutputStream> compiled) throws IOException {
            List<Object[]> tooLong = new ArrayList<>();
            for (Map.Entry<String, ByteArrayOutputStream> e : compiled.entrySet()) {
                String n = e.getKey().substring(e.getKey().lastIndexOf('/') + 1);
                if (n.equals(className + ".class") || n.startsWith(className + "$")) {
                    File f = new File(folder, n);
                    Files.write(f.toPath(), ClassPatch.apply(e.getValue().toByteArray(), map, tooLong));
                    classes.add(f.getPath());
                }
            }
            for (Object[] m : tooLong) {
                boolean init = m[0].equals("<clinit>");
                diags.add(map("src", "estimate", "name", init ? "BytecodeExceeds64KLimitForClinit" : "BytecodeExceeds64KLimit", "args", init ? List.of() : List.of(m[0], m[1]),
                    "category", CAT_TOO_LONG, "java", java.getPath(), "size", m[2],
                    "msg", tooLong(init ? null : (String) m[0], (String) m[1], "推定 " + String.format(Locale.ROOT, "%,d", (Integer) m[2]) + " バイト")));
            }
        }

        void include(String type, Node at, String spec, String to, boolean exists) {
            includes.add(map("type", type, "from", at.file, "line", at.line, "spec", spec, "to", to, "exists", exists));
        }

        void useTag(Node n) {
            if (n.tag.file != null) {
                tagFiles.putIfAbsent(n.tag.file.key, n.tag.file);
            }
            Map<String, Object> m = tags.computeIfAbsent(n.file + "\n" + n.name, k -> map("from", n.file, "line", n.line, "qname", n.name, "uri", n.tag.uri,
                "tagFile", n.tag.file == null ? null : n.tag.file.path, "cls", n.tag.handler, "count", 0));
            m.put("count", (Integer) m.get("count") + 1);
        }

        Map<String, Object> toEvent() {
            String main = java == null ? null : java.getPath().replaceAll("\\.java$", ".class");
            if (same != null) {
                return map("ev", tag == null ? "unit" : "tag", "lane", lane.id, "uri", uri, "key", key(), "same", same, "java", java.getPath(), "smap", smap == null ? null : smap.getPath(), "ms", millis);
            }
            return map("ev", tag == null ? "unit" : "tag", "lane", lane.id, "uri", uri, "key", key(), "ok", ok, "phase", phase, "hooked", true,
                "fqcn", packageName + "." + className, "java", java == null ? null : java.getPath(), "classFile", main, "classes", classes,
                "smapClasses", smap == null ? List.of() : classes, "smap", smap == null ? null : smap.getPath(), "diags", diags, "exception", exception,
                "failedTag", failedTag, "includes", tool.brief ? List.of() : includes, "tags", tool.brief ? List.of() : new ArrayList<>(tags.values()), "ms", millis);
        }
    }

    // ================================================================================================
    // War, WebXml, Xml: WAR の中身と記述子
    // ================================================================================================

    /** WAR の Web パスから、展開したファイルを引く。 */
    static final class War {
        final Map<String, File> files = new LinkedHashMap<>();

        War(Path tsv) throws IOException {
            for (String line : Files.readAllLines(tsv, StandardCharsets.UTF_8)) {
                String[] p = line.split("\t", -1);
                if (p.length >= 2) {
                    files.putIfAbsent(p[0], new File(p[1]));
                }
            }
        }
    }

    /** ファイル 1 個の中身と、文字コードの決まり方。 */
    static final class Source {
        private static final Pattern PROLOG = Pattern.compile("^\\s*<\\?xml[^>]*encoding\\s*=\\s*[\"']([\\w.:-]+)[\"']");
        private static final Pattern DIRECTIVE = Pattern.compile("<(?:%@\\s*|jsp:directive\\.)(?:page|tag)\\b([^>]*)", Pattern.DOTALL);
        private static final Pattern PAGE_ENCODING = Pattern.compile("pageEncoding\\s*=\\s*[\"']\\s*([^\"'\\s]+)\\s*[\"']");
        private static final Pattern CHARSET = Pattern.compile("contentType\\s*=\\s*[\"'][^\"']*charset\\s*=\\s*([^\"';\\s]+)", Pattern.CASE_INSENSITIVE);

        final String path;
        final String text;
        final boolean xml;

        private Source(String path, String text, boolean xml) {
            this.path = path;
            this.text = text;
            this.xml = xml;
        }

        static Source read(String path, byte[] b, WebXml.Group group, Node from) {
            String bom = null;
            int skip = 0;
            if (b.length >= 3 && (b[0] & 0xff) == 0xef && (b[1] & 0xff) == 0xbb && (b[2] & 0xff) == 0xbf) {
                bom = "UTF-8";
                skip = 3;
            } else if (b.length >= 2 && (b[0] & 0xff) == 0xfe && (b[1] & 0xff) == 0xff) {
                bom = "UTF-16BE";
                skip = 2;
            } else if (b.length >= 2 && (b[0] & 0xff) == 0xff && (b[1] & 0xff) == 0xfe) {
                bom = "UTF-16LE";
                skip = 2;
            }
            String raw = new String(b, skip, b.length - skip, bom != null ? Charset.forName(bom) : StandardCharsets.ISO_8859_1);
            String low = path.toLowerCase(Locale.ENGLISH);
            boolean xml = "true".equalsIgnoreCase(group == null ? null : group.isXml) || low.endsWith(".jspx") || low.endsWith(".tagx")
                || !low.endsWith(".tag") && Pattern.compile("<jsp:root\\b").matcher(raw).find() && !raw.contains("<%");
            String config = group == null ? null : group.pageEncoding;
            String own = null;
            String contentEncoding = null;
            // コメントやスクリプトレットに含まれる指令の例を、ページの宣言と取り違えない。
            Matcher d = DIRECTIVE.matcher(raw);
            for (int at = 0; own == null && (at = raw.indexOf('<', at)) >= 0;) {
                String end = raw.startsWith("<%--", at) ? "--%>" : xml && raw.startsWith("<!--", at) ? "-->"
                    : xml && raw.startsWith("<![CDATA[", at) ? "]]>" : raw.startsWith("<%", at) && !raw.startsWith("<%@", at) ? "%>" : null;
                if (end != null) {
                    int close = raw.indexOf(end, at + 2);
                    if (close < 0) {
                        break;
                    }
                    at = close + end.length();
                } else if (d.region(at, raw.length()).lookingAt()) {
                    String attributes = d.group(1);
                    Matcher e = PAGE_ENCODING.matcher(attributes);
                    if (e.find()) {
                        own = e.group(1);
                    } else if (contentEncoding == null) {
                        Matcher c = CHARSET.matcher(attributes);
                        if (c.find()) {
                            contentEncoding = c.group(1);
                        }
                    }
                    at = d.end();
                } else {
                    at++;
                }
            }
            if (config != null && own != null && !config.equalsIgnoreCase(own) && !(config.toUpperCase(Locale.ENGLISH).startsWith("UTF-16") && own.toUpperCase(Locale.ENGLISH).startsWith("UTF-16"))) {
                throw new JspError(CAT_ENCODING, path, 1, "jsp-property-group の page-encoding（" + config + "）と、page ディレクティブの指定（" + own + "）が違う");
            }
            String name = bom;
            if (name == null && xml) {
                Matcher p = PROLOG.matcher(raw);
                name = p.find() ? p.group(1) : config != null ? config : "UTF-8";
            }
            if (name == null) {
                name = config != null ? config : own;
            }
            if (name == null) {
                name = contentEncoding;
            }
            if (bom != null) {
                return new Source(path, raw, xml);
            }
            try {
                return new Source(path, new String(b, Charset.forName(name == null ? "ISO-8859-1" : name)), xml);
            } catch (IllegalArgumentException e) {
                throw new JspError(CAT_ENCODING, path, 1, "知らない文字コードが指定されている: " + name);
            }
        }
    }

    /** web.xml と web-fragment.xml の jsp-config。 */
    static final class WebXml {
        static final class Group {
            String origin;
            final List<String> patterns = new ArrayList<>();
            String pageEncoding;
            String elIgnored;
            String scriptingInvalid;
            String isXml;
            String literalDeferred;
            String trim;
            String contentType;
            String buffer;
            final List<String> prelude = new ArrayList<>();
            final List<String> coda = new ArrayList<>();
        }

        private static final Pattern VERSION = Pattern.compile("web-app_(\\d)_(\\d)\\.(?:dtd|xsd)|Web Application (\\d)\\.(\\d)//");

        int major = 6;
        int minor;
        String versionBasis = "web.xml なし（EAP は最新版 6.0 とみなす）";
        boolean hasJspConfig;
        boolean metadataComplete;
        final List<Group> groups = new ArrayList<>();
        final Map<String, String> taglibs = new LinkedHashMap<>();
        final List<String> notes = new ArrayList<>();

        WebXml(War war) {
            File f = war.files.get("/WEB-INF/web.xml");
            if (f != null) {
                try {
                    Xml root = Xml.parse(Files.readAllBytes(f.toPath()));
                    String v = root.attributes.get("version");
                    versionBasis = "web-app の version 属性";
                    if (v == null) {
                        Matcher m = VERSION.matcher(root.doctype + " " + root.attributes.get("schemaLocation"));
                        boolean found = m.find();
                        v = !found ? "3.1" : m.group(1) != null ? m.group(1) + "." + m.group(2) : m.group(3) + "." + m.group(4);
                        versionBasis = found ? "DOCTYPE またはスキーマの識別子" : "版の指定なし（EAP の既定 3.1）";
                    }
                    if (v.matches("\\d\\.\\d.*")) {
                        major = v.charAt(0) - '0';
                        minor = v.charAt(2) - '0';
                    }
                    metadataComplete = "true".equalsIgnoreCase(root.attributes.get("metadata-complete"));
                    read(root, "WEB-INF/web.xml");
                } catch (Exception e) {
                    notes.add("web.xml を解析できない: " + e);
                    major = 3;
                    minor = 1;
                    versionBasis = "web.xml 解析不能のため EAP の既定 3.1 を仮定";
                }
            }
            if (metadataComplete) {
                return;
            }
            for (Map.Entry<String, File> e : war.files.entrySet()) {
                if (!e.getKey().startsWith("/WEB-INF/lib/") || !e.getKey().toLowerCase(Locale.ENGLISH).endsWith(".jar")) {
                    continue;
                }
                try (JarFile jar = new JarFile(e.getValue(), false)) {
                    JarEntry z = jar.getJarEntry("META-INF/web-fragment.xml");
                    if (z != null) {
                        read(Xml.parse(jar.getInputStream(z).readAllBytes()), e.getKey().substring(1) + "!/META-INF/web-fragment.xml");
                    }
                } catch (Exception x) {
                    notes.add(e.getKey() + " の web-fragment.xml を確認できない: " + x);
                }
            }
        }

        private void read(Xml root, String origin) {
            List<Xml> places = new ArrayList<>(List.of(root));
            places.addAll(root.children("jsp-config"));
            hasJspConfig |= places.size() > 1;
            for (Xml place : places) {
                for (Xml t : place.children("taglib")) {
                    if (t.child("taglib-uri") != null && t.child("taglib-location") != null) {
                        taglibs.putIfAbsent(t.child("taglib-uri"), t.child("taglib-location"));
                    }
                }
                for (Xml p : place.children("jsp-property-group")) {
                    Group g = new Group();
                    g.origin = origin;
                    for (Xml c : p.children) {
                        String v = c.text();
                        switch (c.name) {
                            case "url-pattern": g.patterns.add(v); break;
                            case "el-ignored": g.elIgnored = v; break;
                            case "page-encoding": g.pageEncoding = v; break;
                            case "scripting-invalid": g.scriptingInvalid = v; break;
                            case "is-xml": g.isXml = v; break;
                            case "deferred-syntax-allowed-as-literal": g.literalDeferred = v; break;
                            case "trim-directive-whitespaces": g.trim = v; break;
                            case "default-content-type": g.contentType = v; break;
                            case "buffer": g.buffer = v; break;
                            case "include-prelude": g.prelude.add(v); break;
                            case "include-coda": g.coda.add(v); break;
                            default: break;
                        }
                    }
                    groups.add(g);
                }
            }
        }

        String version() {
            return major + "." + minor;
        }

        boolean before(int major, int minor) {
            return this.major < major || this.major == major && this.minor < minor;
        }

        /** その Web パスに効く設定。前方一致の長いものほど優先し、完全一致があればそれを使う。 */
        Group find(String uri) {
            Group out = new Group();
            List<Object[]> hits = new ArrayList<>();
            for (Group g : groups) {
                for (String p : g.patterns) {
                    int score = -1;
                    if (p.equals(uri)) {
                        score = 100000;
                    } else if (p.startsWith("*.") && uri.endsWith(p.substring(1))) {
                        score = 1;
                    } else if (p.endsWith("/*") && uri.startsWith(p.substring(0, p.length() - 1))) {
                        score = 1000 + p.length();
                    } else if (p.equals("/*")) {
                        score = 0;
                    }
                    if (score >= 0) {
                        hits.add(new Object[] {score, g});
                        out.prelude.addAll(g.prelude);
                        out.coda.addAll(g.coda);
                    }
                }
            }
            hits.sort((a, b) -> (Integer) b[0] - (Integer) a[0]);
            for (Object[] h : hits) {
                Group g = (Group) h[1];
                out.pageEncoding = first(out.pageEncoding, g.pageEncoding);
                out.elIgnored = first(out.elIgnored, g.elIgnored);
                out.scriptingInvalid = first(out.scriptingInvalid, g.scriptingInvalid);
                out.isXml = first(out.isXml, g.isXml);
                out.literalDeferred = first(out.literalDeferred, g.literalDeferred);
                out.trim = first(out.trim, g.trim);
                out.contentType = first(out.contentType, g.contentType);
                out.buffer = first(out.buffer, g.buffer);
            }
            return out;
        }

        private static String first(String a, String b) {
            return a != null ? a : b;
        }

        List<Object> describe() {
            List<Object> out = new ArrayList<>();
            for (Group g : groups) {
                out.add(map("origin", g.origin, "patterns", g.patterns, "pageEncoding", g.pageEncoding, "elIgnored", g.elIgnored, "scriptingInvalid", g.scriptingInvalid,
                    "isXml", g.isXml, "trim", g.trim, "prelude", g.prelude, "coda", g.coda));
            }
            return out;
        }
    }

    /** 名前空間の接頭辞を外した、簡単な XML の木。外部のファイルは読みに行かない。 */
    static final class Xml {
        final String name;
        final Map<String, String> attributes = new LinkedHashMap<>();
        final List<Xml> children = new ArrayList<>();
        private final StringBuilder text = new StringBuilder();
        String doctype = "";

        private Xml(String name) {
            this.name = name;
        }

        static XMLReader reader() throws Exception {
            SAXParserFactory f = SAXParserFactory.newInstance();
            f.setNamespaceAware(true);
            f.setFeature("http://apache.org/xml/features/nonvalidating/load-external-dtd", false);
            f.setFeature("http://xml.org/sax/features/external-general-entities", false);
            f.setFeature("http://xml.org/sax/features/external-parameter-entities", false);
            return f.newSAXParser().getXMLReader();
        }

        static Xml parse(byte[] data) throws Exception {
            Deque<Xml> stack = new ArrayDeque<>();
            Xml[] root = new Xml[1];
            String[] doctype = {""};
            XMLReader r = reader();
            DefaultHandler2 h = new DefaultHandler2() {
                @Override
                public void startDTD(String name, String publicId, String systemId) {
                    doctype[0] = publicId + " " + systemId;
                }

                @Override
                public void startElement(String uri, String local, String qname, Attributes a) {
                    Xml x = new Xml(local);
                    for (int i = 0; i < a.getLength(); i++) {
                        x.attributes.put(a.getLocalName(i), a.getValue(i));
                    }
                    if (stack.isEmpty()) {
                        root[0] = x;
                        x.doctype = doctype[0];
                    } else {
                        stack.peek().children.add(x);
                    }
                    stack.push(x);
                }

                @Override
                public void characters(char[] c, int start, int length) {
                    stack.peek().text.append(c, start, length);
                }

                @Override
                public void endElement(String uri, String local, String qname) {
                    stack.pop();
                }

                @Override
                public InputSource resolveEntity(String name, String publicId, String baseUri, String systemId) {
                    return new InputSource(new StringReader(""));
                }
            };
            r.setContentHandler(h);
            r.setEntityResolver(h);
            r.setProperty("http://xml.org/sax/properties/lexical-handler", h);
            r.parse(new InputSource(new ByteArrayInputStream(data)));
            return root[0];
        }

        String text() {
            return text.toString().trim();
        }

        List<Xml> children(String name) {
            List<Xml> out = new ArrayList<>();
            for (Xml c : children) {
                if (c.name.equals(name)) {
                    out.add(c);
                }
            }
            return out;
        }

        /** 最初に見つかった子の文字列。古い TLD の綴り（tagclass など）は、別名を続けて渡す。 */
        String child(String... names) {
            for (String n : names) {
                for (Xml c : children) {
                    if (c.name.equals(n)) {
                        return c.text();
                    }
                }
            }
            return null;
        }
    }

    // ================================================================================================
    // Taglibs: タグライブラリー
    // ================================================================================================

    static final class Attr {
        final String name;
        /** setter の引数の型（正規名）。 */
        String type;
        boolean dynamicValue;
        boolean fragment;
        boolean required;
        /** deferred-value / deferred-method で宣言されているときの、期待する型と引数。 */
        String deferredValue;
        String deferredMethod;

        Attr(String name) {
            this.name = name;
        }
    }

    /** タグが作るスクリプト変数。scope は VariableInfo と同じ（0 = NESTED、1 = AT_BEGIN、2 = AT_END）。 */
    static final class Var {
        String name;
        String fromAttribute;
        String type = "java.lang.String";
        boolean declare = true;
        int scope;
    }

    static final class Function {
        String name;
        String owner;
        String method;
        List<String> parameters;
    }

    static final class Tag {
        String uri;
        String name;
        String handler;
        String bodyContent = "JSP";
        String tei;
        double version = 2.0;
        boolean iteration;
        boolean body;
        boolean tryCatch;
        boolean simple;
        boolean dynamic;
        String dynamicMap;
        boolean jspId;
        boolean needsInspection;
        final Map<String, Attr> attributes = new LinkedHashMap<>();
        final List<Var> variables = new ArrayList<>();
        TagFile file;
    }

    /** タグファイル 1 個。 */
    static final class TagFile {
        String key;
        String path;
        byte[] data;
        Tag info;
    }

    static final class Library {
        final String uri;
        String origin;
        double version = 2.0;
        final Map<String, Tag> tags = new LinkedHashMap<>();
        final Map<String, Function> functions = new LinkedHashMap<>();
        /** タグ名 → まだ読んでいないタグファイルの場所。 */
        final Map<String, String[]> tagFiles = new LinkedHashMap<>();

        Library(String uri) {
            this.uri = uri;
        }
    }

    static final class Taglibs {
        private final JspAuditEstimator tool;
        private final Map<String, Library> byUri = new LinkedHashMap<>();
        private final Map<String, Library> byPath = new HashMap<>();
        private final Map<String, Library> folders = new HashMap<>();
        private final Map<String, TagFile> files = new HashMap<>();
        final List<String> problems = new ArrayList<>();
        final File prototypes;

        Taglibs(JspAuditEstimator tool, List<String> extraJars) throws Exception {
            this.tool = tool;
            prototypes = new File(new File(tool.one("scratch")), "prototypes");
            Files.createDirectories(prototypes.toPath());
            for (Map.Entry<String, File> e : tool.war.files.entrySet()) {
                String p = e.getKey();
                String low = p.toLowerCase(Locale.ENGLISH);
                if (low.endsWith(".tld") && p.startsWith("/WEB-INF/") && !p.startsWith("/WEB-INF/tags/")) {
                    add(read(p, p, Files.readAllBytes(e.getValue().toPath()), null));
                } else if (low.endsWith(".jar") && p.startsWith("/WEB-INF/lib/")) {
                    readJar(p, e.getValue());
                }
            }
            for (String j : extraJars) {
                readJar(new File(j).getName(), new File(j));
            }
            for (Library l : Stubs.libraries()) {
                byUri.putIfAbsent(l.uri, l);
            }
        }

        private void readJar(String path, File f) {
            try (JarFile jar = new JarFile(f, false)) {
                for (JarEntry e : Collections.list(jar.entries())) {
                    if (e.getName().startsWith("META-INF/") && e.getName().toLowerCase(Locale.ENGLISH).endsWith(".tld")) {
                        add(read(path + "!/" + e.getName(), "/" + e.getName(), jar.getInputStream(e).readAllBytes(), f));
                    }
                }
            } catch (IOException e) {
                problems.add(path + " の TLD を読めない: " + e);
            }
        }

        private void add(Library l) {
            if (l != null && l.uri != null) {
                byUri.putIfAbsent(l.uri, l);
            }
        }

        private Library read(String origin, String path, byte[] data, File jar) {
            Xml x;
            try {
                x = Xml.parse(data);
            } catch (Exception e) {
                problems.add(origin + " を解析できない: " + e);
                return null;
            }
            if (!x.name.equals("taglib")) {
                return null;
            }
            Library l = new Library(x.child("uri"));
            l.origin = origin;
            String v = x.attributes.getOrDefault("version", x.child("jsp-version", "jspversion"));
            l.version = v != null && v.matches("\\d+(\\.\\d+)?") ? Double.parseDouble(v) : 1.2;
            for (Xml t : x.children("tag")) {
                Tag g = new Tag();
                g.name = t.child("name");
                g.handler = t.child("tag-class", "tagclass");
                g.needsInspection = true;
                g.tei = t.child("tei-class", "teiclass");
                g.bodyContent = t.child("body-content", "bodycontent") == null ? "JSP" : t.child("body-content", "bodycontent");
                g.dynamic = "true".equalsIgnoreCase(t.child("dynamic-attributes"));
                for (Xml a : t.children("attribute")) {
                    Attr d = new Attr(a.child("name"));
                    d.dynamicValue = truth(a.child("rtexprvalue"));
                    d.fragment = truth(a.child("fragment"));
                    d.required = truth(a.child("required"));
                    for (Xml c : a.children("deferred-value")) {
                        d.deferredValue = c.child("type") == null ? "java.lang.Object" : c.child("type");
                    }
                    for (Xml c : a.children("deferred-method")) {
                        d.deferredMethod = c.child("method-signature") == null ? "void method()" : c.child("method-signature");
                    }
                    g.attributes.put(d.name, d);
                }
                for (Xml a : t.children("variable")) {
                    Var w = new Var();
                    w.name = a.child("name-given");
                    w.fromAttribute = a.child("name-from-attribute");
                    w.type = a.child("variable-class") == null ? w.type : a.child("variable-class");
                    w.declare = a.child("declare") == null || truth(a.child("declare"));
                    w.scope = scope(a.child("scope"));
                    g.variables.add(w);
                }
                g.uri = l.uri;
                g.version = l.version;
                l.tags.put(g.name, g);
            }
            for (Xml t : x.children("tag-file")) {
                l.tagFiles.put(t.child("name"), new String[] {t.child("path"), jar == null ? null : jar.getPath(), l.uri});
            }
            for (Xml t : x.children("function")) {
                Function f = new Function();
                f.name = t.child("name");
                f.owner = t.child("function-class");
                signature(f, t.child("function-signature"));
                l.functions.put(f.name, f);
            }
            byPath.put(path, l);
            return l;
        }

        static void signature(Function f, String s) {
            int open = s.indexOf('(');
            String head = s.substring(0, open).trim();
            f.method = head.substring(Math.max(head.lastIndexOf(' '), Math.max(head.lastIndexOf('\t'), head.lastIndexOf('\n'))) + 1);
            f.parameters = new ArrayList<>();
            for (String p : s.substring(open + 1, s.lastIndexOf(')')).split(",")) {
                if (!p.isBlank()) {
                    f.parameters.add(p.trim().split("\\s+")[0]);
                }
            }
        }

        static boolean truth(String s) {
            return s != null && (s.trim().equalsIgnoreCase("true") || s.trim().equalsIgnoreCase("yes"));
        }

        static int scope(String s) {
            return "AT_BEGIN".equals(s) ? 1 : "AT_END".equals(s) ? 2 : 0;
        }

        Map<String, Object> report() {
            Map<String, Object> m = new java.util.TreeMap<>();
            byUri.forEach((k, v) -> m.put(k, v.origin));
            return m;
        }

        /** taglib ディレクティブの uri からライブラリーを引く。 */
        synchronized Library byUri(String uri, String page, Node at) {
            Library l = byUri.get(uri);
            String location = tool.web.taglibs.get(uri);
            if (location != null || l == null) {
                String path = resolve(location != null ? "/WEB-INF/web.xml" : page, location != null ? location : uri);
                Library p = byPath.get(path);
                if (p == null && tool.war.files.containsKey(path) && path.endsWith(".tld")) {
                    try {
                        p = read(path, path, Files.readAllBytes(tool.war.files.get(path).toPath()), null);
                    } catch (IOException e) {
                        p = null;
                    }
                }
                l = p != null ? p : l;
            }
            if (l == null) {
                throw new JspError(CAT_TLD, at, "タグライブラリー " + uri + " が、web.xml にも WAR の JAR にも見つからない");
            }
            return l;
        }

        /** tagdir で指定されたフォルダーのタグファイル一式。 */
        synchronized Library byFolder(String dir, Node at) {
            // 同じ WAR の全ページで共有する。遅延読込み時の byPath と problems も同じロックで保護する。
            Library cached = folders.get(dir);
            if (cached != null) {
                return cached;
            }
            String base = dir.endsWith("/") ? dir : dir + "/";
            Library l = new Library("urn:jsptagdir:" + dir);
            for (String p : tool.war.files.keySet()) {
                String rest = p.startsWith(base) ? p.substring(base.length()) : "/";
                if (!rest.contains("/") && (rest.endsWith(".tag") || rest.endsWith(".tagx"))) {
                    l.tagFiles.put(rest.substring(0, rest.lastIndexOf('.')), new String[] {p, null, l.uri});
                }
            }
            File implicit = tool.war.files.get(base + "implicit.tld");
            if (implicit != null) {
                try {
                    l.version = read(base + "implicit.tld", base + "implicit.tld", Files.readAllBytes(implicit.toPath()), null).version;
                } catch (IOException | RuntimeException e) {
                    problems.add(base + "implicit.tld を読めない: " + e);
                }
            }
            folders.put(dir, l);
            return l;
        }

        /** 名前からタグを引く。無ければ null。 */
        synchronized Tag tag(Library l, String name, Node at) {
            Tag t = l.tags.get(name);
            if (t == null && l.tagFiles.containsKey(name)) {
                String[] f = l.tagFiles.get(name);
                t = tagFile(f[0], f[1], f[2], l.version, at).info;
                t.name = name;
                l.tags.put(name, t);
            }
            if (t != null && t.needsInspection) {
                // 属性のないタグでも成功後の再調査は不要。失敗した場合は次のページでも診断する。
                inspect(t, at);
                t.needsInspection = false;
            }
            return t;
        }

        /** タグハンドラーのクラスから、実装しているインターフェイスと setter の型を調べる。クラスは初期化しない。 */
        private void inspect(Tag t, Node at) {
            Class<?> c;
            try {
                c = Class.forName(t.handler, false, tool.loader);
            } catch (ClassNotFoundException | LinkageError e) {
                throw new JspError(CAT_DEPENDENCY, at, "タグ <" + t.name + "> のクラス " + t.handler + " を読み込めない: " + e);
            }
            t.iteration = is(c, "IterationTag");
            t.body = is(c, "BodyTag");
            t.tryCatch = is(c, "TryCatchFinally");
            t.simple = is(c, "SimpleTag");
            t.jspId = is(c, "JspIdConsumer");
            Map<String, String> setters = new HashMap<>();
            try {
                for (PropertyDescriptor d : Introspector.getBeanInfo(c).getPropertyDescriptors()) {
                    if (d.getWriteMethod() != null) {
                        setters.put(d.getName(), d.getWriteMethod().getParameterTypes()[0].getCanonicalName());
                    }
                }
            } catch (IntrospectionException | LinkageError e) {
                throw new JspError(CAT_DEPENDENCY, at, "タグのクラス " + c.getName() + " が使う型を読み込めない: " + e);
            }
            t.handler = c.getCanonicalName();
            for (Attr a : t.attributes.values()) {
                a.type = setters.get(a.name);
                if (a.type == null) {
                    a.type = "?";
                }
            }
        }

        private boolean is(Class<?> c, String type) {
            try {
                return Class.forName("jakarta.servlet.jsp.tagext." + type, false, tool.loader).isAssignableFrom(c);
            } catch (ClassNotFoundException e) {
                throw new IllegalStateException(e);
            }
        }

        /** タグファイルのディレクティブだけを先に読み、呼出し側がコンパイルできるよう、同じ形のクラスを用意する。 */
        private TagFile tagFile(String path, String jar, String uri, double version, Node at) {
            String key = path;
            if (jar != null) {
                key = "jar:" + new File(jar).toURI() + "!" + path;
            }
            TagFile f = files.get(key);
            if (f != null) {
                return f;
            }
            f = new TagFile();
            f.key = key;
            f.path = path;
            try {
                if (jar == null) {
                    File file = tool.war.files.get(path);
                    if (file == null) {
                        throw new JspError(CAT_INCLUDE, at, "タグファイルが見つからない: " + path);
                    }
                    f.data = Files.readAllBytes(file.toPath());
                } else {
                    try (JarFile j = new JarFile(jar, false)) {
                        f.data = j.getInputStream(j.getJarEntry(path.substring(1))).readAllBytes();
                    }
                }
            } catch (IOException | NullPointerException e) {
                throw new JspError(CAT_INCLUDE, at, "タグファイルを読めない: " + path);
            }
            Tag t = new Tag();
            f.info = t;
            t.file = f;
            t.uri = uri;
            t.version = version;
            t.simple = true;
            t.bodyContent = "scriptless";
            int web = path.indexOf("/WEB-INF/tags");
            t.handler = "org.apache.jsp.tag." + (web >= 0 ? "web" + packageName(path.substring(web + 13))
                : "meta." + packageName(uri) + "." + packageName(path.substring(path.indexOf("/META-INF/tags") + 14)));
            files.put(key, f);
            // 再帰参照を解決するため一時登録する。失敗時は不完全な定義を次のページに渡さない。
            try {
                new Page(tool, f).readTag(t);
                Stubs.prototype(tool, t, prototypes);
            } catch (RuntimeException e) {
                files.remove(key);
                throw e;
            }
            return f;
        }

        /** TagExtraInfo があれば実行して、そのタグが作る変数を得る。 */
        List<Var> variables(Node n) {
            if (n.tag.tei == null || n.tag.tei.isEmpty()) {
                return List.of();
            }
            try {
                Hashtable<String, Object> data = new Hashtable<>();
                Class<?> tagData = Class.forName("jakarta.servlet.jsp.tagext.TagData", true, tool.loader);
                Object dynamic = tagData.getField("REQUEST_TIME_VALUE").get(null);
                for (Value v : n.values) {
                    data.put(v.name, v.kind == Value.TEXT ? v.text : dynamic);
                }
                Object tei = Class.forName(n.tag.tei, true, tool.loader).getDeclaredConstructor().newInstance();
                Constructor<?> make = tagData.getConstructor(Hashtable.class);
                Object[] infos = (Object[]) tei.getClass().getMethod("getVariableInfo", tagData).invoke(tei, make.newInstance(data));
                List<Var> out = new ArrayList<>();
                for (Object o : infos == null ? new Object[0] : infos) {
                    Var v = new Var();
                    v.name = (String) o.getClass().getMethod("getVarName").invoke(o);
                    v.type = (String) o.getClass().getMethod("getClassName").invoke(o);
                    v.declare = (Boolean) o.getClass().getMethod("getDeclare").invoke(o);
                    v.scope = (Integer) o.getClass().getMethod("getScope").invoke(o);
                    out.add(v);
                }
                return out;
            } catch (ReflectiveOperationException | LinkageError e) {
                throw new JspError(CAT_DEPENDENCY, n, "タグ <" + n.name + "> の TagExtraInfo（" + n.tag.tei + "）を実行できない: " + e);
            }
        }
    }

    // ================================================================================================
    // Node, Page: 構文木とページ全体の設定
    // ================================================================================================

    /** 属性 1 個の値。 */
    static final class Value {
        static final int TEXT = 0;
        static final int EXPRESSION = 1;
        static final int EL = 2;
        static final int NAMED = 3;

        String name;
        String local;
        String uri;
        String text;
        int kind;
        boolean dynamic;
        Attr attr;
        El el;
        /** jsp:attribute で書かれた値。 */
        Node named;

        boolean literal() {
            return kind == TEXT;
        }

        boolean fragment() {
            return kind == NAMED && attr != null && attr.fragment;
        }
    }

    enum Kind {
        ROOT, TEXT, SCRIPTLET, EXPRESSION, DECLARATION, EL, COMMENT, DIRECTIVE, INCLUDED, GROUP, INCLUDE, FORWARD, PARAM, GET, SET, BEAN, PLUGIN, INVOKE, DO_BODY,
        ELEMENT, OUTPUT, ATTRIBUTE, BODY, CUSTOM, RAW
    }

    /** 構文木の節。種類ごとに使う項目だけに値が入る。 */
    static final class Node {
        final Kind kind;
        final String file;
        int line;
        final Node parent;
        String name;
        String text = "";
        final Map<String, String> attributes = new LinkedHashMap<>();
        List<Node> body;
        List<Value> values = new ArrayList<>();
        El el;
        // カスタムタグ
        String prefix;
        Tag tag;
        String pool;
        int nesting;
        Node outer;
        int order;
        List<Var> vars = List.of();
        final List<List<Var>> declared = new ArrayList<>(List.of(List.of(), List.of(), List.of()));
        // 本体に含まれるものの要約（CUSTOM・BODY・ATTRIBUTE で使う）
        boolean scriptless = true;
        boolean hasBean;
        boolean hasInclude;
        boolean hasParam;
        boolean hasSet;
        boolean hasVars;
        String temporary;
        boolean xml;

        Node(Kind kind, String file, int line, Node parent) {
            this.kind = kind;
            this.file = file;
            this.line = line;
            this.parent = parent;
            this.xml = parent != null && parent.xml;
            if (parent != null) {
                if (parent.body == null) {
                    parent.body = new ArrayList<>();
                }
                parent.body.add(this);
            }
        }

        List<Node> children() {
            return body == null ? List.of() : body;
        }

        Value value(String n) {
            for (Value v : values) {
                if (v.name.equals(n)) {
                    return v;
                }
            }
            return null;
        }

        Node child(Kind k) {
            for (Node c : children()) {
                if (c.kind == k) {
                    return c;
                }
            }
            return null;
        }

        /** タグの本体が空か（jsp:attribute は本体に数えない）。 */
        boolean empty() {
            for (Node c : children()) {
                if (c.kind != Kind.ATTRIBUTE) {
                    return c.kind == Kind.BODY && c.body == null;
                }
            }
            return true;
        }
    }

    /** 1 ページの解析結果と、ディレクティブで決まる設定。 */
    static final class Page {
        final JspAuditEstimator tool;
        final Unit unit;
        final TagFile tagFile;
        final String path;
        final WebXml.Group config;
        final List<String> imports = new ArrayList<>(List.of("jakarta.servlet.*", "jakarta.servlet.http.*", "jakarta.servlet.jsp.*"));
        final Map<String, String> settings = new HashMap<>();
        final Map<String, String> prefixes = new HashMap<>();
        final Map<String, Library> libraries = new HashMap<>();
        final Set<String> dependants = new LinkedHashSet<>();
        final Map<String, String> beans = new HashMap<>();
        final Set<String> variables = new HashSet<>();
        final Map<String, String> output = new HashMap<>();
        boolean elIgnored;
        boolean literalDeferred;
        boolean trim;
        boolean scriptingInvalid;
        boolean jspRoot;
        Source source;
        Node root;
        private int temporaries;

        Page(Unit unit) {
            this(unit.tool, unit, unit.tag, unit.uri);
        }

        /** タグファイルのディレクティブだけを読むとき。 */
        Page(JspAuditEstimator tool, TagFile f) {
            this(tool, null, f, f.path);
        }

        private Page(JspAuditEstimator tool, Unit unit, TagFile f, String path) {
            this.tool = tool;
            this.unit = unit;
            this.tagFile = f;
            this.path = path;
            this.config = tool.web.find(path);
            WebXml web = tool.web;
            elIgnored = config.elIgnored != null ? Taglibs.truth(config.elIgnored) : web.before(2, 4);
            literalDeferred = config.literalDeferred != null ? Taglibs.truth(config.literalDeferred) : web.before(2, 5);
            trim = Taglibs.truth(config.trim);
            scriptingInvalid = Taglibs.truth(config.scriptingInvalid);
            if (config.buffer != null) {
                settings.put("buffer", config.buffer);
            }
            if (f != null && f.info.version < 2.0) {
                elIgnored = true;
            }
            if (f != null && f.info.version < 2.1) {
                literalDeferred = true;
            }
        }

        boolean flag(String name, boolean otherwise) {
            String v = settings.get(name);
            return v == null ? otherwise : Taglibs.truth(v);
        }

        String temporary() {
            return "_jspx_temp" + temporaries++;
        }

        private Source load(String file, Node at) {
            try {
                byte[] data;
                if (at == null && tagFile != null) {
                    data = tagFile.data;
                } else {
                    File f = tool.war.files.get(file);
                    if (f == null) {
                        throw new JspError(CAT_INCLUDE, at, "ファイルが見つからない: " + file);
                    }
                    data = Files.readAllBytes(f.toPath());
                }
                return Source.read(file, data, tool.web.find(file), at);
            } catch (IOException e) {
                throw new JspError(CAT_INCLUDE, at, "ファイルを読めない: " + file + " : " + e);
            }
        }

        void parse() {
            source = load(path, null);
            Node directives = new Node(Kind.ROOT, path, 1, null);
            parse(source, directives, true);
            apply(directives);
            root = new Node(Kind.ROOT, path, 1, null);
            parse(source, root, false);
        }

        private void parse(Source s, Node into, boolean directivesOnly) {
            boolean top = into.kind == Kind.ROOT && tagFile == null;
            into.xml = s.xml;
            if (top) {
                config.prelude.forEach(p -> include(into, p, 1, "prelude", directivesOnly));
            }
            if (s.xml) {
                XmlParser.parse(this, s, into, directivesOnly);
            } else {
                new Parser(this, s, into, directivesOnly).parse();
            }
            if (top) {
                config.coda.forEach(p -> include(into, p, 1, "coda", directivesOnly));
            }
        }

        /** 静的 include。取り込んだ内容は INCLUDED の子になる。 */
        void include(Node parent, String spec, int line, String type, boolean directivesOnly) {
            Node n = new Node(Kind.INCLUDED, parent.file, line, parent);
            String to = spec == null ? null : resolve(parent.file, spec);
            boolean exists = to != null && tool.war.files.containsKey(to);
            if (!directivesOnly) {
                unit.include(type, n, spec, to, exists);
            }
            if (!exists) {
                throw new JspError(CAT_INCLUDE, n, "include ディレクティブの取込先が見つからない: " + spec);
            }
            List<String> chain = new ArrayList<>();
            for (Node p = parent; p != null; p = p.parent) {
                if (chain.isEmpty() || !chain.get(chain.size() - 1).equals(p.file)) {
                    chain.add(p.file);
                }
            }
            if (chain.contains(to)) {
                Collections.reverse(chain);
                throw new JspError(CAT_CYCLE, n, "静的 include が循環している: " + String.join(" → ", chain) + " → " + to);
            }
            dependants.add(to);
            Node holder = new Node(Kind.INCLUDED, to, 1, n);
            parse(load(to, n), holder, directivesOnly);
        }

        /** ページ全体に効くディレクティブを反映する。 */
        private void apply(Node n) {
            if (n.kind == Kind.DIRECTIVE && (n.name.equals("page") || n.name.equals("tag"))) {
                for (Map.Entry<String, String> e : n.attributes.entrySet()) {
                    String k = e.getKey();
                    if (k.equals("import") || k.equals("pageEncoding")) {
                        continue;
                    }
                    String before = settings.putIfAbsent(k, e.getValue());
                    if (before != null && !before.equals(e.getValue()) && !(k.equals("buffer") && before.equals(config.buffer))) {
                        throw new JspError(CAT_SYNTAX, n, "ディレクティブの " + k + " が 2 回指定され、値が違う: " + before + " と " + e.getValue());
                    }
                }
                elIgnored = flag("isELIgnored", elIgnored);
                literalDeferred = flag("deferredSyntaxAllowedAsLiteral", literalDeferred);
                trim = flag("trimDirectiveWhitespaces", trim);
            }
            if (n.kind == Kind.DIRECTIVE && n.attributes.get("import") != null) {
                for (String i : n.attributes.get("import").split(",")) {
                    if (!i.isBlank()) {
                        imports.add(i.trim());
                    }
                }
            }
            n.children().forEach(this::apply);
        }

        /** タグファイルの tag・attribute・variable ディレクティブから、呼出し側に見せる定義を作る。 */
        void readTag(Tag t) {
            source = load(path, null);
            Node d = new Node(Kind.ROOT, path, 1, null);
            parse(source, d, true);
            readTag(t, d);
        }

        private void readTag(Tag t, Node n) {
            Map<String, String> a = n.attributes;
            if (n.kind == Kind.DIRECTIVE && n.name.equals("tag")) {
                t.bodyContent = a.getOrDefault("body-content", t.bodyContent);
                t.dynamicMap = a.getOrDefault("dynamic-attributes", t.dynamicMap);
                t.dynamic = t.dynamicMap != null;
            } else if (n.kind == Kind.DIRECTIVE && n.name.equals("attribute")) {
                Attr d = new Attr(a.get("name"));
                if (d.name == null) {
                    throw new JspError(CAT_TLD, n, "attribute ディレクティブに name がない");
                }
                d.required = Taglibs.truth(a.get("required"));
                d.fragment = Taglibs.truth(a.get("fragment"));
                d.dynamicValue = d.fragment || a.get("rtexprvalue") == null || Taglibs.truth(a.get("rtexprvalue"));
                if (a.get("deferredValueType") != null || Taglibs.truth(a.get("deferredValue"))) {
                    d.deferredValue = a.getOrDefault("deferredValueType", "java.lang.Object");
                }
                if (a.get("deferredMethodSignature") != null || Taglibs.truth(a.get("deferredMethod"))) {
                    d.deferredMethod = a.getOrDefault("deferredMethodSignature", "void methodname()");
                }
                String type = a.getOrDefault("type", "java.lang.String");
                d.type = d.fragment ? "jakarta.servlet.jsp.tagext.JspFragment" : d.deferredValue != null ? "jakarta.el.ValueExpression"
                    : d.deferredMethod != null ? "jakarta.el.MethodExpression" : type;
                t.attributes.put(d.name, d);
            } else if (n.kind == Kind.DIRECTIVE && n.name.equals("variable")) {
                Var v = new Var();
                v.fromAttribute = a.get("name-from-attribute");
                v.name = v.fromAttribute != null ? a.get("alias") : a.get("name-given");
                v.type = a.getOrDefault("variable-class", v.type);
                v.declare = a.get("declare") == null || Taglibs.truth(a.get("declare"));
                v.scope = Taglibs.scope(a.get("scope"));
                t.variables.add(v);
            }
            for (Node c : n.children()) {
                readTag(t, c);
            }
        }

        // ---- 属性と EL の解決（標準構文と XML 構文で共通） ----

        Library library(String prefix) {
            String uri = prefixes.get(prefix);
            return uri == null ? null : libraries.get(uri);
        }

        void taglib(String prefix, String uri, String folder, Node at) {
            String key = folder == null ? uri : "urn:jsptagdir:" + folder;
            String before = prefixes.get(prefix);
            if (before != null && !before.equals(key)) {
                throw new JspError(CAT_TLD, at, "接頭辞 " + prefix + " が、別の uri に割り当て直されている: " + before + " と " + key);
            }
            if (!libraries.containsKey(key)) {
                libraries.put(key, folder == null ? tool.taglibs.byUri(uri, at.file, at) : tool.taglibs.byFolder(folder, at));
            }
            prefixes.put(prefix, key);
        }

        /** 普通の属性（標準アクションなど、TLD の定義がないもの）の値。 */
        Value value(Node n, String name, String raw) {
            if (raw == null) {
                for (Node c : n.children()) {
                    if (c.kind == Kind.ATTRIBUTE && name.equals(c.attributes.get("name"))) {
                        Value v = new Value();
                        v.name = v.local = name;
                        v.kind = Value.NAMED;
                        v.named = c;
                        return v;
                    }
                }
                return null;
            }
            Value v = new Value();
            v.name = v.local = name;
            v.text = raw;
            evaluate(n, v, literalDeferred);
            return v;
        }

        /** 「<%= %>」か EL か、ただの文字列かを見分ける。 */
        void evaluate(Node n, Value v, boolean literal) {
            String s = v.text;
            if (n.xml ? s.startsWith("%=") : s.startsWith("<%=")) {
                v.kind = Value.EXPRESSION;
                v.text = n.xml ? s.substring(2, s.length() - 1) : s.substring(3, s.length() - 2);
                return;
            }
            if (elIgnored) {
                return;
            }
            El el = new El(s, literal);
            if (el.found) {
                v.kind = Value.EL;
                v.el = el;
                el.resolve(this, n);
            } else {
                v.text = el.literal;
            }
        }

        /** カスタムタグの属性を、TLD の定義と突き合わせる。 */
        void customValues(Node n, List<String[]> raw) {
            Tag t = n.tag;
            for (String[] r : raw) {
                Value v = new Value();
                v.name = r[0];
                v.local = r[0].substring(r[0].indexOf(':') + 1);
                v.text = r[1];
                v.uri = r.length > 2 ? r[2] : "";
                v.attr = t.attributes.get(v.local);
                v.dynamic = v.attr == null;
                if (v.dynamic && !t.dynamic) {
                    throw new JspError(CAT_TLD, n, "タグ <" + n.name + "> に属性 " + v.name + " は定義されていない");
                }
                evaluate(n, v, literalDeferred || t.version < 2.1);
                if (v.attr != null && v.kind != Value.TEXT && !v.attr.dynamicValue && v.attr.deferredValue == null && v.attr.deferredMethod == null) {
                    throw new JspError(CAT_TLD, n, "タグ <" + n.name + "> の属性 " + v.name + " に、式は書けない（TLD の rtexprvalue が false）");
                }
                n.values.add(v);
            }
            for (Node c : n.children()) {
                if (c.kind == Kind.ATTRIBUTE) {
                    Value v = new Value();
                    v.name = c.attributes.get("name");
                    v.local = v.name.substring(v.name.indexOf(':') + 1);
                    v.kind = Value.NAMED;
                    v.named = c;
                    v.attr = t.attributes.get(v.local);
                    v.dynamic = v.attr == null;
                    if (v.dynamic && !t.dynamic) {
                        throw new JspError(CAT_TLD, n, "タグ <" + n.name + "> に属性 " + v.name + " は定義されていない");
                    }
                    n.values.add(v);
                }
            }
            for (Attr a : t.attributes.values()) {
                if (a.required && n.value(a.name) == null && n.values.stream().noneMatch(v -> v.local.equals(a.name))) {
                    throw new JspError(CAT_TLD, n, "タグ <" + n.name + "> に、必須の属性 " + a.name + " がない");
                }
            }
            n.vars = t.variables.isEmpty() ? tool.taglibs.variables(n) : resolved(n);
        }

        /** name-from-attribute で決まる変数名を、このタグの属性値に置き換える。 */
        private List<Var> resolved(Node n) {
            List<Var> out = new ArrayList<>();
            for (Var v : n.tag.variables) {
                if (v.fromAttribute == null) {
                    out.add(v);
                } else if (n.tag.file == null && v.name == null) {
                    Value a = n.value(v.fromAttribute);
                    if (a == null) {
                        throw new JspError(CAT_TLD, n, "タグ <" + n.name + "> の変数名を決める属性 " + v.fromAttribute + " がない");
                    }
                    Var w = new Var();
                    w.name = a.text;
                    w.type = v.type;
                    w.declare = v.declare;
                    w.scope = v.scope;
                    out.add(w);
                }
            }
            return out;
        }

        /** 本体を読み終えた標準アクションの属性を決める。 */
        void actionValues(Node n) {
            String[] names;
            switch (n.kind) {
                case INCLUDE: case FORWARD: names = new String[] {"page"}; break;
                case PARAM: case SET: names = new String[] {"value"}; break;
                case BEAN: names = new String[] {"beanName"}; break;
                case PLUGIN: names = new String[] {"width", "height"}; break;
                case ATTRIBUTE: names = new String[] {"omit"}; break;
                case RAW: case ELEMENT: names = n.attributes.keySet().toArray(new String[0]); break;
                default: return;
            }
            for (String k : names) {
                Value v = value(n, k, n.attributes.get(k));
                if (v != null) {
                    n.values.add(v);
                }
            }
            if (n.kind == Kind.ELEMENT) {
                for (Node c : n.children()) {
                    if (c.kind == Kind.ATTRIBUTE) {
                        n.values.add(value(n, c.attributes.get("name"), null));
                    }
                }
                if (n.value("name") == null) {
                    throw new JspError(CAT_SYNTAX, n, "jsp:element に name がない");
                }
            }
            if (n.kind == Kind.INCLUDE || n.kind == Kind.FORWARD || n.kind == Kind.PARAM) {
                String need = n.kind == Kind.PARAM ? "value" : "page";
                if (n.value(need) == null) {
                    throw new JspError(CAT_SYNTAX, n, n.name + " に、必須の属性 " + need + " がない");
                }
            }
            if (n.kind == Kind.INCLUDE || n.kind == Kind.FORWARD) {
                Value v = n.value("page");
                String to = v.literal() ? resolve(n.file, v.text.replaceFirst("[?#;].*$", "")) : null;
                unit.include(n.kind == Kind.INCLUDE ? "dynamic" : "forward", n, v.kind == Value.NAMED ? "<jsp:attribute>" : v.text, to, to != null && tool.war.files.containsKey(to));
            }
            if (n.kind == Kind.BEAN) {
                String id = n.attributes.get("id");
                String type = n.attributes.getOrDefault("class", n.attributes.get("type"));
                if (id == null || type == null) {
                    throw new JspError(CAT_SYNTAX, n, "jsp:useBean に id または class・type がない");
                }
                if (beans.put(id, type) != null) {
                    throw new JspError(CAT_SYNTAX, n, "jsp:useBean の id が重複している: " + id);
                }
            }
        }
    }

    // ================================================================================================
    // Parser, XmlParser: 標準構文と XML 構文の解析
    // ================================================================================================

    static final class Parser {
        private static final Map<String, Kind> ACTIONS = new LinkedHashMap<>();

        static {
            Object[] a = {"include", Kind.INCLUDE, "forward", Kind.FORWARD, "invoke", Kind.INVOKE, "doBody", Kind.DO_BODY, "getProperty", Kind.GET, "setProperty", Kind.SET,
                "useBean", Kind.BEAN, "plugin", Kind.PLUGIN, "element", Kind.ELEMENT};
            for (int i = 0; i < a.length; i += 2) {
                ACTIONS.put((String) a[i], (Kind) a[i + 1]);
            }
        }

        private final Page page;
        private final Source source;
        private final String s;
        private final Node into;
        private final boolean directivesOnly;
        private final int[] lineStarts;
        private int i;
        private int start;
        private int scriptless;

        Parser(Page page, Source source, Node into, boolean directivesOnly) {
            this.page = page;
            this.source = source;
            this.s = source.text;
            this.into = into;
            this.directivesOnly = directivesOnly;
            lineStarts = java.util.stream.IntStream.concat(java.util.stream.IntStream.of(0),
                java.util.stream.IntStream.range(0, s.length()).filter(k -> s.charAt(k) == '\n').map(k -> k + 1)).toArray();
        }

        void parse() {
            if (!directivesOnly) {
                while (i < s.length()) {
                    element(into);
                }
                return;
            }
            while ((i = s.indexOf('<', i)) >= 0) {
                start = i++;
                if (eat("%--")) {
                    skipTo("--%>");
                } else if (eat("%@")) {
                    directive(into, false);
                } else if (eat("jsp:directive.")) {
                    directive(into, true);
                } else if (at("%")) {
                    skipTo("%>");
                }
            }
        }

        private void skipTo(String end) {
            int e = s.indexOf(end, i);
            i = e < 0 ? s.length() : e + end.length();
        }

        private int line(int pos) {
            int k = Arrays.binarySearch(lineStarts, pos);
            return k >= 0 ? k + 1 : -k - 1;
        }

        private JspError error(String message) {
            return error(CAT_SYNTAX, start, message);
        }

        private JspError error(String category, int pos, String message) {
            return new JspError(category, source.path, line(Math.min(pos, s.length())), message);
        }

        private Node node(Kind kind, int pos, Node parent) {
            return new Node(kind, source.path, line(pos), parent);
        }

        private boolean at(String t) {
            return s.startsWith(t, i);
        }

        private boolean eat(String t) {
            if (at(t)) {
                i += t.length();
                return true;
            }
            return false;
        }

        private int spaces() {
            int from = i;
            while (i < s.length() && s.charAt(i) <= ' ') {
                i++;
            }
            return i - from;
        }

        private boolean endTag(String name) {
            int save = i;
            if (eat("</" + name)) {
                spaces();
                if (eat(">")) {
                    return true;
                }
            }
            i = save;
            return false;
        }

        private boolean spacesThen(String t) {
            int save = i;
            spaces();
            if (eat(t)) {
                return true;
            }
            i = save;
            return false;
        }

        private String until(String end, String what) {
            int e = s.indexOf(end, i);
            if (e < 0) {
                throw error(what + " が閉じられていない");
            }
            String t = s.substring(i, e);
            i = e + end.length();
            return t;
        }

        private void element(Node parent) {
            start = i;
            if (eat("<%--")) {
                until("--%>", "コメント <%--");
                new Node(Kind.COMMENT, source.path, line(start), parent);
            } else if (eat("<%@")) {
                directive(parent, false);
            } else if (eat("<jsp:directive.")) {
                directive(parent, true);
            } else if (at("<%") || at("<jsp:declaration") || at("<jsp:expression") || at("<jsp:scriptlet")) {
                script(parent);
            } else if (eat("<jsp:text")) {
                xmlText(parent);
            } else if (!page.elIgnored && (at("${") || !page.literalDeferred && at("#{"))) {
                char type = s.charAt(i);
                i += 2;
                el(parent, type);
            } else if (eat("<jsp:")) {
                action(parent);
            } else if (!custom(parent)) {
                text(parent);
            }
        }

        private void script(Node parent) {
            if (scriptless > 0) {
                throw error("この場所にはスクリプト要素（<% %> など）を書けない");
            }
            if (page.scriptingInvalid) {
                throw error("web.xml の scripting-invalid により、スクリプト要素は使えない");
            }
            Kind kind = at("<%!") || at("<jsp:d") ? Kind.DECLARATION : at("<%=") || at("<jsp:e") ? Kind.EXPRESSION : Kind.SCRIPTLET;
            if (at("<%")) {
                i += kind == Kind.SCRIPTLET ? 2 : 3;
                int pos = i;
                String t = until("%>", "スクリプト要素 <%").replace("%\\>", "%>");
                if (kind == Kind.EXPRESSION && page.unit.options.splitExpressions && splitConcat(t, pos, parent)) {
                    return;
                }
                node(kind, pos, parent).text = t;
                return;
            }
            String name = kind == Kind.DECLARATION ? "jsp:declaration" : kind == Kind.EXPRESSION ? "jsp:expression" : "jsp:scriptlet";
            i += name.length() + 1;
            spaces();
            if (eat("/>")) {
                return;
            }
            if (!eat(">")) {
                throw error("<" + name + "> が閉じられていない");
            }
            while (true) {
                int pos = i;
                String t = until("<", "<" + name + ">");
                node(kind, pos, parent).text = t.replace("%\\>", "%>");
                if (!eat("![CDATA[")) {
                    break;
                }
                pos = i;
                node(kind, pos, parent).text = until("]]>", "CDATA").replace("%\\>", "%>");
            }
            i--;
            if (!endTag(name)) {
                throw error("<" + name + "> が閉じられていない");
            }
        }

        /** optimize-scriptlets が有効なとき、「"文字列" + 式」を、文字列と式に分けて出力する。 */
        private boolean splitConcat(String t, int pos, Node parent) {
            if (!Pattern.compile("\\+\\s*\"|\"\\s*\\+").matcher(t).find() || Pattern.compile("\\(.*?\\+.*?\\)").matcher(t).find()) {
                return false;
            }
            String[] parts = t.replaceAll("\\+\\s*\"", "\\+ \"").replaceAll("\"\\s*\\+", "\" \\+").split("((?=\\+\\s\")|(?<=\"\\s\\+))");
            if (parts.length < 2) {
                return false;
            }
            for (String p : parts) {
                boolean string = (p.contains("\"") || p.isBlank()) && !Pattern.compile("\"\\s*\\)|\\(\\s*\"").matcher(p).find();
                String q = string ? p.trim().replaceAll("(?<!\\\\)\"|\t|\n|\r", "").replaceAll("\\\\\"", "\"") : p;
                q = q.replaceAll("^\\+\\s|^\\+|\\+$|\\s\\+$", "").replaceAll("\\s{2}", " ");
                if (string || !q.isEmpty()) {
                    node(string ? Kind.TEXT : Kind.EXPRESSION, pos, parent).text = q;
                }
            }
            return true;
        }

        private void el(Node parent, char type) {
            int pos = i;
            int end = El.end(s, i);
            if (end < 0) {
                throw error("EL 式 " + type + "{ が閉じられていない");
            }
            String t = s.substring(i, end);
            i = end + 1;
            expression(page, node(Kind.EL, pos, parent), type, t);
        }

        static void expression(Page page, Node n, char type, String t) {
            n.text = type + "{" + t + "}";
            if (page.elIgnored) {
                return;
            }
            if (type == '#') {
                if (page.literalDeferred) {
                    return;
                }
                throw new JspError(CAT_SYNTAX, n, "テンプレートの文章の中に #{...} は書けない");
            }
            n.el = new El(n.text, page.literalDeferred);
            n.el.resolve(page, n);
        }

        private void directive(Node parent, boolean xml) {
            spaces();
            int from = i;
            while (i < s.length() && Character.isLetter(s.charAt(i))) {
                i++;
            }
            String name = s.substring(from, i);
            boolean tagFile = page.tagFile != null;
            if (!name.equals("include") && !name.equals("taglib") && (tagFile ? !name.equals("tag") && !name.equals("attribute") && !name.equals("variable") : !name.equals("page"))) {
                throw error("この場所には書けないディレクティブ: " + name);
            }
            List<String[]> a = attributes(name.equals("page") || name.equals("tag"));
            Node n = null;
            if (name.equals("include")) {
                Node at = parent;
                String file = get(a, "file");
                closeDirective(name, xml);
                int saved = start;
                page.include(at, file, line(saved), "static", directivesOnly);
                return;
            }
            if (!(directivesOnly && name.equals("taglib"))) {
                n = node(Kind.DIRECTIVE, start, parent);
                n.name = name;
                for (String[] v : a) {
                    n.attributes.merge(v[0], v[1], (x, y) -> v[0].equals("import") ? x + "," + y : y);
                }
                if (name.equals("taglib")) {
                    String prefix = get(a, "prefix");
                    if (prefix == null || (get(a, "uri") == null) == (get(a, "tagdir") == null)) {
                        throw error("taglib ディレクティブには、prefix と、uri か tagdir のどちらか一方が必要");
                    }
                    page.taglib(prefix, get(a, "uri"), get(a, "tagdir"), n);
                }
            }
            closeDirective(name, xml);
        }

        private void closeDirective(String name, boolean xml) {
            spaces();
            if (!xml) {
                if (!eat("%>")) {
                    throw error("ディレクティブ <%@ " + name + " が閉じられていない");
                }
            } else if (eat(">")) {
                spaces();
                if (!endTag("jsp:directive." + name)) {
                    throw error("<jsp:directive." + name + "> が閉じられていない");
                }
            } else if (!eat("/>")) {
                throw error("<jsp:directive." + name + "> が閉じられていない");
            }
        }

        private static String get(List<String[]> a, String name) {
            for (String[] v : a) {
                if (v[0].equals(name)) {
                    return v[1];
                }
            }
            return null;
        }

        private List<String[]> attributes(boolean repeatable) {
            List<String[]> out = new ArrayList<>();
            int gap = 1;
            spaces();
            while (i < s.length() && (Character.isLetter(s.charAt(i)) || s.charAt(i) == '_' || s.charAt(i) == ':')) {
                if (gap == 0) {
                    throw error(CAT_SYNTAX, i, "属性と属性の間に空白がない");
                }
                int from = i;
                while (i < s.length() && (Character.isLetterOrDigit(s.charAt(i)) || ".-_:".indexOf(s.charAt(i)) >= 0)) {
                    i++;
                }
                String name = s.substring(from, i);
                spaces();
                if (!eat("=")) {
                    throw error(CAT_SYNTAX, from, "属性 " + name + " に = がない");
                }
                spaces();
                char quote = i < s.length() ? s.charAt(i++) : 0;
                if (quote != '"' && quote != '\'') {
                    throw error(CAT_SYNTAX, from, "属性 " + name + " の値が引用符で囲まれていない");
                }
                boolean expression = eat("<%=");
                String end = (expression ? "%>" : "") + quote;
                int pos = i;
                int e = i;
                boolean escaped = false;
                for (; e < s.length() && !(!escaped && s.startsWith(end, e)); e++) {
                    escaped = !escaped && s.charAt(e) == '\\';
                }
                if (e >= s.length()) {
                    throw error(CAT_SYNTAX, from, "属性 " + name + " の値が閉じられていない");
                }
                i = e + end.length();
                String v = unquote(s.substring(pos, e), page.elIgnored || expression);
                String prefix = name.indexOf(':') > 0 ? name.substring(0, name.indexOf(':')) : null;
                String uri = prefix == null ? "" : page.prefixes.get(prefix);
                if (get(out, name) != null && !(repeatable && name.equals("import"))) {
                    throw error(CAT_SYNTAX, from, "属性 " + name + " が 2 回書かれている");
                }
                out.add(new String[] {name, expression ? "<%=" + v + "%>" : v, uri});
                gap = spaces();
            }
            return out;
        }

        /** 属性値の中の逆斜線と、&apos; &quot; を元の文字へ戻す。EL を含む値では、文字としての \ と $ を EL の式で表す。 */
        private String unquote(String t, boolean noEl) {
            StringBuilder b = new StringBuilder(t.length());
            int type = noEl ? -1 : El.first(t, page.literalDeferred);
            char kind = type < 0 ? 0 : t.charAt(type);
            boolean inside = false;
            char literal = 0;
            for (int k = 0; k < t.length(); k++) {
                char c = t.charAt(k);
                boolean escaped = false;
                if (t.startsWith("&apos;", k)) {
                    c = '\'';
                    k += 5;
                } else if (t.startsWith("&quot;", k)) {
                    c = '"';
                    k += 5;
                } else if (c == '\\' && k + 1 < t.length()) {
                    char n = t.charAt(k + 1);
                    if (n == '\\' || n == '"' || n == '\'' || !noEl && (n == '$' || n == '#' && !page.literalDeferred)) {
                        c = n;
                        k++;
                        escaped = true;
                    }
                } else if (t.startsWith("<\\%", k) || t.startsWith("%\\>", k)) {
                    b.append(c).append(t.charAt(k + 2));
                    k += 2;
                    continue;
                }
                if (inside) {
                    if (c == '\'' || c == '"') {
                        literal = literal == 0 ? c : literal == c ? 0 : literal;
                    }
                    inside = c != '}' || literal != 0;
                    b.append(c);
                } else if (!noEl && (c == '\\' || escaped && (c == '$' || c == '#'))) {
                    b.append(kind == 0 ? c == '\\' ? "\\" : "\\" + c : kind + "{'" + (c == '\\' ? "\\\\" : c) + "'}");
                } else {
                    inside = kind != 0 && c == kind && k + 1 < t.length() && t.charAt(k + 1) == '{';
                    b.append(c);
                }
            }
            return b.toString();
        }

        private void text(Node parent) {
            int pos = i;
            StringBuilder b = new StringBuilder();
            while (i < s.length()) {
                char c = s.charAt(i);
                if (c == '<') {
                    if (s.startsWith("<\\%", i)) {
                        b.append("<%");
                        i += 3;
                        continue;
                    }
                    if (i > pos) {
                        break;
                    }
                } else if (c == '\\' && !page.elIgnored && i + 1 < s.length() && (s.charAt(i + 1) == '$' || s.charAt(i + 1) == '#')) {
                    if (s.startsWith("{", i + 2)) {
                        b.append(s, i + 1, i + 3);
                        i += 3;
                    } else {
                        b.append(s, i, i + 2);
                        i += 2;
                    }
                    continue;
                } else if ((c == '$' || c == '#' && !page.literalDeferred) && !page.elIgnored && s.startsWith("{", i + 1)) {
                    break;
                }
                b.append(c);
                i++;
            }
            node(Kind.TEXT, pos, parent).text = b.toString();
        }

        private void xmlText(Node parent) {
            spaces();
            if (eat("/>")) {
                return;
            }
            if (!eat(">")) {
                throw error("<jsp:text> が閉じられていない");
            }
            int pos = i;
            StringBuilder b = new StringBuilder();
            while (i < s.length()) {
                char c = s.charAt(i);
                if (c == '<') {
                    if (!eat("<![CDATA[")) {
                        break;
                    }
                    b.append(until("]]>", "CDATA"));
                } else if (c == '\\' && i + 2 < s.length() && (s.charAt(i + 1) == '$' || s.charAt(i + 1) == '#') && s.charAt(i + 2) == '{') {
                    b.append(s, i + 1, i + 3);
                    i += 3;
                } else if ((c == '$' || c == '#') && s.startsWith("{", i + 1)) {
                    node(Kind.TEXT, pos, parent).text = b.toString();
                    i += 2;
                    el(parent, c);
                    pos = i;
                    b.setLength(0);
                } else {
                    b.append(c);
                    i++;
                }
            }
            node(Kind.TEXT, pos, parent).text = b.toString();
            if (!endTag("jsp:text")) {
                throw error("<jsp:text> が閉じられていない");
            }
        }

        private void action(Node parent) {
            int pos = start;
            for (Map.Entry<String, Kind> e : ACTIONS.entrySet()) {
                if (!eat(e.getKey())) {
                    continue;
                }
                Kind kind = e.getValue();
                if ((kind == Kind.INVOKE || kind == Kind.DO_BODY) && page.tagFile == null) {
                    throw error("jsp:" + e.getKey() + " は、タグファイルの中でだけ使える");
                }
                List<String[]> a = attributes(false);
                Node n = node(kind, pos, parent);
                n.name = "jsp:" + e.getKey();
                a.forEach(v -> n.attributes.put(v[0], v[1]));
                String content = kind == Kind.INCLUDE || kind == Kind.FORWARD ? "param" : kind == Kind.PLUGIN ? "plugin" : kind == Kind.BEAN || kind == Kind.ELEMENT ? "JSP" : "empty";
                optionalBody(n, n.name, content);
                page.actionValues(n);
                return;
            }
            throw error("この場所には書けない標準アクション: <jsp:" + s.substring(i, Math.min(s.length(), i + 20)).split("[\\s>/]")[0]);
        }

        private void optionalBody(Node n, String name, String content) {
            spaces();
            if (eat("/>")) {
                return;
            }
            if (!eat(">")) {
                throw error("<" + name + "> が閉じられていない");
            }
            if (endTag(name)) {
                return;
            }
            boolean done = false;
            while (spacesThen("<jsp:attribute")) {
                namedAttribute(n);
                done = true;
            }
            if (spacesThen("<jsp:body")) {
                Node b = node(Kind.BODY, i, n);
                spaces();
                if (!eat("/>")) {
                    if (!eat(">")) {
                        throw error("<jsp:body> が閉じられていない");
                    }
                    body(b, "jsp:body", content);
                }
                spaces();
                done = true;
            }
            if (done) {
                spaces();
                if (!endTag(name)) {
                    throw error("<" + name + "> の本体は、jsp:body の中に書く必要がある");
                }
                return;
            }
            body(n, name, content);
        }

        private void namedAttribute(Node parent) {
            int pos = i;
            List<String[]> a = attributes(false);
            Node n = node(Kind.ATTRIBUTE, pos, parent);
            a.forEach(v -> n.attributes.put(v[0], v[1]));
            String name = n.attributes.get("name");
            if (name == null) {
                throw error("jsp:attribute に name がない");
            }
            boolean trim = !"false".equals(n.attributes.get("trim"));
            spaces();
            if (!eat("/>")) {
                if (!eat(">")) {
                    throw error("<jsp:attribute> が閉じられていない");
                }
                if (trim) {
                    spaces();
                }
                Attr d = parent.tag == null ? null : parent.tag.attributes.get(name);
                body(n, "jsp:attribute", d != null && d.fragment ? "scriptless" : d != null && !d.dynamicValue ? "text" : "JSP");
                Node last = n.body == null ? null : n.body.get(n.body.size() - 1);
                if (trim && last != null && last.kind == Kind.TEXT) {
                    last.text = trimEnd(last.text);
                }
            }
            page.actionValues(n);
        }

        static String trimEnd(String t) {
            int e = t.length();
            while (e > 0 && t.charAt(e - 1) <= ' ') {
                e--;
            }
            return t.substring(0, e);
        }

        private void body(Node n, String name, String content) {
            int from = start;
            if (content.equalsIgnoreCase("tagdependent")) {
                int pos = i;
                int e = i;
                while (true) {
                    e = s.indexOf("</" + name, e);
                    if (e < 0) {
                        throw error("<" + name + "> が閉じられていない");
                    }
                    i = e;
                    if (endTag(name)) {
                        break;
                    }
                    e++;
                }
                node(Kind.TEXT, pos, n).text = s.substring(pos, e);
                return;
            }
            boolean noScript = content.equalsIgnoreCase("scriptless");
            scriptless += noScript ? 1 : 0;
            while (!endTag(name)) {
                if (i >= s.length()) {
                    throw error(CAT_SYNTAX, from, "<" + name + "> が閉じられていない");
                }
                if (content.equalsIgnoreCase("empty")) {
                    throw error(CAT_SYNTAX, from, "<" + name + "> には本体を書けない");
                } else if (content.equals("param")) {
                    spaces();
                    start = i;
                    if (!eat("<jsp:param")) {
                        throw error("<" + name + "> の中には jsp:param だけを書ける");
                    }
                    param(n);
                } else if (content.equals("plugin")) {
                    spaces();
                    start = i;
                    if (eat("<jsp:params")) {
                        optionalBody(node(Kind.GROUP, start, n), "jsp:params", "param");
                    } else if (eat("<jsp:fallback")) {
                        optionalBody(node(Kind.GROUP, start, n), "jsp:fallback", "JSP");
                    } else if (!at("</")) {
                        throw error("jsp:plugin の中に書けない要素がある");
                    }
                    spaces();
                } else {
                    element(n);
                }
            }
            scriptless -= noScript ? 1 : 0;
        }

        private void param(Node parent) {
            int pos = start;
            List<String[]> a = attributes(false);
            Node n = node(Kind.PARAM, pos, parent);
            n.name = "jsp:param";
            a.forEach(v -> n.attributes.put(v[0], v[1]));
            optionalBody(n, "jsp:param", "empty");
            page.actionValues(n);
            spaces();
        }

        private boolean custom(Node parent) {
            if (s.charAt(i) != '<') {
                return false;
            }
            int k = i + 1;
            boolean close = s.startsWith("/", k);
            k += close ? 1 : 0;
            int from = k;
            while (k < s.length() && s.charAt(k) > ' ' && "=>\"'/<".indexOf(s.charAt(k)) < 0) {
                k++;
            }
            String name = s.substring(from, k);
            int colon = name.indexOf(':');
            Library l = colon <= 0 ? null : page.library(name.substring(0, colon));
            if (l == null) {
                return false;
            }
            if (close) {
                throw error("対応する開始タグがない: </" + name + ">");
            }
            i = k;
            int pos = start;
            Node n = node(Kind.CUSTOM, pos, parent);
            n.name = name;
            n.prefix = name.substring(0, colon);
            n.tag = page.tool.taglibs.tag(l, name.substring(colon + 1), n);
            if (n.tag == null) {
                throw error(CAT_TLD, pos, "タグライブラリー " + l.uri + " に、タグ " + name.substring(colon + 1) + " の定義がない");
            }
            List<String[]> a = attributes(false);
            optionalBody(n, name, n.tag.bodyContent);
            finish(page, n, a);
            return true;
        }

        /** 本体を読み終えたカスタムタグの、属性・入れ子の深さなどを決める。 */
        static void finish(Page page, Node n, List<String[]> attributes) {
            for (Node p = n.parent; p != null; p = p.parent) {
                n.nesting += p.kind == Kind.CUSTOM && p.name.equals(n.name) ? 1 : 0;
            }
            page.customValues(n, attributes);
            page.unit.useTag(n);
            if (n.tag.file != null) {
                page.dependants.add(n.tag.file.key);
            }
        }
    }

    /** XML 構文（JSPX・TAGX）の解析。できる構文木は標準構文と同じ。 */
    static final class XmlParser extends DefaultHandler2 {
        private static final String JSP = "http://java.sun.com/JSP/Page";

        private final Page page;
        private final Source source;
        private final boolean directivesOnly;
        private final Map<Node, List<String[]>> custom = new HashMap<>();
        private Node current;
        private Locator locator;
        private StringBuilder chars = new StringBuilder();
        private int line = 1;
        /** 本体を解釈しない（tagdependent）タグの深さ。 */
        private int raw;
        /** include ディレクティブの代わりに置いた、木につながっていない節から戻る先。 */
        private Node includeParent;

        private XmlParser(Page page, Source source, Node into, boolean directivesOnly) {
            this.page = page;
            this.source = source;
            this.current = into;
            this.directivesOnly = directivesOnly;
        }

        static void parse(Page page, Source source, Node into, boolean directivesOnly) {
            XmlParser p = new XmlParser(page, source, into, directivesOnly);
            try {
                XMLReader r = Xml.reader();
                r.setFeature("http://xml.org/sax/features/namespace-prefixes", true);
                r.setContentHandler(p);
                r.setEntityResolver(p);
                r.setErrorHandler(p);
                r.setProperty("http://xml.org/sax/properties/lexical-handler", p);
                r.parse(new InputSource(new StringReader(source.text)));
            } catch (JspError e) {
                throw e;
            } catch (SAXParseException e) {
                throw new JspError(CAT_SYNTAX, source.path, e.getLineNumber(), "XML として正しくない: " + e.getMessage());
            } catch (Exception e) {
                throw new JspError(CAT_SYNTAX, source.path, 1, "XML を解析できない: " + e);
            }
        }

        @Override
        public void setDocumentLocator(Locator l) {
            locator = l;
        }

        @Override
        public InputSource resolveEntity(String name, String publicId, String baseUri, String systemId) {
            return new InputSource(new StringReader(""));
        }

        @Override
        public void fatalError(SAXParseException e) throws SAXException {
            throw e;
        }

        private JspError error(String category, String message) {
            return new JspError(category, source.path, locator.getLineNumber(), message);
        }

        @Override
        public void startPrefixMapping(String prefix, String uri) {
            if (directivesOnly || uri.isEmpty() || uri.equals(JSP) || page.libraries.containsKey(uri)) {
                return;
            }
            Node at = new Node(Kind.DIRECTIVE, source.path, locator.getLineNumber(), null);
            Library l;
            if (uri.startsWith("urn:jsptagdir:")) {
                l = page.tool.taglibs.byFolder(uri.substring(14), at);
            } else if (uri.startsWith("urn:jsptld:")) {
                l = page.tool.taglibs.byUri(uri.substring(11), source.path, at);
            } else if (page.tool.taglibs.byUri.containsKey(uri) || page.tool.web.taglibs.containsKey(uri)) {
                l = page.tool.taglibs.byUri(uri, source.path, at);
            } else {
                return;
            }
            page.libraries.put(uri, l);
            page.prefixes.put(prefix, uri);
        }

        @Override
        public void startElement(String uri, String local, String qname, Attributes a) {
            flush();
            if (directivesOnly && !(uri.equals(JSP) && local.startsWith("directive."))) {
                return;
            }
            // Jastow と同じく、属性は書かれた順の逆に並ぶ
            List<String[]> attributes = new ArrayList<>();
            List<String[]> namespaces = new ArrayList<>();
            for (int i = a.getLength() - 1; i >= 0; i--) {
                String q = a.getQName(i);
                if (!q.startsWith("xmlns")) {
                    attributes.add(new String[] {q, a.getValue(i), a.getURI(i)});
                } else if (!q.startsWith("xmlns:jsp") && !page.libraries.containsKey(a.getValue(i))) {
                    namespaces.add(new String[] {q, a.getValue(i)});
                }
            }
            Node n;
            boolean control = uri.equals(JSP) && (local.equals("body") || local.equals("attribute"));
            if (raw > 0 && !(raw == 1 && control)) {
                raw++;
                n = raw(qname, attributes, namespaces);
            } else if (uri.equals(JSP)) {
                n = action(local, qname, attributes);
            } else {
                Library l = page.libraries.get(uri);
                if (l == null) {
                    n = raw(qname, attributes, namespaces);
                } else {
                    n = node(Kind.CUSTOM);
                    n.name = qname;
                    n.prefix = qname.indexOf(':') > 0 ? qname.substring(0, qname.indexOf(':')) : "";
                    n.tag = page.tool.taglibs.tag(l, local, n);
                    if (n.tag == null) {
                        throw error(CAT_TLD, "タグライブラリー " + l.uri + " に、タグ " + local + " の定義がない");
                    }
                    custom.put(n, attributes);
                    if (n.tag.bodyContent.equalsIgnoreCase("tagdependent")) {
                        raw = 1;
                    }
                }
            }
            current = n;
        }

        private Node node(Kind kind) {
            return new Node(kind, source.path, line, current);
        }

        private Node raw(String qname, List<String[]> attributes, List<String[]> namespaces) {
            Node n = node(Kind.RAW);
            n.name = qname;
            StringBuilder b = new StringBuilder();
            for (String[] x : namespaces) {
                b.append(' ').append(x[0]).append("=\"").append(x[1].replace("\"", "&quot;")).append('"');
            }
            n.text = b.toString();
            attributes.forEach(x -> n.attributes.put(x[0], x[1]));
            page.actionValues(n);
            for (Value v : n.values) {
                v.text = v.kind == Value.EL ? v.el.mapText(XmlParser::escape) : v.kind == Value.TEXT ? escape(v.text) : v.text;
            }
            return n;
        }

        private static String escape(String s) {
            return s.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;").replace("'", "&#039;").replace("\"", "&#034;");
        }

        private Node action(String local, String qname, List<String[]> attributes) {
            Node n;
            switch (local) {
                case "root":
                    page.jspRoot = true;
                    return node(Kind.GROUP);
                case "text": case "params": case "fallback":
                    n = node(Kind.GROUP);
                    n.name = local;
                    return n;
                case "scriptlet": n = node(Kind.SCRIPTLET); break;
                case "expression": n = node(Kind.EXPRESSION); break;
                case "declaration": n = node(Kind.DECLARATION); break;
                case "body": n = node(Kind.BODY); break;
                case "attribute": n = node(Kind.ATTRIBUTE); break;
                case "param": n = node(Kind.PARAM); break;
                case "output": n = node(Kind.OUTPUT); break;
                default:
                    if (local.startsWith("directive.")) {
                        n = node(Kind.DIRECTIVE);
                        n.name = local.substring(10);
                    } else if (Parser.ACTIONS.containsKey(local)) {
                        n = node(Parser.ACTIONS.get(local));
                    } else {
                        throw error(CAT_SYNTAX, "知らない標準アクション: <" + qname + ">");
                    }
                    break;
            }
            if ((n.kind == Kind.SCRIPTLET || n.kind == Kind.EXPRESSION || n.kind == Kind.DECLARATION)) {
                for (Node p = current; p != null; p = p.parent) {
                    if (page.scriptingInvalid || p.tag != null && p.tag.bodyContent.equalsIgnoreCase("scriptless")) {
                        throw error(CAT_SYNTAX, "この場所にはスクリプト要素を書けない: <" + qname + ">");
                    }
                }
            }
            n.name = n.name == null ? qname : n.name;
            for (String[] x : attributes) {
                n.attributes.put(x[0], x[1]);
            }
            if (n.kind == Kind.OUTPUT) {
                page.output.putAll(n.attributes);
            } else if (n.kind == Kind.DIRECTIVE && n.name.equals("include")) {
                current.body.remove(current.body.size() - 1);
                current.body = current.body.isEmpty() ? null : current.body;
                includeParent = current;
                page.include(current, n.attributes.get("file"), n.line, "static", directivesOnly);
                return new Node(Kind.DIRECTIVE, source.path, n.line, null);
            }
            return n;
        }

        @Override
        public void characters(char[] c, int from, int length) {
            chars.append(c, from, length);
        }

        @Override
        public void comment(char[] c, int from, int length) {
            flush();
            if (!directivesOnly && current.parent != null) {
                node(Kind.COMMENT);
            }
        }

        @Override
        public void startCDATA() {
            flush();
        }

        @Override
        public void endCDATA() {
            flush();
        }

        /** たまった文字を、テキストと EL の節に分ける。空白だけなら捨てる（jsp:text と jsp:attribute の中を除く）。 */
        private void flush() {
            String t = chars.toString();
            chars.setLength(0);
            boolean script = current.kind == Kind.SCRIPTLET || current.kind == Kind.EXPRESSION || current.kind == Kind.DECLARATION;
            if (!t.isEmpty() && !directivesOnly) {
                if (raw > 0 || page.elIgnored || script) {
                    node(Kind.TEXT).text = t;
                } else if ("text".equals(current.name) || current.kind == Kind.ATTRIBUTE || !t.replaceAll("[ \n\r\t]+", "").isEmpty()) {
                    split(t);
                }
            }
            line = locator == null ? 1 : locator.getLineNumber();
        }

        private void split(String t) {
            StringBuilder b = new StringBuilder();
            int at = line;
            int count = line;
            for (int i = 0; i < t.length(); i++) {
                char c = t.charAt(i);
                boolean el = (c == '$' || c == '#') && t.startsWith("{", i + 1);
                if (c == '\\' && i + 2 < t.length() && (t.charAt(i + 1) == '$' || t.charAt(i + 1) == '#') && t.charAt(i + 2) == '{') {
                    b.append(t.charAt(++i));
                } else if (el) {
                    if (b.length() > 0) {
                        new Node(Kind.TEXT, source.path, at, current).text = b.toString();
                        b.setLength(0);
                    }
                    int end = El.end(t, i + 2);
                    if (end < 0) {
                        throw error(CAT_SYNTAX, "EL 式 " + c + "{ が閉じられていない");
                    }
                    Parser.expression(page, new Node(Kind.EL, source.path, count, current), c, t.substring(i + 2, end));
                    for (; i < end; i++) {
                        count += t.charAt(i) == '\n' ? 1 : 0;
                    }
                    at = count;
                } else {
                    count += c == '\n' ? 1 : 0;
                    b.append(c);
                }
            }
            if (b.length() > 0) {
                new Node(Kind.TEXT, source.path, at, current).text = b.toString();
            }
        }

        @Override
        public void endElement(String uri, String local, String qname) {
            flush();
            if (directivesOnly && !(uri.equals(JSP) && local.startsWith("directive."))) {
                return;
            }
            Node n = current;
            raw -= raw > 0 && (raw > 1 || n.kind == Kind.CUSTOM) ? 1 : 0;
            if (n.kind == Kind.SCRIPTLET || n.kind == Kind.EXPRESSION || n.kind == Kind.DECLARATION) {
                StringBuilder b = new StringBuilder();
                for (Node c : n.children()) {
                    b.append(c.text);
                }
                n.text = b.toString();
                n.body = null;
            } else if (n.kind == Kind.ATTRIBUTE && !"false".equals(n.attributes.get("trim")) && n.body != null) {
                Node first = n.body.get(0);
                Node last = n.body.get(n.body.size() - 1);
                if (first.kind == Kind.TEXT) {
                    first.text = first.text.replaceFirst("^[\\x00-\\x20]+", "");
                }
                if (last != first && last.kind == Kind.TEXT) {
                    last.text = Parser.trimEnd(last.text);
                }
            }
            if (n.kind == Kind.CUSTOM) {
                Parser.finish(page, n, custom.remove(n));
            } else if (n.kind != Kind.RAW) {
                page.actionValues(n);
            }
            current = n.parent == null ? includeParent : n.parent;
        }
    }

    // ================================================================================================
    // El: EL の切出しと関数の対応表
    // ================================================================================================

    /** 文字列の中の EL。式の中身は評価せず、範囲と、使っている関数だけを調べる。 */
    static final class El {
        private static final Set<String> RESERVED = Set.of("and", "div", "empty", "eq", "false", "ge", "gt", "instanceof", "le", "lt", "mod", "ne", "not", "null", "or", "true");

        /** 使っている関数。[接頭辞, 名前]。 */
        final List<String[]> functions = new ArrayList<>();
        final List<Function> resolved = new ArrayList<>();
        private final List<String> parts = new ArrayList<>();
        boolean found;
        boolean deferred;
        /** EL を含まないときの、逆斜線を外した文字列。 */
        String literal = "";
        String mapName = "null";

        El(String s, boolean literalDeferred) {
            StringBuilder b = new StringBuilder();
            for (int i = 0; i < s.length(); i++) {
                char c = s.charAt(i);
                char next = i + 1 < s.length() ? s.charAt(i + 1) : 0;
                if (c == '\\' && (next == '$' || next == '#' && !literalDeferred) && s.startsWith("{", i + 2)) {
                    b.append(next).append('{');
                    i += 2;
                } else if ((c == '$' || c == '#' && !literalDeferred) && next == '{') {
                    int end = end(s, i + 2);
                    end = end < 0 ? s.length() : end;
                    found = true;
                    deferred |= c == '#';
                    parts.add(b.toString());
                    parts.add(s.substring(i, Math.min(s.length(), end + 1)));
                    b.setLength(0);
                    functions(s.substring(i + 2, end));
                    i = end;
                } else {
                    b.append(c);
                }
            }
            parts.add(b.toString());
            literal = found ? null : b.toString();
        }

        /** 「{」の次の位置から、対応する「}」の位置。引用符の中は読み飛ばす。無ければ -1。 */
        static int end(String s, int from) {
            int depth = 0;
            char quote = 0;
            for (int i = from; i < s.length(); i++) {
                char c = s.charAt(i);
                if (quote != 0) {
                    if (c == '\\') {
                        i++;
                    } else if (c == quote) {
                        quote = 0;
                    }
                } else if (c == '"' || c == '\'') {
                    quote = c;
                } else if (c == '{') {
                    depth++;
                } else if (c == '}' && depth-- == 0) {
                    return i;
                }
            }
            return -1;
        }

        /** 最初の EL の開始位置。無ければ -1。 */
        static int first(String s, boolean literalDeferred) {
            for (int i = 0; i + 1 < s.length(); i++) {
                if (s.charAt(i) == '\\') {
                    i++;
                } else if ((s.charAt(i) == '$' || s.charAt(i) == '#' && !literalDeferred) && s.charAt(i + 1) == '{') {
                    return i;
                }
            }
            return -1;
        }

        /** 式の外側の文字だけを書き換えた文字列。 */
        String mapText(java.util.function.UnaryOperator<String> f) {
            StringBuilder b = new StringBuilder();
            for (int i = 0; i < parts.size(); i++) {
                b.append(i % 2 == 0 ? f.apply(parts.get(i)) : parts.get(i));
            }
            return b.toString();
        }

        private static final Pattern CALL = Pattern.compile("'(?:[^'\\\\]|\\\\.)*'|\"(?:[^\"\\\\]|\\\\.)*\"|(?<dot>\\.\\s*)?(?<a>[\\p{L}_$][\\p{L}\\p{N}_$]*)(?:\\s*:\\s*(?<b>[\\p{L}_$][\\p{L}\\p{N}_$]*))?\\s*(?<open>\\()?");

        private void functions(String s) {
            Matcher m = CALL.matcher(s);
            while (m.find()) {
                if (m.group("open") == null || m.group("dot") != null || RESERVED.contains(m.group("a"))) {
                    continue;
                }
                String[] f = m.group("b") == null ? new String[] {null, m.group("a")} : new String[] {m.group("a"), m.group("b")};
                if (functions.stream().noneMatch(x -> Arrays.equals(x, f))) {
                    functions.add(f);
                }
            }
        }

        void resolve(Page page, Node at) {
            for (String[] f : functions) {
                Function x = null;
                if (f[0] != null) {
                    Library l = page.library(f[0]);
                    if (l == null) {
                        throw new JspError(CAT_TLD, at, "EL の関数の接頭辞 " + f[0] + " に、taglib の宣言がない");
                    }
                    x = l.functions.get(f[1]);
                    if (x == null) {
                        throw new JspError(CAT_TLD, at, "EL の関数 " + f[0] + ":" + f[1] + " が、" + l.uri + " に定義されていない");
                    }
                }
                resolved.add(x);
            }
        }
    }

    // ================================================================================================
    // Analyzer: Java を組み立てる前の下準備
    // ================================================================================================

    static final class Analyzer {
        private final Page page;
        private final boolean trim;
        private Node first;
        private StringBuilder joined;
        private int counter;
        private final Map<String, Integer> declaredAt = new HashMap<>();
        // 見た要素の記録（カスタムタグの入口で退避する）
        private boolean script;
        private boolean bean;
        private boolean include;
        private boolean param;
        private boolean set;
        private boolean vars;
        /** EL の関数の対応表。接頭辞:名前 → 変数名。 */
        private final Map<String, String> maps = new HashMap<>();
        private final StringBuilder mapFields = new StringBuilder();
        private final StringBuilder mapInit = new StringBuilder();
        private int mapCount;
        final List<String> pools = new ArrayList<>();

        private Analyzer(Page page) {
            this.page = page;
            this.trim = page.trim || page.unit.options.trimSpaces;
        }

        static Analyzer run(Page page) {
            Analyzer a = new Analyzer(page);
            a.collect(page.root);
            a.number(page.root, null);
            a.declare(page.root);
            a.join(page.root);
            a.flushText();
            a.functions(page.root);
            if (a.mapInit.length() > 0) {
                new Node(Kind.DECLARATION, null, 0, page.root).text = a.mapFields.toString();
                new Node(Kind.DECLARATION, null, 0, page.root).text = "static {\n" + a.mapInit + "}\n";
            }
            a.pools(page.root);
            return a;
        }

        /** スクリプト要素・include などが本体に含まれるかを、カスタムタグごとに調べる。 */
        private void collect(Node n) {
            boolean frame = n.kind == Kind.CUSTOM || n.kind == Kind.BODY || n.kind == Kind.ATTRIBUTE;
            boolean[] saved = {script, bean, include, param, set, vars};
            if (frame) {
                script = bean = include = param = set = vars = false;
            }
            for (Value v : n.values) {
                script |= v.kind == Value.EXPRESSION && n.kind != Kind.ATTRIBUTE;
            }
            switch (n.kind) {
                case SCRIPTLET: case EXPRESSION: case DECLARATION: script = true; break;
                case BEAN: bean = true; break;
                case INCLUDE: include = true; break;
                case PARAM: param = true; break;
                case SET: set = true; break;
                default: break;
            }
            if (n.kind != Kind.PARAM && n.kind != Kind.SET) {
                n.children().forEach(this::collect);
            }
            if (frame) {
                vars |= n.kind == Kind.CUSTOM && !(n.vars.isEmpty() && n.tag.variables.isEmpty());
                n.scriptless = !script;
                n.hasBean = bean;
                n.hasInclude = include;
                n.hasParam = param;
                n.hasSet = set;
                n.hasVars = vars;
                script |= saved[0];
                bean |= saved[1];
                include |= saved[2];
                param |= saved[3];
                set |= saved[4];
                vars |= saved[5];
            }
        }

        private void number(Node n, Node outer) {
            boolean tag = n.kind == Kind.CUSTOM;
            n.outer = outer;
            for (Node c : n.children()) {
                number(c, tag ? n : outer);
            }
            if (tag) {
                n.order = counter++;
            }
        }

        /** タグが作る変数を、どのタグの位置で宣言するかを決める。 */
        private void declare(Node n) {
            if (n.kind == Kind.CUSTOM) {
                declare(n, 1);
                declare(n, 0);
            }
            n.children().forEach(this::declare);
            if (n.kind == Kind.CUSTOM) {
                declare(n, 2);
            }
        }

        private void declare(Node n, int scope) {
            int range = scope == 0 ? n.order : n.outer == null ? Integer.MAX_VALUE : n.outer.order;
            List<Var> out = new ArrayList<>();
            for (Var v : n.vars) {
                if (v.scope == scope && v.declare && (!declaredAt.containsKey(v.name) || range > declaredAt.get(v.name))) {
                    declaredAt.put(v.name, range);
                    out.add(v);
                }
            }
            n.declared.set(scope, out);
        }

        /** 続いているテキストを 1 個にまとめる。間に page・taglib などのディレクティブがあっても続きとみなす。 */
        private void join(Node n) {
            if (n.kind == Kind.DIRECTIVE) {
                return;
            }
            if (n.kind == Kind.TEXT) {
                if (trim && n.text.chars().allMatch(c -> Character.isWhitespace((char) c))) {
                    n.text = "";
                } else if (first == null) {
                    first = n;
                    joined = new StringBuilder(n.text);
                } else {
                    joined.append(n.text);
                    n.text = "";
                }
                return;
            }
            if (n.kind != Kind.ROOT) {
                flushText();
            }
            if (n.body != null) {
                n.children().forEach(this::join);
                flushText();
            }
        }

        private void flushText() {
            if (first != null) {
                first.text = joined.toString();
                first = null;
            }
        }

        private void functions(Node n) {
            if (n.el != null) {
                functions(n.el);
            }
            for (Value v : n.values) {
                if (v.el != null) {
                    functions(v.el);
                }
            }
            n.children().forEach(this::functions);
        }

        private void functions(El el) {
            if (el.functions.isEmpty()) {
                return;
            }
            String same = null;
            boolean known = true;
            for (int i = 0; i < el.functions.size() && known; i++) {
                String m = maps.get(key(el, i));
                known = m != null && (same == null || same.equals(m));
                same = m;
            }
            if (known) {
                el.mapName = same;
                return;
            }
            String name = "_jspx_fnmap_" + mapCount++;
            mapFields.append("private static org.apache.jasper.runtime.ProtectedFunctionMapper ").append(name).append(";\n");
            boolean one = el.functions.size() == 1;
            mapInit.append("  ").append(name).append("= org.apache.jasper.runtime.ProtectedFunctionMapper").append(one ? "" : ".getInstance();\n");
            for (int i = 0; i < el.functions.size(); i++) {
                Function f = el.resolved.get(i);
                mapInit.append(one ? ".getMapForFunction(" : "  " + name + ".mapFunction(");
                if (f == null) {
                    mapInit.append("null, null, null, null);\n");
                } else {
                    mapInit.append('"').append(String.join(":", el.functions.get(i))).append("\", ").append(f.owner.replace('$', '.')).append(".class, \"").append(f.method).append("\", new Class[] {");
                    String sep = "";
                    for (String p : f.parameters) {
                        int array = p.indexOf('[');
                        int dims = array < 0 ? 0 : p.length() - p.replace("[", "").length();
                        mapInit.append(sep).append(dims == 0 ? p + ".class" : "java.lang.reflect.Array.newInstance(" + p.substring(0, array) + ".class," + (dims == 1 ? "0" : "new int[" + dims + "]") + ").getClass()");
                        sep = ", ";
                    }
                    mapInit.append("});\n");
                }
                maps.put(key(el, i), name);
            }
            el.mapName = name;
        }

        private String key(El el, int i) {
            String[] f = el.functions.get(i);
            return f[0] + ":" + f[1] + ":" + page.prefixes.get(f[0]);
        }

        /** タグハンドラーを使い回すためのプールの変数名。同じ属性の組み合わせごとに 1 個。 */
        private void pools(Node n) {
            if (n.kind == Kind.CUSTOM && !n.tag.simple) {
                List<String> names = new ArrayList<>();
                n.values.forEach(v -> names.add(v.name));
                names.sort(Collections.reverseOrder());
                n.pool = identifier("_jspx_tagPool_" + n.prefix + "_" + n.name.substring(n.name.indexOf(':') + 1) + (names.isEmpty() ? "" : "&_" + String.join("_", names)) + (n.empty() ? "_nobody" : ""));
                if (!pools.contains(n.pool)) {
                    pools.add(n.pool);
                }
            }
            n.children().forEach(this::pools);
        }
    }

    // ================================================================================================
    // Generator, Out: Java ソースの組立て
    // ================================================================================================

    /** 組み立て中の Java と、JSP の行との対応。 */
    static final class Out {
        private final StringBuilder text = new StringBuilder();
        private int line = 1;
        /** [JSP のファイル, JSP の行, 繰返し, Java の行, 1 行ごとの増分]。 */
        private final List<Object[]> map = new ArrayList<>();

        Out ln(String s) {
            text.append(s).append('\n');
            for (int i = 0; i < s.length(); i++) {
                line += s.charAt(i) == '\n' ? 1 : 0;
            }
            line++;
            return this;
        }

        String text() {
            return text.toString();
        }

        void append(Out o) {
            for (Object[] m : o.map) {
                map.add(new Object[] {m[0], m[1], m[2], (Integer) m[3] + line - 1, m[4]});
            }
            text.append(o.text);
            line += o.line - 1;
        }

        /** begin 行目から今の行までが、JSP の 1 行に対応する。 */
        void mark(Node n, int begin) {
            if (n.file != null && line > begin) {
                map.add(new Object[] {n.file, n.line, 1, begin, line - begin});
            }
        }

        /** begin 行目から count 行が、JSP の連続する行に 1 行ずつ対応する。 */
        void lines(Node n, int offset, int begin, int count) {
            if (n.file != null && count > 0) {
                map.add(new Object[] {n.file, n.line + offset, count, begin, 1});
            }
        }

        /** Java の行に対応する [ファイル, 行]。最も狭い範囲を選ぶ。 */
        Object[] find(int java) {
            Object[] best = null;
            int size = Integer.MAX_VALUE;
            for (Object[] m : map) {
                int from = (Integer) m[3];
                int count = (Integer) m[2] * (Integer) m[4];
                if (java >= from && java < from + count && count < size) {
                    size = count;
                    best = new Object[] {m[0], (Integer) m[1] + (java - from) / (Integer) m[4]};
                }
            }
            return best;
        }

        /** JSR-45 の書式（SourceDebugExtension 属性と同じ）。 */
        String smap(String javaName) {
            if (map.isEmpty()) {
                return null;
            }
            List<Object> files = new ArrayList<>();
            StringBuilder b = new StringBuilder();
            int last = -1;
            for (Object[] m : map) {
                int id = files.indexOf(m[0]);
                if (id < 0) {
                    id = files.size();
                    files.add(m[0]);
                }
                b.append(m[1]).append(id == last ? "" : "#" + id).append((Integer) m[2] == 1 ? "" : "," + m[2]).append(':').append(m[3]).append((Integer) m[4] == 1 ? "" : "," + m[4]).append('\n');
                last = id;
            }
            StringBuilder h = new StringBuilder("SMAP\n").append(javaName).append("\nJSP\n*S JSP\n*F\n");
            for (int i = 0; i < files.size(); i++) {
                String f = (String) files.get(i);
                h.append("+ ").append(i).append(' ').append(f.substring(f.lastIndexOf('/') + 1)).append('\n').append(f.substring(1)).append('\n');
            }
            return h.append("*L\n").append(b).append("*E\n").toString();
        }
    }

    static final class Generator {
        private static final String LIB = "org.apache.jasper.runtime.JspRuntimeLibrary";
        private static final String CONTEXT = "jakarta.servlet.jsp.PageContext";
        private static final String WRITER = "jakarta.servlet.jsp.JspWriter";
        private static final String TAGEXT = "jakarta.servlet.jsp.tagext.";
        private static final String SKIP = "jakarta.servlet.jsp.SkipPageException";
        private static final int CHUNK = 1024;

        private final Unit unit;
        private final Page page;
        private final Analyzer analysis;
        private final Options options;
        private final boolean tagFile;
        private final boolean pooling;
        private final List<Out> methods = new ArrayList<>();
        private final List<Out> fragments = new ArrayList<>();
        private final Map<String, Integer> tagCount = new HashMap<>();
        private final Map<String, String> charArrays = new LinkedHashMap<>();
        private int jspId;
        private Out out = new Out();
        // 今いる場所の情報
        private String parent;
        private boolean parentSimple;
        private String pushCount;
        private String bodyOwner;
        private boolean inFragment;
        private int depth;

        private Generator(Unit unit, Page page) {
            this.unit = unit;
            this.page = page;
            this.options = unit.options;
            this.tagFile = page.tagFile != null;
            this.pooling = options.pooling && page.settings.get("extends") == null;
            page.parse();
            this.analysis = Analyzer.run(page);
        }

        static Out generate(Unit unit, Page page) {
            Generator g = new Generator(unit, page);
            if (g.tagFile) {
                g.tagHandler();
            } else {
                g.servlet();
            }
            return g.out;
        }

        // ---- ページ全体 ----

        private void head(String kind, String parents) {
            out.ln("/*").ln(" * 憶測モードで組み立てた Java（Jastow が書き出すものと同じ形。実際のコンパイルに使われるものではない）").ln(" */");
            out.ln("package " + unit.packageName + ";").ln("");
            for (String i : page.imports) {
                out.ln("import " + i + ";");
            }
            out.ln("").ln("public final class " + unit.className + " extends " + parents + " {").ln("");
            declarations(page.root);
            out.ln("private static final jakarta.servlet.jsp.JspFactory _jspxFactory =").ln("        jakarta.servlet.jsp.JspFactory.getDefaultFactory();");
            out.ln("private static java.util.Map<java.lang.String,java.lang.Long> _jspx_dependants;");
            if (!page.dependants.isEmpty()) {
                out.ln("static {").ln("_jspx_dependants = new java.util.HashMap<java.lang.String,java.lang.Long>(" + page.dependants.size() + ");");
                for (String d : page.dependants) {
                    out.ln("_jspx_dependants.put(" + quote(d) + ", Long.valueOf(1700000000000L));");
                }
                out.ln("}");
            }
            Set<String> packages = new HashSet<>();
            Set<String> classes = new HashSet<>();
            for (String i : page.imports) {
                if (i.endsWith(".*")) {
                    packages.add(i.substring(0, i.length() - 2));
                } else {
                    classes.add(i);
                }
            }
            out.ln("private static final java.util.Set<java.lang.String> _jspx_imports_packages;").ln("private static final java.util.Set<java.lang.String> _jspx_imports_classes;").ln("static {");
            imports("_jspx_imports_packages", packages);
            imports("_jspx_imports_classes", classes);
            out.ln("}");
            if (tagFile) {
                out.ln("private jakarta.servlet.jsp.JspContext jspContext;").ln("private java.io.Writer _jspx_sout;");
            }
            if (pooling) {
                analysis.pools.forEach(p -> out.ln("private org.apache.jasper.runtime.TagHandlerPool " + p + ";"));
            }
            out.ln("private jakarta.el.ExpressionFactory _el_expressionfactory;").ln("private org.apache.tomcat.InstanceManager _jsp_instancemanager;");
        }

        private void imports(String field, Set<String> names) {
            if (names.isEmpty()) {
                out.ln(field + " = null;");
                return;
            }
            out.ln(field + " = new java.util.HashSet<>();");
            names.forEach(n -> out.ln(field + ".add(\"" + n + "\");"));
        }

        private void declarations(Node n) {
            if (n.kind == Kind.DIRECTIVE && n.attributes.get("info") != null && page.settings.containsKey("info")) {
                out.ln("public java.lang.String getServletInfo() {").ln("return " + quote(page.settings.remove("info")) + ";").ln("}");
            } else if (n.kind == Kind.DECLARATION) {
                code(n, n.text);
            }
            n.children().forEach(this::declarations);
        }

        /** JSP に書かれた Java をそのまま置く。 */
        private void code(Node n, String text) {
            int begin = out.line;
            out.ln(text);
            out.lines(n, 0, begin, out.line - begin);
        }

        private void commonMethods() {
            out.ln("public java.util.Map<java.lang.String,java.lang.Long> getDependants() {").ln("return _jspx_dependants;").ln("}");
            out.ln("public java.util.Set<java.lang.String> getPackageImports() {").ln("return _jspx_imports_packages;").ln("}");
            out.ln("public java.util.Set<java.lang.String> getClassImports() {").ln("return _jspx_imports_classes;").ln("}");
            out.ln("public boolean getErrorOnELNotFound() {").ln("return " + page.flag("errorOnELNotFound", false) + ";").ln("}");
            String config = tagFile ? "config" : "getServletConfig()";
            out.ln(tagFile ? "private void _jspInit(jakarta.servlet.ServletConfig config) {" : "public void _jspInit() {");
            if (pooling) {
                analysis.pools.forEach(p -> out.ln(p + " = org.apache.jasper.runtime.TagHandlerPool.getTagHandlerPool(" + config + ");"));
            }
            out.ln("_el_expressionfactory = _jspxFactory.getJspApplicationContext(" + config + ".getServletContext()).getExpressionFactory();");
            out.ln("_jsp_instancemanager = org.apache.jasper.runtime.InstanceManagerFactory.getInstanceManager(" + config + ");").ln("}");
            out.ln("public void _jspDestroy() {");
            if (pooling) {
                analysis.pools.forEach(p -> out.ln(p + ".release();"));
            }
            out.ln("}");
        }

        private void servlet() {
            String base = page.settings.getOrDefault("extends", "org.apache.jasper.runtime.HttpJspBase");
            head("servlet", base + "\n    implements org.apache.jasper.runtime.JspSourceDependent,\n                 org.apache.jasper.runtime.JspSourceImports,\n                 org.apache.jasper.runtime.JspSourceDirectives");
            commonMethods();
            boolean error = page.flag("isErrorPage", false);
            boolean session = page.flag("session", true);
            out.ln((page.flag("isThreadSafe", true) ? "public void " : "public synchronized void ")
                + "_jspService(final jakarta.servlet.http.HttpServletRequest request, final jakarta.servlet.http.HttpServletResponse response)");
            out.ln("        throws java.io.IOException, jakarta.servlet.ServletException {");
            if (!error) {
                out.ln("final java.lang.String _jspx_method = request.getMethod();");
                out.ln("if (!\"GET\".equals(_jspx_method) && !\"POST\".equals(_jspx_method) && !\"HEAD\".equals(_jspx_method) && "
                    + "!jakarta.servlet.DispatcherType.ERROR.equals(request.getDispatcherType())) {");
                out.ln("response.sendError(jakarta.servlet.http.HttpServletResponse.SC_METHOD_NOT_ALLOWED, \"JSPs only permit GET, POST or HEAD. Jasper also permits OPTIONS\");").ln("return;").ln("}");
            }
            out.ln("final " + CONTEXT + " pageContext;");
            if (session) {
                out.ln("jakarta.servlet.http.HttpSession session = null;");
            }
            if (error) {
                out.ln("java.lang.Throwable exception = " + LIB + ".getThrowable(request);").ln("if (exception != null) {");
                out.ln("response.setStatus(jakarta.servlet.http.HttpServletResponse.SC_INTERNAL_SERVER_ERROR);").ln("}");
            }
            out.ln("final jakarta.servlet.ServletContext application;").ln("final jakarta.servlet.ServletConfig config;").ln(WRITER + " out = null;");
            out.ln("final java.lang.Object page = this;").ln(WRITER + " _jspx_out = null;").ln(CONTEXT + " _jspx_page_context = null;");
            temporaries(page.root, new HashSet<>());
            out.ln("try {");
            out.ln("response.setContentType(" + quote(contentType()) + ");");
            if (options.poweredBy) {
                out.ln("response.addHeader(\"X-Powered-By\", \"JSP/3.1\");");
            }
            String buffer = page.settings.getOrDefault("buffer", "8kb");
            int size = buffer.equalsIgnoreCase("none") ? 0 : Integer.parseInt(buffer.replaceAll("(?i)kb$", "").trim()) * 1024;
            out.ln("pageContext = _jspxFactory.getPageContext(this, request, response,");
            out.ln("\t\t\t" + quote(page.settings.get("errorPage")) + ", " + session + ", " + size + ", " + page.flag("autoFlush", true) + ");");
            out.ln("_jspx_page_context = pageContext;").ln("application = pageContext.getServletContext();").ln("config = pageContext.getServletConfig();");
            if (session) {
                out.ln("session = pageContext.getSession();");
            }
            out.ln("out = pageContext.getOut();").ln("_jspx_out = out;");
            prolog();
            visit(page.root);
            out.ln("} catch (java.lang.Throwable t) {").ln("if (!(t instanceof " + SKIP + ")){").ln("out = _jspx_out;").ln("if (out != null && out.getBufferSize() != 0)").ln("try {");
            out.ln("if (response.isCommitted()) {").ln("out.flush();").ln("} else {").ln("out.clearBuffer();").ln("}").ln("} catch (java.io.IOException e) {}");
            out.ln("if (_jspx_page_context != null) _jspx_page_context.handlePageException(t);").ln("else throw new jakarta.servlet.ServletException(t);").ln("}");
            out.ln("} finally {").ln("_jspxFactory.releasePageContext(_jspx_page_context);").ln("}").ln("}");
            tail();
        }

        private String contentType() {
            String t = page.settings.getOrDefault("contentType", page.config.contentType);
            t = t == null ? page.source.xml ? "text/xml" : "text/html" : t;
            return t.contains("charset=") ? t : t + ";charset=UTF-8";
        }

        private void prolog() {
            String omit = page.output.get("omit-xml-declaration");
            if (omit != null && !Taglibs.truth(omit) || omit == null && page.source.xml && !page.jspRoot && !tagFile) {
                out.ln("out.write(\"<?xml version=\\\"1.0\\\" encoding=\\\"UTF-8\\\"?>\\n\");");
            }
            String root = page.output.get("doctype-root-element");
            if (root != null) {
                String id = page.output.get("doctype-public");
                out.ln("out.write(" + quote("<!DOCTYPE " + root + (id == null ? " SYSTEM \"" : " PUBLIC \"" + id + "\" \"") + page.output.get("doctype-system") + "\">\n") + ");");
            }
        }

        private void tail() {
            methods.forEach(out::append);
            if (!fragments.isEmpty()) {
                helper();
            }
            charArrays.forEach((text, name) -> out.ln("static char[] " + name + " = " + quote(text) + ".toCharArray();"));
            out.ln("}");
        }

        /** 入れ子の深いタグが作る変数の、退避先の宣言。 */
        private void temporaries(Node n, Set<String> seen) {
            if (n.kind == Kind.CUSTOM && n.nesting > 0) {
                for (Var v : n.vars) {
                    if (seen.add(v.name + "_" + n.nesting)) {
                        out.ln(v.type + " _jspx_" + v.name + "_" + n.nesting + " = null;");
                    }
                }
            }
            n.children().forEach(c -> temporaries(c, seen));
        }

        // ---- 節ごとの出力 ----

        private void visit(Node n) {
            int begin = out.line;
            switch (n.kind) {
                case ROOT: case INCLUDED: case GROUP:
                    visitBody(n);
                    break;
                case TEXT:
                    text(n);
                    break;
                case SCRIPTLET:
                    code(n, n.text);
                    break;
                case EXPRESSION:
                    code(n, "out.print(" + n.text + ");");
                    break;
                case EL:
                    out.ln("out.write(" + (n.el != null ? el(n.text, "java.lang.String", n.el) : quote(n.text)) + ");");
                    out.mark(n, begin);
                    break;
                case INCLUDE:
                    out.ln(LIB + ".include(request, response, " + target(n) + ", out, " + "true".equals(n.attributes.get("flush")) + ");");
                    out.mark(n, begin);
                    break;
                case FORWARD:
                    out.ln("if (true) {").ln("_jspx_page_context.forward(" + target(n) + ");").ln(leave()).ln("}");
                    out.mark(n, begin);
                    break;
                case GET:
                    get(n);
                    out.mark(n, begin);
                    break;
                case SET:
                    set(n);
                    out.mark(n, begin);
                    break;
                case BEAN:
                    bean(n);
                    out.mark(n, begin);
                    break;
                case RAW:
                    raw(n);
                    out.mark(n, begin);
                    break;
                case ELEMENT:
                    element(n);
                    out.mark(n, begin);
                    break;
                case BODY:
                    if (n.body != null && bodyOwner != null) {
                        String helper = fragment(n, bodyOwner);
                        out.ln(bodyOwner + ".setJspBody(" + helper + ");");
                    } else {
                        visitBody(n);
                    }
                    break;
                case INVOKE: case DO_BODY:
                    invoke(n);
                    out.mark(n, begin);
                    break;
                case CUSTOM:
                    custom(n);
                    break;
                default:
                    break;
            }
        }

        private void visitBody(Node n) {
            n.children().forEach(this::visit);
        }

        private String leave() {
            return tagFile || inFragment ? "throw new " + SKIP + "();" : depth > 0 ? "return true;" : "return;";
        }

        private void text(Node n) {
            String t = n.text;
            if (t.isEmpty()) {
                return;
            }
            int begin = out.line;
            if (t.length() <= 3) {
                int offset = 0;
                for (int i = 0; i < t.length(); i++) {
                    char c = t.charAt(i);
                    out.ln("out.write(" + (c == '\'' ? "'\\''" : c == '"' ? "'\"'" : "'" + quote(String.valueOf(c)).replaceAll("^\"|\"$", "") + "'") + ");");
                    out.lines(n, offset, out.line - 1, 1);
                    offset += c == '\n' ? 1 : 0;
                }
                return;
            }
            if (options.charArrays) {
                for (int i = 0; i < t.length(); i += 16384) {
                    String part = t.substring(i, Math.min(t.length(), i + 16384));
                    out.ln("out.write(" + charArrays.computeIfAbsent(part, k -> "_jspx_char_array_" + charArrays.size()) + ");");
                }
                out.mark(n, begin);
                return;
            }
            int from = 0;
            int offset = 0;
            int lines = 0;
            for (int i = 0; i < t.length(); i++) {
                if (t.charAt(i) == '\n') {
                    lines++;
                    if (options.mappedFile || i - from >= CHUNK) {
                        out.ln("out.write(" + quote(t.substring(from, i + 1)) + ");");
                        out.lines(n, offset, out.line - 1, 1);
                        from = i + 1;
                        offset = lines;
                    }
                }
            }
            if (from < t.length()) {
                out.ln("out.write(" + quote(t.substring(from)) + ");");
                out.lines(n, offset, out.line - 1, 1);
            }
        }

        // ---- 属性値 ----

        private String el(String text, String type, El el) {
            String box = box(type);
            String call = "(" + (box == null ? type : box) + ") org.apache.jasper.runtime.PageContextImpl.proprietaryEvaluate(" + quote(text) + ", " + type + ".class, (" + CONTEXT + ")"
                + context() + ", " + (el == null ? "null" : el.mapName) + ")";
            return box == null ? call : "(" + call + ")." + type + "Value()";
        }

        private String context() {
            return tagFile ? "this.getJspContext()" : "_jspx_page_context";
        }

        private static String box(String primitive) {
            switch (primitive) {
                case "boolean": return "java.lang.Boolean";
                case "byte": return "java.lang.Byte";
                case "char": return "java.lang.Character";
                case "short": return "java.lang.Short";
                case "int": return "java.lang.Integer";
                case "long": return "java.lang.Long";
                case "float": return "java.lang.Float";
                case "double": return "java.lang.Double";
                default: return null;
            }
        }

        private String attribute(Value v, boolean encode, String type) {
            String s = v.kind == Value.EXPRESSION ? v.text : v.kind == Value.EL ? el(v.text, type, v.el) : v.kind == Value.NAMED ? temporary(v.named) : quote(v.text);
            if (!encode || v.kind == Value.NAMED) {
                return s;
            }
            return LIB + ".URLEncode(" + (v.kind == Value.EXPRESSION ? "String.valueOf(" + s + ")" : s) + ", " + LIB + ".getURLCharacterEncoding(request))";
        }

        private String temporary(Node named) {
            if (named.temporary == null) {
                named.temporary = page.temporary();
            }
            return named.temporary;
        }

        /** jsp:attribute の本体を文字列にする文を出力し、変数名を返す。 */
        private String named(Node n) {
            String name = temporary(n);
            if (n.body == null) {
                out.ln("java.lang.String " + name + " = \"\";");
            } else if (n.body.size() == 1 && n.body.get(0).kind == Kind.TEXT) {
                out.ln("java.lang.String " + name + " = " + quote(n.body.get(0).text) + ";");
            } else {
                out.ln("out = _jspx_page_context.pushBody();");
                visitBody(n);
                out.ln("java.lang.String " + name + " = ((" + TAGEXT + "BodyContent)out).getString();").ln("out = _jspx_page_context.popBody();");
            }
            return name;
        }

        /** jsp:include と jsp:forward の、パラメーターを付けた宛先。 */
        private String target(Node n) {
            Value v = n.value("page");
            String page = v.kind == Value.NAMED ? named(v.named) : attribute(v, false, "java.lang.String");
            Node holder = n.child(Kind.BODY) != null ? n.child(Kind.BODY) : n;
            for (Node p : holder.children()) {
                if (p.kind == Kind.PARAM && p.value("value").kind == Value.NAMED) {
                    named(p.value("value").named);
                }
            }
            StringBuilder b = new StringBuilder(page);
            String separator = v.literal() ? page.indexOf('?') > 0 ? "\"&\"" : "\"?\"" : "((" + page + ").indexOf('?')>0? '&': '?')";
            for (Node p : holder.children()) {
                if (p.kind == Kind.PARAM) {
                    b.append(" + ").append(separator).append(" + ").append(LIB).append(".URLEncode(").append(quote(p.attributes.get("name"))).append(", ").append(LIB)
                        .append(".getURLCharacterEncoding(request))+ \"=\" + ").append(attribute(p.value("value"), true, "java.lang.String"));
                    separator = "\"&\"";
                }
            }
            return b.toString();
        }

        // ---- 標準アクション ----

        private Class<?> type(String name, Node at) {
            try {
                return Class.forName(name, false, page.tool.loader);
            } catch (ClassNotFoundException | LinkageError e) {
                throw new JspError(CAT_DEPENDENCY, at, "クラス " + name + " を読み込めない: " + e);
            }
        }

        private void get(Node n) {
            String name = n.attributes.get("name");
            String property = n.attributes.get("property");
            if (!page.beans.containsKey(name)) {
                if (!page.variables.contains(name)) {
                    throw new JspError(CAT_SYNTAX, n, "jsp:getProperty の対象 " + name + " が、先に jsp:useBean などで作られていない");
                }
                out.ln("out.write(" + LIB + ".toString(" + LIB + ".handleGetProperty(_jspx_page_context.findAttribute(\"" + name + "\"), \"" + property + "\")));");
                return;
            }
            Class<?> bean = type(page.beans.get(name), n);
            String method = null;
            try {
                for (PropertyDescriptor d : Introspector.getBeanInfo(bean).getPropertyDescriptors()) {
                    method = d.getName().equals(property) && d.getReadMethod() != null ? d.getReadMethod().getName() : method;
                }
            } catch (IntrospectionException | LinkageError e) {
                throw new JspError(CAT_DEPENDENCY, n, "クラス " + bean.getName() + " を調べられない: " + e);
            }
            if (method == null) {
                throw new JspError(CAT_SEMANTIC, n, "クラス " + bean.getName() + " に、読み取れるプロパティ " + property + " がない");
            }
            out.ln("out.write(" + LIB + ".toString((((" + bean.getCanonicalName() + ")_jspx_page_context.findAttribute(\"" + name + "\"))." + method + "())));");
        }

        private void set(Node n) {
            String property = n.attributes.get("property");
            String param = n.attributes.getOrDefault("param", property);
            Value v = n.value("value");
            String bean = "_jspx_page_context.findAttribute(\"" + n.attributes.get("name") + "\")";
            if ("*".equals(property)) {
                out.ln(LIB + ".introspect(" + bean + ", request);");
            } else if (v == null) {
                out.ln(LIB + ".introspecthelper(" + bean + ", \"" + property + "\", request.getParameter(\"" + param + "\"), request, \"" + param + "\", false);");
            } else if (v.kind == Value.EXPRESSION) {
                out.ln(LIB + ".handleSetProperty(" + bean + ", \"" + property + "\",").ln(v.text + ");");
            } else if (v.kind == Value.EL) {
                out.ln(LIB + ".handleSetPropertyExpression(" + bean + ", \"" + property + "\", " + quote(v.text) + ", _jspx_page_context, " + v.el.mapName + ");");
            } else {
                String value = v.kind == Value.NAMED ? named(v.named) : quote(v.text);
                out.ln(LIB + ".introspecthelper(" + bean + ", \"" + property + "\", " + value + ", null, null, false);");
            }
        }

        private void bean(Node n) {
            String name = n.attributes.get("id");
            String cls = n.attributes.get("class");
            String type = n.attributes.get("type");
            Value beanName = n.value("beanName");
            boolean create = false;
            if (cls != null) {
                String canonical = cls.replace('$', '.');
                try {
                    Class<?> c = Class.forName(cls, false, page.tool.loader);
                    canonical = c.getCanonicalName();
                    c.getConstructor();
                    create = Modifier.isPublic(c.getModifiers()) && !c.isInterface() && !Modifier.isAbstract(c.getModifiers());
                } catch (ReflectiveOperationException | LinkageError e) {
                    create = false;
                }
                cls = create ? canonical : cls;
                type = type == null ? canonical : type;
            }
            String scope = n.attributes.getOrDefault("scope", "page");
            String lock = scope.equals("session") || scope.equals("application") ? scope : null;
            String constant = CONTEXT + "." + scope.toUpperCase(Locale.ENGLISH) + "_SCOPE";
            out.ln(type + " " + name + " = null;");
            if (lock != null) {
                out.ln("synchronized (" + lock + ") {");
            }
            out.ln(name + " = (" + type + ") _jspx_page_context.getAttribute(" + quote(name) + ", " + constant + ");").ln("if (" + name + " == null){");
            if (cls == null && beanName == null) {
                out.ln("throw new java.lang.InstantiationException(\"bean " + name + " not found within scope\");");
            } else {
                if (create) {
                    out.ln(name + " = new " + cls + "();");
                } else {
                    String binary = beanName == null ? quote(cls) : beanName.kind == Value.NAMED ? named(beanName.named) : attribute(beanName, false, "java.lang.String");
                    out.ln("try {").ln(name + " = (" + type + ") java.beans.Beans.instantiate(this.getClass().getClassLoader(), " + binary + ");");
                    out.ln("} catch (java.lang.ClassNotFoundException exc) {").ln("throw new java.lang.InstantiationException(exc.getMessage());");
                    out.ln("} catch (java.lang.Exception exc) {").ln("throw new jakarta.servlet.ServletException(\"Cannot create bean of class \" + " + binary + ", exc);").ln("}");
                }
                out.ln("_jspx_page_context.setAttribute(" + quote(name) + ", " + name + ", " + constant + ");");
                visitBody(n);
            }
            out.ln("}");
            if (lock != null) {
                out.ln("}");
            }
        }

        private void raw(Node n) {
            StringBuilder b = new StringBuilder("out.write(").append(quote("<" + n.name + n.text));
            b.setLength(b.length() - 1);
            for (Value v : n.values) {
                b.append(' ').append(v.name).append("=\\\"");
                if (v.kind == Value.EL) {
                    b.append("\" + ").append(attribute(v, false, "java.lang.String")).append(" + \"\\\"");
                } else {
                    String q = quote(v.text.replace("\"", "&quot;"));
                    b.append(q, 1, q.length() - 1).append("\\\"");
                }
            }
            if (n.body == null) {
                out.ln(b.append("/>\");").toString());
                return;
            }
            out.ln(b.append(">\");").toString());
            visitBody(n);
            out.ln("out.write(\"</" + n.name + ">\");");
        }

        private void element(Node n) {
            Map<String, String> parts = new Hashtable<>();
            for (Value v : n.values) {
                if (v.name.equals("name") && v.kind != Value.NAMED) {
                    continue;
                }
                String head = "\" " + v.name + "=\\\"\" + ";
                if (v.kind != Value.NAMED) {
                    parts.put(v.name, " + " + head + attribute(v, false, "java.lang.Object") + " + \"\\\"\"");
                    continue;
                }
                Value omit = v.named.value("omit");
                String o = omit == null ? "false" : attribute(omit, false, "boolean");
                if (!o.equals("true")) {
                    String value = named(v.named);
                    parts.put(v.name, o.equals("false") ? " + " + head + value + " + \"\\\"\"" : " + (java.lang.Boolean.valueOf(" + o + ")?\"\":" + head + value + " + \"\\\"\")");
                }
            }
            String name = attribute(n.value("name"), false, "java.lang.String");
            boolean body = n.children().stream().anyMatch(c -> c.kind != Kind.ATTRIBUTE);
            out.ln("out.write(\"<\" + " + name + String.join("", parts.values()) + " + \"" + (body ? ">" : "/>") + "\");");
            if (body) {
                visitBody(n);
                out.ln("out.write(\"</\" + " + name + " + \">\");");
            }
        }

        /** タグファイルの中の jsp:invoke と jsp:doBody。 */
        private void invoke(Node n) {
            String reader = n.attributes.get("varReader");
            String var = n.attributes.get("var");
            boolean keep = reader != null || var != null;
            String target = n.kind == Kind.DO_BODY ? "getJspBody()" : accessor("get", n.attributes.get("fragment")) + "()";
            out.ln("((org.apache.jasper.runtime.JspContextWrapper) this.jspContext).syncBeforeInvoke();");
            out.ln(keep ? "_jspx_sout = new java.io.StringWriter();" : "_jspx_sout = null;");
            out.ln("if (" + target + " != null) {").ln(target + ".invoke(_jspx_sout);").ln("}");
            if (keep) {
                String scope = n.attributes.get("scope");
                out.ln("_jspx_page_context.setAttribute(" + (reader != null ? quote(reader) + ", new java.io.StringReader(_jspx_sout.toString())" : quote(var) + ", _jspx_sout.toString()")
                    + (scope == null ? "" : ", " + CONTEXT + "." + scope.toUpperCase(Locale.ENGLISH) + "_SCOPE") + ");");
            }
            if (n.kind == Kind.DO_BODY) {
                out.ln("jspContext.getELContext().putContext(jakarta.servlet.jsp.JspContext.class,getJspContext());");
            }
        }

        // ---- カスタムタグ ----

        private void custom(Node n) {
            int number = tagCount.merge(n.name, 1, Integer::sum) - 1;
            String local = n.name.substring(n.name.indexOf(':') + 1);
            String base = identifier(n.prefix + "_" + local + "_" + number);
            String handler = "_jspx_th_" + base;
            boolean separate = n.scriptless && !n.hasVars;
            Out saved = out;
            if (separate) {
                String method = "_jspx_meth_" + base;
                out.ln("if (" + method + "(" + (parent == null ? "" : parent + ", ") + "_jspx_page_context" + (pushCount == null ? "" : ", " + pushCount) + "))").ln(depth > 0 ? "return true;" : "return;");
                out = new Out();
                methods.add(out);
                depth++;
                out.ln("private boolean " + method + "(" + (parent == null ? "" : TAGEXT + "JspTag " + parent + ", ") + CONTEXT + " _jspx_page_context" + (pushCount == null ? "" : ", int[] " + pushCount) + ")");
                out.ln("        throws java.lang.Throwable {");
                if (!tagFile) {
                    out.ln(CONTEXT + " pageContext = _jspx_page_context;");
                }
                out.ln(WRITER + " out = _jspx_page_context.getOut();");
                locals(n);
            }
            n.vars.forEach(v -> page.variables.add(v.name));
            if (n.tag.simple) {
                simple(n, handler);
            } else {
                classic(n, handler, base);
            }
            if (separate) {
                out.ln("return false;").ln("}");
                depth--;
                out = saved;
            }
        }

        /** 別のメソッドへ分けた本体で使う、暗黙の変数。 */
        private void locals(Node n) {
            if (n.hasBean) {
                out.ln("jakarta.servlet.http.HttpSession session = _jspx_page_context.getSession();").ln("jakarta.servlet.ServletContext application = _jspx_page_context.getServletContext();");
            }
            if (n.hasBean || n.hasInclude || n.hasSet || n.hasParam) {
                out.ln("jakarta.servlet.http.HttpServletRequest request = (jakarta.servlet.http.HttpServletRequest)_jspx_page_context.getRequest();");
            }
            if (n.hasInclude) {
                out.ln("jakarta.servlet.http.HttpServletResponse response = (jakarta.servlet.http.HttpServletResponse)_jspx_page_context.getResponse();");
            }
        }

        private void create(Node n, String handler) {
            String c = n.tag.handler;
            out.ln(c + " " + handler + " = (new " + c + "());").ln("_jsp_instancemanager.newInstance(" + handler + ");");
        }

        private void classic(Node n, String handler, String base) {
            Tag t = n.tag;
            String eval = "_jspx_eval_" + base;
            String push = "_jspx_push_body_count_" + base;
            boolean pooled = pooling && !t.jspId;
            boolean twice = unit.lane.doubleCleanup;
            int begin = out.line;
            declareVars(n, 1);
            moveVars(n, 1, true);
            if (pooled) {
                out.ln(t.handler + " " + handler + " = (" + t.handler + ") " + n.pool + ".get(" + t.handler + ".class);");
                if (twice) {
                    out.ln("boolean " + handler + "_reused = false;");
                }
            } else {
                create(n, handler);
            }
            out.ln("try {");
            setters(n, handler);
            if (t.tryCatch) {
                out.ln("int[] " + push + " = new int[1];").ln("try {");
            }
            out.ln("int " + eval + " = " + handler + ".doStartTag();");
            if (!t.body) {
                syncVars(n, 1);
            }
            boolean empty = n.empty();
            String counter = t.tryCatch ? push : pushCount;
            if (!empty) {
                out.ln("if (" + eval + " != " + TAGEXT + "Tag.SKIP_BODY) {");
                declareVars(n, 0);
                moveVars(n, 0, true);
                if (t.body) {
                    out.ln("if (" + eval + " != " + TAGEXT + "Tag.EVAL_BODY_INCLUDE) {").ln("out = _jspx_page_context.pushBody();");
                    if (counter != null) {
                        out.ln(counter + "[0]++;");
                    }
                    out.ln(handler + ".setBodyContent((" + TAGEXT + "BodyContent) out);").ln(handler + ".doInitBody();").ln("}");
                    syncVars(n, 1);
                }
                syncVars(n, 0);
                if (t.iteration) {
                    out.ln("do {");
                }
            }
            out.mark(n, begin);

            String savedParent = parent;
            boolean savedSimple = parentSimple;
            String savedPush = pushCount;
            String savedOwner = bodyOwner;
            parent = handler;
            parentSimple = false;
            pushCount = t.tryCatch ? push : pushCount;
            bodyOwner = null;
            visitBody(n);
            parent = savedParent;
            parentSimple = savedSimple;
            pushCount = savedPush;
            bodyOwner = savedOwner;

            begin = out.line;
            if (!empty) {
                if (t.iteration) {
                    out.ln("int evalDoAfterBody = " + handler + ".doAfterBody();");
                    syncVars(n, 1);
                    syncVars(n, 0);
                    out.ln("if (evalDoAfterBody != " + TAGEXT + "BodyTag.EVAL_BODY_AGAIN)").ln("break;").ln("} while (true);");
                }
                moveVars(n, 0, false);
                if (t.body) {
                    out.ln("if (" + eval + " != " + TAGEXT + "Tag.EVAL_BODY_INCLUDE) {").ln("out = _jspx_page_context.popBody();");
                    if (counter != null) {
                        out.ln(counter + "[0]--;");
                    }
                    out.ln("}");
                }
                out.ln("}");
            }
            out.ln("if (" + handler + ".doEndTag() == " + TAGEXT + "Tag.SKIP_PAGE) {").ln(leave()).ln("}");
            syncVars(n, 1);
            if (t.tryCatch) {
                out.ln("} catch (java.lang.Throwable _jspx_exception) {").ln("while (" + push + "[0]-- > 0)").ln("out = _jspx_page_context.popBody();").ln(handler + ".doCatch(_jspx_exception);");
                out.ln("} finally {").ln(handler + ".doFinally();").ln("}");
            }
            if (pooled && twice) {
                out.ln(n.pool + ".reuse(" + handler + ");").ln(handler + "_reused = true;");
            }
            out.ln("} finally {");
            if (pooled && !twice) {
                out.ln(n.pool + ".reuse(" + handler + ");");
            } else {
                String release = handler + ".release();\n_jsp_instancemanager.destroyInstance(" + handler + ");";
                out.ln(pooled ? "if (!" + handler + "_reused) {\n" + release + "\n}" : release);
            }
            out.ln("}");
            declareVars(n, 2);
            syncVars(n, 2);
            moveVars(n, 1, false);
            out.mark(n, begin);
        }

        private void simple(Node n, String handler) {
            boolean twice = unit.lane.doubleCleanup;
            int begin = out.line;
            declareVars(n, 1);
            moveVars(n, 1, true);
            if (twice) {
                declareVars(n, 2);
            }
            create(n, handler);
            if (twice) {
                out.ln("try {");
            }
            setters(n, handler);
            if (n.child(Kind.BODY) == null) {
                if (!n.empty()) {
                    String helper = fragment(n, handler);
                    out.ln(handler + ".setJspBody(" + helper + ");");
                }
            } else {
                String saved = bodyOwner;
                bodyOwner = handler;
                visitBody(n);
                bodyOwner = saved;
            }
            out.ln(handler + ".doTag();");
            moveVars(n, 1, false);
            syncVars(n, 1);
            if (!twice) {
                declareVars(n, 2);
            }
            syncVars(n, 2);
            if (twice) {
                out.ln("} finally {");
            }
            out.ln("_jsp_instancemanager.destroyInstance(" + handler + ");");
            if (twice) {
                out.ln("}");
            }
            out.mark(n, begin);
        }

        private void setters(Node n, String handler) {
            Tag t = n.tag;
            String alias = null;
            if (t.simple) {
                for (Var v : t.variables) {
                    Value a = v.fromAttribute == null || t.file == null ? null : n.value(v.fromAttribute);
                    if (a != null) {
                        if (alias == null) {
                            alias = handler + "_aliasMap";
                            out.ln("java.util.HashMap " + alias + " = new java.util.HashMap();");
                        }
                        out.ln(alias + ".put(" + quote(v.name) + ", " + quote(a.text) + ");");
                    }
                }
                boolean map = t.file != null && t.variables.stream().anyMatch(v -> v.fromAttribute != null);
                out.ln(handler + ".setJspContext(_jspx_page_context" + (map ? ", " + alias : "") + ");");
            } else {
                out.ln(handler + ".setPageContext(_jspx_page_context);");
            }
            String adapter = "new " + TAGEXT + "TagAdapter((" + TAGEXT + "SimpleTag) ";
            if (tagFile && parent == null) {
                out.ln(handler + ".setParent(" + adapter + "this ));");
            } else if (!t.simple) {
                out.ln(handler + ".setParent(" + (parent == null ? "null" : parentSimple ? adapter + parent + ")" : "(" + TAGEXT + "Tag) " + parent) + ");");
            } else if (parent != null) {
                out.ln(handler + ".setParent(" + parent + ");");
            }
            for (Value v : n.values) {
                String value = tagAttribute(n, v, handler);
                if (v.dynamic) {
                    out.ln(handler + ".setDynamicAttribute(" + (v.uri == null || v.uri.isEmpty() ? "null" : quote(v.uri)) + ", " + quote(v.local) + ", " + value + ");");
                } else {
                    out.ln(handler + "." + accessor("set", v.local) + "(" + value + ");");
                }
            }
            if (t.jspId) {
                out.ln(handler + ".setJspId(\"jsp_" + Math.abs((long) unit.uri.hashCode()) + "_" + jspId++ + "\");");
            }
        }

        static String accessor(String prefix, String name) {
            return prefix + Character.toUpperCase(name.charAt(0)) + name.substring(1);
        }

        private String tagAttribute(Node n, Value v, String handler) {
            Attr a = v.attr;
            String type = v.dynamic ? "java.lang.Object" : a.type;
            if ("?".equals(type)) {
                throw new JspError(CAT_TLD, n, "タグ <" + n.name + "> のクラス " + n.tag.handler + " に、属性 " + v.local + " の setter がない");
            }
            if (v.kind == Value.EXPRESSION) {
                return v.text;
            }
            if (v.kind == Value.NAMED) {
                if (v.fragment()) {
                    String name = temporary(v.named);
                    out.ln(TAGEXT + "JspFragment " + name + " = " + fragment(v.named, handler) + ";");
                    return name;
                }
                String name = named(v.named);
                return v.dynamic ? name : convert(type, name, v.local, true);
            }
            boolean value = a != null && (a.deferredValue != null || type.equals("jakarta.el.ValueExpression") && v.kind == Value.EL);
            boolean method = a != null && (a.deferredMethod != null || type.equals("jakarta.el.MethodExpression") && v.kind == Value.EL);
            if (!value && !method) {
                return v.kind == Value.EL ? el(v.text, type, v.el) : v.dynamic ? quote(v.text) : convert(type, quote(v.text), v.local, false);
            }
            String context = context() + ".getELContext()";
            if (v.el != null && !v.el.mapName.equals("null")) {
                context = "new org.apache.jasper.el.ELContextWrapper(" + context + "," + v.el.mapName + ")";
            }
            String mark = quote(n.file + "(" + n.line + ",0) '" + v.text + "'");
            if (value) {
                String expected = a.deferredValue == null ? "java.lang.Object" : a.deferredValue;
                String s = "new org.apache.jasper.el.JspValueExpression(" + mark + ",_el_expressionfactory.createValueExpression(" + (v.el != null ? context + "," : "") + quote(v.text) + ","
                    + (expected.equals("void") ? "java.lang.Void.TYPE" : expected + ".class") + "))";
                return a.dynamicValue && (a.deferredValue == null || !v.text.contains("#{")) ? s + ".getValue(" + context() + ".getELContext())" : s;
            }
            String signature = a.deferredMethod == null ? "java.lang.Object x()" : a.deferredMethod.trim();
            String result = signature.split("\\s+")[0];
            List<String> parameters = new ArrayList<>();
            for (String p : signature.substring(signature.indexOf('(') + 1, signature.lastIndexOf(')')).split(",")) {
                if (!p.isBlank()) {
                    parameters.add(p.trim().split("\\s+")[0] + ".class");
                }
            }
            return "new org.apache.jasper.el.JspMethodExpression(" + mark + ",_el_expressionfactory.createMethodExpression(" + context + "," + quote(v.text) + ","
                + (result.equals("void") ? "java.lang.Void.TYPE" : result + ".class") + ",new java.lang.Class[] {" + String.join(",", parameters) + "}))";
        }

        /** 文字列で書かれた値を、setter の型へ合わせる。 */
        private static String convert(String type, String value, String attribute, boolean named) {
            String box = box(type);
            String boxed = box != null ? null : type.startsWith("java.lang.") ? type.substring(10) : null;
            if (type.equals("java.lang.String") || type.equals("java.lang.Object")) {
                return value;
            }
            String simple = box != null ? type : boxed != null && List.of("Boolean", "Byte", "Character", "Double", "Float", "Integer", "Short", "Long").contains(boxed) ? boxed : null;
            if (simple == null) {
                return "(" + type + ")" + LIB + ".getValueFromPropertyEditorManager(" + type + ".class, \"" + attribute + "\", " + value + ")";
            }
            if (named) {
                return box != null ? LIB + ".coerceTo" + (type.equals("int") ? "Int" : accessor("", type)) + "(" + value + ")" : "(" + type + ") " + LIB + ".coerce(" + value + ", " + type + ".class)";
            }
            String s = value.substring(1, value.length() - 1);
            String p = box != null ? type : boxed.equals("Integer") ? "int" : boxed.equals("Character") ? "char" : boxed.toLowerCase(Locale.ENGLISH);
            String literal;
            switch (p) {
                case "boolean": literal = String.valueOf(Boolean.parseBoolean(s)); break;
                case "char": literal = "((char) " + (s.isEmpty() ? 0 : (int) s.charAt(0)) + ")"; break;
                case "byte": case "short": literal = "((" + p + ") " + (s.isEmpty() ? "0" : s) + ")"; break;
                case "long": literal = (s.isEmpty() ? "0" : s) + "l"; break;
                case "float": literal = (s.isEmpty() ? "0.0" : s.replaceAll("[fF]$", "")) + "f"; break;
                case "double": literal = s.isEmpty() ? "0.0" : Double.toString(Double.parseDouble(s)); break;
                default: literal = s.isEmpty() ? "0" : s; break;
            }
            return box != null ? literal : "new " + type + "(" + literal + ")";
        }

        // ---- タグが作る変数 ----

        private void declareVars(Node n, int scope) {
            if (!inFragment) {
                n.declared.get(scope).forEach(v -> out.ln(v.type + " " + v.name + " = null;"));
            }
        }

        /** 同じタグの入れ子で上書きされる変数を退避し（save）、終わりに戻す。 */
        private void moveVars(Node n, int scope, boolean save) {
            if (n.nesting == 0 || inFragment) {
                return;
            }
            for (Var v : n.vars) {
                if (v.scope == scope && !n.declared.get(scope).contains(v)) {
                    String kept = "_jspx_" + v.name + "_" + n.nesting;
                    out.ln(save ? kept + " = " + v.name + ";" : v.name + " = " + kept + ";");
                }
            }
        }

        private void syncVars(Node n, int scope) {
            if (inFragment) {
                return;
            }
            for (Var v : n.vars) {
                if (v.scope == scope) {
                    out.ln(v.name + " = (" + v.type + ") _jspx_page_context.findAttribute(" + quote(v.name) + ");");
                }
            }
        }

        // ---- フラグメント（SimpleTag の本体） ----

        private String fragment(Node n, String handler) {
            int id = fragments.size();
            Out saved = out;
            out = new Out();
            fragments.add(out);
            out.ln((depth > 0 ? "public boolean invoke" : "public void invoke") + id + "( " + WRITER + " out ) ").ln("throws java.lang.Throwable").ln("{");
            locals(n);
            String savedParent = parent;
            boolean savedSimple = parentSimple;
            boolean savedFragment = inFragment;
            String savedPush = pushCount;
            String savedOwner = bodyOwner;
            parent = "_jspx_parent";
            parentSimple = true;
            inFragment = true;
            pushCount = pushCount == null ? null : "_jspx_push_body_count";
            bodyOwner = null;
            visitBody(n);
            parent = savedParent;
            parentSimple = savedSimple;
            inFragment = savedFragment;
            pushCount = savedPush;
            bodyOwner = savedOwner;
            out.ln(depth > 0 ? "return false;" : "return;").ln("}");
            out = saved;
            return "new Helper( " + id + ", _jspx_page_context, " + handler + ", " + pushCount + ")";
        }

        private void helper() {
            out.ln("private class Helper").ln("    extends org.apache.jasper.runtime.JspFragmentHelper").ln("{");
            out.ln("private " + TAGEXT + "JspTag _jspx_parent;").ln("private int[] _jspx_push_body_count;");
            out.ln("public Helper( int discriminator, jakarta.servlet.jsp.JspContext jspContext, " + TAGEXT + "JspTag _jspx_parent, int[] _jspx_push_body_count ) {");
            out.ln("super( discriminator, jspContext, _jspx_parent );").ln("this._jspx_parent = _jspx_parent;").ln("this._jspx_push_body_count = _jspx_push_body_count;").ln("}");
            fragments.forEach(out::append);
            out.ln("public void invoke( java.io.Writer writer )").ln("throws jakarta.servlet.jsp.JspException").ln("{").ln(WRITER + " out = null;");
            out.ln("if( writer != null ) {").ln("out = this.jspContext.pushBody(writer);").ln("} else {").ln("out = this.jspContext.getOut();").ln("}").ln("try {");
            out.ln("Object _jspx_saved_JspContext = this.jspContext.getELContext().getContext(jakarta.servlet.jsp.JspContext.class);");
            out.ln("this.jspContext.getELContext().putContext(jakarta.servlet.jsp.JspContext.class,this.jspContext);").ln("switch( this.discriminator ) {");
            for (int i = 0; i < fragments.size(); i++) {
                out.ln("case " + i + ":").ln("invoke" + i + "( out );").ln("break;");
            }
            out.ln("}").ln("jspContext.getELContext().putContext(jakarta.servlet.jsp.JspContext.class,_jspx_saved_JspContext);").ln("}");
            out.ln("catch( java.lang.Throwable e ) {").ln("if (e instanceof " + SKIP + ")").ln("    throw (" + SKIP + ") e;").ln("throw new jakarta.servlet.jsp.JspException( e );").ln("}");
            out.ln("finally {").ln("if( writer != null ) {").ln("this.jspContext.popBody();").ln("}").ln("}").ln("}").ln("}");
        }

        // ---- タグファイル ----

        private void tagHandler() {
            Tag t = page.tagFile.info;
            head("tag", TAGEXT + "SimpleTagSupport\n    implements org.apache.jasper.runtime.JspSourceDependent," + (t.dynamic ? "\n               " + TAGEXT + "DynamicAttributes," : "")
                + "\n    org.apache.jasper.runtime.JspSourceDirectives");
            boolean alias = t.variables.stream().anyMatch(v -> v.fromAttribute != null);
            out.ln("public void setJspContext(jakarta.servlet.jsp.JspContext ctx" + (alias ? ", java.util.Map aliasMap" : "") + ") {").ln("super.setJspContext(ctx);");
            String[] lists = {"_jspx_nested", "_jspx_at_begin", "_jspx_at_end"};
            for (String l : lists) {
                out.ln("java.util.ArrayList " + l + " = null;");
            }
            Set<Integer> seen = new HashSet<>();
            for (Var v : t.variables) {
                if (seen.add(v.scope)) {
                    out.ln(lists[v.scope] + " = new java.util.ArrayList();");
                }
                out.ln(lists[v.scope] + ".add(" + quote(v.name) + ");");
            }
            out.ln("this.jspContext = new org.apache.jasper.runtime.JspContextWrapper(this, ctx, _jspx_nested, _jspx_at_begin, _jspx_at_end, " + (alias ? "aliasMap" : "null") + ");").ln("}");
            out.ln("public jakarta.servlet.jsp.JspContext getJspContext() {").ln("return this.jspContext;").ln("}");
            if (t.dynamic) {
                out.ln("private java.util.HashMap _jspx_dynamic_attrs = new java.util.HashMap();");
            }
            t.attributes.values().forEach(a -> out.ln("private " + a.type + " " + identifier(a.name, false) + ";"));
            for (Attr a : t.attributes.values()) {
                String f = identifier(a.name, false);
                out.ln("public " + a.type + " " + accessor("get", a.name) + "() {").ln("return this." + f + ";").ln("}");
                out.ln("public void " + accessor("set", a.name) + "(" + a.type + " " + f + ") {").ln("this." + f + " = " + f + ";").ln("jspContext.setAttribute(\"" + a.name + "\", " + f + ");").ln("}");
            }
            if (t.dynamic) {
                out.ln("public void setDynamicAttribute(java.lang.String uri, java.lang.String localName, java.lang.Object value) throws jakarta.servlet.jsp.JspException {");
                out.ln("if (uri == null)").ln("_jspx_dynamic_attrs.put(localName, value);").ln("}");
            }
            commonMethods();
            out.ln("public void doTag() throws jakarta.servlet.jsp.JspException, java.io.IOException {");
            out.ln(CONTEXT + " _jspx_page_context = (" + CONTEXT + ")jspContext;");
            out.ln("jakarta.servlet.http.HttpServletRequest request = (jakarta.servlet.http.HttpServletRequest) _jspx_page_context.getRequest();");
            out.ln("jakarta.servlet.http.HttpServletResponse response = (jakarta.servlet.http.HttpServletResponse) _jspx_page_context.getResponse();");
            out.ln("jakarta.servlet.http.HttpSession session = _jspx_page_context.getSession();").ln("jakarta.servlet.ServletContext application = _jspx_page_context.getServletContext();");
            out.ln("jakarta.servlet.ServletConfig config = _jspx_page_context.getServletConfig();").ln(WRITER + " out = jspContext.getOut();").ln("_jspInit(config);");
            out.ln("jspContext.getELContext().putContext(jakarta.servlet.jsp.JspContext.class,jspContext);");
            attributesToPage(t, true);
            if (t.dynamic) {
                out.ln("_jspx_page_context.setAttribute(\"" + t.dynamicMap + "\", _jspx_dynamic_attrs);");
            }
            temporaries(page.root, new HashSet<>());
            out.ln("try {");
            prolog();
            visit(page.root);
            out.ln("} catch( java.lang.Throwable t ) {");
            for (String e : new String[] {SKIP, "java.io.IOException", "java.lang.IllegalStateException", "jakarta.servlet.jsp.JspException"}) {
                out.ln("if( t instanceof " + e + " )").ln("    throw (" + e + ") t;");
            }
            out.ln("throw new jakarta.servlet.jsp.JspException(t);").ln("} finally {");
            attributesToPage(t, false);
            out.ln("jspContext.getELContext().putContext(jakarta.servlet.jsp.JspContext.class,super.getJspContext());");
            out.ln("((org.apache.jasper.runtime.JspContextWrapper) jspContext).syncEndTagFile();");
            if (pooling && !analysis.pools.isEmpty()) {
                out.ln("_jspDestroy();");
            }
            out.ln("}").ln("}");
            tail();
        }

        /** 属性の値をページスコープの変数にする。遅延評価の属性は EL の変数にし、終わりに元へ戻す。 */
        private void attributesToPage(Tag t, boolean begin) {
            boolean mapper = false;
            int i = 0;
            for (Attr a : t.attributes.values()) {
                String get = accessor("get", a.name) + "()";
                if (a.deferredValue != null || a.deferredMethod != null) {
                    if (!begin) {
                        out.ln("_el_variablemapper.setVariable(" + quote(a.name) + ",_el_ve" + i + ");");
                    } else {
                        if (!mapper) {
                            out.ln("jakarta.el.VariableMapper _el_variablemapper = jspContext.getELContext().getVariableMapper();");
                            mapper = true;
                        }
                        out.ln("jakarta.el.ValueExpression _el_ve" + i + " = _el_variablemapper.setVariable(" + quote(a.name) + ","
                            + (a.deferredMethod != null ? "_el_expressionfactory.createValueExpression(" + get + ",jakarta.el.MethodExpression.class)" : get) + ");");
                    }
                } else if (begin) {
                    out.ln("if( " + get + " != null ) ").ln("_jspx_page_context.setAttribute(" + quote(a.name) + ", " + get + ");");
                }
                i++;
            }
        }
    }

    // ================================================================================================
    // Javac, Unused, ClassPatch: コンパイルと、できた class の仕上げ
    // ================================================================================================

    /** 上限超過の文。name が null なら static の初期化。 */
    static String tooLong(String name, String types, String note) {
        return (name == null ? "static の初期化" : "メソッド " + name + "(" + types + ")") + " が上限の 65,535 バイトを超える（" + note + "）";
    }

    static final class Javac {
        private static final JavaCompiler COMPILER = ToolProvider.getSystemJavaCompiler();
        private static final ThreadLocal<StandardJavaFileManager> FILES = ThreadLocal.withInitial(() -> COMPILER.getStandardFileManager(null, null, StandardCharsets.UTF_8));
        private static final ThreadLocal<Map<String, Iterable<JavaFileObject>>> LISTS = ThreadLocal.withInitial(HashMap::new);

        private Javac() {
        }

        /** javac が出力する class を、ファイルに書かずに受け取る。書いたファイルをすぐに読み直すと、ウイルス対策ソフトの検査を待たされる。 */
        private static final class Output extends javax.tools.ForwardingJavaFileManager<StandardJavaFileManager> {
            /** 「パッケージ/クラス.class」 → 中身。 */
            final Map<String, ByteArrayOutputStream> classes = new java.util.TreeMap<>();
            private final Map<String, Iterable<JavaFileObject>> lists;

            /** lists は、クラスパスにあるパッケージの中身。クラスパスは途中で変わらないので、ページのたびにフォルダーや JAR を調べ直さない。 */
            Output(StandardJavaFileManager files, Map<String, Iterable<JavaFileObject>> lists) {
                super(files);
                this.lists = lists;
            }

            @Override
            public Iterable<JavaFileObject> list(Location location, String name, Set<JavaFileObject.Kind> kinds, boolean recurse) throws IOException {
                // タグファイルのクラスは、使われるたびに増える
                if (location != javax.tools.StandardLocation.CLASS_PATH || name.startsWith("org.apache.jsp")) {
                    return super.list(location, name, kinds, recurse);
                }
                String key = name + "\t" + recurse + "\t" + kinds;
                Iterable<JavaFileObject> files = lists.get(key);
                if (files == null) {
                    files = super.list(location, name, kinds, recurse);
                    lists.put(key, files);
                }
                return files;
            }

            @Override
            public JavaFileObject getJavaFileForOutput(Location location, String name, JavaFileObject.Kind kind, javax.tools.FileObject sibling) {
                String file = name.replace('.', '/') + kind.extension;
                return new javax.tools.SimpleJavaFileObject(new File(file).toURI(), kind) {
                    @Override
                    public java.io.OutputStream openOutputStream() {
                        ByteArrayOutputStream b = new ByteArrayOutputStream(1 << 15);
                        classes.put(file, b);
                        return b;
                    }
                };
            }
        }

        /** コンパイルし、できた class（「パッケージ/クラス.class」 → 中身）を返す。診断は u に加える。 */
        static Map<String, ByteArrayOutputStream> compile(Unit u, File java, Out out, String source) throws IOException {
            StandardJavaFileManager standard = FILES.get();
            if (standard.getLocation(javax.tools.StandardLocation.SOURCE_PATH) == null) {
                // 設定するたびにすべての JAR が開かれるので、スレッドごとに 1 回だけにする
                List<File> path = new ArrayList<>(u.tool.classPath);
                path.add(u.tool.taglibs.prototypes);
                standard.setLocation(javax.tools.StandardLocation.CLASS_PATH, path);
                standard.setLocation(javax.tools.StandardLocation.SOURCE_PATH, List.of());
            }
            Output files = new Output(standard, LISTS.get());
            List<String> args = List.of("-source", version(u.options.source), "-target", version(u.options.target), "-g", "-proc:none", "-nowarn", "-Xlint:none", "-Xmaxerrs", "20",
                "-XDstringConcat=inline");

            // 型の間違いを見落とさないよう、元のソースのまま調べてから、読まれない変数を取り除く
            DiagnosticCollector<JavaFileObject> found = new DiagnosticCollector<>();
            JavacTask task = (JavacTask) COMPILER.getTask(null, files, found, args, null, List.of(new Text(java, source)));
            Iterable<? extends CompilationUnitTree> parsed = task.parse();
            if (report(u, java, out, found, true)) {
                return files.classes;
            }
            // JSP のコードは版や設定が変わっても同じなので、1 回調べれば足りる。生成されたコードは、この後のコンパイルで調べられる
            if (!u.tool.checked.contains(u.key())) {
                task.analyze();
                if (report(u, java, out, found, false)) {
                    return files.classes;
                }
                u.tool.checked.add(u.key());
            }
            String text = Unused.remove(parsed, Trees.instance(task).getSourcePositions(), source, false);
            boolean ok = true;
            if (text.equals(source)) {
                task.generate();
            } else {
                files.classes.clear();
                found = new DiagnosticCollector<>();
                ok = COMPILER.getTask(null, files, found, args, null, List.of(new Text(java, text))).call();
                if (!ok && !limit(found)) {
                    // 取り除いた後の形が通らないときは、元のソースのままにする
                    files.classes.clear();
                    found = new DiagnosticCollector<>();
                    ok = COMPILER.getTask(null, files, found, args, null, List.of(new Text(java, source))).call();
                }
            }
            if (limit(found)) {
                // javac の並べ方のままだと上限を超えた。文字列の出力を短い目印に替えて通し、Reshape で元の長さに戻す
                task = (JavacTask) COMPILER.getTask(null, files, new DiagnosticCollector<>(), args, null, List.of(new Text(java, source)));
                text = Unused.remove(task.parse(), Trees.instance(task).getSourcePositions(), source, true);
                files.classes.clear();
                if (COMPILER.getTask(null, files, new DiagnosticCollector<>(), args, null, List.of(new Text(java, text))).call()) {
                    return files.classes;
                }
            }
            if (!report(u, java, out, found, false) && !ok) {
                throw new IOException("javac が理由を示さずに失敗した");
            }
            return files.classes;
        }

        private static boolean limit(DiagnosticCollector<JavaFileObject> found) {
            return found.getDiagnostics().stream().anyMatch(d -> d.getCode().startsWith("compiler.err.limit.code"));
        }

        /** 「1.8」や「1.5」を javac の書き方にする。JDK 21 の javac が扱えるのは 8 以上。 */
        private static String version(String v) {
            String s = v.startsWith("1.") ? v.substring(2) : v;
            return s.matches("\\d+") && Integer.parseInt(s) > 8 ? s : "8";
        }

        private static final class Text extends javax.tools.SimpleJavaFileObject {
            private final String text;

            Text(File f, String text) {
                super(f.toURI(), JavaFileObject.Kind.SOURCE);
                this.text = text;
            }

            @Override
            public CharSequence getCharContent(boolean ignore) {
                return text;
            }
        }

        /**
         * 上限を超えたメソッド。javac の診断は名前を示さず、位置もメソッドの中の try 文などを指すことがあるので、構文木から探す。
         * 結果は [診断 ID, 名前, 引数の型]。static の初期化では ID だけ、分からなければ空。
         */
        private static List<String> method(Diagnostic<? extends JavaFileObject> d) throws IOException {
            List<String> r = new ArrayList<>();
            long at = d.getPosition();
            if (d.getSource() == null || at < 0) {
                return r;
            }
            JavacTask task = (JavacTask) COMPILER.getTask(null, null, new DiagnosticCollector<>(), List.of("-proc:none"), null, List.of(d.getSource()));
            CompilationUnitTree unit = task.parse().iterator().next();
            SourcePositions positions = Trees.instance(task).getSourcePositions();
            new TreeScanner<Void, Void>() {
                private String type;

                private void found(String id, String... name) {
                    r.clear();
                    r.add("BytecodeExceeds64KLimit" + id);
                    r.addAll(List.of(name));
                }

                @Override
                public Void scan(Tree n, Void p) {
                    return n != null && positions.getStartPosition(unit, n) <= at && at < positions.getEndPosition(unit, n) ? super.scan(n, p) : null;
                }

                @Override
                public Void visitClass(ClassTree n, Void p) {
                    String outer = type;
                    type = n.getSimpleName().toString();
                    // どのメンバーにも当たらなければ、JSP に書かれていないコンストラクター（フィールドの初期値が入る）
                    found("ForConstructor", type, "");
                    for (Tree m : n.getMembers()) {
                        if (positions.getStartPosition(unit, m) <= at && at < positions.getEndPosition(unit, m)
                            && (m instanceof BlockTree && ((BlockTree) m).isStatic()
                                || m instanceof VariableTree && ((VariableTree) m).getModifiers().getFlags().contains(javax.lang.model.element.Modifier.STATIC))) {
                            found("ForClinit");
                        }
                    }
                    super.visitClass(n, p);
                    type = outer;
                    return null;
                }

                @Override
                public Void visitMethod(MethodTree n, Void p) {
                    List<String> types = new ArrayList<>();
                    for (VariableTree v : n.getParameters()) {
                        types.add(v.getType().toString().replaceAll("[\\w$]+\\.(?=[\\w$])", ""));
                    }
                    boolean constructor = n.getReturnType() == null;
                    found(constructor ? "ForConstructor" : "", constructor ? type : n.getName().toString(), String.join(", ", types));
                    return super.visitMethod(n, p);
                }
            }.scan(unit, null);
            return r;
        }

        private static boolean report(Unit u, File java, Out out, DiagnosticCollector<JavaFileObject> found, boolean parsing) throws IOException {
            boolean error = false;
            for (Diagnostic<? extends JavaFileObject> d : found.getDiagnostics()) {
                if (d.getKind() != Diagnostic.Kind.ERROR) {
                    continue;
                }
                error = true;
                String code = d.getCode().replaceFirst("^compiler\\.err\\.", "");
                // 英語の既定文。Locale.ENGLISH では、日本語環境の javac が日本語の文を返す
                String english = d.getMessage(Locale.ROOT);
                String message = d.getMessage(null);
                String id = "javac:" + code;
                String category = parsing ? CAT_SYNTAX : CAT_SEMANTIC;
                List<String> args = new ArrayList<>();
                if (code.startsWith("limit.")) {
                    category = CAT_STRUCTURE;
                    if (code.startsWith("limit.code")) {
                        category = CAT_TOO_LONG;
                        id = "BytecodeExceeds64KLimit";
                        List<String> over = method(d);
                        if (!over.isEmpty()) {
                            id = over.get(0);
                            args.addAll(over.subList(1, over.size()));
                            message = tooLong(args.isEmpty() ? null : args.get(0), args.isEmpty() ? null : args.get(1), message);
                        }
                    } else if (code.startsWith("limit.string")) {
                        category = CAT_STRING;
                        id = "StringConstantIsExceedingUtf8Limit";
                    } else if (code.equals("limit.pool")) {
                        category = CAT_POOL;
                        id = "TooManyConstantsInConstantPool";
                    }
                } else if (code.startsWith("cant.resolve") && Pattern.compile("symbol:\\s+class ").matcher(english).find() || code.equals("doesnt.exist") || code.equals("cant.access")
                    || code.startsWith("cant.inherit") || code.startsWith("cannot.access") || code.equals("import.requires.canonical")) {
                    category = CAT_DEPENDENCY;
                }
                int line = (int) d.getLineNumber();
                Object[] at = out.find(line);
                u.diags.add(map("src", "javac", "name", id, "msg", message, "args", args, "category", category, "java", java.getPath(), "javaLine", line,
                    "jsp", at == null ? null : at[0], "jspLine", at == null ? null : at[1]));
            }
            return error;
        }
    }

    /**
     * ECJ は、一度も読まれないローカル変数への代入を出力しない（javac は出力する）。
     * 同じ大きさになるよう、読まれない変数の宣言を Java ソースから取り除き、右辺のメソッド呼出しだけを残す。行の位置は変えない。
     * そのまま文にできない右辺（型変換など）は Mark.pop(…) で囲み、Reshape で「捨てる命令」に替える。
     */
    static final class Unused extends TreeScanner<Void, Void> {
        private final CompilationUnitTree unit;
        private final SourcePositions positions;
        private final String text;
        private final boolean shrink;
        /** [開始位置, 終了位置, 置き換える文字列]。 */
        private final List<Object[]> edits = new ArrayList<>();

        private Unused(CompilationUnitTree unit, SourcePositions positions, String text, boolean shrink) {
            this.shrink = shrink;
            this.unit = unit;
            this.positions = positions;
            this.text = text;
        }

        static String remove(Iterable<? extends CompilationUnitTree> parsed, SourcePositions positions, String text, boolean shrink) {
            StringBuilder b = new StringBuilder(text.length());
            int copied = 0;
            for (CompilationUnitTree t : parsed) {
                Unused u = new Unused(t, positions, text, shrink);
                u.scan(t, null);
                // 大量の out.write の置換で、後続のソースを毎回移動しない。診断用の改行だけを元の位置に残す。
                u.edits.sort(java.util.Comparator.comparingInt(e -> (Integer) e[0]));
                for (Object[] e : u.edits) {
                    int from = (Integer) e[0];
                    int to = (Integer) e[1];
                    // 位置が不正な構文木を使ってソースを壊さない。
                    if (from < copied || to < from || to > text.length()) {
                        return text;
                    }
                    b.append(text, copied, from).append(e[2]);
                    for (int i = from; i < to; i++) {
                        if (text.charAt(i) == '\n') {
                            b.append('\n');
                        }
                    }
                    copied = to;
                }
            }
            return copied == 0 ? text : b.append(text, copied, text.length()).toString();
        }

        @Override
        public Void visitBlock(BlockTree n, Void p) {
            statements(n.getStatements());
            return super.visitBlock(n, p);
        }

        @Override
        public Void visitCase(CaseTree n, Void p) {
            if (n.getStatements() != null) {
                statements(n.getStatements());
            }
            return super.visitCase(n, p);
        }

        private void statements(List<? extends StatementTree> parsed) {
            boolean declares = false;
            for (StatementTree s : parsed) {
                declares |= s instanceof VariableTree;
            }
            if (!declares) {
                return;
            }
            // javac の List は連結リストで、size() と get() に要素数だけの時間がかかる。文の多い JSP のために配列へ写す
            List<StatementTree> list = new ArrayList<>(parsed);
            // 変数ごとに後ろの文をすべて調べ直さないよう、名前がどの文に出てくるかを先に 1 回だけ調べる
            Map<String, List<StatementTree>> uses = new HashMap<>();
            for (StatementTree s : list) {
                new TreeScanner<Void, Void>() {
                    @Override
                    public Void visitIdentifier(IdentifierTree n, Void p) {
                        List<StatementTree> l = uses.computeIfAbsent(n.getName().toString(), k -> new ArrayList<>());
                        if (l.isEmpty() || l.get(l.size() - 1) != s) {
                            l.add(s);
                        }
                        return null;
                    }
                }.scan(s, null);
            }
            Map<StatementTree, Integer> order = new java.util.IdentityHashMap<>();
            for (int i = 0; i < list.size(); i++) {
                order.put(list.get(i), i);
            }
            for (int i = 0; i < list.size(); i++) {
                if (!(list.get(i) instanceof VariableTree)) {
                    continue;
                }
                VariableTree v = (VariableTree) list.get(i);
                // javac は「int x = 0, y = 1;」の両変数に同じ開始位置を返す。
                // 個別に削ると宣言が壊れるので、一括宣言は残し、ほかの文の短縮は続ける。
                int last = i;
                while (last + 1 < list.size() && list.get(last + 1) instanceof VariableTree
                    && position(list.get(last + 1), true) == position(v, true)) {
                    last++;
                }
                if (last != i) {
                    i = last;
                    continue;
                }
                Uses u = new Uses(v.getName());
                for (StatementTree s : uses.getOrDefault(v.getName().toString(), List.of())) {
                    if (order.get(s) > i && !u.read) {
                        u.scan(s, null);
                    }
                }
                if (!u.read) {
                    cut(v, v.getInitializer());
                    for (int k = 0; k < u.writes.size(); k++) {
                        cut(u.statements.get(k), u.writes.get(k).getExpression());
                    }
                }
            }
        }

        /** 変数への代入を、右辺だけの文にする。何も起きない右辺なら文ごと消す。 */
        private void cut(Tree statement, ExpressionTree right) {
            int from = position(statement, true);
            int to = position(statement, false);
            if (right == null || right instanceof LiteralTree || right instanceof IdentifierTree || right instanceof MemberSelectTree) {
                edits.add(new Object[] {from, to, ""});
                return;
            }
            int start = position(right, true);
            if (right instanceof MethodInvocationTree || right instanceof NewClassTree) {
                edits.add(new Object[] {from, start, ""});
            } else if (!(right instanceof NewArrayTree || right instanceof LambdaExpressionTree || right instanceof MemberReferenceTree)) {
                edits.add(new Object[] {position(right, false), to, ");"});
                edits.add(new Object[] {from, start, "jspaudit.Mark.pop("});
            }
        }

        /** shrink のときは、out.write(文字か文字列) を Mark の呼出しに替える。 */
        @Override
        public Void visitExpressionStatement(ExpressionStatementTree n, Void p) {
            if (shrink && n.getExpression() instanceof MethodInvocationTree) {
                MethodInvocationTree m = (MethodInvocationTree) n.getExpression();
                Tree a = m.getMethodSelect().toString().equals("out.write") && m.getArguments().size() == 1 ? m.getArguments().get(0) : null;
                Object value = a instanceof LiteralTree ? ((LiteralTree) a).getValue() : null;
                String mark = value instanceof String ? "text" : value instanceof Character && (Character) value > 5 ? (Character) value > 127 ? "wide" : "letter"
                    : a instanceof IdentifierTree && a.toString().startsWith("_jspx_char_array_") ? "wide" : null;
                if (mark != null) {
                    edits.add(new Object[] {position(n, true), position(n, false), "jspaudit.Mark." + mark + "();"});
                }
            }
            return super.visitExpressionStatement(n, p);
        }

        /** shrink のときは、タグの本文の繰返しの終わり「int e = doAfterBody(); if (e != …) break; } while (true)」も短くする。 */
        @Override
        public Void visitDoWhileLoop(DoWhileLoopTree n, Void p) {
            List<? extends StatementTree> list = shrink && n.getStatement() instanceof BlockTree ? ((BlockTree) n.getStatement()).getStatements() : List.of();
            int size = list.size();
            if (size > 1 && list.get(size - 2) instanceof VariableTree && list.get(size - 1) instanceof IfTree && ((IfTree) list.get(size - 1)).getThenStatement() instanceof BreakTree
                && ((VariableTree) list.get(size - 2)).getName().contentEquals("evalDoAfterBody") && n.getCondition().toString().equals("(true)")) {
                ExpressionTree call = ((VariableTree) list.get(size - 2)).getInitializer();
                edits.add(new Object[] {position(list.get(size - 2), true), position(list.get(size - 1), false), ""});
                edits.add(new Object[] {position(n.getCondition(), true), position(n.getCondition(), false),
                    "(jspaudit.Mark.again(" + text.substring(position(call, true), position(call, false)) + "))"});
            }
            return super.visitDoWhileLoop(n, p);
        }

        private int position(Tree t, boolean start) {
            return (int) (start ? positions.getStartPosition(unit, t) : positions.getEndPosition(unit, t));
        }

        /** 1 つの変数の使われ方。文としての代入だけなら writes に、それ以外の使い方があれば read になる。 */
        private static final class Uses extends TreeScanner<Void, Void> {
            private final javax.lang.model.element.Name name;
            private final List<AssignmentTree> writes = new ArrayList<>();
            private final List<Tree> statements = new ArrayList<>();
            private boolean read;

            Uses(javax.lang.model.element.Name name) {
                this.name = name;
            }

            @Override
            public Void visitExpressionStatement(ExpressionStatementTree n, Void p) {
                if (n.getExpression() instanceof AssignmentTree) {
                    AssignmentTree a = (AssignmentTree) n.getExpression();
                    if (a.getVariable() instanceof IdentifierTree && ((IdentifierTree) a.getVariable()).getName().contentEquals(name)) {
                        writes.add(a);
                        statements.add(n);
                        return scan(a.getExpression(), p);
                    }
                }
                return super.visitExpressionStatement(n, p);
            }

            @Override
            public Void visitIdentifier(IdentifierTree n, Void p) {
                read |= n.getName().contentEquals(name);
                return null;
            }
        }
    }

    /**
     * javac と ECJ の、命令の並べ方の決まった違いを埋める。class ファイルの各メソッドを読み、次のものを ECJ の形に直して書き戻す。
     *   - finally を通る「return 定数」で、javac だけが入れる一時変数への出し入れをなくす
     *   - try の最後が return などで終わるとき、ECJ が出力しない goto をなくす（正常終了時の finally を、例外時の後ろへ移す）
     *   - 使われない catch 変数への保存（astore）を、捨てる命令（pop）にする
     *   - 「if (…) break; } while (true)」の 2 つの goto をなくす
     *   - finally へ入る例外の変数の番号、文字列の連結の始め方、switch の種類、ldc と ldc_w の選び方をそろえる
     * 実行はしないので、検証用の StackMapTable 属性は付けない。
     */
    static final class Reshape {
        private static final int GOTO = 167;
        private static final int GOTO_W = 200;

        private static final class Insn {
            int pc;
            int op;
            byte[] raw;
            /** 分岐先。switch では [既定, 各 case…]。 */
            Insn[] to;
            int offset;
            /** 並びの中の位置（finallyOrder の中だけで使う）。 */
            int index;
            /** 文字列の出力の目印か。 */
            boolean text;

            boolean jump() {
                return op >= 153 && op <= GOTO || op == 198 || op == 199 || op == GOTO_W;
            }

            /** 次の命令へ進まない命令か。 */
            boolean ends() {
                return op == GOTO || op == GOTO_W || op >= 172 && op <= 177 || op == 191 || op == 170 || op == 171;
            }

            /** ローカル変数の番号。store なら出し入れの向きが true。対象外の命令では -1。 */
            int local(boolean store) {
                int first = store ? 54 : 21;
                int packed = store ? 59 : 26;
                return op >= first && op < first + 5 ? raw[1] & 0xff : op >= packed && op < packed + 20 ? (op - packed) % 4
                    : op == 196 && (raw[1] & 0xff) >= first && (raw[1] & 0xff) < first + 5 ? (raw[2] & 0xff) << 8 | raw[3] & 0xff : -1;
            }
        }

        private final DataInputStream in;
        private final List<Insn> code = new ArrayList<>();
        private final Insn end = new Insn();
        private final List<Object[]> handlers = new ArrayList<>();
        private final List<Object[]> lines = new ArrayList<>();
        /** ローカル変数。[有効範囲の始まり, 終わり, 名前, 型, 番号]。範囲は元の位置で表す。 */
        private final List<int[]> variables = new ArrayList<>();
        private final Pool pool;
        private boolean wide;

        private Reshape(byte[] attribute, Pool pool) {
            this.pool = pool;
            in = new DataInputStream(new ByteArrayInputStream(attribute));
        }

        /** Code 属性 1 個の中身を作り直す。lineTable は LineNumberTable という名前の定数の番号。 */
        static byte[] code(byte[] attribute, int lineTable, Pool pool) throws IOException {
            Reshape r = new Reshape(attribute, pool);
            int stack = r.in.readUnsignedShort();
            int locals = r.in.readUnsignedShort();
            byte[] body = new byte[r.in.readInt()];
            r.in.readFully(body);
            r.read(body, lineTable);
            r.marks();
            r.returns();
            r.finallyOrder();
            r.catches();
            r.loops();
            r.slots();
            r.concat();
            r.switches();
            r.constants();
            byte[] result = r.write();
            ByteArrayOutputStream bytes = new ByteArrayOutputStream(attribute.length);
            DataOutputStream o = new DataOutputStream(bytes);
            o.writeShort(stack);
            o.writeShort(locals);
            o.writeInt(result.length);
            o.write(result);
            o.writeShort(r.handlers.size());
            for (Object[] h : r.handlers) {
                o.writeShort(((Insn) h[0]).offset);
                o.writeShort(((Insn) h[1]).offset);
                o.writeShort(((Insn) h[2]).offset);
                o.writeShort((Integer) h[3]);
            }
            o.writeShort(r.lines.isEmpty() ? 0 : 1);
            if (!r.lines.isEmpty()) {
                o.writeShort(lineTable);
                o.writeInt(2 + 4 * r.lines.size());
                o.writeShort(r.lines.size());
                for (Object[] l : r.lines) {
                    o.writeShort(((Insn) l[0]).offset);
                    o.writeShort((Integer) l[1]);
                }
            }
            return bytes.toByteArray();
        }

        private void read(byte[] b, int lineTable) throws IOException {
            Map<Integer, Insn> at = new HashMap<>();
            java.nio.ByteBuffer d = java.nio.ByteBuffer.wrap(b);
            List<int[]> targets = new ArrayList<>();
            for (int pc = 0; pc < b.length;) {
                Insn n = new Insn();
                n.pc = pc;
                n.op = b[pc] & 0xff;
                int length = length(d, pc);
                n.raw = Arrays.copyOfRange(b, pc, pc + length);
                int[] to = {};
                if (n.jump()) {
                    to = new int[] {pc + (n.op == GOTO_W ? d.getInt(pc + 1) : d.getShort(pc + 1))};
                } else if (n.op == 170 || n.op == 171) {
                    int p = pc + 4 - pc % 4;
                    int count = n.op == 170 ? d.getInt(p + 8) - d.getInt(p + 4) + 1 : d.getInt(p + 4);
                    to = new int[count + 1];
                    to[0] = pc + d.getInt(p);
                    for (int k = 0; k < count; k++) {
                        to[k + 1] = pc + d.getInt(n.op == 170 ? p + 12 + 4 * k : p + 12 + 8 * k);
                    }
                    n.raw = Arrays.copyOfRange(b, p, pc + length);
                }
                at.put(pc, n);
                code.add(n);
                targets.add(to);
                pc += length;
            }
            end.pc = b.length;
            at.put(b.length, end);
            for (int k = 0; k < code.size(); k++) {
                int[] to = targets.get(k);
                Insn[] x = new Insn[to.length];
                for (int j = 0; j < x.length; j++) {
                    x[j] = at.get(to[j]);
                }
                code.get(k).to = x;
            }
            int count = in.readUnsignedShort();
            for (int k = 0; k < count; k++) {
                handlers.add(new Object[] {at.get(in.readUnsignedShort()), at.get(in.readUnsignedShort()), at.get(in.readUnsignedShort()), in.readUnsignedShort()});
            }
            int attributes = in.readUnsignedShort();
            for (int k = 0; k < attributes; k++) {
                int name = in.readUnsignedShort();
                int size = in.readInt();
                if (name != lineTable) {
                    byte[] rest = in.readNBytes(size);
                    if ("LocalVariableTable".equals(pool.text(name))) {
                        for (int j = 2; j < size; j += 10) {
                            variables.add(new int[] {u2(rest, j), u2(rest, j) + u2(rest, j + 2), u2(rest, j + 4), u2(rest, j + 6), u2(rest, j + 8)});
                        }
                    }
                    continue;
                }
                int entries = in.readUnsignedShort();
                for (int j = 0; j < entries; j++) {
                    lines.add(new Object[] {at.get(in.readUnsignedShort()), in.readUnsignedShort()});
                }
            }
            // javac は離れた分岐があると「逆の条件で飛び越し + goto_w」にするので、いったん普通の分岐に戻す
            for (int k = 0; k + 1 < code.size(); k++) {
                Insn n = code.get(k);
                Insn next = code.get(k + 1);
                if (n.op == GOTO_W) {
                    n.op = GOTO;
                } else if (n.jump() && n.op != GOTO && next.op == GOTO_W && n.to[0] == (k + 2 < code.size() ? code.get(k + 2) : end)) {
                    n.op = negate(n.op);
                    n.to = next.to;
                    drop(k + 1, k + 2 < code.size() ? code.get(k + 2) : end);
                }
            }
            if (!code.isEmpty() && code.get(code.size() - 1).op == GOTO_W) {
                code.get(code.size() - 1).op = GOTO;
            }
        }

        private static int negate(int op) {
            return op >= 198 ? op ^ 1 : (op + 1 ^ 1) - 1;
        }

        private static int length(java.nio.ByteBuffer d, int pc) {
            int op = d.get(pc) & 0xff;
            if (op == 170 || op == 171) {
                int p = pc + 4 - pc % 4;
                return p - pc + (op == 170 ? 12 + 4 * (d.getInt(p + 8) - d.getInt(p + 4) + 1) : 8 + 8 * d.getInt(p + 4));
            }
            if (op == 196) {
                return (d.get(pc + 1) & 0xff) == 132 ? 6 : 4;
            }
            if (op == 16 || op == 18 || op >= 21 && op <= 25 || op >= 54 && op <= 58 || op == 188) {
                return 2;
            }
            if (op == 17 || op == 19 || op == 20 || op == 132 || op >= 153 && op <= 168 || op >= 178 && op <= 184 || op == 187 || op == 189 || op == 192 || op == 193 || op == 198 || op == 199) {
                return 3;
            }
            return op == 185 || op == 186 || op == GOTO_W || op == 201 ? 5 : op == 197 ? 4 : 1;
        }

        /** 命令を 1 個消す。それを指していたものは、代わりの命令を指すようにする。 */
        private void drop(int index, Insn instead) {
            Insn old = code.remove(index);
            for (Insn n : code) {
                for (int k = 0; k < n.to.length; k++) {
                    if (n.to[k] == old) {
                        n.to[k] = instead;
                    }
                }
            }
            for (Object[] h : handlers) {
                for (int k = 0; k < 3; k++) {
                    h[k] = h[k] == old ? instead : h[k];
                }
            }
            for (Object[] l : lines) {
                l[0] = l[0] == old ? instead : l[0];
            }
        }

        /** jspaudit.Mark の呼出しを、それが表す命令に替える。文字列の出力は「out を積む、値を積む、write を呼ぶ」と同じ長さの何もしない命令にする。 */
        private void marks() {
            for (int k = 0; k < code.size(); k++) {
                Insn n = code.get(k);
                if (n.op != 184 || !pool.text(pool.u2(pool.at(pool.u2(pool.at(u2(n.raw, 1)) + 1)) + 1)).equals("jspaudit/Mark")) {
                    continue;
                }
                String name = pool.text(pool.u2(pool.at(pool.u2(pool.at(u2(n.raw, 1)) + 3)) + 1));
                n.op = name.equals("pop") ? 87 : 0;
                n.raw = new byte[] {(byte) n.op};
                if (name.equals("again")) {
                    int slot = free(n.pc, n.pc);
                    variables.add(new int[] {n.pc, n.pc + 1, 0, 0, slot});
                    n.raw = new byte[slot < 4 ? 3 : slot < 256 ? 5 : 9];
                    code.get(k + 1).op = 159;
                } else if (n.op == 0) {
                    int out = variables.stream().filter(v -> v[0] <= n.pc && n.pc < v[1] && v[2] != 0 && pool.text(v[2]).equals("out")).mapToInt(v -> v[4]).max().orElse(5);
                    n.raw = new byte[(out < 4 ? 1 : out < 256 ? 2 : 4) + (name.equals("letter") ? 2 : 3) + 3];
                    n.text = name.equals("text");
                }
            }
        }

        /** from で有効か、from から to までの間に始まる変数の、次の番号。 */
        private int free(int from, int to) {
            int next = 0;
            for (int[] v : variables) {
                if (v[0] <= from && from < v[1] || v[0] >= from && v[0] < to) {
                    String type = v[3] == 0 ? "I" : pool.text(v[3]);
                    next = Math.max(next, v[4] + (type.equals("J") || type.equals("D") ? 2 : 1));
                }
            }
            return next;
        }

        private void returns() {
            for (int k = 1; k < code.size(); k++) {
                int local = code.get(k - 1).local(false);
                int op = code.get(k).op;
                if (op < 172 || op > 176 || local < 0) {
                    continue;
                }
                for (int j = k - 2; j > 0; j--) {
                    if (code.get(j).local(false) == local) {
                        break;
                    }
                    if (code.get(j).local(true) == local) {
                        Insn value = code.get(j - 1);
                        if (value.op >= 1 && value.op <= 20) {
                            Insn load = code.get(k - 1);
                            load.op = value.op;
                            load.raw = value.raw;
                            drop(j, code.get(j + 1));
                            drop(j - 1, code.get(j));
                            k -= 2;
                        }
                        break;
                    }
                }
            }
        }

        /**
         * javac は「本体、finally、goto 終わり、handler」、ECJ は「本体、goto finally、handler、finally」の順に並べる。
         * 本体の最後が「if (…) return;」などのとき、ECJ では条件分岐が直接 finally へ飛び、goto が要らなくなる。
         */
        private void finallyOrder() {
            Set<Insn> done = new HashSet<>();
            for (Object[] h : handlers) {
                Insn handler = (Insn) h[2];
                if ((Integer) h[3] != 0 || handler.local(true) < 0 || !done.add(handler)) {
                    continue;
                }
                for (int k = 0; k < code.size(); k++) {
                    code.get(k).index = k;
                }
                int at = handler.index;
                int last = at + 1;
                while (last < code.size() && !(code.get(last).op == 191 && code.get(last - 1).local(false) == handler.local(true))) {
                    last++;
                }
                int size = last - at - 2;
                if (size <= 0 || last >= code.size()) {
                    continue;
                }
                Insn after = last + 1 < code.size() ? code.get(last + 1) : end;
                int first = handlers.stream().map(x -> ((Insn) x[2]).index).filter(x -> x > size + 1 && x <= at && code.get(x - 1).op == GOTO && code.get(x - 1).to[0] == after)
                    .min(Integer::compare).orElse(-1);
                int from = first - 1 - size;
                int before = from > 0 ? code.get(from - 1).op : 0;
                if (before != 191 && (before < 172 || before > 177)) {
                    continue;
                }
                boolean same = true;
                for (int k = 0; k < size; k++) {
                    same &= code.get(from + k).op == code.get(at + 1 + k).op;
                }
                if (same) {
                    List<Insn> normal = new ArrayList<>(code.subList(from, from + size));
                    for (Object[] x : handlers) {
                        // 範囲の終わりは、移した後もその場所を指す
                        x[1] = x[1] == normal.get(0) ? code.get(first) : x[1];
                    }
                    drop(first - 1, after);
                    code.subList(from, from + size).clear();
                    code.addAll(last - size, normal);
                }
            }
        }

        private void catches() {
            for (Object[] h : handlers) {
                Insn n = (Insn) h[2];
                int local = n.local(true);
                if ((Integer) h[3] == 0 || local < 0) {
                    continue;
                }
                int from = n.pc + n.raw.length;
                int to = variables.stream().filter(v -> v[4] == local && v[0] == from).mapToInt(v -> v[1]).findFirst().orElse(from);
                if (code.stream().noneMatch(x -> x.pc >= from && x.pc < to && x.local(false) == local)) {
                    n.op = 87;
                    n.raw = new byte[] {87};
                }
            }
        }

        /** 「if (…) break; } while (true)」。ECJ は条件分岐を先頭へ直接戻し、javac が出す 2 つの goto を出さない。 */
        private void loops() {
            for (int k = 0; k + 2 < code.size(); k++) {
                Insn test = code.get(k);
                Insn leave = code.get(k + 1);
                Insn again = code.get(k + 2);
                if (test.jump() && test.op != GOTO && leave.op == GOTO && again.op == GOTO && test.to[0] == again && again.to[0].pc < again.pc
                    && leave.to[0] == (k + 3 < code.size() ? code.get(k + 3) : end)) {
                    Insn exit = leave.to[0];
                    test.to = again.to;
                    drop(k + 2, exit);
                    drop(k + 1, exit);
                }
            }
        }

        /** finally へ入る例外を入れておく変数の番号。javac は使ったことのない番号を、ECJ は try の中で使った番号の次を付ける。 */
        private void slots() {
            Map<Insn, Integer> starts = new HashMap<>();
            for (Object[] h : handlers) {
                if ((Integer) h[3] == 0 && ((Insn) h[2]).local(true) >= 0) {
                    starts.merge((Insn) h[2], h[0] == h[2] ? Integer.MAX_VALUE : ((Insn) h[0]).pc, Math::min);
                }
            }
            List<Insn> order = new ArrayList<>(starts.keySet());
            order.sort(java.util.Comparator.comparing(x -> x.pc));
            Map<Insn, Integer> slot = new HashMap<>();
            for (Insn n : order) {
                int start = starts.get(n);
                int local = n.local(true);
                int next = free(start, n.pc);
                for (Map.Entry<Insn, Integer> inner : slot.entrySet()) {
                    next = inner.getKey().pc >= start ? Math.max(next, inner.getValue() + 1) : next;
                }
                slot.put(n, next);
                int k = code.indexOf(n);
                variable(n, true, next);
                while (++k < code.size() && code.get(k).local(true) != local) {
                    if (code.get(k).local(false) == local) {
                        variable(code.get(k), false, next);
                        if (k + 1 < code.size() && code.get(k + 1).op == 191) {
                            break;
                        }
                    }
                }
            }
        }

        /** 参照型の変数の出し入れ（astore、aload）にする。 */
        private static void variable(Insn n, boolean store, int slot) {
            n.op = slot > 255 ? 196 : slot > 3 ? store ? 58 : 25 : (store ? 75 : 42) + slot;
            n.raw = slot > 255 ? new byte[] {(byte) 196, (byte) (store ? 58 : 25), (byte) (slot >> 8), (byte) slot} : slot > 3 ? new byte[] {(byte) n.op, (byte) slot} : new byte[] {(byte) n.op};
        }

        /** 文字列の連結。ECJ は先頭の文字列の定数を StringBuilder の引数にし、append を 1 回減らす。空文字列は足さない。 */
        private void concat() {
            for (int k = 0; k + 4 < code.size(); k++) {
                Insn load = code.get(k + 3);
                if (code.get(k).op == 187 && code.get(k + 1).op == 89 && code.get(k + 2).op == 183 && (load.op == 18 || load.op == 19) && code.get(k + 4).op == 182
                    && pool.text(pool.u2(pool.at(u2(code.get(k).raw, 1)) + 1)).equals("java/lang/StringBuilder")) {
                    if (pool.isEmptyString(operand(load))) {
                        drop(k + 4, code.get(k + 5));
                        drop(k + 3, code.get(k + 4));
                    } else {
                        drop(k + 2, load);
                    }
                }
            }
        }

        private static int u2(byte[] b, int at) {
            return (b[at] & 0xff) << 8 | b[at + 1] & 0xff;
        }

        private static int operand(Insn load) {
            return load.op == 18 ? load.raw[1] & 0xff : u2(load.raw, 1);
        }

        /** switch。ECJ は、値の幅が case の数の 2.5 倍より狭ければ tableswitch にする。 */
        private void switches() {
            for (Insn n : code) {
                if (n.op != 171 && n.op != 170 || n.to.length < 2) {
                    continue;
                }
                java.nio.ByteBuffer d = java.nio.ByteBuffer.wrap(n.raw);
                java.util.TreeMap<Integer, Insn> cases = new java.util.TreeMap<>();
                for (int k = 1; k < n.to.length; k++) {
                    if (n.op == 171) {
                        cases.put(d.getInt(8 * k), n.to[k]);
                    } else if (n.to[k] != n.to[0]) {
                        cases.put(d.getInt(4) + k - 1, n.to[k]);
                    }
                }
                if (cases.isEmpty()) {
                    continue;
                }
                long low = cases.firstKey();
                long width = cases.lastKey() - low;
                boolean table = (long) (cases.size() * 2.5) > width;
                n.op = table ? 170 : 171;
                int count = table ? (int) width + 1 : cases.size();
                Insn[] to = new Insn[count + 1];
                to[0] = n.to[0];
                java.nio.ByteBuffer raw = java.nio.ByteBuffer.allocate(table ? 12 + 4 * count : 8 + 8 * count);
                raw.putInt(4, table ? (int) low : count);
                if (table) {
                    raw.putInt(8, cases.lastKey());
                }
                int k = 1;
                for (Map.Entry<Integer, Insn> c : cases.entrySet()) {
                    if (table) {
                        to[(int) (c.getKey() - low) + 1] = c.getValue();
                    } else {
                        raw.putInt(8 * k, c.getKey());
                        to[k++] = c.getValue();
                    }
                }
                for (int j = 1; j <= count; j++) {
                    to[j] = to[j] == null ? to[0] : to[j];
                }
                n.to = to;
                n.raw = raw.array();
            }
        }

        /** 定数を読む命令の長さ（ldc は 2、ldc_w は 3 バイト）を、ECJ が付けるはずの番号で決める。番号の中身は合わせない。 */
        private void constants() {
            for (Insn n : code) {
                int op = n.op;
                if (n.text) {
                    n.raw = pool.useString(n.pc) <= 255 ? new byte[n.raw.length - 1] : n.raw;
                } else if (op == 18 || op == 19) {
                    int constant = operand(n);
                    boolean small = pool.use(constant) <= 255;
                    n.op = small ? 18 : 19;
                    n.raw = small ? new byte[] {18, (byte) constant} : new byte[] {19, (byte) (constant >> 8), (byte) constant};
                } else if (op == 20 || op >= 178 && op <= 187 || op == 189 || op == 192 || op == 193 || op == 197) {
                    pool.use(u2(n.raw, 1));
                }
            }
            for (Object[] h : handlers) {
                if ((Integer) h[3] != 0) {
                    pool.use((Integer) h[3]);
                }
            }
            pool.use("LineNumberTable");
            pool.use("LocalVariableTable");
            for (int[] v : variables) {
                if (v[2] != 0) {
                    pool.use(v[2]);
                    pool.use(v[3]);
                }
            }
            pool.use("StackMapTable");
        }

        private byte[] write() throws IOException {
            for (int pass = 0; pass < 2; pass++) {
                int pc = 0;
                for (Insn n : code) {
                    n.offset = pc;
                    pc += n.op == 170 || n.op == 171 ? 4 - pc % 4 + n.raw.length : n.jump() ? !wide ? 3 : n.op == GOTO ? 5 : 8 : n.raw.length;
                }
                end.offset = pc;
                for (Insn n : code) {
                    wide |= n.jump() && Math.abs(n.to[0].offset - n.offset) > 32767;
                }
            }
            ByteArrayOutputStream bytes = new ByteArrayOutputStream();
            DataOutputStream o = new DataOutputStream(bytes);
            for (Insn n : code) {
                if (n.op == 170 || n.op == 171) {
                    o.writeByte(n.op);
                    for (int k = n.offset % 4; k < 3; k++) {
                        o.writeByte(0);
                    }
                    java.nio.ByteBuffer d = java.nio.ByteBuffer.wrap(n.raw.clone());
                    d.putInt(0, n.to[0].offset - n.offset);
                    for (int k = 1; k < n.to.length; k++) {
                        d.putInt(n.op == 170 ? 8 + 4 * k : 4 + 8 * k, n.to[k].offset - n.offset);
                    }
                    o.write(d.array());
                } else if (!n.jump()) {
                    o.write(n.raw);
                } else if (!wide) {
                    o.writeByte(n.op);
                    o.writeShort(n.to[0].offset - n.offset);
                } else if (n.op == GOTO) {
                    o.writeByte(GOTO_W);
                    o.writeInt(n.to[0].offset - n.offset);
                } else {
                    o.writeByte(negate(n.op));
                    o.writeShort(8);
                    o.writeByte(GOTO_W);
                    o.writeInt(n.to[0].offset - n.offset - 3);
                }
            }
            return bytes.toByteArray();
        }
    }

    /** 定数プール。ECJ は定数を使った順に番号を付けるので、同じ順にたどって番号を求める。 */
    static final class Pool {
        private final byte[] b;
        private final int[] at;
        /** 一度読んだ文字列。メソッドや変数ごとに同じ定数を何度も調べるので、復号は 1 回にする。 */
        private final String[] texts;
        private final Map<Object, Integer> order = new HashMap<>();
        private int next = 1;
        /** 定数プールの次の位置。 */
        final int end;

        Pool(byte[] b) {
            this.b = b;
            at = new int[u2(8)];
            texts = new String[at.length];
            int i = 10;
            for (int k = 1; k < at.length; k++) {
                at[k] = i;
                int tag = b[i];
                k += tag == 5 || tag == 6 ? 1 : 0;
                i += tag == 1 ? 3 + u2(i + 1) : tag == 5 || tag == 6 ? 9 : tag == 7 || tag == 8 || tag == 16 || tag == 19 || tag == 20 ? 3 : tag == 15 ? 4 : 5;
            }
            end = i;
        }

        int size() {
            return at.length;
        }

        int at(int k) {
            return at[k];
        }

        int u2(int i) {
            return (b[i] & 0xff) << 8 | b[i + 1] & 0xff;
        }

        String text(int k) {
            if (texts[k] == null) {
                texts[k] = b[at[k]] == 1 ? new String(b, at[k] + 3, u2(at[k] + 1), StandardCharsets.UTF_8) : "";
            }
            return texts[k];
        }

        boolean isEmptyString(int k) {
            return b[at[k]] == 8 && u2(at[u2(at[k] + 1)] + 1) == 0;
        }

        void use(String text) {
            if (order.putIfAbsent(text, next) == null) {
                next++;
            }
        }

        /** 名前の分からない文字列の定数。 */
        int useString(int key) {
            int index = next;
            next += order.putIfAbsent(List.of(key), index) == null ? 2 : 0;
            return index;
        }

        int use(int k) {
            int tag = b[at[k]];
            Object key = tag == 1 ? text(k) : (Object) k;
            Integer known = order.get(key);
            if (known != null) {
                return known;
            }
            int index = next;
            order.put(key, index);
            next += tag == 5 || tag == 6 ? 2 : 1;
            if (tag >= 7 && tag <= 12) {
                use(u2(at[k] + 1));
                if (tag >= 9) {
                    use(u2(at[k] + 3));
                }
            }
            return index;
        }
    }

    /** class ファイルの各メソッドを Reshape に通し、SourceDebugExtension 属性（JSP の行との対応）を付け足す。 */
    static final class ClassPatch {
        private final byte[] b;
        private final Pool pool;
        private final Map<Integer, byte[]> codes = new HashMap<>();
        private final List<Object[]> tooLong;
        private final ByteArrayOutputStream bytes = new ByteArrayOutputStream();
        private final DataOutputStream out = new DataOutputStream(bytes);
        private int i;

        private ClassPatch(byte[] b, List<Object[]> tooLong) {
            this.b = b;
            this.tooLong = tooLong;
            pool = new Pool(b);
        }

        /** tooLong には、上限を超えたメソッドの [名前, 引数の型, 大きさ] を足す。 */
        static byte[] apply(byte[] b, String smap, List<Object[]> tooLong) throws IOException {
            return new ClassPatch(b, tooLong).apply(smap == null ? null : smap.getBytes(StandardCharsets.UTF_8));
        }

        private int u2(int at) {
            return pool.u2(at);
        }

        private int u4(int at) {
            return u2(at) << 16 | u2(at + 2);
        }

        private byte[] apply(byte[] smap) throws IOException {
            boolean add = smap != null && pool.size() < 65535;
            i = pool.end;
            pool.use(u2(i + 2));
            pool.use(u2(i + 4));
            int interfaces = u2(i + 6);
            for (int k = 0; k < interfaces; k++) {
                pool.use(u2(i + 8 + 2 * k));
            }
            i += 8 + 2 * interfaces;
            List<int[]> fields = members();
            List<int[]> methods = members();
            for (int[] f : fields) {
                pool.use(f[0]);
                pool.use(f[1]);
                for (int k = 2; k < f.length; k++) {
                    pool.use(u2(f[k]));
                    pool.use(u2(f[k] + 6));
                }
            }
            // ECJ は static の初期化を最初に置く
            methods.sort(java.util.Comparator.comparing(m -> !pool.text(m[0]).equals("<clinit>")));
            // LineNumberTable の定数プール索引は全メソッドで共通。クラスごとに一度だけ探す。
            int line = 0;
            for (int k = 1; k < pool.size() && line == 0; k++) {
                line = pool.at(k) != 0 && pool.text(k).equals("LineNumberTable") ? k : 0;
            }
            for (int[] m : methods) {
                method(m, line);
            }

            out.write(b, 0, 8);
            out.writeShort(pool.size() + (add ? 1 : 0));
            out.write(b, 10, pool.end - 10);
            if (add) {
                out.writeByte(1);
                out.writeUTF("SourceDebugExtension");
            }
            int from = pool.end;
            for (int at : new java.util.TreeSet<>(codes.keySet())) {
                byte[] code = codes.get(at);
                out.write(b, from, at - from);
                out.writeInt(code.length);
                out.write(code);
                from = at + 4 + u4(at);
            }
            out.write(b, from, i - from);
            out.writeShort(u2(i) + (add ? 1 : 0));
            out.write(b, i + 2, b.length - i - 2);
            if (add) {
                out.writeShort(pool.size());
                out.writeInt(smap.length);
                out.write(smap);
            }
            return bytes.toByteArray();
        }

        /** フィールドかメソッドの並び。1 件は [名前, 型, 属性の位置…]。 */
        private List<int[]> members() {
            List<int[]> result = new ArrayList<>();
            int n = u2(i);
            i += 2;
            for (int k = 0; k < n; k++) {
                int[] m = new int[2 + u2(i + 6)];
                m[0] = u2(i + 2);
                m[1] = u2(i + 4);
                i += 8;
                for (int a = 2; a < m.length; a++) {
                    m[a] = i;
                    i += 6 + u4(i + 2);
                }
                result.add(m);
            }
            return result;
        }

        private void method(int[] m, int line) throws IOException {
            pool.use(m[0]);
            pool.use(m[1]);
            int code = 0;
            for (int k = 2; k < m.length; k++) {
                String name = pool.text(u2(m[k]));
                if (name.equals("Code")) {
                    code = m[k];
                } else if (name.equals("Exceptions")) {
                    pool.use(name);
                    for (int j = 0; j < u2(m[k] + 6); j++) {
                        pool.use(u2(m[k] + 8 + 2 * j));
                    }
                } else if (name.equals("Signature")) {
                    pool.use(name);
                    pool.use(u2(m[k] + 6));
                }
            }
            if (code != 0) {
                pool.use("Code");
                byte[] shaped = Reshape.code(Arrays.copyOfRange(b, code + 6, code + 6 + u4(code + 2)), line, pool);
                codes.put(code + 2, shaped);
                int size = java.nio.ByteBuffer.wrap(shaped).getInt(4);
                if (size > 65535) {
                    List<String> types = new ArrayList<>();
                    Matcher t = Pattern.compile("(\\[*)(?:([BCDFIJSZ])|L([^;]+);)").matcher(pool.text(m[1]).replaceAll("^\\(|\\).*", ""));
                    while (t.find()) {
                        String type = t.group(2) == null ? t.group(3).replaceAll(".*[/$]", "")
                            : List.of("byte", "char", "double", "float", "int", "long", "short", "boolean").get("BCDFIJSZ".indexOf(t.group(2)));
                        types.add(type + "[]".repeat(t.group(1).length()));
                    }
                    tooLong.add(new Object[] {pool.text(m[0]), String.join(", ", types), size});
                }
            }
        }
    }

    // ================================================================================================
    // Stubs: API の代用品
    // ================================================================================================

    static final class Stubs {
        private static List<Library> libraries;

        private Stubs() {
        }

        /** engine/estimate の宣言からクラスを作る。同じ内容のものが既にあれば、それを使う。 */
        static synchronized File prepare(File definitions, File cache) throws Exception {
            byte[] api = Files.readAllBytes(new File(definitions, "api-stubs.txt").toPath());
            byte[] tags = Files.readAllBytes(new File(definitions, "taglibs.txt").toPath());
            java.security.MessageDigest md = java.security.MessageDigest.getInstance("SHA-256");
            md.update(api);
            md.update(tags);
            StringBuilder hash = new StringBuilder(System.getProperty("java.version").replaceAll("[^\\w.]", "_")).append("-jar-");
            for (byte x : Arrays.copyOf(md.digest(), 8)) {
                hash.append(String.format("%02x", x));
            }
            libraries = read(new String(tags, StandardCharsets.UTF_8));
            File done = new File(cache, hash.toString());
            if (new File(done, "ok").isFile()) {
                return done;
            }
            File work = new File(cache, hash + "." + ProcessHandle.current().pid());
            Files.createDirectories(work.toPath());
            Map<String, String> sources = new LinkedHashMap<>();
            String pkg = "";
            for (String l : new String(api, StandardCharsets.UTF_8).split("\r?\n")) {
                if (l.startsWith("package ")) {
                    pkg = l.substring(8, l.length() - 1);
                } else if (!l.isEmpty() && l.charAt(0) != '#') {
                    Matcher m = Pattern.compile("\\b(?:class|interface|enum) (\\w+)").matcher(l);
                    m.find();
                    sources.put(pkg + "." + m.group(1), "package " + pkg + "; " + l);
                }
            }
            pack(new File(work, "api.jar"), build(sources, List.of()));
            pack(new File(work, "jstl.jar"), build(handlers(), List.of(new File(work, "api.jar"))));
            Files.createFile(new File(work, "ok").toPath());
            try {
                Files.move(work.toPath(), done.toPath());
                return done;
            } catch (IOException e) {
                // 同時に動いた別のプロセスが先に作っていれば、それを使う
                return new File(done, "ok").isFile() ? done : work;
            }
        }

        private static void pack(File jar, Map<String, ByteArrayOutputStream> classes) throws IOException {
            try (java.util.jar.JarOutputStream out = new java.util.jar.JarOutputStream(new FileOutputStream(jar))) {
                for (Map.Entry<String, ByteArrayOutputStream> e : classes.entrySet()) {
                    out.putNextEntry(new JarEntry(e.getKey()));
                    e.getValue().writeTo(out);
                }
            }
        }

        /** 宣言だけのソースをコンパイルし、「パッケージ/クラス.class」 → 中身を返す。 */
        private static Map<String, ByteArrayOutputStream> build(Map<String, String> sources, List<File> path) throws IOException {
            JavaCompiler c = ToolProvider.getSystemJavaCompiler();
            StringWriter messages = new StringWriter();
            List<JavaFileObject> units = new ArrayList<>();
            sources.forEach((name, text) -> units.add(new Javac.Text(new File(name.replace('.', '/') + ".java"), text)));
            try (StandardJavaFileManager standard = c.getStandardFileManager(null, null, StandardCharsets.UTF_8)) {
                standard.setLocation(javax.tools.StandardLocation.CLASS_PATH, path);
                standard.setLocation(javax.tools.StandardLocation.SOURCE_PATH, List.of());
                Javac.Output files = new Javac.Output(standard, new HashMap<>());
                if (!c.getTask(messages, files, null, List.of("-source", "8", "-target", "8", "-g:none", "-proc:none", "-nowarn", "-Xlint:none"), null, units).call()) {
                    throw new IOException("API の代用品を作れない:\n" + messages);
                }
                return files.classes;
            }
        }

        static List<Library> libraries() {
            return libraries;
        }

        private static List<Library> read(String text) {
            List<Library> out = new ArrayList<>();
            List<Library> group = new ArrayList<>();
            boolean head = false;
            for (String l : text.split("\r?\n")) {
                if (l.isEmpty() || l.charAt(0) == '#') {
                    continue;
                }
                String[] p = l.split(" ");
                if (p[0].equals("lib")) {
                    if (!head) {
                        group = new ArrayList<>();
                    }
                    String[] h = p[1].split("=");
                    Library x = new Library(h[1]);
                    x.origin = "内蔵の定義（JSTL 3.0）!/META-INF/" + h[0];
                    x.version = Double.parseDouble(h[2]);
                    group.add(x);
                    out.add(x);
                    head = true;
                    continue;
                }
                head = false;
                for (Library x : group) {
                    if (p[0].equals("fn")) {
                        Function f = new Function();
                        f.name = p[1];
                        f.owner = p[2];
                        signature(f, l.substring(l.indexOf(p[2]) + p[2].length() + 1));
                        x.functions.put(f.name, f);
                        continue;
                    }
                    Tag t = new Tag();
                    t.uri = x.uri;
                    t.version = x.version;
                    t.name = p[1];
                    t.handler = p[2].replace("~", "org.apache.taglibs.standard.tag.");
                    t.iteration = p[3].contains("I");
                    t.body = p[3].contains("B");
                    t.tryCatch = p[3].contains("F");
                    t.simple = p[3].contains("S");
                    t.bodyContent = p[4];
                    for (int i = 5; i < p.length; i++) {
                        Matcher m = Pattern.compile("([\\w-]+):([\\w.\\[\\]]+)(\\*?)(\\+?)(?:~(.+))?").matcher(p[i]);
                        m.matches();
                        Attr a = new Attr(m.group(1));
                        a.type = full(m.group(2));
                        a.dynamicValue = !m.group(3).isEmpty();
                        a.required = !m.group(4).isEmpty();
                        a.deferredValue = m.group(5) == null ? null : full(m.group(5));
                        t.attributes.put(a.name, a);
                    }
                    x.tags.put(t.name, t);
                }
            }
            return out;
        }

        private static void signature(Function f, String s) {
            Taglibs.signature(f, s);
        }

        private static String full(String type) {
            return Character.isUpperCase(type.charAt(0)) ? "java.lang." + type : type;
        }

        /** JSTL のタグハンドラー。インターフェイスと setter だけを持つ。 */
        private static Map<String, String> handlers() {
            Map<String, Map<String, String>> setters = new LinkedHashMap<>();
            Map<String, Tag> kinds = new HashMap<>();
            Map<String, String> out = new LinkedHashMap<>();
            for (Library l : libraries) {
                for (Tag t : l.tags.values()) {
                    kinds.put(t.handler, t);
                    Map<String, String> s = setters.computeIfAbsent(t.handler, k -> new LinkedHashMap<>());
                    t.attributes.values().forEach(a -> s.put(a.name, a.type));
                }
                for (Function f : l.functions.values()) {
                    out.put(f.owner, header(f.owner) + " {}");
                }
            }
            setters.forEach((name, s) -> {
                Tag t = kinds.get(name);
                StringBuilder b = new StringBuilder(header(name)).append(" extends jakarta.servlet.jsp.tagext.").append(t.simple ? "SimpleTagSupport" : t.body ? "BodyTagSupport" : "TagSupport");
                b.append(t.tryCatch ? " implements jakarta.servlet.jsp.tagext.TryCatchFinally { public void doCatch(Throwable t) throws Throwable {} public void doFinally() {}" : " {");
                s.forEach((n, type) -> b.append(" public void ").append(Generator.accessor("set", n)).append('(').append(type).append(" v) {}"));
                out.put(name, b.append(" }").toString());
            });
            return out;
        }

        private static String header(String name) {
            int dot = name.lastIndexOf('.');
            return "package " + name.substring(0, dot) + "; public class " + name.substring(dot + 1);
        }

        /** タグファイルを使うページのコンパイルに必要な、同じ名前と setter だけのクラス。 */
        static void prototype(JspAuditEstimator tool, Tag t, File into) {
            boolean alias = t.variables.stream().anyMatch(v -> v.fromAttribute != null);
            StringBuilder b = new StringBuilder(header(t.handler)).append(" extends jakarta.servlet.jsp.tagext.SimpleTagSupport");
            b.append(t.dynamic ? " implements jakarta.servlet.jsp.tagext.DynamicAttributes { public void setDynamicAttribute(String a, String b, Object c) {}" : " {");
            b.append(alias ? " public void setJspContext(jakarta.servlet.jsp.JspContext a, java.util.Map b) {}" : "");
            t.attributes.values().forEach(a -> b.append(" public void ").append(Generator.accessor("set", a.name)).append('(').append(a.type).append(" v) {}"));
            try {
                for (Map.Entry<String, ByteArrayOutputStream> e : build(Map.of(t.handler, b.append(" }").toString()), tool.classPath).entrySet()) {
                    File file = new File(into, e.getKey());
                    Files.createDirectories(file.getParentFile().toPath());
                    Files.write(file.toPath(), e.getValue().toByteArray());
                }
            } catch (IOException e) {
                throw new JspError(CAT_DEPENDENCY, null, "タグファイル " + t.file.path + " の属性の型を読み込めない: " + e.getMessage());
            }
        }
    }
}
