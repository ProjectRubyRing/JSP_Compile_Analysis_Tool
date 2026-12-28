using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace JspAudit
{
    /// <summary>
    /// このツールが起動したプロセスだけをまとめる Job Object。
    /// 中止時に子孫ごと終了でき、親の PowerShell が異常終了しても JVM が残らない。
    /// </summary>
    public sealed class ProcessJob : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct BasicLimit
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IoCounters
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ExtendedLimit
        {
            public BasicLimit Basic;
            public IoCounters Io;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref ExtendedLimit info, int length);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateJobObject(IntPtr job, uint exitCode);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        private const int ExtendedLimitInformation = 9;
        private const uint KillOnJobClose = 0x2000;
        private IntPtr handle;

        public ProcessJob()
        {
            handle = CreateJobObject(IntPtr.Zero, null);
            if (handle == IntPtr.Zero) { throw new Win32Exception(); }
            ExtendedLimit l = new ExtendedLimit();
            l.Basic.LimitFlags = KillOnJobClose;
            if (!SetInformationJobObject(handle, ExtendedLimitInformation, ref l, Marshal.SizeOf(typeof(ExtendedLimit)))) { throw new Win32Exception(); }
        }

        public bool Add(Process p) { return AssignProcessToJobObject(handle, p.Handle); }

        public void Kill() { if (handle != IntPtr.Zero) { TerminateJobObject(handle, 1); } }

        public void Dispose()
        {
            if (handle != IntPtr.Zero) { CloseHandle(handle); handle = IntPtr.Zero; }
        }
    }

    /// <summary>ヘルパー JVM を 1 回起動する。標準出力（イベント）と標準エラー（ログ）を並行して回収する。</summary>
    public sealed class JvmProcess
    {
        /// <summary>JVM の挙動を外から変える環境変数。親の値を引き継がない。</summary>
        public static readonly string[] ClearedVariables =
        {
            "CLASSPATH", "JAVA_TOOL_OPTIONS", "_JAVA_OPTIONS", "JDK_JAVA_OPTIONS", "JAVA_OPTS", "JAVA_MODULEPATH", "JBOSS_HOME", "JBOSS_MODULEPATH"
        };

        public string JavaExe;
        public string WorkDir;
        public string BootJar;
        public string JobFile;
        /// <summary>
        /// 短時間で終わる見込みのとき true。JIT を軽い方（C1）だけにして、起動直後の CPU 消費を抑える。翻訳・コンパイルの結果は変わらない。
        /// 実測: 42 ページで CPU 20 秒 → 8 秒、経過 4.0 秒 → 3.4 秒。600 ページでは逆に経過が 1 割延びるので使わない。
        /// </summary>
        public bool ShortLived;
        public int HeapMb = 1024;
        public string LogPath;
        public Action<Dictionary<string, object>> OnEvent;
        /// <summary>定期的に呼ばれ、true を返すと JVM を終了させる。</summary>
        public Func<bool> ShouldStop;

        public int ExitCode;
        public bool Stopped;
        public string Command;
        private readonly object gate = new object();

        /// <summary>設定されていて、かつ起動時に取り除いた変数の名前（値は記録しない）。</summary>
        public static List<string> ClearedNow()
        {
            List<string> r = new List<string>();
            foreach (string v in ClearedVariables) { if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(v))) { r.Add(v); } }
            return r;
        }

        public static ProcessStartInfo StartInfo(string java, string workDir, string arguments)
        {
            ProcessStartInfo i = new ProcessStartInfo(java, arguments);
            i.WorkingDirectory = workDir;
            i.UseShellExecute = false;
            i.CreateNoWindow = true;
            i.RedirectStandardOutput = true;
            i.RedirectStandardError = true;
            i.RedirectStandardInput = true;
            i.StandardOutputEncoding = Encoding.ASCII;
            i.StandardErrorEncoding = new UTF8Encoding(false);
            foreach (string v in ClearedVariables) { i.EnvironmentVariables.Remove(v); }
            string tmp = Path.Combine(workDir, "tmp");
            Directory.CreateDirectory(tmp);
            i.EnvironmentVariables["TMP"] = tmp;
            i.EnvironmentVariables["TEMP"] = tmp;
            return i;
        }

        public void Run()
        {
            // 起動用 JAR は作業フォルダーへ写し、コマンドラインを ASCII の相対パスだけにする
            string boot = Path.Combine(WorkDir, "jspaudit-boot.jar");
            File.Copy(BootJar, boot, true);
            string args = "-Xmx" + HeapMb + "m" + (ShortLived ? " -XX:TieredStopAtLevel=1" : "") + " -XX:-UsePerfData -Djava.awt.headless=true -Dfile.encoding=UTF-8 -Dstderr.encoding=UTF-8 -Dsun.stderr.encoding=UTF-8"
                + " -cp jspaudit-boot.jar jspaudit.boot.Main " + Path.GetFileName(JobFile);
            Command = "\"" + JavaExe + "\" " + args;
            using (StreamWriter log = new StreamWriter(new FileStream(LogPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(false)))
            using (ProcessJob job = new ProcessJob())
            using (Process p = new Process())
            {
                log.AutoFlush = true;
                log.WriteLine("==== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + Command);
                p.StartInfo = StartInfo(JavaExe, WorkDir, args);
                p.Start();
                job.Add(p);
                p.StandardInput.Close();
                Exception failure = null;
                Thread outReader = new Thread(delegate()
                {
                    try
                    {
                        string line;
                        while ((line = p.StandardOutput.ReadLine()) != null) { Handle(line, log); }
                    }
                    catch (Exception e) { failure = e; job.Kill(); }
                });
                Thread errReader = new Thread(delegate()
                {
                    string line;
                    try { while ((line = p.StandardError.ReadLine()) != null) { lock (gate) { log.WriteLine(line); } } }
                    catch (IOException) { }
                    catch (ObjectDisposedException) { }
                });
                outReader.IsBackground = true;
                errReader.IsBackground = true;
                outReader.Start();
                errReader.Start();
                while (!p.WaitForExit(200))
                {
                    if (ShouldStop != null && ShouldStop())
                    {
                        Stopped = true;
                        job.Kill();
                        p.WaitForExit(10000);
                        break;
                    }
                }
                p.WaitForExit();
                outReader.Join(15000);
                errReader.Join(5000);
                ExitCode = p.ExitCode;
                lock (gate) { log.WriteLine("==== 終了コード " + ExitCode + (Stopped ? "（ツールが終了させた）" : "")); }
                if (failure != null) { throw new InvalidOperationException("ヘルパーの出力を処理できない: " + failure.Message, failure); }
            }
        }

        private void Handle(string line, StreamWriter log)
        {
            if (line.Length == 0) { return; }
            if (line[0] != '{')
            {
                lock (gate) { log.WriteLine("[stdout] " + line); }
                return;
            }
            Dictionary<string, object> e = Json.Obj(Json.Parse(line));
            if (Json.Str(e, "ev") == "log") { lock (gate) { log.WriteLine("[" + Json.Str(e, "level") + "] " + Json.Str(e, "msg")); } }
            OnEvent(e);
        }

        /// <summary>job ファイルの値。区切りに使う文字だけを逆斜線で表す。</summary>
        public static string Escape(string s)
        {
            return s.Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\r", "\\r").Replace("\n", "\\n");
        }
    }

    /// <summary>JDK / JRE 1 個。</summary>
    public sealed class JavaInfo
    {
        public string Home;
        public string Exe;
        public string Version;
        public string Runtime;
        public string Vendor;
        public int Major;
        public string Source;
        public string Error;

        public bool Usable { get { return Error == null && Major >= 17; } }

        public string Describe()
        {
            if (Error != null) { return Home + "（" + Error + "）"; }
            return "Java " + Version + "（" + Vendor + "、" + Runtime + "） " + Home;
        }

        /// <summary>java.exe を実際に起動して版とベンダーを確かめる。</summary>
        public static JavaInfo Probe(string path, string source)
        {
            JavaInfo j = new JavaInfo();
            j.Source = source;
            string p = (path ?? "").Trim().Trim('"');
            if (p.EndsWith("java.exe", StringComparison.OrdinalIgnoreCase) && File.Exists(p)) { p = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(p))); }
            j.Home = p.TrimEnd('\\');
            j.Exe = p.Length == 0 ? "" : Path.Combine(j.Home, "bin", "java.exe");
            if (p.Length == 0) { j.Error = "未指定"; return j; }
            if (!File.Exists(j.Exe)) { j.Error = "bin\\java.exe がない"; return j; }
            string dir = Path.Combine(Path.GetTempPath(), "jspaudit-java-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                using (Process x = new Process())
                {
                    x.StartInfo = JvmProcess.StartInfo(j.Exe, dir, "-XshowSettings:properties -version");
                    StringBuilder b = new StringBuilder();
                    x.ErrorDataReceived += delegate(object s, DataReceivedEventArgs a) { if (a.Data != null) { lock (b) { b.AppendLine(a.Data); } } };
                    x.OutputDataReceived += delegate(object s, DataReceivedEventArgs a) { };
                    x.Start();
                    x.StandardInput.Close();
                    x.BeginErrorReadLine();
                    x.BeginOutputReadLine();
                    if (!x.WaitForExit(30000)) { x.Kill(); j.Error = "java -version が 30 秒以内に終わらない"; return j; }
                    x.WaitForExit();
                    foreach (string raw in b.ToString().Split('\n'))
                    {
                        string l = raw.Trim();
                        int eq = l.IndexOf(" = ", StringComparison.Ordinal);
                        if (eq < 0) { continue; }
                        string v = l.Substring(eq + 3).Trim();
                        switch (l.Substring(0, eq))
                        {
                            case "java.version": j.Version = v; break;
                            case "java.runtime.version": j.Runtime = v; break;
                            case "java.vendor": j.Vendor = v; break;
                            case "java.specification.version": int.TryParse(v, out j.Major); break;
                            default: break;
                        }
                    }
                    if (j.Version == null) { j.Error = "版を取得できない（終了コード " + x.ExitCode + "）"; }
                    else if (j.Major < 17) { j.Error = "Java " + j.Version + " は対象外（17 以上が必要。推奨は 21）"; }
                }
            }
            catch (Win32Exception e) { j.Error = "起動できない: " + e.Message; }
            finally
            {
                try { Directory.Delete(dir, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return j;
        }
    }
}
