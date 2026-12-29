// 複製貼上自動同步：一邊複製（文字或圖片），另一邊就能直接貼上。控制端與被控端共用。
// 用一條自己的 STA 執行緒和看不見的視窗聽剪貼簿的變動；只有連線中、而且控制端開啟同步時才執行。
// 密碼管理程式會把密碼標成「不要記錄」，有這種標記的內容不送出去。
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace RemoteControl
{
    sealed class ClipSync
    {
        public const byte KindText = 1, KindPng = 2;
        const int MaxText = 4 * 1024 * 1024, MaxPng = 12 * 1024 * 1024;

        readonly Action<byte, byte[]> changed;      // 這台複製了東西：種類、內容（文字是 UTF-8）
        readonly bool sendCurrent;
        Listener win;
        readonly ManualResetEvent ready = new ManualResetEvent(false);
        uint appliedSeq;                            // 我們自己放進剪貼簿的那一次：不要再送回去
        volatile bool stopped;
        byte[] lastHash; int lastTick;              // Windows 常為同一次複製通知兩次：一樣的內容 1 秒內只送一次

        public ClipSync(Action<byte, byte[]> changed, bool sendCurrent)
        {
            this.changed = changed; this.sendCurrent = sendCurrent;
        }

        public void Start()
        {
            Thread t = new Thread(Run);
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
            ready.WaitOne(3000);
        }

        void Run()
        {
            try
            {
                win = new Listener(this);
                win.CreateHandle(new CreateParams { Parent = new IntPtr(-3) });    // HWND_MESSAGE：看不見的訊息視窗
                AddClipboardFormatListener(win.Handle);
                ready.Set();
                if (sendCurrent) OnChanged();
                Application.Run();
            }
            catch { }
            finally
            {
                ready.Set();
                try { if (win != null) { RemoveClipboardFormatListener(win.Handle); win.DestroyHandle(); } } catch { }
            }
        }

        public void Stop()
        {
            stopped = true;
            Listener w = win;
            try { if (w != null) PostMessage(w.Handle, WM_STOP, IntPtr.Zero, IntPtr.Zero); } catch { }
        }

        /// <summary>另一邊複製了東西：放進這台的剪貼簿。</summary>
        public void Apply(byte kind, byte[] data)
        {
            Listener w = win;
            if (stopped || w == null || data == null || data.Length == 0) return;
            lock (w.Queue) w.Queue.Enqueue(new System.Collections.Generic.KeyValuePair<byte, byte[]>(kind, data));
            PostMessage(w.Handle, WM_APPLY, IntPtr.Zero, IntPtr.Zero);
        }

        void ApplyNow(byte kind, byte[] data)
        {
            try
            {
                if (kind == KindText)
                {
                    string s = Encoding.UTF8.GetString(data);
                    if (s.Length > 0) Clipboard.SetDataObject(s, true, 10, 50);
                }
                else if (kind == KindPng)
                {
                    using (MemoryStream ms = new MemoryStream(data))
                    using (Bitmap b = new Bitmap(ms))
                    {
                        DataObject d = new DataObject();
                        d.SetData(DataFormats.Bitmap, true, b);
                        d.SetData("PNG", false, new MemoryStream(data));    // 保留透明，Office、瀏覽器會優先用這個
                        Clipboard.SetDataObject(d, true, 10, 50);
                    }
                }
            }
            catch { }
            appliedSeq = GetClipboardSequenceNumber();
        }

        void OnChanged()
        {
            if (stopped || GetClipboardSequenceNumber() == appliedSeq) return;
            byte kind = 0; byte[] data = null;
            // 別的程式可能正開著剪貼簿：稍等再試
            for (int i = 0; i < 5 && !stopped; i++)
            {
                try
                {
                    IDataObject o = Clipboard.GetDataObject();
                    if (o == null || IsPrivate(o)) return;
                    if (o.GetDataPresent(DataFormats.FileDrop)) return;         // 檔案用「檔案傳輸」
                    if (o.GetDataPresent(DataFormats.UnicodeText))
                    {
                        string s = o.GetData(DataFormats.UnicodeText) as string;
                        if (string.IsNullOrEmpty(s)) return;
                        data = Encoding.UTF8.GetBytes(s); kind = KindText;
                        if (data.Length > MaxText) return;
                    }
                    else if (o.GetDataPresent(DataFormats.Bitmap))
                    {
                        Stream png = o.GetDataPresent("PNG") ? o.GetData("PNG") as Stream : null;
                        if (png != null) using (MemoryStream ms = new MemoryStream()) { png.Position = 0; png.CopyTo(ms); data = ms.ToArray(); }
                        else
                            using (Image im = o.GetData(DataFormats.Bitmap) as Image)
                            {
                                if (im == null) return;
                                using (MemoryStream ms = new MemoryStream()) { im.Save(ms, ImageFormat.Png); data = ms.ToArray(); }
                            }
                        kind = KindPng;
                        if (data.Length > MaxPng) return;
                    }
                    break;
                }
                catch (ExternalException) { Thread.Sleep(60); }
                catch { return; }
            }
            if (kind == 0 || stopped) return;
            byte[] h;
            using (System.Security.Cryptography.SHA1 sha = System.Security.Cryptography.SHA1.Create()) h = sha.ComputeHash(data);
            bool same = lastHash != null && Proto.FixedEquals(h, 0, lastHash, h.Length) && unchecked(Environment.TickCount - lastTick) < 1000;
            lastHash = h; lastTick = Environment.TickCount;
            if (!same) try { changed(kind, data); } catch { }
        }

        static bool IsPrivate(IDataObject o)
        {
            if (o.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing") || o.GetDataPresent("Clipboard Viewer Ignore")) return true;
            foreach (string f in new string[] { "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" })
            {
                if (!o.GetDataPresent(f)) continue;
                MemoryStream ms = o.GetData(f) as MemoryStream;
                if (ms != null && ms.Length >= 4 && BitConverter.ToInt32(ms.ToArray(), 0) == 0) return true;
            }
            return false;
        }

        public static byte[] Message(byte kind, byte[] data)
        {
            byte[] m = new byte[data.Length + 2];
            m[0] = Proto.ClipSync; m[1] = kind;
            Buffer.BlockCopy(data, 0, m, 2, data.Length);
            return m;
        }

        public void ApplyMessage(byte[] m)
        {
            if (m.Length < 3) return;
            byte[] d = new byte[m.Length - 2];
            Buffer.BlockCopy(m, 2, d, 0, d.Length);
            Apply(m[1], d);
        }

        const int WM_CLIPBOARDUPDATE = 0x031D, WM_APPLY = 0x8001, WM_STOP = 0x8002;

        class Listener : NativeWindow
        {
            readonly ClipSync owner;
            public readonly System.Collections.Generic.Queue<System.Collections.Generic.KeyValuePair<byte, byte[]>> Queue =
                new System.Collections.Generic.Queue<System.Collections.Generic.KeyValuePair<byte, byte[]>>();
            public Listener(ClipSync o) { owner = o; }
            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_CLIPBOARDUPDATE) { owner.OnChanged(); return; }
                if (m.Msg == WM_STOP) { Application.ExitThread(); return; }
                if (m.Msg == WM_APPLY)
                {
                    System.Collections.Generic.KeyValuePair<byte, byte[]> k;
                    lock (Queue) { if (Queue.Count == 0) return; k = Queue.Dequeue(); }
                    owner.ApplyNow(k.Key, k.Value);
                    return;
                }
                base.WndProc(ref m);
            }
        }

        [DllImport("user32.dll", SetLastError = true)] static extern bool AddClipboardFormatListener(IntPtr h);
        [DllImport("user32.dll", SetLastError = true)] static extern bool RemoveClipboardFormatListener(IntPtr h);
        [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    }
}
