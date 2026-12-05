using System;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using v232.Launcher.WPF.Models;

namespace v232.Launcher.WPF.Services
{
    // TMS282: packet handlers replaced by HTTP JSON calls against the 282
    // server launcher API (POST /api/v2/account, port 8600).
    // The old 265 result codes are kept as the public surface:
    //   0 = success, 1 = invalid credentials / name taken,
    //   2 = too many requests, 3 = unknown error, 5 = banned.
    public static class Handlers
    {
        private static string JsonEscape(string s)
        {
            if (s == null) return "";
            var sb = new System.Text.StringBuilder();
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 32) sb.AppendFormat("\\u{0:x4}", (int)c);
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        private static string ExtractString(string json, string field)
        {
            var m = Regex.Match(json ?? "", "\"" + field + "\"\\s*:\\s*\"([^\"]*)\"");
            return m.Success ? m.Groups[1].Value : null;
        }

        private static long ExtractLong(string json, string field)
        {
            var m = Regex.Match(json ?? "", "\"" + field + "\"\\s*:\\s*(-?[0-9]+)");
            long v;
            return m.Success && long.TryParse(m.Groups[1].Value, out v) ? v : 0;
        }

        /// <summary>
        /// Login via POST /api/v2/account {action:login}.
        /// Server returns {"code":"loggedIn","userId":N} on success.
        /// </summary>
        public static async Task<(byte result, long token)> SendAuthRequest(string username, string password, Client client)
        {
            return await Task.Run(() =>
            {
                try
                {
                    string body = "{\"action\":\"login\",\"username\":\"" + JsonEscape(username) +
                                  "\",\"password\":\"" + JsonEscape(password) + "\"}";
                    string resp = client.PostJson("/api/v2/account", body);
                    string code = ExtractString(resp, "code");
                    long userId = ExtractLong(resp, "userId");

                    switch (code)
                    {
                        case "loggedIn": return ((byte)0, userId);
                        case "wrongCredentials": return ((byte)1, 0L);
                        case "busy": return ((byte)2, 0L);
                        case "banned": case "maintenance": return ((byte)5, 0L);
                        default: return ((byte)4, 0L);
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine(ex.Message);
                    return ((byte)4, 0L);
                }
            });
        }

        /// <summary>
        /// Register via POST /api/v2/account {action:register}.
        /// Server returns {"code":"registered","recoveryCode":"..."} or {"code":"nameUnavailable"} / "invalidInput"
        /// / "invalidPin" / "setupRequired" / "busy".
        /// The second password (pin) is mandatory since 2026-11-14: accounts without a pic cannot pass CP007C.
        /// </summary>
        public static async Task<(byte code, string recoveryCode)> SendAccountCreateRequest(string username, string password, string pin, Client client)
        {
            return await Task.Run(() =>
            {
                try
                {
                    string body = "{\"action\":\"register\",\"username\":\"" + JsonEscape(username) +
                                  "\",\"password\":\"" + JsonEscape(password) +
                                  "\",\"pin\":\"" + JsonEscape(pin) + "\"}";
                    string resp = client.PostJson("/api/v2/account", body);
                    string code = ExtractString(resp, "code");
                    string recovery = ExtractString(resp, "recoveryCode");

                    switch (code)
                    {
                        case "registered": return ((byte)0, recovery);
                        case "nameUnavailable": return ((byte)1, (string)null);
                        case "invalidInput": return ((byte)2, (string)null);
                        case "invalidPin": case "sameAsPin": return ((byte)4, (string)null);
                        case "setupRequired": case "localOnly": return ((byte)5, (string)null);
                        case "busy": return ((byte)6, (string)null);
                        default: return ((byte)3, (string)null);
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine(ex.Message);
                    return ((byte)3, (string)null);
                }
            });
        }

        /// <summary>
        /// Account overview for the Home page. The 282 /api/v2/account channel
        /// does not expose cash balances or characters without a bearer session,
        /// so this returns an empty (successful) snapshot for now.
        /// </summary>
        public static async Task<AccountSnapshot> SendAccountDataRequest(int token, Client client)
        {
            return await Task.Run(() =>
            {
                var snapshot = new AccountSnapshot();
                snapshot.Success = true;
                snapshot.Nx = 0;
                snapshot.Dp = 0;
                snapshot.Vp = 0;
                return snapshot;
            });
        }
    }
}
