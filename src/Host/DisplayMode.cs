// 自動配合解析度：控制端勾選後，被控端有能在控制端畫面 1:1 顯示的解析度時，連線期間暫時換成它，
// 讓遠端畫面不必縮小顯示（文字最清楚）；斷線、取消勾選或被控端結束時改回原本的解析度。
// iPad 等平板用「配合比例」：螢幕比例跟平板差很多時（例如 21:9 的寬螢幕在 4:3 左右的 iPad 上只佔一小條），
// 換成比例最接近平板的解析度（會縮放，但畫面大很多）；差不多的就不換。
// 只做「暫時」的變更（不寫進 Windows 設定），萬一被控端當掉，重新啟動或重新開機都會恢復。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace RemoteControl
{
    static class DisplayMode
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
            public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
            public int dmFields;
            public int dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
            public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
            public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool EnumDisplaySettings(string device, int mode, ref DEVMODE dm);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int ChangeDisplaySettingsEx(string device, ref DEVMODE dm, IntPtr hwnd, int flags, IntPtr param);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "ChangeDisplaySettingsEx")]
        static extern int ResetDisplaySettings(string device, IntPtr dm, IntPtr hwnd, int flags, IntPtr param);

        const int ENUM_CURRENT_SETTINGS = -1, ENUM_REGISTRY_SETTINGS = -2;
        const int DM_BITSPERPEL = 0x40000, DM_PELSWIDTH = 0x80000, DM_PELSHEIGHT = 0x100000, DM_DISPLAYFREQUENCY = 0x400000;
        const int CDS_TEST = 2;

        static readonly object l = new object();
        static string changedDevice;     // 目前被我們改過的螢幕；null = 沒改
        static Size lastTarget;

        /// <summary>萬一上次被控端在改過解析度時當掉：記錄檔（恢復時用）。</summary>
        static string Marker { get { return Path.Combine(HostProgram.Dir, "display-changed"); } }

        public struct Mode { public int W, H, Hz; public override string ToString() { return W + "x" + H + "@" + Hz; } }

        /// <summary>
        /// 從可用的解析度中挑能在控制端 1:1 顯示的（target = 控制端顯示遠端畫面的區域，實際像素）。
        /// 要放大或縮小才放得進去的都不選：放大會糊，視窗大小一變又要換一次。沒有剛好的就維持原本的解析度。
        /// </summary>
        public static Mode Pick(List<Mode> modes, Mode native, int tw, int th)
        {
            Mode best = native;
            double bestScore = 0;
            foreach (Mode m in modes)
            {
                if (m.W > native.W || m.H > native.H || m.W < 1024 || m.H < 600) continue;
                double s = Math.Min((double)tw / m.W, (double)th / m.H);
                if (Math.Abs(s - 1) > 0.001) continue;
                double score = (double)m.W * m.H / ((double)tw * th);   // 填滿多少；黑邊太大的不要
                if (score < 0.85) continue;
                if (m.Hz != native.Hz) score -= 0.001;     // 同樣大小時優先保持原本的更新率
                if (score > bestScore) { bestScore = score; best = m; }
            }
            return best;
        }

        /// <summary>同樣大小時：原本的更新率最好，其次越高越好。</summary>
        static int HzScore(Mode m, Mode native) { return (m.Hz == native.Hz ? 10000 : 0) + m.Hz; }

        /// <summary>遠端畫面縮放後佔控制端畫面多少（0～1）。</summary>
        static double Fill(Mode m, int tw, int th)
        {
            double s = Math.Min((double)tw / m.W, (double)th / m.H);
            return s * m.W * s * m.H / ((double)tw * th);
        }

        /// <summary>
        /// 配合比例：挑縮放後最能填滿控制端畫面的解析度。比原本多填滿至少 10% 才換（比例差不多就不動）；
        /// 一樣滿的挑像素多的（比較清楚），但不超過原本的解析度，也不少於原本像素的一半。
        /// </summary>
        public static Mode PickFit(List<Mode> modes, Mode native, int tw, int th)
        {
            double need = Fill(native, tw, th) + 0.10, maxF = 0;
            List<Mode> ok = new List<Mode>();
            foreach (Mode m in modes)
            {
                if (m.W > native.W || m.H > native.H || m.W < 1024 || m.H < 720) continue;
                if ((long)m.W * m.H * 2 < (long)native.W * native.H) continue;     // 像素少於原本一半：字太糊，寧可不換
                double f = Fill(m, tw, th);
                if (f < need) continue;
                ok.Add(m); maxF = Math.Max(maxF, f);
            }
            Mode best = native; bool found = false;
            foreach (Mode m in ok)
            {
                if (Fill(m, tw, th) < maxF - 0.02) continue;
                long px = (long)m.W * m.H, bp = (long)best.W * best.H;
                if (!found || px > bp || (px == bp && HzScore(m, native) > HzScore(best, native)))
                { best = m; found = true; }
            }
            return best;
        }

        static List<Mode> Modes(string device, out Mode native)
        {
            DEVMODE cur = New();
            EnumDisplaySettings(device, ENUM_REGISTRY_SETTINGS, ref cur);
            native = new Mode { W = cur.dmPelsWidth, H = cur.dmPelsHeight, Hz = cur.dmDisplayFrequency };
            List<Mode> list = new List<Mode>();
            DEVMODE dm = New();
            for (int i = 0; EnumDisplaySettings(device, i, ref dm); i++)
            {
                if (dm.dmBitsPerPel == 32 && dm.dmDisplayOrientation == 0)
                    list.Add(new Mode { W = dm.dmPelsWidth, H = dm.dmPelsHeight, Hz = dm.dmDisplayFrequency });
                dm = New();
            }
            return list;
        }

        static DEVMODE New()
        {
            DEVMODE d = new DEVMODE();
            d.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
            return d;
        }

        /// <summary>控制端畫面大小改變（或取消勾選時 enable = false）。在背景執行緒呼叫。</summary>
        public static void Match(bool enable, int tw, int th, bool fit)
        {
            lock (l)
            {
                if (!enable || tw <= 0 || th <= 0) { RestoreLocked("控制端取消自動配合解析度"); return; }
                if (Screen.AllScreens.Length != 1)
                {
                    if (lastTarget.IsEmpty) Log.Write("自動配合解析度：這台接了 " + Screen.AllScreens.Length + " 個螢幕，不調整");
                    lastTarget = new Size(tw, th);
                    return;
                }
                lastTarget = new Size(tw, th);
                string dev = Screen.PrimaryScreen.DeviceName;
                Mode native;
                List<Mode> modes = Modes(dev, out native);
                Mode want = fit ? PickFit(modes, native, tw, th) : Pick(modes, native, tw, th);
                DEVMODE now = New();
                EnumDisplaySettings(dev, ENUM_CURRENT_SETTINGS, ref now);
                if (now.dmPelsWidth == want.W && now.dmPelsHeight == want.H) return;
                if (want.W == native.W && want.H == native.H)
                {
                    RestoreLocked("原本的解析度最適合");
                    return;
                }
                DEVMODE dm = New();
                dm.dmPelsWidth = want.W; dm.dmPelsHeight = want.H; dm.dmBitsPerPel = 32; dm.dmDisplayFrequency = want.Hz;
                dm.dmFields = DM_PELSWIDTH | DM_PELSHEIGHT | DM_BITSPERPEL | DM_DISPLAYFREQUENCY;
                if (ChangeDisplaySettingsEx(dev, ref dm, IntPtr.Zero, CDS_TEST, IntPtr.Zero) != 0)
                {
                    Log.Write("自動配合解析度：" + want + " 不能用");
                    return;
                }
                try { File.WriteAllText(Marker, dev); } catch { }
                int r = ChangeDisplaySettingsEx(dev, ref dm, IntPtr.Zero, 0, IntPtr.Zero);   // 0 = 暫時變更，不寫進設定
                if (r == 0)
                {
                    changedDevice = dev;
                    Log.Write("自動配合解析度：控制端畫面 " + tw + "x" + th + "，螢幕改成 " + want + "（原本 " + native + "）");
                }
                else
                {
                    Log.Write("自動配合解析度：改成 " + want + " 失敗（" + r + "）");
                    if (changedDevice == null) try { File.Delete(Marker); } catch { }
                }
            }
        }

        /// <summary>斷線、結束被控端時：改回原本的解析度。</summary>
        public static void Restore(string why)
        {
            lock (l) RestoreLocked(why);
        }

        static void RestoreLocked(string why)
        {
            lastTarget = Size.Empty;
            if (changedDevice == null) return;
            int r = ResetDisplaySettings(changedDevice, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero);
            Log.Write("自動配合解析度：改回原本的解析度（" + why + (r == 0 ? "" : "，結果 " + r) + "）");
            changedDevice = null;
            try { File.Delete(Marker); } catch { }
        }

        /// <summary>被控端啟動時：上次改過解析度卻沒改回來（當掉、被結束），現在改回來。</summary>
        public static void RestoreAfterCrash()
        {
            try
            {
                if (!File.Exists(Marker)) return;
                string dev = File.ReadAllText(Marker).Trim();
                File.Delete(Marker);
                if (dev.Length == 0) return;
                int r = ResetDisplaySettings(dev, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero);
                Log.Write("自動配合解析度：上次沒有改回解析度，已恢復（" + r + "）");
            }
            catch { }
        }
    }
}
