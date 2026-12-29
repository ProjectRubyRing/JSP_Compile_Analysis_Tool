package test.tags;

import java.io.IOException;

import jakarta.servlet.jsp.JspException;
import jakarta.servlet.jsp.tagext.SimpleTagSupport;

/** SimpleTag の例。 */
public class HelloTag extends SimpleTagSupport {
    private String who = "";

    public void setWho(String who) {
        this.who = who;
    }

    @Override
    public void doTag() throws JspException, IOException {
        getJspContext().getOut().write("hello " + who);
        if (getJspBody() != null) {
            getJspBody().invoke(null);
        }
    }
}
