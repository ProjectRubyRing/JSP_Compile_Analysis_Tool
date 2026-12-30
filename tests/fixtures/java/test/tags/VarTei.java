package test.tags;

import jakarta.servlet.jsp.tagext.TagData;
import jakarta.servlet.jsp.tagext.TagExtraInfo;
import jakarta.servlet.jsp.tagext.VariableInfo;

/** VarTag の変数定義。コンパイル中に実行される。 */
public class VarTei extends TagExtraInfo {
    @Override
    public VariableInfo[] getVariableInfo(TagData data) {
        return new VariableInfo[] {new VariableInfo(data.getAttributeString("name"), "java.lang.String", true, VariableInfo.NESTED)};
    }
}
