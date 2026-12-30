// 「喚醒」視窗：把睡眠或關機中的電腦叫醒。
// 可以從這台電腦直接送（在同一個網路時）、登入同一個網路裡的 Linux 由它代送，或送到家裡路由器的網址由它轉送。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace RemoteControl
{
    /// <summary>每台電腦的喚醒設定：地址 \t 網卡位址（逗號分隔） \t 由誰送（空 = 這台電腦；router:網址:埠 = 路由器；否則 帳號@主機:埠）</summary>
    static class WakeStore
    {
        static string PathName
        {
            get
            {
                string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RemoteControl");
                Directory.CreateDirectory(d);
                return Path.Combine(d, "wake.txt");
            }
        }

        static List<string[]> Load()
        {
            List<string[]> l = new List<string[]>();
            try
            {
                foreach (string s in File.ReadAllLines(PathName, Encoding.UTF8))
                {
                    string[] f = s.Split('\t');
                    if (f.Length >= 3) l.Add(f);
                }
            }
            catch { }
            return l;
        }

        public static string Macs(string addr) { foreach (string[] f in Load()) if (f[0] == addr) return f[1]; return ""; }
        public static string Via(string addr) { foreach (string[] f in Load()) if (f[0] == addr) return f[2]; return ""; }

        /// <summary>null = 保留原本的值。</summary>
        public static void Save(string addr, string macs, string via)
        {
            if (string.IsNullOrEmpty(addr)) return;
            List<string[]> l = Load();
            string[] e = null;
            foreach (string[] f in l) if (f[0] == addr) e = f;
            if (e == null) { e = new string[] { addr, "", "" }; l.Add(e); }
            if (macs != null) e[1] = macs;
            if (via != null) e[2] = via;
            List<string> lines = new List<string>();
            foreach (string[] f in l) lines.Add(f[0] + "\t" + f[1] + "\t" + f[2]);
            try { File.WriteAllLines(PathName, lines.ToArray(), Encoding.UTF8); } catch { }
        }
    }

    class WakeForm : Form
    {
        protected override void OnLoad(EventArgs e) { Dpi.FitForm(this, new SizeF(9F, 20F)); Theme.Roundify(this); base.OnLoad(e); }

        readonly string addr;
        readonly TextBox macs = new TextBox(), pw = new TextBox(), router = new TextBox();
        readonly Label pwLabel = new Label();
        const string RouterPrefix = "router:";
        readonly ComboBox via = new FlatCombo();
        readonly Label status = new Label();
        readonly Button go;
        readonly List<SshSite> sites = SshStore.Load();
        volatile bool closed;

        static string Key(SshSite s) { return s.User + "@" + s.Host + ":" + s.Port; }

        public WakeForm(string addr, string name)
        {
            this.addr = addr;
            Text = L.T("喚醒電腦", "Wake a PC") + (name.Length > 0 ? " - " + name : "");
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            Font = new Font("Microsoft YaHei UI", 9f);
            ClientSize = new Size(440, 330);
            BackColor = Theme.Window; ForeColor = Theme.Text;

            Add(L.T("網卡位址", "MAC address"), 24);
            macs.SetBounds(134, 20, 282, 30); Controls.Add(macs);
            Label hint = new Label();
            hint.Text = L.T("連線過一次就會自動填好。多個位址用逗號分開。", "Filled in after you have connected once. Separate several with commas.");
            hint.SetBounds(134, 54, 282, 40); hint.ForeColor = Color.DimGray; Controls.Add(hint);

            Add(L.T("由誰送出", "Send from"), 104);
            via.DropDownStyle = ComboBoxStyle.DropDownList; via.FlatStyle = FlatStyle.Flat;
            via.SetBounds(134, 100, 282, 30);
            via.Items.Add(L.T("這台電腦（要在同一個網路）", "This PC (must be on the same network)"));
            via.Items.Add(L.T("家裡的路由器（網址＋連接埠）", "Home router (address + port)"));
            foreach (SshSite s in sites) via.Items.Add("Linux: " + s.Label);
            Controls.Add(via);

            pwLabel.AutoSize = true; pwLabel.Location = new Point(24, 144); Controls.Add(pwLabel);
            pw.SetBounds(134, 140, 282, 30); pw.UseSystemPasswordChar = true; Controls.Add(pw);
            router.SetBounds(134, 140, 282, 30); Controls.Add(router);

            status.SetBounds(24, 184, 392, 84); status.ForeColor = Color.DimGray;
            Controls.Add(status);

            go = Theme.MakeButton(L.T("喚醒", "Wake"), true);
            go.SetBounds(300, 278, 116, 38);
            go.Click += delegate { Go(); };
            Controls.Add(go); AcceptButton = go;

            macs.Text = WakeStore.Macs(addr);
            int sel = 0; string v = WakeStore.Via(addr);
            if (v.StartsWith(RouterPrefix)) { sel = 1; router.Text = v.Substring(RouterPrefix.Length); }
            for (int i = 0; i < sites.Count; i++) if (Key(sites[i]) == v) sel = i + 2;
            via.SelectedIndexChanged += delegate { ShowVia(); };
            via.SelectedIndex = sel;
            ShowVia();
            FormClosed += delegate { closed = true; };
        }

        void Add(string t, int y)
        {
            Label l = new Label(); l.Text = t; l.AutoSize = true; l.Location = new Point(24, y); Controls.Add(l);
        }

        void ShowVia()
        {
            int i = via.SelectedIndex;
            bool isRouter = i == 1;
            router.Visible = isRouter; pw.Visible = !isRouter;
            pwLabel.Text = isRouter ? L.T("路由器網址", "Router") : L.T("Linux 密碼", "Linux password");
            pw.Enabled = i > 1;
            pw.Text = i > 1 ? sites[i - 2].Password : "";
            status.ForeColor = Color.DimGray;
            status.Text = isRouter
                ? L.T("填家裡的對外網址和連接埠，例如 myhome.tplinkdns.com:40009。路由器要先設好連接埠轉送（UDP）和 IP 與 MAC 綁定。", "Enter your home's public address and port, such as myhome.tplinkdns.com:40009. Set up UDP port forwarding and IP-MAC binding on the router first.")
                : i > 1
                ? L.T("會登入這台 Linux，由它在自己的網路裡送出喚醒訊號。它必須和要喚醒的電腦在同一個網段。不需要 root。", "Signs in to this Linux machine, which sends the wake signal on its own network. It must be on the same subnet as the PC. No root needed.")
                : L.T("只有這台電腦和要喚醒的電腦在同一個區域網路時才有用。", "Only works when this PC and the one to wake are on the same local network.");
        }

        void Say(string s, bool bad)
        {
            if (closed) return;
            try { BeginInvoke((MethodInvoker)delegate { status.ForeColor = bad ? Color.Firebrick : Color.DimGray; status.Text = s; }); } catch { }
        }

        void Go()
        {
            List<string> list = new List<string>();
            foreach (string p in macs.Text.Split(new char[] { ',', ';', '，', '、' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string m = Wake.CleanMac(p);
                if (m == null) { Say(L.T("網卡位址格式不對：", "Not a valid MAC address: ") + p.Trim(), true); return; }
                list.Add(m);
            }
            if (list.Count == 0) { Say(L.T("請先填網卡位址（連線過一次就會自動填好）。", "Enter the MAC address first (it is filled in after you have connected once)."), true); return; }
            SshSite site = via.SelectedIndex > 1 ? sites[via.SelectedIndex - 2] : null;
            string password = pw.Text, target = via.SelectedIndex == 1 ? router.Text.Trim() : null;
            if (target != null)
            {
                string h; int pt;
                if (!Wake.ParseRouter(target, out h, out pt)) { Say(L.T("路由器網址格式不對，例如 myhome.tplinkdns.com:40009", "Not a valid router address. Example: myhome.tplinkdns.com:40009"), true); return; }
            }
            WakeStore.Save(addr, string.Join(",", list.ToArray()), target != null ? RouterPrefix + target : site == null ? "" : Key(site));
            go.Enabled = false;
            Thread t = new Thread(delegate ()
            {
                try
                {
                    if (target != null)
                    {
                        Say(L.T("正在送到路由器…", "Sending to the router..."), false);
                        Wake.SendRouter(target, list);
                    }
                    else if (site == null)
                    {
                        if (Wake.SendLocal(list) == 0) throw new Exception(L.T("這台電腦目前沒有可以送出的網路。", "This PC has no network to send from."));
                    }
                    else SendVia(site, password, list);
                    WaitAwake();
                }
                catch (Exception ex)
                {
                    Say(ex is SshAuthenticationException ? L.T("Linux 登入失敗：帳號或密碼不對。", "Linux sign-in failed: wrong user name or password.") : ex.Message, true);
                }
                if (!closed) try { BeginInvoke((MethodInvoker)delegate { go.Enabled = true; }); } catch { }
            });
            t.IsBackground = true;
            t.Start();
        }

        void SendVia(SshSite site, string password, List<string> list)
        {
            VpnProfile vp = VpnStore.Find(site.Vpn);
            if (vp != null && !vp.Connected)
            {
                Say(L.T("正在連線 VPN…", "Connecting the VPN..."), false);
                string e = Vpn.Connect(vp);
                DateTime end = DateTime.UtcNow.AddMinutes(2);
                while (!closed && !vp.Connected && DateTime.UtcNow < end) Thread.Sleep(1000);
                if (!vp.Connected) throw new Exception(e ?? L.T("VPN 沒有連上。", "The VPN did not connect."));
            }
            Say(L.T("正在登入 ", "Signing in to ") + site.Host + "…", false);
            PasswordAuthenticationMethod pa = new PasswordAuthenticationMethod(site.User, password);
            KeyboardInteractiveAuthenticationMethod ka = new KeyboardInteractiveAuthenticationMethod(site.User);
            ka.AuthenticationPrompt += delegate (object o, AuthenticationPromptEventArgs e) { foreach (AuthenticationPrompt p in e.Prompts) p.Response = password; };
            ConnectionInfo info = new ConnectionInfo(site.Host, site.Port, site.User, pa, ka);
            info.Timeout = TimeSpan.FromSeconds(20);
            bool unknown = false;
            using (SshClient c = new SshClient(info))
            {
                // 只連已經確認過身分的主機：沒確認過就請使用者先用「Linux」連一次（那裡會顯示指紋）
                c.HostKeyReceived += delegate (object o, HostKeyEventArgs e)
                {
                    e.CanTrust = SshStore.KnownFingerprint(site.Host, site.Port, e.HostKeyName) == "SHA256:" + e.FingerPrintSHA256;
                    unknown = !e.CanTrust;
                };
                try { c.Connect(); }
                catch (Exception)
                {
                    if (unknown) throw new Exception(L.T("還沒確認過這台 Linux 的身分，或它的金鑰變了。請先從「Linux」分頁連線一次。", "This Linux machine's identity is not confirmed, or its key changed. Connect to it once from the Linux tab first."));
                    throw;
                }
                using (SshCommand cmd = c.CreateCommand(Wake.LinuxCommand(list)))
                {
                    cmd.CommandTimeout = TimeSpan.FromSeconds(20);
                    string r = cmd.Execute();
                    int i = r.IndexOf("SENT ", StringComparison.Ordinal);
                    int n = 0;
                    if (i < 0 || !int.TryParse(r.Substring(i + 5).Trim(), out n) || n == 0)
                        throw new Exception(L.T("Linux 沒有送出喚醒訊號：", "Linux did not send the wake signal: ") + (cmd.Error ?? "").Trim());
                }
            }
        }

        /// <summary>送出後等電腦的連接埠打開，最多 3 分鐘。</summary>
        void WaitAwake()
        {
            string host = addr; int port = Proto.DefaultPort;
            int c = addr.LastIndexOf(':');
            if (c > 0 && addr.IndexOf(':') == c) { host = addr.Substring(0, c); int.TryParse(addr.Substring(c + 1), out port); }
            DateTime start = DateTime.UtcNow;
            while (!closed && (DateTime.UtcNow - start).TotalMinutes < 3)
            {
                Say(L.T("已送出喚醒訊號，等電腦醒來…（", "Wake signal sent, waiting for the PC... (") + (int)(DateTime.UtcNow - start).TotalSeconds + L.T(" 秒）", " s)"), false);
                using (TcpClient t = new TcpClient())
                {
                    try
                    {
                        IAsyncResult ar = t.BeginConnect(host, port, null, null);
                        if (ar.AsyncWaitHandle.WaitOne(3000)) { t.EndConnect(ar); Say(L.T("電腦醒了，可以連線了。", "The PC is awake. You can connect now."), false); return; }
                    }
                    catch { }
                }
                Thread.Sleep(2000);
            }
            Say(L.T("等了 3 分鐘還是連不到。請確認電腦接著網路線和電源、BIOS 有開啟 Wake on LAN，而且和送出訊號的機器在同一個網段。",
                "Still unreachable after 3 minutes. Check that the PC has a network cable and power, Wake on LAN is on in the BIOS, and it is on the same subnet as the sender."), true);
        }
    }
}
