using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace v232.Launcher.WPF.Services
{
    /// <summary>
    /// 客户端通道中继（移植自 282 原版 launcher/LoopbackBridge.cs 的设计，2026-10-08 定稿）：
    ///   - 把 202.80.104.26 / .28 / .208 挂到 Windows 回环网卡（SkipAsSource、仅本机可达）；
    ///   - 在本进程内用 TcpListener 直接监听这些假地址的端口，转发到 127.0.0.1 同端口；
    ///   - 不再使用 netsh interface portproxy（原实现 23 条规则 × 先删后加 = 55 次 netsh 进程，
    ///     单次约 116 ms，且接管分支会重复刷）。
    /// 为什么必须用假地址而不是 127.0.0.1：282.5 系客户端在登录服为纯 127.0.0.1 / 局域网地址时
    /// 会在世界列表处自行结束（~70 s，access violation）；在 202.80.104.26 下正常。
    /// Dispose 停止中继并移除本类自己添加的地址。
    /// </summary>
    internal sealed class LoopbackRelay : IDisposable
    {
        internal struct Rule
        {
            public readonly string ListenIp;
            public readonly int ListenPort;
            public readonly int ConnectPort;
            public Rule(string ip, int lp, int cp) { ListenIp = ip; ListenPort = lp; ConnectPort = cp; }
        }

        /// <summary>与 ServerStackService 的通道口径一致：登录 8484、频道 8585-8588、API 8600、公告 9000、
        /// exe 硬编码占位 35856→8484、云端频道映射 9001-9004→8585-8588。</summary>
        public static Rule[] DefaultRules()
        {
            var list = new List<Rule>();
            foreach (string ip in new[] { "202.80.104.26", "202.80.104.208" })
            {
                list.Add(new Rule(ip, 8484, 8484));
                for (int p = 8585; p <= 8588; p++) list.Add(new Rule(ip, p, p));
                if (ip == "202.80.104.26") list.Add(new Rule(ip, 8600, 8600));
            }
            list.Add(new Rule("202.80.104.28", 8484, 8484));
            for (int p = 8585; p <= 8588; p++) list.Add(new Rule("202.80.104.28", p, p));
            list.Add(new Rule("202.80.104.28", 9000, 9000));
            list.Add(new Rule("202.80.104.28", 35856, 8484));
            for (int i = 0; i < 4; i++) list.Add(new Rule("202.80.104.28", 9001 + i, 8585 + i));
            list.Add(new Rule("127.0.0.120", 35856, 8484));
            return list.ToArray();
        }

        static readonly string[] AliasIps = { "202.80.104.26", "202.80.104.28", "202.80.104.208" };
        const int AliasLifetimeHours = 24;

        readonly List<TcpListener> _listeners = new List<TcpListener>();
        readonly List<Socket> _sockets = new List<Socket>();
        readonly List<string> _addedAliases = new List<string>();
        volatile bool _closed;

        LoopbackRelay() { }

        public static LoopbackRelay Open(Rule[] rules, Action<string> progress)
        {
            Action<string> P = progress ?? delegate { };
            var relay = new LoopbackRelay();
            try
            {
                foreach (string ip in AliasIps)
                {
                    string state;
                    try { state = EnsureAlias(ip); }
                    catch (Exception ex) { P("回环地址 " + ip + " 绑定失败：" + ex.Message); continue; }
                    if (state == "added") relay._addedAliases.Add(ip);
                }

                int ok = 0, fail = 0;
                foreach (Rule r in rules)
                {
                    TcpListener listener;
                    if (!TryListen(r.ListenIp, r.ListenPort, out listener))
                    {
                        // 已经有人在监听（例如上一次实例残留的中继）：沿用，不报错
                        if (IsListening(r.ListenIp, r.ListenPort)) { ok++; continue; }
                        fail++;
                        P("通道监听失败 " + r.ListenIp + ":" + r.ListenPort);
                        continue;
                    }
                    relay._listeners.Add(listener);
                    ok++;
                    Rule captured = r;
                    var t = new Thread(delegate () { relay.AcceptLoop(listener, captured); })
                    { IsBackground = true, Name = "relay-" + r.ListenIp + "-" + r.ListenPort };
                    t.Start();
                }
                P("通道中继已就绪：成功 " + ok + " 条" + (fail > 0 ? "，失败 " + fail + " 条" : ""));
                return relay;
            }
            catch
            {
                relay.Dispose();
                throw;
            }
        }

        public bool Running { get { return !_closed; } }

        static bool TryListen(string ip, int port, out TcpListener listener)
        {
            listener = null;
            IPAddress addr;
            if (!IPAddress.TryParse(ip, out addr)) return false;
            for (int attempt = 0; attempt < 40; attempt++)
            {
                try
                {
                    var l = new TcpListener(addr, port);
                    l.Server.ExclusiveAddressUse = true;
                    l.Start(32);
                    listener = l;
                    return true;
                }
                catch (SocketException e)
                {
                    if (e.SocketErrorCode == SocketError.AddressAlreadyInUse) return false;
                    if (e.SocketErrorCode != SocketError.AddressNotAvailable) return false;
                    // 刚加上的地址需要一点时间才能被绑定
                    Thread.Sleep(250);
                }
                catch { return false; }
            }
            return false;
        }

        static bool IsListening(string ip, int port)
        {
            try
            {
                IPAddress addr = IPAddress.Parse(ip);
                return Array.Exists(IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners(),
                    delegate (IPEndPoint e) { return e.Port == port && e.Address.Equals(addr); });
            }
            catch { return false; }
        }

        void AcceptLoop(TcpListener listener, Rule rule)
        {
            while (!_closed)
            {
                Socket client;
                try { client = listener.AcceptSocket(); }
                catch { return; }
                var t = new Thread(delegate () { Serve(client, rule.ConnectPort); }) { IsBackground = true };
                t.Start();
            }
        }

        void Serve(Socket client, int connectPort)
        {
            Socket backend = null;
            try
            {
                client.NoDelay = true;
                backend = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                IAsyncResult ar = backend.BeginConnect(IPAddress.Loopback, connectPort, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(5000)) throw new SocketException((int)SocketError.TimedOut);
                backend.EndConnect(ar);
                lock (_sockets) { if (_closed) throw new ObjectDisposedException("relay"); _sockets.Add(client); _sockets.Add(backend); }
                var up = new Thread(delegate () { Pump(client, backend); }) { IsBackground = true };
                up.Start();
                Pump(backend, client);
                up.Join();
            }
            catch { }
            finally
            {
                Close(client);
                Close(backend);
                lock (_sockets) { _sockets.Remove(client); if (backend != null) _sockets.Remove(backend); }
            }
        }

        static void Pump(Socket from, Socket to)
        {
            var buffer = new byte[16384];
            try
            {
                int n;
                while ((n = from.Receive(buffer)) > 0)
                {
                    int sent = 0;
                    while (sent < n) sent += to.Send(buffer, sent, n - sent, SocketFlags.None);
                }
                try { to.Shutdown(SocketShutdown.Send); } catch { }
            }
            catch { Close(from); Close(to); }
        }

        static void Close(Socket s)
        {
            if (s == null) return;
            try { s.Close(); } catch { }
        }

        public void Dispose()
        {
            if (_closed) return;
            _closed = true;
            foreach (TcpListener l in _listeners) { try { l.Stop(); } catch { } }
            _listeners.Clear();
            lock (_sockets) { foreach (Socket s in _sockets.ToArray()) Close(s); _sockets.Clear(); }
            foreach (string ip in _addedAliases)
            {
                try { RemoveAlias(ip); } catch { }
            }
            _addedAliases.Clear();
        }

        // ------------------------------------------------------------------ 回环地址

        const string FindLoopback =
            "$ErrorActionPreference='Stop';" +
            "$lo=@(Get-NetIPAddress -AddressFamily IPv4 -IPAddress 127.0.0.1 | Where-Object { $_.PrefixOrigin -eq 'WellKnown' -and $_.PrefixLength -eq 8 });" +
            "if($lo.Count -ne 1){throw 'loopback interface not found'};$idx=$lo[0].InterfaceIndex;" +
            "if((Get-NetIPInterface -InterfaceIndex $idx -AddressFamily IPv4).Dhcp -ne 'Disabled'){throw 'loopback interface has DHCP'};";

        /// <summary>"added" = 本次新增；"exists" = 已存在于回环网卡，直接沿用。</summary>
        static string EnsureAlias(string ip)
        {
            string output = RunPowerShell(FindLoopback +
                "$have=@(Get-NetIPAddress -AddressFamily IPv4 -IPAddress '" + ip + "' -ErrorAction SilentlyContinue);" +
                "if($have.Count){ if($have.Count -eq 1 -and $have[0].InterfaceIndex -eq $idx){'exists';exit 0}; throw 'address is on another interface' };" +
                "$t=New-TimeSpan -Hours " + AliasLifetimeHours + ";" +
                "New-NetIPAddress -InterfaceIndex $idx -AddressFamily IPv4 -IPAddress '" + ip + "' -PrefixLength 32 -SkipAsSource $true -PolicyStore ActiveStore -ValidLifetime $t -PreferredLifetime $t | Out-Null;" +
                "'added'");
            if (output == "added" || output == "exists") return output;
            throw new InvalidOperationException(output);
        }

        static void RemoveAlias(string ip)
        {
            RunPowerShell(FindLoopback +
                "@(Get-NetIPAddress -AddressFamily IPv4 -IPAddress '" + ip + "' -PolicyStore ActiveStore -ErrorAction SilentlyContinue | " +
                "Where-Object { $_.InterfaceIndex -eq $idx -and $_.PrefixLength -eq 32 -and $_.SkipAsSource }) | Remove-NetIPAddress -Confirm:$false;'removed'");
        }

        static string RunPowerShell(string script)
        {
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            var psi = new ProcessStartInfo("powershell.exe",
                "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            using (var p = Process.Start(psi))
            {
                var errTask = p.StandardError.ReadToEndAsync();
                string output = p.StandardOutput.ReadToEnd().Trim();
                if (!p.WaitForExit(30000)) { try { p.Kill(); } catch { } throw new InvalidOperationException("設定本機位址逾時。"); }
                string error = errTask.Result.Trim();
                if (p.ExitCode != 0)
                    throw new InvalidOperationException(error.Length > 200 ? error.Substring(0, 200) : error);
                return output;
            }
        }
    }
}
