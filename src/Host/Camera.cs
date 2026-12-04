// 用 Windows 內建的 Media Foundation 從相機拍一張照片（不用外部函式庫，直接呼叫 COM 的函式表）。
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace RemoteControl
{
    static class Camera
    {
        static IntPtr Fn(IntPtr obj, int index) { return Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), index * IntPtr.Size); }
        static T Call<T>(IntPtr obj, int index) where T : class { return (T)(object)Marshal.GetDelegateForFunctionPointer(Fn(obj, index), typeof(T)); }
        static void Release(ref IntPtr p) { if (p != IntPtr.Zero) { Marshal.Release(p); p = IntPtr.Zero; } }

        // IMFAttributes
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetUINT32Fn(IntPtr self, ref Guid key, out uint v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetUINT64Fn(IntPtr self, ref Guid key, out ulong v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetAllocStrFn(IntPtr self, ref Guid key, out IntPtr s, out uint len);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int SetUINT32Fn(IntPtr self, ref Guid key, uint v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int SetGUIDFn(IntPtr self, ref Guid key, ref Guid v);
        // IMFActivate
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ActivateFn(IntPtr self, ref Guid riid, out IntPtr obj);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int NoArgFn(IntPtr self);
        // IMFSourceReader
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int SetMediaTypeFn(IntPtr self, uint stream, IntPtr reserved, IntPtr mt);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetMediaTypeFn(IntPtr self, uint stream, out IntPtr mt);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ReadSampleFn(IntPtr self, uint stream, uint flags, out uint actual, out uint streamFlags, out long ts, out IntPtr sample);
        // IMFSample / IMFMediaBuffer
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ToBufferFn(IntPtr self, out IntPtr buf);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int LockFn(IntPtr self, out IntPtr p, out uint max, out uint cur);

        [DllImport("mfplat.dll")] static extern int MFStartup(uint version, uint flags);
        [DllImport("mfplat.dll")] static extern int MFShutdown();
        [DllImport("mfplat.dll")] static extern int MFCreateAttributes(out IntPtr attr, uint size);
        [DllImport("mfplat.dll")] static extern int MFCreateMediaType(out IntPtr mt);
        [DllImport("mf.dll")] static extern int MFEnumDeviceSources(IntPtr attr, out IntPtr activates, out uint count);
        [DllImport("mfreadwrite.dll")] static extern int MFCreateSourceReaderFromMediaSource(IntPtr source, IntPtr attr, out IntPtr reader);

        static Guid SOURCE_TYPE = new Guid("c60ac5fe-252a-478f-a0ef-bc8fa5f7cad3");
        static Guid SOURCE_TYPE_VIDCAP = new Guid("8ac3587a-4ae7-42d8-99e0-0a6013eef90f");
        static Guid FRIENDLY_NAME = new Guid("60d0e559-52f8-4fa2-bbce-acdb34a8ec01");
        static Guid IID_IMFMediaSource = new Guid("279a808d-aec7-40c8-9c6b-a6b492c78a66");
        static Guid ENABLE_VIDEO_PROCESSING = new Guid("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d");
        static Guid MT_MAJOR_TYPE = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        static Guid MT_SUBTYPE = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        static Guid MT_FRAME_SIZE = new Guid("1652c33d-d6b2-4012-b834-72030849a37d");
        static Guid MT_DEFAULT_STRIDE = new Guid("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
        static Guid MediaType_Video = new Guid("73646976-0000-0010-8000-00aa00389b71");
        static Guid VideoFormat_RGB32 = new Guid("00000016-0000-0010-8000-00aa00389b71");
        const uint FIRST_VIDEO_STREAM = 0xFFFFFFFC;

        /// <summary>
        /// 逆光修正：依「附近的平均亮度」只把暗的區域拉亮（例如背對窗戶時的臉），亮的地方（窗戶、牆）幾乎不變。
        /// px 為 0xRRGGBB。
        /// </summary>
        public static void Enhance(int[] px, int w, int h)
        {
            // 1. 縮小成格子算平均亮度（相當於大範圍模糊）
            int cell = Math.Max(8, w / 48);
            int gw = (w + cell - 1) / cell, gh = (h + cell - 1) / cell;
            float[] grid = new float[gw * gh];
            int[] cnt = new int[gw * gh];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int p = px[y * w + x];
                    int g = (y / cell) * gw + x / cell;
                    grid[g] += (((p >> 16) & 255) * 77 + ((p >> 8) & 255) * 150 + (p & 255) * 29) >> 8;
                    cnt[g]++;
                }
            for (int i = 0; i < grid.Length; i++) grid[i] /= Math.Max(1, cnt[i]);
            // 再把格子本身模糊一次，避免邊緣出現光暈色塊
            float[] sm = new float[grid.Length];
            for (int gy = 0; gy < gh; gy++)
                for (int gx = 0; gx < gw; gx++)
                {
                    float s = 0; int n = 0;
                    for (int dy = -2; dy <= 2; dy++)
                        for (int dx = -2; dx <= 2; dx++)
                        {
                            int yy = gy + dy, xx = gx + dx;
                            if (yy < 0 || xx < 0 || yy >= gh || xx >= gw) continue;
                            s += grid[yy * gw + xx]; n++;
                        }
                    sm[gy * gw + gx] = s / n;
                }
            // 2. 每個像素：用雙線性內插取得附近亮度，暗的地方加亮
            const float target = 100f, maxGain = 1.9f;   // 相機已開逆光補償，後製只補一點，避免過亮
            for (int y = 0; y < h; y++)
            {
                float fy = Math.Max(0, Math.Min(gh - 1.001f, (y + 0.5f) / cell - 0.5f));
                int y0 = (int)fy; float ty = fy - y0; int y1 = Math.Min(gh - 1, y0 + 1);
                for (int x = 0; x < w; x++)
                {
                    float fx = Math.Max(0, Math.Min(gw - 1.001f, (x + 0.5f) / cell - 0.5f));
                    int x0 = (int)fx; float tx = fx - x0; int x1 = Math.Min(gw - 1, x0 + 1);
                    float L = (sm[y0 * gw + x0] * (1 - tx) + sm[y0 * gw + x1] * tx) * (1 - ty) +
                              (sm[y1 * gw + x0] * (1 - tx) + sm[y1 * gw + x1] * tx) * ty;
                    float gain = L >= target ? 1f : Math.Min(maxGain, (float)Math.Pow(target / Math.Max(L, 8f), 0.7));
                    if (gain <= 1.01f) continue;
                    int i = y * w + x, p = px[i];
                    // 本身已經亮的像素（暗處旁邊的牆）少加一點，避免頭髮邊緣出現光暈
                    float own = (((p >> 16) & 255) * 77 + ((p >> 8) & 255) * 150 + (p & 255) * 29) >> 8;
                    gain = 1f + (gain - 1f) * Math.Max(0f, Math.Min(1f, (210f - own) / 130f));
                    if (gain <= 1.01f) continue;
                    float r = ((p >> 16) & 255) * gain, g = ((p >> 8) & 255) * gain, b = (p & 255) * gain;
                    // 提亮後的灰階感：稍微加一點飽和度
                    float yl = r * 0.3f + g * 0.59f + b * 0.11f, sat = 1f + 0.12f * (gain - 1f);
                    r = yl + (r - yl) * sat; g = yl + (g - yl) * sat; b = yl + (b - yl) * sat;
                    px[i] = (Soft(r) << 16) | (Soft(g) << 8) | Soft(b);
                }
            }
        }

        // ---- 相機的「逆光補償」（IAMVideoProcAmp）：拍照時打開，拍完恢復原本設定 ----
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ProcAmpRangeFn(IntPtr self, int prop, out int min, out int max, out int step, out int def, out int caps);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ProcAmpSetFn(IntPtr self, int prop, int value, int flags);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ProcAmpGetFn(IntPtr self, int prop, out int value, out int flags);
        static Guid IID_IAMVideoProcAmp = new Guid("c6e13360-30ac-11d0-a18c-00a0c9118956");
        const int BacklightCompensation = 8;
        static int savedBacklight = int.MinValue, savedBacklightFlags;
        public static string BacklightInfo = "";

        static void BacklightOn(IntPtr source)
        {
            savedBacklight = int.MinValue;
            BacklightInfo = "不支援";
            IntPtr amp;
            if (Marshal.QueryInterface(source, ref IID_IAMVideoProcAmp, out amp) < 0 || amp == IntPtr.Zero) return;
            try
            {
                int min, max, step, def, caps, cur, fl;
                if (Call<ProcAmpRangeFn>(amp, 3)(amp, BacklightCompensation, out min, out max, out step, out def, out caps) < 0 || max <= min) return;
                if (Call<ProcAmpGetFn>(amp, 5)(amp, BacklightCompensation, out cur, out fl) < 0) return;
                BacklightInfo = "範圍 " + min + "~" + max + "，原本 " + cur;
                if (cur >= max) return;
                if (Call<ProcAmpSetFn>(amp, 4)(amp, BacklightCompensation, max, 2) >= 0) { savedBacklight = cur; savedBacklightFlags = fl; }
            }
            catch { }
            finally { Marshal.Release(amp); }
        }

        static void BacklightRestore(IntPtr source)
        {
            if (savedBacklight == int.MinValue) return;
            IntPtr amp;
            if (Marshal.QueryInterface(source, ref IID_IAMVideoProcAmp, out amp) < 0 || amp == IntPtr.Zero) return;
            try { Call<ProcAmpSetFn>(amp, 4)(amp, BacklightCompensation, savedBacklight, savedBacklightFlags == 0 ? 2 : savedBacklightFlags); }
            catch { }
            finally { Marshal.Release(amp); savedBacklight = int.MinValue; }
        }

        /// <summary>超過 200 的部分平滑壓縮到 255 以內，避免提亮後變一片死白。</summary>
        static int Soft(float v)
        {
            if (v < 0) return 0;
            if (v <= 200) return (int)v;
            float e = v - 200;
            return (int)(200 + e * 55f / (e + 55f));
        }
        public static string LastCameraName = "";

        static void Check(int hr, string what)
        {
            if (hr < 0) throw new Exception(what + L.T(" 失敗 (0x", " failed (0x") + hr.ToString("X8") + ")" +
                (hr == unchecked((int)0x80070005) ? L.T("：Windows 設定 → 隱私權 → 相機，請開啟「允許桌面應用程式存取相機」", ": in Windows Settings → Privacy → Camera, turn on \"Allow desktop apps to access your camera\"") : ""));
        }

        // ---- 相機的「自動曝光優先」（IAMCameraControl / KSPROPERTY_CAMERACONTROL_AUTO_EXPOSURE_PRIORITY）----
        // 設成 0 = 維持影格率：曝光時間不會拉長到 1/15 秒以上，人在動時比較不會糊
        static Guid IID_IAMCameraControl = new Guid("c6e13370-30ac-11d0-a18c-00a0c9118956");
        const int AutoExposurePriority = 19;
        static int savedAep = int.MinValue, savedAepFlags;
        public static string ExposureInfo = "";

        static void FrameRatePriorityOn(IntPtr source)
        {
            savedAep = int.MinValue;
            ExposureInfo = "不支援";
            IntPtr cc;
            if (Marshal.QueryInterface(source, ref IID_IAMCameraControl, out cc) < 0 || cc == IntPtr.Zero) return;
            try
            {
                int cur, fl;
                if (Call<ProcAmpGetFn>(cc, 5)(cc, AutoExposurePriority, out cur, out fl) < 0) return;
                ExposureInfo = "原本 " + cur;
                if (cur == 0) return;
                if (Call<ProcAmpSetFn>(cc, 4)(cc, AutoExposurePriority, 0, 2) >= 0) { savedAep = cur; savedAepFlags = fl; ExposureInfo += " → 0"; }
            }
            catch { }
            finally { Marshal.Release(cc); }
        }

        static void FrameRatePriorityRestore(IntPtr source)
        {
            if (savedAep == int.MinValue) return;
            IntPtr cc;
            if (Marshal.QueryInterface(source, ref IID_IAMCameraControl, out cc) < 0 || cc == IntPtr.Zero) return;
            try { Call<ProcAmpSetFn>(cc, 4)(cc, AutoExposurePriority, savedAep, savedAepFlags == 0 ? 2 : savedAepFlags); }
            catch { }
            finally { Marshal.Release(cc); savedAep = int.MinValue; }
        }

        /// <summary>清晰度分數：抽樣計算明顯邊緣的強度總和。動態模糊、曝光不足的畫面分數低。</summary>
        static long Sharpness(byte[] px, int w, int h)
        {
            long sum = 0;
            int rowBytes = w * 4;
            for (int y = 8; y < h - 8; y += 3)
            {
                int row = y * rowBytes, below = (y + 2) * rowBytes;
                for (int x = 8; x < w - 8; x += 3)
                {
                    int i = row + x * 4;
                    int l = px[i + 2] * 77 + px[i + 1] * 150 + px[i] * 29;
                    int r = i + 8, d = below + x * 4;
                    int gx = Math.Abs(px[r + 2] * 77 + px[r + 1] * 150 + px[r] * 29 - l) >> 8;
                    int gy = Math.Abs(px[d + 2] * 77 + px[d + 1] * 150 + px[d] * 29 - l) >> 8;
                    int g = gx + gy;
                    if (g > 10) sum += g;     // 小於門檻的多半是雜訊，不算
                }
            }
            return sum;
        }

        public static string LastStats = "";

        /// <summary>BGRA 畫面 → 逆光修正 → JPEG。</summary>
        static byte[] Encode(byte[] pixels, int w, int h)
        {
            using (Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppRgb))
            {
                BitmapData d = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                for (int y = 0; y < h; y++) Marshal.Copy(pixels, y * w * 4, d.Scan0 + y * d.Stride, w * 4);
                // 逆光修正（例如背對窗戶時臉太暗）
                try
                {
                    int[] ip = new int[w * h];
                    for (int y = 0; y < h; y++) Marshal.Copy(d.Scan0 + y * d.Stride, ip, y * w, w);
                    for (int i = 0; i < ip.Length; i++) ip[i] &= 0xffffff;
                    Enhance(ip, w, h);
                    for (int y = 0; y < h; y++) Marshal.Copy(ip, y * w, d.Scan0 + y * d.Stride, w);
                }
                catch { }
                bmp.UnlockBits(d);
                ImageCodecInfo jpeg = null;
                foreach (ImageCodecInfo ci in ImageCodecInfo.GetImageEncoders()) if (ci.MimeType == "image/jpeg") jpeg = ci;
                EncoderParameters ep = new EncoderParameters(1);
                ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 85L);
                using (MemoryStream ms = new MemoryStream()) { bmp.Save(ms, jpeg, ep); return ms.ToArray(); }
            }
        }

        /// <summary>拍一張 JPEG（相容舊介面）。</summary>
        public static byte[] TakeJpeg(int warmupMs)
        {
            return TakeBurst(warmupMs + 500, 1)[0];
        }

        /// <summary>
        /// 連拍：從相機送出第一張畫面起連續讀 totalMs 毫秒，平均分成 shots 段，每段挑最清晰的一張。
        /// 回傳 JPEG（依時間順序）。失敗時丟出例外（訊息可直接給使用者看）。
        /// </summary>
        public static System.Collections.Generic.List<byte[]> TakeBurst(int totalMs, int shots)
        {
            long[] score, at; int w, h;
            byte[][] best = Capture(totalMs, shots, out score, out at, out w, out h);
            System.Text.StringBuilder st = new System.Text.StringBuilder(LastStats + ", 選中:");
            System.Collections.Generic.List<byte[]> result = new System.Collections.Generic.List<byte[]>();
            for (int i = 0; i < best.Length; i++)
            {
                if (best[i] == null) continue;
                st.Append(" " + at[i] + "ms/" + score[i] / 1000 + "k");
                result.Add(Encode(best[i], w, h));
                best[i] = null;
            }
            LastStats = st.ToString();
            if (result.Count == 0) throw new Exception(L.T("相機沒有送出畫面", "The camera sent no frames"));
            return result;
        }

        /// <summary>
        /// 類似 Live Photo：連拍 totalMs 毫秒，分成很多小段各留最清晰的一張，
        /// 再用臉部偵測挑出正臉最大最清楚的那張，只回傳這一張。都沒有臉時回傳最清晰的一張。
        /// </summary>
        public static byte[] TakeFaceShot(int totalMs)
        {
            long[] score, at; int w, h;
            int slots = Math.Max(1, totalMs / 250);    // 每 0.25 秒一張候選
            byte[][] cand = Capture(totalMs, slots, out score, out at, out w, out h);
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            double[] face = Face.Score(cand, w, h);
            long faceMs = sw.ElapsedMilliseconds;
            double maxFace = 0;
            if (face != null) foreach (double f in face) if (f > maxFace) maxFace = f;
            int pick = -1, faces = 0;
            for (int i = 0; i < cand.Length; i++)
            {
                if (cand[i] == null) continue;
                if (face != null && face[i] > 0) faces++;
                // 有臉時：只看臉夠大的（至少最大臉的 70%），其中挑最清晰的；沒臉時：直接挑最清晰的
                if (maxFace > 0 && face[i] < maxFace * 0.7) continue;
                if (pick < 0 || score[i] > score[pick]) pick = i;
            }
            if (pick < 0) throw new Exception(L.T("相機沒有送出畫面", "The camera sent no frames"));
            LastStats += ", 臉部偵測 " + (face == null ? "不可用(" + Face.LastError + ")" : faces + "/" + cand.Length + " 張有臉, " + faceMs + " ms")
                + ", 選中: " + at[pick] + "ms/" + score[pick] / 1000 + "k" + (maxFace > 0 ? "/臉 " + (face[pick] * 100).ToString("0.0") + "%" : "/無臉");
            return Encode(cand[pick], w, h);
        }

        /// <summary>連續讀 totalMs 毫秒的畫面，平均分成 shots 段，每段留最清晰的一張（BGRA 原始畫面）。</summary>
        static byte[][] Capture(int totalMs, int shots, out long[] bestScore, out long[] bestAt, out int w, out int h)
        {
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            Check(MFStartup(0x20070, 1), L.T("Media Foundation 啟動", "Media Foundation startup"));
            IntPtr attr = IntPtr.Zero, arr = IntPtr.Zero, source = IntPtr.Zero, rattr = IntPtr.Zero, reader = IntPtr.Zero, mt = IntPtr.Zero, curMt = IntPtr.Zero;
            uint count = 0;
            try
            {
                Check(MFCreateAttributes(out attr, 1), L.T("建立屬性", "Create attributes"));
                Check(Call<SetGUIDFn>(attr, 24)(attr, ref SOURCE_TYPE, ref SOURCE_TYPE_VIDCAP), L.T("設定相機類型", "Set camera type"));
                Check(MFEnumDeviceSources(attr, out arr, out count), L.T("列出相機", "List cameras"));
                if (count == 0) throw new Exception(L.T("這台電腦找不到相機", "No camera found on this PC"));

                // 選相機：避開紅外線（Windows Hello）相機
                int pick = -1;
                string pickName = "", firstName = "";
                for (int i = 0; i < count && pick < 0; i++)
                {
                    IntPtr act = Marshal.ReadIntPtr(arr, i * IntPtr.Size);
                    IntPtr s; uint len;
                    string name = "";
                    if (Call<GetAllocStrFn>(act, 13)(act, ref FRIENDLY_NAME, out s, out len) >= 0) { name = Marshal.PtrToStringUni(s); Marshal.FreeCoTaskMem(s); }
                    if (i == 0) firstName = name;
                    string up = " " + name.ToUpperInvariant().Replace('-', ' ').Replace('_', ' ') + " ";
                    if (up.Contains(" IR ") || up.Contains("INFRARED") || up.Contains("紅外")) continue;
                    pick = i; pickName = name;
                }
                if (pick < 0) { pick = 0; pickName = firstName; }
                LastCameraName = pickName;
                IntPtr activate = Marshal.ReadIntPtr(arr, pick * IntPtr.Size);
                Check(Call<ActivateFn>(activate, 33)(activate, ref IID_IMFMediaSource, out source), L.T("開啟相機「", "Open camera \"") + pickName + L.T("」", "\""));

                BacklightOn(source);
                FrameRatePriorityOn(source);
                long openMs = clock.ElapsedMilliseconds;
                Check(MFCreateAttributes(out rattr, 1), L.T("建立屬性", "Create attributes"));
                Check(Call<SetUINT32Fn>(rattr, 21)(rattr, ref ENABLE_VIDEO_PROCESSING, 1), L.T("設定轉換", "Set conversion"));
                Check(MFCreateSourceReaderFromMediaSource(source, rattr, out reader), L.T("建立讀取器", "Create reader"));
                Check(MFCreateMediaType(out mt), L.T("建立格式", "Create format"));
                Check(Call<SetGUIDFn>(mt, 24)(mt, ref MT_MAJOR_TYPE, ref MediaType_Video), L.T("設定格式", "Set format"));
                Check(Call<SetGUIDFn>(mt, 24)(mt, ref MT_SUBTYPE, ref VideoFormat_RGB32), L.T("設定格式", "Set format"));
                Check(Call<SetMediaTypeFn>(reader, 7)(reader, FIRST_VIDEO_STREAM, IntPtr.Zero, mt), L.T("設定相機輸出格式", "Set camera output format"));
                Check(Call<GetMediaTypeFn>(reader, 6)(reader, FIRST_VIDEO_STREAM, out curMt), L.T("讀取相機格式", "Read camera format"));
                ulong fs;
                Check(Call<GetUINT64Fn>(curMt, 8)(curMt, ref MT_FRAME_SIZE, out fs), L.T("讀取解析度", "Read resolution"));
                w = (int)(fs >> 32); h = (int)(fs & 0xffffffff);
                uint strideU;
                int stride = Call<GetUINT32Fn>(curMt, 7)(curMt, ref MT_DEFAULT_STRIDE, out strideU) >= 0 ? (int)strideU : w * 4;
                if (w <= 0 || h <= 0 || w > 8192 || h > 8192) throw new Exception(L.T("相機解析度不正確: ", "Invalid camera resolution: ") + w + "x" + h);

                // 連拍：每一段時間內留下最清晰的一張（人在動時，總有幾張剛好比較清楚）
                if (shots < 1) shots = 1;
                ReadSampleFn read = Call<ReadSampleFn>(reader, 9);
                byte[][] best = new byte[shots][];
                bestScore = new long[shots];
                bestAt = new long[shots];
                for (int i = 0; i < shots; i++) bestScore[i] = -1;
                byte[] tmp = new byte[w * h * 4];
                long firstMs = -1;
                int got = 0;
                while (true)
                {
                    uint actual, flags; long ts; IntPtr sample;
                    Check(read(reader, FIRST_VIDEO_STREAM, 0, out actual, out flags, out ts, out sample), L.T("讀取畫面", "Read frame"));
                    if ((flags & 0x2) != 0) throw new Exception(L.T("相機中斷", "Camera stopped"));    // MF_SOURCE_READERF_ENDOFSTREAM 等
                    long now = clock.ElapsedMilliseconds;
                    if (sample != IntPtr.Zero)
                    {
                        if (firstMs < 0) firstMs = now;
                        long rel = now - firstMs;
                        if (rel >= totalMs) { Marshal.Release(sample); break; }
                        got++;
                        IntPtr buf = IntPtr.Zero;
                        bool ok = false;
                        try
                        {
                            Check(Call<ToBufferFn>(sample, 41)(sample, out buf), L.T("取得畫面", "Get frame"));
                            IntPtr p; uint max, len;
                            Check(Call<LockFn>(buf, 3)(buf, out p, out max, out len), L.T("鎖定畫面", "Lock frame"));
                            try
                            {
                                int abs = Math.Abs(stride);
                                ok = true;
                                for (int y = 0; y < h; y++)
                                {
                                    // stride 為負 = 由下往上存
                                    int srcRow = stride >= 0 ? y : h - 1 - y;
                                    if ((long)(srcRow + 1) * abs > len) { ok = false; break; }
                                    Marshal.Copy(p + srcRow * abs, tmp, y * w * 4, w * 4);
                                }
                            }
                            finally { Call<NoArgFn>(buf, 4)(buf); }
                        }
                        finally { Release(ref buf); Marshal.Release(sample); }
                        if (ok)
                        {
                            int slot = (int)Math.Min(shots - 1, rel * shots / totalMs);
                            long score = Sharpness(tmp, w, h);
                            if (score > bestScore[slot])
                            {
                                byte[] old = best[slot];
                                best[slot] = tmp; bestScore[slot] = score; bestAt[slot] = rel;
                                tmp = old ?? new byte[w * h * 4];
                            }
                        }
                    }
                    if (clock.ElapsedMilliseconds > openMs + totalMs + 8000) throw new Exception(L.T("相機沒有送出畫面", "The camera sent no frames"));
                }

                LastStats = w + "x" + h + ", 開相機 " + openMs + " ms, 第一張 " + firstMs + " ms, " + got + " 張 (" + (got * 1000 / Math.Max(1, totalMs)) + " 張/秒), 曝光優先 " + ExposureInfo;
                for (int i = 0; i < shots; i++) bestAt[i] += firstMs;
                return best;
            }
            finally
            {
                if (source != IntPtr.Zero) { FrameRatePriorityRestore(source); BacklightRestore(source); }
                Release(ref curMt); Release(ref mt); Release(ref reader); Release(ref rattr);
                if (source != IntPtr.Zero) { try { Call<NoArgFn>(source, 12)(source); } catch { } Release(ref source); }   // IMFMediaSource::Shutdown：關掉相機燈
                if (arr != IntPtr.Zero)
                {
                    for (int i = 0; i < count; i++) { IntPtr a = Marshal.ReadIntPtr(arr, i * IntPtr.Size); if (a != IntPtr.Zero) Marshal.Release(a); }
                    Marshal.FreeCoTaskMem(arr);
                }
                Release(ref attr);
                MFShutdown();
            }
        }
    }
}
