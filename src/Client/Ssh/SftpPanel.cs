using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Renci.SshNet;
using Renci.SshNet.Sftp;

namespace RemoteControl
{
    /// <summary>左邊的遠端檔案欄（SFTP）：瀏覽、上傳、下載、拖曳上傳、新資料夾、改名、刪除。</summary>
    class SftpPanel : UserControl
    {
        public event Action<string> CdInTerminal;

        readonly TextBox pathBox = new TextBox();
        readonly ListView view = new ListView();
        readonly ImageList icons = new ImageList();
        readonly ToggleSwitch followBtn = new ToggleSwitch();
        readonly Label status = new Label();
        readonly ProgressBar progress = new ProgressBar();
        SftpClient sftp;
        string cwd = "", home = "";
        BlockingCollection<Action> jobs;
        Thread worker;
        volatile bool cancel;
        readonly Dictionary<string, int> iconIndex = new Dictionary<string, int>();

        public bool Follow { get { return followBtn.Checked && sftp != null; } }

        public SftpPanel()
        {
            Font = new Font("Microsoft JhengHei UI", 9f);

            BackColor = Theme.Window;
            ToolStrip bar = new ToolStrip(); bar.GripStyle = ToolStripGripStyle.Hidden; bar.Dock = DockStyle.Top; Theme.Style(bar);
            bar.Items.Add(Btn("↑", L.T("上一層", "Up one level"), delegate { GoUp(); }));
            bar.Items.Add(Btn("⟳", L.T("重新整理", "Refresh"), delegate { Navigate(cwd); }));
            bar.Items.Add(Btn("⌂", L.T("家目錄", "Home folder"), delegate { Navigate(home); }));
            bar.Items.Add(new ToolStripSeparator());
            bar.Items.Add(Btn(L.T("上傳", "Upload"), L.T("把這台電腦的檔案上傳到目前資料夾（也可以直接拖曳檔案進來）", "Upload files from this PC to the current folder (or drag files in)"), delegate { UploadDialog(); }));
            bar.Items.Add(Btn(L.T("下載", "Download"), L.T("把選取的檔案/資料夾下載到這台電腦", "Download selected files/folders to this PC"), delegate { DownloadSelected(); }));
            bar.Items.Add(Btn(L.T("新資料夾", "New folder"), L.T("在目前資料夾建立新資料夾", "Create a folder here"), delegate { NewFolder(); }));
            bar.Items.Add(Btn(L.T("刪除", "Delete"), L.T("刪除選取的項目", "Delete selected items"), delegate { DeleteSelected(); }));
            followBtn.Text = L.T("跟隨", "Follow"); followBtn.Checked = true; followBtn.AutoSize = true; followBtn.BackColor = Theme.Window;
            ToolStripControlHost followHost = new ToolStripControlHost(followBtn); followHost.Margin = new Padding(4, 1, 2, 1);
            followHost.ToolTipText = L.T("檔案欄自動跟著終端機目前所在的資料夾", "Follow the terminal's current folder");
            bar.Items.Add(new ToolStripSeparator());
            bar.Items.Add(followHost);

            pathBox.Dock = DockStyle.Top;
            pathBox.KeyDown += delegate (object o, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Navigate(pathBox.Text.Trim()); } };

            icons.ColorDepth = ColorDepth.Depth32Bit; icons.ImageSize = new Size(16, 16);
            view.Dock = DockStyle.Fill;
            view.View = View.Details; view.FullRowSelect = true; view.HideSelection = false;
            view.SmallImageList = icons;
            view.AllowDrop = true;
            view.LabelEdit = true;
            view.Columns.Add(L.T("名稱", "Name"), 170);
            view.Columns.Add(L.T("大小", "Size"), 70, HorizontalAlignment.Right);
            view.Columns.Add(L.T("修改時間", "Modified"), 115);
            view.Columns.Add(L.T("權限", "Mode"), 80);
            view.DoubleClick += delegate { Open(); };
            view.KeyDown += delegate (object o, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) Open();
                else if (e.KeyCode == Keys.Back) GoUp();
                else if (e.KeyCode == Keys.Delete) DeleteSelected();
                else if (e.KeyCode == Keys.F2 && view.SelectedItems.Count == 1 && view.SelectedItems[0].Tag != null) view.SelectedItems[0].BeginEdit();
                else if (e.KeyCode == Keys.F5) Navigate(cwd);
            };
            view.BeforeLabelEdit += delegate (object o, LabelEditEventArgs e) { if (view.Items[e.Item].Tag == null) e.CancelEdit = true; };
            view.AfterLabelEdit += delegate (object o, LabelEditEventArgs e)
            {
                ISftpFile f = view.Items[e.Item].Tag as ISftpFile;
                if (f == null || string.IsNullOrEmpty(e.Label) || e.Label == f.Name || e.Label.Contains("/")) { e.CancelEdit = true; return; }
                string to = Join(cwd, e.Label);
                Run(L.T("改名", "Renaming"), delegate { sftp.RenameFile(f.FullName, to); }, true);
            };
            view.DragEnter += delegate (object o, DragEventArgs e) { e.Effect = sftp != null && !draggingOut && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; };
            view.DragDrop += delegate (object o, DragEventArgs e)
            {
                string[] paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (paths != null) Upload(paths, cwd);
            };
            view.ContextMenuStrip = BuildMenu();
            // 把檔案/資料夾拖到桌面或任何資料夾 = 下載（放開滑鼠時才真正下載）
            view.ItemDrag += delegate (object o, ItemDragEventArgs e) { if (e.Button == MouseButtons.Left) DragOut(); };

            Panel bottom = new Panel(); bottom.Dock = DockStyle.Bottom; bottom.Height = 42;
            status.Dock = DockStyle.Fill; status.TextAlign = ContentAlignment.MiddleLeft; status.AutoEllipsis = true;
            progress.Dock = DockStyle.Bottom; progress.Height = 6; progress.Visible = false;
            bottom.Controls.Add(status); bottom.Controls.Add(progress);

            // 圓角：路徑欄、檔案清單都放在圓角外框裡
            Panel pathWrap = new Panel(); pathWrap.Dock = DockStyle.Top; pathWrap.Height = 36; pathWrap.Padding = new Padding(6, 3, 6, 5); pathWrap.BackColor = Theme.Window;
            pathBox.Dock = DockStyle.Fill; pathWrap.Controls.Add(pathBox);
            CardPanel card = new CardPanel(); card.Dock = DockStyle.Fill; card.Padding = new Padding(6);
            Panel cardWrap = new Panel(); cardWrap.Dock = DockStyle.Fill; cardWrap.Padding = new Padding(6, 0, 6, 0); cardWrap.BackColor = Theme.Window;
            view.BorderStyle = BorderStyle.None; view.Dock = DockStyle.Fill;
            card.Controls.Add(view); cardWrap.Controls.Add(card);
            bottom.BackColor = Theme.Window; bottom.Padding = new Padding(8, 0, 8, 0); status.ForeColor = Theme.Muted;

            Controls.Add(cardWrap);
            Controls.Add(pathWrap);
            Controls.Add(bar);
            Controls.Add(bottom);
            RoundHost.Wrap(pathBox);

            // Ctrl + 滾輪（或 Ctrl + = / - / 0）放大縮小檔案清單
            view.MouseWheel += delegate (object o, MouseEventArgs e)
            {
                if ((ModifierKeys & Keys.Control) == 0) return;
                HandledMouseEventArgs h = e as HandledMouseEventArgs;
                if (h != null) h.Handled = true;
                SetZoom(zoom + (e.Delta > 0 ? 0.1f : -0.1f));
            };
            view.KeyDown += delegate (object o, KeyEventArgs e)
            {
                if (!e.Control) return;
                if (e.KeyCode == Keys.Oemplus || e.KeyCode == Keys.Add) { SetZoom(zoom + 0.1f); e.Handled = true; }
                else if (e.KeyCode == Keys.OemMinus || e.KeyCode == Keys.Subtract) { SetZoom(zoom - 0.1f); e.Handled = true; }
                else if (e.KeyCode == Keys.D0 || e.KeyCode == Keys.NumPad0) { SetZoom(1f); e.Handled = true; }
            };
            if (Math.Abs(zoom - 1f) > 0.01f) ApplyZoom(1f);
            SetStatus(L.T("連線中…", "Connecting..."));
            AddIcon("dir", true, "");
            AddIcon("up", true, "");
        }

        static ToolStripButton Btn(string text, string tip, EventHandler click)
        {
            ToolStripButton b = new ToolStripButton(text); b.ToolTipText = tip; b.Click += click;
            b.DisplayStyle = ToolStripItemDisplayStyle.Text;
            return b;
        }

        ContextMenuStrip BuildMenu()
        {
            ContextMenuStrip m = new ContextMenuStrip();
            ToolStripMenuItem open = new ToolStripMenuItem(L.T("開啟", "Open"), null, delegate { Open(); });
            ToolStripMenuItem dl = new ToolStripMenuItem(L.T("下載到這台電腦…", "Download to this PC..."), null, delegate { DownloadSelected(); });
            ToolStripMenuItem ul = new ToolStripMenuItem(L.T("上傳檔案到這裡…", "Upload files here..."), null, delegate { UploadDialog(); });
            ToolStripMenuItem nf = new ToolStripMenuItem(L.T("新資料夾", "New folder"), null, delegate { NewFolder(); });
            ToolStripMenuItem rn = new ToolStripMenuItem(L.T("改名", "Rename") + "\tF2", null, delegate { if (view.SelectedItems.Count == 1) view.SelectedItems[0].BeginEdit(); });
            ToolStripMenuItem del = new ToolStripMenuItem(L.T("刪除", "Delete") + "\tDel", null, delegate { DeleteSelected(); });
            ToolStripMenuItem cp = new ToolStripMenuItem(L.T("複製路徑", "Copy path"), null, delegate
            {
                List<string> p = new List<string>();
                foreach (ISftpFile f in Selected()) p.Add(f.FullName);
                if (p.Count == 0) p.Add(cwd);
                try { Clipboard.SetText(string.Join("\r\n", p.ToArray())); } catch { }
            });
            ToolStripMenuItem cd = new ToolStripMenuItem(L.T("終端機切換到這個資料夾", "cd here in terminal"), null, delegate
            {
                string d = cwd;
                List<ISftpFile> s = Selected();
                if (s.Count == 1 && s[0].IsDirectory) d = s[0].FullName;
                if (CdInTerminal != null && d.Length > 0) CdInTerminal(d);
            });
            m.Items.AddRange(new ToolStripItem[] { open, dl, ul, new ToolStripSeparator(), nf, rn, del, new ToolStripSeparator(), cp, cd });
            m.Opening += delegate
            {
                int n = Selected().Count;
                bool on = sftp != null;
                open.Enabled = on && n == 1; dl.Enabled = on && n > 0; rn.Enabled = on && n == 1; del.Enabled = on && n > 0;
                ul.Enabled = nf.Enabled = cd.Enabled = on;
            };
            return m;
        }

        // ===== 連線狀態 =====

        public void Attach(SftpClient c)
        {
            ThreadPool.QueueUserWorkItem(delegate { CleanDragTemp(); });
            Detach();
            sftp = c;
            cancel = false;
            jobs = new BlockingCollection<Action>();
            BlockingCollection<Action> q = jobs;
            worker = new Thread(delegate () { foreach (Action a in q.GetConsumingEnumerable()) { try { a(); } catch { } } });
            worker.IsBackground = true;
            worker.Start();
            string h = "";
            Run(null, delegate { h = c.WorkingDirectory; }, false, delegate { home = h; Navigate(h); });
        }

        public void Detach()
        {
            cancel = true;
            BlockingCollection<Action> q = jobs; jobs = null;
            if (q != null) q.CompleteAdding();
            SftpClient c = sftp; sftp = null;
            if (c != null) ThreadPool.QueueUserWorkItem(delegate { try { c.Disconnect(); c.Dispose(); } catch { } });
            if (IsHandleCreated && !IsDisposed) { view.Items.Clear(); SetStatus(L.T("未連線", "Not connected")); progress.Visible = false; }
        }

        public void ShowError(string msg) { SetStatus(msg, true); }

        public void FollowTo(string dir) { if (dir != cwd) Navigate(dir); }

        void SetStatus(string s) { SetStatus(s, false); }
        void SetStatus(string s, bool err) { status.Text = s; status.ForeColor = err ? Color.Firebrick : SystemColors.ControlText; }

        // ===== 背景工作（所有 SFTP 操作依序在同一條執行緒做）=====

        void Run(string what, Action work, bool refresh) { Run(what, work, refresh, null); }

        void Run(string what, Action work, bool refresh, MethodInvoker after)
        {
            BlockingCollection<Action> q = jobs;
            if (q == null || q.IsAddingCompleted) return;
            if (what != null) SetStatus(what + "…");
            try
            {
                q.Add(delegate
                {
                    string err = null;
                    try { work(); }
                    catch (Exception ex) { err = ex.Message; }
                    UI(delegate
                    {
                        progress.Visible = false;
                        if (err != null) SetStatus((what ?? L.T("操作", "Operation")) + L.T(" 失敗：", " failed: ") + err, true);
                        else if (what != null) SetStatus(what + L.T(" 完成", " done"));
                        if (after != null && err == null) after();
                        if (refresh) Navigate(cwd, true);
                    });
                });
            }
            catch (InvalidOperationException) { }
        }

        void UI(MethodInvoker m)
        {
            if (!IsHandleCreated || IsDisposed) return;
            try { BeginInvoke(m); } catch { }
        }

        void Progress(string text, long done, long total)
        {
            UI(delegate
            {
                SetStatus(text);
                progress.Visible = total > 0;
                if (total > 0) progress.Value = (int)Math.Max(0, Math.Min(100, done * 100 / total));
            });
        }

        // ===== 瀏覽 =====

        static string Join(string dir, string name) { return dir == "/" ? "/" + name : dir.TrimEnd('/') + "/" + name; }
        static string ParentDir(string dir)
        {
            if (string.IsNullOrEmpty(dir) || dir == "/") return "/";
            string d = dir.TrimEnd('/');
            int i = d.LastIndexOf('/');
            return i <= 0 ? "/" : d.Substring(0, i);
        }

        void GoUp() { if (cwd.Length > 0 && cwd != "/") Navigate(ParentDir(cwd)); }

        void Navigate(string dir) { Navigate(dir, false); }

        void Navigate(string dir, bool keepStatus)
        {
            if (sftp == null || string.IsNullOrEmpty(dir)) return;
            SftpClient c = sftp;
            List<ISftpFile> items = null;
            string err = null;
            BlockingCollection<Action> q = jobs;
            if (q == null || q.IsAddingCompleted) return;
            try
            {
                q.Add(delegate
                {
                    try { items = new List<ISftpFile>(c.ListDirectory(dir)); }
                    catch (Exception ex) { err = ex.Message; }
                    UI(delegate
                    {
                        if (err != null) { SetStatus(dir + "：" + err, true); pathBox.Text = cwd; return; }
                        Show(dir, items);
                        if (!keepStatus) SetStatus(items.Count - CountDots(items) + L.T(" 個項目", " items"));
                    });
                });
            }
            catch (InvalidOperationException) { }
        }

        static int CountDots(List<ISftpFile> items) { int n = 0; foreach (ISftpFile f in items) if (f.Name == "." || f.Name == "..") n++; return n; }

        void Show(string dir, List<ISftpFile> items)
        {
            HashSet<string> selected = new HashSet<string>();
            if (dir == cwd) foreach (ListViewItem it in view.SelectedItems) selected.Add(it.Text);
            cwd = dir; pathBox.Text = dir;
            items.RemoveAll(delegate (ISftpFile f) { return f.Name == "." || f.Name == ".."; });
            items.Sort(delegate (ISftpFile a, ISftpFile b)
            {
                bool da = IsDir(a), db = IsDir(b);
                if (da != db) return da ? -1 : 1;
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
            view.BeginUpdate();
            view.Items.Clear();
            if (dir != "/")
            {
                ListViewItem up = new ListViewItem(".."); up.ImageKey = "up"; up.Tag = null;
                up.SubItems.Add(""); up.SubItems.Add(""); up.SubItems.Add("");
                view.Items.Add(up);
            }
            foreach (ISftpFile f in items)
            {
                ListViewItem it = new ListViewItem(f.Name);
                it.Tag = f;
                it.ImageIndex = IconFor(f);
                it.SubItems.Add(IsDir(f) ? "" : FmtSize(f.Length));
                it.SubItems.Add(f.LastWriteTime.ToString("yyyy-MM-dd HH:mm"));
                it.SubItems.Add(Mode(f));
                if (f.Name.StartsWith(".")) it.ForeColor = Color.Gray;
                if (selected.Contains(f.Name)) it.Selected = true;
                view.Items.Add(it);
            }
            view.EndUpdate();
        }

        // 指向資料夾的捷徑（symlink）也當資料夾
        static bool IsDir(ISftpFile f) { return f.IsDirectory || (f.IsSymbolicLink && f.Attributes != null && f.Attributes.IsDirectory); }

        static string FmtSize(long n)
        {
            if (n < 1024) return n + " B";
            if (n < 1024 * 1024) return (n / 1024.0).ToString("0.#") + " KB";
            if (n < 1024L * 1024 * 1024) return (n / 1024.0 / 1024).ToString("0.#") + " MB";
            return (n / 1024.0 / 1024 / 1024).ToString("0.##") + " GB";
        }

        static string Mode(ISftpFile f)
        {
            char[] m = new char[10];
            m[0] = f.IsDirectory ? 'd' : f.IsSymbolicLink ? 'l' : '-';
            m[1] = f.OwnerCanRead ? 'r' : '-'; m[2] = f.OwnerCanWrite ? 'w' : '-'; m[3] = f.OwnerCanExecute ? 'x' : '-';
            m[4] = f.GroupCanRead ? 'r' : '-'; m[5] = f.GroupCanWrite ? 'w' : '-'; m[6] = f.GroupCanExecute ? 'x' : '-';
            m[7] = f.OthersCanRead ? 'r' : '-'; m[8] = f.OthersCanWrite ? 'w' : '-'; m[9] = f.OthersCanExecute ? 'x' : '-';
            return new string(m);
        }

        // ===== 圖示（用 Windows 依副檔名的圖示）=====

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEINFO { public IntPtr hIcon; public int iIcon; public uint attr; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string name; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string type; }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SHGetFileInfo(string path, uint attr, ref SHFILEINFO info, uint size, uint flags);
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

        // ===== 放大縮小（所有分頁共用，記在 %APPDATA%\RemoteControl\ssh-zoom.txt）=====

        static float zoom = LoadZoom();
        static string ZoomFile { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RemoteControl", "ssh-zoom.txt"); } }
        static float LoadZoom()
        {
            try { float z; if (float.TryParse(File.ReadAllText(ZoomFile).Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out z)) return Math.Max(0.8f, Math.Min(2.5f, z)); }
            catch { }
            return 1f;
        }

        void SetZoom(float z)
        {
            z = (float)Math.Round(Math.Max(0.8f, Math.Min(2.5f, z)), 1);
            if (Math.Abs(z - zoom) < 0.01f) return;
            float old = zoom; zoom = z;
            ApplyZoom(old);
            try { File.WriteAllText(ZoomFile, z.ToString(System.Globalization.CultureInfo.InvariantCulture)); } catch { }
            SetStatus(L.T("檔案清單大小：", "File list size: ") + (int)Math.Round(z * 100) + "%");
        }

        void ApplyZoom(float old)
        {
            view.BeginUpdate();
            try
            {
                view.Font = new Font(Font.FontFamily, 9f * zoom);
                int px = Math.Max(16, (int)Math.Round(16 * zoom));
                if (icons.ImageSize.Width != px)
                {
                    view.SmallImageList = null;
                    iconIndex.Clear(); icons.Images.Clear();
                    icons.ImageSize = new Size(px, px);
                    AddIcon("dir", true, ""); AddIcon("up", true, "");
                    view.SmallImageList = icons;
                    foreach (ListViewItem it in view.Items)
                    {
                        ISftpFile f = it.Tag as ISftpFile;
                        if (f != null) it.ImageIndex = IconFor(f); else it.ImageKey = "up";
                    }
                }
                foreach (ColumnHeader c in view.Columns) c.Width = Math.Max(30, (int)Math.Round(c.Width * zoom / old));
            }
            finally { view.EndUpdate(); }
        }

        int AddIcon(string key, bool dir, string ext)
        {
            int idx;
            if (iconIndex.TryGetValue(key, out idx)) return idx;
            SHFILEINFO info = new SHFILEINFO();
            // SHGFI_ICON | SHGFI_SMALLICON | SHGFI_USEFILEATTRIBUTES
            int px = icons.ImageSize.Width;
            // 放大時改拿 32px 的大圖示再縮放，比較清楚
            IntPtr r = SHGetFileInfo(dir ? "folder" : "file" + ext, dir ? 0x10u : 0x80u, ref info, (uint)Marshal.SizeOf(info), 0x100 | (px > 16 ? 0x0u : 0x1u) | 0x10);
            Image img;
            if (r != IntPtr.Zero && info.hIcon != IntPtr.Zero)
            {
                using (Icon ic = Icon.FromHandle(info.hIcon))
                using (Bitmap src = ic.ToBitmap())
                {
                    Bitmap b = new Bitmap(px, px);
                    using (Graphics g = Graphics.FromImage(b)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.DrawImage(src, 0, 0, px, px); }
                    img = b;
                }
                DestroyIcon(info.hIcon);
            }
            else img = new Bitmap(px, px);
            icons.Images.Add(key, img);
            idx = icons.Images.Count - 1;
            iconIndex[key] = idx;
            return idx;
        }

        int IconFor(ISftpFile f)
        {
            if (IsDir(f)) return AddIcon("dir", true, "");
            string ext = Path.GetExtension(f.Name).ToLowerInvariant();
            if (ext.Length == 0 || ext.Length > 8 || ext.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) ext = ".txt";
            return AddIcon("ext" + ext, false, ext);
        }

        // ===== 動作 =====

        List<ISftpFile> Selected()
        {
            List<ISftpFile> r = new List<ISftpFile>();
            foreach (ListViewItem it in view.SelectedItems) { ISftpFile f = it.Tag as ISftpFile; if (f != null) r.Add(f); }
            return r;
        }

        void Open()
        {
            if (view.SelectedItems.Count != 1) return;
            ListViewItem it = view.SelectedItems[0];
            ISftpFile f = it.Tag as ISftpFile;
            if (f == null) { GoUp(); return; }
            if (IsDir(f)) { Navigate(f.FullName); return; }
            // 檔案：下載到暫存資料夾後用 Windows 預設程式開啟（只是查看；修改後要再上傳）
            string dir = Path.Combine(Path.GetTempPath(), "RemoteControl-ssh", Guid.NewGuid().ToString("N").Substring(0, 8));
            string local = Path.Combine(dir, SafeLocalName(f.Name));
            SftpClient c = sftp;
            Run(L.T("開啟 ", "Opening ") + f.Name, delegate
            {
                Directory.CreateDirectory(dir);
                DownloadFile(c, f.FullName, local, f.Length);
            }, false, delegate { try { Process.Start(local); } catch (Exception ex) { SetStatus(ex.Message, true); } });
        }

        static string SafeLocalName(string n)
        {
            foreach (char ch in Path.GetInvalidFileNameChars()) n = n.Replace(ch, '_');
            return n.Length == 0 ? "_" : n;
        }

        void DownloadFile(SftpClient c, string remote, string local, long size)
        {
            string name = Path.GetFileName(local);
            using (FileStream fs = new FileStream(local, FileMode.Create, FileAccess.Write))
            {
                long last = 0;
                c.DownloadFile(remote, fs, delegate (ulong done)
                {
                    if (cancel) throw new OperationCanceledException();
                    if ((long)done - last > 256 * 1024 || (long)done == size) { last = (long)done; Progress(L.T("下載 ", "Downloading ") + name + "  " + FmtSize((long)done) + " / " + FmtSize(size), (long)done, size); }
                });
            }
            try { File.SetLastWriteTime(local, c.GetLastWriteTime(remote)); } catch { }
        }

        // ===== 拖出去下載 =====

        bool draggingOut;

        /// <summary>
        /// 拖曳用的資料：拖曳途中先給檔案總管「暫存資料夾裡的同名空白項目」（它要先看到檔案清單才肯接受），
        /// 放開滑鼠時才真正把遠端檔案下載進這些暫存路徑，再讓檔案總管複製到放下的位置（桌面、任何資料夾都可以）。
        /// </summary>
        class LazyDrop : DataObject
        {
            public Func<bool> Fetch;      // 下載到 Paths；成功回傳 true
            public string[] Paths;
            bool done, ok;
            public LazyDrop(string[] paths) { Paths = paths; SetData(DataFormats.FileDrop, paths); }
            public override object GetData(string format, bool autoConvert)
            {
                if (format == DataFormats.FileDrop || format == "FileNameW" || format == "FileName")
                {
                    // 放開滑鼠（真的放下）時才下載；拖曳途中只回傳路徑
                    if (!done && (Control.MouseButtons & MouseButtons.Left) == 0) { done = true; ok = Fetch(); }
                    if (done && !ok) return null;
                    if (format == DataFormats.FileDrop) return Paths;
                    return Paths.Length > 0 ? Paths[0] : null;
                }
                return base.GetData(format, autoConvert);
            }
        }

        static string DragTempRoot { get { return Path.Combine(Path.GetTempPath(), "RemoteControl-ssh", "drag"); } }

        // 清掉一天以前留下的拖曳暫存檔
        static void CleanDragTemp()
        {
            try
            {
                if (!Directory.Exists(DragTempRoot)) return;
                foreach (string d in Directory.GetDirectories(DragTempRoot))
                    if (Directory.GetCreationTime(d) < DateTime.Now.AddDays(-1)) { try { Directory.Delete(d, true); } catch { } }
            }
            catch { }
        }

        void DragOut()
        {
            List<ISftpFile> sel = Selected();
            if (sel.Count == 0 || sftp == null) return;
            SftpClient c = sftp;
            // 先在暫存資料夾建立同名的空白檔案/資料夾，讓檔案總管在拖曳途中就看得到要放哪些項目
            string dir = Path.Combine(DragTempRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss-") + Guid.NewGuid().ToString("N").Substring(0, 6));
            string[] paths = new string[sel.Count];
            try
            {
                Directory.CreateDirectory(dir);
                for (int i = 0; i < sel.Count; i++)
                {
                    paths[i] = Path.Combine(dir, SafeLocalName(sel[i].Name));
                    if (IsDir(sel[i])) Directory.CreateDirectory(paths[i]);
                    else File.WriteAllBytes(paths[i], new byte[0]);
                }
            }
            catch (Exception ex) { SetStatus(L.T("無法建立暫存檔：", "Cannot create temp files: ") + ex.Message, true); return; }
            LazyDrop data = new LazyDrop(paths);
            data.Fetch = delegate
            {
                string err = null;
                int count = 0;
                ManualResetEvent finished = new ManualResetEvent(false);
                BlockingCollection<Action> q = jobs;
                if (q == null || q.IsAddingCompleted) return false;
                try
                {
                    q.Add(delegate
                    {
                        try { for (int i = 0; i < sel.Count; i++) count += DownloadAny(c, sel[i], paths[i]); }
                        catch (Exception ex) { err = ex.Message; }
                        finally { finished.Set(); }
                    });
                }
                catch (InvalidOperationException) { return false; }
                // 下載時讓畫面（進度列）繼續更新
                SetStatus(L.T("下載中（拖曳）…", "Downloading (drag)..."));
                while (!finished.WaitOne(50)) Application.DoEvents();
                Application.DoEvents();   // 先把排隊中的進度更新跑完，下面的完成訊息才不會被蓋掉
                progress.Visible = false;
                if (err != null) { SetStatus(L.T("下載失敗：", "Download failed: ") + err, true); return false; }
                SetStatus(L.T("已下載 ", "Downloaded ") + count + L.T(" 個檔案（拖曳）", " files (drag)"));
                return true;
            };
            draggingOut = true;
            try { view.DoDragDrop(data, DragDropEffects.Copy); }
            finally { draggingOut = false; }
        }

        static string lastFolder;

        void DownloadSelected()
        {
            List<ISftpFile> sel = Selected();
            if (sel.Count == 0 || sftp == null) return;
            string target;
            using (FolderBrowserDialog d = new FolderBrowserDialog())
            {
                d.Description = L.T("下載到這台電腦的哪個資料夾？", "Download to which folder on this PC?");
                d.SelectedPath = lastFolder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
                if (d.ShowDialog(FindForm()) != DialogResult.OK) return;
                target = d.SelectedPath;
            }
            lastFolder = target;
            List<string> exist = new List<string>();
            foreach (ISftpFile f in sel) { string p = Path.Combine(target, SafeLocalName(f.Name)); if (File.Exists(p) || Directory.Exists(p)) exist.Add(f.Name); }
            bool overwrite = true;
            if (exist.Count > 0)
            {
                DialogResult r = MessageBox.Show(FindForm(), L.T("這些項目在這台電腦已經存在：\r\n", "These already exist on this PC:\r\n") + Names(exist) + L.T("\r\n\r\n要覆蓋嗎？（否 = 跳過它們）", "\r\n\r\nOverwrite? (No = skip them)"),
                    L.T("下載", "Download"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (r == DialogResult.Cancel) return;
                overwrite = r == DialogResult.Yes;
            }
            SftpClient c = sftp;
            int count = 0;
            Run(L.T("下載", "Download"), delegate
            {
                foreach (ISftpFile f in sel)
                {
                    string p = Path.Combine(target, SafeLocalName(f.Name));
                    if (!overwrite && (File.Exists(p) || Directory.Exists(p))) continue;
                    count += DownloadAny(c, f, p);
                }
            }, false, delegate
            {
                SetStatus(L.T("已下載 ", "Downloaded ") + count + L.T(" 個檔案到 ", " files to ") + target);
                try { Process.Start("explorer.exe", "\"" + target + "\""); } catch { }
            });
        }

        int DownloadAny(SftpClient c, ISftpFile f, string local)
        {
            if (cancel) throw new OperationCanceledException();
            if (IsDir(f))
            {
                Directory.CreateDirectory(local);
                int n = 0;
                foreach (ISftpFile k in c.ListDirectory(f.FullName))
                {
                    if (k.Name == "." || k.Name == "..") continue;
                    if (k.IsSymbolicLink && k.Attributes != null && k.Attributes.IsDirectory) continue;   // 不跟隨資料夾捷徑，避免無限迴圈
                    n += DownloadAny(c, k, Path.Combine(local, SafeLocalName(k.Name)));
                }
                return n;
            }
            if (!f.IsRegularFile && !f.IsSymbolicLink) return 0;
            DownloadFile(c, f.FullName, local, f.Length);
            return 1;
        }

        static string Names(List<string> n)
        {
            if (n.Count <= 8) return "  " + string.Join("\r\n  ", n.ToArray());
            return "  " + string.Join("\r\n  ", n.GetRange(0, 8).ToArray()) + "\r\n  … " + L.T("共 ", "") + n.Count + L.T(" 個", " total");
        }

        void UploadDialog()
        {
            if (sftp == null) return;
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Multiselect = true;
                d.Title = L.T("選擇要上傳到 ", "Choose files to upload to ") + cwd + L.T(" 的檔案", "");
                if (d.ShowDialog(FindForm()) != DialogResult.OK) return;
                Upload(d.FileNames, cwd);
            }
        }

        void Upload(string[] paths, string dest)
        {
            if (sftp == null || paths.Length == 0) return;
            SftpClient c = sftp;
            // 先在背景檢查哪些已存在，再回到畫面問要不要覆蓋
            List<string> exist = new List<string>();
            Run(null, delegate
            {
                foreach (string p in paths) { try { if (c.Exists(Join(dest, Path.GetFileName(p.TrimEnd('\\'))))) exist.Add(Path.GetFileName(p.TrimEnd('\\'))); } catch { } }
            }, false, delegate
            {
                bool overwrite = true;
                if (exist.Count > 0)
                {
                    DialogResult r = MessageBox.Show(FindForm(), L.T("這些項目在遠端已經存在：\r\n", "These already exist on the remote:\r\n") + Names(exist) + L.T("\r\n\r\n要覆蓋嗎？（否 = 跳過它們）", "\r\n\r\nOverwrite? (No = skip them)"),
                        L.T("上傳", "Upload"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                    if (r == DialogResult.Cancel) return;
                    overwrite = r == DialogResult.Yes;
                }
                int count = 0;
                Run(L.T("上傳", "Upload"), delegate
                {
                    foreach (string p in paths)
                    {
                        string name = Path.GetFileName(p.TrimEnd('\\'));
                        if (!overwrite && exist.Contains(name)) continue;
                        count += UploadAny(c, p, Join(dest, name));
                    }
                }, true, delegate { SetStatus(L.T("已上傳 ", "Uploaded ") + count + L.T(" 個檔案到 ", " files to ") + dest); });
            });
        }

        int UploadAny(SftpClient c, string local, string remote)
        {
            if (cancel) throw new OperationCanceledException();
            if (Directory.Exists(local))
            {
                if (!c.Exists(remote)) c.CreateDirectory(remote);
                int n = 0;
                foreach (string e in Directory.GetFileSystemEntries(local)) n += UploadAny(c, e, Join(remote, Path.GetFileName(e)));
                return n;
            }
            if (!File.Exists(local)) return 0;
            long size = new FileInfo(local).Length;
            string name = Path.GetFileName(local);
            using (FileStream fs = new FileStream(local, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                long last = 0;
                c.UploadFile(fs, remote, true, delegate (ulong done)
                {
                    if (cancel) throw new OperationCanceledException();
                    if ((long)done - last > 256 * 1024 || (long)done == size) { last = (long)done; Progress(L.T("上傳 ", "Uploading ") + name + "  " + FmtSize((long)done) + " / " + FmtSize(size), (long)done, size); }
                });
            }
            return 1;
        }

        void NewFolder()
        {
            if (sftp == null) return;
            string n = PromptForm.Ask(FindForm(), L.T("新資料夾", "New folder"), L.T("資料夾名稱：", "Folder name:"), false);
            if (string.IsNullOrEmpty(n) || n.Contains("/")) return;
            string p = Join(cwd, n.Trim());
            SftpClient c = sftp;
            Run(L.T("建立資料夾", "Creating folder"), delegate { c.CreateDirectory(p); }, true);
        }

        void DeleteSelected()
        {
            List<ISftpFile> sel = Selected();
            if (sel.Count == 0 || sftp == null) return;
            List<string> names = new List<string>();
            bool anyDir = false;
            foreach (ISftpFile f in sel) { names.Add(f.Name + (f.IsDirectory ? "/" : "")); if (f.IsDirectory) anyDir = true; }
            if (MessageBox.Show(FindForm(), L.T("確定要刪除遠端的這些項目嗎？\r\n", "Delete these items on the remote?\r\n") + Names(names) +
                    (anyDir ? L.T("\r\n\r\n資料夾會連同裡面所有檔案一起刪除。", "\r\n\r\nFolders are deleted with everything inside.") : "") +
                    L.T("\r\n刪除後無法復原。", "\r\nThis cannot be undone."),
                    L.T("刪除", "Delete"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            SftpClient c = sftp;
            Run(L.T("刪除", "Delete"), delegate { foreach (ISftpFile f in sel) DeleteAny(c, f); }, true);
        }

        void DeleteAny(SftpClient c, ISftpFile f)
        {
            if (cancel) throw new OperationCanceledException();
            if (f.IsDirectory)
            {
                foreach (ISftpFile k in c.ListDirectory(f.FullName))
                    if (k.Name != "." && k.Name != "..") DeleteAny(c, k);
                c.DeleteDirectory(f.FullName);
            }
            else c.DeleteFile(f.FullName);
        }
    }
}
