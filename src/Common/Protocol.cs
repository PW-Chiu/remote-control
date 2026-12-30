// 共用：協議常量、金鑰推導、加密通道 (C# 5, .NET Framework 4.7.2+)
using System;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace RemoteControl
{
    static class Proto
    {
        public const int DefaultPort = 5960;
        public const int DefaultIterations = 150000;
        public const int MaxMessage = 64 * 1024 * 1024;
        public static readonly byte[] Magic = Encoding.ASCII.GetBytes("RCv1");

        // Host -> Client
        public const byte ScreenInfo = 1;
        public const byte Frame = 2;
        public const byte ClipText = 3;
        public const byte PrivacyStatus = 4;   // bool on, string message
        public const byte CursorShape = 7;     // int hotX, hotY, w, h, int len + PNG（含透明）
        public const byte CursorPos = 8;       // int x, y, bool visible（游標由控制端自己畫）
        public const byte CaretPos = 6;       // int x, y, w, h：遠端正在輸入的位置（w=0 表示不知道）
        public const byte MicStatus = 5;       // bool ok, string message（遠端麥克風）
        public const byte CamStatus = 13;      // bool ok, string message（遠端攝影機）

        // Client -> Host
        public const byte Ack = 20;
        public const byte MouseMove = 21;
        public const byte MouseButton = 22;
        public const byte MouseWheel = 23;
        public const byte Key = 24;
        public const byte Settings = 25;       // int quality, bool privacy, bool screenOffOnExit
        public const byte ClipSet = 26;
        public const byte ClipGet = 27;
        public const byte MicData = 28;        // 原始 PCM：48kHz、16-bit、單聲道
        public const byte MicStop = 29;
        public const byte CamData = 38;        // JPEG：控制端的攝影機畫面（被控端當成一台攝影機，給會議軟體用）
        public const byte CamStop = 39;
        public const byte CaretWatch = 31;     // bool：網頁版鍵盤打開時要求回報游標（插入點）位置
        public const byte KeyText = 30;        // string：直接輸入文字（Unicode，網頁版打字用，不經過輸入法）

        public const byte NetNote = 32;        // string：控制端量到的網路狀況，寫進被控端的 network.log
        public const byte VideoStatus = 10;    // bool on, string 說明（顯示卡串流是否啟用、用哪個編碼器、或為什麼不能用）
        public const byte Sound = 12;          // int 取樣率, int len + PCM（16-bit 立體聲）, long 時間（ms，跟 Video 同一個時鐘）：遠端正在播放的聲音
        public const byte SoundWant = 35;      // bool：控制端要不要聽遠端的聲音
        public const byte Video = 11;          // int w, h, int len + H.264（Annex B）, long 擷取時間（ms，v1.6.2 起）：整個畫面
        public const byte SyncTest = 37;       // 控制端→被控端：開始同步測試（閃一下＋嗶一聲，12 次）。被控端→控制端：int x, y（方塊中心在畫面裡的位置）
        public const byte Smooth = 36;         // bool：控制端在看影片、先緩衝再播（被控端可以多送幾張在途中）
        public const byte VideoMode = 34;      // bool：控制端要不要顯示卡串流（控制端能解 H.264 才會送 true）
        public const byte ViewSize = 33;       // bool 自動配合解析度, int w, h：控制端顯示遠端畫面的區域（實際像素）；v2 起可再加 byte 方式（0 = 只換 1:1 剛好的，1 = 換成比例最接近的，可以縮放）

        // v2
        public const byte HostInfo = 14;       // 被控端→控制端：string 電腦名稱, string 網卡位址（逗號分隔，遠端喚醒用）, byte 旗標（1 = 可送 Ctrl+Alt+Del、登入前也能連；2 = 目前在登入前）
        public const byte Bye = 15;            // 被控端→控制端：byte（1 被另一台控制端接手、2 在被控端按了斷開）：不要自動重連
        public const byte ClipSync = 50;       // 雙向：byte 種類（1 文字 UTF-8、2 PNG）+ 內容：複製貼上自動同步
        public const byte ClipSyncWant = 51;   // 控制端→被控端：bool 要不要自動同步
        public const byte Command = 53;        // 控制端→被控端：byte（1 鎖定、2 Ctrl+Alt+Del、3 重新開機）
        public const byte Ping = 52;           // 控制端→被控端：long；被控端原樣送回（量連線延遲）

        static readonly RandomNumberGenerator rng = RandomNumberGenerator.Create();

        public static byte[] RandomBytes(int n)
        {
            byte[] b = new byte[n];
            lock (rng) rng.GetBytes(b);
            return b;
        }

        public static byte[] DeriveKey(string password, byte[] salt, int iterations)
        {
            using (Rfc2898DeriveBytes kdf = new Rfc2898DeriveBytes(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256))
                return kdf.GetBytes(32);
        }

        public static byte[] Hmac(byte[] key, string label, byte[] a, byte[] b)
        {
            using (HMACSHA256 h = new HMACSHA256(key))
            {
                byte[] l = Encoding.ASCII.GetBytes(label);
                h.TransformBlock(l, 0, l.Length, null, 0);
                h.TransformBlock(a, 0, a.Length, null, 0);
                h.TransformFinalBlock(b, 0, b.Length);
                return h.Hash;
            }
        }

        public static bool FixedEquals(byte[] a, int aOff, byte[] b, int len)
        {
            if (b.Length != len || a.Length - aOff < len) return false;
            int diff = 0;
            for (int i = 0; i < len; i++) diff |= a[aOff + i] ^ b[i];
            return diff == 0;
        }

        public static void ReadExact(Stream s, byte[] buf, int off, int count)
        {
            while (count > 0)
            {
                int n = s.Read(buf, off, count);
                if (n <= 0) throw new EndOfStreamException(L.T("連線已關閉", "Connection closed"));
                off += n; count -= n;
            }
        }

        public static byte[] ReadBytes(Stream s, int n)
        {
            byte[] b = new byte[n];
            ReadExact(s, b, 0, n);
            return b;
        }

        public static void PutBE(byte[] b, int off, int v)
        {
            b[off] = (byte)(v >> 24); b[off + 1] = (byte)(v >> 16); b[off + 2] = (byte)(v >> 8); b[off + 3] = (byte)v;
        }

        public static int GetBE(byte[] b, int off)
        {
            return (b[off] << 24) | (b[off + 1] << 16) | (b[off + 2] << 8) | b[off + 3];
        }
    }

    class AuthException : Exception
    {
        public AuthException(string msg) : base(msg) { }
    }

    /// <summary>
    /// 認證 + 加密通道。雙方都用密碼推匯出的金鑰 K 做挑戰/回應，
    /// 之後每則訊息都用 AES-256-CBC 加密 + HMAC-SHA256（含序號，防重放/篡改）。
    /// 密碼本身永遠不會在網路上傳送。
    /// </summary>
    /// <summary>一條傳訊息的連線：RCClient 用加密的 SecureChannel，網頁版用 WebSocket。</summary>
    interface IChannel : IDisposable
    {
        void Send(byte[] data);
        byte[] Receive();
    }

    sealed class SecureChannel : IChannel
    {
        readonly TcpClient tcp;
        readonly NetworkStream ns;
        readonly byte[] sendEnc, sendMac, recvEnc, recvMac;
        readonly Aes aesSend, aesRecv;
        readonly object sendLock = new object();
        long sendSeq, recvSeq;
        public long BytesSent, BytesReceived;

        SecureChannel(TcpClient tcp, NetworkStream ns, byte[] k, byte[] sn, byte[] cn, bool isServer)
        {
            this.tcp = tcp; this.ns = ns;
            byte[] encC2S = Proto.Hmac(k, "enc-c2s", sn, cn);
            byte[] macC2S = Proto.Hmac(k, "mac-c2s", sn, cn);
            byte[] encS2C = Proto.Hmac(k, "enc-s2c", sn, cn);
            byte[] macS2C = Proto.Hmac(k, "mac-s2c", sn, cn);
            if (isServer) { sendEnc = encS2C; sendMac = macS2C; recvEnc = encC2S; recvMac = macC2S; }
            else { sendEnc = encC2S; sendMac = macC2S; recvEnc = encS2C; recvMac = macS2C; }
            aesSend = new AesCryptoServiceProvider(); aesSend.Mode = CipherMode.CBC; aesSend.Padding = PaddingMode.PKCS7;
            aesRecv = new AesCryptoServiceProvider(); aesRecv.Mode = CipherMode.CBC; aesRecv.Padding = PaddingMode.PKCS7;
        }

        /// <summary>伺服端握手。密碼錯誤時回傳 null。</summary>
        public static SecureChannel ServerHandshake(TcpClient tcp, byte[] key, byte[] salt, int iterations)
        {
            NetworkStream ns = tcp.GetStream();
            byte[] sn = Proto.RandomBytes(16);
            byte[] hello = new byte[4 + 16 + 4 + 16];
            Buffer.BlockCopy(Proto.Magic, 0, hello, 0, 4);
            Buffer.BlockCopy(salt, 0, hello, 4, 16);
            Proto.PutBE(hello, 20, iterations);
            Buffer.BlockCopy(sn, 0, hello, 24, 16);
            ns.Write(hello, 0, hello.Length);

            byte[] reply = Proto.ReadBytes(ns, 16 + 32);
            byte[] cn = new byte[16];
            Buffer.BlockCopy(reply, 0, cn, 0, 16);
            if (!Proto.FixedEquals(reply, 16, Proto.Hmac(key, "auth-c", sn, cn), 32)) return null;

            byte[] proofS = Proto.Hmac(key, "auth-s", sn, cn);
            ns.Write(proofS, 0, proofS.Length);
            return new SecureChannel(tcp, ns, key, sn, cn, true);
        }

        public static SecureChannel ClientHandshake(TcpClient tcp, string password)
        {
            NetworkStream ns = tcp.GetStream();
            byte[] hello = Proto.ReadBytes(ns, 40);
            if (!Proto.FixedEquals(hello, 0, Proto.Magic, 4)) throw new IOException(L.T("對方不是 Remote Control 主機（或版本不符）", "The other side is not a Remote Control host (or the version does not match)"));
            byte[] salt = new byte[16]; Buffer.BlockCopy(hello, 4, salt, 0, 16);
            int iterations = Proto.GetBE(hello, 20);
            if (iterations < 10000 || iterations > 5000000) throw new IOException("主機參數異常");
            byte[] sn = new byte[16]; Buffer.BlockCopy(hello, 24, sn, 0, 16);

            byte[] key = Proto.DeriveKey(password, salt, iterations);
            byte[] cn = Proto.RandomBytes(16);
            byte[] proofC = Proto.Hmac(key, "auth-c", sn, cn);
            byte[] reply = new byte[48];
            Buffer.BlockCopy(cn, 0, reply, 0, 16);
            Buffer.BlockCopy(proofC, 0, reply, 16, 32);
            ns.Write(reply, 0, reply.Length);

            byte[] proofS;
            try { proofS = Proto.ReadBytes(ns, 32); }
            catch (IOException) { throw new AuthException(L.T("密碼錯誤（或此 IP 因多次輸錯被暫時封鎖）", "Wrong password (or this IP is temporarily blocked after too many attempts)")); }
            if (!Proto.FixedEquals(proofS, 0, Proto.Hmac(key, "auth-s", sn, cn), 32))
                throw new AuthException(L.T("主機身份驗證失敗，可能遭到中間人攻擊", "Host verification failed, possible man-in-the-middle attack"));
            return new SecureChannel(tcp, ns, key, sn, cn, false);
        }

        byte[] Mac(byte[] macKey, long seq, byte[] buf, int off, int len)
        {
            using (HMACSHA256 h = new HMACSHA256(macKey))
            {
                byte[] s = BitConverter.GetBytes(seq);
                h.TransformBlock(s, 0, 8, null, 0);
                h.TransformFinalBlock(buf, off, len);
                return h.Hash;
            }
        }

        public void Send(byte[] data)
        {
            lock (sendLock)
            {
                byte[] iv = Proto.RandomBytes(16);
                byte[] ct;
                using (ICryptoTransform enc = aesSend.CreateEncryptor(sendEnc, iv))
                    ct = enc.TransformFinalBlock(data, 0, data.Length);
                int body = 16 + ct.Length;
                byte[] packet = new byte[4 + body + 32];
                Proto.PutBE(packet, 0, body + 32);
                Buffer.BlockCopy(iv, 0, packet, 4, 16);
                Buffer.BlockCopy(ct, 0, packet, 20, ct.Length);
                byte[] mac = Mac(sendMac, sendSeq, packet, 4, body);
                Buffer.BlockCopy(mac, 0, packet, 4 + body, 32);
                ns.Write(packet, 0, packet.Length);
                sendSeq++;
                BytesSent += packet.Length;
            }
        }

        /// <summary>只由單一執行緒呼叫。</summary>
        public byte[] Receive()
        {
            byte[] hdr = Proto.ReadBytes(ns, 4);
            int total = Proto.GetBE(hdr, 0);
            if (total < 16 + 16 + 32 || total > Proto.MaxMessage) throw new IOException("封包長度異常");
            byte[] packet = Proto.ReadBytes(ns, total);
            int body = total - 32;
            if (!Proto.FixedEquals(packet, body, Mac(recvMac, recvSeq, packet, 0, body), 32))
                throw new IOException("封包驗證失敗");
            recvSeq++;
            BytesReceived += total + 4;
            byte[] iv = new byte[16];
            Buffer.BlockCopy(packet, 0, iv, 0, 16);
            using (ICryptoTransform dec = aesRecv.CreateDecryptor(recvEnc, iv))
                return dec.TransformFinalBlock(packet, 16, body - 16);
        }

        public void Dispose()
        {
            try { tcp.Close(); } catch { }
            try { aesSend.Dispose(); aesRecv.Dispose(); } catch { }
        }
    }

    static class Msg
    {
        public static byte[] Build(byte type, Action<BinaryWriter> body)
        {
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8))
            {
                w.Write(type);
                if (body != null) body(w);
                w.Flush();
                return ms.ToArray();
            }
        }

        public static BinaryReader Reader(byte[] m)
        {
            return new BinaryReader(new MemoryStream(m, 1, m.Length - 1, false), Encoding.UTF8);
        }
    }

    static class Dpi
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        public static void Enable()
        {
            try { if (SetProcessDpiAwarenessContext(new IntPtr(-4))) return; } catch { }
            try { SetProcessDPIAware(); } catch { }
        }

        /// <summary>
        /// 對話框版面以開發機的字型大小設計（AutoScaleDimensions）。字型比較大的電腦（高 DPI、Windows 11 字型較寬）
        /// 依實際字型大小等比放大，並移回螢幕中央。
        /// </summary>
        /// <summary>還有文字放不下（字型寬度和開發機不同）：再把整個視窗橫向／直向放大到放得下。</summary>
        static void FitText(System.Windows.Forms.Form f)
        {
            for (int pass = 0; pass < 3; pass++)
            {
                float kx = 1, ky = 1;
                foreach (System.Windows.Forms.Control c in f.Controls)
                {
                    if (!(c is System.Windows.Forms.Label || c is System.Windows.Forms.ButtonBase) || c.Text.Length == 0) continue;
                    bool wrap = c is System.Windows.Forms.Label && !c.AutoSize && (c.Text.Contains("\n") || c.Height > c.Font.Height * 1.8);
                    if (wrap)
                    {
                        int h = c.GetPreferredSize(new System.Drawing.Size(c.Width, 0)).Height;
                        if (h > c.Height) ky = Math.Max(ky, (h + 2f) / c.Height);
                        continue;
                    }
                    int pw = c.GetPreferredSize(System.Drawing.Size.Empty).Width;
                    float avail = c.AutoSize ? f.ClientSize.Width - c.Left - 8 : c.Width;
                    if (avail > 0 && pw > avail) kx = Math.Max(kx, (pw + 4f) / avail);
                }
                if (kx < 1.01f && ky < 1.01f) return;
                f.Scale(new System.Drawing.SizeF(Math.Min(kx, 1.6f), Math.Min(ky, 1.6f)));
            }
        }

        public static void FitForm(System.Windows.Forms.Form f, System.Drawing.SizeF want)
        {
            System.Drawing.SizeF cur;
            using (System.Windows.Forms.Form probe = new System.Windows.Forms.Form())
            {
                probe.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;
                probe.Font = f.Font;
                cur = probe.CurrentAutoScaleDimensions;
            }
            if (want.Width <= 0 || want.Height <= 0) return;
            float k = Math.Max(cur.Width / want.Width, cur.Height / want.Height);
            if (k >= 1.03f) f.Scale(new System.Drawing.SizeF(k, k));
            FitText(f);
            if (f.StartPosition == System.Windows.Forms.FormStartPosition.CenterScreen)
            {
                System.Drawing.Rectangle wa = System.Windows.Forms.Screen.FromControl(f).WorkingArea;
                f.Location = new System.Drawing.Point(wa.Left + Math.Max(0, (wa.Width - f.Width) / 2), wa.Top + Math.Max(0, (wa.Height - f.Height) / 2));
            }
        }
    }
}
