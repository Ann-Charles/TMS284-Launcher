using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace v232.Launcher.WPF.Models
{
    /// <summary>
    /// Build-time branding / endpoint values, read from server_info.txt.
    /// The text file is embedded in the executable at build time, so editing
    /// server_info.txt and rebuilding is all that is needed to change them.
    ///
    /// Recognised keys (one "Key: value" pair per line, '#' and '//' are comments):
    ///   IP               - server address the launcher connects to
    ///   Launcher name    - product name shown in the UI
    ///   Slogan           - tagline shown in the header
    ///   Tagline          - description under the launcher name on Home
    ///   Launch panel     - title of the Play page panel
    ///   Launch description - explanation under the Play page title
    ///   Footer text      - small note shown in the bottom-left footer
    ///   Game version     - version badge shown in header/home/play pages (e.g. "v284")
    /// </summary>
    public static class ServerInfo
    {
        public const string ResourceName = "server_info.txt";

        public static string Ip = "127.0.0.1";
        public static string LauncherName = "TMS284";
        public static string Slogan = "TMS284 私人服务器";
        public static string Tagline = "选择你的英雄，书写你的传说。";
        public static string LaunchPanel = "TMS284 终端";
        public static string LaunchDescription = "通过原生 MachineIdLib 繁中补丁直连本地 TMS284.1 服务端并自动登入。";
        public static string FooterText = "TMS284 本地启动器";
        /// <summary>Game version badge shown in header/home/play pages, e.g. "v284".</summary>
        public static string GameVersion = "v284";

        /// <summary>APIs shown in the UI; ports are not part of server_info.txt.
        /// TMS282: 8600 = HTTP launcher API (cat-launcher protocol).</summary>
        public const int ApiPort = 8600;
        public const int LoginPort = 8484;

        static ServerInfo()
        {
            Reload();
        }

        /// <summary>Re-reads the embedded server_info.txt. Safe to call more than once.</summary>
        public static void Reload()
        {
            try
            {
                string text = ReadResource();
                if (string.IsNullOrEmpty(text)) return;

                var values = Parse(text);
                if (values.Count == 0) return;

                Ip = Get(values, "ip", Ip);
                LauncherName = Get(values, "launcher name", Get(values, "launchername", LauncherName));
                Slogan = Get(values, "slogan", Slogan);
                Tagline = Get(values, "tagline", Tagline);
                LaunchPanel = Get(values, "launch panel", LaunchPanel);
                LaunchDescription = Get(values, "launch description", LaunchDescription);
                FooterText = Get(values, "footer text", Get(values, "footer", FooterText));
                GameVersion = Get(values, "game version", Get(values, "version", GameVersion));
            }
            catch
            {
                // Keep the built-in defaults if the resource is missing or malformed.
            }
        }

        /// <summary>Launcher title, e.g. "TMS284 启动器".</summary>
        public static string WindowTitle
        {
            get { return LauncherName + " 启动器"; }
        }

        /// <summary>File-system safe variant of the launcher name, used for config folders.</summary>
        public static string SafeName
        {
            get
            {
                var clean = new System.Text.StringBuilder(LauncherName.Length);
                foreach (char c in LauncherName)
                {
                    if (char.IsLetterOrDigit(c) || c == '_' || c == '-') clean.Append(c);
                }
                return clean.Length == 0 ? "Launcher" : clean.ToString();
            }
        }

        private static string Get(Dictionary<string, string> values, string key, string fallback)
        {
            string value;
            return values.TryGetValue(key, out value) && !string.IsNullOrEmpty(value) ? value : fallback;
        }

        private static Dictionary<string, string> Parse(string text)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("#") || line.StartsWith("//")) continue;

                int split = line.IndexOf(':');
                if (split <= 0) continue;

                string key = line.Substring(0, split).Trim();
                string value = line.Substring(split + 1).Trim();
                if (key.Length == 0 || value.Length == 0) continue;

                values[key] = value;
            }
            return values;
        }

        private static string ReadResource()
        {
            Assembly assembly = Assembly.GetExecutingAssembly();
            using (Stream stream = assembly.GetManifestResourceStream(ResourceName))
            {
                if (stream == null)
                {
                    // Fallback for builds that mangle the manifest name.
                    foreach (string candidate in assembly.GetManifestResourceNames())
                    {
                        if (!candidate.EndsWith(ResourceName, StringComparison.OrdinalIgnoreCase)) continue;
                        using (Stream fallback = assembly.GetManifestResourceStream(candidate))
                        using (var reader = new StreamReader(fallback))
                        {
                            return reader.ReadToEnd();
                        }
                    }
                    return null;
                }

                using (var reader = new StreamReader(stream))
                {
                    return reader.ReadToEnd();
                }
            }
        }
    }
}
