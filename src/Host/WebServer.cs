// 網頁版（iPad / 任何瀏覽器）：在 Port+1 提供一個網頁，網頁用 WebSocket 連回來，
// 之後的訊息格式跟 RCClient 完全一樣，所以 HostSession 不用改。
// 只接受 Tailscale（100.64.0.0/10、fd7a:115c:a1e0::/48）與本機連線：瀏覽器在 http 網頁上
// 不能用加密 API，所以由 Tailscale 的加密通道保護密碼與畫面。
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace RemoteControl
{
    class WebServer
    {
        readonly HostServer server;
        readonly HostConfig cfg;
        readonly int port;
        TcpListener listener;
        volatile bool stopping;

        public WebServer(HostServer server, HostConfig cfg, int port)
        {
            this.server = server; this.cfg = cfg; this.port = port;
        }

        public void Stop()
        {
            stopping = true;
            try { if (listener != null) listener.Stop(); } catch { }
        }

        public void Run()
        {
            int tries = 0;
            while (listener == null && !stopping)
            {
                try
                {
                    TcpListener l = new TcpListener(IPAddress.IPv6Any, port);
                    l.Server.DualMode = true;
                    l.Start();
                    listener = l;
                }
                catch (Exception ex)
                {
                    Log.Write("網頁版無法監聽埠 " + port + ": " + ex.Message + "，稍後重試");
                    Thread.Sleep(tries++ < 60 ? 1000 : 30000);
                }
            }
            if (stopping) return;
            Log.Write("網頁版監聽埠 " + port);
            while (!stopping)
            {
                TcpClient c;
                try { c = listener.AcceptTcpClient(); }
                catch (Exception ex)
                {
                    if (stopping) return;
                    Log.Write("網頁版 Accept 錯誤: " + ex.Message); Thread.Sleep(1000); continue;
                }
                TcpClient cc = c;
                Thread t = new Thread(delegate () { Handle(cc); }, 256 * 1024);
                t.IsBackground = true;
                t.Start();
            }
        }

        bool Allowed(IPAddress a)
        {
            if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
            if (IPAddress.IsLoopback(a)) return true;
            byte[] b = a.GetAddressBytes();
            if (b.Length == 4)
            {
                if (b[0] == 100 && b[1] >= 64 && b[1] < 128) return true;   // Tailscale
                if (cfg.WebAllowLan && (b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] < 32) || (b[0] == 192 && b[1] == 168))) return true;
                return false;
            }
            if (b[0] == 0xfd && b[1] == 0x7a && b[2] == 0x11 && b[3] == 0x5c && b[4] == 0xa1 && b[5] == 0xe0) return true;  // Tailscale IPv6
            return false;
        }

        void Handle(TcpClient c)
        {
            string ip = "?";
            IPAddress addr = null;
            try
            {
                addr = ((IPEndPoint)c.Client.RemoteEndPoint).Address;
                if (addr.IsIPv4MappedToIPv6) addr = addr.MapToIPv4();
                ip = addr.ToString();
            }
            catch { }
            NetworkStream ns = null;
            try
            {
                c.NoDelay = true;
                c.ReceiveTimeout = 15000;
                c.SendTimeout = 15000;
                ns = c.GetStream();
                string head = ReadHead(ns);
                if (head == null) { c.Close(); return; }
                string[] lines = head.Split(new string[] { "\r\n" }, StringSplitOptions.None);
                string[] req = lines[0].Split(' ');
                string path = req.Length > 1 ? req[1] : "/";
                string method = req[0];
                string wsKey = null;
                System.Collections.Generic.Dictionary<string, string> headers = new System.Collections.Generic.Dictionary<string, string>();
                foreach (string l in lines)
                {
                    int i = l.IndexOf(':');
                    if (i <= 0) continue;
                    string hk = l.Substring(0, i).Trim().ToLowerInvariant();
                    headers[hk] = l.Substring(i + 1).Trim();
                    if (hk == "sec-websocket-key") wsKey = headers[hk];
                }

                // 經過這台電腦上的 Tailscale（tailscale serve，給 iPad 的 HTTPS 網址用）轉進來時，連線看起來是本機：
                // 真正的來源在 X-Forwarded-For 的最後一個位址。只有直接連線的是本機時才採用，外面的人沒辦法假造。
                string fwd;
                if (addr != null && IPAddress.IsLoopback(addr) && headers.TryGetValue("x-forwarded-for", out fwd))
                {
                    string lastHop = fwd.Substring(fwd.LastIndexOf(',') + 1).Trim();
                    IPAddress real;
                    if (IPAddress.TryParse(lastHop, out real))
                    {
                        if (real.IsIPv4MappedToIPv6) real = real.MapToIPv4();
                        addr = real; ip = real.ToString();
                    }
                }

                if (addr == null || !Allowed(addr))
                {
                    Reply(ns, "403 Forbidden", "text/plain; charset=utf-8",
                        Encoding.UTF8.GetBytes("Remote Control 網頁版只接受 Tailscale 連線。\n請在 iPad 安裝 Tailscale 並登入，再用 Tailscale IP（100.x.x.x）開啟這個網頁。\n\nRemote Control web client only accepts Tailscale connections.\nInstall and sign in to Tailscale on your iPad, then open this page with the Tailscale IP (100.x.x.x)."));
                    c.Close(); return;
                }

                if (HostProgram.Agent && path == "/ssh") { c.Close(); return; }
                if (wsKey != null && (path.StartsWith("/ws") || path == "/ssh"))
                {
                    string accept;
                    using (SHA1 sha = SHA1.Create())
                        accept = Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes(wsKey + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
                    byte[] resp = Encoding.ASCII.GetBytes("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n");
                    ns.Write(resp, 0, resp.Length);
                    WebChannel ch = new WebChannel(c, ns);
                    if (path == "/ssh") { if (Auth(c, ch, ip)) SshWeb.RunSocket(ch, c, ip); return; }
                    HandleSocket(c, ch, ip);
                    return;
                }

                if (HostProgram.Agent && path.StartsWith("/ssh/")) { Reply(ns, "403 Forbidden", "text/plain", Encoding.ASCII.GetBytes("sign in to Windows first")); c.Close(); return; }
                // Linux（SSH）網頁：看檔案、縮圖、上傳（用連線代號授權）
                if (path.StartsWith("/ssh/"))
                {
                    c.ReceiveTimeout = 120000; c.SendTimeout = 120000;
                    SshWeb.HandleHttp(ns, method, path, headers);
                    c.Close();
                    return;
                }

                if (path == "/" || path.StartsWith("/?") || path == "/index.html")
                    Reply(ns, "200 OK", "text/html; charset=utf-8", Resource("web.html"));
                else if (path == "/linux" || path.StartsWith("/linux?"))
                    Reply(ns, "200 OK", "text/html; charset=utf-8", Resource("linux.html"));
                else if (path == "/devices.js" || path == "/xterm.js" || path == "/addon-fit.js")
                    Reply(ns, "200 OK", "application/javascript; charset=utf-8", Resource(path.Substring(1)), path != "/devices.js");
                else if (path == "/sw.js")
                    Reply(ns, "200 OK", "application/javascript; charset=utf-8",
                        Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Resource("sw.js")).Replace("@VERSION@", PageVersion())));
                else if (path == "/xterm.css")
                    Reply(ns, "200 OK", "text/css; charset=utf-8", Resource("xterm.css"), true);
                else if (path == "/icon.png" || path.StartsWith("/icon.png?"))
                    Reply(ns, "200 OK", "image/png", Resource("web-icon.png"));
                else if (path == "/manifest.json")
                    Reply(ns, "200 OK", "application/manifest+json; charset=utf-8", Encoding.UTF8.GetBytes(
                        "{\"name\":\"" + L.T("遠端電腦", "Remote PC") + "\",\"short_name\":\"" + L.T("遠端電腦", "Remote PC") + "\",\"start_url\":\"/\",\"scope\":\"/\",\"display\":\"standalone\"," +
                        "\"background_color\":\"#000000\",\"theme_color\":\"#000000\"," +
                        "\"icons\":[{\"src\":\"/icon.png?v=3\",\"sizes\":\"180x180\",\"type\":\"image/png\"}]}"));
                else
                    Reply(ns, "404 Not Found", "text/plain", Encoding.ASCII.GetBytes("not found"));
                c.Close();
            }
            catch (Exception) { try { c.Close(); } catch { } }
        }

        /// <summary>WebSocket 的第一則訊息是連線密碼（只在 Tailscale 加密通道上傳送）。</summary>
        bool Auth(TcpClient c, WebChannel ch, string ip)
        {
            if (server.IsBanned(ip)) { ch.SendText("banned"); ch.Dispose(); return false; }
            string pw = ch.ReceiveText();
            byte[] key = Proto.DeriveKey(pw ?? "", cfg.Salt, cfg.Iterations);
            if (pw == null || !Proto.FixedEquals(key, 0, cfg.Key, 32))
            {
                Log.Write("網頁版密碼錯誤: " + ip);
                server.RecordFail(ip);
                Thread.Sleep(1500);
                try { ch.SendText("bad"); } catch { }
                ch.Dispose();
                return false;
            }
            server.ClearFails(ip);
            ch.SendText("ok");
            Log.Write("網頁版 Linux（SSH）: " + ip);
            return true;
        }

        void HandleSocket(TcpClient c, WebChannel ch, string ip)
        {
            // 第一則訊息是密碼（只在 Tailscale 加密通道上傳送）
            if (server.IsBanned(ip)) { ch.SendText("banned"); ch.Dispose(); return; }
            string pw = ch.ReceiveText();
            byte[] key = Proto.DeriveKey(pw ?? "", cfg.Salt, cfg.Iterations);
            if (pw == null || !Proto.FixedEquals(key, 0, cfg.Key, 32))
            {
                Log.Write("網頁版密碼錯誤: " + ip);
                server.RecordFail(ip);
                Thread.Sleep(1500);
                try { ch.SendText("bad"); } catch { }
                ch.Dispose();
                return;
            }
            server.ClearFails(ip);
            ch.SendText("ok");
            c.ReceiveTimeout = 20000;
            c.SendTimeout = 20000;
            server.RunSession(ch, ip + "（網頁）");
        }

        static string pageVersion;
        /// <summary>網頁檔案內容的雜湊：有任何一個檔案改了，iPad 存的那份就會整套更新。</summary>
        static string PageVersion()
        {
            if (pageVersion != null) return pageVersion;
            using (SHA1 sha = SHA1.Create())
            using (MemoryStream ms = new MemoryStream())
            {
                foreach (string n in new string[] { "web.html", "linux.html", "devices.js", "sw.js", "xterm.js", "addon-fit.js", "xterm.css", "web-icon.png" })
                {
                    byte[] b = Resource(n);
                    ms.Write(b, 0, b.Length);
                }
                pageVersion = BitConverter.ToString(sha.ComputeHash(ms.ToArray())).Replace("-", "").Substring(0, 16).ToLowerInvariant();
            }
            return pageVersion;
        }

        static byte[] Resource(string name)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            using (MemoryStream ms = new MemoryStream())
            {
                s.CopyTo(ms);
                return ms.ToArray();
            }
        }

        static void Reply(Stream ns, string status, string type, byte[] body, bool cache = false)
        {
            byte[] h = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nContent-Type: " + type +
                "\r\nContent-Length: " + body.Length + "\r\nCache-Control: " + (cache ? "max-age=86400" : "no-cache") + "\r\nConnection: close\r\n\r\n");
            ns.Write(h, 0, h.Length);
            ns.Write(body, 0, body.Length);
            ns.Flush();
        }

        static string ReadHead(Stream s)
        {
            MemoryStream ms = new MemoryStream();
            int state = 0;
            while (ms.Length < 16384)
            {
                int b = s.ReadByte();
                if (b < 0) return null;
                ms.WriteByte((byte)b);
                if ((state % 2 == 0 && b == '\r') || (state % 2 == 1 && b == '\n')) state++;
                else state = b == '\r' ? 1 : 0;
                if (state == 4) return Encoding.ASCII.GetString(ms.ToArray());
            }
            return null;
        }
    }

    /// <summary>WebSocket（RFC 6455）訊息通道：一則 binary 訊息 = 一則 RCv1 訊息。</summary>
    sealed class WebChannel : IChannel
    {
        readonly TcpClient tcp;
        readonly Stream ns;
        readonly object sendLock = new object();

        public WebChannel(TcpClient tcp, Stream ns) { this.tcp = tcp; this.ns = ns; }

        /// <summary>最後一則 Receive 收到的是文字訊息（不是 binary）。</summary>
        public bool LastText;

        void SendFrame(int opcode, byte[] data, int off, int len)
        {
            lock (sendLock)
            {
                byte[] h;
                if (len < 126) h = new byte[] { (byte)(0x80 | opcode), (byte)len };
                else if (len < 65536) h = new byte[] { (byte)(0x80 | opcode), 126, (byte)(len >> 8), (byte)len };
                else
                {
                    h = new byte[10];
                    h[0] = (byte)(0x80 | opcode); h[1] = 127;
                    long l = len;
                    for (int i = 0; i < 8; i++) h[9 - i] = (byte)(l >> (8 * i));
                }
                ns.Write(h, 0, h.Length);
                ns.Write(data, off, len);
                ns.Flush();
            }
        }

        public void Send(byte[] data) { SendFrame(2, data, 0, data.Length); }

        public void SendText(string s)
        {
            byte[] b = Encoding.UTF8.GetBytes(s);
            SendFrame(1, b, 0, b.Length);
        }

        public string ReceiveText()
        {
            try { return Encoding.UTF8.GetString(Receive()); }
            catch (Exception ex) { Log.Write("網頁版讀取密碼失敗: " + ex.Message); return null; }
        }

        /// <summary>只由單一執行緒呼叫。</summary>
        public byte[] Receive()
        {
            MemoryStream msg = null;
            while (true)
            {
                byte[] h = Proto.ReadBytes(ns, 2);
                bool fin = (h[0] & 0x80) != 0;
                int op = h[0] & 0x0f;
                bool masked = (h[1] & 0x80) != 0;
                long len = h[1] & 0x7f;
                if (len == 126) { byte[] e = Proto.ReadBytes(ns, 2); len = (e[0] << 8) | e[1]; }
                else if (len == 127)
                {
                    byte[] e = Proto.ReadBytes(ns, 8);
                    len = 0;
                    for (int i = 0; i < 8; i++) len = (len << 8) | e[i];
                }
                if (len < 0 || len > Proto.MaxMessage) throw new IOException("封包長度異常");
                byte[] mask = masked ? Proto.ReadBytes(ns, 4) : null;
                byte[] p = Proto.ReadBytes(ns, (int)len);
                if (masked) for (int i = 0; i < p.Length; i++) p[i] ^= mask[i & 3];

                if (op == 8) throw new IOException("對方關閉連線");
                if (op == 9) { SendFrame(10, p, 0, p.Length); continue; }
                if (op == 10) continue;
                if (op == 1 || op == 2) { msg = new MemoryStream(); LastText = op == 1; }
                if (msg == null) throw new IOException("WebSocket 格式錯誤");
                msg.Write(p, 0, p.Length);
                if (msg.Length > Proto.MaxMessage) throw new IOException("封包長度異常");
                if (fin) return msg.ToArray();
            }
        }

        public void Dispose()
        {
            try { tcp.Close(); } catch { }
        }
    }
}
