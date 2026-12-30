// 控制端：需要時才開啟，輸入主機 IP 與密碼即可連線。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RemoteControl
{
    /// <summary>把遠端游標圖（含透明）做成本機游標：本機系統直接畫，移動零延遲。</summary>
    static class CursorMaker
    {
        [StructLayout(LayoutKind.Sequential)]
        struct ICONINFO { public bool fIcon; public int xHotspot, yHotspot; public IntPtr hbmMask, hbmColor; }
        [DllImport("user32.dll")] static extern bool GetIconInfo(IntPtr h, out ICONINFO ii);
        [DllImport("user32.dll")] static extern IntPtr CreateIconIndirect(ref ICONINFO ii);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);

        public static IntPtr Create(Bitmap b, int hotX, int hotY)
        {
            IntPtr icon = b.GetHicon();
            try
            {
                ICONINFO ii;
                if (!GetIconInfo(icon, out ii)) return IntPtr.Zero;
                ii.fIcon = false;
                ii.xHotspot = Math.Max(0, Math.Min(b.Width - 1, hotX));
                ii.yHotspot = Math.Max(0, Math.Min(b.Height - 1, hotY));
                IntPtr c = CreateIconIndirect(ref ii);
                if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
                if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
                return c;
            }
            finally { DestroyIcon(icon); }
        }
    }

    static class ClientProgram
    {
        internal static string ClientSettingsDir
        {
            get
            {
                string d = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RemoteControl");
                Directory.CreateDirectory(d);
                return d;
            }
        }

        [STAThread]
        static void Main()
        {
            Dpi.Enable();
            NetLog.Dir = ClientSettingsDir;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // 連線視窗關掉後還在排隊的工作（計時器、重畫）碰到已關閉的視窗：不跳錯誤視窗，只記下來
            Application.ThreadException += delegate (object s, System.Threading.ThreadExceptionEventArgs e)
            {
                try
                {
                    File.AppendAllText(System.IO.Path.Combine(ClientSettingsDir, "client-error.log"),
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + e.Exception + Environment.NewLine + Environment.NewLine);
                }
                catch { }
                if (e.Exception is ObjectDisposedException) return;
                MessageBox.Show(e.Exception.Message, "Remote Control", MessageBoxButtons.OK, MessageBoxIcon.Error);
            };
            bool startFull = false;
            while (true)
            {
                SecureChannel ch; string addr, password; int quality; bool privacy, offOnExit;
                using (ConnectForm cf = new ConnectForm())
                {
                    DialogResult r = cf.ShowDialog();
                    if (r == DialogResult.Retry) continue;     // 切換語言：重新開啟連線視窗
                    if (r == DialogResult.Yes) { SshForm.Run(); continue; }   // 連 Linux（SSH）
                    if (r != DialogResult.OK) return;
                    ch = cf.Channel; password = cf.Password; addr = cf.Address; quality = cf.Quality;
                    privacy = cf.Privacy; offOnExit = cf.OffOnExit;
                }
                while (ch != null)
                {
                    bool lost, full;
                    using (ViewerForm vf = new ViewerForm(ch, addr, quality, privacy, offOnExit))
                    {
                        if (startFull) vf.StartFullscreen = true;
                        vf.ShowDialog();
                        lost = vf.Lost; full = vf.WasFullscreen; quality = vf.CurrentQuality; privacy = vf.CurrentPrivacy;
                    }
                    ch = null;
                    if (!lost) break;
                    // 斷線（重新開機、剛登入時換手、網路中斷）：自動重連，最多 5 分鐘
                    startFull = full;
                    using (ReconnectForm rf = new ReconnectForm(addr, password))
                        if (rf.ShowDialog() == DialogResult.OK) ch = rf.Channel;
                }
                startFull = false;
            }
        }
    }

    /// <summary>連線中斷後自動重連。密碼只留在記憶體裡，不存檔。</summary>
    class ReconnectForm : Form
    {
        public SecureChannel Channel;
        volatile bool done;
        readonly Label text = new Label();

        protected override void OnLoad(EventArgs e) { Dpi.FitForm(this, new SizeF(9F, 20F)); base.OnLoad(e); }

        public ReconnectForm(string addr, string password)
        {
            Text = "Remote Control - " + addr;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.None;
            Font = new Font("Microsoft YaHei UI", 9f);
            ClientSize = new Size(380, 130);
            text.SetBounds(24, 24, 332, 44);
            text.Text = L.T("連線中斷，正在自動重新連線…", "Connection lost, reconnecting...");
            Button cancel = Theme.MakeButton(L.T("取消", "Cancel"), false);
            cancel.SetBounds(262, 80, 94, 34);
            cancel.Click += delegate { Close(); };
            Controls.Add(text); Controls.Add(cancel);
            FormClosed += delegate { done = true; };
            Shown += delegate
            {
                Thread t = new Thread(delegate () { Try(addr, password); });
                t.IsBackground = true;
                t.Start();
            };
        }

        void Try(string addr, string password)
        {
            DateTime start = DateTime.UtcNow;
            int refused = 0;
            string err = L.T("5 分鐘內都連不上。", "Could not reconnect within 5 minutes.");
            while (!done && (DateTime.UtcNow - start).TotalMinutes < 5)
            {
                TcpClient tcp = new TcpClient();
                bool reached = false;
                try
                {
                    string host; int port;
                    ConnectForm.SplitAddress(addr, out host, out port);
                    IAsyncResult ar = tcp.BeginConnect(host, port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(5000)) throw new IOException("timeout");
                    tcp.EndConnect(ar);
                    reached = true;
                    tcp.NoDelay = true; tcp.ReceiveTimeout = 20000; tcp.SendTimeout = 20000;
                    SecureChannel c = SecureChannel.ClientHandshake(tcp, password);
                    if (done) { c.Dispose(); return; }
                    BeginInvoke((MethodInvoker)delegate { Channel = c; DialogResult = DialogResult.OK; });
                    return;
                }
                catch (AuthException ex)
                {
                    // 剛才還連得上，多半是對方正在交接；真的密碼不對時也只試 3 次，不會被封鎖
                    tcp.Close(); err = ex.Message;
                    if (++refused >= 3) break;
                    Thread.Sleep(3000);
                }
                catch (Exception) { tcp.Close(); if (reached) Thread.Sleep(1000); }
                Thread.Sleep(2000);
            }
            if (!done) try { BeginInvoke((MethodInvoker)delegate { text.ForeColor = Color.Firebrick; text.Text = err; }); } catch { }
        }
    }

    static class ClientSettings
    {
        static string PathName
        {
            get
            {
                string d = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RemoteControl");
                Directory.CreateDirectory(d);
                return System.IO.Path.Combine(d, "client.txt");
            }
        }

        public static string[] Load()
        {
            try { return File.ReadAllLines(PathName); } catch { return new string[0]; }
        }

        public static void Save(string addr, int qualityIndex, bool privacy, bool offOnExit)
        {
            try { File.WriteAllLines(PathName, new string[] { addr, qualityIndex.ToString(), privacy ? "1" : "0", offOnExit ? "1" : "0" }); } catch { }
        }

        static string HqPath { get { return System.IO.Path.Combine(System.IO.Path.GetDirectoryName(PathName), "high-quality.txt"); } }

        /// <summary>高畫質模式（記住上次的選擇）</summary>
        public static bool HighQuality
        {
            get { try { return File.Exists(HqPath) && File.ReadAllText(HqPath).Trim() == "1"; } catch { return false; } }
            set { try { File.WriteAllText(HqPath, value ? "1" : "0"); } catch { } }
        }

        static string SmoothPath { get { return System.IO.Path.Combine(System.IO.Path.GetDirectoryName(PathName), "smooth.txt"); } }

        /// <summary>看影片時自動先緩衝再播（平順模式；記住上次的選擇；預設開）</summary>
        public static bool Smooth
        {
            get { try { return !File.Exists(SmoothPath) || File.ReadAllText(SmoothPath).Trim() != "0"; } catch { return true; } }
            set { try { File.WriteAllText(SmoothPath, value ? "1" : "0"); } catch { } }
        }

        static string SoundDevicePath { get { return System.IO.Path.Combine(System.IO.Path.GetDirectoryName(PathName), "sound-device.txt"); } }

        /// <summary>這台電腦播聲音本身的延遲（毫秒）：同步測試量到的值；沒量過用 110</summary>
        public static int SoundDevice
        {
            get { try { int v; return File.Exists(SoundDevicePath) && int.TryParse(File.ReadAllText(SoundDevicePath).Trim(), out v) ? Math.Max(20, Math.Min(300, v)) : 110; } catch { return 110; } }
            set { try { File.WriteAllText(SoundDevicePath, value.ToString()); } catch { } }
        }

        static string SoundOffsetPath { get { return System.IO.Path.Combine(System.IO.Path.GetDirectoryName(PathName), "sound-offset.txt"); } }

        /// <summary>聲音校正：聲音再晚（正）或再早（負）幾毫秒播，補螢幕和喇叭本身量不到的延遲</summary>
        public static int SoundOffset
        {
            get { try { int v; return File.Exists(SoundOffsetPath) && int.TryParse(File.ReadAllText(SoundOffsetPath).Trim(), out v) ? Math.Max(-300, Math.Min(300, v)) : 0; } catch { return 0; } }
            set { try { File.WriteAllText(SoundOffsetPath, value.ToString()); } catch { } }
        }

        static string SoundPath { get { return System.IO.Path.Combine(System.IO.Path.GetDirectoryName(PathName), "remote-sound.txt"); } }

        /// <summary>播放遠端的聲音（記住上次的選擇；預設開）</summary>
        public static bool RemoteSound
        {
            get { try { return !File.Exists(SoundPath) || File.ReadAllText(SoundPath).Trim() != "0"; } catch { return true; } }
            set { try { File.WriteAllText(SoundPath, value ? "1" : "0"); } catch { } }
        }

        static string VideoPath { get { return System.IO.Path.Combine(System.IO.Path.GetDirectoryName(PathName), "gpu-stream.txt"); } }

        /// <summary>顯示卡串流（H.264；記住上次的選擇；預設開）</summary>
        public static bool GpuStream
        {
            get { try { return !File.Exists(VideoPath) || File.ReadAllText(VideoPath).Trim() != "0"; } catch { return true; } }
            set { try { File.WriteAllText(VideoPath, value ? "1" : "0"); } catch { } }
        }

        static string FpsPath { get { return System.IO.Path.Combine(System.IO.Path.GetDirectoryName(PathName), "fps.txt"); } }

        /// <summary>每秒最多幾張（30 或 60；記住上次的選擇；預設 60）</summary>
        public static int Fps
        {
            get { try { return File.Exists(FpsPath) && File.ReadAllText(FpsPath).Trim() == "30" ? 30 : 60; } catch { return 60; } }
            set { try { File.WriteAllText(FpsPath, value.ToString()); } catch { } }
        }

        static string MatchPath { get { return System.IO.Path.Combine(System.IO.Path.GetDirectoryName(PathName), "match-resolution.txt"); } }

        /// <summary>自動配合解析度（記住上次的選擇；預設開）</summary>
        public static bool MatchResolution
        {
            get { try { return !File.Exists(MatchPath) || File.ReadAllText(MatchPath).Trim() != "0"; } catch { return true; } }
            set { try { File.WriteAllText(MatchPath, value ? "1" : "0"); } catch { } }
        }

        static string ClipPath { get { return System.IO.Path.Combine(System.IO.Path.GetDirectoryName(PathName), "clip-sync.txt"); } }

        /// <summary>複製貼上自動同步（記住上次的選擇；預設開）</summary>
        public static bool ClipSync
        {
            get { try { return !File.Exists(ClipPath) || File.ReadAllText(ClipPath).Trim() != "0"; } catch { return true; } }
            set { try { File.WriteAllText(ClipPath, value ? "1" : "0"); } catch { } }
        }

        static string HostsPath { get { return System.IO.Path.Combine(System.IO.Path.GetDirectoryName(PathName), "hosts.txt"); } }

        /// <summary>常用電腦清單（名稱 + IP[:埠]），一行一台：名稱&lt;Tab&gt;地址</summary>
        public static List<HostEntry> LoadHosts(string lastAddr)
        {
            List<HostEntry> list = new List<HostEntry>();
            try
            {
                foreach (string line in File.ReadAllLines(HostsPath, System.Text.Encoding.UTF8))
                {
                    int tab = line.IndexOf('\t');
                    if (tab <= 0) continue;
                    HostEntry e = new HostEntry();
                    e.Name = line.Substring(0, tab).Trim();
                    e.Addr = line.Substring(tab + 1).Trim();
                    if (e.Addr.Length > 0) list.Add(e);
                }
            }
            catch { }
            // 舊版只記得一個地址：轉成清單裡的第一台
            if (list.Count == 0 && !string.IsNullOrEmpty(lastAddr))
            {
                HostEntry e = new HostEntry(); e.Name = L.T("我的電腦", "My PC"); e.Addr = lastAddr;
                list.Add(e);
            }
            return list;
        }

        public static void SaveHosts(IEnumerable<HostEntry> hosts)
        {
            List<string> lines = new List<string>();
            foreach (HostEntry e in hosts)
                if (e.Addr.Trim().Length > 0)
                    lines.Add(e.Name.Replace("\t", " ").Trim() + "\t" + e.Addr.Trim());
            try { File.WriteAllLines(HostsPath, lines.ToArray(), System.Text.Encoding.UTF8); } catch { }
        }
    }

    class HostEntry
    {
        public string Name = "", Addr = "";
        public override string ToString()
        {
            string n = Name.Trim().Length > 0 ? Name.Trim() : L.T("（未命名）", "(unnamed)");
            return Addr.Trim().Length > 0 ? n + "   " + Addr.Trim() : n;
        }
    }

    class ConnectForm : Form, IGlassBackdrop
    {
        protected override void OnLoad(EventArgs e) { Dpi.FitForm(this, new SizeF(9F, 20F)); Theme.Roundify(this); Glass.KeepRepainted(this); base.OnLoad(e); }

        const int DesignW = 440, DesignH = 500;
        readonly SegmentedSwitch mode;

        // Liquid Glass 風格的底：彩色光暈 + 一塊玻璃卡片放表單欄位
        public void PaintBackdrop(Graphics g)
        {
            Rectangle cr = ClientRectangle;
            Glass.PaintBackground(g, cr);
            // 視窗可能橫向、直向放大的比例不同（高 DPI、英文字比較長）：卡片跟著實際的滑桿和按鈕位置
            float kx = cr.Width / (float)DesignW, ky = cr.Height / (float)DesignH;
            float top = mode.Bottom + 18 * ky, bottom = go.Top - 28 * ky;
            Glass.DrawPane(g, new RectangleF(20 * kx, top, cr.Width - 40 * kx, bottom - top), 26 * Math.Min(kx, ky), 150);
        }

        protected override void OnPaintBackground(PaintEventArgs e) { PaintBackdrop(e.Graphics); }

        void AddLabel(string text, int x, int y)
        {
            Label l = new Label(); l.Text = text; l.Location = new Point(x, y); l.AutoSize = true;
            l.BackColor = Color.Transparent; l.ForeColor = Glass.Muted;
            Controls.Add(l);
        }


        readonly TextBox addr = new TextBox(), pw = new TextBox(), nameBox = new TextBox();
        readonly ComboBox qual = new FlatCombo(), hostList = new FlatCombo();
        readonly Button addBtn, delBtn;
        List<HostEntry> hosts;
        bool syncing;
        readonly CheckBox privacyBox = new ToggleSwitch(), offBox = new ToggleSwitch();
        readonly Button go;
        readonly Label status = new Label();
        public SecureChannel Channel;
        public string Address, Password;

        public static bool SplitAddress(string a, out string host, out int port)
        {
            host = a; port = Proto.DefaultPort;
            int colon = a.LastIndexOf(':');
            if (colon <= 0 || a.IndexOf(':') != colon) return true;
            host = a.Substring(0, colon);
            return int.TryParse(a.Substring(colon + 1), out port);
        }

        public int Quality;
        public bool Privacy, OffOnExit;
        static readonly int[] Qualities = { 80, 60, 40 };

        public ConnectForm()
        {
            Text = L.T("Remote Control 連線", "Remote Control - Connect");
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            // 版面以開發機的字型大小設計：字型比較大的電腦（高 DPI、Windows 11 字型較寬）自動等比放大
            AutoScaleMode = AutoScaleMode.None;
            Font = new Font("Microsoft YaHei UI", 9f);
            ClientSize = new Size(DesignW, DesignH);
            DoubleBuffered = true;
            BackColor = Color.FromArgb(232, 236, 244);
            ForeColor = Glass.Foreground;

            // 最上面的滑桿：電腦（遠端桌面）/ Linux（SSH）
            mode = new SegmentedSwitch(new string[] { L.T("電腦", "PC"), "Linux" }, new string[] { "", "" });
            mode.Font = new Font("Microsoft YaHei UI", 10f);
            mode.SetBounds((DesignW - 240) / 2, 20, 240, 38);
            mode.SlideFinished += delegate { if (mode.SelectedIndex == 1) DialogResult = DialogResult.Yes; };
            Controls.Add(mode);

            // 玻璃卡片裡的欄位（卡片本身由 PaintBackdrop 畫）
            int lx = 38, fx = 134, fw = DesignW - fx - 38;
            AddLabel(L.T("電腦", "PC"), lx, 98);
            hostList.DropDownStyle = ComboBoxStyle.DropDownList;
            hostList.FlatStyle = FlatStyle.Flat;
            hostList.SetBounds(fx, 93, fw - 114, 30); hostList.DropDownWidth = 300;
            Controls.Add(hostList);
            addBtn = Theme.MakeButton(L.T("新增", "Add"), false); addBtn.SetBounds(fx + fw - 108, 93, 52, 30);
            delBtn = Theme.MakeButton(L.T("刪除", "Delete"), false); delBtn.SetBounds(fx + fw - 52, 93, 52, 30);
            Controls.Add(addBtn); Controls.Add(delBtn);

            AddRow(L.T("名稱", "Name"), nameBox, 138, fx, fw);
            AddRow(L.T("主機 IP[:埠]", "Host IP[:port]"), addr, 178, fx, fw);
            AddRow(L.T("密碼", "Password"), pw, 218, fx, fw); pw.UseSystemPasswordChar = true;
            AddLabel(L.T("畫質", "Quality"), lx, 262);
            qual.DropDownStyle = ComboBoxStyle.DropDownList;
            qual.FlatStyle = FlatStyle.Flat;
            qual.Items.AddRange(new object[] { L.T("高（區網）", "High (LAN)"), L.T("中", "Medium"), L.T("低（網路慢時）", "Low (slow network)") });
            qual.SetBounds(fx, 256, 170, 30);
            Controls.Add(qual);

            string[] s = ClientSettings.Load();
            string lastAddr = s.Length > 0 ? s[0] : "";
            int qi = 1;
            if (s.Length > 1) int.TryParse(s[1], out qi);
            qual.SelectedIndex = Math.Max(0, Math.Min(2, qi));

            privacyBox.Text = L.T("隱私模式：操作時對方螢幕保持全黑", "Privacy mode: remote screen stays black while I control it");
            privacyBox.SetBounds(lx, 302, DesignW - lx * 2, 26);
            privacyBox.Checked = s.Length > 2 ? s[2] == "1" : true;
            offBox.Text = L.T("斷開後讓對方螢幕黑屏待命（不會睡眠斷線）", "Keep remote screen black after disconnect (stays online)");
            offBox.SetBounds(lx, 334, DesignW - lx * 2, 26);
            offBox.Checked = s.Length > 3 ? s[3] == "1" : true;
            Controls.Add(privacyBox); Controls.Add(offBox);

            status.SetBounds(lx, 368, DesignW - lx * 2, 34); status.ForeColor = Color.Firebrick; status.BackColor = Color.Transparent;
            Controls.Add(status);

            go = Theme.MakeButton(L.T("連線", "Connect"), true);
            go.SetBounds(DesignW - 22 - 116, 440, 116, 38);
            go.Click += delegate { Connect(); };
            Controls.Add(go);
            AcceptButton = go;

            // 語言切換（中文 / English）
            RoundButton langBtn = Theme.MakeButton(L.En ? "中文" : "English", false);
            langBtn.SetBounds(22, 442, 86, 34);
            langBtn.Click += delegate { L.Set(!L.En); DialogResult = DialogResult.Retry; };
            Controls.Add(langBtn);

            RoundButton wakeBtn = Theme.MakeButton(L.T("喚醒…", "Wake..."), false);
            wakeBtn.SetBounds(116, 442, 86, 34);
            wakeBtn.Click += delegate
            {
                string a = addr.Text.Trim();
                if (a.Length == 0) { status.Text = L.T("請輸入主機 IP", "Please enter the host IP"); return; }
                using (WakeForm wf = new WakeForm(a, nameBox.Text.Trim())) wf.ShowDialog(this);
            };
            Controls.Add(wakeBtn);

            hosts = ClientSettings.LoadHosts(lastAddr);
            if (hosts.Count == 0) { HostEntry e = new HostEntry(); e.Name = L.T("新電腦", "New PC"); hosts.Add(e); }
            foreach (HostEntry e in hosts) hostList.Items.Add(e);
            int sel = 0;
            for (int i = 0; i < hosts.Count; i++) if (hosts[i].Addr == lastAddr) { sel = i; break; }

            hostList.SelectedIndexChanged += delegate { ShowSelected(); };
            nameBox.TextChanged += delegate { EditSelected(); };
            addr.TextChanged += delegate { EditSelected(); };
            addBtn.Click += delegate
            {
                HostEntry e = new HostEntry(); e.Name = L.T("新電腦", "New PC");
                hosts.Add(e); hostList.Items.Add(e);
                hostList.SelectedIndex = hostList.Items.Count - 1;
                nameBox.Focus(); nameBox.SelectAll();
            };
            delBtn.Click += delegate
            {
                int i = hostList.SelectedIndex;
                if (i < 0) return;
                if (MessageBox.Show(this, L.T("要從清單刪除「", "Remove \"") + hosts[i].ToString().Trim() + L.T("」嗎？", "\" from the list?"), Text,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                hosts.RemoveAt(i); hostList.Items.RemoveAt(i);
                if (hosts.Count == 0) { HostEntry e = new HostEntry(); e.Name = L.T("新電腦", "New PC"); hosts.Add(e); hostList.Items.Add(e); }
                hostList.SelectedIndex = Math.Min(i, hosts.Count - 1);
                ClientSettings.SaveHosts(hosts);
            };

            hostList.SelectedIndex = sel;
            ShowSelected();
            Shown += delegate { if (addr.Text.Length > 0) pw.Focus(); else addr.Focus(); };
        }

        void ShowSelected()
        {
            int i = hostList.SelectedIndex;
            if (i < 0 || syncing) return;
            syncing = true;
            nameBox.Text = hosts[i].Name;
            addr.Text = hosts[i].Addr;
            syncing = false;
            delBtn.Enabled = hosts.Count > 1 || hosts[i].Addr.Length > 0;
        }

        // 編輯名稱或地址時，同步更新下拉清單裡的顯示
        void EditSelected()
        {
            if (syncing) return;
            int i = hostList.SelectedIndex;
            if (i < 0) return;
            hosts[i].Name = nameBox.Text;
            hosts[i].Addr = addr.Text.Trim();
            syncing = true;
            hostList.Items[i] = hosts[i];   // 重新整理顯示文字
            syncing = false;
        }

        void AddRow(string label, TextBox box, int y, int fx, int fw)
        {
            AddLabel(label, 38, y + 6);
            box.SetBounds(fx, y, fw, 30);
            Controls.Add(box);
        }

        void Connect()
        {
            string a = addr.Text.Trim();
            string password = pw.Text;
            if (a.Length == 0) { status.Text = L.T("請輸入主機 IP", "Please enter the host IP"); return; }
            string host; int port;
            if (!SplitAddress(a, out host, out port)) { status.Text = L.T("埠號格式錯誤", "Invalid port number"); return; }
            int qi = qual.SelectedIndex;
            bool priv = privacyBox.Checked, off = offBox.Checked;
            go.Enabled = false; status.ForeColor = Color.DimGray; status.Text = L.T("連線中…", "Connecting...");

            Thread t = new Thread(delegate ()
            {
                TcpClient tcp = new TcpClient();
                try
                {
                    IAsyncResult ar = tcp.BeginConnect(host, port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(8000)) throw new IOException(L.T("連線逾時（主機未開機、防火牆或路由器未開放埠 ", "Connection timed out (host is off, or firewall/router is blocking port ") + port + L.T("）", ")"));
                    tcp.EndConnect(ar);
                    tcp.NoDelay = true;
                    tcp.ReceiveTimeout = 20000; tcp.SendTimeout = 20000;
                    SecureChannel ch = SecureChannel.ClientHandshake(tcp, password);
                    BeginInvoke((MethodInvoker)delegate
                    {
                        Channel = ch; Address = a; Password = password; Quality = Qualities[qi];
                        Privacy = priv; OffOnExit = off;
                        ClientSettings.Save(a, qi, priv, off);
                        ClientSettings.SaveHosts(hosts);   // 連線成功才記住新的電腦/名稱
                        DialogResult = DialogResult.OK;
                        Close();
                    });
                }
                catch (Exception ex)
                {
                    tcp.Close();
                    string msg = ex is SocketException ? L.T("無法連線: ", "Cannot connect: ") + ex.Message : ex.Message;
                    BeginInvoke((MethodInvoker)delegate
                    {
                        go.Enabled = true; status.ForeColor = Color.Firebrick; status.Text = msg;
                    });
                }
            });
            t.IsBackground = true;
            t.Start();
        }
    }

    class ViewControl : Control
    {
        public ViewControl()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.Selectable | ControlStyles.Opaque, true);
            BackColor = Color.Black;
        }

        /// <summary>用顯示卡（Direct2D）直接畫到視窗時要關掉 WinForms 的雙緩衝，不然會被它蓋掉。</summary>
        public void UseGpu(bool on)
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer, !on);
        }
    }

    class ViewerForm : Form, IMessageFilter
    {
        readonly SecureChannel ch;
        readonly ViewControl view = new ViewControl();
        readonly ToolStrip bar = new ToolStrip();
        readonly object fbLock = new object();
        Bitmap fb;
        Bitmap disp;                // 已縮放成視窗大小的畫面：只有變動的區域重新縮放，重畫時直接貼上
        Rectangle dirty;            // 要重畫的區域（視窗座標）
        D2DView d2d;                // 用顯示卡縮放、顯示（不能用時為 null，改用 GDI+）
        bool d2dFailed;
        Rectangle fbDirty;          // 畫面（fb）裡還沒上傳到顯示卡的區域
        long paintCount, paintMs;
        bool dirtyAll;
        int remoteW, remoteH;

        // 遠端游標：形狀由遠端傳來，本機系統畫，移動零延遲
        Bitmap curBmp;
        Point curHot;
        bool cursorVisible = true;
        IntPtr curHandle, blankHandle;
        float curScale = -1;
        volatile bool closing;
        int invalidatePending;
        int frames;
        long lastBytes;
        readonly HashSet<int> downKeys = new HashSet<int>();
        readonly System.Windows.Forms.Timer statTimer = new System.Windows.Forms.Timer();
        readonly string addr;
        bool fullscreen;
        FormWindowState prevState;

        // ---- 網路紀錄 ----
        ClientNetMonitor netMon;
        long netFrames, netDecodeMs, netBytes;
        long lastFrameMs = -1, maxFrameGap;     // 兩張畫面之間最久隔多久（看得出有沒有卡一下）
        readonly System.Diagnostics.Stopwatch gapClock = System.Diagnostics.Stopwatch.StartNew();
        // ---- 聲音和畫面對齊：兩邊都帶被控端同一個時鐘的時間，量畫面從擷取到顯示要多久，讓聲音也延遲差不多的時間 ----
        double videoLat = double.NaN;       // 本機時間 − 被控端擷取時間（含兩台時鐘的固定差）
        long syncSum, syncN;                // 聲音比畫面慢多少（統計用）
        int lastUnderruns;
        long firstSoundAt = -1;
        double soundTotal = double.NaN;     // 聲音從被控端到喇叭的目標延遲（平滑過，避免一直調整）
        double arriveHigh = double.NaN;     // 最近聲音送到這台最慢要多久（網路忽快忽慢時，緩衝至少要蓋過這個）
        // 聲音從排進去到真的從喇叭出來要多久。實測約 110 ms（Windows 播放聲音本身的緩衝）；同步測試會量這台實際的值並記住
        volatile int soundDeviceMs = ClientSettings.SoundDevice;
        LoopbackCapture syncLoop;      // 同步測試時錄這台實際播出來的聲音
        readonly List<long> syncHeard = new List<long>();
        long syncHeardLast = -100000;
        volatile int soundOffset = ClientSettings.SoundOffset;   // 聲音校正（使用者設定）
        ToolStripMenuItem offsetMenu;
        // 同步測試：被控端閃一下＋嗶一聲，這裡記下每次「閃」和「嗶」在被控端的時間、和在這台播出來的時間
        readonly object syncLock = new object();
        long syncUntil = -1, syncLastBeep = -100000, syncSmoothAt;
        int syncX, syncY;
        bool syncLit, syncAsked;
        readonly List<long[]> syncFlashes = new List<long[]>(), syncBeeps = new List<long[]>();

        static bool HasTime(BinaryReader r) { return r.BaseStream.Length - r.BaseStream.Position >= 8; }

        void NoteFrame()
        {
            long now = gapClock.ElapsedMilliseconds;
            long last = Interlocked.Exchange(ref lastFrameMs, now);
            if (last >= 0 && now - last < 3000 && now - last > Interlocked.Read(ref maxFrameGap)) Interlocked.Exchange(ref maxFrameGap, now - last);
        }
        readonly System.Diagnostics.Stopwatch netClock = System.Diagnostics.Stopwatch.StartNew();

        /// <summary>從上次呼叫到現在收到的畫面：流量、張數、解壓縮加繪製的時間。</summary>
        string NetStats()
        {
            double secs = Math.Max(0.5, netClock.Elapsed.TotalSeconds);
            netClock.Restart();
            long gap = Interlocked.Exchange(ref maxFrameGap, 0);
            long n = Interlocked.Exchange(ref netFrames, 0), ms = Interlocked.Exchange(ref netDecodeMs, 0);
            long b = ch.BytesReceived, d = b - netBytes;
            netBytes = b;
            long pc = Interlocked.Exchange(ref paintCount, 0), pm = Interlocked.Exchange(ref paintMs, 0);
            string mode = (videoOn ? "H.264" : "JPEG") + (d2d != null ? (d2d.HighQualityScaling ? " + GPU 顯示（高品質放大）" : " + GPU 顯示") : " + CPU 顯示") + (highQuality ? "，高畫質" : "");
            long ss = Interlocked.Exchange(ref syncSum, 0), sn = Interlocked.Exchange(ref syncN, 0);
            int un = soundPlayer.Underruns - lastUnderruns; lastUnderruns += un;
            string smooth = smoothOn ? ", 平順模式（緩衝 " + (int)smoothCur + " / " + (int)smoothDelay + " ms）" : "";
            string sync = sn > 0 ? ", 聲音比畫面" + (ss / sn >= 0 ? "慢 " : "快 ") + Math.Abs(ss / sn) + " ms（聲音緩衝 " + soundPlayer.QueuedMs + " ms，聲音斷 " + un + " 次）" : "";
            return string.Format("遠端桌面 {0:0} KB/秒, {1:0.0} 張/秒, 最久 {7} ms 沒新畫面, 解碼 {2} ms, 顯示 {3:0.0} 次/秒 {4} ms, {5}, 上限 {6} fps{8}",
                d / 1024.0 / secs, n / secs, n > 0 ? ms / n : 0, pc / secs, pc > 0 ? pm / pc : 0, mode, fpsLimit, gap, smooth + sync);
        }

        void SetSoundOffset(int ms)
        {
            ms = Math.Max(-300, Math.Min(300, ms));
            if (ms != soundOffset) { soundOffset = ms; ClientSettings.SoundOffset = ms; NetLog.Write("控制端：聲音校正改成 " + (ms > 0 ? "+" : "") + ms + " ms"); }
            if (offsetMenu != null) offsetMenu.Text = L.T("聲音校正：", "Sound correction: ") + (ms > 0 ? "+" : "") + ms + " ms";
        }

        /// <summary>請被控端閃一下＋嗶一聲（12 次），量出這台播出來時聲音和畫面差多少。</summary>
        void StartSyncTest()
        {
            if (syncAsked) return;
            if (!videoOn || !soundWanted)
            {
                MessageBox.Show(this, L.T("同步測試要先開啟「顯示卡串流」和「遠端聲音」。", "The sync test needs GPU streaming and remote sound turned on."), L.T("同步測試", "Sync test"));
                return;
            }
            syncAsked = true;
            syncUntil = -1;
            try { ch.Send(new byte[] { Proto.SyncTest }); } catch { }
            NetLog.Write("控制端：開始同步測試");
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = SyncProbe.Flashes * 1000 + 3500;
            t.Tick += delegate { t.Stop(); t.Dispose(); syncAsked = false; if (!closing && !IsDisposed) FinishSyncTest(); };
            t.Start();
        }

        static long Median(List<long> v) { v.Sort(); return v.Count == 0 ? 0 : v[v.Count / 2]; }

        void FinishSyncTest()
        {
            string title = L.T("同步測試", "Sync test");
            if (syncUntil < 0)
            {
                MessageBox.Show(this, L.T("被控端沒有回應。請把被控端更新到 v1.7.3 以上。", "The host did not answer. Update the host to v1.7.3 or later."), title);
                return;
            }
            syncUntil = -1;
            try { if (syncLoop != null) syncLoop.Stop(); } catch { }
            syncLoop = null;
            List<long> live = new List<long>(), smooth = new List<long>(), src = new List<long>(), devs = new List<long>();
            int nf, nb, usedDev = soundDeviceMs;
            lock (syncLock)
            {
                nf = syncFlashes.Count; nb = syncBeeps.Count;
                // 每聲嗶：改用這台實際錄到它從喇叭出來的時間（有錄到的話），順便算出這台播聲音本身要多久
                foreach (long[] b in syncBeeps)
                {
                    long best = long.MinValue;
                    foreach (long h in syncHeard) if (best == long.MinValue || Math.Abs(h - b[1]) < Math.Abs(best - b[1])) best = h;
                    if (best == long.MinValue || Math.Abs(best - b[1]) > 300) continue;
                    devs.Add(best - (b[1] - usedDev));
                    b[1] = best;
                }
                foreach (long[] f in syncFlashes)
                {
                    long[] best = null;
                    foreach (long[] b in syncBeeps) if (best == null || Math.Abs(b[0] - f[0]) < Math.Abs(best[0] - f[0])) best = b;
                    if (best == null || Math.Abs(best[0] - f[0]) > 500) continue;
                    long atSource = f[0] - best[0];             // 被控端：閃比嗶晚多少
                    long here = f[1] - best[1];                 // 這台：閃比嗶晚多少
                    src.Add(atSource);
                    if (f[2] == 2) continue;                    // 平順模式的緩衝還在補：不算
                    (f[2] != 0 ? smooth : live).Add(here - atSource);   // 傳過來之後多出來的落差
                }
            }
            string devNote = "";
            if (devs.Count >= 4)
            {
                int dev = (int)Math.Max(20, Math.Min(300, Median(new List<long>(devs))));
                devNote = L.T("這台電腦播聲音本身要 " + dev + " ms（原本用 " + usedDev + " ms 計算）", "This PC takes " + dev + " ms to play sound (" + usedDev + " ms was assumed)");
                if (Math.Abs(dev - usedDev) >= 8)
                {
                    soundDeviceMs = dev; ClientSettings.SoundDevice = dev;
                    devNote += L.T("，已經記住並套用，之後會照這個值對齊。", "; saved and applied from now on.");
                }
                else devNote += L.T("，差不多，不用調整。", "; close enough, no change.");
            }
            NetLog.Write("控制端：同步測試 這台實際錄到嗶 " + devs.Count + " 次，播聲音本身的延遲（ms）[" + string.Join(", ", devs) + "]，原本用 " + usedDev);
            NetLog.Write("控制端：同步測試 看到閃 " + nf + " 次、聽到嗶 " + nb + " 次；畫面比聲音晚（ms）即時 [" + string.Join(", ", live) + "]，平順 [" + string.Join(", ", smooth) + "]；被控端本身 [" + string.Join(", ", src) + "]；聲音校正 " + soundOffset + " ms");
            if (live.Count + smooth.Count == 0)
            {
                MessageBox.Show(this, nf == 0
                    ? L.T("沒有看到白色方塊閃。", "The white flash was not seen.")
                    : L.T("看到了閃，但沒有聽到嗶聲。被控端可能是靜音，或音量太小。", "The flash was seen but no beep was heard. The host may be muted or too quiet."), title);
                return;
            }
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            foreach (bool sm in new bool[] { false, true })
            {
                List<long> v = sm ? smooth : live;
                if (v.Count == 0) continue;
                long lo = long.MaxValue, hi = long.MinValue;
                foreach (long x in v) { lo = Math.Min(lo, x); hi = Math.Max(hi, x); }
                long m = Median(v);
                sb.AppendLine((sm ? L.T("平順模式", "Smooth mode") : L.T("即時模式", "Real time")) + L.T("（" + v.Count + " 次）：", " (" + v.Count + " times): ") +
                    (m == 0 ? L.T("聲音和畫面對齊", "sound and picture match")
                        : m > 0 ? L.T("畫面比聲音晚 " + m + " ms", "picture is " + m + " ms later than sound")
                        : L.T("聲音比畫面晚 " + (-m) + " ms", "sound is " + (-m) + " ms later than picture")) +
                    L.T("（每次在 " + lo + "～" + hi + " 之間；正的是畫面晚）", " (each time between " + lo + " and " + hi + "; positive = picture later)"));
            }
            sb.AppendLine();
            if (devNote.Length > 0) { sb.AppendLine(devNote); sb.AppendLine(); }
            else { sb.AppendLine(L.T("（沒有錄到這台喇叭播出來的嗶聲，上面是用估計的喇叭延遲算的。這台如果靜音，請開聲音再測。）", "(The beep was not recorded from this PC's speakers, so the numbers above use an estimated speaker delay. Unmute this PC and test again.)")); sb.AppendLine(); }
            sb.AppendLine(L.T("這是程式量得到的部分。螢幕和喇叭本身的延遲量不到：如果你看到的閃和聽到的嗶沒對上，用「網路紀錄 → 聲音校正」調整，再測一次。",
                "This is what the program can measure. It cannot measure the delay of the screen and speakers themselves: if the flash and the beep still do not match for you, change \"Network log → Sound correction\" and test again."));
            if (soundOffset != 0) sb.AppendLine(L.T("（目前的聲音校正 " + soundOffset + " ms 已經算在上面的數字裡。）", "(The current sound correction of " + soundOffset + " ms is included in the numbers above.)"));
            MessageBox.Show(this, sb.ToString(), title);
        }

        void MarkSlow(object s, EventArgs e)
        {
            if (netMon != null) netMon.Mark();
            view.Focus();
        }

        int quality;
        bool privacy, offOnExit, highQuality = ClientSettings.HighQuality;
        int fpsLimit = ClientSettings.Fps;
        readonly ToolStripMenuItem privacyBtn = new ToolStripMenuItem();
        readonly ToolStripMenuItem hqBtn = new ToolStripMenuItem();
        readonly ToolStripButton matchBtn = new ToolStripButton();
        readonly ToolStripMenuItem videoBtn = new ToolStripMenuItem();
        bool videoWanted = ClientSettings.GpuStream, canVideo, videoOn;
        string videoInfo = "";
        H264Decoder decoder;    // 只在接收執行緒使用
        int badVideo, lastVideoReset;

        // 畫面執行緒卡住偵測：記下正在做什麼，卡超過 1 秒就寫到 client-error.log（找「按 Esc 後卡死」這類問題）
        volatile string uiStep = "";
        long uiPing;            // 0 = 沒有在等
        void UiWatchdog()
        {
            System.Diagnostics.Stopwatch clk = System.Diagnostics.Stopwatch.StartNew();
            bool logged = false;
            while (!closing)
            {
                Thread.Sleep(250);
                long sent = Interlocked.Read(ref uiPing);
                if (sent == 0)
                {
                    Interlocked.Exchange(ref uiPing, clk.ElapsedMilliseconds + 1);
                    try
                    {
                        BeginInvoke((MethodInvoker)delegate
                        {
                            long s0 = Interlocked.Exchange(ref uiPing, 0);
                            long stuck = clk.ElapsedMilliseconds + 1 - s0;
                            if (s0 > 0 && stuck >= 1000) LogStall("控制端畫面執行緒卡了 " + stuck + " ms，剛才在：" + uiStep);
                        });
                    }
                    catch { return; }
                    logged = false;
                }
                else if (!logged && clk.ElapsedMilliseconds + 1 - sent >= 3000)
                {
                    logged = true;
                    LogStall("控制端畫面執行緒卡住超過 3 秒，正在：" + uiStep);
                }
            }
        }

        static void LogStall(string s)
        {
            NetLog.Write(s);
            try { File.AppendAllText(System.IO.Path.Combine(ClientProgram.ClientSettingsDir, "client-error.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + s + Environment.NewLine); } catch { }
        }

        void SendVideoMode()
        {
            bool want = videoWanted && canVideo;
            Send(Msg.Build(Proto.VideoMode, delegate (BinaryWriter w) { w.Write(want); }));
        }

        void UpdateVideoButton()
        {
            bool shown = videoWanted && canVideo;
            videoBtn.Checked = shown;
            videoBtn.Enabled = canVideo;
            videoBtn.Text = L.T("顯示卡串流", "GPU streaming") + (shown && videoOn ? L.T("（使用中）", " (on)") : "");
            videoBtn.ToolTipText = !canVideo ? L.T("這台電腦無法解 H.264：", "This PC can't decode H.264: ") + videoInfo
                : shown && videoOn ? L.T("遠端用顯示卡壓縮畫面：", "The remote PC compresses the screen on its GPU: ") + videoInfo
                : shown && videoInfo.Length > 0 ? L.T("遠端無法使用，已改用一般方式：", "Not available on the remote PC, using the normal way: ") + videoInfo
                : L.T("勾選後：遠端用顯示卡（NVIDIA / Intel / AMD）把畫面壓成影片，文字更清楚、捲動更順、流量更少。", "When on: the remote PC compresses the screen into video on its GPU (NVIDIA / Intel / AMD): sharper text, smoother scrolling, less data.");
        }
        bool matchRes = ClientSettings.MatchResolution;
        readonly System.Windows.Forms.Timer viewSizeTimer = new System.Windows.Forms.Timer();
        Size sentViewSize;

        /// <summary>告訴被控端：遠端畫面在這裡顯示的區域有多大（勾了自動配合解析度時，被控端會改成最適合的解析度）。</summary>
        void SendViewSize(bool force)
        {
            uiStep = "通知畫面大小";
            if (closing || IsDisposed) return;
            Size sz = view.ClientSize;
            if (WindowState == FormWindowState.Minimized || sz.Width < 200 || sz.Height < 150) return;
            if (!force && sz == sentViewSize) return;
            sentViewSize = sz;
            bool en = matchRes;
            Send(Msg.Build(Proto.ViewSize, delegate (BinaryWriter w) { w.Write(en); w.Write(sz.Width); w.Write(sz.Height); }));
        }

        void UpdateMatchButton()
        {
            matchBtn.Text = matchRes ? L.T("☑ 自動配合解析度", "☑ Match resolution") : L.T("☐ 自動配合解析度", "☐ Match resolution");
            matchBtn.ToolTipText = L.T("勾選後：遠端有剛好符合這個畫面大小的解析度時（通常是全螢幕），連線期間暫時換成它，文字最清楚；沒有剛好的就維持原本的。斷線後自動改回。",
                "When on: if the remote PC has a resolution that exactly fits this view (usually in full screen), it switches to it while connected, for the sharpest text; otherwise it keeps its own resolution. It switches back when you disconnect.");
        }

        void SendSettings()
        {
            Send(Msg.Build(Proto.Settings, delegate (BinaryWriter w) { w.Write(quality); w.Write(privacy); w.Write(offOnExit); w.Write(highQuality); w.Write(fpsLimit); }));
        }

        void UpdateHqButton()
        {
            hqBtn.Checked = highQuality;
            hqBtn.Text = L.T("高畫質模式", "High quality mode");
            hqBtn.ToolTipText = L.T("勾選後：顯示卡串流改成接近無損（1080p 最多約 60 Mbps，網路跟不上時自動降低）；一般方式下移動中的畫面也是清晰的、網路慢也不降解析度。網路不好時請取消勾選。",
                "When on: GPU streaming becomes near lossless (up to about 60 Mbps at 1080p, lowered automatically when the network cannot keep up); in the normal way moving content stays sharp and resolution is never lowered. Turn it off on a poor network.");
        }

        // ---- 遠端聲音：被控端正在播放的聲音傳過來，在這台的喇叭播 ----
        readonly ToolStripMenuItem soundBtn = new ToolStripMenuItem();
        bool soundWanted = ClientSettings.RemoteSound;
        readonly SoundPlayer soundPlayer = new SoundPlayer();
        bool soundErrLogged;

        void UpdateSoundButton()
        {
            soundBtn.Checked = soundWanted;
            soundBtn.Text = soundWanted ? L.T("遠端聲音：開", "Remote sound: ON") : L.T("遠端聲音：關", "Remote sound: OFF");
            soundBtn.ToolTipText = L.T("在這台的喇叭播放遠端電腦正在播放的聲音（影片、音樂、系統音效）。", "Play the sound of the remote PC (video, music, system sounds) on this PC's speakers.");
        }

        void SendSoundWant()
        {
            bool want = soundWanted;
            Send(Msg.Build(Proto.SoundWant, delegate (BinaryWriter w) { w.Write(want); }));
        }

        // ---- 麥克風：把這台的麥克風聲音即時送到遠端（遠端需安裝 VB-Audio Virtual Cable） ----
        readonly ToolStripMenuItem micBtn = new ToolStripMenuItem();
        MicCapture micCapture;

        void UpdateMicButton()
        {
            micBtn.Checked = micCapture != null;
            micBtn.Text = micCapture != null ? L.T("麥克風：開（傳到遠端）", "Mic: ON (sent to remote)") : L.T("麥克風：關", "Mic: OFF");
            UpdateAudioMenu();
        }

        void StartMic()
        {
            MicCapture c = new MicCapture(delegate (byte[] pcm)
            {
                if (!closing) Send(Msg.Build(Proto.MicData, delegate (BinaryWriter w) { w.Write(pcm); }));
            });
            string err = c.Start();
            if (err != null) { MessageBox.Show(this, err, L.T("麥克風", "Microphone"), MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            micCapture = c;
            UpdateMicButton();
        }

        void StopMic(bool notifyRemote)
        {
            MicCapture c = micCapture;
            micCapture = null;
            if (c != null)
            {
                c.Stop();
                if (notifyRemote && !closing) Send(new byte[] { Proto.MicStop });
            }
            if (!closing) UpdateMicButton();
        }

        void UpdatePrivacyButton()
        {
            privacyBtn.Checked = privacy;
            privacyBtn.Text = privacy ? L.T("隱私模式：開（對方黑屏）", "Privacy: ON (remote is black)") : L.T("隱私模式：關", "Privacy: OFF");
            UpdateAudioMenu();
        }

        // 隱私模式、麥克風、遠端聲音收在同一格；隱私模式或麥克風開著時直接寫在格子上，不用點開也看得到
        readonly ToolStripDropDownButton audioMenu = new ToolStripDropDownButton();

        void UpdateAudioMenu()
        {
            bool mic = micCapture != null;
            string on = privacy && mic ? L.T("（隱私、麥克風開）", " (privacy, mic on)")
                : privacy ? L.T("（隱私開）", " (privacy on)")
                : mic ? L.T("（麥克風開）", " (mic on)") : "";
            audioMenu.Text = L.T("隱私／聲音", "Privacy / Sound") + on;
        }

        /// <summary>選單裡的單選項目：選了哪個就勾哪個。</summary>
        void AddChoices(ToolStripDropDownButton menu, string[] names, int selected, string tip, Action<int> pick)
        {
            ToolStripMenuItem[] items = new ToolStripMenuItem[names.Length];
            for (int i = 0; i < names.Length; i++)
            {
                int n = i;
                items[i] = new ToolStripMenuItem(names[i]);
                items[i].Checked = i == selected;
                items[i].ToolTipText = tip;
                items[i].Click += delegate
                {
                    for (int k = 0; k < items.Length; k++) items[k].Checked = k == n;
                    pick(n);
                    view.Focus();
                };
                menu.DropDownItems.Add(items[i]);
            }
        }

        /// <summary>不是使用者自己關掉的：外面會自動重連。</summary>
        public bool Lost, WasFullscreen, StartFullscreen;
        volatile bool hostV2;
        volatile byte bye;
        public int CurrentQuality { get { return quality; } }
        public bool CurrentPrivacy { get { return privacy; } }

        // ---- 鎖定、Ctrl+Alt+Del、重新開機 ----
        readonly ToolStripMenuItem sasBtn = new ToolStripMenuItem();

        void SendCommand(byte c)
        {
            Send(new byte[] { Proto.Command, c });
            view.Focus();
        }

        ToolStripDropDownButton PowerMenu()
        {
            ToolStripDropDownButton m = new ToolStripDropDownButton(L.T("鎖定／重開機", "Lock / Restart"));
            m.Enabled = false;      // 收到 HostInfo（v2 的被控端）才開放
            m.DropDownItems.Add(L.T("鎖定遠端電腦", "Lock the remote PC"), null, delegate { SendCommand(1); });
            sasBtn.Text = L.T("送出 Ctrl+Alt+Del", "Send Ctrl+Alt+Del");
            sasBtn.Enabled = false;
            sasBtn.ToolTipText = L.T("要先在遠端電腦的 Remote Control 圖示選單開啟「還沒登入 Windows 也能連線」。", "First turn on \"Allow connecting before Windows sign-in\" in the Remote Control icon's menu on the remote PC.");
            sasBtn.Click += delegate { SendCommand(2); };
            m.DropDownItems.Add(sasBtn);
            m.DropDownItems.Add(new ToolStripSeparator());
            m.DropDownItems.Add(L.T("重新開機…", "Restart..."), null, delegate
            {
                string q = L.T("要重新啟動遠端電腦嗎？請先存檔。", "Restart the remote PC? Save your work first.") + "\r\n\r\n" + (sasBtn.Enabled
                    ? L.T("開機後會自動連回登入畫面。", "It reconnects to the sign-in screen afterwards.")
                    : L.T("⚠ 遠端沒有開啟「還沒登入 Windows 也能連線」：重開機後，要有人在電腦前登入才連得回來。", "⚠ \"Allow connecting before Windows sign-in\" is off on the remote PC: after restarting, someone must sign in there before you can reconnect."));
                if (MessageBox.Show(this, q, L.T("重新開機", "Restart"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes) SendCommand(3);
                view.Focus();
            });
            return m;
        }
        ToolStripDropDownButton powerMenu;

        // ---- 複製貼上自動同步 ----
        readonly ToolStripMenuItem clipSyncBtn = new ToolStripMenuItem();
        ClipSync clipSync;

        void SetClipSync(bool on)
        {
            ClipSync old = clipSync;
            clipSync = null;
            if (old != null) old.Stop();
            Send(Msg.Build(Proto.ClipSyncWant, delegate (BinaryWriter w) { w.Write(on); }));
            if (!on) return;
            // 連線前就複製好的東西也先送過去，連上就能直接貼
            ClipSync c = new ClipSync(delegate (byte kind, byte[] data) { if (!closing) Send(RemoteControl.ClipSync.Message(kind, data)); }, true);
            clipSync = c;
            c.Start();
        }

        // ---- 連線品質：哪一段網路慢，直接寫在工具列上 ----
        ToolStripDropDownButton netMenu;

        void ShowVerdict(int where, long ms)
        {
            if (closing || netMenu == null) return;
            string delay = ms >= 0 ? " " + ms + " ms" : "";
            netMenu.Text = where == 1 ? L.T("⚠ 你這邊的 Wi-Fi／網路慢", "⚠ Your Wi-Fi / network is slow")
                : where == 2 ? L.T("⚠ 你這邊的對外網路慢", "⚠ Your internet is slow")
                : where == 3 ? L.T("⚠ 遠端那邊慢", "⚠ Remote side is slow") + delay
                : L.T("網路良好", "Network OK") + delay;
            netMenu.ForeColor = where == 0 ? SystemColors.ControlText : Color.Firebrick;
        }

        public ViewerForm(SecureChannel ch, string addr, int quality, bool privacy, bool offOnExit)
        {
            this.ch = ch; this.addr = addr;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            this.quality = quality; this.privacy = privacy; this.offOnExit = offOnExit;
            Text = L.T("遠端桌面 - ", "Remote Desktop - ") + addr;
            StartPosition = FormStartPosition.CenterScreen;
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Size = new Size(wa.Width * 4 / 5, wa.Height * 4 / 5);
            KeyPreview = false;

            view.Dock = DockStyle.Fill;
            view.ImeMode = ImeMode.Disable;   // 本機輸入法不介入，改由遠端的注音輸入法處理
            ImeMode = ImeMode.Disable;
            view.Paint += OnViewPaint;
            view.MouseMove += delegate (object s, MouseEventArgs e)
            {
                if (fullscreen && e.Y <= 1) ShowMiniBar();   // 全螢幕時滑鼠碰到最上緣：滑出小工具條
                SendMouse(Proto.MouseMove, e, 0, false);
            };
            view.MouseDown += delegate (object s, MouseEventArgs e) { view.Focus(); SendButton(e, true); };
            view.MouseUp += delegate (object s, MouseEventArgs e) { SendButton(e, false); };
            view.MouseWheel += delegate (object s, MouseEventArgs e) { Send(Msg.Build(Proto.MouseWheel, delegate (BinaryWriter w) { w.Write(e.Delta); w.Write(false); })); };
            view.Resize += delegate
            {
                view.Invalidate();
                Rectangle d = DestRect();
                if (curBmp != null && d.Width > 0 && Math.Abs((float)d.Width / remoteW - curScale) > 0.01f) ApplyCursor();
            };

            bar.GripStyle = ToolStripGripStyle.Hidden;
            AddButton(L.T("全螢幕", "Full screen"), ToggleFullscreen).ToolTipText = "Ctrl+Alt+F";
            bar.Items.Add(new ToolStripSeparator());
            ToolStripDropDownButton clipMenu = new ToolStripDropDownButton(L.T("複製貼上", "Copy & paste"));
            clipSyncBtn.Text = L.T("自動同步（一邊複製，另一邊直接貼上）", "Sync automatically (copy on one side, paste on the other)");
            clipSyncBtn.ToolTipText = L.T("文字和圖片都可以。只在連線中同步；密碼管理程式標記為不要記錄的內容不會送出。檔案請用「檔案傳輸」。", "Text and pictures. Only while connected; content that password managers mark as private is not sent. Use File transfer for files.");
            clipSyncBtn.Checked = ClientSettings.ClipSync;
            clipSyncBtn.Click += delegate
            {
                bool on = !ClientSettings.ClipSync;
                ClientSettings.ClipSync = on;
                clipSyncBtn.Checked = on;
                SetClipSync(on);
                view.Focus();
            };
            clipMenu.DropDownItems.Add(clipSyncBtn);
            clipMenu.DropDownItems.Add(new ToolStripSeparator());
            clipMenu.DropDownItems.Add(L.T("把我複製的文字送到遠端", "Send my copied text to remote"), null, delegate
            {
                string t = Clipboard.ContainsText() ? Clipboard.GetText() : "";
                Send(Msg.Build(Proto.ClipSet, delegate (BinaryWriter w) { w.Write(t); }));
                view.Focus();
            });
            clipMenu.DropDownItems.Add(L.T("拿回遠端複製的文字", "Get text copied on remote"), null, delegate { Send(new byte[] { Proto.ClipGet }); view.Focus(); });
            bar.Items.Add(clipMenu);
            ToolStripDropDownButton picMenu = new ToolStripDropDownButton(L.T("畫質", "Picture"));
            AddChoices(picMenu, new string[] { L.T("畫質：高", "Quality: High"), L.T("畫質：中", "Quality: Medium"), L.T("畫質：低", "Quality: Low") },
                quality >= 80 ? 0 : quality >= 60 ? 1 : 2, "", delegate (int n)
                {
                    this.quality = n == 0 ? 80 : n == 1 ? 60 : 40;
                    SendSettings();
                });
            picMenu.DropDownItems.Add(new ToolStripSeparator());
            AddChoices(picMenu, new string[] { L.T("上限 60 fps", "Max 60 fps"), L.T("上限 30 fps", "Max 30 fps") }, fpsLimit == 30 ? 1 : 0,
                L.T("每秒最多傳幾張畫面。網路或電腦比較慢時選 30，比較穩定。", "Most frames per second. Choose 30 on a slower network or PC for steadier playback."), delegate (int n)
                {
                    fpsLimit = n == 1 ? 30 : 60;
                    ClientSettings.Fps = fpsLimit;
                    SendSettings();
                });
            picMenu.DropDownItems.Add(new ToolStripSeparator());
            UpdateHqButton();
            hqBtn.Click += delegate
            {
                highQuality = !highQuality;
                ClientSettings.HighQuality = highQuality;
                UpdateHqButton();
                SendSettings();
                view.Focus();
            };
            picMenu.DropDownItems.Add(hqBtn);
            UpdateSmoothButton();
            smoothBtn.Click += delegate
            {
                smoothWanted = !smoothWanted;
                ClientSettings.Smooth = smoothWanted;
                if (!smoothWanted) SetSmooth(false, "關掉");
                UpdateSmoothButton();
                view.Focus();
            };
            picMenu.DropDownItems.Add(smoothBtn);
            UpdateMatchButton();
            matchBtn.Click += delegate
            {
                matchRes = !matchRes;
                ClientSettings.MatchResolution = matchRes;
                UpdateMatchButton();
                SendViewSize(true);
                view.Focus();
            };
            UpdateVideoButton();
            videoBtn.Click += delegate
            {
                videoWanted = !videoWanted;
                ClientSettings.GpuStream = videoWanted;
                videoInfo = "";
                UpdateVideoButton();
                SendVideoMode();
                view.Focus();
            };
            picMenu.DropDownItems.Add(videoBtn);
            bar.Items.Add(picMenu);
            // 視窗大小變了（含全螢幕切換）：停下來 0.8 秒後才通知被控端，拖拉邊框時不會一直換解析度
            viewSizeTimer.Interval = 800;
            viewSizeTimer.Tick += delegate { viewSizeTimer.Stop(); if (!closing && !IsDisposed) SendViewSize(false); };
            view.Resize += delegate { if (closing || IsDisposed) return; viewSizeTimer.Stop(); viewSizeTimer.Start(); };
            UpdatePrivacyButton();
            privacyBtn.Click += delegate
            {
                this.privacy = !this.privacy;
                UpdatePrivacyButton();
                SendSettings();
                view.Focus();
            };
            audioMenu.DropDownItems.Add(privacyBtn);
            UpdateMicButton();
            micBtn.Click += delegate
            {
                if (micCapture == null) StartMic(); else StopMic(true);
                view.Focus();
            };
            audioMenu.DropDownItems.Add(micBtn);
            UpdateSoundButton();
            soundBtn.Click += delegate
            {
                soundWanted = !soundWanted;
                ClientSettings.RemoteSound = soundWanted;
                if (!soundWanted) soundPlayer.Close();
                SendSoundWant();
                UpdateSoundButton();
                view.Focus();
            };
            audioMenu.DropDownItems.Add(soundBtn);
            bar.Items.Add(audioMenu);

            // ---- 檔案傳輸 ----
            ToolStripDropDownButton fileMenu = new ToolStripDropDownButton(L.T("檔案傳輸", "File transfer"));
            fileMenu.DropDownItems.Add(L.T("傳送檔案到遠端…", "Send files to remote..."), null, delegate
            {
                using (OpenFileDialog d = new OpenFileDialog())
                {
                    d.Multiselect = true; d.Title = L.T("選擇要傳到遠端的檔案", "Choose files to send to the remote PC");
                    if (d.ShowDialog(this) == DialogResult.OK) StartUpload(d.FileNames);
                }
                view.Focus();
            });
            fileMenu.DropDownItems.Add(L.T("傳送資料夾到遠端…", "Send a folder to remote..."), null, delegate
            {
                using (FolderBrowserDialog d = new FolderBrowserDialog())
                {
                    d.Description = L.T("選擇要傳到遠端的資料夾", "Choose a folder to send to the remote PC");
                    if (d.ShowDialog(this) == DialogResult.OK) StartUpload(new string[] { d.SelectedPath });
                }
                view.Focus();
            });
            fileMenu.DropDownItems.Add(new ToolStripSeparator());
            fileMenu.DropDownItems.Add(L.T("下載遠端檔案（先在遠端選取檔案按 Ctrl+C）", "Download remote files (select files on the remote PC and press Ctrl+C first)"), null, delegate
            {
                if (downRecv != null) { MessageBox.Show(this, L.T("已經有一個下載正在進行", "A download is already in progress"), L.T("檔案傳輸", "File transfer")); return; }
                Send(new byte[] { FileMsg.DownloadRequest });
                view.Focus();
            });
            fileMenu.DropDownItems.Add(L.T("開啟本機的下載資料夾", "Open local download folder"), null, delegate
            {
                Directory.CreateDirectory(LocalInbox);
                FileMsg.OpenFolder(LocalInbox);
            });
            bar.Items.Add(fileMenu);
            powerMenu = PowerMenu();
            bar.Items.Add(powerMenu);
            bar.Items.Add(matchBtn);   // 常要切換比較，直接放在工具列上打勾
            netMenu = new ToolStripDropDownButton(L.T("網路", "Network"));
            netMenu.DropDownItems.Add(L.T("標記：現在很卡", "Mark: it is slow now"), null, MarkSlow);
            netMenu.DropDownItems.Add(L.T("開啟這台電腦的紀錄", "Open the log on this PC"), null, delegate { NetLog.Open(); });
            netMenu.DropDownItems.Add(new ToolStripSeparator());
            netMenu.DropDownItems.Add(L.T("測試聲音和畫面有沒有對上（約 15 秒）", "Test sound and picture sync (about 15 s)"), null, delegate { StartSyncTest(); });
            offsetMenu = new ToolStripMenuItem("");
            offsetMenu.DropDownItems.Add(L.T("聲音晚一點（+20 ms）", "Sound later (+20 ms)"), null, delegate { SetSoundOffset(soundOffset + 20); });
            offsetMenu.DropDownItems.Add(L.T("聲音早一點（-20 ms）", "Sound earlier (-20 ms)"), null, delegate { SetSoundOffset(soundOffset - 20); });
            offsetMenu.DropDownItems.Add(L.T("歸零", "Reset to 0"), null, delegate { SetSoundOffset(0); });
            netMenu.DropDownItems.Add(offsetMenu);
            SetSoundOffset(soundOffset);
            bar.Items.Add(netMenu);
            AddButton(L.T("斷開", "Disconnect"), delegate { Close(); });

            xferCancel.Text = L.T("取消傳輸", "Cancel transfer");
            xferCancel.Alignment = ToolStripItemAlignment.Right;
            xferCancel.Click += delegate { CancelTransfers(); view.Focus(); };
            xferBar.Alignment = ToolStripItemAlignment.Right;
            xferBar.Size = new Size(120, 16);
            xferLabel.Alignment = ToolStripItemAlignment.Right;
            xferCancel.Visible = xferBar.Visible = false;
            bar.Items.Add(xferCancel);
            bar.Items.Add(xferBar);
            bar.Items.Add(xferLabel);
            xferTimer.Interval = 300;
            xferTimer.Tick += delegate { UpdateTransferUi(); };

            view.AllowDrop = true;
            view.DragEnter += delegate (object s, DragEventArgs e)
            {
                e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            };
            view.DragDrop += delegate (object s, DragEventArgs e)
            {
                string[] paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (paths != null) StartUpload(paths);
            };

            Controls.Add(view);
            Controls.Add(bar);
            BuildMiniBar();
            Controls.Add(miniBar);
            miniBar.BringToFront();

            statTimer.Interval = 1000;
            statTimer.Tick += delegate
            {
                long b = ch.BytesReceived;
                if (fullscreen && (upSender != null || downRecv != null)) { frames = 0; lastBytes = b; return; }
                Text = string.Format(L.T("遠端桌面 - {0}   {1} fps   {2} KB/s", "Remote Desktop - {0}   {1} fps   {2} KB/s"), addr, frames, (b - lastBytes) / 1024);
                frames = 0; lastBytes = b;
            };

            Load += delegate
            {
                Application.AddMessageFilter(this);
                InstallKeyboardHook();
                DisableIme(Handle); DisableIme(view.Handle);
                Thread ks = new Thread(InputSendLoop);
                ks.IsBackground = true;
                ks.Start();
                SendSettings();
                SendViewSize(true);
                SendSoundWant();
                if (ClientSettings.ClipSync) SetClipSync(true);
                Thread rx = new Thread(ReceiveLoop);
                rx.IsBackground = true;
                rx.Start();
                Thread wd = new Thread(UiWatchdog);
                wd.IsBackground = true;
                wd.Start();
                statTimer.Start();
                netMon = new ClientNetMonitor(addr, NetStats, delegate (string s) { Send(Msg.Build(Proto.NetNote, delegate (BinaryWriter w) { w.Write(s); })); });
                netMon.Verdict = delegate (int where, long ms) { BeginInvoke((MethodInvoker)delegate { ShowVerdict(where, ms); }); };
                netMon.Start();
                if (StartFullscreen) ToggleFullscreen(null, EventArgs.Empty);
                view.Focus();
            };
            Deactivate += delegate { ReleaseKeys(); ReleaseButtons(); };
            view.MouseCaptureChanged += delegate { if (!view.Capture) ReleaseButtons(); };
            FormClosed += delegate
            {
                closing = true;
                if (clipSync != null) clipSync.Stop();
                miniTimer.Stop();
                soundPlayer.Close();
                if (d2d != null) { try { d2d.Dispose(); } catch { } d2d = null; }
                viewSizeTimer.Stop();
                viewSizeTimer.Dispose();
                if (netMon != null) netMon.Disconnected();
                statTimer.Stop();
                xferTimer.Stop();
                FileSender us = upSender;
                if (us != null) us.Cancel();
                lock (xferLock) { if (downRecv != null) downRecv.Abort(); downRecv = null; }
                Application.RemoveMessageFilter(this);
                UninstallKeyboardHook();
                StopMic(false);
                outQueue.CompleteAdding();
                ch.Dispose();
                lock (fbLock) { if (fb != null) fb.Dispose(); fb = null; }
            };
        }

        // ---- 檔案傳輸 ----
        volatile FileSender upSender;
        volatile FileReceiver downRecv;
        readonly object xferLock = new object();
        readonly ToolStripLabel xferLabel = new ToolStripLabel();
        readonly ToolStripProgressBar xferBar = new ToolStripProgressBar();
        readonly ToolStripButton xferCancel = new ToolStripButton();
        readonly System.Windows.Forms.Timer xferTimer = new System.Windows.Forms.Timer();

        static string LocalInbox
        {
            get { return System.IO.Path.Combine(Environment.GetEnvironmentVariable("USERPROFILE"), "Downloads", "RemoteControl"); }
        }

        void UiAsync(MethodInvoker a)
        {
            if (closing) return;
            try { BeginInvoke(a); } catch { }
        }

        void StartUpload(IEnumerable<string> paths)
        {
            if (upSender != null) { MessageBox.Show(this, L.T("已經有一個上傳正在進行", "An upload is already in progress"), L.T("檔案傳輸", "File transfer")); return; }
            List<KeyValuePair<string, string>> files;
            try { files = FileMsg.Expand(paths); }
            catch (Exception ex) { MessageBox.Show(this, L.T("讀取檔案失敗：", "Failed to read files: ") + ex.Message, L.T("檔案傳輸", "File transfer")); return; }
            if (files.Count == 0) { MessageBox.Show(this, L.T("沒有可以傳送的檔案（資料夾是空的？）", "No files to send (is the folder empty?)"), L.T("檔案傳輸", "File transfer")); return; }

            FileSender s = new FileSender(ch, files);
            s.Finished = delegate (FileSender x)
            {
                UiAsync(delegate
                {
                    upSender = null;
                    if (x.Error == null)
                        ShowTransferResult(L.T("✔ 已傳送 ", "✔ Sent ") + x.FileCount + L.T(" 個檔案到遠端桌面的「遠端傳來的檔案」", " file(s) to the remote desktop folder"));
                    else
                    {
                        ShowTransferResult(L.T("上傳已中止", "Upload stopped"));
                        if (x.Error != "已取消") MessageBox.Show(this, L.T("上傳中止：", "Upload stopped: ") + x.Error, L.T("檔案傳輸", "File transfer"));
                    }
                });
            };
            upSender = s;
            s.Start();
            xferTimer.Start();
            UpdateTransferUi();
        }

        void CancelTransfers()
        {
            FileSender u = upSender;
            if (u != null) u.Cancel();
            lock (xferLock)
            {
                if (downRecv != null)
                {
                    downRecv.Fail("已取消");
                    downRecv = null;
                    ShowTransferResult(L.T("下載已取消", "Download cancelled"));
                }
            }
        }

        // 在接收執行緒呼叫
        void HandleFileMessage(byte[] m)
        {
            switch (m[0])
            {
                case FileMsg.Ack:
                    { FileSender s = upSender; if (s != null) s.OnAck(); return; }
                case FileMsg.Saved:
                    { FileSender s = upSender; if (s != null) s.OnSaved(Msg.Reader(m).ReadString()); return; }
                case FileMsg.Fail:
                    { FileSender s = upSender; if (s != null) s.OnFail(Msg.Reader(m).ReadString()); return; }
                case FileMsg.DownloadStart:
                    {
                        BinaryReader r = Msg.Reader(m);
                        FileReceiver d = new FileReceiver(ch, LocalInbox);
                        d.ExpectedCount = r.ReadInt32();
                        d.Total = r.ReadInt64();
                        lock (xferLock) downRecv = d;
                        UiAsync(delegate { xferTimer.Start(); UpdateTransferUi(); });
                        return;
                    }
            }

            // Begin / Data / End / Done / Cancel：下載中的資料
            FileReceiver dr;
            bool finished;
            lock (xferLock)
            {
                dr = downRecv;
                if (dr == null)
                {
                    if (m[0] == FileMsg.Cancel)
                    {
                        string reason = Msg.Reader(m).ReadString();
                        UiAsync(delegate { MessageBox.Show(this, reason, L.T("下載遠端檔案", "Download remote files")); });
                    }
                    return;
                }
                finished = dr.Handle(m);
                if (finished) downRecv = null;
            }
            if (!finished) return;
            UiAsync(delegate
            {
                if (dr.Error == null)
                {
                    ShowTransferResult(L.T("✔ 已下載 ", "✔ Downloaded ") + dr.Files + L.T(" 個檔案到「下載\\RemoteControl」", " file(s) to \"Downloads\\RemoteControl\""));
                    FileMsg.OpenFolder(dr.BaseDir);
                }
                else
                {
                    ShowTransferResult(L.T("下載已中止", "Download stopped"));
                    if (dr.Error != "已取消") MessageBox.Show(this, L.T("下載中止：", "Download stopped: ") + dr.Error, L.T("檔案傳輸", "File transfer"));
                }
            });
        }

        void ShowTransferResult(string text)
        {
            xferLabel.Text = text;
            UpdateTransferUi();
        }

        static string FormatSize(long b)
        {
            if (b >= 1L << 30) return (b / (double)(1L << 30)).ToString("0.00") + " GB";
            if (b >= 1L << 20) return (b / (double)(1L << 20)).ToString("0.0") + " MB";
            return (b / 1024.0).ToString("0") + " KB";
        }

        static int Pct(long done, long total)
        {
            return total > 0 ? (int)Math.Min(100, done * 100 / total) : 100;
        }

        void UpdateTransferUi()
        {
            FileSender u = upSender;
            FileReceiver d = downRecv;
            bool active = u != null || d != null;
            xferBar.Visible = xferCancel.Visible = active;
            if (!active) { xferTimer.Stop(); return; }

            // 上傳與下載可以同時進行：文字分別顯示，進度條顯示合計
            long allDone = 0, allTotal = 0;
            List<string> parts = new List<string>();
            if (u != null)
            {
                long done = Interlocked.Read(ref u.Sent), total = u.Total;
                parts.Add(L.T("↑上傳 ", "↑Upload ") + u.FileIndex + "/" + u.FileCount + L.T(" 檔  ", " files  ") + FormatSize(done) + " / " + FormatSize(total) + " (" + Pct(done, total) + "%)");
                allDone += done; allTotal += total;
            }
            if (d != null)
            {
                long done = d.Received, total = d.Total;
                parts.Add(L.T("↓下載 ", "↓Download ") + Math.Min(d.Files + 1, d.ExpectedCount) + "/" + d.ExpectedCount + L.T(" 檔  ", " files  ") + FormatSize(done) + " / " + FormatSize(total) + " (" + Pct(done, total) + "%)");
                allDone += done; allTotal += total;
            }
            xferBar.Value = Pct(allDone, allTotal);
            xferLabel.Text = string.Join("    ", parts.ToArray());
            if (fullscreen) Text = xferLabel.Text;   // 全螢幕時工具列隱藏，至少在工作列標題看得到
        }

        ToolStripButton AddButton(string text, EventHandler click)
        {
            ToolStripButton b = new ToolStripButton(text);
            b.Click += delegate (object s, EventArgs e) { click(s, e); view.Focus(); };
            bar.Items.Add(b);
            return b;
        }

        void Send(byte[] m)
        {
            if (closing) return;
            if (m.Length == 0 || (m[0] >= Proto.MouseMove && m[0] <= Proto.Key) || m[0] == Proto.KeyText) NoteInput();
            try { outQueue.Add(m); } catch { }
        }

        Rectangle DestRect()
        {
            Size c = view.ClientSize;
            if (remoteW <= 0 || remoteH <= 0 || c.Width <= 0 || c.Height <= 0) return Rectangle.Empty;
            double s = Math.Min((double)c.Width / remoteW, (double)c.Height / remoteH);
            int w = (int)(remoteW * s), h = (int)(remoteH * s);
            return new Rectangle((c.Width - w) / 2, (c.Height - h) / 2, w, h);
        }

        bool MapPoint(Point p, out int x, out int y)
        {
            Rectangle d = DestRect();
            x = y = 0;
            if (d.Width <= 0) return false;
            x = (int)((long)(p.X - d.X) * remoteW / d.Width);
            y = (int)((long)(p.Y - d.Y) * remoteH / d.Height);
            x = Math.Max(0, Math.Min(remoteW - 1, x));
            y = Math.Max(0, Math.Min(remoteH - 1, y));
            return true;
        }

        // 滑鼠移動合併：佇列裡最多只有一個「移動」記號，送出時取最新位置，網路忙時不會越積越多
        static readonly byte[] MoveMarker = new byte[0];
        byte[] latestMove;
        int movePending;
        int lastX, lastY;
        bool hadMove;
        readonly HashSet<byte> pressedButtons = new HashSet<byte>();

        void SendMouse(byte type, MouseEventArgs e, byte button, bool down)
        {
            int x, y;
            if (!MapPoint(e.Location, out x, out y)) return;
            // Windows 有時候滑鼠沒動也會發「移動」（游標形狀換了、工具列重排）：位置一樣就不送，也不算操作
            if (type == Proto.MouseMove && x == lastX && y == lastY && hadMove) return;
            hadMove = true;
            lastX = x; lastY = y;
            if (type == Proto.MouseMove)
            {
                Interlocked.Exchange(ref latestMove, Msg.Build(type, delegate (BinaryWriter w) { w.Write(x); w.Write(y); }));
                if (Interlocked.Exchange(ref movePending, 1) == 0) Send(MoveMarker);
            }
            else
            {
                if (down) pressedButtons.Add(button); else pressedButtons.Remove(button);
                Send(Msg.Build(type, delegate (BinaryWriter w) { w.Write(button); w.Write(down); w.Write(x); w.Write(y); }));
            }
        }

        // 視窗失去焦點或滑鼠擷取時，把還按著的按鍵放開，避免遠端一直以為左鍵按著
        void ReleaseButtons()
        {
            foreach (byte b in pressedButtons)
            {
                byte bb = b; int x = lastX, y = lastY;
                Send(Msg.Build(Proto.MouseButton, delegate (BinaryWriter w) { w.Write(bb); w.Write(false); w.Write(x); w.Write(y); }));
            }
            pressedButtons.Clear();
        }

        void SendButton(MouseEventArgs e, bool down)
        {
            byte b;
            switch (e.Button)
            {
                case MouseButtons.Left: b = 0; break;
                case MouseButtons.Right: b = 1; break;
                case MouseButtons.Middle: b = 2; break;
                case MouseButtons.XButton1: b = 3; break;
                case MouseButtons.XButton2: b = 4; break;
                default: return;
            }
            SendMouse(Proto.MouseButton, e, b, down);
        }

        void SendKey(int vk, bool down, bool ext)
        {
            Send(Msg.Build(Proto.Key, delegate (BinaryWriter w) { w.Write((ushort)vk); w.Write(down); w.Write(ext); }));
        }

        void ReleaseKeys()
        {
            foreach (int k in downKeys) SendKey(k & 0xFFFF, false, (k & 0x10000) != 0);
            downKeys.Clear();
        }

        // ---- 鍵盤：低階攔截 ----
        // 視窗在前景時，用 WH_KEYBOARD_LL 在 Windows 與輸入法處理之前攔下所有按鍵（含 Win、PrtSc、Alt+Tab、
        // Win+Shift+S），原封不動送到遠端，本機不處理。這樣遠端的注音輸入法、截圖快捷鍵都能正常使用。
        delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string name);
        [DllImport("imm32.dll")] static extern IntPtr ImmAssociateContext(IntPtr hwnd, IntPtr himc);

        HookProc kbProc;
        IntPtr kbHook;
        readonly System.Collections.Concurrent.BlockingCollection<byte[]> outQueue = new System.Collections.Concurrent.BlockingCollection<byte[]>();

        static void DisableIme(IntPtr hwnd)
        {
            try { ImmAssociateContext(hwnd, IntPtr.Zero); } catch { }
        }

        void InstallKeyboardHook()
        {
            kbProc = KeyboardHook;
            kbHook = SetWindowsHookEx(13, kbProc, GetModuleHandle(null), 0);
        }

        void UninstallKeyboardHook()
        {
            if (kbHook != IntPtr.Zero) UnhookWindowsHookEx(kbHook);
            kbHook = IntPtr.Zero;
        }

        bool CapturingKeyboard()
        {
            return !closing && GetForegroundWindow() == Handle && !bar.ContainsFocus;
        }

        IntPtr KeyboardHook(int code, IntPtr w, IntPtr l)
        {
            if (code >= 0 && CapturingKeyboard())
            {
                int vk = Marshal.ReadInt32(l, 0);
                int flags = Marshal.ReadInt32(l, 8);
                if ((flags & 0x10) == 0)   // 忽略程式模擬的按鍵
                {
                    OnLocalKey(vk, (flags & 0x80) == 0, (flags & 0x01) != 0);
                    return new IntPtr(1);  // 本機不處理
                }
            }
            return CallNextHookEx(kbHook, code, w, l);
        }

        bool IsDown(params int[] vks)
        {
            foreach (int v in vks)
                if (downKeys.Contains(v) || downKeys.Contains(v | 0x10000)) return true;
            return false;
        }

        void OnLocalKey(int vk, bool down, bool ext)
        {
            // 本機快捷鍵 Ctrl+Alt+F：切換全螢幕（不送到遠端）
            if (down && vk == (int)Keys.F && IsDown(0x11, 0xA2, 0xA3) && IsDown(0x12, 0xA4, 0xA5))
            {
                BeginInvoke((MethodInvoker)delegate { ToggleFullscreen(null, EventArgs.Empty); });
                return;
            }
            int id = vk | (ext ? 0x10000 : 0);
            if (down) downKeys.Add(id); else downKeys.Remove(id);
            SendKey(vk, down, ext);
        }

        // 所有輸入訊息經由佇列在背景送出：避免網路忙碌（例如正在傳檔）時卡住介面或鍵盤攔截
        void InputSendLoop()
        {
            try
            {
                foreach (byte[] m0 in outQueue.GetConsumingEnumerable())
                {
                    if (closing) break;
                    byte[] m = m0;
                    if (m == MoveMarker)
                    {
                        Interlocked.Exchange(ref movePending, 0);
                        m = Interlocked.Exchange(ref latestMove, null);
                        if (m == null) continue;
                    }
                    try { ch.Send(m); } catch { }
                }
            }
            catch { }
        }

        // 備援：若低階攔截安裝失敗，改用視窗訊息
        public bool PreFilterMessage(ref Message m)
        {
            const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
            if (m.Msg != WM_KEYDOWN && m.Msg != WM_KEYUP && m.Msg != WM_SYSKEYDOWN && m.Msg != WM_SYSKEYUP) return false;
            if (kbHook != IntPtr.Zero) return false;
            if (Form.ActiveForm != this) return false;
            if (bar.Focused || (bar.Items.Count > 0 && bar.ContainsFocus)) return false;

            int vk = (int)m.WParam.ToInt64() & 0xFF;
            bool down = m.Msg == WM_KEYDOWN || m.Msg == WM_SYSKEYDOWN;
            bool ext = ((m.LParam.ToInt64() >> 24) & 1) != 0;
            if (vk == 0x10 && ((m.LParam.ToInt64() >> 16) & 0xFF) == 0x36) vk = 0xA1;   // 右 Shift：遠端設定只用右 Shift 切換中英時才分得出來

            // 本機快捷鍵 Ctrl+Alt+F：切換全螢幕
            if (down && vk == (int)Keys.F && (ModifierKeys & (Keys.Control | Keys.Alt)) == (Keys.Control | Keys.Alt))
            {
                ToggleFullscreen(null, EventArgs.Empty);
                return true;
            }

            int id = vk | (ext ? 0x10000 : 0);
            if (down) downKeys.Add(id); else downKeys.Remove(id);
            SendKey(vk, down, ext);
            return true;
        }

        // ---- 全螢幕小工具條：滑鼠移到螢幕最上緣時滑出，離開後自動收起 ----
        readonly FlowLayoutPanel miniBar = new FlowLayoutPanel();
        readonly System.Windows.Forms.Timer miniTimer = new System.Windows.Forms.Timer();
        bool miniWanted;
        DateTime miniLastInside;

        void BuildMiniBar()
        {
            miniBar.AutoSize = true;
            miniBar.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            miniBar.WrapContents = false;
            miniBar.BackColor = Color.FromArgb(45, 45, 48);
            miniBar.Padding = new Padding(8, 4, 8, 6);
            miniBar.Visible = false;

            Label l = new Label();
            l.Text = addr;
            l.ForeColor = Color.Gainsboro;
            l.AutoSize = true;
            l.Anchor = AnchorStyles.Left;
            l.Margin = new Padding(4, 0, 12, 0);
            miniBar.Controls.Add(l);
            miniBar.Controls.Add(MiniButton(L.T("退出全螢幕", "Exit full screen"), delegate { ToggleFullscreen(null, EventArgs.Empty); }));
            miniBar.Controls.Add(MiniButton(L.T("標記：現在很卡", "Mark: slow now"), delegate { MarkSlow(null, EventArgs.Empty); }));
            miniBar.Controls.Add(MiniButton(L.T("斷開", "Disconnect"), delegate { Close(); }));

            miniTimer.Interval = 15;
            miniTimer.Tick += delegate { MiniTick(); };
        }

        Button MiniButton(string text, EventHandler click)
        {
            Button b = new Button();
            b.Text = text;
            b.AutoSize = true;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = Color.FromArgb(100, 100, 104);
            b.BackColor = Color.FromArgb(62, 62, 66);
            b.ForeColor = Color.White;
            b.Margin = new Padding(4);
            b.Padding = new Padding(8, 0, 8, 0);
            b.TabStop = false;
            b.Cursor = Cursors.Hand;
            b.Click += click;
            return b;
        }

        void ShowMiniBar()
        {
            if (!fullscreen) return;
            miniWanted = true;
            miniLastInside = DateTime.Now;
            if (!miniBar.Visible)
            {
                miniBar.Size = miniBar.PreferredSize;
                miniBar.Left = (ClientSize.Width - miniBar.Width) / 2;
                miniBar.Top = -miniBar.Height;
                miniBar.Visible = true;
                miniBar.BringToFront();
            }
            miniTimer.Start();
        }

        void HideMiniBarNow()
        {
            miniWanted = false;
            miniTimer.Stop();
            miniBar.Visible = false;
        }

        void MiniTick()
        {
            if (closing || IsDisposed) { miniTimer.Stop(); return; }
            if (!fullscreen) { HideMiniBarNow(); return; }
            // 滑鼠在工具條附近就保持顯示；離開 0.7 秒後收起
            Rectangle near = RectangleToScreen(new Rectangle(miniBar.Left - 40, 0, miniBar.Width + 80, miniBar.Height + 30));
            if (near.Contains(Cursor.Position)) miniLastInside = DateTime.Now;
            else if ((DateTime.Now - miniLastInside).TotalMilliseconds > 700) miniWanted = false;

            int target = miniWanted ? 0 : -miniBar.Height;
            int step = Math.Max(2, miniBar.Height / 5);
            if (miniBar.Top < target) miniBar.Top = Math.Min(target, miniBar.Top + step);
            else if (miniBar.Top > target) miniBar.Top = Math.Max(target, miniBar.Top - step);
            else if (!miniWanted) HideMiniBarNow();
        }

        void ToggleFullscreen(object s, EventArgs e)
        {
            uiStep = fullscreen ? "退出全螢幕" : "進入全螢幕";
            fullscreen = !fullscreen;
            if (!fullscreen) HideMiniBarNow();
            if (fullscreen)
            {
                prevState = WindowState;
                bar.Visible = false;
                FormBorderStyle = FormBorderStyle.None;
                WindowState = FormWindowState.Normal;
                Bounds = Screen.FromControl(this).Bounds;
            }
            else
            {
                FormBorderStyle = FormBorderStyle.Sizable;
                bar.Visible = true;
                Rectangle wa = Screen.FromControl(this).WorkingArea;
                Bounds = new Rectangle(wa.X + wa.Width / 10, wa.Y + wa.Height / 10, wa.Width * 4 / 5, wa.Height * 4 / 5);
                WindowState = prevState;
            }
            view.Focus();
        }

        /// <summary>畫面（fb）的這一塊變了（在 fbLock 裡呼叫）。</summary>
        void MarkFb(Rectangle r)
        {
            fbDirty = fbDirty.IsEmpty ? r : Rectangle.Union(fbDirty, r);
        }

        /// <summary>用顯示卡顯示：只上傳變動的區域，縮放和顯示都由顯示卡做。不能用時回傳 false。</summary>
        bool PaintGpu()
        {
            uiStep = "GPU 顯示畫面";
            if (d2dFailed) return false;
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                lock (fbLock)
                {
                    Rectangle d = DestRect();
                    if (fb == null || d.Width <= 0) return false;
                    if (d2d == null) { d2d = new D2DView(); view.UseGpu(true); }
                    if (disp != null) { disp.Dispose(); disp = null; }    // GDI+ 的縮放快取不用了
                    Rectangle all = new Rectangle(0, 0, fb.Width, fb.Height);
                    Rectangle up = d2d.NeedsFullUpload ? all : fbDirty;
                    if (!up.IsEmpty)
                    {
                        BitmapData bd = fb.LockBits(all, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                        try { d2d.Upload(view.Handle, view.ClientSize, fb.Width, fb.Height, up, bd.Scan0, bd.Stride); }
                        finally { fb.UnlockBits(bd); }
                    }
                    fbDirty = Rectangle.Empty;
                    if (!d2d.Draw(view.Handle, view.ClientSize, d)) { NetLog.Write("控制端：顯示卡重設，重新上傳畫面"); view.Invalidate(); }   // 顯示卡重設：下次整張重傳
                }
                Interlocked.Increment(ref paintCount);
                Interlocked.Add(ref paintMs, sw.ElapsedMilliseconds);
                return true;
            }
            catch (Exception ex)
            {
                d2dFailed = true;
                NetLog.Write("控制端 GPU 顯示無法使用，改用一般方式: " + ex.Message);
                if (d2d != null) { try { d2d.Dispose(); } catch { } d2d = null; }
                view.UseGpu(false);
                return false;
            }
        }

        void OnViewPaint(object sender, PaintEventArgs e)
        {
            if (PaintGpu()) return;
            System.Diagnostics.Stopwatch psw = System.Diagnostics.Stopwatch.StartNew();
            OnViewPaintGdi(e);
            Interlocked.Increment(ref paintCount);
            Interlocked.Add(ref paintMs, psw.ElapsedMilliseconds);
        }

        void OnViewPaintGdi(PaintEventArgs e)
        {
            uiStep = "CPU 顯示畫面";
            Graphics g = e.Graphics;
            lock (fbLock)
            {
                Rectangle d = DestRect();
                if (fb == null || d.Width <= 0)
                {
                    g.Clear(Color.Black);
                    TextRenderer.DrawText(g, L.T("等待畫面…", "Waiting for screen..."), Font, view.ClientRectangle, Color.Gray,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                    return;
                }
                using (Brush b = new SolidBrush(Color.Black))
                {
                    g.FillRectangle(b, 0, 0, view.Width, d.Y);
                    g.FillRectangle(b, 0, d.Bottom, view.Width, view.Height - d.Bottom);
                    g.FillRectangle(b, 0, d.Y, d.X, d.Height);
                    g.FillRectangle(b, d.Right, d.Y, view.Width - d.Right, d.Height);
                }
                if (disp == null || disp.Width != d.Width || disp.Height != d.Height)
                {
                    // 視窗大小改變：整張重新縮放一次
                    if (disp != null) disp.Dispose();
                    disp = new Bitmap(d.Width, d.Height, PixelFormat.Format32bppPArgb);
                    using (Graphics dg = Graphics.FromImage(disp))
                        ScaleInto(dg, new Rectangle(0, 0, remoteW, remoteH));
                }
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.CompositingMode = CompositingMode.SourceCopy;
                g.DrawImage(disp, d.X, d.Y, d.Width, d.Height);
            }
        }

        static readonly ImageAttributes edgeClamp = MakeEdgeClamp();
        static ImageAttributes MakeEdgeClamp()
        {
            ImageAttributes a = new ImageAttributes();
            a.SetWrapMode(WrapMode.TileFlipXY);   // 縮放時邊緣不要混到灰色
            return a;
        }

        /// <summary>把 fb 上的一塊區域（遠端座標）縮放畫到 disp；回傳 disp 上被更新的範圍。須持有 fbLock。</summary>
        Rectangle ScaleInto(Graphics dg, Rectangle sr)
        {
            dg.CompositingMode = CompositingMode.SourceCopy;
            if (disp.Width == remoteW && disp.Height == remoteH)
            {
                dg.InterpolationMode = InterpolationMode.NearestNeighbor;
                dg.DrawImage(fb, sr, sr, GraphicsUnit.Pixel);
                return sr;
            }
            double sx = (double)disp.Width / remoteW, sy = (double)disp.Height / remoteH;
            Rectangle inner = Rectangle.FromLTRB((int)Math.Floor(sr.Left * sx), (int)Math.Floor(sr.Top * sy),
                (int)Math.Ceiling(sr.Right * sx), (int)Math.Ceiling(sr.Bottom * sy));
            inner.Intersect(new Rectangle(0, 0, disp.Width, disp.Height));
            // 多取幾個像素當縮放的參考，但只寫入變動的範圍，接縫才不會有痕跡
            Rectangle src = Rectangle.Inflate(sr, 3, 3);
            src.Intersect(new Rectangle(0, 0, remoteW, remoteH));
            RectangleF dst = new RectangleF((float)(src.X * sx), (float)(src.Y * sy), (float)(src.Width * sx), (float)(src.Height * sy));
            dg.SetClip(inner);
            dg.InterpolationMode = InterpolationMode.Bilinear;
            dg.PixelOffsetMode = PixelOffsetMode.Half;
            dg.DrawImage(fb, Rectangle.Round(dst), src.X, src.Y, src.Width, src.Height, GraphicsUnit.Pixel, edgeClamp);
            dg.ResetClip();
            return inner;
        }

        // ---- 遠端游標 ----
        void ApplyCursor()
        {
            uiStep = "換游標";
            if (closing) return;
            if (!cursorVisible || curBmp == null)
            {
                if (blankHandle == IntPtr.Zero)
                    using (Bitmap b = new Bitmap(1, 1, PixelFormat.Format32bppArgb)) blankHandle = CursorMaker.Create(b, 0, 0);
                if (!cursorVisible && blankHandle != IntPtr.Zero) view.Cursor = new Cursor(blankHandle);
                else view.Cursor = Cursors.Default;
                return;
            }
            Rectangle d = DestRect();
            float s = d.Width > 0 && remoteW > 0 ? (float)d.Width / remoteW : 1f;
            int w = Math.Max(1, (int)Math.Round(curBmp.Width * s)), h = Math.Max(1, (int)Math.Round(curBmp.Height * s));
            IntPtr nc;
            using (Bitmap b = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(b))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(curBmp, 0, 0, w, h);
                }
                nc = CursorMaker.Create(b, (int)Math.Round(curHot.X * s), (int)Math.Round(curHot.Y * s));
            }
            if (nc == IntPtr.Zero) return;
            view.Cursor = new Cursor(nc);
            if (curHandle != IntPtr.Zero) CursorMaker.DestroyIcon(curHandle);
            curHandle = nc;
            curScale = s;
        }

        // ---- 平順模式：看影片時（畫面一直在動、幾秒沒操作）先存一小段畫面，依被控端擷取的時間平均地播。
        //      換場景那張大畫面晚到時會被緩衝吸收，聲音也能跟畫面完全對齊。一動滑鼠或鍵盤就立刻回到即時 ----
        internal class VFrame { public int W, H; public byte[] Data; public long CapAt, Arrive; public bool Acked; }
        readonly Queue<VFrame> vq = new Queue<VFrame>();
        readonly AutoResetEvent vqEvent = new AutoResetEvent(false);
        volatile bool smoothOn, playerStop;
        bool smoothWanted = ClientSettings.Smooth;
        readonly ToolStripMenuItem smoothBtn = new ToolStripMenuItem();
        double offMin = double.NaN, jitHigh, smoothDelay = 150;   // 最快送到的時間差、最近慢了多少、要緩衝多久
        double smoothCur;              // 現在實際緩衝多久：開啟時從 0 慢慢加上去（播慢一點點），不要一下停住
        long firstVideoAt = -1;
        long lastInputAt = -100000, lastVideoAt;
        readonly Queue<long> motion = new Queue<long>();          // 最近 2 秒收到畫面的時間
        Thread player;

        void NoteInput()
        {
            lastInputAt = gapClock.ElapsedMilliseconds;
            if (smoothOn && !SyncForce()) SetSmooth(false, "有操作");
        }

        /// <summary>同步測試的後半段固定用平順模式（不管有沒有操作、畫面動不動），兩種模式才都量得到。</summary>
        bool SyncForce()
        {
            long u = syncUntil, now = gapClock.ElapsedMilliseconds;
            return u > 0 && now >= syncSmoothAt && now < u;
        }

        void SetSmooth(bool on, string why)
        {
            if (smoothOn == on) return;
            if (on) smoothCur = 0;
            smoothOn = on;
            Send(Msg.Build(Proto.Smooth, delegate (BinaryWriter w) { w.Write(on); }));
            vqEvent.Set();
            NetLog.Write("控制端：平順模式" + (on ? "開（緩衝約 " + (int)smoothDelay + " ms）" : "關") + "（" + why + "）");
            try { BeginInvoke((MethodInvoker)UpdateSmoothButton); } catch { }
        }

        void UpdateSmoothButton()
        {
            smoothBtn.Checked = smoothWanted;
            smoothBtn.Text = !smoothWanted ? L.T("平順模式：關", "Smooth: OFF") : smoothOn ? L.T("平順模式：播放中", "Smooth: ON") : L.T("平順模式：自動", "Smooth: AUTO");
            smoothBtn.ToolTipText = L.T("看影片時（畫面一直在動、幾秒沒操作）先緩衝約 0.1～0.3 秒再播：畫面比較平順、聲音跟畫面對齊。一動滑鼠或鍵盤就立刻回到即時。",
                "While watching video (picture keeps moving, no input for a few seconds) buffer about 0.1-0.3 s first: smoother picture, sound in sync. Any mouse or key input goes back to real time at once.");
        }

        /// <summary>收到一張畫面（接收執行緒）：放進佇列，必要時切換平順模式。</summary>
        void QueueVideo(VFrame f)
        {
            long now = gapClock.ElapsedMilliseconds;
            f.Arrive = now;
            lastVideoAt = now;
            if (f.CapAt != long.MinValue)
            {
                double transit = now - f.CapAt;   // 含兩台時鐘的固定差
                if (firstVideoAt < 0) firstVideoAt = now;
                offMin = double.IsNaN(offMin) || transit < offMin ? transit : offMin + 0.02;
                // 剛連線那 3 秒（畫面一次湧進來）不算；最近慢了多少每秒約忘掉 20 ms
                if (now - firstVideoAt > 3000) jitHigh = Math.Max(transit - offMin, jitHigh - 0.7);
                // 有聲音時畫面至少要緩衝到聲音出得來的時間（聲音本身就要 100 多毫秒才出得了喇叭），兩個才對得上
                double floor = soundWanted ? Math.Min(250, Math.Max(100, soundDeviceMs + 60)) : 100;
                double want = Math.Max(floor, Math.Min(300, jitHigh + 40));
                smoothDelay = want > smoothDelay ? smoothDelay + (want - smoothDelay) * 0.2 : smoothDelay - 0.5;
                motion.Enqueue(now);
                while (motion.Count > 0 && now - motion.Peek() > 2000) motion.Dequeue();
                // 2 秒內收到 40 張以上（約每秒 20 張，影片）、而且 2 秒沒操作：開平順模式
                if (smoothWanted && !smoothOn && motion.Count >= 40 && now - lastInputAt > 2000) SetSmooth(true, "畫面一直在動");
                else if (!smoothOn && SyncForce())
                {
                    // 測試時畫面每秒只有幾張：緩衝直接補滿，聲音也馬上照新的延遲對齊，不要慢慢調
                    SetSmooth(true, "同步測試");
                    smoothCur = smoothDelay;
                    if (!double.IsNaN(videoLat)) videoLat += smoothDelay;
                }
            }
            if (smoothOn) { f.Acked = true; try { ch.Send(new byte[] { Proto.Ack }); } catch { } }
            lock (vq) vq.Enqueue(f);
            vqEvent.Set();
        }

        /// <summary>播放執行緒：平常收到就播；平順模式時等到「擷取時間 + 緩衝」才播。</summary>
        [System.Runtime.InteropServices.DllImport("winmm.dll")] static extern int timeBeginPeriod(int ms);
        [System.Runtime.InteropServices.DllImport("winmm.dll")] static extern int timeEndPeriod(int ms);

        void PlayerLoop()
        {
            timeBeginPeriod(1);   // 等到時間才播：計時要準到 1 ms，畫面間隔才平均
            try { PlayerLoopInner(); }
            finally { timeEndPeriod(1); }
        }

        void PlayerLoopInner()
        {
            while (!playerStop)
            {
                VFrame f = null;
                int waitMs = 100;
                long now = gapClock.ElapsedMilliseconds;
                lock (vq)
                {
                    if (vq.Count > 0)
                    {
                        VFrame head = vq.Peek();
                        if (!smoothOn || head.CapAt == long.MinValue || double.IsNaN(offMin) || vq.Count > 40) f = vq.Dequeue();
                        else
                        {
                            long due = head.CapAt + (long)(offMin + smoothCur);
                            if (due <= now)
                            {
                                f = vq.Dequeue();
                                // 每張多等 4 ms（約慢 10%，看不太出來），1～2 秒後緩衝就補足；要縮小時每張少 2 ms
                                smoothCur = smoothCur < smoothDelay ? Math.Min(smoothDelay, smoothCur + 4) : Math.Max(smoothDelay, smoothCur - 2);
                            }
                            else waitMs = (int)Math.Min(100, due - now);
                        }
                    }
                }
                if (f == null)
                {
                    // 影片停了（1.5 秒沒新畫面）：回到即時，下次操作不用等緩衝
                    if (smoothOn && now - lastVideoAt > 1500 && !SyncForce()) SetSmooth(false, "畫面停了");
                    vqEvent.WaitOne(waitMs);
                    continue;
                }
                try { ShowVideo(f); } catch (Exception ex) { NetLog.Write("控制端：顯示畫面失敗: " + ex.Message); }
            }
        }

        /// <summary>解碼並顯示一張 H.264 畫面（在播放執行緒）。</summary>
        void ShowVideo(VFrame f)
        {
            int w = f.W, h = f.H;
            byte[] data = f.Data;
            long capAt = f.CapAt;
            System.Diagnostics.Stopwatch dt = System.Diagnostics.Stopwatch.StartNew();
            Rectangle changed = Rectangle.Empty;
            bool got = false, syncSeen = false;
            int syncPix = 0;
            if (decoder != null)
            {
                lock (fbLock)
                {
                    if (fb != null && fb.Width == w && fb.Height == h)
                    {
                        BitmapData bd = fb.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                        try
                        {
                            got = decoder.Decode(data, w, h, bd.Scan0, bd.Stride);
                            if (got && syncUntil > 0 && syncX < w && syncY < h) { syncPix = Marshal.ReadInt32(bd.Scan0, syncY * bd.Stride + syncX * 4); syncSeen = true; }
                        }
                        catch (Exception ex) { NetLog.Write("H.264 解碼失敗: " + ex.Message); }
                        finally { fb.UnlockBits(bd); }
                        if (got)
                        {
                            MarkFb(new Rectangle(0, 0, w, h));
                            Rectangle d = DestRect();
                            if (disp != null && disp.Width == d.Width && disp.Height == d.Height)
                            {
                                using (Graphics dg = Graphics.FromImage(disp)) changed = ScaleInto(dg, new Rectangle(0, 0, w, h));
                                changed.Offset(d.Location);
                            }
                            else changed = new Rectangle(0, 0, int.MaxValue / 2, int.MaxValue / 2);
                        }
                    }
                }
            }
            if (got)
            {
                badVideo = 0;
                Interlocked.Increment(ref frames);
                Interlocked.Increment(ref netFrames);
                Interlocked.Add(ref netDecodeMs, dt.ElapsedMilliseconds);
                NoteFrame();
                if (capAt != long.MinValue)
                {
                    double lat = gapClock.ElapsedMilliseconds - capAt + 10;   // +10：畫到螢幕上
                    videoLat = double.IsNaN(videoLat) || Math.Abs(lat - videoLat) > 1000 ? lat : videoLat * 0.9 + lat * 0.1;
                    if (syncSeen && gapClock.ElapsedMilliseconds < syncUntil)
                    {
                        bool lit = SyncProbe.Lit(syncPix);
                        if (lit && !syncLit) lock (syncLock) syncFlashes.Add(new long[] { capAt, gapClock.ElapsedMilliseconds + 10, !smoothOn ? 0 : smoothCur >= smoothDelay - 10 ? 1 : 2 });
                        syncLit = lit;
                    }
                }
                RequestRepaint(changed);
            }
            else if (++badVideo >= 20 && Environment.TickCount - lastVideoReset > 3000)
            {
                // 連續 20 張解不出畫面（解碼器卡住或少了關鍵畫格）：畫面會一直停著。重建解碼器，請被控端送一張完整的
                NetLog.Write("控制端：連續 " + badVideo + " 張解不出畫面（" + w + "x" + h + "，畫面 " + (fb == null ? "無" : fb.Width + "x" + fb.Height) + "），重建解碼器");
                badVideo = 0; lastVideoReset = Environment.TickCount;
                try { if (decoder != null) decoder.Dispose(); } catch { }
                decoder = null;
                try { decoder = new H264Decoder(); } catch (Exception ex) { NetLog.Write("控制端：H.264 解碼器無法重建: " + ex.Message); }
                if (fb != null && (fb.Width != w || fb.Height != h))
                    lock (fbLock) { Bitmap old = fb; fb = new Bitmap(w, h, PixelFormat.Format32bppPArgb); old.Dispose(); if (disp != null) { disp.Dispose(); disp = null; } remoteW = w; remoteH = h; }
                SendVideoMode();
            }
            if (!f.Acked) { try { ch.Send(new byte[] { Proto.Ack }); } catch { } }
        }

        void ReceiveLoop()
        {
            try { ReceiveLoopInner(); }
            finally
            {
                playerStop = true; vqEvent.Set();
                if (player != null) player.Join(2000);
                if (decoder != null) { try { decoder.Dispose(); } catch { } decoder = null; }
            }
        }

        void ReceiveLoopInner()
        {
            // H.264 解碼器在這條執行緒建立與使用
            try { decoder = new H264Decoder(); canVideo = true; }
            catch (Exception ex) { canVideo = false; videoInfo = ex.Message; }
            try { BeginInvoke((MethodInvoker)UpdateVideoButton); } catch { }
            player = new Thread(PlayerLoop);
            player.IsBackground = true;
            player.Start();
            SendVideoMode();
            try
            {
                while (!closing)
                {
                    byte[] m = ch.Receive();
                    BinaryReader r = Msg.Reader(m);
                    switch (m[0])
                    {
                        case Proto.Bye:
                            bye = r.ReadByte();
                            break;
                        case Proto.HostInfo:
                            hostV2 = true;
                            r.ReadString();
                            {
                                string macs = r.ReadString();       // 記住網卡位址，之後可以遠端喚醒
                                if (macs.Length > 0) WakeStore.Save(addr, macs, null);
                                byte flags = r.BaseStream.Position < r.BaseStream.Length ? r.ReadByte() : (byte)0;
                                BeginInvoke((MethodInvoker)delegate { powerMenu.Enabled = true; sasBtn.Enabled = (flags & 1) != 0; });
                            }
                            break;
                        case Proto.ClipSync:
                            { ClipSync cs = clipSync; if (cs != null) cs.ApplyMessage(m); break; }
                        case Proto.ScreenInfo:
                            {
                                int w = r.ReadInt32(), h = r.ReadInt32();
                                if (fb != null) NetLog.Write("控制端：遠端畫面大小改變 " + fb.Width + "x" + fb.Height + " → " + w + "x" + h);
                                lock (fbLock)
                                {
                                    Bitmap old = fb;
                                    fb = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                                    if (old != null)
                                    {
                                        // 連線中換解析度（網路慢時被控端改送一半）：先放大/縮小舊畫面，不要閃黑
                                        using (Graphics g = Graphics.FromImage(fb))
                                        {
                                            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                                            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                                            g.DrawImage(old, new Rectangle(0, 0, w, h));
                                        }
                                        old.Dispose();
                                    }
                                    if (disp != null) { disp.Dispose(); disp = null; }
                                    remoteW = w; remoteH = h;
                                }
                                BeginInvoke((MethodInvoker)ApplyCursor);
                                break;
                            }
                        case Proto.Frame:
                            {
                                int count = r.ReadInt32();
                                if (count > 0)
                                {
                                    System.Diagnostics.Stopwatch dt = System.Diagnostics.Stopwatch.StartNew();
                                    Rectangle[] rs = new Rectangle[count];
                                    byte[][] data = new byte[count][];
                                    for (int i = 0; i < count; i++)
                                    {
                                        rs[i] = new Rectangle(r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
                                        data[i] = r.ReadBytes(r.ReadInt32());
                                    }
                                    // 多核心同時解壓縮
                                    Bitmap[] imgs = new Bitmap[count];
                                    Parallel.For(0, count, delegate (int i)
                                    {
                                        using (MemoryStream ms = new MemoryStream(data[i]))
                                        using (Image im = Image.FromStream(ms))
                                        {
                                            Bitmap b = new Bitmap(im.Width, im.Height, PixelFormat.Format32bppPArgb);
                                            using (Graphics g = Graphics.FromImage(b))
                                            {
                                                g.CompositingMode = CompositingMode.SourceCopy;
                                                g.DrawImage(im, 0, 0, im.Width, im.Height);
                                            }
                                            imgs[i] = b;
                                        }
                                    });
                                    Rectangle changed = Rectangle.Empty;
                                    lock (fbLock)
                                    {
                                        if (fb != null)
                                        {
                                            using (Graphics g = Graphics.FromImage(fb))
                                            {
                                                g.CompositingMode = CompositingMode.SourceCopy;
                                                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                                                for (int i = 0; i < count; i++)
                                                    g.DrawImage(imgs[i], rs[i].X, rs[i].Y, rs[i].Width, rs[i].Height);
                                            }
                                            for (int i = 0; i < count; i++) MarkFb(rs[i]);
                                            // 只重新縮放有變動的區域
                                            Rectangle d = DestRect();
                                            if (disp != null && disp.Width == d.Width && disp.Height == d.Height)
                                            {
                                                using (Graphics dg = Graphics.FromImage(disp))
                                                    for (int i = 0; i < count; i++)
                                                    {
                                                        Rectangle u = ScaleInto(dg, rs[i]);
                                                        u.Offset(d.Location);
                                                        changed = changed.IsEmpty ? u : Rectangle.Union(changed, u);
                                                    }
                                            }
                                            else changed = new Rectangle(0, 0, int.MaxValue / 2, int.MaxValue / 2);
                                        }
                                    }
                                    foreach (Bitmap b in imgs) if (b != null) b.Dispose();
                                    Interlocked.Increment(ref frames);
                                    Interlocked.Increment(ref netFrames);
                                    Interlocked.Add(ref netDecodeMs, dt.ElapsedMilliseconds);
                                    NoteFrame();
                                    RequestRepaint(changed);
                                }
                                ch.Send(new byte[] { Proto.Ack });
                                break;
                            }
                        case Proto.Video:
                            {
                                VFrame vf = new VFrame();
                                vf.W = r.ReadInt32(); vf.H = r.ReadInt32();
                                vf.Data = r.ReadBytes(r.ReadInt32());
                                vf.CapAt = HasTime(r) ? r.ReadInt64() : long.MinValue;
                                QueueVideo(vf);
                                break;
                            }
                        case Proto.Sound:
                            {
                                int rate = r.ReadInt32();
                                byte[] pcm = r.ReadBytes(r.ReadInt32());
                                if (soundWanted)
                                {
                                    double vl = videoLat;
                                    if (HasTime(r) && !double.IsNaN(vl))
                                    {
                                        long sndTs = r.ReadInt64();
                                        long arrive = gapClock.ElapsedMilliseconds - sndTs;
                                        long nowMs = gapClock.ElapsedMilliseconds;
                                        if (firstSoundAt < 0) firstSoundAt = nowMs;
                                        // 剛開始那 2 秒（積著一堆畫面和聲音一起送過來）不算；最慢的那幾段慢慢忘掉（每秒約 25 ms）
                                        if (double.IsNaN(arriveHigh)) arriveHigh = arrive;
                                        else if (nowMs - firstSoundAt > 2000) arriveHigh = arrive > arriveHigh ? arrive : arriveHigh - 0.5;
                                        // 寧可偶爾斷一下，也不要聲音比畫面慢超過 0.15 秒
                                        double want = Math.Min(vl + 150, Math.Max(vl, arriveHigh + 30 + soundDeviceMs));
                                        // 要加大時快（避免聲音斷掉），要縮小時慢（避免一直調整）
                                        soundTotal = double.IsNaN(soundTotal) || Math.Abs(want - soundTotal) > 1000 ? want : soundTotal + (want - soundTotal) * (want > soundTotal ? 0.2 : 0.01);
                                        // 這一段的開頭會在「現在 + 排在它前面的量 - 一段 + soundDeviceMs」從喇叭出來
                                        // （soundDeviceMs 是用這個算法量出來的）。播放器維持的是「前面的量 + 這一段」，
                                        // 所以目標要多加兩段。以前沒加，聲音一直比畫面早兩段（約 40 ms）
                                        int chunkMs = (int)(pcm.Length * 1000L / (rate * 4));
                                        soundPlayer.Write(rate, pcm, (int)(soundTotal - arrive - soundDeviceMs) + 2 * chunkMs + soundOffset);
                                        if (syncUntil > 0 && nowMs < syncUntil)
                                        {
                                            int on = SyncProbe.BeepOnset(pcm, rate);
                                            if (on >= 0)
                                            {
                                                // 這聲嗶從這台喇叭出來的時間：現在＋排在它前面還沒播的聲音＋喇叭的延遲
                                                long onMs = on * 1000L / rate, pcmMs = pcm.Length * 1000L / (rate * 4);
                                                if (sndTs - syncLastBeep > 400)
                                                    lock (syncLock) syncBeeps.Add(new long[] { sndTs + onMs, gapClock.ElapsedMilliseconds + soundPlayer.QueuedMs - pcmMs + onMs + soundDeviceMs });
                                                syncLastBeep = sndTs;
                                            }
                                        }
                                        Interlocked.Add(ref syncSum, (long)(arrive + soundPlayer.QueuedMs - chunkMs + soundDeviceMs - vl));
                                        Interlocked.Increment(ref syncN);
                                    }
                                    else soundPlayer.Write(rate, pcm);
                                    if (soundPlayer.Error != null && !soundErrLogged) { soundErrLogged = true; NetLog.Write("控制端：無法播放遠端聲音（" + soundPlayer.Error + "）"); }
                                }
                                break;
                            }
                        case Proto.SyncTest:
                            {
                                int sx = r.ReadInt32(), sy = r.ReadInt32();
                                lock (syncLock) { syncFlashes.Clear(); syncBeeps.Clear(); }
                                syncX = Math.Max(0, sx); syncY = Math.Max(0, sy); syncLit = false;
                                syncSmoothAt = gapClock.ElapsedMilliseconds + SyncProbe.Flashes * 500 - 1000;   // 前 5 次即時、之後平順
                                syncUntil = gapClock.ElapsedMilliseconds + SyncProbe.Flashes * 1000 + 2500;
                                // 同時錄這台真正播出來的聲音：嗶聲實際什麼時候從喇叭出來
                                lock (syncLock) syncHeard.Clear();
                                try
                                {
                                    if (syncLoop != null) syncLoop.Stop();
                                    LoopbackCapture sl = null;
                                    sl = new LoopbackCapture(delegate (int lr, byte[] lp)
                                    {
                                        long ts = gapClock.ElapsedMilliseconds - lp.Length * 1000L / (lr * 4) + sl.OutputLatencyMs;
                                        int on = SyncProbe.BeepOnset(lp, lr);
                                        if (on < 0) return;
                                        if (ts - syncHeardLast > 400) lock (syncLock) syncHeard.Add(ts + on * 1000L / lr);
                                        syncHeardLast = ts;
                                    }, delegate (string loopMsg) { });
                                    syncLoop = sl;
                                    sl.Start();
                                }
                                catch (Exception ex) { NetLog.Write("控制端：同步測試無法錄這台的聲音（" + ex.Message + "）"); }
                                break;
                            }
                        case Proto.VideoStatus:
                            {
                                bool on = r.ReadBoolean();
                                string text = r.ReadString();
                                videoOn = on;
                                if (on || text.Length > 0) videoInfo = text;
                                try { BeginInvoke((MethodInvoker)UpdateVideoButton); } catch { }
                                break;
                            }
                        case Proto.CursorShape:
                            {
                                int hx = r.ReadInt32(), hy = r.ReadInt32();
                                r.ReadInt32(); r.ReadInt32();
                                byte[] png = r.ReadBytes(r.ReadInt32());
                                Bitmap cb;
                                using (MemoryStream ms = new MemoryStream(png))
                                using (Image im = Image.FromStream(ms))
                                    cb = new Bitmap(im);
                                BeginInvoke((MethodInvoker)delegate
                                {
                                    if (curBmp != null) curBmp.Dispose();
                                    curBmp = cb; curHot = new Point(hx, hy);
                                    ApplyCursor();
                                });
                                break;
                            }
                        case Proto.CursorPos:
                            {
                                r.ReadInt32(); r.ReadInt32();
                                bool vis = r.ReadBoolean();
                                if (vis != cursorVisible)
                                    BeginInvoke((MethodInvoker)delegate { cursorVisible = vis; ApplyCursor(); });
                                break;
                            }
                        case FileMsg.Begin:
                        case FileMsg.Data:
                        case FileMsg.End:
                        case FileMsg.Done:
                        case FileMsg.Cancel:
                        case FileMsg.Ack:
                        case FileMsg.Saved:
                        case FileMsg.Fail:
                        case FileMsg.DownloadStart:
                            HandleFileMessage(m);
                            break;
                        case Proto.MicStatus:
                            {
                                bool ok = r.ReadBoolean();
                                string msg = r.ReadString();
                                if (!ok)
                                    BeginInvoke((MethodInvoker)delegate
                                    {
                                        StopMic(true);
                                        MessageBox.Show(this, msg, L.T("遠端麥克風", "Remote microphone"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                                    });
                                else if (msg.Length > 0)   // 能用，但有提醒（例如無法自動切換預設麥克風）
                                    BeginInvoke((MethodInvoker)delegate
                                    {
                                        MessageBox.Show(this, msg, L.T("遠端麥克風", "Remote microphone"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                                    });
                                break;
                            }
                        case Proto.PrivacyStatus:
                            {
                                bool on = r.ReadBoolean();
                                string msg = r.ReadString();
                                BeginInvoke((MethodInvoker)delegate
                                {
                                    privacy = on;
                                    UpdatePrivacyButton();
                                    if (msg.Length > 0) MessageBox.Show(this, msg, L.T("隱私模式", "Privacy mode"));
                                });
                                break;
                            }
                        case Proto.ClipText:
                            {
                                string text = r.ReadString();
                                BeginInvoke((MethodInvoker)delegate
                                {
                                    if (text.Length > 0) { Clipboard.SetText(text); MessageBox.Show(this, L.T("已拿回遠端複製的文字（", "Got the text copied on the remote PC (") + text.Length + L.T(" 個字），現在可以在這台電腦按 Ctrl+V 貼上。", " characters). Press Ctrl+V on this PC to paste it."), L.T("複製貼上", "Copy & paste")); }
                                    else MessageBox.Show(this, L.T("遠端目前沒有複製任何文字。請先在遠端選取文字按 Ctrl+C。", "Nothing is copied on the remote PC. Select text there and press Ctrl+C first."), L.T("複製貼上", "Copy & paste"));
                                });
                                break;
                            }
                    }
                }
            }
            catch (Exception ex)
            {
                if (closing) return;
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        if (closing) return;
                        NetLog.Write("控制端：連線中斷 " + ex.Message);
                        WasFullscreen = fullscreen;
                        // 舊版被控端不會說明斷線原因，就不自動重連
                        Lost = hostV2 && bye == 0;
                        if (!Lost) MessageBox.Show(this, bye == 1 ? L.T("另一台控制端連上了這台電腦，這裡的連線已結束。", "Another controller connected to this PC, so this session ended.")
                            : bye == 2 ? L.T("有人在遠端電腦按了「斷開目前連線」。", "Someone chose Disconnect on the remote PC.")
                            : L.T("連線中斷: ", "Connection lost: ") + ex.Message, "Remote Control");
                        Close();
                    });
                }
                catch { }
            }
        }

        /// <summary>要求重畫 area（視窗座標）；只重畫有變動的部分。</summary>
        void RequestRepaint(Rectangle area)
        {
            lock (fbLock)
            {
                if (area.Width >= int.MaxValue / 4) dirtyAll = true;
                else if (!area.IsEmpty) dirty = dirty.IsEmpty ? area : Rectangle.Union(dirty, area);
            }
            if (Interlocked.Exchange(ref invalidatePending, 1) == 1) return;
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    Interlocked.Exchange(ref invalidatePending, 0);
                    Rectangle a; bool all;
                    lock (fbLock) { a = dirty; all = dirtyAll; dirty = Rectangle.Empty; dirtyAll = false; }
                    if (all) view.Invalidate();
                    else if (!a.IsEmpty) view.Invalidate(Rectangle.Inflate(a, 1, 1));
                });
            }
            catch { }
        }
    }
}
