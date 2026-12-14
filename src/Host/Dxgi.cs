// 用 DXGI Desktop Duplication（顯示卡）擷取畫面：比 GDI 的 CopyFromScreen 快很多（5080 上 55ms → 幾 ms），
// 而且畫面沒變時不會醒來，閒置時幾乎不吃 CPU。不用任何外部函式庫，直接呼叫 COM 的函式表（vtable）。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;

namespace RemoteControl
{
    sealed class DxgiCapture : IDisposable
    {
        // ---- COM 小工具：依 vtable 索引呼叫 ----
        static IntPtr Fn(IntPtr obj, int index) { return Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), index * IntPtr.Size); }
        static T Call<T>(IntPtr obj, int index) where T : class { return (T)(object)Marshal.GetDelegateForFunctionPointer(Fn(obj, index), typeof(T)); }
        static void Release(ref IntPtr p) { if (p != IntPtr.Zero) { Marshal.Release(p); p = IntPtr.Zero; } }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int EnumFn(IntPtr self, uint i, out IntPtr result);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int OutGetDescFn(IntPtr self, out OUTPUT_DESC d);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int DuplicateFn(IntPtr self, IntPtr device, out IntPtr dupl);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int AcquireFn(IntPtr self, uint timeoutMs, out FRAME_INFO info, out IntPtr resource);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ReleaseFrameFn(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateTex2DFn(IntPtr self, ref TEX2D_DESC d, IntPtr init, out IntPtr tex);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void CopyResourceFn(IntPtr self, IntPtr dst, IntPtr src);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int MapFn(IntPtr self, IntPtr res, uint sub, int type, uint flags, out MAPPED m);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void UnmapFn(IntPtr self, IntPtr res, uint sub);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct OUTPUT_DESC
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            public int Left, Top, Right, Bottom;
            public int AttachedToDesktop;
            public int Rotation;
            public IntPtr Monitor;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct FRAME_INFO
        {
            public long LastPresentTime, LastMouseUpdateTime;
            public uint AccumulatedFrames;
            public int RectsCoalesced, ProtectedContentMaskedOut;
            public int PointerX, PointerY, PointerVisible;
            public uint TotalMetadataBufferSize, PointerShapeBufferSize;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct TEX2D_DESC
        {
            public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CPUAccessFlags, MiscFlags;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct MAPPED { public IntPtr pData; public uint RowPitch, DepthPitch; }

        [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);
        [DllImport("d3d11.dll")]
        static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr levels, uint nLevels,
            uint sdk, out IntPtr device, out int level, out IntPtr context);

        static Guid IID_IDXGIFactory1 = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        static Guid IID_IDXGIOutput1 = new Guid("00cddea8-939b-4b83-a340-a685226666cc");
        static Guid IID_ID3D11Texture2D = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
        const int WAIT_TIMEOUT = unchecked((int)0x887A0027);

        class Output
        {
            public IntPtr Device, Context, Dupl, Staging;
            public Rectangle Bounds;        // 在虛擬螢幕上的位置
            public bool HasImage;
        }
        readonly List<Output> outs = new List<Output>();
        readonly List<IntPtr> devices = new List<IntPtr>();
        public readonly Rectangle Screen;

        /// <summary>建立擷取。失敗（不支援、旋轉螢幕、安全桌面…）時丟出例外，呼叫端改用 GDI。</summary>
        public DxgiCapture(Rectangle virtualScreen)
        {
            Screen = virtualScreen;
            IntPtr factory;
            Check(CreateDXGIFactory1(ref IID_IDXGIFactory1, out factory), "CreateDXGIFactory1");
            try
            {
                for (uint a = 0; ; a++)
                {
                    IntPtr adapter;
                    if (Call<EnumFn>(factory, 12)(factory, a, out adapter) != 0) break;      // EnumAdapters1
                    try { AddAdapter(adapter); }
                    finally { Release(ref adapter); }
                }
                // 每個像素都要有螢幕負責，否則（例如有螢幕抓不到）改用 GDI
                long area = 0;
                foreach (Output o in outs) { Rectangle r = Rectangle.Intersect(o.Bounds, Screen); area += (long)r.Width * r.Height; }
                if (outs.Count == 0 || area < (long)Screen.Width * Screen.Height)
                    throw new InvalidOperationException("有螢幕無法用 DXGI 擷取");
                foreach (Output o in outs)
                    if (!Screen.Contains(o.Bounds)) throw new InvalidOperationException("螢幕範圍不符");
            }
            catch { Dispose(); throw; }
            finally { Release(ref factory); }
        }

        void AddAdapter(IntPtr adapter)
        {
            IntPtr device = IntPtr.Zero, context = IntPtr.Zero;
            for (uint o = 0; ; o++)
            {
                IntPtr output;
                if (Call<EnumFn>(adapter, 7)(adapter, o, out output) != 0) break;          // EnumOutputs
                try
                {
                    OUTPUT_DESC d;
                    Check(Call<OutGetDescFn>(output, 7)(output, out d), "GetDesc");
                    if (d.AttachedToDesktop == 0) continue;
                    if (d.Rotation > 1) throw new NotSupportedException("螢幕有旋轉");
                    Rectangle b = Rectangle.FromLTRB(d.Left, d.Top, d.Right, d.Bottom);
                    if (!Screen.IntersectsWith(b)) continue;
                    if (device == IntPtr.Zero)
                    {
                        int level;
                        Check(D3D11CreateDevice(adapter, 0, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out device, out level, out context), "D3D11CreateDevice");
                        devices.Add(device); devices.Add(context);
                    }
                    IntPtr out1;
                    Check(Marshal.QueryInterface(output, ref IID_IDXGIOutput1, out out1), "IDXGIOutput1");
                    IntPtr dupl;
                    int hr;
                    try { hr = Call<DuplicateFn>(out1, 22)(out1, device, out dupl); }                 // DuplicateOutput
                    finally { Release(ref out1); }
                    Check(hr, "DuplicateOutput");

                    Output x = new Output();
                    x.Device = device; x.Context = context; x.Dupl = dupl; x.Bounds = b;
                    TEX2D_DESC t = new TEX2D_DESC();
                    t.Width = (uint)b.Width; t.Height = (uint)b.Height; t.MipLevels = 1; t.ArraySize = 1;
                    t.Format = 87; t.SampleCount = 1; t.Usage = 3; t.CPUAccessFlags = 0x20000;          // B8G8R8A8, STAGING, CPU READ
                    hr = Call<CreateTex2DFn>(device, 5)(device, ref t, IntPtr.Zero, out x.Staging);
                    outs.Add(x);
                    Check(hr, "CreateTexture2D");
                }
                finally { Release(ref output); }
            }
        }

        static void Check(int hr, string what)
        {
            if (hr < 0) throw new System.ComponentModel.Win32Exception(hr, what + " 失敗 0x" + hr.ToString("X8"));
        }

        /// <summary>累計漏掉幾張（畫面更新太快，來不及每張都抓）</summary>
        public int Missed;
        /// <summary>最新那張畫面出現在螢幕上的時間（QueryPerformanceCounter 的值）</summary>
        public long LastPresentQpc;
        /// <summary>上一次 Capture 等新畫面等了多久</summary>
        public int WaitedMs;

        /// <summary>
        /// 等最多 timeoutMs 毫秒，把有變動的螢幕複製到 dest（虛擬螢幕大小、每列 Screen.Width 個像素）。
        /// 回傳 true 表示畫面有更新。擷取失效（解析度改變、切到安全桌面）時丟出例外。
        /// </summary>
        public bool Capture(int[] dest, int timeoutMs)
        {
            bool any = false;
            for (int i = 0; i < outs.Count; i++)
            {
                Output o = outs[i];
                FRAME_INFO info; IntPtr res;
                long w0 = i == 0 ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                int hr = Call<AcquireFn>(o.Dupl, 8)(o.Dupl, (uint)(i == 0 ? timeoutMs : 0), out info, out res);   // AcquireNextFrame
                if (i == 0) WaitedMs = (int)((System.Diagnostics.Stopwatch.GetTimestamp() - w0) * 1000 / System.Diagnostics.Stopwatch.Frequency);
                if (hr == WAIT_TIMEOUT) continue;
                Check(hr, "AcquireNextFrame");
                try
                {
                    // 只有滑鼠動、或剛開始還沒有畫面（第一張是全黑）：不複製
                    if (info.LastPresentTime == 0) continue;
                    // 兩次擷取之間畫面更新了不只一次：中間那幾張沒抓到（影片會看起來跳一下）
                    if (i == 0 && info.AccumulatedFrames > 1) Missed += (int)info.AccumulatedFrames - 1;
                    if (info.LastPresentTime > LastPresentQpc) LastPresentQpc = info.LastPresentTime;
                    IntPtr tex;
                    Check(Marshal.QueryInterface(res, ref IID_ID3D11Texture2D, out tex), "ID3D11Texture2D");
                    try { Call<CopyResourceFn>(o.Context, 47)(o.Context, o.Staging, tex); }
                    finally { Release(ref tex); }
                }
                finally
                {
                    Release(ref res);
                    Call<ReleaseFrameFn>(o.Dupl, 14)(o.Dupl);
                }

                MAPPED m;
                Check(Call<MapFn>(o.Context, 14)(o.Context, o.Staging, 0, 1, 0, out m), "Map");
                try
                {
                    int W = Screen.Width;
                    int x0 = o.Bounds.Left - Screen.Left, y0 = o.Bounds.Top - Screen.Top;
                    for (int y = 0; y < o.Bounds.Height; y++)
                        Marshal.Copy(m.pData + y * (int)m.RowPitch, dest, (y0 + y) * W + x0, o.Bounds.Width);
                }
                finally { Call<UnmapFn>(o.Context, 15)(o.Context, o.Staging, 0); }
                o.HasImage = true;
                any = true;
            }
            return any;
        }

        public void Dispose()
        {
            foreach (Output o in outs) { Release(ref o.Staging); Release(ref o.Dupl); }
            outs.Clear();
            for (int i = devices.Count - 1; i >= 0; i--) { IntPtr p = devices[i]; Release(ref p); }
            devices.Clear();
        }
    }
}
