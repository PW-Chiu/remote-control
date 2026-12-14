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
        readonly ToolStripStatusLabel vpnLabel = new ToolStripStatusLabel(), noteLabel = new ToolStripStatusLabel();
        readonly ToolStripDropDownButton vpnMenu = new ToolStripDropDownButton();
        DateTime noteUntil;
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
            BackColor = Theme.Window;

            ToolStrip bar = new ToolStrip(); bar.GripStyle = ToolStripGripStyle.Hidden; Theme.Style(bar);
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
            RoundTabs.Apply(tabs);
            tabs.SelectedIndexChanged += delegate { SshSession s = Current; if (s != null) s.FocusTerminal(); };
            tabs.MouseUp += delegate (object o, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Middle) return;
                for (int i = 0; i < tabs.TabCount; i++) if (tabs.GetTabRect(i).Contains(e.Location)) { CloseTab(tabs.TabPages[i]); break; }
            };

            StatusStrip ss = new StatusStrip(); Theme.Style(ss); ss.SizingGrip = false;
            vpnLabel.Spring = false;
            vpnMenu.Text = "VPN";
            vpnMenu.DropDownOpening += delegate { BuildVpnMenu(); };
            vpnMenu.DropDown.Renderer = new RoundRenderer();
            vpnMenu.DropDownItems.Add("-");
            noteLabel.Spring = true; noteLabel.TextAlign = ContentAlignment.MiddleLeft; noteLabel.ForeColor = Theme.Muted;
            ss.Items.AddRange(new ToolStripItem[] { vpnMenu, vpnLabel, noteLabel });
            SshSession.VpnNotice = Note;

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
            if (noteLabel.Text.Length > 0 && DateTime.UtcNow > noteUntil) noteLabel.Text = "";
            if (vpnBusy) return;
            List<VpnProfile> vs = VpnStore.Load();
            if (vs.Count == 0) { vpnLabel.Text = L.T("尚未設定 VPN", "No VPN set up"); vpnLabel.ForeColor = Theme.Muted; return; }
            StringBuilder sb = new StringBuilder(); bool any = false;
            foreach (VpnProfile p in vs)
            {
                bool on = p.Connected; any |= on;
                if (sb.Length > 0) sb.Append("   ");
                sb.Append(on ? "● " : "○ ").Append(p.Name).Append(on ? L.T(" 已連線", " connected") : L.T(" 未連線", " off"));
            }
            vpnLabel.Text = sb.ToString();
            vpnLabel.ForeColor = any ? Theme.Green : Theme.Muted;
        }

        /// <summary>狀態列左下角的短訊息（例如「已自動中斷 VPN」）；可從背景執行緒呼叫。</summary>
        void Note(string text)
        {
            if (IsDisposed) return;
            if (InvokeRequired) { try { BeginInvoke(new Action<string>(Note), text); } catch { } return; }
            noteLabel.Text = text; noteUntil = DateTime.UtcNow.AddSeconds(10);
            UpdateVpn();
        }

        void BuildVpnMenu()
        {
            vpnMenu.DropDownItems.Clear();
            List<VpnProfile> vs = VpnStore.Load();
            foreach (VpnProfile p0 in vs)
            {
                VpnProfile p = p0;
                bool on = p.Connected;
                ToolStripMenuItem head = new ToolStripMenuItem((on ? "● " : "○ ") + p.Name + (on ? L.T("（已連線）", " (connected)") : L.T("（未連線）", " (not connected)")));
                head.Enabled = false;
                vpnMenu.DropDownItems.Add(head);
                if (on) vpnMenu.DropDownItems.Add(L.T("    中斷", "    Disconnect"), null, delegate { VpnAction(p, false); });
                else vpnMenu.DropDownItems.Add(L.T("    連線", "    Connect"), null, delegate { VpnAction(p, true); });
                vpnMenu.DropDownItems.Add(L.T("    開啟 App", "    Open app"), null, delegate { Vpn.Open(p); });
                vpnMenu.DropDownItems.Add(new ToolStripSeparator());
            }
            vpnMenu.DropDownItems.Add(L.T("VPN 設定…（選擇用哪個 VPN App）", "VPN settings... (choose your VPN app)"), null, delegate
            {
                using (VpnForm f = new VpnForm()) f.ShowDialog(this);
                UpdateVpn();
            });
        }

        void VpnAction(VpnProfile p, bool connect)
        {
            if (!connect)
            {
                bool open = false;
                foreach (TabPage pg in tabs.TabPages) { SshSession s = pg.Tag as SshSession; if (s != null && s.IsConnected) open = true; }
                if (open && MessageBox.Show(this, L.T("中斷 VPN 之後，目前透過 VPN 的 Linux 連線也會斷開。確定要中斷嗎？", "Disconnecting the VPN will also drop Linux sessions that go through it. Disconnect now?"),
                        Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            }
            vpnBusy = true;
            vpnLabel.Text = connect ? L.T("VPN 連線中…", "Connecting VPN...") : L.T("VPN 中斷中…", "Disconnecting VPN..."); vpnLabel.ForeColor = Theme.Muted;
            Thread t = new Thread(delegate ()
            {
                string err = connect ? Vpn.Connect(p) : Vpn.Disconnect(p);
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
            using (SshConnectForm f = new SshConnectForm(tabs.TabCount == 0))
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
            if (SshSession.VpnNotice == (Action<string>)Note) SshSession.VpnNotice = null;
            foreach (TabPage p in tabs.TabPages) { SshSession s = p.Tag as SshSession; if (s != null) s.Dispose(); }
            base.OnFormClosed(e);
        }
    }

    // ==========================================================================
    // 連線對話框
    // ==========================================================================

    class SshConnectForm : Form, IGlassBackdrop
    {
        protected override void OnLoad(EventArgs e)
        {
            Dpi.FitForm(this, new SizeF(9F, 20F));
            Theme.Roundify(this);
            Glass.KeepRepainted(this);
            foreach (Control c in Controls)
                if (c is Label && c != status) { c.BackColor = Color.Transparent; c.ForeColor = Glass.Muted; }
            status.BackColor = Color.Transparent;
            base.OnLoad(e);
        }

        const int DesignW = 624, DesignH = 512;
        readonly SegmentedSwitch mode;

        // Liquid Glass：彩色底 + 一塊玻璃卡片放所有欄位
        public void PaintBackdrop(Graphics g)
        {
            Rectangle cr = ClientRectangle;
            Glass.PaintBackground(g, cr);
            float kx = cr.Width / (float)DesignW, ky = cr.Height / (float)DesignH;
            Control okB = AcceptButton as Control;
            float top = 68 * ky, bottom = okB != null ? okB.Top - 12 * ky : 450 * ky;
            Glass.DrawPane(g, new RectangleF(10 * kx, top, cr.Width - 20 * kx, bottom - top), 24 * Math.Min(kx, ky), 150);
        }

        protected override void OnPaintBackground(PaintEventArgs e) { PaintBackdrop(e.Graphics); }

        readonly ListBox list = new ListBox();
        readonly TextBox name = new TextBox(), host = new TextBox(), port = new TextBox(), user = new TextBox(), pw = new TextBox();
        readonly CheckBox remember = new ToggleSwitch(), autoOff = new ToggleSwitch();
        readonly ComboBox vpnBox = new FlatCombo();
        readonly Label status = new Label();
        readonly List<SshSite> sites;
        bool syncing;
        public SshSite ChosenSite;
        public string PasswordText;

        public SshConnectForm() : this(false) { }

        /// <param name="showSwitch">最上面顯示「電腦 | Linux」滑桿（滑回電腦 = 回到遠端桌面的連線畫面）</param>
        public SshConnectForm(bool showSwitch)
        {
            Text = L.T("連線到 Linux（SSH）", "Connect to Linux (SSH)");
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            Font = new Font("Microsoft YaHei UI", 9f);
            ClientSize = new Size(DesignW, DesignH);
            BackColor = Color.FromArgb(232, 236, 244);
            DoubleBuffered = true;

            mode = new SegmentedSwitch(new string[] { L.T("電腦", "PC"), "Linux" }, new string[] { "\uE7F4", "\uE756" });
            mode.Font = new Font("Microsoft YaHei UI", 10f);
            mode.SetBounds((DesignW - 240) / 2, 18, 240, 38);
            mode.SetIndexNow(1);
            mode.SlideFinished += delegate { if (mode.SelectedIndex == 0) DialogResult = DialogResult.Abort; };
            if (showSwitch) Controls.Add(mode);
            else
            {
                Label title = new Label(); title.Text = L.T("新增 Linux 連線", "New Linux session");
                title.Font = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold); title.ForeColor = Glass.Foreground; title.BackColor = Color.Transparent;
                title.SetBounds(24, 24, 300, 30); Controls.Add(title);
            }

            Label ll = new Label(); ll.Text = L.T("已儲存的連線：", "Saved sessions:"); ll.SetBounds(24, 88, 200, 20); Controls.Add(ll);
            list.SetBounds(24, 110, 200, 290); list.IntegralHeight = false; Controls.Add(list);
            Button addB = Theme.MakeButton(L.T("新增", "New"), false); addB.SetBounds(24, 408, 97, 30); Controls.Add(addB);
            Button delB = Theme.MakeButton(L.T("刪除", "Delete"), false); delB.SetBounds(127, 408, 97, 30); Controls.Add(delB);

            int x = 242, lx = 242, bx = 342, w = 255;
            Row(L.T("名稱：", "Name:"), name, 108, lx, bx, w);
            Row(L.T("主機位址：", "Host:"), host, 146, lx, bx, w);
            Row(L.T("埠：", "Port:"), port, 184, lx, bx, 70);
            Row(L.T("帳號：", "Username:"), user, 222, lx, bx, w);
            Row(L.T("密碼：", "Password:"), pw, 260, lx, bx, w);
            pw.UseSystemPasswordChar = true;
            remember.Text = L.T("記住密碼（加密存在這台電腦）", "Remember password (encrypted on this PC)");
            remember.SetBounds(bx, 296, 250, 26); remember.AutoSize = true; Controls.Add(remember);

            Label vl = new Label(); vl.Text = "VPN："; vl.SetBounds(lx, 340, bx - lx - 4, 20); Controls.Add(vl);
            vpnBox.DropDownStyle = ComboBoxStyle.DropDownList; vpnBox.FlatStyle = FlatStyle.Flat; vpnBox.SetBounds(bx, 334, 150, 30); Controls.Add(vpnBox);
            Button vpnSet = Theme.MakeButton(L.T("VPN 設定…", "VPN settings..."), false); vpnSet.SetBounds(bx + 156, 334, 100, 30); Controls.Add(vpnSet);
            new ToolTip().SetToolTip(vpnBox, L.T("連線前要先連上哪個 VPN（例如學校、公司的 VPN）。沒連會自動幫你連。", "Which VPN must be up before connecting (school / company). It's connected for you if needed."));
            autoOff.Text = L.T("連線都結束後自動中斷 VPN", "Disconnect the VPN when done");
            autoOff.SetBounds(bx, 372, 250, 26); autoOff.AutoSize = true; Controls.Add(autoOff);
            new ToolTip().SetToolTip(autoOff, L.T("只會中斷由本程式幫你連上的 VPN；你自己先連好的不會動。", "Only a VPN this program connected is disconnected; one you connected yourself is left alone."));
            vpnBox.SelectedIndexChanged += delegate
            {
                autoOff.Enabled = vpnBox.SelectedIndex > 0;
                if (!syncing && list.SelectedIndex >= 0) sites[list.SelectedIndex].Vpn = vpnBox.SelectedIndex > 0 ? (string)vpnBox.SelectedItem : "";
            };
            autoOff.CheckedChanged += delegate { if (!syncing && list.SelectedIndex >= 0) sites[list.SelectedIndex].VpnAutoOff = autoOff.Checked; };
            vpnSet.Click += delegate
            {
                using (VpnForm f = new VpnForm()) f.ShowDialog(this);
                FillVpns();
                ShowSel();
            };
            FillVpns();
            status.SetBounds(x, 404, 360, 40); status.ForeColor = Color.Firebrick; Controls.Add(status);

            Button go = Theme.MakeButton(L.T("連線", "Connect"), true); go.SetBounds(DesignW - 22 - 100 - 108, 462, 100, 36); Controls.Add(go);
            Button cancel = Theme.MakeButton(L.T("取消", "Cancel"), false); cancel.SetBounds(DesignW - 22 - 100, 462, 100, 36); cancel.DialogResult = DialogResult.Cancel; Controls.Add(cancel);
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
            Label l = new Label(); l.Text = label; l.SetBounds(lx, y + 6, bx - lx - 4, 20); Controls.Add(l);
            box.SetBounds(bx, y, w, 30); Controls.Add(box);
        }

        void FillVpns()
        {
            vpnBox.Items.Clear();
            vpnBox.Items.Add(L.T("（不需要 VPN）", "(no VPN needed)"));
            foreach (VpnProfile p in VpnStore.Load()) vpnBox.Items.Add(p.Name);
        }

        List<SshSite> Saved() { List<SshSite> r = new List<SshSite>(); foreach (SshSite s in sites) if (s.Host.Trim().Length > 0) r.Add(s); return r; }

        void ShowSel()
        {
            // 更新清單顯示文字（EditSel）時也會觸發選取變更：這時不能重新載入欄位，否則會把剛輸入的密碼清掉
            int i = list.SelectedIndex; if (i < 0 || syncing) return;
            syncing = true;
            SshSite s = sites[i];
            name.Text = s.Name; host.Text = s.Host; port.Text = s.Port.ToString(); user.Text = s.User;
            pw.Text = s.Password; remember.Checked = s.EncPassword.Length > 0;
            int vi = s.Vpn.Length > 0 ? vpnBox.Items.IndexOf(s.Vpn) : 0;
            vpnBox.SelectedIndex = vi >= 0 ? vi : 0;
            autoOff.Checked = s.VpnAutoOff; autoOff.Enabled = vpnBox.SelectedIndex > 0;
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
        VpnProfile vpnHeld;      // 這個分頁正在使用的 VPN（分頁關掉時釋放，可能自動中斷）
        /// <summary>VPN 自動中斷等訊息要顯示在哪裡（Linux 視窗的狀態列）。</summary>
        public static Action<string> VpnNotice;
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
            // 圓角：檔案欄、終端機各放在一張圓角卡片上
            BackColor = Theme.Window; split.BackColor = Theme.Window;
            split.Panel1.BackColor = split.Panel2.BackColor = Theme.Window;
            split.Panel1.Padding = new Padding(6, 6, 0, 6);
            split.Panel1.Controls.Add(files);
            CardPanel termCard = new CardPanel(); termCard.Dock = DockStyle.Fill; termCard.Fill = term.BackColor; termCard.Border = false; termCard.Radius = 14; termCard.Padding = new Padding(10, 8, 6, 8);
            term.Dock = DockStyle.Fill;
            termCard.Controls.Add(term);
            split.Panel2.Padding = new Padding(0, 6, 6, 6);
            split.Panel2.Controls.Add(termCard);
            Controls.Add(split);
            // 檔案欄預設寬度：等版面有實際大小後再設定（太早設會被當時還很小的寬度限制住）
            bool splitSet = false;
            split.SizeChanged += delegate { if (!splitSet && split.Width > 700) { splitSet = true; try { split.SplitterDistance = 390; } catch { } } };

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
                // 0. 這台主機要先連 VPN：沒連就自動幫忙連（有指令就執行，否則打開 App 按「連線」），等連上再登入
                //    （有些主機校外也連得到，但會拒絕校外登入；先送密碼只會被當成登入失敗）
                VpnProfile vp = VpnStore.Find(site.Vpn);
                if (site.Vpn.Length > 0 && vp == null)
                    Say("\x1b[33m" + L.T("找不到 VPN 設定「", "VPN setting not found: \"") + site.Vpn + L.T("」，直接連線。", "\"; connecting directly.") + "\x1b[0m\r\n");
                if (vp != null && !vp.Connected) WaitForVpn(vp);
                if (vp != null && vpnHeld == null) { vpnHeld = vp; Vpn.Acquire(vp); }

                // 1. 連不到：多半是還沒連學校 VPN → 幫忙打開 FortiClient，等它連上
                if (!Reachable(site.Host, site.Port, 4000))
                {
                    if (vp != null && vp.Connected && WaitReachable(20)) { }   // VPN 已連線：多等一下路由
                    else if (vp != null)
                        throw new Exception(L.T("VPN 已連線，但還是連不到主機 ", "The VPN is connected but the host is unreachable: ") + site.Host + ":" + site.Port + L.T("。請確認位址、埠是否正確，或主機是否開機。", ". Check the address/port, or whether the host is up."));
                    else
                        throw new Exception(L.T("連不到主機 ", "Cannot reach ") + site.Host + ":" + site.Port + L.T("。若這台主機要先連學校 / 公司 VPN，請在連線設定的「VPN」選擇它。", ". If this host needs a school / company VPN, choose it under \"VPN\" in the connection settings."));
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
                    if (site.Vpn.Length == 0)
                        msg += "\r\n" + L.T("若這台主機只接受學校 / 公司網路登入，請在連線設定的「VPN」選擇要先連的 VPN。", "If this host only accepts sign-ins from the school / company network, choose the VPN under \"VPN\" in the connection settings.");
                }
                else if (ex is SocketException) msg = L.T("無法連線：", "Cannot connect: ") + ex.Message;
                Say("\r\n\x1b[31m" + msg + "\x1b[0m\r\n\x1b[90m" + L.T("按 Enter 重新連線", "Press Enter to reconnect") + "\x1b[0m\r\n");
                Teardown();
            }
        }

        void WaitForVpn(VpnProfile vp)
        {
            Say("\x1b[33m" + L.T("這個連線需要 VPN（", "This session needs the VPN (") + vp.Name + L.T("），正在自動連線…", "); connecting it...") + "\x1b[0m\r\n");
            string err = Vpn.Connect(vp);
            if (err != null && !vp.Connected)
            {
                Say("\x1b[33m" + err + L.T(" 連上後會自動繼續…", " This continues automatically once it's connected...") + "\x1b[0m\r\n");
                DateTime end = DateTime.UtcNow.AddMinutes(5);
                while (!disposed && DateTime.UtcNow < end && !vp.Connected) Thread.Sleep(1000);
            }
            if (disposed) throw new Exception("");
            if (!vp.Connected) throw new Exception(L.T("等太久了，VPN 還是沒有連線。連上後按 Enter 重試。", "Waited too long and the VPN is still not connected. Connect it, then press Enter to retry."));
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
                    if (p.Request.IndexOf("assword", StringComparison.OrdinalIgnoreCase) >= 0 || p.Request.IndexOf("密碼", StringComparison.Ordinal) >= 0 || p.Request.IndexOf("\u5bc6\u7801", StringComparison.Ordinal) >= 0)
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
                if (vpnHeld != null)
                {
                    Action<string> report = VpnNotice;
                    Vpn.Release(vpnHeld, site.VpnAutoOff, delegate (string m)
                    {
                        Action<string> r = VpnNotice ?? report;
                        if (r != null) r(m);
                    });
                    vpnHeld = null;
                }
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
