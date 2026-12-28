package jspaudit.engine;

import java.io.File;
import java.io.InputStream;
import java.lang.reflect.Field;
import java.lang.reflect.Method;
import java.lang.reflect.Modifier;
import java.net.URI;
import java.net.URL;
import java.nio.file.Files;
import java.security.CodeSource;
import java.security.MessageDigest;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.function.Function;
import java.util.jar.Attributes;
import java.util.jar.JarFile;
import java.util.jar.Manifest;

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
