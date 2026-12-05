using System;
using System.Reflection;
using System.Windows;

namespace v232.Launcher.WPF
{
    public partial class App : Application
    {
        /// <summary>
        /// 静态构造：最早时机注册 AssemblyResolve，从 exe 内嵌资源加载 WpfAnimatedGif.dll，
        /// 使登录器无需任何外部依赖 dll 即可单文件运行。
        /// </summary>
        static App()
        {
            AppDomain.CurrentDomain.AssemblyResolve += (sender, e) =>
            {
                var asmName = new AssemblyName(e.Name).Name;
                if (asmName != "WpfAnimatedGif") return null;
                try
                {
                    using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("WpfAnimatedGif.dll"))
                    {
                        if (s == null) return null;
                        var buf = new byte[s.Length];
                        s.Read(buf, 0, buf.Length);
                        return Assembly.Load(buf);
                    }
                }
                catch { return null; }
            };
        }
    }
}
