package jspaudit.engine;

import java.lang.reflect.Field;
import java.lang.reflect.Method;
import java.lang.reflect.Modifier;
import java.util.Map;
import java.util.TreeMap;
import java.util.function.Function;

/**
 * JSP 設定の既定値を、その製品自身の undertow サブシステム（JspDefinition）から読む。
 *
 * <p>8.1.0 と 8.1.9 で既定値が同じだと決めつけないため、指定された EAP_HOME ごとに実物を確認する。
 * 公開版には該当するモジュールがないので、何も出力しない。</p>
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
