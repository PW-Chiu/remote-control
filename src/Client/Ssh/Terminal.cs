using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace RemoteControl
{
    /// <summary>
    /// xterm 相容的終端機畫面：解析 Linux 送來的控制碼（顏色、游標移動、全螢幕程式），
    /// 把鍵盤、滑鼠、貼上轉成要送回去的位元組。與 SSH 無關，只透過 Feed / Input 交換資料。
    /// </summary>
    class TermControl : Control
    {
        // ===== 對外介面 =====
        /// <summary>要送給遠端的資料（按鍵、貼上、查詢回覆）。可能在任何執行緒觸發。</summary>
        public event Action<byte[]> Input;
        /// <summary>畫面欄數/列數改變（已延遲合併，在 UI 執行緒觸發）。</summary>
        public event Action<int, int> SizeChangedTo;
        /// <summary>遠端設定的視窗標題（UI 執行緒）。</summary>
        public event Action<string> TitleChanged;

        public int Cols { get { return cols; } }
        public int Rows { get { return rows; } }

        // ===== 畫面資料 =====
        const byte F_BOLD = 1, F_UNDER = 2, F_INV = 4, F_WIDE = 8, F_WIDE2 = 16, F_DIM = 32;
        struct Cell { public char C, C2; public int Fg, Bg; public byte F; }
        class Line
        {
            public Cell[] C; public bool Wrapped;
            public Line(int n, int bg) { C = new Cell[n]; for (int i = 0; i < n; i++) { C[i].C = ' '; C[i].Fg = -1; C[i].Bg = bg; } }
        }
        const int DEF = -1;   // 預設前景/背景色
        const int MaxScrollback = 5000;

        readonly object sync = new object();
        int cols = 80, rows = 24;
        Line[] main, alt, scr;      // scr = 目前顯示的畫面（main 或 alt）
        readonly List<Line> back = new List<Line>();   // 捲動緩衝（只有主畫面）
        bool altActive;
        int cx, cy; bool wrapPending;
        int fg = DEF, bg = DEF; byte fl;
        int top, bottom;            // 捲動區域
        bool[] tabs;
        bool appCursor, autoWrap = true, cursorOn = true, insertMode, originMode, bracketPaste;
        int mouseMode;              // 0 無 / 1000 / 1002 / 1003
        bool mouseSgr;
        bool g0Line, g1Line, shiftOut;   // DEC 線條字元集
        char lastChar = ' ';
        // 儲存游標（主畫面 / 替代畫面各一份）
        int[] savedMain = new int[6], savedAlt = new int[6];

        // ===== 解析器狀態 =====
        enum St { Ground, Esc, EscInter, Csi, Osc, OscEsc, Str, StrEsc }
        St st = St.Ground;
        readonly StringBuilder seq = new StringBuilder();
        char escInter;
        readonly Decoder utf8 = new UTF8Encoding(false).GetDecoder();
        char pendingHigh;           // UTF-16 高位代理字元，等低位

        // ===== 顯示 =====
        Font font, fontBold;
        int cw = 8, ch = 16;
        int viewOff;                // 往上捲了幾行
        readonly VScrollBar sb = new VScrollBar();
        bool invalidatePending;
        readonly Timer resizeTimer = new Timer();
        int sentCols, sentRows;
        // 選取（以「捲動緩衝 + 畫面」的絕對行號表示）
        bool selecting, hasSel;
        int selAL, selAC, selBL, selBC;
        string title = "";

        static readonly Color DefFg = Color.FromArgb(204, 204, 204), DefBg = Color.FromArgb(12, 12, 12);
        static readonly Color[] Pal = BuildPalette();

        public TermControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
            BackColor = DefBg;
            ImeMode = ImeMode.Off;   // 進入終端機時輸入法預設英文模式（要打中文可按 Shift 切換）
            Cursor = Cursors.IBeam;
            ApplyFont(savedSize);
            main = NewScreen(cols, rows); alt = NewScreen(cols, rows); scr = main;
            top = 0; bottom = rows - 1;
            tabs = NewTabs(cols);
            sb.Dock = DockStyle.Right; sb.Cursor = Cursors.Default; sb.TabStop = false;
            sb.Scroll += delegate { lock (sync) { viewOff = Math.Max(0, back.Count - sb.Value); } Invalidate(); };
            Controls.Add(sb);
            resizeTimer.Interval = 120;
            resizeTimer.Tick += delegate
            {
                resizeTimer.Stop();
                if (sentCols != cols || sentRows != rows) { sentCols = cols; sentRows = rows; if (SizeChangedTo != null) SizeChangedTo(cols, rows); }
            };
            ContextMenuStrip = BuildMenu();
        }

        public float FontSize { get { return font.Size; } }

        // 字體大小記在 %APPDATA%\RemoteControl\ssh-term-font.txt，下次開啟沿用
        static float savedSize = LoadSize();
        static string SizeFile { get { return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RemoteControl", "ssh-term-font.txt"); } }
        static float LoadSize()
        {
            try { float v; if (float.TryParse(System.IO.File.ReadAllText(SizeFile).Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v)) return Math.Max(7f, Math.Min(32f, v)); } catch { }
            return 11f;
        }

        public void SetFont(float size)
        {
            ApplyFont(size);
            savedSize = font.Size;
            try
            {
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(SizeFile));
                System.IO.File.WriteAllText(SizeFile, savedSize.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            catch { }
        }

        void ApplyFont(float size)
        {
            size = Math.Max(7f, Math.Min(32f, size));
            Font f = new Font("Consolas", size, FontStyle.Regular, GraphicsUnit.Point);
            Font fb = new Font("Consolas", size, FontStyle.Bold, GraphicsUnit.Point);
            Font oldF = font, oldB = fontBold;
            font = f; fontBold = fb;
            Size one = TextRenderer.MeasureText("WWWWWWWWWWWWWWWWWWWW", font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            cw = Math.Max(4, (int)Math.Round(one.Width / 20.0));
            ch = Math.Max(8, font.Height);
            if (oldF != null) { oldF.Dispose(); oldB.Dispose(); }
            if (IsHandleCreated) { OnResize(EventArgs.Empty); Invalidate(); }
        }

        ContextMenuStrip BuildMenu()
        {
            ContextMenuStrip m = new ContextMenuStrip();
            ToolStripMenuItem copy = new ToolStripMenuItem(L.T("複製", "Copy") + "\tCtrl+Shift+C");
            copy.Click += delegate { CopySelection(); };
            ToolStripMenuItem paste = new ToolStripMenuItem(L.T("貼上", "Paste") + "\tCtrl+Shift+V");
            paste.Click += delegate { PasteClipboard(); };
            ToolStripMenuItem bigger = new ToolStripMenuItem(L.T("字放大", "Larger text") + "\tCtrl+=");
            bigger.Click += delegate { SetFont(font.Size + 1); };
            ToolStripMenuItem smaller = new ToolStripMenuItem(L.T("字縮小", "Smaller text") + "\tCtrl+-");
            smaller.Click += delegate { SetFont(font.Size - 1); };
            ToolStripMenuItem clear = new ToolStripMenuItem(L.T("清除捲動紀錄", "Clear scrollback"));
            clear.Click += delegate { lock (sync) { back.Clear(); viewOff = 0; hasSel = false; } RequestRedraw(); };
            m.Items.AddRange(new ToolStripItem[] { copy, paste, new ToolStripSeparator(), bigger, smaller, new ToolStripSeparator(), clear });
            m.Opening += delegate { copy.Enabled = hasSel; paste.Enabled = Clipboard.ContainsText(); };
            return m;
        }

        static Color[] BuildPalette()
        {
            Color[] p = new Color[256];
            int[] basic = {
                0x0C0C0C, 0xC50F1F, 0x13A10E, 0xC19C00, 0x3B78FF, 0x881798, 0x3A96DD, 0xCCCCCC,
                0x767676, 0xE74856, 0x16C60C, 0xF9F1A5, 0x6EA7FF, 0xB4009E, 0x61D6D6, 0xF2F2F2 };
            for (int i = 0; i < 16; i++) p[i] = Color.FromArgb(basic[i] >> 16, (basic[i] >> 8) & 255, basic[i] & 255);
            int[] lv = { 0, 95, 135, 175, 215, 255 };
            for (int i = 0; i < 216; i++) p[16 + i] = Color.FromArgb(lv[i / 36], lv[(i / 6) % 6], lv[i % 6]);
            for (int i = 0; i < 24; i++) { int v = 8 + i * 10; p[232 + i] = Color.FromArgb(v, v, v); }
            return p;
        }

        static Line[] NewScreen(int c, int r) { Line[] s = new Line[r]; for (int i = 0; i < r; i++) s[i] = new Line(c, DEF); return s; }
        static bool[] NewTabs(int c) { bool[] t = new bool[c]; for (int i = 8; i < c; i += 8) t[i] = true; return t; }

        // ======================================================================
        // 資料輸入（來自遠端）
        // ======================================================================

        public void Feed(byte[] data, int off, int len)
        {
            char[] chars = new char[len + 4];
            int n;
            lock (sync)
            {
                n = utf8.GetChars(data, off, len, chars, 0, false);
                int backBefore = back.Count;
                for (int i = 0; i < n; i++) Process(chars[i]);
                // 使用者往上捲時，新輸出不要把畫面拉走
                if (viewOff > 0) viewOff = Math.Min(back.Count, viewOff + (back.Count - backBefore));
            }
            RequestRedraw();
        }

        /// <summary>在終端機上顯示一段本機訊息（例如「連線中斷」）。</summary>
        public void WriteLocal(string text)
        {
            byte[] b = Encoding.UTF8.GetBytes(text);
            Feed(b, 0, b.Length);
        }

        void RequestRedraw()
        {
            if (!IsHandleCreated) return;
            lock (sync) { if (invalidatePending) return; invalidatePending = true; }
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    lock (sync) invalidatePending = false;
                    UpdateScrollBar();
                    Invalidate();
                    string t; lock (sync) t = title;
                    if (t != shownTitle) { shownTitle = t; if (TitleChanged != null) TitleChanged(t); }
                });
            }
            catch (InvalidOperationException) { }
        }
        string shownTitle = "";

        void Respond(string s)
        {
            if (Input != null) Input(Encoding.UTF8.GetBytes(s));
        }

        void Process(char c)
        {
            switch (st)
            {
                case St.Ground:
                    if (c < 0x20 || c == 0x7f) Ctl(c);
                    else Print(c);
                    return;
                case St.Esc:
                    EscChar(c);
                    return;
                case St.EscInter:
                    st = St.Ground;
                    if (escInter == '(') g0Line = c == '0';
                    else if (escInter == ')') g1Line = c == '0';
                    else if (escInter == '#' && c == '8')
                    {
                        // DECALN：整個畫面填 E（測試用）
                        foreach (Line l in scr) for (int i = 0; i < cols; i++) { l.C[i] = Blank(); l.C[i].C = 'E'; }
                    }
                    return;
                case St.Csi:
                    if (c >= 0x40 && c <= 0x7e) { st = St.Ground; Csi(c); }
                    else if (c == 0x1b) { st = St.Esc; }
                    else if (c < 0x20) Ctl(c);
                    else if (seq.Length < 256) seq.Append(c);
                    return;
                case St.Osc:
                    if (c == 7) { st = St.Ground; Osc(); }
                    else if (c == 0x1b) st = St.OscEsc;
                    else if (seq.Length < 4096) seq.Append(c);
                    return;
                case St.OscEsc:
                    st = St.Ground;
                    if (c == '\\') Osc();
                    else { st = St.Esc; EscChar(c); }
                    return;
                case St.Str:   // DCS / APC / PM：忽略內容直到 ST
                    if (c == 0x1b) st = St.StrEsc;
                    else if (c == 7) st = St.Ground;
                    return;
                case St.StrEsc:
                    st = c == '\\' ? St.Ground : St.Str;
                    return;
            }
        }

        void Ctl(char c)
        {
            switch ((int)c)
            {
                case 7: break;   // 鈴聲：不響
                case 8: if (cx > 0) cx--; wrapPending = false; break;
                case 9:
                    {
                        int x = cx + 1;
                        while (x < cols - 1 && !tabs[x]) x++;
                        cx = Math.Min(cols - 1, x); wrapPending = false;
                        break;
                    }
                case 10: case 11: case 12: LineFeed(); break;
                case 13: cx = 0; wrapPending = false; break;
                case 14: shiftOut = true; break;
                case 15: shiftOut = false; break;
                case 0x1b: st = St.Esc; seq.Length = 0; break;
            }
        }

        void EscChar(char c)
        {
            st = St.Ground;
            switch (c)
            {
                case '[': st = St.Csi; seq.Length = 0; break;
                case ']': st = St.Osc; seq.Length = 0; break;
                case 'P': case '_': case '^': case 'X': st = St.Str; break;
                case '(': case ')': case '*': case '+': case '#': case '%': case ' ':
                    st = St.EscInter; escInter = c; break;
                case '7': SaveCursor(); break;
                case '8': RestoreCursor(); break;
                case 'D': LineFeed(); break;
                case 'E': cx = 0; LineFeed(); break;
                case 'M': ReverseIndex(); break;
                case 'H': if (cx < cols) tabs[cx] = true; break;
                case 'c': Reset(); break;
                case '=': case '>': break;   // 數字鍵盤模式：不影響
                case '\\': break;
            }
        }

        void Osc()
        {
            string s = seq.ToString();
            int semi = s.IndexOf(';');
            if (semi <= 0) return;
            string code = s.Substring(0, semi);
            if (code == "0" || code == "2") title = s.Substring(semi + 1);
        }

        // ===== 列印字元 =====

        static int CharWidth(int cp)
        {
            if (cp < 0x300) return 1;
            if ((cp >= 0x300 && cp <= 0x36f) || (cp >= 0x200b && cp <= 0x200f) || (cp >= 0xfe00 && cp <= 0xfe0f) || cp == 0x20e3) return 0;
            if ((cp >= 0x1100 && cp <= 0x115f) || (cp >= 0x2e80 && cp <= 0x303e) || (cp >= 0x3041 && cp <= 0x33ff) ||
                (cp >= 0x3400 && cp <= 0x4dbf) || (cp >= 0x4e00 && cp <= 0x9fff) || (cp >= 0xa000 && cp <= 0xa4cf) ||
                (cp >= 0xac00 && cp <= 0xd7a3) || (cp >= 0xf900 && cp <= 0xfaff) || (cp >= 0xfe30 && cp <= 0xfe4f) ||
                (cp >= 0xff00 && cp <= 0xff60) || (cp >= 0xffe0 && cp <= 0xffe6) ||
                (cp >= 0x1f300 && cp <= 0x1f64f) || (cp >= 0x1f900 && cp <= 0x1f9ff) || (cp >= 0x20000 && cp <= 0x3fffd))
                return 2;
            return 1;
        }

        static char LineDraw(char c)
        {
            switch (c)
            {
                case '`': return '◆'; case 'a': return '▒'; case 'f': return '°'; case 'g': return '±';
                case 'j': return '┘'; case 'k': return '┐'; case 'l': return '┌'; case 'm': return '└';
                case 'n': return '┼'; case 'o': return '⎺'; case 'p': return '⎻'; case 'q': return '─';
                case 'r': return '⎼'; case 's': return '⎽'; case 't': return '├'; case 'u': return '┤';
                case 'v': return '┴'; case 'w': return '┬'; case 'x': return '│'; case 'y': return '≤';
                case 'z': return '≥'; case '{': return 'π'; case '|': return '≠'; case '}': return '£'; case '~': return '·';
            }
            return c;
        }

        Cell Blank() { Cell b = new Cell(); b.C = ' '; b.Fg = DEF; b.Bg = bg; return b; }

        void Print(char c)
        {
            char c2 = '\0';
            if (char.IsHighSurrogate(c)) { pendingHigh = c; return; }
            int cp = c;
            if (char.IsLowSurrogate(c))
            {
                if (pendingHigh == '\0') return;
                c2 = c; c = pendingHigh; pendingHigh = '\0';
                cp = char.ConvertToUtf32(c, c2);
            }
            else pendingHigh = '\0';
            if ((shiftOut ? g1Line : g0Line) && c >= '`' && c <= '~') { c = LineDraw(c); cp = c; }
            int w = CharWidth(cp);
            if (w == 0) return;   // 組合字元：略過

            if (wrapPending && autoWrap)
            {
                scr[cy].Wrapped = true;
                cx = 0; LineFeed();
            }
            wrapPending = false;
            if (w == 2 && cx == cols - 1)
            {
                // 寬字元放不下：這格留白，換到下一行
                if (autoWrap) { scr[cy].C[cx] = Blank(); scr[cy].Wrapped = true; cx = 0; LineFeed(); }
                else return;
            }
            Line l = scr[cy];
            if (insertMode)
            {
                for (int i = cols - 1; i >= cx + w; i--) l.C[i] = l.C[i - w];
            }
            ClearWideAt(l, cx);
            if (w == 2) ClearWideAt(l, cx + 1);
            Cell cell = new Cell(); cell.C = c; cell.C2 = c2; cell.Fg = fg; cell.Bg = bg; cell.F = fl;
            if (w == 2) cell.F |= F_WIDE;
            l.C[cx] = cell;
            if (w == 2)
            {
                Cell r = cell; r.C = ' '; r.C2 = '\0'; r.F = (byte)((fl & ~F_WIDE) | F_WIDE2);
                l.C[cx + 1] = r;
            }
            lastChar = c2 == '\0' ? c : ' ';
            if (cx + w >= cols) { cx = cols - 1; wrapPending = true; }
            else cx += w;
        }

        // 覆寫寬字元的一半時，另一半清成空白
        void ClearWideAt(Line l, int x)
        {
            if (x < 0 || x >= cols) return;
            if ((l.C[x].F & F_WIDE2) != 0 && x > 0) { l.C[x - 1].C = ' '; l.C[x - 1].F = (byte)(l.C[x - 1].F & ~F_WIDE); }
            if ((l.C[x].F & F_WIDE) != 0 && x + 1 < cols) { l.C[x + 1].C = ' '; l.C[x + 1].F = (byte)(l.C[x + 1].F & ~F_WIDE2); }
        }

        // ===== 捲動 =====

        void LineFeed()
        {
            wrapPending = false;
            if (cy == bottom) ScrollUp(1);
            else if (cy < rows - 1) cy++;
        }

        void ReverseIndex()
        {
            wrapPending = false;
            if (cy == top) ScrollDown(1);
            else if (cy > 0) cy--;
        }

        void ScrollUp(int n)
        {
            n = Math.Min(n, bottom - top + 1);
            for (int k = 0; k < n; k++)
            {
                Line gone = scr[top];
                for (int i = top; i < bottom; i++) scr[i] = scr[i + 1];
                scr[bottom] = new Line(cols, bg);
                if (!altActive && top == 0)
                {
                    back.Add(gone);
                    if (back.Count > MaxScrollback) { back.RemoveAt(0); hasSel = false; }
                }
            }
        }

        void ScrollDown(int n)
        {
            n = Math.Min(n, bottom - top + 1);
            for (int k = 0; k < n; k++)
            {
                for (int i = bottom; i > top; i--) scr[i] = scr[i - 1];
                scr[top] = new Line(cols, bg);
            }
        }

        // ===== CSI =====

        void Csi(char final)
        {
            string s = seq.ToString();
            char priv = '\0';
            if (s.Length > 0 && (s[0] == '?' || s[0] == '>' || s[0] == '<' || s[0] == '=')) { priv = s[0]; s = s.Substring(1); }
            char inter = '\0';
            while (s.Length > 0 && s[s.Length - 1] >= 0x20 && s[s.Length - 1] <= 0x2f) { inter = s[s.Length - 1]; s = s.Substring(0, s.Length - 1); }
            string[] parts = s.Length == 0 ? new string[0] : s.Split(';', ':');
            int[] p = new int[Math.Max(1, parts.Length)];
            for (int i = 0; i < parts.Length; i++) { int v; p[i] = int.TryParse(parts[i], out v) ? v : 0; }
            int p0 = p[0], n1 = Math.Max(1, p0);

            if (inter != '\0')
            {
                if (inter == '!' && final == 'p') SoftReset();
                return;   // 其他（游標形狀等）忽略
            }
            if (priv == '?')
            {
                if (final == 'h' || final == 'l') { foreach (int m in p) PrivMode(m, final == 'h'); }
                return;
            }
            if (priv == '>')
            {
                if (final == 'c') Respond("\x1b[>0;276;0c");
                return;
            }
            if (priv != '\0') return;

            switch (final)
            {
                case '@': { Line l = scr[cy]; int n = Math.Min(n1, cols - cx); for (int i = cols - 1; i >= cx + n; i--) l.C[i] = l.C[i - n]; for (int i = cx; i < cx + n; i++) l.C[i] = Blank(); wrapPending = false; break; }
                case 'A': cy = Math.Max(cy >= top ? top : 0, cy - n1); wrapPending = false; break;
                case 'B': case 'e': cy = Math.Min(cy <= bottom ? bottom : rows - 1, cy + n1); wrapPending = false; break;
                case 'C': case 'a': cx = Math.Min(cols - 1, cx + n1); wrapPending = false; break;
                case 'D': cx = Math.Max(0, cx - n1); wrapPending = false; break;
                case 'E': cx = 0; cy = Math.Min(rows - 1, cy + n1); wrapPending = false; break;
                case 'F': cx = 0; cy = Math.Max(0, cy - n1); wrapPending = false; break;
                case 'G': case '`': cx = Math.Min(cols - 1, n1 - 1); wrapPending = false; break;
                case 'H': case 'f':
                    {
                        int r = Math.Max(1, p0) - 1, c = (p.Length > 1 ? Math.Max(1, p[1]) : 1) - 1;
                        if (originMode) r += top;
                        cy = Math.Max(0, Math.Min(rows - 1, r)); cx = Math.Min(cols - 1, c); wrapPending = false;
                        break;
                    }
                case 'I': for (int k = 0; k < n1; k++) Ctl('\t'); break;
                case 'J': EraseDisplay(p0); break;
                case 'K': EraseLine(p0); break;
                case 'L': if (cy >= top && cy <= bottom) { int sv = top; top = cy; ScrollDown(n1); top = sv; cx = 0; } break;
                case 'M': if (cy >= top && cy <= bottom) { int sv = top; top = cy; ScrollUp2(n1); top = sv; cx = 0; } break;
                case 'P': { Line l = scr[cy]; int n = Math.Min(n1, cols - cx); for (int i = cx; i < cols - n; i++) l.C[i] = l.C[i + n]; for (int i = cols - n; i < cols; i++) l.C[i] = Blank(); wrapPending = false; break; }
                case 'S': ScrollUp2(n1); break;
                case 'T': ScrollDown(n1); break;
                case 'X': { Line l = scr[cy]; for (int i = cx; i < Math.Min(cols, cx + n1); i++) l.C[i] = Blank(); wrapPending = false; break; }
                case 'Z': { int x = cx; for (int k = 0; k < n1 && x > 0; k++) { x--; while (x > 0 && !tabs[x]) x--; } cx = x; break; }
                case 'b': for (int k = 0; k < Math.Min(n1, 2000); k++) Print(lastChar); break;
                case 'c': if (p0 == 0) Respond("\x1b[?62;22c"); break;
                case 'd': cy = Math.Max(0, Math.Min(rows - 1, n1 - 1 + (originMode ? top : 0))); wrapPending = false; break;
                case 'g': if (p0 == 0) { if (cx < cols) tabs[cx] = false; } else if (p0 == 3) tabs = new bool[cols]; break;
                case 'h': if (p0 == 4) insertMode = true; break;
                case 'l': if (p0 == 4) insertMode = false; break;
                case 'm': Sgr(p, parts.Length); break;
                case 'n':
                    if (p0 == 5) Respond("\x1b[0n");
                    else if (p0 == 6) Respond("\x1b[" + (cy + 1 - (originMode ? top : 0)) + ";" + (cx + 1) + "R");
                    break;
                case 'r':
                    {
                        int t = Math.Max(1, p0) - 1, b = (p.Length > 1 && p[1] > 0 ? p[1] : rows) - 1;
                        if (b > rows - 1) b = rows - 1;
                        if (t < b) { top = t; bottom = b; cx = 0; cy = originMode ? top : 0; wrapPending = false; }
                        break;
                    }
                case 's': SaveCursor(); break;
                case 'u': RestoreCursor(); break;
                case 't': break;
            }
        }

        // 「刪除行」從游標行往上捲（不進捲動緩衝）
        void ScrollUp2(int n)
        {
            n = Math.Min(n, bottom - top + 1);
            for (int k = 0; k < n; k++)
            {
                for (int i = top; i < bottom; i++) scr[i] = scr[i + 1];
                scr[bottom] = new Line(cols, bg);
            }
        }

        void PrivMode(int m, bool on)
        {
            switch (m)
            {
                case 1: appCursor = on; break;
                case 6: originMode = on; cx = 0; cy = on ? top : 0; break;
                case 7: autoWrap = on; break;
                case 25: cursorOn = on; break;
                case 47: case 1047: SetAlt(on, m == 1047); break;
                case 1048: if (on) SaveCursor(); else RestoreCursor(); break;
                case 1049:
                    if (on) { SaveCursor(); SetAlt(true, true); }
                    else { SetAlt(false, false); RestoreCursor(); }
                    break;
                case 1000: case 1002: case 1003: mouseMode = on ? m : 0; break;
                case 1006: mouseSgr = on; break;
                case 2004: bracketPaste = on; break;
            }
        }

        void SetAlt(bool on, bool clear)
        {
            if (on == altActive) return;
            altActive = on;
            scr = on ? alt : main;
            if (on && clear) for (int i = 0; i < rows; i++) alt[i] = new Line(cols, bg);
            viewOff = 0;
            hasSel = false;
            wrapPending = false;
        }

        void Sgr(int[] p, int count)
        {
            if (count == 0) { fg = bg = DEF; fl = 0; return; }
            for (int i = 0; i < count; i++)
            {
                int v = p[i];
                if (v == 0) { fg = bg = DEF; fl = 0; }
                else if (v == 1) fl |= F_BOLD;
                else if (v == 2) fl |= F_DIM;
                else if (v == 4) fl |= F_UNDER;
                else if (v == 7) fl |= F_INV;
                else if (v == 22) fl = (byte)(fl & ~(F_BOLD | F_DIM));
                else if (v == 24) fl = (byte)(fl & ~F_UNDER);
                else if (v == 27) fl = (byte)(fl & ~F_INV);
                else if (v >= 30 && v <= 37) fg = v - 30;
                else if (v == 39) fg = DEF;
                else if (v >= 40 && v <= 47) bg = v - 40;
                else if (v == 49) bg = DEF;
                else if (v >= 90 && v <= 97) fg = v - 90 + 8;
                else if (v >= 100 && v <= 107) bg = v - 100 + 8;
                else if (v == 38 || v == 48)
                {
                    int col = DEF;
                    if (i + 2 < count && p[i + 1] == 5) { col = p[i + 2] & 255; i += 2; }
                    else if (i + 4 < count && p[i + 1] == 2) { col = 0x1000000 | ((p[i + 2] & 255) << 16) | ((p[i + 3] & 255) << 8) | (p[i + 4] & 255); i += 4; }
                    else break;
                    if (v == 38) fg = col; else bg = col;
                }
            }
        }

        void EraseDisplay(int mode)
        {
            wrapPending = false;
            if (mode == 0)
            {
                EraseLine(0);
                for (int r = cy + 1; r < rows; r++) scr[r] = new Line(cols, bg);
            }
            else if (mode == 1)
            {
                EraseLine(1);
                for (int r = 0; r < cy; r++) scr[r] = new Line(cols, bg);
            }
            else if (mode == 2)
            {
                for (int r = 0; r < rows; r++) scr[r] = new Line(cols, bg);
            }
            else if (mode == 3) { back.Clear(); viewOff = 0; hasSel = false; }
        }

        void EraseLine(int mode)
        {
            Line l = scr[cy];
            int a = mode == 0 ? cx : 0, b = mode == 1 ? cx : cols - 1;
            for (int i = a; i <= b && i < cols; i++) l.C[i] = Blank();
            if (mode != 1) l.Wrapped = false;
            wrapPending = false;
        }

        void SaveCursor()
        {
            int[] s = altActive ? savedAlt : savedMain;
            s[0] = cx; s[1] = cy; s[2] = fg; s[3] = bg; s[4] = fl; s[5] = (g0Line ? 1 : 0) | (originMode ? 2 : 0);
        }

        void RestoreCursor()
        {
            int[] s = altActive ? savedAlt : savedMain;
            cx = Math.Min(cols - 1, s[0]); cy = Math.Min(rows - 1, s[1]); fg = s[2]; bg = s[3]; fl = (byte)s[4];
            g0Line = (s[5] & 1) != 0; originMode = (s[5] & 2) != 0;
            wrapPending = false;
        }

        void SoftReset()
        {
            cursorOn = true; insertMode = false; originMode = false; autoWrap = true; appCursor = false;
            top = 0; bottom = rows - 1; fg = bg = DEF; fl = 0; g0Line = g1Line = shiftOut = false;
        }

        void Reset()
        {
            SoftReset();
            SetAlt(false, false);
            main = NewScreen(cols, rows); alt = NewScreen(cols, rows); scr = main;
            cx = cy = 0; wrapPending = false; tabs = NewTabs(cols);
            mouseMode = 0; mouseSgr = false; bracketPaste = false; title = "";
        }

        // ======================================================================
        // 大小調整
        // ======================================================================

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (font == null) return;
            int w = ClientSize.Width - sb.Width - 4, h = ClientSize.Height - 4;
            int nc = Math.Max(10, w / cw), nr = Math.Max(3, h / ch);
            lock (sync) { if (nc != cols || nr != rows) ResizeBuffers(nc, nr); }
            UpdateScrollBar();
            resizeTimer.Stop(); resizeTimer.Start();
            Invalidate();
        }

        void ResizeBuffers(int nc, int nr)
        {
            // 寬度改變（例如放大字體）時重新折行，像 Windows Terminal：內容不會被切掉
            if (nc != cols && !altActive)
            {
                alt = ResizeScreen(alt, nc, nr, 0, false);
                Reflow(nc, nr);
                return;
            }
            // 主畫面：行數變少時，上面的行推進捲動緩衝，讓游標所在行保持可見
            int drop = 0;
            if (nr < rows && !altActive) drop = Math.Max(0, cy - (nr - 1));
            else if (nr < rows) drop = Math.Max(0, cy - (nr - 1));
            main = ResizeScreen(main, nc, nr, altActive ? 0 : drop, !altActive);
            alt = ResizeScreen(alt, nc, nr, altActive ? drop : 0, false);
            cy -= drop;
            cols = nc; rows = nr;
            scr = altActive ? alt : main;
            cx = Math.Min(cx, cols - 1); cy = Math.Max(0, Math.Min(cy, rows - 1));
            top = 0; bottom = rows - 1;
            tabs = NewTabs(cols);
            wrapPending = false;
            viewOff = Math.Min(viewOff, back.Count);
            hasSel = false;
        }

        static bool IsBlank(Cell c) { return c.C == ' ' && c.C2 == '\0' && c.Bg == DEF && (c.F & (F_UNDER | F_INV)) == 0; }

        // 把捲動緩衝 + 主畫面接回一行一行的原始內容，再依新的寬度重新折行；游標跟著原來的字走
        void Reflow(int nc, int nr)
        {
            int used = cy;
            for (int i = main.Length - 1; i > used; i--)
            {
                bool any = false;
                foreach (Cell c in main[i].C) if (!IsBlank(c)) { any = true; break; }
                if (any) { used = i; break; }
            }
            List<Line> src = new List<Line>(back);
            for (int i = 0; i <= used && i < main.Length; i++) src.Add(main[i]);
            int curLine = back.Count + cy;

            // 1. 接成邏輯行；記住游標在第幾個邏輯行的第幾格
            List<List<Cell>> logical = new List<List<Cell>>();
            int curLogical = 0, curOff = 0;
            List<Cell> cur = null;
            for (int i = 0; i < src.Count; i++)
            {
                if (cur == null) { cur = new List<Cell>(); logical.Add(cur); }
                Line l = src[i];
                if (i == curLine) { curLogical = logical.Count - 1; curOff = cur.Count + Math.Min(cx, l.C.Length); }
                int n = l.C.Length;
                if (!l.Wrapped || i == src.Count - 1)
                {
                    while (n > 0 && IsBlank(l.C[n - 1])) n--;
                    if (i == curLine) n = Math.Max(n, Math.Min(cx, l.C.Length));
                }
                for (int k = 0; k < n; k++) cur.Add(l.C[k]);
                if (!l.Wrapped || i == src.Count - 1) cur = null;
            }

            // 2. 依新寬度切行（寬字不拆開）
            List<Line> outL = new List<Line>();
            int newCurRow = 0, newCx = 0;
            for (int li = 0; li < logical.Count; li++)
            {
                List<Cell> cells = logical[li];
                int pos = 0;
                do
                {
                    Line l = new Line(nc, DEF);
                    int x = 0;
                    while (pos < cells.Count && x < nc)
                    {
                        Cell c = cells[pos];
                        if ((c.F & F_WIDE) != 0 && x == nc - 1) break;   // 寬字放不下，換下一行
                        if (li == curLogical && pos == curOff) { newCurRow = outL.Count; newCx = x; }
                        l.C[x++] = c; pos++;
                    }
                    if (li == curLogical && pos == curOff && curOff >= cells.Count) { newCurRow = outL.Count; newCx = Math.Min(x, nc - 1); }
                    l.Wrapped = pos < cells.Count;
                    outL.Add(l);
                } while (pos < cells.Count);
            }
            if (outL.Count == 0) outL.Add(new Line(nc, DEF));

            // 3. 游標那行以前的放進捲動緩衝，畫面從適當位置開始
            int start = Math.Max(0, Math.Max(newCurRow - (nr - 1), outL.Count - nr));
            if (newCurRow - start < 0) start = newCurRow;
            back.Clear();
            for (int i = 0; i < start; i++) back.Add(outL[i]);
            while (back.Count > MaxScrollback) back.RemoveAt(0);
            main = new Line[nr];
            for (int r2 = 0; r2 < nr; r2++) main[r2] = start + r2 < outL.Count ? outL[start + r2] : new Line(nc, DEF);
            cols = nc; rows = nr;
            scr = main;
            cy = Math.Max(0, Math.Min(newCurRow - start, rows - 1));
            cx = Math.Max(0, Math.Min(newCx, cols - 1));
            top = 0; bottom = rows - 1;
            tabs = NewTabs(cols);
            wrapPending = false;
            viewOff = Math.Min(viewOff, back.Count);
            hasSel = false;
        }

        Line[] ResizeScreen(Line[] old, int nc, int nr, int drop, bool toBack)
        {
            Line[] s = new Line[nr];
            for (int i = 0; i < drop && i < old.Length; i++)
                if (toBack) { back.Add(old[i]); if (back.Count > MaxScrollback) back.RemoveAt(0); }
            for (int r = 0; r < nr; r++)
            {
                int src = r + drop;
                Line l = new Line(nc, DEF);
                if (src < old.Length)
                {
                    Array.Copy(old[src].C, l.C, Math.Min(nc, old[src].C.Length));
                    l.Wrapped = old[src].Wrapped;
                    if ((l.C[nc - 1].F & F_WIDE) != 0) { l.C[nc - 1].C = ' '; l.C[nc - 1].F = 0; }
                }
                s[r] = l;
            }
            return s;
        }

        void UpdateScrollBar()
        {
            int total, vo; bool altOn;
            lock (sync) { total = back.Count; vo = viewOff; altOn = altActive; }
            sb.Enabled = !altOn && total > 0;
            sb.Minimum = 0;
            sb.LargeChange = Math.Max(1, rows);
            sb.SmallChange = 1;
            sb.Maximum = total + sb.LargeChange - 1;
            sb.Value = Math.Max(0, Math.Min(total, total - vo));
        }

        // ======================================================================
        // 繪製
        // ======================================================================

        Color ColorOf(int c, bool isFg, byte f)
        {
            if (c == DEF) return isFg ? DefFg : DefBg;
            if ((c & 0x1000000) != 0) return Color.FromArgb((c >> 16) & 255, (c >> 8) & 255, c & 255);
            if (isFg && (f & F_BOLD) != 0 && c < 8) c += 8;   // 粗體用亮色
            return Pal[c & 255];
        }

        Line ViewLine(int r)
        {
            if (altActive) return scr[r];
            int idx = back.Count - viewOff + r;
            if (idx < back.Count) return idx >= 0 ? back[idx] : null;
            return scr[idx - back.Count];
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(DefBg);
            lock (sync)
            {
                const int ox = 2, oy = 2;
                int selS = 0, selE = 0, sl0 = 0, sc0 = 0, sl1 = 0, sc1 = 0;
                if (hasSel) NormSel(out sl0, out sc0, out sl1, out sc1);
                int baseAbs = altActive ? 0 : back.Count - viewOff;
                StringBuilder run = new StringBuilder();
                for (int r = 0; r < rows; r++)
                {
                    Line l = ViewLine(r);
                    if (l == null) continue;
                    int y = oy + r * ch;
                    int abs = baseAbs + r;
                    selS = int.MaxValue; selE = -1;
                    if (hasSel && abs >= sl0 && abs <= sl1) { selS = abs == sl0 ? sc0 : 0; selE = abs == sl1 ? sc1 : int.MaxValue; }
                    int n = Math.Min(cols, l.C.Length);
                    // 背景
                    for (int x = 0; x < n; )
                    {
                        Color bgc = CellBg(l.C[x], x >= selS && x < selE);
                        int x2 = x + 1;
                        while (x2 < n && CellBg(l.C[x2], x2 >= selS && x2 < selE) == bgc) x2++;
                        if (bgc != DefBg) using (SolidBrush b = new SolidBrush(bgc)) g.FillRectangle(b, ox + x * cw, y, (x2 - x) * cw, ch);
                        x = x2;
                    }
                    // 文字：ASCII 同樣式的一段一起畫；其他字元（中文、框線）逐字對齊格子畫
                    for (int x = 0; x < n; )
                    {
                        Cell c = l.C[x];
                        if ((c.F & F_WIDE2) != 0 || (c.C == ' ' && (c.F & F_UNDER) == 0)) { x++; continue; }
                        bool sel = x >= selS && x < selE;
                        Color fgc = CellFg(c, sel);
                        Font f = (c.F & F_BOLD) != 0 ? fontBold : font;
                        if (c.C < 0x7f && c.C2 == '\0')
                        {
                            run.Length = 0;
                            int x2 = x;
                            while (x2 < n && l.C[x2].C < 0x7f && l.C[x2].C2 == '\0' && (l.C[x2].F & ~F_INV) == (c.F & ~F_INV) && CellFg(l.C[x2], x2 >= selS && x2 < selE) == fgc)
                            { run.Append(l.C[x2].C); x2++; }
                            TextRenderer.DrawText(g, run.ToString(), f, new Point(ox + x * cw, y), fgc, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                            if ((c.F & F_UNDER) != 0) using (Pen pen = new Pen(fgc)) g.DrawLine(pen, ox + x * cw, y + ch - 2, ox + x2 * cw - 1, y + ch - 2);
                            x = x2;
                        }
                        else
                        {
                            int w = (c.F & F_WIDE) != 0 ? 2 : 1;
                            string t = c.C2 != '\0' ? new string(new char[] { c.C, c.C2 }) : c.C.ToString();
                            Rectangle rc = new Rectangle(ox + x * cw, y, w * cw, ch);
                            TextRenderer.DrawText(g, t, f, rc, fgc, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoClipping);
                            if ((c.F & F_UNDER) != 0) using (Pen pen = new Pen(fgc)) g.DrawLine(pen, rc.Left, y + ch - 2, rc.Right - 1, y + ch - 2);
                            x += w;
                        }
                    }
                }
                // 游標
                if (cursorOn && viewOff == 0)
                {
                    int x = Math.Min(cx, cols - 1);
                    bool wide = (scr[cy].C[x].F & F_WIDE) != 0;
                    Rectangle rc = new Rectangle(ox + x * cw, oy + cy * ch, (wide ? 2 : 1) * cw, ch);
                    if (Focused)
                    {
                        using (SolidBrush b = new SolidBrush(Color.FromArgb(200, 220, 220, 220))) g.FillRectangle(b, rc);
                        Cell c = scr[cy].C[x];
                        if (c.C != ' ')
                        {
                            string t = c.C2 != '\0' ? new string(new char[] { c.C, c.C2 }) : c.C.ToString();
                            TextRenderer.DrawText(g, t, (c.F & F_BOLD) != 0 ? fontBold : font, rc, DefBg, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoClipping);
                        }
                    }
                    else using (Pen pen = new Pen(Color.FromArgb(200, 200, 200))) g.DrawRectangle(pen, rc.X, rc.Y, rc.Width - 1, rc.Height - 1);
                }
            }
        }

        Color CellBg(Cell c, bool sel)
        {
            bool inv = ((c.F & F_INV) != 0) ^ sel;
            return inv ? ColorOf(c.Fg, true, c.F) : ColorOf(c.Bg, false, c.F);
        }

        Color CellFg(Cell c, bool sel)
        {
            bool inv = ((c.F & F_INV) != 0) ^ sel;
            Color col = inv ? ColorOf(c.Bg, false, c.F) : ColorOf(c.Fg, true, c.F);
            if ((c.F & F_DIM) != 0) col = Color.FromArgb(col.R * 2 / 3, col.G * 2 / 3, col.B * 2 / 3);
            return col;
        }

        // ======================================================================
        // 鍵盤
        // ======================================================================

        protected override bool IsInputKey(Keys keyData) { return true; }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            // Alt+字母送給遠端（例如 nano、emacs），不要被視窗功能表吃掉
            if ((keyData & Keys.Alt) != 0 && (keyData & Keys.Control) == 0)
            {
                Keys k = keyData & Keys.KeyCode;
                if ((k >= Keys.A && k <= Keys.Z) || (k >= Keys.D0 && k <= Keys.D9) || k == Keys.OemPeriod || k == Keys.Oemcomma)
                {
                    char c = (char)k;
                    if (k >= Keys.A && k <= Keys.Z && (keyData & Keys.Shift) == 0) c = char.ToLowerInvariant(c);
                    if (k == Keys.OemPeriod) c = '.'; if (k == Keys.Oemcomma) c = ',';
                    SendKey("\x1b" + c);
                    return true;
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            bool shift = e.Shift, ctrl = e.Control, alt = e.Alt;
            int mod = 1 + (shift ? 1 : 0) + (alt ? 2 : 0) + (ctrl ? 4 : 0);
            string s = null;
            // 本機功能
            if (ctrl && shift && e.KeyCode == Keys.C) { CopySelection(); e.SuppressKeyPress = true; return; }
            if (ctrl && shift && e.KeyCode == Keys.V) { PasteClipboard(); e.SuppressKeyPress = true; return; }
            if (shift && !ctrl && e.KeyCode == Keys.Insert) { PasteClipboard(); e.SuppressKeyPress = true; return; }
            if (ctrl && !shift && (e.KeyCode == Keys.Oemplus || e.KeyCode == Keys.Add)) { SetFont(font.Size + 1); e.SuppressKeyPress = true; return; }
            if (ctrl && !shift && (e.KeyCode == Keys.OemMinus || e.KeyCode == Keys.Subtract)) { SetFont(font.Size - 1); e.SuppressKeyPress = true; return; }
            if (shift && !ctrl && (e.KeyCode == Keys.PageUp || e.KeyCode == Keys.PageDown))
            {
                ScrollView(e.KeyCode == Keys.PageUp ? rows - 1 : -(rows - 1));
                e.SuppressKeyPress = true; return;
            }
            switch (e.KeyCode)
            {
                case Keys.Up: s = Arrow('A', mod); break;
                case Keys.Down: s = Arrow('B', mod); break;
                case Keys.Right: s = Arrow('C', mod); break;
                case Keys.Left: s = Arrow('D', mod); break;
                case Keys.Home: s = Arrow('H', mod); break;
                case Keys.End: s = Arrow('F', mod); break;
                case Keys.Insert: s = Tilde(2, mod); break;
                case Keys.Delete: s = Tilde(3, mod); break;
                case Keys.PageUp: s = Tilde(5, mod); break;
                case Keys.PageDown: s = Tilde(6, mod); break;
                case Keys.F1: s = Fkey('P', mod); break;
                case Keys.F2: s = Fkey('Q', mod); break;
                case Keys.F3: s = Fkey('R', mod); break;
                case Keys.F4: s = Fkey('S', mod); break;
                case Keys.F5: s = Tilde(15, mod); break;
                case Keys.F6: s = Tilde(17, mod); break;
                case Keys.F7: s = Tilde(18, mod); break;
                case Keys.F8: s = Tilde(19, mod); break;
                case Keys.F9: s = Tilde(20, mod); break;
                case Keys.F10: s = Tilde(21, mod); break;
                case Keys.F11: s = Tilde(23, mod); break;
                case Keys.F12: s = Tilde(24, mod); break;
                case Keys.Tab: if (shift) s = "\x1b[Z"; break;
                case Keys.Space: if (ctrl) s = "\0"; break;
                case Keys.D2: if (ctrl && !shift) s = "\0"; break;
            }
            if (s != null) { SendKey(s); e.SuppressKeyPress = true; e.Handled = true; }
        }

        string Arrow(char c, int mod)
        {
            if (mod > 1) return "\x1b[1;" + mod + c;
            return (appCursor ? "\x1bO" : "\x1b[") + c;
        }
        static string Tilde(int n, int mod) { return mod > 1 ? "\x1b[" + n + ";" + mod + "~" : "\x1b[" + n + "~"; }
        static string Fkey(char c, int mod) { return mod > 1 ? "\x1b[1;" + mod + c : "\x1bO" + c; }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            char c = e.KeyChar;
            if (c == '\b') SendKey("\x7f");
            else if (c == '\r') SendKey("\r");
            else SendKey(c.ToString());
            e.Handled = true;
        }

        void SendKey(string s)
        {
            bool redraw = false;
            lock (sync) { if (viewOff != 0) { viewOff = 0; redraw = true; } if (hasSel) { hasSel = false; redraw = true; } }
            if (redraw) RequestRedraw();
            if (Input != null) Input(Encoding.UTF8.GetBytes(s));
        }

        public void PasteClipboard()
        {
            string t;
            try { t = Clipboard.GetText(); } catch { return; }
            if (string.IsNullOrEmpty(t)) return;
            t = t.Replace("\r\n", "\r").Replace('\n', '\r');
            if (bracketPaste) t = "\x1b[200~" + t.Replace("\x1b[201~", "") + "\x1b[201~";
            SendKey(t);
        }

        // ======================================================================
        // 滑鼠：選取、捲動、轉送給全螢幕程式
        // ======================================================================

        void CellAt(Point p, out int abs, out int col)
        {
            int r = Math.Max(0, Math.Min(rows - 1, (p.Y - 2) / ch));
            col = Math.Max(0, Math.Min(cols, (p.X - 2 + cw / 2) / cw));
            abs = (altActive ? 0 : back.Count - viewOff) + r;
        }

        bool MouseToApp(MouseEventArgs e) { return mouseMode != 0 && (ModifierKeys & Keys.Shift) == 0; }

        void SendMouse(int button, Point p, bool press, bool motion)
        {
            int x = Math.Max(0, Math.Min(cols - 1, (p.X - 2) / cw)) + 1, y = Math.Max(0, Math.Min(rows - 1, (p.Y - 2) / ch)) + 1;
            int b = button + (motion ? 32 : 0);
            if ((ModifierKeys & Keys.Control) != 0) b += 16;
            if (mouseSgr) SendKeyRaw("\x1b[<" + b + ";" + x + ";" + y + (press ? "M" : "m"));
            else
            {
                if (!press) b = 3;
                if (x > 222 || y > 222) return;
                SendKeyRaw("\x1b[M" + (char)(32 + b) + (char)(32 + x) + (char)(32 + y));
            }
        }

        void SendKeyRaw(string s)
        {
            if (Input == null) return;
            byte[] b = new byte[s.Length];
            for (int i = 0; i < s.Length; i++) b[i] = (byte)Math.Min(255, (int)s[i]);
            if (mouseSgr) b = Encoding.ASCII.GetBytes(s);
            Input(b);
        }

        static int ButtonCode(MouseButtons b) { return b == MouseButtons.Left ? 0 : b == MouseButtons.Middle ? 1 : b == MouseButtons.Right ? 2 : 0; }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (MouseToApp(e) && e.Button != MouseButtons.Right) { SendMouse(ButtonCode(e.Button), e.Location, true, false); return; }
            if (e.Button != MouseButtons.Left) return;
            lock (sync)
            {
                int abs, col; CellAt(e.Location, out abs, out col);
                if (e.Clicks == 2) { SelectWord(abs, col); selecting = false; }
                else { selAL = selBL = abs; selAC = selBC = col; selecting = true; hasSel = false; }
            }
            if (e.Clicks == 2) CopySelection();
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (MouseToApp(e))
            {
                if ((mouseMode == 1002 && e.Button != MouseButtons.None) || mouseMode == 1003)
                    SendMouse(e.Button == MouseButtons.None ? 3 : ButtonCode(e.Button), e.Location, true, true);
                return;
            }
            if (!selecting) return;
            lock (sync)
            {
                int abs, col; CellAt(e.Location, out abs, out col);
                selBL = abs; selBC = col;
                hasSel = selAL != selBL || selAC != selBC;
            }
            if (e.Y < 0) ScrollView(1); else if (e.Y > ClientSize.Height) ScrollView(-1);
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (MouseToApp(e) && e.Button != MouseButtons.Right) { SendMouse(ButtonCode(e.Button), e.Location, false, false); return; }
            if (selecting) { selecting = false; if (hasSel) CopySelection(); }   // 選取就自動複製（和 MobaXterm 一樣）
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if ((ModifierKeys & Keys.Control) != 0) { SetFont(font.Size + (e.Delta > 0 ? 1 : -1)); return; }
            int lines = Math.Max(1, Math.Abs(e.Delta) / 120) * 3;
            if (MouseToApp(e)) { for (int i = 0; i < lines / 3; i++) SendMouse(e.Delta > 0 ? 64 : 65, e.Location, true, false); return; }
            if (altActive)
            {
                // 全螢幕程式（vim、less）沒開滑鼠：滾輪當上下鍵
                string k = Arrow(e.Delta > 0 ? 'A' : 'B', 1);
                StringBuilder sbk = new StringBuilder();
                for (int i = 0; i < lines; i++) sbk.Append(k);
                if (Input != null) Input(Encoding.ASCII.GetBytes(sbk.ToString()));
                return;
            }
            ScrollView(e.Delta > 0 ? lines : -lines);
        }

        void ScrollView(int delta)
        {
            lock (sync) { if (altActive) return; viewOff = Math.Max(0, Math.Min(back.Count, viewOff + delta)); }
            UpdateScrollBar(); Invalidate();
        }

        Line AbsLine(int abs)
        {
            if (altActive) return abs >= 0 && abs < rows ? scr[abs] : null;
            if (abs < 0) return null;
            if (abs < back.Count) return back[abs];
            abs -= back.Count;
            return abs < rows ? scr[abs] : null;
        }

        void NormSel(out int l0, out int c0, out int l1, out int c1)
        {
            if (selAL < selBL || (selAL == selBL && selAC <= selBC)) { l0 = selAL; c0 = selAC; l1 = selBL; c1 = selBC; }
            else { l0 = selBL; c0 = selBC; l1 = selAL; c1 = selAC; }
        }

        void SelectWord(int abs, int col)
        {
            Line l = AbsLine(abs);
            if (l == null || col >= l.C.Length) return;
            Func<char, bool> word = delegate (char c) { return c > ' ' && "\"'`()[]{}<>|;,".IndexOf(c) < 0; };
            if (!word(l.C[Math.Min(col, l.C.Length - 1)].C)) return;
            int a = col, b = col;
            while (a > 0 && word(l.C[a - 1].C)) a--;
            while (b < l.C.Length && (word(l.C[b].C) || (l.C[b].F & F_WIDE2) != 0)) b++;
            selAL = selBL = abs; selAC = a; selBC = b; hasSel = b > a;
        }

        string SelectedText()
        {
            StringBuilder s = new StringBuilder();
            lock (sync)
            {
                if (!hasSel) return "";
                int l0, c0, l1, c1; NormSel(out l0, out c0, out l1, out c1);
                for (int li = l0; li <= l1; li++)
                {
                    Line l = AbsLine(li);
                    if (l == null) continue;
                    int a = li == l0 ? c0 : 0, b = li == l1 ? Math.Min(c1, l.C.Length) : l.C.Length;
                    StringBuilder ln = new StringBuilder();
                    for (int x = a; x < b; x++)
                    {
                        if ((l.C[x].F & F_WIDE2) != 0) continue;
                        ln.Append(l.C[x].C); if (l.C[x].C2 != '\0') ln.Append(l.C[x].C2);
                    }
                    string t = ln.ToString();
                    if (li != l1 || b >= l.C.Length) t = t.TrimEnd(' ');
                    s.Append(t);
                    if (li != l1 && !l.Wrapped) s.Append("\r\n");
                }
            }
            return s.ToString();
        }

        public void CopySelection()
        {
            string t = SelectedText();
            if (t.Length > 0) try { Clipboard.SetText(t); } catch { }
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { resizeTimer.Dispose(); if (font != null) { font.Dispose(); fontBold.Dispose(); } }
            base.Dispose(disposing);
        }
    }
}
