package jspaudit.launch;

import java.io.File;
import java.io.PrintStream;
import java.lang.reflect.InvocationTargetException;
import java.lang.reflect.Method;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.function.Function;
import java.util.jar.JarFile;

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

/**
 * JBoss Modules を使って翻訳エンジンと WAR のクラスローダーを組み立てる。
 *
 * <p>製品版では EAP_HOME の jboss-modules.jar と modules 配下（layers.conf・レイヤー・アドオンを含む）を、
 * 公開版では同梱のモジュール定義を使う。どちらも同じ経路で io.undertow.jsp と org.eclipse.jdt.ecj を
 * 読み込むので、JAR の無差別な連結や、WAR 側に入っているコンパイラによる上書きは起きない。</p>
 *
 * <p>WAR のモジュールは EAP の ModuleSpecProcessor と同じ順序（システム依存 → WAR 自身のリソース）で組み立てる。</p>
 */
public final class ModuleLauncher {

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
        Class<?> main = engine.getClassLoader().loadClass("jspaudit.engine.Engine");
        Method m = main.getMethod("run", Map.class, PrintStream.class, ClassLoader.class, Function.class);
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
     * s = META-INF/services を取り込む、o = 無くてもよい、m = META-INF を取り込む、u = 利用者指定、
     * j = jakartaee-api の重複パッケージ（servlet / el / jsp / annotation）を除外する。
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
            if (flags.indexOf('j') >= 0) {
                for (String pkg : new String[] {"jakarta/servlet", "jakarta/el", "jakarta/annotation"}) {
                    in.addFilter(PathFilters.is(pkg), false);
                    in.addFilter(PathFilters.isChildOf(pkg), false);
                }
            }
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
