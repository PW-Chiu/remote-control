// 開機自動啟動：用「工作排程器」以系統管理員權限在登入時啟動 RCHost。
// 以系統管理員權限執行，遠端才能操作同樣以系統管理員執行的視窗（工作管理員、安裝程式…），
// 否則 Windows 會擋下滑鼠/鍵盤，看起來就像「滑鼠失靈」。
using System;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace RemoteControl
{
    static class Autostart
    {
        const string TaskName = "RemoteControlHost";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "RemoteControlHost";

        public static bool IsAdmin()
        {
            try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
            catch { return false; }
        }

        static int Schtasks(string args)
        {
            ProcessStartInfo psi = new ProcessStartInfo("schtasks.exe", args);
            psi.CreateNoWindow = true;
            psi.UseShellExecute = false;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi))
            {
                p.StandardOutput.ReadToEnd();
                p.StandardError.ReadToEnd();
                p.WaitForExit(15000);
                return p.ExitCode;
            }
        }

        public static bool TaskExists()
        {
            try { return Schtasks("/Query /TN " + TaskName) == 0; } catch { return false; }
        }

        public static bool IsEnabled()
        {
            if (TaskExists()) return true;
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
                return k != null && k.GetValue(RunName) != null;
        }

        static void SetRunKey(bool on)
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) k.SetValue(RunName, "\"" + Application.ExecutablePath + "\"");
                else if (k.GetValue(RunName) != null) k.DeleteValue(RunName);
            }
        }

        static string Esc(string s)
        {
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }

        /// <summary>設定自動啟動。回傳給使用者看的說明（null = 一切正常）。</summary>
        public static string Set(bool on)
        {
            if (!on)
            {
                try { if (TaskExists()) Schtasks("/Delete /TN " + TaskName + " /F"); } catch { }
                SetRunKey(false);
                return null;
            }

            if (IsAdmin())
            {
                string user = WindowsIdentity.GetCurrent().Name;
                string xml =
                    "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                    "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                    "  <RegistrationInfo><Description>Remote Control 主機（登入後以系統管理員權限在背景執行）</Description></RegistrationInfo>\r\n" +
                    "  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + Esc(user) + "</UserId></LogonTrigger></Triggers>\r\n" +
                    "  <Principals><Principal id=\"Author\"><UserId>" + Esc(user) + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\r\n" +
                    "  <Settings>\r\n" +
                    "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
                    "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
                    "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
                    "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
                    "    <AllowHardTerminate>true</AllowHardTerminate>\r\n" +
                    "    <Enabled>true</Enabled>\r\n" +
                    "    <Priority>7</Priority>\r\n" +
                    "  </Settings>\r\n" +
                    "  <Actions Context=\"Author\"><Exec><Command>\"" + Esc(Application.ExecutablePath) + "\"</Command></Exec></Actions>\r\n" +
                    "</Task>\r\n";
                string tmp = Path.Combine(Path.GetTempPath(), "RemoteControlHost-task.xml");
                try
                {
                    File.WriteAllText(tmp, xml, Encoding.Unicode);
                    int rc = Schtasks("/Create /TN " + TaskName + " /XML \"" + tmp + "\" /F");
                    if (rc == 0)
                    {
                        SetRunKey(false);   // 避免另一個一般權限的副本先啟動
                        return null;
                    }
                }
                catch { }
                finally { try { File.Delete(tmp); } catch { } }
            }

            // 沒有系統管理員權限：退而求其次用一般的開機啟動
            SetRunKey(true);
            return L.T("目前不是以系統管理員身分執行，只能設定成一般權限啟動。\r\n", "Not running as administrator, so autostart can only use standard privileges.\r\n") +
                   L.T("這樣遠端無法操作「以系統管理員身分執行」的視窗（例如工作管理員）。\r\n", "The remote side will not be able to control windows running as administrator (e.g. Task Manager).\r\n") +
                   L.T("請重新執行 install-host.cmd（會要求系統管理員權限）。", "Please re-run install-host.cmd (it asks for administrator rights).");
        }
    }
}
