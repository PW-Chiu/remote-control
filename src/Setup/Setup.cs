// 一鍵安裝程式：RemoteControl-Setup.exe（裡面包含 RCHost、RCClient 與函式庫）
// 控制端裝到 %LOCALAPPDATA%\RemoteControl 並建立桌面 / 開始選單捷徑；
// 被控端（需要系統管理員權限）另外設定密碼、登入自動啟動、防火牆，跟 scripts\install-host.ps1 做的事一樣。
// 重新執行就是更新：保留原本的密碼與設定。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace RemoteControl
{
    static class SetupProgram
    {
        [STAThread]
        static int Main(string[] args)
        {
            if (Array.IndexOf(args, "--update") >= 0) return SilentUpdate.Run();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool client = true, host = false, auto = false;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--install" && i + 1 < args.Length)
                {
                    auto = true;
                    client = args[i + 1].Contains("client");
                    host = args[i + 1].Contains("host");
                }
            }
            Application.Run(new SetupForm(client, host, auto));
            return 0;
        }
    }

    /// <summary>
    /// 被控端自動更新用：RemoteControl-Setup.exe --update。不顯示任何視窗，
    /// 只更新這台已經裝好的部分（保留密碼與設定），結果寫在 host.log。
    /// 正在使用中的檔案（例如開著的 RCClient）先改名成 .old 再放新檔，下次開啟就是新版。
    /// </summary>
    static class SilentUpdate
    {
        static string dir;

        public static int Run()
        {
            // 測試用：裝到別的資料夾，且不結束、不啟動任何被控端
            string test = Environment.GetEnvironmentVariable("RC_UPDATE_TEST_DIR");
            bool testing = !string.IsNullOrEmpty(test);
            dir = testing ? test : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RemoteControl");
            string hostExe = Path.Combine(dir, "RCHost.exe");
            bool host = File.Exists(hostExe) && File.Exists(Path.Combine(dir, "host.ini"));
            bool client = File.Exists(Path.Combine(dir, "RCClient.exe"));
            bool stopped = false;
            try
            {
                Write("自動更新: 安裝程式 v" + AppVersion.Value + " 開始（" + (client ? "控制端 " : "") + (host ? "被控端" : "") + "）");
                if (host && !testing)
                {
                    foreach (Process p in Process.GetProcessesByName("RCHost"))
                    {
                        try
                        {
                            if (!string.Equals(p.MainModule.FileName, hostExe, StringComparison.OrdinalIgnoreCase)) continue;
                            p.Kill(); p.WaitForExit(5000); stopped = true;
                        }
                        catch { }
                    }
                    if (stopped) Thread.Sleep(800);
                }
                if (client) { Replace("RCClient.exe"); Replace("app.ico"); }
                if (host) { Replace("RCHost.exe"); Replace("xterm.js-LICENSE.txt"); }
                Replace("Renci.SshNet.dll");
                Replace("SSH.NET-LICENSE.txt");
                Replace("LICENSE.txt");
                if (stopped) RunWait(hostExe, "--restore-display");
                Write("自動更新: 完成，已更新到 v" + AppVersion.Value);
                return 0;
            }
            catch (Exception ex)
            {
                Write("自動更新: 失敗 " + ex.Message);
                return 1;
            }
            finally
            {
                // 不論成功與否都要讓被控端回來，不然就再也連不到這台
                if (host && !testing)
                {
                    try { Process.Start(hostExe); } catch (Exception ex) { Write("自動更新: 無法啟動被控端 " + ex.Message); }
                }
            }
        }

        static void Replace(string name)
        {
            string path = Path.Combine(dir, name), tmp = path + ".new", old = path + ".old";
            Exception last = null;
            for (int i = 0; i < 10; i++)
            {
                try
                {
                    using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
                    {
                        if (s == null) throw new Exception("missing resource " + name);
                        using (FileStream f = File.Create(tmp)) s.CopyTo(f);
                    }
                    if (File.Exists(path))
                    {
                        try { File.Delete(path); }
                        catch
                        {
                            // 使用中的檔案不能刪，但可以改名。上次改名的舊檔可能也還在使用中（舊版一直開著）：換一個名字
                            string o = old;
                            for (int k = 2; File.Exists(o); k++)
                            {
                                try { File.Delete(o); break; }
                                catch (IOException) { o = path + "." + k + ".old"; }
                                catch (UnauthorizedAccessException) { o = path + "." + k + ".old"; }
                                if (k > 50) throw new IOException("too many old copies of " + name);
                            }
                            File.Move(path, o);
                        }
                    }
                    File.Move(tmp, path);
                    return;
                }
                catch (IOException ex) { last = ex; Thread.Sleep(500); }
                catch (UnauthorizedAccessException ex) { last = ex; Thread.Sleep(500); }
            }
            try { File.Delete(tmp); } catch { }
            throw new Exception(name + ": " + last.Message);
        }

        static void RunWait(string file, string args)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(file, args);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                using (Process p = Process.Start(psi)) p.WaitForExit(30000);
            }
            catch { }
        }

        static void Write(string s)
        {
            try
            {
                File.AppendAllText(Path.Combine(dir, "host.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + s + "\r\n", System.Text.Encoding.UTF8);
            }
            catch { }
        }
    }

    class SetupForm : Form
    {
        const string Version = AppVersion.Value;
        readonly string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RemoteControl");
        readonly CheckBox cbClient = new CheckBox(), cbHost = new CheckBox();
        readonly Button go = new Button(), close = new Button(), openClient = new Button();
        readonly TextBox log = new TextBox();
        readonly Label note = new Label();
        readonly bool auto;

        static bool IsAdmin
        {
            get { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
        }

        public SetupForm(bool client, bool host, bool auto)
        {
            this.auto = auto;
            Text = L.T("Remote Control 安裝 ", "Remote Control Setup ") + "v" + Version;
            Font = new Font("Microsoft JhengHei UI", 9.5f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(560, 470);
            BackColor = Color.FromArgb(247, 246, 243);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            PictureBox logo = new PictureBox();
            logo.SetBounds(24, 22, 64, 64);
            logo.SizeMode = PictureBoxSizeMode.Zoom;
            try { using (Stream s = Res("app.ico")) logo.Image = new Icon(s, 64, 64).ToBitmap(); } catch { }
            Controls.Add(logo);

            Label title = new Label();
            title.Text = "Remote Control";
            title.Font = new Font(Font.FontFamily, 17f, FontStyle.Bold);
            title.ForeColor = Color.FromArgb(58, 62, 72);
            title.SetBounds(100, 24, 440, 36);
            Controls.Add(title);
            Label sub = new Label();
            sub.Text = L.T("遠端桌面・檔案傳輸・連 Linux（SSH）　v", "Remote desktop · file transfer · Linux (SSH)　v") + Version;
            sub.ForeColor = Color.FromArgb(110, 116, 128);
            sub.SetBounds(102, 62, 440, 22);
            Controls.Add(sub);

            bool hostInstalled = File.Exists(Path.Combine(dir, "RCHost.exe"));
            cbClient.Text = L.T("控制端：用這台電腦操作別台電腦、連 Linux", "Controller: use this PC to control other PCs and Linux");
            cbClient.Checked = client;
            cbClient.SetBounds(28, 104, 510, 26);
            Controls.Add(cbClient);
            cbHost.Text = L.T("被控端：讓別台電腦 / iPad 連進這台（需要系統管理員權限）", "Host: let other PCs / iPad connect to this PC (needs admin)");
            cbHost.Checked = auto ? host : (host || hostInstalled);
            cbHost.SetBounds(28, 134, 510, 26);
            Controls.Add(cbHost);

            note.ForeColor = Color.FromArgb(110, 116, 128);
            note.SetBounds(48, 162, 490, 40);
            note.Text = hostInstalled
                ? L.T("這台已經裝過被控端：會更新到新版，保留原本的密碼與設定。", "Host already installed here: it will be updated, keeping your password and settings.")
                : L.T("被控端第一次安裝時會請你設定連接埠與密碼。", "The first host install asks you to set a port and password.");
            Controls.Add(note);

            log.Multiline = true;
            log.ReadOnly = true;
            log.ScrollBars = ScrollBars.Vertical;
            log.BackColor = Color.White;
            log.SetBounds(28, 206, 504, 196);
            Controls.Add(log);

            go.Text = L.T("安裝", "Install");
            go.SetBounds(432, 418, 100, 34);
            go.Click += delegate { Start(); };
            Controls.Add(go);
            AcceptButton = go;

            openClient.Text = L.T("開啟控制端", "Open controller");
            openClient.SetBounds(300, 418, 124, 34);
            openClient.Visible = false;
            openClient.Click += delegate
            {
                try { Process.Start(Path.Combine(dir, "RCClient.exe")); } catch { }
                Close();
            };
            Controls.Add(openClient);

            close.Text = L.T("關閉", "Close");
            close.SetBounds(28, 418, 90, 34);
            close.Click += delegate { Close(); };
            Controls.Add(close);

            Shown += delegate { if (auto) Start(); };
        }

        void Log(string s)
        {
            if (InvokeRequired) { BeginInvoke(new Action<string>(Log), s); return; }
            log.AppendText(s + "\r\n");
        }

        void Start()
        {
            if (!cbClient.Checked && !cbHost.Checked)
            {
                MessageBox.Show(this, L.T("請至少勾選一項。", "Please choose at least one."), Text);
                return;
            }
            if (cbHost.Checked && !IsAdmin)
            {
                // 被控端要系統管理員權限：以系統管理員重新執行自己（會跳出 UAC 視窗）
                string what = (cbClient.Checked ? "client," : "") + "host";
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath, "--install " + what);
                    psi.Verb = "runas";
                    psi.UseShellExecute = true;
                    Process.Start(psi);
                    Close();
                }
                catch
                {
                    Log(L.T("沒有取得系統管理員權限，被控端無法安裝。", "Administrator rights were not granted; the host can't be installed."));
                }
                return;
            }
            go.Enabled = cbClient.Enabled = cbHost.Enabled = close.Enabled = false;
            bool c = cbClient.Checked, h = cbHost.Checked;
            Thread t = new Thread(delegate () { Run(c, h); });
            t.IsBackground = true;
            t.Start();
        }

        void Run(bool client, bool host)
        {
            bool ok = true;
            try
            {
                Directory.CreateDirectory(dir);
                if (client) InstallClient();
                if (host) InstallHost();
                Log("");
                Log(L.T("✔ 安裝完成", "✔ Done"));
                if (host) ShowAddress();
            }
            catch (Exception ex)
            {
                ok = false;
                Log("");
                Log(L.T("✘ 安裝失敗：", "✘ Failed: ") + ex.Message);
            }
            BeginInvoke(new Action(delegate
            {
                close.Enabled = true;
                go.Visible = !ok;
                go.Enabled = cbClient.Enabled = cbHost.Enabled = !ok;
                openClient.Visible = ok && client;
                if (ok && client) AcceptButton = openClient;
            }));
        }

        // ---------- 控制端 ----------
        void InstallClient()
        {
            Log(L.T("安裝控制端…", "Installing controller..."));
            string exe = Path.Combine(dir, "RCClient.exe");
            while (true)
            {
                bool running = false;
                foreach (Process p in Process.GetProcessesByName("RCClient"))
                {
                    try { if (string.Equals(p.MainModule.FileName, exe, StringComparison.OrdinalIgnoreCase)) running = true; }
                    catch { running = true; }
                }
                if (!running) break;
                DialogResult r = (DialogResult)Invoke(new Func<DialogResult>(delegate
                {
                    return MessageBox.Show(this, L.T("控制端（RCClient）正在執行，請先關掉它再按「重試」。", "The controller (RCClient) is running. Close it, then click Retry."),
                        Text, MessageBoxButtons.RetryCancel, MessageBoxIcon.Information);
                }));
                if (r != DialogResult.Retry) throw new Exception(L.T("控制端正在執行", "The controller is running"));
            }
            Extract("RCClient.exe");
            Extract("Renci.SshNet.dll");
            Extract("SSH.NET-LICENSE.txt");
            Extract("app.ico");
            Extract("LICENSE.txt");

            // 捷徑：已有指向這個程式的桌面捷徑就更新它，沒有就新增「Remote Control」
            string ico = Path.Combine(dir, "app.ico");
            string desk = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            bool found = false;
            try
            {
                foreach (string f in Directory.GetFiles(desk, "*.lnk"))
                {
                    if (string.Equals(LinkTarget(f), exe, StringComparison.OrdinalIgnoreCase)) { MakeLink(f, exe, ico); found = true; }
                }
            }
            catch { }
            if (!found) MakeLink(Path.Combine(desk, "Remote Control.lnk"), exe, ico);
            MakeLink(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Remote Control.lnk"), exe, ico);
            Log(L.T("  已建立桌面與開始選單捷徑", "  Desktop and Start menu shortcuts created"));
        }

        // ---------- 被控端 ----------
        void InstallHost()
        {
            Log(L.T("安裝被控端…", "Installing host..."));
            string exe = Path.Combine(dir, "RCHost.exe");
            bool wasRunning = false;
            foreach (Process p in Process.GetProcessesByName("RCHost"))
            {
                wasRunning = true;
                try { p.Kill(); p.WaitForExit(5000); } catch { }
            }
            if (wasRunning) Thread.Sleep(800);
            Extract("RCHost.exe");
            Extract("Renci.SshNet.dll");
            Extract("SSH.NET-LICENSE.txt");
            Extract("xterm.js-LICENSE.txt");
            Extract("LICENSE.txt");
            // 若剛才正在黑屏待命被結束，先還原螢幕顏色 / 亮度 / 游標
            if (wasRunning) RunWait(exe, "--restore-display");

            if (File.Exists(Path.Combine(dir, "host.ini")))
                Log(L.T("  保留原本的密碼與連接埠", "  Keeping your existing password and port"));
            else
            {
                Log(L.T("  請在跳出的視窗設定連接埠與密碼…", "  Set the port and password in the window..."));
                RunWait(exe, "--setup");
                if (!File.Exists(Path.Combine(dir, "host.ini"))) throw new Exception(L.T("沒有完成密碼設定", "The password setup was not completed"));
            }

            Log(L.T("  設定登入時自動啟動（系統管理員權限）", "  Autostart at sign-in (as administrator)"));
            RunWait(exe, "--autostart on");

            // 允許黑屏時把螢幕調成全黑（連開始選單也遮住）
            try
            {
                using (RegistryKey k = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ICM"))
                    k.SetValue("GdiIcmGammaRange", 256, RegistryValueKind.DWord);
            }
            catch { }

            Log(L.T("  新增 Windows 防火牆規則", "  Adding Windows Firewall rule"));
            RunWait("netsh", "advfirewall firewall delete rule name=\"RemoteControl Host\"");
            RunWait("netsh", "advfirewall firewall add rule name=\"RemoteControl Host\" dir=in action=allow protocol=TCP program=\"" + exe + "\" enable=yes");

            Log(L.T("  啟動被控端", "  Starting host"));
            Process.Start(exe);
            Thread.Sleep(1500);
        }

        void ShowAddress()
        {
            string port = "5960";
            try
            {
                foreach (string line in File.ReadAllLines(Path.Combine(dir, "host.ini")))
                    if (line.StartsWith("Port=")) port = line.Substring(5).Trim();
            }
            catch { }
            List<string> ts = new List<string>();
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    foreach (UnicastIPAddressInformation a in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (a.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        byte[] b = a.Address.GetAddressBytes();
                        if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) ts.Add(a.Address.ToString());
                    }
                }
            }
            catch { }
            int web = 5961;
            int pn;
            if (int.TryParse(port, out pn)) web = pn + 1;
            if (ts.Count > 0)
            {
                Log(L.T("別台電腦連線到：", "Connect from another PC to: ") + ts[0] + ":" + port);
                Log(L.T("iPad 用 Safari 打開：", "On the iPad, open in Safari: ") + "http://" + ts[0] + ":" + web);
            }
            else
            {
                Log(L.T("這台還沒有 Tailscale 位址：請安裝並登入 Tailscale（tailscale.com），", "No Tailscale address yet: install and sign in to Tailscale (tailscale.com),"));
                Log(L.T("之後用「這台的 Tailscale IP:", "then connect to \"<this PC's Tailscale IP>:") + port + L.T("」連線。", "\"."));
            }
            Log(L.T("第一次安裝被控端後請重新開機一次，黑屏才能完全遮住開始選單。", "After the first host install, restart once so the black screen fully covers the Start menu."));
        }

        // ---------- 工具 ----------
        static Stream Res(string name)
        {
            return Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
        }

        void Extract(string name)
        {
            string path = Path.Combine(dir, name);
            Exception last = null;
            for (int i = 0; i < 10; i++)
            {
                try
                {
                    using (Stream s = Res(name))
                    {
                        if (s == null) throw new Exception("missing resource " + name);
                        using (FileStream f = File.Create(path)) s.CopyTo(f);
                    }
                    return;
                }
                catch (IOException ex) { last = ex; Thread.Sleep(500); }
                catch (UnauthorizedAccessException ex) { last = ex; Thread.Sleep(500); }
            }
            throw new Exception(L.T("無法寫入 ", "Can't write ") + path + "：" + last.Message);
        }

        static void RunWait(string file, string args)
        {
            ProcessStartInfo psi = new ProcessStartInfo(file, args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            using (Process p = Process.Start(psi)) p.WaitForExit();
        }

        static object Shell()
        {
            return Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        }

        static string LinkTarget(string lnk)
        {
            object sh = Shell();
            object l = sh.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
            return (string)l.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, l, null);
        }

        static void MakeLink(string lnk, string target, string icon)
        {
            object sh = Shell();
            object l = sh.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
            Type t = l.GetType();
            t.InvokeMember("TargetPath", BindingFlags.SetProperty, null, l, new object[] { target });
            t.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, l, new object[] { Path.GetDirectoryName(target) });
            t.InvokeMember("IconLocation", BindingFlags.SetProperty, null, l, new object[] { icon + ",0" });
            t.InvokeMember("Description", BindingFlags.SetProperty, null, l, new object[] { "Remote Control" });
            t.InvokeMember("Save", BindingFlags.InvokeMethod, null, l, null);
        }
    }
}
