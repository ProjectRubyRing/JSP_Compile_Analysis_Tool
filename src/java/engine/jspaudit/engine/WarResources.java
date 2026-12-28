package jspaudit.engine;

import java.io.File;
import java.net.MalformedURLException;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.Date;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.TreeMap;

import io.undertow.UndertowLogger;
import io.undertow.io.IoCallback;
import io.undertow.io.Sender;
import io.undertow.server.HttpServerExchange;
import io.undertow.server.handlers.resource.Resource;
import io.undertow.server.handlers.resource.ResourceChangeListener;
import io.undertow.server.handlers.resource.ResourceManager;
import io.undertow.util.DateUtils;
import io.undertow.util.ETag;
import io.undertow.util.MimeMappings;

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
