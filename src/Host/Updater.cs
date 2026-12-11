// 自動更新：被控端每 6 小時看一次 GitHub 上的最新版。有新版就下載安裝程式與簽章檔，
// 用內建的公鑰驗證（私鑰只在發佈者的電腦上，見 tools\sign-release.ps1），
// 驗證通過後等到沒有人連線時，以 --update 模式安靜地安裝並重新啟動被控端。
// 在系統匣選單可以關閉自動更新（會建立 autoupdate-off 檔），或立即檢查。
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace RemoteControl
{
    static class Updater
    {
        public static string ApiUrl = "https://api.github.com/repos/PW-Chiu/remote-control/releases/latest";
        const string SetupName = "RemoteControl-Setup.exe";
        const string PublicKey = "<RSAKeyValue><Modulus>pm/uJXo7UfnJXNoxrHSQfYdb4uVk/a7ULAbazD1AWZDj0p1/cyw4iAJRTgBQ46jqyEEHgwrO97kw8qgkUN4/4rs1aYefxfV5c6ARldeTa3fn+U8P0dTQjVHKaAYPWWZls7VTZRTrGSPk6DgBCbc9cKjtWzwmqc78eRmTPwaXNAZnM8uKowivwwGW9rMSs7LDWmCyU4FddB2fGQmVS2B+dUMY625ZuRczmDeVyzE0bKbJGXL2JmoEwHz44NlwDgDv95CEq6yr3sKtUBJVnbZfdFpMpQ+BJVTxanq9oF6KyJJ7pANi2Of1JdJCpCHMlWiouWmvB3BNCPfB/UWkskSMLNiInC3VsVPm+v9jqQxChN5c0tkLzPJKRgRJwZ458oplgtVQfGp0YrL1aWfFHbZ3N2CORr/0Mf7lmTpBgCIYHN393cK9+aZtV+s0YYveuLi2PZtYmgWW09beTVBAZkktWagYIPoSPKiUpGwtyGzvTWLKwC1OjXYoMmHfqgsO5EmR</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>";
        const long MaxSetupBytes = 64L * 1024 * 1024;

        public static string Dir = AppDomain.CurrentDomain.BaseDirectory;
        static string OffFlag { get { return Path.Combine(Dir, "autoupdate-off"); } }
        static string Folder { get { return Path.Combine(Dir, "update"); } }
        /// <summary>被控端剛才在黑屏待命時被更新：新版啟動後要回到黑屏。</summary>
        public static string ResumeStandbyFlag { get { return Path.Combine(Dir, "resume-standby"); } }

        /// <summary>測試用：不真的執行安裝程式。</summary>
        public static bool DryRun;
        /// <summary>現在能不能安裝（沒有人連線）。</summary>
        public static Func<bool> CanInstall = delegate { return true; };
        /// <summary>安裝前呼叫，回傳 true 表示目前在黑屏待命。</summary>
        public static Func<bool> InStandby = delegate { return false; };

        static Timer timer;
        static int busy;
        static DateTime lastCheck = DateTime.MinValue;
        static string ready;          // 已下載並驗證過的安裝程式
        static Version readyVer;
        static string status = "";

        public static string Status { get { return status; } }

        public static Version Current
        {
            get { return Norm(new Version(AppVersion.Value)); }
        }

        public static bool Enabled
        {
            get { return !File.Exists(OffFlag); }
            set
            {
                try
                {
                    if (value) File.Delete(OffFlag);
                    else File.WriteAllText(OffFlag, "Remote Control: automatic updates are off\r\n");
                }
                catch (Exception ex) { Log.Write("自動更新設定失敗: " + ex.Message); }
            }
        }

        /// <summary>被控端啟動後呼叫：3 分鐘後第一次檢查，之後每 30 分鐘看一次（最多每 6 小時連一次 GitHub）。</summary>
        public static void Start()
        {
            timer = new Timer(delegate { Tick(false, null); }, null, 3 * 60 * 1000, 30 * 60 * 1000);
        }

        /// <summary>系統匣「立即檢查更新」：檢查完呼叫 done(結果文字)。</summary>
        public static void CheckNow(Action<string> done)
        {
            ThreadPool.QueueUserWorkItem(delegate { Tick(true, done); });
        }

        static void Tick(bool manual, Action<string> done)
        {
            if (Interlocked.CompareExchange(ref busy, 1, 0) != 0)
            {
                if (done != null) done(L.T("正在檢查更新，請稍候", "Already checking for updates"));
                return;
            }
            try
            {
                if (!manual && !Enabled) return;
                if (ready == null)
                {
                    Cleanup();
                    if (manual || (DateTime.UtcNow - lastCheck).TotalHours >= 6)
                    {
                        lastCheck = DateTime.UtcNow;
                        Check();
                    }
                }
                if (ready != null) TryInstall();
            }
            catch (Exception ex)
            {
                status = L.T("檢查更新失敗：", "Update check failed: ") + ex.Message;
                Log.Write("自動更新: 檢查失敗 " + ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref busy, 0);
                if (done != null) done(status);
            }
        }

        static void Check()
        {
            Dictionary<string, object> rel = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(
                Encoding.UTF8.GetString(Download(ApiUrl, 4 * 1024 * 1024)));
            object tagObj;
            string tag = rel.TryGetValue("tag_name", out tagObj) ? tagObj as string : null;
            Version v = ParseTag(tag);
            if (v == null) throw new Exception("tag " + tag);
            if (v <= Current)
            {
                status = L.T("已是最新版 v", "Up to date: v") + Current.ToString(3);
                return;
            }
            string exeUrl = null, sigUrl = null;
            object assets;
            if (rel.TryGetValue("assets", out assets) && assets is IEnumerable)
            {
                foreach (object o in (IEnumerable)assets)
                {
                    Dictionary<string, object> a = o as Dictionary<string, object>;
                    if (a == null) continue;
                    object n, u;
                    if (!a.TryGetValue("name", out n) || !a.TryGetValue("browser_download_url", out u)) continue;
                    if ((n as string) == SetupName) exeUrl = u as string;
                    else if ((n as string) == SetupName + ".sig") sigUrl = u as string;
                }
            }
            if (exeUrl == null || sigUrl == null)
            {
                status = L.T("v" + v.ToString(3) + " 沒有簽章檔，不會自動安裝", "v" + v.ToString(3) + " has no signature; not installing");
                Log.Write("自動更新: v" + v.ToString(3) + " 沒有安裝程式或簽章檔，略過");
                return;
            }
            Log.Write("自動更新: 發現 v" + v.ToString(3) + "，下載中");
            byte[] sig = Convert.FromBase64String(Encoding.ASCII.GetString(Download(sigUrl, 16 * 1024)).Trim());
            byte[] data = Download(exeUrl, MaxSetupBytes);
            if (!Verify(data, v, sig))
            {
                status = L.T("v" + v.ToString(3) + " 簽章不符，已略過", "v" + v.ToString(3) + " signature mismatch; skipped");
                Log.Write("自動更新: v" + v.ToString(3) + " 簽章驗證失敗，不安裝");
                return;
            }
            Directory.CreateDirectory(Folder);
            string path = Path.Combine(Folder, SetupName);
            File.WriteAllBytes(path, data);
            ready = path;
            readyVer = v;
            readySig = sig;
            status = L.T("已下載 v" + v.ToString(3) + "，沒有人連線時自動安裝", "Downloaded v" + v.ToString(3) + "; installs when nobody is connected");
            Log.Write("自動更新: v" + v.ToString(3) + " 簽章正確，已下載");
        }

        static void TryInstall()
        {
            if (!CanInstall())
            {
                status = L.T("已下載 v" + readyVer.ToString(3) + "，等連線結束後自動安裝", "Downloaded v" + readyVer.ToString(3) + "; installs after the session ends");
                return;
            }
            // 再驗證一次：下載後到安裝前檔案不能被換掉
            byte[] data = File.ReadAllBytes(ready);
            string sigNote = null;
            if (!VerifyFile(data, readyVer, out sigNote))
            {
                Log.Write("自動更新: 安裝前驗證失敗 " + sigNote);
                ready = null;
                return;
            }
            Log.Write("自動更新: 開始安裝 v" + readyVer.ToString(3) + "（目前 v" + Current.ToString(3) + "）");
            status = L.T("正在安裝 v", "Installing v") + readyVer.ToString(3);
            if (DryRun) { ready = null; return; }
            if (InStandby())
            {
                try { File.WriteAllText(ResumeStandbyFlag, DateTime.Now.ToString("s")); } catch { }
            }
            ProcessStartInfo psi = new ProcessStartInfo(ready, "--update");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.WorkingDirectory = Folder;
            Process.Start(psi);
            // 安裝程式會結束這個被控端、換掉檔案、再啟動新版
        }

        // 下載後保留驗證用的簽章，安裝前再驗一次
        static byte[] readySig;

        static bool VerifyFile(byte[] data, Version v, out string note)
        {
            note = null;
            if (readySig != null && Verify(data, v, readySig)) return true;
            note = "簽章不符";
            return false;
        }

        /// <summary>簽章內容 = "RemoteControl-Setup 版本" 的 UTF-8 + 安裝程式的 SHA-256。</summary>
        public static bool Verify(byte[] data, Version v, byte[] sig)
        {
            byte[] head = Encoding.UTF8.GetBytes("RemoteControl-Setup " + Norm(v).ToString(3));
            byte[] hash;
            using (SHA256 sha = SHA256.Create()) hash = sha.ComputeHash(data);
            byte[] msg = new byte[head.Length + hash.Length];
            Buffer.BlockCopy(head, 0, msg, 0, head.Length);
            Buffer.BlockCopy(hash, 0, msg, head.Length, hash.Length);
            bool ok;
            using (RSACryptoServiceProvider rsa = new RSACryptoServiceProvider())
            {
                rsa.PersistKeyInCsp = false;
                rsa.FromXmlString(PublicKey);
                try { ok = rsa.VerifyData(msg, "SHA256", sig); }
                catch (CryptographicException) { ok = false; }
            }
            return ok;
        }

        public static Version ParseTag(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return null;
            string s = tag.TrimStart('v', 'V');
            Version v;
            if (!Version.TryParse(s, out v)) return null;
            return Norm(v);
        }

        static Version Norm(Version v)
        {
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }

        static byte[] Download(string url, long max)
        {
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;   // TLS 1.2
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "RemoteControl-Updater";
            req.Accept = url.Contains("api.github.com") ? "application/vnd.github+json" : "*/*";
            req.Timeout = 30000;
            req.ReadWriteTimeout = 60000;
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (Stream s = resp.GetResponseStream())
            using (MemoryStream ms = new MemoryStream())
            {
                byte[] buf = new byte[81920];
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    ms.Write(buf, 0, n);
                    if (ms.Length > max) throw new Exception("too large: " + url);
                }
                return ms.ToArray();
            }
        }

        /// <summary>刪掉上次更新留下的檔案（被換掉而還在使用中的舊檔會留到下次）。</summary>
        static void Cleanup()
        {
            try
            {
                if (Directory.Exists(Folder))
                    foreach (string f in Directory.GetFiles(Folder)) { try { File.Delete(f); } catch { } }
                foreach (string f in Directory.GetFiles(Dir, "*.old"))
                {
                    if (f.EndsWith(".log.old", StringComparison.OrdinalIgnoreCase)) continue;
                    try { File.Delete(f); } catch { }
                }
            }
            catch { }
        }
    }
}
