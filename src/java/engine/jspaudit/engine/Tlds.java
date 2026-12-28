package jspaudit.engine;

import java.io.File;
import java.io.FileInputStream;
import java.io.InputStream;
import java.util.ArrayList;
import java.util.Enumeration;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.TreeMap;
import java.util.jar.JarEntry;
import java.util.jar.JarFile;

import org.apache.jasper.deploy.FunctionInfo;
import org.apache.jasper.deploy.TagAttributeInfo;
import org.apache.jasper.deploy.TagFileInfo;
import org.apache.jasper.deploy.TagInfo;
import org.apache.jasper.deploy.TagLibraryInfo;
import org.apache.jasper.deploy.TagLibraryValidatorInfo;
import org.apache.jasper.deploy.TagVariableInfo;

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
