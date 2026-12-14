using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace RemoteControl
{
    /// <summary>
    /// 同步測試（被控端）：在主螢幕左上角每秒閃一次白色方塊，同時嗶一聲，共 12 次。
    /// 擷取到的畫面和錄到的聲音會回報各自真正出現的時間；嗶聲從送出到真的播出來比較慢，
    /// 所以前幾次會量出差多少，把之後的嗶聲提前，讓閃和嗶在這台電腦上是同時的。
    /// </summary>
    sealed class SyncTester
    {
        [DllImport("winmm.dll")] static extern bool PlaySound(IntPtr data, IntPtr mod, uint flags);
        [DllImport("winmm.dll")] static extern int timeBeginPeriod(int ms);
        [DllImport("winmm.dll")] static extern int timeEndPeriod(int ms);
        const uint SND_ASYNC = 1, SND_NODEFAULT = 2, SND_MEMORY = 4;

        sealed class Box : Form
        {
            protected override bool ShowWithoutActivation { get { return true; } }
            protected override CreateParams CreateParams
            {
                get { CreateParams p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x80 | 0x8; return p; }   // 不搶焦點、不出現在工作列、最上層
            }
        }

        public volatile bool Active;
        readonly object lk = new object();
        long flashTs = -1, beepTs = -1, lastBeep = -100000;
        bool wasLit;
        int pixel = -1;         // 方塊中心在擷取畫面裡的位置
        int lead = 60;          // 嗶聲比閃提前多少毫秒送出（會自動修正）
        static GCHandle wav;

        /// <summary>開始測試。center：方塊中心（螢幕座標）；index：這一點在擷取畫面陣列裡的位置。</summary>
        public bool Start(Rectangle screen, int index)
        {
            lock (lk)
            {
                if (Active) return false;
                Active = true;
                pixel = index; flashTs = beepTs = -1; wasLit = false;
            }
            if (!wav.IsAllocated) wav = GCHandle.Alloc(SyncProbe.BeepWav(100), GCHandleType.Pinned);
            Thread t = new Thread(delegate () { try { Run(screen); } catch (Exception ex) { Log.Write("同步測試失敗: " + ex.Message); } finally { Active = false; } });
            t.IsBackground = true;
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            return true;
        }

        void Run(Rectangle screen)
        {
            timeBeginPeriod(1);
            Box f = new Box();
            try
            {
                f.FormBorderStyle = FormBorderStyle.None;
                f.StartPosition = FormStartPosition.Manual;
                f.BackColor = Color.Black;
                f.Bounds = new Rectangle(screen.X, screen.Y, SyncProbe.Box, SyncProbe.Box);
                f.Show();
                f.Update();
                Stopwatch sw = Stopwatch.StartNew();
                string seen = "";
                for (int k = 0; k < SyncProbe.Flashes; k++)
                {
                    long flashAt = 800 + k * 1000, beepAt = flashAt - lead;
                    bool on = false, off = false, beeped = false;
                    while (sw.ElapsedMilliseconds < flashAt + 700)
                    {
                        long now = sw.ElapsedMilliseconds;
                        if (!beeped && now >= beepAt) { beeped = true; PlaySound(wav.AddrOfPinnedObject(), IntPtr.Zero, SND_ASYNC | SND_NODEFAULT | SND_MEMORY); }
                        if (!on && now >= flashAt) { on = true; f.BackColor = Color.White; f.Update(); }
                        if (!off && now >= flashAt + 150) { off = true; f.BackColor = Color.Black; f.Update(); }
                        Application.DoEvents();
                        Thread.Sleep(1);
                    }
                    lock (lk)
                    {
                        // 閃比嗶晚（正的）：嗶聲晚一點送；嗶比閃晚（負的）：嗶聲更早送
                        if (flashTs >= 0 && beepTs >= 0 && Math.Abs(flashTs - beepTs) < 600)
                        {
                            long d = flashTs - beepTs;
                            seen += (seen.Length > 0 ? ", " : "") + d;
                            lead = (int)Math.Max(-300, Math.Min(600, lead - d * 0.8));
                        }
                        else seen += (seen.Length > 0 ? ", " : "") + (flashTs < 0 ? "沒看到閃" : "沒聽到嗶");
                        flashTs = beepTs = -1;
                    }
                }
                Log.Write("同步測試：這台電腦上「閃」比「嗶」晚（ms）: " + seen + "；嗶聲提前 " + lead + " ms 送出");
            }
            finally
            {
                try { f.Close(); f.Dispose(); } catch { }
                timeEndPeriod(1);
            }
        }

        /// <summary>擷取到一張新畫面。ts：這張畫面出現在螢幕上的時間。</summary>
        public void NoteFrame(int[] px, long ts)
        {
            int i = pixel;
            if (i < 0 || i >= px.Length) return;
            bool lit = SyncProbe.Lit(px[i]);
            if (lit && !wasLit) lock (lk) flashTs = ts;
            wasLit = lit;
        }

        /// <summary>錄到一段聲音。ts：這一段開頭從喇叭出來的時間。</summary>
        public void NoteSound(byte[] pcm, int rate, long ts)
        {
            int on = SyncProbe.BeepOnset(pcm, rate);
            if (on < 0) return;
            if (ts - lastBeep > 400) lock (lk) beepTs = ts + on * 1000L / rate;
            lastBeep = ts;
        }
    }
}
