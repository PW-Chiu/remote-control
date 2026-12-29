// 遠端操作 UAC 的「安全桌面」（被控端這一側）。
// 安全桌面是 Windows 隔離出來的桌面，只有「系統 (SYSTEM)」權限的程式能抓畫面、送輸入；
// RCHost 即使以系統管理員執行也不行。所以這裡用系統管理員本來就有的權限，複製一個系統程序的
// 權杖，以系統身分啟動小幫手 RCHelper.exe（原始碼在 src\Helper），由它處理安全桌面。
//
// RCHelper 把安全桌面的畫面寫進共用記憶體；RCHost 讀出來，照平常的流程編碼送給遠端。
// 安全桌面出現／消失由 RCHelper 透過管線通知；出現時，RCHost 改用這裡的畫面與輸入。
// 不需要安裝服務，也不用多裝任何東西。
using System;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace RemoteControl
{
    sealed class SecureDesktop
    {
        const string MapName = "Local\\RemoteControlDesk";
        const int Magic = 0x4B534544, Header = 32, MaxW = 4096, MaxH = 2160, MaxBytes = MaxW * MaxH * 4;

        MemoryMappedFile map;
        MemoryMappedViewAccessor view;
        IntPtr basePtr;
        NamedPipeServerStream pipe;
        BinaryWriter pout;
        readonly object pipeLock = new object();
        Process helper;
        volatile bool active;       // 安全桌面目前出現中
        volatile bool stop;
        long lastSeenTick;

        public bool Active { get { return active; } }

        /// <summary>建立共用記憶體與命名管線（Start 與測試共用）。成功回傳 null。</summary>
        string SetupMapAndPipe(out string pipeName)
        {
            pipeName = null;
            try
            {
                MemoryMappedFileSecurity sec = new MemoryMappedFileSecurity();
                sec.AddAccessRule(new AccessRule<MemoryMappedFileRights>(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), MemoryMappedFileRights.FullControl, AccessControlType.Allow));
                sec.AddAccessRule(new AccessRule<MemoryMappedFileRights>(WindowsIdentity.GetCurrent().User, MemoryMappedFileRights.FullControl, AccessControlType.Allow));
                map = MemoryMappedFile.CreateOrOpen(MapName, Header + MaxBytes, MemoryMappedFileAccess.ReadWrite, MemoryMappedFileOptions.None, sec, HandleInheritability.None);
                view = map.CreateViewAccessor(0, Header + MaxBytes, MemoryMappedFileAccess.ReadWrite);
                basePtr = view.SafeMemoryMappedViewHandle.DangerousGetHandle();
                view.Write(0, 0); view.Write(4, 0);
            }
            catch (Exception ex) { return "共用記憶體: " + ex.Message; }

            pipeName = "RCDesk-" + Guid.NewGuid().ToString("N");
            try
            {
                PipeSecurity ps = new PipeSecurity();
                ps.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
                ps.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User, PipeAccessRights.FullControl, AccessControlType.Allow));
                pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, ps);
            }
            catch (Exception ex) { Cleanup(); return "管線: " + ex.Message; }
            return null;
        }

        /// <summary>啟動：建共用記憶體與管線，以系統身分啟動小幫手。成功回傳 null，失敗回傳原因（功能停用，不影響其他）。</summary>
        public string Start()
        {
            string pipeName;
            string err = SetupMapAndPipe(out pipeName);
            if (err != null) return err;
            err = SpawnHelperAsSystem(pipeName);
            if (err != null) { Cleanup(); return err; }
            Thread t = new Thread(AcceptAndRead);
            t.IsBackground = true;
            t.Start();
            return null;
        }

        /// <summary>測試用：以「目前使用者」身分啟動指定的小幫手（test 模式，用合成畫面），驗證協定。不碰真實螢幕、不需要系統權限。</summary>
        internal string StartForTest(string helperExe)
        {
            string pipeName;
            string err = SetupMapAndPipe(out pipeName);
            if (err != null) return err;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(helperExe, "--pipe " + pipeName + " test");
                psi.UseShellExecute = false; psi.CreateNoWindow = true;
                helper = Process.Start(psi);
            }
            catch (Exception ex) { Cleanup(); return "啟動測試小幫手失敗: " + ex.Message; }
            Thread t = new Thread(AcceptAndRead);
            t.IsBackground = true;
            t.Start();
            return null;
        }

        void AcceptAndRead()
        {
            try { pipe.WaitForConnection(); }
            catch (Exception ex) { Log.Write("安全桌面: 小幫手沒有連上管線 " + ex.Message); return; }
            Log.Write("安全桌面: 小幫手已連線");
            lock (pipeLock) pout = new BinaryWriter(pipe);
            try
            {
                BinaryReader r = new BinaryReader(pipe);
                while (!stop && pipe.IsConnected)
                {
                    byte op = r.ReadByte();
                    if (op == (byte)'S')
                    {
                        bool on = r.ReadByte() != 0;
                        active = on;
                        if (on) lastSeenTick = DateTime.UtcNow.Ticks;
                        Log.Write(on ? "安全桌面出現，改用小幫手的畫面" : "安全桌面消失，切回一般擷取");
                    }
                }
            }
            catch (EndOfStreamException) { }
            catch (Exception ex) { if (!stop) Log.Write("安全桌面: 管線中斷 " + ex.Message); }
            active = false;
        }

        /// <summary>安全桌面出現時，把最新畫面放進 dst（必須等於 screen 的大小）。回傳是否取得。</summary>
        public bool ReadFrame(int[] dst, System.Drawing.Rectangle screen)
        {
            if (!active || basePtr == IntPtr.Zero) return false;
            try
            {
                if (Marshal.ReadInt32(basePtr, 0) != Magic) return false;
                int w = Marshal.ReadInt32(basePtr, 8), h = Marshal.ReadInt32(basePtr, 12);
                if (w != screen.Width || h != screen.Height) return false;    // 幾何還沒對上（極少見），這張先跳過
                long age = DateTime.UtcNow.Ticks - Marshal.ReadInt64(basePtr, 16);
                if (age < 0 || age > 20000000) return false;                  // 超過 2 秒沒更新：不要用舊畫面
                IntPtr data = (IntPtr)(basePtr.ToInt64() + Header);
                for (int tries = 0; tries < 3; tries++)
                {
                    int s0 = Marshal.ReadInt32(basePtr, 4);
                    if ((s0 & 1) != 0) { Thread.Sleep(1); continue; }         // 正在寫
                    Marshal.Copy(data, dst, 0, w * h);
                    if (Marshal.ReadInt32(basePtr, 4) == s0) return true;
                }
            }
            catch { }
            return false;
        }

        // ---- 轉送輸入到安全桌面 ----
        public void SendMove(int x, int y) { Native.LastRemoteInput = Environment.TickCount; lock (pipeLock) Try(delegate { pout.Write((byte)'M'); pout.Write(x); pout.Write(y); }); }
        public void SendButton(byte b, bool down, int x, int y) { Native.LastRemoteInput = Environment.TickCount; lock (pipeLock) Try(delegate { pout.Write((byte)'B'); pout.Write(b); pout.Write((byte)(down ? 1 : 0)); pout.Write(x); pout.Write(y); }); }
        public void SendWheel(int delta, bool horizontal) { Native.LastRemoteInput = Environment.TickCount; lock (pipeLock) Try(delegate { pout.Write((byte)'W'); pout.Write(delta); pout.Write((byte)(horizontal ? 1 : 0)); }); }
        public void SendKey(ushort vk, bool down, bool extended) { Native.LastRemoteInput = Environment.TickCount; lock (pipeLock) Try(delegate { pout.Write((byte)'K'); pout.Write(vk); pout.Write((byte)(down ? 1 : 0)); pout.Write((byte)(extended ? 1 : 0)); }); }

        public void SendText(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length > 4096) return;
            Native.LastRemoteInput = Environment.TickCount;
            lock (pipeLock) Try(delegate { pout.Write((byte)'T'); pout.Write(s); });
        }

        void Try(Action a)
        {
            if (pout == null) return;
            try { a(); pout.Flush(); } catch { }
        }

        public void Stop()
        {
            stop = true;
            try { lock (pipeLock) if (pout != null) { pout.Write((byte)'X'); pout.Flush(); } } catch { }
            try { if (helper != null && !helper.WaitForExit(1500)) helper.Kill(); } catch { }
            Cleanup();
        }

        void Cleanup()
        {
            try { if (pipe != null) pipe.Dispose(); } catch { }
            try { if (view != null) view.Dispose(); } catch { }
            try { if (map != null) map.Dispose(); } catch { }
            pipe = null; view = null; map = null; basePtr = IntPtr.Zero;
        }

        // ---------------- 以系統身分啟動小幫手 ----------------
        public const string HelperName = "RCHelper.exe";

        string SpawnHelperAsSystem(string pipeName)
        {
            string exe;
            try { exe = ExtractHelper(); }
            catch (Exception ex) { return "無法解開小幫手: " + ex.Message; }

            if (HostProgram.Agent)
            {
                // 登入前被控端本來就是系統身分、也在對的工作階段：直接啟動
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo(exe, "--pipe " + pipeName);
                    psi.UseShellExecute = false; psi.CreateNoWindow = true;
                    helper = Process.Start(psi);
                    return null;
                }
                catch (Exception ex) { return "啟動小幫手失敗: " + ex.Message; }
            }
            IntPtr sysToken = IntPtr.Zero, dup = IntPtr.Zero;
            try
            {
                EnablePrivilege("SeDebugPrivilege");
                int consoleSession = (int)WTSGetActiveConsoleSessionId();
                IntPtr proc = FindSystemProcess(consoleSession);
                if (proc == IntPtr.Zero) return "找不到可用的系統程序";
                try
                {
                    if (!OpenProcessToken(proc, TOKEN_DUPLICATE | TOKEN_QUERY | TOKEN_ASSIGN_PRIMARY, out sysToken))
                        return "OpenProcessToken 失敗: " + Marshal.GetLastWin32Error();
                }
                finally { CloseHandle(proc); }

                SECURITY_ATTRIBUTES sa = new SECURITY_ATTRIBUTES(); sa.nLength = Marshal.SizeOf(typeof(SECURITY_ATTRIBUTES));
                if (!DuplicateTokenEx(sysToken, MAXIMUM_ALLOWED, ref sa, SecurityImpersonation, TokenPrimary, out dup))
                    return "DuplicateTokenEx 失敗: " + Marshal.GetLastWin32Error();

                STARTUPINFO si = new STARTUPINFO();
                si.cb = Marshal.SizeOf(typeof(STARTUPINFO));
                si.lpDesktop = "WinSta0\\Default";
                PROCESS_INFORMATION pi;
                string cmd = "\"" + exe + "\" --pipe " + pipeName;
                // CreateProcessWithTokenW 需要 SeImpersonatePrivilege（系統管理員本來就有）
                if (!CreateProcessWithTokenW(dup, 0, exe, cmd, CREATE_NO_WINDOW | CREATE_UNICODE_ENVIRONMENT, IntPtr.Zero, Path.GetDirectoryName(exe), ref si, out pi))
                    return "以系統身分啟動失敗: " + Marshal.GetLastWin32Error();
                CloseHandle(pi.hThread);
                try { helper = Process.GetProcessById(pi.dwProcessId); } catch { }
                CloseHandle(pi.hProcess);
                Log.Write("安全桌面: 已以系統身分啟動小幫手 (pid " + pi.dwProcessId + ")");
                return null;
            }
            catch (Exception ex) { return "啟動小幫手時例外: " + ex.Message; }
            finally
            {
                if (sysToken != IntPtr.Zero) CloseHandle(sysToken);
                if (dup != IntPtr.Zero) CloseHandle(dup);
            }
        }

        static string ExtractHelper()
        {
            byte[] bytes;
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(HelperName))
            using (MemoryStream ms = new MemoryStream()) { s.CopyTo(ms); bytes = ms.ToArray(); }
            string hash;
            using (System.Security.Cryptography.SHA1 sha = System.Security.Cryptography.SHA1.Create())
                hash = BitConverter.ToString(sha.ComputeHash(bytes), 0, 4).Replace("-", "").ToLowerInvariant();
            string dir = Path.Combine(HostProgram.Dir, "helper");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "RCHelper-" + hash + ".exe");
            if (!File.Exists(file) || new FileInfo(file).Length != bytes.Length)
            {
                string tmp = file + ".tmp";
                File.WriteAllBytes(tmp, bytes);
                if (File.Exists(file)) File.Delete(file);
                File.Move(tmp, file);
            }
            foreach (string old in Directory.GetFiles(dir, "RCHelper-*.exe"))
                if (!string.Equals(old, file, StringComparison.OrdinalIgnoreCase)) try { File.Delete(old); } catch { }
            return file;
        }

        /// <summary>找出登入主控台 (console) 工作階段裡的一個系統程序（winlogon），借它的權杖。</summary>
        static IntPtr FindSystemProcess(int session)
        {
            foreach (string name in new string[] { "winlogon", "lsass" })
                foreach (Process p in Process.GetProcessesByName(name))
                {
                    try
                    {
                        if (p.SessionId != session && name == "winlogon") continue;
                        IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, p.Id);
                        if (h != IntPtr.Zero) return h;
                    }
                    catch { }
                }
            return IntPtr.Zero;
        }

        static void EnablePrivilege(string name)
        {
            try
            {
                IntPtr tok;
                if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out tok)) return;
                try
                {
                    LUID luid;
                    if (!LookupPrivilegeValue(null, name, out luid)) return;
                    TOKEN_PRIVILEGES tp = new TOKEN_PRIVILEGES();
                    tp.PrivilegeCount = 1; tp.Luid = luid; tp.Attributes = SE_PRIVILEGE_ENABLED;
                    AdjustTokenPrivileges(tok, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
                }
                finally { CloseHandle(tok); }
            }
            catch { }
        }

        // ---------------- Win32 ----------------
        const uint TOKEN_DUPLICATE = 0x0002, TOKEN_QUERY = 0x0008, TOKEN_ASSIGN_PRIMARY = 0x0001, TOKEN_ADJUST_PRIVILEGES = 0x0020;
        const uint MAXIMUM_ALLOWED = 0x02000000, SE_PRIVILEGE_ENABLED = 0x0002;
        const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        const uint CREATE_NO_WINDOW = 0x08000000, CREATE_UNICODE_ENVIRONMENT = 0x00000400;
        const int SecurityImpersonation = 2, TokenPrimary = 1;

        [StructLayout(LayoutKind.Sequential)] struct SECURITY_ATTRIBUTES { public int nLength; public IntPtr lpSecurityDescriptor; public int bInheritHandle; }
        [StructLayout(LayoutKind.Sequential)] struct LUID { public uint Low; public int High; }
        [StructLayout(LayoutKind.Sequential)] struct TOKEN_PRIVILEGES { public uint PrivilegeCount; public LUID Luid; public uint Attributes; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct STARTUPINFO { public int cb; public string lpReserved, lpDesktop, lpTitle; public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags; public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError; }
        [StructLayout(LayoutKind.Sequential)] struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

        [DllImport("kernel32.dll")] static extern uint WTSGetActiveConsoleSessionId();
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool CloseHandle(IntPtr h);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr proc, uint access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool DuplicateTokenEx(IntPtr token, uint access, ref SECURITY_ATTRIBUTES sa, int impLevel, int tokenType, out IntPtr newToken);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool LookupPrivilegeValue(string system, string name, out LUID luid);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TOKEN_PRIVILEGES newState, int bufLen, IntPtr prev, IntPtr retLen);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool CreateProcessWithTokenW(IntPtr token, int logonFlags, string app, string cmd, uint flags, IntPtr env, string cwd, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
    }
}
