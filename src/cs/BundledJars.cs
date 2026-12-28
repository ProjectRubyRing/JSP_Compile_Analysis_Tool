using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace JspAudit
{
    /// <summary>
    /// 同梱の JAR を使える形に戻す。JAR は Base64 のテキスト（engine の *.jar.b64）で収めてある。
    /// JVM と JBoss Modules はファイルの JAR しか読めないため、作業フォルダーへ復元し、SHA-256 を照合してから使う。
    /// </summary>
    public sealed class BundledJars
    {
        /// <summary>復元した場所。中の並びは engine フォルダーと同じ。</summary>
        public readonly string Dir;
        /// <summary>JAR の数。</summary>
        public readonly int Count;

        private BundledJars(string dir, int count) { Dir = dir; Count = count; }

        /// <summary>すでに復元してあり、中身も正しいファイルはそのまま使う。無いものと壊れているものだけを作る。</summary>
        public static BundledJars Restore(string toolRoot, string workRoot)
        {
            string engine = Path.Combine(toolRoot, "engine");
            // engine からの相対パス → SHA-256
            SortedDictionary<string, string> files = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (string l in File.ReadAllLines(Path.Combine(engine, "jars.sha256"), Encoding.UTF8))
            {
                if (l.Length > 66) { files[l.Substring(66)] = l.Substring(0, 64); }
            }
            int count = files.Count;
            if (count == 0) { throw new InvalidDataException("一覧に JAR が 1 つもない: " + Path.Combine(engine, "jars.sha256")); }
            // JBoss Modules は、module.xml と同じフォルダーから JAR を探す
            foreach (string f in Directory.GetFiles(engine, "module.xml", SearchOption.AllDirectories))
            {
                files[f.Substring(engine.Length + 1).Replace('\\', '/')] = Archive.FileSha256(f);
            }

            // 中身から名前を決める。版の違うツールを同時に使っても、互いのファイルを書き換えない
            StringBuilder key = new StringBuilder();
            foreach (KeyValuePair<string, string> f in files) { key.Append(f.Value).Append("  ").Append(f.Key).Append('\n'); }
            string dir = Path.Combine(workRoot, "engine", Archive.BytesSha256(Encoding.UTF8.GetBytes(key.ToString())).Substring(0, 16));

            foreach (KeyValuePair<string, string> f in files)
            {
                string relative = f.Key.Replace('/', '\\');
                string target = Path.Combine(dir, relative);
                if (Same(target, f.Value)) { continue; }
                string source = Path.Combine(engine, relative);
                byte[] bytes;
                if (relative.EndsWith(".jar", StringComparison.Ordinal)) { source += ".b64"; bytes = Decode(source); }
                else { bytes = File.ReadAllBytes(source); }
                if (Archive.BytesSha256(bytes) != f.Value) { throw new InvalidDataException("SHA-256 が engine\\jars.sha256 と一致しない（ファイルが壊れているか、別の版が混ざっている）: " + source); }
                Put(bytes, target, f.Value);
            }
            return new BundledJars(dir, count);
        }

        private static byte[] Decode(string file)
        {
            try { return Convert.FromBase64String(File.ReadAllText(file, Encoding.ASCII)); }
            catch (FormatException) { throw new InvalidDataException("Base64 として読めない（ファイルが壊れている）: " + file); }
        }

        private static bool Same(string file, string sha)
        {
            try { return File.Exists(file) && Archive.FileSha256(file) == sha; }
            catch (IOException) { return false; }
        }

        /// <summary>同時に動く別の実行に書きかけのファイルを見せないよう、別の名前で書き終えてから置く。</summary>
        private static void Put(byte[] bytes, string target, string sha)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            string part = target + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".part";
            try
            {
                File.WriteAllBytes(part, bytes);
                for (int i = 0; ; i++)
                {
                    try
                    {
                        if (File.Exists(target)) { File.Replace(part, target, null); }
                        else { File.Move(part, target); }
                        return;
                    }
                    catch (IOException e)
                    {
                        // 別の実行が先に置いたときは、それを使う。ウイルス対策ソフトの検査などで一時的に触れないときは、少し待つ
                        if (Same(target, sha)) { return; }
                        if (i == 5) { throw new IOException(target + " を置けない: " + e.Message); }
                        Thread.Sleep(200);
                    }
                }
            }
            finally { File.Delete(part); }
        }
    }
}
