package jspaudit.engine;

import java.lang.reflect.Method;
import java.util.ArrayList;
import java.util.Collection;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.concurrent.ConcurrentHashMap;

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
