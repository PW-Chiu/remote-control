using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Accessibility;

namespace RemoteControl
{
    /// <summary>
    /// 一個 VPN 設定（通用型）：用哪個 App、怎麼判斷已連線（虛擬網卡名稱關鍵字）、
    /// 以及（選填）連線 / 中斷用的指令。沒有指令時就打開 App，試著自動按它視窗上的「連線 / 中斷」按鈕。
    /// </summary>
    class VpnProfile
    {
        public string Name = "", Kind = "custom", App = "", Arg = "", Match = "", ConnectCmd = "", DisconnectCmd = "";
        public override string ToString() { return Name; }
        public VpnKind KindInfo { get { return VpnKind.Get(Kind); } }

        /// <summary>任何一張名稱或描述含關鍵字（用 | 分隔）的網卡是「已連線」就算 VPN 已連上。</summary>
        public bool Connected
        {
            get
            {
                string[] keys = Expand(Match).Split(new char[] { '|' }, StringSplitOptions.RemoveEmptyEntries);
                if (keys.Length == 0) return false;
                try
                {
                    foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                    {
                        if (ni.OperationalStatus != OperationalStatus.Up) continue;
                        foreach (string k in keys)
                        {
                            string kk = k.Trim(); if (kk.Length == 0) continue;
                            if (ni.Description.IndexOf(kk, StringComparison.OrdinalIgnoreCase) >= 0 || ni.Name.IndexOf(kk, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                        }
                    }
                }
                catch { }
                return false;
            }
        }

        /// <summary>App 或指令其中之一存在才算「可用」。</summary>
        public bool Available { get { return (App.Length > 0 && File.Exists(Expand(App))) || ConnectCmd.Length > 0 || Kind == "windows"; } }

        /// <summary>能不能不靠使用者自動連線（有連線指令，或 App 有已知的「連線」按鈕）。</summary>
        public bool CanAuto { get { return ConnectCmd.Length > 0 || KindInfo.ConnectNames.Length > 0; } }

        public string Expand(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string app = Environment.ExpandEnvironmentVariables(App ?? "");
            string dir = app.Length > 0 ? Path.GetDirectoryName(app) : "";
            return Environment.ExpandEnvironmentVariables(s).Replace("{app}", app).Replace("{dir}", dir).Replace("{arg}", Arg ?? "");
        }
    }

    /// <summary>已知的 VPN App 種類與預設值。</summary>
    class VpnKind
    {
        public string Id, Zh, En, ArgZh = "", ArgEn = "", Match = "", ConnectCmd = "", DisconnectCmd = "";
        public string[] Exes = new string[0];               // 相對於 Program Files 的路徑
        public string[] ConnectNames = new string[0], DisconnectNames = new string[0];

        // VPN App 按鈕上的字：繁體、簡體（簡體寫成 \u 跳脫字元，避免轉繁體時被合併掉）、英文。FortiClient 繁中版是「連接」。
        static readonly string[] CN = { "連線", "連接", "\u8fde\u7ebf", "\u8fde\u63a5", "Connect" };
        static readonly string[] DN = { "中斷連線", "中斷連接", "\u4e2d\u65ad\u8fde\u63a5", "\u4e2d\u65ad\u8fde\u7ebf", "中斷", "斷開連接", "斷開", "\u65ad\u5f00\u8fde\u63a5", "\u65ad\u5f00", "Disconnect" };

        public static readonly VpnKind[] All = new VpnKind[]
        {
            new VpnKind { Id = "forti", Zh = "FortiClient", En = "FortiClient", Exes = new[] { @"Fortinet\FortiClient\FortiClient.exe" },
                Match = "Fortinet", ConnectNames = CN, DisconnectNames = DN },
            new VpnKind { Id = "cisco", Zh = "Cisco Secure Client / AnyConnect", En = "Cisco Secure Client / AnyConnect",
                Exes = new[] { @"Cisco\Cisco Secure Client\UI\csc_ui.exe", @"Cisco\Cisco AnyConnect Secure Mobility Client\vpnui.exe" },
                Match = "Cisco AnyConnect|Cisco Secure Client", ConnectNames = CN, DisconnectNames = DN },
            new VpnKind { Id = "gp", Zh = "GlobalProtect（Palo Alto）", En = "GlobalProtect (Palo Alto)", Exes = new[] { @"Palo Alto Networks\GlobalProtect\PanGPA.exe" },
                Match = "PANGP", ConnectNames = CN, DisconnectNames = DN },
            new VpnKind { Id = "openvpn", Zh = "OpenVPN GUI", En = "OpenVPN GUI", Exes = new[] { @"OpenVPN\bin\openvpn-gui.exe" },
                ArgZh = "設定檔名稱（.ovpn 檔名，不含副檔名）", ArgEn = "Config name (.ovpn file name, no extension)",
                Match = "TAP-Windows|OpenVPN|Wintun", ConnectCmd = "\"{app}\" --command connect \"{arg}\"", DisconnectCmd = "\"{app}\" --command disconnect \"{arg}\"" },
            new VpnKind { Id = "ovpnconnect", Zh = "OpenVPN Connect", En = "OpenVPN Connect", Exes = new[] { @"OpenVPN Connect\OpenVPNConnect.exe" },
                Match = "OpenVPN|TAP-Windows|Wintun", ConnectNames = CN, DisconnectNames = DN },
            new VpnKind { Id = "wireguard", Zh = "WireGuard", En = "WireGuard", Exes = new[] { @"WireGuard\wireguard.exe" },
                ArgZh = "通道名稱", ArgEn = "Tunnel name", Match = "WireGuard",
                ConnectNames = new[] { "啟用", "\u542f\u7528", "Activate" }, DisconnectNames = new[] { "停用", "Deactivate" } },
            new VpnKind { Id = "pulse", Zh = "Ivanti / Pulse Secure", En = "Ivanti / Pulse Secure",
                Exes = new[] { @"Common Files\Pulse Secure\JamUI\Pulse.exe", @"Common Files\Ivanti Secure Access Client\JamUI\Pulse.exe" },
                Match = "Juniper|Pulse Secure|Ivanti", ConnectNames = CN, DisconnectNames = DN },
            new VpnKind { Id = "windows", Zh = "Windows 內建 VPN", En = "Windows built-in VPN",
                ArgZh = "VPN 連線名稱（設定 → 網路 → VPN 裡的名稱）", ArgEn = "VPN connection name (Settings → Network → VPN)",
                Match = "{arg}", ConnectCmd = "rasdial \"{arg}\"", DisconnectCmd = "rasdial \"{arg}\" /disconnect" },
            new VpnKind { Id = "custom", Zh = "其他 App（自己選）", En = "Other app (choose)", ConnectNames = CN, DisconnectNames = DN },
        };

        public string Label { get { return L.T(Zh, En); } }
        public override string ToString() { return Label; }

        public static VpnKind Get(string id)
        {
            foreach (VpnKind k in All) if (k.Id == id) return k;
            return All[All.Length - 1];
        }

        /// <summary>這台電腦上這種 App 的安裝位置；沒裝回傳 null。</summary>
        public string FindExe()
        {
            foreach (string rel in Exes)
                foreach (string pf in new string[] { Environment.GetEnvironmentVariable("ProgramW6432"), Environment.GetEnvironmentVariable("ProgramFiles"), Environment.GetEnvironmentVariable("ProgramFiles(x86)") })
                {
                    if (string.IsNullOrEmpty(pf)) continue;
                    string p = Path.Combine(pf, rel);
                    if (File.Exists(p)) return p;
                }
            return null;
        }

        public VpnProfile NewProfile()
        {
            VpnProfile p = new VpnProfile();
            p.Kind = Id; p.Name = Zh.Split('（', '(', ' ')[0].Trim();
            if (Id == "windows") p.Name = "Windows VPN";
            if (Id == "custom") p.Name = "VPN";
            p.App = FindExe() ?? "";
            p.Match = Match; p.ConnectCmd = ConnectCmd; p.DisconnectCmd = DisconnectCmd;
            if (Id == "cisco" && p.App.Length > 0)
            {
                // AnyConnect / Secure Client 附的指令列工具可以直接中斷（連線還是要在 App 裡輸入帳密）
                string d = Path.GetDirectoryName(p.App);
                foreach (string c in new string[] { Path.Combine(d, "vpncli.exe"), Path.Combine(Path.GetDirectoryName(d), "vpncli.exe") })
                    if (File.Exists(c)) { p.DisconnectCmd = "\"" + c + "\" disconnect"; break; }
            }
            return p;
        }
    }

    /// <summary>VPN 設定存在 %APPDATA%\RemoteControl\vpn.txt（跟 Linux 連線清單同一個地方，被控端和控制端共用）。</summary>
    static class VpnStore
    {
        static string PathFile
        {
            get
            {
                string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RemoteControl");
                Directory.CreateDirectory(d);
                return Path.Combine(d, "vpn.txt");
            }
        }

        // 一行一個：名稱 \t 種類 \t App \t 參數 \t 網卡關鍵字 \t 連線指令 \t 中斷指令
        public static List<VpnProfile> Load()
        {
            List<VpnProfile> list = new List<VpnProfile>();
            bool exists = false;
            try
            {
                if (File.Exists(PathFile))
                {
                    exists = true;
                    foreach (string line in File.ReadAllLines(PathFile, Encoding.UTF8))
                    {
                        string[] f = line.Split('\t');
                        if (f.Length < 5 || f[0].Trim().Length == 0) continue;
                        VpnProfile p = new VpnProfile();
                        p.Name = f[0]; p.Kind = f[1]; p.App = f[2]; p.Arg = f[3]; p.Match = f[4];
                        p.ConnectCmd = f.Length > 5 ? f[5] : ""; p.DisconnectCmd = f.Length > 6 ? f[6] : "";
                        list.Add(p);
                    }
                }
            }
            catch { }
            if (!exists)
            {
                // 第一次：自動加入這台電腦已安裝的 VPN App
                foreach (VpnKind k in VpnKind.All)
                    if (k.Exes.Length > 0 && k.FindExe() != null) list.Add(k.NewProfile());
                if (list.Count > 0) Save(list);
            }
            return list;
        }

        public static void Save(List<VpnProfile> list)
        {
            List<string> lines = new List<string>();
            foreach (VpnProfile p in list)
                lines.Add(C(p.Name) + "\t" + C(p.Kind) + "\t" + C(p.App) + "\t" + C(p.Arg) + "\t" + C(p.Match) + "\t" + C(p.ConnectCmd) + "\t" + C(p.DisconnectCmd));
            try { File.WriteAllLines(PathFile, lines.ToArray(), Encoding.UTF8); } catch { }
        }
        static string C(string s) { return (s ?? "").Replace("\t", " ").Replace("\r", "").Replace("\n", "").Trim(); }

        public static VpnProfile Find(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            foreach (VpnProfile p in Load()) if (p.Name == name) return p;
            return null;
        }
    }

    /// <summary>
    /// 連線 / 中斷 VPN，並記錄哪些是本程式幫忙連上的：用到它的 Linux 連線全部結束後，
    /// 若該連線設定勾了「自動中斷」，就只中斷由本程式連上的 VPN（使用者自己先連好的不動）。
    /// </summary>
    static class Vpn
    {
        static readonly Dictionary<string, int> users = new Dictionary<string, int>();
        static readonly HashSet<string> ours = new HashSet<string>();

        /// <summary>打開（或叫出）VPN App 視窗。</summary>
        public static bool Open(VpnProfile p)
        {
            try
            {
                string app = p.Expand(p.App);
                if (app.Length > 0 && File.Exists(app)) { Process.Start(app); return true; }
                if (p.Kind == "windows") { Process.Start("ms-settings:network-vpn"); return true; }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// 自動連線：有連線指令就執行，否則打開 App 並試著按「連線」按鈕。成功回傳 null，
        /// 失敗回傳給使用者看的訊息（之後可以讓使用者手動連，程式繼續等）。請在背景執行緒呼叫。
        /// </summary>
        public static string Connect(VpnProfile p)
        {
            if (p.Connected) return null;
            string cmd = p.Expand(p.ConnectCmd);
            if (cmd.Length > 0)
            {
                EnsureAppRunning(p);
                int code;
                string outp = Run(cmd, 60000, out code);
                // 指令回報失敗就不用再等 30 秒（例如 Windows VPN 名稱打錯）
                if (WaitState(p, true, code == 0 ? 30 : 3)) { Mark(p, true); return null; }
                return (code != 0
                        ? L.T("「", "The \"") + p.Name + L.T("」的連線指令失敗。", "\" connect command failed.")
                        : L.T("已執行「", "Ran the \"") + p.Name + L.T("」的連線指令，但 30 秒內沒有連上。", "\" connect command, but it didn't connect within 30 s.")) +
                    (outp.Length > 0 ? "\r\n" + Last(outp, 300) : "");
            }
            if (!Open(p)) return L.T("找不到「", "Can't find the \"") + p.Name + L.T("」的 App，請在 VPN 設定確認位置。", "\" app; check its location in VPN settings.");
            string[] names = p.KindInfo.ConnectNames;
            IntPtr win = IntPtr.Zero;
            bool clicked = names.Length > 0 && ClickButton(p, names, 15, out win);
            if (WaitState(p, true, clicked ? 30 : 3))
            {
                Mark(p, true);
                if (clicked && win != IntPtr.Zero) PostMessage(win, 0x0010, IntPtr.Zero, IntPtr.Zero);   // 關掉視窗（多數 VPN App 會縮回系統匣）
                return null;
            }
            return clicked
                ? L.T("已按下「連線」，但 30 秒內沒有連上。可能需要輸入密碼或驗證碼，請在 ", "Connect was pressed but nothing connected in 30 s. It may need a password or code; finish it in ") + p.Name + L.T(" 視窗完成。", ".")
                : L.T("已打開 ", "Opened ") + p.Name + L.T("，請在它的視窗按連線。", "; please connect in its window.");
        }

        /// <summary>中斷 VPN。成功回傳 null，失敗回傳訊息。請在背景執行緒呼叫。</summary>
        public static string Disconnect(VpnProfile p)
        {
            if (!p.Connected) { Mark(p, false); return null; }
            string cmd = p.Expand(p.DisconnectCmd);
            if (cmd.Length > 0)
            {
                int code;
                Run(cmd, 30000, out code);
                if (WaitState(p, false, code == 0 ? 15 : 3)) { Mark(p, false); return null; }
            }
            string[] names = p.KindInfo.DisconnectNames;
            if (names.Length > 0 && Open(p))
            {
                IntPtr win;
                if (ClickButton(p, names, 15, out win) && WaitState(p, false, 15))
                {
                    Mark(p, false);
                    if (win != IntPtr.Zero) PostMessage(win, 0x0010, IntPtr.Zero, IntPtr.Zero);
                    return null;
                }
            }
            if (!p.Connected) { Mark(p, false); return null; }
            return L.T("沒辦法自動中斷「", "Couldn't disconnect \"") + p.Name + L.T("」，請在它的視窗手動中斷（或在 VPN 設定填中斷指令）。", "\" automatically; disconnect it in its window (or set a disconnect command in VPN settings).");
        }

        /// <summary>一個 Linux 連線開始使用這個 VPN。</summary>
        public static void Acquire(VpnProfile p)
        {
            lock (users) { int n; users.TryGetValue(p.Name, out n); users[p.Name] = n + 1; }
        }

        /// <summary>
        /// 一個 Linux 連線結束。autoOff 時：沒有其他連線在用、而且是本程式連上的，10 秒後自動中斷
        /// （10 秒內又有人用就不中斷，避免重新連線時 VPN 斷斷續續）。
        /// </summary>
        public static void Release(VpnProfile p, bool autoOff, Action<string> report)
        {
            string name = p.Name;
            lock (users) { int n; users.TryGetValue(name, out n); users[name] = Math.Max(0, n - 1); }
            if (!autoOff) return;
            Thread t = new Thread(delegate ()
            {
                Thread.Sleep(10000);
                lock (users)
                {
                    int n; users.TryGetValue(name, out n);
                    if (n > 0 || !ours.Contains(name)) return;
                }
                VpnProfile cur = VpnStore.Find(name) ?? p;
                string err = Disconnect(cur);
                if (report != null) report(err == null ? L.T("已自動中斷 VPN（", "VPN disconnected automatically (") + name + ")" : err);
            });
            t.IsBackground = true; t.SetApartmentState(ApartmentState.STA); t.Start();
        }

        /// <summary>這個 VPN 是不是本程式連上的（自動中斷只會中斷這種）。</summary>
        public static bool IsOurs(VpnProfile p) { lock (users) return ours.Contains(p.Name); }

        static void Mark(VpnProfile p, bool on) { lock (users) { if (on) ours.Add(p.Name); else ours.Remove(p.Name); } }

        static bool WaitState(VpnProfile p, bool on, int seconds)
        {
            DateTime end = DateTime.UtcNow.AddSeconds(seconds);
            while (true)
            {
                if (p.Connected == on) return true;
                if (DateTime.UtcNow > end) return false;
                Thread.Sleep(500);
            }
        }

        static void EnsureAppRunning(VpnProfile p)
        {
            string app = p.Expand(p.App);
            if (app.Length == 0 || !File.Exists(app)) return;
            if (Process.GetProcessesByName(Path.GetFileNameWithoutExtension(app)).Length > 0) return;
            try { Process.Start(app); Thread.Sleep(2500); } catch { }
        }

        /// <summary>用 cmd 執行一行指令（不顯示視窗），回傳輸出。</summary>
        static string Run(string cmd, int timeoutMs, out int code)
        {
            code = -1;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", "/c \"" + cmd + "\"");
                psi.UseShellExecute = false; psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = psi.StandardErrorEncoding = Encoding.Default;
                using (Process pr = Process.Start(psi))
                {
                    StringBuilder sb = new StringBuilder();
                    pr.OutputDataReceived += delegate (object o, DataReceivedEventArgs e) { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                    pr.ErrorDataReceived += delegate (object o, DataReceivedEventArgs e) { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                    pr.BeginOutputReadLine(); pr.BeginErrorReadLine();
                    if (!pr.WaitForExit(timeoutMs)) { try { pr.Kill(); } catch { } }
                    else { pr.WaitForExit(); code = pr.ExitCode; }
                    lock (sb) return sb.ToString().Trim();
                }
            }
            catch (Exception ex) { return ex.Message; }
        }

        static string Last(string s, int n) { return s.Length <= n ? s : "…" + s.Substring(s.Length - n); }

        // ===== 用無障礙介面（MSAA）在 App 視窗裡找按鈕並按下 =====

        [DllImport("oleacc.dll")] static extern int AccessibleObjectFromWindow(IntPtr h, uint id, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object o);
        [DllImport("oleacc.dll")] static extern int AccessibleChildren(IAccessible p, int start, int count, [Out] object[] kids, out int got);
        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        const int ROLE_PUSHBUTTON = 43;

        /// <summary>這個 App 的所有可見視窗（依執行檔名稱比對）。</summary>
        static List<IntPtr> AppWindows(VpnProfile p)
        {
            List<IntPtr> r = new List<IntPtr>();
            string app = p.Expand(p.App);
            if (app.Length == 0) return r;
            HashSet<int> pids = new HashSet<int>();
            foreach (Process pr in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(app))) pids.Add(pr.Id);
            if (pids.Count == 0) return r;
            EnumWindows(delegate (IntPtr h, IntPtr l)
            {
                int pid; GetWindowThreadProcessId(h, out pid);
                if (pids.Contains(pid) && IsWindowVisible(h)) r.Add(h);
                return true;
            }, IntPtr.Zero);
            return r;
        }

        static bool ClickButton(VpnProfile p, string[] names, int seconds, out IntPtr win)
        {
            win = IntPtr.Zero;
            Guid iid = new Guid("618736e0-3c3d-11cf-810c-00aa00389b71");
            DateTime end = DateTime.UtcNow.AddSeconds(seconds);
            while (DateTime.UtcNow < end)
            {
                foreach (IntPtr h in AppWindows(p))
                {
                    object o;
                    // 第一次查詢會讓 Electron 類的 App 開啟無障礙樹，之後才找得到按鈕
                    if (AccessibleObjectFromWindow(h, 0xFFFFFFFC, ref iid, out o) != 0) continue;
                    IAccessible btn = FindButton(o as IAccessible, 0, names);
                    if (btn == null) continue;
                    try { btn.accDoDefaultAction(0); win = h; return true; } catch { }
                }
                Thread.Sleep(500);
            }
            return false;
        }

        static IAccessible FindButton(IAccessible a, int depth, string[] names)
        {
            if (a == null || depth > 30) return null;
            try
            {
                object role = a.get_accRole(0);
                string name = a.get_accName(0);
                if (role is int && (int)role == ROLE_PUSHBUTTON && name != null)
                    foreach (string n in names) if (name.Trim().Equals(n, StringComparison.OrdinalIgnoreCase)) return a;
            }
            catch { }
            int count = 0;
            try { count = a.accChildCount; } catch { }
            if (count <= 0) return null;
            object[] kids = new object[count]; int got;
            if (AccessibleChildren(a, 0, count, kids, out got) != 0) return null;
            for (int i = 0; i < got; i++)
            {
                IAccessible r = FindButton(kids[i] as IAccessible, depth + 1, names);
                if (r != null) return r;
            }
            return null;
        }
    }
}
