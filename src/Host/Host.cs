// 被控端：背景執行，無視窗。閒置時只開著一個監聽埠，有人連上才開始截圖。
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace RemoteControl
{
    static class HostProgram
    {
        public static string Dir = AppDomain.CurrentDomain.BaseDirectory;
        /// <summary>這是登入前被控端（由服務以系統身分啟動，見 LogonService.cs）：只提供畫面和輸入。</summary>
        public static bool Agent;
        static System.Threading.Timer logTimer;   // 定期清理連線紀錄（保留參考，避免被回收）
        public static string ConfigPath { get { return Path.Combine(Dir, "host.ini"); } }

        [STAThread]
        static void Main(string[] args)
        {
            Dpi.Enable();
            if (args.Length > 0 && args[0] == "--service") { LogonService.RunService(); return; }
            if (args.Length > 0 && args[0] == "--agent") { LogonService.RunAgent(); return; }
            if (args.Length > 0 && args[0] == "--remove-service") { if (LogonService.Installed) LogonService.Uninstall(); return; }   // 解除安裝用
            if (args.Length > 0 && args[0].Equals("--autostart", StringComparison.OrdinalIgnoreCase))
            {
                // 安裝程式用：RCHost.exe --autostart on|off
                string note = Autostart.Set(!(args.Length > 1 && args[1].Equals("off", StringComparison.OrdinalIgnoreCase)));
                if (note != null) MessageBox.Show(note, "Remote Control", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (args.Length > 0 && args[0].Equals("--restore-display", StringComparison.OrdinalIgnoreCase))
            {
                // 解除安裝用：RCHost 若在黑屏中被強制結束，把螢幕顏色、亮度、游標還原
                Gamma.RestoreAfterCrash();
                Gamma.FixIfDark();
                Brightness.RestoreAfterCrash();
                Native.RestoreCursorsForce();
                DefaultMic.RestoreAfterCrash();
                return;
            }
            bool setup = args.Length > 0 && args[0].Equals("--setup", StringComparison.OrdinalIgnoreCase);
            if (setup || !File.Exists(ConfigPath))
            {
                Application.EnableVisualStyles();
                Application.Run(new SetupForm());
                if (setup) return;
            }

            bool created;
            Single = new Mutex(true, "Local\\RemoteControlHost_Single", out created);
            if (!created)
            {
                // 可能是「修改密碼後重新啟動」，舊的程式正在結束：最多等 5 秒
                try { if (!Single.WaitOne(5000)) return; }
                catch (AbandonedMutexException) { }
            }
            // 萬一上次異常結束時游標還是透明的，先還原
            Native.RestoreCursorsForce();
            Brightness.RestoreAfterCrash();
            Gamma.RestoreAfterCrash();
            Gamma.FixIfDark();
            Gamma.StartWatchdog();
            DefaultMic.RestoreAfterCrash();
            DisplayMode.RestoreAfterCrash();

            HostConfig cfg;
            try { cfg = HostConfig.Load(ConfigPath); }
            catch (Exception ex) { Log.Write("讀取設定失敗: " + ex.Message); return; }
            // 連線紀錄：啟動時與之後每 6 小時刪掉超過保留天數的部分
            logTimer = new System.Threading.Timer(delegate { Log.Prune(); }, null, 0, 6 * 3600 * 1000);

            HostServer server = new HostServer(cfg);
            Thread t = new Thread(server.Run);
            t.IsBackground = true;
            t.Start();
            Thread sync = new Thread(delegate () { LogonService.SyncIfNeeded(cfg); });
            sync.IsBackground = true;
            sync.Start();

            // 自動更新：剛才在黑屏待命時被更新，就回到黑屏
            try
            {
                string rs = Updater.ResumeStandbyFlag;
                if (File.Exists(rs))
                {
                    bool fresh = (DateTime.Now - File.GetLastWriteTime(rs)).TotalMinutes < 10;
                    File.Delete(rs);
                    if (fresh) { Log.Write("自動更新完成，回到黑屏待命"); PrivacyOverlay.EnterStandbyBlack(); }
                }
            }
            catch { }
            Updater.CanInstall = delegate { return !server.HasSession && !SshWeb.Busy; };
            Updater.InStandby = delegate { return PrivacyOverlay.IsOn && PrivacyOverlay.ExitOnLocalInput; };
            Updater.Start();

            // 新式待機的電腦螢幕一關就會待機斷線：請 Windows 不要因閒置關螢幕/睡眠（改用黑屏待命）
            Native.KeepAwake();
            LockBlack.Init();
            Application.EnableVisualStyles();
            Application.Run(new TrayContext(server, cfg));
        }

        public static Mutex Single;

        /// <summary>重新啟動自己（修改密碼後讓新設定生效）。須在主執行緒呼叫。</summary>
        public static void Restart(HostServer server)
        {
            server.StopListening();
            DisplayMode.Restore("被控端重新啟動");
            PrivacyOverlay.Hide();
            try { Single.ReleaseMutex(); } catch { }
            Process.Start(Application.ExecutablePath);
            Environment.Exit(0);
        }
    }

    static class Log
    {
        static readonly object l = new object();
        /// <summary>連線紀錄保留天數（host.ini 可用 LogDays=天數 修改，0 = 不自動刪除）。</summary>
        public static int KeepDays = 5;
        static DateTime lastPrune = DateTime.MinValue;

        public static void Write(string s)
        {
            try
            {
                lock (l)
                {
                    string p = Path.Combine(HostProgram.Dir, "host.log");
                    if ((DateTime.Now - lastPrune).TotalHours >= 6) { lastPrune = DateTime.Now; PruneLocked(p); }
                    if (File.Exists(p) && new FileInfo(p).Length > 1024 * 1024)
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

        /// <summary>啟動時與之後每 6 小時：刪掉超過 KeepDays 天的紀錄。</summary>
        public static void Prune()
        {
            try { lock (l) { lastPrune = DateTime.Now; PruneLocked(Path.Combine(HostProgram.Dir, "host.log")); } }
            catch { }
        }

        static void PruneLocked(string p)
        {
            if (KeepDays <= 0) return;
            DateTime cutoff = DateTime.Now.AddDays(-KeepDays);
            try
            {
                // 舊的備份檔：整個檔案都超過期限就刪掉
                string old = p + ".old";
                if (File.Exists(old) && File.GetLastWriteTime(old) < cutoff) File.Delete(old);
                if (!File.Exists(p)) return;
                string[] lines = File.ReadAllLines(p, Encoding.UTF8);
                int first = lines.Length;      // 第一筆沒過期的紀錄
                for (int i = 0; i < lines.Length; i++)
                {
                    DateTime t;
                    if (lines[i].Length >= 19 && DateTime.TryParseExact(lines[i].Substring(0, 19), "yyyy-MM-dd HH:mm:ss",
                            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out t) && t >= cutoff)
                    { first = i; break; }
                }
                if (first == 0) return;
                string[] keep = new string[lines.Length - first];
                Array.Copy(lines, first, keep, 0, keep.Length);
                File.WriteAllLines(p, keep, new UTF8Encoding(false));
            }
            catch { }
        }
    }
    class HostConfig
    {
        public int Port = Proto.DefaultPort;
        public byte[] Salt;
        public int Iterations = Proto.DefaultIterations;
        public byte[] Key;
        // 網頁版（iPad）的連接埠：預設 = Port+1，0 = 關閉
        public int WebPort = -1;
        // 網頁版預設只接受 Tailscale 連線（密碼走 Tailscale 的加密通道）；1 = 也接受區域網路
        public bool WebAllowLan;
        // 遠端操作 UAC 的安全桌面（以系統身分啟動小幫手）；host.ini 加 SecureDesktop=0 可關閉
        public bool SecureDesktop = true;
        // 沒有操作時，小範圍動畫（轉圈、計時）每秒最多送幾張；0 = 不限制
        public int IdleFps = 5;
        // 收到的檔案存放位置（可在 host.ini 加 Inbox=路徑 自訂）
        public string Inbox = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), L.T("遠端傳來的檔案", "Files from remote"));

        public static HostConfig Load(string path) { return Load(path, DataProtectionScope.CurrentUser); }

        public static HostConfig Load(string path, DataProtectionScope scope)
        {
            HostConfig c = new HostConfig();
            byte[] prot = null;
            foreach (string raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                int eq = line.IndexOf('=');
                if (line.StartsWith("#") || eq < 0) continue;
                string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                string v = line.Substring(eq + 1).Trim();
                if (k == "port") c.Port = int.Parse(v);
                else if (k == "salt") c.Salt = Convert.FromBase64String(v);
                else if (k == "iterations") c.Iterations = int.Parse(v);
                else if (k == "key") prot = Convert.FromBase64String(v);
                else if (k == "inbox" && v.Length > 0) c.Inbox = Environment.ExpandEnvironmentVariables(v);
                else if (k == "webport") c.WebPort = int.Parse(v);
                else if (k == "logdays") Log.KeepDays = Math.Max(0, int.Parse(v));
                else if (k == "idlefps") c.IdleFps = Math.Max(0, Math.Min(60, int.Parse(v)));
                else if (k == "weballowlan") c.WebAllowLan = v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase);
                else if (k == "securedesktop") c.SecureDesktop = !(v == "0" || v.Equals("false", StringComparison.OrdinalIgnoreCase));
            }
            if (c.Salt == null || c.Salt.Length != 16 || prot == null) throw new InvalidDataException(L.T("host.ini 不完整，請執行 RCHost.exe --setup", "host.ini is incomplete, please run RCHost.exe --setup"));
            // 金鑰用 Windows DPAPI 加密儲存，只有同一個 Windows 帳號能解開
            c.Key = ProtectedData.Unprotect(prot, c.Salt, scope);
            return c;
        }

        public static void Save(string path, int port, string password)
        {
            byte[] salt = Proto.RandomBytes(16);
            byte[] key = Proto.DeriveKey(password, salt, Proto.DefaultIterations);
            byte[] prot = ProtectedData.Protect(key, salt, DataProtectionScope.CurrentUser);
            string text =
                "# Remote Control 主機設定（金鑰已用 DPAPI 加密，修改密碼請執行 RCHost.exe --setup）\r\n" +
                "Port=" + port + "\r\n" +
                "Salt=" + Convert.ToBase64String(salt) + "\r\n" +
                "Iterations=" + Proto.DefaultIterations + "\r\n" +
                "Key=" + Convert.ToBase64String(prot) + "\r\n";
            File.WriteAllText(path, text, Encoding.UTF8);
        }
    }

    class HostServer
    {
        readonly HostConfig cfg;
        readonly object sessLock = new object();
        HostSession current;
        readonly Dictionary<string, int> fails = new Dictionary<string, int>();
        readonly Dictionary<string, DateTime> banned = new Dictionary<string, DateTime>();

        public HostServer(HostConfig cfg) { this.cfg = cfg; }

        TcpListener listener;
        WebServer web;
        volatile bool stopping;

        /// <summary>狀態改變時呼叫（在背景執行緒）：參數為已連線的 IP，沒有連線時為 null。</summary>
        public Action<string> StatusChanged;

        void Notify(string ip)
        {
            Action<string> a = StatusChanged;
            if (a != null) try { a(ip); } catch { }
        }

        public bool HasSession { get { lock (sessLock) return current != null; } }

        public void StopListening()
        {
            stopping = true;
            try { if (listener != null) listener.Stop(); } catch { }
            if (web != null) web.Stop();
            DisconnectCurrent();
        }

        /// <summary>從被控端這邊斷開目前連線（不會關螢幕）。</summary>
        public void DisconnectCurrent()
        {
            HostSession s;
            lock (sessLock) s = current;
            if (s != null) { s.StoppedLocally = true; if (!stopping) s.SayBye(2); s.Stop(); }
        }

        public void Run()
        {
            int bindTries = 0;
            while (listener == null && !stopping)
            {
                try
                {
                    listener = new TcpListener(IPAddress.Any, cfg.Port);
                    listener.Start();
                }
                catch (Exception ex)
                {
                    // 登入前被控端正要交接時，埠會被佔用一下子：很快再試，久了才放慢
                    if (bindTries == 0) Log.Write("無法監聽埠 " + cfg.Port + ": " + ex.Message + "，稍後重試");
                    listener = null;
                    Thread.Sleep(bindTries++ < 60 ? 1000 : 30000);
                }
            }
            Log.Write("主機啟動，監聽埠 " + cfg.Port);
            int webPort = cfg.WebPort >= 0 ? cfg.WebPort : cfg.Port + 1;
            if (webPort > 0 && webPort < 65536)
            {
                web = new WebServer(this, cfg, webPort);
                Thread wt = new Thread(web.Run);
                wt.IsBackground = true;
                wt.Start();
            }
            Native.TrimMemory();

            while (!stopping)
            {
                TcpClient c;
                try { c = listener.AcceptTcpClient(); }
                catch (Exception ex)
                {
                    if (stopping) return;
                    Log.Write("Accept 錯誤: " + ex.Message); Thread.Sleep(1000); continue;
                }
                TcpClient cc = c;
                Thread t = new Thread(delegate () { Handle(cc); }, 256 * 1024);
                t.IsBackground = true;
                t.Start();
            }
        }

        public void ClearFails(string ip) { lock (fails) fails.Remove(ip); }

        public bool IsBanned(string ip)
        {
            lock (fails)
            {
                DateTime until;
                if (banned.TryGetValue(ip, out until))
                {
                    if (DateTime.UtcNow < until) return true;
                    banned.Remove(ip);
                }
                return false;
            }
        }

        public void RecordFail(string ip)
        {
            lock (fails)
            {
                int n;
                fails.TryGetValue(ip, out n);
                n++;
                if (n >= 5)
                {
                    banned[ip] = DateTime.UtcNow.AddMinutes(10);
                    fails.Remove(ip);
                    Log.Write("IP " + ip + " 連續輸錯 5 次，封鎖 10 分鐘");
                }
                else fails[ip] = n;
            }
        }

        void Handle(TcpClient c)
        {
            string ip = "?";
            try { ip = ((IPEndPoint)c.Client.RemoteEndPoint).Address.ToString(); } catch { }
            if (IsBanned(ip)) { c.Close(); return; }

            SecureChannel ch;
            try
            {
                c.NoDelay = true;
                c.ReceiveTimeout = 10000;
                c.SendTimeout = 10000;
                ch = SecureChannel.ServerHandshake(c, cfg.Key, cfg.Salt, cfg.Iterations);
            }
            catch (Exception) { c.Close(); return; }

            if (ch == null)
            {
                Log.Write("密碼錯誤: " + ip);
                RecordFail(ip);
                Thread.Sleep(1500);
                c.Close();
                return;
            }
            lock (fails) fails.Remove(ip);

            c.ReceiveTimeout = 20000;
            c.SendTimeout = 20000;
            RunSession(ch, ip);
        }

        /// <summary>網頁版（iPad）用：認證通過後同樣走這裡。</summary>
        public void RunSession(IChannel ch, string ip)
        {
            Log.Write("連線成功: " + ip);

            HostSession s = new HostSession(ch, cfg.Inbox);
            s.IdleFrameMs = cfg.IdleFps > 0 ? 1000 / cfg.IdleFps : 0;
            s.UseSecureDesktop = cfg.SecureDesktop;
            s.RemoteIp = ip;
            NetLog.Write("===== 連線開始: " + ip + " =====");
            HostSession old;
            lock (sessLock) { old = current; current = s; }
            if (old != null) { old.SayBye(1); old.Stop(); old.Finished.WaitOne(5000); }

            if (!HostProgram.Agent) PrivacyOverlay.ExitOnLocalInput = false;   // 連線中：遮罩由隱私模式設定決定
            WakeNotifier.Disarm();                     // 是你自己連回來了，不用通知
            Notify(ip);
            try { s.Run(); }
            finally
            {
                ch.Dispose();
                bool idle;
                lock (sessLock) { if (current == s) current = null; idle = current == null; }
                Log.Write("連線結束: " + ip);
                NetLog.Write("===== 連線結束: " + ip + " =====");
                if (idle && HostProgram.Agent) { Notify(null); Native.TrimMemory(); }
                else if (idle)
                {
                    DisplayMode.Restore("連線結束");
                    // 沒有其他連線了：進入黑屏待命（看起來像關螢幕，但不會觸發待機斷線），
                    // 或拿掉遮罩恢復正常畫面
                    if ((s.OffOnExit || LockBlack.On) && !s.StoppedLocally && !stopping) { PrivacyOverlay.EnterStandbyBlack(s.OffOnExit); LockBlack.Settle(); }
                    else { LockBlack.Cancel(); PrivacyOverlay.Hide(); }
                    Notify(null);
                    Native.TrimMemory();
                }
            }
        }
    }

    class HostSession
    {
        const int BandH = 64;
        const int MinFrameMs = 16;      // DXGI 時最高約 60 fps（GDI 時 40ms）
        const int KeepAliveMs = 2000;

        readonly IChannel ch;
        volatile bool running = true;
        public readonly ManualResetEvent Finished = new ManualResetEvent(false);
        readonly SemaphoreSlim credits = new SemaphoreSlim(2, 64);  // 平常最多 2 張畫面在途中
        const int SmoothCredits = 10;   // 控制端在緩衝（平順模式）：多 10 張，大張畫面在傳時也繼續抓畫面
        int smoothExtra, creditDebt;    // 已多給幾張；關掉平順模式後還要收回幾張
        readonly System.Collections.Concurrent.BlockingCollection<byte[]> sendQ = new System.Collections.Concurrent.BlockingCollection<byte[]>();
        volatile int quality = 60;
        volatile bool forceFull = true;
        public bool UseSecureDesktop;
        SecureDesktop secureDesk;
        bool wasSecure;
        public volatile bool OffOnExit = true;
        public volatile bool StoppedLocally;
        bool? lastPrivacy;

        Rectangle screen;
        Bitmap bmp;                 // GDI 擷取用（DXGI 不能用時）
        int[] fullBuf;              // 原解析度的最新畫面
        int[] cur, prev;            // 送出解析度：cur = 最新畫面，prev = 控制端目前看到的畫面（div=1 時 cur 就是 full）
        volatile int div = 1;       // 1 = 原解析度；2 = 長寬各一半（網路慢時）
        volatile int wantDiv = 1;
        // 高畫質模式（控制端勾選）：不先送模糊的過渡畫面、畫質至少 90、網路慢也不降解析度
        volatile bool highQuality;
        // 顯示卡串流（H.264）：控制端要求、而且這台有硬體編碼器時才用
        volatile bool videoWanted;
        // 每秒最多幾張（控制端選 30 或 60）；編碼器也用同樣的張數
        volatile int fpsLimit = 60;
        bool videoFailed;
        H264Encoder enc;
        // 依網路自動調整位元率：控制端來不及收（2 張都還在途中、要等）表示網路塞住了，就降低位元率；
        // 一段時間都很順、而且真的用到目前的量才慢慢調回去。不然畫面一下子全變（換場景、離開全螢幕）時單張太大，會卡一下
        int kbpsLimit = int.MaxValue, kbpsNow, calmWins, rateLogs;
        // 上次塞住時實際送得出去的量：之後只快速升到它的 85%，要很久都很順才試著再往上，
        // 不然會「升高 → 塞住卡一下 → 降低 → 再升高」每幾秒卡一次
        int kbpsCeiling = int.MaxValue;
        long ceilingAt;
        long adaptStart, adaptWaitMs, adaptBytes;
        long statWaitMs, statMaxGap, statMaxWork;
        int statHeld;       // 小變動留著沒送的次數
        long frameTs;       // 這次擷取到的畫面出現在螢幕上的時間（0 = 不知道）
        readonly SyncTester syncTest = new SyncTester();
        int missedSeen;     // DXGI 漏掉的張數（上次統計時）
        int refreshLeft;
        long lastVideoMs;
        int outW, outH;

        // 網路速度估計：每張畫面送出到控制端回 Ack 的時間
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly object bwLock = new object();
        readonly Queue<long[]> inflight = new Queue<long[]>();   // {送出時間, 位元組}
        long lastAckMs, lastSwitchMs = -100000;
        double bwEst, rttMin = double.MaxValue;
        int bwSamples;
        ImageCodecInfo jpeg;
        DxgiCapture dx;
        int dxRetryAt;              // Environment.TickCount
        bool needSeed = true;       // DXGI 第一張是黑的，先用 GDI 抓一張完整畫面
        // 已經有一張完整畫面：DXGI 中斷重接時不用 GDI 補抓。GDI 抓不到用顯示卡播的影片（會變黑），
        // 播影片時 DXGI 一中斷就用 GDI，畫面會閃一下黑
        bool haveImage;
        int dxErrLogs;
        long lastDxFrame, lastGdi;
        long gdiUntil;              // 在這之前改用 GDI（DXGI 停住時）
        int dxWinFrames, dxRate = 99; long dxWinStart;   // DXGI 最近 1 秒給了幾張新畫面
        long slowMissAt = -100000; int slowLogs;          // 上次發現 DXGI 漏掉影片的時間
        int staleLogs;
        bool dxLogged;
        Rectangle[] lowQ;           // 每一條：移動中用低畫質送過、等靜止後要補清晰版的範圍

        // 沒有操作時的小範圍動畫（思考中的轉圈、計時）：降低更新次數，不要一直佔用網路
        const int CalmAfterMs = 1000;       // 最後一次操作後多久算「沒有操作」
        const int SmallAreaDiv = 10;        // 變動面積小於畫面的 1/10 才算小範圍
        public int IdleFrameMs = 200;       // 兩張之間至少隔多久；0 = 不限制
        long lastInputMs;                   // clock 的時間
        long lastDiffSend = -100000;
        bool bigStreak;                     // 上一次大範圍變動在 0.4 秒內：正在捲動 / 拖曳
        long lastBig = -100000;             // 最後一次大範圍變動（用低畫質送）的時間
        bool held;                          // 有變動還沒送（等時間到再一起送）

        // 網路紀錄（寫到 network.log）
        public string RemoteIp = "";
        readonly UplinkMeter uplink = new UplinkMeter();
        readonly object netLock = new object();
        long ackSum, ackMax, ackCount;      // 送出到收到回應的時間，用 bwLock 保護
        string tsPath = "";
        long tsPathAt = -100000;

        // 效能統計（寫到 host.log）
        long statStart, statFrames, statBytes, statCapMs, statEncMs, statCaps;
        string statMode = "";

        readonly string inbox;

        public HostSession(IChannel ch, string inbox)
        {
            this.ch = ch;
            this.inbox = inbox;
            foreach (ImageCodecInfo ci in ImageCodecInfo.GetImageEncoders())
                if (ci.MimeType == "image/jpeg") jpeg = ci;
        }

        public void Stop() { running = false; }

        /// <summary>告訴控制端這次斷線是刻意的，不要自動重連（不然兩台控制端會一直互相踢掉）。最多等半秒。</summary>
        public void SayBye(byte why)
        {
            Thread t = new Thread(delegate () { try { ch.Send(new byte[] { Proto.Bye, why }); } catch { } });
            t.IsBackground = true;
            t.Start();
            t.Join(500);
        }

        public void Run()
        {
            Thread rx = new Thread(ReceiveLoop, 256 * 1024);
            rx.IsBackground = true;
            rx.Start();
            Thread cursor = new Thread(CursorLoop, 256 * 1024);
            cursor.IsBackground = true;
            cursor.Start();
            Thread tx = new Thread(SendLoop, 256 * 1024);
            tx.IsBackground = true;
            tx.Start();
            if (UseSecureDesktop)
            {
                secureDesk = new SecureDesktop();
                string se = secureDesk.Start();
                if (se != null) { Log.Write("安全桌面功能無法啟用（不影響其他）: " + se); secureDesk = null; }
            }
            try { ch.Send(Msg.Build(Proto.HostInfo, delegate (BinaryWriter w) { w.Write(Environment.MachineName); w.Write(string.Join(",", Wake.LocalMacs().ToArray())); w.Write((byte)((HostProgram.Agent || LogonService.Installed ? 1 : 0) | (HostProgram.Agent ? 2 : 0))); })); } catch { }
            try { Native.WakeDisplay(); CaptureLoop(); }
            catch (Exception ex) { if (running) Log.Write("Session 結束: " + ex.Message); }
            finally
            {
                Native.DisplayNotRequired();
                running = false;
                sendQ.CompleteAdding();
                // 斷線前最後幾秒的統計也寫下來（卡住後馬上斷線時才看得到）
                try { if (clock.ElapsedMilliseconds - statStart >= 1000) LogStats(clock.ElapsedMilliseconds); } catch { }
                ch.Dispose();
                if (secureDesk != null) { secureDesk.Stop(); secureDesk = null; }
                if (dx != null) { dx.Dispose(); dx = null; }
                DisposeEncoder();
                if (bmp != null) bmp.Dispose();
                bmp = null; cur = null; prev = null; fullBuf = null;
                Finished.Set();
            }
        }

        void SendLoop()
        {
            try
            {
                foreach (byte[] frame in sendQ.GetConsumingEnumerable())
                {
                    lock (bwLock) inflight.Enqueue(new long[] { clock.ElapsedMilliseconds, frame.Length });
                    ch.Send(frame);
                }
            }
            catch (Exception ex) { if (running) Log.Write("Session 結束: " + ex.Message); running = false; }
        }

        void CaptureLoop()
        {
            Stopwatch sw = clock;
            long lastSend = 0, lastCapture = -100;
            statStart = 0;
            while (running)
            {
                long w0 = sw.ElapsedMilliseconds;
                bool got = credits.Wait(500);
                long waited = sw.ElapsedMilliseconds - w0;
                adaptWaitMs += waited; statWaitMs += waited;
                if (!got) continue;
                if (Volatile.Read(ref creditDebt) > 0) { Interlocked.Decrement(ref creditDebt); continue; }   // 收回平順模式多給的
                while (running)
                {
                    // DXGI 本身會等畫面變動；GDI 每次都要整張抓，最多 25 張/秒。有小變動留著沒送時也不用抓那麼勤
                    int capMs = Math.Max(MinFrameMs, 1000 / fpsLimit);
                    int minMs = !held && dx != null && sw.ElapsedMilliseconds >= gdiUntil ? capMs : Math.Max(40, capMs);
                    long wait = lastCapture + minMs - sw.ElapsedMilliseconds;
                    if (wait > 0) Thread.Sleep((int)wait);
                    lastCapture = sw.ElapsedMilliseconds;
                    byte[] frame = Capture(sw.ElapsedMilliseconds);
                    DxgiCapture dq = dx;
                    long took = sw.ElapsedMilliseconds - lastCapture - (dq != null && frame != null ? dq.WaitedMs : 0);   // 擷取＋壓縮這張花多久（不含等新畫面）
                    if (frame != null && took > statMaxWork) statMaxWork = took;
                    if (frame == null && sw.ElapsedMilliseconds - lastSend >= KeepAliveMs)
                        frame = Msg.Build(Proto.Frame, delegate (BinaryWriter w) { w.Write(0); });
                    if (frame != null)
                    {
                        // 交給送出執行緒：大張畫面要傳比較久時，這裡可以繼續抓下一張（平順模式時）
                        sendQ.Add(frame);
                        long sent = sw.ElapsedMilliseconds;
                        // 畫面一直在動時，兩張之間最久隔多久（看得出有沒有卡一下）
                        if (frame.Length > 64 && sent - lastSend < 3000) statMaxGap = Math.Max(statMaxGap, sent - lastSend);
                        lastSend = sent;
                        adaptBytes += frame.Length;
                        break;
                    }
                }
                if (sw.ElapsedMilliseconds - adaptStart >= 1000) AdaptBitrate(sw.ElapsedMilliseconds);
                if (sw.ElapsedMilliseconds - statStart >= 10000) LogStats(sw.ElapsedMilliseconds);
            }
        }

        /// <summary>自動降位元率的下限：高畫質模式至少最高值的 1/4（1080p 15 Mbps），一般 4 Mbps。</summary>
        static int MinKbps(int max, bool nl) { return Math.Min(max, nl ? Math.Max(4000, max / 4) : 4000); }

        int MaxKbps(int w, int h, bool nl)
        {
            // 高畫質模式：接近無損（1080p 最多約 60 Mbps；網路跟不上時自動降）
            return nl ? Math.Min(150000, VideoKbps(w, h) * 3) : VideoKbps(w, h);
        }

        /// <summary>每秒看一次：等控制端回應的時間太多就降位元率，很順而且有用到才慢慢升回去。</summary>
        void AdaptBitrate(long now)
        {
            long span = Math.Max(1, now - adaptStart);
            double blocked = adaptWaitMs / (double)span;
            long sentKbps = adaptBytes * 8 / span;      // bytes*8/ms = kbps
            adaptStart = now; adaptWaitMs = 0; adaptBytes = 0;
            if (enc == null) { calmWins = 0; return; }
            int max = MaxKbps(enc.Width, enc.Height, enc.NearLossless), min = MinKbps(max, enc.NearLossless);
            int cur = kbpsNow;
            int next = cur;
            // 只有真的有在送、又在等控制端時才算網路塞住。只送一點點卻在等（換解析度、控制端忙著重建畫面）不是網路的問題。
            // 高畫質模式的上限很高（60 Mbps），影片平均只用到一部分，但大張的畫面一下子就把網路塞滿：送超過 8 Mbps 也算
            if (blocked > 0.15 && (sentKbps * 2 >= cur || sentKbps >= 8000))
            {
                // 網路塞住：降到實際送得出去的量以下，並記住這個上限
                next = (int)Math.Max(min, Math.Min(cur * 0.75, sentKbps * 0.85));
                kbpsCeiling = (int)Math.Max(min, Math.Min(kbpsCeiling, Math.Max(sentKbps, next)));
                ceilingAt = now;
                calmWins = 0;
            }
            else if (blocked < 0.05 && cur < max)
            {
                int safe = kbpsCeiling == int.MaxValue ? max : (int)(kbpsCeiling * 0.85);
                if (cur < safe) { if (++calmWins >= 2) { next = (int)Math.Min(safe, cur * 1.25 + 1000); calmWins = 0; } }
                else if (now - ceilingAt > 30000)
                {
                    // 30 秒都沒塞住：網路可能變好了，上限放寬 10% 再試
                    kbpsCeiling = (int)Math.Min(max, kbpsCeiling * 1.1 + 1000);
                    ceilingAt = now;
                    next = (int)Math.Min(max, kbpsCeiling * 0.85);
                    if (kbpsCeiling >= max) kbpsCeiling = int.MaxValue;
                    calmWins = 0;
                }
            }
            else calmWins = 0;
            if (next == cur) return;
            kbpsLimit = next >= max ? int.MaxValue : next;
            if (enc.SetBitrate(next))
            {
                kbpsNow = next;
                if (rateLogs < 40) { rateLogs++; Log.Write("位元率：" + (next < cur ? "網路跟不上，降到 " : "網路順，升到 ") + next / 1000 + " Mbps（等網路 " + (int)(blocked * 100) + "%，實際送 " + sentKbps / 1000 + " Mbps）"); }
            }
        }

        // ---------- 顯示卡串流（H.264） ----------

        static int VideoKbps(int w, int h)
        {
            // 1080p 約 20 Mbps 上限（畫面靜止時實際只用很少）
            long k = (long)w * h * 20000 / (1920 * 1080);
            return (int)Math.Max(8000, Math.Min(40000, k));
        }

        void DisposeEncoder()
        {
            if (enc != null) { try { enc.Dispose(); } catch { } enc = null; }
        }

        void SendVideoStatus(bool on, string text)
        {
            try { ch.Send(Msg.Build(Proto.VideoStatus, delegate (BinaryWriter w) { w.Write(on); w.Write(text ?? ""); })); } catch { }
        }

        /// <summary>畫面有變動（或要求整張）：整張壓成 H.264 送出。</summary>
        byte[] VideoFrame(long now, bool full, int W, int H)
        {
            try
            {
                bool nl = highQuality;
                if (enc == null || enc.Width != W || enc.Height != H || enc.Fps != fpsLimit || enc.NearLossless != nl)
                {
                    DisposeEncoder();
                    if ((W & 1) != 0 || (H & 1) != 0) throw new Exception(L.T("解析度不是偶數：", "Resolution is not even: ") + W + "x" + H);
                    Stopwatch ot = Stopwatch.StartNew();
                    int max = MaxKbps(W, H, nl);
                    int kbps = Math.Max(MinKbps(max, nl), Math.Min(max, kbpsLimit));   // 之前量到網路跟不上：從那個量開始
                    enc = new H264Encoder(W, H, kbps, fpsLimit, nl);
                    kbpsNow = kbps; calmWins = 0;
                    Log.Write("顯示卡串流：" + enc.Name + "，" + W + "x" + H + "，上限 " + fpsLimit + " fps，" + (nl ? "接近無損 " : "") + kbps / 1000 + " Mbps" + (kbps < max ? "（最多 " + max / 1000 + "）" : "") + "（開啟 " + ot.ElapsedMilliseconds + " ms）");
                    SendVideoStatus(true, enc.Name);
                }
                else if (full) enc.ForceKeyFrame();
                refreshLeft = 24;    // 停下來後再多送幾張，讓畫質補到最清楚
                return EncodeVideo(now, W, H);
            }
            catch (Exception ex)
            {
                videoFailed = true;
                DisposeEncoder();
                Log.Write("顯示卡串流無法使用，改用一般方式: " + ex.Message);
                SendVideoStatus(false, ex.Message);
                forceFull = true;
                return null;
            }
        }

        /// <summary>畫面沒變：剛停下來的話再送幾張同樣的畫面，編碼器會把細節補得更清楚。</summary>
        byte[] VideoRefresh(long now, int W, int H)
        {
            if (enc == null || refreshLeft <= 0 || now - lastVideoMs < 40) return null;
            refreshLeft--;
            try { return EncodeVideo(now, W, H); }
            catch (Exception ex)
            {
                videoFailed = true; DisposeEncoder();
                Log.Write("顯示卡串流無法使用，改用一般方式: " + ex.Message);
                SendVideoStatus(false, ex.Message);
                forceFull = true;
                return null;
            }
        }

        byte[] EncodeVideo(long now, int W, int H)
        {
            Stopwatch et = Stopwatch.StartNew();
            byte[] data = enc.Encode(cur);
            statEncMs += et.ElapsedMilliseconds;
            lastVideoMs = now;
            if (data == null) return null;
            using (MemoryStream ms = new MemoryStream(data.Length + 16))
            using (BinaryWriter w = new BinaryWriter(ms))
            {
                w.Write(Proto.Video);
                w.Write(W); w.Write(H); w.Write(data.Length); w.Write(data);
                w.Write(frameTs > 0 ? frameTs : now);       // 擷取時間（控制端拿來對齊聲音；舊版控制端會忽略後面多的資料）
                w.Flush();
                statFrames++;
                statBytes += ms.Length;
                return ms.ToArray();
            }
        }

        void LogStats(long now)
        {
            long secs = Math.Max(1, (now - statStart) / 1000);
            if (statFrames > 0)
                Log.Write("效能: " + statMode + " " + statFrames / secs + " 張/秒, " + statBytes / 1024 / secs + " KB/秒, 擷取平均 " +
                    (statCaps > 0 ? statCapMs / statCaps : 0) + " ms, 壓縮平均 " + statEncMs / statFrames + " ms, 等網路 " + statWaitMs * 100 / Math.Max(1, now - statStart) +
                    "%, 最久 " + statMaxGap + " ms 沒更新, 單張最久 " + statMaxWork + " ms" + MissedText() + (statHeld > 0 ? ", 小變動先留著 " + statHeld + " 次" : "") + (enc != null ? ", 位元率 " + kbpsNow / 1000 + " Mbps" : ""));
            WriteNetLog(now, secs);
            if (statFrames > 0 && bwEst > 0)
                Log.Write("網路: 估計 " + (int)(bwEst / 1024) + " KB/秒, 來回 " + (rttMin < double.MaxValue ? (int)rttMin : -1) + " ms, 解析度 " + (div == 1 ? "原始" : "一半"));
            statStart = now; statFrames = statBytes = statCapMs = statEncMs = statCaps = 0;
            statWaitMs = statMaxGap = statMaxWork = 0;
            statHeld = 0;
        }

        string MissedText()
        {
            DxgiCapture d = dx;
            if (d == null) return "";
            int m = d.Missed - missedSeen;
            missedSeen = d.Missed;
            return m > 0 ? ", 漏抓 " + m + " 張" : "";
        }

        void WriteNetLog(long now, long secs)
        {
            long sum, max, n;
            lock (bwLock) { sum = ackSum; max = ackMax; n = ackCount; ackSum = ackMax = ackCount = 0; }
            string s = "被控端 | 送出 " + statBytes / 1024 / secs + " KB/秒, " + (statFrames / (double)secs).ToString("0.0") + " 張/秒 | 回應 " +
                (n > 0 ? sum / n + "（最慢 " + max + "）ms" : "沒有") + (secs > 15 ? " | 這段共 " + secs + " 秒" : "");
            // 查網路卡和 Tailscale 要一點時間，不要擋住畫面
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    lock (netLock)
                    {
                        if (now - tsPathAt >= 60000)
                        {
                            tsPathAt = now;
                            tsPath = NetLog.TailscalePath(System.Text.RegularExpressions.Regex.Match(RemoteIp, @"^[0-9.]+").Value);
                        }
                        NetLog.Write(s + " | " + uplink.Sample() + " | " + tsPath);
                    }
                }
                catch { }
            });
        }

        /// <summary>
        /// 控制端收到一張畫面：估計網路速度。網路慢（例如 Tailscale 走中繼）時改送一半解析度（資料量約 1/4），
        /// 點擊、開關視窗的畫面才不會卡在傳輸；網路變快再換回來。
        /// </summary>
        void OnAck()
        {
            lock (bwLock)
            {
                if (inflight.Count == 0) return;
                long[] f = inflight.Dequeue();
                long now = clock.ElapsedMilliseconds;
                ackSum += now - f[0]; ackMax = Math.Max(ackMax, now - f[0]); ackCount++;
                bool idle = f[0] >= lastAckMs;          // 送出時線路是空的：時間包含一次來回
                long start = Math.Max(f[0], lastAckMs);
                lastAckMs = now;
                long bytes = f[1];
                if (bytes < 4096) { rttMin = Math.Min(rttMin, now - f[0]); return; }
                if (bytes < 16384) return;
                double ms = now - start;
                if (idle && rttMin < double.MaxValue) ms -= rttMin;
                double sample = bytes * 1000.0 / Math.Max(5, ms);
                bwEst = bwSamples == 0 ? sample : bwEst * 0.7 + sample * 0.3;
                bwSamples++;
                if (now - lastSwitchMs < 10000) return;
                // 來回 < 15ms 是同一個區網：慢多半是控制端解碼大畫面花時間，不是網路，不要降解析度
                bool nearby = rttMin < 15;
                if (wantDiv == 2 && nearby)
                {
                    wantDiv = 1; lastSwitchMs = now; bwSamples = 0;
                    Log.Write("區網連線（來回 " + (int)rttMin + " ms），恢復原解析度");
                }
                else if (wantDiv == 1 && !highQuality && !videoWanted && !nearby && bwSamples >= 2 && bwEst < 1.5 * 1024 * 1024 && screen.Width >= 1600)
                {
                    wantDiv = 2; lastSwitchMs = now; bwSamples = 0;
                    Log.Write("網路較慢（估計 " + (int)(bwEst / 1024) + " KB/秒），改送一半解析度");
                }
                else if (wantDiv == 2 && bwSamples >= 4 && bwEst > 5.0 * 1024 * 1024)
                {
                    wantDiv = 1; lastSwitchMs = now; bwSamples = 0;
                    Log.Write("網路變快（估計 " + (int)(bwEst / 1024) + " KB/秒），恢復原解析度");
                }
            }
        }

        int[] probeSnap;

        /// <summary>數有幾個像素任一色差超過 40（忽略 GDI/DXGI 之間細微的顏色差異）。</summary>
        static int CountBigDiff(int[] a, int[] b)
        {
            int total = 0;
            int chunks = Environment.ProcessorCount * 2, n = a.Length;
            Parallel.For(0, chunks, delegate (int k)
            {
                int s = (int)((long)n * k / chunks), e = (int)((long)n * (k + 1) / chunks), c = 0;
                for (int i = s; i < e; i++)
                {
                    int p = a[i], q = b[i];
                    if (((p ^ q) & 0xffffff) == 0) continue;
                    if (Math.Abs(((p >> 16) & 255) - ((q >> 16) & 255)) > 40 || Math.Abs(((p >> 8) & 255) - ((q >> 8) & 255)) > 40 || Math.Abs((p & 255) - (q & 255)) > 40) c++;
                }
                Interlocked.Add(ref total, c);
            });
            return total;
        }

        /// <summary>長寬各縮一半（2x2 平均）。</summary>
        void Downscale()
        {
            int sw = screen.Width, ow = outW;
            int[] s = fullBuf, d = cur;
            Parallel.For(0, outH, delegate (int y)
            {
                int s0 = 2 * y * sw, s1 = s0 + sw, o = y * ow;
                for (int x = 0; x < ow; x++)
                {
                    int a = s[s0 + 2 * x], b = s[s0 + 2 * x + 1], c = s[s1 + 2 * x], e = s[s1 + 2 * x + 1];
                    int rb = (((a & 0xFF00FF) + (b & 0xFF00FF) + (c & 0xFF00FF) + (e & 0xFF00FF) + 0x020002) >> 2) & 0xFF00FF;
                    int g = (((a & 0xFF00) + (b & 0xFF00) + (c & 0xFF00) + (e & 0xFF00) + 0x200) >> 2) & 0xFF00;
                    d[o + x] = rb | g;
                }
            });
        }

        bool GdiCapture()
        {
            if (bmp == null) bmp = new Bitmap(screen.Width, screen.Height, PixelFormat.Format32bppRgb);
            try
            {
                using (Graphics g = Graphics.FromImage(bmp))
                    g.CopyFromScreen(screen.Left, screen.Top, 0, 0, screen.Size, CopyPixelOperation.SourceCopy);
            }
            catch (Win32Exception)
            {
                // 鎖定畫面 / UAC 安全桌面時無法截圖
                Thread.Sleep(300);
                return false;
            }
            BitmapData d = bmp.LockBits(new Rectangle(0, 0, screen.Width, screen.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try { Marshal.Copy(d.Scan0, fullBuf, 0, screen.Width * screen.Height); }
            finally { bmp.UnlockBits(d); }
            return true;
        }

        void DisposeDx(int retryMs)
        {
            if (dx != null) { try { dx.Dispose(); } catch { } dx = null; }
            dxRetryAt = Environment.TickCount + retryMs;
            needSeed = !haveImage;
        }

        byte[] Capture(long now)
        {
            frameTs = 0;
            Rectangle vs = SystemInformation.VirtualScreen;
            int nd = vs.Width >= 1600 ? wantDiv : 1;
            bool vsChanged = cur == null || vs != screen;
            if (vsChanged || nd != div)
            {
                if (vsChanged)
                {
                    haveImage = false;
                    DisposeDx(0);
                    missedSeen = 0;
                    if (bmp != null) { bmp.Dispose(); bmp = null; }
                    screen = vs;
                    fullBuf = new int[vs.Width * vs.Height];
                }
                else needSeed = true;   // 換解析度：重抓一張完整畫面
                div = nd;
                outW = vs.Width / nd; outH = vs.Height / nd;
                cur = nd == 1 ? fullBuf : new int[outW * outH];
                prev = new int[outW * outH];
                lowQ = new Rectangle[(outH + BandH - 1) / BandH];
                int sw0 = outW, sh0 = outH;
                ch.Send(Msg.Build(Proto.ScreenInfo, delegate (BinaryWriter w) { w.Write(sw0); w.Write(sh0); }));
                forceFull = true;
            }

            // UAC 的安全桌面出現時，改用小幫手抓到的畫面（一般的 DXGI/GDI 抓不到那裡）
            bool secureNow = secureDesk != null && secureDesk.Active;
            if (secureNow != wasSecure)
            {
                wasSecure = secureNow;
                needSeed = true; forceFull = true;
                if (!secureNow) DisposeDx(0);
            }
            Stopwatch t = Stopwatch.StartNew();
            bool changed = false;
            if (secureNow)
            {
                if (secureDesk.ReadFrame(fullBuf, screen)) { changed = true; haveImage = true; needSeed = false; }
            }
            if (!secureNow && dx == null && Environment.TickCount - dxRetryAt >= 0)
            {
                try { dx = new DxgiCapture(screen); needSeed = !haveImage; lastDxFrame = now; }
                catch (Exception ex)
                {
                    dx = null;
                    // 已經有畫面時（多半是暫時中斷，例如切換全螢幕播放）很快再試，少用 GDI
                    dxRetryAt = Environment.TickCount + (haveImage ? 500 : 10000);
                    if (dxLogged && dxErrLogs < 20) { dxErrLogs++; Log.Write("DXGI 重新連接失敗，暫時用 GDI: " + ex.Message); }
                    if (!dxLogged) { dxLogged = true; Log.Write("改用 GDI 擷取: " + ex.Message); }
                }
            }
            bool gdiMode = now < gdiUntil;
            // DXGI 超過 1 秒沒新畫面：用 GDI 抽查一次，若畫面其實有變，代表 DXGI 停住了（多半是螢幕被關掉）
            bool probe = !secureNow && dx != null && !needSeed && !gdiMode && now - lastDxFrame > 1000 && now - lastGdi >= 2000;
            if (now - dxWinStart >= 1000) { dxRate = (int)(dxWinFrames * 1000 / Math.Max(1, now - dxWinStart)); dxWinFrames = 0; dxWinStart = now; }
            // DXGI 只給很少新畫面（每秒不到 10 張）：每秒用 GDI 抽查一次。播影片時 DXGI 有時只回報游標、進度條這種小更新，
            // 影片本身的畫面卻沒更新（顯示卡直接疊加顯示影片時），遠端看起來就像掉幀
            bool slowProbe = !secureNow && dx != null && !needSeed && !gdiMode && dxRate < 10 && now - lastGdi >= 1000;
            if (!secureNow && dx != null && !needSeed && !gdiMode)
            {
                try
                {
                    if (dx.Capture(fullBuf, 50))
                    {
                        changed = true; lastDxFrame = now; probe = false; dxWinFrames++;
                        // 這張畫面真正出現在螢幕上的時間（不是開始等的時間：等新畫面平均就要 20 多毫秒，而且每張不一樣）
                        long age = Stopwatch.IsHighResolution ? (Stopwatch.GetTimestamp() - dx.LastPresentQpc) * 1000 / Stopwatch.Frequency : -1;
                        frameTs = age >= 0 && age < 500 ? Math.Max(1, clock.ElapsedMilliseconds - age) : 0;
                        if (syncTest.Active) syncTest.NoteFrame(fullBuf, frameTs > 0 ? frameTs : clock.ElapsedMilliseconds);
                    }
                }
                catch (Exception ex)
                {
                    if (dxErrLogs < 20) { dxErrLogs++; Log.Write("DXGI 擷取中斷，立刻重新連接: " + ex.Message); }
                    DisposeDx(0);
                    probe = false;
                }
            }
            // DXGI 不能用、剛開始、或太久沒新畫面（例如螢幕關著時 DXGI 不會更新）：用 GDI 補抓
            if (slowProbe && !probe)
            {
                // 先拿 DXGI 最新的畫面跟 GDI 比；差很多代表 DXGI 漏掉了變動
                if (probeSnap == null || probeSnap.Length != fullBuf.Length) probeSnap = new int[fullBuf.Length];
                Array.Copy(fullBuf, probeSnap, fullBuf.Length);
                if (GdiCapture())
                {
                    lastGdi = now;
                    if (CountBigDiff(probeSnap, fullBuf) < 300) Array.Copy(probeSnap, fullBuf, fullBuf.Length);
                    else
                    {
                        changed = true;
                        // 剛發現過又發生：這段時間 DXGI 都靠不住，GDI 用久一點
                        gdiUntil = now + (now - slowMissAt < 20000 ? 30000 : 5000);
                        slowMissAt = now;
                        if (slowLogs < 20) { slowLogs++; Log.Write("DXGI 漏掉畫面變動（每秒只有 " + dxRate + " 張），暫時改用 GDI " + (gdiUntil - now) / 1000 + " 秒"); }
                    }
                }
            }
            if (!secureNow && (dx == null || needSeed || gdiMode || probe))
            {
                int len = fullBuf.Length;
                if (probe)
                {
                    if (probeSnap == null || probeSnap.Length != len) probeSnap = new int[len];
                    Array.Copy(fullBuf, probeSnap, len);
                }
                if (!GdiCapture()) return null;
                lastGdi = now;
                needSeed = false;
                changed = true;
                // GDI 和 DXGI 抓到的顏色本來就有一點點不同（實測約 0.03% 像素、差 13 以內）：只有明顯變動才算 DXGI 停住
                if (probe && CountBigDiff(probeSnap, fullBuf) < 300)
                {
                    Array.Copy(probeSnap, fullBuf, len);   // 誤判：丟掉 GDI 這張，避免來回重送
                    changed = false;
                    probe = false;
                }
            }
            if (changed) haveImage = true;
            if (changed && div != 1) Downscale();
            bool fresh = changed;
            if (held) changed = true;       // 之前留著沒送的變動
            statMode = (dx != null && !gdiMode ? "DXGI" : "GDI") + (enc != null ? " + H.264（" + enc.Name + "）" : " + JPEG") + "，上限 " + fpsLimit + " fps";
            if (fresh) { statCapMs += t.ElapsedMilliseconds; statCaps++; }

            int W = outW, H = outH, bands = lowQ.Length;
            bool full = forceFull;
            forceFull = false;
            // 大範圍變動停下來後，把低畫質區域補成清晰版。只看大範圍變動：角落有小動畫一直在轉時也要補，不然會一直是馬賽克
            bool blurry = false;
            if (now - lastBig >= 150)
                for (int i = 0; i < bands; i++) if (!lowQ[i].IsEmpty) { blurry = true; break; }
            bool refine = !changed && !full;
            bool video = videoWanted && !videoFailed;
            if (!video && enc != null) DisposeEncoder();
            if (video && refine) return VideoRefresh(now, W, H);
            if (refine && !blurry) return null;

            List<Rectangle> rects = new List<Rectangle>();
            List<bool> low = new List<bool>();
            long area = 0;
            if (!refine)
            {
                for (int bi = 0; bi < bands; bi++)
                {
                    int y0 = bi * BandH, bh = Math.Min(BandH, H - y0);
                    if (full) { rects.Add(new Rectangle(0, y0, W, bh)); continue; }
                    int minX = int.MaxValue, maxX = -1;
                    for (int y = y0; y < y0 + bh; y++)
                    {
                        int off = y * W;
                        int x = 0;
                        while (x < W && cur[off + x] == prev[off + x]) x++;
                        if (x == W) continue;
                        if (x < minX) minX = x;
                        int xr = W - 1;
                        while (xr > maxX && cur[off + xr] == prev[off + xr]) xr--;
                        if (xr > maxX) maxX = xr;
                    }
                    if (maxX < 0) continue;
                    minX = minX & ~15;
                    maxX = Math.Min(W - 1, maxX | 15);
                    rects.Add(new Rectangle(minX, y0, maxX - minX + 1, bh));
                }
                foreach (Rectangle r in rects) area += (long)r.Width * r.Height;
                // 沒有操作、只有一小塊在動：時間還沒到就先留著。有操作或大範圍變動會立刻送
                // 影片在播（平順模式、或 2 秒內整個畫面變過）時不留：轉場淡入淡出、暗的場景只有一小塊在變，
                // 留著就會變成每秒 5 張，看起來卡一下、像閃了一下
                bool playing = smoothExtra > 0 || now - lastBig < 2000 || syncTest.Active;
                held = !full && !probe && !playing && rects.Count > 0 && IdleFrameMs > 0 && now - lastDiffSend < IdleFrameMs &&
                    now - Interlocked.Read(ref lastInputMs) > CalmAfterMs && area * SmallAreaDiv < (long)W * H;
                if (held) statHeld++;
                if (held || rects.Count == 0)
                {
                    if (!blurry) return null;
                    rects.Clear();          // 小變動先留著，這次只補清晰版
                    refine = true;
                }
                else
                {
                    foreach (Rectangle r in rects) Array.Copy(cur, r.Y * W, prev, r.Y * W, r.Height * W);
                    lastDiffSend = now;
                    // 連續的大範圍變動（捲動、拖視窗）才算「在動」；按一下開視窗、換頁這種一次性的變動直接送清晰版，
                    // 不然每按一下都會先看到模糊的一張再變清楚，像整個畫面閃一下
                    if (area * 4 > (long)W * H) { bigStreak = now - lastBig < 400; lastBig = now; }
                    else bigStreak = false;
                }
                if (probe && !refine)
                {
                    // DXGI 漏掉了變動：叫醒螢幕，接下來 5 秒先用 GDI，之後再試 DXGI
                    Native.WakeDisplay();
                    gdiUntil = now + 5000;
                    if (staleLogs < 5) { staleLogs++; Log.Write("DXGI 沒收到新畫面（螢幕可能關著），已喚醒螢幕，暫時改用 GDI"); }
                }
            }

            if (video) return VideoFrame(now, full, W, H);

            // 大範圍變動（捲動、拖視窗）時先用低畫質，靜止後再補清晰版
            bool hqMode = highQuality;
            int q = hqMode ? Math.Max(quality, 90) : quality;
            bool moving = !hqMode && !full && !refine && bigStreak && area * 4 > (long)W * H && quality > 35;
            int lowQuality = Math.Max(25, quality * 55 / 100);
            if (refine)
            {
                for (int bi = 0; bi < bands; bi++)
                    if (!lowQ[bi].IsEmpty) { rects.Add(lowQ[bi]); lowQ[bi] = Rectangle.Empty; }
            }
            else
            {
                for (int i = 0; i < rects.Count; i++)
                {
                    int bi = rects[i].Y / BandH;
                    if (moving) lowQ[bi] = lowQ[bi].IsEmpty ? rects[i] : Rectangle.Union(lowQ[bi], rects[i]);
                    else if (!lowQ[bi].IsEmpty)
                    {
                        // 這一條還有低畫質的部分：一起補成清晰版
                        rects[i] = Rectangle.Union(lowQ[bi], rects[i]);
                        lowQ[bi] = Rectangle.Empty;
                    }
                }
                if (moving) q = lowQuality;
                else if (blurry)
                {
                    // 只有小變動：順便把其他條也補清晰
                    for (int bi = 0; bi < bands; bi++)
                        if (!lowQ[bi].IsEmpty) { rects.Add(lowQ[bi]); lowQ[bi] = Rectangle.Empty; }
                }
            }

            // 每一條各自壓縮，多核心同時做
            byte[][] parts = new byte[rects.Count][];
            int[] src = cur;
            int qq = q;
            Stopwatch et = Stopwatch.StartNew();
            Parallel.For(0, rects.Count, delegate (int i)
            {
                Rectangle r = rects[i];
                using (Bitmap part = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppRgb))
                {
                    BitmapData d = part.LockBits(new Rectangle(0, 0, r.Width, r.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                    try
                    {
                        for (int y = 0; y < r.Height; y++)
                            Marshal.Copy(src, (r.Y + y) * W + r.X, d.Scan0 + y * d.Stride, r.Width);
                    }
                    finally { part.UnlockBits(d); }
                    EncoderParameters ep = new EncoderParameters(1);
                    ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)qq);
                    using (MemoryStream js = new MemoryStream())
                    {
                        part.Save(js, jpeg, ep);
                        parts[i] = js.ToArray();
                    }
                }
            });
            statEncMs += et.ElapsedMilliseconds;

            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(ms))
            {
                w.Write(Proto.Frame);
                w.Write(rects.Count);
                for (int i = 0; i < rects.Count; i++)
                {
                    Rectangle r = rects[i];
                    w.Write(r.X); w.Write(r.Y); w.Write(r.Width); w.Write(r.Height);
                    w.Write(parts[i].Length);
                    w.Write(parts[i]);
                }
                w.Flush();
                statFrames++;
                statBytes += ms.Length;
                return ms.ToArray();
            }
        }

        // ---- 游標：另外傳位置和形狀，控制端自己畫，游標不用等整張畫面 ----
        void CursorLoop()
        {
            IntPtr lastShape = new IntPtr(-1);
            int lx = int.MinValue, ly = int.MinValue, lastDiv = 1;
            bool lv = false;
            Dictionary<IntPtr, byte[]> cache = new Dictionary<IntPtr, byte[]>();
            try
            {
                while (running)
                {
                    Thread.Sleep(15);
                    Rectangle sc = screen;
                    if (sc.Width == 0) continue;
                    int dv = div;
                    if (dv != lastDiv) { lastDiv = dv; cache.Clear(); lastShape = new IntPtr(-1); lx = int.MinValue; }
                    IntPtr h; Point pt; bool vis;
                    if (!Native.GetCursor(out h, out pt, out vis)) continue;
                    if (vis && h != lastShape)
                    {
                        byte[] msg;
                        if (!cache.TryGetValue(h, out msg))
                        {
                            msg = CursorImage.Message(h, dv);
                            if (cache.Count > 64) cache.Clear();
                            cache[h] = msg;
                        }
                        if (msg != null) ch.Send(msg);
                        lastShape = h;
                    }
                    int x = (pt.X - sc.Left) / dv, y = (pt.Y - sc.Top) / dv;
                    if (x != lx || y != ly || vis != lv)
                    {
                        lx = x; ly = y; lv = vis;
                        ch.Send(Msg.Build(Proto.CursorPos, delegate (BinaryWriter w) { w.Write(x); w.Write(y); w.Write(vis); }));
                    }
                }
            }
            catch (Exception) { }
        }

        void ReceiveLoop()
        {
            try
            {
                while (running)
                {
                    byte[] m = ch.Receive();
                    BinaryReader r = Msg.Reader(m);
                    if (HostProgram.Agent && !LogonService.AgentAllows(m[0]))
                    {
                        string no = L.T("還沒登入 Windows，登入後才能傳檔案。", "Files can be sent after signing in to Windows.");
                        if (m[0] == FileMsg.Begin) ch.Send(FileMsg.Str(FileMsg.Fail, no));
                        else if (m[0] == FileMsg.DownloadRequest) ch.Send(FileMsg.Str(FileMsg.Cancel, no));
                        continue;
                    }
                    if ((m[0] >= Proto.MouseMove && m[0] <= Proto.Key) || m[0] == Proto.KeyText)
                        Interlocked.Exchange(ref lastInputMs, clock.ElapsedMilliseconds);
                    switch (m[0])
                    {
                        case Proto.NetNote:
                            NetLog.Write(NetLog.Clean(r.ReadString()));
                            break;
                        case Proto.Ack:
                            OnAck();
                            try { credits.Release(); } catch (SemaphoreFullException) { }
                            break;
                        case Proto.MouseMove:
                            {
                                int dv = div;
                                int mx = r.ReadInt32() * dv, my = r.ReadInt32() * dv;
                                if (secureDesk != null && secureDesk.Active) secureDesk.SendMove(mx, my);
                                else Native.MouseMove(mx, my, screen);
                                break;
                            }
                        case Proto.MouseButton:
                            {
                                byte b = r.ReadByte(); bool down = r.ReadBoolean();
                                int dv = div;
                                int x = r.ReadInt32() * dv, y = r.ReadInt32() * dv;
                                if (secureDesk != null && secureDesk.Active) secureDesk.SendButton(b, down, x, y);
                                else { Native.MouseMove(x, y, screen); Native.MouseButton(b, down); }
                                break;
                            }
                        case Proto.MouseWheel:
                            {
                                int delta = r.ReadInt32(); bool hor = r.ReadBoolean();
                                if (secureDesk != null && secureDesk.Active) secureDesk.SendWheel(delta, hor);
                                else Native.MouseWheel(delta, hor);
                                break;
                            }
                        case Proto.Key:
                            {
                                ushort vk = r.ReadUInt16(); bool kd = r.ReadBoolean(), ke = r.ReadBoolean();
                                if (secureDesk != null && secureDesk.Active) secureDesk.SendKey(vk, kd, ke);
                                else Native.Key(vk, kd, ke);
                                break;
                            }
                        case Proto.KeyText:
                            {
                                string typed = r.ReadString();
                                if (secureDesk != null && secureDesk.Active) secureDesk.SendText(typed);
                                else Native.TypeText(typed);
                            }
                            break;
                        case Proto.CaretWatch:
                            caretWatch = r.ReadBoolean();
                            if (caretWatch && Interlocked.CompareExchange(ref caretRunning, 1, 0) == 0)
                            {
                                Thread ct = new Thread(CaretLoop);
                                ct.IsBackground = true;
                                ct.Start();
                            }
                            break;
                        case Proto.Settings:
                            {
                                quality = Math.Max(10, Math.Min(95, r.ReadInt32()));
                                bool privacy = r.ReadBoolean();
                                OffOnExit = r.ReadBoolean();
                                // 舊版控制端沒有這個欄位
                                bool hq = r.BaseStream.Position < r.BaseStream.Length && r.ReadBoolean();
                                if (r.BaseStream.Length - r.BaseStream.Position >= 4)
                                {
                                    int fps = Math.Max(10, Math.Min(60, r.ReadInt32()));
                                    if (fps != fpsLimit) { fpsLimit = fps; Log.Write("每秒上限：" + fps + " 張"); }
                                }
                                if (hq != highQuality)
                                {
                                    highQuality = hq;
                                    Log.Write(hq ? "高畫質模式：開" : "高畫質模式：關");
                                    if (hq) lock (bwLock) { wantDiv = 1; lastSwitchMs = clock.ElapsedMilliseconds; bwSamples = 0; }
                                }
                                forceFull = true;
                                bool turnedOff = lastPrivacy == true && !privacy;
                                lastPrivacy = LockBlack.SessionPrivacy = privacy;
                                // 鎖定後的自動黑屏：改別的設定時保持黑屏；只有使用者把隱私模式關掉才亮
                                bool keepBlack = LockBlack.On && !turnedOff;
                                if (!keepBlack) LockBlack.Cancel();
                                if (!HostProgram.Agent && !keepBlack && privacy != PrivacyOverlay.IsOn)
                                {
                                    string err = null;
                                    if (privacy) PrivacyOverlay.Show(Color.Black, out err);
                                    else PrivacyOverlay.Hide();
                                    bool on = PrivacyOverlay.IsOn;
                                    string msg = err ?? "";
                                    ch.Send(Msg.Build(Proto.PrivacyStatus, delegate (BinaryWriter w) { w.Write(on); w.Write(msg); }));
                                }
                                break;
                            }
                        case Proto.VideoMode:
                            {
                                bool want = r.ReadBoolean();
                                if (want != videoWanted)
                                {
                                    Log.Write(want ? "控制端要求顯示卡串流" : "控制端關閉顯示卡串流");
                                    videoWanted = want;
                                    if (want) { videoFailed = false; lock (bwLock) { wantDiv = 1; lastSwitchMs = clock.ElapsedMilliseconds; bwSamples = 0; } }
                                    else SendVideoStatus(false, "");
                                }
                                forceFull = true;
                                break;
                            }
                        case Proto.ViewSize:
                            {
                                bool en = r.ReadBoolean();
                                int vw = r.ReadInt32(), vh = r.ReadInt32();
                                bool fit = r.BaseStream.Position < r.BaseStream.Length && r.ReadByte() == 1;
                                DisplayMode.Match(en, vw, vh, fit);
                                break;
                            }
                        case Proto.ClipSet:
                            {
                                string text = r.ReadString();
                                RunSta(delegate () { if (text.Length > 0) Clipboard.SetText(text); });
                                break;
                            }
                        case Proto.ClipSyncWant:
                            {
                                bool want = r.ReadBoolean();
                                if (want && clip == null)
                                {
                                    clip = new ClipSync(delegate (byte kind, byte[] data) { if (running) try { ch.Send(ClipSync.Message(kind, data)); } catch { } }, false);
                                    clip.Start();
                                }
                                else if (!want && clip != null) { clip.Stop(); clip = null; }
                                break;
                            }
                        case Proto.ClipSync:
                            if (clip != null) clip.ApplyMessage(m);
                            break;
                        case Proto.Command:
                            RunCommand(r.ReadByte());
                            break;
                        case Proto.Ping:
                            ch.Send(m);
                            break;
                        case FileMsg.Begin:
                        case FileMsg.Data:
                        case FileMsg.End:
                        case FileMsg.Done:
                        case FileMsg.Cancel:
                            HandleUpload(m);
                            break;
                        case FileMsg.Ack:
                            { FileSender s = downSender; if (s != null) s.OnAck(); break; }
                        case FileMsg.Saved:
                            { FileSender s = downSender; if (s != null) s.OnSaved(r.ReadString()); break; }
                        case FileMsg.Fail:
                            { FileSender s = downSender; if (s != null) s.OnFail(r.ReadString()); break; }
                        case FileMsg.DownloadRequest:
                            StartDownload();
                            break;
                        case Proto.ClipGet:
                            {
                                string text = "";
                                RunSta(delegate () { if (Clipboard.ContainsText()) text = Clipboard.GetText(); });
                                ch.Send(Msg.Build(Proto.ClipText, delegate (BinaryWriter w) { w.Write(text); }));
                                break;
                            }
                        case Proto.MicData:
                            HandleMic(m);
                            break;
                        case Proto.MicStop:
                            CloseMic();
                            micFailed = false;
                            break;
                        case Proto.CamData:
                            HandleCam(m);
                            break;
                        case Proto.CamStop:
                            CloseCam();
                            camFailed = false;
                            break;
                        case Proto.SyncTest:
                            {
                                // 在主螢幕左上角閃＋嗶；告訴控制端方塊中心在畫面的哪裡
                                Rectangle ps = Screen.PrimaryScreen.Bounds, vs2 = screen;
                                int cx = ps.X - vs2.X + SyncProbe.Box / 2, cy = ps.Y - vs2.Y + SyncProbe.Box / 2;
                                if (vs2.Width > 0 && cx < vs2.Width && cy < vs2.Height && syncTest.Start(ps, cy * vs2.Width + cx))
                                {
                                    Log.Write("同步測試開始");
                                    int d = Math.Max(1, div);
                                    ch.Send(Msg.Build(Proto.SyncTest, delegate (BinaryWriter w) { w.Write(cx / d); w.Write(cy / d); }));
                                }
                                break;
                            }
                        case Proto.Smooth:
                            {
                                bool on = r.ReadBoolean();
                                lock (bwLock)
                                {
                                    if (on && smoothExtra == 0) { smoothExtra = SmoothCredits; credits.Release(SmoothCredits); }
                                    else if (!on && smoothExtra > 0) { Interlocked.Add(ref creditDebt, smoothExtra); smoothExtra = 0; }
                                }
                                break;
                            }
                        case Proto.SoundWant:
                            {
                                bool want = r.ReadBoolean();
                                if (want && sound == null)
                                {
                                    Log.Write("控制端要求遠端聲音");
                                    LoopbackCapture lc = null;
                                    lc = new LoopbackCapture(delegate (int rate, byte[] pcm)
                                    {
                                        if (!running) return;
                                        // 這段聲音從被控端喇叭出來的時間（跟畫面同一個時鐘）：開始錄的時間 + 喇叭延遲
                                        long ts = clock.ElapsedMilliseconds - pcm.Length * 1000L / (rate * 4) + lc.OutputLatencyMs;
                                        if (syncTest.Active) syncTest.NoteSound(pcm, rate, ts);
                                        try { ch.Send(Msg.Build(Proto.Sound, delegate (BinaryWriter w) { w.Write(rate); w.Write(pcm.Length); w.Write(pcm); w.Write(ts); })); } catch { }
                                    }, delegate (string msg) { Log.Write("遠端聲音: " + msg); });
                                    sound = lc;
                                    sound.Start();
                                }
                                else if (!want && sound != null) { sound.Stop(); sound = null; Log.Write("控制端關閉遠端聲音"); }
                                break;
                            }
                    }
                }
            }
            catch (Exception) { }
            if (sound != null) { sound.Stop(); sound = null; }
            if (clip != null) { clip.Stop(); clip = null; }
            CloseMic();
            CloseCam();
            running = false;
            if (upRecv != null) upRecv.Abort();
            FileSender ds = downSender;
            if (ds != null) ds.Cancel();
        }

        [DllImport("user32.dll")] static extern bool LockWorkStation();

        static void RunCommand(byte c)
        {
            try
            {
                if (c == 1) { if (!HostProgram.Agent) { Log.Write("控制端要求鎖定電腦"); LockBlack.Start(); if (!LockWorkStation()) Log.Write("鎖定失敗"); } }
                else if (c == 2) { if (!LogonService.RequestSas()) Log.Write("無法送出 Ctrl+Alt+Del：沒有安裝登入前連線的服務"); }
                else if (c == 3)
                {
                    Log.Write("控制端要求重新開機");
                    ProcessStartInfo psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/r /t 0");   // 不加 /f：有沒存檔的程式時 Windows 會先問
                    psi.CreateNoWindow = true; psi.UseShellExecute = false;
                    Process.Start(psi);
                }
            }
            catch (Exception ex) { Log.Write("執行控制端的要求失敗: " + ex.Message); }
        }

        // ---- 網頁版鍵盤打開時：回報正在輸入的位置，讓 iPad 把它捲到鍵盤上方 ----
        volatile bool caretWatch;
        int caretRunning;

        void CaretLoop()
        {
            try
            {
                Rectangle last = new Rectangle(-1, -1, -1, -1);
                int lastDv = 1;
                while (running && caretWatch)
                {
                    Rectangle sc = screen;
                    Rectangle c = sc.Width > 0 ? Caret.Find(sc) : Rectangle.Empty;
                    int dv = div;
                    if (c != last || dv != lastDv)
                    {
                        last = c; lastDv = dv;
                        int x = (c.X - sc.Left) / dv, y = (c.Y - sc.Top) / dv, w = (c.Width + dv - 1) / dv, h = (c.Height + dv - 1) / dv;
                        if (c.IsEmpty) { x = y = w = h = 0; }
                        ch.Send(Msg.Build(Proto.CaretPos, delegate (BinaryWriter bw) { bw.Write(x); bw.Write(y); bw.Write(w); bw.Write(h); }));
                    }
                    Thread.Sleep(150);
                }
            }
            catch (Exception) { }
            finally { Interlocked.Exchange(ref caretRunning, 0); }
        }

        // ---- 遠端麥克風：把控制端的聲音播放到 VB-Audio Virtual Cable ----
        ClipSync clip;              // 複製貼上自動同步（控制端開啟時才有）
        MicPlayer mic;
        LoopbackCapture sound;      // 遠端聲音（控制端要求時才錄）
        bool micFailed;

        void HandleMic(byte[] m)
        {
            if (mic == null)
            {
                if (micFailed) return;
                string err;
                int dev = MicPlayer.FindCable(Audio.CableName);
                if (dev < 0)
                    err = L.T("被控端還沒安裝 VB-Audio Virtual Cable（虛擬麥克風驅動程式），收不到聲音。\r\n", "VB-Audio Virtual Cable (virtual microphone driver) is not installed on the remote PC, so it cannot receive audio.\r\n") +
                          L.T("請在被控端安裝後重新開機（不用改預設麥克風，程式會自動切換）。", "Install it on the remote PC and restart (no need to change the default microphone; it switches automatically).");
                else
                {
                    mic = new MicPlayer();
                    err = mic.Open(dev);
                    if (err != null) mic = null;
                }
                string note = null;
                if (err == null)
                {
                    // 自動把預設麥克風切到 CABLE Output，關閉/斷線時切回原本的
                    string sw = DefaultMic.SwitchTo("CABLE Output");
                    if (sw != null)
                    {
                        Log.Write("麥克風切換: " + sw);
                        note = L.T("聲音已送到被控端，但無法自動切換預設麥克風（", "Audio is reaching the remote PC, but the default microphone could not be switched automatically (") + sw + L.T("）。\r\n請在被控端的程式裡手動選擇「CABLE Output」當麥克風。", "). \r\nPlease select \"CABLE Output\" as the microphone in the remote app.");
                    }
                }
                string msg = err ?? note ?? "";
                ch.Send(Msg.Build(Proto.MicStatus, delegate (BinaryWriter w) { w.Write(err == null); w.Write(msg); }));
                if (err != null) { micFailed = true; Log.Write("麥克風: " + err.Replace("\r\n", " ")); return; }
            }
            mic.Write(m, 1, m.Length - 1);
        }

        void CloseMic()
        {
            MicPlayer p = mic;
            mic = null;
            if (p != null) { p.Close(); DefaultMic.Restore(); }
        }

        // ---- 遠端攝影機：把控制端的畫面變成被控端上的一台攝影機 ----
        CamFeed cam;
        bool camFailed;

        void HandleCam(byte[] m)
        {
            if (cam == null)
            {
                if (camFailed) return;
                string err = CamFeed.Prepare();
                string msg = err ?? L.T("攝影機畫面已送到被控端。請在會議軟體的攝影機選單選「", "Camera video is reaching the remote PC. In the meeting app, choose \"") + CamFeed.CameraName +
                    L.T("」。\r\n清單裡沒有的話：把被控端的瀏覽器整個關掉再打開（只有第一次需要）。", "\" as the camera.\r\nIf it is not in the list, close the browser on the remote PC completely and open it again (only needed the first time).");
                ch.Send(Msg.Build(Proto.CamStatus, delegate (BinaryWriter w) { w.Write(err == null); w.Write(msg); }));
                if (err != null) { camFailed = true; Log.Write("攝影機: " + err); return; }
                cam = new CamFeed();
                cam.Start();
                Log.Write("控制端開啟攝影機");
            }
            cam.Push(m, 1);
        }

        void CloseCam()
        {
            CamFeed c = cam;
            cam = null;
            if (c == null) return;
            c.Stop();
            Log.Write("控制端關閉攝影機（收到 " + c.Frames + " 張，來不及處理丟掉 " + c.Dropped + " 張，壞掉 " + c.Bad + " 張）");
        }

        // ---- 檔案傳輸 ----
        FileReceiver upRecv;
        volatile FileSender downSender;

        void HandleUpload(byte[] m)
        {
            if (upRecv == null)
            {
                if (m[0] != FileMsg.Begin) return;
                upRecv = new FileReceiver(ch, inbox);
            }
            if (!upRecv.Handle(m)) return;
            FileReceiver done = upRecv;
            upRecv = null;
            if (done.Error == null)
            {
                Log.Write("收到 " + done.Files + " 個檔案 → " + done.BaseDir);
                if (done.Files > 0) FileMsg.OpenFolder(done.BaseDir);
            }
            else Log.Write("接收檔案中止: " + done.Error);
        }

        void StartDownload()
        {
            if (downSender != null)
            {
                ch.Send(FileMsg.Str(FileMsg.Cancel, L.T("已經有一個下載正在進行", "A download is already in progress")));
                return;
            }
            List<string> paths = new List<string>();
            RunSta(delegate ()
            {
                if (Clipboard.ContainsFileDropList())
                    foreach (string p in Clipboard.GetFileDropList()) paths.Add(p);
            });
            List<KeyValuePair<string, string>> files = paths.Count > 0 ? FileMsg.Expand(paths) : null;
            if (files == null || files.Count == 0)
            {
                ch.Send(FileMsg.Str(FileMsg.Cancel, paths.Count == 0
                    ? L.T("遠端剪貼簿裡沒有檔案。\r\n\r\n請先在遠端的檔案總管選取檔案或資料夾、按 Ctrl+C，\r\n再按「下載遠端檔案」。", "There are no files on the remote clipboard.\r\n\r\nSelect files or folders in File Explorer on the remote PC, press Ctrl+C,\r\nthen click \"Download remote files\".")
                    : L.T("選取的資料夾是空的", "The selected folder is empty")));
                return;
            }
            FileSender s = new FileSender(ch, files);
            s.Finished = delegate (FileSender x)
            {
                Log.Write(x.Error == null ? "傳出 " + x.FileCount + " 個檔案" : "傳出檔案中止: " + x.Error);
                downSender = null;
            };
            int count = files.Count; long total = s.Total;
            ch.Send(Msg.Build(FileMsg.DownloadStart, delegate (BinaryWriter w) { w.Write(count); w.Write(total); }));
            downSender = s;
            s.Start();
        }

        static void RunSta(ThreadStart a)
        {
            Thread t = new Thread(delegate () { try { a(); } catch { } });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join(3000);
        }
    }

    static partial class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        struct POINT { public int x, y; }
        [StructLayout(LayoutKind.Sequential)]
        struct CURSORINFO { public int cbSize; public int flags; public IntPtr hCursor; public POINT pt; }
        [StructLayout(LayoutKind.Sequential)]
        struct ICONINFO { public bool fIcon; public int xHotspot, yHotspot; public IntPtr hbmMask, hbmColor; }
        [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CURSORINFO ci);
        [DllImport("user32.dll")] static extern bool GetIconInfo(IntPtr h, out ICONINFO ii);
        [DllImport("user32.dll")] static extern bool DrawIconEx(IntPtr hdc, int x, int y, IntPtr icon, int w, int h, int step, IntPtr brush, int flags);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
        static readonly Dictionary<IntPtr, Point> hotspots = new Dictionary<IntPtr, Point>();

        [DllImport("kernel32.dll", EntryPoint = "SetThreadExecutionState")] static extern uint SetExecState(uint f);

        /// <summary>
        /// 連線中保持螢幕開著（呼叫的執行緒結束或 DisplayNotRequired 後失效）：螢幕關著時 Windows 不會更新畫面，
        /// DXGI 就抓不到新畫面。輕推滑鼠 1 像素再推回來（帶 INJECTED 旗標，不會被當成有人在本機操作）。
        /// </summary>
        public static void WakeDisplay()
        {
            SetExecState(0x80000003);   // CONTINUOUS | SYSTEM_REQUIRED | DISPLAY_REQUIRED
            Send(Mouse(0x0001, 0, 1, 0));
            Send(Mouse(0x0001, 0, -1, 0));
        }

        public static void DisplayNotRequired() { SetExecState(0x80000000); }

        /// <summary>目前游標：形狀（隱私模式下換回原圖）、位置、是否顯示。</summary>
        public static bool GetCursor(out IntPtr shape, out Point pos, out bool visible)
        {
            CURSORINFO ci = new CURSORINFO();
            ci.cbSize = Marshal.SizeOf(typeof(CURSORINFO));
            shape = IntPtr.Zero; pos = Point.Empty; visible = false;
            if (!GetCursorInfo(ref ci)) return false;
            pos = new Point(ci.pt.x, ci.pt.y);
            visible = (ci.flags & 1) != 0 && ci.hCursor != IntPtr.Zero;
            if (visible) shape = VisibleCursor(ci.hCursor);
            return true;
        }

        public static void DrawCursor(Graphics g, Rectangle vs)
        {
            CURSORINFO ci = new CURSORINFO();
            ci.cbSize = Marshal.SizeOf(typeof(CURSORINFO));
            if (!GetCursorInfo(ref ci) || (ci.flags & 1) == 0 || ci.hCursor == IntPtr.Zero) return;
            ci.hCursor = VisibleCursor(ci.hCursor); // 隱私模式下螢幕上的游標是透明的，畫面裡改用原圖
            Point hot;
            if (!hotspots.TryGetValue(ci.hCursor, out hot))
            {
                ICONINFO ii;
                if (!GetIconInfo(ci.hCursor, out ii)) return;
                hot = new Point(ii.xHotspot, ii.yHotspot);
                if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
                if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
                if (hotspots.Count > 64) hotspots.Clear();
                hotspots[ci.hCursor] = hot;
            }
            IntPtr hdc = g.GetHdc();
            try { DrawIconEx(hdc, ci.pt.x - vs.Left - hot.X, ci.pt.y - vs.Top - hot.Y, ci.hCursor, 0, 0, 0, IntPtr.Zero, 3); }
            finally { g.ReleaseHdc(hdc); }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr extra; }
        [StructLayout(LayoutKind.Sequential)]
        struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr extra; }
        [StructLayout(LayoutKind.Explicit)]
        struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
        [StructLayout(LayoutKind.Sequential)]
        struct INPUT { public uint type; public InputUnion u; }

        [DllImport("user32.dll", SetLastError = true)]
        static extern uint SendInput(uint n, INPUT[] inputs, int size);
        [DllImport("user32.dll")]
        static extern uint MapVirtualKey(uint code, uint mapType);
        [DllImport("kernel32.dll")]
        static extern bool SetProcessWorkingSetSize(IntPtr proc, IntPtr min, IntPtr max);

        /// <summary>最後一次送出遠端輸入的時間（TickCount；0 = 還沒有）。用來分辨是不是有人在電腦前操作。</summary>
        public static volatile int LastRemoteInput;

        static void Send(INPUT i)
        {
            SendInput(1, new INPUT[] { i }, Marshal.SizeOf(typeof(INPUT)));
            LastRemoteInput = Environment.TickCount;
        }

        static INPUT Mouse(uint flags, uint data, int dx, int dy)
        {
            INPUT i = new INPUT();
            i.type = 0;
            i.u.mi.dwFlags = flags; i.u.mi.mouseData = data; i.u.mi.dx = dx; i.u.mi.dy = dy;
            return i;
        }

        public static void MouseMove(int x, int y, Rectangle vs)
        {
            if (vs.Width < 2 || vs.Height < 2) return;
            x = Math.Max(0, Math.Min(vs.Width - 1, x));
            y = Math.Max(0, Math.Min(vs.Height - 1, y));
            int nx = (int)Math.Round(x * 65535.0 / (vs.Width - 1));
            int ny = (int)Math.Round(y * 65535.0 / (vs.Height - 1));
            Send(Mouse(0x0001 | 0x8000 | 0x4000, 0, nx, ny)); // MOVE | ABSOLUTE | VIRTUALDESK
        }

        public static void MouseButton(byte b, bool down)
        {
            uint f; uint data = 0;
            switch (b)
            {
                case 0: f = down ? 0x0002u : 0x0004u; break;
                case 1: f = down ? 0x0008u : 0x0010u; break;
                case 2: f = down ? 0x0020u : 0x0040u; break;
                case 3: f = down ? 0x0080u : 0x0100u; data = 1; break;
                case 4: f = down ? 0x0080u : 0x0100u; data = 2; break;
                default: return;
            }
            Send(Mouse(f, data, 0, 0));
        }

        public static void MouseWheel(int delta, bool horizontal)
        {
            Send(Mouse(horizontal ? 0x1000u : 0x0800u, unchecked((uint)delta), 0, 0));
        }

        public static void Key(ushort vk, bool down, bool extended)
        {
            INPUT i = new INPUT();
            i.type = 1;
            i.u.ki.wVk = vk;
            if (vk == 0x10 || vk == 0xA0 || vk == 0xA1)
            {
                // Shift 用掃描碼送（KEYEVENTF_SCANCODE），左右 Shift 才分得出來：
                // 微軟注音可以設定只用右 Shift 切換中英，以前右 Shift 也被當成左 Shift 送，就切不動
                i.u.ki.wVk = 0;
                i.u.ki.wScan = vk == 0xA1 ? (ushort)0x36 : (ushort)0x2A;
                i.u.ki.dwFlags = (down ? 0u : 0x0002u) | 0x0008u;
                Send(i);
                return;
            }
            i.u.ki.wScan = (ushort)MapVirtualKey(vk, 0);
            i.u.ki.dwFlags = (down ? 0u : 0x0002u) | (extended ? 0x0001u : 0u);
            Send(i);
        }

        /// <summary>直接輸入一串文字（KEYEVENTF_UNICODE），中文等任何字元都可以，不受遠端輸入法狀態影響。</summary>
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("imm32.dll")] static extern IntPtr ImmGetDefaultIMEWnd(IntPtr hwnd);
        [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, int msg, IntPtr w, IntPtr l, int flags, int timeout, out IntPtr result);
        const int WM_IME_CONTROL = 0x283, IMC_GETOPENSTATUS = 5, IMC_SETOPENSTATUS = 6;
        static readonly object imeLock = new object();
        static IntPtr imeWnd = IntPtr.Zero;      // 目前暫時關掉輸入法的視窗
        static int imeRestoreAt;                 // Environment.TickCount

        static IntPtr ImeCtl(IntPtr wnd, int cmd, int val)
        {
            IntPtr r;
            if (SendMessageTimeout(wnd, WM_IME_CONTROL, new IntPtr(cmd), new IntPtr(val), 2, 200, out r) == IntPtr.Zero) return IntPtr.Zero;
            return r;
        }

        /// <summary>
        /// 遠端開著中文輸入法時，送進去的全形標點會被輸入法攔進組字區、Enter 也會被吃掉。
        /// 打字期間先把前景視窗的輸入法切成英數，打完一小段時間後再切回來。
        /// </summary>
        static void ImePause(int chars)
        {
            lock (imeLock)
            {
                if (imeWnd == IntPtr.Zero)
                {
                    IntPtr ime = ImmGetDefaultIMEWnd(GetForegroundWindow());
                    if (ime != IntPtr.Zero && ImeCtl(ime, IMC_GETOPENSTATUS, 0) != IntPtr.Zero)
                    {
                        ImeCtl(ime, IMC_SETOPENSTATUS, 0);
                        imeWnd = ime;
                        Thread t = new Thread(ImeRestoreLoop);
                        t.IsBackground = true;
                        t.Start();
                    }
                }
                imeRestoreAt = Environment.TickCount + 300 + chars * 2;
            }
        }

        static void ImeRestoreLoop()
        {
            while (true)
            {
                Thread.Sleep(50);
                lock (imeLock)
                {
                    if (Environment.TickCount - imeRestoreAt < 0) continue;
                    ImeCtl(imeWnd, IMC_SETOPENSTATUS, 1);
                    imeWnd = IntPtr.Zero;
                    return;
                }
            }
        }

        public static void TypeText(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length > 4096) return;
            ImePause(s.Length);
            List<INPUT> list = new List<INPUT>();
            foreach (char ch in s)
            {
                if (ch == '\r') continue;
                if (ch == '\n' || ch == '\t')
                {
                    ushort vk = (ushort)(ch == '\n' ? 0x0D : 0x09);
                    for (int up = 0; up < 2; up++)
                    {
                        INPUT k = new INPUT();
                        k.type = 1; k.u.ki.wVk = vk; k.u.ki.wScan = (ushort)MapVirtualKey(vk, 0);
                        k.u.ki.dwFlags = up == 1 ? 0x0002u : 0u;
                        list.Add(k);
                    }
                    continue;
                }
                for (int up = 0; up < 2; up++)
                {
                    INPUT i = new INPUT();
                    i.type = 1; i.u.ki.wVk = 0; i.u.ki.wScan = ch;
                    i.u.ki.dwFlags = 0x0004u | (up == 1 ? 0x0002u : 0u);   // KEYEVENTF_UNICODE
                    list.Add(i);
                }
            }
            if (list.Count > 0) SendInput((uint)list.Count, list.ToArray(), Marshal.SizeOf(typeof(INPUT)));
            LastRemoteInput = Environment.TickCount;
        }

        public static void TrimMemory()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            try { SetProcessWorkingSetSize(Process.GetCurrentProcess().Handle, new IntPtr(-1), new IntPtr(-1)); } catch { }
        }
    }

    class SetupForm : Form
    {
        protected override void OnLoad(EventArgs e) { Dpi.FitForm(this, new SizeF(9F, 20F)); base.OnLoad(e); }


        readonly TextBox port = new TextBox(), pw1 = new TextBox(), pw2 = new TextBox();
        readonly CheckBox autostart = new CheckBox();

        public bool Saved;
        public bool FromTray;

        public SetupForm()
        {
            Text = L.T("Remote Control 主機設定", "Remote Control - Host settings");
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            // 版面以開發機的字型大小設計：字型比較大的電腦（高 DPI、Windows 11 字型較寬）自動等比放大
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(360, 210);
            Font = new Font("Microsoft YaHei UI", 9f);

            int existingPort = Proto.DefaultPort;
            try { if (File.Exists(HostProgram.ConfigPath)) existingPort = HostConfig.Load(HostProgram.ConfigPath).Port; } catch { }

            AddRow(L.T("連線埠:", "Port:"), port, 15); port.Text = existingPort.ToString();
            AddRow(L.T("連線密碼:", "Password:"), pw1, 50); pw1.UseSystemPasswordChar = true;
            AddRow(L.T("確認密碼:", "Confirm:"), pw2, 85); pw2.UseSystemPasswordChar = true;

            autostart.Text = L.T("Windows 登入後自動在背景啟動", "Start automatically at Windows sign-in");
            autostart.Location = new Point(110, 120); autostart.AutoSize = true;
            autostart.Checked = !File.Exists(HostProgram.ConfigPath) || Autostart.IsEnabled();
            Controls.Add(autostart);

            Button ok = new Button();
            ok.Text = L.T("儲存", "Save"); ok.Location = new Point(250, 160); ok.Size = new Size(90, 30);
            ok.Click += delegate { Save(); };
            Controls.Add(ok);
            AcceptButton = ok;
        }

        void AddRow(string label, TextBox box, int y)
        {
            Label l = new Label();
            l.Text = label; l.Location = new Point(15, y + 3); l.AutoSize = true;
            box.Location = new Point(110, y); box.Width = 230;
            Controls.Add(l); Controls.Add(box);
        }

        void Save()
        {
            int p;
            if (!int.TryParse(port.Text.Trim(), out p) || p < 1 || p > 65535) { MessageBox.Show(this, L.T("連線埠必須是 1-65535", "Port must be 1-65535")); return; }
            if (pw1.Text.Length < 8) { MessageBox.Show(this, L.T("密碼至少 8 個字元（會暴露在網際網路上，建議 12 字元以上）", "Password must be at least 8 characters (12+ recommended, since it may be exposed to the internet)")); return; }
            if (pw1.Text != pw2.Text) { MessageBox.Show(this, L.T("兩次密碼不一致", "Passwords do not match")); return; }
            Cursor = Cursors.WaitCursor;
            try
            {
                HostConfig.Save(HostProgram.ConfigPath, p, pw1.Text);
                string note = Autostart.Set(autostart.Checked);
                if (note != null) MessageBox.Show(this, note, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch (Exception ex) { Cursor = Cursors.Default; MessageBox.Show(this, L.T("儲存失敗: ", "Save failed: ") + ex.Message); return; }
            Cursor = Cursors.Default;
            Saved = true;
            if (!FromTray)
                MessageBox.Show(this, L.T("設定已儲存。\r\n若主機程式已在執行，請在右下角圖示選「重新啟動」讓新密碼生效。", "Settings saved.\r\nIf the host is already running, choose \"Restart\" from the tray icon to apply the new password."), Text);
            Close();
        }
    }
}
