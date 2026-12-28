import java.io.DataInputStream;
import java.io.IOException;
import java.io.InputStream;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.List;
import java.util.stream.Stream;

/**
 * 照合用の独立した読取り器。ツール本体（C#）とは別の言語・別の書き方で、Code 属性の code_length だけを取り出す。
 *
 * <p>使い方: java CodeLengthReader.java フォルダー 出力ファイル
 * 出力は 1 行 1 メソッドで「相対パス TAB クラス TAB メソッド TAB 記述子 TAB code_length」。</p>
 */
public class CodeLengthReader {

    public static void main(String[] args) throws Exception {
        Path root = Path.of(args[0]);
        List<String> out = new ArrayList<>();
        List<Path> files;
        try (Stream<Path> s = Files.walk(root)) {
            files = s.filter(p -> p.toString().endsWith(".class")).sorted().toList();
        }
        for (Path p : files) {
            try (InputStream in = Files.newInputStream(p)) {
                read(new DataInputStream(new java.io.BufferedInputStream(in)), root.relativize(p).toString().replace('\\', '/'), out);
            }
        }
        Files.write(Path.of(args[1]), out, StandardCharsets.UTF_8);
        System.out.println(files.size() + " classes, " + out.size() + " methods");
    }

    private static void read(DataInputStream in, String file, List<String> out) throws IOException {
        if (in.readInt() != 0xCAFEBABE) {
            throw new IOException("magic: " + file);
        }
        in.readInt();
        int count = in.readUnsignedShort();
        Object[] pool = new Object[count];
        for (int i = 1; i < count; i++) {
            int tag = in.readUnsignedByte();
            switch (tag) {
                case 1 -> pool[i] = in.readUTF(); // DataInputStream.readUTF は Modified UTF-8 そのもの
                case 3, 4, 9, 10, 11, 12, 17, 18 -> in.readInt();
                case 5, 6 -> {
                    in.readLong();
                    i++;
                }
                case 7 -> pool[i] = in.readUnsignedShort();
                case 8, 16, 19, 20 -> in.readUnsignedShort();
                case 15 -> in.skipNBytes(3);
                default -> throw new IOException("tag " + tag + ": " + file);
            }
        }
        in.readUnsignedShort();
        String self = (String) pool[(Integer) pool[in.readUnsignedShort()]];
        in.readUnsignedShort();
        in.skipNBytes(2L * in.readUnsignedShort());
        for (int members = 0; members < 2; members++) {
            int n = in.readUnsignedShort();
            for (int i = 0; i < n; i++) {
                in.readUnsignedShort();
                String name = (String) pool[in.readUnsignedShort()];
                String descriptor = (String) pool[in.readUnsignedShort()];
                long length = -1;
                int attributes = in.readUnsignedShort();
                for (int a = 0; a < attributes; a++) {
                    String attribute = (String) pool[in.readUnsignedShort()];
                    long size = Integer.toUnsignedLong(in.readInt());
                    if (members == 1 && attribute.equals("Code")) {
                        in.readInt();
                        length = Integer.toUnsignedLong(in.readInt());
                        in.skipNBytes(size - 8);
                    } else {
                        in.skipNBytes(size);
                    }
                }
                if (members == 1 && length >= 0) {
                    out.add(String.join("\t", file, self, name, descriptor, Long.toString(length)));
                }
            }
        }
    }
}
