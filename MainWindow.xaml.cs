using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WpfAnimatedGif;
using v232.Launcher.WPF.Models;
using v232.Launcher.WPF.Services;

namespace v232.Launcher.WPF
{
    public partial class MainWindow : Window
    {
        private bool _isOnline = false;
        private Client _client;
        private LoginService _loginService;
        private RegisterService _registerService;

        private bool _isLoggedIn = false;
        private string _currentUser = "";
        private bool _isVioletPalette = false;
        private string _bgMode = "bg";
        private string _currentPage = "home";
        private bool _windowedMode = true;
        private int _resWidth = 1366;
        private int _resHeight = 768;

        private static readonly string ConfigFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            ServerInfo.SafeName + "Launcher");
        private static readonly string ThemeConfigPath = Path.Combine(ConfigFolder, "theme.cfg");
        private static readonly string UserConfigPath = Path.Combine(ConfigFolder, "user.cfg");
        private static readonly string BgmConfigPath = Path.Combine(ConfigFolder, "bgm.cfg");
        private static readonly string BgConfigPath = Path.Combine(ConfigFolder, "bg.cfg");
        private static readonly string DisplayConfigPath = Path.Combine(ConfigFolder, "display.cfg");
        // 【12-03 新增】服务端根目录持久化（独立文件，不占用 user.cfg —— 那个存登录用户名）。
        private static readonly string ServerRootCfgPath = Path.Combine(ConfigFolder, "server_root.cfg");

        private MediaElement _bgmPlayer;
        private bool _isBgmPlaying = true;
        private double _bgmVolume = 0.5;
        private string _bgmTempPath;

        private bool _stackBusy = false;
        private bool _stackAutoStarted = false;
        private bool _shutdownCleanupDone = false;
        private DispatcherTimer _stackTimer;

        private readonly List<System.Windows.Shapes.Ellipse> _particles = new List<System.Windows.Shapes.Ellipse>();
        private readonly List<double> _particleX = new List<double>();
        private readonly List<double> _particleY = new List<double>();
        private readonly List<double> _particleVx = new List<double>();
        private readonly List<double> _particleVy = new List<double>();
        private readonly List<float> _particlePhase = new List<float>();
        private DispatcherTimer _particleTimer;
        private Random _rng = new Random();

        public MainWindow()
        {
            LoadDisplayPreferences();

            InitializeComponent();
            _registerService = new RegisterService();

            ApplyServerInfo();
            LoadPalettePreference();
            ApplyPalette(_isVioletPalette);
            LoadBgPreference();

            WirePages();

            InitializeConnection();
            Loaded += MainWindow_Loaded;
        }

        #region Display Mode & Resolution (Windowed / Fullscreen + Registry Sync)

        private void LoadDisplayPreferences()
        {
            _windowedMode = true;
            _resWidth = 1366;
            _resHeight = 768;
            try
            {
                if (File.Exists(DisplayConfigPath))
                {
                    foreach (string raw in File.ReadAllLines(DisplayConfigPath))
                    {
                        string line = raw.Trim();
                        if (line.StartsWith("windowed=", StringComparison.OrdinalIgnoreCase))
                            _windowedMode = line.EndsWith("true", StringComparison.OrdinalIgnoreCase);
                        else if (line.StartsWith("width=", StringComparison.OrdinalIgnoreCase))
                            int.TryParse(line.Substring(6), out _resWidth);
                        else if (line.StartsWith("height=", StringComparison.OrdinalIgnoreCase))
                            int.TryParse(line.Substring(7), out _resHeight);
                    }
                }
                else
                {
                    // First run: inherit existing resolution from registry if valid, default to Windowed mode.
                    using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
                    using (var key = baseKey.OpenSubKey(@"SOFTWARE\Wizet\MapleStory", false))
                    {
                        if (key != null)
                        {
                            object wObj = key.GetValue("soNoFullResolutionWidth") ?? key.GetValue("soResolutionWidth");
                            object hObj = key.GetValue("soNoFullResolutionHeight") ?? key.GetValue("soResolutionHeight");
                            if (wObj is int w && hObj is int h && w >= 800 && h >= 600)
                            {
                                _resWidth = w;
                                _resHeight = h;
                            }
                        }
                    }
                    SaveDisplayPreferences(false);
                }
            }
            catch { }

            if (_resWidth < 800 || _resHeight < 600)
            {
                _resWidth = 1366;
                _resHeight = 768;
            }
            ApplyDisplaySettingsToRegistry(_windowedMode, _resWidth, _resHeight, false);
        }

        private void SaveDisplayPreferences(bool warnOnError = true)
        {
            try
            {
                if (!Directory.Exists(ConfigFolder)) Directory.CreateDirectory(ConfigFolder);
                File.WriteAllText(DisplayConfigPath,
                    "windowed=" + (_windowedMode ? "true" : "false") + Environment.NewLine +
                    "width=" + _resWidth + Environment.NewLine +
                    "height=" + _resHeight + Environment.NewLine);
            }
            catch { }

            ApplyDisplaySettingsToRegistry(_windowedMode, _resWidth, _resHeight, warnOnError);
        }

        public static void ApplySavedDisplaySettings()
        {
            bool windowed = true;
            int w = 1366;
            int h = 768;
            try
            {
                if (File.Exists(DisplayConfigPath))
                {
                    foreach (string raw in File.ReadAllLines(DisplayConfigPath))
                    {
                        string line = raw.Trim();
                        if (line.StartsWith("windowed=", StringComparison.OrdinalIgnoreCase))
                            windowed = line.EndsWith("true", StringComparison.OrdinalIgnoreCase);
                        else if (line.StartsWith("width=", StringComparison.OrdinalIgnoreCase))
                            int.TryParse(line.Substring(6), out w);
                        else if (line.StartsWith("height=", StringComparison.OrdinalIgnoreCase))
                            int.TryParse(line.Substring(7), out h);
                    }
                }
            }
            catch { }
            ApplyDisplaySettingsToRegistry(windowed, w, h, false);
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern bool WritePrivateProfileString(string lpSection, string lpKey, string lpString, string lpFileName);

        public static bool ApplyDisplaySettingsToRegistry(bool windowed, int width, int height, bool warnOnError)
        {
            int screenMode = windowed ? 3 : 1; // TMS 284: 3 = Windowed, 1 = Fullscreen
            bool wroteOk = false;

            // 1. Always write to tms_server.ini [display] so MachineIdLib.dll applies it without needing UAC/Admin
            try
            {
                string iniPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tms_server.ini");
                WritePrivateProfileString("display", "override", "1", iniPath);
                WritePrivateProfileString("display", "screen_mode", screenMode.ToString(), iniPath);
                WritePrivateProfileString("display", "width", width.ToString(), iniPath);
                WritePrivateProfileString("display", "height", height.ToString(), iniPath);
                wroteOk = true;
            }
            catch { }

            // 2. Best-effort sync to HKLM 32-bit view (succeeds when elevated)
            try
            {
                using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
                using (var key = baseKey.CreateSubKey(@"SOFTWARE\Wizet\MapleStory", true))
                {
                    if (key != null)
                    {
                        WriteDisplayValues(key, screenMode, width, height);
                        wroteOk = true;
                    }
                }
            }
            catch { }

            // 3. Best-effort mirror to HKCU
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Wizet\MapleStory", true))
                {
                    if (key != null) WriteDisplayValues(key, screenMode, width, height);
                }
            }
            catch { }

            return wroteOk;
        }

        private static void WriteDisplayValues(RegistryKey key, int screenMode, int width, int height)
        {
            key.SetValue("soScreenMode", screenMode, RegistryValueKind.DWord);
            key.SetValue("soResolutionWidth", width, RegistryValueKind.DWord);
            key.SetValue("soResolutionHeight", height, RegistryValueKind.DWord);
            key.SetValue("soNoFullResolutionWidth", width, RegistryValueKind.DWord);
            key.SetValue("soNoFullResolutionHeight", height, RegistryValueKind.DWord);
            key.SetValue("soOutgameResolutionWidth", width, RegistryValueKind.DWord);
            key.SetValue("soOutgameResolutionHeight", height, RegistryValueKind.DWord);
            key.SetValue("soOutgameNoFullResolutionWidth", width, RegistryValueKind.DWord);
            key.SetValue("soOutgameNoFullResolutionHeight", height, RegistryValueKind.DWord);
        }

        private void GearWindowedChip_Click(object sender, RoutedEventArgs e)
        {
            _windowedMode = true;
            SaveDisplayPreferences();
            SyncGearUi();
        }

        private void GearFullscreenChip_Click(object sender, RoutedEventArgs e)
        {
            _windowedMode = false;
            SaveDisplayPreferences();
            SyncGearUi();
        }

        private void SetResolution(int w, int h)
        {
            _resWidth = w;
            _resHeight = h;
            SaveDisplayPreferences();
            SyncGearUi();
        }

        private void GearRes1024Chip_Click(object sender, RoutedEventArgs e) => SetResolution(1024, 768);
        private void GearRes1280Chip_Click(object sender, RoutedEventArgs e) => SetResolution(1280, 720);
        private void GearRes1366Chip_Click(object sender, RoutedEventArgs e) => SetResolution(1366, 768);
        private void GearRes1600Chip_Click(object sender, RoutedEventArgs e) => SetResolution(1600, 900);
        private void GearRes1920Chip_Click(object sender, RoutedEventArgs e) => SetResolution(1920, 1080);

        #endregion

        /// <summary>Version shown in the footer, taken from the assembly.</summary>
        private static string LauncherVersion
        {
            get
            {
                try
                {
                    System.Version v = Assembly.GetExecutingAssembly().GetName().Version;                    return "v" + v.ToString(4);
                }
                catch
                {
                    return "v1.0.0.22";
                }
            }
        }

        /// <summary>
        /// Pushes the values from server_info.txt into the shell (title, brand, slogan).
        /// </summary>
        private void ApplyServerInfo()
        {
            try
            {
                ServerInfo.Reload();

                Title = ServerInfo.WindowTitle;
                BrandNameText.Text = ServerInfo.LauncherName;
                LoadingBrandText.Text = ServerInfo.LauncherName;
                FooterVersionText.Text = LauncherVersion;
                FooterInfoText.Text = ServerInfo.FooterText;

                HomePageView.SetEndpointInfo(ServerInfo.Ip, ServerInfo.ApiPort, ServerInfo.LoginPort);
                HomePageView.SetSlogan(ServerInfo.Slogan);
                HomePageView.SetBranding(ServerInfo.LauncherName, ServerInfo.Tagline);
                HomePageView.SetGameVersion(ServerInfo.GameVersion);
                HeaderVersionText.Text = ServerInfo.GameVersion;
                PlayPageView.SetEndpointInfo(ServerInfo.Ip, ServerInfo.ApiPort, ServerInfo.LoginPort);
                PlayPageView.SetLaunchInfo(ServerInfo.LaunchPanel, ServerInfo.LaunchDescription);
                PlayPageView.SetGameVersion(ServerInfo.GameVersion);
            }
            catch (Exception ex)
            {
                Log("server_info failed: " + ex.Message);
            }
        }

        private async void BootGifBackground()
        {
            try
            {
                ImageBehavior.SetAnimatedSource(GifBackground, null);
                GifBackground.Source = null;
                GifBackground.Visibility = Visibility.Collapsed;
                BgStage.Visibility = Visibility.Collapsed;
                StopBgAnimations();

                if (_bgMode == "bg2")
                {
                    GifBackground.Visibility = Visibility.Visible;
                    var img = new BitmapImage();
                    img.BeginInit();
                    img.UriSource = new Uri("pack://application:,,,/Assets/bg2.gif");
                    img.CacheOption = BitmapCacheOption.OnLoad;
                    img.EndInit();
                    ImageBehavior.SetAnimatedSource(GifBackground, img);
                }
                else if (_bgMode != "off")
                {
                    BgStar.Source = LoadBackgroundAsset("mayrin_star.png");
                    BgChar.Source = LoadBackgroundAsset("mayrin_char.png");
                    BgGlow.Source = LoadBackgroundAsset("mayrin_glow.png");
                    BgStage.Visibility = Visibility.Visible;
                    StartBgAnimations();
                }
            }
            catch { }

            await Task.Delay(150);
            CollectFrames();
        }

        private static BitmapImage LoadBackgroundAsset(string fileName)
        {
            var img = new BitmapImage();
            img.BeginInit();
            img.UriSource = new Uri("pack://application:,,,/Assets/" + fileName);
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.EndInit();
            img.Freeze();
            return img;
        }

        private static DoubleAnimation BgAnim(double from, double to, double seconds, bool autoReverse = true)
        {
            return new DoubleAnimation(from, to, new Duration(TimeSpan.FromSeconds(seconds)))
            {
                RepeatBehavior = RepeatBehavior.Forever,
                AutoReverse = autoReverse,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
        }

        /// <summary>
        /// Drives the three client layers independently: the starfield drifts and slowly zooms,
        /// the character breathes/floats/skews (the skeleton motion the official login uses),
        /// the light-card layer rotates and pulses.
        /// </summary>
        private void StartBgAnimations()
        {
            // starfield: slow zoom + drift + brightness breathing
            BgStarScale.BeginAnimation(ScaleTransform.ScaleXProperty, BgAnim(1.00, 1.14, 20));
            BgStarScale.BeginAnimation(ScaleTransform.ScaleYProperty, BgAnim(1.00, 1.14, 20));
            BgStarPan.BeginAnimation(TranslateTransform.XProperty, BgAnim(-30, 30, 26));
            BgStarPan.BeginAnimation(TranslateTransform.YProperty, BgAnim(-16, 16, 19));
            BgStar.BeginAnimation(OpacityProperty, BgAnim(0.70, 1.00, 9.5));

            // character: breathing scale + vertical float + micro sway
            BgCharScale.BeginAnimation(ScaleTransform.ScaleXProperty, BgAnim(0.996, 1.030, 4.6));
            BgCharScale.BeginAnimation(ScaleTransform.ScaleYProperty, BgAnim(1.000, 1.045, 4.6));
            BgCharFloat.BeginAnimation(TranslateTransform.YProperty, BgAnim(4, -20, 4.6));
            BgCharFloat.BeginAnimation(TranslateTransform.XProperty, BgAnim(-7, 7, 7.8));
            BgCharSkew.BeginAnimation(SkewTransform.AngleXProperty, BgAnim(-1.6, 1.6, 6.4));

            // glow layer: slow rotation + opacity pulse
            BgGlowRotate.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(0, 360, new Duration(TimeSpan.FromSeconds(30)))
                {
                    RepeatBehavior = RepeatBehavior.Forever
                });
            BgGlow.BeginAnimation(OpacityProperty, BgAnim(0.35, 0.95, 3.2));
        }

        private void StopBgAnimations()
        {
            BgStarScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            BgStarScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            BgStarPan.BeginAnimation(TranslateTransform.XProperty, null);
            BgStarPan.BeginAnimation(TranslateTransform.YProperty, null);
            BgStar.BeginAnimation(OpacityProperty, null);
            BgCharScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            BgCharScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            BgCharFloat.BeginAnimation(TranslateTransform.YProperty, null);
            BgCharFloat.BeginAnimation(TranslateTransform.XProperty, null);
            BgCharSkew.BeginAnimation(SkewTransform.AngleXProperty, null);
            BgGlowRotate.BeginAnimation(RotateTransform.AngleProperty, null);
            BgGlow.BeginAnimation(OpacityProperty, null);
        }

        private static void CollectFrames()
        {
            for (int i = 0; i < 2; i++)
            {
                GC.Collect(2, GCCollectionMode.Forced, true);
                GC.WaitForPendingFinalizers();
            }
            GC.Collect(2, GCCollectionMode.Forced, true);
        }

        private void LoadBgPreference()
        {
            try
            {
                if (File.Exists(BgConfigPath))
                {
                    string v = File.ReadAllText(BgConfigPath).Trim();
                    if (v == "bg" || v == "bg2" || v == "off") _bgMode = v;
                }
            }
            catch { }
        }

        private void SaveBgPreference()
        {
            try
            {
                if (!Directory.Exists(ConfigFolder)) Directory.CreateDirectory(ConfigFolder);
                File.WriteAllText(BgConfigPath, _bgMode);
            }
            catch { }
        }

        private void OnBackgroundSelected(string mode)
        {
            if (mode != "bg" && mode != "bg2" && mode != "off") return;
            _bgMode = mode;
            SaveBgPreference();
            BootGifBackground();
        }

        private void WirePages()
        {
            HomePageView.PlayRequested += (s, e) => OnPlayRequested();
            HomePageView.StackStartRequested += (s, e) => OnStackStart(true);
            HomePageView.StackStopRequested += (s, e) => OnStackStop();
            PlayPageView.LaunchRequested += (s, e) => OnLaunchRequested();
            PlayPageView.LogoutRequested += (s, e) => OnLogout();
            AccountPageView.LoginSubmitRequested += (s, e) => OnLoginSubmit();
            AccountPageView.RegisterSubmitRequested += (s, e) => OnRegisterSubmit();
            AccountPageView.LogoutRequested += (s, e) => OnLogout();
        }

        #region Boot

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            ClientDir_Scan();

            LoadSavedUsername();
            InitializeBgm();

            SyncGearUi();

            // ★ 立即安装全局钩子：任何 Loading 对话框弹出瞬间就隐藏（Dream.dll 加载框）
            LoginService.StartLoadingSuppressor();

            StartParticles();
            BootGifBackground();

            // 服务端栈：状态轮询 + 随登录器自动拉起（生命周期与登录器一致）
            _stackTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _stackTimer.Tick += (s, args) => { if (!_stackBusy) RefreshStackUi(); };
            _stackTimer.Start();
            RefreshStackUi();
            AutoStartStack();

            var fadeOut = new DoubleAnimation { From = 1, To = 0, Duration = TimeSpan.FromMilliseconds(450) };
            fadeOut.Completed += (s, a) => LoadingOverlay.Visibility = Visibility.Collapsed;
            LoadingOverlay.BeginAnimation(OpacityProperty, fadeOut);
        }

        private void ClientDir_Scan()
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            bool ok = File.Exists(Path.Combine(dir, "MapleStory.exe")) &&
                      File.Exists(Path.Combine(dir, "MachineIdLib.dll"));
            HomePageView.SetClientOk(ok);
            PlayPageView.SetClientReadouts(dir);
        }

        #endregion

        #region Server Connection

        private async void InitializeConnection()
        {
            await Task.Run(() =>
            {
                try
                {
                    _client = new Client();
                    _isOnline = _client.Connect();
                }
                catch
                {
                    _isOnline = false;
                }
            });

            Dispatcher.Invoke(() => UpdateServerStatus(_isOnline));
        }

        public void UpdateServerStatus(bool isOnline)
        {
            _isOnline = isOnline;
            StatusDot.Fill = (Brush)FindResource(isOnline ? "SuccessBrush" : "ErrorBrush");
            StatusText.Text = isOnline ? "在线" : "离线";
            StatusText.Foreground = (Brush)FindResource(isOnline ? "SuccessBrush" : "ErrorBrush");
            HomePageView.SetServerOnline(isOnline);
        }

        #endregion

        #region Server Stack（服务端栈生命周期）

        /// <summary>
        /// 【12-03 新增】解析服务端根目录。优先级：
        ///   1) 上次成功用的目录（server_root.cfg）
        ///   2) 客户端目录 config.json 的 serverFolder
        ///   3) 启动器附近自动扫描
        ///   4) 弹出对话框让用户选（选 server.properties 即可反推根目录）
        /// 全部失败返回 false（此时不启动服务端栈，界面会显示服务端未就绪）。
        /// </summary>
        private bool EnsureServerDirectory()
        {
            string error = "";

            // 1) 上次成功用的目录
            string saved = ReadServerRootCfg();
            if (!string.IsNullOrWhiteSpace(saved)
                && ServerStackService.Instance.TryConfigureRoot(saved, out error))
            {
                Log("server root from cache: " + ServerStackService.Instance.GetRoot());
                return true;
            }

            // 2) 客户端目录 config.json 的 serverFolder
            try
            {
                string appConfig = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.json");
                if (File.Exists(appConfig))
                {
                    string configured = ReadJsonString(File.ReadAllText(appConfig, Encoding.UTF8), "serverFolder");
                    if (!string.IsNullOrWhiteSpace(configured)
                        && ServerStackService.Instance.TryConfigureRoot(configured, out error))
                    {
                        WriteServerRootCfg(ServerStackService.Instance.GetRoot());
                        Log("server root from config.json: " + ServerStackService.Instance.GetRoot());
                        return true;
                    }
                    if (!string.IsNullOrWhiteSpace(configured))
                        Log("config.json serverFolder 无效：" + configured + " -> " + error);
                }
            }
            catch (Exception ex) { Log("read config.json failed: " + ex.Message); }

            // 3) 自动扫描
            string found;
            if (ServerStackService.Instance.AutoDiscoverRoot(out error, out found))
            {
                WriteServerRootCfg(found);
                Log("server root auto-discovered: " + found);
                return true;
            }
            Log("server root auto-discovery failed: " + error);

            // 4) 让用户手动选（选服务端 config\server.properties，反推两级父目录）
            try
            {
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "选择服务端目录（请选 config\\server.properties）",
                    Filter = "server.properties (*.properties)|*.properties|所有文件 (*.*)|*.*",
                    CheckFileExists = true
                };
                if (dlg.ShowDialog() == true)
                {
                    string dir = Path.GetDirectoryName(dlg.FileName);       // ...\<root>\config
                    if (!string.IsNullOrEmpty(dir)) dir = Path.GetDirectoryName(dir); // ...\<root>
                    if (ServerStackService.Instance.TryConfigureRoot(dir, out error))
                    {
                        WriteServerRootCfg(ServerStackService.Instance.GetRoot());
                        Log("server root picked by user: " + ServerStackService.Instance.GetRoot());
                        return true;
                    }
                    MessageBox.Show("所选目录不是完整的服务端根目录。\n" + error,
                        "服务端目录无效", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception ex) { Log("pick server directory failed: " + ex.Message); }

            return false;
        }

        private static string ReadServerRootCfg()
        {
            try
            {
                if (!File.Exists(ServerRootCfgPath)) return null;
                return File.ReadAllText(ServerRootCfgPath, Encoding.UTF8).Trim();
            }
            catch { return null; }
        }

        private static void WriteServerRootCfg(string root)
        {
            try
            {
                Directory.CreateDirectory(ConfigFolder);
                File.WriteAllText(ServerRootCfgPath, root ?? "", Encoding.UTF8);
            }
            catch { }
        }

        /// <summary>极简 JSON 取值：只取顶层字符串字段（够 config.json 用）。</summary>
        private static string ReadJsonString(string json, string key)
        {
            if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(key)) return null;
            string needle = "\"" + key + "\"";
            int i = json.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
            if (i < 0) return null;
            int colon = json.IndexOf(':', i + needle.Length);
            if (colon < 0) return null;
            int quoteStart = json.IndexOf('"', colon + 1);
            if (quoteStart < 0) return null;
            int quoteEnd = json.IndexOf('"', quoteStart + 1);
            if (quoteEnd < 0) return null;
            return json.Substring(quoteStart + 1, quoteEnd - quoteStart - 1).Trim();
        }

        /// <summary>登录器启动时自动拉起服务端栈（不弹窗，结果写状态行与日志）。</summary>
        private async void AutoStartStack()
        {
            if (_stackAutoStarted) return;
            _stackAutoStarted = true;

            // 先定服务端目录，再启动。目录定不下来就别白等 180 秒。
            if (!EnsureServerDirectory())
            {
                Log("server stack autostart aborted: 服务端目录未确定");
                HomePageView.SetStackUi(true, "未找到服务端目录，请在主页手动启动并按提示选择", false);
                RefreshStackUi();
                return;
            }

            _stackBusy = true;
            HomePageView.SetStackUi(true, "正在启动服务端…", false);
            string err = await Task.Run(() => ServerStackService.Instance.StartStack(
                msg => Dispatcher.Invoke(() => HomePageView.SetStackUi(true, msg, false)), false));
            _stackBusy = false;
            RefreshStackUi();
            if (err != null) Log("server stack autostart failed: " + err);
        }

        /// <summary>主页「启动服务端」：重复点击 = 重置（先关再启）。</summary>
        private async void OnStackStart(bool forceReset)
        {
            if (_stackBusy) return;
            _stackBusy = true;
            HomePageView.SetStackUi(true, "正在启动服务端…", false);
            string err = await Task.Run(() => ServerStackService.Instance.StartStack(
                msg => Dispatcher.Invoke(() => HomePageView.SetStackUi(true, msg, false)), forceReset));
            _stackBusy = false;
            RefreshStackUi();
            if (err != null)
                MessageBox.Show("服务端启动失败：\n" + err, "服务端错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        /// <summary>主页「关闭服务端」：优雅停服 + 解绑回环。</summary>
        private async void OnStackStop()
        {
            if (_stackBusy) return;
            var confirm = MessageBox.Show("确定关闭全部服务端（数据库 + 游戏服务端）？", "关闭服务端",
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;
            _stackBusy = true;
            HomePageView.SetStackUi(true, "正在关闭服务端…", false);
            string err = await Task.Run(() => ServerStackService.Instance.StopStack(
                msg => Dispatcher.Invoke(() => HomePageView.SetStackUi(true, msg, false))));
            _stackBusy = false;
            RefreshStackUi();
            if (err != null)
                MessageBox.Show("服务端关闭失败：\n" + err, "服务端错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        private void RefreshStackUi()
        {
            var stack = ServerStackService.Instance;
            bool ready = stack.IsFullyReady();
            HomePageView.SetStackUi(false, "服务端栈：" + stack.DescribeStatus(), ready);
            // 「服务器」卡片与顶栏状态跟随服务端栈真实状态（与底部状态行同源，避免显示脱钩）
            UpdateServerStatus(ready);
        }

        /// <summary>登录器关闭 = 服务端栈全部关闭 + 回环解绑，然后才真正退出。</summary>
        protected override void OnClosing(CancelEventArgs e)
        {
            try { File.AppendAllText(Path.Combine(ConfigFolder, "locale.log"),
                DateTime.Now.ToString("HH:mm:ss.fff") + " OnClosing cleanupDone=" + _shutdownCleanupDone + "\n"); } catch { }
            if (!_shutdownCleanupDone)
            {
                e.Cancel = true;
                Hide();
                Log("launcher closing: shutting down server stack...");
                Task.Run(() =>
                {
                    ServerStackService.Instance.StopStack(null);
                    _shutdownCleanupDone = true;
                    Dispatcher.Invoke(() => Application.Current.Shutdown());
                });
                return;
            }
            base.OnClosing(e);
        }

        #endregion

        #region Window Controls

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 1) DragMove();
        }

        private void Brand_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 1) DragMove();
        }

        private void MinimizeButton_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            _client?.Disconnect();
            Application.Current.Shutdown();
        }

        #endregion

        #region Navigation

        private void NavButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string page)
            {
                NavigateTo(page);
            }
        }

        private void NavigateTo(string page)
        {
            if (page == _currentPage) return;
            _currentPage = page;
            SetNavSelection(page);
            CloseGearPopup();

            HomePageView.Visibility = Visibility.Collapsed;
            PlayPageView.Visibility = Visibility.Collapsed;
            AccountPageView.Visibility = Visibility.Collapsed;

            FrameworkElement target = HomePageView;
            switch (page)
            {
                case "play":
                    target = PlayPageView;
                    break;
                case "account":
                    target = AccountPageView;
                    break;
                default:
                    target = HomePageView;
                    break;
            }

            target.Visibility = Visibility.Visible;
            target.Opacity = 0;
            var fadeIn = new DoubleAnimation { From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(220) };
            target.BeginAnimation(OpacityProperty, fadeIn);

            if (target == HomePageView && _isLoggedIn)
            {
                var _ = RefreshAccountData();
            }
        }

        private void SetNavSelection(string page)
        {
            SetItem(page == "home", NavIndicatorHome, NavLabelHome);
            SetItem(page == "play", NavIndicatorPlay, NavLabelPlay);
            SetItem(page == "account", NavIndicatorAccount, NavLabelAccount);
        }

        private void SetItem(bool selected, System.Windows.Shapes.Rectangle indicator, TextBlock label)
        {
            indicator.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            label.Foreground = (Brush)FindResource(selected ? "PrimaryAccentBrush" : "TextSecondaryBrush");
        }

        private void OnPlayRequested()
        {
            if (_isLoggedIn) NavigateTo("play");
            else NavigateTo("account");
        }

        #endregion

        #region Palette

        private void LoadPalettePreference()
        {
            try
            {
                if (File.Exists(ThemeConfigPath))
                {
                    _isVioletPalette = File.ReadAllText(ThemeConfigPath).Trim() == "violet";
                }
            }
            catch { }
        }

        private void SavePalettePreference()
        {
            try
            {
                if (!Directory.Exists(ConfigFolder)) Directory.CreateDirectory(ConfigFolder);
                File.WriteAllText(ThemeConfigPath, _isVioletPalette ? "violet" : "cyan");
            }
            catch { }
        }

        private void ApplyPalette(bool violet)
        {
            _isVioletPalette = violet;
            var resources = Application.Current.Resources.MergedDictionaries;
            for (int i = 0; i < resources.Count; i++)
            {
                string src = resources[i].Source != null ? resources[i].Source.OriginalString : "";
                if (!src.Contains("Palette")) continue;

                resources.RemoveAt(i);
                resources.Insert(i, new ResourceDictionary
                {
                    Source = new Uri("Themes/" + (violet ? "PaletteViolet.xaml" : "PaletteCyan.xaml"), UriKind.Relative)
                });
                break;
            }
            SavePalettePreference();
        }

        #endregion

        #region Remember Me

        private void LoadSavedUsername()
        {
            try
            {
                if (File.Exists(UserConfigPath))
                {
                    string saved = File.ReadAllText(UserConfigPath).Trim();
                    if (!string.IsNullOrEmpty(saved))
                    {
                        AccountPageView.LoginUsername.Text = saved;
                        AccountPageView.LoginRemember.IsChecked = true;
                        AccountPageView.LoginPassword.Focus();
                    }
                }
            }
            catch { }
        }

        private void SaveUsername()
        {
            try
            {
                if (!Directory.Exists(ConfigFolder)) Directory.CreateDirectory(ConfigFolder);

                if (AccountPageView.LoginRemember.IsChecked == true)
                    File.WriteAllText(UserConfigPath, AccountPageView.LoginUsername.Text.Trim());
                else if (File.Exists(UserConfigPath))
                    File.Delete(UserConfigPath);
            }
            catch { }
        }

        #endregion

        #region Login

        private async void OnLoginSubmit()
        {
            string username = AccountPageView.LoginUsername.Text.Trim();
            string password = AccountPageView.LoginPassword.Password;

            if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password))
            {
                MessageBox.Show("请输入用户名和密码。", "登录错误", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!_isOnline)
            {
                MessageBox.Show("无法连接服务器，请检查网络连接。", "连接错误", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            AccountPageView.SetLoginBusy(true, "正在验证登录...");

            try
            {
                _loginService = new LoginService(username, password);
                _loginService.CClient = _client;

                bool success = await _loginService.Authenticate();

                if (success)
                {
                    _currentUser = username;
                    _isLoggedIn = true;
                    SaveUsername();
                    AccountPageView.LoginPassword.Password = "";
                    AccountPageView.ShowLoggedInPanel(username);
                    HomePageView.SetSignedIn(true, username);
                    PlayPageView.SetSignedIn(true, username);
                    NavigateTo("home");
                    await RefreshAccountData();
                }
                else
                {
                    AccountPageView.ShowLoginForm();
                    MessageBox.Show("用户名或密码错误。", "登录失败", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"登录出错：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                AccountPageView.SetLoginBusy(false, null);
            }
        }

        #endregion

        #region Register

        private async void OnRegisterSubmit()
        {
            string username = AccountPageView.RegisterUsername.Text.Trim();
            string pin = AccountPageView.RegisterPin.Password;
            string password = AccountPageView.RegisterPassword.Password;
            string confirm = AccountPageView.RegisterConfirmPassword.Password;

            int validation = _registerService.HandleSignUpInput(username, password, confirm, pin);
            if (validation != 0)
            {
                MessageBox.Show(_registerService.GetErrorMessage(validation), "输入有误", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!_isOnline)
            {
                MessageBox.Show("无法连接服务器，请检查网络连接。", "连接错误", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            AccountPageView.SetRegisterBusy(true, "正在创建账号...");

            try
            {
                var result = await _registerService.CreateAccount(username, password, pin, _client);

                if (result.success)
                {
                    string msg = result.message;
                    if (!string.IsNullOrEmpty(result.recoveryCode))
                        msg += "\n\n账号恢复码（请截图或抄写保存，可用于账号找回）：\n" + result.recoveryCode;
                    MessageBox.Show(msg, "注册成功", MessageBoxButton.OK, MessageBoxImage.Information);

                    AccountPageView.RegisterUsername.Text = "";
                    AccountPageView.RegisterPin.Password = "";
                    AccountPageView.RegisterPassword.Password = "";
                    AccountPageView.RegisterConfirmPassword.Password = "";

                    AccountPageView.LoginUsername.Text = username;
                    AccountPageView.ShowLoginForm();
                }
                else
                {
                    MessageBox.Show(result.message, "注册失败", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"注册出错：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                AccountPageView.SetRegisterBusy(false, null);
            }
        }

        #endregion

        #region Play / Logout

        private async void OnLaunchRequested()
        {
            if (_loginService == null || !_loginService.Auth)
            {
                MessageBox.Show("请先登录。", "错误", MessageBoxButton.OK, MessageBoxImage.Warning);
                NavigateTo("account");
                return;
            }

            // 门禁：数据库 + 服务端 + API + 客户端通道四项全过才允许启动游戏
            var stack = ServerStackService.Instance;
            if (!stack.IsFullyReady())
            {
                MessageBox.Show("服务端尚未就绪，请先在主页点击「启动服务端」。\n\n当前状态：\n" + stack.DescribeStatus(),
                    "请先启动服务端", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // 游戏启动中：登录器全屏加载提示，后台自动隐藏客户端「Loading...」窗，
            // 游戏主窗口出现后自动收起提示（用户全程只看到 登录器→游戏）。
            LoadingBrandText.Text = ServerInfo.LauncherName;
            LoadingStatusText.Text = "游戏启动中，即将进入游戏…";
            LoadingOverlay.Visibility = Visibility.Visible;
            try
            {
                // ★ 先起 Loading 窗口监控，再拉起游戏 —— 否则 Dream.dll 的弹窗会抢先出现
                var watchTask = LoginService.WatchAndHideLoadingWindow();
                bool launched = await Task.Run(() => _loginService.LaunchMaple());
                if (launched)
                {
                    LoadingStatusText.Text = "正在加载游戏资源…";
                    await watchTask;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"启动游戏失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                LoadingStatusText.Text = "正在同步数据...";
                LoadingOverlay.Visibility = Visibility.Collapsed;
            }
        }

        private void OnLogout()
        {
            _loginService = null;
            _isLoggedIn = false;
            _currentUser = "";
            AccountPageView.LoginUsername.Text = _currentUser;
            AccountPageView.LoginPassword.Password = "";
            AccountPageView.ShowLoginForm();
            HomePageView.SetSignedIn(false, null);
            PlayPageView.SetSignedIn(false, null);
            NavigateTo("account");
        }

        /// <summary>
        /// Pulls the account overview (cash balances + top 3 characters by level)
        /// from the API using the current auth token.
        /// </summary>
        private async Task RefreshAccountData()
        {
            if (_loginService == null || !_loginService.Auth) return;

            try
            {
                if (_client == null || !_client.IsConnected())
                {
                    _client = new Client();
                    if (!_client.Connect())
                    {
                        HomePageView.SetAccountData(null);
                        return;
                    }
                }

                var snapshot = await Handlers.SendAccountDataRequest((int)_loginService.Token, _client);
                HomePageView.SetAccountData(snapshot);
            }
            catch (Exception ex)
            {
                Console.WriteLine("Account data failed: " + ex.Message);
                HomePageView.SetAccountData(null);
            }
        }

        #endregion

        #region Audio

        private void InitializeBgm()
        {
            // Wire the player first so the gear toggle always has a target.
            _bgmPlayer = BgmPlayer;

            try
            {
                LoadBgmPreferences();

                var resourceUri = new Uri("pack://application:,,,/Assets/bgm.mp3");
                var resourceStream = Application.GetResourceStream(resourceUri);
                if (resourceStream == null)
                {
                    Log("bgm resource not found: " + resourceUri);
                    UpdateGearIcon();
                    return;
                }

                // Unique per process: MediaElement keeps the file locked while playing,
                // so a shared name breaks a second launcher instance.
                _bgmTempPath = Path.Combine(Path.GetTempPath(), ServerInfo.SafeName + "_bgm_" + System.Diagnostics.Process.GetCurrentProcess().Id + ".mp3");
                using (var fs = new FileStream(_bgmTempPath, FileMode.Create, FileAccess.Write))
                {
                    resourceStream.Stream.CopyTo(fs);
                }

                _bgmPlayer.Source = new Uri(_bgmTempPath);
                _bgmPlayer.Volume = _bgmVolume;
                if (_isBgmPlaying) _bgmPlayer.Play();
                UpdateGearIcon();
            }
            catch (Exception ex)
            {
                Log("bgm init failed: " + ex.Message);
            }
        }

        private static void Log(string message)
        {
            try
            {
                if (!Directory.Exists(ConfigFolder)) Directory.CreateDirectory(ConfigFolder);
                File.AppendAllText(Path.Combine(ConfigFolder, "launcher.log"),
                    DateTime.Now.ToString("HH:mm:ss") + " " + message + Environment.NewLine);
            }
            catch { }
        }

        private void LoadBgmPreferences()
        {
            try
            {
                if (File.Exists(BgmConfigPath))
                {
                    foreach (string line in File.ReadAllLines(BgmConfigPath))
                    {
                        if (line.StartsWith("volume="))
                        {
                            if (double.TryParse(line.Substring(7), out double vol))
                            {
                                _bgmVolume = Math.Max(0, Math.Min(1, vol));
                            }
                        }
                        else if (line.StartsWith("playing="))
                        {
                            _isBgmPlaying = line.Substring(8) == "true";
                        }
                    }
                }
                else
                {
                    _isBgmPlaying = true;
                    _bgmVolume = 0.5;
                }
            }
            catch
            {
                _isBgmPlaying = true;
                _bgmVolume = 0.5;
            }
        }

        private void SaveBgmPreferences()
        {
            try
            {
                if (!Directory.Exists(ConfigFolder)) Directory.CreateDirectory(ConfigFolder);
                File.WriteAllText(BgmConfigPath, $"volume={_bgmVolume:F2}\nplaying={(_isBgmPlaying ? "true" : "false")}");
            }
            catch { }
        }

        private void OnBgmToggleRequested()
        {
            if (_bgmPlayer == null) return;
            if (_bgmPlayer.Source == null) Log("bgm toggle ignored: no media source");

            try
            {
                if (_isBgmPlaying)
                {
                    _bgmPlayer.Pause();
                    _isBgmPlaying = false;
                }
                else
                {
                    _bgmPlayer.Volume = _bgmVolume;
                    _bgmPlayer.Play();
                    _isBgmPlaying = true;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("Bgm toggle failed: " + ex.Message);
            }

            UpdateGearIcon();
            SaveBgmPreferences();
        }

        private void UpdateGearIcon()
        {
            GearIcon.Fill = (Brush)FindResource(_isBgmPlaying ? "PrimaryAccentBrush" : "TextMutedBrush");
        }

        private void OnVolumeChanged(double v)
        {
            _bgmVolume = Math.Max(0, Math.Min(1, v));
            if (_bgmPlayer != null) _bgmPlayer.Volume = _bgmVolume;
            SaveBgmPreferences();
        }

        #region Gear Popup

        private void GearButton_Click(object sender, RoutedEventArgs e)
        {
            if (GearPopup.Visibility == Visibility.Visible) CloseGearPopup();
            else OpenGearPopup();
        }

        private void OpenGearPopup()
        {
            SyncGearUi();
            GearPopup.Visibility = Visibility.Visible;
            GearPopup.Opacity = 0;
            var fadeIn = new DoubleAnimation { From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(160) };
            GearPopup.BeginAnimation(OpacityProperty, fadeIn);
        }

        private void CloseGearPopup()
        {
            GearPopup.Visibility = Visibility.Collapsed;
        }

        private void GearPopupClose_Click(object sender, RoutedEventArgs e)
        {
            CloseGearPopup();
        }

        private void SyncGearUi()
        {
            GearVolumeSlider.Value = _bgmVolume;
            GearVolumeLabel.Text = ((int)(_bgmVolume * 100)) + "%";
            GearSoundText.Text = _isBgmPlaying ? "声音 开" : "声音 关";
            GearSoundIcon.Data = _isBgmPlaying
                ? Geometry.Parse("M4,8 L9,8 L14,4 L14,18 L9,14 L4,14 Z")
                : Geometry.Parse("M4,8 L9,8 L14,4 L14,18 L9,14 L4,14 Z M16,7 L21,13 M21,7 L16,13");

            StyleGearChip(GearCyanChip, !_isVioletPalette);
            StyleGearChip(GearVioletChip, _isVioletPalette);
            StyleGearChip(GearBgMotionChip, _bgMode == "bg");
            StyleGearChip(GearBgCineChip, _bgMode == "bg2");
            StyleGearChip(GearBgOffChip, _bgMode == "off");
            StyleGearChip(GearWindowedChip, _windowedMode);
            StyleGearChip(GearFullscreenChip, !_windowedMode);
            StyleGearChip(GearRes1024Chip, _resWidth == 1024 && _resHeight == 768);
            StyleGearChip(GearRes1280Chip, _resWidth == 1280 && _resHeight == 720);
            StyleGearChip(GearRes1366Chip, _resWidth == 1366 && _resHeight == 768);
            StyleGearChip(GearRes1600Chip, _resWidth == 1600 && _resHeight == 900);
            StyleGearChip(GearRes1920Chip, _resWidth == 1920 && _resHeight == 1080);
        }

        private void StyleGearChip(Button chip, bool selected)
        {
            chip.Foreground = (Brush)FindResource(selected ? "TextPrimaryBrush" : "TextMutedBrush");
            chip.BorderBrush = (Brush)FindResource(selected ? "PrimaryAccentBrush" : "BorderBrush");
            chip.Background = (Brush)FindResource(selected ? "BackgroundHoverBrush" : "GlassFillBrush");
        }

        private void GearSoundButton_Click(object sender, RoutedEventArgs e)
        {
            OnBgmToggleRequested();
            SyncGearUi();
        }

        private void GearVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (GearVolumeLabel == null) return;
            GearVolumeLabel.Text = ((int)(e.NewValue * 100)) + "%";
            if (e.OriginalSource != null) OnVolumeChanged(e.NewValue);
        }

        private void GearCyanChip_Click(object sender, RoutedEventArgs e)
        {
            ApplyPalette(false);
            SyncGearUi();
        }

        private void GearVioletChip_Click(object sender, RoutedEventArgs e)
        {
            ApplyPalette(true);
            SyncGearUi();
        }

        private void GearBgMotion_Click(object sender, RoutedEventArgs e)
        {
            OnBackgroundSelected("bg");
            SyncGearUi();
        }

        private void GearBgCine_Click(object sender, RoutedEventArgs e)
        {
            OnBackgroundSelected("bg2");
            SyncGearUi();
        }

        private void GearBgOff_Click(object sender, RoutedEventArgs e)
        {
            OnBackgroundSelected("off");
            SyncGearUi();
        }

        #endregion

        #endregion

        #region Particles

        private void StartParticles()
        {
            double w = RootShell.ActualWidth;
            double h = RootShell.ActualHeight;
            if (w <= 0 || h <= 0) return;

            var fills = new[] { (Brush)FindResource("PrimaryAccentBrush"), (Brush)FindResource("SecondaryAccentBrush"), (Brush)FindResource("TextMutedBrush") };

            for (int i = 0; i < 46; i++)
            {
                double size = 1 + _rng.NextDouble() * 2.2;
                var dot = new System.Windows.Shapes.Ellipse
                {
                    Width = size,
                    Height = size,
                    Fill = fills[_rng.Next(fills.Length)],
                    Opacity = 0.15 + _rng.NextDouble() * 0.45
                };
                double x = _rng.NextDouble() * w;
                double y = _rng.NextDouble() * h;
                Canvas.SetLeft(dot, x);
                Canvas.SetTop(dot, y);
                ParticleLayer.Children.Add(dot);

                _particles.Add(dot);
                _particleX.Add(x);
                _particleY.Add(y);
                _particleVx.Add((_rng.NextDouble() - 0.5) * 0.4);
                _particleVy.Add(-(_rng.NextDouble() * 0.5 + 0.1));
                _particlePhase.Add((float)(_rng.NextDouble() * Math.PI * 2));
            }

            _particleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
            _particleTimer.Tick += (s, e) =>
            {
                for (int i = 0; i < _particles.Count; i++)
                {
                    _particlePhase[i] += 0.06f;
                    double sway = Math.Sin(_particlePhase[i]) * 0.25;
                    double nx = _particleX[i] + _particleVx[i] + sway;
                    double ny = _particleY[i] + _particleVy[i];
                    if (nx < -4) nx = w + 4;
                    if (nx > w + 4) nx = -4;
                    if (ny < -4) ny = h + 4;

                    _particleX[i] = nx;
                    _particleY[i] = ny;
                    Canvas.SetLeft(_particles[i], nx);
                    Canvas.SetTop(_particles[i], ny);
                }
            };
            _particleTimer.Start();
        }

        #endregion

        #region Credits

        private void CreditsButton_Click(object sender, MouseButtonEventArgs e)
        {
            CreditsPopup.Visibility = Visibility.Visible;
        }

        private void CloseCredits_Click(object sender, RoutedEventArgs e)
        {
            CreditsPopup.Visibility = Visibility.Collapsed;
        }

        #endregion
    }
}