// 找出遠端「正在輸入的位置」：網頁版打開鍵盤時，iPad 會把這個位置捲到鍵盤上方。
// 1) 系統插入點（GetGUIThreadInfo）：記事本、Office、Chrome、Edge 等大多會提供
// 2) 找不到時用 UI Automation 取得目前焦點的輸入框範圍
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace RemoteControl
{
    static class Caret
    {
        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int left, top, right, bottom; }
        [StructLayout(LayoutKind.Sequential)]
        struct POINT { public int x, y; }
        [StructLayout(LayoutKind.Sequential)]
        struct GUITHREADINFO
        {
            public int cbSize, flags;
            public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret;
            public RECT rcCaret;
        }
        [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(int threadId, ref GUITHREADINFO gi);
        [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h, ref POINT p);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);

        static int uiaTick;

        /// <summary>回傳螢幕座標；不知道時回傳 Rectangle.Empty。</summary>
        public static Rectangle Find(Rectangle screen)
        {
            GUITHREADINFO gi = new GUITHREADINFO();
            gi.cbSize = Marshal.SizeOf(typeof(GUITHREADINFO));
            if (GetGUIThreadInfo(0, ref gi) && gi.hwndCaret != IntPtr.Zero && IsWindowVisible(gi.hwndCaret))
            {
                int h = gi.rcCaret.bottom - gi.rcCaret.top;
                if (h > 0)
                {
                    POINT p = new POINT(); p.x = gi.rcCaret.left; p.y = gi.rcCaret.top;
                    if (ClientToScreen(gi.hwndCaret, ref p))
                    {
                        Rectangle r = new Rectangle(p.x, p.y, Math.Max(1, gi.rcCaret.right - gi.rcCaret.left), h);
                        if (screen.IntersectsWith(r)) return r;
                    }
                }
            }

            // UI Automation 比較慢，最多每 0.5 秒查一次
            if (Environment.TickCount - uiaTick < 500) return uiaLast;
            uiaTick = Environment.TickCount;
            uiaLast = FocusedField(screen);
            return uiaLast;
        }

        static Rectangle uiaLast;

        static Rectangle FocusedField(Rectangle screen)
        {
            try
            {
                AutomationElement el = AutomationElement.FocusedElement;
                if (el == null) return Rectangle.Empty;
                System.Windows.Rect b = el.Current.BoundingRectangle;
                if (b.IsEmpty || b.Width < 2 || b.Height < 2) return Rectangle.Empty;
                // 太大的（整個文件區、整個視窗）沒參考價值
                if (b.Height > screen.Height / 3) return Rectangle.Empty;
                Rectangle r = new Rectangle((int)b.X, (int)b.Y, (int)b.Width, (int)b.Height);
                return screen.IntersectsWith(r) ? r : Rectangle.Empty;
            }
            catch { return Rectangle.Empty; }
        }
    }
}
