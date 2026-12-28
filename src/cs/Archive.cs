using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace JspAudit
{
    /// <summary>展開量の上限。圧縮爆弾でディスクを使い切らないために置く。</summary>
    public sealed class ArchiveLimits
    {
        public int MaxEntries = 200000;
        public long MaxTotalBytes = 4L * 1024 * 1024 * 1024;
        public long MaxEntryBytes = 1024L * 1024 * 1024;
        /// <summary>この大きさを超えるエントリだけ圧縮率を見る。</summary>
        public long RatioCheckBytes = 50L * 1024 * 1024;
        public int MaxRatio = 1000;
    }

    /// <summary>ZIP（WAR / JAR）のエントリ 1 個。</summary>
    public sealed class ArchiveEntry
    {
        public int Index;
        /// <summary>アーカイブ内の完全パス。大小文字も区切りも記録どおり。</summary>
        public string Path;
        public bool IsDirectory;
        /// <summary>中央ディレクトリに記録された非圧縮サイズ（ZipArchiveEntry.Length と同じ値）。</summary>
        public long Length;
        public long CompressedLength;
        /// <summary>実際に展開して数えた長さ。未確認なら -1。</summary>
        public long ActualLength = -1;
        public string Sha256;
        public DateTime Time;
        public bool Encrypted;
        public int Method;
        /// <summary>名前に UTF-8 フラグが付いているか（または ASCII だけか）。</summary>
        public bool NameIsCertain = true;
        /// <summary>この名前では展開・翻訳に使えない理由。使えるときは null。</summary>
        public string Rejected;
        /// <summary>使えるが、注意が必要な点。</summary>
        public List<string> Notes = new List<string>();
        /// <summary>展開先の実ファイル。展開していなければ null。</summary>
        public string Physical;
    }

    /// <summary>
    /// ZIP を読取り専用で開き、名前・重複・危険なパス・大きさを自前で検査する。
    /// 中身の取り出しは .NET の ZipArchive に任せ、同じ並び順の中央ディレクトリと突き合わせる。
    /// </summary>
    public sealed class Archive : IDisposable
    {
        public readonly string FilePath;
        public readonly List<ArchiveEntry> Entries = new List<ArchiveEntry>();
        public readonly List<string> Problems = new List<string>();
        private readonly FileStream stream;
        private readonly ZipArchive zip;
        private readonly ArchiveLimits limits;

        private static readonly HashSet<string> Reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        public Archive(string path, ArchiveLimits limits)
        {
            FilePath = path;
            this.limits = limits;
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536);
            try
            {
                ReadCentralDirectory();
                stream.Position = 0;
                zip = new ZipArchive(stream, ZipArchiveMode.Read, true);
                if (zip.Entries.Count != Entries.Count)
                {
                    throw new InvalidDataException("中央ディレクトリの件数が一致しない（" + Entries.Count + " / " + zip.Entries.Count + "）");
                }
                for (int i = 0; i < Entries.Count; i++)
                {
                    if (zip.Entries[i].Length != Entries[i].Length)
                    {
                        throw new InvalidDataException("エントリ長の読取り結果が一致しない: " + Entries[i].Path);
                    }
                }
            }
            catch
            {
                stream.Dispose();
                throw;
            }
            Inspect();
        }

        public void Dispose()
        {
            if (zip != null) { zip.Dispose(); }
            stream.Dispose();
        }

        // ---- 中央ディレクトリ ----

        private byte[] ReadAt(long offset, int count)
        {
            byte[] b = new byte[count];
            stream.Position = offset;
            int done = 0;
            while (done < count)
            {
                int n = stream.Read(b, done, count - done);
                if (n <= 0) { throw new InvalidDataException("ZIP が途中で終わっている"); }
                done += n;
            }
            return b;
        }

        private static int U2(byte[] b, int o) { return b[o] | (b[o + 1] << 8); }
        private static long U4(byte[] b, int o) { return (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24)); }
        private static long U8(byte[] b, int o) { return U4(b, o) | (U4(b, o + 4) << 32); }

        private void ReadCentralDirectory()
        {
            long size = stream.Length;
            if (size < 22) { throw new InvalidDataException("ZIP として短すぎる（" + size + " bytes）"); }
            int tail = (int)Math.Min(size, 65557);
            byte[] end = ReadAt(size - tail, tail);
            int at = -1;
            for (int i = tail - 22; i >= 0; i--)
            {
                if (U4(end, i) == 0x06054b50L && i + 22 + U2(end, i + 20) <= tail) { at = i; break; }
            }
            if (at < 0) { throw new InvalidDataException("ZIP の終端レコードが見つからない（WAR が壊れているか、ZIP 形式ではない）"); }
            long count = U2(end, at + 10);
            long cdSize = U4(end, at + 12);
            long cdOffset = U4(end, at + 16);
            long eocd = size - tail + at;
            if (count == 0xFFFF || cdSize == 0xFFFFFFFFL || cdOffset == 0xFFFFFFFFL)
            {
                if (eocd >= 20)
                {
                    byte[] loc = ReadAt(eocd - 20, 20);
                    if (U4(loc, 0) == 0x07064b50L)
                    {
                        byte[] z64 = ReadAt(U8(loc, 8), 56);
                        if (U4(z64, 0) != 0x06064b50L) { throw new InvalidDataException("ZIP64 の終端レコードが不正"); }
                        count = U8(z64, 32);
                        cdSize = U8(z64, 40);
                        cdOffset = U8(z64, 48);
                    }
                }
            }
            if (count > limits.MaxEntries) { throw new InvalidDataException("エントリ数が上限を超えている（" + count + " 件）"); }
            if (cdSize > int.MaxValue || cdOffset < 0 || cdOffset + cdSize > size)
            {
                throw new InvalidDataException("中央ディレクトリの位置が不正");
            }
            byte[] cd = ReadAt(cdOffset, (int)cdSize);
            int p = 0;
            for (long i = 0; i < count; i++)
            {
                if (p + 46 > cd.Length || U4(cd, p) != 0x02014b50L) { throw new InvalidDataException("中央ディレクトリが壊れている（" + i + " 件目）"); }
                int flags = U2(cd, p + 8);
                int nameLen = U2(cd, p + 28);
                int extraLen = U2(cd, p + 30);
                int commentLen = U2(cd, p + 32);
                if (p + 46 + nameLen + extraLen + commentLen > cd.Length) { throw new InvalidDataException("中央ディレクトリが壊れている（" + i + " 件目）"); }
                ArchiveEntry e = new ArchiveEntry();
                e.Index = (int)i;
                e.Method = U2(cd, p + 10);
                e.Encrypted = (flags & 1) != 0;
                e.Time = DosTime(U2(cd, p + 12), U2(cd, p + 14));
                e.CompressedLength = U4(cd, p + 20);
                e.Length = U4(cd, p + 24);
                Zip64Extra(cd, p + 46 + nameLen, extraLen, e);
                e.Path = DecodeName(cd, p + 46, nameLen, (flags & 0x800) != 0, e);
                e.IsDirectory = e.Path.EndsWith("/", StringComparison.Ordinal);
                Entries.Add(e);
                p += 46 + nameLen + extraLen + commentLen;
            }
        }

        private static void Zip64Extra(byte[] b, int o, int len, ArchiveEntry e)
        {
            int end = o + len;
            while (o + 4 <= end)
            {
                int id = U2(b, o);
                int n = U2(b, o + 2);
                int d = o + 4;
                if (d + n > end) { return; }
                if (id == 1)
                {
                    if (e.Length == 0xFFFFFFFFL && d + 8 <= o + 4 + n) { e.Length = U8(b, d); d += 8; }
                    if (e.CompressedLength == 0xFFFFFFFFL && d + 8 <= o + 4 + n) { e.CompressedLength = U8(b, d); }
                    return;
                }
                o += 4 + n;
            }
        }

        private static DateTime DosTime(int time, int date)
        {
            try
            {
                return new DateTime(1980 + (date >> 9), Math.Max(1, (date >> 5) & 15), Math.Max(1, date & 31),
                    Math.Min(23, time >> 11), Math.Min(59, (time >> 5) & 63), Math.Min(59, (time & 31) * 2), DateTimeKind.Local);
            }
            catch (ArgumentOutOfRangeException) { return new DateTime(1980, 1, 1, 0, 0, 0, DateTimeKind.Local); }
        }

        /// <summary>UTF-8 フラグが無い非 ASCII 名は文字コードが決まらない。UTF-8 として妥当ならそれを、違えば CP932 を仮に使う。</summary>
        private static string DecodeName(byte[] b, int o, int len, bool utf8Flag, ArchiveEntry e)
        {
            bool ascii = true;
            for (int i = 0; i < len; i++) { if (b[o + i] >= 0x80) { ascii = false; break; } }
            if (ascii) { return Encoding.ASCII.GetString(b, o, len); }
            string s;
            try { s = new UTF8Encoding(false, true).GetString(b, o, len); }
            catch (DecoderFallbackException) { s = null; }
            if (utf8Flag && s != null) { return s; }
            e.NameIsCertain = false;
            if (s != null)
            {
                e.Notes.Add("名前に UTF-8 フラグがない（UTF-8 として解釈）");
                return s;
            }
            e.Notes.Add("名前が UTF-8 ではない（CP932 と仮定。EAP では WAR を開けない可能性が高い）");
            return Encoding.GetEncoding(932).GetString(b, o, len);
        }

        // ---- 検査 ----

        private void Inspect()
        {
            Dictionary<string, ArchiveEntry> exact = new Dictionary<string, ArchiveEntry>(StringComparer.Ordinal);
            Dictionary<string, ArchiveEntry> folded = new Dictionary<string, ArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            foreach (ArchiveEntry e in Entries)
            {
                e.Rejected = CheckPath(e.Path);
                if (e.Rejected == null && e.Encrypted) { e.Rejected = "暗号化されている"; }
                if (e.Rejected == null && e.Method != 0 && e.Method != 8) { e.Rejected = "未対応の圧縮方式（" + e.Method + "）"; }
                if (e.IsDirectory) { continue; }
                total += e.Length;
                if (e.Rejected == null && e.Length > limits.MaxEntryBytes) { e.Rejected = "1 エントリの大きさが上限を超えている（" + e.Length + " bytes）"; }
                if (e.Rejected == null && e.Length > limits.RatioCheckBytes && e.CompressedLength > 0 && e.Length / e.CompressedLength > limits.MaxRatio)
                {
                    e.Rejected = "圧縮率が異常に高い（" + e.CompressedLength + " → " + e.Length + " bytes）";
                }
                ArchiveEntry other;
                if (exact.TryGetValue(e.Path, out other))
                {
                    e.Rejected = "同じパスのエントリが重複している（" + other.Index + " 番目と " + e.Index + " 番目。先のものを採用）";
                    other.Notes.Add("同じパスのエントリが重複している");
                }
                else
                {
                    exact[e.Path] = e;
                    if (folded.TryGetValue(e.Path, out other))
                    {
                        string note = "大小文字だけが違うエントリがある（Windows では同名になる）: ";
                        e.Notes.Add(note + other.Path);
                        other.Notes.Add(note + e.Path);
                    }
                    else { folded[e.Path] = e; }
                }
                WindowsNotes(e);
                if (e.Rejected != null) { Problems.Add(e.Path + " : " + e.Rejected); }
            }
            if (total > limits.MaxTotalBytes)
            {
                throw new InvalidDataException("展開後の合計が上限を超えている（" + total + " bytes）");
            }
        }

        /// <summary>展開先の外を指すパスや絶対パスを拒否する。</summary>
        public static string CheckPath(string path)
        {
            if (path.Length == 0) { return "名前が空"; }
            if (path.IndexOf('\0') >= 0) { return "名前に NUL 文字を含む"; }
            if (path[0] == '/' || path[0] == '\\') { return "絶対パス"; }
            if (path.Length >= 2 && path[1] == ':' && char.IsLetter(path[0])) { return "ドライブ指定付きの絶対パス"; }
            foreach (string part in path.Split('/', '\\'))
            {
                if (part == "..") { return "展開先の外を指すパス（..）"; }
            }
            if (path.IndexOf('\\') >= 0) { return "区切りに逆斜線を使っている（ZIP の仕様外）"; }
            return null;
        }

        private static void WindowsNotes(ArchiveEntry e)
        {
            foreach (string part in e.Path.Split('/'))
            {
                if (part.Length == 0) { continue; }
                string stem = part.IndexOf('.') >= 0 ? part.Substring(0, part.IndexOf('.')) : part;
                if (Reserved.Contains(stem)) { e.Notes.Add("Windows の予約名を含む: " + part); }
                if (part.EndsWith(".", StringComparison.Ordinal) || part.EndsWith(" ", StringComparison.Ordinal)) { e.Notes.Add("末尾が「.」か空白: " + part); }
                if (part.IndexOfAny(new char[] { '<', '>', ':', '"', '|', '?', '*' }) >= 0) { e.Notes.Add("Windows のファイル名に使えない文字を含む: " + part); }
            }
            if (e.Path.Length > 200) { e.Notes.Add("パスが長い（" + e.Path.Length + " 文字）"); }
        }

        // ---- 中身 ----

        /// <summary>1 エントリを読む。記録された長さと実際の長さを照合し、SHA-256 も求める。</summary>
        public byte[] ReadAll(ArchiveEntry e)
        {
            if (e.Length > int.MaxValue) { throw new InvalidDataException("メモリに読み込めない大きさ: " + e.Path); }
            using (MemoryStream m = new MemoryStream((int)Math.Min(e.Length, 1 << 24)))
            {
                CopyTo(e, m, CancellationToken.None);
                return m.ToArray();
            }
        }

        public void CopyTo(ArchiveEntry e, Stream target, CancellationToken cancel)
        {
            using (Stream s = zip.Entries[e.Index].Open())
            using (SHA256 sha = SHA256.Create())
            {
                byte[] buf = new byte[65536];
                long total = 0;
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    total += n;
                    if (total > e.Length) { break; }
                    sha.TransformBlock(buf, 0, n, null, 0);
                    target.Write(buf, 0, n);
                }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                e.ActualLength = total;
                e.Sha256 = Hex(sha.Hash);
                if (total != e.Length)
                {
                    throw new InvalidDataException(string.Format(CultureInfo.InvariantCulture,
                        "記録された長さと実際の長さが違う: {0}（記録 {1} / 実際 {2}{3}）", e.Path, e.Length, total, total > e.Length ? " 以上" : ""));
                }
            }
        }

        /// <summary>安全な名前の実ファイルへ書き出し、元のエントリの時刻を付ける。</summary>
        public void Extract(ArchiveEntry e, string file, CancellationToken cancel)
        {
            using (FileStream f = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536))
            {
                CopyTo(e, f, cancel);
            }
            // JSP の依存情報に更新時刻が埋め込まれるため、EAP と同じくエントリの時刻に合わせる
            File.SetLastWriteTime(file, e.Time);
            e.Physical = file;
        }

        public static string Hex(byte[] b)
        {
            StringBuilder s = new StringBuilder(b.Length * 2);
            foreach (byte x in b) { s.Append(x.ToString("x2", CultureInfo.InvariantCulture)); }
            return s.ToString();
        }

        public static string FileSha256(string path)
        {
            using (FileStream f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20))
            using (SHA256 sha = SHA256.Create())
            {
                return Hex(sha.ComputeHash(f));
            }
        }

        public static string BytesSha256(byte[] b)
        {
            using (SHA256 sha = SHA256.Create()) { return Hex(sha.ComputeHash(b)); }
        }
    }
}
