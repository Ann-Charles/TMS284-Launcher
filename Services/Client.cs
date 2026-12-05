using System;
using System.Net.Sockets;
using System.Net.Http;
using System.Text;
using v232.Launcher.WPF.Models;

namespace v232.Launcher.WPF.Services
{
    // TMS282: the old raw-TCP 8483 packet client is replaced by the 282
    // server's HTTP launcher API on port 8600 (cat-launcher protocol,
    // POST /api/v2/account {action:login|register|reset,...}).
    // The public surface (Connect / IsConnected / Disconnect / socket) is
    // kept so the UI layer does not change.
    public class Client
    {
        private static readonly HttpClient _http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        private bool _connected;

        public Socket socket { get { return null; } }

        public string BaseUrl
        {
            get { return string.Format("http://{0}:{1}", Configs.GetServerIP(), Configs.APIServerPort); }
        }

        /// <summary>Probe: TCP connect to the 282 launcher HTTP port.</summary>
        public bool Connect()
        {
            try
            {
                using (var tcp = new TcpClient())
                {
                    IAsyncResult ar = tcp.BeginConnect(Configs.GetServerIP(), Configs.APIServerPort, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(4000))
                    {
                        _connected = false;
                        return false;
                    }
                    tcp.EndConnect(ar);
                }
                _connected = true;
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine(ex.ToString());
                _connected = false;
                return false;
            }
        }

        public bool IsConnected()
        {
            return _connected;
        }

        public void Disconnect()
        {
            _connected = false;
        }

        /// <summary>POST JSON to a launcher API path and return the raw response body.</summary>
        public string PostJson(string path, string json)
        {
            var content = new StringContent(json, Encoding.UTF8, "application/json");
            var resp = _http.PostAsync(BaseUrl + path, content).Result;
            return resp.Content.ReadAsStringAsync().Result;
        }
    }
}
