using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace RemoteControl
{
    /// <summary>
    /// 用 Windows 10/11 內建的臉部偵測（Windows.Media.FaceAnalysis）找正臉。
    /// 這個偵測器主要認得正面的臉，側臉、低頭、背對通常不會被找到。
    /// 系統不支援時回傳 null，呼叫端照原本方式挑最清晰的照片。
    /// </summary>
    static class Face
    {
        public static string LastError = "";

        /// <summary>回傳每張畫面裡最大的那張臉的面積比例（0 = 沒找到臉），失敗回傳 null。</summary>
        public static double[] Score(byte[][] frames, int w, int h)
        {
            try { return ScoreCore(frames, w, h); }
            catch (Exception ex) { LastError = ex.GetType().Name + ": " + ex.Message; return null; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static double[] ScoreCore(byte[][] frames, int w, int h)
        {
            if (!Windows.Media.FaceAnalysis.FaceDetector.IsSupported) { LastError = "not supported"; return null; }
            Windows.Media.FaceAnalysis.FaceDetector det = Wait(Windows.Media.FaceAnalysis.FaceDetector.CreateAsync());

            // 縮小到寬約 640 再偵測，速度快很多
            int step = Math.Max(1, w / 640);
            int sw = w / step, sh = h / step;
            sw &= ~1; sh &= ~1;
            byte[] gray = new byte[sw * sh];
            PinnedBuffer pb = new PinnedBuffer(gray);
            double[] score = new double[frames.Length];
            for (int f = 0; f < frames.Length; f++)
            {
                byte[] px = frames[f];
                if (px == null) continue;
                for (int y = 0; y < sh; y++)
                {
                    int src = y * step * w * 4, dst = y * sw;
                    for (int x = 0; x < sw; x++, src += step * 4)
                        gray[dst + x] = (byte)((px[src + 2] * 77 + px[src + 1] * 150 + px[src] * 29) >> 8);
                }
                using (Windows.Graphics.Imaging.SoftwareBitmap bmp = Windows.Graphics.Imaging.SoftwareBitmap.CreateCopyFromBuffer(
                    pb, Windows.Graphics.Imaging.BitmapPixelFormat.Gray8, sw, sh))
                {
                    IList<Windows.Media.FaceAnalysis.DetectedFace> faces = Wait(det.DetectFacesAsync(bmp));
                    double best = 0;
                    foreach (Windows.Media.FaceAnalysis.DetectedFace df in faces)
                    {
                        double a = (double)df.FaceBox.Width * df.FaceBox.Height / ((double)sw * sh);
                        if (a > best) best = a;
                    }
                    score[f] = best;
                }
            }
            pb.Free();
            return score;
        }

        // 不靠 System.Runtime.WindowsRuntime.dll（它需要 Windows SDK 的 Windows.winmd），自己等非同步結果
        static T Wait<T>(Windows.Foundation.IAsyncOperation<T> op)
        {
            DateTime end = DateTime.UtcNow.AddSeconds(10);
            while (op.Status == Windows.Foundation.AsyncStatus.Started)
            {
                if (DateTime.UtcNow > end) throw new TimeoutException("face detection");
                System.Threading.Thread.Sleep(2);
            }
            if (op.Status != Windows.Foundation.AsyncStatus.Completed) throw new Exception("face detection " + op.Status + " " + op.ErrorCode);
            return op.GetResults();
        }

        [ComImport, Guid("905a0fef-bc53-11df-8c49-001e4fc686da"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IBufferByteAccess { IntPtr Buffer(); }

        /// <summary>把 byte[] 固定在記憶體中，當作 WinRT 的 IBuffer 傳給系統。</summary>
        sealed class PinnedBuffer : Windows.Storage.Streams.IBuffer, IBufferByteAccess
        {
            readonly byte[] data; GCHandle handle;
            public PinnedBuffer(byte[] d) { data = d; handle = GCHandle.Alloc(d, GCHandleType.Pinned); }
            public void Free() { if (handle.IsAllocated) handle.Free(); }
            public uint Capacity { get { return (uint)data.Length; } }
            public uint Length { get { return (uint)data.Length; } set { } }
            public IntPtr Buffer() { return handle.AddrOfPinnedObject(); }
        }
    }
}
