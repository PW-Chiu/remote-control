// 黑屏待命時有人喚醒電腦：用相機拍下使用者，透過 Telegram 機器人傳給你。
// 每進入一次黑屏待命只通知一次；設定（機器人金鑰）用 Windows DPAPI 加密存在 telegram.dat。
using System;
using System.Drawing;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace RemoteControl
{
    class TelegramSettings
    {
        public string Token = "";
        public string ChatId = "";
        public bool Photo = true;

        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("RemoteControl.Telegram");
        static string PathOf { get { return Path.Combine(HostProgram.Dir, "telegram.dat"); } }

        public bool Ready { get { return Token.Length > 0 && ChatId.Length > 0; } }

        public static TelegramSettings Load()
        {
            TelegramSettings s = new TelegramSettings();
            try
            {
                if (!File.Exists(PathOf)) return s;
                string[] v = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(PathOf), Entropy, DataProtectionScope.CurrentUser)).Split('\n');
                s.Token = v[0]; s.ChatId = v.Length > 1 ? v[1] : ""; s.Photo = v.Length < 3 || v[2] != "0";
            }
            catch (Exception ex) { Log.Write("Telegram 設定讀取失敗: " + ex.Message); }
            return s;
        }

        public void Save()
        {
            byte[] data = Encoding.UTF8.GetBytes(Token + "\n" + ChatId + "\n" + (Photo ? "1" : "0"));
            File.WriteAllBytes(PathOf, ProtectedData.Protect(data, Entropy, DataProtectionScope.CurrentUser));
        }

        public static void Delete() { try { File.Delete(PathOf); } catch { } }
    }

    static class TelegramApi
    {
        static TelegramApi() { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; }   // TLS 1.2

        static string Url(string token, string method) { return "https://api.telegram.org/bot" + token + "/" + method; }

        static string Post(HttpWebRequest req, byte[] body, string contentType)
        {
            req.Method = "POST";
            req.ContentType = contentType;
            req.Timeout = 30000;
            req.ContentLength = body.Length;
            using (Stream s = req.GetRequestStream()) s.Write(body, 0, body.Length);
            return Read(req);
        }

        static string Read(HttpWebRequest req)
        {
            try
            {
                using (WebResponse r = req.GetResponse())
                using (StreamReader sr = new StreamReader(r.GetResponseStream(), Encoding.UTF8)) return sr.ReadToEnd();
            }
            catch (WebException ex)
            {
                if (ex.Response != null)
                    using (StreamReader sr = new StreamReader(ex.Response.GetResponseStream(), Encoding.UTF8))
                    {
                        string body = sr.ReadToEnd();
                        Match m = Regex.Match(body, "\"description\":\"([^\"]*)\"");
                        throw new Exception("Telegram: " + (m.Success ? m.Groups[1].Value : ex.Message));
                    }
                throw new Exception(L.T("連不到 Telegram: ", "Cannot reach Telegram: ") + ex.Message);
            }
        }

        public static string Get(string token, string method)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(Url(token, method));
            req.Timeout = 20000;
            return Read(req);
        }

        /// <summary>回傳機器人的 @名稱。</summary>
        public static string BotName(string token)
        {
            Match m = Regex.Match(Get(token, "getMe"), "\"username\":\"([^\"]+)\"");
            if (!m.Success) throw new Exception(L.T("金鑰不正確", "Invalid bot token"));
            return m.Groups[1].Value;
        }

        /// <summary>找最近傳訊息給機器人的聊天室；沒有時回傳 null。</summary>
        public static string FindChat(string token)
        {
            MatchCollection ms = Regex.Matches(Get(token, "getUpdates"), "\"chat\":\\{\"id\":(-?\\d+)");
            return ms.Count > 0 ? ms[ms.Count - 1].Groups[1].Value : null;
        }

        public static void SendMessage(string token, string chat, string text)
        {
            string body = "chat_id=" + Uri.EscapeDataString(chat) + "&text=" + Uri.EscapeDataString(text);
            Post((HttpWebRequest)WebRequest.Create(Url(token, "sendMessage")), Encoding.UTF8.GetBytes(body), "application/x-www-form-urlencoded");
        }

        static string Json(string s)
        {
            StringBuilder sb = new StringBuilder("\"");
            foreach (char c in s)
            {
                if (c == '"' || c == '\\') sb.Append('\\').Append(c);
                else if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                else sb.Append(c);
            }
            return sb.Append('"').ToString();
        }

        /// <summary>傳多張照片（Telegram 相簿）；只有一張時改用 sendPhoto。</summary>
        public static void SendPhotos(string token, string chat, string caption, System.Collections.Generic.List<byte[]> jpegs)
        {
            if (jpegs.Count == 1) { SendPhoto(token, chat, caption, jpegs[0]); return; }
            string b = "----rc" + Guid.NewGuid().ToString("N");
            using (MemoryStream ms = new MemoryStream())
            {
                Action<string> w = delegate (string s) { byte[] x = Encoding.UTF8.GetBytes(s); ms.Write(x, 0, x.Length); };
                StringBuilder media = new StringBuilder("[");
                for (int i = 0; i < jpegs.Count; i++)
                {
                    if (i > 0) media.Append(',');
                    media.Append("{\"type\":\"photo\",\"media\":\"attach://p" + i + "\"");
                    if (i == 0) media.Append(",\"caption\":" + Json(caption));
                    media.Append('}');
                }
                media.Append(']');
                w("--" + b + "\r\nContent-Disposition: form-data; name=\"chat_id\"\r\n\r\n" + chat + "\r\n");
                w("--" + b + "\r\nContent-Disposition: form-data; name=\"media\"\r\n\r\n" + media + "\r\n");
                for (int i = 0; i < jpegs.Count; i++)
                {
                    w("--" + b + "\r\nContent-Disposition: form-data; name=\"p" + i + "\"; filename=\"p" + i + ".jpg\"\r\nContent-Type: image/jpeg\r\n\r\n");
                    ms.Write(jpegs[i], 0, jpegs[i].Length);
                    w("\r\n");
                }
                w("--" + b + "--\r\n");
                Post((HttpWebRequest)WebRequest.Create(Url(token, "sendMediaGroup")), ms.ToArray(), "multipart/form-data; boundary=" + b);
            }
        }

        public static void SendPhoto(string token, string chat, string caption, byte[] jpeg)
        {
            string b = "----rc" + Guid.NewGuid().ToString("N");
            using (MemoryStream ms = new MemoryStream())
            {
                Action<string> w = delegate (string s) { byte[] x = Encoding.UTF8.GetBytes(s); ms.Write(x, 0, x.Length); };
                w("--" + b + "\r\nContent-Disposition: form-data; name=\"chat_id\"\r\n\r\n" + chat + "\r\n");
                w("--" + b + "\r\nContent-Disposition: form-data; name=\"caption\"\r\n\r\n" + caption + "\r\n");
                w("--" + b + "\r\nContent-Disposition: form-data; name=\"photo\"; filename=\"photo.jpg\"\r\nContent-Type: image/jpeg\r\n\r\n");
                ms.Write(jpeg, 0, jpeg.Length);
                w("\r\n--" + b + "--\r\n");
                Post((HttpWebRequest)WebRequest.Create(Url(token, "sendPhoto")), ms.ToArray(), "multipart/form-data; boundary=" + b);
            }
        }
    }

    /// <summary>黑屏待命中被喚醒的通知。</summary>
    static class WakeNotifier
    {
        static int armed;

        /// <summary>進入黑屏待命時呼叫：下一次有人喚醒就通知（只通知一次）。</summary>
        public static void Arm()
        {
            if (TelegramSettings.Load().Ready) Interlocked.Exchange(ref armed, 1);
        }

        /// <summary>遠端連上時呼叫：是你自己回來了，不用通知。</summary>
        public static void Disarm() { Interlocked.Exchange(ref armed, 0); }

        /// <summary>黑屏待命中有人在本機按鍵或動滑鼠。</summary>
        public static void Woken()
        {
            if (Interlocked.Exchange(ref armed, 0) != 1) return;
            DateTime when = DateTime.Now;
            Thread t = new Thread(delegate () { Send(when, false, null); });
            t.IsBackground = true;
            t.Start();
        }

        /// <summary>送出通知（test = 設定視窗的測試）。回傳錯誤訊息，成功為 null。</summary>
        public static string Send(DateTime when, bool test, TelegramSettings s)
        {
            if (s == null) s = TelegramSettings.Load();
            if (!s.Ready) return L.T("還沒設定 Telegram", "Telegram is not set up");
            string caption = (test ? L.T("🔔 測試：", "🔔 Test: ") : "⚠️ ") + Environment.MachineName + L.T(" 在 ", " at ") + when.ToString("yyyy-MM-dd HH:mm:ss") +
                (test ? L.T(" 測試通知", " test notification") : L.T(" 被喚醒了（黑屏待命中有人動了鍵盤或滑鼠）", " was woken up (someone used the keyboard or mouse during black-screen standby)"));
            System.Collections.Generic.List<byte[]> photo = null;
            if (s.Photo)
            {
                // 一喚醒就馬上開相機連拍約 3 秒，分 3 段各挑最清晰的一張（人在動時也比較有機會拍清楚）
                try { photo = Camera.TakeBurst(3000, 3); Log.Write("相機連拍: " + Camera.LastStats); }
                catch (Exception ex) { caption += "\n" + L.T("（拍照失敗：", "(Camera failed: ") + ex.Message + L.T("）", ")"); }
            }
            // 網路可能剛恢復：失敗就隔一段時間再試
            int[] waits = { 0, 5, 15, 30, 60, 120 };
            string err = null;
            foreach (int wait in waits)
            {
                if (wait > 0) Thread.Sleep(wait * 1000);
                try
                {
                    if (photo != null && photo.Count > 1)
                    {
                        try { TelegramApi.SendPhotos(s.Token, s.ChatId, caption, photo); }
                        catch (Exception ex)
                        {
                            // 相簿傳送失敗（例如太大）：改傳一張
                            Log.Write("相簿傳送失敗，改傳單張: " + ex.Message);
                            photo = photo.GetRange(0, 1);
                            TelegramApi.SendPhoto(s.Token, s.ChatId, caption, photo[0]);
                        }
                    }
                    else if (photo != null) TelegramApi.SendPhoto(s.Token, s.ChatId, caption, photo[0]);
                    else TelegramApi.SendMessage(s.Token, s.ChatId, caption);
                    if (!test) Log.Write("已傳送喚醒通知到 Telegram" + (photo != null ? "（含相機照片）" : ""));
                    return null;
                }
                catch (Exception ex) { err = ex.Message; if (test) break; }
            }
            Log.Write("喚醒通知傳送失敗: " + err);
            return err;
        }
    }

    class TelegramForm : Form
    {
        protected override void OnLoad(EventArgs e) { Dpi.FitForm(this, new SizeF(10F, 20F)); base.OnLoad(e); }


        readonly TextBox token = new TextBox();
        readonly CheckBox show = new CheckBox();
        readonly CheckBox photo = new CheckBox();
        readonly Label status = new Label();
        readonly Button link = new Button(), test = new Button(), save = new Button(), off = new Button(), cancel = new Button();
        string chatId = "";

        public TelegramForm()
        {
            TelegramSettings s = TelegramSettings.Load();
            Text = L.T("喚醒通知（Telegram）", "Wake notification (Telegram)");
            Font = new Font("Microsoft JhengHei UI", 9.5f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            // 版面以開發機的字型大小設計：字型比較大的電腦（高 DPI、Windows 11 字型較寬）自動等比放大
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(520, 400);

            Label help = new Label();
            help.SetBounds(16, 12, 490, 150);
            help.Text =
                L.T("斷線後進入黑屏待命時，如果有人在這台電腦前按鍵盤或動滑鼠，\r\n", "If someone uses this PC's keyboard or mouse during black-screen standby, ") +
                L.T("就用相機連拍 3 張照片，透過 Telegram 機器人傳給你（每次黑屏只通知一次）。\r\n\r\n", "the camera takes 3 photos and your Telegram bot sends them to you (once per standby).\r\n\r\n") +
                L.T("1. 在 Telegram 搜尋 @BotFather，傳送 /newbot，照指示建立機器人。\r\n", "1. In Telegram, open @BotFather, send /newbot and follow the steps.\r\n") +
                L.T("2. 把 BotFather 給的金鑰（token）貼到下面。\r\n", "2. Paste the token from BotFather below.\r\n") +
                L.T("3. 在 Telegram 打開你的機器人，按「開始」（或傳任意訊息）。\r\n", "3. Open your bot in Telegram and press Start (or send any message).\r\n") +
                L.T("4. 按「連結機器人」，再按「測試」確認收得到。", "4. Click \"Link bot\", then \"Test\" to check that it works.");
            Controls.Add(help);

            Label tl = new Label(); tl.Text = L.T("機器人金鑰：", "Bot token:"); tl.SetBounds(16, 172, 100, 24);
            Controls.Add(tl);
            token.SetBounds(116, 170, 300, 26);
            token.UseSystemPasswordChar = true;
            token.Text = s.Token;
            Controls.Add(token);
            show.Text = L.T("顯示", "Show"); show.SetBounds(426, 172, 80, 24);
            show.CheckedChanged += delegate { token.UseSystemPasswordChar = !show.Checked; };
            Controls.Add(show);

            photo.Text = L.T("被喚醒時用相機拍照（相機燈會亮約 3 秒）", "Take photos when woken (camera light is on for about 3 s)");
            photo.SetBounds(16, 210, 480, 24);
            photo.Checked = s.Photo;
            Controls.Add(photo);

            status.SetBounds(16, 244, 490, 70);
            Controls.Add(status);

            link.Text = L.T("連結機器人", "Link bot"); link.SetBounds(16, 330, 110, 32);
            test.Text = L.T("測試", "Test"); test.SetBounds(134, 330, 80, 32);
            save.Text = L.T("儲存", "Save"); save.SetBounds(250, 330, 80, 32);
            off.Text = L.T("停用通知", "Turn off"); off.SetBounds(338, 330, 90, 32);
            cancel.Text = L.T("取消", "Cancel"); cancel.SetBounds(436, 330, 70, 32);
            foreach (Button b in new Button[] { link, test, save, off, cancel }) Controls.Add(b);
            cancel.Click += delegate { Close(); };
            CancelButton = cancel;

            chatId = s.ChatId;
            status.Text = s.Ready ? L.T("目前狀態：已啟用。", "Status: enabled.") : L.T("目前狀態：未設定。", "Status: not set up.");

            link.Click += delegate { Link(); };
            test.Click += delegate { Test(); };
            save.Click += delegate
            {
                if (token.Text.Trim().Length == 0 || chatId.Length == 0) { status.Text = L.T("請先按「連結機器人」。", "Click \"Link bot\" first."); return; }
                Current().Save();
                Log.Write("喚醒通知（Telegram）已啟用");
                Close();
            };
            off.Click += delegate
            {
                TelegramSettings.Delete();
                WakeNotifier.Disarm();
                Log.Write("喚醒通知（Telegram）已停用");
                Close();
            };
        }

        TelegramSettings Current()
        {
            TelegramSettings s = new TelegramSettings();
            s.Token = token.Text.Trim(); s.ChatId = chatId; s.Photo = photo.Checked;
            return s;
        }

        void Busy(bool b) { link.Enabled = test.Enabled = save.Enabled = off.Enabled = !b; UseWaitCursor = b; }

        void Link()
        {
            string tk = token.Text.Trim();
            if (tk.Length == 0) { status.Text = L.T("請先貼上機器人金鑰。", "Paste the bot token first."); return; }
            Busy(true); status.Text = L.T("連結中…", "Linking...");
            Thread t = new Thread(delegate ()
            {
                string msg;
                try
                {
                    string bot = TelegramApi.BotName(tk);
                    string chat = TelegramApi.FindChat(tk);
                    if (chat == null) msg = L.T("找到機器人 @", "Found bot @") + bot + L.T("，但還沒收到你的訊息：\r\n請在 Telegram 打開 @", ", but it has not received your message yet:\r\nOpen @") + bot + L.T(" 按「開始」或傳任意訊息，再按一次「連結機器人」。", " in Telegram, press Start or send any message, then click \"Link bot\" again.");
                    else
                    {
                        TelegramApi.SendMessage(tk, chat, L.T("✅ Remote Control（", "✅ Remote Control (") + Environment.MachineName + L.T("）已連結，之後被喚醒的通知會傳到這裡。", ") is linked. Wake notifications will be sent here."));
                        BeginInvoke((MethodInvoker)delegate { chatId = chat; });
                        msg = L.T("已連結 @", "Linked @") + bot + L.T("，Telegram 應該收到一則確認訊息。\r\n按「測試」試拍一張，沒問題就按「儲存」。", ". You should get a confirmation message in Telegram.\r\nClick \"Test\" to take test photos, then \"Save\".");
                    }
                }
                catch (Exception ex) { msg = L.T("連結失敗：", "Link failed: ") + ex.Message; }
                BeginInvoke((MethodInvoker)delegate { status.Text = msg; Busy(false); });
            });
            t.IsBackground = true; t.Start();
        }

        void Test()
        {
            if (chatId.Length == 0) { status.Text = L.T("請先按「連結機器人」。", "Click \"Link bot\" first."); return; }
            TelegramSettings s = Current();
            Busy(true); status.Text = s.Photo ? L.T("拍照並傳送中（相機燈會亮一下）…", "Taking photos and sending (camera light turns on)...") : L.T("傳送中…", "Sending...");
            Thread t = new Thread(delegate ()
            {
                string err = WakeNotifier.Send(DateTime.Now, true, s);
                string msg = err == null ? L.T("已傳送，請看 Telegram。沒問題就按「儲存」。", "Sent. Check Telegram, then click \"Save\".") : L.T("失敗：", "Failed: ") + err;
                BeginInvoke((MethodInvoker)delegate { status.Text = msg; Busy(false); });
            });
            t.IsBackground = true; t.Start();
        }
    }
}
