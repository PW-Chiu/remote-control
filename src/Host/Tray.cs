// 右下角通知区域图示：灰色 = 等待连线，绿色 = 有人连线中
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
        readonly int port;
        readonly NotifyIcon icon = new NotifyIcon();
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly ToolStripMenuItem statusItem = new ToolStripMenuItem();
        readonly ToolStripMenuItem disconnectItem = new ToolStripMenuItem();
        readonly Icon idleIcon, activeIcon;

        public TrayContext(HostServer server, HostConfig cfg)
        {
            this.server = server;
            this.port = cfg.Port;
            idleIcon = MakeIcon(Color.FromArgb(120, 120, 120));
            activeIcon = MakeIcon(Color.FromArgb(30, 170, 80));

            menu.Font = new Font("Microsoft JhengHei UI", 9f);
            statusItem.Enabled = false;
            disconnectItem.Click += delegate { server.DisconnectCurrent(); };
            BuildMenu();
            IntPtr force = menu.Handle; // 建立 handle，背景执行绪才能 BeginInvoke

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
            menu.Items.Add(L.T("查看連線紀錄", "View connection log"), null, delegate { OpenLog(); });
            ToolStripMenuItem lang = new ToolStripMenuItem("語言 / Language");
            ToolStripMenuItem zh = new ToolStripMenuItem("中文"), en = new ToolStripMenuItem("English");
            zh.Checked = !L.En; en.Checked = L.En;
            zh.Click += delegate { SwitchLanguage(false); };
            en.Click += delegate { SwitchLanguage(true); };
            lang.DropDownItems.Add(zh); lang.DropDownItems.Add(en);
            menu.Items.Add(lang);
            menu.Items.Add(L.T("重新啟動", "Restart"), null, delegate { HostProgram.Restart(server); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(L.T("結束 Remote Control", "Exit Remote Control"), null, delegate { ExitApp(); });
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
            PrivacyOverlay.Hide();
            icon.Visible = false;
            Environment.Exit(0);
        }

        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr h);

        // 画一个小萤幕形状的图示
        static Icon MakeIcon(Color color)
        {
            using (Bitmap b = new Bitmap(32, 32))
            {
                using (Graphics g = Graphics.FromImage(b))
                using (SolidBrush br = new SolidBrush(color))
                using (SolidBrush screen = new SolidBrush(Color.FromArgb(235, 245, 255)))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    g.FillRectangle(br, 2, 4, 28, 19);          // 萤幕外框
                    g.FillRectangle(screen, 5, 7, 22, 13);      // 萤幕
                    g.FillRectangle(br, 13, 23, 6, 4);          // 支架
                    g.FillRectangle(br, 8, 27, 16, 3);          // 底座
                    g.FillEllipse(br, 11, 9, 10, 9);            // 中间圆点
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
