using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace JspAudit
{
    /// <summary>セルの見た目。色は白・黒・灰だけを使う。</summary>
    public struct CellStyle : IEquatable<CellStyle>
    {
        public string Fill;      // RRGGBB。null は塗りなし
        public string Color;     // 文字色
        public bool Bold;
        public bool Underline;
        public double Size;
        public string Format;    // 表示形式。null は標準、"@" は文字列
        public char H;           // l c r
        public char V;           // t c
        public bool Wrap;
        public string Border;    // 罫線色。null は罫線なし
        public int Indent;

        public static CellStyle Default
        {
            get
            {
                CellStyle s = new CellStyle();
                s.Color = "000000";
                s.Size = 9;
                s.H = 'l';
                s.V = 't';
                return s;
            }
        }

        public CellStyle With(string fill) { CellStyle s = this; s.Fill = fill; return s; }
        public CellStyle AsBold() { CellStyle s = this; s.Bold = true; return s; }
        public CellStyle As(string format, char h) { CellStyle s = this; s.Format = format; s.H = h; s.Wrap = false; return s; }
        public CellStyle Link() { CellStyle s = this; s.Underline = true; return s; }

        public bool Equals(CellStyle o)
        {
            return Fill == o.Fill && Color == o.Color && Bold == o.Bold && Underline == o.Underline && Size == o.Size && Format == o.Format
                && H == o.H && V == o.V && Wrap == o.Wrap && Border == o.Border && Indent == o.Indent;
        }

        public override bool Equals(object o) { return o is CellStyle && Equals((CellStyle)o); }

        public override int GetHashCode()
        {
            int h = (Fill ?? "").GetHashCode() * 31 + (Color ?? "").GetHashCode();
            h = h * 31 + (Format ?? "").GetHashCode();
            h = h * 31 + (Border ?? "").GetHashCode();
            return h * 31 + (Bold ? 1 : 0) + (Underline ? 2 : 0) + (Wrap ? 4 : 0) + H * 8 + V * 1024 + (int)(Size * 10) + Indent * 7;
        }
    }

    /// <summary>Meiryo UI の文字幅を測り、折返し後の行数と行高を見積もる。</summary>
    public sealed class TextMeasure : IDisposable
    {
        public const string FontName = "Meiryo UI";
        private readonly Bitmap bitmap = new Bitmap(1, 1);
        private readonly Graphics g;
        private readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();
        private readonly Dictionary<string, Dictionary<char, float>> widths = new Dictionary<string, Dictionary<char, float>>();
        private readonly bool available;
        private readonly StringFormat format = new StringFormat(StringFormat.GenericTypographic);

        public TextMeasure()
        {
            g = Graphics.FromImage(bitmap);
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
            using (Font f = new Font(FontName, 9f)) { available = string.Equals(f.Name, FontName, StringComparison.OrdinalIgnoreCase); }
        }

        public void Dispose()
        {
            foreach (Font f in fonts.Values) { f.Dispose(); }
            format.Dispose();
            g.Dispose();
            bitmap.Dispose();
        }

        private float CharWidth(char c, double size, bool bold)
        {
            string key = size.ToString("R", CultureInfo.InvariantCulture) + (bold ? "b" : "");
            Dictionary<char, float> d;
            if (!widths.TryGetValue(key, out d)) { widths[key] = d = new Dictionary<char, float>(); }
            float w;
            if (d.TryGetValue(c, out w)) { return w; }
            float em = (float)(size * 96 / 72);
            if (!available) { w = c < 0x2E80 && !(c >= 0x2000 && c < 0x2C00) ? em * 0.62f : em * 1.02f; }
            else
            {
                Font f;
                if (!fonts.TryGetValue(key, out f)) { fonts[key] = f = new Font(FontName, em, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel); }
                w = g.MeasureString(c.ToString(), f, 1000, format).Width;
            }
            d[c] = w;
            return w;
        }

        public float Width(string s, double size, bool bold)
        {
            float w = 0;
            foreach (char c in s) { w += CharWidth(c, size, bold); }
            return w;
        }

        /// <summary>
        /// 列幅（Excel の単位）で折り返したときの行数。Excel と同じく英数字の語は途中で切らず、次の行へ送る。
        /// 印刷時は文字が広がるため余裕を見る。
        /// </summary>
        public int Lines(string s, double columnWidth, double size, bool bold)
        {
            double usable = Math.Max(10, columnWidth * 7 - 4);
            int lines = 0;
            foreach (string p in s.Replace("\r\n", "\n").Split('\n'))
            {
                double x = 0;
                int n = 1;
                int i = 0;
                while (i < p.Length)
                {
                    int end = i + 1;
                    if (p[i] > ' ' && p[i] < 0x7F) { while (end < p.Length && p[end] > ' ' && p[end] < 0x7F) { end++; } }
                    double w = 0;
                    for (int k = i; k < end; k++) { w += CharWidth(p[k], size, bold) * 1.10; }
                    if (w > usable)
                    {
                        // 1 行に収まらない長い語は、文字単位で切れる
                        if (x > 0) { n++; x = 0; }
                        for (int k = i; k < end; k++)
                        {
                            double c = CharWidth(p[k], size, bold) * 1.10;
                            if (x + c > usable && x > 0) { n++; x = 0; }
                            x += c;
                        }
                    }
                    else
                    {
                        if (x + w > usable && x > 0) { n++; x = 0; }
                        x += w;
                    }
                    i = end;
                }
                lines += n;
            }
            return lines;
        }

        public static double LineHeight(double size) { return size * 1.45; }
    }

    /// <summary>シート 1 枚。行を追加するたびに一時ファイルへ書き出すので、行数が多くてもメモリを使い切らない。</summary>
    public sealed class Sheet
    {
        public const int MaxRows = 1048576;
        public const int MaxLinks = 60000;

        public sealed class Column
        {
            public double Width;
            public int Outline;
            public string Header;
        }

        public readonly string Name;
        public readonly List<Column> Columns = new List<Column>();
        public int FreezeRow;
        public int FreezeCol;
        public int HeaderRow;
        public bool Filter;
        public bool Landscape = true;
        public bool FitOnePage;
        public bool FitWidth = true;
        public int Scale = 100;
        public List<int> ColumnBreaks = new List<int>();
        public int TitleCols;
        public string FooterNote;
        public int RowCount { get { return row; } }
        public int CellCount;
        public readonly List<string[]> Links = new List<string[]>();

        internal readonly string TempFile;
        private readonly StreamWriter w;
        private readonly Workbook book;
        private int row;
        private int col;
        private StringBuilder cells;

        internal Sheet(Workbook book, string name, string temp)
        {
            this.book = book;
            Name = name;
            TempFile = temp;
            w = new StreamWriter(temp, false, new UTF8Encoding(false), 1 << 16);
        }

        internal void Close() { w.Dispose(); }

        public Sheet Col(string header, double width) { return Col(header, width, 0); }

        public Sheet Col(string header, double width, int outline)
        {
            Column c = new Column();
            c.Header = header;
            c.Width = width;
            c.Outline = outline;
            Columns.Add(c);
            return this;
        }

        /// <summary>
        /// 読める大きさ（scale %）を保ったまま A4 横に分割する。見出し列は各ページに繰り返されるので、その幅も見込む。
        /// 1 ページに収まるときは改ページを入れない。
        /// </summary>
        public void Paginate(int scale)
        {
            FitWidth = false;
            Scale = scale;
            ColumnBreaks.Clear();
            // A4 横の印字幅は、Meiryo UI・倍率 68% の実測で列幅の合計およそ 204 文字分。端数で 1 列だけこぼれないよう少し余裕を取る
            double usable = 202.0 * 68 / scale;
            double title = 0;
            for (int i = 0; i < TitleCols; i++) { title += Columns[i].Width; }
            double x = title;
            for (int i = TitleCols; i < Columns.Count; i++)
            {
                double w = Columns[i].Width;
                if (x + w > usable && x > title) { ColumnBreaks.Add(i); x = title; }
                x += w;
            }
        }

        public static string Letter(int c)
        {
            string s = "";
            while (c > 0) { s = (char)('A' + (c - 1) % 26) + s; c = (c - 1) / 26; }
            return s;
        }

        public int Begin()
        {
            row++;
            col = 0;
            cells = new StringBuilder();
            return row;
        }

        public void Skip() { col++; }

        public void Blank(CellStyle s)
        {
            col++;
            cells.Append("<c r=\"").Append(Letter(col)).Append(row).Append("\" s=\"").Append(book.StyleId(s)).Append("\"/>");
            CellCount++;
        }

        /// <summary>文字列。外部由来の値も必ず文字列型で書き、数式としては解釈させない。</summary>
        public void Text(string value, CellStyle s)
        {
            if (string.IsNullOrEmpty(value)) { Blank(s); return; }
            col++;
            char f = value[0];
            bool quote = f == '=' || f == '+' || f == '-' || f == '@';
            cells.Append("<c r=\"").Append(Letter(col)).Append(row).Append("\" s=\"").Append(book.StyleId(s, quote)).Append("\" t=\"s\"><v>")
                .Append(book.StringId(value)).Append("</v></c>");
            CellCount++;
        }

        public void Number(double? value, CellStyle s)
        {
            if (!value.HasValue) { Blank(s); return; }
            col++;
            cells.Append("<c r=\"").Append(Letter(col)).Append(row).Append("\" s=\"").Append(book.StyleId(s)).Append("\"><v>")
                .Append(value.Value.ToString("R", CultureInfo.InvariantCulture)).Append("</v></c>");
            CellCount++;
        }

        /// <summary>同じブックの中へのリンクを、直前に書いたセルに付ける。</summary>
        public void Link(string sheet, string cell)
        {
            if (Links.Count >= MaxLinks) { return; }
            Links.Add(new string[] { Letter(col) + row.ToString(CultureInfo.InvariantCulture), "'" + sheet.Replace("'", "''") + "'!" + cell });
        }

        public void End(double height)
        {
            if (row > MaxRows) { throw new InvalidOperationException("Excel の行数上限を超えた: " + Name); }
            w.Write("<row r=\"");
            w.Write(row.ToString(CultureInfo.InvariantCulture));
            if (height > 0)
            {
                w.Write("\" ht=\"");
                w.Write(Math.Min(409, Math.Round(height, 2)).ToString("R", CultureInfo.InvariantCulture));
                w.Write("\" customHeight=\"1");
            }
            w.Write("\">");
            w.Write(cells.ToString());
            w.Write("</row>");
            cells = null;
        }
    }

    /// <summary>マクロなしの .xlsx を Open XML で直接作る。</summary>
    public sealed class Workbook : IDisposable
    {
        public const int MaxCellChars = 32767;
        private readonly string tempDir;
        private readonly List<Sheet> sheets = new List<Sheet>();
        private readonly Dictionary<string, int> stringIds = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly List<string> strings = new List<string>();
        private long stringRefs;
        private readonly Dictionary<CellStyle, int> styleIds = new Dictionary<CellStyle, int>();
        private readonly List<KeyValuePair<CellStyle, bool>> styles = new List<KeyValuePair<CellStyle, bool>>();
        private readonly Dictionary<CellStyle, int> quotedIds = new Dictionary<CellStyle, int>();
        public readonly TextMeasure Measure = new TextMeasure();
        public string Title = "";
        public int Truncated;

        public Workbook(string tempDir)
        {
            this.tempDir = tempDir;
            Directory.CreateDirectory(tempDir);
            StyleId(CellStyle.Default);
        }

        public List<Sheet> Sheets { get { return sheets; } }

        public Sheet Add(string name)
        {
            foreach (Sheet s in sheets) { if (string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)) { throw new ArgumentException("シート名が重複: " + name); } }
            Sheet n = new Sheet(this, name, Path.Combine(tempDir, "sheet" + (sheets.Count + 1) + ".tmp"));
            sheets.Add(n);
            return n;
        }

        public void Dispose() { Measure.Dispose(); }

        internal int StyleId(CellStyle s) { return StyleId(s, false); }

        internal int StyleId(CellStyle s, bool quote)
        {
            Dictionary<CellStyle, int> d = quote ? quotedIds : styleIds;
            int id;
            if (!d.TryGetValue(s, out id)) { d[s] = id = styles.Count; styles.Add(new KeyValuePair<CellStyle, bool>(s, quote)); }
            return id;
        }

        internal int StringId(string s)
        {
            stringRefs++;
            if (s.Length > MaxCellChars)
            {
                const string mark = "\n…（長いため省略。全文はデータ JSON とログを参照）";
                int cut = MaxCellChars - mark.Length;
                if (char.IsHighSurrogate(s[cut - 1])) { cut--; }
                s = s.Substring(0, cut) + mark;
                Truncated++;
            }
            int id;
            if (!stringIds.TryGetValue(s, out id)) { stringIds[s] = id = strings.Count; strings.Add(s); }
            return id;
        }

        /// <summary>XML に書けない文字を Open XML の _xHHHH_ 表記に変える。改行は LF に揃える。</summary>
        public static string Escape(string s)
        {
            StringBuilder b = new StringBuilder(s.Length + 16);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                switch (c)
                {
                    case '&': b.Append("&amp;"); continue;
                    case '<': b.Append("&lt;"); continue;
                    case '>': b.Append("&gt;"); continue;
                    case '"': b.Append("&quot;"); continue;
                    case '\r': if (i + 1 < s.Length && s[i + 1] == '\n') { continue; } b.Append('\n'); continue;
                    case '\n': case '\t': b.Append(c); continue;
                    default: break;
                }
                if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { b.Append(c).Append(s[++i]); continue; }
                if (c < 0x20 || c >= 0xFFFE || char.IsSurrogate(c)) { b.Append("_x").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture)).Append('_'); continue; }
                // 元の文字列に「_x0041_」のような並びがあると制御文字の表記と解釈されるため、先頭の _ を退避する
                if (c == '_' && i + 6 < s.Length && s[i + 1] == 'x' && s[i + 6] == '_' && Hex(s, i + 2)) { b.Append("_x005F_"); continue; }
                b.Append(c);
            }
            return b.ToString();
        }

        private static bool Hex(string s, int at)
        {
            for (int i = 0; i < 4; i++) { if (!Uri.IsHexDigit(s[at + i])) { return false; } }
            return true;
        }

        public void Save(string path)
        {
            foreach (Sheet s in sheets) { s.Close(); }
            string part = path + ".part";
            using (FileStream f = new FileStream(part, FileMode.Create, FileAccess.Write))
            using (ZipArchive z = new ZipArchive(f, ZipArchiveMode.Create))
            {
                Put(z, "[Content_Types].xml", ContentTypes());
                Put(z, "_rels/.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
                    + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>"
                    + "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties\" Target=\"docProps/core.xml\"/>"
                    + "<Relationship Id=\"rId3\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/extended-properties\" Target=\"docProps/app.xml\"/></Relationships>");
                Put(z, "docProps/core.xml", "<cp:coreProperties xmlns:cp=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:dcterms=\"http://purl.org/dc/terms/\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><dc:title>"
                    + Escape(Title) + "</dc:title><dc:creator>JspAudit</dc:creator><dcterms:created xsi:type=\"dcterms:W3CDTF\">" + DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) + "</dcterms:created></cp:coreProperties>");
                Put(z, "docProps/app.xml", "<Properties xmlns=\"http://schemas.openxmlformats.org/officeDocument/2006/extended-properties\"><Application>JspAudit</Application></Properties>");
                Put(z, "xl/workbook.xml", WorkbookXml());
                StringBuilder rels = new StringBuilder("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
                for (int i = 1; i <= sheets.Count; i++)
                {
                    rels.Append("<Relationship Id=\"rId").Append(i).Append("\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet").Append(i).Append(".xml\"/>");
                }
                rels.Append("<Relationship Id=\"rId").Append(sheets.Count + 1).Append("\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>");
                rels.Append("<Relationship Id=\"rId").Append(sheets.Count + 2).Append("\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/sharedStrings\" Target=\"sharedStrings.xml\"/></Relationships>");
                Put(z, "xl/_rels/workbook.xml.rels", rels.ToString());
                Put(z, "xl/styles.xml", StylesXml());
                WriteStrings(z);
                for (int i = 0; i < sheets.Count; i++) { WriteSheet(z, i); }
            }
            File.Move(part, path);
            foreach (Sheet s in sheets) { File.Delete(s.TempFile); }
        }

        private const string Head = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n";

        private static void Put(ZipArchive z, string name, string xml)
        {
            using (StreamWriter w = new StreamWriter(z.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false))) { w.Write(Head); w.Write(xml); }
        }

        private string ContentTypes()
        {
            StringBuilder b = new StringBuilder("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/>");
            b.Append("<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>");
            for (int i = 1; i <= sheets.Count; i++) { b.Append("<Override PartName=\"/xl/worksheets/sheet").Append(i).Append(".xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>"); }
            b.Append("<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>");
            b.Append("<Override PartName=\"/xl/sharedStrings.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sharedStrings+xml\"/>");
            b.Append("<Override PartName=\"/docProps/core.xml\" ContentType=\"application/vnd.openxmlformats-package.core-properties+xml\"/>");
            b.Append("<Override PartName=\"/docProps/app.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.extended-properties+xml\"/></Types>");
            return b.ToString();
        }

        private string WorkbookXml()
        {
            StringBuilder b = new StringBuilder("<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><bookViews><workbookView xWindow=\"0\" yWindow=\"0\" windowWidth=\"28800\" windowHeight=\"15000\" tabRatio=\"850\"/></bookViews><sheets>");
            for (int i = 0; i < sheets.Count; i++) { b.Append("<sheet name=\"").Append(Escape(sheets[i].Name)).Append("\" sheetId=\"").Append(i + 1).Append("\" r:id=\"rId").Append(i + 1).Append("\"/>"); }
            b.Append("</sheets><definedNames>");
            StringBuilder filters = new StringBuilder();
            StringBuilder areas = new StringBuilder();
            StringBuilder titles = new StringBuilder();
            for (int i = 0; i < sheets.Count; i++)
            {
                Sheet s = sheets[i];
                string q = "'" + Escape(s.Name.Replace("'", "''")) + "'!";
                if (s.Filter) { filters.Append("<definedName name=\"_xlnm._FilterDatabase\" localSheetId=\"").Append(i).Append("\" hidden=\"1\">").Append(q).Append("$A$").Append(s.HeaderRow).Append(":$").Append(Sheet.Letter(s.Columns.Count)).Append('$').Append(Math.Max(s.RowCount, s.HeaderRow)).Append("</definedName>"); }
                if (s.RowCount > 0) { areas.Append("<definedName name=\"_xlnm.Print_Area\" localSheetId=\"").Append(i).Append("\">").Append(q).Append("$A$1:$").Append(Sheet.Letter(s.Columns.Count)).Append('$').Append(s.RowCount).Append("</definedName>"); }
                if (s.HeaderRow > 0 && !s.FitOnePage)
                {
                    titles.Append("<definedName name=\"_xlnm.Print_Titles\" localSheetId=\"").Append(i).Append("\">");
                    if (s.TitleCols > 0) { titles.Append(q).Append("$A:$").Append(Sheet.Letter(s.TitleCols)).Append(','); }
                    titles.Append(q).Append("$1:$").Append(s.HeaderRow).Append("</definedName>");
                }
            }
            // definedName は名前順に並べる（Excel の出力と同じ）
            b.Append(filters).Append(areas).Append(titles).Append("</definedNames><calcPr calcId=\"191029\"/></workbook>");
            return b.ToString().Replace("<definedNames></definedNames>", "");
        }

        private string StylesXml()
        {
            List<string> fonts = new List<string>();
            List<string> fills = new List<string> { "<fill><patternFill patternType=\"none\"/></fill>", "<fill><patternFill patternType=\"gray125\"/></fill>" };
            List<string> borders = new List<string> { "<border><left/><right/><top/><bottom/><diagonal/></border>" };
            List<string> formats = new List<string>();
            StringBuilder xfs = new StringBuilder();
            foreach (KeyValuePair<CellStyle, bool> p in styles)
            {
                CellStyle s = p.Key;
                string font = "<font>" + (s.Bold ? "<b/>" : "") + (s.Underline ? "<u/>" : "") + "<sz val=\"" + s.Size.ToString("R", CultureInfo.InvariantCulture)
                    + "\"/><color rgb=\"FF" + s.Color + "\"/><name val=\"" + TextMeasure.FontName + "\"/><family val=\"3\"/><charset val=\"128\"/></font>";
                int fi = Index(fonts, font);
                int fl = s.Fill == null ? 0 : Index(fills, "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF" + s.Fill + "\"/><bgColor indexed=\"64\"/></patternFill></fill>");
                int bi = 0;
                if (s.Border != null)
                {
                    string c = " style=\"thin\"><color rgb=\"FF" + s.Border + "\"/></";
                    bi = Index(borders, "<border><left" + c + "left><right" + c + "right><top" + c + "top><bottom" + c + "bottom><diagonal/></border>");
                }
                int nf = s.Format == null ? 0 : (s.Format == "@" ? 49 : 164 + Index(formats, s.Format));
                xfs.Append("<xf numFmtId=\"").Append(nf).Append("\" fontId=\"").Append(fi).Append("\" fillId=\"").Append(fl).Append("\" borderId=\"").Append(bi)
                    .Append("\" xfId=\"0\"").Append(p.Value ? " quotePrefix=\"1\"" : "").Append(" applyNumberFormat=\"1\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment horizontal=\"")
                    .Append(s.H == 'c' ? "center" : (s.H == 'r' ? "right" : "left")).Append("\" vertical=\"").Append(s.V == 'c' ? "center" : "top").Append('"')
                    .Append(s.Wrap ? " wrapText=\"1\"" : "").Append(s.Indent > 0 ? " indent=\"" + s.Indent + "\"" : "").Append("/></xf>");
            }
            StringBuilder b = new StringBuilder("<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");
            if (formats.Count > 0)
            {
                b.Append("<numFmts count=\"").Append(formats.Count).Append("\">");
                for (int i = 0; i < formats.Count; i++) { b.Append("<numFmt numFmtId=\"").Append(164 + i).Append("\" formatCode=\"").Append(Escape(formats[i])).Append("\"/>"); }
                b.Append("</numFmts>");
            }
            b.Append("<fonts count=\"").Append(fonts.Count).Append("\">").Append(string.Concat(fonts.ToArray())).Append("</fonts>");
            b.Append("<fills count=\"").Append(fills.Count).Append("\">").Append(string.Concat(fills.ToArray())).Append("</fills>");
            b.Append("<borders count=\"").Append(borders.Count).Append("\">").Append(string.Concat(borders.ToArray())).Append("</borders>");
            b.Append("<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>");
            b.Append("<cellXfs count=\"").Append(styles.Count).Append("\">").Append(xfs).Append("</cellXfs>");
            b.Append("<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles><dxfs count=\"0\"/></styleSheet>");
            return b.ToString();
        }

        private static int Index(List<string> l, string v)
        {
            int i = l.IndexOf(v);
            if (i >= 0) { return i; }
            l.Add(v);
            return l.Count - 1;
        }

        private void WriteStrings(ZipArchive z)
        {
            using (StreamWriter w = new StreamWriter(z.CreateEntry("xl/sharedStrings.xml", CompressionLevel.Optimal).Open(), new UTF8Encoding(false)))
            {
                w.Write(Head);
                w.Write("<sst xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" count=\"" + stringRefs + "\" uniqueCount=\"" + strings.Count + "\">");
                foreach (string s in strings) { w.Write("<si><t xml:space=\"preserve\">"); w.Write(Escape(s)); w.Write("</t></si>"); }
                w.Write("</sst>");
            }
        }

        private void WriteSheet(ZipArchive z, int index)
        {
            Sheet s = sheets[index];
            using (StreamWriter w = new StreamWriter(z.CreateEntry("xl/worksheets/sheet" + (index + 1) + ".xml", CompressionLevel.Optimal).Open(), new UTF8Encoding(false), 1 << 16))
            {
                w.Write(Head);
                w.Write("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">");
                w.Write("<sheetPr><outlinePr summaryRight=\"0\"/>" + (s.FitOnePage || s.FitWidth ? "<pageSetUpPr fitToPage=\"1\"/>" : "") + "</sheetPr>");
                w.Write("<dimension ref=\"A1:" + Sheet.Letter(Math.Max(1, s.Columns.Count)) + Math.Max(1, s.RowCount) + "\"/>");
                w.Write("<sheetViews><sheetView showGridLines=\"0\"" + (index == 0 ? " tabSelected=\"1\"" : "") + " workbookViewId=\"0\">");
                if (s.FreezeRow > 0 || s.FreezeCol > 0)
                {
                    string cell = Sheet.Letter(s.FreezeCol + 1) + (s.FreezeRow + 1);
                    string pane = s.FreezeRow > 0 && s.FreezeCol > 0 ? "bottomRight" : (s.FreezeRow > 0 ? "bottomLeft" : "topRight");
                    w.Write("<pane" + (s.FreezeCol > 0 ? " xSplit=\"" + s.FreezeCol + "\"" : "") + (s.FreezeRow > 0 ? " ySplit=\"" + s.FreezeRow + "\"" : "")
                        + " topLeftCell=\"" + cell + "\" activePane=\"" + pane + "\" state=\"frozen\"/>");
                    if (s.FreezeRow > 0 && s.FreezeCol > 0) { w.Write("<selection pane=\"topRight\"/><selection pane=\"bottomLeft\"/>"); }
                    w.Write("<selection pane=\"" + pane + "\" activeCell=\"" + cell + "\" sqref=\"" + cell + "\"/>");
                }
                w.Write("</sheetView></sheetViews>");
                int outline = 0;
                foreach (Sheet.Column c in s.Columns) { outline = Math.Max(outline, c.Outline); }
                w.Write("<sheetFormatPr defaultRowHeight=\"13.5\"" + (outline > 0 ? " outlineLevelCol=\"" + outline + "\"" : "") + "/>");
                if (s.Columns.Count > 0)
                {
                    int normal = StyleId(CellStyle.Default);
                    w.Write("<cols>");
                    for (int i = 0; i < s.Columns.Count; i++)
                    {
                        w.Write("<col min=\"" + (i + 1) + "\" max=\"" + (i + 1) + "\" width=\"" + s.Columns[i].Width.ToString("R", CultureInfo.InvariantCulture) + "\" style=\"" + normal + "\" customWidth=\"1\""
                            + (s.Columns[i].Outline > 0 ? " outlineLevel=\"" + s.Columns[i].Outline + "\"" : "") + "/>");
                    }
                    w.Write("</cols>");
                }
                w.Write("<sheetData>");
                w.Flush();
                using (FileStream t = new FileStream(s.TempFile, FileMode.Open, FileAccess.Read)) { t.CopyTo(w.BaseStream); }
                w.Write("</sheetData>");
                if (s.Filter) { w.Write("<autoFilter ref=\"A" + s.HeaderRow + ":" + Sheet.Letter(s.Columns.Count) + Math.Max(s.RowCount, s.HeaderRow) + "\"/>"); }
                if (s.Links.Count > 0)
                {
                    w.Write("<hyperlinks>");
                    foreach (string[] l in s.Links) { w.Write("<hyperlink ref=\"" + l[0] + "\" location=\"" + Escape(l[1]) + "\" display=\"\"/>"); }
                    w.Write("</hyperlinks>");
                }
                w.Write("<printOptions horizontalCentered=\"1\"/><pageMargins left=\"0.4\" right=\"0.4\" top=\"0.55\" bottom=\"0.55\" header=\"0.25\" footer=\"0.25\"/>");
                w.Write("<pageSetup paperSize=\"9\"" + (s.FitOnePage || s.FitWidth ? "" : " scale=\"" + s.Scale + "\"") + (s.FitOnePage ? " fitToWidth=\"1\" fitToHeight=\"1\"" : (s.FitWidth ? " fitToWidth=\"1\" fitToHeight=\"0\"" : ""))
                    + (s.ColumnBreaks.Count > 0 ? " pageOrder=\"overThenDown\"" : "") + " orientation=\"" + (s.Landscape ? "landscape" : "portrait") + "\"/>");
                // サイズ（&8）の直後に数字で始まる文字列を置くと「&801」のように読まれるため、サイズを先、フォント名を後に書く
                string f = "&amp;8&amp;\"" + TextMeasure.FontName + ",標準\"";
                w.Write("<headerFooter><oddHeader>&amp;L" + f + Escape(Title).Replace("&amp;", "&amp;&amp;") + "&amp;R" + f + Escape(s.Name) + "</oddHeader><oddFooter>&amp;L" + f + Escape(s.FooterNote ?? "") + "&amp;R" + f + "&amp;P / &amp;N</oddFooter></headerFooter>");
                if (s.ColumnBreaks.Count > 0)
                {
                    w.Write("<colBreaks count=\"" + s.ColumnBreaks.Count + "\" manualBreakCount=\"" + s.ColumnBreaks.Count + "\">");
                    foreach (int c in s.ColumnBreaks) { w.Write("<brk id=\"" + c + "\" max=\"1048575\" man=\"1\"/>"); }
                    w.Write("</colBreaks>");
                }
                w.Write("</worksheet>");
            }
        }
    }
}
