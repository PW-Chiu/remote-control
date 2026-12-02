// 把 Windows 游標轉成含透明度的 PNG，傳給控制端自己畫。
// 黑白反相的游標（例如文字輸入的 I 形）沒辦法用透明度表示：改畫成黑色加白邊，在深色、淺色背景都看得到。
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace RemoteControl
{
    static class CursorImage
    {
        [StructLayout(LayoutKind.Sequential)]
        struct ICONINFO { public bool fIcon; public int xHotspot, yHotspot; public IntPtr hbmMask, hbmColor; }
        [StructLayout(LayoutKind.Sequential)]
        struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }
        [DllImport("user32.dll")] static extern bool GetIconInfo(IntPtr h, out ICONINFO ii);
        [DllImport("gdi32.dll")] static extern int GetObject(IntPtr h, int size, out BITMAP bm);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
        [DllImport("user32.dll")] static extern bool DrawIconEx(IntPtr hdc, int x, int y, IntPtr icon, int w, int h, int step, IntPtr brush, int flags);

        /// <summary>產生 CursorShape 訊息；失敗回傳 null。</summary>
        public static byte[] Message(IntPtr cursor) { return Message(cursor, 1); }

        /// <summary>div = 2：畫面以一半解析度傳送時，游標也縮一半。</summary>
        public static byte[] Message(IntPtr cursor, int div)
        {
            try
            {
                ICONINFO ii;
                if (!GetIconInfo(cursor, out ii)) return null;
                int w, h;
                try
                {
                    BITMAP bm;
                    IntPtr sizeFrom = ii.hbmColor != IntPtr.Zero ? ii.hbmColor : ii.hbmMask;
                    if (GetObject(sizeFrom, Marshal.SizeOf(typeof(BITMAP)), out bm) == 0) return null;
                    w = bm.bmWidth; h = ii.hbmColor != IntPtr.Zero ? bm.bmHeight : bm.bmHeight / 2;
                }
                finally
                {
                    if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
                    if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
                }
                if (w <= 0 || h <= 0 || w > 256 || h > 256) return null;

                int[] onBlack = Render(cursor, w, h, Color.Black), onWhite = Render(cursor, w, h, Color.White);
                int[] argb = new int[w * h];
                bool[] inv = new bool[w * h];
                for (int i = 0; i < argb.Length; i++)
                {
                    int b = onBlack[i], wt = onWhite[i];
                    int br = (b >> 16) & 255, bg = (b >> 8) & 255, bb = b & 255;
                    int wr = (wt >> 16) & 255, wg = (wt >> 8) & 255, wb = wt & 255;
                    int diff = ((wr - br) + (wg - bg) + (wb - bb)) / 3;     // 透明的地方：白底 - 黑底 = 255
                    if (diff < -64) { inv[i] = true; argb[i] = unchecked((int)0xFF000000); continue; }   // 反相
                    int a = 255 - Math.Max(0, diff);
                    if (a <= 0) { argb[i] = 0; continue; }
                    int r = Math.Min(255, br * 255 / a), g = Math.Min(255, bg * 255 / a), bl = Math.Min(255, bb * 255 / a);
                    argb[i] = (a << 24) | (r << 16) | (g << 8) | bl;
                }
                // 反相的部分加白邊
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int i = y * w + x;
                        if (argb[i] != 0) continue;
                        if ((x > 0 && inv[i - 1]) || (x < w - 1 && inv[i + 1]) || (y > 0 && inv[i - w]) || (y < h - 1 && inv[i + w]))
                            argb[i] = unchecked((int)0xFFFFFFFF);
                    }

                byte[] png;
                int ow = w, oh = h;
                using (Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
                {
                    BitmapData d = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                    for (int y = 0; y < h; y++) Marshal.Copy(argb, y * w, d.Scan0 + y * d.Stride, w);
                    bmp.UnlockBits(d);
                    Bitmap outBmp = bmp;
                    if (div > 1)
                    {
                        ow = Math.Max(1, (w + div - 1) / div); oh = Math.Max(1, (h + div - 1) / div);
                        outBmp = new Bitmap(ow, oh, PixelFormat.Format32bppArgb);
                        using (Graphics g = Graphics.FromImage(outBmp))
                        {
                            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                            g.DrawImage(bmp, new Rectangle(0, 0, ow, oh));
                        }
                    }
                    try { using (MemoryStream ms = new MemoryStream()) { outBmp.Save(ms, ImageFormat.Png); png = ms.ToArray(); } }
                    finally { if (outBmp != bmp) outBmp.Dispose(); }
                }
                w = ow; h = oh;
                int hx = ii.xHotspot / div, hy = ii.yHotspot / div;
                return Msg.Build(Proto.CursorShape, delegate (BinaryWriter wr)
                {
                    wr.Write(hx); wr.Write(hy); wr.Write(w); wr.Write(h); wr.Write(png.Length); wr.Write(png);
                });
            }
            catch { return null; }
        }

        static int[] Render(IntPtr cursor, int w, int h, Color bg)
        {
            using (Bitmap b = new Bitmap(w, h, PixelFormat.Format32bppRgb))
            {
                using (Graphics g = Graphics.FromImage(b))
                {
                    g.Clear(bg);
                    IntPtr hdc = g.GetHdc();
                    try { DrawIconEx(hdc, 0, 0, cursor, w, h, 0, IntPtr.Zero, 3); }
                    finally { g.ReleaseHdc(hdc); }
                }
                int[] px = new int[w * h];
                BitmapData d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                for (int y = 0; y < h; y++) Marshal.Copy(d.Scan0 + y * d.Stride, px, y * w, w);
                b.UnlockBits(d);
                return px;
            }
        }
    }
}
