package jspaudit.engine;

import java.io.File;
import java.io.PrintWriter;
import java.io.StringWriter;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.List;
import java.util.Map;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

import org.apache.jasper.JspCompilationContext;
import org.apache.jasper.compiler.JavacErrorDetail;

/** 翻訳対象（ページまたはタグファイル）1 件の経過と結果。 */
final class UnitRecord {

    /** DefaultErrorHandler.jspError が付ける「/path (JBWEB004251: An error occurred at line: 1 column: 2) 」。 */
    private static final Pattern JSP_LOCATION = Pattern.compile(
        "^(/.*?) \\((?:JBWEB\\d+: )?\\D*?(\\d+)\\D+?(\\d+)\\) (.*)$", Pattern.DOTALL);
    private static final int TRACE_LIMIT = 12000;

    final String uri;
    final String key;
    final boolean tagFile;
    final JspCompilationContext context;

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

    UnitRecord(String uri, String key, boolean tagFile, JspCompilationContext context) {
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
        return Events.map(
            "ev", tagFile ? "tag" : "unit",
            "uri", uri, "key", key, "ok", ok, "phase", phase, "hooked", hooked,
            "fqcn", fqcn, "java", java, "classFile", classFile,
            "classes", classes, "smapClasses", smapClasses, "smap", smapFile,
            "diags", diags, "exception", exception, "trace", trace, "failedTag", failedTag,
            "includes", includes, "tags", tags, "dependants", dependants, "ms", millis);
    }

    private static String limit(String s, int max) {
        return s == null || s.length() <= max ? s : s.substring(0, max) + "\n...(truncated)";
    }
}
