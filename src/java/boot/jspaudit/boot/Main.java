package jspaudit.boot;

import java.io.File;
import java.io.FileDescriptor;
import java.io.FileOutputStream;
import java.io.PrintStream;
import java.lang.reflect.InvocationTargetException;
import java.lang.reflect.Method;
import java.net.URL;
import java.net.URLClassLoader;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

/**
 * 起動専用クラス。
 *
 * <p>コマンドラインには ASCII の相対パスだけを渡し、日本語や空白、&amp; を含み得る JAR の場所は
 * UTF-8 の job ファイルから読む。Windows のコマンド長と文字コードの制約を避けるため。</p>
 *
 * <p>標準出力は進捗イベント専用にする。WAR 内のコードが標準出力へ書いても混ざらないよう、
 * 最初に System.out を標準エラーへ付け替える。</p>
 */
public final class Main {

    /** 正常終了（個々の JSP の失敗を含む）。 */
    static final int EXIT_OK = 0;
    /** 引数または job ファイルの誤り。 */
    static final int EXIT_BAD_JOB = 2;
    /** エンジン（Jastow / ECJ / JBoss Modules）の読込み失敗。 */
    static final int EXIT_LOAD_FAILED = 3;
    /** 想定外の例外。 */
    static final int EXIT_CRASHED = 4;

    private Main() {
    }

    public static void main(String[] args) {
        PrintStream events = new PrintStream(new FileOutputStream(FileDescriptor.out), true, StandardCharsets.US_ASCII);
        System.setOut(System.err);

        int code;
        try {
            code = start(args, events);
        } catch (InvocationTargetException e) {
            e.getCause().printStackTrace(System.err);
            code = EXIT_CRASHED;
        } catch (Throwable t) {
            t.printStackTrace(System.err);
            code = EXIT_LOAD_FAILED;
        }
        events.flush();
        System.err.flush();
        // WAR 内のコードが残した非デーモンスレッドに引きずられないよう、明示的に終了する。
        Runtime.getRuntime().halt(code);
    }

    private static int start(String[] args, PrintStream events) throws Exception {
        if (args.length != 1) {
            System.err.println("usage: java -cp jspaudit-boot.jar jspaudit.boot.Main <job file>");
            return EXIT_BAD_JOB;
        }
        Path jobFile = Path.of(args[0]).toAbsolutePath();
        Map<String, List<String>> job = readJob(jobFile);

        List<URL> urls = new ArrayList<>();
        for (String key : new String[] {"bootJar", "launchJar"}) {
            for (String p : job.getOrDefault(key, List.of())) {
                File f = new File(p);
                if (!f.isFile()) {
                    System.err.println("JAR not found: " + p);
                    return EXIT_LOAD_FAILED;
                }
                urls.add(f.toURI().toURL());
            }
        }
        if (urls.size() < 2) {
            System.err.println("bootJar / launchJar is missing in " + jobFile);
            return EXIT_BAD_JOB;
        }

        URLClassLoader loader = new URLClassLoader(urls.toArray(new URL[0]), ClassLoader.getPlatformClassLoader());
        Thread.currentThread().setContextClassLoader(loader);
        Class<?> launcher = Class.forName("jspaudit.launch.ModuleLauncher", true, loader);
        Method run = launcher.getMethod("run", Map.class, PrintStream.class);
        return (Integer) run.invoke(null, job, events);
    }

    /** 1 行 = 「キー TAB 値」。値の \\ \t \n \r は逆斜線で表す。 */
    static Map<String, List<String>> readJob(Path file) throws Exception {
        Map<String, List<String>> map = new LinkedHashMap<>();
        for (String line : Files.readAllLines(file, StandardCharsets.UTF_8)) {
            if (line.isEmpty() || line.charAt(0) == '#') {
                continue;
            }
            int tab = line.indexOf('\t');
            if (tab <= 0) {
                throw new IllegalArgumentException("bad job line: " + line);
            }
            map.computeIfAbsent(line.substring(0, tab), k -> new ArrayList<>()).add(unescape(line.substring(tab + 1)));
        }
        return map;
    }

    static String unescape(String s) {
        if (s.indexOf('\\') < 0) {
            return s;
        }
        StringBuilder b = new StringBuilder(s.length());
        for (int i = 0; i < s.length(); i++) {
            char c = s.charAt(i);
            if (c == '\\' && i + 1 < s.length()) {
                char n = s.charAt(++i);
                switch (n) {
                    case 't': b.append('\t'); break;
                    case 'n': b.append('\n'); break;
                    case 'r': b.append('\r'); break;
                    default: b.append(n); break;
                }
            } else {
                b.append(c);
            }
        }
        return b.toString();
    }
}
