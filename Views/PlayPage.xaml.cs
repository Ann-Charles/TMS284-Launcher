using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace v232.Launcher.WPF.Views
{
    public partial class PlayPage : UserControl
    {
        public event EventHandler LaunchRequested;
        public event EventHandler LogoutRequested;

        public PlayPage()
        {
            InitializeComponent();
            LaunchButton.Click += (s, e) => LaunchRequested?.Invoke(this, EventArgs.Empty);
            LogoutButton.Click += (s, e) => LogoutRequested?.Invoke(this, EventArgs.Empty);
        }

        public void SetSignedIn(bool signedIn, string username)
        {
            if (signedIn)
            {
                SignedInText.Text = "已登录 · " + username.ToUpperInvariant();
                SignedInText.Foreground = (Brush)FindResource("SuccessBrush");
            }
            else
            {
                SignedInText.Text = "未登录";
                SignedInText.Foreground = (Brush)FindResource("WarningBrush");
            }
        }

        public void SetClientReadouts(string clientDir)
        {
            ReadoutClientDir.Text = clientDir;
            bool hasExe = File.Exists(Path.Combine(clientDir, "MapleStory.exe"));
            bool hasHook = File.Exists(Path.Combine(clientDir, "MachineIdLib.dll"));

            ReadoutExe.Text = hasExe ? "存在" : "缺失";
            ReadoutExe.Foreground = (Brush)FindResource(hasExe ? "SuccessBrush" : "ErrorBrush");
            ReadoutHook.Text = hasHook ? "存在" : "缺失";
            ReadoutHook.Foreground = (Brush)FindResource(hasHook ? "SuccessBrush" : "ErrorBrush");

            LaunchStatusText.Text = (hasExe && hasHook) ? "就绪" : "客户端文件不完整";
            LaunchStatusDot.Fill = (Brush)FindResource((hasExe && hasHook) ? "SuccessBrush" : "ErrorBrush");
        }

        /// <summary>Endpoint readouts, fed from server_info.txt.</summary>
        public void SetEndpointInfo(string ip, int apiPort, int loginPort)
        {
            ReadoutApiEndpoint.Text = ip + " : " + apiPort;
            ReadoutLoginPort.Text = loginPort.ToString();
        }

        /// <summary>Panel title and description, fed from server_info.txt.</summary>
        public void SetLaunchInfo(string panelTitle, string description)
        {
            LaunchPanelTitle.Text = panelTitle;
            LaunchDescriptionText.Text = description;
        }

        /// <summary>Game version readout, fed from server_info.txt (Game version).</summary>
        public void SetGameVersion(string version)
        {
            GameVersionText.Text = version;
        }
    }
}