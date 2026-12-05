using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using v232.Launcher.WPF.Models;

namespace v232.Launcher.WPF.Services
{
    // TMS284: login goes through the server's HTTP launcher API (8600).
    // Launching uses the verified dream_ours.dll native chain, identical to
    // host_ours_run.py:
    //   LoadLibraryExW(dll) -> GetRuntimeConfigWithRouteForProfileW (two-stage)
    //   -> LaunchGameWithRouteForProfileW
    // The account is passed to the client via dream_ours.ini [account]
    // (user/pass), so the client opens with a prefilled login box.
    public class LoginService
    {
        public Client CClient { get; set; }
        public string User { get; set; }
        public string Pass { get; set; }
        public long Token { get; set; }
        public bool Auth { get; set; }

        public LoginService()
        {
        }

        public LoginService(string user, string pass)
        {
            User = user;
            Pass = pass;
            Token = 0;
            Auth = false;
            CClient = null;
        }

        #region Win32 API

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr LoadLibraryExW(string lpFileName, IntPtr hFile, uint dwFlags);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Ansi)]
        static extern IntPtr GetProcAddress(IntPtr hModule, string lpProcName);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool WritePrivateProfileString(string lpSection, string lpKey, string lpString, string lpFileName);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern uint GetPrivateProfileString(string lpSection, string lpKey, string lpDefault,
            System.Text.StringBuilder lpReturnedString, uint nSize, string lpFileName);

        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
        delegate int GetRuntimeConfigWithRouteForProfileWDelegate(
            string loginIp, string routeIp, string profileA, string profileB,
            IntPtr buffer, uint bufferSize, ref uint needed);

        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
        delegate int LaunchGameWithRouteForProfileWDelegate(
            string loginIp, string routeIp, string profileA, string profileB);

        #endregion

        public async Task<bool> Authenticate()
        {
            try
            {
                var client = CClient ?? new Client();
                var result = await Handlers.SendAuthRequest(User, Pass, client);

                if (result.result == 0)
                {
                    Token = result.token;
                    Auth = true;
                    return true;
                }

                Auth = false;
                return false;
            }
            catch (Exception ex)
            {
                Console.WriteLine(ex.Message);
                Auth = false;
                return false;
            }
        }

        private static string ReadIni(string iniPath, string section, string key, string fallback)
        {
            var sb = new System.Text.StringBuilder(260);
            GetPrivateProfileString(section, key, fallback, sb, 260, iniPath);
            string v = sb.ToString();
            return string.IsNullOrEmpty(v) ? fallback : v;
        }

        public bool LaunchMaple()
        {
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                string exePath = Path.Combine(baseDir, "MapleStory.exe");
                string dllPath = Path.Combine(baseDir, "MachineIdLib.dll");
                string iniPath = Path.Combine(baseDir, "tms_server.ini");

                if (!File.Exists(exePath))
                {
                    System.Windows.MessageBox.Show(
                        "找不到 MapleStory.exe：\n" + exePath +
                        "\n\n启动器必须放在纯 ASCII 路径的游戏目录内（如 D:\\TMS284\\）。",
                        "启动错误", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
                    return false;
                }
                if (!File.Exists(dllPath))
                {
                    System.Windows.MessageBox.Show(
                        "找不到 MachineIdLib.dll：\n" + dllPath,
                        "启动错误", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
                    return false;
                }

                if (string.IsNullOrEmpty(User) || string.IsNullOrEmpty(Pass))
                {
                    System.Windows.MessageBox.Show(
                        "尚未取得帳號資訊，無法自動登入。\n請先在啟動器中登入帳號，再點擊開始遊戲。",
                        "無法自動登入", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                    return false;
                }

                if (!File.Exists(iniPath))
                {
                    WritePrivateProfileString("server", "server_host", "202.80.104.26", iniPath);
                }

                // 启动前将设置里的窗口/全屏与分辨率写入 MapleStory 注册表
                MainWindow.ApplySavedDisplaySettings();

                string args = "tw.login.maplestory.beanfun.com 8484 BeanFun " + User + " " + Pass;
                var psi = new ProcessStartInfo(exePath, args)
                {
                    WorkingDirectory = baseDir,
                    UseShellExecute = false
                };
                psi.EnvironmentVariables["__COMPAT_LAYER"] = "RunAsInvoker";
                Process.Start(psi);
                Console.WriteLine("[LaunchMaple] Launched " + exePath);
                return true;
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show(
                    "无法启动游戏。\n\n错误：" + ex.Message,
                    "错误", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
                return false;
            }
        }

        #region 游戏加载窗自动隐藏

        [DllImport("user32.dll")]
        static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll")]
        static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetWindowText(IntPtr hWnd, System.Text.StringBuilder text, int count);
        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
        [DllImport("user32.dll")]
        static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);
        const int SW_HIDE = 0;

        /// <summary>
        /// 后台监视：自动隐藏客户端自带的「Loading...」加载窗（MapleStory.exe 的资源加载窗口），
        /// 直到游戏主窗口（标题 MapleStory）出现或超时。返回是否见到了游戏主窗口。
        /// 配合登录器的全屏加载提示使用：加载提示在主窗口出现后收起，用户全程只看到登录器→游戏。
        /// </summary>
        public static Task<bool> WatchAndHideLoadingWindow(int timeoutSec = 180)
        {
            return Task.Run(() =>
            {
                // 1. 等待游戏进程出现（最多 60 秒），期间也在扫当前进程的弹窗
                int selfPid = System.Diagnostics.Process.GetCurrentProcess().Id;
                DateTime deadline = DateTime.UtcNow.AddSeconds(60);
                Process[] procs = new Process[0];
                while (DateTime.UtcNow < deadline)
                {
                    procs = Process.GetProcessesByName("MapleStory");
                    if (procs.Length > 0) break;
                    HideLoadingWindowsIn((uint)selfPid);
                    Thread.Sleep(100);
                }
                if (procs.Length == 0) return false;

                // 2. 持续隐藏 Loading 窗，直到游戏主窗口出现或超时
                deadline = DateTime.UtcNow.AddSeconds(timeoutSec);
                while (DateTime.UtcNow < deadline)
                {
                    procs = Process.GetProcessesByName("MapleStory");
                    if (procs.Length == 0) return false; // 游戏进程退出
                    HideLoadingWindowsIn((uint)selfPid);
                    bool mainSeen = false;
                    foreach (Process p in procs)
                    {
                        EnumWindows((h, l) =>
                        {
                            uint pid;
                            GetWindowThreadProcessId(h, out pid);
                            if (pid != (uint)p.Id || !IsWindowVisible(h)) return true;
                            var cls = new System.Text.StringBuilder(128);
                            GetClassName(h, cls, 128);
                            if (cls.ToString() == "MapleStoryClassTW") mainSeen = true;
                            else
                            {
                                var sb = new System.Text.StringBuilder(256);
                                GetWindowText(h, sb, 256);
                                if (sb.ToString().IndexOf("Loading", StringComparison.OrdinalIgnoreCase) >= 0)
                                    ShowWindow(h, SW_HIDE);
                            }
                            return true;
                        }, IntPtr.Zero);
                    }
                    if (mainSeen) return true;
                    Thread.Sleep(100);
                }
                return false;
            });
        }

        /// <summary>扫描指定 PID 的所有可见顶层窗口，把标题含 "Loading" 的隐藏掉。</summary>
        private static void HideLoadingWindowsIn(uint targetPid)
        {
            EnumWindows((h, l) =>
            {
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                if (pid != targetPid || !IsWindowVisible(h)) return true;
                var sb = new System.Text.StringBuilder(256);
                GetWindowText(h, sb, 256);
                if (sb.ToString().IndexOf("Loading", StringComparison.OrdinalIgnoreCase) >= 0)
                    ShowWindow(h, SW_HIDE);
                return true;
            }, IntPtr.Zero);
        }

        #endregion

        #region Dream.dll Loading 对话框强制隐藏（专用线程 1ms 高频扫描 + 三重隐藏）

        [DllImport("winmm.dll")]
        static extern uint timeBeginPeriod(uint uPeriod);

        [DllImport("winmm.dll")]
        static extern uint timeEndPeriod(uint uPeriod);

        [DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll")]
        static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

        static readonly IntPtr HWND_BOTTOM = new IntPtr(1);
        const uint SWP_NOSIZE = 0x0001;
        const uint SWP_NOACTIVATE = 0x0010;
        const uint SWP_HIDEWINDOW = 0x0080;

        static Thread _suppressThread;
        static volatile bool _suppressRunning;

        /// <summary>
        /// 启动专用隐藏线程：1ms 级高频扫描，按类名 LoadingWindowClass 精确定位 Dream.dll 对话框。
        /// 三重隐藏：SW_HIDE + 移出屏幕 + 压到底层。不等可见、不等标题，窗口句柄一存在就杀。
        /// </summary>
        public static void StartLoadingSuppressor()
        {
            if (_suppressRunning) return;
            _suppressRunning = true;
            timeBeginPeriod(1);
            _suppressThread = new Thread(SuppressLoop) { IsBackground = true, Priority = ThreadPriority.Highest };
            _suppressThread.Start();
        }

        /// <summary>停止 Loading 对话框隐藏线程。</summary>
        public static void StopLoadingSuppressor()
        {
            _suppressRunning = false;
        }

        static void SuppressLoop()
        {
            while (_suppressRunning)
            {
                try
                {
                    // 方式1：按类名精确找（最快，最准）
                    IntPtr h = FindWindow("LoadingWindowClass", null);
                    if (h != IntPtr.Zero)
                    {
                        ShowWindowAsync(h, SW_HIDE);
                        SetWindowPos(h, HWND_BOTTOM, -32000, -32000, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | SWP_HIDEWINDOW);
                    }

                    // 方式2：按类名找所有（可能有多个实例）
                    EnumWindows((hwnd, l) =>
                    {
                        if (hwnd == IntPtr.Zero) return true;
                        var cls = new System.Text.StringBuilder(256);
                        GetClassName(hwnd, cls, 256);
                        string cn = cls.ToString();
                        if (cn != "LoadingWindowClass") return true;
                        ShowWindowAsync(hwnd, SW_HIDE);
                        SetWindowPos(hwnd, HWND_BOTTOM, -32000, -32000, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | SWP_HIDEWINDOW);
                        return true;
                    }, IntPtr.Zero);

                    // 方式3：按标题兜底（万一类名变了）
                    EnumWindows((hwnd, l) =>
                    {
                        if (hwnd == IntPtr.Zero) return true;
                        var sb = new System.Text.StringBuilder(256);
                        GetWindowText(hwnd, sb, 256);
                        if (sb.ToString().IndexOf("Loading", StringComparison.OrdinalIgnoreCase) < 0) return true;
                        ShowWindowAsync(hwnd, SW_HIDE);
                        SetWindowPos(hwnd, HWND_BOTTOM, -32000, -32000, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | SWP_HIDEWINDOW);
                        return true;
                    }, IntPtr.Zero);
                }
                catch { }
                Thread.Sleep(1);
            }
            timeEndPeriod(1);
        }

        #endregion
    }
}
