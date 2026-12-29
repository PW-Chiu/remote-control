// 從遠端按「鎖定電腦」後，被控端的螢幕自動全黑；遠端照樣看得到、可以操作和解鎖。
// 有人在電腦前動滑鼠或按鍵盤就亮回來（看到的是鎖定畫面）。從遠端解鎖後，恢復成隱私模式原本的設定。
//
// 密碼畫面在另一個桌面，鍵盤滑鼠攔截（LocalInputHook）在那裡收不到動作，所以改看 Windows 記錄的
// 「最後一次輸入時間」，扣掉遠端自己送進來的輸入，剩下的就是有人在電腦前操作。
using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace RemoteControl
{
    static class LockBlack
    {
        static readonly object l = new object();
        static bool on, locked;
        static int baseline;                // 這個時間以前的輸入不算
        static int startTick;
        /// <summary>目前這個連線的隱私模式設定；解鎖後照這個恢復。</summary>
        public static volatile bool SessionPrivacy;

        // 分開寫成可替換的動作：測試時不會真的把螢幕變黑或鎖定
        internal static Func<string> ShowBlack = delegate { string e; return PrivacyOverlay.Show(Color.Black, out e) ? null : e; };
        internal static Action HideBlack = PrivacyOverlay.Hide;
        internal static Func<bool> IsBlack = delegate { return PrivacyOverlay.IsOn; };
        internal static Func<bool> InStandby = delegate { return PrivacyOverlay.ExitOnLocalInput; };
        internal static Func<int> LastInput = ReadLastInput;

        public static bool On { get { lock (l) return on; } }

        /// <summary>被控端啟動時呼叫一次（要在有訊息迴圈的執行緒）。</summary>
        public static void Init()
        {
            try { locked = IsLockedNow(); } catch { }
            SystemEvents.SessionSwitch += delegate (object s, SessionSwitchEventArgs e)
            {
                if (e.Reason == SessionSwitchReason.SessionLock) OnLocked();
                else if (e.Reason == SessionSwitchReason.SessionUnlock) OnUnlocked();
            };
            Thread t = new Thread(delegate ()
            {
                while (true)
                {
                    Thread.Sleep(300);
                    try { Poll(); } catch { }
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        /// <summary>遠端要求鎖定：先變黑再鎖，才不會閃一下。</summary>
        public static void Start()
        {
            string err = ShowBlack();
            if (err != null) { Log.Write("鎖定後黑屏無法使用: " + err); return; }
            lock (l) { on = true; startTick = Environment.TickCount; baseline = startTick + 1500; }
        }

        /// <summary>剛進入黑屏待命（會改解析度、關螢幕）：接下來 2 秒的動作不算。</summary>
        public static void Settle() { lock (l) baseline = Environment.TickCount + 2000; }

        /// <summary>不再由這裡保持黑屏（畫面要不要亮由呼叫的人決定）。</summary>
        public static void Cancel() { lock (l) on = false; }

        internal static void OnLocked() { lock (l) { locked = true; baseline = Environment.TickCount + 1500; } }

        internal static void OnUnlocked()
        {
            bool was;
            lock (l) { locked = false; was = on; on = false; }
            if (!IsBlack()) return;
            if (InStandby()) { HideBlack(); WakeNotifier.Woken(); Log.Write("電腦已解鎖，螢幕恢復"); }
            else if (was && !SessionPrivacy) { HideBlack(); Log.Write("電腦已解鎖，螢幕恢復"); }
        }

        internal static void Poll()
        {
            lock (l)
            {
                // 沒有真的鎖起來（例如公司原則不允許鎖定）：不要一直黑著
                if (on && !locked && unchecked(Environment.TickCount - startTick) > 10000) on = false;
                else if (!locked) return;
                else if (!IsLocal(LastInput(), Native.LastRemoteInput, baseline)) return;
            }
            bool standby = InStandby();
            if (!IsBlack() || (!standby && SessionPrivacy)) return;     // 連線中而且開著隱私模式：照隱私模式，不亮
            Cancel();
            HideBlack();
            if (standby) WakeNotifier.Woken();
            Log.Write("鎖定中有人在電腦前操作（或沒有鎖定成功），螢幕恢復");
        }

        /// <summary>最後一次輸入是不是電腦前的人（時間都是 TickCount，會繞回，所以用相減比較）。</summary>
        internal static bool IsLocal(int last, int remote, int since)
        {
            return unchecked(last - since) > 0 && (remote == 0 || unchecked(last - remote) > 700);
        }

        static bool IsLockedNow()
        {
            int me; using (Process p = Process.GetCurrentProcess()) me = p.SessionId;
            foreach (Process p in Process.GetProcessesByName("LogonUI")) using (p) if (p.SessionId == me) return true;
            return false;
        }

        static int ReadLastInput()
        {
            LASTINPUTINFO i = new LASTINPUTINFO(); i.cbSize = 8;
            return GetLastInputInfo(ref i) ? unchecked((int)i.dwTime) : unchecked(Environment.TickCount - 3600000);
        }

        [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public uint cbSize, dwTime; }
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO i);
    }
}
