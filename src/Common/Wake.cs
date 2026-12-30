// 遠端喚醒（Wake-on-LAN）：對睡眠或關機中的電腦送「魔術封包」，網卡收到後把電腦叫醒。
// 封包只能在同一個區域網路裡廣播，所以要由那個網路裡一台開著的機器來送：
//   - 這台電腦自己（在同一個網路時）
//   - 一台可以用 SSH 登入的 Linux（一般帳號就可以，不需要 root）
//   - 家裡的路由器：在路由器設好「連接埠轉送」和「IP 與 MAC 綁定」後，從外面送到路由器的網址，由它轉給電腦
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace RemoteControl
{
    static class Wake
    {
        /// <summary>整理成 12 個大寫十六進位字元；格式不對回傳 null。</summary>
        public static string CleanMac(string s)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char c in (s ?? "").Trim().ToUpperInvariant())
            {
                if (c == ':' || c == '-' || c == '.' || c == ' ') continue;
                if (!((c >= '0' && c <= '9') || (c >= 'A' && c <= 'F'))) return null;
                sb.Append(c);
            }
            string m = sb.ToString();
            return m.Length == 12 && m != "000000000000" && m != "FFFFFFFFFFFF" ? m : null;
        }

        /// <summary>魔術封包：6 個 FF，接著網卡位址重複 16 次。</summary>
        public static byte[] Packet(string mac)
        {
            string m = CleanMac(mac);
            if (m == null) throw new ArgumentException("MAC");
            byte[] p = new byte[102];
            for (int i = 0; i < 6; i++) p[i] = 0xFF;
            for (int i = 6; i < p.Length; i++) p[i] = Convert.ToByte(m.Substring((i % 6) * 2, 2), 16);
            return p;
        }

        /// <summary>這台電腦的實體網卡（有線在前）。虛擬網卡、VPN 叫不醒電腦，不列入。</summary>
        public static List<string> LocalMacs()
        {
            List<string> wired = new List<string>(), wifi = new List<string>();
            try
            {
                foreach (NetworkInterface n in NetworkInterface.GetAllNetworkInterfaces())
                {
                    bool eth = n.NetworkInterfaceType == NetworkInterfaceType.Ethernet || n.NetworkInterfaceType == NetworkInterfaceType.GigabitEthernet;
                    if (!eth && n.NetworkInterfaceType != NetworkInterfaceType.Wireless80211) continue;
                    string d = n.Description.ToLowerInvariant();
                    if (d.Contains("virtual") || d.Contains("hyper-v") || d.Contains("vmware") || d.Contains("tap-") || d.Contains("wintun") ||
                        d.Contains("tailscale") || d.Contains("wireguard") || d.Contains("fortinet") || d.Contains("bluetooth") || d.Contains("vpn")) continue;
                    string m = CleanMac(n.GetPhysicalAddress().ToString());
                    if (m == null || wired.Contains(m) || wifi.Contains(m)) continue;
                    (eth ? wired : wifi).Add(m);
                }
            }
            catch { }
            wired.AddRange(wifi);
            return wired;
        }

        static IPAddress Broadcast(IPAddress ip, IPAddress mask)
        {
            byte[] a = ip.GetAddressBytes(), m = mask.GetAddressBytes();
            for (int i = 0; i < 4; i++) a[i] = (byte)(a[i] | ~m[i]);
            return new IPAddress(a);
        }

        /// <summary>從這台電腦的每個區域網路送出。回傳從幾個網路送出去（0 = 都沒送成）。</summary>
        public static int SendLocal(IEnumerable<string> macs)
        {
            int ok = 0;
            foreach (NetworkInterface n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (UnicastIPAddressInformation u in n.GetIPProperties().UnicastAddresses)
                {
                    if (u.Address.AddressFamily != AddressFamily.InterNetwork || u.IPv4Mask == null || u.IPv4Mask.Equals(IPAddress.Broadcast)) continue;
                    try
                    {
                        using (UdpClient c = new UdpClient(new IPEndPoint(u.Address, 0)))
                        {
                            c.EnableBroadcast = true;
                            foreach (string mac in macs)
                            {
                                byte[] p = Packet(mac);
                                for (int i = 0; i < 3; i++) c.Send(p, p.Length, new IPEndPoint(Broadcast(u.Address, u.IPv4Mask), 9));
                            }
                        }
                        ok++;
                    }
                    catch { }
                }
            }
            return ok;
        }

        /// <summary>「網址:埠」拆開；沒寫埠用 9。格式不對回傳 false。</summary>
        public static bool ParseRouter(string s, out string host, out int port)
        {
            host = (s ?? "").Trim(); port = 9;
            if (host.StartsWith("udp://", StringComparison.OrdinalIgnoreCase)) host = host.Substring(6);
            host = host.TrimEnd('/');
            int c = host.LastIndexOf(':');
            if (c > 0 && host.IndexOf(':') == c)
            {
                if (!int.TryParse(host.Substring(c + 1), out port) || port < 1 || port > 65535) return false;
                host = host.Substring(0, c);
            }
            if (host.Length == 0 || host.Length > 253) return false;
            foreach (char ch in host) if (!(char.IsLetterOrDigit(ch) || ch == '.' || ch == '-')) return false;
            return true;
        }

        /// <summary>送到路由器的網址和埠，由路由器轉送給電腦。回傳送到的 IP。</summary>
        public static IPAddress SendRouter(string target, IEnumerable<string> macs)
        {
            string host; int port;
            if (!ParseRouter(target, out host, out port)) throw new ArgumentException("router");
            IPAddress ip = null;
            foreach (IPAddress a in Dns.GetHostAddresses(host)) if (a.AddressFamily == AddressFamily.InterNetwork) { ip = a; break; }
            if (ip == null) throw new Exception(L.T("找不到這個網址：", "Cannot find this address: ") + host);
            using (UdpClient c = new UdpClient(AddressFamily.InterNetwork))
            {
                foreach (string mac in macs)
                {
                    byte[] p = Packet(mac);
                    for (int i = 0; i < 3; i++) c.Send(p, p.Length, new IPEndPoint(ip, port));
                }
            }
            return ip;
        }

        /// <summary>
        /// 在 Linux 上執行的指令：從每個網路介面廣播魔術封包。只用 python3 內建的功能，不用安裝、不用 root。
        /// 網卡位址先經過 CleanMac，只會有十六進位字元，不會混進別的指令。成功時最後一行是 SENT 加數量。
        /// </summary>
        public static string LinuxCommand(IEnumerable<string> macs)
        {
            List<string> clean = new List<string>();
            foreach (string m in macs) { string c = CleanMac(m); if (c != null) clean.Add(c); }
            if (clean.Count == 0) throw new ArgumentException("MAC");
            string py =
                "import socket,subprocess,re\n" +
                "b=set([\"255.255.255.255\"])\n" +
                "try:\n" +
                "    o=subprocess.check_output([\"ip\",\"-o\",\"-4\",\"addr\"]).decode()\n" +
                "    b.update(re.findall(r\"brd ([0-9.]+)\",o))\n" +
                "except Exception: pass\n" +
                "s=socket.socket(socket.AF_INET,socket.SOCK_DGRAM)\n" +
                "s.setsockopt(socket.SOL_SOCKET,socket.SO_BROADCAST,1)\n" +
                "n=0\n" +
                "for m in \"" + string.Join(",", clean.ToArray()) + "\".split(\",\"):\n" +
                "    p=b\"\\xff\"*6+bytes.fromhex(m)*16\n" +
                "    for a in b:\n" +
                "        for i in range(3):\n" +
                "            try:\n" +
                "                s.sendto(p,(a,9)); n+=1\n" +
                "            except OSError: pass\n" +
                "print(\"SENT\",n)\n";
            // 用 base64 傳，不受遠端 shell 種類（bash、tcsh…）的引號規則影響
            return "echo " + Convert.ToBase64String(Encoding.ASCII.GetBytes(py)) + " | base64 -d | python3 -";
        }
    }
}
