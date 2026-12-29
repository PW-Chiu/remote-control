// 隱私模式：在被控端螢幕蓋一層全黑視窗。
// 這個視窗用 WDA_EXCLUDEFROMCAPTURE 排除在截圖之外，所以控制端仍看得到桌面；
// 並設為滑鼠穿透，遠端點選會落到底下的程式。
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace RemoteControl
{
    static class PrivacyOverlay
    {
        static readonly object l = new object();
        static OverlayForm form;
        static Thread thread;

        public static bool IsOn { get { lock (l) return form != null; } }

        /// <summary>true = 黑屏待命：有人在這台電腦前按鍵盤或動滑鼠就解除。連線中（隱私模式）為 false。</summary>
        static volatile bool exitOnLocal;
        public static bool ExitOnLocalInput
        {
            get { return exitOnLocal; }
            set
            {
                exitOnLocal = value;
                // 只有黑屏待命時才攔截本機輸入；連線中（隱私模式）不攔截，減少對滑鼠的影響
                OverlayForm f;
                lock (l) f = form;
                if (f == null) return;
                try { f.BeginInvoke((MethodInvoker)delegate { if (value) LocalInputHook.Install(); else LocalInputHook.Uninstall(); }); }
                catch { }
            }
        }

        /// <summary>進入黑屏待命（保持可連線，不會觸發待機）。</summary>
        public static void EnterStandbyBlack() { EnterStandbyBlack(true); }

        public static void EnterStandbyBlack(bool notify)
        {
            string err;
            if (Show(Color.Black, out err))
            {
                ExitOnLocalInput = true;
                // 不是「新式待機」的電腦：關螢幕不會待機斷線，可以真的關掉背光
                if (!Native.IsModernStandby()) Native.MonitorOff();
                if (notify) WakeNotifier.Arm();     // 有人喚醒就用 Telegram 通知（只通知一次）
            }
            else Log.Write("黑屏待命失敗: " + err);
        }

        /// <summary>顯示遮罩。失敗時回傳 false 與原因。</summary>
        public static bool Show(Color color, out string error)
        {
            lock (l)
            {
                error = null;
                if (form != null) return true;
                ManualResetEvent ready = new ManualResetEvent(false);
                OverlayForm created = null;
                string err = null;
                Thread t = new Thread(delegate ()
                {
                    OverlayForm f = new OverlayForm(color);
                    IntPtr h = f.Handle; // 建立視窗 handle
                    // WDA_EXCLUDEFROMCAPTURE = 0x11（Windows 10 2004 以上）
                    if (!Native.SetWindowDisplayAffinity(h, 0x11))
                    {
                        err = L.T("對方 Windows 版本太舊（需要 Windows 10 2004 以上），無法使用隱私模式", "The remote Windows version is too old for privacy mode (needs Windows 10 2004 or later)");
                        f.Dispose();
                        ready.Set();
                        return;
                    }
                    created = f;
                    f.Shown += delegate { ready.Set(); };
                    try { Application.Run(f); }
                    finally { LocalInputHook.Uninstall(); }
                });
                t.SetApartmentState(ApartmentState.STA);
                t.IsBackground = true;
                t.Start();
                if (!ready.WaitOne(5000)) err = L.T("遮罩視窗啟動逾時", "Privacy overlay timed out");
                if (err != null || created == null)
                {
                    error = err ?? L.T("無法建立遮罩", "Cannot create privacy overlay");
                    return false;
                }
                form = created; thread = t;
                // 黑幕上隱藏游標（控制端畫面裡仍會用原圖畫出游標）
                Native.HideCursors();
                Gamma.Black();      // 連開始選單等系統視窗也一起變黑
                Brightness.Dim();
                return true;
            }
        }

        public static void Hide()
        {
            lock (l)
            {
                ExitOnLocalInput = false;
                Native.RestoreCursors();
                Gamma.Restore();
                Brightness.Restore();
                if (form == null) return;
                OverlayForm f = form;
                form = null;
                try { f.BeginInvoke((MethodInvoker)delegate { f.Close(); }); } catch { }
                if (thread != null) thread.Join(3000);
                thread = null;
            }
        }
    }

    class OverlayForm : Form
    {
        readonly System.Windows.Forms.Timer keepTop = new System.Windows.Forms.Timer();

        public OverlayForm(Color color)
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = color;
            TopMost = true;
            Bounds = SystemInformation.VirtualScreen;
            keepTop.Interval = 1000;
            keepTop.Tick += delegate
            {
                Rectangle vs = SystemInformation.VirtualScreen;
                if (Bounds != vs) Bounds = vs;
                // 定期把自己拉回最上層
                Native.SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0040);
                Gamma.Reapply();
            };
            HandleCreated += delegate { Native.SetLayeredWindowAttributes(Handle, 0, 255, 0x2); };
            Shown += delegate { keepTop.Start(); };
            FormClosed += delegate { keepTop.Stop(); };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                // LAYERED | TRANSPARENT(滑鼠穿透) | TOOLWINDOW(不出現在 Alt+Tab) | NOACTIVATE | TOPMOST
                cp.ExStyle |= 0x80000 | 0x20 | 0x80 | 0x8000000 | 0x8;
                return cp;
            }
        }
    }

    static partial class Native
    {
        [DllImport("user32.dll")]
        public static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
        [DllImport("user32.dll")]
        public static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);
        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")]
        static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")]
        static extern IntPtr CreateCursor(IntPtr inst, int x, int y, int w, int h, byte[] andMask, byte[] xorMask);
        [DllImport("user32.dll")]
        static extern bool SetSystemCursor(IntPtr cursor, uint id);
        [DllImport("user32.dll")]
        static extern bool SystemParametersInfo(uint action, uint param, IntPtr pv, uint winIni);

        [DllImport("user32.dll")]
        static extern IntPtr LoadCursor(IntPtr inst, IntPtr id);
        [DllImport("user32.dll")]
        static extern IntPtr CopyIcon(IntPtr h);
        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr h);

        static readonly uint[] CursorIds = { 32512, 32513, 32514, 32515, 32516, 32642, 32643, 32644, 32645, 32646, 32648, 32649, 32650, 32651 };
        static readonly object cursorLock = new object();
        static bool cursorsHidden;
        // 系統游標 handle → 隱藏前的原始圖案副本。螢幕上看不到游標，但畫進傳給控制端的畫面時用原圖。
        static readonly System.Collections.Generic.Dictionary<IntPtr, IntPtr> originalCursors =
            new System.Collections.Generic.Dictionary<IntPtr, IntPtr>();

        /// <summary>把滑鼠游標換成透明的（游標會畫在所有視窗之上，不隱藏的話黑幕上會看到游標在動）。</summary>
        public static void HideCursors()
        {
            lock (cursorLock)
            {
                if (cursorsHidden) return;
                byte[] and = new byte[32 * 32 / 8], xor = new byte[32 * 32 / 8];
                for (int i = 0; i < and.Length; i++) and[i] = 0xFF;
                foreach (uint id in CursorIds)
                {
                    IntPtr sys = LoadCursor(IntPtr.Zero, new IntPtr(id));
                    if (sys != IntPtr.Zero && !originalCursors.ContainsKey(sys))
                    {
                        IntPtr copy = CopyIcon(sys);
                        if (copy != IntPtr.Zero) originalCursors[sys] = copy;
                    }
                    IntPtr c = CreateCursor(IntPtr.Zero, 0, 0, 32, 32, and, xor);
                    if (c != IntPtr.Zero) SetSystemCursor(c, id);
                }
                cursorsHidden = true;
            }
        }

        /// <summary>游標隱藏中時，回傳該系統游標原本的圖案（給截圖用）；否則回傳原 handle。</summary>
        public static IntPtr VisibleCursor(IntPtr h)
        {
            lock (cursorLock)
            {
                IntPtr orig;
                if (cursorsHidden && originalCursors.TryGetValue(h, out orig)) return orig;
                return h;
            }
        }

        public static void RestoreCursorsForce()
        {
            lock (cursorLock)
            {
                SystemParametersInfo(0x57, 0, IntPtr.Zero, 0);
                cursorsHidden = false;
            }
        }

        public static void RestoreCursors()
        {
            lock (cursorLock)
            {
                if (!cursorsHidden) return;
                SystemParametersInfo(0x57, 0, IntPtr.Zero, 0); // SPI_SETCURSORS：還原使用者的游標設定
                cursorsHidden = false;
            }
        }

        [DllImport("kernel32.dll")]
        static extern uint SetThreadExecutionState(uint flags);

        [DllImport("powrprof.dll")]
        static extern uint CallNtPowerInformation(int level, IntPtr input, uint inLen, IntPtr output, uint outLen);

        /// <summary>這台電腦是不是「新式待機」（S0 低電源閒置）。這種電腦螢幕一關就會待機、網路斷線。</summary>
        public static bool IsModernStandby()
        {
            IntPtr buf = Marshal.AllocHGlobal(256);
            try
            {
                for (int i = 0; i < 256; i++) Marshal.WriteByte(buf, i, 0);
                // SystemPowerCapabilities = 4；SYSTEM_POWER_CAPABILITIES.AoAc 在 offset 21
                if (CallNtPowerInformation(4, IntPtr.Zero, 0, buf, 76) != 0) return false;
                return Marshal.ReadByte(buf, 21) != 0;
            }
            catch { return false; }
            finally { Marshal.FreeHGlobal(buf); }
        }

        /// <summary>關閉螢幕背光（SC_MONITORPOWER）。只能用在非新式待機的電腦，否則會待機斷線。</summary>
        public static void MonitorOff()
        {
            PostMessage(new IntPtr(0xFFFF), 0x0112, new IntPtr(0xF170), new IntPtr(2)); // HWND_BROADCAST, WM_SYSCOMMAND, SC_MONITORPOWER, 關
        }

        /// <summary>告訴 Windows 不要睡眠（保持可連線）。螢幕何時關閉照 Windows 自己的設定；
        /// 只有「新式待機」的電腦才強制螢幕不關，因為那種電腦螢幕一關就會待機斷線。
        /// 只在呼叫的執行緒存活期間有效，所以要在主執行緒呼叫。</summary>
        public static void KeepAwake()
        {
            uint flags = 0x80000000u | 0x1u;               // CONTINUOUS | SYSTEM_REQUIRED
            if (IsModernStandby()) flags |= 0x2u;           // DISPLAY_REQUIRED
            SetThreadExecutionState(flags);
        }
    }
}
