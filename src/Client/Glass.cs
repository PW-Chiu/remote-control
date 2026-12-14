using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace RemoteControl
{
    /// <summary>
    /// 視窗自己畫背景（彩色底 + 玻璃卡片）。上面的圓角按鈕、開關、文字框外框會先畫出這塊背景，
    /// 看起來就像透明疊在玻璃上。
    /// </summary>
    interface IGlassBackdrop
    {
        void PaintBackdrop(Graphics g);
    }

    /// <summary>
    /// Liquid Glass 風格（參考 Glisse：https://github.com/0kzh/glisse 的淺色配色）：
    /// 半透明白玻璃（60%）、8% 的細邊、上緣一道亮光、很淡的陰影。
    /// </summary>
    static class Glass
    {
        public static readonly Color Foreground = Color.FromArgb(224, 0, 0, 0);      // --lg-foreground
        public static readonly Color Muted = Color.FromArgb(110, 112, 122);            // --lg-muted（疊在白玻璃上的結果）
        public static readonly Color Edge = Color.FromArgb(20, 0, 0, 0);               // --lg-edge
        public static readonly Color Track = Color.FromArgb(31, 118, 118, 128);        // --lg-segment-track

        /// <summary>彩色的底：玻璃要有東西在後面才看得出來。低彩度的石板藍、淡紫、杏色光暈。</summary>
        public static void PaintBackground(Graphics g, Rectangle r)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (LinearGradientBrush b = new LinearGradientBrush(r, Color.FromArgb(226, 233, 243), Color.FromArgb(243, 236, 240), 55f))
                g.FillRectangle(b, r);
            Blob(g, r.Left - r.Width * 0.25f, r.Top - r.Height * 0.20f, r.Width * 0.95f, r.Height * 0.65f, Color.FromArgb(120, 118, 148, 196));
            Blob(g, r.Left + r.Width * 0.45f, r.Top + r.Height * 0.12f, r.Width * 0.85f, r.Height * 0.55f, Color.FromArgb(95, 176, 156, 214));
            Blob(g, r.Left - r.Width * 0.10f, r.Top + r.Height * 0.55f, r.Width * 0.90f, r.Height * 0.60f, Color.FromArgb(100, 236, 190, 160));
            Blob(g, r.Left + r.Width * 0.55f, r.Top + r.Height * 0.62f, r.Width * 0.70f, r.Height * 0.50f, Color.FromArgb(80, 140, 186, 186));
        }

        static void Blob(Graphics g, float x, float y, float w, float h, Color c)
        {
            using (GraphicsPath p = new GraphicsPath())
            {
                p.AddEllipse(x, y, w, h);
                using (PathGradientBrush b = new PathGradientBrush(p))
                {
                    b.CenterColor = c;
                    b.SurroundColors = new Color[] { Color.FromArgb(0, c) };
                    b.FocusScales = new PointF(0.1f, 0.1f);
                    g.FillPath(b, p);
                }
            }
        }

        /// <summary>一塊玻璃：陰影、半透明白、細邊、上緣亮光。</summary>
        public static void DrawPane(Graphics g, RectangleF r, float radius, int whiteAlpha)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            // 柔和的陰影（--lg-shadow / --lg-drop）
            for (int i = 4; i >= 1; i--)
            {
                RectangleF sr = new RectangleF(r.X - i * 0.5f, r.Y + i * 1.2f, r.Width + i, r.Height + i * 0.8f);
                using (GraphicsPath sp = Theme.Round(sr, radius + i * 0.5f))
                using (SolidBrush sb = new SolidBrush(Color.FromArgb(7, 25, 25, 35))) g.FillPath(sb, sp);
            }
            using (GraphicsPath p = Theme.Round(r, radius))
            {
                using (SolidBrush b = new SolidBrush(Color.FromArgb(whiteAlpha, 255, 255, 255))) g.FillPath(b, p);
                // 上半部再亮一點：光從上面照下來
                RectangleF top = new RectangleF(r.X, r.Y, r.Width, Math.Max(2f, r.Height * 0.5f));
                using (LinearGradientBrush lb = new LinearGradientBrush(top, Color.FromArgb(70, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
                {
                    Region old = g.Clip;
                    g.SetClip(p, CombineMode.Intersect);
                    g.FillRectangle(lb, top);
                    g.Clip = old;
                }
                using (Pen edge = new Pen(Edge)) g.DrawPath(edge, p);
            }
            // 邊緣的亮光（--lg-rim-shine）：內縮 1px 的白線，上面亮、下面淡
            RectangleF ir = new RectangleF(r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2);
            using (GraphicsPath ip = Theme.Round(ir, Math.Max(1, radius - 1)))
            using (LinearGradientBrush rb = new LinearGradientBrush(new RectangleF(ir.X, ir.Y - 1, ir.Width, ir.Height + 2), Color.FromArgb(235, 255, 255, 255), Color.FromArgb(60, 255, 255, 255), 90f))
            using (Pen rim = new Pen(rb, 1.2f)) g.DrawPath(rim, ip);
        }

        /// <summary>
        /// 螢幕解析度 / 縮放改變（例如被遠端連線時自動配合解析度，斷線後再改回來）或視窗大小改變時，整個視窗連同上面的控制項重畫。
        /// 背景是依整個視窗大小畫的，只重畫一部分會拼出好幾塊對不齊的玻璃卡片（破圖）。
        /// </summary>
        public static void KeepRepainted(Form f)
        {
            f.SizeChanged += delegate { f.Invalidate(true); };
            EventHandler onDisplay = delegate
            {
                // 換解析度時會連續變好幾次：等一下再重畫，最後再補一次
                foreach (int ms in new int[] { 200, 1500 })
                {
                    Timer t = new Timer();
                    t.Interval = ms;
                    t.Tick += delegate { t.Stop(); t.Dispose(); if (!f.IsDisposed) f.Invalidate(true); };
                    t.Start();
                }
            };
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += onDisplay;
            f.FormClosed += delegate { Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= onDisplay; };
        }

        /// <summary>讓子控制項畫出它後面那塊視窗背景（如果視窗是玻璃背景）。</summary>
        public static bool PaintParent(Control c, Graphics g)
        {
            IGlassBackdrop b = c.Parent as IGlassBackdrop;
            if (b == null) return false;
            GraphicsState st = g.Save();
            g.TranslateTransform(-c.Left, -c.Top);
            b.PaintBackdrop(g);
            g.Restore(st);
            return true;
        }
    }

    /// <summary>
    /// iOS 的分段控制（滑桿）：膠囊形軌道，選到的那一段下面有一塊白色滑塊，切換時滑過去。
    /// 尺寸照 Glisse / iOS 26：滑塊四邊內縮 2px，標籤選到時加粗。
    /// </summary>
    class SegmentedSwitch : Control
    {
        readonly string[] labels;
        readonly string[] icons;
        int index;
        float pos;                       // 滑塊位置（動畫中是小數）
        readonly Timer anim = new Timer();
        public event EventHandler SelectedChanged;
        public event EventHandler SlideFinished;
        static readonly bool hasIconFont = HasFont("Segoe MDL2 Assets");

        public SegmentedSwitch(string[] labels, string[] icons)
        {
            this.labels = labels; this.icons = icons;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor | ControlStyles.Selectable, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            anim.Interval = 15;
            anim.Tick += delegate
            {
                pos += (index - pos) * 0.28f;
                if (Math.Abs(index - pos) < 0.01f)
                {
                    pos = index; anim.Stop(); Invalidate();
                    if (SlideFinished != null) SlideFinished(this, EventArgs.Empty);
                    return;
                }
                Invalidate();
            };
        }

        static bool HasFont(string name)
        {
            try { using (Font f = new Font(name, 10f)) return f.Name == name; } catch { return false; }
        }

        public int SelectedIndex
        {
            get { return index; }
            set { value = Math.Max(0, Math.Min(labels.Length - 1, value)); if (value == index) return; index = value; anim.Start(); if (SelectedChanged != null) SelectedChanged(this, EventArgs.Empty); }
        }

        /// <summary>不要動畫，直接放到某一段（例如視窗剛開啟）。</summary>
        public void SetIndexNow(int i) { index = Math.Max(0, Math.Min(labels.Length - 1, i)); pos = index; Invalidate(); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (e.Button == MouseButtons.Left) SelectedIndex = Math.Min(labels.Length - 1, Math.Max(0, e.X * labels.Length / Math.Max(1, Width)));
        }

        protected override bool IsInputKey(Keys k) { return k == Keys.Left || k == Keys.Right || base.IsInputKey(k); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Left) SelectedIndex = index - 1;
            else if (e.KeyCode == Keys.Right) SelectedIndex = index + 1;
            else if (e.KeyCode == Keys.Space) SelectedIndex = (index + 1) % labels.Length;
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            if (!Glass.PaintParent(this, g)) g.Clear(Parent != null ? Parent.BackColor : SystemColors.Control);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            RectangleF track = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            float rad = track.Height / 2f;
            // 軌道：玻璃 + iOS 的灰色軌道色
            Glass.DrawPane(g, track, rad, 120);
            using (GraphicsPath tp = Theme.Round(track, rad)) using (SolidBrush tb = new SolidBrush(Glass.Track)) g.FillPath(tb, tp);

            // 滑塊：白色、四邊內縮 2px、淡陰影
            float seg = track.Width / labels.Length;
            float inset = Math.Max(2f, Height / 18f);
            RectangleF th = new RectangleF(track.X + seg * pos + inset, track.Y + inset, seg - inset * 2, track.Height - inset * 2);
            float trad = th.Height / 2f;
            using (GraphicsPath sp = Theme.Round(new RectangleF(th.X, th.Y + 1.5f, th.Width, th.Height), trad))
            using (SolidBrush sb = new SolidBrush(Color.FromArgb(28, 0, 0, 0))) g.FillPath(sb, sp);
            using (GraphicsPath sp2 = Theme.Round(new RectangleF(th.X - 0.5f, th.Y + 0.5f, th.Width + 1, th.Height + 1), trad))
            using (SolidBrush sb2 = new SolidBrush(Color.FromArgb(14, 0, 0, 0))) g.FillPath(sb2, sp2);
            using (GraphicsPath p = Theme.Round(th, trad))
            {
                using (SolidBrush wb = new SolidBrush(Color.White)) g.FillPath(wb, p);
                using (Pen ep = new Pen(Color.FromArgb(10, 0, 0, 0))) g.DrawPath(ep, p);
            }
            if (Focused && ShowFocusCues)
                using (GraphicsPath fp = Theme.Round(new RectangleF(th.X - 1, th.Y - 1, th.Width + 2, th.Height + 2), trad + 1))
                using (Pen fpen = new Pen(Color.FromArgb(110, 0, 0, 0))) g.DrawPath(fpen, fp);

            // 標籤：圖示 + 文字，選到的加粗
            for (int i = 0; i < labels.Length; i++)
            {
                RectangleF cell = new RectangleF(track.X + seg * i, track.Y, seg, track.Height);
                bool sel = i == index;
                using (Font tf = new Font(Font, sel ? FontStyle.Bold : FontStyle.Regular))
                {
                    Size ts = TextRenderer.MeasureText(g, labels[i], tf, Size.Empty, TextFormatFlags.NoPadding);
                    int iconW = 0; Font iconFont = null;
                    if (hasIconFont && icons != null && icons[i] != null)
                    {
                        iconFont = new Font("Segoe MDL2 Assets", Font.Size * 1.05f);
                        iconW = TextRenderer.MeasureText(g, icons[i], iconFont, Size.Empty, TextFormatFlags.NoPadding).Width + (int)(Font.Size * 0.6f);
                    }
                    int total = iconW + ts.Width;
                    int x = (int)(cell.X + (cell.Width - total) / 2f);
                    Color fg = sel ? Glass.Foreground : Color.FromArgb(190, 0, 0, 0);
                    if (iconFont != null)
                    {
                        TextRenderer.DrawText(g, icons[i], iconFont, new Rectangle(x, (int)cell.Y, iconW, (int)cell.Height), fg,
                            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                        iconFont.Dispose();
                    }
                    TextRenderer.DrawText(g, labels[i], tf, new Rectangle(x + iconW, (int)cell.Y, ts.Width + 4, (int)cell.Height), fg,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }
            }
        }

        protected override void Dispose(bool disposing) { if (disposing) anim.Dispose(); base.Dispose(disposing); }
    }
}
