/*
 * EAP の ZIP に含まれる Jastow と ECJ を呼び出す。利用者が指定した JDK でコンパイルする。
 *
 * ソースは 1 ファイルだが、ビルドするとクラス名で 3 つの JAR に分ける。それぞれ別のクラスローダーで読み込むため、
 * 境目（Main → ModuleLauncher → Engine）はリフレクションで呼び出す。
 *   Main             jspaudit-boot.jar    起動専用。引数の job ファイルを読み、ModuleLauncher を呼び出す
 *   ModuleLauncher   jspaudit-launch.jar  JBoss Modules で、翻訳エンジンと WAR のクラスローダーを組み立てる
 *   Engine           jspaudit-engine.jar  翻訳エンジンの入口。job の指定を読み、ページごとに翻訳・コンパイルする
 *   Session          jspaudit-engine.jar  Undertow の ServletContext と、JSP の実行環境
 *   AuditCompiler    jspaudit-engine.jar  Jastow の JDTCompiler を継承した観測用コンパイラ
 *   UnitRecord       jspaudit-engine.jar  1 ページ・1 タグ分の記録
 *   Reuse            jspaudit-engine.jar  生成された Java が、前の条件と同じページを見つける
 *   PageTree         jspaudit-engine.jar  構文木から、取込関係と使われたタグを読む
 *   Evidence         jspaudit-engine.jar  読み込んだ JAR・版・設定の証跡
 *   EcjMessages      jspaudit-engine.jar  ECJ の診断メッセージ
 *   ProductDefaults  jspaudit-engine.jar  製品の JspDefinition にある JSP 設定の既定値
 *   Tlds             jspaudit-engine.jar  TLD の読取り
 *   WebXml           jspaudit-engine.jar  web.xml の読取り
 *   WarResources     jspaudit-engine.jar  WAR の中身を Undertow へ渡す
 *   SafeXml          jspaudit-engine.jar  外部参照を許さない XML の読取り
 *   Events           jspaudit-engine.jar  進捗イベント（JSON）の出力
 */
package jspaudit;

import java.io.ByteArrayInputStream;
import java.io.File;
import java.io.FileDescriptor;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.PrintStream;
import java.io.PrintWriter;
import java.io.StringWriter;
import java.lang.reflect.Field;
import java.lang.reflect.InvocationTargetException;
import java.lang.reflect.Method;
import java.lang.reflect.Modifier;
import java.lang.reflect.Proxy;
import java.net.MalformedURLException;
import java.net.URI;
import java.net.URL;
import java.net.URLClassLoader;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.security.CodeSource;
import java.security.MessageDigest;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collection;
import java.util.Collections;
import java.util.Date;
import java.util.Enumeration;
import java.util.HashMap;
import java.util.HashSet;
import java.util.IdentityHashMap;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.TreeMap;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;
import java.util.concurrent.atomic.AtomicInteger;
import java.util.function.Function;
import java.util.jar.Attributes;
import java.util.jar.JarEntry;
import java.util.jar.JarFile;
import java.util.jar.Manifest;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import javax.xml.stream.XMLInputFactory;
import javax.xml.stream.XMLStreamConstants;
import javax.xml.stream.XMLStreamException;
import javax.xml.stream.XMLStreamReader;

import io.undertow.UndertowLogger;
import io.undertow.io.IoCallback;
import io.undertow.io.Sender;
import io.undertow.jsp.HackInstanceManager;
import io.undertow.jsp.JspServletBuilder;
import io.undertow.server.HttpServerExchange;
import io.undertow.server.handlers.resource.Resource;
import io.undertow.server.handlers.resource.ResourceChangeListener;
import io.undertow.server.handlers.resource.ResourceManager;
import io.undertow.servlet.api.DeploymentInfo;
import io.undertow.servlet.api.DeploymentManager;
import io.undertow.servlet.api.ServletContainer;
import io.undertow.servlet.api.ServletInfo;
import io.undertow.util.DateUtils;
import io.undertow.util.ETag;
import io.undertow.util.MimeMappings;
import jakarta.servlet.ServletConfig;
import jakarta.servlet.ServletContext;
import jakarta.servlet.descriptor.JspConfigDescriptor;
import jakarta.servlet.descriptor.JspPropertyGroupDescriptor;
import jakarta.servlet.descriptor.TaglibDescriptor;
import org.apache.jasper.EmbeddedServletOptions;
import org.apache.jasper.JasperException;
import org.apache.jasper.JspCompilationContext;
import org.apache.jasper.compiler.ErrorDispatcher;
import org.apache.jasper.compiler.JDTCompiler;
import org.apache.jasper.compiler.JavacErrorDetail;
import org.apache.jasper.compiler.JspRuntimeContext;
import org.apache.jasper.deploy.FunctionInfo;
import org.apache.jasper.deploy.JspPropertyGroup;
import org.apache.jasper.deploy.TagAttributeInfo;
import org.apache.jasper.deploy.TagFileInfo;
import org.apache.jasper.deploy.TagInfo;
import org.apache.jasper.deploy.TagLibraryInfo;
import org.apache.jasper.deploy.TagLibraryValidatorInfo;
import org.apache.jasper.deploy.TagVariableInfo;
import org.apache.jasper.servlet.JspServlet;
import org.apache.jasper.servlet.JspServletWrapper;
import org.eclipse.jdt.core.compiler.IProblem;
import org.eclipse.jdt.internal.compiler.problem.DefaultProblemFactory;
import org.jboss.modules.DelegatingModuleLoader;
import org.jboss.modules.DependencySpec;
import org.jboss.modules.LocalModuleLoader;
import org.jboss.modules.Module;
import org.jboss.modules.ModuleDependencySpecBuilder;
import org.jboss.modules.ModuleFinder;
import org.jboss.modules.ModuleLoader;
import org.jboss.modules.ModuleSpec;
import org.jboss.modules.ResourceLoaderSpec;
import org.jboss.modules.ResourceLoaders;
import org.jboss.modules.filter.MultiplePathFilterBuilder;
import org.jboss.modules.filter.PathFilters;

// ================================================================================================
// Main（jspaudit-boot.jar）: 起動専用。引数の job ファイルを読み、ModuleLauncher を呼び出す
// ================================================================================================

/**
 * 起動専用クラス。
 *
 * <p>コマンドラインには ASCII の相対パスだけを渡し、日本語や空白、&amp; を含み得る JAR の場所は
 * UTF-8 の job ファイルから読む。Windows のコマンド長と文字コードの制約を避けるため。</p>
 *
 * <p>標準出力は進捗イベント専用にする。WAR 内のコードが標準出力へ書いても混ざらないよう、
 * 最初に System.out を標準エラーへ付け替える。</p>
 */
final class Main {

    /** 正常終了（個々の JSP の失敗を含む）。 */
    static final int EXIT_OK = 0;
    /** 引数または job ファイルの誤り。 */
    static final int EXIT_BAD_JOB = 2;
    /** エンジン（Jastow / ECJ / JBoss Modules）の読込み失敗。 */
    static final int EXIT_LOAD_FAILED = 3;
    /** 想定外の例外。 */
    static final int EXIT_CRASHED = 4;

    private Main() {
    }

    public static void main(String[] args) {
        PrintStream events = new PrintStream(new FileOutputStream(FileDescriptor.out), true, StandardCharsets.US_ASCII);
        System.setOut(System.err);

        int code;
        try {
            code = start(args, events);
        } catch (InvocationTargetException e) {
            e.getCause().printStackTrace(System.err);
            code = EXIT_CRASHED;
        } catch (Throwable t) {
            t.printStackTrace(System.err);
            code = EXIT_LOAD_FAILED;
        }
        events.flush();
        System.err.flush();
        // WAR 内のコードが残した非デーモンスレッドに引きずられないよう、明示的に終了する。
        Runtime.getRuntime().halt(code);
    }

    private static int start(String[] args, PrintStream events) throws Exception {
        if (args.length != 1) {
            System.err.println("usage: java -cp jspaudit-boot.jar jspaudit.Main <job file>");
            return EXIT_BAD_JOB;
        }
        Path jobFile = Path.of(args[0]).toAbsolutePath();
        Map<String, List<String>> job = readJob(jobFile);

        List<URL> urls = new ArrayList<>();
        for (String key : new String[] {"bootJar", "launchJar"}) {
            for (String p : job.getOrDefault(key, List.of())) {
                File f = new File(p);
                if (!f.isFile()) {
                    System.err.println("JAR not found: " + p);
                    return EXIT_LOAD_FAILED;
                }
                urls.add(f.toURI().toURL());
            }
        }
        if (urls.size() < 2) {
            System.err.println("bootJar / launchJar is missing in " + jobFile);
            return EXIT_BAD_JOB;
        }

        URLClassLoader loader = new URLClassLoader(urls.toArray(new URL[0]), ClassLoader.getPlatformClassLoader());
        Thread.currentThread().setContextClassLoader(loader);
        Class<?> launcher = Class.forName("jspaudit.ModuleLauncher", true, loader);
        Method run = launcher.getMethod("run", Map.class, PrintStream.class);
        // 1 つのソースに置けるよう public ではないクラスにしてあるため、別のクラスローダーから呼ぶには許可が要る
        run.setAccessible(true);
        return (Integer) run.invoke(null, job, events);
    }

    /** 1 行 = 「キー TAB 値」。値の \\ \t \n \r は逆斜線で表す。 */
    static Map<String, List<String>> readJob(Path file) throws Exception {
        Map<String, List<String>> map = new LinkedHashMap<>();
        for (String line : Files.readAllLines(file, StandardCharsets.UTF_8)) {
            if (line.isEmpty() || line.charAt(0) == '#') {
                continue;
            }
            int tab = line.indexOf('\t');
            if (tab <= 0) {
                throw new IllegalArgumentException("bad job line: " + line);
            }
            map.computeIfAbsent(line.substring(0, tab), k -> new ArrayList<>()).add(unescape(line.substring(tab + 1)));
        }
        return map;
    }

    static String unescape(String s) {
        if (s.indexOf('\\') < 0) {
            return s;
        }
        StringBuilder b = new StringBuilder(s.length());
        for (int i = 0; i < s.length(); i++) {
            char c = s.charAt(i);
            if (c == '\\' && i + 1 < s.length()) {
                char n = s.charAt(++i);
                switch (n) {
                    case 't': b.append('\t'); break;
                    case 'n': b.append('\n'); break;
                    case 'r': b.append('\r'); break;
                    default: b.append(n); break;
                }
            } else {
                b.append(c);
            }
        }
        return b.toString();
    }
}

// ================================================================================================
// ModuleLauncher（jspaudit-launch.jar）: JBoss Modules で、翻訳エンジンと WAR のクラスローダーを組み立てる
// ================================================================================================

/**
 * JBoss Modules を使って翻訳エンジンと WAR のクラスローダーを組み立てる。
 *
 * <p>ZIP から取り出した jboss-modules.jar と modules 配下（レイヤー・アドオンを含む）から
 * io.undertow.jsp と org.eclipse.jdt.ecj をモジュールとして
 * 読み込むので、JAR の無差別な連結や、WAR 側に入っているコンパイラによる上書きは起きない。</p>
 *
 * <p>WAR のモジュールは EAP の ModuleSpecProcessor と同じ順序（システム依存 → WAR 自身のリソース）で組み立てる。</p>
 */
final class ModuleLauncher {

    private static final String ENGINE = "jspaudit.engine";
    private static final String APP = "deployment.jspaudit.war";

    /** エンジン本体が直接参照するモジュール。 */
    private static final String[] ENGINE_DEPENDENCIES = {
        "java.se", "jdk.unsupported",
        "jakarta.servlet.api", "jakarta.servlet.jsp.api",
        "io.undertow.core", "io.undertow.servlet", "io.undertow.jsp",
        "org.eclipse.jdt.ecj", "org.jboss.logging", "org.jboss.xnio"
    };

    private ModuleLauncher() {
    }

    public static int run(Map<String, List<String>> job, PrintStream events) throws Exception {
        List<String> roots = job.getOrDefault("moduleRoot", List.of());
        if (roots.isEmpty()) {
            throw new IllegalArgumentException("moduleRoot is missing");
        }
        // 引数なしのコンストラクターだけが layers.conf・レイヤー・アドオン・.overlays（パッチ）を解決する。
        // 製品の起動時と同じく module.path プロパティを経由させ、解決は製品側の実装に任せる。
        System.setProperty("module.path", String.join(File.pathSeparator, roots));
        ModuleLoader base = new LocalModuleLoader();

        Map<String, String> unresolved = new LinkedHashMap<>();
        List<String> resolved = new ArrayList<>();
        ModuleSpec engineSpec = engineSpec(base, job);
        ModuleSpec appSpec = appSpec(base, job, resolved, unresolved);
        ModuleFinder finder = new ModuleFinder() {
            @Override
            public ModuleSpec findModule(String name, ModuleLoader delegateLoader) {
                if (ENGINE.equals(name)) {
                    return engineSpec;
                }
                return APP.equals(name) ? appSpec : null;
            }
        };
        ModuleLoader dynamic = new DelegatingModuleLoader(base, finder);

        ClassLoader app = dynamic.loadModule(APP).getClassLoader();
        Module engine = dynamic.loadModule(ENGINE);

        job.put("app.module.resolved", resolved);
        List<String> missing = new ArrayList<>();
        unresolved.forEach((name, why) -> missing.add(name + "\t" + why));
        job.put("app.module.unresolved", missing);
        job.put("module.finder", List.of(base.toString()));

        Function<String, ClassLoader> modules = name -> {
            try {
                return base.loadModule(name).getClassLoader();
            } catch (Exception e) {
                return null;
            }
        };
        Class<?> main = engine.getClassLoader().loadClass("jspaudit.Engine");
        Method m = main.getMethod("run", Map.class, PrintStream.class, ClassLoader.class, Function.class);
        m.setAccessible(true);
        try {
            return (Integer) m.invoke(null, job, events, app, modules);
        } catch (InvocationTargetException e) {
            if (e.getCause() instanceof Exception) {
                throw (Exception) e.getCause();
            }
            throw e;
        }
    }

    private static ModuleSpec engineSpec(ModuleLoader base, Map<String, List<String>> job) throws Exception {
        ModuleSpec.Builder b = ModuleSpec.build(ENGINE);
        for (String jar : job.getOrDefault("engineJar", List.of())) {
            b.addResourceRoot(jarRoot(new File(jar)));
        }
        for (String name : ENGINE_DEPENDENCIES) {
            b.addDependency(new ModuleDependencySpecBuilder().setModuleLoader(base).setName(name).build());
        }
        b.addDependency(DependencySpec.OWN_DEPENDENCY);
        return b.create();
    }

    /**
     * WAR 用モジュール。job の dep 行は「モジュール名 TAB フラグ」で、フラグは次の文字の組合せ。
     * s = META-INF/services を取り込む、o = 無くてもよい、m = META-INF を取り込む、u = 利用者指定。
     */
    private static ModuleSpec appSpec(ModuleLoader base, Map<String, List<String>> job,
                                      List<String> resolved, Map<String, String> unresolved) throws Exception {
        ModuleSpec.Builder b = ModuleSpec.build(APP);
        for (String line : job.getOrDefault("dep", List.of())) {
            String[] p = line.split("\t", -1);
            String name = p[0];
            String flags = p.length > 1 ? p[1] : "";
            try {
                base.loadModule(name);
            } catch (Exception | LinkageError e) {
                // EAP でも任意扱いの依存は黙って外れる。利用者指定の依存だけを「未解決」として報告する。
                if (flags.indexOf('u') >= 0 || flags.indexOf('o') < 0) {
                    unresolved.put(name, String.valueOf(e));
                }
                continue;
            }
            resolved.add(name);
            MultiplePathFilterBuilder in = PathFilters.multiplePathFilterBuilder(true);
            if (flags.indexOf('m') < 0) {
                if (flags.indexOf('s') >= 0) {
                    in.addFilter(PathFilters.getMetaInfServicesFilter(), true);
                }
                in.addFilter(PathFilters.getMetaInfSubdirectoriesFilter(), false);
                in.addFilter(PathFilters.getMetaInfFilter(), false);
            }
            b.addDependency(new ModuleDependencySpecBuilder()
                .setModuleLoader(base).setName(name).setOptional(true)
                .setImportFilter(in.create()).setExportFilter(PathFilters.rejectAll()).build());
        }
        for (String jar : job.getOrDefault("appJar", List.of())) {
            try {
                b.addResourceRoot(jarRoot(new File(jar)));
            } catch (Exception e) {
                unresolved.put(jar, String.valueOf(e));
            }
        }
        b.addDependency(DependencySpec.OWN_DEPENDENCY);
        return b.create();
    }

    private static ResourceLoaderSpec jarRoot(File jar) throws Exception {
        return ResourceLoaderSpec.createResourceLoaderSpec(
            ResourceLoaders.createJarResourceLoader(jar.getName(), new JarFile(jar, true)));
    }
}

// ================================================================================================
// Engine（jspaudit-engine.jar）: 翻訳エンジンの入口。job の指定を読み、ページごとに翻訳・コンパイルする
// ================================================================================================

/**
 * job で指定された JSP を 1 件ずつ翻訳・コンパイルし、結果をイベントとして出力する。
 *
 * <p>JSP 設定だけが違う条件（lane）は、同じ JVM で処理する。条件ごとに別の ServletContext と出力先を使う。</p>
 */
final class Engine {

    /** 1 つの条件。 */
    private static final class Lane {
        final String id;
        /** 出力先のフォルダー名。条件が 1 つだけなら null。 */
        final String folder;
        final Map<String, String> init = new LinkedHashMap<>();

        Lane(String id, String folder) {
            this.id = id;
            this.folder = folder;
        }
    }

    private final Map<String, List<String>> job;
    private final Events events;
    private final ClassLoader app;
    private final Function<String, ClassLoader> modules;
    private final Map<String, Lane> lanes = new LinkedHashMap<>();
    /** 出力先フォルダーの通し番号。 */
    private int batches;
    /** ServletContext の通し番号。 */
    private int created;
    private Reuse reuse;

    private Engine(Map<String, List<String>> job, PrintStream out, ClassLoader app, Function<String, ClassLoader> modules) {
        this.job = job;
        this.events = new Events(out);
        this.app = app;
        this.modules = modules;
    }

    public static int run(Map<String, List<String>> job, PrintStream out, ClassLoader app,
                          Function<String, ClassLoader> modules) throws Exception {
        return new Engine(job, out, app, modules).execute();
    }

    private int execute() throws Exception {
        for (String p : list("sysprop")) {
            int eq = p.indexOf('=');
            System.setProperty(p.substring(0, eq), p.substring(eq + 1));
        }
        Thread.currentThread().setContextClassLoader(app);
        new Evidence(events, modules, app).emit(list("app.module.resolved"), list("app.module.unresolved"), list("module.finder"));
        if (!list("probe").isEmpty()) {
            ProductDefaults.emit(events, modules);
            events.emit(Events.map("ev", "end", "done", 0));
            return 0;
        }

        File scratch = new File(one("scratch"));
        File root = new File(one("inputRoot"));
        WarResources resources = WarResources.load(Path.of(one("resources")), root);
        WebXml web = WebXml.load(resources);
        ClassLoader jstl = list("noSharedJstl").isEmpty() ? modules.apply("jakarta.servlet.jstl.api") : null;
        Tlds tlds = Tlds.load(resources, web, jstl, list("extraJar"));
        events.emit(Events.map("ev", "webapp",
            "servletVersion", web.major + "." + web.minor, "versionBasis", web.versionBasis,
            "metadataComplete", web.metadataComplete, "jspConfig", web.hasJspConfig,
            "groups", describeGroups(web), "tlds", tlds.report(), "notes", web.notes, "problems", tlds.problems));

        EcjMessages ecj = new EcjMessages();
        reuse = list("brief").isEmpty() ? null : new Reuse(list("earlier"));
        for (String s : list("lane")) {
            String id = s.split("\t", -1)[0];
            lanes.put(id, new Lane(id, list("lane").size() == 1 ? null : String.valueOf(lanes.size())));
        }
        for (String s : list("init")) {
            int tab = s.indexOf('\t');
            put(lanes.get(s.substring(0, tab)).init, s.substring(tab + 1));
        }
        // jsp-file のサーブレット名（通常のページでは空） → ページ → そのページを処理する条件
        Map<String, Map<String, List<Lane>>> work = new LinkedHashMap<>();
        for (String s : list("unit")) {
            String[] p = s.split("\t", 3);
            work.computeIfAbsent(p[1], k -> new LinkedHashMap<>()).computeIfAbsent(p[2], k -> new ArrayList<>()).add(lanes.get(p[0]));
        }
        // jsp-file だけから届くページ。EAP はそのサーブレットへサーバーの JSP 設定を渡さないので、init-param だけを使う
        Map<String, Map<String, String>> namedInit = new HashMap<>();
        for (String s : list("namedInit")) {
            int tab = s.indexOf('\t');
            put(namedInit.computeIfAbsent(s.substring(0, tab), k -> new LinkedHashMap<>()), s.substring(tab + 1));
        }
        AtomicInteger done = new AtomicInteger();
        for (Map.Entry<String, Map<String, List<Lane>>> e : work.entrySet()) {
            String servlet = e.getKey().isEmpty() ? null : e.getKey();
            compileAll((lane, dir, number) -> {
                Map<String, String> params = new LinkedHashMap<>(servlet == null ? lane.init : namedInit.getOrDefault(servlet, Map.of()));
                params.put("scratchdir", dir.getPath());
                params.put("checkInterval", "0");
                return new Session(resources, web, tlds, params, dir, app, events, ecj, number, lane.id, reuse);
            }, servlet, e.getValue(), scratch, ecj.size(), done);
        }
        events.emit(Events.map("ev", "end", "done", done.get()));
        return 0;
    }

    private interface SessionFactory {
        Session create(Lane lane, File dir, int number) throws Exception;
    }

    private static void put(Map<String, String> params, String s) {
        int eq = s.indexOf('=');
        params.put(s.substring(0, eq), s.substring(eq + 1));
    }

    /**
     * 同じ種類のページを、条件ごとに処理する。servlet は jsp-file のサーブレット名で、通常のページでは null。
     *
     * <p>並列化はページ単位で行い、1 ページの全条件は 1 つのスレッドで順に処理する。前の条件と同じ Java になったかを
     * その場で判断でき、条件が変わるたびに全ページの終了を待つこともない。</p>
     *
     * <p>Windows では大小文字だけが違うクラス名は同じファイルになる。同じ出力先で衝突するページは、次の回（別の出力先）へ回す。</p>
     */
    private void compileAll(SessionFactory factory, String servlet, Map<String, List<Lane>> units, File scratch,
                            int templates, AtomicInteger done) throws Exception {
        int threads = Math.max(1, Integer.parseInt(one("threads")));
        Map<String, List<Lane>> pending = units;
        for (boolean first = true; !pending.isEmpty(); first = false) {
            batches++;
            Map<Lane, Session> sessions = new LinkedHashMap<>();
            for (Lane lane : lanes.values()) {
                if (pending.values().stream().noneMatch(l -> l.contains(lane))) {
                    continue;
                }
                File dir = new File(lane.folder == null ? scratch : new File(scratch, lane.folder), "b" + batches);
                if (!dir.isDirectory() && !dir.mkdirs()) {
                    throw new IllegalStateException("scratch dir: " + dir);
                }
                Session session = factory.create(lane, dir, ++created);
                sessions.put(lane, session);
                if (first) {
                    events.emit(effective(lane.id, servlet, session.options, session.tagHook(), templates));
                }
            }
            Map<String, List<Lane>> deferred = new LinkedHashMap<>();
            Map<Lane, Set<String>> used = new HashMap<>();
            ExecutorService pool = Executors.newFixedThreadPool(threads);
            List<Future<?>> futures = new ArrayList<>();
            for (Map.Entry<String, List<Lane>> e : pending.entrySet()) {
                String uri = e.getKey();
                List<UnitRecord> records = new ArrayList<>();
                for (Lane lane : e.getValue()) {
                    try {
                        UnitRecord record = sessions.get(lane).prepare(uri);
                        if (used.computeIfAbsent(lane, k -> new HashSet<>()).add(record.context.getFQCN().toLowerCase(Locale.ENGLISH))) {
                            records.add(record);
                        } else {
                            deferred.computeIfAbsent(uri, k -> new ArrayList<>()).add(lane);
                        }
                    } catch (Exception | LinkageError x) {
                        events.emit(Events.map("ev", "unit", "lane", lane.id, "uri", uri, "key", uri, "ok", false, "phase", "init",
                            "exception", x.toString(), "diags", List.of(Events.map("src", "error", "msg", x.toString()))));
                        done.incrementAndGet();
                    }
                }
                if (!records.isEmpty()) {
                    futures.add(pool.submit(() -> records.forEach(r -> compile(r, done))));
                }
            }
            pool.shutdown();
            for (Future<?> f : futures) {
                f.get();
            }
            pending = deferred;
        }
    }

    private void compile(UnitRecord record, AtomicInteger done) {
        Thread.currentThread().setContextClassLoader(app);
        events.emit(Events.map("ev", "start", "lane", record.lane, "uri", record.uri));
        try {
            record.context.compile();
            if (!record.hooked) {
                record.ok = true;
                record.phase = "done";
                record.collectClasses();
            }
        } catch (Throwable t) {
            // 1 件の失敗で全体を止めない。OutOfMemoryError だけは続行しても信用できないので親へ返す。
            if (record.exception == null) {
                record.fail(t);
            }
            if (t instanceof OutOfMemoryError) {
                events.emit(record.toEvent());
                events.log("fatal", "OutOfMemoryError: " + record.uri);
                Runtime.getRuntime().halt(5);
            }
        }
        events.emit(record.toEvent());
        if (reuse != null) {
            reuse.add(record);
        }
        done.incrementAndGet();
    }

    private static List<Object> describeGroups(WebXml web) {
        List<Object> out = new ArrayList<>();
        for (WebXml.Group g : web.groups) {
            out.add(Events.map("origin", g.origin, "patterns", g.group.getUrlPatterns(),
                "pageEncoding", g.group.getPageEncoding(), "elIgnored", g.group.getElIgnored(),
                "scriptingInvalid", g.group.getScriptingInvalid(), "isXml", g.group.getIsXml(),
                "trim", g.group.getTrimDirectiveWhitespaces(),
                "prelude", g.group.getIncludePreludes(), "coda", g.group.getIncludeCodas()));
        }
        return out;
    }

    /** 初期化パラメーターを Jastow が解釈した後の、実際に効いている値。 */
    private static Map<String, Object> effective(String lane, String servlet, EmbeddedServletOptions o, boolean tagHook, int templates) {
        return Events.map("ev", "options", "lane", lane, "servlet", servlet,
            "mapped-file", o.getMappedFile(), "trim-spaces", o.getTrimSpaces(),
            "generate-strings-as-char-arrays", o.genStringAsCharArray(),
            "optimize-scriptlets", o.isOptimizeJSPScriptlets(), "tag-pooling", o.isPoolingEnabled(),
            "java-encoding", o.getJavaEncoding(), "source-vm", o.getCompilerSourceVM(),
            "target-vm", o.getCompilerTargetVM(), "keep-generated", o.getKeepGenerated(),
            "smap", !o.isSmapSuppressed(), "dump-smap", o.isSmapDumped(),
            "scratch-dir", String.valueOf(o.getScratchDir()), "development", o.getDevelopment(),
            "error-on-use-bean-invalid-class-attribute", o.getErrorOnUseBeanInvalidClassAttribute(),
            "x-powered-by", o.isXpoweredBy(), "display-source-fragment", o.getDisplaySourceFragment(),
            "class-debug-info", o.getClassDebugInfo(), "tag-hook", tagHook, "ecj-messages", templates);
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
}

// ================================================================================================
// Session（jspaudit-engine.jar）: Undertow の ServletContext と、JSP の実行環境
// ================================================================================================

/**
 * 翻訳用の Web アプリケーション 1 個。
 *
 * <p>EAP と同じく Undertow の DeploymentInfo に JSP サーブレットを組み込み、その ServletContext を
 * Jastow に渡す。HTTP のポートは開かず、WAR のリスナー・フィルター・サーブレットは登録も起動もしない。</p>
 */
final class Session {

    final WarResources resources;
    final Events events;
    final EcjMessages ecj;
    final EmbeddedServletOptions options;
    final JspRuntimeContext runtime;
    final ServletConfig config;
    /** この ServletContext で処理する条件。 */
    final String lane;
    /** 前の条件の結果。明細が要る基準の測定では null。 */
    final Reuse reuse;
    private final ServletContext context;
    private final Map<Throwable, String> failedTags = Collections.synchronizedMap(new IdentityHashMap<>());
    private final boolean tagHook;

    Session(WarResources resources, WebXml web, Tlds tlds, Map<String, String> initParams, File scratch,
            ClassLoader app, Events events, EcjMessages ecj, int number, String lane, Reuse reuse) throws Exception {
        this.lane = lane;
        this.reuse = reuse;
        this.resources = resources;
        this.events = events;
        this.ecj = ecj;

        DeploymentInfo d = new DeploymentInfo();
        d.setClassLoader(app);
        d.setContextPath("/jspaudit" + number);
        d.setDeploymentName("jspaudit-" + number + ".war");
        d.setDisplayName("jspaudit-" + number);
        d.setResourceManager(resources);
        d.setTempDir(scratch);
        d.setMajorVersion(web.major);
        d.setMinorVersion(web.minor);
        JspServletBuilder.setupDeployment(d, new java.util.HashMap<>(web.propertyGroups()), tlds.byUri, new HackInstanceManager());
        JspConfigDescriptor descriptor = web.descriptor();
        if (descriptor != null) {
            d.setJspConfigDescriptor(descriptor);
        }
        ServletInfo jsp = new ServletInfo("jsp", JspServlet.class);
        for (Map.Entry<String, String> e : initParams.entrySet()) {
            jsp.addInitParam(e.getKey(), e.getValue());
        }
        jsp.addMapping("*.jsp");
        jsp.addMapping("*.jspx");
        d.addServlet(jsp);

        ServletContainer container = ServletContainer.Factory.newInstance();
        DeploymentManager manager = container.addDeployment(d);
        manager.deploy();
        this.context = view(manager.getDeployment().getServletContext(), resources);
        this.config = new Config(context, initParams);
        this.options = new EmbeddedServletOptions(config, context);
        this.runtime = new JspRuntimeContext(context, options);
        this.tagHook = installTagHook();
    }

    /**
     * Undertow の getResourcePaths は実ファイル名から Web パスを組み立てる。展開時に名前を変えているので、
     * このメソッドだけ WAR 内の元の名前で答える。それ以外は Undertow の実装をそのまま使う。
     */
    private static ServletContext view(ServletContext real, WarResources resources) {
        return (ServletContext) Proxy.newProxyInstance(Session.class.getClassLoader(), new Class<?>[] {ServletContext.class},
            (proxy, method, args) -> {
                if ("getResourcePaths".equals(method.getName())) {
                    return resources.children((String) args[0]);
                }
                try {
                    return method.invoke(real, args);
                } catch (InvocationTargetException e) {
                    throw e.getCause();
                }
            });
    }

    /**
     * タグファイルは TagFileProcessor が JspServletWrapper を作って登録し、その場でコンパイルする。
     * 登録先の表を置き換え、登録された瞬間に観測用コンパイラを差し込む。
     */
    private boolean installTagHook() {
        try {
            Field f = JspRuntimeContext.class.getDeclaredField("jsps");
            f.setAccessible(true);
            Map<?, ?> before = (Map<?, ?>) f.get(runtime);
            HookMap map = new HookMap();
            before.forEach((k, v) -> map.put((String) k, (JspServletWrapper) v));
            f.set(runtime, map);
            return f.get(runtime) == map;
        } catch (Exception | LinkageError e) {
            events.log("warn", "タグファイルの観測を設定できない（結果はページ側の情報だけになる）: " + e);
            return false;
        }
    }

    boolean tagHook() {
        return tagHook;
    }

    private final class HookMap extends ConcurrentHashMap<String, JspServletWrapper> {
        private static final long serialVersionUID = 1L;

        @Override
        public JspServletWrapper put(String key, JspServletWrapper wrapper) {
            if (wrapper.isTagFile()) {
                attach(wrapper, new UnitRecord(lane, wrapper.getJspUri(), key, true, wrapper.getJspEngineContext()));
            }
            return super.put(key, wrapper);
        }
    }

    /** ページ 1 件分のラッパーを作る。まだコンパイルはしない。 */
    UnitRecord prepare(String uri) {
        JspServletWrapper wrapper = new JspServletWrapper(config, options, uri, runtime);
        UnitRecord record = new UnitRecord(lane, uri, uri, false, wrapper.getJspEngineContext());
        attach(wrapper, record);
        runtime.addWrapper(uri, wrapper);
        return record;
    }

    private void attach(JspServletWrapper wrapper, UnitRecord record) {
        JspCompilationContext ctxt = wrapper.getJspEngineContext();
        try {
            Field f = JspCompilationContext.class.getDeclaredField("jspCompiler");
            f.setAccessible(true);
            AuditCompiler c = new AuditCompiler(record, this);
            c.init(ctxt, wrapper);
            f.set(ctxt, c);
        } catch (Exception | LinkageError e) {
            events.log("warn", "観測用コンパイラを差し込めない（標準の経路で続行する）: " + record.uri + " : " + e);
        }
    }

    void failed(UnitRecord record, Throwable t) {
        for (Throwable c = t; c != null; c = c.getCause() == c ? null : c.getCause()) {
            String tag = failedTags.get(c);
            if (tag != null && !tag.equals(record.key)) {
                record.failedTag = tag;
                break;
            }
        }
        if (record.tagFile) {
            for (Throwable c = t; c != null; c = c.getCause() == c ? null : c.getCause()) {
                failedTags.putIfAbsent(c, record.key);
            }
        }
        record.fail(t);
    }

    void tagFinished(UnitRecord record) {
        events.emit(record.toEvent());
        if (reuse != null) {
            reuse.add(record);
        }
    }

    /** JSP サーブレットの初期化パラメーターだけを持つ ServletConfig。 */
    private static final class Config implements ServletConfig {
        private final ServletContext context;
        private final Map<String, String> params;

        Config(ServletContext context, Map<String, String> params) {
            this.context = context;
            this.params = params;
        }

        @Override
        public String getServletName() {
            return "jsp";
        }

        @Override
        public ServletContext getServletContext() {
            return context;
        }

        @Override
        public String getInitParameter(String name) {
            return params.get(name);
        }

        @Override
        public Enumeration<String> getInitParameterNames() {
            return Collections.enumeration(List.copyOf(params.keySet()));
        }
    }
}

// ================================================================================================
// AuditCompiler（jspaudit-engine.jar）: Jastow の JDTCompiler を継承した観測用コンパイラ
// ================================================================================================

/**
 * Jastow の JDTCompiler を継承した観測用コンパイラ。
 *
 * <p>翻訳（generateJava）も ECJ の呼出し（generateClass）も親クラスの処理をそのまま実行し、
 * 前後で構文木・SMAP・診断・出力ファイルを記録するだけにする。生成されるバイトコードには影響しない。</p>
 */
final class AuditCompiler extends JDTCompiler {

    private final UnitRecord record;
    private final Session session;

    AuditCompiler(UnitRecord record, Session session) {
        this.record = record;
        this.session = session;
        record.hooked = true;
    }

    @Override
    public void compile(boolean compileClass, boolean jspcMode) throws JasperException, Exception {
        record.begin();
        this.errDispatcher = new Dispatcher(jspcMode);
        try {
            super.compile(compileClass, jspcMode);
            record.phase = "done";
            record.ok = true;
        } catch (Throwable t) {
            session.failed(record, t);
            throw t;
        } finally {
            record.end();
            if (record.tagFile) {
                session.tagFinished(record);
            }
        }
    }

    @Override
    protected String[] generateJava() throws Exception {
        record.phase = "translate";
        try {
            return super.generateJava();
        } finally {
            // 取込関係は設定を変えても同じなので、基準の測定だけで読む
            if (session.reuse == null) {
                readTree();
            }
        }
    }

    @Override
    protected void generateClass(String[] smap) throws JasperException, Exception {
        record.phase = "compile";
        record.saveSmap(smap);
        if (session.reuse != null) {
            Reuse.Past past = session.reuse.find(record);
            if (past != null) {
                record.same = past.lane;
                if (past.errors != null) {
                    this.errDispatcher.javacError(past.errors);
                }
                past.restore(record);
                return;
            }
        }
        super.generateClass(smap);
        record.collectClasses();
    }

    private void readTree() {
        Object nodes = this.pageNodes;
        Object info = this.pageInfo;
        PageTree tree = new PageTree(record.uri, record.tagFile, session.resources);
        try {
            tree.read(nodes, info);
            if (info != null) {
                Object deps = PageTree.call(info, "getDependants");
                if (deps instanceof Map) {
                    for (Object k : ((Map<?, ?>) deps).keySet()) {
                        record.dependants.add(String.valueOf(k));
                    }
                }
            }
        } catch (Exception | LinkageError e) {
            session.events.log("warn", "構文木を読めない: " + record.uri + " : " + e);
        }
        record.includes = tree.includes;
        record.tags = tree.tags();
    }

    /** ECJ の診断を構造化したまま受け取り、その後は標準の処理に任せる。 */
    private final class Dispatcher extends ErrorDispatcher {
        Dispatcher(boolean jspcMode) {
            super(jspcMode);
        }

        @Override
        public void javacError(JavacErrorDetail[] details) throws JasperException {
            record.errors = details;
            if (record.same == null) {
                record.javac(details, session.ecj);
            }
            super.javacError(details);
        }
    }
}

// ================================================================================================
// UnitRecord（jspaudit-engine.jar）: 1 ページ・1 タグ分の記録
// ================================================================================================

/** 翻訳対象（ページまたはタグファイル）1 件の経過と結果。 */
final class UnitRecord {

    /** DefaultErrorHandler.jspError が付ける「/path (JBWEB004251: An error occurred at line: 1 column: 2) 」。 */
    private static final Pattern JSP_LOCATION = Pattern.compile(
        "^(/.*?) \\((?:JBWEB\\d+: )?\\D*?(\\d+)\\D+?(\\d+)\\) (.*)$", Pattern.DOTALL);
    private static final int TRACE_LIMIT = 12000;

    final String lane;
    final String uri;
    final String key;
    final boolean tagFile;
    final JspCompilationContext context;
    /** 生成された Java が同じだった、前の条件。コンパイルしたときは null。 */
    String same;
    /** 生成された Java と SMAP の内容を表す値。コンパイルに進まなければ null。 */
    String digest;
    JavacErrorDetail[] errors;

    String phase = "init";
    boolean ok;
    boolean hooked;
    String failedTag;
    String exception;
    String trace;
    String smapFile;
    long millis;
    private long started;
    final List<String> classes = new ArrayList<>();
    final List<String> smapClasses = new ArrayList<>();
    final List<Object> diags = new ArrayList<>();
    final List<String> dependants = new ArrayList<>();
    List<Map<String, Object>> includes = new ArrayList<>();
    List<Object> tags = new ArrayList<>();

    UnitRecord(String lane, String uri, String key, boolean tagFile, JspCompilationContext context) {
        this.lane = lane;
        this.uri = uri;
        this.key = key;
        this.tagFile = tagFile;
        this.context = context;
    }

    void begin() {
        started = System.nanoTime();
    }

    void end() {
        millis = (System.nanoTime() - started) / 1_000_000L;
    }

    /** コンパイラが書いた .class を、翻訳コンテキストが示す出力先とクラス名から集める。 */
    void collectClasses() {
        String base = context.getServletClassName();
        String[] names = new File(context.getOutputDir()).list();
        if (names == null) {
            return;
        }
        Arrays.sort(names);
        for (String n : names) {
            if (n.equals(base + ".class") || (n.startsWith(base + "$") && n.endsWith(".class"))) {
                classes.add(new File(context.getOutputDir(), n).getPath());
            }
        }
    }

    /** SMAP は、失敗時にも生成 Java の行と JSP の行を対応付けられるよう、別ファイルに残す。 */
    void saveSmap(String[] smap) {
        if (smap == null) {
            return;
        }
        for (int i = 0; i + 1 < smap.length; i += 2) {
            smapClasses.add(smap[i]);
        }
        try {
            Path p = Path.of(context.getServletJavaFileName() + ".smap");
            Files.write(p, smap[1].getBytes(StandardCharsets.UTF_8));
            smapFile = p.toString();
        } catch (Exception e) {
            smapFile = null;
        }
    }

    void javac(JavacErrorDetail[] details, EcjMessages ecj) {
        if (details == null) {
            return;
        }
        for (JavacErrorDetail d : details) {
            String message = d.getErrorMessage();
            EcjMessages.Match m = ecj == null ? null : ecj.find(message);
            diags.add(Events.map(
                "src", "ecj",
                "msg", message,
                "id", m == null ? null : m.id,
                "name", m == null ? null : m.name,
                "args", m == null ? null : m.args,
                "java", d.getJavaFileName(),
                "javaLine", d.getJavaLineNumber(),
                "jsp", d.getJspFileName(),
                "jspLine", d.getJspBeginLineNumber(),
                "extract", limit(d.getJspExtract(), 2000)));
        }
    }

    void fail(Throwable t) {
        ok = false;
        exception = t.getClass().getName() + ": " + t.getMessage();
        StringWriter w = new StringWriter();
        t.printStackTrace(new PrintWriter(w));
        trace = limit(w.toString(), TRACE_LIMIT);
        if (!diags.isEmpty()) {
            return;
        }
        Throwable cause = t;
        String message = String.valueOf(t.getMessage());
        while (cause.getCause() != null && cause.getCause() != cause) {
            cause = cause.getCause();
        }
        Matcher m = JSP_LOCATION.matcher(message);
        if (m.matches()) {
            diags.add(Events.map("src", "jsp", "msg", m.group(4), "jsp", m.group(1),
                "jspLine", Integer.parseInt(m.group(2)), "jspColumn", Integer.parseInt(m.group(3)),
                "cause", cause == t ? null : String.valueOf(cause)));
        } else {
            diags.add(Events.map("src", t instanceof Error ? "error" : "jsp", "msg", message,
                "type", t.getClass().getName(), "cause", cause == t ? null : String.valueOf(cause)));
        }
    }

    Map<String, Object> toEvent() {
        String java = null;
        String fqcn = null;
        String classFile = null;
        try {
            fqcn = context.getFQCN();
            java = context.getServletJavaFileName();
            classFile = context.getClassFileName();
        } catch (Exception e) {
            // コンテキストの初期化に失敗したページでは名前が決まらない
        }
        if (same != null) {
            return Events.map("ev", tagFile ? "tag" : "unit", "lane", lane, "uri", uri, "key", key, "same", same, "java", java, "smap", smapFile, "ms", millis);
        }
        return Events.map(
            "ev", tagFile ? "tag" : "unit",
            "lane", lane, "uri", uri, "key", key, "ok", ok, "phase", phase, "hooked", hooked,
            "fqcn", fqcn, "java", java, "classFile", classFile,
            "classes", classes, "smapClasses", smapClasses, "smap", smapFile,
            "diags", diags, "exception", exception, "trace", trace, "failedTag", failedTag,
            "includes", includes, "tags", tags, "dependants", dependants, "ms", millis);
    }

    private static String limit(String s, int max) {
        return s == null || s.length() <= max ? s : s.substring(0, max) + "\n...(truncated)";
    }
}

// ================================================================================================
// Reuse（jspaudit-engine.jar）: 生成された Java が、前の条件と同じページを見つける
// ================================================================================================

/**
 * JSP 設定を変えても、生成される Java が同じになるページは多い（タグのないページの tag-pooling など）。
 * 同じ Java からは同じ class ができるので、ECJ を呼ばずに前の条件の結果を使う。
 */
final class Reuse {

    /** 前の条件での結果。 */
    static final class Past {
        final String lane;
        /** コンパイルエラーだったときの診断。成功なら null。 */
        final JavacErrorDetail[] errors;
        /** タグファイルの class。これを使うページのコンパイルに要る。 */
        private final Map<String, byte[]> classes;

        Past(String lane, JavacErrorDetail[] errors, Map<String, byte[]> classes) {
            this.lane = lane;
            this.errors = errors;
            this.classes = classes;
        }

        void restore(UnitRecord record) throws IOException {
            for (Map.Entry<String, byte[]> e : classes.entrySet()) {
                Files.write(Path.of(record.context.getOutputDir(), e.getKey()), e.getValue());
            }
        }
    }

    /** 「キー TAB 生成 Java の値」 → 結果。 */
    private final Map<String, Past> past = new ConcurrentHashMap<>();
    /** 別の JVM で先に測った条件の生成物。[条件, キー, Java, SMAP, タグの class…]。まだ読んでいないものだけを持つ。 */
    private final Map<String, String[]> earlier = new ConcurrentHashMap<>();

    Reuse(List<String> lines) {
        for (String s : lines) {
            String[] p = s.split("\t", -1);
            earlier.put(p[1], p);
        }
    }

    Past find(UnitRecord record) throws Exception {
        record.digest = digest(Path.of(record.context.getServletJavaFileName()), record.smapFile == null ? null : Path.of(record.smapFile));
        // 先に測った条件の生成物は、そのページに初めて当たったときに読む。読み終わるまで、同じキーのほかのスレッドは待つ
        earlier.computeIfPresent(record.key, (key, p) -> {
            try {
                String digest = digest(Path.of(p[2]), p[3].isEmpty() ? null : Path.of(p[3]));
                past.putIfAbsent(key + "\t" + digest, new Past(p[0], null, read(Arrays.asList(p).subList(4, p.length))));
            } catch (IOException e) {
                // 読めなければ、このページは普通にコンパイルする
            }
            return null;
        });
        return past.get(record.key + "\t" + record.digest);
    }

    /** 結果のイベントを出した後に呼ぶ。ほかの条件がこの結果を指すとき、親プロセスが必ず先に受け取っているようにするため。 */
    void add(UnitRecord record) {
        if (record.digest == null || record.same != null || !record.ok && record.errors == null) {
            return;
        }
        try {
            past.putIfAbsent(record.key + "\t" + record.digest, new Past(record.lane, record.ok ? null : record.errors, read(record.tagFile && record.ok ? record.classes : List.of())));
        } catch (IOException e) {
            // 読めなければ、次の条件で普通にコンパイルする
        }
    }

    private static Map<String, byte[]> read(List<String> files) throws IOException {
        Map<String, byte[]> out = new LinkedHashMap<>();
        for (String f : files) {
            Path p = Path.of(f);
            out.put(p.getFileName().toString(), Files.readAllBytes(p));
        }
        return out;
    }

    private static final byte[] STAMP = " * Generated at:".getBytes(StandardCharsets.US_ASCII);

    /** 生成 Java と SMAP の内容の SHA-256。先頭のコメントにある生成日時の行は除く。 */
    private static String digest(Path java, Path smap) throws IOException {
        byte[] b = Files.readAllBytes(java);
        int from = 0;
        int to = 0;
        for (int i = 0; i < Math.min(b.length, 2000) - STAMP.length; i++) {
            if (Arrays.equals(b, i, i + STAMP.length, STAMP, 0, STAMP.length)) {
                from = to = i;
                while (to < b.length && b[to] != '\n') {
                    to++;
                }
                break;
            }
        }
        try {
            MessageDigest md = MessageDigest.getInstance("SHA-256");
            md.update(b, 0, from);
            md.update(b, to, b.length - to);
            md.update((byte) 0);
            if (smap != null) {
                md.update(Files.readAllBytes(smap));
            }
            return new java.math.BigInteger(1, md.digest()).toString(16);
        } catch (java.security.NoSuchAlgorithmException e) {
            throw new IOException(e);
        }
    }
}

// ================================================================================================
// PageTree（jspaudit-engine.jar）: 構文木から、取込関係と使われたタグを読む
// ================================================================================================

/**
 * Jastow が作った構文木（Node.Nodes）と PageInfo から、取込関係とタグの利用箇所を読む。
 *
 * <p>どちらも Jastow のパッケージ非公開クラスなので、リフレクションで読むだけにとどめ、書き換えはしない。
 * 文字列検索ではなく、翻訳に使われた構文木そのものを根拠にする。</p>
 */
final class PageTree {

    private static final Map<String, Method> METHODS = new ConcurrentHashMap<>();

    private final String page;
    private final boolean tagFile;
    private final WarResources resources;
    final List<Map<String, Object>> includes = new ArrayList<>();
    private final Map<String, Map<String, Object>> tags = new LinkedHashMap<>();
    private List<String> prelude = List.of();
    private List<String> coda = List.of();

    PageTree(String page, boolean tagFile, WarResources resources) {
        this.page = page;
        this.tagFile = tagFile;
        this.resources = resources;
    }

    List<Object> tags() {
        return new ArrayList<>(tags.values());
    }

    void read(Object nodes, Object pageInfo) throws Exception {
        if (pageInfo != null) {
            prelude = strings(call(pageInfo, "getIncludePrelude"));
            coda = strings(call(pageInfo, "getIncludeCoda"));
        }
        if (nodes == null) {
            return;
        }
        int n = (Integer) call(nodes, "size");
        for (int i = 0; i < n; i++) {
            Object root = call(nodes, "getNode", i);
            walk(root, true);
        }
    }

    private void walk(Object node, boolean top) throws Exception {
        Object body = call(node, "getBody");
        if (body == null) {
            return;
        }
        int n = (Integer) call(body, "size");
        for (int i = 0; i < n; i++) {
            Object child = call(body, "getNode", i);
            visit(child, top, i, n);
            walk(child, false);
        }
    }

    private void visit(Object node, boolean top, int index, int count) throws Exception {
        String type = node.getClass().getSimpleName();
        switch (type) {
            case "IncludeDirective": {
                String spec = (String) call(node, "getAttributeValue", "file");
                String kind = "static";
                if (top && !tagFile) {
                    if (index < prelude.size() && prelude.get(index).equals(spec)) {
                        kind = "prelude";
                    } else if (count - index <= coda.size() && coda.get(coda.size() - (count - index)).equals(spec)) {
                        kind = "coda";
                    }
                }
                Object body = call(node, "getBody");
                String to = null;
                if (body != null && (Integer) call(body, "size") > 0) {
                    to = file(call(body, "getNode", 0));
                }
                add(kind, node, spec, to, to != null);
                break;
            }
            case "IncludeAction":
                addDynamic("dynamic", node);
                break;
            case "ForwardAction":
                addDynamic("forward", node);
                break;
            case "CustomTag":
                addTag(node);
                break;
            default:
                break;
        }
    }

    private void addDynamic(String kind, Object node) throws Exception {
        String spec = (String) call(node, "getAttributeValue", "page");
        if (spec == null || spec.contains("${") || spec.contains("#{") || spec.startsWith("<%") || spec.startsWith("%=")) {
            add(kind, node, spec, null, false);
            return;
        }
        String path = spec;
        int cut = path.length();
        for (char c : new char[] {'?', '#', ';'}) {
            int at = path.indexOf(c);
            if (at >= 0) {
                cut = Math.min(cut, at);
            }
        }
        path = path.substring(0, cut);
        if (!path.startsWith("/")) {
            // 相対パスは、静的に取り込まれた断片の中でも最上位ページの場所を起点にする
            path = page.substring(0, page.lastIndexOf('/') + 1) + path;
        }
        path = normalize(path);
        add(kind, node, spec, path, path != null && resources.entry(path) != null);
    }

    private void add(String kind, Object node, String spec, String to, boolean exists) throws Exception {
        includes.add(Events.map("type", kind, "from", file(node), "line", line(node), "spec", spec, "to", to, "exists", exists));
    }

    private void addTag(Object node) throws Exception {
        String qname = (String) call(node, "getQName");
        String from = file(node);
        Object tagFileInfo = call(node, "getTagFileInfo");
        String path = tagFileInfo == null ? null : (String) call(tagFileInfo, "getPath");
        String key = from + "\n" + qname;
        Map<String, Object> m = tags.get(key);
        if (m == null) {
            Object tagInfo = call(node, "getTagInfo");
            m = Events.map("from", from, "line", line(node), "qname", qname, "uri", call(node, "getURI"),
                "tagFile", path, "cls", tagInfo == null ? null : call(tagInfo, "getTagClassName"), "count", 0);
            tags.put(key, m);
        }
        m.put("count", (Integer) m.get("count") + 1);
    }

    private static String file(Object node) throws Exception {
        Object mark = call(node, "getStart");
        return mark == null ? null : (String) call(mark, "getFile");
    }

    private static Integer line(Object node) throws Exception {
        Object mark = call(node, "getStart");
        return mark == null ? null : (Integer) call(mark, "getLineNumber");
    }

    private static List<String> strings(Object collection) {
        List<String> out = new ArrayList<>();
        if (collection instanceof Collection) {
            for (Object o : (Collection<?>) collection) {
                out.add(String.valueOf(o));
            }
        }
        return out;
    }

    static String normalize(String path) {
        List<String> parts = new ArrayList<>();
        for (String s : path.split("/", -1)) {
            if (s.isEmpty() || ".".equals(s)) {
                continue;
            }
            if ("..".equals(s)) {
                if (parts.isEmpty()) {
                    return null;
                }
                parts.remove(parts.size() - 1);
            } else {
                parts.add(s);
            }
        }
        return "/" + String.join("/", parts);
    }

    /** 名前と引数の数で引く。パッケージ非公開クラスの公開メソッドも呼べるようにする。 */
    static Object call(Object target, String name, Object... args) throws Exception {
        String key = target.getClass().getName() + '#' + name + '/' + args.length;
        Method m = METHODS.get(key);
        if (m == null) {
            m = lookup(target.getClass(), name, args.length);
            m.setAccessible(true);
            METHODS.put(key, m);
        }
        return m.invoke(target, args);
    }

    private static Method lookup(Class<?> type, String name, int argc) throws NoSuchMethodException {
        for (Class<?> c = type; c != null; c = c.getSuperclass()) {
            for (Method m : c.getDeclaredMethods()) {
                if (m.getName().equals(name) && m.getParameterCount() == argc && !m.isBridge()) {
                    return m;
                }
            }
        }
        throw new NoSuchMethodException(type.getName() + "." + name + "/" + argc);
    }
}

// ================================================================================================
// Evidence（jspaudit-engine.jar）: 読み込んだ JAR・版・設定の証跡
// ================================================================================================

/** 実際に読み込んだ翻訳器・コンパイラ・API の出所を証跡として出す。 */
final class Evidence {

    /** 役割, クラス名, 参照するモジュール（null はエンジンのクラスローダー）。 */
    private static final String[][] CLASSES = {
        {"translator", "org.apache.jasper.compiler.Generator", null},
        {"translator-parser", "org.apache.jasper.compiler.Parser", null},
        {"translator-compiler", "org.apache.jasper.compiler.JDTCompiler", null},
        {"jsp-runtime", "org.apache.jasper.runtime.HttpJspBase", null},
        {"ecj", "org.eclipse.jdt.internal.compiler.Compiler", null},
        {"ecj-codegen", "org.eclipse.jdt.internal.compiler.codegen.CodeStream", null},
        {"undertow-servlet", "io.undertow.servlet.spec.ServletContextImpl", null},
        {"undertow-core", "io.undertow.Version", null},
        {"servlet-api", "jakarta.servlet.http.HttpServlet", null},
        {"jsp-api", "jakarta.servlet.jsp.JspFactory", null},
        {"el-api", "jakarta.el.ExpressionFactory", "jakarta.servlet.jsp.api"},
        {"el-impl", "org.glassfish.expressly.ExpressionFactoryImpl", "org.glassfish.expressly"},
        {"jstl", "org.apache.taglibs.standard.tag.rt.core.OutTag", "jakarta.servlet.jstl.api"},
        {"jstl-api", "jakarta.servlet.jsp.jstl.core.Config", "jakarta.servlet.jstl.api"},
        {"jboss-logging", "org.jboss.logging.Logger", null},
        {"jboss-modules", "org.jboss.modules.Module", "*boot"},
    };

    private final Events events;
    private final Function<String, ClassLoader> modules;
    private final ClassLoader app;
    private final Map<String, String> hashes = new LinkedHashMap<>();

    Evidence(Events events, Function<String, ClassLoader> modules, ClassLoader app) {
        this.events = events;
        this.modules = modules;
        this.app = app;
    }

    void emit(List<String> resolved, List<String> unresolved, List<String> finder) {
        ClassLoader self = Evidence.class.getClassLoader();
        List<Object> classes = new ArrayList<>();
        for (String[] c : CLASSES) {
            classes.add(describe(c[0], c[1], c[2], self));
        }
        // WAR から見えるコンパイラとランタイムが、エンジンのものと同じかを確かめる
        List<Object> visible = new ArrayList<>();
        for (String name : new String[] {"org.apache.jasper.runtime.HttpJspBase", "jakarta.servlet.http.HttpServlet",
            "jakarta.servlet.jsp.JspFactory", "org.apache.taglibs.standard.tag.rt.core.OutTag"}) {
            visible.add(describe("app-view", name, null, app));
        }
        events.emit(Events.map("ev", "engine",
            "java", Events.map(
                "version", System.getProperty("java.version"), "runtime", System.getProperty("java.runtime.version"),
                "vendor", System.getProperty("java.vendor"), "vendorVersion", System.getProperty("java.vendor.version"),
                "vm", System.getProperty("java.vm.name"), "home", System.getProperty("java.home"),
                "encoding", System.getProperty("file.encoding"), "locale", String.valueOf(java.util.Locale.getDefault()),
                "maxMemory", Runtime.getRuntime().maxMemory(), "arch", System.getProperty("os.arch")),
            "jastowVersion", jastowVersion(), "ecjVersion", ecjVersion(), "ecjLatestJava", latestSupported(), "undertowVersion", undertowVersion(),
            "classes", classes, "appView", visible, "resolved", resolved, "unresolved", unresolved,
            "moduleFinder", finder.isEmpty() ? null : finder.get(0)));
    }

    private Map<String, Object> describe(String role, String name, String module, ClassLoader self) {
        Map<String, Object> m = Events.map("role", role, "class", name);
        try {
            ClassLoader loader = self;
            if ("*boot".equals(module)) {
                loader = self.getClass().getClassLoader();
            } else if (module != null) {
                loader = modules.apply(module);
            }
            if (loader == null) {
                m.put("error", "モジュールなし: " + module);
                return m;
            }
            Class<?> c = Class.forName(name, false, loader);
            CodeSource cs = c.getProtectionDomain().getCodeSource();
            String location = cs == null || cs.getLocation() == null ? null : cs.getLocation().toString();
            m.put("loader", String.valueOf(c.getClassLoader()));
            File jar = toFile(location);
            m.put("jar", jar == null ? location : jar.getPath());
            if (jar != null && jar.isFile()) {
                m.put("sha256", sha256(jar));
                m.putAll(manifest(jar));
            }
        } catch (ClassNotFoundException | LinkageError e) {
            m.put("error", e.toString());
        } catch (Exception e) {
            m.put("error", e.toString());
        }
        return m;
    }

    private static File toFile(String location) {
        if (location == null) {
            return null;
        }
        String s = location;
        if (s.startsWith("jar:")) {
            s = s.substring(4);
        }
        int bang = s.indexOf("!/");
        if (bang >= 0) {
            s = s.substring(0, bang);
        }
        try {
            return "file".equals(new URL(s).getProtocol()) ? new File(new URI(s)) : null;
        } catch (Exception e) {
            return null;
        }
    }

    private static Map<String, Object> manifest(File jar) {
        Map<String, Object> m = new LinkedHashMap<>();
        try (JarFile j = new JarFile(jar, false)) {
            Manifest mf = j.getManifest();
            if (mf != null) {
                Attributes a = mf.getMainAttributes();
                for (String k : new String[] {"Implementation-Version", "Bundle-Version", "Implementation-Vendor", "Scm-Revision"}) {
                    if (a.getValue(k) != null) {
                        m.put(k, a.getValue(k));
                    }
                }
            }
        } catch (Exception e) {
            m.put("manifestError", e.toString());
        }
        return m;
    }

    private String sha256(File f) throws Exception {
        String known = hashes.get(f.getPath());
        if (known != null) {
            return known;
        }
        MessageDigest md = MessageDigest.getInstance("SHA-256");
        try (InputStream in = Files.newInputStream(f.toPath())) {
            byte[] buf = new byte[65536];
            int n;
            while ((n = in.read(buf)) > 0) {
                md.update(buf, 0, n);
            }
        }
        StringBuilder b = new StringBuilder();
        for (byte x : md.digest()) {
            b.append(String.format("%02x", x));
        }
        hashes.put(f.getPath(), b.toString());
        return b.toString();
    }

    private static String jastowVersion() {
        return invokeStatic("org.apache.jasper.Version", "getVersionString");
    }

    private static String undertowVersion() {
        return invokeStatic("io.undertow.Version", "getVersionString");
    }

    private static String invokeStatic(String type, String method) {
        try {
            Method m = Class.forName(type).getMethod(method);
            return String.valueOf(m.invoke(null));
        } catch (Exception | LinkageError e) {
            return null;
        }
    }

    /** ECJ のビルド番号（messages.properties の compiler.version）。 */
    private static String ecjVersion() {
        try (InputStream in = Class.forName("org.eclipse.jdt.internal.compiler.batch.Main")
                .getResourceAsStream("messages.properties")) {
            java.util.Properties p = new java.util.Properties();
            p.load(in);
            return p.getProperty("compiler.version");
        } catch (Exception | LinkageError e) {
            return null;
        }
    }

    /** 参考：この ECJ が扱える最新の Java 版。 */
    static String latestSupported() {
        String last = null;
        try {
            for (Field f : Class.forName("org.eclipse.jdt.internal.compiler.impl.CompilerOptions").getFields()) {
                if (Modifier.isStatic(f.getModifiers()) && f.getName().startsWith("VERSION_") && f.getType() == String.class) {
                    last = String.valueOf(f.get(null));
                }
            }
        } catch (Exception | LinkageError e) {
            return null;
        }
        return last;
    }
}

// ================================================================================================
// EcjMessages（jspaudit-engine.jar）: ECJ の診断メッセージ
// ================================================================================================

/**
 * ECJ の診断文言から IProblem の診断 ID を引く。
 *
 * <p>Jastow の JDTCompiler は診断 ID を捨てて文言だけを残す。そこで、実際に読み込んだ ECJ 自身の
 * 文言表に目印の引数を流し込んで雛形を作り、逆引きする。文言の丸暗記や「65535」という数字の有無には頼らない。</p>
 */
final class EcjMessages {

    private static final int MAX_ARGS = 9;

    static final class Match {
        final int id;
        final String name;
        final List<String> args;

        Match(int id, String name, List<String> args) {
            this.id = id;
            this.name = name;
            this.args = args;
        }
    }

    private static final class Template {
        final int id;
        final String name;
        final Pattern pattern;
        final int literal;
        final int[] order;

        Template(int id, String name, Pattern pattern, int literal, int[] order) {
            this.id = id;
            this.name = name;
            this.pattern = pattern;
            this.literal = literal;
            this.order = order;
        }
    }

    private final List<Template> templates = new ArrayList<>();

    EcjMessages() {
        DefaultProblemFactory factory = new DefaultProblemFactory(Locale.getDefault());
        String[] marks = new String[MAX_ARGS];
        for (int i = 0; i < MAX_ARGS; i++) {
            marks[i] = "\u0001" + i + "\u0002";
        }
        Map<String, Template> unique = new LinkedHashMap<>();
        for (Field f : IProblem.class.getFields()) {
            if (f.getType() != int.class || !Modifier.isStatic(f.getModifiers())) {
                continue;
            }
            try {
                int id = f.getInt(null);
                String text = factory.getLocalizedMessage(id, marks);
                if (text == null || text.startsWith("Unable to retrieve")) {
                    continue;
                }
                Template old = unique.get(text);
                String name = old == null ? f.getName() : old.name + "|" + f.getName();
                unique.put(text, compile(old == null ? id : old.id, name, text));
            } catch (Exception | LinkageError e) {
                // 文言を取り出せない定数は、逆引きの対象にしない
            }
        }
        templates.addAll(unique.values());
        templates.sort((a, b) -> b.literal - a.literal);
    }

    private static Template compile(int id, String name, String text) {
        StringBuilder regex = new StringBuilder();
        StringBuilder literal = new StringBuilder();
        List<Integer> order = new ArrayList<>();
        int total = 0;
        for (int i = 0; i < text.length(); i++) {
            if (text.charAt(i) == '\u0001') {
                regex.append(Pattern.quote(literal.toString())).append("(.*?)");
                total += literal.length();
                literal.setLength(0);
                order.add(text.charAt(i + 1) - '0');
                i += 2;
            } else {
                literal.append(text.charAt(i));
            }
        }
        regex.append(Pattern.quote(literal.toString()));
        total += literal.length();
        int[] o = new int[order.size()];
        for (int i = 0; i < o.length; i++) {
            o[i] = order.get(i);
        }
        return new Template(id, name, Pattern.compile(regex.toString(), Pattern.DOTALL), total, o);
    }

    int size() {
        return templates.size();
    }

    /** 最も固定部分の長い雛形を採用する。見つからなければ null。 */
    Match find(String message) {
        for (Template t : templates) {
            if (t.literal < 8) {
                return null; // 「{0}」だけのような雛形には何でも一致してしまう
            }
            Matcher m = t.pattern.matcher(message);
            if (m.matches()) {
                String[] args = new String[MAX_ARGS];
                int max = 0;
                for (int i = 0; i < t.order.length; i++) {
                    args[t.order[i]] = m.group(i + 1);
                    max = Math.max(max, t.order[i] + 1);
                }
                List<String> list = new ArrayList<>();
                for (int i = 0; i < max; i++) {
                    list.add(args[i] == null ? "" : args[i]);
                }
                return new Match(t.id, t.name, list);
            }
        }
        return null;
    }
}

// ================================================================================================
// ProductDefaults（jspaudit-engine.jar）: 製品の JspDefinition にある JSP 設定の既定値
// ================================================================================================

/**
 * JSP 設定の既定値を、その製品自身の undertow サブシステム（JspDefinition）から読む。
 *
 * <p>ZIP ごとに既定値を確認する。対象モジュールがない場合は何も出力しない。</p>
 */
final class ProductDefaults {

    private static final String MODULE = "org.wildfly.extension.undertow";

    private ProductDefaults() {
    }

    static void emit(Events events, Function<String, ClassLoader> modules) {
        ClassLoader loader = modules.apply(MODULE);
        if (loader == null) {
            return;
        }
        Map<String, Object> values = new TreeMap<>();
        try {
            Class<?> c = Class.forName(MODULE + ".JspDefinition", true, loader);
            for (Field f : c.getDeclaredFields()) {
                if (!Modifier.isStatic(f.getModifiers()) || !f.getType().getSimpleName().equals("SimpleAttributeDefinition")) {
                    continue;
                }
                f.setAccessible(true);
                Object attribute = f.get(null);
                String name = (String) call(attribute, "getName");
                Object model = call(attribute, "getDefaultValue");
                boolean defined = model != null && (Boolean) call(model, "isDefined");
                values.put(name, defined ? call(model, "asString") : null);
            }
            events.emit(Events.map("ev", "defaults", "values", values,
                "jar", String.valueOf(c.getProtectionDomain().getCodeSource().getLocation())));
        } catch (Exception | LinkageError e) {
            events.log("warn", "JspDefinition から既定値を読めない: " + e);
        }
    }

    private static Object call(Object target, String method) throws Exception {
        Method m = target.getClass().getMethod(method);
        return m.invoke(target);
    }
}

// ================================================================================================
// Tlds（jspaudit-engine.jar）: TLD の読取り
// ================================================================================================

/**
 * TLD を集めて、Jastow が要求する「URI → TagLibraryInfo」の表を作る。
 *
 * <p>探す場所と優先順は EAP の TldParsingDeploymentProcessor と
 * UndertowDeploymentProcessor.createTldsInfo に合わせる。重複 URI の採用順は EAP でも HashMap の
 * 走査順で決まるため、同じキーを同じ順で HashMap に入れて再現し、重複そのものも記録する。</p>
 */
final class Tlds {

    /** EAP が共有 TLD として読む JSTL の TLD（SharedTldsMetaDataBuilder.JSTL_TAGLIBS）。 */
    private static final String[] JSTL_TLDS = {
        "c-1_0-rt.tld", "c-1_0.tld", "c-1_2.tld", "c.tld",
        "fmt-1_0-rt.tld", "fmt-1_0.tld", "fmt-1_1.tld", "fmt.tld",
        "fn-1_1.tld", "fn.tld",
        "permittedTaglibs-1_1.tld", "permittedTaglibs.tld",
        "scriptfree-1_1.tld", "scriptfree.tld",
        "sql-1_0-rt.tld", "sql-1_0.tld", "sql-1_1.tld", "sql.tld",
        "x-1_0-rt.tld", "x-1_0.tld", "x-1_1.tld", "x.tld"
    };

    private static final String OLD_URI = "http://java.sun.com";
    private static final String NEW_URI = "http://xmlns.jcp.org";

    /** 解析済みの TLD 1 個。 */
    private static final class Tld {
        final String key;
        final SafeXml.Element root;

        Tld(String key, SafeXml.Element root) {
            this.key = key;
            this.root = root;
        }
    }

    /** Jastow の JSP_TAG_LIBRARIES 属性へ渡す表。HashMap であることが前提。 */
    final HashMap<String, TagLibraryInfo> byUri = new HashMap<>();
    /** URI または場所 → 由来（報告用）。 */
    final Map<String, String> origins = new TreeMap<>();
    final List<String> problems = new ArrayList<>();

    static Tlds load(WarResources res, WebXml web, ClassLoader jstl, List<String> extraJars) {
        Tlds t = new Tlds();
        Map<String, Tld> tlds = new HashMap<>();

        for (Map.Entry<String, String> e : web.taglibs.entrySet()) {
            t.readMapped(res, e.getKey(), e.getValue(), tlds);
        }
        for (WarResources.Entry e : res.entries()) {
            if (e.path.startsWith("/WEB-INF/lib/") && e.path.indexOf('/', 13) < 0
                    && e.path.toLowerCase(Locale.ENGLISH).endsWith(".jar")) {
                t.readJar(e.path, e.file, tlds, false);
            }
        }
        for (WarResources.Entry e : res.entries()) {
            if (e.path.startsWith("/WEB-INF/") && isTld(e.path)
                    && !e.path.startsWith("/WEB-INF/classes/") && !e.path.startsWith("/WEB-INF/lib/")) {
                t.readFile(e, tlds);
            }
        }
        for (String jar : extraJars) {
            t.readJar("", new File(jar), tlds, true);
        }

        Map<String, Set<String>> providers = new TreeMap<>();
        for (Map.Entry<String, Tld> e : tlds.entrySet()) {
            String uri = t.convert(e.getKey(), e.getValue());
            if (uri != null) {
                providers.computeIfAbsent(uri, k -> new HashSet<>()).add(e.getValue().key);
            }
        }
        for (Map.Entry<String, Set<String>> e : providers.entrySet()) {
            if (e.getValue().size() > 1) {
                t.problems.add("同じ URI の TLD が複数ある: " + e.getKey() + " ← " + new java.util.TreeSet<>(e.getValue())
                    + "（採用: " + t.origins.get(e.getKey()) + "。EAP での採用順は保証されない）");
            }
        }
        t.readJstl(jstl);
        for (String uri : new ArrayList<>(t.byUri.keySet())) {
            if (uri != null && uri.startsWith(OLD_URI)) {
                String renamed = uri.replace(OLD_URI, NEW_URI);
                t.byUri.put(renamed, t.byUri.get(uri));
                t.origins.putIfAbsent(renamed, t.origins.get(uri));
            }
        }
        return t;
    }

    private static boolean isTld(String name) {
        return name.toLowerCase(Locale.ENGLISH).endsWith(".tld");
    }

    private void readMapped(WarResources res, String uri, String location, Map<String, Tld> tlds) {
        String rel = location.startsWith("/") ? location.substring(1) : location;
        for (String base : new String[] {"/", "/WEB-INF/", "/META-INF/", "/WEB-INF/classes/", "/WEB-INF/classes/META-INF/"}) {
            WarResources.Entry e = res.entry(base + rel);
            if (e != null) {
                if (isTld(e.path)) {
                    Tld t = readFile(e, tlds);
                    if (t != null) {
                        tlds.putIfAbsent(uri, t);
                    }
                }
                return;
            }
        }
        problems.add("jsp-config の taglib-location が見つからない: " + uri + " → " + location);
    }

    private Tld readFile(WarResources.Entry e, Map<String, Tld> tlds) {
        Tld known = tlds.get(e.path);
        if (known != null) {
            return known;
        }
        try {
            Tld t = parse(e.path, new FileInputStream(e.file));
            tlds.put(e.path, t);
            return t;
        } catch (Exception ex) {
            problems.add("TLD を解析できない: " + e.path + " : " + ex);
            return null;
        }
    }

    private void readJar(String path, File file, Map<String, Tld> tlds, boolean external) {
        try (JarFile jar = new JarFile(file, false)) {
            Enumeration<JarEntry> all = jar.entries();
            while (all.hasMoreElements()) {
                JarEntry z = all.nextElement();
                if (z.isDirectory() || !z.getName().startsWith("META-INF/") || !isTld(z.getName())) {
                    continue;
                }
                String key = path + "/" + z.getName();
                try {
                    Tld t = parse(external ? file.getName() + "!/" + z.getName() : key, jar.getInputStream(z));
                    tlds.putIfAbsent(key, t);
                    if (external && t.root != null && t.root.childText("uri") != null) {
                        tlds.putIfAbsent(t.root.childText("uri"), t);
                    }
                } catch (Exception ex) {
                    problems.add("TLD を解析できない: " + key + " : " + ex);
                }
            }
        } catch (Exception ex) {
            problems.add("JAR を開けない: " + (external ? file.getPath() : path) + " : " + ex);
        }
    }

    private void readJstl(ClassLoader jstl) {
        if (jstl == null) {
            problems.add("jakarta.servlet.jstl.api モジュールを読み込めないため、共有 JSTL の TLD は無い");
            return;
        }
        for (String name : JSTL_TLDS) {
            InputStream in = jstl.getResourceAsStream("META-INF/" + name);
            if (in == null) {
                continue;
            }
            try {
                convert(null, parse("jakarta.servlet.jstl.api!/META-INF/" + name, in));
            } catch (Exception ex) {
                problems.add("共有 TLD を解析できない: " + name + " : " + ex);
            }
        }
    }

    /** implicit.tld は中身を持たない TLD として扱う（EAP と同じ）。 */
    private static Tld parse(String key, InputStream in) throws Exception {
        try (in) {
            if (key.endsWith("/implicit.tld")) {
                return new Tld(key, null);
            }
            return new Tld(key, SafeXml.parse(in).root);
        }
    }

    /** createTldInfo と同じ規則で登録し、TLD の uri を返す。 */
    private String convert(String location, Tld tld) {
        String relative = location;
        String jarPath = null;
        if (relative != null && relative.startsWith("/WEB-INF/lib/")) {
            int pos = relative.indexOf('/', "/WEB-INF/lib/".length());
            if (pos > 0) {
                jarPath = relative.substring(pos + 1);
                relative = relative.substring(0, pos);
            }
        }
        TagLibraryInfo info = toInfo(tld.root);
        String uri = info.getUri();
        if (relative == null) {
            register(uri, info, tld.key, false);
        } else if (jarPath == null) {
            info.setLocation("");
            info.setPath(relative);
            register(uri, info, tld.key, false);
            register(relative, info, tld.key, true);
        } else {
            info.setLocation(relative);
            info.setPath(jarPath);
            register(uri, info, tld.key, false);
            if ("META-INF/taglib.tld".equals(jarPath)) {
                register(relative, info, tld.key, true);
            }
        }
        return uri;
    }

    private void register(String key, TagLibraryInfo info, String origin, boolean replace) {
        if (replace || !byUri.containsKey(key)) {
            byUri.put(key, info);
            if (key != null) {
                origins.put(key, origin);
            }
        }
    }

    private static TagLibraryInfo toInfo(SafeXml.Element root) {
        TagLibraryInfo lib = new TagLibraryInfo();
        if (root == null) {
            return lib;
        }
        for (SafeXml.Element l : root.children("listener")) {
            lib.addListener(l.childText("listener-class"));
        }
        lib.setTlibversion(root.childText("tlib-version", "tlibversion"));
        String jspVersion = root.childText("jsp-version", "jspversion");
        lib.setJspversion(jspVersion != null ? jspVersion : root.attributes.get("version"));
        lib.setShortname(root.childText("short-name", "shortname"));
        lib.setUri(root.childText("uri"));
        lib.setInfo(root.childText("description"));

        SafeXml.Element validator = root.child("validator");
        if (validator != null) {
            TagLibraryValidatorInfo v = new TagLibraryValidatorInfo();
            v.setValidatorClass(validator.childText("validator-class"));
            for (SafeXml.Element p : validator.children("init-param")) {
                v.addInitParam(p.childText("param-name"), p.childText("param-value"));
            }
            lib.setValidator(v);
        }
        for (SafeXml.Element t : root.children("tag")) {
            lib.addTagInfo(toTag(t));
        }
        for (SafeXml.Element t : root.children("tag-file")) {
            TagFileInfo f = new TagFileInfo();
            f.setName(t.childText("name"));
            f.setPath(t.childText("path"));
            lib.addTagFileInfo(f);
        }
        for (SafeXml.Element t : root.children("function")) {
            FunctionInfo f = new FunctionInfo();
            f.setName(t.childText("name"));
            f.setFunctionClass(t.childText("function-class"));
            f.setFunctionSignature(t.childText("function-signature"));
            lib.addFunctionInfo(f);
        }
        return lib;
    }

    private static TagInfo toTag(SafeXml.Element t) {
        TagInfo tag = new TagInfo();
        tag.setTagName(t.childText("name"));
        tag.setTagClassName(t.childText("tag-class", "tagclass"));
        tag.setTagExtraInfo(t.childText("tei-class", "teiclass"));
        String body = t.childText("body-content", "bodycontent");
        if (body != null) {
            tag.setBodyContent(body);
        }
        tag.setDynamicAttributes(t.childText("dynamic-attributes"));
        tag.setInfoString(t.childText("description"));
        tag.setDisplayName(t.childText("display-name"));
        for (SafeXml.Element v : t.children("variable")) {
            TagVariableInfo i = new TagVariableInfo();
            i.setNameGiven(v.childText("name-given"));
            i.setNameFromAttribute(v.childText("name-from-attribute"));
            i.setClassName(v.childText("variable-class"));
            i.setDeclare(v.childText("declare"));
            String scope = v.childText("scope");
            if (scope != null) {
                i.setScope(scope);
            }
            tag.addTagVariableInfo(i);
        }
        for (SafeXml.Element a : t.children("attribute")) {
            TagAttributeInfo i = new TagAttributeInfo();
            i.setName(a.childText("name"));
            i.setType(a.childText("type"));
            i.setReqTime(a.childText("rtexprvalue"));
            i.setRequired(a.childText("required"));
            i.setFragment(a.childText("fragment"));
            SafeXml.Element value = a.child("deferred-value");
            i.setDeferredValue(value != null ? "true" : "false");
            if (value != null) {
                i.setExpectedTypeName(value.childText("type"));
            }
            SafeXml.Element method = a.child("deferred-method");
            i.setDeferredMethod(method != null ? "true" : "false");
            if (method != null) {
                i.setMethodSignature(method.childText("method-signature"));
            }
            tag.addTagAttributeInfo(i);
        }
        return tag;
    }

    /** 報告用。URI ごとの由来。 */
    Map<String, String> report() {
        return new LinkedHashMap<>(origins);
    }
}

// ================================================================================================
// WebXml（jspaudit-engine.jar）: web.xml の読取り
// ================================================================================================

/**
 * web.xml と web-fragment.xml から、JSP の翻訳に効く部分（版・jsp-config）だけを取り出す。
 *
 * <p>値の決め方は EAP の WarMetaDataProcessor / UndertowDeploymentInfoService.createJspConfig に合わせる。
 * 同メソッドは error-on-el-not-found を引き継がないため、ここでも引き継がない。</p>
 */
final class WebXml {

    /** web.xml が無いときに EAP が仮定する版（WarMetaDataProcessor.VERSION）。 */
    private static final String VERSION_WITHOUT_WEB_XML = "6.0";
    private static final Pattern VERSION_IN_ID = Pattern.compile("web-app_(\\d)_(\\d)\\.(?:dtd|xsd)|Web Application (\\d)\\.(\\d)//");

    int major = 3;
    int minor = 1;
    String versionBasis;
    boolean hasJspConfig;
    boolean metadataComplete;
    final List<Group> groups = new ArrayList<>();
    /** taglib-uri → taglib-location。 */
    final Map<String, String> taglibs = new LinkedHashMap<>();
    final List<String> notes = new ArrayList<>();

    /** jsp-property-group 1 個と、それがどの記述子にあったか。 */
    static final class Group {
        final String origin;
        final JspPropertyGroup group = new JspPropertyGroup();

        Group(String origin) {
            this.origin = origin;
        }
    }

    static WebXml load(WarResources res) {
        WebXml w = new WebXml();
        WarResources.Entry e = res.entry("/WEB-INF/web.xml");
        if (e == null) {
            w.setVersion(VERSION_WITHOUT_WEB_XML, "web.xml なし（EAP は最新版 6.0 とみなす）");
        } else {
            try {
                w.readWebXml(SafeXml.parse(new FileInputStream(e.file)));
            } catch (Exception ex) {
                w.notes.add("web.xml を解析できない: " + ex);
                w.setVersion("3.1", "web.xml 解析不能のため EAP の既定 3.1 を仮定");
            }
        }
        if (!w.metadataComplete) {
            w.readFragments(res);
        }
        return w;
    }

    private void readWebXml(SafeXml.Document doc) {
        SafeXml.Element root = doc.root;
        metadataComplete = "true".equalsIgnoreCase(root.attributes.get("metadata-complete"));
        String v = root.attributes.get("version");
        if (v != null) {
            setVersion(v, "web-app の version 属性");
        } else {
            String fromId = null;
            for (String id : new String[] {doc.publicId, doc.systemId, root.attributes.get("schemaLocation")}) {
                if (id != null && fromId == null) {
                    Matcher m = VERSION_IN_ID.matcher(id);
                    if (m.find()) {
                        fromId = m.group(1) != null ? m.group(1) + "." + m.group(2) : m.group(3) + "." + m.group(4);
                    }
                }
            }
            if (fromId != null) {
                setVersion(fromId, "DOCTYPE またはスキーマの識別子");
            } else {
                setVersion("3.1", "版の指定なし（EAP の既定 3.1）");
            }
        }
        readJspConfig(root, "WEB-INF/web.xml");
    }

    private void readFragments(WarResources res) {
        for (WarResources.Entry e : res.entries()) {
            if (!e.path.startsWith("/WEB-INF/lib/") || !e.path.toLowerCase(java.util.Locale.ENGLISH).endsWith(".jar")) {
                continue;
            }
            try (JarFile jar = new JarFile(e.file, false)) {
                java.util.zip.ZipEntry z = jar.getEntry("META-INF/web-fragment.xml");
                if (z != null) {
                    try (InputStream in = jar.getInputStream(z)) {
                        readJspConfig(SafeXml.parse(in).root, e.path.substring(1) + "!/META-INF/web-fragment.xml");
                    }
                }
            } catch (Exception ex) {
                notes.add(e.path + " の web-fragment.xml を確認できない: " + ex);
            }
        }
    }

    private void readJspConfig(SafeXml.Element root, String origin) {
        // Servlet 2.3 以前は web-app 直下に taglib を書く
        for (SafeXml.Element t : root.children("taglib")) {
            addTaglib(t);
        }
        for (SafeXml.Element config : root.children("jsp-config")) {
            hasJspConfig = true;
            for (SafeXml.Element t : config.children("taglib")) {
                addTaglib(t);
            }
            for (SafeXml.Element p : config.children("jsp-property-group")) {
                Group g = new Group(origin);
                for (SafeXml.Element c : p.children) {
                    String v = c.text();
                    switch (c.name) {
                        case "url-pattern": g.group.addUrlPattern(v); break;
                        case "el-ignored": g.group.setElIgnored(v); break;
                        case "page-encoding": g.group.setPageEncoding(v); break;
                        case "scripting-invalid": g.group.setScriptingInvalid(v); break;
                        case "is-xml": g.group.setIsXml(v); break;
                        case "include-prelude": g.group.addIncludePrelude(v); break;
                        case "include-coda": g.group.addIncludeCoda(v); break;
                        case "deferred-syntax-allowed-as-literal": g.group.setDeferredSyntaxAllowedAsLiteral(v); break;
                        case "trim-directive-whitespaces": g.group.setTrimDirectiveWhitespaces(v); break;
                        case "default-content-type": g.group.setDefaultContentType(v); break;
                        case "buffer": g.group.setBuffer(v); break;
                        case "error-on-undeclared-namespace": g.group.setErrorOnUndeclaredNamespace(v); break;
                        default: break;
                    }
                }
                groups.add(g);
            }
        }
    }

    private void addTaglib(SafeXml.Element t) {
        hasJspConfig = true;
        String uri = t.childText("taglib-uri");
        String location = t.childText("taglib-location");
        if (uri != null && location != null) {
            taglibs.putIfAbsent(uri, location);
        }
    }

    private void setVersion(String v, String basis) {
        versionBasis = basis;
        if (v.length() >= 3 && Character.isDigit(v.charAt(0)) && Character.isDigit(v.charAt(2))) {
            major = v.charAt(0) - '0';
            minor = v.charAt(2) - '0';
        } else {
            notes.add("web.xml の版を解釈できない: " + v);
        }
    }

    /** URL パターン → プロパティグループ。短いパターンから順に並べる（EAP と同じ）。 */
    Map<String, JspPropertyGroup> propertyGroups() {
        Map<String, JspPropertyGroup> byPattern = new HashMap<>();
        for (Group g : groups) {
            for (String pattern : g.group.getUrlPatterns()) {
                byPattern.put(pattern, g.group);
            }
        }
        List<String> patterns = new ArrayList<>(byPattern.keySet());
        patterns.sort((a, b) -> a.length() - b.length());
        Map<String, JspPropertyGroup> out = new LinkedHashMap<>();
        for (String p : patterns) {
            out.put(p, byPattern.get(p));
        }
        return out;
    }

    /** jsp-config が無いときは null（EAP も記述子を設定しない）。 */
    JspConfigDescriptor descriptor() {
        if (!hasJspConfig) {
            return null;
        }
        List<JspPropertyGroupDescriptor> list = new ArrayList<>(new LinkedHashSet<>(propertyGroups().values()));
        return new JspConfigDescriptor() {
            @Override
            public Collection<TaglibDescriptor> getTaglibs() {
                return Collections.emptyList();
            }

            @Override
            public Collection<JspPropertyGroupDescriptor> getJspPropertyGroups() {
                return new ArrayList<>(list);
            }
        };
    }
}

// ================================================================================================
// WarResources（jspaudit-engine.jar）: WAR の中身を Undertow へ渡す
// ================================================================================================

/**
 * 親プロセスが安全な名前で展開した WAR の中身を、元のパス（大小文字を区別）で引けるようにする。
 *
 * <p>入力は「Web パス TAB 実ファイル TAB 更新時刻(ms) TAB 出所」の一覧。Windows では共存できない
 * 大小文字違いの JSP や、予約名・長いパスのエントリも、元の名前のまま翻訳エンジンへ渡せる。</p>
 */
final class WarResources implements ResourceManager {

    /** 1 エントリ。 */
    static final class Entry {
        final String path;
        final File file;
        final long time;
        final String origin;

        Entry(String path, File file, long time, String origin) {
            this.path = path;
            this.file = file;
            this.time = time;
            this.origin = origin;
        }
    }

    private final Map<String, Entry> files = new LinkedHashMap<>();
    /** ディレクトリ（"/" または末尾スラッシュなし）→ 子の名前（ディレクトリは true）。 */
    private final Map<String, Map<String, Boolean>> dirs = new TreeMap<>();
    private final File root;

    private WarResources(File root) {
        this.root = root;
        dirs.put("/", new TreeMap<>());
    }

    static WarResources load(Path tsv, File root) throws Exception {
        WarResources r = new WarResources(root);
        for (String line : Files.readAllLines(tsv, StandardCharsets.UTF_8)) {
            if (line.isEmpty()) {
                continue;
            }
            String[] p = line.split("\t", -1);
            r.add(new Entry(p[0], new File(p[1]), Long.parseLong(p[2]), p[3]));
        }
        return r;
    }

    private void add(Entry e) {
        if (files.putIfAbsent(e.path, e) != null) {
            return; // 先に登録した WAR 本体の内容を優先する
        }
        String child = e.path;
        boolean dir = false;
        while (true) {
            int slash = child.lastIndexOf('/');
            String parent = slash <= 0 ? "/" : child.substring(0, slash);
            dirs.computeIfAbsent(parent, k -> new TreeMap<>()).merge(child.substring(slash + 1), dir, (a, b) -> a || b);
            if ("/".equals(parent)) {
                return;
            }
            child = parent;
            dir = true;
        }
    }

    Entry entry(String path) {
        return files.get(path);
    }

    Iterable<Entry> entries() {
        return files.values();
    }

    /** ServletContext.getResourcePaths の仕様どおり、ディレクトリには末尾の「/」を付ける。無ければ null。 */
    Set<String> children(String path) {
        String p = path;
        while (p.length() > 1 && p.endsWith("/")) {
            p = p.substring(0, p.length() - 1);
        }
        Map<String, Boolean> names = dirs.get(p);
        if (names == null) {
            return null;
        }
        String base = "/".equals(p) ? "/" : p + "/";
        Set<String> out = new LinkedHashSet<>();
        names.forEach((name, dir) -> out.add(base + name + (dir ? "/" : "")));
        return out;
    }

    @Override
    public Resource getResource(String path) {
        String p = path;
        if (!p.startsWith("/")) {
            p = "/" + p;
        }
        while (p.length() > 1 && p.endsWith("/")) {
            p = p.substring(0, p.length() - 1);
        }
        Entry e = files.get(p);
        if (e != null) {
            return new Item(p, e);
        }
        return dirs.containsKey(p) ? new Item(p, null) : null;
    }

    @Override
    public boolean isResourceChangeListenerSupported() {
        return false;
    }

    @Override
    public void registerResourceChangeListener(ResourceChangeListener listener) {
        // 入力は不変なので通知しない
    }

    @Override
    public void removeResourceChangeListener(ResourceChangeListener listener) {
        // 入力は不変なので通知しない
    }

    @Override
    public void close() {
        // 閉じる対象を持たない
    }

    /** Undertow に渡す 1 リソース。 */
    private final class Item implements Resource {
        private final String path;
        private final Entry entry;

        Item(String path, Entry entry) {
            this.path = path;
            this.entry = entry;
        }

        @Override
        public String getPath() {
            return path;
        }

        @Override
        public Date getLastModified() {
            return entry == null ? null : new Date(entry.time);
        }

        @Override
        public String getLastModifiedString() {
            return entry == null ? null : DateUtils.toDateString(getLastModified());
        }

        @Override
        public ETag getETag() {
            return null;
        }

        @Override
        public String getName() {
            return path.substring(path.lastIndexOf('/') + 1);
        }

        @Override
        public boolean isDirectory() {
            return entry == null;
        }

        @Override
        public List<Resource> list() {
            List<Resource> out = new ArrayList<>();
            if (entry == null) {
                String base = "/".equals(path) ? "/" : path + "/";
                for (String name : dirs.get(path).keySet()) {
                    Resource child = getResource(base + name);
                    if (child != null) {
                        out.add(child);
                    }
                }
            }
            return out;
        }

        @Override
        public String getContentType(MimeMappings mimeMappings) {
            return null;
        }

        @Override
        public void serve(Sender sender, HttpServerExchange exchange, IoCallback completionCallback) {
            UndertowLogger.ROOT_LOGGER.debug("jspaudit never serves content");
        }

        @Override
        public Long getContentLength() {
            return entry == null ? null : entry.file.length();
        }

        @Override
        public String getCacheKey() {
            return path;
        }

        @Override
        public File getFile() {
            return entry == null ? null : entry.file;
        }

        @Override
        public Path getFilePath() {
            return entry == null ? null : entry.file.toPath();
        }

        @Override
        public File getResourceManagerRoot() {
            return null;
        }

        @Override
        public Path getResourceManagerRootPath() {
            return null;
        }

        @Override
        public URL getUrl() {
            try {
                return (entry == null ? root : entry.file).toURI().toURL();
            } catch (MalformedURLException e) {
                throw new IllegalStateException(e);
            }
        }
    }
}

// ================================================================================================
// SafeXml（jspaudit-engine.jar）: 外部参照を許さない XML の読取り
// ================================================================================================

/**
 * 外部実体とネットワーク参照を行わない小さな XML 読取り器。
 *
 * <p>WAR 側に入っている StAX 実装を使わないよう、JDK 標準の実装を明示して使う。</p>
 */
final class SafeXml {

    private static final Pattern DOCTYPE = Pattern.compile(
        "<!DOCTYPE\\s+[\\w:.-]+\\s+(?:PUBLIC\\s+(?:\"([^\"]*)\"|'([^']*)')\\s*(?:\"([^\"]*)\"|'([^']*)')?|SYSTEM\\s+(?:\"([^\"]*)\"|'([^']*)'))",
        Pattern.CASE_INSENSITIVE);

    /** 要素 1 個。名前空間接頭辞は捨てる。 */
    static final class Element {
        final String name;
        final Map<String, String> attributes = new LinkedHashMap<>();
        final List<Element> children = new ArrayList<>();
        final StringBuilder text = new StringBuilder();
        final int line;

        Element(String name, int line) {
            this.name = name;
            this.line = line;
        }

        String text() {
            return text.toString().trim();
        }

        /** 指定した名前のうち最初に見つかった子の本文。無ければ null。 */
        String childText(String... names) {
            for (Element c : children) {
                for (String n : names) {
                    if (c.name.equals(n)) {
                        return c.text();
                    }
                }
            }
            return null;
        }

        Element child(String n) {
            for (Element c : children) {
                if (c.name.equals(n)) {
                    return c;
                }
            }
            return null;
        }

        List<Element> children(String n) {
            List<Element> out = new ArrayList<>();
            for (Element c : children) {
                if (c.name.equals(n)) {
                    out.add(c);
                }
            }
            return out;
        }
    }

    /** ルート要素と DOCTYPE の公開識別子・システム識別子。 */
    static final class Document {
        final Element root;
        final String publicId;
        final String systemId;

        Document(Element root, String publicId, String systemId) {
            this.root = root;
            this.publicId = publicId;
            this.systemId = systemId;
        }
    }

    private SafeXml() {
    }

    static Document parse(InputStream in) throws IOException, XMLStreamException {
        byte[] bytes;
        try (in) {
            bytes = in.readAllBytes();
        }
        XMLInputFactory f = XMLInputFactory.newDefaultFactory();
        f.setProperty(XMLInputFactory.SUPPORT_DTD, Boolean.FALSE);
        f.setProperty(XMLInputFactory.IS_SUPPORTING_EXTERNAL_ENTITIES, Boolean.FALSE);
        f.setProperty(XMLInputFactory.IS_COALESCING, Boolean.TRUE);
        f.setXMLResolver((publicId, systemId, baseUri, namespace) -> new ByteArrayInputStream(new byte[0]));
        XMLStreamReader r = f.createXMLStreamReader(new ByteArrayInputStream(bytes));
        Element root = null;
        List<Element> stack = new ArrayList<>();
        while (r.hasNext()) {
            switch (r.next()) {
                case XMLStreamConstants.START_ELEMENT: {
                    Element e = new Element(r.getLocalName(), r.getLocation().getLineNumber());
                    for (int i = 0; i < r.getAttributeCount(); i++) {
                        e.attributes.put(r.getAttributeLocalName(i), r.getAttributeValue(i));
                    }
                    if (stack.isEmpty()) {
                        root = e;
                    } else {
                        stack.get(stack.size() - 1).children.add(e);
                    }
                    stack.add(e);
                    break;
                }
                case XMLStreamConstants.END_ELEMENT:
                    stack.remove(stack.size() - 1);
                    break;
                case XMLStreamConstants.CHARACTERS:
                case XMLStreamConstants.CDATA:
                    if (!stack.isEmpty()) {
                        stack.get(stack.size() - 1).text.append(r.getText());
                    }
                    break;
                default:
                    break;
            }
        }
        String head = new String(bytes, 0, Math.min(bytes.length, 8192), StandardCharsets.ISO_8859_1);
        Matcher m = DOCTYPE.matcher(head);
        String publicId = null;
        String systemId = null;
        if (m.find()) {
            publicId = first(m.group(1), m.group(2));
            systemId = first(m.group(3), m.group(4), m.group(5), m.group(6));
        }
        return new Document(root, publicId, systemId);
    }

    private static String first(String... values) {
        for (String v : values) {
            if (v != null) {
                return v;
            }
        }
        return null;
    }
}

// ================================================================================================
// Events（jspaudit-engine.jar）: 進捗イベント（JSON）の出力
// ================================================================================================

/** 進捗と結果を 1 行 1 JSON（ASCII のみ）で親プロセスへ渡す。 */
final class Events {

    private final PrintStream out;

    Events(PrintStream out) {
        this.out = out;
    }

    static Map<String, Object> map(Object... kv) {
        Map<String, Object> m = new LinkedHashMap<>();
        for (int i = 0; i + 1 < kv.length; i += 2) {
            m.put((String) kv[i], kv[i + 1]);
        }
        return m;
    }

    void emit(Map<String, Object> event) {
        String line = toJson(event);
        synchronized (out) {
            out.print(line);
            out.print('\n');
            out.flush();
        }
    }

    void log(String level, String message) {
        emit(map("ev", "log", "level", level, "msg", message));
    }

    static String toJson(Object v) {
        StringBuilder b = new StringBuilder(256);
        write(b, v);
        return b.toString();
    }

    private static void write(StringBuilder b, Object v) {
        if (v == null) {
            b.append("null");
        } else if (v instanceof Map) {
            b.append('{');
            boolean first = true;
            for (Map.Entry<?, ?> e : ((Map<?, ?>) v).entrySet()) {
                if (!first) {
                    b.append(',');
                }
                first = false;
                string(b, String.valueOf(e.getKey()));
                b.append(':');
                write(b, e.getValue());
            }
            b.append('}');
        } else if (v instanceof Iterable) {
            b.append('[');
            boolean first = true;
            for (Object o : (Iterable<?>) v) {
                if (!first) {
                    b.append(',');
                }
                first = false;
                write(b, o);
            }
            b.append(']');
        } else if (v instanceof Number || v instanceof Boolean) {
            b.append(v);
        } else {
            string(b, v.toString());
        }
    }

    private static final char[] HEX = "0123456789abcdef".toCharArray();

    private static void string(StringBuilder b, String s) {
        b.append('"');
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
