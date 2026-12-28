package test.tags;

import jakarta.servlet.jsp.tagext.PageData;
import jakarta.servlet.jsp.tagext.TagLibraryValidator;
import jakarta.servlet.jsp.tagext.ValidationMessage;

/** コンパイル中に標準出力へ書く検証クラス。ツールの進捗イベントに混ざらないことを確かめるために使う。 */
public class NoisyValidator extends TagLibraryValidator {
    @Override
    public ValidationMessage[] validate(String prefix, String uri, PageData page) {
        System.out.println("{\"ev\":\"unit\",\"uri\":\"/fake.jsp\",\"ok\":true}");
        System.out.println("NoisyValidator: 検証中 " + uri);
        return null;
    }
}
