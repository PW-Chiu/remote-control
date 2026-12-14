// 遠端攝影機：一個 Windows 攝影機元件（DirectShow），讓被控端上的會議軟體把控制端傳來的畫面當成攝影機。
// 這個檔案單獨編成 RCCam.dll，由使用攝影機的程式（瀏覽器、會議軟體）載入；RCHost 把畫面寫進共用記憶體，這裡讀出來送出去。
// 固定送 1280x720、每秒 30 張的 YUY2。沒有畫面時（還沒連線、控制端關掉攝影機）送黑畫面。
// 不用外部函式庫；接收端的介面用原始指標呼叫（送畫面的是另一條執行緒，透過 .NET 的包裝物件呼叫會因為執行緒模式不同而失敗）。
using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Threading;

namespace RemoteControlCam
{
    static class G
    {
        public static readonly Guid MEDIATYPE_Video = new Guid("73646976-0000-0010-8000-00AA00389B71");
        public static readonly Guid MEDIASUBTYPE_YUY2 = new Guid("32595559-0000-0010-8000-00AA00389B71");
        public static readonly Guid FORMAT_VideoInfo = new Guid("05589f80-c356-11ce-bf01-00aa0055595a");
        public static readonly Guid AMPROPSETID_Pin = new Guid("9B00F101-1567-11d1-B3F1-00AA003761C5");
        public static readonly Guid PIN_CATEGORY_CAPTURE = new Guid("fb6c4281-0353-11d1-905f-0000c0cc16ba");
        public static readonly Guid CLSID_MemoryAllocator = new Guid("1e651cc0-b199-11d0-8212-00c04fc32c45");
        public const int S_OK = 0, S_FALSE = 1, E_NOTIMPL = unchecked((int)0x80004001), E_POINTER = unchecked((int)0x80004003), E_FAIL = unchecked((int)0x80004005),
            E_INVALIDARG = unchecked((int)0x80070057), E_UNEXPECTED = unchecked((int)0x8000FFFF),
            VFW_E_NOT_CONNECTED = unchecked((int)0x80040209), VFW_E_ALREADY_CONNECTED = unchecked((int)0x80040204),
            VFW_E_TYPE_NOT_ACCEPTED = unchecked((int)0x8004022A), VFW_E_NOT_FOUND = unchecked((int)0x80040216),
            VFW_E_NO_ALLOCATOR = unchecked((int)0x8004020A), VFW_E_NOT_STOPPED = unchecked((int)0x80040224),
            VFW_S_NO_MORE_ITEMS = 0x00040103, E_PROP_SET_UNSUPPORTED = unchecked((int)0x80070492), E_PROP_ID_UNSUPPORTED = unchecked((int)0x80070490);
        public const int W = 1280, H = 720, Fps = 30;
        public const long Frame100ns = 10000000L / Fps;
        public const int FrameBytes = W * H * 2;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AM_MEDIA_TYPE
    {
        public Guid majortype, subtype;
        public int bFixedSizeSamples, bTemporalCompression;
        public uint lSampleSize;
        public Guid formattype;
        public IntPtr pUnk;
        public uint cbFormat;
        public IntPtr pbFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct VIDEOINFOHEADER
    {
        public int sl, st, sr, sb, tl, tt, tr, tb;
        public uint dwBitRate, dwBitErrorRate;
        public long AvgTimePerFrame;
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ALLOCATOR_PROPERTIES { public int cBuffers, cbBuffer, cbAlign, cbPrefix; }

    [ComImport, Guid("56a86895-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IBaseFilter
    {
        [PreserveSig] int GetClassID(out Guid clsid);
        [PreserveSig] int Stop();
        [PreserveSig] int Pause();
        [PreserveSig] int Run(long tStart);
        [PreserveSig] int GetState(int ms, out int state);
        [PreserveSig] int SetSyncSource(IntPtr clock);
        [PreserveSig] int GetSyncSource(out IntPtr clock);
        [PreserveSig] int EnumPins([MarshalAs(UnmanagedType.Interface)] out IEnumPins e);
        [PreserveSig] int FindPin([MarshalAs(UnmanagedType.LPWStr)] string id, [MarshalAs(UnmanagedType.Interface)] out IPin pin);
        [PreserveSig] int QueryFilterInfo(IntPtr info);
        [PreserveSig] int JoinFilterGraph(IntPtr graph, [MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int QueryVendorInfo(out IntPtr vendor);
    }

    [ComImport, Guid("56a86899-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMediaFilter
    {
        [PreserveSig] int GetClassID(out Guid clsid);
        [PreserveSig] int Stop();
        [PreserveSig] int Pause();
        [PreserveSig] int Run(long tStart);
        [PreserveSig] int GetState(int ms, out int state);
        [PreserveSig] int SetSyncSource(IntPtr clock);
        [PreserveSig] int GetSyncSource(out IntPtr clock);
    }

    [ComImport, Guid("56a86891-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPin
    {
        [PreserveSig] int Connect([MarshalAs(UnmanagedType.Interface)] IPin recv, IntPtr pmt);
        [PreserveSig] int ReceiveConnection([MarshalAs(UnmanagedType.Interface)] IPin conn, IntPtr pmt);
        [PreserveSig] int Disconnect();
        [PreserveSig] int ConnectedTo([MarshalAs(UnmanagedType.Interface)] out IPin pin);
        [PreserveSig] int ConnectionMediaType(IntPtr pmt);
        [PreserveSig] int QueryPinInfo(IntPtr info);
        [PreserveSig] int QueryDirection(out int dir);
        [PreserveSig] int QueryId(out IntPtr id);
        [PreserveSig] int QueryAccept(IntPtr pmt);
        [PreserveSig] int EnumMediaTypes([MarshalAs(UnmanagedType.Interface)] out IEnumMediaTypes e);
        [PreserveSig] int QueryInternalConnections(IntPtr pins, ref int n);
        [PreserveSig] int EndOfStream();
        [PreserveSig] int BeginFlush();
        [PreserveSig] int EndFlush();
        [PreserveSig] int NewSegment(long start, long stop, double rate);
    }

    [ComImport, Guid("56a86892-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IEnumPins
    {
        [PreserveSig] int Next(int c, [Out, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.Interface, SizeParamIndex = 0)] IPin[] pins, IntPtr fetched);
        [PreserveSig] int Skip(int c);
        [PreserveSig] int Reset();
        [PreserveSig] int Clone([MarshalAs(UnmanagedType.Interface)] out IEnumPins e);
    }

    [ComImport, Guid("89c31040-846b-11ce-97d3-00aa0055595a"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IEnumMediaTypes
    {
        [PreserveSig] int Next(int c, IntPtr ppmt, IntPtr fetched);
        [PreserveSig] int Skip(int c);
        [PreserveSig] int Reset();
        [PreserveSig] int Clone([MarshalAs(UnmanagedType.Interface)] out IEnumMediaTypes e);
    }

    [ComImport, Guid("C6E13340-30AC-11d0-A18C-00A0C9118956"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAMStreamConfig
    {
        [PreserveSig] int SetFormat(IntPtr pmt);
        [PreserveSig] int GetFormat(out IntPtr ppmt);
        [PreserveSig] int GetNumberOfCapabilities(out int count, out int size);
        [PreserveSig] int GetStreamCaps(int index, out IntPtr ppmt, IntPtr scc);
    }

    [ComImport, Guid("31EFAC30-515C-11d0-A9AA-00AA0061BE93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IKsPropertySet
    {
        [PreserveSig] int Set(ref Guid set, int id, IntPtr inst, int instLen, IntPtr data, int dataLen);
        [PreserveSig] int Get(ref Guid set, int id, IntPtr inst, int instLen, IntPtr data, int dataLen, out int returned);
        [PreserveSig] int QuerySupported(ref Guid set, int id, out int support);
    }

    [ComImport, Guid("56a8689d-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMemInputPin
    {
        [PreserveSig] int GetAllocator([MarshalAs(UnmanagedType.Interface)] out IMemAllocator a);
        [PreserveSig] int NotifyAllocator([MarshalAs(UnmanagedType.Interface)] IMemAllocator a, [MarshalAs(UnmanagedType.Bool)] bool readOnly);
        [PreserveSig] int GetAllocatorRequirements(out ALLOCATOR_PROPERTIES p);
        [PreserveSig] int Receive([MarshalAs(UnmanagedType.Interface)] IMediaSample s);
        [PreserveSig] int ReceiveMultiple(IntPtr samples, int n, out int processed);
        [PreserveSig] int ReceiveCanBlock();
    }

    [ComImport, Guid("56a8689c-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMemAllocator
    {
        [PreserveSig] int SetProperties(ref ALLOCATOR_PROPERTIES req, out ALLOCATOR_PROPERTIES actual);
        [PreserveSig] int GetProperties(out ALLOCATOR_PROPERTIES p);
        [PreserveSig] int Commit();
        [PreserveSig] int Decommit();
        [PreserveSig] int GetBuffer([MarshalAs(UnmanagedType.Interface)] out IMediaSample s, IntPtr start, IntPtr end, int flags);
        [PreserveSig] int ReleaseBuffer([MarshalAs(UnmanagedType.Interface)] IMediaSample s);
    }

    [ComImport, Guid("56a8689a-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMediaSample
    {
        [PreserveSig] int GetPointer(out IntPtr p);
        [PreserveSig] int GetSize();
        [PreserveSig] int GetTime(out long start, out long end);
        [PreserveSig] int SetTime(ref long start, ref long end);
        [PreserveSig] int IsSyncPoint();
        [PreserveSig] int SetSyncPoint([MarshalAs(UnmanagedType.Bool)] bool b);
        [PreserveSig] int IsPreroll();
        [PreserveSig] int SetPreroll([MarshalAs(UnmanagedType.Bool)] bool b);
        [PreserveSig] int GetActualDataLength();
        [PreserveSig] int SetActualDataLength(int n);
        [PreserveSig] int GetMediaType(out IntPtr ppmt);
        [PreserveSig] int SetMediaType(IntPtr pmt);
        [PreserveSig] int IsDiscontinuity();
        [PreserveSig] int SetDiscontinuity([MarshalAs(UnmanagedType.Bool)] bool b);
        [PreserveSig] int GetMediaTime(out long start, out long end);
        [PreserveSig] int SetMediaTime(IntPtr start, IntPtr end);
    }

    static class Raw
    {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int NoArg(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int IntArg(IntPtr self, int v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int PtrArg(IntPtr self, IntPtr v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int GetBufferFn(IntPtr self, out IntPtr sample, IntPtr start, IntPtr end, int flags);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int GetPointerFn(IntPtr self, out IntPtr p);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int SetTimeFn(IntPtr self, ref long start, ref long end);
        public static T Call<T>(IntPtr obj, int index) where T : class
        {
            IntPtr fn = Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), index * IntPtr.Size);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(fn, typeof(T));
        }
    }

    /// <summary>RCHost 寫、這裡讀的共用記憶體。格式要跟 src\\Host\\CamFeed.cs 一致。</summary>
    sealed class Shared
    {
        public const string Name = "Local\\RemoteControlCam";
        public const int Magic = 0x4D414352, Header = 32;     // [0] 識別碼 [4] 序號（奇數＝正在寫）[8] 寬 [12] 高 [16] 最後一張的時間（UTC ticks，0＝停止）
        [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")]
        static extern void Move(IntPtr dst, IntPtr src, UIntPtr n);

        MemoryMappedFile map; MemoryMappedViewAccessor view; IntPtr p; long nextTry;
        readonly byte[] black = new byte[G.FrameBytes];
        bool hadFrame;

        public Shared() { for (int i = 0; i < black.Length; i += 2) { black[i] = 16; black[i + 1] = 128; } }

        void Open()
        {
            long now = DateTime.UtcNow.Ticks;
            if (now < nextTry) return;
            nextTry = now + 10000000;       // 每秒最多試一次
            try
            {
                map = MemoryMappedFile.OpenExisting(Name, MemoryMappedFileRights.Read);
                view = map.CreateViewAccessor(0, Header + G.FrameBytes, MemoryMappedFileAccess.Read);
                p = view.SafeMemoryMappedViewHandle.DangerousGetHandle();
                if (Marshal.ReadInt32(p, 0) != Magic || Marshal.ReadInt32(p, 8) != G.W || Marshal.ReadInt32(p, 12) != G.H) Close();
            }
            catch { Close(); }
        }

        public void Close()
        {
            p = IntPtr.Zero;
            try { if (view != null) view.Dispose(); } catch { }
            try { if (map != null) map.Dispose(); } catch { }
            view = null; map = null;
        }

        /// <summary>把目前的畫面放進 dst（至少 G.FrameBytes 大）。3 秒內沒有新畫面就放黑畫面。</summary>
        public void Fill(IntPtr dst)
        {
            if (p == IntPtr.Zero) Open();
            if (p != IntPtr.Zero)
            {
                long age = DateTime.UtcNow.Ticks - Marshal.ReadInt64(p, 16);
                if (age >= 0 && age < 30000000)
                {
                    IntPtr data = new IntPtr(p.ToInt64() + Header);
                    for (int tries = 0; tries < 3; tries++)
                    {
                        int s0 = Marshal.ReadInt32(p, 4);
                        if ((s0 & 1) != 0) { Thread.Sleep(1); continue; }
                        Move(dst, data, (UIntPtr)(uint)G.FrameBytes);
                        if (Marshal.ReadInt32(p, 4) == s0) { hadFrame = true; return; }
                    }
                    if (hadFrame) return;       // 寫的人正好在寫：這張可能有一點撕裂，下一張就好了
                }
            }
            hadFrame = false;
            Marshal.Copy(black, 0, dst, black.Length);
        }
    }

    static class MT
    {
        /// <summary>我們唯一的格式：1280x720 YUY2 每秒 30 張。配置在 CoTaskMem（呼叫的人負責釋放）。</summary>
        public static void Fill(IntPtr pmt)
        {
            VIDEOINFOHEADER v = new VIDEOINFOHEADER();
            v.dwBitRate = (uint)(G.FrameBytes * 8 * G.Fps);
            v.AvgTimePerFrame = G.Frame100ns;
            v.biSize = 40; v.biWidth = G.W; v.biHeight = G.H; v.biPlanes = 1; v.biBitCount = 16;
            v.biCompression = 0x32595559; v.biSizeImage = G.FrameBytes;
            int n = Marshal.SizeOf(typeof(VIDEOINFOHEADER));
            IntPtr fmt = Marshal.AllocCoTaskMem(n);
            Marshal.StructureToPtr(v, fmt, false);
            AM_MEDIA_TYPE m = new AM_MEDIA_TYPE();
            m.majortype = G.MEDIATYPE_Video; m.subtype = G.MEDIASUBTYPE_YUY2; m.formattype = G.FORMAT_VideoInfo;
            m.bFixedSizeSamples = 1; m.lSampleSize = (uint)G.FrameBytes; m.cbFormat = (uint)n; m.pbFormat = fmt;
            Marshal.StructureToPtr(m, pmt, false);
        }

        public static IntPtr Alloc()
        {
            IntPtr p = Marshal.AllocCoTaskMem(Marshal.SizeOf(typeof(AM_MEDIA_TYPE)));
            Fill(p);
            return p;
        }

        public static void Free(IntPtr pmt)
        {
            if (pmt == IntPtr.Zero) return;
            AM_MEDIA_TYPE m = (AM_MEDIA_TYPE)Marshal.PtrToStructure(pmt, typeof(AM_MEDIA_TYPE));
            if (m.pbFormat != IntPtr.Zero) Marshal.FreeCoTaskMem(m.pbFormat);
            Marshal.FreeCoTaskMem(pmt);
        }

        public static bool Accept(IntPtr pmt)
        {
            if (pmt == IntPtr.Zero) return true;
            AM_MEDIA_TYPE m = (AM_MEDIA_TYPE)Marshal.PtrToStructure(pmt, typeof(AM_MEDIA_TYPE));
            if (m.majortype != Guid.Empty && m.majortype != G.MEDIATYPE_Video) return false;
            if (m.subtype != Guid.Empty && m.subtype != G.MEDIASUBTYPE_YUY2) return false;
            if (m.formattype != Guid.Empty && m.formattype != G.FORMAT_VideoInfo) return false;
            if (m.formattype == G.FORMAT_VideoInfo && m.pbFormat != IntPtr.Zero && m.cbFormat >= 88)
            {
                VIDEOINFOHEADER v = (VIDEOINFOHEADER)Marshal.PtrToStructure(m.pbFormat, typeof(VIDEOINFOHEADER));
                if (v.biWidth != G.W || Math.Abs(v.biHeight) != G.H) return false;
            }
            return true;
        }
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class EnumPins : IEnumPins
    {
        readonly VCamPin pin; int pos;
        internal EnumPins(VCamPin p, int at) { pin = p; pos = at; }
        int IEnumPins.Next(int c, IPin[] pins, IntPtr fetched)
        {
            int n = 0;
            if (c > 0 && pos == 0 && pins != null && pins.Length > 0) { pins[0] = pin; pos = 1; n = 1; }
            if (fetched != IntPtr.Zero) Marshal.WriteInt32(fetched, n);
            return n == c ? G.S_OK : G.S_FALSE;
        }
        int IEnumPins.Skip(int c) { pos += c; return pos <= 1 ? G.S_OK : G.S_FALSE; }
        int IEnumPins.Reset() { pos = 0; return G.S_OK; }
        int IEnumPins.Clone(out IEnumPins e) { e = new EnumPins(pin, pos); return G.S_OK; }
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class EnumTypes : IEnumMediaTypes
    {
        int pos;
        internal EnumTypes(int at) { pos = at; }
        int IEnumMediaTypes.Next(int c, IntPtr ppmt, IntPtr fetched)
        {
            int n = 0;
            if (c > 0 && pos == 0 && ppmt != IntPtr.Zero) { Marshal.WriteIntPtr(ppmt, MT.Alloc()); pos = 1; n = 1; }
            if (fetched != IntPtr.Zero) Marshal.WriteInt32(fetched, n);
            return n == c ? G.S_OK : G.S_FALSE;
        }
        int IEnumMediaTypes.Skip(int c) { pos += c; return pos <= 1 ? G.S_OK : G.S_FALSE; }
        int IEnumMediaTypes.Reset() { pos = 0; return G.S_OK; }
        int IEnumMediaTypes.Clone(out IEnumMediaTypes e) { e = new EnumTypes(pos); return G.S_OK; }
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class VCamPin : IPin, IAMStreamConfig, IKsPropertySet
    {
        readonly VCamFilter filter;
        internal IPin peer;
        internal IntPtr input, alloc;
        internal VCamPin(VCamFilter f) { filter = f; }

        int IPin.Connect(IPin recv, IntPtr pmt)
        {
            if (recv == null) return G.E_POINTER;
            if (peer != null) return G.VFW_E_ALREADY_CONNECTED;
            if (filter.state != 0) return G.VFW_E_NOT_STOPPED;
            if (!MT.Accept(pmt)) return G.VFW_E_TYPE_NOT_ACCEPTED;
            IntPtr mine = MT.Alloc();
            try
            {
                int hr = recv.ReceiveConnection(this, mine);
                if (hr < 0) return hr;
                IMemInputPin mi = recv as IMemInputPin;
                if (mi == null) { recv.Disconnect(); return G.VFW_E_NO_ALLOCATOR; }
                IMemAllocator a;
                if (mi.GetAllocator(out a) < 0 || a == null)
                    a = (IMemAllocator)Activator.CreateInstance(Type.GetTypeFromCLSID(G.CLSID_MemoryAllocator));
                ALLOCATOR_PROPERTIES want = new ALLOCATOR_PROPERTIES { cBuffers = 2, cbBuffer = G.FrameBytes, cbAlign = 1, cbPrefix = 0 }, got;
                hr = a.SetProperties(ref want, out got);
                if (hr < 0 || got.cbBuffer < G.FrameBytes) { recv.Disconnect(); return hr < 0 ? hr : G.E_FAIL; }
                hr = mi.NotifyAllocator(a, false);
                if (hr < 0) { recv.Disconnect(); return hr; }
                peer = recv;
                input = Marshal.GetComInterfaceForObject(mi, typeof(IMemInputPin));
                alloc = Marshal.GetComInterfaceForObject(a, typeof(IMemAllocator));
                return G.S_OK;
            }
            finally { MT.Free(mine); }
        }

        int IPin.ReceiveConnection(IPin conn, IntPtr pmt) { return G.E_UNEXPECTED; }

        int IPin.Disconnect()
        {
            if (filter.state != 0) return G.VFW_E_NOT_STOPPED;
            if (peer == null) return G.S_FALSE;
            peer = null;
            if (input != IntPtr.Zero) { Marshal.Release(input); input = IntPtr.Zero; }
            if (alloc != IntPtr.Zero) { Marshal.Release(alloc); alloc = IntPtr.Zero; }
            return G.S_OK;
        }

        int IPin.ConnectedTo(out IPin pin) { pin = peer; return peer == null ? G.VFW_E_NOT_CONNECTED : G.S_OK; }

        int IPin.ConnectionMediaType(IntPtr pmt)
        {
            if (pmt == IntPtr.Zero) return G.E_POINTER;
            if (peer == null) return G.VFW_E_NOT_CONNECTED;
            MT.Fill(pmt);
            return G.S_OK;
        }

        int IPin.QueryPinInfo(IntPtr info)
        {
            if (info == IntPtr.Zero) return G.E_POINTER;
            // PIN_INFO { IBaseFilter* pFilter; PIN_DIRECTION dir; WCHAR achName[128]; }
            Marshal.WriteIntPtr(info, Marshal.GetComInterfaceForObject(filter, typeof(IBaseFilter)));
            Marshal.WriteInt32(info, IntPtr.Size, 1);
            WriteName(new IntPtr(info.ToInt64() + IntPtr.Size + 4), "Capture");
            return G.S_OK;
        }

        internal static void WriteName(IntPtr at, string s)
        {
            for (int i = 0; i < 128; i++) Marshal.WriteInt16(at, i * 2, i < s.Length && i < 127 ? (short)s[i] : (short)0);
        }

        int IPin.QueryDirection(out int dir) { dir = 1; return G.S_OK; }   // PINDIR_OUTPUT
        int IPin.QueryId(out IntPtr id) { id = Marshal.StringToCoTaskMemUni("Capture"); return G.S_OK; }
        int IPin.QueryAccept(IntPtr pmt) { return MT.Accept(pmt) ? G.S_OK : G.S_FALSE; }
        int IPin.EnumMediaTypes(out IEnumMediaTypes e) { e = new EnumTypes(0); return G.S_OK; }
        int IPin.QueryInternalConnections(IntPtr pins, ref int n) { return G.E_NOTIMPL; }
        int IPin.EndOfStream() { return G.E_UNEXPECTED; }
        int IPin.BeginFlush() { return G.E_UNEXPECTED; }
        int IPin.EndFlush() { return G.E_UNEXPECTED; }
        int IPin.NewSegment(long start, long stop, double rate) { return G.S_OK; }

        int IAMStreamConfig.SetFormat(IntPtr pmt) { return MT.Accept(pmt) ? G.S_OK : G.VFW_E_TYPE_NOT_ACCEPTED; }
        int IAMStreamConfig.GetFormat(out IntPtr ppmt) { ppmt = MT.Alloc(); return G.S_OK; }
        int IAMStreamConfig.GetNumberOfCapabilities(out int count, out int size) { count = 1; size = 128; return G.S_OK; }
        int IAMStreamConfig.GetStreamCaps(int index, out IntPtr ppmt, IntPtr scc)
        {
            ppmt = IntPtr.Zero;
            if (index != 0) return G.S_FALSE;
            ppmt = MT.Alloc();
            if (scc != IntPtr.Zero)
            {
                // VIDEO_STREAM_CONFIG_CAPS（128 bytes）：只有一種大小、一種速度
                for (int i = 0; i < 128; i += 4) Marshal.WriteInt32(scc, i, 0);
                Marshal.Copy(G.FORMAT_VideoInfo.ToByteArray(), 0, scc, 16);
                int[] sizes = { 20, 28, 36, 60, 68 };       // InputSize, MinCroppingSize, MaxCroppingSize, MinOutputSize, MaxOutputSize
                foreach (int o in sizes) { Marshal.WriteInt32(scc, o, G.W); Marshal.WriteInt32(scc, o + 4, G.H); }
                Marshal.WriteInt32(scc, 44, 1); Marshal.WriteInt32(scc, 48, 1); Marshal.WriteInt32(scc, 52, 1); Marshal.WriteInt32(scc, 56, 1);
                Marshal.WriteInt64(scc, 104, G.Frame100ns); Marshal.WriteInt64(scc, 112, G.Frame100ns);
                Marshal.WriteInt32(scc, 120, G.FrameBytes * 8 * G.Fps); Marshal.WriteInt32(scc, 124, G.FrameBytes * 8 * G.Fps);
            }
            return G.S_OK;
        }

        int IKsPropertySet.Set(ref Guid set, int id, IntPtr inst, int instLen, IntPtr data, int dataLen) { return G.E_NOTIMPL; }
        int IKsPropertySet.Get(ref Guid set, int id, IntPtr inst, int instLen, IntPtr data, int dataLen, out int returned)
        {
            returned = 16;
            if (set != G.AMPROPSETID_Pin) return G.E_PROP_SET_UNSUPPORTED;
            if (id != 0) return G.E_PROP_ID_UNSUPPORTED;
            if (data == IntPtr.Zero) return G.S_OK;
            if (dataLen < 16) return G.E_UNEXPECTED;
            Marshal.Copy(G.PIN_CATEGORY_CAPTURE.ToByteArray(), 0, data, 16);
            return G.S_OK;
        }
        int IKsPropertySet.QuerySupported(ref Guid set, int id, out int support)
        {
            support = 0;
            if (set != G.AMPROPSETID_Pin) return G.E_PROP_SET_UNSUPPORTED;
            if (id != 0) return G.E_PROP_ID_UNSUPPORTED;
            support = 1;    // KSPROPERTY_SUPPORT_GET
            return G.S_OK;
        }
    }

    [ComVisible(true), Guid("B1E6F3A2-6C47-4D0E-9F21-5A8C3D7E4B90"), ClassInterface(ClassInterfaceType.None), ProgId("RemoteControl.Camera")]
    public sealed class VCamFilter : IBaseFilter, IMediaFilter
    {
        internal volatile int state;        // 0 停止、1 暫停、2 執行
        readonly VCamPin pin;
        IntPtr graph;                       // 不加參考計數（不然會互相抓住，永遠不會釋放）
        string name = "RemoteControl Camera";
        Thread worker; volatile bool stop;
        int frames, lastHr;

        public VCamFilter() { pin = new VCamPin(this); Trace("created in process " + System.Diagnostics.Process.GetCurrentProcess().ProcessName); }

        static void Trace(string s)
        {
            try { string p = Environment.GetEnvironmentVariable("RCVCAM_LOG"); if (!string.IsNullOrEmpty(p)) File.AppendAllText(p, DateTime.Now.ToString("HH:mm:ss.fff ") + s + "\r\n"); } catch { }
        }

        public int GetClassID(out Guid clsid) { clsid = typeof(VCamFilter).GUID; return G.S_OK; }

        public int Stop()
        {
            lock (this)
            {
                if (state == 0) return G.S_OK;
                stop = true;
                if (pin.alloc != IntPtr.Zero) Raw.Call<Raw.NoArg>(pin.alloc, 6)(pin.alloc);    // Decommit
                if (worker != null) { worker.Join(3000); worker = null; }
                state = 0;
                Trace("stopped, frames delivered " + frames + ", last hr 0x" + lastHr.ToString("X8"));
            }
            return G.S_OK;
        }

        public int Pause()
        {
            lock (this)
            {
                if (state == 0) StartWorker();
                state = 1;
            }
            return G.S_OK;
        }

        public int Run(long tStart)
        {
            lock (this)
            {
                if (state == 0) StartWorker();
                state = 2;
            }
            return G.S_OK;
        }

        void StartWorker()
        {
            if (pin.input == IntPtr.Zero || pin.alloc == IntPtr.Zero) return;
            stop = false; frames = 0;
            int hr = Raw.Call<Raw.NoArg>(pin.alloc, 5)(pin.alloc);     // Commit
            Trace("start, commit hr 0x" + hr.ToString("X8"));
            worker = new Thread(delegate () { try { Push(); } catch (Exception ex) { Trace("push failed: " + ex.GetType().Name + " " + ex.Message + " at " + ex.StackTrace); } });
            worker.IsBackground = true;
            worker.Start();
        }

        void Push()
        {
            Shared shared = new Shared();
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            long n = 0;
            while (!stop)
            {
                if (state != 2) { Thread.Sleep(5); if (state == 1 && n > 0) continue; }
                IntPtr s;
                int hr = Raw.Call<Raw.GetBufferFn>(pin.alloc, 7)(pin.alloc, out s, IntPtr.Zero, IntPtr.Zero, 0);
                if (hr < 0 || s == IntPtr.Zero) { lastHr = hr; if (stop) break; Thread.Sleep(5); continue; }
                try
                {
                    IntPtr p;
                    Raw.Call<Raw.GetPointerFn>(s, 3)(s, out p);
                    if (p == IntPtr.Zero || Raw.Call<Raw.NoArg>(s, 4)(s) < G.FrameBytes) { lastHr = G.E_FAIL; break; }   // GetSize
                    shared.Fill(p);
                    Raw.Call<Raw.IntArg>(s, 12)(s, G.FrameBytes);                                      // SetActualDataLength
                    long t0 = n * G.Frame100ns, t1 = t0 + G.Frame100ns;
                    Raw.Call<Raw.SetTimeFn>(s, 6)(s, ref t0, ref t1);
                    Raw.Call<Raw.IntArg>(s, 8)(s, 1);                                                  // SetSyncPoint
                    Raw.Call<Raw.IntArg>(s, 16)(s, n == 0 ? 1 : 0);                                    // SetDiscontinuity
                    hr = Raw.Call<Raw.PtrArg>(pin.input, 6)(pin.input, s);                             // Receive
                    lastHr = hr;
                    if (hr == 0) frames++;
                }
                finally { Marshal.Release(s); }
                if (hr != 0) { if (stop) break; Thread.Sleep(5); }
                n++;
                long due = n * 1000 / G.Fps - sw.ElapsedMilliseconds;
                if (due > 0) Thread.Sleep((int)due);
            }
            shared.Close();
        }

        public int GetState(int ms, out int st) { st = state; return G.S_OK; }
        public int SetSyncSource(IntPtr clock) { return G.S_OK; }
        public int GetSyncSource(out IntPtr clock) { clock = IntPtr.Zero; return G.S_OK; }
        public int EnumPins(out IEnumPins e) { e = new EnumPins(pin, 0); return G.S_OK; }
        public int FindPin(string id, out IPin p) { p = id == "Capture" ? pin : null; return p != null ? G.S_OK : G.VFW_E_NOT_FOUND; }

        public int QueryFilterInfo(IntPtr info)
        {
            if (info == IntPtr.Zero) return G.E_POINTER;
            // FILTER_INFO { WCHAR achName[128]; IFilterGraph* pGraph; }
            VCamPin.WriteName(info, name);
            if (graph != IntPtr.Zero) Marshal.AddRef(graph);
            Marshal.WriteIntPtr(info, 256, graph);
            return G.S_OK;
        }

        public int JoinFilterGraph(IntPtr g, string n) { graph = g; if (n != null) name = n; return G.S_OK; }
        public int QueryVendorInfo(out IntPtr vendor) { vendor = IntPtr.Zero; return G.E_NOTIMPL; }
    }
}
