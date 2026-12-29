// 還沒有人登入時也能連線（選用，從右下角圖示的選單開啟）。
//
// 平常的被控端要登入 Windows 後才會啟動。開啟這個功能會安裝一個 Windows 服務（同一個 RCHost.exe，
// 用 --service 執行）：沒有人登入時，它在主控台工作階段以系統身分啟動「登入前被控端」（--agent），
// 讓遠端看得到登入畫面、能輸入密碼；有人登入、平常的被控端啟動後，就把連線交還給它。
//
// 安全性：
//   - 服務的程式放在 Program Files（一般程式改不到），不從使用者資料夾執行
//   - 連線金鑰另存一份，只有 SYSTEM 和系統管理員讀得到
//   - 登入前被控端只提供畫面、滑鼠、鍵盤：沒有檔案傳輸、剪貼簿、SSH、麥克風、攝影機
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace RemoteControl
{
    sealed class LogonService : ServiceBase
    {
        public const string SvcName = "RemoteControlLogon";
        const string StopEventName = "Global\\RemoteControlAgentStop", SasEventName = "Global\\RemoteControlSas";
        const string RuleName = "RemoteControl Logon";
        const string PolicyKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", PolicyName = "SoftwareSASGeneration";

        public static string ExeDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "RemoteControl"); } }
        public static string ExePath { get { return Path.Combine(ExeDir, "RCHost.exe"); } }
        public static string DataDir { get { return Path.Combine(ExeDir, "data"); } }

        // ==================== 安裝、更新、移除（由系統管理員身分的 RCHost 執行） ====================

        public static bool Installed
        {
            get { try { using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + SvcName)) return k != null; } catch { return false; } }
        }

        static int RunTool(string exe, string args)
        {
            ProcessStartInfo psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, exe), args);
            psi.CreateNoWindow = true; psi.UseShellExecute = false;
            using (Process p = Process.Start(psi)) { if (!p.WaitForExit(20000)) return -1; return p.ExitCode; }
        }

        static DirectorySecurity AdminOnly(bool usersRead)
        {
            SecurityIdentifier sys = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), adm = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            InheritanceFlags inh = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            DirectorySecurity s = new DirectorySecurity();
            s.SetAccessRuleProtection(true, false);
            s.SetOwner(adm);
            s.AddAccessRule(new FileSystemAccessRule(sys, FileSystemRights.FullControl, inh, PropagationFlags.None, AccessControlType.Allow));
            s.AddAccessRule(new FileSystemAccessRule(adm, FileSystemRights.FullControl, inh, PropagationFlags.None, AccessControlType.Allow));
            if (usersRead) s.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute, inh, PropagationFlags.None, AccessControlType.Allow));
            return s;
        }

        static void PrepareDir(string dir, bool usersRead)
        {
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir, AdminOnly(usersRead));
            else
            {
                if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) throw new IOException(dir + " is a link");
                Directory.SetAccessControl(dir, AdminOnly(usersRead));
            }
        }

        /// <summary>登入前被控端用的設定：金鑰改用「這台電腦」的 DPAPI，檔案只有 SYSTEM 和系統管理員讀得到。</summary>
        static void WriteConfig(HostConfig c)
        {
            PrepareDir(DataDir, false);
            string text = "Port=" + c.Port + "\r\nWebPort=" + c.WebPort + "\r\nWebAllowLan=" + (c.WebAllowLan ? "1" : "0") +
                "\r\nSalt=" + Convert.ToBase64String(c.Salt) + "\r\nIterations=" + c.Iterations +
                "\r\nKey=" + Convert.ToBase64String(ProtectedData.Protect(c.Key, c.Salt, DataProtectionScope.LocalMachine)) + "\r\n";
            File.WriteAllText(Path.Combine(DataDir, "host.ini"), text, Encoding.UTF8);
        }

        /// <summary>安裝或更新。成功回傳 null。</summary>
        public static string Install(HostConfig c)
        {
            if (!Autostart.IsAdmin()) return L.T("需要系統管理員權限。請重新執行安裝程式。", "Administrator rights are needed. Run the setup again.");
            try
            {
                bool had = Installed;
                if (had) StopAndWait();
                PrepareDir(ExeDir, true);
                WriteConfig(c);
                File.Copy(Application.ExecutablePath, ExePath, true);
                if (!had)
                {
                    int rc = RunTool("sc.exe", "create " + SvcName + " binPath= \"\\\"" + ExePath + "\\\" --service\" start= auto obj= LocalSystem DisplayName= \"Remote Control (before sign-in)\"");
                    if (rc != 0) return "sc create: " + rc;
                    RunTool("sc.exe", "description " + SvcName + " \"" + L.T("還沒有人登入 Windows 時，也能用 Remote Control 連線到登入畫面。", "Lets Remote Control reach the sign-in screen before anyone signs in to Windows.") + "\"");
                    RunTool("sc.exe", "failure " + SvcName + " reset= 86400 actions= restart/5000/restart/10000/restart/60000");
                    // 允許服務送出 Ctrl+Alt+Del；記住原本的值，移除時還原
                    using (RegistryKey k = Registry.LocalMachine.CreateSubKey(PolicyKey))
                    {
                        object old = k.GetValue(PolicyName);
                        int v = old is int ? (int)old : 0;
                        if ((v & 1) == 0)
                        {
                            File.WriteAllText(Path.Combine(DataDir, "sas-policy.txt"), old == null ? "none" : v.ToString());
                            k.SetValue(PolicyName, v | 1, RegistryValueKind.DWord);
                        }
                    }
                }
                RunTool("netsh.exe", "advfirewall firewall delete rule name=\"" + RuleName + "\"");
                RunTool("netsh.exe", "advfirewall firewall add rule name=\"" + RuleName + "\" dir=in action=allow protocol=TCP program=\"" + ExePath + "\" enable=yes");
                RunTool("sc.exe", "start " + SvcName);
                Log.Write("登入前連線：服務已" + (had ? "更新" : "安裝"));
                return null;
            }
            catch (Exception ex) { Log.Write("登入前連線：安裝失敗 " + ex.Message); return ex.Message; }
        }

        static void StopAndWait()
        {
            RunTool("sc.exe", "stop " + SvcName);
            try { using (ServiceController s = new ServiceController(SvcName)) s.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(20)); } catch { }
            foreach (Process p in Process.GetProcessesByName("RCHost"))
                try { if (string.Equals(p.MainModule.FileName, ExePath, StringComparison.OrdinalIgnoreCase)) { p.Kill(); p.WaitForExit(5000); } } catch { }
        }

        public static string Uninstall()
        {
            if (!Autostart.IsAdmin()) return L.T("需要系統管理員權限。", "Administrator rights are needed.");
            try
            {
                StopAndWait();
                int rc = RunTool("sc.exe", "delete " + SvcName);
                RunTool("netsh.exe", "advfirewall firewall delete rule name=\"" + RuleName + "\"");
                string f = Path.Combine(DataDir, "sas-policy.txt");
                if (File.Exists(f))
                    using (RegistryKey k = Registry.LocalMachine.CreateSubKey(PolicyKey))
                    {
                        int v;
                        if (int.TryParse(File.ReadAllText(f).Trim(), out v)) k.SetValue(PolicyName, v, RegistryValueKind.DWord);
                        else k.DeleteValue(PolicyName, false);
                    }
                // 只刪自己放的東西
                if (Directory.Exists(DataDir)) Directory.Delete(DataDir, true);
                if (File.Exists(ExePath)) File.Delete(ExePath);
                try { Directory.Delete(ExeDir, false); } catch { }
                Log.Write("登入前連線：服務已移除");
                return rc == 0 ? null : "sc delete: " + rc;
            }
            catch (Exception ex) { return ex.Message; }
        }

        /// <summary>平常的被控端啟動時：程式更新過、或密碼改過，就把服務那一份也更新。</summary>
        public static void SyncIfNeeded(HostConfig c)
        {
            if (!Installed || !Autostart.IsAdmin()) return;
            try
            {
                bool same = File.Exists(ExePath) && Hash(ExePath) == Hash(Application.ExecutablePath);
                if (same)
                {
                    HostConfig o = HostConfig.Load(Path.Combine(DataDir, "host.ini"), DataProtectionScope.LocalMachine);
                    same = o.Port == c.Port && o.WebPort == c.WebPort && o.WebAllowLan == c.WebAllowLan && Proto.FixedEquals(o.Key, 0, c.Key, c.Key.Length);
                }
                if (same) return;
            }
            catch { }
            string err = Install(c);
            if (err != null) Log.Write("登入前連線：更新服務失敗 " + err);
        }

        static string Hash(string f)
        {
            using (SHA256 h = SHA256.Create()) using (FileStream s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) return Convert.ToBase64String(h.ComputeHash(s));
        }

        /// <summary>請服務送出 Ctrl+Alt+Del（只有服務做得到）。沒有安裝服務時回傳 false。</summary>
        public static bool RequestSas()
        {
            try { using (EventWaitHandle e = EventWaitHandle.OpenExisting(SasEventName, EventWaitHandleRights.Modify)) { e.Set(); return true; } }
            catch { return false; }
        }

        // ==================== 服務本體 ====================

        readonly ManualResetEvent stop = new ManualResetEvent(false);
        Thread worker;

        LogonService() { ServiceName = SvcName; CanShutdown = true; }

        public static void RunService() { HostProgram.Dir = DataDir; Run(new LogonService()); }

        protected override void OnStart(string[] args) { worker = new Thread(Work); worker.IsBackground = true; worker.Start(); }
        protected override void OnStop() { stop.Set(); if (worker != null) worker.Join(12000); }
        protected override void OnShutdown() { OnStop(); }

        static EventWaitHandle MakeEvent(string name, EventResetMode mode)
        {
            EventWaitHandleSecurity s = new EventWaitHandleSecurity();
            s.AddAccessRule(new EventWaitHandleAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), EventWaitHandleRights.FullControl, AccessControlType.Allow));
            s.AddAccessRule(new EventWaitHandleAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), EventWaitHandleRights.FullControl, AccessControlType.Allow));
            bool created;
            return new EventWaitHandle(false, mode, name, out created, s);
        }

        /// <summary>要不要開著登入前被控端（單獨寫成函式，方便測試）。</summary>
        internal static bool WantAgent(bool userLoggedOn, bool hostRunning, double secondsSinceLogon)
        {
            if (!userLoggedOn) return true;                 // 沒有人登入：由它負責
            if (hostRunning) return false;                  // 平常的被控端起來了：交給它
            return secondsSinceLogon < 60;                  // 剛登入、被控端還在啟動：先撐著，最多 60 秒
        }

        void Work()
        {
            Log.Write("登入前連線：服務啟動 v" + AppVersion.Value);
            Process agent = null; int agentSession = -1; DateTime nextSpawn = DateTime.MinValue, logon = DateTime.MinValue; bool wasUser = false;
            using (EventWaitHandle agentStop = MakeEvent(StopEventName, EventResetMode.ManualReset))
            using (EventWaitHandle sas = MakeEvent(SasEventName, EventResetMode.AutoReset))
            {
                while (true)
                {
                    int w = WaitHandle.WaitAny(new WaitHandle[] { stop, sas }, 1000);
                    if (w == 0) break;
                    if (w == 1) { try { SendSAS(false); } catch (Exception ex) { Log.Write("Ctrl+Alt+Del 失敗: " + ex.Message); } continue; }
                    try
                    {
                        int session = (int)WTSGetActiveConsoleSessionId();
                        bool user = session >= 0 && HasUser(session);
                        if (user && !wasUser) logon = DateTime.UtcNow;
                        wasUser = user;
                        bool want = session >= 0 && WantAgent(user, user && HostIn(session, agent), (DateTime.UtcNow - logon).TotalSeconds);
                        bool alive = agent != null && !agent.HasExited;
                        if (alive && (!want || agentSession != session)) { EndAgent(agent, agentStop); agent = null; alive = false; }
                        // 有人登入後不再新開，避免系統身分的程式留在使用者的桌面
                        if (!alive && want && !user && DateTime.UtcNow >= nextSpawn)
                        {
                            agentStop.Reset();
                            agent = Spawn(session); agentSession = session;
                            nextSpawn = DateTime.UtcNow.AddSeconds(10);
                            Log.Write("登入前連線：已在工作階段 " + session + " 啟動");
                        }
                    }
                    catch (Exception ex) { Log.Write("登入前連線: " + ex.Message); nextSpawn = DateTime.UtcNow.AddSeconds(10); agent = null; }
                }
                if (agent != null) EndAgent(agent, agentStop);
            }
        }

        static void EndAgent(Process p, EventWaitHandle ev)
        {
            try { ev.Set(); if (!p.WaitForExit(5000)) p.Kill(); } catch { }
            Log.Write("登入前連線：已結束，交給平常的被控端");
        }

        static bool HostIn(int session, Process agent)
        {
            foreach (Process p in Process.GetProcessesByName("RCHost"))
                try { if (p.SessionId == session && (agent == null || p.Id != agent.Id)) return true; } catch { }
            return false;
        }

        static bool HasUser(int session)
        {
            IntPtr buf; int len;
            if (!WTSQuerySessionInformation(IntPtr.Zero, session, 5, out buf, out len)) return false;   // 5 = WTSUserName
            try { return !string.IsNullOrEmpty(Marshal.PtrToStringUni(buf)); } finally { WTSFreeMemory(buf); }
        }

        static Process Spawn(int session)
        {
            IntPtr tok = IntPtr.Zero, dup = IntPtr.Zero;
            try
            {
                if (!OpenProcessToken(GetCurrentProcess(), 0x02000000, out tok)) throw new System.ComponentModel.Win32Exception();
                if (!DuplicateTokenEx(tok, 0x02000000, IntPtr.Zero, 2, 1, out dup)) throw new System.ComponentModel.Win32Exception();
                if (!SetTokenInformation(dup, 12, ref session, 4)) throw new System.ComponentModel.Win32Exception();      // 12 = TokenSessionId
                STARTUPINFO si = new STARTUPINFO(); si.cb = Marshal.SizeOf(typeof(STARTUPINFO)); si.lpDesktop = "WinSta0\\Default";
                PROCESS_INFORMATION pi;
                if (!CreateProcessAsUser(dup, ExePath, new StringBuilder("\"" + ExePath + "\" --agent"), IntPtr.Zero, IntPtr.Zero, false, 0x08000000, IntPtr.Zero, ExeDir, ref si, out pi))
                    throw new System.ComponentModel.Win32Exception();
                CloseHandle(pi.hThread);
                try { return Process.GetProcessById(pi.dwProcessId); } finally { CloseHandle(pi.hProcess); }
            }
            finally { if (tok != IntPtr.Zero) CloseHandle(tok); if (dup != IntPtr.Zero) CloseHandle(dup); }
        }

        // ==================== 登入前被控端（--agent） ====================

        public static void RunAgent()
        {
            using (WindowsIdentity me = WindowsIdentity.GetCurrent()) if (!me.IsSystem) return;     // 只給服務用
            HostProgram.Agent = true;
            HostProgram.Dir = DataDir;
            HostConfig cfg = HostConfig.Load(HostProgram.ConfigPath, DataProtectionScope.LocalMachine);
            HostServer server = new HostServer(cfg);
            Thread t = new Thread(server.Run); t.IsBackground = true; t.Start();
            using (EventWaitHandle ev = EventWaitHandle.OpenExisting(StopEventName, EventWaitHandleRights.Synchronize)) ev.WaitOne();
            server.StopListening();
            Thread.Sleep(500);          // 讓小幫手收到結束通知
            Environment.Exit(0);
        }

        /// <summary>登入前只接受畫面、滑鼠、鍵盤和電源相關的訊息。</summary>
        public static bool AgentAllows(byte type)
        {
            switch (type)
            {
                case Proto.Ack: case Proto.MouseMove: case Proto.MouseButton: case Proto.MouseWheel: case Proto.Key: case Proto.KeyText:
                case Proto.Settings: case Proto.VideoMode: case Proto.NetNote: case Proto.Ping: case Proto.Command: case Proto.Smooth:
                    return true;
            }
            return false;
        }

        // ==================== Win32 ====================
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct STARTUPINFO { public int cb; public string lpReserved, lpDesktop, lpTitle; public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags; public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError; }
        [StructLayout(LayoutKind.Sequential)] struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }
        [DllImport("kernel32.dll")] static extern uint WTSGetActiveConsoleSessionId();
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "WTSQuerySessionInformationW", SetLastError = true)] static extern bool WTSQuerySessionInformation(IntPtr server, int session, int cls, out IntPtr buf, out int len);
        [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(IntPtr p);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr p, uint access, out IntPtr tok);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool DuplicateTokenEx(IntPtr tok, uint access, IntPtr sa, int level, int type, out IntPtr dup);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool SetTokenInformation(IntPtr tok, int cls, ref int v, int len);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateProcessAsUserW")] static extern bool CreateProcessAsUser(IntPtr tok, string app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string cwd, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
        [DllImport("sas.dll")] static extern void SendSAS(bool asUser);
    }
}
