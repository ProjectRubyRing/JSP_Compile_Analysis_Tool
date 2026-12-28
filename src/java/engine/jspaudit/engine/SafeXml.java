package jspaudit.engine;

import java.io.ByteArrayInputStream;
import java.io.IOException;
import java.io.InputStream;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

import javax.xml.stream.XMLInputFactory;
import javax.xml.stream.XMLStreamConstants;
import javax.xml.stream.XMLStreamException;
import javax.xml.stream.XMLStreamReader;

/**
 * 外部実体とネットワーク参照を行わない小さな XML 読取り器。
 *
 * <p>WAR 側に入っている StAX 実装を使わないよう、JDK 標準の実装を明示して使う。</p>
 */
final class SafeXml {

    private static final Pattern DOCTYPE = Pattern.compile(
        "<!DOCTYPE\\s+[\\w:.-]+\\s+(?:PUBLIC\\s+(?:\"([^\"]*)\"|'([^']*)')\\s*(?:\"([^\"]*)\"|'([^']*)')?|SYSTEM\\s+(?:\"([^\"]*)\"|'([^']*)'))",
        Pattern.CASE_INSENSITIVE);

    /** 要素 1 個。名前空間接頭辞は捨てる。 */
    static final class Element {
        final String name;
        final Map<String, String> attributes = new LinkedHashMap<>();
        final List<Element> children = new ArrayList<>();
        final StringBuilder text = new StringBuilder();
        final int line;

        Element(String name, int line) {
            this.name = name;
            this.line = line;
        }

        String text() {
            return text.toString().trim();
        }

        /** 指定した名前のうち最初に見つかった子の本文。無ければ null。 */
        String childText(String... names) {
            for (Element c : children) {
                for (String n : names) {
                    if (c.name.equals(n)) {
                        return c.text();
                    }
                }
            }
            return null;
        }

        Element child(String n) {
            for (Element c : children) {
                if (c.name.equals(n)) {
                    return c;
                }
            }
            return null;
        }

        List<Element> children(String n) {
            List<Element> out = new ArrayList<>();
            for (Element c : children) {
                if (c.name.equals(n)) {
                    out.add(c);
                }
            }
            return out;
        }
    }

    /** ルート要素と DOCTYPE の公開識別子・システム識別子。 */
    static final class Document {
        final Element root;
        final String publicId;
        final String systemId;

        Document(Element root, String publicId, String systemId) {
            this.root = root;
            this.publicId = publicId;
            this.systemId = systemId;
        }
    }

    private SafeXml() {
    }

    static Document parse(InputStream in) throws IOException, XMLStreamException {
        byte[] bytes;
        try (in) {
            bytes = in.readAllBytes();
        }
        XMLInputFactory f = XMLInputFactory.newDefaultFactory();
        f.setProperty(XMLInputFactory.SUPPORT_DTD, Boolean.FALSE);
        f.setProperty(XMLInputFactory.IS_SUPPORTING_EXTERNAL_ENTITIES, Boolean.FALSE);
        f.setProperty(XMLInputFactory.IS_COALESCING, Boolean.TRUE);
        f.setXMLResolver((publicId, systemId, baseUri, namespace) -> new ByteArrayInputStream(new byte[0]));
        XMLStreamReader r = f.createXMLStreamReader(new ByteArrayInputStream(bytes));
        Element root = null;
        List<Element> stack = new ArrayList<>();
        while (r.hasNext()) {
            switch (r.next()) {
                case XMLStreamConstants.START_ELEMENT: {
                    Element e = new Element(r.getLocalName(), r.getLocation().getLineNumber());
                    for (int i = 0; i < r.getAttributeCount(); i++) {
                        e.attributes.put(r.getAttributeLocalName(i), r.getAttributeValue(i));
                    }
                    if (stack.isEmpty()) {
                        root = e;
                    } else {
                        stack.get(stack.size() - 1).children.add(e);
                    }
                    stack.add(e);
                    break;
                }
                case XMLStreamConstants.END_ELEMENT:
                    stack.remove(stack.size() - 1);
                    break;
                case XMLStreamConstants.CHARACTERS:
                case XMLStreamConstants.CDATA:
                    if (!stack.isEmpty()) {
                        stack.get(stack.size() - 1).text.append(r.getText());
                    }
                    break;
                default:
                    break;
            }
        }
        String head = new String(bytes, 0, Math.min(bytes.length, 8192), StandardCharsets.ISO_8859_1);
        Matcher m = DOCTYPE.matcher(head);
        String publicId = null;
        String systemId = null;
        if (m.find()) {
            publicId = first(m.group(1), m.group(2));
            systemId = first(m.group(3), m.group(4), m.group(5), m.group(6));
        }
        return new Document(root, publicId, systemId);
    }

    private static String first(String... values) {
        for (String v : values) {
            if (v != null) {
                return v;
            }
        }
        return null;
    }
}
