// 遠端聲音：用 WASAPI 的「迴路錄音」錄下這台電腦正在播放的聲音（影片、音樂、系統音效），
// 轉成 16-bit 立體聲送給控制端播放。使用 Windows 內建的 COM 介面，不需要額外的函式庫。
using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace RemoteControl
{
    sealed class LoopbackCapture
    {
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCo { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
            [PreserveSig] int OpenPropertyStore(int access, out IntPtr props);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        }

        [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioClient
        {
            [PreserveSig] int Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
            [PreserveSig] int GetBufferSize(out uint frames);
            [PreserveSig] int GetStreamLatency(out long latency);
            [PreserveSig] int GetCurrentPadding(out uint frames);
            [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
            [PreserveSig] int GetMixFormat(out IntPtr format);
            [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minPeriod);
            [PreserveSig] int Start();
            [PreserveSig] int Stop();
            [PreserveSig] int Reset();
            [PreserveSig] int SetEventHandle(IntPtr handle);
            [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        }

        [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioCaptureClient
        {
            [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
            [PreserveSig] int ReleaseBuffer(uint frames);
            [PreserveSig] int GetNextPacketSize(out uint frames);
        }

        static readonly Guid FloatFormat = new Guid("00000003-0000-0010-8000-00aa00389b71");
        const int AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
        const uint AUDCLNT_BUFFERFLAGS_SILENT = 2;

        /// <summary>每一段：取樣率、16-bit 立體聲 PCM。</summary>
        readonly Action<int, byte[]> onChunk;
        readonly Action<string> log;
        volatile bool running;
        /// <summary>錄到的聲音還要多久才會從這台的喇叭出來（ms）。影片播放器會讓畫面配合喇叭的時間，所以聲音的時間要往後算這麼多</summary>
        public volatile int OutputLatencyMs;
        Thread thread;

        public LoopbackCapture(Action<int, byte[]> onChunk, Action<string> log) { this.onChunk = onChunk; this.log = log; }

        public void Start()
        {
            if (running) return;
            running = true;
            thread = new Thread(Loop);
            thread.IsBackground = true;
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
        }

        public void Stop() { running = false; }

        void Loop()
        {
            int fails = 0;
            while (running)
            {
                try { CaptureDevice(); fails = 0; }
                catch (Exception ex)
                {
                    if (fails++ < 3 && log != null) log(ex.Message);
                }
                // 裝置換了（插耳機）、被拔掉或暫時無法使用：等一下再接
                for (int i = 0; i < 10 && running; i++) Thread.Sleep(100);
            }
        }

        /// <summary>錄預設喇叭直到停止，或預設喇叭換成別的裝置。</summary>
        void CaptureDevice()
        {
            IMMDeviceEnumerator en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCo();
            IMMDevice dev = null;
            IAudioClient ac = null;
            IAudioCaptureClient cap = null;
            IntPtr fmt = IntPtr.Zero;
            try
            {
                Check(en.GetDefaultAudioEndpoint(0, 1, out dev), "GetDefaultAudioEndpoint");   // eRender, eMultimedia
                string devId; dev.GetId(out devId);
                Guid iid = typeof(IAudioClient).GUID;
                object o;
                Check(dev.Activate(ref iid, 23, IntPtr.Zero, out o), "Activate");          // CLSCTX_ALL
                ac = (IAudioClient)o;
                Check(ac.GetMixFormat(out fmt), "GetMixFormat");
                int tag = Marshal.ReadInt16(fmt, 0), ch = Marshal.ReadInt16(fmt, 2), rate = Marshal.ReadInt32(fmt, 4);
                int bits = Marshal.ReadInt16(fmt, 14), align = Marshal.ReadInt16(fmt, 12);
                bool isFloat = tag == 3 || (tag == unchecked((short)0xFFFE) && ReadGuid(fmt, 24) == FloatFormat);
                Check(ac.Initialize(0, AUDCLNT_STREAMFLAGS_LOOPBACK, 2000000, 0, fmt, IntPtr.Zero), "Initialize");   // 200 ms 緩衝
                Guid ciid = typeof(IAudioCaptureClient).GUID;
                Check(ac.GetService(ref ciid, out o), "GetService");
                cap = (IAudioCaptureClient)o;
                long lat, defPeriod, minPeriod;
                if (ac.GetStreamLatency(out lat) != 0) lat = 0;
                if (ac.GetDevicePeriod(out defPeriod, out minPeriod) != 0) defPeriod = 100000;
                OutputLatencyMs = (int)Math.Min(200, (lat + defPeriod) / 10000);
                if (log != null) log("喇叭延遲約 " + OutputLatencyMs + " ms（" + rate + " Hz，" + ch + " 聲道）");
                Check(ac.Start(), "Start");

                // 每 20 ms 送一段
                int chunkFrames = rate / 50;
                byte[] pending = new byte[chunkFrames * 4 * 4];
                int pendingBytes = 0;
                long lastCheck = Environment.TickCount;
                while (running)
                {
                    uint next;
                    Check(cap.GetNextPacketSize(out next), "GetNextPacketSize");
                    if (next == 0)
                    {
                        Thread.Sleep(5);
                        // 預設喇叭換了（例如插上耳機）：重新接到新的裝置
                        if (Environment.TickCount - lastCheck > 2000)
                        {
                            lastCheck = Environment.TickCount;
                            IMMDevice cur;
                            if (en.GetDefaultAudioEndpoint(0, 1, out cur) == 0 && cur != null)
                            {
                                string curId; cur.GetId(out curId);
                                Marshal.ReleaseComObject(cur);
                                if (curId != devId) return;
                            }
                        }
                        continue;
                    }
                    IntPtr data; uint frames, flags; ulong p1, p2;
                    Check(cap.GetBuffer(out data, out frames, out flags, out p1, out p2), "GetBuffer");
                    try
                    {
                        int need = pendingBytes + (int)frames * 4;
                        if (need > pending.Length) Array.Resize(ref pending, need * 2);
                        bool silent = (flags & AUDCLNT_BUFFERFLAGS_SILENT) != 0;
                        Convert(data, (int)frames, ch, bits, align, isFloat, silent, pending, pendingBytes);
                        pendingBytes += (int)frames * 4;
                    }
                    finally { cap.ReleaseBuffer(frames); }
                    while (pendingBytes >= chunkFrames * 4)
                    {
                        int n = chunkFrames * 4;
                        byte[] chunk = new byte[n];
                        Buffer.BlockCopy(pending, 0, chunk, 0, n);
                        Buffer.BlockCopy(pending, n, pending, 0, pendingBytes - n);
                        pendingBytes -= n;
                        if (!IsSilence(chunk)) onChunk(rate, chunk);
                    }
                }
            }
            finally
            {
                if (ac != null) { try { ac.Stop(); } catch { } }
                if (fmt != IntPtr.Zero) Marshal.FreeCoTaskMem(fmt);
                if (cap != null) Marshal.ReleaseComObject(cap);
                if (ac != null) Marshal.ReleaseComObject(ac);
                if (dev != null) Marshal.ReleaseComObject(dev);
                Marshal.ReleaseComObject(en);
            }
        }

        static Guid ReadGuid(IntPtr p, int off)
        {
            byte[] b = new byte[16];
            Marshal.Copy(IntPtr.Add(p, off), b, 0, 16);
            return new Guid(b);
        }

        static bool IsSilence(byte[] b)
        {
            for (int i = 0; i < b.Length; i++) if (b[i] != 0) return false;
            return true;
        }

        /// <summary>轉成 16-bit 立體聲。多聲道（5.1 等）：中置聲道混進左右。</summary>
        static void Convert(IntPtr data, int frames, int ch, int bits, int align, bool isFloat, bool silent, byte[] dst, int off)
        {
            if (silent || data == IntPtr.Zero) { Array.Clear(dst, off, frames * 4); return; }
            int bytes = frames * align;
            byte[] src = new byte[bytes];
            Marshal.Copy(data, src, 0, bytes);
            int bps = bits / 8;
            for (int f = 0; f < frames; f++)
            {
                int b0 = f * align;
                double l = Sample(src, b0, bps, isFloat);
                double r = ch > 1 ? Sample(src, b0 + bps, bps, isFloat) : l;
                if (ch >= 3) { double c = Sample(src, b0 + 2 * bps, bps, isFloat) * 0.7; l += c; r += c; }
                short sl = Clip(l), sr = Clip(r);
                int o = off + f * 4;
                dst[o] = (byte)sl; dst[o + 1] = (byte)(sl >> 8);
                dst[o + 2] = (byte)sr; dst[o + 3] = (byte)(sr >> 8);
            }
        }

        static double Sample(byte[] s, int i, int bps, bool isFloat)
        {
            if (isFloat && bps == 4) return BitConverter.ToSingle(s, i);
            if (bps == 2) return BitConverter.ToInt16(s, i) / 32768.0;
            if (bps == 3) return ((s[i] << 8 | s[i + 1] << 16 | s[i + 2] << 24) >> 8) / 8388608.0;
            if (bps == 4) return BitConverter.ToInt32(s, i) / 2147483648.0;
            return 0;
        }

        static short Clip(double v)
        {
            int x = (int)Math.Round(v * 32767);
            return (short)Math.Max(-32768, Math.Min(32767, x));
        }

        static void Check(int hr, string what)
        {
            if (hr < 0) throw new Exception(what + " 0x" + hr.ToString("X8"));
        }
    }
}
