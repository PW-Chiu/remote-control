using System;
using System.IO;

namespace RemoteControl
{
    /// <summary>
    /// 同步測試：被控端在螢幕左上角閃一個白色方塊，同時嗶一聲；兩邊都用這裡的方法找出「閃」和「嗶」各在什麼時候，
    /// 就能算出聲音和畫面差多少毫秒。
    /// </summary>
    static class SyncProbe
    {
        public const int Box = 240;         // 方塊邊長（像素）
        public const int ToneHz = 1000;     // 嗶聲的頻率
        public const int Flashes = 12;      // 閃幾次（每秒一次）

        public static bool Lit(int argb)
        {
            return ((argb >> 16) & 255) > 180 && ((argb >> 8) & 255) > 180 && (argb & 255) > 180;
        }

        /// <summary>在 16 位元立體聲裡找嗶聲從第幾個取樣開始；沒有就回傳 -1。每 5 毫秒看一段：那一段大部分的能量都在 1000 Hz 才算。</summary>
        public static int BeepOnset(byte[] pcm, int rate)
        {
            int win = rate / 200, frames = pcm.Length / 4;
            if (win < 16) return -1;
            double c = 2 * Math.Cos(2 * Math.PI * ToneHz / rate);
            for (int s = 0; s + win <= frames; s += win)
            {
                double s1 = 0, s2 = 0, en = 0;
                for (int i = 0; i < win; i++)
                {
                    int o = (s + i) * 4;
                    double v = ((short)(pcm[o] | (pcm[o + 1] << 8)) + (short)(pcm[o + 2] | (pcm[o + 3] << 8))) / 65536.0;
                    double s0 = v + c * s1 - s2;
                    s2 = s1; s1 = s0;
                    en += v * v;
                }
                double tone = (s1 * s1 + s2 * s2 - c * s1 * s2) * 2 / win;
                if (en / win > 1e-6 && tone > en * 0.6) return s;
            }
            return -1;
        }

        /// <summary>一段嗶聲（WAV 檔的內容：48000 Hz、立體聲、16 位元）。</summary>
        public static byte[] BeepWav(int ms)
        {
            const int rate = 48000;
            int n = rate * ms / 1000;
            using (MemoryStream m = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(m))
            {
                w.Write(new char[] { 'R', 'I', 'F', 'F' }); w.Write(36 + n * 4); w.Write(new char[] { 'W', 'A', 'V', 'E', 'f', 'm', 't', ' ' });
                w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(rate); w.Write(rate * 4); w.Write((short)4); w.Write((short)16);
                w.Write(new char[] { 'd', 'a', 't', 'a' }); w.Write(n * 4);
                for (int i = 0; i < n; i++)
                {
                    short v = (short)(Math.Sin(2 * Math.PI * ToneHz * i / rate) * 16000);
                    w.Write(v); w.Write(v);
                }
                w.Flush();
                return m.ToArray();
            }
        }
    }
}
