// 網頁版的「連 Linux（SSH）」：iPad 只負責顯示，真正的 SSH / SFTP 連線由這台電腦（被控端）建立。
// 所以學校 VPN 只要在這台電腦上連線（FortiClient），iPad 不需要裝 VPN。
//
// /ssh            WebSocket：第一則文字訊息是連線密碼（跟遠端桌面相同），之後
//                 文字訊息 = JSON 控制訊息，binary 訊息 = 終端機資料。
// /ssh/file       GET：讀取遠端檔案（看圖片、開啟、下載；支援 Range，影片也能播）
// /ssh/thumb      GET：圖片縮圖（JPEG）
// /ssh/up         POST：上傳檔案
// 檔案 API 用連線代號（id，128 位元亂數）授權，只在這個 SSH 連線存在時有效。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace RemoteControl
{
    static class SshWeb
    {
        static readonly Dictionary<string, SshBridge> bridges = new Dictionary<string, SshBridge>();
        static readonly object sitesLock = new object();
        internal static readonly JavaScriptSerializer Json = new JavaScriptSerializer() { MaxJsonLength = 64 * 1024 * 1024 };

        internal static SshBridge Find(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            lock (bridges) { SshBridge b; return bridges.TryGetValue(id, out b) && !b.Disposed ? b : null; }
        }
        internal static void Add(SshBridge b) { lock (bridges) bridges[b.Id] = b; }
        internal static void Remove(SshBridge b) { lock (bridges) { SshBridge x; if (bridges.TryGetValue(b.Id, out x) && x == b) bridges.Remove(b.Id); } }
        /// <summary>有 iPad 的 Linux 連線還開著（自動更新要等它結束）。</summary>
        public static bool Busy { get { lock (bridges) { foreach (SshBridge b in bridges.Values) if (!b.Disposed && b.Alive) return true; } return false; } }

        static bool DllOk
        {
            get { return File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Renci.SshNet.dll")); }
        }

        // ===== WebSocket =====

        public static void RunSocket(WebChannel ch, TcpClient tcp, string ip)
        {
            SshBridge bridge = null;
            tcp.ReceiveTimeout = 60000;   // 網頁每 15 秒會送 ping
            tcp.SendTimeout = 30000;
            try
            {
                if (!DllOk) { SendJson(ch, Msg("fatal", "text", "被控端缺少 Renci.SshNet.dll，請更新 RCHost。")); return; }
                while (true)
                {
                    byte[] data = ch.Receive();
                    bool text = ch.LastText;
                    if (!text)
                    {
                        if (bridge != null) bridge.Input(data);
                        continue;
                    }
                    Dictionary<string, object> m;
                    try { m = Json.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(data)); }
                    catch { continue; }
                    string t = Str(m, "t");
                    if (t == "ping") { SendJson(ch, Msg("pong")); continue; }
                    if (t == "hello")
                    {
                        SshBridge old = Find(Str(m, "id"));
                        if (old != null && old.Alive) { bridge = old; bridge.Attach(ch); continue; }
                        SendSites(ch);
                        continue;
                    }
                    if (t == "sites") { SendSites(ch); continue; }
                    if (t == "delsite") { DeleteSite(Int(m, "i", -1)); SendSites(ch); continue; }
                    if (t == "vpn") { SendJson(ch, VpnMsg()); continue; }
                    if (t == "vpnconnect")
                    {
                        WebChannel c2 = ch;
                        ThreadPool.QueueUserWorkItem(delegate
                        {
                            VpnProfile vp = VpnStore.Find(Str(m, "name"));
                            if (vp == null) { List<VpnProfile> all = VpnStore.Load(); if (all.Count > 0) vp = all[0]; }
                            string err = vp == null ? "這台電腦還沒有設定 VPN（在這台電腦的 RCClient → 連 Linux → VPN 設定）" : Vpn.Connect(vp);
                            try
                            {
                                Dictionary<string, object> r = VpnMsg();
                                if (err != null) r["error"] = err;
                                SendJson(c2, r);
                            }
                            catch { }
                        });
                        continue;
                    }
                    if (t == "connect")
                    {
                        if (bridge != null) { bridge.Close(); bridge = null; }
                        SshSite site; string pw; string err = SiteFrom(m, out site, out pw);
                        if (err != null) { SendJson(ch, Msg("err", "text", err)); continue; }
                        bridge = new SshBridge(site, pw, Int(m, "cols", 100), Int(m, "rows", 30));
                        Add(bridge);
                        bridge.Attach(ch);
                        bridge.Start();
                        continue;
                    }
                    if (bridge != null) bridge.Control(t, m);
                }
            }
            catch (Exception) { }
            finally
            {
                if (bridge != null) bridge.Detach(ch);
                ch.Dispose();
            }
        }

        static void SendSites(WebChannel ch)
        {
            List<object> list = new List<object>();
            lock (sitesLock)
            {
                List<SshSite> sites = SshStore.Load();
                for (int i = 0; i < sites.Count; i++)
                {
                    SshSite s = sites[i];
                    Dictionary<string, object> d = new Dictionary<string, object>();
                    d["i"] = i; d["name"] = s.Name; d["host"] = s.Host; d["port"] = s.Port; d["user"] = s.User;
                    d["hasPw"] = s.EncPassword.Length > 0; d["vpn"] = s.Vpn; d["autoOff"] = s.VpnAutoOff; d["label"] = s.Label;
                    list.Add(d);
                }
            }
            Dictionary<string, object> m = Msg("sites");
            m["sites"] = list;
            m["vpn"] = VpnMsg();
            SendJson(ch, m);
        }

        static void DeleteSite(int i)
        {
            lock (sitesLock)
            {
                List<SshSite> sites = SshStore.Load();
                if (i >= 0 && i < sites.Count) { sites.RemoveAt(i); SshStore.Save(sites); }
            }
        }

        /// <summary>依網頁送來的資料決定連線目標（已存的連線或新的），必要時存檔。</summary>
        static string SiteFrom(Dictionary<string, object> m, out SshSite site, out string pw)
        {
            site = null; pw = Str(m, "pw");
            lock (sitesLock)
            {
                List<SshSite> sites = SshStore.Load();
                int i = Int(m, "i", -1);
                if (i >= 0 && i < sites.Count && Str(m, "host").Length == 0)
                {
                    site = sites[i];
                    if (pw.Length == 0) pw = site.Password;
                    if (m.ContainsKey("vpn")) { site.Vpn = Str(m, "vpn"); site.VpnAutoOff = !m.ContainsKey("autoOff") || Bool(m, "autoOff"); SshStore.Save(sites); }
                    return null;
                }
                SshSite s = i >= 0 && i < sites.Count ? sites[i] : new SshSite();
                s.Name = Str(m, "name").Trim(); s.Host = Str(m, "host").Trim(); s.User = Str(m, "user").Trim();
                s.Port = Int(m, "port", 22); if (s.Port <= 0 || s.Port > 65535) s.Port = 22;
                s.Vpn = Str(m, "vpn"); s.VpnAutoOff = !m.ContainsKey("autoOff") || Bool(m, "autoOff");
                if (s.Host.Length == 0 || s.User.Length == 0) return "請填寫主機地址和帳號";
                if (Bool(m, "keepPw") && s.EncPassword.Length > 0) pw = s.Password;   // 修改設定但沒輸入新密碼：沿用記住的密碼
                else if (Bool(m, "remember")) s.Password = pw; else s.EncPassword = "";
                if (Bool(m, "save"))
                {
                    if (!sites.Contains(s)) sites.Add(s);
                    SshStore.Save(sites);
                }
                site = s;
                return null;
            }
        }

        internal static Dictionary<string, object> VpnMsg()
        {
            Dictionary<string, object> m = Msg("vpn");
            List<object> list = new List<object>();
            bool any = false;
            foreach (VpnProfile p in VpnStore.Load())
            {
                Dictionary<string, object> d = new Dictionary<string, object>();
                bool on = p.Connected; any |= on;
                d["name"] = p.Name; d["connected"] = on; d["auto"] = p.CanAuto;
                list.Add(d);
            }
            m["profiles"] = list;
            m["installed"] = list.Count > 0;
            m["connected"] = any;
            return m;
        }

        internal static Dictionary<string, object> Msg(string t, params object[] kv)
        {
            Dictionary<string, object> m = new Dictionary<string, object>();
            m["t"] = t;
            for (int i = 0; i + 1 < kv.Length; i += 2) m[(string)kv[i]] = kv[i + 1];
            return m;
        }

        internal static void SendJson(WebChannel ch, Dictionary<string, object> m)
        {
            if (ch == null) return;
            ch.SendText(Json.Serialize(m));
        }

        internal static string Str(Dictionary<string, object> m, string k) { object v; return m.TryGetValue(k, out v) && v != null ? Convert.ToString(v) : ""; }
        internal static int Int(Dictionary<string, object> m, string k, int d) { object v; if (!m.TryGetValue(k, out v) || v == null) return d; try { return Convert.ToInt32(v); } catch { return d; } }
        internal static bool Bool(Dictionary<string, object> m, string k) { object v; return m.TryGetValue(k, out v) && v is bool && (bool)v; }

        // ===== HTTP：看檔案、縮圖、上傳 =====

        /// <summary>處理 /ssh/... 的 HTTP 要求。回傳 false = 不是這裡的路徑。</summary>
        public static bool HandleHttp(Stream ns, string method, string path, Dictionary<string, string> headers)
        {
            if (!path.StartsWith("/ssh/")) return false;
            string route = path; string query = "";
            int q = path.IndexOf('?');
            if (q >= 0) { route = path.Substring(0, q); query = path.Substring(q + 1); }
            // 網頁可能是另一台電腦（入口電腦）提供的：瀏覽器上傳、預覽前會先用 OPTIONS 詢問
            if (method == "OPTIONS")
            {
                Head(ns, "204 No Content", "text/plain", 0, "Access-Control-Allow-Methods: GET, POST\r\nAccess-Control-Allow-Headers: Range, Content-Type\r\nAccess-Control-Max-Age: 600\r\n");
                return true;
            }
            Dictionary<string, string> args = ParseQuery(query);
            string id, p;
            args.TryGetValue("id", out id); args.TryGetValue("p", out p);
            SshBridge b = Find(id);
            if (b == null || b.Sftp == null || string.IsNullOrEmpty(p) || !p.StartsWith("/"))
            {
                Text(ns, "404 Not Found", "連線已結束，請重新整理頁面。");
                return true;
            }
            try
            {
                if (route == "/ssh/file" && method == "GET") SendFile(ns, b, p, args.ContainsKey("dl"), headers);
                else if (route == "/ssh/thumb" && method == "GET") SendThumb(ns, b, p);
                else if (route == "/ssh/up" && method == "POST") Upload(ns, b, p, headers);
                else Text(ns, "404 Not Found", "not found");
            }
            catch (Exception ex)
            {
                try { Text(ns, "500 Internal Server Error", ex.Message); } catch { }
            }
            return true;
        }

        static Dictionary<string, string> ParseQuery(string q)
        {
            Dictionary<string, string> d = new Dictionary<string, string>();
            foreach (string part in q.Split('&'))
            {
                if (part.Length == 0) continue;
                int e = part.IndexOf('=');
                string k = Uri.UnescapeDataString((e >= 0 ? part.Substring(0, e) : part).Replace('+', ' '));
                string v = e >= 0 ? Uri.UnescapeDataString(part.Substring(e + 1).Replace('+', ' ')) : "";
                d[k] = v;
            }
            return d;
        }

        internal static string Mime(string name)
        {
            string ext = Path.GetExtension(name).ToLowerInvariant();
            switch (ext)
            {
                case ".jpg": case ".jpeg": return "image/jpeg";
                case ".png": return "image/png";
                case ".gif": return "image/gif";
                case ".bmp": return "image/bmp";
                case ".webp": return "image/webp";
                case ".svg": return "image/svg+xml";
                case ".heic": return "image/heic";
                case ".tif": case ".tiff": return "image/tiff";
                case ".pdf": return "application/pdf";
                case ".mp4": case ".m4v": return "video/mp4";
                case ".mov": return "video/quicktime";
                case ".webm": return "video/webm";
                case ".mp3": return "audio/mpeg";
                case ".wav": return "audio/wav";
                case ".m4a": return "audio/mp4";
                case ".html": case ".htm": return "text/plain; charset=utf-8";   // 不在這個網址執行遠端的網頁
                case ".json": return "application/json; charset=utf-8";
                case ".zip": case ".gz": case ".tgz": case ".tar": case ".7z": case ".bz2": case ".xz": return "application/octet-stream";
            }
            // 其他沒有副檔名或常見的文字檔（程式碼、log、設定檔）都當成文字顯示
            string[] textExt = { "", ".txt", ".log", ".md", ".csv", ".tsv", ".py", ".c", ".h", ".cpp", ".hpp", ".cc", ".java", ".js", ".ts", ".css", ".sh", ".bash", ".zsh",
                ".csh", ".tcsh", ".yaml", ".yml", ".xml", ".ini", ".cfg", ".conf", ".toml", ".m", ".r", ".go", ".rs", ".tex", ".bib", ".out", ".err", ".dat", ".in", ".f", ".f90", ".cu", ".cs", ".rb", ".pl", ".sql", ".mk", ".cmake", ".ipynb" };
            if (Array.IndexOf(textExt, ext) >= 0) return "text/plain; charset=utf-8";
            return "application/octet-stream";
        }

        static void SendFile(Stream ns, SshBridge b, string p, bool download, Dictionary<string, string> headers)
        {
            SftpFileAttributes a = b.Sftp.GetAttributes(p);
            if (a.IsDirectory) { Text(ns, "400 Bad Request", "這是資料夾"); return; }
            long size = a.Size, start = 0, end = size - 1;
            string range; bool partial = false;
            if (headers.TryGetValue("range", out range) && range.StartsWith("bytes=") && size > 0)
            {
                string[] r = range.Substring(6).Split(',')[0].Split('-');
                long s0, e0;
                if (r[0].Length > 0 && long.TryParse(r[0], out s0)) { start = s0; if (r.Length > 1 && long.TryParse(r[1], out e0)) end = Math.Min(e0, size - 1); }
                else if (r.Length > 1 && long.TryParse(r[1], out e0)) { start = Math.Max(0, size - e0); }
                if (start > end || start >= size) { Head(ns, "416 Range Not Satisfiable", "text/plain", 0, "Content-Range: bytes */" + size + "\r\n"); return; }
                partial = true;
            }
            string name = Path.GetFileName(p);
            string disp = (download ? "attachment" : "inline") + "; filename=\"" + Ascii(name) + "\"; filename*=UTF-8''" + Uri.EscapeDataString(name);
            string mime = download ? "application/octet-stream" : Mime(name);
            // 不會執行程式的格式（PDF、影片、聲音、點陣圖）不加 sandbox：Safari 對加了 sandbox 的 PDF 只顯示一片空白
            bool inert = mime == "application/pdf" || mime.StartsWith("video/") || mime.StartsWith("audio/") || (mime.StartsWith("image/") && mime != "image/svg+xml");
            string extra = "Content-Disposition: " + disp + "\r\nAccept-Ranges: bytes\r\nX-Content-Type-Options: nosniff\r\n" + (inert ? "" : "Content-Security-Policy: sandbox\r\n");
            if (partial) extra += "Content-Range: bytes " + start + "-" + end + "/" + size + "\r\n";
            long len = size == 0 ? 0 : end - start + 1;
            Head(ns, partial ? "206 Partial Content" : "200 OK", mime, len, extra);
            if (len == 0) return;
            using (SftpFileStream fs = b.Sftp.OpenRead(p))
            {
                if (start > 0) fs.Seek(start, SeekOrigin.Begin);
                byte[] buf = new byte[64 * 1024];
                long left = len;
                while (left > 0)
                {
                    int n = fs.Read(buf, 0, (int)Math.Min(buf.Length, left));
                    if (n <= 0) break;
                    ns.Write(buf, 0, n);
                    left -= n;
                }
            }
            ns.Flush();
        }

        static string Ascii(string s)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char c in s) sb.Append(c >= 32 && c < 127 && c != '"' && c != '\\' ? c : '_');
            return sb.ToString();
        }

        // 縮圖快取：路徑 + 修改時間 + 大小 → JPEG
        static readonly Dictionary<string, byte[]> thumbs = new Dictionary<string, byte[]>();
        static readonly LinkedList<string> thumbOrder = new LinkedList<string>();
        static readonly SemaphoreSlim thumbGate = new SemaphoreSlim(3);

        static void SendThumb(Stream ns, SshBridge b, string p)
        {
            SftpFileAttributes a = b.Sftp.GetAttributes(p);
            string key = b.Site.Host + "|" + p + "|" + a.LastWriteTimeUtc.Ticks + "|" + a.Size;
            byte[] jpg = null;
            lock (thumbs) thumbs.TryGetValue(key, out jpg);
            if (jpg == null)
            {
                if (a.Size > 60L * 1024 * 1024) { Text(ns, "415 Unsupported Media Type", "too large"); return; }
                thumbGate.Wait();
                try
                {
                    MemoryStream ms = new MemoryStream();
                    using (SftpFileStream fs = b.Sftp.OpenRead(p)) fs.CopyTo(ms);
                    ms.Position = 0;
                    jpg = MakeThumb(ms, 320);
                }
                catch { jpg = null; }
                finally { thumbGate.Release(); }
                if (jpg == null) { Text(ns, "415 Unsupported Media Type", "cannot decode"); return; }
                lock (thumbs)
                {
                    if (!thumbs.ContainsKey(key)) { thumbs[key] = jpg; thumbOrder.AddLast(key); }
                    while (thumbOrder.Count > 600) { thumbs.Remove(thumbOrder.First.Value); thumbOrder.RemoveFirst(); }
                }
            }
            Head(ns, "200 OK", "image/jpeg", jpg.Length, "Cache-Control: private, max-age=600\r\n");
            ns.Write(jpg, 0, jpg.Length);
            ns.Flush();
        }

        static byte[] MakeThumb(Stream src, int max)
        {
            using (Image img = Image.FromStream(src, false, false))
            {
                // 依 EXIF 方向轉正（手機照片）
                try
                {
                    foreach (PropertyItem pi in img.PropertyItems)
                        if (pi.Id == 0x0112 && pi.Value != null && pi.Value.Length >= 2)
                        {
                            int o = pi.Value[0] | (pi.Value[1] << 8);
                            RotateFlipType rf = o == 3 ? RotateFlipType.Rotate180FlipNone : o == 6 ? RotateFlipType.Rotate90FlipNone : o == 8 ? RotateFlipType.Rotate270FlipNone : RotateFlipType.RotateNoneFlipNone;
                            if (rf != RotateFlipType.RotateNoneFlipNone) img.RotateFlip(rf);
                        }
                }
                catch { }
                double s = Math.Min(1.0, (double)max / Math.Max(img.Width, img.Height));
                int w = Math.Max(1, (int)(img.Width * s)), h = Math.Max(1, (int)(img.Height * s));
                using (Bitmap bm = new Bitmap(w, h))
                {
                    using (Graphics g = Graphics.FromImage(bm))
                    {
                        g.Clear(Color.White);
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(img, 0, 0, w, h);
                    }
                    ImageCodecInfo jpeg = null;
                    foreach (ImageCodecInfo c in ImageCodecInfo.GetImageEncoders()) if (c.MimeType == "image/jpeg") jpeg = c;
                    EncoderParameters ep = new EncoderParameters(1);
                    ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 80L);
                    using (MemoryStream o = new MemoryStream()) { bm.Save(o, jpeg, ep); return o.ToArray(); }
                }
            }
        }

        static void Upload(Stream ns, SshBridge b, string p, Dictionary<string, string> headers)
        {
            string cl; long len;
            if (!headers.TryGetValue("content-length", out cl) || !long.TryParse(cl, out len) || len < 0) { Text(ns, "411 Length Required", "need length"); return; }
            using (SftpFileStream fs = b.Sftp.Open(p, FileMode.Create, FileAccess.Write))
            {
                byte[] buf = new byte[64 * 1024];
                long left = len;
                while (left > 0)
                {
                    int n = ns.Read(buf, 0, (int)Math.Min(buf.Length, left));
                    if (n <= 0) throw new IOException("上傳中斷");
                    fs.Write(buf, 0, n);
                    left -= n;
                }
            }
            Text(ns, "200 OK", "ok");
        }

        // Access-Control-Allow-Origin: * 不會放寬權限：這裡不用 cookie，沒有連線代號（128 位元亂數）什麼都讀不到
        static void Head(Stream ns, string status, string type, long len, string extra)
        {
            byte[] h = Encoding.UTF8.GetBytes("HTTP/1.1 " + status + "\r\nContent-Type: " + type + "\r\nContent-Length: " + len +
                "\r\n" + (extra.Contains("Cache-Control") ? "" : "Cache-Control: no-store\r\n") + extra + "Access-Control-Allow-Origin: *\r\nConnection: close\r\n\r\n");
            ns.Write(h, 0, h.Length);
        }

        static void Text(Stream ns, string status, string msg)
        {
            byte[] b = Encoding.UTF8.GetBytes(msg);
            Head(ns, status, "text/plain; charset=utf-8", b.Length, "");
            ns.Write(b, 0, b.Length);
            ns.Flush();
        }
    }

    /// <summary>一個 SSH 連線（終端機 + 檔案）。網頁斷線（例如 iPad 切到別的 App）後保留 15 分鐘，回來時接續。</summary>
    class SshBridge
    {
        public readonly string Id;
        public readonly SshSite Site;
        readonly string password;
        int cols, rows;
        SshClient ssh;
        ShellStream shell;
        object channel;
        public SftpClient Sftp;
        WebChannel ch;
        readonly object chLock = new object();
        readonly object sendLock = new object();
        public volatile bool Disposed;
        volatile bool ready;
        Timer expire;
        System.Threading.Timer watch;
        int shellPid;
        string lastCwd = "", home = "";
        // 最近的終端機輸出（重新接上時重播）
        readonly MemoryStream replay = new MemoryStream();
        const int ReplayMax = 256 * 1024;
        // 等網頁回答的問題（主機金鑰、驗證碼）
        string answer; readonly AutoResetEvent answered = new AutoResetEvent(false);

        public SshBridge(SshSite site, string pw, int cols, int rows)
        {
            byte[] r = new byte[16];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create()) rng.GetBytes(r);
            Id = BitConverter.ToString(r).Replace("-", "").ToLowerInvariant();
            Site = site; password = pw ?? "";
            this.cols = Math.Max(20, Math.Min(500, cols)); this.rows = Math.Max(5, Math.Min(200, rows));
        }

        public bool Alive { get { return !Disposed; } }

        public void Attach(WebChannel c)
        {
            lock (chLock)
            {
                ch = c;
                if (expire != null) { expire.Dispose(); expire = null; }
            }
            Dictionary<string, object> m = SshWeb.Msg("attached", "id", Id, "label", Site.Label, "ready", ready, "cwd", lastCwd, "home", home);
            Send(m);
            if (ready)
            {
                byte[] b;
                lock (replay) b = replay.ToArray();
                if (b.Length > 0) try { c.Send(b); } catch { }
            }
        }

        public void Detach(WebChannel c)
        {
            lock (chLock)
            {
                if (ch != c) return;
                ch = null;
                if (Disposed) return;
                if (expire != null) expire.Dispose();
                expire = new Timer(delegate { Close(); }, null, TimeSpan.FromMinutes(15), TimeSpan.FromMilliseconds(-1));
            }
        }

        void Send(Dictionary<string, object> m)
        {
            WebChannel c = ch;
            if (c == null) return;
            try { SshWeb.SendJson(c, m); } catch { }
        }

        void Say(string text, string level) { Send(SshWeb.Msg("status", "text", text, "level", level)); }

        public void Start()
        {
            Thread t = new Thread(Connect);
            t.IsBackground = true; t.Name = "ssh-web";
            t.Start();
        }

        void Connect()
        {
            try
            {
                // 這台主機要先連 VPN：沒連就自動幫忙連；自動連不上就請網頁處理（到遠端桌面操作），程式繼續等
                VpnProfile vp = VpnStore.Find(Site.Vpn);
                if (Site.Vpn.Length > 0 && vp == null) Say("找不到 VPN 設定「" + Site.Vpn + "」，直接連線。", "warn");
                if (vp != null && !vp.Connected)
                {
                    Say("這台主機需要 VPN（" + vp.Name + "），正在這台電腦上自動連線…", "warn");
                    string err = Vpn.Connect(vp);
                    RemoteControl.Log.Write("網頁版 Linux：自動連 VPN「" + vp.Name + "」" + (err == null ? "成功" : "失敗：" + err.Replace("\r\n", " ")));
                    if (err != null && !vp.Connected)
                    {
                        Send(SshWeb.Msg("needvpn", "name", vp.Name, "text", err));
                        Say(err, "warn");
                        DateTime end = DateTime.UtcNow.AddMinutes(5);
                        while (!Disposed && DateTime.UtcNow < end && !vp.Connected) Thread.Sleep(1000);
                    }
                    if (Disposed) return;
                    if (!vp.Connected) throw new Exception("等了 5 分鐘 VPN 還是沒有連線。");
                    Say("VPN 已連線，繼續登入…", "ok");
                    WaitReachable(30);
                }
                if (vp != null && vpnHeld == null) { vpnHeld = vp; Vpn.Acquire(vp); }
                if (!Reachable(4000))
                {
                    if (vp != null && vp.Connected && WaitReachable(20)) { }
                    else throw new Exception("連不到 " + Site.Host + ":" + Site.Port + "。" + (vp == null ? "若這台主機要先連學校 / 公司 VPN，請在連線設定選擇 VPN。" : "請確認地址、埠是否正確。"));
                }
                if (Disposed) return;
                Say("正在登入 " + Site.User + "@" + Site.Host + " …", "info");
                SshClient c = new SshClient(MakeInfo());
                c.HostKeyReceived += CheckHostKey;
                c.KeepAliveInterval = TimeSpan.FromSeconds(30);
                c.Connect();
                if (Disposed) { c.Dispose(); return; }
                ssh = c;
                ShellStream s = c.CreateShellStream("xterm-256color", (uint)cols, (uint)rows, 0, 0, 65536);
                FieldInfo fi = typeof(ShellStream).GetField("_channel", BindingFlags.Instance | BindingFlags.NonPublic);
                channel = fi != null ? fi.GetValue(s) : null;
                s.DataReceived += delegate (object o, ShellDataEventArgs e) { Output(e.Data); };
                shell = s;
                try
                {
                    SftpClient f = new SftpClient(MakeInfo());
                    f.HostKeyReceived += delegate (object o, HostKeyEventArgs e) { e.CanTrust = SshStore.KnownFingerprint(Site.Host, Site.Port, e.HostKeyName) == "SHA256:" + e.FingerPrintSHA256; };
                    f.KeepAliveInterval = TimeSpan.FromSeconds(30);
                    f.Connect();
                    Sftp = f;
                    home = f.WorkingDirectory ?? "";
                }
                catch (Exception ex) { Say("檔案欄無法連線：" + ex.Message, "warn"); }
                ready = true;
                Send(SshWeb.Msg("ready", "id", Id, "home", home, "label", Site.Label));
                watch = new System.Threading.Timer(delegate { Watch(); }, null, 1000, 1000);
                FindShellPid();
            }
            catch (Exception ex)
            {
                if (Disposed) return;
                string msg = ex.Message;
                if (ex is SshAuthenticationException)
                {
                    msg = "登入被拒絕：帳號或密碼錯誤（" + ex.Message + "）";
                    if (Site.Vpn.Length == 0) msg += "。若這台主機只接受學校 / 公司網路登入，請在連線設定選擇要先連的 VPN。";
                }
                else if (ex is SshConnectionException && ex.Message.IndexOf("host key", StringComparison.OrdinalIgnoreCase) >= 0) msg = "已取消：沒有信任這台主機的金鑰。";
                Send(SshWeb.Msg("failed", "text", msg));
                Close();
            }
        }

        bool Reachable(int ms)
        {
            try
            {
                using (TcpClient t = new TcpClient())
                {
                    IAsyncResult ar = t.BeginConnect(Site.Host, Site.Port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(ms)) return false;
                    t.EndConnect(ar);
                    return true;
                }
            }
            catch { return false; }
        }

        bool WaitReachable(int seconds)
        {
            DateTime end = DateTime.UtcNow.AddSeconds(seconds);
            while (!Disposed)
            {
                if (Reachable(3000)) return true;
                if (DateTime.UtcNow > end) return false;
                Thread.Sleep(1000);
            }
            return false;
        }

        ConnectionInfo MakeInfo()
        {
            PasswordAuthenticationMethod pa = new PasswordAuthenticationMethod(Site.User, password);
            KeyboardInteractiveAuthenticationMethod ka = new KeyboardInteractiveAuthenticationMethod(Site.User);
            ka.AuthenticationPrompt += delegate (object o, AuthenticationPromptEventArgs e)
            {
                foreach (AuthenticationPrompt p in e.Prompts)
                {
                    if (p.Request.IndexOf("assword", StringComparison.OrdinalIgnoreCase) >= 0 || p.Request.IndexOf("密碼", StringComparison.Ordinal) >= 0 || p.Request.IndexOf("\u5bc6\u7801", StringComparison.Ordinal) >= 0)
                        p.Response = password;
                    else
                        p.Response = Ask("text", ((e.Instruction ?? "").Trim() + "\n" + p.Request).Trim(), !p.IsEchoed) ?? "";
                }
            };
            ConnectionInfo info = new ConnectionInfo(Site.Host, Site.Port, Site.User, pa, ka);
            info.Timeout = TimeSpan.FromSeconds(20);
            info.Encoding = new UTF8Encoding(false);
            return info;
        }

        string Ask(string kind, string text, bool secret)
        {
            answer = null;
            answered.Reset();
            Send(SshWeb.Msg("prompt", "kind", kind, "text", text, "secret", secret));
            answered.WaitOne(TimeSpan.FromMinutes(5));
            return answer;
        }

        void CheckHostKey(object sender, HostKeyEventArgs e)
        {
            string fp = "SHA256:" + e.FingerPrintSHA256;
            string known = SshStore.KnownFingerprint(Site.Host, Site.Port, e.HostKeyName);
            if (known == fp) { e.CanTrust = true; return; }
            string text = known == null
                ? "第一次連線到這台主機，請確認它的身分：\n" + Site.Host + ":" + Site.Port + "\n" + e.HostKeyName + "\n" + fp + "\n\n確定要連線並記住這台主機嗎？"
                : "⚠ 警告：這台主機的金鑰和上次不同！\n可能是主機重裝過，也可能有人在冒充這台主機（竊聽密碼）。若不確定，請按「取消」並詢問主機管理員。\n\n上次：" + known + "\n這次：" + fp + "\n\n仍要連線並更新記錄嗎？";
            bool ok = Ask(known == null ? "hostkey" : "hostkey-changed", text, false) == "yes";
            if (ok) SshStore.Remember(Site.Host, Site.Port, e.HostKeyName, fp);
            e.CanTrust = ok;
        }

        void Output(byte[] data)
        {
            lock (replay)
            {
                replay.Write(data, 0, data.Length);
                if (replay.Length > ReplayMax * 2)
                {
                    byte[] all = replay.ToArray();
                    replay.SetLength(0);
                    replay.Write(all, all.Length - ReplayMax, ReplayMax);
                }
            }
            WebChannel c = ch;
            if (c != null) try { c.Send(data); } catch { }
        }

        public void Input(byte[] data)
        {
            ShellStream s = shell;
            if (s == null) return;
            try { lock (sendLock) { s.Write(data, 0, data.Length); s.Flush(); } } catch { }
        }

        public void Control(string t, Dictionary<string, object> m)
        {
            if (t == "answer") { answer = SshWeb.Str(m, "value"); answered.Set(); return; }
            if (t == "resize") { cols = SshWeb.Int(m, "cols", cols); rows = SshWeb.Int(m, "rows", rows); Resize(); return; }
            if (t == "close") { Close(); return; }
            if (t == "ls" || t == "mkdir" || t == "rm" || t == "rename" || t == "stat")
            {
                Dictionary<string, object> mm = m;
                ThreadPool.QueueUserWorkItem(delegate { FileOp(t, mm); });
            }
        }

        void Resize()
        {
            object c = channel;
            if (c == null) return;
            try
            {
                MethodInfo mi = c.GetType().GetMethod("SendWindowChangeRequest", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (mi == null) foreach (Type it in c.GetType().GetInterfaces()) { mi = it.GetMethod("SendWindowChangeRequest"); if (mi != null) break; }
                if (mi != null) mi.Invoke(c, new object[] { (uint)Math.Max(20, cols), (uint)Math.Max(5, rows), (uint)0, (uint)0 });
            }
            catch { }
        }

        void FileOp(string t, Dictionary<string, object> m)
        {
            SftpClient f = Sftp;
            string p = SshWeb.Str(m, "p");
            Dictionary<string, object> r = SshWeb.Msg(t, "p", p, "req", SshWeb.Int(m, "req", 0));
            try
            {
                if (f == null) throw new Exception("檔案欄沒有連線");
                if (t == "ls")
                {
                    if (p.Length == 0) p = home.Length > 0 ? home : "/";
                    string full = f.GetAttributes(p).IsDirectory ? p : "/";
                    List<object> items = new List<object>();
                    foreach (ISftpFile x in f.ListDirectory(full))
                    {
                        if (x.Name == "." || x.Name == "..") continue;
                        bool dir = x.IsDirectory;
                        if (x.IsSymbolicLink) { try { dir = f.GetAttributes(x.FullName).IsDirectory; } catch { } }
                        Dictionary<string, object> d = new Dictionary<string, object>();
                        d["n"] = x.Name; d["d"] = dir; d["s"] = x.Length; d["l"] = x.IsSymbolicLink;
                        d["m"] = (long)(x.LastWriteTimeUtc - new DateTime(1970, 1, 1)).TotalSeconds;
                        items.Add(d);
                    }
                    r["p"] = full; r["items"] = items;
                }
                else if (t == "mkdir") f.CreateDirectory(p);
                else if (t == "rename") f.RenameFile(p, SshWeb.Str(m, "to"));
                else if (t == "rm") Delete(f, p);
                else if (t == "stat")
                {
                    SftpFileAttributes a = f.GetAttributes(p);
                    r["exists"] = true; r["d"] = a.IsDirectory; r["s"] = a.Size;
                }
            }
            catch (SftpPathNotFoundException) { if (t == "stat") r["exists"] = false; else r["err"] = "找不到：" + p; }
            catch (SftpPermissionDeniedException) { r["err"] = "沒有權限：" + p; }
            catch (Exception ex) { r["err"] = ex.Message; }
            Send(r);
        }

        static void Delete(SftpClient f, string p)
        {
            SftpFileAttributes a = f.GetAttributes(p);
            if (a.IsDirectory && !a.IsSymbolicLink)
            {
                foreach (ISftpFile x in f.ListDirectory(p))
                    if (x.Name != "." && x.Name != "..") Delete(f, x.FullName);
                f.DeleteDirectory(p);
            }
            else f.DeleteFile(p);
        }

        // ===== 跟著終端機的資料夾（跟 RCClient 一樣：在主機上跑一個小迴圈，有變才送回來）=====

        void Watch()
        {
            if (Disposed) return;
            SshClient c = ssh;
            if (c == null || !c.IsConnected || !ChannelOpen())
            {
                Send(SshWeb.Msg("closed", "text", "連線已結束"));
                Close();
            }
        }

        bool ChannelOpen()
        {
            object c = channel;
            if (c == null) return true;
            try
            {
                foreach (Type it in c.GetType().GetInterfaces())
                {
                    PropertyInfo pi = it.GetProperty("IsOpen");
                    if (pi != null) return (bool)pi.GetValue(c, null);
                }
            }
            catch { }
            return true;
        }

        void FindShellPid()
        {
            for (int attempt = 0; attempt < 8 && !Disposed; attempt++)
            {
                Thread.Sleep(attempt == 0 ? 400 : 1000);
                try
                {
                    using (SshCommand cmd = ssh.CreateCommand("ps -u `id -u` -o pid=,etimes=,tty=,comm="))
                    {
                        cmd.CommandTimeout = TimeSpan.FromSeconds(8);
                        string outp = cmd.Execute() ?? "";
                        int best = 0; long bestAge = long.MaxValue;
                        foreach (string line in outp.Split('\n'))
                        {
                            string[] f = line.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                            if (f.Length < 4 || !f[2].StartsWith("pts/")) continue;
                            string comm = f[3].TrimStart('-');
                            if (comm != "bash" && comm != "zsh" && comm != "sh" && comm != "fish" && comm != "tcsh" && comm != "csh" && comm != "ksh" && comm != "dash") continue;
                            int pid; long age;
                            if (int.TryParse(f[0], out pid) && long.TryParse(f[1], out age) && age < bestAge) { best = pid; bestAge = age; }
                        }
                        if (best > 0) { shellPid = best; WatchCwd(best); return; }
                    }
                }
                catch { }
            }
        }

        void WatchCwd(int pid)
        {
            SshClient c = ssh;
            Thread t = new Thread(delegate ()
            {
                SshCommand cmd = null;
                try
                {
                    string script = "o=; while d=`readlink /proc/" + pid + "/cwd`; do if [ \"$d\" != \"$o\" ]; then echo \"$d\"; o=$d; fi; sleep 0.25 2>/dev/null || sleep 1; done";
                    cmd = c.CreateCommand("sh -c '" + script + "'");
                    IAsyncResult ar = cmd.BeginExecute();
                    using (StreamReader r = new StreamReader(cmd.OutputStream, new UTF8Encoding(false)))
                    {
                        while (!Disposed && c.IsConnected && !ar.IsCompleted)
                        {
                            string line = r.ReadLine();
                            if (line == null) { Thread.Sleep(50); continue; }
                            line = line.Trim();
                            if (!line.StartsWith("/")) continue;
                            lastCwd = line;
                            Send(SshWeb.Msg("cwd", "p", line));
                        }
                    }
                }
                catch { }
                finally { try { if (cmd != null) { cmd.CancelAsync(); cmd.Dispose(); } } catch { } }
            });
            t.IsBackground = true; t.Name = "ssh-web-cwd";
            t.Start();
        }

        VpnProfile vpnHeld;   // 這個連線用的 VPN（結束時釋放，可能自動中斷）

        public void Close()
        {
            if (Disposed) return;
            Disposed = true;
            if (vpnHeld != null)
            {
                Vpn.Release(vpnHeld, Site.VpnAutoOff, delegate (string msg) { RemoteControl.Log.Write("網頁版 Linux：" + msg); });
                vpnHeld = null;
            }
            SshWeb.Remove(this);
            answered.Set();
            try { if (watch != null) watch.Dispose(); } catch { }
            lock (chLock) { if (expire != null) { expire.Dispose(); expire = null; } }
            ShellStream s = shell; shell = null;
            SshClient c = ssh; ssh = null;
            SftpClient f = Sftp; Sftp = null;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { if (s != null) s.Dispose(); } catch { }
                try { if (c != null) { c.Disconnect(); c.Dispose(); } } catch { }
                try { if (f != null) { f.Disconnect(); f.Dispose(); } } catch { }
            });
        }
    }
}
