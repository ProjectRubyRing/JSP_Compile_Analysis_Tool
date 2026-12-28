package jspaudit.engine;

import java.io.File;
import java.io.PrintStream;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;
import java.util.concurrent.atomic.AtomicInteger;
import java.util.function.Function;

import org.apache.jasper.EmbeddedServletOptions;

/** job で指定された JSP を 1 件ずつ翻訳・コンパイルし、結果をイベントとして出力する。 */
public final class Engine {

    private final Map<String, List<String>> job;
    private final Events events;
    private final ClassLoader app;
    private final Function<String, ClassLoader> modules;
    /** 出力先フォルダーの通し番号。 */
    private int batches;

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
        // jsp-file だけから届くページ。EAP はそのサーブレットへサーバーの JSP 設定を渡さないので、組を分ける
        Map<String, List<String>> named = byServlet("named");
        Map<String, List<String>> namedInit = byServlet("namedInit");
        AtomicInteger done = new AtomicInteger();
        SessionFactory factory = (params, dir, number) ->
            new Session(resources, web, tlds, params, dir, app, events, ecj, number);
        compileAll(factory, null, list("init"), list("unit"), scratch, ecj.size(), done);
        for (Map.Entry<String, List<String>> e : named.entrySet()) {
            compileAll(factory, e.getKey(), namedInit.getOrDefault(e.getKey(), List.of()), e.getValue(), scratch, ecj.size(), done);
        }
        events.emit(Events.map("ev", "end", "done", done.get()));
        return 0;
    }

    private interface SessionFactory {
        Session create(Map<String, String> params, File dir, int number) throws Exception;
    }

    /** 同じ JSP 設定で翻訳する 1 組。servlet は jsp-file のサーブレット名で、通常のページでは null。 */
    private void compileAll(SessionFactory factory, String servlet, List<String> init, List<String> units, File scratch,
                            int templates, AtomicInteger done) throws Exception {
        int threads = Math.max(1, Integer.parseInt(one("threads")));
        List<String> pending = units;
        for (boolean first = true; !pending.isEmpty(); first = false) {
            batches++;
            File dir = new File(scratch, "b" + batches);
            if (!dir.isDirectory() && !dir.mkdirs()) {
                throw new IllegalStateException("scratch dir: " + dir);
            }
            Map<String, String> params = new LinkedHashMap<>();
            for (String s : init) {
                int eq = s.indexOf('=');
                params.put(s.substring(0, eq), s.substring(eq + 1));
            }
            params.put("scratchdir", dir.getPath());
            params.put("checkInterval", "0");
            Session session = factory.create(params, dir, batches);
            if (first) {
                events.emit(effective(servlet, session.options, session.tagHook(), templates));
            }
            pending = runBatch(session, pending, threads, done);
        }
    }

    /** 「サーブレット名 TAB 値」の並びを、サーブレット名ごとにまとめる。 */
    private Map<String, List<String>> byServlet(String key) {
        Map<String, List<String>> out = new LinkedHashMap<>();
        for (String s : list(key)) {
            int tab = s.indexOf('\t');
            out.computeIfAbsent(s.substring(0, tab), k -> new ArrayList<>()).add(s.substring(tab + 1));
        }
        return out;
    }

    /**
     * Windows では大小文字だけが違うクラス名は同じファイルになる。同じ出力先で衝突するページは
     * 次の回（別の出力先）へ回し、その一覧を返す。
     */
    private List<String> runBatch(Session session, List<String> units, int threads, AtomicInteger done) throws Exception {
        List<String> deferred = new ArrayList<>();
        Set<String> used = new HashSet<>();
        ExecutorService pool = Executors.newFixedThreadPool(threads);
        List<Future<?>> futures = new ArrayList<>();
        for (String uri : units) {
            UnitRecord record;
            try {
                record = session.prepare(uri);
                String name = record.context.getFQCN();
                if (!used.add(name.toLowerCase(Locale.ENGLISH))) {
                    deferred.add(uri);
                    continue;
                }
            } catch (Exception | LinkageError e) {
                events.emit(Events.map("ev", "unit", "uri", uri, "key", uri, "ok", false, "phase", "init",
                    "exception", e.toString(), "diags", List.of(Events.map("src", "error", "msg", e.toString()))));
                done.incrementAndGet();
                continue;
            }
            futures.add(pool.submit(() -> compile(record, done)));
        }
        pool.shutdown();
        for (Future<?> f : futures) {
            f.get();
        }
        return deferred;
    }

    private void compile(UnitRecord record, AtomicInteger done) {
        Thread.currentThread().setContextClassLoader(app);
        events.emit(Events.map("ev", "start", "uri", record.uri));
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
    private static Map<String, Object> effective(String servlet, EmbeddedServletOptions o, boolean tagHook, int templates) {
        return Events.map("ev", "options", "servlet", servlet,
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
