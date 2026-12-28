using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace JspAudit
{
    /// <summary>クラスファイルとして解釈できないときの例外。</summary>
    public sealed class ClassFormatException : Exception
    {
        public ClassFormatException(string message) : base(message) { }
    }

    /// <summary>method_info 1 個。CodeLength は Code 属性が無いとき null。</summary>
    public sealed class MethodInfo
    {
        public string Name;
        public string Descriptor;
        public int AccessFlags;
        public long? CodeLength;
        /// <summary>(start_pc, 行番号)。LineNumberTable が無ければ空。</summary>
        public List<KeyValuePair<int, int>> Lines = new List<KeyValuePair<int, int>>();

        public bool IsAbstract { get { return (AccessFlags & 0x0400) != 0; } }
        public bool IsNative { get { return (AccessFlags & 0x0100) != 0; } }
        public string Key { get { return Name + Descriptor; } }
    }

    /// <summary>
    /// .class を実行もロードもせずに読む。JVMS SE 21 §4 に従い、ビッグエンディアンで順に解析する。
    /// メソッド長は Code 属性の max_stack・max_locals に続く u4 code_length をそのまま採る。
    /// </summary>
    public sealed class ClassFile
    {
        public const long MaxCodeLength = 65535;

        public int Major;
        public int Minor;
        public int AccessFlags;
        public string ThisClass;
        public string SuperClass;
        public List<string> Interfaces = new List<string>();
        public List<MethodInfo> Methods = new List<MethodInfo>();
        public string SourceFile;
        public string SourceDebugExtension;
        /// <summary>SourceDebugExtension 属性が占める bytes（見出し 6 bytes を含む）。無ければ 0。</summary>
        public int SmapBytes;
        /// <summary>内部クラス名 → 外側のクラス名（匿名・局所クラスは null）。</summary>
        public Dictionary<string, string> InnerClasses = new Dictionary<string, string>(StringComparer.Ordinal);
        public string EnclosingClass;
        public int ConstantPoolCount;
        public long Length;

        private byte[] data;
        private int pos;
        private byte[] tags;
        private int[] offsets;

        private ClassFile() { }

        /// <summary>集計が終わったら、大きくなりやすい行番号表を手放す。</summary>
        public void ReleaseLines()
        {
            foreach (MethodInfo m in Methods) { m.Lines = new List<KeyValuePair<int, int>>(0); }
        }

        public static ClassFile Parse(byte[] bytes)
        {
            ClassFile c = new ClassFile();
            c.data = bytes;
            c.Length = bytes.LongLength;
            c.Read();
            c.data = null;
            c.tags = null;
            c.offsets = null;
            return c;
        }

        private void Need(long count, string what)
        {
            if (count < 0 || pos + count > data.Length)
            {
                throw new ClassFormatException(string.Format(CultureInfo.InvariantCulture,
                    "ファイルが途中で終わっている（{0}、位置 {1}、必要 {2} bytes、残り {3} bytes）", what, pos, count, data.Length - pos));
            }
        }

        private int U1(string what) { Need(1, what); return data[pos++]; }

        private int U2(string what)
        {
            Need(2, what);
            int v = (data[pos] << 8) | data[pos + 1];
            pos += 2;
            return v;
        }

        private long U4(string what)
        {
            Need(4, what);
            long v = ((long)data[pos] << 24) | ((long)data[pos + 1] << 16) | ((long)data[pos + 2] << 8) | data[pos + 3];
            pos += 4;
            return v;
        }

        private void Skip(long count, string what) { Need(count, what); pos += (int)count; }

        private void Read()
        {
            if (data.Length < 4 || U4("magic") != 0xCAFEBABEL)
            {
                throw new ClassFormatException("先頭が CAFEBABE ではない");
            }
            Minor = U2("minor_version");
            Major = U2("major_version");
            if (Major < 45)
            {
                throw new ClassFormatException("major_version が不正: " + Major);
            }
            ReadConstantPool();
            AccessFlags = U2("access_flags");
            ThisClass = ClassName(U2("this_class"), "this_class");
            int super = U2("super_class");
            SuperClass = super == 0 ? null : ClassName(super, "super_class");
            int n = U2("interfaces_count");
            for (int i = 0; i < n; i++) { Interfaces.Add(ClassName(U2("interface"), "interface")); }
            n = U2("fields_count");
            for (int i = 0; i < n; i++) { ReadField(); }
            n = U2("methods_count");
            for (int i = 0; i < n; i++) { ReadMethod(); }
            n = U2("attributes_count");
            for (int i = 0; i < n; i++) { ReadClassAttribute(); }
            if (pos != data.Length)
            {
                throw new ClassFormatException("クラスファイルの末尾に余分なデータがある: " + (data.Length - pos) + " bytes");
            }
        }

        private void ReadConstantPool()
        {
            int count = U2("constant_pool_count");
            if (count == 0) { throw new ClassFormatException("constant_pool_count が 0"); }
            ConstantPoolCount = count;
            tags = new byte[count];
            offsets = new int[count];
            for (int i = 1; i < count; i++)
            {
                int tag = U1("cp tag");
                tags[i] = (byte)tag;
                offsets[i] = pos;
                switch (tag)
                {
                    case 1: Skip(U2("Utf8 length"), "Utf8"); break;
                    case 3: case 4: Skip(4, "Integer/Float"); break;
                    case 5: case 6:
                        Skip(8, "Long/Double");
                        i++; // 8 bytes の定数は索引を 2 個使う
                        if (i >= count) { throw new ClassFormatException("Long/Double 定数が定数プールの末尾を越える"); }
                        break;
                    case 7: case 8: case 16: case 19: case 20: Skip(2, "cp entry"); break;
                    case 9: case 10: case 11: case 12: case 17: case 18: Skip(4, "cp entry"); break;
                    case 15: Skip(3, "MethodHandle"); break;
                    default: throw new ClassFormatException("未知の定数プールタグ " + tag + "（索引 " + i + "）");
                }
            }
        }

        private int CheckIndex(int index, int tag, string what)
        {
            if (index <= 0 || index >= tags.Length || tags[index] != tag)
            {
                throw new ClassFormatException(what + " の定数プール索引が不正: " + index);
            }
            return offsets[index];
        }

        private string ClassName(int index, string what)
        {
            int o = CheckIndex(index, 7, what);
            return Utf8((data[o] << 8) | data[o + 1], what);
        }

        private string Utf8(int index, string what)
        {
            int o = CheckIndex(index, 1, what);
            int len = (data[o] << 8) | data[o + 1];
            return ModifiedUtf8(data, o + 2, len);
        }

        /// <summary>Modified UTF-8（U+0000 は 2 bytes、補助文字はサロゲートごとに 3 bytes）を復号する。</summary>
        public static string ModifiedUtf8(byte[] b, int start, int length)
        {
            StringBuilder s = new StringBuilder(length);
            int end = start + length;
            int i = start;
            while (i < end)
            {
                int x = b[i];
                if (x < 0x80 && x != 0) { s.Append((char)x); i++; }
                else if ((x & 0xE0) == 0xC0 && i + 1 < end && (b[i + 1] & 0xC0) == 0x80)
                {
                    s.Append((char)(((x & 0x1F) << 6) | (b[i + 1] & 0x3F)));
                    i += 2;
                }
                else if ((x & 0xF0) == 0xE0 && i + 2 < end && (b[i + 1] & 0xC0) == 0x80 && (b[i + 2] & 0xC0) == 0x80)
                {
                    s.Append((char)(((x & 0x0F) << 12) | ((b[i + 1] & 0x3F) << 6) | (b[i + 2] & 0x3F)));
                    i += 3;
                }
                else { throw new ClassFormatException("Modified UTF-8 として不正なバイト列"); }
            }
            return s.ToString();
        }

        private void ReadField()
        {
            Skip(6, "field_info");
            int n = U2("field attributes_count");
            for (int i = 0; i < n; i++) { SkipAttribute("field attribute"); }
        }

        private void SkipAttribute(string what)
        {
            Utf8(U2(what), what);
            Skip(U4(what + " length"), what);
        }

        private void ReadMethod()
        {
            MethodInfo m = new MethodInfo();
            m.AccessFlags = U2("method access_flags");
            m.Name = Utf8(U2("method name"), "method name");
            m.Descriptor = Utf8(U2("method descriptor"), "method descriptor");
            int n = U2("method attributes_count");
            for (int i = 0; i < n; i++)
            {
                string name = Utf8(U2("method attribute"), "method attribute");
                long len = U4("method attribute length");
                Need(len, name);
                int end = pos + (int)len;
                if (name == "Code")
                {
                    if (m.CodeLength.HasValue) { throw new ClassFormatException("Code 属性が 2 個ある: " + m.Name); }
                    ReadCode(m, end);
                }
                pos = end;
            }
            bool noCode = m.IsAbstract || m.IsNative;
            if (!m.CodeLength.HasValue && !noCode)
            {
                throw new ClassFormatException("abstract でも native でもないメソッドに Code 属性がない: " + m.Name + m.Descriptor);
            }
            if (m.CodeLength.HasValue && noCode)
            {
                throw new ClassFormatException("abstract または native のメソッドに Code 属性がある: " + m.Name + m.Descriptor);
            }
            Methods.Add(m);
        }

        private void ReadCode(MethodInfo m, int end)
        {
            Skip(4, "max_stack / max_locals");
            long length = U4("code_length");
            // JVMS §4.7.3: 0 より大きく 65536 未満
            if (length < 1 || length > MaxCodeLength)
            {
                throw new ClassFormatException(string.Format(CultureInfo.InvariantCulture,
                    "code_length が範囲外: {0}{1} = {2}（有効範囲 1～65535）", m.Name, m.Descriptor, length));
            }
            Skip(length, "code");
            m.CodeLength = length;
            Skip(8L * U2("exception_table_length"), "exception_table");
            int n = U2("Code attributes_count");
            for (int i = 0; i < n; i++)
            {
                string name = Utf8(U2("Code attribute"), "Code attribute");
                long len = U4("Code attribute length");
                Need(len, name);
                int next = pos + (int)len;
                if (name == "LineNumberTable")
                {
                    int lines = U2("line_number_table_length");
                    for (int k = 0; k < lines; k++)
                    {
                        int start = U2("start_pc");
                        m.Lines.Add(new KeyValuePair<int, int>(start, U2("line_number")));
                    }
                }
                pos = next;
            }
            if (pos != end) { throw new ClassFormatException("Code 属性の長さが中身と一致しない: " + m.Name); }
        }

        private void ReadClassAttribute()
        {
            string name = Utf8(U2("class attribute"), "class attribute");
            long len = U4("class attribute length");
            Need(len, name);
            int end = pos + (int)len;
            switch (name)
            {
                case "SourceFile":
                    SourceFile = Utf8(U2("SourceFile"), "SourceFile");
                    break;
                case "SourceDebugExtension":
                    // 仕様上は Modified UTF-8 だが、Jastow は通常の文字列を 1 バイトずつ書く。読めなければ UTF-8 とみなす。
                    try { SourceDebugExtension = ModifiedUtf8(data, pos, (int)len); }
                    catch (ClassFormatException) { SourceDebugExtension = Encoding.UTF8.GetString(data, pos, (int)len); }
                    SmapBytes = (int)len + 6;
                    break;
                case "InnerClasses":
                    int n = U2("InnerClasses count");
                    for (int i = 0; i < n; i++)
                    {
                        string inner = ClassName(U2("inner_class_info"), "inner_class_info");
                        int outer = U2("outer_class_info");
                        Skip(4, "inner class entry");
                        InnerClasses[inner] = outer == 0 ? null : ClassName(outer, "outer_class_info");
                    }
                    break;
                case "EnclosingMethod":
                    EnclosingClass = ClassName(U2("EnclosingMethod"), "EnclosingMethod");
                    break;
                default:
                    break;
            }
            pos = end;
        }
    }
}
