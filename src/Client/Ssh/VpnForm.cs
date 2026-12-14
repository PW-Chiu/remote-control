using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net.NetworkInformation;
using System.Threading;
using System.Windows.Forms;

namespace RemoteControl
{
    /// <summary>VPN 設定：選擇這台電腦用哪個 VPN App（可以有好幾個），以及怎麼自動連線 / 中斷。</summary>
    class VpnForm : Form, IGlassBackdrop
    {
        protected override void OnLoad(EventArgs e)
        {
            Dpi.FitForm(this, new SizeF(9F, 20F)); Theme.Roundify(this); Glass.KeepRepainted(this); ArgVisibility();
            foreach (Control c in Controls) if (c is Label) { c.BackColor = Color.Transparent; if (c != state) c.ForeColor = c == hint ? Glass.Muted : Glass.Foreground; }
            base.OnLoad(e);
        }

        // Liquid Glass：彩色底 + 一塊玻璃卡片
        public void PaintBackdrop(Graphics g)
        {
            Rectangle cr = ClientRectangle;
            Glass.PaintBackground(g, cr);
            float k = Math.Min(cr.Width / 720f, cr.Height / 470f);
            Control okB = AcceptButton as Control;
            float bottom = okB != null ? okB.Top - 10 * k : 410 * k;
            Glass.DrawPane(g, new RectangleF(5 * k, 4 * k, cr.Width - 10 * k, bottom - 4 * k), 20 * k, 150);
        }

        protected override void OnPaintBackground(PaintEventArgs e) { PaintBackdrop(e.Graphics); }

        readonly ListBox list = new ListBox();
        readonly ComboBox kind = new FlatCombo();
        readonly TextBox name = new TextBox(), app = new TextBox(), arg = new TextBox(), match = new TextBox(), conn = new TextBox(), disc = new TextBox();
        readonly Label argLabel = new Label(), state = new Label(), hint = new Label();
        readonly Button browse = Theme.MakeButton("", false), pickNic = Theme.MakeButton("", false), test, testOff, openApp;
        readonly List<VpnProfile> items;
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        bool syncing, busy;

        public VpnForm()
        {
            Text = L.T("VPN 設定", "VPN settings");
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            Font = new Font("Microsoft JhengHei UI", 9f);
            BackColor = Color.FromArgb(232, 236, 244);
            DoubleBuffered = true;
            ClientSize = new Size(720, 470);

            Label ll = new Label(); ll.Text = L.T("這台電腦的 VPN：", "VPNs on this PC:"); ll.SetBounds(14, 12, 200, 20); Controls.Add(ll);
            list.SetBounds(14, 34, 190, 340); list.IntegralHeight = false; Controls.Add(list);
            Button addB = Theme.MakeButton(L.T("新增", "Add"), false); addB.SetBounds(14, 382, 92, 30); Controls.Add(addB);
            Button delB = Theme.MakeButton(L.T("刪除", "Delete"), false); delB.SetBounds(112, 382, 92, 30); Controls.Add(delB);

            int lx = 222, bx = 330, w = 370;
            Row(L.T("VPN App：", "VPN app:"), kind, 34, lx, bx, w);
            kind.DropDownStyle = ComboBoxStyle.DropDownList;
            foreach (VpnKind k in VpnKind.All) kind.Items.Add(k);
            Row(L.T("顯示名稱：", "Name:"), name, 68, lx, bx, w);
            Row(L.T("App 位置：", "App path:"), app, 102, lx, bx, w - 74);
            browse.Text = L.T("瀏覽…", "Browse..."); browse.SetBounds(bx + w - 68, 101, 68, 26); Controls.Add(browse);
            argLabel.SetBounds(lx, 139, bx - lx - 4, 20); Controls.Add(argLabel);
            arg.SetBounds(bx, 136, w, 24); Controls.Add(arg);
            Row(L.T("網卡關鍵字：", "Adapter match:"), match, 170, lx, bx, w - 74);
            pickNic.Text = L.T("挑選…", "Pick..."); pickNic.SetBounds(bx + w - 68, 169, 68, 26); Controls.Add(pickNic);
            Row(L.T("連線指令：", "Connect cmd:"), conn, 204, lx, bx, w);
            Row(L.T("中斷指令：", "Disconnect cmd:"), disc, 238, lx, bx, w);

            hint.SetBounds(lx, 270, bx + w - lx, 62); hint.ForeColor = Theme.Muted;
            hint.Text = L.T("網卡關鍵字：VPN 連上時會出現的網路介面卡名稱的一部分，用來判斷是否已連線（多個用 | 分隔；按「挑選…」可從目前的網卡選）。" +
                "連線 / 中斷指令可留空：留空時會打開 App，自動按它視窗上的「連線 / 中斷」按鈕；按不到就請你手動按，程式會等它連上。",
                "Adapter match: part of the network adapter name that appears while the VPN is up (separate several with |; \"Pick...\" lists current adapters). " +
                "Commands are optional: when empty, the app is opened and its Connect / Disconnect button is pressed automatically; if that fails you press it and the program waits.");
            Controls.Add(hint);

            state.SetBounds(lx, 340, 200, 24); state.Font = new Font(Font, FontStyle.Bold); Controls.Add(state);
            test = Theme.MakeButton(L.T("測試連線", "Test connect"), false); test.SetBounds(lx, 370, 110, 30); Controls.Add(test);
            testOff = Theme.MakeButton(L.T("測試中斷", "Test disconnect"), false); testOff.SetBounds(lx + 116, 370, 110, 30); Controls.Add(testOff);
            openApp = Theme.MakeButton(L.T("開啟 App", "Open app"), false); openApp.SetBounds(lx + 232, 370, 100, 30); Controls.Add(openApp);

            Button ok = Theme.MakeButton(L.T("儲存", "Save"), true); ok.SetBounds(ClientSize.Width - 212, 424, 96, 34); Controls.Add(ok);
            Button cancel = Theme.MakeButton(L.T("取消", "Cancel"), false); cancel.SetBounds(ClientSize.Width - 110, 424, 96, 34); cancel.DialogResult = DialogResult.Cancel; Controls.Add(cancel);
            AcceptButton = ok; CancelButton = cancel;

            items = VpnStore.Load();
            foreach (VpnProfile p in items) list.Items.Add(p);
            list.SelectedIndexChanged += delegate { ShowSel(); };
            kind.SelectedIndexChanged += delegate { KindChanged(); };
            foreach (TextBox tb in new TextBox[] { name, app, arg, match, conn, disc }) tb.TextChanged += delegate { EditSel(); };
            addB.Click += delegate
            {
                VpnProfile p = VpnKind.Get("custom").NewProfile();
                // 預設挑一個這台有裝、但還沒設定的 App
                foreach (VpnKind k in VpnKind.All)
                {
                    bool used = false; foreach (VpnProfile q in items) if (q.Kind == k.Id) used = true;
                    if (!used && k.Exes.Length > 0 && k.FindExe() != null) { p = k.NewProfile(); break; }
                }
                p.Name = Unique(p.Name);
                items.Add(p); list.Items.Add(p); list.SelectedIndex = list.Items.Count - 1; kind.Focus();
            };
            delB.Click += delegate
            {
                int i = list.SelectedIndex; if (i < 0) return;
                items.RemoveAt(i); list.Items.RemoveAt(i);
                if (items.Count > 0) list.SelectedIndex = Math.Min(i, items.Count - 1); else ShowSel();
            };
            browse.Click += delegate
            {
                using (OpenFileDialog d = new OpenFileDialog())
                {
                    d.Filter = L.T("程式 (*.exe)|*.exe", "Programs (*.exe)|*.exe");
                    try { d.InitialDirectory = app.Text.Length > 0 ? Path.GetDirectoryName(app.Text) : Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles); } catch { }
                    if (d.ShowDialog(this) == DialogResult.OK)
                    {
                        app.Text = d.FileName;
                        if (name.Text == "VPN" || name.Text.Length == 0) name.Text = Unique(Path.GetFileNameWithoutExtension(d.FileName));
                    }
                }
            };
            pickNic.Click += delegate { PickAdapter(); };
            test.Click += delegate { RunTest(true); };
            testOff.Click += delegate { RunTest(false); };
            openApp.Click += delegate { VpnProfile p = Sel; if (p != null && !Vpn.Open(p)) MessageBox.Show(this, L.T("找不到 App，請確認 App 位置。", "App not found; check the app path."), Text); };
            ok.Click += delegate
            {
                foreach (VpnProfile p in items)
                    if (p.Match.Trim().Length == 0)
                    {
                        list.SelectedItem = p;
                        MessageBox.Show(this, L.T("「", "\"") + p.Name + L.T("」還沒填網卡關鍵字，程式會無法判斷 VPN 是否已連線。", "\" has no adapter match, so the program can't tell whether it's connected."), Text);
                        match.Focus(); return;
                    }
                VpnStore.Save(items);
                DialogResult = DialogResult.OK; Close();
            };

            timer.Interval = 1500; timer.Tick += delegate { UpdateState(); }; timer.Start();
            if (items.Count > 0) list.SelectedIndex = 0; else ShowSel();
        }

        protected override void OnFormClosed(FormClosedEventArgs e) { timer.Stop(); base.OnFormClosed(e); }

        VpnProfile Sel { get { int i = list.SelectedIndex; return i >= 0 && i < items.Count ? items[i] : null; } }

        void Row(string label, Control box, int y, int lx, int bx, int w)
        {
            Label l = new Label(); l.Text = label; l.SetBounds(lx, y + 3, bx - lx - 4, 20); Controls.Add(l);
            box.SetBounds(bx, y, w, 24); Controls.Add(box);
        }

        string Unique(string n)
        {
            string r = n; int k = 2;
            while (true) { bool dup = false; foreach (VpnProfile p in items) if (p.Name == r) dup = true; if (!dup) return r; r = n + " " + k++; }
        }

        void ShowSel()
        {
            VpnProfile p = Sel;
            syncing = true;
            foreach (Control c in new Control[] { kind, name, app, arg, match, conn, disc, browse, pickNic, test, testOff, openApp }) c.Enabled = p != null;
            if (p == null) { name.Text = app.Text = arg.Text = match.Text = conn.Text = disc.Text = ""; kind.SelectedIndex = -1; }
            else
            {
                kind.SelectedItem = p.KindInfo;
                name.Text = p.Name; app.Text = p.App; arg.Text = p.Arg; match.Text = p.Match; conn.Text = p.ConnectCmd; disc.Text = p.DisconnectCmd;
            }
            syncing = false;
            ArgVisibility();
            UpdateState();
        }

        void ArgVisibility()
        {
            VpnKind k = kind.SelectedItem as VpnKind;
            bool show = k != null && k.ArgZh.Length > 0;
            // 文字框外面包了圓角外框：顯示 / 隱藏要切換外框
            argLabel.Visible = show;
            (arg.Parent is RoundHost ? arg.Parent : arg).Visible = show;
            argLabel.Text = show ? L.T(k.ArgZh, k.ArgEn).Split('（', '(')[0] + "：" : "";
            if (show) new ToolTip().SetToolTip(arg, L.T(k.ArgZh, k.ArgEn));
            bool hasApp = k == null || k.Id != "windows";
            app.Enabled = browse.Enabled = hasApp && Sel != null;
        }

        void KindChanged()
        {
            ArgVisibility();
            if (syncing) return;
            VpnProfile p = Sel; VpnKind k = kind.SelectedItem as VpnKind;
            if (p == null || k == null || p.Kind == k.Id) return;
            VpnProfile d = k.NewProfile();
            p.Kind = k.Id;
            syncing = true;
            name.Text = p.Name = Unique(d.Name);
            app.Text = p.App = d.App; arg.Text = p.Arg = "";
            match.Text = p.Match = d.Match; conn.Text = p.ConnectCmd = d.ConnectCmd; disc.Text = p.DisconnectCmd = d.DisconnectCmd;
            syncing = false;
            list.Items[list.SelectedIndex] = p;
            if (k.Exes.Length > 0 && d.App.Length == 0)
                MessageBox.Show(this, L.T("這台電腦找不到 ", "Couldn't find ") + k.Label + L.T("，請按「瀏覽…」選它的程式。", " on this PC; use \"Browse...\" to pick its program."), Text);
        }

        void EditSel()
        {
            if (syncing) return;
            VpnProfile p = Sel; if (p == null) return;
            p.Name = name.Text.Trim(); p.App = app.Text.Trim(); p.Arg = arg.Text.Trim(); p.Match = match.Text.Trim();
            p.ConnectCmd = conn.Text.Trim(); p.DisconnectCmd = disc.Text.Trim();
            syncing = true; list.Items[list.SelectedIndex] = p; syncing = false;
            UpdateState();
        }

        void UpdateState()
        {
            if (busy) return;
            VpnProfile p = Sel;
            if (p == null) { state.Text = ""; return; }
            bool on = p.Connected;
            state.Text = on ? L.T("● 目前已連線", "● Connected now") : L.T("○ 目前未連線", "○ Not connected");
            state.ForeColor = on ? Theme.Green : Theme.Muted;
        }

        void PickAdapter()
        {
            ContextMenuStrip m = new ContextMenuStrip();
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    string label = (ni.OperationalStatus == OperationalStatus.Up ? "● " : "○ ") + ni.Name + "  —  " + ni.Description;
                    string pick = ni.Description;
                    ToolStripItem it = m.Items.Add(label);
                    it.Click += delegate { match.Text = pick; };
                }
            }
            catch { }
            if (m.Items.Count == 0) m.Items.Add(L.T("（沒有網卡）", "(no adapters)")).Enabled = false;
            m.Items.Insert(0, new ToolStripLabel(L.T("先連上 VPN，再選它的網卡（● = 已連線）", "Connect the VPN first, then pick its adapter (● = up)")));
            m.Show(pickNic, new Point(0, pickNic.Height));
        }

        void RunTest(bool on)
        {
            VpnProfile p = Sel; if (p == null || busy) return;
            VpnProfile copy = new VpnProfile();
            copy.Name = p.Name; copy.Kind = p.Kind; copy.App = p.App; copy.Arg = p.Arg; copy.Match = p.Match; copy.ConnectCmd = p.ConnectCmd; copy.DisconnectCmd = p.DisconnectCmd;
            busy = true; test.Enabled = testOff.Enabled = false;
            state.Text = on ? L.T("連線中…", "Connecting...") : L.T("中斷中…", "Disconnecting..."); state.ForeColor = Theme.Muted;
            Thread t = new Thread(delegate ()
            {
                string err = on ? Vpn.Connect(copy) : Vpn.Disconnect(copy);
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        busy = false; test.Enabled = testOff.Enabled = true; UpdateState();
                        MessageBox.Show(this, err ?? (on ? L.T("已連線 ✔", "Connected ✔") : L.T("已中斷 ✔", "Disconnected ✔")), Text,
                            MessageBoxButtons.OK, err == null ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                    });
                }
                catch { }
            });
            t.IsBackground = true; t.SetApartmentState(ApartmentState.STA); t.Start();
        }
    }
}
