// iPad 的麥克風和攝影機：瀏覽器只在 HTTPS 網頁上才允許使用，所以請這台電腦上的 Tailscale 幫網頁版加一個 HTTPS 網址
// （tailscale serve：憑證由 Tailscale 申請和更新，網址只有自己 Tailscale 網路裡的裝置開得了）。
// 這裡只在使用者從右下角選單按下去時才執行，會改這台電腦的 Tailscale 設定（可用 tailscale serve reset 還原）。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace RemoteControl
{
    static class HttpsSetup
    {
        const string AdminUrl = "https://login.tailscale.com/admin/dns";

        static string FindTailscale()
        {
            foreach (string v in new string[] { "ProgramW6432", "ProgramFiles", "ProgramFiles(x86)" })
            {
                string d = Environment.GetEnvironmentVariable(v);
                if (string.IsNullOrEmpty(d)) continue;
                string p = Path.Combine(d, "Tailscale", "tailscale.exe");
                if (File.Exists(p)) return p;
            }
            return null;
        }

        /// <summary>執行 tailscale 指令並收集輸出。超過時間就停掉（還沒開通時它會一直等）。</summary>
        static string Exec(string exe, string args, int ms, out bool timedOut)
        {
            StringBuilder sb = new StringBuilder();
            ProcessStartInfo psi = new ProcessStartInfo(exe, args);
            psi.UseShellExecute = false; psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8; psi.StandardErrorEncoding = Encoding.UTF8;
            using (Process p = new Process())
            {
                p.StartInfo = psi;
                DataReceivedEventHandler h = delegate (object s, DataReceivedEventArgs e) { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                p.OutputDataReceived += h; p.ErrorDataReceived += h;
                p.Start();
                p.BeginOutputReadLine(); p.BeginErrorReadLine();
                timedOut = !p.WaitForExit(ms);
                if (timedOut) { try { p.Kill(); } catch { } }
                else p.WaitForExit();
            }
            lock (sb) return sb.ToString().Trim();
        }

        /// <summary>這台電腦在 Tailscale 裡可以拿到憑證的名字（xxx.yyy.ts.net）；HTTPS 還沒開通時是 null。</summary>
        internal static string CertName(string statusJson)
        {
            try
            {
                Dictionary<string, object> d = new JavaScriptSerializer() { MaxJsonLength = 64 * 1024 * 1024 }.Deserialize<Dictionary<string, object>>(statusJson);
                object cd;
                if (!d.TryGetValue("CertDomains", out cd) || cd == null) return null;
                foreach (object o in (System.Collections.IEnumerable)cd)
                {
                    string s = o as string;
                    if (!string.IsNullOrEmpty(s)) return s.TrimEnd('.');
                }
            }
            catch { }
            return null;
        }

        public static void Run(int webPort)
        {
            if (MessageBox.Show(
                    L.T("iPad 的瀏覽器只在 HTTPS 網址上才允許使用麥克風和攝影機。\r\n\r\n按「確定」後，會請這台電腦的 Tailscale 幫網頁版加一個 HTTPS 網址。\r\n這個網址一樣只有你自己 Tailscale 網路裡的裝置開得了，原本的網址照常可用。\r\n\r\n要繼續嗎？",
                        "The iPad browser only allows the microphone and camera on an HTTPS address.\r\n\r\nPress OK to ask Tailscale on this PC to add an HTTPS address for the web client.\r\nIt is still reachable only from devices in your own Tailscale network, and the existing address keeps working.\r\n\r\nContinue?"),
                    "Remote Control", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
            Thread t = new Thread(delegate () { try { Work(webPort); } catch (Exception ex) { MessageBox.Show(ex.Message, "Remote Control"); } });
            t.SetApartmentState(ApartmentState.STA);      // 要用剪貼簿
            t.IsBackground = true;
            t.Start();
        }

        static void Work(int webPort)
        {
            string exe = FindTailscale();
            if (exe == null)
            {
                MessageBox.Show(L.T("這台電腦找不到 Tailscale。", "Tailscale was not found on this PC."), "Remote Control", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            bool late;
            string name = CertName(Exec(exe, "status --json", 10000, out late));
            if (name == null)
            {
                if (MessageBox.Show(
                        L.T("你的 Tailscale 網路還沒開啟 HTTPS 憑證，這要到 Tailscale 的管理網頁開一次：\r\n\r\n1. 開啟 " + AdminUrl + "\r\n2. 在最下面的「HTTPS Certificates」按「Enable HTTPS」\r\n3. 回來再選一次這個選單\r\n\r\n（開啟後，這台電腦的名稱會出現在公開的憑證紀錄裡，這是 HTTPS 憑證的正常現象。）\r\n\r\n要現在打開管理網頁嗎？",
                            "HTTPS certificates are not enabled for your Tailscale network yet. Enable them once in the Tailscale admin page:\r\n\r\n1. Open " + AdminUrl + "\r\n2. Under \"HTTPS Certificates\" at the bottom, press \"Enable HTTPS\"\r\n3. Come back and choose this menu item again\r\n\r\n(Once enabled, this PC's name appears in the public certificate log. That is normal for HTTPS certificates.)\r\n\r\nOpen the admin page now?"),
                        "Remote Control", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                    try { Process.Start(AdminUrl); } catch { }
                return;
            }
            string target = "127.0.0.1:" + webPort;
            string outp = Exec(exe, "serve --bg --yes --https=443 http://" + target, 25000, out late);
            string st = Exec(exe, "serve status", 10000, out late);
            if (st.IndexOf(target, StringComparison.OrdinalIgnoreCase) < 0)
            {
                Log.Write("HTTPS 設定沒有成功: " + outp.Replace("\r\n", " | "));
                MessageBox.Show(L.T("Tailscale 沒有設定成功。它的回應是：\r\n\r\n", "Tailscale did not complete the setup. It answered:\r\n\r\n") + (outp.Length > 0 ? outp : L.T("（沒有回應）", "(no answer)")),
                    "Remote Control", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string url = "https://" + name + "/";
            try { Clipboard.SetText(url); } catch { }
            Log.Write("網頁版的 HTTPS 網址已啟用");
            MessageBox.Show(
                L.T("好了。請在 iPad 用這個網址開啟（已複製到剪貼簿）：\r\n\r\n" + url + "\r\n\r\n第一次開啟要等幾秒，Tailscale 在申請憑證。\r\n如果之前把舊網址加到 iPad 主畫面，請用新網址重新加一次；麥克風和攝影機只有從新網址開才能用。",
                    "Done. Open this address on the iPad (copied to the clipboard):\r\n\r\n" + url + "\r\n\r\nThe first load takes a few seconds while Tailscale requests the certificate.\r\nIf the old address is on the iPad home screen, add the new one again; the microphone and camera only work from the new address."),
                "Remote Control", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}
