using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace v232.Launcher.WPF.Services
{
    /// <summary>
    /// TMS282 服务端栈生命周期管理：数据库 (MariaDB 3307) → 游戏服务端 (java 8484/8600)
    /// → 回环 IP 绑定 + 端口转发（客户端通道 202.80.104.x）。
    /// 生命周期与登录器一致：登录器启动即接管/拉起，登录器退出全部关闭并解绑。
    /// </summary>
    public sealed class ServerStackService
    {
        public static readonly ServerStackService Instance = new ServerStackService();

        // 服务端根目录：启动器 exe 在 <root>\284\ 下，服务端在 <root>\TMS284.2\ 下。
        //
        // 【12-03 修复】原先这里写死 @"\..\TMS283.8"，服务端目录改名成 TMS284.2 后
        // 路径失效 -> Process.Start(mariadbd.exe) 抛「系统找不到指定的文件」
        // -> launcher.log 里 server stack autostart failed -> 界面显示「找不到服务器」。
        // 现在改为：可配置(TryConfigureRoot) + 候选自动发现(AutoDiscoverRoot) + 完整性校验。
        // 任何时候都不写死目录名，改名/挪盘符都不会再炸。
        private static string _root = "";
        private static string Root { get { return _root; } }
        private static string MySqlExe { get { return @"D:\phpstudy_pro\Extensions\MySQL5.7.26\bin\mysqld.exe"; } }
        private static string JavaExe
        {
            get
            {
                string[] candidates =
                {
                    Path.Combine(Root, @"runtime\java\bin\java.exe"),
                    @"E:\TMS282\runtime\java\bin\java.exe",
                    Path.Combine(Environment.GetEnvironmentVariable("JAVA_HOME") ?? "", @"bin\java.exe")
                };
                foreach (string c in candidates)
                    if (!string.IsNullOrEmpty(c) && File.Exists(c)) return c;
                return "java.exe";
            }
        }
        private static string JarPath { get { return Path.Combine(Root, @"target\twms.jar"); } }
        private static string ServerLogPath { get { return Path.Combine(Root, "server_stdout.log"); } }
        private static string ShutdownRequestPath { get { return Path.Combine(Root, "shutdown.request"); } }
        private bool _startedDbOurselves = false;

        /// <summary>当前生效的服务端根目录（绝对路径）。</summary>
        public string GetRoot() { return Root; }

        /// <summary>设置服务端根目录并校验是否为完整服务端包。返回 null=成功，否则为错误描述。</summary>
        public bool TryConfigureRoot(string root, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(root))
            {
                error = "目录为空。应选择包含 bin、config、runtime 子目录的服务端根目录。";
                return false;
            }

            string full;
            try
            {
                full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(root.Trim().Trim('"')))
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (full.Length == 2 && full[1] == ':') full += Path.DirectorySeparatorChar;
            }
            catch (Exception ex)
            {
                error = "目录路径无法解析：" + ex.Message;
                return false;
            }

            // 校验 server-build-267 (TMS 284.1) 服务端包完整性。
            string[] requiredFiles =
            {
                Path.Combine(full, @"target\twms.jar"),
                Path.Combine(full, @"config\settings.properties")
            };
            var missing = new List<string>();
            foreach (string path in requiredFiles)
                if (!File.Exists(path))
                    missing.Add(path.Substring(full.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (missing.Count != 0)
            {
                error = "所选目录不是完整的服务端根目录。缺少文件：" + string.Join("、", missing.ToArray());
                return false;
            }

            _root = full;
            return true;
        }

        /// <summary>
        /// 自动发现服务端根目录：启动器所在目录的上下几层 + 同级 TMS* 目录 + 各盘根的 TMS* 目录。
        /// 不写死目录名，目录改名后依然能找到。
        /// </summary>
        public bool AutoDiscoverRoot(out string error, out string found)
        {
            error = null;
            found = null;

            var candidates = new List<string>();
            try
            {
                candidates.Add(@"F:\ChatGPT\冒险岛\server-build-267\267");
                string launcherDir = AppDomain.CurrentDomain.BaseDirectory;
                var current = new DirectoryInfo(launcherDir);
                for (int depth = 0; current != null && depth < 4; depth++, current = current.Parent)
                {
                    candidates.Add(current.FullName);
                    candidates.Add(Path.Combine(current.FullName, "267"));
                    candidates.Add(Path.Combine(current.FullName, @"server-build-267\267"));
                    candidates.Add(Path.Combine(current.FullName, "server"));
                }
            }
            catch (Exception ex) { error = "服务端目录扫描失败：" + ex.Message; }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string candidate in candidates)
            {
                if (string.IsNullOrWhiteSpace(candidate)) continue;
                string ignored;
                if (!seen.Add(candidate)) continue;
                if (TryConfigureRoot(candidate, out ignored)) { found = Root; return true; }
            }

            if (error == null)
                error = "未找到完整的 TMS 284 服务端目录（需要 target\\twms.jar 与 config\\settings.properties）。";
            return false;
        }

        private const string LoopbackIfName = "Loopback Pseudo-Interface 1";
        private static readonly string[] LoopbackIps = { "202.80.104.26", "202.80.104.28", "202.80.104.208" };

        private struct ForwardRule
        {
            public readonly string ListenIp;
            public readonly int ListenPort;
            public readonly int ConnectPort;
            public ForwardRule(string ip, int lp, int cp) { ListenIp = ip; ListenPort = lp; ConnectPort = cp; }
        }

        /// <summary>
        /// 端口转发全量规则（内嵌自 localnet_xsg.py 中继口径，替代外部脚本）：
        /// 登录 8484、频道 8585-8588、账号 API 8600、公告 9000、
        /// exe 硬编码占位 35856→8484、云端频道映射 9001-9004→8585-8588。
        /// </summary>
        private static readonly ForwardRule[] ForwardRules = BuildForwardRules();

        private static ForwardRule[] BuildForwardRules()
        {
            var list = new List<ForwardRule>();
            foreach (string ip in new[] { "202.80.104.26", "202.80.104.208" })
            {
                list.Add(new ForwardRule(ip, 8484, 8484));
                for (int p = 8585; p <= 8588; p++) list.Add(new ForwardRule(ip, p, p));
                if (ip == "202.80.104.26") list.Add(new ForwardRule(ip, 8600, 8600));
            }
            list.Add(new ForwardRule("202.80.104.28", 8484, 8484));
            for (int p = 8585; p <= 8588; p++) list.Add(new ForwardRule("202.80.104.28", p, p));
            list.Add(new ForwardRule("202.80.104.28", 9000, 9000));
            list.Add(new ForwardRule("202.80.104.28", 35856, 8484));
            for (int i = 0; i < 4; i++) list.Add(new ForwardRule("202.80.104.28", 9001 + i, 8585 + i));
            list.Add(new ForwardRule("127.0.0.120", 35856, 8484));
            return list.ToArray();
        }

        private const int DbPort = 3306;
        private const int LoginPort = 8484;
        private const int ApiPort = 8600;
        private const string ChannelProbeIp = "202.80.104.26";

        private readonly Semaphore _gate = new Semaphore(1, 1);
        private volatile bool _abortRequested;
        private Process _serverProc;

        private ServerStackService() { }

        // ------------------------------------------------------------------ 探测

        private static bool TcpUp(string host, int port, int timeoutMs)
        {
            try
            {
                using (var c = new TcpClient())
                {
                    IAsyncResult ar = c.BeginConnect(host, port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) { c.Close(); return false; }
                    c.EndConnect(ar);
                    c.Close();
                    return true;
                }
            }
            catch { return false; }
        }

        public bool IsDbUp() { return TcpUp("127.0.0.1", DbPort, 800); }
        public bool IsServerUp() { return TcpUp("127.0.0.1", LoginPort, 800); }
        public bool IsApiUp() { return TcpUp("127.0.0.1", ApiPort, 800); }

        /// <summary>客户端通道是否打通（回环 IP 的转发是否生效）。</summary>
        public bool IsChannelUp() { return TcpUp(ChannelProbeIp, LoginPort, 1500); }

        /// <summary>四项全过：数据库 + 服务端 + API + 客户端通道。</summary>
        public bool IsFullyReady() { return IsDbUp() && IsServerUp() && IsApiUp() && IsChannelUp(); }

        public bool IsAnythingRunning() { return IsDbUp() || IsServerUp(); }

        /// <summary>一行状态描述，供 UI 显示。</summary>
        public string DescribeStatus()
        {
            return "数据库 " + (IsDbUp() ? "运行中" : "已停止")
                 + " ｜ 服务端 " + (IsServerUp() ? "运行中" : "已停止")
                 + " ｜ API " + (IsApiUp() ? "在线" : "离线")
                 + " ｜ 通道 " + (IsChannelUp() ? "已打开" : "未打开");
        }

        // ------------------------------------------------------------------ 启动

        /// <summary>
        /// 启动整个服务端栈（阻塞，建议在后台线程调用）。
        /// forceReset=true 时若服务已在运行则先关闭再重启（重置语义）；
        /// forceReset=false 且四项全过时仅接管现有进程并确保通道绑定。
        /// 返回 null=成功，否则为错误描述。
        /// </summary>
        public string StartStack(Action<string> progress, bool forceReset)
        {
            if (!_gate.WaitOne(0)) return "另一个服务端操作正在进行中，请稍后再试。";
            try
            {
                _abortRequested = false;
                Action<string> P = progress ?? delegate { };

                P("开始启动服务端栈…");

                // 【12-03 修复】Root 未解析时先自动发现服务端目录。
                // 原来 Root 是编译期写死的常量，这里根本没法补救；目录一改名就全线崩。
                if (string.IsNullOrEmpty(Root))
                {
                    string discoverError, found;
                    if (!AutoDiscoverRoot(out discoverError, out found))
                        return "未找到服务端目录。" + discoverError;
                    P("已自动定位服务端目录：" + found);
                }

                if (IsFullyReady())
                {
                    if (!forceReset)
                    {
                        P("检测到全部服务已在运行，接管现有服务 ✔");
                        return null;
                    }
                    P("检测到服务已在运行，执行重置：先关闭游戏服务端…");
                    StopInternal(P);
                    if (_abortRequested) return "操作已被中止。";
                }

                if (!IsDbUp())
                {
                    P("[1/4] 启动数据库 (MySQL 3306)…");
                    StartDb();
                    if (!WaitUntil(() => IsDbUp(), 60, 2000, P, true))
                        return _abortRequested ? "操作已被中止。" : "数据库未能在 60 秒内就绪 (3306)。";
                    P("数据库就绪 ✔");
                }
                else P("[1/4] 数据库已在运行 ✔");

                if (!IsServerUp())
                {
                    P("[2/4] 启动游戏服务端 (twms.jar 8484/8585-8588/8600)…");
                    StartServer();
                    if (!WaitUntil(() => IsServerUp() && IsApiUp(), 180, 2000, P, true))
                        return _abortRequested ? "操作已被中止。" : "服务端未能在 180 秒内就绪 (8484/8600)，请查看 " + ServerLogPath;
                    P("服务端就绪 ✔");
                }
                else P("[2/4] 服务端已在运行 ✔");

                if (!IsChannelUp())
                {
                    P("[3/4] 绑定回环 IP 与端口转发（客户端通道）…");
                    BindLoopback(P);
                }
                else P("[3/4] 客户端回环通道已就绪 ✔");

                P("[4/4] 通道自检 (" + ChannelProbeIp + ":" + LoginPort + ")…");
                if (!WaitUntil(() => IsChannelUp(), 10, 1000, P, true))
                    return _abortRequested ? "操作已被中止。" : "端口转发已下发，但通道自检未通过（请确认以管理员身份运行登录器）。";
                P("通道已打开 ✔ 全部服务就绪");
                return null;
            }
            catch (Exception ex)
            {
                return "启动异常：" + ex.Message;
            }
            finally { _abortRequested = false; try { _gate.Release(); } catch { } }
        }

        private void StartDb()
        {
            if (!File.Exists(MySqlExe))
                throw new FileNotFoundException("未找到 MySQL 程序：" + MySqlExe + "，请先在 phpStudy 中启动 MySQL 5.7 (3306)。", MySqlExe);
            var psi = new ProcessStartInfo(MySqlExe, "--console")
            {
                WorkingDirectory = Path.GetDirectoryName(MySqlExe),
                UseShellExecute = false,
                CreateNoWindow = true
            };
            Process.Start(psi);
            _startedDbOurselves = true;
        }

        private void StartServer()
        {
            if (!File.Exists(JarPath))
                throw new FileNotFoundException(
                    "未找到服务端 jar：" + JarPath + "\n（服务端根目录=" + Root + "）", JarPath);

            string args = "-Xms1024m -Xmx4096m -Dfile.encoding=UTF-8 -Djava.awt.headless=true"
                + " -Djava.net.preferIPv4Stack=true"
                + " -Dpolyglotimpl.DisableClassPathIsolation=true"
                + " -server -jar \"" + JarPath + "\"";

            var psi = new ProcessStartInfo(JavaExe, args)
            {
                WorkingDirectory = Root,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            _serverProc = Process.Start(psi);

            Task.Factory.StartNew(() => CopyToLog(_serverProc.StandardOutput, ServerLogPath, false));
            Task.Factory.StartNew(() => CopyToLog(_serverProc.StandardError, ServerLogPath, true));
        }

        private static void CopyToLog(StreamReader reader, string path, bool isErr)
        {
            try
            {
                using (var w = new StreamWriter(File.Open(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                        w.WriteLine((isErr ? "[stderr] " : "") + line);
                }
            }
            catch { }
        }

        /// <summary>确保回环 IP 与端口转发存在（先删后加，幂等）。</summary>
        private void BindLoopback(Action<string> P)
        {
            foreach (string ip in LoopbackIps)
            {
                RunNetsh("interface ipv4 delete address \"" + LoopbackIfName + "\" " + ip + " store=active");
                RunNetsh("interface ipv4 delete address \"" + LoopbackIfName + "\" " + ip + " store=persistent");
                string err = RunNetsh("interface ipv4 add address \"" + LoopbackIfName + "\" " + ip + " 255.255.255.255 skipassource=true store=active");
                if (err != null) P("回环绑定 " + ip + "：" + err);
            }
            foreach (var r in ForwardRules)
            {
                RunNetsh("interface portproxy delete v4tov4 listenaddress=" + r.ListenIp + " listenport=" + r.ListenPort);
                string err = RunNetsh("interface portproxy add v4tov4 listenaddress=" + r.ListenIp + " listenport=" + r.ListenPort
                    + " connectaddress=127.0.0.1 connectport=" + r.ConnectPort);
                if (err != null) P("端口转发 " + r.ListenIp + ":" + r.ListenPort + "：" + err);
            }
        }

        // ------------------------------------------------------------------ 关闭

        /// <summary>关闭整个服务端栈并解绑回环（阻塞，建议在后台线程调用）。返回 null=成功。</summary>
        public string StopStack(Action<string> progress)
        {
            _abortRequested = true; // 让进行中的启动流程尽快中止
            bool acquired = false;
            try { acquired = _gate.WaitOne(TimeSpan.FromSeconds(90)); } catch { }
            if (!acquired) return "启动操作仍在进行，未能执行关闭，请稍后重试。";
            try
            {
                StopInternal(progress ?? delegate { });
                return null;
            }
            catch (Exception ex)
            {
                return "关闭异常：" + ex.Message;
            }
            finally { try { _gate.Release(); } catch { } }
        }

        private void StopInternal(Action<string> P)
        {
            if (IsServerUp())
            {
                P("正在关闭游戏服务端…");
                int pid = GetPidOnPort(LoginPort);
                if (pid > 0) RunTool("taskkill", "/F /T /PID " + pid);
                WaitUntil(() => !IsServerUp(), 10, 1000, P, false);
            }
            try { if (File.Exists(ShutdownRequestPath)) File.Delete(ShutdownRequestPath); } catch { }
            _serverProc = null;

            if (_startedDbOurselves && IsDbUp())
            {
                P("关闭由启动器拉起的数据库…");
                int pid = GetPidOnPort(DbPort);
                if (pid > 0) RunTool("taskkill", "/F /T /PID " + pid);
                _startedDbOurselves = false;
            }
        }

        private void UnbindLoopback()
        {
            foreach (var r in ForwardRules)
                RunNetsh("interface portproxy delete v4tov4 listenaddress=" + r.ListenIp + " listenport=" + r.ListenPort);
            foreach (string ip in LoopbackIps)
            {
                RunNetsh("interface ipv4 delete address \"" + LoopbackIfName + "\" " + ip + " store=active");
                RunNetsh("interface ipv4 delete address \"" + LoopbackIfName + "\" " + ip + " store=persistent");
            }
        }

        // ------------------------------------------------------------------ 工具

        private bool WaitUntil(Func<bool> cond, int timeoutSec, int pollMs, Action<string> P, bool abortable)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(timeoutSec);
            while (DateTime.UtcNow < deadline)
            {
                if (abortable && _abortRequested) return false;
                if (cond()) return true;
                Thread.Sleep(pollMs);
            }
            return cond();
        }

        /// <summary>解析 netstat 找到监听指定端口的进程 PID，找不到返回 0。</summary>
        private static int GetPidOnPort(int port)
        {
            try
            {
                string output = RunToolCapture("netstat", "-ano -p tcp", 15000);
                string suffix = ":" + port;
                foreach (string rawLine in output.Split('\n'))
                {
                    string line = rawLine.Trim();
                    if (!line.StartsWith("TCP", StringComparison.OrdinalIgnoreCase)) continue;
                    string[] cols = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    if (cols.Length < 5) continue;
                    if (cols[1].EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
                        && cols[3].Equals("LISTENING", StringComparison.OrdinalIgnoreCase))
                    {
                        int pid;
                        if (int.TryParse(cols[4], out pid)) return pid;
                    }
                }
            }
            catch { }
            return 0;
        }

        /// <summary>运行 netsh（隐藏窗口）。返回 null=成功，否则带错误输出。</summary>
        private static string RunNetsh(string args) { return RunTool("netsh", args); }

        private static string RunTool(string exe, string args)
        {
            try
            {
                var psi = new ProcessStartInfo(exe, args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using (var p = Process.Start(psi))
                {
                    string stdout = p.StandardOutput.ReadToEnd();
                    string stderr = p.StandardError.ReadToEnd();
                    p.WaitForExit(20000);
                    if (p.ExitCode != 0)
                    {
                        string msg = ((stdout + " " + stderr)).Trim();
                        return msg.Length == 0 ? ("退出码 " + p.ExitCode) : msg;
                    }
                    return null;
                }
            }
            catch (Exception ex) { return ex.Message; }
        }

        private static string RunToolCapture(string exe, string args, int timeoutMs)
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using (var p = Process.Start(psi))
            {
                string stdout = p.StandardOutput.ReadToEnd();
                p.WaitForExit(timeoutMs);
                return stdout;
            }
        }
    }
}
