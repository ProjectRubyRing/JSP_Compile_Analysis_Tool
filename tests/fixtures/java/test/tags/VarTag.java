package test.tags;

import jakarta.servlet.jsp.JspException;
import jakarta.servlet.jsp.tagext.TagSupport;

/** スクリプト変数を宣言するクラシックタグ。利用側では処理が _jspService に展開される。 */
public class VarTag extends TagSupport {
    private static final long serialVersionUID = 1L;
    private String name;

    public void setName(String name) {
        this.name = name;
    }

    @Override
    public int doStartTag() throws JspException {
        pageContext.setAttribute(name, "value");
        return EVAL_BODY_INCLUDE;
    }
}
