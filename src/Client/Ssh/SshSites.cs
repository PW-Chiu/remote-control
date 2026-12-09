using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace RemoteControl
{
    /// <summary>一個 Linux 連線設定。密碼（若選擇記住）用 Windows DPAPI 加密，只有這個 Windows 帳號解得開。</summary>
    class SshSite
    {
        public string Name = "", Host = "", User = "";
        public int Port = 22;
        public string EncPassword = "";   // DPAPI 加密後的 Base64，空字串 = 不記住
        /// <summary>連線前要先連上的 VPN（VPN 設定裡的名稱）；空字串 = 不需要 VPN。</summary>
        public string Vpn = DefaultVpn();
        /// <summary>這台主機的連線都結束後，自動中斷由本程式連上的 VPN。</summary>
        public bool VpnAutoOff = true;

        static string DefaultVpn()
        {
            List<VpnProfile> v = VpnStore.Load();
            return v.Count == 1 ? v[0].Name : "";
        }

        public string Label
        {
            get
            {
                if (Host.Trim().Length == 0 && Name.Trim().Length == 0) return L.T("（新連線）", "(new session)");
                string target = User + "@" + Host + (Port != 22 ? ":" + Port : "");
                return Name.Trim().Length > 0 && Name.Trim() != target ? Name.Trim() + "  (" + target + ")" : target;
            }
        }
        public override string ToString() { return Label; }

        public string Password
        {
            get
            {
                if (EncPassword.Length == 0) return "";
                try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(EncPassword), Entropy, DataProtectionScope.CurrentUser)); }
                catch { return ""; }
            }
            set
            {
                EncPassword = string.IsNullOrEmpty(value) ? "" :
                    Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.CurrentUser));
            }
        }
        static readonly byte[] Entropy = Encoding.ASCII.GetBytes("RemoteControl.Ssh");
    }

    static class SshStore
    {
        static string Dir
        {
            get
            {
                string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RemoteControl");
                Directory.CreateDirectory(d);
                return d;
            }
        }
        static string SitesPath { get { return Path.Combine(Dir, "ssh-sites.txt"); } }
        static string KnownPath { get { return Path.Combine(Dir, "ssh-known-hosts.txt"); } }

        // 一行一個：名稱 \t 主機 \t 埠 \t 帳號 \t 加密密碼
        public static List<SshSite> Load()
        {
            List<SshSite> list = new List<SshSite>();
            try
            {
                foreach (string line in File.ReadAllLines(SitesPath, Encoding.UTF8))
                {
                    string[] f = line.Split('\t');
                    if (f.Length < 4) continue;
                    SshSite s = new SshSite();
                    s.Name = f[0]; s.Host = f[1]; int.TryParse(f[2], out s.Port); if (s.Port <= 0) s.Port = 22;
                    s.User = f[3]; s.EncPassword = f.Length > 4 ? f[4] : "";
                    if (f.Length > 5)
                    {
                        // 舊版存的是 1 / 0（需要 FortiClient）；新版存 VPN 設定的名稱
                        if (f[5] == "1") s.Vpn = LegacyVpn();
                        else if (f[5] == "0") s.Vpn = "";
                        else s.Vpn = f[5];
                    }
                    if (f.Length > 6) s.VpnAutoOff = f[6] != "0";
                    if (s.Host.Length > 0) list.Add(s);
                }
            }
            catch { }
            return list;
        }

        public static void Save(List<SshSite> list)
        {
            List<string> lines = new List<string>();
            foreach (SshSite s in list)
                lines.Add(Clean(s.Name) + "\t" + Clean(s.Host) + "\t" + s.Port + "\t" + Clean(s.User) + "\t" + s.EncPassword + "\t" + Clean(s.Vpn) + "\t" + (s.VpnAutoOff ? "1" : "0"));
            try { File.WriteAllLines(SitesPath, lines.ToArray(), Encoding.UTF8); } catch { }
        }
        static string LegacyVpn()
        {
            List<VpnProfile> v = VpnStore.Load();
            foreach (VpnProfile p in v) if (p.Kind == "forti") return p.Name;
            return v.Count > 0 ? v[0].Name : "";
        }

        static string Clean(string s) { return (s ?? "").Replace("\t", " ").Replace("\r", "").Replace("\n", "").Trim(); }

        /// <summary>已信任的主機金鑰指紋：「主機:埠 \t 類型 \t SHA256 指紋」。回傳 null = 還沒記錄過。</summary>
        public static string KnownFingerprint(string host, int port, string type)
        {
            try
            {
                foreach (string line in File.ReadAllLines(KnownPath, Encoding.UTF8))
                {
                    string[] f = line.Split('\t');
                    if (f.Length >= 3 && f[0] == host.ToLowerInvariant() + ":" + port && f[1] == type) return f[2];
                }
            }
            catch { }
            return null;
        }

        public static void Remember(string host, int port, string type, string fp)
        {
            List<string> keep = new List<string>();
            string key = host.ToLowerInvariant() + ":" + port;
            try { foreach (string line in File.ReadAllLines(KnownPath, Encoding.UTF8)) { string[] f = line.Split('\t'); if (!(f.Length >= 2 && f[0] == key && f[1] == type)) keep.Add(line); } } catch { }
            keep.Add(key + "\t" + type + "\t" + fp);
            try { File.WriteAllLines(KnownPath, keep.ToArray(), Encoding.UTF8); } catch { }
        }
    }
}
