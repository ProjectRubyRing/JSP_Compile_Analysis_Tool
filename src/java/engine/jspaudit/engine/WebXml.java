package jspaudit.engine;

import java.io.FileInputStream;
import java.io.InputStream;
import java.util.ArrayList;
import java.util.Collection;
import java.util.Collections;
import java.util.HashMap;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Map;
import java.util.jar.JarFile;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

import jakarta.servlet.descriptor.JspConfigDescriptor;
import jakarta.servlet.descriptor.JspPropertyGroupDescriptor;
import jakarta.servlet.descriptor.TaglibDescriptor;

import org.apache.jasper.deploy.JspPropertyGroup;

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
