using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace RemoteControl
{
    /// <summary>Linux（SSH）主視窗：分頁式，每個分頁左邊檔案欄、右邊終端機；下方 VPN 狀態列。</summary>
    class SshForm : Form
    {
        readonly TabControl tabs = new TabControl();
        readonly ToolStripStatusLabel vpnLabel = new ToolStripStatusLabel();
        readonly ToolStripButton vpnOpen = new ToolStripButton(), vpnOff = new ToolStripButton();
        readonly System.Windows.Forms.Timer vpnTimer = new System.Windows.Forms.Timer();
        bool vpnBusy;

        public SshForm()
        {
            Text = L.T("Linux 連線（SSH）", "Linux (SSH)");
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            Font = new Font("Microsoft JhengHei UI", 9f);
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(1280, 780);
            KeyPreview = true;

            ToolStrip bar = new ToolStrip(); bar.GripStyle = ToolStripGripStyle.Hidden;
            ToolStripButton add = new ToolStripButton(L.T("＋ 新連線", "+ New session"));
            add.Click += delegate { NewSession(); };
            ToolStripButton close = new ToolStripButton(L.T("關閉分頁", "Close tab"));
            close.Click += delegate { CloseTab(tabs.SelectedTab); };
            ToolStripButton reconnect = new ToolStripButton(L.T("重新連線", "Reconnect"));
            reconnect.Click += delegate { SshSession s = Current; if (s != null) s.Reconnect(); };
            ToolStripButton cheat = new ToolStripButton(L.T("指令速查（Ctrl+Shift+H）", "Commands (Ctrl+Shift+H)"));
            cheat.Click += delegate { ShowCheats(); };
            bar.Items.AddRange(new ToolStripItem[] { add, new ToolStripSeparator(), reconnect, close, new ToolStripSeparator(), cheat });

            tabs.Dock = DockStyle.Fill;
            tabs.SelectedIndexChanged += delegate { SshSession s = Current; if (s != null) s.FocusTerminal(); };
            tabs.MouseUp += delegate (object o, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Middle) return;
                for (int i = 0; i < tabs.TabCount; i++) if (tabs.GetTabRect(i).Contains(e.Location)) { CloseTab(tabs.TabPages[i]); break; }
            };

            StatusStrip ss = new StatusStrip();
            vpnLabel.Spring = false;
            vpnOpen.Text = L.T("開啟 FortiClient", "Open FortiClient");
            vpnOpen.Click += delegate { FortiVpn.Open(); };
            vpnOff.Text = L.T("中斷 VPN", "Disconnect VPN");
            vpnOff.ForeColor = Color.Firebrick;
            vpnOff.Click += delegate { DisconnectVpn(); };
            ss.Items.AddRange(new ToolStripItem[] { vpnLabel, vpnOpen, vpnOff });

            Controls.Add(tabs);
            Controls.Add(bar);
            Controls.Add(ss);

            vpnTimer.Interval = 1500;
            vpnTimer.Tick += delegate { UpdateVpn(); };
            vpnTimer.Start();
            UpdateVpn();
            Shown += delegate { NewSession(); };
        }

        /// <summary>從連線視窗開啟 Linux（SSH）視窗；缺少 SSH 函式庫時給清楚的提示。</summary>
        public static void Run()
        {
            string dll = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "Renci.SshNet.dll");
            if (!File.Exists(dll))
            {
                MessageBox.Show(L.T("找不到 Renci.SshNet.dll，請把它和 RCClient.exe 放在同一個資料夾。", "Renci.SshNet.dll is missing; put it in the same folder as RCClient.exe."),
                    "Linux (SSH)", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            RunCore();
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void RunCore() { using (SshForm f = new SshForm()) f.ShowDialog(); }

        CheatForm cheats;
        void ShowCheats()
        {
            if (cheats == null || cheats.IsDisposed)
            {
                cheats = new CheatForm(delegate (string t) { SshSession s = Current; if (s != null) { s.SendText(t); s.FocusTerminal(); } });
                cheats.Owner = this;
            }
            cheats.ShowSearch();
        }

        SshSession Current { get { return tabs.SelectedTab == null ? null : tabs.SelectedTab.Tag as SshSession; } }

        void UpdateVpn()
        {
            bool inst = FortiVpn.Installed;
            vpnLabel.Visible = vpnOpen.Visible = vpnOff.Visible = inst;
            if (!inst || vpnBusy) return;
            bool on = FortiVpn.Connected;
            vpnLabel.Text = on ? L.T("● VPN 已連線", "● VPN connected") : L.T("○ VPN 未連線", "○ VPN not connected");
            vpnLabel.ForeColor = on ? Color.ForestGreen : Color.DimGray;
            vpnOff.Enabled = on;
        }

        void DisconnectVpn()
        {
            if (!FortiVpn.Connected) return;
            bool open = false;
            foreach (TabPage p in tabs.TabPages) { SshSession s = p.Tag as SshSession; if (s != null && s.IsConnected) open = true; }
            if (open && MessageBox.Show(this, L.T("中斷 VPN 之後，目前透過 VPN 的 Linux 連線也會斷開。確定要中斷嗎？", "Disconnecting the VPN will also drop Linux sessions that go through it. Disconnect now?"),
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            vpnBusy = true; vpnOff.Enabled = false;
            vpnLabel.Text = L.T("VPN 中斷中…", "Disconnecting VPN..."); vpnLabel.ForeColor = Color.DimGray;
            Thread t = new Thread(delegate ()
            {
                string err = FortiVpn.Disconnect();
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        vpnBusy = false; UpdateVpn();
                        if (err != null) MessageBox.Show(this, err, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    });
                }
                catch { }
            });
            t.IsBackground = true; t.SetApartmentState(ApartmentState.STA); t.Start();
        }

        void NewSession()
        {
            SshSite site; string pw;
            using (SshConnectForm f = new SshConnectForm())
            {
                if (f.ShowDialog(this) != DialogResult.OK) { if (tabs.TabCount == 0) Close(); return; }
                site = f.ChosenSite; pw = f.PasswordText;
            }
            TabPage page = new TabPage(site.User + "@" + site.Host);
            SshSession s = new SshSession(site, pw);
            s.Dock = DockStyle.Fill;
            s.TitleChanged += delegate (string t) { page.Text = t; };
            page.Tag = s;
            page.Controls.Add(s);
            tabs.TabPages.Add(page);
            tabs.SelectedTab = page;
            s.Start();
            s.FocusTerminal();
        }

        void CloseTab(TabPage p)
        {
            if (p == null) return;
            SshSession s = p.Tag as SshSession;
            if (s != null && s.IsConnected && MessageBox.Show(this, L.T("要中斷「", "Close \"") + p.Text + L.T("」的連線並關閉分頁嗎？", "\" and disconnect?"), Text,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            tabs.TabPages.Remove(p);
            if (s != null) s.Dispose();
            p.Dispose();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.Shift | Keys.T)) { NewSession(); return true; }
            if (keyData == (Keys.Control | Keys.Shift | Keys.H)) { ShowCheats(); return true; }
            if (keyData == (Keys.Control | Keys.Tab) && tabs.TabCount > 1) { tabs.SelectedIndex = (tabs.SelectedIndex + 1) % tabs.TabCount; return true; }
            if (keyData == (Keys.Control | Keys.Shift | Keys.Tab) && tabs.TabCount > 1) { tabs.SelectedIndex = (tabs.SelectedIndex + tabs.TabCount - 1) % tabs.TabCount; return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            int open = 0;
            foreach (TabPage p in tabs.TabPages) { SshSession s = p.Tag as SshSession; if (s != null && s.IsConnected) open++; }
            if (open > 0 && MessageBox.Show(this, L.T("還有 ", "There are ") + open + L.T(" 個連線，要全部中斷並關閉嗎？", " open sessions. Disconnect all and close?"), Text,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) { e.Cancel = true; return; }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            vpnTimer.Stop();
            foreach (TabPage p in tabs.TabPages) { SshSession s = p.Tag as SshSession; if (s != null) s.Dispose(); }
            base.OnFormClosed(e);
        }
    }

    // ==========================================================================
    // 連線對話框
    // ==========================================================================

    class SshConnectForm : Form
    {
        protected override void OnLoad(EventArgs e) { Dpi.FitForm(this, new SizeF(9F, 20F)); base.OnLoad(e); }

        readonly ListBox list = new ListBox();
        readonly TextBox name = new TextBox(), host = new TextBox(), port = new TextBox(), user = new TextBox(), pw = new TextBox();
        readonly CheckBox remember = new CheckBox(), needVpn = new CheckBox();
        readonly Label status = new Label();
        readonly List<SshSite> sites;
        bool syncing;
        public SshSite ChosenSite;
        public string PasswordText;

        public SshConnectForm()
        {
            Text = L.T("連線到 Linux（SSH）", "Connect to Linux (SSH)");
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            Font = new Font("Microsoft YaHei UI", 9f);
            ClientSize = new Size(560, 345);

            Label ll = new Label(); ll.Text = L.T("已儲存的連線：", "Saved sessions:"); ll.SetBounds(12, 12, 200, 20); Controls.Add(ll);
            list.SetBounds(12, 34, 200, 230); list.IntegralHeight = false; Controls.Add(list);
            Button addB = new Button(); addB.Text = L.T("新增", "New"); addB.SetBounds(12, 270, 97, 28); Controls.Add(addB);
            Button delB = new Button(); delB.Text = L.T("刪除", "Delete"); delB.SetBounds(115, 270, 97, 28); Controls.Add(delB);

            int x = 230, lx = 230, bx = 330, w = 215;
            Row(L.T("名稱：", "Name:"), name, 34, lx, bx, w);
            Row(L.T("主機位址：", "Host:"), host, 68, lx, bx, w);
            Row(L.T("埠：", "Port:"), port, 102, lx, bx, 70);
            Row(L.T("帳號：", "Username:"), user, 136, lx, bx, w);
            Row(L.T("密碼：", "Password:"), pw, 170, lx, bx, w);
            pw.UseSystemPasswordChar = true;
            remember.Text = L.T("記住密碼（加密存在這台電腦）", "Remember password (encrypted on this PC)");
            remember.SetBounds(bx, 202, 225, 22); remember.AutoSize = true; Controls.Add(remember);
            needVpn.Text = L.T("需要學校 VPN（連線前自動確認 FortiClient 已連線）", "Needs school VPN (make sure FortiClient is connected first)");
            needVpn.SetBounds(bx, 226, 225, 22); needVpn.AutoSize = true; needVpn.Visible = FortiVpn.Installed; Controls.Add(needVpn);
            needVpn.CheckedChanged += delegate { if (!syncing && list.SelectedIndex >= 0) sites[list.SelectedIndex].NeedVpn = needVpn.Checked; };
            status.SetBounds(x, 252, 315, 30); status.ForeColor = Color.Firebrick; Controls.Add(status);

            Button go = new Button(); go.Text = L.T("連線", "Connect"); go.SetBounds(360, 300, 90, 32); Controls.Add(go);
            Button cancel = new Button(); cancel.Text = L.T("取消", "Cancel"); cancel.SetBounds(458, 300, 90, 32); cancel.DialogResult = DialogResult.Cancel; Controls.Add(cancel);
            AcceptButton = go; CancelButton = cancel;

            sites = SshStore.Load();
            if (sites.Count == 0) { SshSite s = new SshSite(); sites.Add(s); }
            foreach (SshSite s in sites) list.Items.Add(s);
            list.SelectedIndexChanged += delegate { ShowSel(); };
            foreach (TextBox tb in new TextBox[] { name, host, port, user }) tb.TextChanged += delegate { EditSel(); };
            addB.Click += delegate
            {
                SshSite s = new SshSite(); sites.Add(s); list.Items.Add(s); list.SelectedIndex = list.Items.Count - 1; host.Focus();
            };
            delB.Click += delegate
            {
                int i = list.SelectedIndex; if (i < 0) return;
                if (MessageBox.Show(this, L.T("要從清單刪除「", "Remove \"") + sites[i].Label + L.T("」嗎？", "\" from the list?"), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                sites.RemoveAt(i); list.Items.RemoveAt(i);
                if (sites.Count == 0) { SshSite s = new SshSite(); sites.Add(s); list.Items.Add(s); }
                list.SelectedIndex = Math.Min(i, sites.Count - 1);
                SshStore.Save(Saved());
            };
            list.DoubleClick += delegate { Go(); };
            go.Click += delegate { Go(); };
            list.SelectedIndex = 0;
            Shown += delegate { if (host.Text.Length == 0) host.Focus(); else if (pw.Text.Length == 0) pw.Focus(); else list.Focus(); };
        }

        void Row(string label, TextBox box, int y, int lx, int bx, int w)
        {
            Label l = new Label(); l.Text = label; l.SetBounds(lx, y + 3, bx - lx - 4, 20); Controls.Add(l);
            box.SetBounds(bx, y, w, 24); Controls.Add(box);
        }

        List<SshSite> Saved() { List<SshSite> r = new List<SshSite>(); foreach (SshSite s in sites) if (s.Host.Trim().Length > 0) r.Add(s); return r; }

        void ShowSel()
        {
            // 更新清單顯示文字（EditSel）時也會觸發選取變更：這時不能重新載入欄位，否則會把剛輸入的密碼清掉
            int i = list.SelectedIndex; if (i < 0 || syncing) return;
            syncing = true;
            SshSite s = sites[i];
            name.Text = s.Name; host.Text = s.Host; port.Text = s.Port.ToString(); user.Text = s.User;
            pw.Text = s.Password; remember.Checked = s.EncPassword.Length > 0; needVpn.Checked = s.NeedVpn;
            syncing = false;
        }

        void EditSel()
        {
            if (syncing) return;
            int i = list.SelectedIndex; if (i < 0) return;
            SshSite s = sites[i];
            s.Name = name.Text.Trim(); s.Host = host.Text.Trim(); s.User = user.Text.Trim();
            int p; s.Port = int.TryParse(port.Text.Trim(), out p) && p > 0 && p < 65536 ? p : 22;
            syncing = true; list.Items[i] = s; syncing = false;
        }

        void Go()
        {
            EditSel();
            int i = list.SelectedIndex; if (i < 0) return;
            SshSite s = sites[i];
            if (s.Host.Length == 0) { status.Text = L.T("請輸入主機位址", "Please enter the host"); host.Focus(); return; }
            if (s.User.Length == 0) { status.Text = L.T("請輸入帳號", "Please enter the username"); user.Focus(); return; }
            s.Password = remember.Checked ? pw.Text : "";
            SshStore.Save(Saved());
            ChosenSite = s; PasswordText = pw.Text;
            DialogResult = DialogResult.OK;
            Close();
        }
    }

    // ==========================================================================
    // 一個連線分頁：左邊檔案欄（SFTP）、右邊終端機
    // ==========================================================================

    class SshSession : UserControl
    {
        public event Action<string> TitleChanged;

        readonly SshSite site;
        readonly string password;
        readonly TermControl term = new TermControl();
        readonly SftpPanel files;
        readonly SplitContainer split = new SplitContainer();
        readonly object sendLock = new object();
        SshClient client;
        ShellStream shell;
        object channel;          // ShellStream 內部的 IChannelSession（調整大小、偵測關閉用）
        volatile bool connected, disposed, connecting;
        int shellPid;
        string lastCwd = "";
        readonly System.Windows.Forms.Timer watch = new System.Windows.Forms.Timer();
        int watchTick;
        static readonly Encoding Utf8 = new UTF8Encoding(false);

        public bool IsConnected { get { return connected; } }

        public SshSession(SshSite site, string password)
        {
            this.site = site; this.password = password;
            split.Dock = DockStyle.Fill;
            split.FixedPanel = FixedPanel.Panel1;
            split.SplitterWidth = 5;
            files = new SftpPanel();
            files.Dock = DockStyle.Fill;
            files.CdInTerminal += delegate (string dir) { SendText("cd " + ShellQuote(dir) + "\r"); FocusTerminal(); };
            split.Panel1.Controls.Add(files);
            term.Dock = DockStyle.Fill;
            split.Panel2.Controls.Add(term);
            Controls.Add(split);
            Load += delegate { try { split.SplitterDistance = 340; } catch { } };

            term.Input += delegate (byte[] b)
            {
                if (!connected)
                {
                    // 斷線時按 Enter / R 重新連線
                    if (!connecting && b.Length == 1 && (b[0] == '\r' || b[0] == 'r' || b[0] == 'R')) BeginInvokeSafe(delegate { Reconnect(); });
                    return;
                }
                Send(b);
            };
            term.SizeChangedTo += delegate (int c, int r) { ResizePty(c, r); };
            term.TitleChanged += delegate (string t) { if (TitleChanged != null) TitleChanged(t.Length > 0 ? Short(t) : site.User + "@" + site.Host); };

            watch.Interval = 1000;
            watch.Tick += delegate { Watch(); };
        }

        static string Short(string s) { return s.Length > 40 ? s.Substring(0, 39) + "…" : s; }
        static string ShellQuote(string s) { return "'" + s.Replace("'", "'\\''") + "'"; }

        public void FocusTerminal() { term.Focus(); }

        void BeginInvokeSafe(MethodInvoker m)
        {
            if (disposed || !IsHandleCreated) return;
            try { BeginInvoke(m); } catch { }
        }

        void Say(string zhEn) { term.WriteLocal(zhEn); }

        public void Start()
        {
            connecting = true;
            Say("\x1b[90m" + L.T("連線到 ", "Connecting to ") + site.User + "@" + site.Host + ":" + site.Port + " …\x1b[0m\r\n");
            Thread t = new Thread(ConnectThread);
            t.IsBackground = true;
            t.Start();
        }

        public void Reconnect()
        {
            if (connecting) return;
            Teardown();
            term.WriteLocal("\r\n");
            Start();
        }

        // ===== 連線（背景執行緒）=====

        static bool Reachable(string host, int port, int ms)
        {
            try
            {
                using (TcpClient c = new TcpClient())
                {
                    IAsyncResult ar = c.BeginConnect(host, port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(ms)) return false;
                    c.EndConnect(ar);
                    return true;
                }
            }
            catch { return false; }
        }

        void ConnectThread()
        {
            try
            {
                // 0. 這台主機需要學校 VPN：沒連就先幫忙打開 FortiClient，等連上再登入
                //    （有些主機校外也連得到，但會拒絕校外登入；先送密碼只會被當成登入失敗）
                if (site.NeedVpn && FortiVpn.Installed && !FortiVpn.Connected) WaitForVpn();

                // 1. 連不到：多半是還沒連學校 VPN → 幫忙打開 FortiClient，等它連上
                if (!Reachable(site.Host, site.Port, 4000))
                {
                    if (FortiVpn.Installed && !FortiVpn.Connected)
                    {
                        Say("\x1b[33m" + L.T("連不到主機，VPN 還沒連線。已幫你打開 FortiClient，請按「連線」。連上後會自動繼續…", "Host unreachable and the VPN is not connected. FortiClient has been opened; please click Connect. This will continue automatically...") + "\x1b[0m\r\n");
                        FortiVpn.Open();
                        DateTime end = DateTime.UtcNow.AddMinutes(5);
                        while (!disposed && DateTime.UtcNow < end)
                        {
                            Thread.Sleep(1500);
                            if (FortiVpn.Connected && WaitReachable(30)) break;
                        }
                        if (disposed) return;
                        if (!Reachable(site.Host, site.Port, 4000)) throw new Exception(L.T("等太久了，還是連不到主機。確認 VPN 已連線後，按 Enter 重試。", "Still cannot reach the host. Make sure the VPN is connected, then press Enter to retry."));
                        Say("\x1b[32m" + L.T("VPN 已連線，繼續登入…", "VPN connected, signing in...") + "\x1b[0m\r\n");
                    }
                    else if (FortiVpn.Installed && WaitReachable(20)) { }   // VPN 已連線：多等一下路由
                    else if (FortiVpn.Installed)
                        throw new Exception(L.T("VPN 已連線，但還是連不到主機 ", "The VPN is connected but the host is unreachable: ") + site.Host + ":" + site.Port + L.T("。請確認位址、埠是否正確，或主機是否開機。", ". Check the address/port, or whether the host is up."));
                    else
                        throw new Exception(L.T("連不到主機 ", "Cannot reach ") + site.Host + ":" + site.Port + L.T("（若需要學校/公司 VPN，請先連上）。", " (connect your school/company VPN first if needed)."));
                }

                // 2. SSH 登入
                ConnectionInfo info = MakeInfo();
                SshClient c = new SshClient(info);
                c.HostKeyReceived += CheckHostKey;
                c.KeepAliveInterval = TimeSpan.FromSeconds(30);
                c.Connect();
                if (disposed) { c.Dispose(); return; }
                client = c;

                // 3. 開終端機
                int cols = Math.Max(20, term.Cols), rows = Math.Max(5, term.Rows);
                ShellStream s = c.CreateShellStream("xterm-256color", (uint)cols, (uint)rows, 0, 0, 65536);
                FieldInfo fi = typeof(ShellStream).GetField("_channel", BindingFlags.Instance | BindingFlags.NonPublic);
                channel = fi != null ? fi.GetValue(s) : null;
                s.DataReceived += delegate (object o, ShellDataEventArgs e) { term.Feed(e.Data, 0, e.Data.Length); };
                shell = s;
                connected = true;
                connecting = false;
                BeginInvokeSafe(delegate { watch.Start(); ResizePty(term.Cols, term.Rows); });

                // 4. 檔案欄（另開一條 SFTP 連線，用同樣的帳號）
                try
                {
                    SftpClient sftp = new SftpClient(MakeInfo());
                    sftp.HostKeyReceived += CheckHostKey;
                    sftp.KeepAliveInterval = TimeSpan.FromSeconds(30);
                    sftp.Connect();
                    if (disposed) { sftp.Dispose(); return; }
                    BeginInvokeSafe(delegate { files.Attach(sftp); });
                }
                catch (Exception ex) { BeginInvokeSafe(delegate { files.ShowError(L.T("檔案欄無法連線：", "File panel failed: ") + ex.Message); }); }

                FindShellPid();
            }
            catch (Exception ex)
            {
                connecting = false;
                if (disposed) return;
                string msg = ex.Message;
                if (ex is SshAuthenticationException)
                {
                    msg = L.T("登入被拒絕：帳號或密碼錯誤（", "Sign-in rejected: wrong username or password (") + ex.Message + ")";
                    if (FortiVpn.Installed && !FortiVpn.Connected)
                        msg += "\r\n" + L.T("目前 VPN 沒有連線，學校主機可能拒絕校外登入。請先在 FortiClient 連線，或在連線設定勾選「需要學校 VPN」。", "The VPN is not connected; the school host may reject sign-ins from outside. Connect FortiClient first, or tick \"Needs school VPN\" for this session.");
                }
                else if (ex is SocketException) msg = L.T("無法連線：", "Cannot connect: ") + ex.Message;
                Say("\r\n\x1b[31m" + msg + "\x1b[0m\r\n\x1b[90m" + L.T("按 Enter 重新連線", "Press Enter to reconnect") + "\x1b[0m\r\n");
                Teardown();
            }
        }

        void WaitForVpn()
        {
            Say("\x1b[33m" + L.T("這個連線需要學校 VPN，但 VPN 還沒連線。已幫你打開 FortiClient，請按「連線」。連上後會自動繼續…", "This session needs the school VPN, which is not connected. FortiClient has been opened; please click Connect. This will continue automatically...") + "\x1b[0m\r\n");
            FortiVpn.Open();
            DateTime end = DateTime.UtcNow.AddMinutes(5);
            while (!disposed && DateTime.UtcNow < end && !FortiVpn.Connected) Thread.Sleep(1000);
            if (disposed) throw new Exception("");
            if (!FortiVpn.Connected) throw new Exception(L.T("等太久了，VPN 還是沒有連線。在 FortiClient 連線後，按 Enter 重試。", "Waited too long and the VPN is still not connected. Connect FortiClient, then press Enter to retry."));
            // VPN 剛連上時路由還沒設定好，主機可能要等幾秒到十幾秒才連得到
            WaitReachable(30);
            Say("\x1b[32m" + L.T("VPN 已連線，繼續登入…", "VPN connected, signing in...") + "\x1b[0m\r\n");
        }

        /// <summary>最多等 seconds 秒，直到主機的 SSH 埠連得到。</summary>
        bool WaitReachable(int seconds)
        {
            DateTime end = DateTime.UtcNow.AddSeconds(seconds);
            while (!disposed)
            {
                if (Reachable(site.Host, site.Port, 3000)) return true;
                if (DateTime.UtcNow > end) return false;
                Thread.Sleep(1000);
            }
            return false;
        }

        ConnectionInfo MakeInfo()
        {
            PasswordAuthenticationMethod pa = new PasswordAuthenticationMethod(site.User, password ?? "");
            KeyboardInteractiveAuthenticationMethod ka = new KeyboardInteractiveAuthenticationMethod(site.User);
            ka.AuthenticationPrompt += delegate (object o, AuthenticationPromptEventArgs e)
            {
                foreach (AuthenticationPrompt p in e.Prompts)
                {
                    if (p.Request.IndexOf("assword", StringComparison.OrdinalIgnoreCase) >= 0 || p.Request.IndexOf("密碼", StringComparison.Ordinal) >= 0 || p.Request.IndexOf("密码", StringComparison.Ordinal) >= 0)
                        p.Response = password ?? "";
                    else
                        p.Response = AskUser(e.Instruction, p.Request, !p.IsEchoed) ?? "";   // 例如驗證碼（OTP）
                }
            };
            ConnectionInfo info = new ConnectionInfo(site.Host, site.Port, site.User, pa, ka);
            info.Timeout = TimeSpan.FromSeconds(20);
            info.Encoding = Utf8;
            return info;
        }

        string AskUser(string instruction, string prompt, bool secret)
        {
            string result = null;
            ManualResetEvent done = new ManualResetEvent(false);
            BeginInvokeSafe(delegate
            {
                try { result = PromptForm.Ask(FindForm(), site.Host, (instruction ?? "").Trim() + "\r\n" + prompt, secret); }
                finally { done.Set(); }
            });
            done.WaitOne(TimeSpan.FromMinutes(5));
            return result;
        }

        // 主機金鑰：第一次連線請使用者確認並記住；之後若改變，強烈警告（可能有人冒充主機）
        void CheckHostKey(object sender, HostKeyEventArgs e)
        {
            string fp = "SHA256:" + e.FingerPrintSHA256;
            string known = SshStore.KnownFingerprint(site.Host, site.Port, e.HostKeyName);
            if (known == fp) { e.CanTrust = true; return; }
            bool first = known == null;
            bool ok = false;
            ManualResetEvent done = new ManualResetEvent(false);
            BeginInvokeSafe(delegate
            {
                try
                {
                    string msg = first
                        ? L.T("第一次連線到這台主機，請確認它的身分：\r\n\r\n", "First connection to this host. Please confirm its identity:\r\n\r\n") +
                          site.Host + ":" + site.Port + "\r\n" + e.HostKeyName + "\r\n" + fp + "\r\n\r\n" +
                          L.T("確定要連線並記住這台主機嗎？", "Connect and remember this host?")
                        : L.T("⚠ 警告：這台主機的金鑰和上次不同！\r\n\r\n", "⚠ WARNING: this host's key has changed!\r\n\r\n") +
                          L.T("可能是主機重灌過，也可能有人在冒充這台主機（竊聽密碼）。\r\n若不確定，請按「否」並詢問主機管理員。\r\n\r\n", "The host may have been reinstalled, or someone may be impersonating it to steal your password.\r\nIf unsure, click No and ask the administrator.\r\n\r\n") +
                          L.T("上次：", "Before: ") + known + "\r\n" + L.T("這次：", "Now: ") + fp + "\r\n\r\n" +
                          L.T("仍要連線並更新記錄嗎？", "Connect anyway and update the record?");
                    ok = MessageBox.Show(FindForm(), msg, L.T("確認主機", "Verify host"), MessageBoxButtons.YesNo,
                        first ? MessageBoxIcon.Question : MessageBoxIcon.Warning, first ? MessageBoxDefaultButton.Button1 : MessageBoxDefaultButton.Button2) == DialogResult.Yes;
                }
                finally { done.Set(); }
            });
            done.WaitOne(TimeSpan.FromMinutes(5));
            if (ok) SshStore.Remember(site.Host, site.Port, e.HostKeyName, fp);
            e.CanTrust = ok;
        }

        // ===== 資料傳送 =====

        void Send(byte[] b)
        {
            ShellStream s = shell;
            if (s == null) return;
            try { lock (sendLock) { s.Write(b, 0, b.Length); s.Flush(); } }
            catch { }
        }

        internal void SendText(string t) { if (connected) Send(Utf8.GetBytes(t)); }

        void ResizePty(int cols, int rows)
        {
            object ch = channel;
            if (ch == null || !connected) return;
            try
            {
                MethodInfo m = ch.GetType().GetMethod("SendWindowChangeRequest", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (m == null)
                    foreach (Type it in ch.GetType().GetInterfaces()) { m = it.GetMethod("SendWindowChangeRequest"); if (m != null) break; }
                if (m != null) m.Invoke(ch, new object[] { (uint)cols, (uint)rows, (uint)0, (uint)0 });
            }
            catch { }
        }

        bool ChannelOpen()
        {
            object ch = channel;
            if (ch == null) return true;
            try
            {
                foreach (Type it in ch.GetType().GetInterfaces())
                {
                    PropertyInfo p = it.GetProperty("IsOpen");
                    if (p != null) return (bool)p.GetValue(ch, null);
                }
            }
            catch { }
            return true;
        }

        // ===== 每秒檢查：斷線、跟隨終端機目前資料夾 =====

        void Watch()
        {
            if (!connected) return;
            SshClient c = client;
            if (c == null || !c.IsConnected || !ChannelOpen())
            {
                connected = false;
                watch.Stop();
                Say("\r\n\x1b[33m" + L.T("[連線已結束] 按 Enter 重新連線", "[Session ended] Press Enter to reconnect") + "\x1b[0m\r\n");
                Teardown();
                return;
            }
            watchTick++;
            if (cwdWatcherAlive) ApplyCwd();      // 即時監看中：只要套用最新位置（例如剛打開「跟隨」）
            else if (files.Follow && shellPid > 0 && watchTick % 2 == 0) PollCwd();
            // 一開始沒找到 shell（例如登入腳本跑比較久）：每 10 秒再找一次
            else if (files.Follow && shellPid == 0 && watchTick % 10 == 5 && !findingPid)
            {
                findingPid = true;
                ThreadPool.QueueUserWorkItem(delegate { try { FindShellPid(); } finally { findingPid = false; } });
            }
        }

        bool polling;
        volatile bool findingPid;
        volatile bool cwdWatcherAlive;
        string appliedCwd = "";

        void ApplyCwd()
        {
            string d = lastCwd;
            if (files.Follow && d.Length > 0 && d != appliedCwd) { appliedCwd = d; files.FollowTo(d); }
            else if (!files.Follow) appliedCwd = "";
        }

        /// <summary>
        /// 在主機上跑一個小迴圈，每 0.25 秒看一次 shell 的目前資料夾，有變才送回來。
        /// 比每 2 秒開一次指令快很多（cd 之後幾乎馬上跟上），而且只佔一條 SSH 通道。
        /// 用 sh -c '...' 包起來，登入 shell 是 tcsh/csh 也能跑。
        /// </summary>
        void StartCwdWatcher(SshClient c, int pid)
        {
            Thread t = new Thread(delegate ()
            {
                SshCommand cmd = null;
                try
                {
                    string script = "o=; while d=`readlink /proc/" + pid + "/cwd`; do if [ \"$d\" != \"$o\" ]; then echo \"$d\"; o=$d; fi; sleep 0.25 2>/dev/null || sleep 1; done";
                    cmd = c.CreateCommand("sh -c '" + script + "'");
                    IAsyncResult ar = cmd.BeginExecute();
                    cwdWatcherAlive = true;
                    using (StreamReader r = new StreamReader(cmd.OutputStream, Utf8))
                    {
                        while (!disposed && c == client && c.IsConnected && !ar.IsCompleted)
                        {
                            string line = r.ReadLine();
                            if (line == null) { Thread.Sleep(50); continue; }
                            line = line.Trim();
                            if (!line.StartsWith("/")) continue;
                            lastCwd = line;
                            BeginInvokeSafe(delegate { ApplyCwd(); });
                        }
                    }
                }
                catch { }
                finally
                {
                    cwdWatcherAlive = false;
                    try { if (cmd != null) { cmd.CancelAsync(); cmd.Dispose(); } } catch { }
                }
            });
            t.IsBackground = true; t.Name = "cwd-watch";
            t.Start();
        }
        void PollCwd()
        {
            if (polling) return;
            polling = true;
            SshClient c = client;
            int pid = shellPid;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    if (c == null || !c.IsConnected) return;
                    using (SshCommand cmd = c.CreateCommand("readlink /proc/" + pid + "/cwd"))
                    {
                        cmd.CommandTimeout = TimeSpan.FromSeconds(8);
                        string dir = (cmd.Execute() ?? "").Trim();
                        if (dir.StartsWith("/") && dir != lastCwd)
                        {
                            lastCwd = dir;
                            BeginInvokeSafe(delegate { ApplyCwd(); });
                        }
                    }
                }
                catch { }
                finally { polling = false; }
            });
        }

        // 找出這個分頁的 shell 行程：同一個帳號、有終端機（pts）、最新啟動的 shell
        // 注意：指令會交給使用者的登入 shell 執行（可能是 tcsh/csh），所以只能用 sh 和 csh 都懂的語法（反引號，不用 $(...)、2>）
        void FindShellPid()
        {
            for (int attempt = 0; attempt < 6 && !disposed && connected; attempt++)
            {
                Thread.Sleep(attempt == 0 ? 400 : 800);
                try
                {
                    using (SshCommand cmd = client.CreateCommand("ps -u `id -u` -o pid=,etimes=,tty=,comm="))
                    {
                        cmd.CommandTimeout = TimeSpan.FromSeconds(8);
                        string outp = cmd.Execute() ?? "";
                        int best = 0; long bestAge = long.MaxValue;
                        foreach (string line in outp.Split('\n'))
                        {
                            string[] f = line.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                            if (f.Length < 4 || !f[2].StartsWith("pts/")) continue;
                            string comm = f[3].TrimStart('-');
                            if (comm != "bash" && comm != "zsh" && comm != "sh" && comm != "fish" && comm != "tcsh" && comm != "csh" && comm != "ksh" && comm != "dash") continue;
                            int pid; long age;
                            if (int.TryParse(f[0], out pid) && long.TryParse(f[1], out age) && age < bestAge) { best = pid; bestAge = age; }
                        }
                        if (best > 0) { shellPid = best; StartCwdWatcher(client, best); return; }
                    }
                }
                catch { }
            }
        }

        void Teardown()
        {
            connected = false;
            try { watch.Stop(); } catch { }
            ShellStream s = shell; shell = null; channel = null;
            SshClient c = client; client = null;
            shellPid = 0; lastCwd = ""; appliedCwd = "";
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { if (s != null) s.Dispose(); } catch { }
                try { if (c != null) { c.Disconnect(); c.Dispose(); } } catch { }
            });
            BeginInvokeSafe(delegate { files.Detach(); });
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !disposed)
            {
                disposed = true;
                Teardown();
                watch.Dispose();
                files.Detach();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>簡單的輸入框（例如兩步驟驗證碼）。</summary>
    static class PromptForm
    {
        public static string Ask(IWin32Window owner, string title, string text, bool secret)
        {
            using (Form f = new Form())
            {
                f.Text = title; f.FormBorderStyle = FormBorderStyle.FixedDialog; f.MaximizeBox = f.MinimizeBox = false;
                f.StartPosition = FormStartPosition.CenterParent; f.Font = new Font("Microsoft JhengHei UI", 9.5f);
                f.ClientSize = new Size(400, 150);
                Label l = new Label(); l.Text = text.Trim(); l.SetBounds(12, 10, 376, 60); f.Controls.Add(l);
                TextBox tb = new TextBox(); tb.SetBounds(12, 76, 376, 24); tb.UseSystemPasswordChar = secret; f.Controls.Add(tb);
                Button ok = new Button(); ok.Text = "OK"; ok.SetBounds(212, 110, 85, 30); ok.DialogResult = DialogResult.OK; f.Controls.Add(ok);
                Button no = new Button(); no.Text = L.T("取消", "Cancel"); no.SetBounds(303, 110, 85, 30); no.DialogResult = DialogResult.Cancel; f.Controls.Add(no);
                f.AcceptButton = ok; f.CancelButton = no;
                return f.ShowDialog(owner) == DialogResult.OK ? tb.Text : null;
            }
        }
    }
}
