// 網路紀錄（兩端共用）：連線時每 10 秒記一行，用來判斷「卡」是卡在哪一段。
// 控制端量到的結果也會傳回被控端，兩邊的紀錄都在被控端的 network.log。
using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace RemoteControl
{
    static class NetLog
    {
        const long MaxBytes = 2 * 1024 * 1024;      // 約可記 20 小時以上的連線；超過就換新檔，保留一份舊的
        static readonly object l = new object();
        public static string Dir = AppDomain.CurrentDomain.BaseDirectory;
        public static string FilePath { get { return Path.Combine(Dir, "network.log"); } }

        public static void Write(string s)
        {
            try
            {
                lock (l)
                {
                    string p = FilePath;
                    if (File.Exists(p) && new FileInfo(p).Length > MaxBytes)
                    {
                        string old = p + ".old";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(p, old);
                    }
                    File.AppendAllText(p, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + s + "\r\n", Encoding.UTF8);
                }
            }
            catch { }
        }

        /// <summary>對方傳來的文字：去掉換行等控制字元並限制長度，才寫進紀錄。</summary>
        public static string Clean(string s)
        {
            if (s.Length > 500) s = s.Substring(0, 500);
            StringBuilder b = new StringBuilder(s.Length);
            foreach (char c in s) b.Append(char.IsControl(c) ? ' ' : c);
            return b.ToString();
        }

        public static void Open()
        {
            try
            {
                if (!File.Exists(FilePath)) File.WriteAllText(FilePath, "", Encoding.UTF8);
                Process.Start("notepad.exe", "\"" + FilePath + "\"");
            }
            catch { }
        }

        /// <summary>實際上網的網路卡（有預設閘道的那張，不含 Tailscale）。找不到回傳 null。</summary>
        public static NetworkInterface Uplink(out IPAddress gateway)
        {
            gateway = null;
            try
            {
                foreach (NetworkInterface n in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    if (n.Description.IndexOf("Tailscale", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    foreach (GatewayIPAddressInformation g in n.GetIPProperties().GatewayAddresses)
                        if (g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)) { gateway = g.Address; return n; }
                }
            }
            catch { }
            return null;
        }

        /// <summary>Tailscale 目前走直連還是中繼。不是 Tailscale 連線或查不到時回傳「路徑不明」。</summary>
        public static string TailscalePath(string ip)
        {
            try
            {
                string exe = Path.Combine(Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale.exe");
                if (!File.Exists(exe)) return "路徑不明";
                ProcessStartInfo si = new ProcessStartInfo(exe, "status");
                si.UseShellExecute = false; si.CreateNoWindow = true; si.RedirectStandardOutput = true;
                using (Process p = Process.Start(si))
                {
                    StringBuilder sb = new StringBuilder();
                    p.OutputDataReceived += delegate (object o, DataReceivedEventArgs e) { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                    p.BeginOutputReadLine();
                    if (!p.WaitForExit(3000)) { try { p.Kill(); } catch { } return "路徑不明"; }
                    p.WaitForExit();
                    string all;
                    lock (sb) all = sb.ToString();
                    return ParsePath(all, ip);
                }
            }
            catch { return "路徑不明"; }
        }

        public static string ParsePath(string status, string ip)
        {
            foreach (string line in status.Split('\n'))
            {
                if (!line.StartsWith(ip + " ")) continue;
                Match d = Regex.Match(line, @"\bdirect (\S+)");
                if (d.Success)
                    return Regex.IsMatch(d.Groups[1].Value, @"^(192\.168\.|10\.|172\.(1[6-9]|2\d|3[01])\.)") ? "直連（內網位址）" : "直連";
                Match r = Regex.Match(line, "\\brelay \"([^\"]*)\"");
                if (r.Success) return "中繼 " + r.Groups[1].Value;
            }
            return "路徑不明";
        }
    }

    /// <summary>整台電腦的網路用量（包含其他程式），用來分辨是不是別的程式在吃頻寬。</summary>
    class UplinkMeter
    {
        string id;
        long rx, tx;
        readonly Stopwatch sw = Stopwatch.StartNew();

        /// <summary>從上次呼叫到現在的平均用量。第一次呼叫只建立基準。</summary>
        public string Sample()
        {
            IPAddress gw;
            NetworkInterface n = NetLog.Uplink(out gw);
            if (n == null) { id = null; return "沒有網路"; }
            try
            {
                IPInterfaceStatistics s = n.GetIPStatistics();
                double secs = Math.Max(0.5, sw.Elapsed.TotalSeconds);
                string kind = n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Wi-Fi" : "有線";
                string res = id == n.Id && s.BytesReceived >= rx && s.BytesSent >= tx
                    ? string.Format("整台電腦 下載 {0:0} / 上傳 {1:0} KB/秒（{2} {3} Mbps）", (s.BytesReceived - rx) / 1024.0 / secs, (s.BytesSent - tx) / 1024.0 / secs, kind, n.Speed / 1000000)
                    : "整台電腦 量測中";
                id = n.Id; rx = s.BytesReceived; tx = s.BytesSent;
                sw.Restart();
                return res;
            }
            catch { id = null; return "整台電腦 讀不到"; }
        }
    }

    class PingStat
    {
        readonly string name;
        long sum, max;
        int ok, lost;
        public PingStat(string name) { this.name = name; }

        /// <summary>這段時間是不是明顯不順（完全沒回應的不算：有些路由器、電腦本來就不回 ping）。</summary>
        public bool Bad(int limitMs) { return ok > 0 && (sum / ok > limitMs || lost * 5 >= ok + lost); }
        public long Average { get { return ok > 0 ? sum / ok : -1; } }

        public void Probe(string target)
        {
            if (string.IsNullOrEmpty(target)) { lost++; return; }
            try
            {
                using (Ping p = new Ping())
                {
                    PingReply r = p.Send(target, 1500);
                    if (r.Status == IPStatus.Success) { ok++; sum += r.RoundtripTime; max = Math.Max(max, r.RoundtripTime); }
                    else lost++;
                }
            }
            catch { lost++; }
        }

        /// <summary>回傳這段時間的結果並歸零。</summary>
        public string Take()
        {
            string s = ok == 0 ? name + " 沒回應" : name + " " + sum / ok + "（最慢 " + max + "）ms" + (lost > 0 ? " 掉 " + lost + "/" + (ok + lost) : "");
            sum = max = 0; ok = lost = 0;
            return s;
        }
    }

    /// <summary>控制端：連線時每 2 秒量一次延遲，每 10 秒記一行；斷線後再記 30 秒，方便比較。</summary>
    class ClientNetMonitor
    {
        static int generation;
        readonly string host;
        readonly Func<string> stats;       // 這 10 秒的畫面統計
        readonly Action<string> send;      // 傳回被控端
        volatile bool disconnected;
        /// <summary>每 10 秒回報一次哪一段網路慢：0 良好、1 這台電腦到路由器、2 這邊的對外網路、3 到遠端的路上或遠端那邊；第二個數字是到遠端的延遲（ms，-1 = 不知道）。</summary>
        public Action<int, long> Verdict;
        readonly int gen = Interlocked.Increment(ref generation);

        public ClientNetMonitor(string addr, Func<string> stats, Action<string> send)
        {
            int c = addr.LastIndexOf(':');
            host = (c > 0 && addr.IndexOf(':') == c ? addr.Substring(0, c) : addr).Trim();
            this.stats = stats; this.send = send;
        }

        public void Start()
        {
            Thread t = new Thread(Run, 256 * 1024);
            t.IsBackground = true;
            t.Start();
        }

        public void Disconnected() { disconnected = true; }

        public void Mark()
        {
            Emit("控制端 ★★★ 使用者標記：現在很卡 ★★★");
        }

        void Emit(string s)
        {
            NetLog.Write(s);
            if (!disconnected) send(s);
        }

        void Run()
        {
            try
            {
                PingStat router = new PingStat("路由器"), net = new PingStat("外網"), home = new PingStat("被控端");
                UplinkMeter meter = new UplinkMeter();
                meter.Sample();
                int after = 0, n = 0;
                string path = "";
                while (after < 3 && gen == Thread.VolatileRead(ref generation))
                {
                    bool offAtStart = disconnected;
                    Stopwatch w = Stopwatch.StartNew();
                    for (int i = 0; i < 5; i++)
                    {
                        IPAddress gw;
                        NetLog.Uplink(out gw);
                        router.Probe(gw == null ? null : gw.ToString());
                        net.Probe("1.1.1.1");
                        home.Probe(host);
                        int wait = (i + 1) * 2000 - (int)w.ElapsedMilliseconds;
                        if (wait > 0) Thread.Sleep(wait);
                    }
                    if (n++ % 6 == 0) path = NetLog.TailscalePath(host);
                    int where = router.Bad(30) ? 1 : net.Bad(120) ? 2 : home.Bad(150) ? 3 : 0;
                    Action<int, long> vd = Verdict;
                    if (vd != null && !disconnected) try { vd(where, home.Average); } catch { }
                    Emit((offAtStart ? "控制端（已斷線） | " : "控制端 | ") + router.Take() + " | " + net.Take() + " | " + home.Take() + " | " + stats() + " | " + meter.Sample() + " | " + path);
                    if (offAtStart) after++;
                }
            }
            catch (Exception ex) { NetLog.Write("控制端網路紀錄停止: " + ex.Message); }
        }
    }
}
