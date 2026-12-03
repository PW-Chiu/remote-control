// 遠端麥克風開啟時，自動把被控端的「預設麥克風」切到 CABLE Output；關閉或斷線時切回原本的麥克風。
// Windows 沒有公開「設定預設音訊裝置」的 API，這裡用系統內部的 IPolicyConfig（音效切換小工具都用這個）。
using System;
using System.IO;
using System.Runtime.InteropServices;

namespace RemoteControl
{
    static class DefaultMic
    {
        const int eCapture = 1;
        const int DEVICE_STATE_ACTIVE = 1;
        static readonly int[] Roles = { 0, 1, 2 };   // eConsole, eMultimedia, eCommunications

        [StructLayout(LayoutKind.Sequential)]
        struct PROPERTYKEY { public Guid fmtid; public int pid; }

        [StructLayout(LayoutKind.Sequential)]
        struct PROPVARIANT { public ushort vt, r1, r2, r3; public IntPtr p, p2; }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
            [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int Item(int index, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
            [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetState(out int state);
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPropertyStore
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int GetAt(int index, out PROPERTYKEY key);
            [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
        }

        // 只需要 SetDefaultEndpoint；前面幾個方法只是佔位，維持 vtable 順序
        [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPolicyConfig
        {
            [PreserveSig] int GetMixFormat();
            [PreserveSig] int GetDeviceFormat();
            [PreserveSig] int ResetDeviceFormat();
            [PreserveSig] int SetDeviceFormat();
            [PreserveSig] int GetProcessingPeriod();
            [PreserveSig] int SetProcessingPeriod();
            [PreserveSig] int GetShareMode();
            [PreserveSig] int SetShareMode();
            [PreserveSig] int GetPropertyValue();
            [PreserveSig] int SetPropertyValue();
            [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        }

        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PROPVARIANT v);

        static IMMDeviceEnumerator Enumerator()
        {
            return (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")));
        }

        static IPolicyConfig Policy()
        {
            return (IPolicyConfig)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")));
        }

        static string FriendlyName(IMMDevice d)
        {
            IPropertyStore ps;
            if (d.OpenPropertyStore(0, out ps) != 0) return "";
            PROPERTYKEY k = new PROPERTYKEY();
            k.fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"); k.pid = 14;   // PKEY_Device_FriendlyName
            PROPVARIANT v;
            if (ps.GetValue(ref k, out v) != 0) return "";
            string s = v.vt == 31 ? Marshal.PtrToStringUni(v.p) : "";
            PropVariantClear(ref v);
            return s ?? "";
        }

        /// <summary>列出所有啟用中的錄音裝置：(id, 名稱)。</summary>
        public static System.Collections.Generic.List<string[]> List()
        {
            System.Collections.Generic.List<string[]> r = new System.Collections.Generic.List<string[]>();
            IMMDeviceCollection c;
            if (Enumerator().EnumAudioEndpoints(eCapture, DEVICE_STATE_ACTIVE, out c) != 0) return r;
            int n; c.GetCount(out n);
            for (int i = 0; i < n; i++)
            {
                IMMDevice d; string id;
                if (c.Item(i, out d) != 0 || d.GetId(out id) != 0) continue;
                r.Add(new string[] { id, FriendlyName(d) });
            }
            return r;
        }

        public static string GetDefault(int role)
        {
            IMMDevice d; string id;
            if (Enumerator().GetDefaultAudioEndpoint(eCapture, role, out d) != 0 || d.GetId(out id) != 0) return null;
            return id;
        }

        public static bool SetDefault(string id)
        {
            IPolicyConfig p = Policy();
            bool ok = true;
            foreach (int role in Roles) ok &= p.SetDefaultEndpoint(id, role) == 0;
            return ok;
        }

        // ---- 切換 / 還原（記住原本的麥克風，萬一程式異常結束，下次啟動時還原） ----
        static readonly object l = new object();
        static string[] saved;   // 依 Roles 順序記住原本的預設
        static string SaveFile { get { return Path.Combine(HostProgram.Dir, "mic-default.txt"); } }

        /// <summary>把預設麥克風切到名稱含 nameContains 的裝置。回傳錯誤訊息，成功回傳 null。</summary>
        public static string SwitchTo(string nameContains)
        {
            lock (l)
            {
                try
                {
                    string target = null;
                    foreach (string[] dev in List())
                        if (dev[1].IndexOf(nameContains, StringComparison.OrdinalIgnoreCase) >= 0) { target = dev[0]; break; }
                    if (target == null) return L.T("找不到錄音裝置「", "Recording device not found: \"") + nameContains + L.T("」", "\"");
                    if (saved == null)
                    {
                        string[] prev = new string[Roles.Length];
                        for (int i = 0; i < Roles.Length; i++) prev[i] = GetDefault(Roles[i]) ?? "";
                        if (prev[0] == target) return null;   // 本來就是它，不用切換也不用還原
                        saved = prev;
                        File.WriteAllLines(SaveFile, saved);
                    }
                    return SetDefault(target) ? null : L.T("無法切換預設麥克風", "Cannot switch the default microphone");
                }
                catch (Exception ex) { return L.T("無法切換預設麥克風：", "Cannot switch the default microphone: ") + ex.Message; }
            }
        }

        public static void Restore()
        {
            lock (l)
            {
                if (saved == null) return;
                RestoreFrom(saved);
                saved = null;
                try { File.Delete(SaveFile); } catch { }
            }
        }

        static void RestoreFrom(string[] ids)
        {
            try
            {
                IPolicyConfig p = Policy();
                for (int i = 0; i < Roles.Length && i < ids.Length; i++)
                    if (ids[i].Length > 0) p.SetDefaultEndpoint(ids[i], Roles[i]);
            }
            catch { }
        }

        /// <summary>啟動時呼叫：上次若在遠端麥克風開著時異常結束，把預設麥克風切回原本的。</summary>
        public static void RestoreAfterCrash()
        {
            try
            {
                if (!File.Exists(SaveFile)) return;
                RestoreFrom(File.ReadAllLines(SaveFile));
                File.Delete(SaveFile);
            }
            catch { }
        }
    }
}
