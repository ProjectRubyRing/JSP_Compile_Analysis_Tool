package test.tags;

import jakarta.servlet.jsp.tagext.TagData;
import jakarta.servlet.jsp.tagext.TagExtraInfo;

/** コンパイル中に JVM を終了させる検証クラス。残りの JSP が続行されることを確かめるために使う。 */
public class HaltTei extends TagExtraInfo {
    @Override
    public boolean isValid(TagData data) {
        Runtime.getRuntime().halt(77);
        return true;
    }
}
