// 右下角通知區域圖示：灰色 = 等待連線，綠色 = 有人連線中
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace RemoteControl
{
    class TrayContext : ApplicationContext
    {
        readonly HostServer server;
        readonly HostConfig cfg;
        readonly int port, webPort;
        readonly NotifyIcon icon = new NotifyIcon();
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly ToolStripMenuItem statusItem = new ToolStripMenuItem();
        readonly ToolStripMenuItem disconnectItem = new ToolStripMenuItem();
        readonly Icon idleIcon, activeIcon;

        public TrayContext(HostServer server, HostConfig cfg)
        {
            this.server = server; this.cfg = cfg;
            this.port = cfg.Port;
            this.webPort = cfg.WebPort >= 0 ? cfg.WebPort : cfg.Port + 1;
            idleIcon = MakeIcon(Color.FromArgb(96, 106, 122));
            activeIcon = MakeIcon(Color.FromArgb(108, 150, 112));

            menu.Font = new Font("Microsoft JhengHei UI", 9f);
            statusItem.Enabled = false;
            disconnectItem.Click += delegate { server.DisconnectCurrent(); };
            BuildMenu();
            IntPtr force = menu.Handle; // 建立 handle，背景執行緒才能 BeginInvoke

            icon.ContextMenuStrip = menu;
            icon.Visible = true;
            SetStatus(null);

            server.StatusChanged = delegate (string ip)
            {
                try { menu.BeginInvoke((MethodInvoker)delegate { SetStatus(ip); }); } catch { }
            };
        }

        string lastIp;

        /// <summary>建立（或依目前語言重建）右鍵選單。</summary>
        void BuildMenu()
        {
            menu.Items.Clear();
            disconnectItem.Text = L.T("斷開目前連線", "Disconnect current session");
            menu.Items.Add(statusItem);
            ToolStripMenuItem adminItem = new ToolStripMenuItem(Autostart.IsAdmin()
                ? L.T("權限：系統管理員 ✔", "Privilege: Administrator ✔")
                : L.T("權限：一般 ⚠ 無法操作系統管理員視窗（請重跑 install-host.cmd）", "Privilege: standard ⚠ cannot control admin windows (re-run install-host.cmd)"));
            adminItem.Enabled = false;
            menu.Items.Add(adminItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(disconnectItem);
            menu.Items.Add(L.T("立即黑屏（保持可連線）", "Black screen now (stay online)"), null, delegate
            {
                // 讓點選單的這次滑鼠動作先過去，再進入黑屏
                System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
                t.Interval = 1500;
                t.Tick += delegate { t.Stop(); t.Dispose(); if (!server.HasSession) PrivacyOverlay.EnterStandbyBlack(); };
                t.Start();
            });
            menu.Items.Add(L.T("修改密碼 / 連接埠…", "Change password / port..."), null, delegate { ChangeSettings(); });
            menu.Items.Add(L.T("喚醒通知（Telegram）…", "Wake notification (Telegram)..."), null, delegate { using (TelegramForm f = new TelegramForm()) f.ShowDialog(); });
            if (webPort > 0) menu.Items.Add(L.T("iPad 麥克風／攝影機（啟用 HTTPS 網址）…", "iPad microphone / camera (enable HTTPS address)..."), null, delegate { HttpsSetup.Run(webPort); });
            ToolStripMenuItem svc = new ToolStripMenuItem(L.T("還沒登入 Windows 也能連線", "Allow connecting before Windows sign-in"));
            svc.Checked = LogonService.Installed;
            svc.Click += delegate { ToggleService(); };
            menu.Items.Add(svc);
            menu.Items.Add(L.T("查看連線紀錄", "View connection log"), null, delegate { OpenLog(); });
            menu.Items.Add(L.T("查看網路紀錄", "View network log"), null, delegate { NetLog.Open(); });
            ToolStripMenuItem lang = new ToolStripMenuItem("語言 / Language");
            ToolStripMenuItem zh = new ToolStripMenuItem("中文"), en = new ToolStripMenuItem("English");
            zh.Checked = !L.En; en.Checked = L.En;
            zh.Click += delegate { SwitchLanguage(false); };
            en.Click += delegate { SwitchLanguage(true); };
            lang.DropDownItems.Add(zh); lang.DropDownItems.Add(en);
            menu.Items.Add(lang);
            ToolStripMenuItem upd = new ToolStripMenuItem(L.T("自動更新", "Automatic updates"));
            upd.Checked = Updater.Enabled;
            upd.Click += delegate { Updater.Enabled = !Updater.Enabled; upd.Checked = Updater.Enabled; };
            menu.Items.Add(upd);
            menu.Items.Add(L.T("立即檢查更新（目前 v", "Check for updates now (current v") + Updater.Current.ToString(3) + L.T("）", ")"), null, delegate
            {
                icon.ShowBalloonTip(3000, "Remote Control", L.T("正在檢查更新…", "Checking for updates..."), ToolTipIcon.Info);
                Updater.CheckNow(delegate (string s)
                {
                    try { menu.BeginInvoke((MethodInvoker)delegate { icon.ShowBalloonTip(6000, "Remote Control", s, ToolTipIcon.Info); }); } catch { }
                });
            });
            menu.Items.Add(L.T("重新啟動", "Restart"), null, delegate { HostProgram.Restart(server); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(L.T("結束 Remote Control", "Exit Remote Control"), null, delegate { ExitApp(); });
        }

        void ToggleService()
        {
            bool on = LogonService.Installed;
            string q = on
                ? L.T("要移除這個功能嗎？之後要先有人登入 Windows 才能連線。", "Remove this feature? Someone must then sign in to Windows before you can connect.")
                : L.T("會安裝一個 Windows 服務。重新開機後，還沒有人登入時，也能從遠端看到登入畫面並輸入密碼，也可以送出 Ctrl+Alt+Del。\r\n\r\n" +
                      "知道 Remote Control 連線密碼的人就能連到登入畫面，請使用夠強的連線密碼；登入仍需要 Windows 的密碼。\r\n\r\n" +
                      "另外要讓 Tailscale 在登入前就連線：在 Tailscale 圖示的選單 → Preferences 勾選「Run unattended」。\r\n\r\n要安裝嗎？",
                      "This installs a Windows service. After a restart you can reach the sign-in screen from remote before anyone signs in, and send Ctrl+Alt+Del.\r\n\r\n" +
                      "Anyone with the Remote Control password can reach the sign-in screen, so use a strong one. Signing in still needs the Windows password.\r\n\r\n" +
                      "Tailscale must also connect before sign-in: in the Tailscale icon's menu, under Preferences, turn on \"Run unattended\".\r\n\r\nInstall it?");
            if (MessageBox.Show(q, "Remote Control", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            string err = on ? LogonService.Uninstall() : LogonService.Install(cfg);
            MessageBox.Show(err == null ? (on ? L.T("已移除。", "Removed.") : L.T("已安裝，下次重新開機就會生效。", "Installed. It takes effect from the next restart.")) : L.T("沒有成功：", "Did not succeed: ") + err,
                "Remote Control", MessageBoxButtons.OK, err == null ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            menu.BeginInvoke((MethodInvoker)delegate { BuildMenu(); SetStatus(lastIp); });
        }

        void SwitchLanguage(bool en)
        {
            L.Set(en);
            // 選單正在關閉中，等它關完再重建
            menu.BeginInvoke((MethodInvoker)delegate { BuildMenu(); SetStatus(lastIp); });
        }

        void SetStatus(string ip)
        {
            lastIp = ip;
            bool active = ip != null;
            string text = active ? L.T("連線中：", "Connected: ") + ip : L.T("等待連線（埠 ", "Waiting for connection (port ") + port + L.T("）", ")");
            statusItem.Text = text;
            disconnectItem.Enabled = active;
            icon.Icon = active ? activeIcon : idleIcon;
            string tip = "Remote Control – " + text;
            icon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
        }

        void ChangeSettings()
        {
            using (SetupForm f = new SetupForm())
            {
                f.FromTray = true;
                f.ShowDialog();
                if (!f.Saved) return;
            }
            MessageBox.Show(L.T("設定已儲存，主機將重新啟動讓新設定生效。", "Settings saved. The host will restart to apply them."), "Remote Control");
            icon.Visible = false;
            HostProgram.Restart(server);
        }

        static void OpenLog()
        {
            string p = Path.Combine(HostProgram.Dir, "host.log");
            if (!File.Exists(p)) File.WriteAllText(p, "");
            try { Process.Start("notepad.exe", "\"" + p + "\""); } catch { }
        }

        void ExitApp()
        {
            if (MessageBox.Show(L.T("結束後就無法從遠端連到這台電腦，\r\n直到下次登入 Windows（或手動打開 RCHost.exe）。\r\n\r\n確定要結束嗎？", "After exiting, this PC cannot be reached remotely\r\nuntil you sign in to Windows again (or start RCHost.exe manually).\r\n\r\nExit anyway?"),
                    "Remote Control", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            server.StopListening();
            DisplayMode.Restore("結束被控端");
            PrivacyOverlay.Hide();
            icon.Visible = false;
            Environment.Exit(0);
        }

        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr h);

        static GraphicsPath Round(float x, float y, float w, float h, float r)
        {
            GraphicsPath p = new GraphicsPath();
            float d = r * 2;
            p.AddArc(x, y, d, d, 180, 90);
            p.AddArc(x + w - d, y, d, d, 270, 90);
            p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            p.AddArc(x, y + h - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // 跟程式圖示同風格：彩色圓角方塊 + 白色卡片 + 提示字元（灰色＝待命，綠色＝有人連線）
        static Icon MakeIcon(Color color)
        {
            using (Bitmap b = new Bitmap(32, 32))
            {
                using (Graphics g = Graphics.FromImage(b))
                using (SolidBrush br = new SolidBrush(color))
                using (SolidBrush card = new SolidBrush(Color.FromArgb(242, 240, 236)))
                using (Pen ink = new Pen(Color.FromArgb(58, 62, 72), 2.6f))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    using (GraphicsPath p = Round(1, 1, 30, 30, 9)) g.FillPath(br, p);
                    using (GraphicsPath p = Round(5, 8, 22, 16, 4)) g.FillPath(card, p);
                    ink.StartCap = ink.EndCap = LineCap.Round; ink.LineJoin = LineJoin.Round;
                    g.DrawLines(ink, new PointF[] { new PointF(9.5f, 12.5f), new PointF(13f, 16f), new PointF(9.5f, 19.5f) });
                    g.DrawLine(ink, 16f, 19.5f, 21f, 19.5f);
                }
                IntPtr h = b.GetHicon();
                Icon tmp = Icon.FromHandle(h);
                Icon copy = (Icon)tmp.Clone();
                tmp.Dispose();
                DestroyIcon(h);
                return copy;
            }
        }
    }
}
