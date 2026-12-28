package jspaudit.engine;

import java.util.Map;

import org.apache.jasper.JasperException;
import org.apache.jasper.compiler.ErrorDispatcher;
import org.apache.jasper.compiler.JDTCompiler;
import org.apache.jasper.compiler.JavacErrorDetail;

/**
 * Jastow の JDTCompiler を継承した観測用コンパイラ。
 *
 * <p>翻訳（generateJava）も ECJ の呼出し（generateClass）も親クラスの処理をそのまま実行し、
 * 前後で構文木・SMAP・診断・出力ファイルを記録するだけにする。生成されるバイトコードには影響しない。</p>
 */
public final class AuditCompiler extends JDTCompiler {

    private final UnitRecord record;
    private final Session session;

    AuditCompiler(UnitRecord record, Session session) {
        this.record = record;
        this.session = session;
        record.hooked = true;
    }

    @Override
    public void compile(boolean compileClass, boolean jspcMode) throws JasperException, Exception {
        record.begin();
        this.errDispatcher = new Dispatcher(jspcMode);
        try {
            super.compile(compileClass, jspcMode);
            record.phase = "done";
            record.ok = true;
        } catch (Throwable t) {
            session.failed(record, t);
            throw t;
        } finally {
            record.end();
            if (record.tagFile) {
                session.tagFinished(record);
            }
        }
    }

    @Override
    protected String[] generateJava() throws Exception {
        record.phase = "translate";
        try {
            return super.generateJava();
        } finally {
            readTree();
        }
    }

    @Override
    protected void generateClass(String[] smap) throws JasperException, Exception {
        record.phase = "compile";
        record.saveSmap(smap);
        super.generateClass(smap);
        record.collectClasses();
    }

    private void readTree() {
        Object nodes = this.pageNodes;
        Object info = this.pageInfo;
        PageTree tree = new PageTree(record.uri, record.tagFile, session.resources);
        try {
            tree.read(nodes, info);
            if (info != null) {
                Object deps = PageTree.call(info, "getDependants");
                if (deps instanceof Map) {
                    for (Object k : ((Map<?, ?>) deps).keySet()) {
                        record.dependants.add(String.valueOf(k));
                    }
                }
            }
        } catch (Exception | LinkageError e) {
            session.events.log("warn", "構文木を読めない: " + record.uri + " : " + e);
        }
        record.includes = tree.includes;
        record.tags = tree.tags();
    }

    /** ECJ の診断を構造化したまま受け取り、その後は標準の処理に任せる。 */
    private final class Dispatcher extends ErrorDispatcher {
        Dispatcher(boolean jspcMode) {
            super(jspcMode);
        }

        @Override
        public void javacError(JavacErrorDetail[] details) throws JasperException {
            record.javac(details, session.ecj);
            super.javacError(details);
        }
    }
}
