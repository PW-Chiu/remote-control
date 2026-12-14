// 麥克風轉送：控制端錄音（WaveIn），被控端播放到 VB-Audio Virtual Cable（WaveOut），
// 被控端的程式再從「CABLE Output」這個錄音裝置收到聲音，就像接了一支麥克風。
// 使用 Windows 內建的 WinMM，不需要額外的函式庫。
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace RemoteControl
{
    static class Audio
    {
        public const int SampleRate = 48000;
        public const int BytesPerSample = 2;            // 16-bit 單聲道
        public const int ChunkBytes = SampleRate / 25 * BytesPerSample;   // 40 ms = 3840 bytes
        public const string CableName = "CABLE Input";  // VB-Audio Virtual Cable 的播放端

        [StructLayout(LayoutKind.Sequential)]
        public struct WAVEFORMATEX
        {
            public ushort wFormatTag, nChannels;
            public uint nSamplesPerSec, nAvgBytesPerSec;
            public ushort nBlockAlign, wBitsPerSample, cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct WAVEHDR
        {
            public IntPtr lpData;
            public uint dwBufferLength, dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags, dwLoops;
            public IntPtr lpNext, reserved;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct WAVEOUTCAPS
        {
            public ushort wMid, wPid;
            public uint vDriverVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname;
            public uint dwFormats;
            public ushort wChannels, wReserved1;
            public uint dwSupport;
        }

        public static readonly int HdrSize = Marshal.SizeOf(typeof(WAVEHDR));
        public static readonly int FlagsOffset = (int)Marshal.OffsetOf(typeof(WAVEHDR), "dwFlags");
        public static readonly int RecordedOffset = (int)Marshal.OffsetOf(typeof(WAVEHDR), "dwBytesRecorded");
        public static readonly int LengthOffset = (int)Marshal.OffsetOf(typeof(WAVEHDR), "dwBufferLength");
        public const int WHDR_DONE = 1;

        public static WAVEFORMATEX Format()
        {
            WAVEFORMATEX f = new WAVEFORMATEX();
            f.wFormatTag = 1; f.nChannels = 1; f.nSamplesPerSec = SampleRate;
            f.wBitsPerSample = 16; f.nBlockAlign = 2; f.nAvgBytesPerSec = SampleRate * 2; f.cbSize = 0;
            return f;
        }

        /// <summary>配置一個 WAVEHDR（含資料緩衝），都放在非受控記憶體，WinMM 會在背景寫入。</summary>
        public static IntPtr AllocHeader(int bytes)
        {
            IntPtr h = Marshal.AllocHGlobal(HdrSize);
            WAVEHDR w = new WAVEHDR();
            w.lpData = Marshal.AllocHGlobal(bytes);
            w.dwBufferLength = (uint)bytes;
            Marshal.StructureToPtr(w, h, false);
            return h;
        }

        public static void FreeHeader(IntPtr h)
        {
            WAVEHDR w = (WAVEHDR)Marshal.PtrToStructure(h, typeof(WAVEHDR));
            Marshal.FreeHGlobal(w.lpData);
            Marshal.FreeHGlobal(h);
        }

        public static bool Done(IntPtr h) { return (Marshal.ReadInt32(h, FlagsOffset) & WHDR_DONE) != 0; }
        public static IntPtr Data(IntPtr h) { return Marshal.ReadIntPtr(h, 0); }
    }

    /// <summary>控制端：錄製預設麥克風，每 40 ms 交給 onChunk 一段 PCM。</summary>
    class MicCapture
    {
        [DllImport("winmm.dll")] static extern int waveInOpen(out IntPtr h, int dev, ref Audio.WAVEFORMATEX f, IntPtr cb, IntPtr inst, int flags);
        [DllImport("winmm.dll")] static extern int waveInPrepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveInUnprepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveInAddBuffer(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveInStart(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveInReset(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveInClose(IntPtr h);

        readonly Action<byte[]> onChunk;
        volatile bool stop;
        Thread thread;
        IntPtr hIn;
        IntPtr[] hdrs;

        public MicCapture(Action<byte[]> onChunk) { this.onChunk = onChunk; }

        /// <summary>開始錄音。失敗時回傳錯誤訊息。</summary>
        public string Start()
        {
            Audio.WAVEFORMATEX f = Audio.Format();
            int rc = waveInOpen(out hIn, -1, ref f, IntPtr.Zero, IntPtr.Zero, 0); // WAVE_MAPPER、不使用回呼（輪詢）
            if (rc != 0) return L.T("無法開啟麥克風（錯誤 ", "Cannot open the microphone (error ") + rc + L.T("）。請確認這台電腦有麥克風，並在 Windows 隱私權設定允許桌面應用程式使用麥克風。", "). Make sure this PC has a microphone and that desktop apps may use it in Windows privacy settings.");
            hdrs = new IntPtr[6];
            for (int i = 0; i < hdrs.Length; i++)
            {
                hdrs[i] = Audio.AllocHeader(Audio.ChunkBytes);
                waveInPrepareHeader(hIn, hdrs[i], Audio.HdrSize);
                waveInAddBuffer(hIn, hdrs[i], Audio.HdrSize);
            }
            waveInStart(hIn);
            thread = new Thread(Loop);
            thread.IsBackground = true;
            thread.Start();
            return null;
        }

        void Loop()
        {
            int next = 0;
            while (!stop)
            {
                IntPtr h = hdrs[next];
                if (!Audio.Done(h)) { Thread.Sleep(5); continue; }
                int n = Marshal.ReadInt32(h, Audio.RecordedOffset);
                if (n > 0)
                {
                    byte[] pcm = new byte[n];
                    Marshal.Copy(Audio.Data(h), pcm, 0, n);
                    try { onChunk(pcm); } catch { }
                }
                if (stop) break;
                waveInUnprepareHeader(hIn, h, Audio.HdrSize);
                Marshal.WriteInt32(h, Audio.FlagsOffset, 0);
                waveInPrepareHeader(hIn, h, Audio.HdrSize);
                waveInAddBuffer(hIn, h, Audio.HdrSize);
                next = (next + 1) % hdrs.Length;
            }
        }

        public void Stop()
        {
            if (hIn == IntPtr.Zero) return;
            stop = true;
            if (thread != null) thread.Join(1000);
            waveInReset(hIn);
            foreach (IntPtr h in hdrs) { waveInUnprepareHeader(hIn, h, Audio.HdrSize); Audio.FreeHeader(h); }
            waveInClose(hIn);
            hIn = IntPtr.Zero;
        }
    }

    /// <summary>被控端：把收到的 PCM 播放到 VB-Audio Virtual Cable。延遲過大時丟掉新資料，保持即時。</summary>
    class MicPlayer
    {
        [DllImport("winmm.dll")] static extern int waveOutGetNumDevs();
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern int waveOutGetDevCaps(IntPtr dev, ref Audio.WAVEOUTCAPS caps, int size);
        [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr h, int dev, ref Audio.WAVEFORMATEX f, IntPtr cb, IntPtr inst, int flags);
        [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutWrite(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutReset(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveOutClose(IntPtr h);

        const int Slots = 16, SlotBytes = 16384, MaxQueued = 8;   // 最多排 8 段（約 0.3 秒）
        IntPtr hOut;
        readonly IntPtr[] hdrs = new IntPtr[Slots];
        readonly bool[] busy = new bool[Slots];
        readonly object l = new object();

        /// <summary>找 VB-Audio Virtual Cable 的播放裝置編號，找不到回傳 -1。</summary>
        public static int FindCable(string name)
        {
            int n = waveOutGetNumDevs();
            for (int i = 0; i < n; i++)
            {
                Audio.WAVEOUTCAPS c = new Audio.WAVEOUTCAPS();
                if (waveOutGetDevCaps(new IntPtr(i), ref c, Marshal.SizeOf(typeof(Audio.WAVEOUTCAPS))) == 0 &&
                    c.szPname != null && c.szPname.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
                    return i;
            }
            return -1;
        }

        /// <summary>開啟播放裝置。dev = -1 代表系統預設喇叭（測試用）。失敗回傳錯誤訊息。</summary>
        public string Open(int dev)
        {
            Audio.WAVEFORMATEX f = Audio.Format();
            int rc = waveOutOpen(out hOut, dev, ref f, IntPtr.Zero, IntPtr.Zero, 0);
            if (rc != 0) return L.T("無法開啟虛擬麥克風裝置（錯誤 ", "Cannot open the virtual microphone device (error ") + rc + L.T("）", ")");
            for (int i = 0; i < Slots; i++) hdrs[i] = Audio.AllocHeader(SlotBytes);
            return null;
        }

        int Reclaim()
        {
            int queued = 0;
            for (int i = 0; i < Slots; i++)
            {
                if (!busy[i]) continue;
                if (Audio.Done(hdrs[i])) { waveOutUnprepareHeader(hOut, hdrs[i], Audio.HdrSize); busy[i] = false; }
                else queued++;
            }
            return queued;
        }

        public void Write(byte[] pcm, int offset, int count)
        {
            lock (l)
            {
                if (hOut == IntPtr.Zero || count <= 0) return;
                if (Reclaim() >= MaxQueued) return;   // 網路一下子塞了一堆過來：丟掉，避免越來越延遲
                for (int i = 0; i < Slots; i++)
                {
                    if (busy[i]) continue;
                    int n = Math.Min(count, SlotBytes);
                    Marshal.Copy(pcm, offset, Audio.Data(hdrs[i]), n);
                    Marshal.WriteInt32(hdrs[i], Audio.LengthOffset, n);
                    Marshal.WriteInt32(hdrs[i], Audio.FlagsOffset, 0);
                    waveOutPrepareHeader(hOut, hdrs[i], Audio.HdrSize);
                    waveOutWrite(hOut, hdrs[i], Audio.HdrSize);
                    busy[i] = true;
                    return;
                }
            }
        }

        public void Close()
        {
            lock (l)
            {
                if (hOut == IntPtr.Zero) return;
                waveOutReset(hOut);
                for (int i = 0; i < Slots; i++)
                {
                    if (busy[i]) waveOutUnprepareHeader(hOut, hdrs[i], Audio.HdrSize);
                    busy[i] = false;
                    Audio.FreeHeader(hdrs[i]);
                }
                waveOutClose(hOut);
                hOut = IntPtr.Zero;
            }
        }
    }
    /// <summary>
    /// 播放遠端傳來的聲音（16-bit 立體聲）到這台的預設喇叭。targetMs：希望排隊等著播的量（控制端依畫面的延遲算出來，
    /// 讓聲音跟畫面同步）。剛開始或播完沒得播時先存到這個量；排的比目標多太多就丟一小段、少太多就重複一小段，慢慢對齊。
    /// </summary>
    class SoundPlayer
    {
        [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr h, int dev, ref Audio.WAVEFORMATEX f, IntPtr cb, IntPtr inst, int flags);
        [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutWrite(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutReset(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveOutClose(IntPtr h);

        const int Slots = 64, SlotBytes = 16384;
        IntPtr hOut;
        int rate;
        readonly IntPtr[] hdrs = new IntPtr[Slots];
        readonly bool[] busy = new bool[Slots];
        readonly int[] lens = new int[Slots];
        readonly object l = new object();
        readonly System.IO.MemoryStream pre = new System.IO.MemoryStream();
        public string Error;
        /// <summary>上一段放進去時，前面還排著多少毫秒</summary>
        public int QueuedMs;
        /// <summary>播完沒得播（聲音斷掉）的次數</summary>
        public int Underruns;
        bool playing;
        double errAvg;      // 排著的量比目標少多少（平均，毫秒）
        int lastFix = Environment.TickCount - 10000;   // 上次丟掉或重複一小段的時間（不要太常做，聽起來會一直斷斷續續）

        public void Write(int sampleRate, byte[] pcm) { Write(sampleRate, pcm, 100); }

        public void Write(int sampleRate, byte[] pcm, int targetMs)
        {
            lock (l)
            {
                if (hOut == IntPtr.Zero || sampleRate != rate)
                {
                    CloseLocked();
                    Audio.WAVEFORMATEX f = new Audio.WAVEFORMATEX();
                    f.wFormatTag = 1; f.nChannels = 2; f.nSamplesPerSec = (uint)sampleRate; f.wBitsPerSample = 16;
                    f.nBlockAlign = 4; f.nAvgBytesPerSec = (uint)sampleRate * 4; f.cbSize = 0;
                    int rc = waveOutOpen(out hOut, -1, ref f, IntPtr.Zero, IntPtr.Zero, 0);
                    if (rc != 0) { hOut = IntPtr.Zero; Error = "waveOutOpen " + rc; return; }
                    rate = sampleRate;
                    for (int i = 0; i < Slots; i++) hdrs[i] = Audio.AllocHeader(SlotBytes);
                }
                int bytesPerSec = rate * 4;
                targetMs = Math.Max(40, Math.Min(600, targetMs));
                int queued = Reclaim();
                QueuedMs = (int)(queued * 1000L / bytesPerSec);
                if (queued == 0)
                {
                    if (playing) { playing = false; Underruns++; }
                    errAvg = 0;
                    // 沒有在播（剛開始或網路停頓過）：先存到目標的量
                    pre.Write(pcm, 0, pcm.Length);
                    if (pre.Length * 1000L / bytesPerSec < targetMs) return;
                    byte[] all = pre.ToArray();
                    pre.SetLength(0);
                    for (int o = 0; o < all.Length; o += SlotBytes) Queue(all, o, Math.Min(SlotBytes, all.Length - o));
                    playing = true;
                    return;
                }
                int pcmMs = (int)(pcm.Length * 1000L / bytesPerSec);
                if (QueuedMs > targetMs + 120) { errAvg = 0; return; }   // 差很多（例如網路停頓後一次湧進來）：每段都丟，很快對回來
                if (QueuedMs + pcmMs < targetMs - 120)
                {
                    // 要多等很多（例如畫面開始緩衝）：先插一段靜音，一次對齊
                    int gap = (int)((long)(targetMs - QueuedMs - pcmMs) * bytesPerSec / 1000) & ~3;
                    byte[] z = new byte[Math.Min(gap, SlotBytes * 8)];
                    for (int o = 0; o < z.Length; o += SlotBytes) Queue(z, o, Math.Min(SlotBytes, z.Length - o));
                    errAvg = 0;
                    Queue(pcm, 0, pcm.Length);
                    return;
                }
                // 小落差：排著的量是一段一段算的，單看一次會差到 20 ms，所以看平均。平均差超過 12 ms 就修掉那麼多
                // （少播或多播這一段的一小部分），最多每半秒一次。以前要差到 40 ms 才修，聲音可以一直比畫面快或慢 30 多毫秒
                errAvg += (targetMs - (QueuedMs + pcmMs) - errAvg) * 0.1;
                int skip = 0, extra = 0;
                if (Math.Abs(errAvg) > 12 && Environment.TickCount - lastFix > 500)
                {
                    int fixBytes = (int)(Math.Min(Math.Abs(errAvg), pcmMs) * bytesPerSec / 1000) & ~3;
                    if (errAvg < 0) skip = fixBytes; else extra = fixBytes;
                    lastFix = Environment.TickCount;
                    errAvg = 0;
                }
                if (skip < pcm.Length) Queue(pcm, skip, pcm.Length - skip);
                if (extra > 0) Queue(pcm, pcm.Length - extra, extra);   // 聲音比畫面快：最後一小段多播一次
            }
        }

        int Reclaim()
        {
            int bytes = 0;
            for (int i = 0; i < Slots; i++)
            {
                if (!busy[i]) continue;
                if (Audio.Done(hdrs[i])) { waveOutUnprepareHeader(hOut, hdrs[i], Audio.HdrSize); busy[i] = false; }
                else bytes += lens[i];
            }
            return bytes;
        }

        void Queue(byte[] pcm, int offset, int count)
        {
            for (int i = 0; i < Slots; i++)
            {
                if (busy[i]) continue;
                int n = Math.Min(count, SlotBytes);
                Marshal.Copy(pcm, offset, Audio.Data(hdrs[i]), n);
                Marshal.WriteInt32(hdrs[i], Audio.LengthOffset, n);
                Marshal.WriteInt32(hdrs[i], Audio.FlagsOffset, 0);
                waveOutPrepareHeader(hOut, hdrs[i], Audio.HdrSize);
                waveOutWrite(hOut, hdrs[i], Audio.HdrSize);
                busy[i] = true; lens[i] = n;
                return;
            }
        }

        public void Close() { lock (l) CloseLocked(); }

        void CloseLocked()
        {
            pre.SetLength(0);
            playing = false;
            if (hOut == IntPtr.Zero) return;
            waveOutReset(hOut);
            for (int i = 0; i < Slots; i++)
            {
                if (busy[i]) waveOutUnprepareHeader(hOut, hdrs[i], Audio.HdrSize);
                busy[i] = false;
                Audio.FreeHeader(hdrs[i]);
                hdrs[i] = IntPtr.Zero;
            }
            waveOutClose(hOut);
            hOut = IntPtr.Zero;
        }
    }
}
