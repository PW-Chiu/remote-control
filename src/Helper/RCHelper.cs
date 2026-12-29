// RCHelper：以「系統 (SYSTEM)」權限在使用者的桌面工作站執行的小幫手。
// RCHost（系統管理員）在需要時啟動它。它負責 UAC 的「安全桌面」—— 那是一個隔離的桌面，
// 連系統管理員程式都抓不到畫面、送不了滑鼠鍵盤，只有系統權限 + 切到那個桌面的執行緒才可以。
//
// 平常待命；偵測到輸入桌面不是「Default」（代表 UAC 視窗出現）時：
//   1. 把工作執行緒切到那個桌面（擷取和送輸入都要在那個桌面上做）
//   2. 擷取整個虛擬桌面，寫進共用記憶體（RCHost 讀出來照常編碼送給遠端）
//   3. 從管線收 RCHost 轉來的滑鼠鍵盤，送進安全桌面
// 回到 Default 後通知 RCHost 切回它自己的擷取。
//
// 單獨編成 RCHelper.exe，包在 RCHost.exe 裡，用到時才解開。不需要安裝、不留背景服務。
using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace RemoteControlHelper
{
    static class Program
    {
        // 共用記憶體：要跟 src\Host\SecureDesktop.cs 一致
        const string MapName = "Local\\RemoteControlDesk";
        const int Magic = 0x4B534544;   // "DESK"
        const int Header = 32;          // [0]識別碼 [4]序號(奇數=正在寫) [8]寬 [12]高 [16]最後更新(UTC ticks)
        const int MaxW = 4096, MaxH = 2160, MaxBytes = MaxW * MaxH * 4;

        static NamedPipeClientStream pipe;
        static BinaryWriter pout;
        static readonly object pipeLock = new object();
        static MemoryMappedFile map;
        static MemoryMappedViewAccessor view;
        static IntPtr basePtr;
        static int seq;
        static volatile bool running = true;
        static volatile bool secure;    // 目前在安全桌面
        static string logPath;

        static void Log(string s)
        {
            try { if (logPath != null) File.AppendAllText(logPath, DateTime.Now.ToString("HH:mm:ss.fff ") + s + "\r\n"); } catch { }
        }

        static int Main(string[] args)
        {
            logPath = Environment.GetEnvironmentVariable("RCHELPER_LOG");
            if (logPath == null && args.Length >= 1 && args[0] == "--pipe")
            {
                try
                {
                    logPath = Path.Combine(Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location), "RCHelper.log");
                    if (File.Exists(logPath) && new FileInfo(logPath).Length > 512 * 1024) File.Delete(logPath);
                }
                catch { logPath = null; }
            }
            try { if (!SetProcessDpiAwarenessContext(new IntPtr(-4))) SetProcessDPIAware(); } catch { try { SetProcessDPIAware(); } catch { } }
            try
            {
                if (args.Length >= 1 && args[0] == "--selftest") return SelfTest();
                if (args.Length < 2 || args[0] != "--pipe") { Log("用法: RCHelper --pipe <名稱>"); return 2; }
                bool test = Array.IndexOf(args, "test") >= 0;
                Run(args[1], test);
                return 0;
            }
            catch (Exception ex) { Log("結束於例外: " + ex); return 1; }
        }

        static volatile bool testMode;
        static void Run(string pipeName, bool test)
        {
            testMode = test;
            Log("啟動，身分 " + WindowsIdentityName() + "，連線管線 " + pipeName + (test ? "（測試模式）" : ""));
            pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            pipe.Connect(10000);
            pout = new BinaryWriter(pipe);
            OpenMap();

            // 收 RCHost 的輸入指令
            Thread rx = new Thread(InputLoop);
            rx.IsBackground = true;
            rx.Start();

            IntPtr lastDesk = IntPtr.Zero;
            byte[] buf = new byte[MaxBytes];
            while (running && pipe.IsConnected)
            {
                string name = testMode ? "TestSecure" : InputDesktopName();
                bool nowSecure = testMode || (name != null && !name.Equals("Default", StringComparison.OrdinalIgnoreCase));
                if (nowSecure != secure)
                {
                    secure = nowSecure;
                    Log(secure ? "進入安全桌面: " + name : "回到一般桌面");
                    SendStatus(secure);
                    if (!secure) { if (lastDesk != IntPtr.Zero) { CloseDesktop(lastDesk); lastDesk = IntPtr.Zero; } }
                }
                if (secure && testMode)
                {
                    WriteSyntheticFrame(buf);
                    Thread.Sleep(60);
                    continue;
                }
                if (secure)
                {
                    // 切到目前的輸入桌面（擷取與送輸入都要在這個桌面上）
                    IntPtr d = OpenInputDesktop(0, false, GENERIC_ALL);
                    if (d != IntPtr.Zero)
                    {
                        SetThreadDesktop(d);
                        if (lastDesk != IntPtr.Zero && lastDesk != d) CloseDesktop(lastDesk);
                        lastDesk = d;
                    }
                    CaptureToMap(buf);
                    Thread.Sleep(60);       // 安全桌面不太會動，約每秒 16 張就夠
                }
                else Thread.Sleep(150);
            }
            Log("主迴圈結束");
        }

        // ---------- 擷取 ----------
        static int capW, capH;
        static IntPtr memDc, memBmp, screenDc;

        static void CaptureToMap(byte[] buf)
        {
            int vx = GetSystemMetrics(SM_XVIRTUALSCREEN), vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
            int w = GetSystemMetrics(SM_CXVIRTUALSCREEN), h = GetSystemMetrics(SM_CYVIRTUALSCREEN);
            if (w < 1 || h < 1 || (long)w * h * 4 > MaxBytes) return;
            if (screenDc == IntPtr.Zero) screenDc = CreateDC("DISPLAY", null, null, IntPtr.Zero);
            if (memDc == IntPtr.Zero) memDc = CreateCompatibleDC(screenDc);
            if (memBmp == IntPtr.Zero || w != capW || h != capH)
            {
                if (memBmp != IntPtr.Zero) DeleteObject(memBmp);
                memBmp = CreateCompatibleBitmap(screenDc, w, h);
                capW = w; capH = h;
            }
            IntPtr old = SelectObject(memDc, memBmp);
            bool ok = BitBlt(memDc, 0, 0, w, h, screenDc, vx, vy, SRCCOPY | CAPTUREBLT);
            BITMAPINFO bi = new BITMAPINFO();
            bi.biSize = 40; bi.biWidth = w; bi.biHeight = -h; bi.biPlanes = 1; bi.biBitCount = 32; bi.biCompression = 0;
            int got = ok ? GetDIBits(memDc, memBmp, 0, (uint)h, buf, ref bi, 0) : 0;
            SelectObject(memDc, old);
            if (got <= 0) { Log("擷取失敗 (BitBlt " + ok + ", GetDIBits " + got + ")"); return;  }
            WriteFrame(buf, w, h);
        }

        static void WriteSyntheticFrame(byte[] buf)
        {
            int w = GetSystemMetrics(SM_CXVIRTUALSCREEN), h = GetSystemMetrics(SM_CYVIRTUALSCREEN);
            if (w < 1 || h < 1 || (long)w * h * 4 > buf.Length) return;
            for (int y = 0; y < h; y++)
            {
                int o = y * w * 4;
                for (int x = 0; x < w; x++, o += 4) { buf[o] = 0x40; buf[o + 1] = (byte)y; buf[o + 2] = (byte)x; buf[o + 3] = 255; }
            }
            WriteFrame(buf, w, h);
        }

        static void WriteFrame(byte[] buf, int w, int h)
        {
            int bytes = w * h * 4;
            Marshal.WriteInt32(basePtr, 4, ++seq | 1);                 // 奇數：正在寫
            Marshal.WriteInt32(basePtr, 8, w);
            Marshal.WriteInt32(basePtr, 12, h);
            Marshal.Copy(buf, 0, (IntPtr)(basePtr.ToInt64() + Header), bytes);
            Marshal.WriteInt64(basePtr, 16, DateTime.UtcNow.Ticks);
            Marshal.WriteInt32(basePtr, 4, seq + 1 & ~1);              // 偶數：寫好了
            seq++;
            Marshal.WriteInt32(basePtr, 0, Magic);
        }

        static void OpenMap()
        {
            map = MemoryMappedFile.OpenExisting(MapName, MemoryMappedFileRights.ReadWrite);
            view = map.CreateViewAccessor(0, Header + MaxBytes, MemoryMappedFileAccess.ReadWrite);
            basePtr = view.SafeMemoryMappedViewHandle.DangerousGetHandle();
            Log("已開啟共用記憶體");
        }

        // ---------- 輸入 ----------
        static void InputLoop()
        {
            try
            {
                BinaryReader r = new BinaryReader(pipe);
                while (running && pipe.IsConnected)
                {
                    byte op = r.ReadByte();
                    if (!testMode && op != (byte)'X') AttachInput();
                    switch ((char)op)
                    {
                        case 'M': { int x = r.ReadInt32(), y = r.ReadInt32(); if (testMode) Log("IN M " + x + " " + y); else MouseMove(x, y); break; }
                        case 'B': { byte b = r.ReadByte(); bool dn = r.ReadByte() != 0; int x = r.ReadInt32(), y = r.ReadInt32(); if (testMode) Log("IN B " + b + " " + (dn ? 1 : 0) + " " + x + " " + y); else { MouseMove(x, y); MouseButton(b, dn); } break; }
                        case 'W': { int d = r.ReadInt32(); bool hor = r.ReadByte() != 0; if (testMode) Log("IN W " + d + " " + (hor ? 1 : 0)); else MouseWheel(d, hor); break; }
                        case 'K': { ushort vk = r.ReadUInt16(); bool dn = r.ReadByte() != 0; bool ext = r.ReadByte() != 0; if (testMode) Log("IN K " + vk + " " + (dn ? 1 : 0) + " " + (ext ? 1 : 0)); else Key(vk, dn, ext); break; }
                        case 'T': { string s = r.ReadString(); if (testMode) Log("IN T " + s.Length); else TypeText(s); break; }
                        case 'X': running = false; break;
                        default: Log("未知輸入指令 " + op); break;
                    }
                }
            }
            catch (EndOfStreamException) { }
            catch (Exception ex) { Log("輸入迴圈結束: " + ex.Message); }
            running = false;
        }

        // 擷取執行緒切過去不算數：每條執行緒要自己 SetThreadDesktop，輸入才送得進安全桌面
        static IntPtr inputDesk;
        static string inputDeskName;
        static void AttachInput()
        {
            IntPtr d = OpenInputDesktop(0, false, GENERIC_ALL);
            if (d == IntPtr.Zero) { LogLimited("打不開輸入桌面: " + Marshal.GetLastWin32Error()); return; }
            if (SetThreadDesktop(d))
            {
                if (inputDesk != IntPtr.Zero) CloseDesktop(inputDesk);
                inputDesk = d;
                string n = DesktopName(d);
                if (n != inputDeskName) { inputDeskName = n; Log("輸入執行緒切到桌面: " + n); }
            }
            else { LogLimited("輸入執行緒切換桌面失敗: " + Marshal.GetLastWin32Error()); CloseDesktop(d); }
        }

        static int logBudget = 50;
        static void LogLimited(string s) { if (logBudget > 0) { logBudget--; Log(s); } }

        static void SendStatus(bool on)
        {
            try { lock (pipeLock) { pout.Write((byte)'S'); pout.Write((byte)(on ? 1 : 0)); pout.Flush(); } }
            catch (Exception ex) { Log("送狀態失敗: " + ex.Message); }
        }

        // ---------- 偵測輸入桌面 ----------
        static string InputDesktopName()
        {
            IntPtr d = OpenInputDesktop(0, false, DESKTOP_READOBJECTS);
            if (d == IntPtr.Zero) return null;
            try { return DesktopName(d); }
            finally { CloseDesktop(d); }
        }

        static string DesktopName(IntPtr d)
        {
            byte[] b = new byte[256];
            uint need;
            if (!GetUserObjectInformationW(d, UOI_NAME, b, (uint)b.Length, out need)) return null;
            int n = 0; while (n + 1 < b.Length && (b[n] != 0 || b[n + 1] != 0)) n += 2;
            return Encoding.Unicode.GetString(b, 0, n);
        }

        static string WindowsIdentityName()
        {
            try { return System.Security.Principal.WindowsIdentity.GetCurrent().Name; } catch { return "?"; }
        }

        // ---------- 自我測試（不需要系統權限）：建一個隱藏桌面，切過去，送按鍵、擷取 ----------
        static int SelfTest()
        {
            Console.OutputEncoding = Encoding.UTF8;
            string cur = InputDesktopName();
            Console.WriteLine("input desktop name: " + cur);
            IntPtr d = CreateDesktop("RCHelperTest", IntPtr.Zero, IntPtr.Zero, 0, GENERIC_ALL, IntPtr.Zero);
            Console.WriteLine("CreateDesktop: " + (d != IntPtr.Zero));
            if (d == IntPtr.Zero) return 1;
            IntPtr prev = GetThreadDesktop(GetCurrentThreadId());
            bool sw = SetThreadDesktop(d);
            Console.WriteLine("SetThreadDesktop to hidden: " + sw + " (now " + InputDesktopName() + " is still input; thread is on hidden)");
            INPUT z = new INPUT(); z.type = 0; z.u.mi.dwFlags = 0x0001;   // 相對移動 0,0：游標不會動
            uint before = SendInput(1, new INPUT[] { z }, Marshal.SizeOf(typeof(INPUT)));
            Console.WriteLine("SendInput while thread is NOT on the input desktop: " + before + " (expect 0 = blocked, this was the bug)");
            AttachInput();
            uint after = SendInput(1, new INPUT[] { z }, Marshal.SizeOf(typeof(INPUT)));
            Console.WriteLine("after AttachInput (thread on " + DesktopName(GetThreadDesktop(GetCurrentThreadId())) + "): " + after + " (expect 1)");
            SetThreadDesktop(prev);
            CloseDesktop(d);
            // 擷取機制：用記憶體點陣圖（不碰真實螢幕）驗證 GetDIBits 寫出的像素
            IntPtr sdc = CreateDC("DISPLAY", null, null, IntPtr.Zero), mdc = CreateCompatibleDC(sdc);
            IntPtr bmp = CreateCompatibleBitmap(sdc, 8, 2), ob = SelectObject(mdc, bmp);
            RECT rc = new RECT { left = 0, top = 0, right = 8, bottom = 2 };
            IntPtr brush = CreateSolidBrush(0x00123456); FillRect(mdc, ref rc, brush); DeleteObject(brush);
            byte[] px = new byte[8 * 2 * 4];
            BITMAPINFO bi = new BITMAPINFO { biSize = 40, biWidth = 8, biHeight = -2, biPlanes = 1, biBitCount = 32, biCompression = 0 };
            int got = GetDIBits(mdc, bmp, 0, 2, px, ref bi, 0);
            SelectObject(mdc, ob); DeleteObject(bmp); DeleteDC(mdc); DeleteDC(sdc);
            Console.WriteLine("GetDIBits rows: " + got + ", first pixel BGRA: " + px[0] + "," + px[1] + "," + px[2] + "," + px[3] + " (expect 56,52,18,*)");
            return 0;
        }

        // ---------- Win32 ----------
        const uint GENERIC_ALL = 0x10000000, DESKTOP_READOBJECTS = 0x0001, UOI_NAME = 2;
        const int SM_XVIRTUALSCREEN = 76, SM_YVIRTUALSCREEN = 77, SM_CXVIRTUALSCREEN = 78, SM_CYVIRTUALSCREEN = 79;
        const int SRCCOPY = 0x00CC0020, CAPTUREBLT = 0x40000000;

        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateDesktop(string name, IntPtr dev, IntPtr dm, uint flags, uint access, IntPtr sa);
        [DllImport("user32.dll", SetLastError = true)] static extern bool SetThreadDesktop(IntPtr desk);
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr GetThreadDesktop(uint threadId);
        [DllImport("user32.dll", SetLastError = true)] static extern bool CloseDesktop(IntPtr desk);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool GetUserObjectInformationW(IntPtr h, uint index, byte[] info, uint len, out uint needed);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        [DllImport("gdi32.dll")] static extern IntPtr CreateDC(string driver, string dev, string output, IntPtr dm);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
        [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr dc, IntPtr bmp, uint start, uint lines, byte[] bits, ref BITMAPINFO bi, uint usage);
        [DllImport("gdi32.dll")] static extern IntPtr CreateSolidBrush(int color);
        [DllImport("user32.dll")] static extern int FillRect(IntPtr dc, ref RECT rc, IntPtr brush);

        [StructLayout(LayoutKind.Sequential)] struct RECT { public int left, top, right, bottom; }
        [StructLayout(LayoutKind.Sequential)]
        struct BITMAPINFO { public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant; }

        // SendInput（跟 RCHost 的 Native 相同語意）
        [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr extra; }
        [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr extra; }
        [StructLayout(LayoutKind.Explicit)] struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
        [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public InputUnion u; }
        [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);
        [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint mapType);

        static uint SendOne(INPUT i)
        {
            uint n = SendInput(1, new INPUT[] { i }, Marshal.SizeOf(typeof(INPUT)));
            if (n == 0) LogLimited("SendInput 失敗: " + Marshal.GetLastWin32Error());
            return n;
        }

        static void MouseMove(int x, int y)
        {
            int w = GetSystemMetrics(SM_CXVIRTUALSCREEN), h = GetSystemMetrics(SM_CYVIRTUALSCREEN);
            if (w < 2 || h < 2) return;
            if (x < 0) x = 0; else if (x > w - 1) x = w - 1;
            if (y < 0) y = 0; else if (y > h - 1) y = h - 1;
            INPUT i = new INPUT(); i.type = 0;
            i.u.mi.dwFlags = 0x0001 | 0x8000 | 0x4000;  // MOVE | ABSOLUTE | VIRTUALDESK
            i.u.mi.dx = (int)Math.Round(x * 65535.0 / (w - 1));
            i.u.mi.dy = (int)Math.Round(y * 65535.0 / (h - 1));
            SendOne(i);
        }

        static void MouseButton(byte b, bool down)
        {
            uint f, data = 0;
            switch (b)
            {
                case 0: f = down ? 0x0002u : 0x0004u; break;
                case 1: f = down ? 0x0008u : 0x0010u; break;
                case 2: f = down ? 0x0020u : 0x0040u; break;
                case 3: f = down ? 0x0080u : 0x0100u; data = 1; break;
                case 4: f = down ? 0x0080u : 0x0100u; data = 2; break;
                default: return;
            }
            INPUT i = new INPUT(); i.type = 0; i.u.mi.dwFlags = f; i.u.mi.mouseData = data; SendOne(i);
        }

        static void MouseWheel(int delta, bool horizontal)
        {
            INPUT i = new INPUT(); i.type = 0; i.u.mi.dwFlags = horizontal ? 0x1000u : 0x0800u; i.u.mi.mouseData = unchecked((uint)delta); SendOne(i);
        }

        /// <summary>打字：英數符號用真的按鍵（登入畫面的 PIN 欄位比較認得），其他用 Unicode。內容不寫進紀錄（可能是密碼）。</summary>
        static void TypeText(string s)
        {
            foreach (char c in s)
            {
                if (c == '\r') continue;
                if (c == '\n' || c == '\t') { ushort k = (ushort)(c == '\n' ? 0x0D : 0x09); Key(k, true, false); Key(k, false, false); continue; }
                short m = c < 127 ? VkKeyScan(c) : (short)-1;
                int shift = (m >> 8) & 0xff;
                if (m != -1 && shift <= 1)
                {
                    ushort vk = (ushort)(m & 0xff);
                    bool caps = c < 127 && char.IsLetter(c) && (GetKeyState(0x14) & 1) != 0;
                    bool sh = (shift == 1) != caps;
                    if (sh) Key(0x10, true, false);
                    Key(vk, true, false); Key(vk, false, false);
                    if (sh) Key(0x10, false, false);
                    continue;
                }
                for (int up = 0; up < 2; up++)
                {
                    INPUT i = new INPUT(); i.type = 1; i.u.ki.wScan = c; i.u.ki.dwFlags = 0x0004u | (up == 1 ? 0x0002u : 0u);
                    SendOne(i);
                }
            }
        }
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "VkKeyScanW")] static extern short VkKeyScan(char c);
        [DllImport("user32.dll")] static extern short GetKeyState(int vk);

        static void Key(ushort vk, bool down, bool extended)
        {
            INPUT i = new INPUT(); i.type = 1;
            i.u.ki.wVk = vk; i.u.ki.wScan = (ushort)MapVirtualKey(vk, 0);
            i.u.ki.dwFlags = (down ? 0u : 0x0002u) | (extended ? 0x0001u : 0u);
            SendOne(i);
        }
    }
}
