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
        readonly ToolStripMenuItem disconnectItem = new ToolStripMenuItem("斷開目前連線");
        readonly Icon idleIcon, activeIcon;

        public TrayContext(HostServer server, HostConfig cfg)
        {
            this.server = server;
            this.port = cfg.Port;
            idleIcon = MakeIcon(Color.FromArgb(120, 120, 120));
            activeIcon = MakeIcon(Color.FromArgb(30, 170, 80));

            menu.Font = new Font("Microsoft JhengHei UI", 9f);
            statusItem.Enabled = false;
            menu.Items.Add(statusItem);
            ToolStripMenuItem adminItem = new ToolStripMenuItem(Autostart.IsAdmin()
                ? "權限：系統管理員 ✔"
                : "權限：一般 ⚠ 無法操作系統管理員視窗（請重跑 install-host.cmd）");
            adminItem.Enabled = false;
            menu.Items.Add(adminItem);
            menu.Items.Add(new ToolStripSeparator());
            disconnectItem.Click += delegate { server.DisconnectCurrent(); };
            menu.Items.Add(disconnectItem);
            menu.Items.Add("立即黑屏（保持可連線）", null, delegate
            {
                // 讓點選單的這次滑鼠動作先過去，再進入黑屏
                System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
                t.Interval = 1500;
                t.Tick += delegate { t.Stop(); t.Dispose(); if (!server.HasSession) PrivacyOverlay.EnterStandbyBlack(); };
                t.Start();
            });
            menu.Items.Add("修改密碼 / 連接埠…", null, delegate { ChangeSettings(); });
            menu.Items.Add("喚醒通知（Telegram）…", null, delegate { using (TelegramForm f = new TelegramForm()) f.ShowDialog(); });
            menu.Items.Add("查看連線紀錄", null, delegate { OpenLog(); });
            menu.Items.Add("重新啟動", null, delegate { HostProgram.Restart(server); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("結束 Remote Control", null, delegate { ExitApp(); });
            IntPtr force = menu.Handle; // 建立 handle，背景执行绪才能 BeginInvoke

            icon.ContextMenuStrip = menu;
            icon.Visible = true;
            SetStatus(null);

            server.StatusChanged = delegate (string ip)
            {
                try { menu.BeginInvoke((MethodInvoker)delegate { SetStatus(ip); }); } catch { }
            };
        }

        void SetStatus(string ip)
        {
            bool active = ip != null;
            string text = active ? "連線中：" + ip : "等待連線（埠 " + port + "）";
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
            MessageBox.Show("設定已儲存，主機將重新啟動讓新設定生效。", "Remote Control");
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
            if (MessageBox.Show("結束後就無法從遠端連到這台電腦，\r\n直到下次登入 Windows（或手動打開 RCHost.exe）。\r\n\r\n確定要結束嗎？",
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
