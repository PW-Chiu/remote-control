// 遠端攝影機（被控端這一側）：收控制端傳來的畫面（JPEG），轉成攝影機元件要的格式，寫進共用記憶體。
// 攝影機元件（RCCam.dll，原始碼在 src\Cam\RCCam.cs）包在 RCHost.exe 裡面，第一次用到時才解開並登記，
// 只登記在目前的使用者底下，不需要系統管理員權限，也不用安裝別的軟體。
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;
using Microsoft.Win32;

namespace RemoteControl
{
    sealed class CamFeed
    {
        // 這幾個值要跟 src\Cam\RCCam.cs 的 Shared 一致
        const string MapName = "Local\\RemoteControlCam";
        const int Magic = 0x4D414352, Header = 32, W = 1280, H = 720;
        public const string Clsid = "{B1E6F3A2-6C47-4D0E-9F21-5A8C3D7E4B90}";
        public const string CameraName = "RemoteControl Camera";
        const string VideoInputCategory = "{860BB310-5D01-11d0-BD3B-00A0C911CE86}";
        const int MaxJpeg = 4 * 1024 * 1024;

        // 共用記憶體整個程式只建一次：攝影機元件可能一直開著它
        static readonly object mapLock = new object();
        static MemoryMappedFile map;
        static MemoryMappedViewAccessor view;
        static int seq;

        readonly object slotLock = new object();
        byte[] slot;                // 最新的一張（還沒處理）；處理不過來時舊的直接丟掉
        volatile bool stop;
        Thread worker;
        readonly int[] px = new int[W * H];
        readonly byte[] yuy = new byte[W * H * 2];
        public int Frames, Dropped, Bad;

        /// <summary>登記攝影機元件並準備共用記憶體。成功回傳 null，失敗回傳原因。</summary>
        public static string Prepare()
        {
            try { Register(); }
            catch (Exception ex) { return L.T("無法登記攝影機元件：", "Could not register the camera component: ") + ex.Message; }
            try
            {
                lock (mapLock)
                {
                    if (map == null)
                    {
                        // RCHost 通常以系統管理員權限執行，瀏覽器不是：明確允許同一個使用者讀取
                        MemoryMappedFileSecurity sec = new MemoryMappedFileSecurity();
                        sec.AddAccessRule(new AccessRule<MemoryMappedFileRights>(WindowsIdentity.GetCurrent().User, MemoryMappedFileRights.FullControl, AccessControlType.Allow));
                        sec.AddAccessRule(new AccessRule<MemoryMappedFileRights>(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), MemoryMappedFileRights.FullControl, AccessControlType.Allow));
                        map = MemoryMappedFile.CreateOrOpen(MapName, Header + W * H * 2, MemoryMappedFileAccess.ReadWrite, MemoryMappedFileOptions.None, sec, HandleInheritability.None);
                        view = map.CreateViewAccessor(0, Header + W * H * 2, MemoryMappedFileAccess.ReadWrite);
                        seq = view.ReadInt32(4) & ~1;
                        view.Write(8, W); view.Write(12, H); view.Write(16, 0L); view.Write(0, Magic);
                    }
                }
            }
            catch (Exception ex) { return L.T("無法建立攝影機的共用記憶體：", "Could not create the camera shared memory: ") + ex.Message; }
            return null;
        }

        /// <summary>把包在程式裡的 RCCam.dll 解到 cam 資料夾（檔名帶內容的雜湊，更新時不會跟正在使用的舊檔衝突），再寫登錄檔。</summary>
        static void Register()
        {
            byte[] dll;
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("RCCam.dll"))
            using (MemoryStream ms = new MemoryStream()) { s.CopyTo(ms); dll = ms.ToArray(); }
            string hash;
            using (SHA1 sha = SHA1.Create()) hash = BitConverter.ToString(sha.ComputeHash(dll), 0, 4).Replace("-", "").ToLowerInvariant();
            string dir = Path.Combine(HostProgram.Dir, "cam");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "RCCam-" + hash + ".dll");
            if (!File.Exists(file) || new FileInfo(file).Length != dll.Length)
            {
                string tmp = file + ".tmp";
                File.WriteAllBytes(tmp, dll);
                if (File.Exists(file)) File.Delete(file);
                File.Move(tmp, file);
            }
            foreach (string old in Directory.GetFiles(dir, "RCCam-*.dll"))
                if (!string.Equals(old, file, StringComparison.OrdinalIgnoreCase)) try { File.Delete(old); } catch { }   // 還有程式在用的話下次再刪

            string asm = AssemblyName.GetAssemblyName(file).FullName;
            // 64 位元和 32 位元的程式看的登錄檔位置不同：兩邊都寫
            foreach (RegistryView rv in new RegistryView[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                using (RegistryKey root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, rv))
                {
                    using (RegistryKey k = root.CreateSubKey(@"Software\Classes\CLSID\" + Clsid))
                    {
                        k.SetValue("", CameraName);
                        using (RegistryKey s = k.CreateSubKey("InprocServer32"))
                        {
                            s.SetValue("", "mscoree.dll");
                            s.SetValue("ThreadingModel", "Both");
                            s.SetValue("Class", "RemoteControlCam.VCamFilter");
                            s.SetValue("Assembly", asm);
                            s.SetValue("RuntimeVersion", "v4.0.30319");
                            s.SetValue("CodeBase", new Uri(file).AbsoluteUri);
                        }
                    }
                    using (RegistryKey k = root.CreateSubKey(@"Software\Classes\CLSID\" + VideoInputCategory + @"\Instance\" + Clsid))
                    {
                        k.SetValue("FriendlyName", CameraName);
                        k.SetValue("CLSID", Clsid);
                    }
                }
            }
        }

        /// <summary>移除登記（解除安裝或測試用）。</summary>
        public static void Unregister()
        {
            foreach (RegistryView rv in new RegistryView[] { RegistryView.Registry64, RegistryView.Registry32 })
                using (RegistryKey root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, rv))
                {
                    root.DeleteSubKeyTree(@"Software\Classes\CLSID\" + Clsid, false);
                    root.DeleteSubKeyTree(@"Software\Classes\CLSID\" + VideoInputCategory + @"\Instance\" + Clsid, false);
                }
        }

        public void Start()
        {
            worker = new Thread(Work);
            worker.IsBackground = true;
            worker.Start();
        }

        /// <summary>收到一張畫面（msg[off..] 是 JPEG）。轉換在另一條執行緒做，不擋住滑鼠鍵盤。</summary>
        public void Push(byte[] msg, int off)
        {
            int len = msg.Length - off;
            if (len < 100 || len > MaxJpeg) { Bad++; return; }
            byte[] j = new byte[len];
            Buffer.BlockCopy(msg, off, j, 0, len);
            lock (slotLock)
            {
                if (slot != null) Dropped++;
                slot = j;
                Monitor.Pulse(slotLock);
            }
        }

        public void Stop()
        {
            stop = true;
            lock (slotLock) Monitor.Pulse(slotLock);
            Thread t = worker;
            if (t != null) t.Join(2000);
            lock (mapLock) if (view != null) try { view.Write(16, 0L); } catch { }      // 攝影機元件看到 0 就改送黑畫面
        }

        void Work()
        {
            Bitmap flat = null;         // JPEG 解開後的原尺寸畫面
            int[] sp = null;
            try
            {
                while (!stop)
                {
                    byte[] j;
                    lock (slotLock)
                    {
                        while (slot == null && !stop) Monitor.Wait(slotLock, 500);
                        j = slot; slot = null;
                    }
                    if (j == null) continue;
                    try
                    {
                        int sw, sh;
                        using (MemoryStream ms = new MemoryStream(j))
                        using (Image img = Image.FromStream(ms, false, true))
                        {
                            sw = img.Width; sh = img.Height;
                            if (sw < 16 || sh < 16 || sw > 4096 || sh > 4096) { Bad++; continue; }
                            if (flat == null || flat.Width != sw || flat.Height != sh)
                            {
                                if (flat != null) flat.Dispose();
                                flat = new Bitmap(sw, sh, PixelFormat.Format32bppPArgb);
                                sp = new int[sw * sh];
                            }
                            using (Graphics fg = Graphics.FromImage(flat)) { fg.CompositingMode = CompositingMode.SourceCopy; fg.DrawImageUnscaled(img, 0, 0); }
                        }
                        BitmapData d = flat.LockBits(new Rectangle(0, 0, sw, sh), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                        try { Marshal.Copy(d.Scan0, sp, 0, sw * sh); }
                        finally { flat.UnlockBits(d); }
                        if (sw == W && sh == H) ToYuy2(sp, yuy);
                        else { Fit(sp, sw, sh, px); ToYuy2(px, yuy); }
                        lock (mapLock)
                        {
                            view.Write(4, ++seq);                       // 奇數：正在寫
                            view.WriteArray(Header, yuy, 0, yuy.Length);
                            view.Write(16, DateTime.UtcNow.Ticks);
                            view.Write(4, ++seq);
                        }
                        Frames++;
                    }
                    catch (Exception) { Bad++; }
                }
            }
            finally { if (flat != null) flat.Dispose(); }
        }

        int[] fx0, fxf; int fitKey;

        /// <summary>維持比例把畫面放進 1280x720（多出來的地方留黑），相鄰的點平滑混合。
        /// 自己算是因為 Windows 內建的畫法放大一張要 80 毫秒，這樣大約 10 毫秒。</summary>
        void Fit(int[] src, int sw, int sh, int[] dst)
        {
            double sc = Math.Min((double)W / sw, (double)H / sh);
            int dw = Math.Min(W, Math.Max(2, (int)Math.Round(sw * sc))), dh = Math.Min(H, Math.Max(2, (int)Math.Round(sh * sc)));
            int ox = (W - dw) / 2, oy = (H - dh) / 2;
            int key = sw * 8192 + sh;
            if (fx0 == null || fitKey != key)
            {
                fx0 = new int[W]; fxf = new int[W]; fitKey = key;
                for (int x = 0; x < dw; x++)
                {
                    int v = (int)(((x + 0.5) * sw / dw - 0.5) * 256);
                    if (v < 0) v = 0;
                    int x0 = v >> 8;
                    if (x0 >= sw - 1) { x0 = sw - 2; v = (x0 << 8) + 256; }
                    fx0[x] = x0; fxf[x] = v & 255; if (v - (x0 << 8) == 256) fxf[x] = 256;
                }
                Array.Clear(dst, 0, dst.Length);        // 比例換了：把黑邊清乾淨
            }
            for (int y = 0; y < dh; y++)
            {
                int v = (int)(((y + 0.5) * sh / dh - 0.5) * 256);
                if (v < 0) v = 0;
                int y0 = v >> 8, f = v & 255;
                if (y0 >= sh - 1) { y0 = sh - 2; f = 256; }
                int r0 = y0 * sw, r1 = r0 + sw, o = (oy + y) * W + ox, g = 256 - f;
                for (int x = 0; x < dw; x++)
                {
                    int i = fx0[x], e = fxf[x], c = 256 - e;
                    int a = src[r0 + i], b = src[r0 + i + 1], p = src[r1 + i], q = src[r1 + i + 1];
                    // 紅藍一起算、綠單獨算（各占 8 位元，中間留空位不會互相溢位）
                    int trb = (((a & 0xFF00FF) * c + (b & 0xFF00FF) * e) >> 8) & 0xFF00FF, tg = (((a & 0xFF00) * c + (b & 0xFF00) * e) >> 8) & 0xFF00;
                    int brb = (((p & 0xFF00FF) * c + (q & 0xFF00FF) * e) >> 8) & 0xFF00FF, bg = (((p & 0xFF00) * c + (q & 0xFF00) * e) >> 8) & 0xFF00;
                    dst[o + x] = (((trb * g + brb * f) >> 8) & 0xFF00FF) | (((tg * g + bg * f) >> 8) & 0xFF00);
                }
            }
        }

        /// <summary>RGB → YUY2（BT.601，一般攝影機的範圍）。兩個點共用一組顏色。</summary>
        static void ToYuy2(int[] src, byte[] dst)
        {
            int o = 0;
            for (int i = 0; i < src.Length; i += 2)
            {
                int a = src[i], b = src[i + 1];
                int r0 = (a >> 16) & 255, g0 = (a >> 8) & 255, b0 = a & 255, r1 = (b >> 16) & 255, g1 = (b >> 8) & 255, b1 = b & 255;
                int r = (r0 + r1) >> 1, g = (g0 + g1) >> 1, bl = (b0 + b1) >> 1;
                dst[o] = (byte)(((66 * r0 + 129 * g0 + 25 * b0 + 128) >> 8) + 16);
                dst[o + 1] = (byte)(((-38 * r - 74 * g + 112 * bl + 128) >> 8) + 128);
                dst[o + 2] = (byte)(((66 * r1 + 129 * g1 + 25 * b1 + 128) >> 8) + 16);
                dst[o + 3] = (byte)(((112 * r - 94 * g - 18 * bl + 128) >> 8) + 128);
                o += 4;
            }
        }
    }
}
