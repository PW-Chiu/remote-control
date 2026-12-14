// 顯示卡影片串流（H.264）：被控端用 Windows 內建的 Media Foundation 找顯示卡的硬體編碼器
// （NVIDIA = NVENC、AMD = AMF、Intel = Quick Sync），把整個畫面壓成 H.264；控制端用 Windows 內建的
// H.264 解碼器解回來。不用任何外部函式庫，直接呼叫 COM 的函式表（vtable），跟 Dxgi.cs 一樣。
using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace RemoteControl
{
    static class MF
    {
        // ---- COM 小工具：依 vtable 索引呼叫 ----
        static IntPtr Fn(IntPtr obj, int index) { return Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), index * IntPtr.Size); }
        public static T Call<T>(IntPtr obj, int index) where T : class { return (T)(object)Marshal.GetDelegateForFunctionPointer(Fn(obj, index), typeof(T)); }
        public static void Release(ref IntPtr p) { if (p != IntPtr.Zero) { Marshal.Release(p); p = IntPtr.Zero; } }
        public static void Check(int hr, string what) { if (hr < 0) throw new Exception(what + " 0x" + hr.ToString("X8")); }

        // IMFAttributes（IMFMediaType、IMFSample、IMFActivate、IMFMediaEvent 都繼承它）
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int GetU32Fn(IntPtr self, ref Guid key, out uint v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int GetU64Fn(IntPtr self, ref Guid key, out ulong v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int GetGuidFn(IntPtr self, ref Guid key, out Guid v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int GetAllocStrFn(IntPtr self, ref Guid key, out IntPtr s, out uint len);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int SetU32Fn(IntPtr self, ref Guid key, uint v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int SetU64Fn(IntPtr self, ref Guid key, ulong v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int SetGuidFn(IntPtr self, ref Guid key, ref Guid v);
        public const int A_GetUINT32 = 7, A_GetUINT64 = 8, A_GetGUID = 10, A_GetAllocatedString = 13, A_SetUINT32 = 21, A_SetUINT64 = 22, A_SetGUID = 24;

        public static void SetU32(IntPtr a, Guid k, uint v) { Check(Call<SetU32Fn>(a, A_SetUINT32)(a, ref k, v), "SetUINT32"); }
        public static void SetU64(IntPtr a, Guid k, ulong v) { Check(Call<SetU64Fn>(a, A_SetUINT64)(a, ref k, v), "SetUINT64"); }
        public static void SetGuid(IntPtr a, Guid k, Guid v) { Check(Call<SetGuidFn>(a, A_SetGUID)(a, ref k, ref v), "SetGUID"); }
        public static bool GetU32(IntPtr a, Guid k, out uint v) { return Call<GetU32Fn>(a, A_GetUINT32)(a, ref k, out v) >= 0; }
        public static bool GetU64(IntPtr a, Guid k, out ulong v) { return Call<GetU64Fn>(a, A_GetUINT64)(a, ref k, out v) >= 0; }
        public static bool GetGuid(IntPtr a, Guid k, out Guid v) { return Call<GetGuidFn>(a, A_GetGUID)(a, ref k, out v) >= 0; }
        public static string GetString(IntPtr a, Guid k)
        {
            IntPtr s; uint len;
            if (Call<GetAllocStrFn>(a, A_GetAllocatedString)(a, ref k, out s, out len) < 0) return null;
            try { return Marshal.PtrToStringUni(s); } finally { Marshal.FreeCoTaskMem(s); }
        }

        // IMFSample
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int SetI64Fn(IntPtr self, long v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int PtrOutFn(IntPtr self, out IntPtr p);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int PtrInFn(IntPtr self, IntPtr p);
        public const int S_SetSampleTime = 36, S_SetSampleDuration = 38, S_ConvertToContiguousBuffer = 41, S_AddBuffer = 42;
        // IMFMediaBuffer
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int LockFn(IntPtr self, out IntPtr data, out uint max, out uint cur);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int NoArgFn(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int SetLenFn(IntPtr self, uint len);
        public const int B_Lock = 3, B_Unlock = 4, B_SetCurrentLength = 6;
        // IMFTransform
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int StreamInfoFn(IntPtr self, uint id, out MFT_OUTPUT_STREAM_INFO info);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int GetAvailTypeFn(IntPtr self, uint id, uint index, out IntPtr type);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int SetTypeFn(IntPtr self, uint id, IntPtr type, uint flags);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int ProcessMessageFn(IntPtr self, int msg, IntPtr param);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int ProcessInputFn(IntPtr self, uint id, IntPtr sample, uint flags);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int ProcessOutputFn(IntPtr self, uint flags, uint count, ref MFT_OUTPUT_DATA_BUFFER buf, out uint status);
        public const int T_GetOutputStreamInfo = 7, T_GetAttributes = 8, T_GetOutputAvailableType = 14, T_SetInputType = 15, T_SetOutputType = 16,
            T_ProcessMessage = 23, T_ProcessInput = 24, T_ProcessOutput = 25;
        // IMFActivate
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int ActivateFn(IntPtr self, ref Guid iid, out IntPtr obj);
        public const int Act_ActivateObject = 33, Act_ShutdownObject = 34;
        // IMFMediaEventGenerator / IMFMediaEvent
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int GetEventFn(IntPtr self, uint flags, out IntPtr ev);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int EvTypeFn(IntPtr self, out uint type);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int EvStatusFn(IntPtr self, out int hr);
        public const int G_GetEvent = 3, E_GetType = 33, E_GetStatus = 35;
        // ICodecAPI
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int CodecSetFn(IntPtr self, ref Guid api, IntPtr variant);
        public const int C_SetValue = 9;

        [StructLayout(LayoutKind.Sequential)] public struct MFT_OUTPUT_STREAM_INFO { public uint dwFlags, cbSize, cbAlignment; }
        [StructLayout(LayoutKind.Sequential)] public struct MFT_OUTPUT_DATA_BUFFER { public uint dwStreamID; public IntPtr pSample; public uint dwStatus; public IntPtr pEvents; }
        [StructLayout(LayoutKind.Sequential)] public struct MFT_REGISTER_TYPE_INFO { public Guid guidMajorType, guidSubtype; }

        [DllImport("mfplat.dll")] public static extern int MFStartup(uint version, uint flags);
        [DllImport("mfplat.dll")] public static extern int MFCreateMediaType(out IntPtr type);
        [DllImport("mfplat.dll")] public static extern int MFCreateSample(out IntPtr sample);
        [DllImport("mfplat.dll")] public static extern int MFCreateMemoryBuffer(uint max, out IntPtr buffer);
        [DllImport("mfplat.dll")]
        public static extern int MFTEnumEx(Guid category, uint flags, ref MFT_REGISTER_TYPE_INFO input, ref MFT_REGISTER_TYPE_INFO output, out IntPtr activates, out uint count);

        public static readonly Guid MFMediaType_Video = new Guid("73646976-0000-0010-8000-00AA00389B71");
        public static readonly Guid MFVideoFormat_NV12 = new Guid("3231564E-0000-0010-8000-00AA00389B71");
        public static readonly Guid MFVideoFormat_H264 = new Guid("34363248-0000-0010-8000-00AA00389B71");
        public static readonly Guid MFT_CATEGORY_VIDEO_ENCODER = new Guid("f79eac7d-e545-4387-bdee-d647d7bde42a");
        public static readonly Guid MF_MT_MAJOR_TYPE = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        public static readonly Guid MF_MT_SUBTYPE = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        public static readonly Guid MF_MT_FRAME_SIZE = new Guid("1652c33d-d6b2-4012-b834-72030849a37d");
        public static readonly Guid MF_MT_FRAME_RATE = new Guid("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
        public static readonly Guid MF_MT_AVG_BITRATE = new Guid("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
        public static readonly Guid MF_MT_INTERLACE_MODE = new Guid("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
        public static readonly Guid MF_MT_PIXEL_ASPECT_RATIO = new Guid("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
        public static readonly Guid MF_MT_MPEG2_PROFILE = new Guid("ad76a80b-2d5c-4e0b-b375-64e520137036");
        public static readonly Guid MF_MT_DEFAULT_STRIDE = new Guid("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
        public static readonly Guid MF_TRANSFORM_ASYNC_UNLOCK = new Guid("e5666d6b-3422-4eb6-a421-da7db1f8e207");
        public static readonly Guid MF_LOW_LATENCY = new Guid("9c27891a-ed7a-40e1-88e8-b22727a024ee");
        public static readonly Guid MFT_FRIENDLY_NAME_Attribute = new Guid("314ffbae-5b41-4c95-9c19-4e7d586face3");
        public static readonly Guid CODECAPI_AVEncCommonRateControlMode = new Guid("1c0608e9-370c-4710-8a58-cb6181c42423");
        public static readonly Guid CODECAPI_AVEncCommonMeanBitRate = new Guid("f7222374-2144-4815-b550-a37f8e12ee52");
        public static readonly Guid CODECAPI_AVEncCommonMaxBitRate = new Guid("9651eae4-39b9-4ebf-85ef-d7f444ec7465");
        public static readonly Guid CODECAPI_AVEncCommonQuality = new Guid("fcbf57a3-7ea5-4b0c-9644-69b40c39c391");
        public static readonly Guid CODECAPI_AVEncMPVGOPSize = new Guid("95f31b26-95a4-41aa-9303-246a7fc6eef1");
        public static readonly Guid CODECAPI_AVEncMPVDefaultBPictureCount = new Guid("8d390aac-dc5c-4200-b57f-814d04babab2");
        public static readonly Guid CODECAPI_AVEncVideoForceKeyFrame = new Guid("398c1b98-8353-475a-9ef2-8f265d260345");
        public static readonly Guid CODECAPI_AVEncVideoEncodeQP = new Guid("2cb5696b-23fb-4ce1-a0f9-ef5b90fd55ca");
        public static readonly Guid CODECAPI_AVEncVideoMinQP = new Guid("0ee22c6a-a37c-4568-b5f1-9d4c2b3ab886");
        public static readonly Guid CODECAPI_AVEncVideoMaxQP = new Guid("3daf6f66-a6a7-45e0-a8e5-f2743f46a3a2");
        public static readonly Guid IID_IMFTransform = new Guid("BF94C121-5B05-4E6F-8000-BA598961414D");
        public static readonly Guid IID_ICodecAPI = new Guid("901db4c7-31ce-41a2-85dc-8fa0bf41b8da");
        public static readonly Guid IID_IMFMediaEventGenerator = new Guid("2CD0BD52-BCD5-4B89-B62C-EADC0C031E7D");
        public static readonly Guid CLSID_MSH264DecoderMFT = new Guid("62CE7E72-4C71-4d20-B15D-452831A87D9D");

        public const int MFT_MESSAGE_COMMAND_FLUSH = 0, MFT_MESSAGE_NOTIFY_BEGIN_STREAMING = 0x10000000, MFT_MESSAGE_NOTIFY_START_OF_STREAM = 0x10000003;
        public const int MF_E_TRANSFORM_NEED_MORE_INPUT = unchecked((int)0xC00D6D72);
        public const int MF_E_TRANSFORM_STREAM_CHANGE = unchecked((int)0xC00D6D61);
        public const int MF_E_NO_EVENTS_AVAILABLE = unchecked((int)0xC00D3E80);
        public const uint MFT_OUTPUT_STREAM_PROVIDES_SAMPLES = 0x100;
        public const uint METransformNeedInput = 601, METransformHaveOutput = 602;

        static bool started;
        static readonly object startLock = new object();
        public static void Startup()
        {
            lock (startLock)
            {
                if (started) return;
                Check(MFStartup(0x00020070, 0), "MFStartup");
                started = true;
            }
        }

        public static IntPtr QI(IntPtr obj, Guid iid)
        {
            IntPtr p;
            return Marshal.QueryInterface(obj, ref iid, out p) >= 0 ? p : IntPtr.Zero;
        }

        /// <summary>ICodecAPI::SetValue（VARIANT：VT_UI4 / VT_BOOL）。不支援的設定回傳 false。</summary>
        public static bool CodecSet(IntPtr codec, Guid api, uint value, bool asBool)
        {
            if (codec == IntPtr.Zero) return false;
            IntPtr v = Marshal.AllocHGlobal(24);
            try
            {
                for (int i = 0; i < 24; i += 4) Marshal.WriteInt32(v, i, 0);
                if (asBool) { Marshal.WriteInt16(v, 0, 11); Marshal.WriteInt16(v, 8, (short)(value != 0 ? -1 : 0)); }
                else { Marshal.WriteInt16(v, 0, 19); Marshal.WriteInt32(v, 8, (int)value); }
                return Call<CodecSetFn>(codec, C_SetValue)(codec, ref api, v) >= 0;
            }
            finally { Marshal.FreeHGlobal(v); }
        }

        public static IntPtr VideoType(Guid subtype, int w, int h, int fps)
        {
            IntPtr t;
            Check(MFCreateMediaType(out t), "MFCreateMediaType");
            SetGuid(t, MF_MT_MAJOR_TYPE, MFMediaType_Video);
            SetGuid(t, MF_MT_SUBTYPE, subtype);
            SetU64(t, MF_MT_FRAME_SIZE, ((ulong)(uint)w << 32) | (uint)h);
            SetU64(t, MF_MT_FRAME_RATE, ((ulong)(uint)fps << 32) | 1);
            SetU64(t, MF_MT_PIXEL_ASPECT_RATIO, (1UL << 32) | 1);
            SetU32(t, MF_MT_INTERLACE_MODE, 2);   // progressive
            return t;
        }

        public static IntPtr SampleFrom(byte[] data, int len, long time, long duration)
        {
            IntPtr buf, sample;
            Check(MFCreateMemoryBuffer((uint)len, out buf), "MFCreateMemoryBuffer");
            try
            {
                IntPtr p; uint max, cur;
                Check(Call<LockFn>(buf, B_Lock)(buf, out p, out max, out cur), "Lock");
                Marshal.Copy(data, 0, p, len);
                Call<NoArgFn>(buf, B_Unlock)(buf);
                Call<SetLenFn>(buf, B_SetCurrentLength)(buf, (uint)len);
                Check(MFCreateSample(out sample), "MFCreateSample");
                Call<PtrInFn>(sample, S_AddBuffer)(sample, buf);
                Call<SetI64Fn>(sample, S_SetSampleTime)(sample, time);
                Call<SetI64Fn>(sample, S_SetSampleDuration)(sample, duration);
                return sample;
            }
            finally { Release(ref buf); }
        }

        public static byte[] SampleBytes(IntPtr sample)
        {
            IntPtr buf;
            Check(Call<PtrOutFn>(sample, S_ConvertToContiguousBuffer)(sample, out buf), "ConvertToContiguousBuffer");
            try
            {
                IntPtr p; uint max, cur;
                Check(Call<LockFn>(buf, B_Lock)(buf, out p, out max, out cur), "Lock");
                byte[] b = new byte[cur];
                Marshal.Copy(p, b, 0, (int)cur);
                Call<NoArgFn>(buf, B_Unlock)(buf);
                return b;
            }
            finally { Release(ref buf); }
        }
    }

    /// <summary>BGRA ↔ NV12（BT.709、全範圍）。兩端都用我們自己的轉換，所以顏色一致。</summary>
    static class Nv12
    {
        public static void FromBgra(int[] src, int w, int h, byte[] dst)
        {
            int cw = w / 2, ch = h / 2, uvBase = w * h;
            Parallel.For(0, ch, delegate (int cy)
            {
                for (int dy = 0; dy < 2; dy++)
                {
                    int y = cy * 2 + dy, o = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        int p = src[o + x];
                        int r = (p >> 16) & 255, g = (p >> 8) & 255, b = p & 255;
                        dst[o + x] = (byte)((13933 * r + 46871 * g + 4732 * b + 32768) >> 16);
                    }
                }
                int uo = uvBase + cy * w, s0 = cy * 2 * w, s1 = s0 + w;
                for (int cx = 0; cx < cw; cx++)
                {
                    int a = src[s0 + cx * 2], b2 = src[s0 + cx * 2 + 1], c = src[s1 + cx * 2], d = src[s1 + cx * 2 + 1];
                    int r = (((a >> 16) & 255) + ((b2 >> 16) & 255) + ((c >> 16) & 255) + ((d >> 16) & 255) + 2) >> 2;
                    int g = (((a >> 8) & 255) + ((b2 >> 8) & 255) + ((c >> 8) & 255) + ((d >> 8) & 255) + 2) >> 2;
                    int bl = ((a & 255) + (b2 & 255) + (c & 255) + (d & 255) + 2) >> 2;
                    int u = ((-7509 * r - 25259 * g + 32768 * bl + 32768) >> 16) + 128;
                    int v = ((32768 * r - 29763 * g - 3005 * bl + 32768) >> 16) + 128;
                    dst[uo + cx * 2] = (byte)(u < 0 ? 0 : u > 255 ? 255 : u);
                    dst[uo + cx * 2 + 1] = (byte)(v < 0 ? 0 : v > 255 ? 255 : v);
                }
            });
        }

        /// <summary>NV12（每列 stride 位元組、Y 平面高度 planeH）轉成 BGRA，只取左上 w×h。</summary>
        public static void ToBgra(IntPtr src, int stride, int planeH, int w, int h, IntPtr dst, int dstStride)
        {
            long uvStart = (long)stride * planeH;
            Parallel.For(0, h / 2, delegate (int cy)
            {
                byte[] y0 = new byte[w], y1 = new byte[w], uv = new byte[w + 1];
                int[] o0 = new int[w], o1 = new int[w];
                Marshal.Copy(new IntPtr(src.ToInt64() + (long)(cy * 2) * stride), y0, 0, w);
                Marshal.Copy(new IntPtr(src.ToInt64() + (long)(cy * 2 + 1) * stride), y1, 0, w);
                Marshal.Copy(new IntPtr(src.ToInt64() + uvStart + (long)cy * stride), uv, 0, w);
                for (int x = 0; x < w; x++)
                {
                    int u = uv[x & ~1] - 128, v = uv[(x & ~1) + 1] - 128;
                    int rv = 103206 * v + 32768, gu = -12276 * u - 30679 * v + 32768, bu = 121609 * u + 32768;
                    o0[x] = Pix(y0[x] << 16, rv, gu, bu);
                    o1[x] = Pix(y1[x] << 16, rv, gu, bu);
                }
                Marshal.Copy(o0, 0, new IntPtr(dst.ToInt64() + (long)(cy * 2) * dstStride), w);
                Marshal.Copy(o1, 0, new IntPtr(dst.ToInt64() + (long)(cy * 2 + 1) * dstStride), w);
            });
        }

        static int Pix(int yy, int rv, int gu, int bu)
        {
            int r = (yy + rv) >> 16, g = (yy + gu) >> 16, b = (yy + bu) >> 16;
            r = r < 0 ? 0 : r > 255 ? 255 : r; g = g < 0 ? 0 : g > 255 ? 255 : g; b = b < 0 ? 0 : b > 255 ? 255 : b;
            return unchecked((int)0xFF000000) | (r << 16) | (g << 8) | b;
        }
    }

    /// <summary>顯示卡硬體 H.264 編碼器（非同步 MFT）。找不到硬體編碼器時建構子丟出例外。</summary>
    sealed class H264Encoder : IDisposable
    {
        IntPtr mft, events, codec;
        public readonly int Width, Height;
        public readonly string Name;
        public bool HasCodecApi { get { return codec != IntPtr.Zero; } }
        readonly byte[] nv12;
        long frameNo;
        int needInput;
        public readonly int Fps;
        // 位元率控制：0 = CBR、2 = 不受限 VBR、3 = 固定品質（Quality 0-100）
        public static int RateMode = 2, Quality = -1, Qp = -1, MinQp = -1, MaxQp = -1;

        public bool MaxQpOk;
        /// <summary>接近無損（高畫質模式）：用很高的位元率，實際多少由被控端依網路調整。</summary>
        public readonly bool NearLossless;

        public H264Encoder(int w, int h, int kbps, int fps) : this(w, h, kbps, fps, false) { }

        public H264Encoder(int w, int h, int kbps, int fps, bool nearLossless)
        {
            Width = w; Height = h; Fps = fps; NearLossless = nearLossless;
            MF.Startup();
            MF.MFT_REGISTER_TYPE_INFO inT = new MF.MFT_REGISTER_TYPE_INFO { guidMajorType = MF.MFMediaType_Video, guidSubtype = MF.MFVideoFormat_NV12 };
            MF.MFT_REGISTER_TYPE_INFO outT = new MF.MFT_REGISTER_TYPE_INFO { guidMajorType = MF.MFMediaType_Video, guidSubtype = MF.MFVideoFormat_H264 };
            IntPtr arr; uint n;
            MF.Check(MF.MFTEnumEx(MF.MFT_CATEGORY_VIDEO_ENCODER, 0x4 | 0x40, ref inT, ref outT, out arr, out n), "MFTEnumEx");
            if (n == 0) throw new Exception(L.T("這台電腦沒有 H.264 硬體編碼器", "No hardware H.264 encoder on this PC"));
            Exception last = null;
            try
            {
                for (uint i = 0; i < n && mft == IntPtr.Zero; i++)
                {
                    IntPtr act = Marshal.ReadIntPtr(arr, (int)i * IntPtr.Size);
                    string name = MF.GetString(act, MF.MFT_FRIENDLY_NAME_Attribute) ?? "?";
                    try
                    {
                        Guid iid = MF.IID_IMFTransform;
                        IntPtr t;
                        MF.Check(MF.Call<MF.ActivateFn>(act, MF.Act_ActivateObject)(act, ref iid, out t), "ActivateObject");
                        mft = t;
                        Setup(w, h, kbps);
                        Name = name;
                    }
                    catch (Exception ex) { last = new Exception((last == null ? "" : last.Message + "；") + name + ": " + ex.Message); FreeMft(); }
                }
            }
            finally
            {
                for (uint i = 0; i < n; i++) { IntPtr a = Marshal.ReadIntPtr(arr, (int)i * IntPtr.Size); MF.Release(ref a); }
                Marshal.FreeCoTaskMem(arr);
            }
            if (mft == IntPtr.Zero) throw last ?? new Exception("encoder");
            nv12 = new byte[w * h * 3 / 2];
        }

        void Setup(int w, int h, int kbps)
        {
            IntPtr attrs;
            MF.Check(MF.Call<MF.PtrOutFn>(mft, MF.T_GetAttributes)(mft, out attrs), "GetAttributes");
            try
            {
                MF.SetU32(attrs, MF.MF_TRANSFORM_ASYNC_UNLOCK, 1);
                try { MF.SetU32(attrs, MF.MF_LOW_LATENCY, 1); } catch { }
            }
            finally { MF.Release(ref attrs); }
            events = MF.QI(mft, MF.IID_IMFMediaEventGenerator);
            if (events == IntPtr.Zero) throw new Exception("not async");
            codec = MF.QI(mft, MF.IID_ICodecAPI);

            // 編碼設定要在設定格式之前：低延遲、沒有 B 畫格、不定期插關鍵畫格（TCP 不會掉資料，只在開始或要求時送）
            MF.CodecSet(codec, MF.MF_LOW_LATENCY, 1, true);
            MF.CodecSet(codec, MF.CODECAPI_AVEncMPVDefaultBPictureCount, 0, false);
            MF.CodecSet(codec, MF.CODECAPI_AVEncCommonRateControlMode, (uint)RateMode, false);
            MF.CodecSet(codec, MF.CODECAPI_AVEncCommonMeanBitRate, (uint)kbps * 1000, false);
            MF.CodecSet(codec, MF.CODECAPI_AVEncCommonMaxBitRate, (uint)kbps * 2000, false);
            if (Quality >= 0) MF.CodecSet(codec, MF.CODECAPI_AVEncCommonQuality, (uint)Quality, false);
            if (Qp >= 0) { MF.CodecSet(codec, MF.CODECAPI_AVEncVideoEncodeQP, (uint)Qp, false); }
            if (MinQp >= 0) MF.CodecSet(codec, MF.CODECAPI_AVEncVideoMinQP, (uint)MinQp, false);
            // 接近無損只靠高位元率，不鎖最大量化參數：鎖住的話網路跟不上時位元率降不下來，單張太大會卡（實測 Quick Sync 中途也改不動）
            if (MaxQp >= 0) MaxQpOk = MF.CodecSet(codec, MF.CODECAPI_AVEncVideoMaxQP, (uint)MaxQp, false);
            MF.CodecSet(codec, MF.CODECAPI_AVEncMPVGOPSize, 0xFFFFFFFF, false);

            IntPtr outType = MF.VideoType(MF.MFVideoFormat_H264, w, h, Fps);
            try
            {
                MF.SetU32(outType, MF.MF_MT_AVG_BITRATE, (uint)kbps * 1000);
                MF.SetU32(outType, MF.MF_MT_MPEG2_PROFILE, 100);   // High profile
                MF.Check(MF.Call<MF.SetTypeFn>(mft, MF.T_SetOutputType)(mft, 0, outType, 0), "SetOutputType");
            }
            finally { MF.Release(ref outType); }
            IntPtr inType = MF.VideoType(MF.MFVideoFormat_NV12, w, h, Fps);
            try { MF.Check(MF.Call<MF.SetTypeFn>(mft, MF.T_SetInputType)(mft, 0, inType, 0), "SetInputType"); }
            finally { MF.Release(ref inType); }
            MF.Call<MF.ProcessMessageFn>(mft, MF.T_ProcessMessage)(mft, MF.MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, IntPtr.Zero);
            MF.Call<MF.ProcessMessageFn>(mft, MF.T_ProcessMessage)(mft, MF.MFT_MESSAGE_NOTIFY_START_OF_STREAM, IntPtr.Zero);
        }

        /// <summary>要求下一張是關鍵畫格（控制端可以從這張開始解）。</summary>
        public void ForceKeyFrame() { MF.CodecSet(codec, MF.CODECAPI_AVEncVideoForceKeyFrame, 1, false); }

        /// <summary>編碼中途改平均位元率（kbps）。回傳編碼器是否接受。</summary>
        public bool SetBitrate(int kbps)
        {
            return codec != IntPtr.Zero && MF.CodecSet(codec, MF.CODECAPI_AVEncCommonMeanBitRate, (uint)kbps * 1000, false);
        }

        /// <summary>壓一張畫面（BGRA，Width×Height）。回傳壓好的 H.264（Annex B）；硬體還沒吐出來時回傳 null（下次一起拿）。</summary>
        public byte[] Encode(int[] bgra)
        {
            Nv12.FromBgra(bgra, Width, Height, nv12);
            // 等編碼器要資料
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            byte[] got = null;
            while (needInput == 0)
            {
                byte[] o = Pump(true);
                if (o != null) got = Concat(got, o);
                if (needInput == 0 && sw.ElapsedMilliseconds > 500) throw new Exception("encoder stalled");
            }
            IntPtr sample = MF.SampleFrom(nv12, nv12.Length, frameNo * 10000000L / Fps, 10000000L / Fps);
            try { MF.Check(MF.Call<MF.ProcessInputFn>(mft, MF.T_ProcessInput)(mft, 0, sample, 0), "ProcessInput"); }
            finally { MF.Release(ref sample); }
            frameNo++;
            needInput--;
            // 低延遲模式下通常幾 ms 內就有輸出
            sw.Restart();
            while (sw.ElapsedMilliseconds < 100)
            {
                byte[] o = Pump(false);
                if (o != null) { got = Concat(got, o); break; }
                System.Threading.Thread.Sleep(0);
            }
            return got;
        }

        static byte[] Concat(byte[] a, byte[] b)
        {
            if (a == null) return b;
            byte[] r = new byte[a.Length + b.Length];
            Buffer.BlockCopy(a, 0, r, 0, a.Length);
            Buffer.BlockCopy(b, 0, r, a.Length, b.Length);
            return r;
        }

        /// <summary>處理一個事件（沒有事件時：wait=true 會稍等）。有輸出就回傳。</summary>
        byte[] Pump(bool wait)
        {
            IntPtr ev;
            int hr = MF.Call<MF.GetEventFn>(events, MF.G_GetEvent)(events, 1, out ev);   // MF_EVENT_FLAG_NO_WAIT
            if (hr == MF.MF_E_NO_EVENTS_AVAILABLE) { if (wait) System.Threading.Thread.Sleep(1); return null; }
            MF.Check(hr, "GetEvent");
            uint type;
            try { MF.Call<MF.EvTypeFn>(ev, MF.E_GetType)(ev, out type); }
            finally { MF.Release(ref ev); }
            if (type == MF.METransformNeedInput) { needInput++; return null; }
            if (type != MF.METransformHaveOutput) return null;
            MF.MFT_OUTPUT_DATA_BUFFER b = new MF.MFT_OUTPUT_DATA_BUFFER();
            uint status;
            hr = MF.Call<MF.ProcessOutputFn>(mft, MF.T_ProcessOutput)(mft, 0, 1, ref b, out status);
            if (b.pEvents != IntPtr.Zero) MF.Release(ref b.pEvents);
            if (hr == MF.MF_E_TRANSFORM_STREAM_CHANGE)
            {
                // 編碼器換了輸出格式（例如補上 SPS/PPS 資訊）：接受新的格式後繼續
                if (b.pSample != IntPtr.Zero) MF.Release(ref b.pSample);
                IntPtr nt;
                MF.Check(MF.Call<MF.GetAvailTypeFn>(mft, MF.T_GetOutputAvailableType)(mft, 0, 0, out nt), "GetOutputAvailableType");
                try { MF.Check(MF.Call<MF.SetTypeFn>(mft, MF.T_SetOutputType)(mft, 0, nt, 0), "SetOutputType"); }
                finally { MF.Release(ref nt); }
                return null;
            }
            if (hr < 0) { if (b.pSample != IntPtr.Zero) MF.Release(ref b.pSample); MF.Check(hr, "ProcessOutput"); }
            try { return b.pSample == IntPtr.Zero ? null : MF.SampleBytes(b.pSample); }
            finally { MF.Release(ref b.pSample); }
        }

        void FreeMft()
        {
            MF.Release(ref codec);
            MF.Release(ref events);
            MF.Release(ref mft);
        }

        public void Dispose() { FreeMft(); }
    }

    /// <summary>Windows 內建的 H.264 解碼器（同步 MFT），輸出 NV12。</summary>
    sealed class H264Decoder : IDisposable
    {
        IntPtr mft;
        int outW, outH, stride, planeH;
        uint outSize;
        bool providesSamples;
        long t;

        public H264Decoder()
        {
            MF.Startup();
            object o = Activator.CreateInstance(Type.GetTypeFromCLSID(MF.CLSID_MSH264DecoderMFT));
            IntPtr unk = Marshal.GetIUnknownForObject(o);
            try { mft = MF.QI(unk, MF.IID_IMFTransform); }
            finally { Marshal.Release(unk); Marshal.ReleaseComObject(o); }
            if (mft == IntPtr.Zero) throw new Exception("H.264 decoder");
            IntPtr attrs;
            if (MF.Call<MF.PtrOutFn>(mft, MF.T_GetAttributes)(mft, out attrs) >= 0)
            {
                try { MF.SetU32(attrs, MF.MF_LOW_LATENCY, 1); } catch { }
                MF.Release(ref attrs);
            }
            IntPtr codec = MF.QI(mft, MF.IID_ICodecAPI);
            MF.CodecSet(codec, MF.MF_LOW_LATENCY, 1, true);
            MF.Release(ref codec);
            IntPtr inType;
            MF.Check(MF.MFCreateMediaType(out inType), "MFCreateMediaType");
            try
            {
                MF.SetGuid(inType, MF.MF_MT_MAJOR_TYPE, MF.MFMediaType_Video);
                MF.SetGuid(inType, MF.MF_MT_SUBTYPE, MF.MFVideoFormat_H264);
                MF.Check(MF.Call<MF.SetTypeFn>(mft, MF.T_SetInputType)(mft, 0, inType, 0), "SetInputType");
            }
            finally { MF.Release(ref inType); }
            PickOutput();
            MF.Call<MF.ProcessMessageFn>(mft, MF.T_ProcessMessage)(mft, MF.MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, IntPtr.Zero);
            MF.Call<MF.ProcessMessageFn>(mft, MF.T_ProcessMessage)(mft, MF.MFT_MESSAGE_NOTIFY_START_OF_STREAM, IntPtr.Zero);
        }

        void PickOutput()
        {
            for (uint i = 0; ; i++)
            {
                IntPtr type;
                if (MF.Call<MF.GetAvailTypeFn>(mft, MF.T_GetOutputAvailableType)(mft, 0, i, out type) < 0) throw new Exception("no NV12 output");
                try
                {
                    Guid sub;
                    if (!MF.GetGuid(type, MF.MF_MT_SUBTYPE, out sub) || sub != MF.MFVideoFormat_NV12) continue;
                    MF.Check(MF.Call<MF.SetTypeFn>(mft, MF.T_SetOutputType)(mft, 0, type, 0), "SetOutputType");
                    ulong fs;
                    if (MF.GetU64(type, MF.MF_MT_FRAME_SIZE, out fs)) { outW = (int)(fs >> 32); outH = (int)(fs & 0xffffffff); }
                    uint st;
                    stride = MF.GetU32(type, MF.MF_MT_DEFAULT_STRIDE, out st) && (int)st > 0 ? (int)st : outW;
                    planeH = outH;
                    break;
                }
                finally { MF.Release(ref type); }
            }
            MF.MFT_OUTPUT_STREAM_INFO info;
            MF.Check(MF.Call<MF.StreamInfoFn>(mft, MF.T_GetOutputStreamInfo)(mft, 0, out info), "GetOutputStreamInfo");
            providesSamples = (info.dwFlags & MF.MFT_OUTPUT_STREAM_PROVIDES_SAMPLES) != 0;
            outSize = Math.Max(info.cbSize, (uint)(stride * planeH * 3 / 2));
        }

        /// <summary>送進一段 H.264；有解出畫面就寫到 dst（BGRA，w×h，dstStride），回傳 true。</summary>
        public bool Decode(byte[] data, int w, int h, IntPtr dst, int dstStride)
        {
            IntPtr sample = MF.SampleFrom(data, data.Length, t, 166666);
            t += 166666;
            try { MF.Check(MF.Call<MF.ProcessInputFn>(mft, MF.T_ProcessInput)(mft, 0, sample, 0), "ProcessInput"); }
            finally { MF.Release(ref sample); }
            bool any = false;
            while (true)
            {
                IntPtr outSample = IntPtr.Zero, buf = IntPtr.Zero;
                if (!providesSamples)
                {
                    MF.Check(MF.MFCreateSample(out outSample), "MFCreateSample");
                    MF.Check(MF.MFCreateMemoryBuffer(outSize, out buf), "MFCreateMemoryBuffer");
                    MF.Call<MF.PtrInFn>(outSample, MF.S_AddBuffer)(outSample, buf);
                    MF.Release(ref buf);
                }
                MF.MFT_OUTPUT_DATA_BUFFER b = new MF.MFT_OUTPUT_DATA_BUFFER();
                b.pSample = outSample;
                uint status;
                int hr = MF.Call<MF.ProcessOutputFn>(mft, MF.T_ProcessOutput)(mft, 0, 1, ref b, out status);
                if (b.pEvents != IntPtr.Zero) MF.Release(ref b.pEvents);
                try
                {
                    if (hr == MF.MF_E_TRANSFORM_NEED_MORE_INPUT) return any;
                    if (hr == MF.MF_E_TRANSFORM_STREAM_CHANGE) { PickOutput(); continue; }
                    MF.Check(hr, "ProcessOutput");
                    IntPtr cb;
                    MF.Check(MF.Call<MF.PtrOutFn>(b.pSample, MF.S_ConvertToContiguousBuffer)(b.pSample, out cb), "ConvertToContiguousBuffer");
                    try
                    {
                        IntPtr p; uint max, cur;
                        MF.Check(MF.Call<MF.LockFn>(cb, MF.B_Lock)(cb, out p, out max, out cur), "Lock");
                        try
                        {
                            int ph = planeH;
                            if (cur > 0 && stride > 0) ph = (int)(cur / (uint)stride * 2 / 3);   // 實際的平面高度（可能補到 16 的倍數）
                            Nv12.ToBgra(p, stride, ph, Math.Min(w, outW), Math.Min(h, Math.Min(outH, ph)), dst, dstStride);
                        }
                        finally { MF.Call<MF.NoArgFn>(cb, MF.B_Unlock)(cb); }
                    }
                    finally { MF.Release(ref cb); }
                    any = true;
                }
                finally
                {
                    if (b.pSample != outSample && b.pSample != IntPtr.Zero) MF.Release(ref b.pSample);
                    MF.Release(ref outSample);
                }
            }
        }

        public void Dispose() { MF.Release(ref mft); }
    }
}
