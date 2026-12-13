// 用 Direct2D（顯示卡）把遠端畫面縮放並畫到視窗上：原本用 GDI+ 在 CPU 上縮放整張畫面，
// 畫面大或變動多時每張要幾十 ms，張數會掉到個位數。改成只把有變動的區域上傳到顯示卡，
// 縮放與顯示都由顯示卡做。不支援時（例如遠端桌面裡、驅動程式問題）呼叫端改回原本的方式。
// 不用任何外部函式庫，直接呼叫 COM 的函式表（vtable），跟 Dxgi.cs 一樣。
using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace RemoteControl
{
    sealed class D2DView : IDisposable
    {
        static IntPtr Fn(IntPtr obj, int index) { return Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), index * IntPtr.Size); }
        static T Call<T>(IntPtr obj, int index) where T : class { return (T)(object)Marshal.GetDelegateForFunctionPointer(Fn(obj, index), typeof(T)); }
        static void Release(ref IntPtr p) { if (p != IntPtr.Zero) { Marshal.Release(p); p = IntPtr.Zero; } }

        [StructLayout(LayoutKind.Sequential)] struct PIXEL_FORMAT { public uint format, alphaMode; }
        [StructLayout(LayoutKind.Sequential)] struct RT_PROPS { public int type; public PIXEL_FORMAT pf; public float dpiX, dpiY; public int usage, minLevel; }
        [StructLayout(LayoutKind.Sequential)] struct HWND_PROPS { public IntPtr hwnd; public uint w, h; public int present; }
        [StructLayout(LayoutKind.Sequential)] struct BMP_PROPS { public PIXEL_FORMAT pf; public float dpiX, dpiY; }
        [StructLayout(LayoutKind.Sequential)] struct RECT_F { public float l, t, r, b; }
        [StructLayout(LayoutKind.Sequential)] struct RECT_U { public uint l, t, r, b; }
        [StructLayout(LayoutKind.Sequential)] struct SIZE_U { public uint w, h; }
        [StructLayout(LayoutKind.Sequential)] struct COLOR_F { public float r, g, b, a; }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void DrawBitmap1Fn(IntPtr self, IntPtr bmp, ref RECT_F dst, float opacity, int interp, IntPtr srcRect, IntPtr perspective);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateHwndRtFn(IntPtr self, ref RT_PROPS rt, ref HWND_PROPS hw, out IntPtr target);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateBitmapFn(IntPtr self, SIZE_U size, IntPtr src, uint pitch, ref BMP_PROPS props, out IntPtr bmp);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CopyFromMemoryFn(IntPtr self, ref RECT_U dst, IntPtr src, uint pitch);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void DrawBitmapFn(IntPtr self, IntPtr bmp, ref RECT_F dst, float opacity, int interp, IntPtr srcRect);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void ClearFn(IntPtr self, ref COLOR_F c);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void BeginDrawFn(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int EndDrawFn(IntPtr self, IntPtr tag1, IntPtr tag2);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ResizeFn(IntPtr self, ref SIZE_U size);

        // ID2D1Factory / ID2D1RenderTarget / ID2D1HwndRenderTarget / ID2D1Bitmap 的 vtable 位置
        const int F_CreateHwndRenderTarget = 14;
        const int RT_CreateBitmap = 4, RT_DrawBitmap = 26, RT_Clear = 47, RT_BeginDraw = 48, RT_EndDraw = 49, HRT_Resize = 58;
        const int BMP_CopyFromMemory = 10;
        const int DC_DrawBitmap = 85;           // ID2D1DeviceContext::DrawBitmap（可用高品質放大）
        const int INTERP_HIGH_QUALITY_CUBIC = 5;
        static Guid IID_ID2D1DeviceContext = new Guid("e8f7fe7a-191c-466d-ad95-975678bda998");
        const int D2DERR_RECREATE_TARGET = unchecked((int)0x8899000C);
        const uint DXGI_FORMAT_B8G8R8A8_UNORM = 87, ALPHA_IGNORE = 3;

        [DllImport("d2d1.dll")] static extern int D2D1CreateFactory(int type, ref Guid iid, IntPtr options, out IntPtr factory);
        static Guid IID_ID2D1Factory = new Guid("06152247-6f50-465a-9245-118bfd3b6007");

        IntPtr factory, target, bitmap, dc;

        /// <summary>放大時用高品質（三次）演算法，比一般的雙線性清楚</summary>
        public bool HighQualityScaling { get { return dc != IntPtr.Zero; } }
        IntPtr hwnd;
        Size targetSize, bitmapSize;

        public D2DView()
        {
            int hr = D2D1CreateFactory(0, ref IID_ID2D1Factory, IntPtr.Zero, out factory);   // 單執行緒（只在 UI 執行緒用）
            if (hr < 0) throw new Exception("D2D1CreateFactory 0x" + hr.ToString("X8"));
        }

        /// <summary>這張畫面還沒傳到顯示卡（剛建立或重建）：呼叫端要整張上傳。</summary>
        public bool NeedsFullUpload { get { return bitmap == IntPtr.Zero; } }

        void EnsureTarget(IntPtr hw, Size size)
        {
            if (target != IntPtr.Zero && hw == hwnd)
            {
                if (size != targetSize)
                {
                    SIZE_U s = new SIZE_U { w = (uint)size.Width, h = (uint)size.Height };
                    Call<ResizeFn>(target, HRT_Resize)(target, ref s);
                    targetSize = size;
                }
                return;
            }
            DropTarget();
            RT_PROPS rt = new RT_PROPS { pf = new PIXEL_FORMAT { format = DXGI_FORMAT_B8G8R8A8_UNORM, alphaMode = ALPHA_IGNORE }, dpiX = 96, dpiY = 96 };
            HWND_PROPS hp = new HWND_PROPS { hwnd = hw, w = (uint)size.Width, h = (uint)size.Height, present = 2 };   // 立即顯示，不等螢幕更新（不卡住 UI）
            int hr = Call<CreateHwndRtFn>(factory, F_CreateHwndRenderTarget)(factory, ref rt, ref hp, out target);
            if (hr < 0) throw new Exception("CreateHwndRenderTarget 0x" + hr.ToString("X8"));
            IntPtr d;
            if (Marshal.QueryInterface(target, ref IID_ID2D1DeviceContext, out d) >= 0) dc = d;   // Windows 8 以後才有
            hwnd = hw;
            targetSize = size;
        }

        /// <summary>把畫面（BGRA）的 area 區域上傳到顯示卡。bits 指向畫面左上角。</summary>
        public void Upload(IntPtr hw, Size viewSize, int w, int h, Rectangle area, IntPtr bits, int stride)
        {
            EnsureTarget(hw, viewSize);
            if (bitmap == IntPtr.Zero || bitmapSize.Width != w || bitmapSize.Height != h)
            {
                Release(ref bitmap);
                BMP_PROPS bp = new BMP_PROPS { pf = new PIXEL_FORMAT { format = DXGI_FORMAT_B8G8R8A8_UNORM, alphaMode = ALPHA_IGNORE }, dpiX = 96, dpiY = 96 };
                int hr = Call<CreateBitmapFn>(target, RT_CreateBitmap)(target, new SIZE_U { w = (uint)w, h = (uint)h }, bits, (uint)stride, ref bp, out bitmap);
                if (hr < 0) throw new Exception("CreateBitmap 0x" + hr.ToString("X8"));
                bitmapSize = new Size(w, h);
                return;
            }
            area.Intersect(new Rectangle(0, 0, w, h));
            if (area.IsEmpty) return;
            RECT_U r = new RECT_U { l = (uint)area.Left, t = (uint)area.Top, r = (uint)area.Right, b = (uint)area.Bottom };
            IntPtr src = new IntPtr(bits.ToInt64() + (long)area.Top * stride + area.Left * 4);
            int hr2 = Call<CopyFromMemoryFn>(bitmap, BMP_CopyFromMemory)(bitmap, ref r, src, (uint)stride);
            if (hr2 < 0) throw new Exception("CopyFromMemory 0x" + hr2.ToString("X8"));
        }

        /// <summary>畫到視窗：dest 以外塗黑。回傳 false 表示顯示卡狀態重設了，要整張重新上傳再畫。</summary>
        public bool Draw(IntPtr hw, Size viewSize, Rectangle dest)
        {
            EnsureTarget(hw, viewSize);
            Call<BeginDrawFn>(target, RT_BeginDraw)(target);
            COLOR_F black = new COLOR_F { a = 1 };
            Call<ClearFn>(target, RT_Clear)(target, ref black);
            if (bitmap != IntPtr.Zero)
            {
                RECT_F d = new RECT_F { l = dest.Left, t = dest.Top, r = dest.Right, b = dest.Bottom };
                bool oneToOne = dest.Width == bitmapSize.Width && dest.Height == bitmapSize.Height;
                if (!oneToOne && dc != IntPtr.Zero)
                    Call<DrawBitmap1Fn>(dc, DC_DrawBitmap)(dc, bitmap, ref d, 1f, INTERP_HIGH_QUALITY_CUBIC, IntPtr.Zero, IntPtr.Zero);
                else
                    Call<DrawBitmapFn>(target, RT_DrawBitmap)(target, bitmap, ref d, 1f, oneToOne ? 0 : 1, IntPtr.Zero);
            }
            int hr = Call<EndDrawFn>(target, RT_EndDraw)(target, IntPtr.Zero, IntPtr.Zero);
            if (hr == D2DERR_RECREATE_TARGET) { DropTarget(); return false; }
            if (hr < 0) throw new Exception("EndDraw 0x" + hr.ToString("X8"));
            return true;
        }

        void DropTarget()
        {
            Release(ref bitmap);
            Release(ref dc);
            Release(ref target);
            hwnd = IntPtr.Zero;
        }

        public void Dispose()
        {
            DropTarget();
            Release(ref factory);
        }
    }
}
