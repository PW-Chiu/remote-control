using System;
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
    /// FortiClient VPN（免費版）半自動整合：
    /// 偵測 VPN 是否已連線（看 Fortinet 虛擬網卡）、幫使用者打開 FortiClient、
    /// 以及自動按 FortiClient 視窗上的「中斷連接」按鈕。連線仍由使用者自己在 FortiClient 按。
    /// </summary>
    static class FortiVpn
    {
        static string ExePath
        {
            get
            {
                foreach (string pf in new string[] { Environment.GetEnvironmentVariable("ProgramW6432"), Environment.GetEnvironmentVariable("ProgramFiles"), Environment.GetEnvironmentVariable("ProgramFiles(x86)") })
                {
                    if (string.IsNullOrEmpty(pf)) continue;
                    string p = Path.Combine(pf, @"Fortinet\FortiClient\FortiClient.exe");
                    if (File.Exists(p)) return p;
                }
                return null;
            }
        }

        public static bool Installed { get { return ExePath != null; } }

        /// <summary>任何一張 Fortinet 虛擬網卡是「已連線」就算 VPN 已連上。</summary>
        public static bool Connected
        {
            get
            {
                try
                {
                    foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                        if (ni.Description.IndexOf("Fortinet", StringComparison.OrdinalIgnoreCase) >= 0 && ni.OperationalStatus == OperationalStatus.Up)
                            return true;
                }
                catch { }
                return false;
            }
        }

        /// <summary>打開（或叫出）FortiClient 視窗，讓使用者按「連線」。</summary>
        public static bool Open()
        {
            string exe = ExePath;
            if (exe == null) return false;
            try { Process.Start(exe); return true; } catch { return false; }
        }

        // ===== 中斷連線：用無障礙介面（MSAA）找到「中斷連接」按鈕並按下 =====

        [DllImport("oleacc.dll")] static extern int AccessibleObjectFromWindow(IntPtr h, uint id, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object o);
        [DllImport("oleacc.dll")] static extern int AccessibleChildren(IAccessible p, int start, int count, [Out] object[] kids, out int got);
        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        const int ROLE_PUSHBUTTON = 43;
        static readonly string[] DisconnectNames = { "中斷連接", "中断连接", "中斷連線", "断开连接", "Disconnect" };

        static IntPtr FindWindow()
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows(delegate (IntPtr h, IntPtr l)
            {
                StringBuilder c = new StringBuilder(64), t = new StringBuilder(256);
                GetClassName(h, c, 64); GetWindowText(h, t, 256);
                if (c.ToString() == "Chrome_WidgetWin_1" && t.ToString().StartsWith("FortiClient", StringComparison.OrdinalIgnoreCase) && IsWindowVisible(h))
                { found = h; return false; }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        static IAccessible FindButton(IAccessible a, int depth)
        {
            if (a == null || depth > 30) return null;
            try
            {
                object role = a.get_accRole(0);
                string name = a.get_accName(0);
                if (role is int && (int)role == ROLE_PUSHBUTTON && name != null)
                    foreach (string n in DisconnectNames) if (name.Trim() == n) return a;
            }
            catch { }
            int count = 0;
            try { count = a.accChildCount; } catch { }
            if (count <= 0) return null;
            object[] kids = new object[count]; int got;
            if (AccessibleChildren(a, 0, count, kids, out got) != 0) return null;
            for (int i = 0; i < got; i++)
            {
                IAccessible r = FindButton(kids[i] as IAccessible, depth + 1);
                if (r != null) return r;
            }
            return null;
        }

        /// <summary>中斷 VPN。成功回傳 null，失敗回傳給使用者看的訊息。會花幾秒，請在背景執行緒呼叫。</summary>
        public static string Disconnect()
        {
            if (!Connected) return null;
            if (!Open()) return L.T("找不到 FortiClient", "FortiClient not found");
            Guid iid = new Guid("618736e0-3c3d-11cf-810c-00aa00389b71");
            DateTime end = DateTime.UtcNow.AddSeconds(15);
            IntPtr win = IntPtr.Zero;
            bool clicked = false;
            while (DateTime.UtcNow < end)
            {
                if (win == IntPtr.Zero) win = FindWindow();
                if (win != IntPtr.Zero && !clicked)
                {
                    object o;
                    // 第一次查詢會讓 FortiClient（Electron）開啟無障礙樹，之後才找得到按鈕
                    if (AccessibleObjectFromWindow(win, 0xFFFFFFFC, ref iid, out o) == 0)
                    {
                        IAccessible btn = FindButton(o as IAccessible, 0);
                        if (btn != null) { try { btn.accDoDefaultAction(0); clicked = true; } catch { } }
                    }
                }
                if (clicked && !Connected)
                {
                    PostMessage(win, 0x0010, IntPtr.Zero, IntPtr.Zero);   // WM_CLOSE：FortiClient 縮回系統匣
                    return null;
                }
                Thread.Sleep(500);
            }
            if (!Connected) return null;
            return clicked ? L.T("已按下中斷，但 VPN 還沒斷開，請在 FortiClient 確認", "Disconnect was pressed but the VPN is still up; please check FortiClient")
                           : L.T("找不到 FortiClient 的「中斷連接」按鈕，請在 FortiClient 視窗手動按", "Could not find FortiClient's Disconnect button; please press it in FortiClient");
        }
    }
}
