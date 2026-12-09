using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace RemoteControl
{
    /// <summary>
    /// Linux（SSH）視窗的外觀：低調的暖灰底、圓角卡片、膠囊形按鈕、iOS 風格開關。
    /// 配色跟 App 圖示一樣（深石板藍 + 米白）。
    /// </summary>
    static class Theme
    {
        public static readonly Color Window = Color.FromArgb(240, 241, 246);     // iOS 淺灰底（帶一點冷色）
        public static readonly Color Card = Color.White;
        public static readonly Color Line = Color.FromArgb(220, 221, 228);
        public static readonly Color Text = Color.FromArgb(58, 62, 72);
        public static readonly Color Muted = Color.FromArgb(112, 114, 124);
        public static readonly Color Accent = Color.FromArgb(84, 98, 120);       // 深石板藍
        public static readonly Color AccentSoft = Color.FromArgb(226, 230, 237);
        public static readonly Color Green = Color.FromArgb(104, 156, 112);       // 低彩度的綠（開關「開」）
        public static readonly Color Hover = Color.FromArgb(228, 229, 236);
        public static readonly Color TermBack = Color.FromArgb(30, 32, 38);

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            GraphicsPath p = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 0.5f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static RoundButton MakeButton(string text, bool primary)
        {
            RoundButton b = new RoundButton(); b.Text = text; b.Primary = primary; return b;
        }

        /// <summary>
        /// 把容器裡的單行文字框、清單框換成圓角外框（在版面配置完成後呼叫）。
        /// </summary>
        public static void Roundify(Control parent)
        {
            List<Control> todo = new List<Control>();
            foreach (Control c in parent.Controls)
                if ((c is TextBox && !((TextBox)c).Multiline) || c is ListBox || c is FlatCombo) todo.Add(c);
            foreach (Control c in todo) RoundHost.Wrap(c);
        }

        /// <summary>ToolStrip / StatusStrip 換成扁平、圓角的樣式。</summary>
        public static void Style(ToolStrip s)
        {
            s.Renderer = new RoundRenderer();
            s.BackColor = Window;
            s.ForeColor = Text;
            s.Padding = new Padding(6, 3, 6, 3);
        }
    }

    /// <summary>膠囊形按鈕。Primary = 深石板藍底白字，其他 = 白底細框。</summary>
    class RoundButton : Button
    {
        public bool Primary;
        bool hover, down;

        public RoundButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0;
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            if (!Glass.PaintParent(this, g)) g.Clear(Parent != null ? Parent.BackColor : Theme.Window);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Color fill = Primary ? Theme.Accent : Theme.Card;
            if (!Enabled) fill = Primary ? Color.FromArgb(170, 178, 190) : Color.FromArgb(248, 247, 245);
            else if (down) fill = Primary ? Color.FromArgb(66, 78, 98) : Theme.Hover;
            else if (hover) fill = Primary ? Color.FromArgb(98, 113, 136) : Color.FromArgb(250, 249, 247);
            bool glass = Parent is IGlassBackdrop;
            if (glass && !Primary)
            {
                // 玻璃上的次要按鈕：一塊玻璃膠囊
                Glass.DrawPane(g, r, r.Height / 2, down ? 215 : hover ? 190 : 165);
                if (Focused && ShowFocusCues) using (GraphicsPath fp = Theme.Round(r, r.Height / 2)) using (Pen pen = new Pen(Color.FromArgb(110, 0, 0, 0))) g.DrawPath(pen, fp);
                TextRenderer.DrawText(g, Text, Font, Rectangle.Round(r), Enabled ? Glass.Foreground : Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                return;
            }
            if (glass && Primary && Enabled)
                for (int i = 3; i >= 1; i--)
                    using (GraphicsPath sp = Theme.Round(new RectangleF(r.X, r.Y + i, r.Width, r.Height), r.Height / 2))
                    using (SolidBrush sb = new SolidBrush(Color.FromArgb(10, 30, 40, 60))) g.FillPath(sb, sp);
            using (GraphicsPath p = Theme.Round(r, r.Height / 2))
            {
                using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, p);
                if (!Primary) using (Pen pen = new Pen(Focused && ShowFocusCues ? Theme.Accent : Theme.Line)) g.DrawPath(pen, p);
            }
            Color fg = Primary ? Color.White : (Enabled ? Theme.Text : Theme.Muted);
            TextRenderer.DrawText(g, Text, Font, Rectangle.Round(r), fg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }

    /// <summary>iOS 風格的開關（還是 CheckBox，所以 Checked / CheckedChanged 照常用）。</summary>
    class ToggleSwitch : CheckBox
    {
        float knob;   // 0 = 關，1 = 開（動畫用）
        readonly Timer anim = new Timer();
        const int TW = 34, TH = 20;

        public ToggleSwitch()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            anim.Interval = 15;
            anim.Tick += delegate
            {
                float target = Checked ? 1f : 0f;
                knob += (target - knob) * 0.35f;
                if (Math.Abs(target - knob) < 0.02f) { knob = target; anim.Stop(); }
                Invalidate();
            };
        }

        protected override void OnCheckedChanged(EventArgs e)
        {
            if (IsHandleCreated && Visible) anim.Start(); else knob = Checked ? 1f : 0f;
            base.OnCheckedChanged(e);
        }

        protected override void OnHandleCreated(EventArgs e) { knob = Checked ? 1f : 0f; base.OnHandleCreated(e); }

        public override Size GetPreferredSize(Size proposed)
        {
            Size t = TextRenderer.MeasureText(Text, Font);
            return new Size(TW + 10 + t.Width + 4, Math.Max(TH + 4, t.Height + 4));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            if (!Glass.PaintParent(this, g)) g.Clear(Parent != null ? Parent.BackColor : Theme.Window);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float y = (Height - TH) / 2f;
            RectangleF track = new RectangleF(1, y, TW, TH);
            Color off = Color.FromArgb(214, 212, 207);
            Color on = Enabled ? Theme.Green : Color.FromArgb(180, 196, 182);
            Color c = Color.FromArgb(
                (int)(off.R + (on.R - off.R) * knob), (int)(off.G + (on.G - off.G) * knob), (int)(off.B + (on.B - off.B) * knob));
            using (GraphicsPath p = Theme.Round(track, TH / 2f)) using (SolidBrush b = new SolidBrush(c)) g.FillPath(b, p);
            float d = TH - 4;
            float kx = track.X + 2 + (TW - 4 - d) * knob;
            using (SolidBrush sh = new SolidBrush(Color.FromArgb(40, 0, 0, 0))) g.FillEllipse(sh, kx, y + 3, d, d);
            using (SolidBrush kb = new SolidBrush(Color.White)) g.FillEllipse(kb, kx, y + 2, d, d);
            Rectangle tr = new Rectangle(TW + 10, 0, Width - TW - 10, Height);
            TextRenderer.DrawText(g, Text, Font, tr, Enabled ? Theme.Text : Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            if (Focused && ShowFocusCues)
                using (Pen fp = new Pen(Color.FromArgb(120, Theme.Accent))) using (GraphicsPath p = Theme.Round(new RectangleF(0, y - 1, TW + 2, TH + 2), TH / 2f + 1)) g.DrawPath(fp, p);
        }

        protected override void Dispose(bool disposing) { if (disposing) anim.Dispose(); base.Dispose(disposing); }
    }

    /// <summary>沒有框線的下拉選單（框線由外面的圓角外框畫），右邊是細的 ⌄ 箭頭。</summary>
    class FlatCombo : ComboBox
    {
        public FlatCombo() { DropDownStyle = ComboBoxStyle.DropDownList; FlatStyle = FlatStyle.Flat; BackColor = Color.White; }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg != 0x000F) return;   // WM_PAINT：蓋掉原本的方框和灰色按鈕
            using (Graphics g = CreateGraphics())
            {
                int bw = SystemInformation.VerticalScrollBarWidth + 2;
                using (Pen p = new Pen(BackColor, 2)) g.DrawRectangle(p, 1, 1, Width - 2, Height - 2);
                using (SolidBrush b = new SolidBrush(BackColor)) g.FillRectangle(b, Width - bw, 0, bw, Height);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float cx = Width - bw / 2f - 2, cy = Height / 2f;
                using (Pen ap = new Pen(Enabled ? Theme.Muted : Theme.Line, 1.6f))
                {
                    ap.StartCap = ap.EndCap = LineCap.Round;
                    g.DrawLines(ap, new PointF[] { new PointF(cx - 4, cy - 2), new PointF(cx, cy + 2), new PointF(cx + 4, cy - 2) });
                }
            }
        }
    }

    /// <summary>圓角外框：把沒有框線的文字框 / 清單框包在裡面。</summary>
    class RoundHost : Panel
    {
        public readonly Control Inner;
        public int Radius = 8;

        RoundHost(Control inner)
        {
            Inner = inner;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Window;
        }

        public static RoundHost Wrap(Control c)
        {
            Control parent = c.Parent;
            RoundHost h = new RoundHost(c);
            h.Bounds = c.Bounds;
            h.Dock = c.Dock; h.Anchor = c.Anchor; h.Visible = c.Visible;
            h.BackColor = parent != null ? parent.BackColor : Theme.Window;
            int idx = parent != null ? parent.Controls.GetChildIndex(c) : 0;
            if (parent != null) { parent.Controls.Remove(c); parent.Controls.Add(h); parent.Controls.SetChildIndex(h, idx); }
            TextBox tb = c as TextBox;
            if (tb != null) tb.BorderStyle = BorderStyle.None;
            ListBox lb = c as ListBox;
            if (lb != null)
            {
                lb.BorderStyle = BorderStyle.None;
                // 選到的項目畫成淡色圓角，不用 Windows 的藍底
                lb.DrawMode = DrawMode.OwnerDrawFixed;
                lb.ItemHeight = Math.Max(lb.ItemHeight, lb.Font.Height + 8);
                lb.DrawItem += delegate (object o, DrawItemEventArgs e)
                {
                    using (SolidBrush bg = new SolidBrush(lb.BackColor)) e.Graphics.FillRectangle(bg, e.Bounds);
                    if (e.Index < 0) return;
                    bool sel = (e.State & DrawItemState.Selected) != 0;
                    e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    if (sel)
                        using (GraphicsPath p = Theme.Round(new RectangleF(e.Bounds.X + 1, e.Bounds.Y + 1, e.Bounds.Width - 3, e.Bounds.Height - 2), 7))
                        using (SolidBrush sb = new SolidBrush(lb.Focused ? Theme.AccentSoft : Color.FromArgb(234, 235, 240))) e.Graphics.FillPath(sb, p);
                    Rectangle tr = new Rectangle(e.Bounds.X + 7, e.Bounds.Y, e.Bounds.Width - 10, e.Bounds.Height);
                    TextRenderer.DrawText(e.Graphics, lb.GetItemText(lb.Items[e.Index]), lb.Font, tr, Theme.Text,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                };
                lb.GotFocus += delegate { lb.Invalidate(); };
                lb.LostFocus += delegate { lb.Invalidate(); };
            }
            ComboBox cb = c as ComboBox;
            if (cb != null)
            {
                cb.FlatStyle = FlatStyle.Flat; cb.BackColor = Color.White;
                // 自己畫項目：選取框裡不要灰底，清單裡選到的那項用淡淡的石板藍
                cb.DrawMode = DrawMode.OwnerDrawFixed;
                cb.DrawItem += delegate (object o, DrawItemEventArgs e)
                {
                    if (e.Index < 0) return;
                    bool inEdit = (e.State & DrawItemState.ComboBoxEdit) != 0;
                    bool sel = (e.State & DrawItemState.Selected) != 0 && !inEdit;
                    using (SolidBrush bg = new SolidBrush(sel ? Theme.AccentSoft : Color.White)) e.Graphics.FillRectangle(bg, e.Bounds);
                    Rectangle tr = new Rectangle(e.Bounds.X + 3, e.Bounds.Y, e.Bounds.Width - 4, e.Bounds.Height);
                    TextRenderer.DrawText(e.Graphics, cb.GetItemText(cb.Items[e.Index]), cb.Font, tr, cb.Enabled ? Theme.Text : Theme.Muted,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                };
            }
            ListView lv = c as ListView;
            if (lv != null) lv.BorderStyle = BorderStyle.None;
            c.Dock = DockStyle.None; c.Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right | AnchorStyles.Bottom;
            h.Controls.Add(c);
            h.Layout2();
            c.VisibleChanged += delegate { h.Visible = c.Visible; };
            c.EnabledChanged += delegate { h.Invalidate(); };
            c.GotFocus += delegate { h.Invalidate(); };
            c.LostFocus += delegate { h.Invalidate(); };
            return h;
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); Layout2(); }

        void Layout2()
        {
            if (Inner == null) return;
            int padX = Inner is TextBox ? 8 : 5, padY;
            if (Inner is ComboBox)
            {
                // 下拉選單高度固定：外框比它高一點，選單本身稍微超出左右讓它的細框藏在圓角裡
                int th = Inner.Height;
                if (Height < th + 6) Height = th + 6;
                padY = Math.Max(1, (Height - th) / 2);
                Inner.SetBounds(5, padY, Math.Max(10, Width - 10), th);
                return;
            }
            if (Inner is TextBox)
            {
                int th = Inner.PreferredSize.Height;
                if (Height < th + 6) Height = th + 6;
                padY = Math.Max(2, (Height - th) / 2);
                Inner.SetBounds(padX, padY, Math.Max(10, Width - padX * 2), th);
            }
            else
            {
                padY = 5;
                Inner.SetBounds(padX, padY, Math.Max(10, Width - padX * 2), Math.Max(10, Height - padY * 2));
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            if (!Glass.PaintParent(this, g)) g.Clear(Parent != null ? Parent.BackColor : Theme.Window);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color fill = Inner.BackColor;
            using (GraphicsPath p = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Radius))
            {
                using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, p);
                Color line = Parent is IGlassBackdrop ? Color.FromArgb(34, 0, 0, 0) : Theme.Line;
                using (Pen pen = new Pen(Inner.ContainsFocus ? Theme.Accent : line)) g.DrawPath(pen, p);
            }
        }
    }

    /// <summary>圓角卡片：內容放在 Padding 裡，背景畫成圓角方塊。</summary>
    class CardPanel : Panel
    {
        public int Radius = 12;
        public Color Fill = Theme.Card;
        public bool Border = true;

        public CardPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Padding = new Padding(8);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            if (!Glass.PaintParent(this, g)) g.Clear(Parent != null ? Parent.BackColor : Theme.Window);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath p = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Radius))
            {
                using (SolidBrush b = new SolidBrush(Fill)) g.FillPath(b, p);
                if (Border) using (Pen pen = new Pen(Theme.Line)) g.DrawPath(pen, p);
            }
        }
    }

    /// <summary>扁平的工具列：按鈕滑過 / 按下 / 勾選時畫成圓角膠囊。</summary>
    class RoundRenderer : ToolStripProfessionalRenderer
    {
        public RoundRenderer() { RoundedEdges = false; }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using (SolidBrush b = new SolidBrush(e.ToolStrip is ToolStripDropDown ? Theme.Card : Theme.Window)) e.Graphics.FillRectangle(b, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            if (e.ToolStrip is ToolStripDropDown)
                using (Pen p = new Pen(Theme.Line)) e.Graphics.DrawRectangle(p, 0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
        }

        protected override void OnRenderButtonBackground(ToolStripItemRenderEventArgs e)
        {
            ToolStripButton b = e.Item as ToolStripButton;
            bool chk = b != null && b.Checked;
            Pill(e.Graphics, e.Item, chk, e.Item.Pressed, e.Item.Selected);
        }

        protected override void OnRenderDropDownButtonBackground(ToolStripItemRenderEventArgs e) { Pill(e.Graphics, e.Item, false, e.Item.Pressed, e.Item.Selected); }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath p = Theme.Round(new RectangleF(3, 1, e.Item.Width - 6, e.Item.Height - 2), 6))
            using (SolidBrush b = new SolidBrush(Theme.AccentSoft)) g.FillPath(b, p);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            ToolStripButton b = e.Item as ToolStripButton;
            if (b != null && b.Checked) e.TextColor = Color.White;
            else if (e.Item.Enabled && e.TextColor == SystemColors.ControlText) e.TextColor = Theme.Text;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            Rectangle r = e.Item.ContentRectangle;
            using (Pen p = new Pen(Theme.Line))
            {
                if (e.Vertical) { int x = r.Width / 2; e.Graphics.DrawLine(p, x, r.Top + 4, x, r.Bottom - 4); }
                else { int y = r.Height / 2; e.Graphics.DrawLine(p, r.Left + 8, y, r.Right - 8, y); }
            }
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
        {
            using (SolidBrush b = new SolidBrush(Theme.Card)) e.Graphics.FillRectangle(b, e.AffectedBounds);
        }

        static void Pill(Graphics g, ToolStripItem it, bool chk, bool pressed, bool hover)
        {
            if (!chk && !pressed && !hover) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF r = new RectangleF(1, 1, it.Width - 2, it.Height - 3);
            if (chk)
            {
                using (GraphicsPath p = Theme.Round(r, r.Height / 2)) using (SolidBrush b = new SolidBrush(hover ? Color.FromArgb(98, 113, 136) : Theme.Accent)) g.FillPath(b, p);
                return;
            }
            // 滑過 / 按下：一塊白色玻璃膠囊（細邊 + 淡陰影），按下時稍暗
            using (GraphicsPath sp = Theme.Round(new RectangleF(r.X, r.Y + 1, r.Width, r.Height), r.Height / 2))
            using (SolidBrush sb = new SolidBrush(Color.FromArgb(16, 0, 0, 0))) g.FillPath(sb, sp);
            using (GraphicsPath p = Theme.Round(r, r.Height / 2))
            {
                using (SolidBrush b = new SolidBrush(pressed ? Color.FromArgb(236, 236, 240) : Color.White)) g.FillPath(b, p);
                using (Pen pen = new Pen(Glass.Edge)) g.DrawPath(pen, p);
            }
        }
    }

    /// <summary>圓角分頁標籤（自己畫）。</summary>
    static class RoundTabs
    {
        public static void Apply(TabControl t)
        {
            t.DrawMode = TabDrawMode.OwnerDrawFixed;
            t.SizeMode = TabSizeMode.Fixed;
            t.ItemSize = new Size(190, 30);
            t.Padding = new Point(14, 4);
            t.DrawItem += delegate (object o, DrawItemEventArgs e)
            {
                Graphics g = e.Graphics;
                Rectangle all = e.Bounds; all.Inflate(2, 2);
                using (SolidBrush bg = new SolidBrush(Theme.Window)) g.FillRectangle(bg, all);
                bool sel = e.Index == t.SelectedIndex;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                RectangleF r = new RectangleF(e.Bounds.X + 2, e.Bounds.Y + 3, e.Bounds.Width - 4, e.Bounds.Height - 6);
                // 像 iOS 的分段控制：選到的分頁是白色滑塊（淡陰影 + 細邊），其他只有灰色軌道
                using (GraphicsPath tp = Theme.Round(r, r.Height / 2))
                using (SolidBrush tb = new SolidBrush(sel ? Color.White : Color.FromArgb(226, 227, 234)))
                {
                    if (sel)
                        using (GraphicsPath sp = Theme.Round(new RectangleF(r.X, r.Y + 1.5f, r.Width, r.Height), r.Height / 2))
                        using (SolidBrush sb = new SolidBrush(Color.FromArgb(24, 0, 0, 0))) g.FillPath(sb, sp);
                    g.FillPath(tb, tp);
                    if (sel) using (Pen ep = new Pen(Glass.Edge)) g.DrawPath(ep, tp);
                }
                using (Font tf = new Font(t.Font, sel ? FontStyle.Bold : FontStyle.Regular))
                    TextRenderer.DrawText(g, t.TabPages[e.Index].Text, tf, Rectangle.Round(r), sel ? Glass.Foreground : Theme.Muted,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            };
        }
    }
}
