// 黑屏待命的輔助功能：調整內建螢幕亮度、偵測「真的有人在這台電腦前操作」。
using System;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;

namespace RemoteControl
{
    /// <summary>筆電內建螢幕亮度（WMI）。外接螢幕通常不支援，會自動略過。</summary>
    static class Brightness
    {
        static readonly object l = new object();
        static int saved = -1;
        static string SaveFile { get { return Path.Combine(HostProgram.Dir, "brightness.txt"); } }

        static int Get()
        {
            using (ManagementObjectSearcher s = new ManagementObjectSearcher("root\\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness"))
                foreach (ManagementObject o in s.Get())
                    return Convert.ToInt32(o["CurrentBrightness"]);
            return -1;
        }

        static void Set(int value)
        {
            using (ManagementObjectSearcher s = new ManagementObjectSearcher("root\\WMI", "SELECT * FROM WmiMonitorBrightnessMethods"))
                foreach (ManagementObject o in s.Get())
                    o.InvokeMethod("WmiSetBrightness", new object[] { 1u, (byte)value });
        }

        public static void Dim()
        {
            lock (l)
            {
                if (saved >= 0) return;
                try
                {
                    int cur = Get();
                    if (cur < 0) return;
                    saved = cur;
                    File.WriteAllText(SaveFile, cur.ToString()); // 萬一程式異常結束，下次啟動可還原
                    Set(0);
                }
                catch { saved = -1; }
            }
        }

        public static void Restore()
        {
            lock (l)
            {
                if (saved < 0) return;
                try { Set(saved); } catch { }
                saved = -1;
                try { File.Delete(SaveFile); } catch { }
            }
        }

        /// <summary>啟動時呼叫：上次若在黑屏中異常結束，把亮度還原。</summary>
        public static void RestoreAfterCrash()
        {
            try
            {
                if (!File.Exists(SaveFile)) return;
                int v;
                if (int.TryParse(File.ReadAllText(SaveFile).Trim(), out v) && v > 0) Set(v);
                File.Delete(SaveFile);
            }
            catch { }
        }
    }

    /// <summary>
    /// 用顯示卡的 gamma 表把「實體螢幕輸出」變全黑。這發生在截圖之後，所以控制端畫面不受影響；
    /// 而且連開始選單、通知等蓋在最上層的系統視窗也一起變黑（一般視窗遮不住它們）。
    /// 全黑需要登錄檔 GdiIcmGammaRange=256（install-host 會設定），否則只能調到 Windows 允許的最暗。
    /// </summary>
    static class Gamma
    {
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr CreateDC(string driver, string device, string output, IntPtr init);
        [DllImport("gdi32.dll")]
        static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")]
        static extern bool GetDeviceGammaRamp(IntPtr dc, ushort[] ramp);
        [DllImport("gdi32.dll")]
        static extern bool SetDeviceGammaRamp(IntPtr dc, ushort[] ramp);

        static readonly object l = new object();
        static readonly System.Collections.Generic.Dictionary<string, ushort[]> saved =
            new System.Collections.Generic.Dictionary<string, ushort[]>();
        static bool on;
        static string FlagFile { get { return Path.Combine(HostProgram.Dir, "gamma-black.txt"); } }

        static ushort[] Identity()
        {
            ushort[] r = new ushort[768];
            for (int i = 0; i < 768; i++) r[i] = (ushort)((i % 256) * 257);
            return r;
        }

        static ushort[] Darkest(bool full)
        {
            ushort[] r = new ushort[768];
            if (!full)   // Windows 預設允許的範圍內最暗
                for (int i = 0; i < 768; i++) r[i] = (ushort)Math.Max(0, (i % 256) * 256 - 32768);
            return r;
        }

        static bool Apply(string device, ushort[] ramp)
        {
            IntPtr dc = CreateDC(device, null, null, IntPtr.Zero);
            if (dc == IntPtr.Zero) return false;
            try { return SetDeviceGammaRamp(dc, ramp); }
            finally { DeleteDC(dc); }
        }

        static void BlackAll()
        {
            foreach (System.Windows.Forms.Screen s in System.Windows.Forms.Screen.AllScreens)
            {
                if (!saved.ContainsKey(s.DeviceName))
                {
                    IntPtr dc = CreateDC(s.DeviceName, null, null, IntPtr.Zero);
                    if (dc == IntPtr.Zero) continue;
                    ushort[] cur = new ushort[768];
                    bool got = GetDeviceGammaRamp(dc, cur);
                    DeleteDC(dc);
                    saved[s.DeviceName] = got ? cur : Identity();
                }
                if (!Apply(s.DeviceName, Darkest(true))) Apply(s.DeviceName, Darkest(false));
            }
        }

        public static void Black()
        {
            lock (l)
            {
                try
                {
                    if (!on) File.WriteAllText(FlagFile, "1");   // 萬一程式異常結束，下次啟動可還原
                    on = true;
                    BlackAll();
                }
                catch { }
            }
        }

        /// <summary>定期重設（螢幕設定變更、解除鎖定等可能讓 Windows 把 gamma 還原）。</summary>
        public static void Reapply()
        {
            lock (l) { if (on) try { BlackAll(); } catch { } }
        }

        static ushort[] Read(string device)
        {
            IntPtr dc = CreateDC(device, null, null, IntPtr.Zero);
            if (dc == IntPtr.Zero) return null;
            try { ushort[] r = new ushort[768]; return GetDeviceGammaRamp(dc, r) ? r : null; }
            finally { DeleteDC(dc); }
        }

        /// <summary>紅、綠的最高值都很低 = 螢幕被調成（幾乎）全黑。夜燈只降藍色，不會被誤判。</summary>
        static bool IsDark(ushort[] r) { return r != null && r[255] < 40000 && r[511] < 40000; }

        /// <summary>還原一個螢幕並讀回確認。螢幕剛從關閉狀態醒來時 Windows 會拒絕設定，要重試。</summary>
        static bool RestoreOne(string device, ushort[] want)
        {
            if (want == null || IsDark(want)) want = Identity();      // 存下的「原本」若已經是黑的，改用正常值
            Apply(device, want);
            ushort[] now = Read(device);
            if (now != null && !IsDark(now)) return true;
            Apply(device, Identity());
            now = Read(device);
            return now != null && !IsDark(now);
        }

        static int retryGen;

        public static void Restore()
        {
            lock (l)
            {
                if (!on) return;
                on = false;
                System.Collections.Generic.Dictionary<string, ushort[]> left = new System.Collections.Generic.Dictionary<string, ushort[]>();
                foreach (System.Collections.Generic.KeyValuePair<string, ushort[]> kv in saved)
                    try { if (!RestoreOne(kv.Key, kv.Value)) left[kv.Key] = kv.Value; } catch { left[kv.Key] = kv.Value; }
                saved.Clear();
                if (left.Count == 0) { try { File.Delete(FlagFile); } catch { } return; }
                // 還原失敗（多半是螢幕還沒亮）：背景持續重試，成功前保留旗標檔
                int gen = ++retryGen;
                Thread t = new Thread(delegate ()
                {
                    for (int i = 0; i < 100 && left.Count > 0; i++)
                    {
                        Thread.Sleep(300);
                        lock (l)
                        {
                            if (on || gen != retryGen) return;       // 又進入黑屏了，不要還原
                            foreach (string dev in new System.Collections.Generic.List<string>(left.Keys))
                                try { if (RestoreOne(dev, left[dev])) left.Remove(dev); } catch { }
                            if (left.Count == 0) { try { File.Delete(FlagFile); } catch { } }
                        }
                    }
                    if (left.Count > 0) Log.Write("螢幕顏色還原失敗，稍後會再自動檢查");
                    else Log.Write("螢幕顏色已還原（重試後成功）");
                });
                t.IsBackground = true;
                t.Start();
            }
        }

        /// <summary>
        /// 保險：不在黑屏/隱私模式時，每 15 秒檢查螢幕有沒有還卡在全黑，有就自動還原。
        /// </summary>
        public static void StartWatchdog()
        {
            Thread t = new Thread(delegate ()
            {
                while (true)
                {
                    Thread.Sleep(15000);
                    FixIfDark();
                }
            });
            t.IsBackground = true;
            t.Priority = ThreadPriority.BelowNormal;
            t.Start();
        }

        /// <summary>不在黑屏時，螢幕若還是全黑就還原成正常顏色。</summary>
        public static void FixIfDark()
        {
            try
            {
                lock (l)
                {
                    if (on) return;
                    foreach (System.Windows.Forms.Screen s in System.Windows.Forms.Screen.AllScreens)
                    {
                        if (!IsDark(Read(s.DeviceName))) continue;
                        bool ok = RestoreOne(s.DeviceName, Identity());
                        Log.Write("偵測到螢幕仍是全黑（" + s.DeviceName + "），" + (ok ? "已自動還原" : "還原失敗，稍後再試"));
                        if (ok) try { File.Delete(FlagFile); } catch { }
                    }
                }
            }
            catch { }
        }

        /// <summary>啟動時呼叫：上次若在黑屏中異常結束，把螢幕顏色還原。</summary>
        public static void RestoreAfterCrash()
        {
            try
            {
                if (!File.Exists(FlagFile)) return;
                foreach (System.Windows.Forms.Screen s in System.Windows.Forms.Screen.AllScreens)
                    RestoreOne(s.DeviceName, Identity());
                File.Delete(FlagFile);
            }
            catch { }
        }
    }

    /// <summary>
    /// 低階鍵盤/滑鼠攔截（只觀察不攔截）。遠端送來的輸入帶有 INJECTED 旗標會被忽略，
    /// 只有真的在這台電腦前按鍵或動滑鼠，才會解除黑屏待命。
    /// 必須在有訊息迴圈的執行緒（遮罩視窗的執行緒）安裝。
    /// </summary>
    static class LocalInputHook
    {
        delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
        [DllImport("user32.dll")]
        static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
        [DllImport("user32.dll")]
        static extern bool UnhookWindowsHookEx(IntPtr h);
        [DllImport("user32.dll")]
        static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll")]
        static extern IntPtr GetModuleHandle(string name);

        static HookProc kbProc, msProc;   // 保持參考，避免被 GC 回收
        static IntPtr kbHook, msHook;
        static int exiting;

        public static void Install()
        {
            exiting = 0;
            if (kbHook != IntPtr.Zero) return;
            kbProc = OnKeyboard;
            msProc = OnMouse;
            IntPtr mod = GetModuleHandle(null);
            kbHook = SetWindowsHookEx(13, kbProc, mod, 0); // WH_KEYBOARD_LL
            msHook = SetWindowsHookEx(14, msProc, mod, 0); // WH_MOUSE_LL
        }

        public static void Uninstall()
        {
            if (kbHook != IntPtr.Zero) UnhookWindowsHookEx(kbHook);
            if (msHook != IntPtr.Zero) UnhookWindowsHookEx(msHook);
            kbHook = msHook = IntPtr.Zero;
        }

        static IntPtr OnKeyboard(int code, IntPtr w, IntPtr l)
        {
            // KBDLLHOOKSTRUCT.flags 在 offset 8；LLKHF_INJECTED = 0x10
            if (code >= 0 && (Marshal.ReadInt32(l, 8) & 0x10) == 0) LocalActivity();
            return CallNextHookEx(kbHook, code, w, l);
        }

        static IntPtr OnMouse(int code, IntPtr w, IntPtr l)
        {
            // MSLLHOOKSTRUCT.flags 在 offset 12；LLMHF_INJECTED = 0x1
            if (code >= 0 && (Marshal.ReadInt32(l, 12) & 0x1) == 0) LocalActivity();
            return CallNextHookEx(msHook, code, w, l);
        }

        static void LocalActivity()
        {
            if (!PrivacyOverlay.ExitOnLocalInput) return;
            if (Interlocked.Exchange(ref exiting, 1) == 1) return;
            WakeNotifier.Woken();
            // 不能在遮罩執行緒上直接 Hide（會等待自己結束），交給背景執行緒
            ThreadPool.QueueUserWorkItem(delegate { PrivacyOverlay.Hide(); });
        }
    }
}
