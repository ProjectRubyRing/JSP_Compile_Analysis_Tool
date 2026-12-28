package jspaudit.engine;

import java.io.File;
import java.lang.reflect.Field;
import java.lang.reflect.InvocationTargetException;
import java.lang.reflect.Proxy;
import java.util.Collections;
import java.util.Enumeration;
import java.util.IdentityHashMap;
import java.util.List;
import java.util.Map;
import java.util.concurrent.ConcurrentHashMap;

import jakarta.servlet.ServletConfig;
import jakarta.servlet.ServletContext;
import jakarta.servlet.descriptor.JspConfigDescriptor;

import io.undertow.jsp.HackInstanceManager;
import io.undertow.jsp.JspServletBuilder;
import io.undertow.servlet.api.DeploymentInfo;
import io.undertow.servlet.api.DeploymentManager;
import io.undertow.servlet.api.ServletContainer;
import io.undertow.servlet.api.ServletInfo;

import org.apache.jasper.EmbeddedServletOptions;
import org.apache.jasper.JspCompilationContext;
import org.apache.jasper.compiler.JspRuntimeContext;
import org.apache.jasper.servlet.JspServlet;
import org.apache.jasper.servlet.JspServletWrapper;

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
    private final ServletContext context;
    private final Map<Throwable, String> failedTags = Collections.synchronizedMap(new IdentityHashMap<>());
    private final boolean tagHook;

    Session(WarResources resources, WebXml web, Tlds tlds, Map<String, String> initParams, File scratch,
            ClassLoader app, Events events, EcjMessages ecj, int number) throws Exception {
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
                attach(wrapper, new UnitRecord(wrapper.getJspUri(), key, true, wrapper.getJspEngineContext()));
            }
            return super.put(key, wrapper);
        }
    }

    /** ページ 1 件分のラッパーを作る。まだコンパイルはしない。 */
    UnitRecord prepare(String uri) {
        JspServletWrapper wrapper = new JspServletWrapper(config, options, uri, runtime);
        UnitRecord record = new UnitRecord(uri, uri, false, wrapper.getJspEngineContext());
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
