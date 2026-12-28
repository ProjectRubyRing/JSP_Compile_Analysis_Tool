package jspaudit.engine;

import java.lang.reflect.Field;
import java.lang.reflect.Modifier;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

import org.eclipse.jdt.core.compiler.IProblem;
import org.eclipse.jdt.internal.compiler.problem.DefaultProblemFactory;

/**
 * ECJ の診断文言から IProblem の診断 ID を引く。
 *
 * <p>Jastow の JDTCompiler は診断 ID を捨てて文言だけを残す。そこで、実際に読み込んだ ECJ 自身の
 * 文言表に目印の引数を流し込んで雛形を作り、逆引きする。文言の丸暗記や「65535」という数字の有無には頼らない。</p>
 */
final class EcjMessages {

    private static final int MAX_ARGS = 9;

    static final class Match {
        final int id;
        final String name;
        final List<String> args;

        Match(int id, String name, List<String> args) {
            this.id = id;
            this.name = name;
            this.args = args;
        }
    }

    private static final class Template {
        final int id;
        final String name;
        final Pattern pattern;
        final int literal;
        final int[] order;

        Template(int id, String name, Pattern pattern, int literal, int[] order) {
            this.id = id;
            this.name = name;
            this.pattern = pattern;
            this.literal = literal;
            this.order = order;
        }
    }

    private final List<Template> templates = new ArrayList<>();

    EcjMessages() {
        DefaultProblemFactory factory = new DefaultProblemFactory(Locale.getDefault());
        String[] marks = new String[MAX_ARGS];
        for (int i = 0; i < MAX_ARGS; i++) {
            marks[i] = "\u0001" + i + "\u0002";
        }
        Map<String, Template> unique = new LinkedHashMap<>();
        for (Field f : IProblem.class.getFields()) {
            if (f.getType() != int.class || !Modifier.isStatic(f.getModifiers())) {
                continue;
            }
            try {
                int id = f.getInt(null);
                String text = factory.getLocalizedMessage(id, marks);
                if (text == null || text.startsWith("Unable to retrieve")) {
                    continue;
                }
                Template old = unique.get(text);
                String name = old == null ? f.getName() : old.name + "|" + f.getName();
                unique.put(text, compile(old == null ? id : old.id, name, text));
            } catch (Exception | LinkageError e) {
                // 文言を取り出せない定数は、逆引きの対象にしない
            }
        }
        templates.addAll(unique.values());
        templates.sort((a, b) -> b.literal - a.literal);
    }

    private static Template compile(int id, String name, String text) {
        StringBuilder regex = new StringBuilder();
        StringBuilder literal = new StringBuilder();
        List<Integer> order = new ArrayList<>();
        int total = 0;
        for (int i = 0; i < text.length(); i++) {
            if (text.charAt(i) == '\u0001') {
                regex.append(Pattern.quote(literal.toString())).append("(.*?)");
                total += literal.length();
                literal.setLength(0);
                order.add(text.charAt(i + 1) - '0');
                i += 2;
            } else {
                literal.append(text.charAt(i));
            }
        }
        regex.append(Pattern.quote(literal.toString()));
        total += literal.length();
        int[] o = new int[order.size()];
        for (int i = 0; i < o.length; i++) {
            o[i] = order.get(i);
        }
        return new Template(id, name, Pattern.compile(regex.toString(), Pattern.DOTALL), total, o);
    }

    int size() {
        return templates.size();
    }

    /** 最も固定部分の長い雛形を採用する。見つからなければ null。 */
    Match find(String message) {
        for (Template t : templates) {
            if (t.literal < 8) {
                return null; // 「{0}」だけのような雛形には何でも一致してしまう
            }
            Matcher m = t.pattern.matcher(message);
            if (m.matches()) {
                String[] args = new String[MAX_ARGS];
                int max = 0;
                for (int i = 0; i < t.order.length; i++) {
                    args[t.order[i]] = m.group(i + 1);
                    max = Math.max(max, t.order[i] + 1);
                }
                List<String> list = new ArrayList<>();
                for (int i = 0; i < max; i++) {
                    list.add(args[i] == null ? "" : args[i]);
                }
                return new Match(t.id, t.name, list);
            }
        }
        return null;
    }
}
