// WASAPI (Windows Audio Session API) COM 互操作声明。
// 全部手写，不依赖 NAudio / Windows API Code Pack，只依赖 .NET Framework 4.8 自带程序集。
using System;
using System.Runtime.InteropServices;

namespace AudioSync.Interop
{
    // ------------------------------------------------------------------ 枚举 / 常量

    internal enum EDataFlow
    {
        Render = 0,
        Capture = 1,
        All = 2
    }

    internal enum ERole
    {
        Console = 0,
        Multimedia = 1,
        Communications = 2
    }

    [Flags]
    internal enum DeviceState : uint
    {
        Active = 0x00000001,
        Disabled = 0x00000002,
        NotPresent = 0x00000004,
        Unplugged = 0x00000008,
        All = 0x0000000F
    }

    internal enum AudioClientShareMode
    {
        Shared = 0,
        Exclusive = 1
    }

    [Flags]
    internal enum AudioClientStreamFlags : uint
    {
        None = 0x00000000,
        CrossProcess = 0x00010000,
        Loopback = 0x00020000,
        EventCallback = 0x00040000,
        NoPersist = 0x00080000,
        RateAdjust = 0x00100000,
        SrcDefaultQuality = 0x08000000,
        AutoConvertPcm = 0x80000000
    }

    internal static class ComConstants
    {
        public const int CLSCTX_ALL = 0x17;
        public const int STGM_READ = 0x00000000;
        public const ushort VT_LPWSTR = 31;

        public const int WAIT_OBJECT_0 = 0;
        public const int WAIT_TIMEOUT = 258;

        public const int AUDCLNT_E_DEVICE_INVALIDATED = unchecked((int)0x88890004);
        public const int AUDCLNT_E_SERVICE_NOT_RUNNING = unchecked((int)0x88890010);
        public const int AUDCLNT_E_UNSUPPORTED_FORMAT = unchecked((int)0x88890008);
    }

    // ------------------------------------------------------------------ 结构体

    [StructLayout(LayoutKind.Sequential)]
    internal struct PROPERTYKEY
    {
        public Guid fmtid;
        public int pid;

        public PROPERTYKEY(Guid fmtid, int pid)
        {
            this.fmtid = fmtid;
            this.pid = pid;
        }
    }

    // PROPVARIANT 在 x64 上为 24 字节：4 个 ushort 头 + 16 字节 union。
    [StructLayout(LayoutKind.Sequential)]
    internal struct PROPVARIANT
    {
        public ushort vt;
        public ushort r1;
        public ushort r2;
        public ushort r3;
        public IntPtr p1;
        public IntPtr p2;
    }

    // ------------------------------------------------------------------ 属性键

    internal static class PropertyKeys
    {
        // {A45C254E-DF1C-4EFD-8020-67D146A850E0}, 14
        public static readonly PROPERTYKEY DeviceFriendlyName =
            new PROPERTYKEY(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);

        // {026E516E-B814-414B-83CD-856D6FEF4822}, 2
        public static readonly PROPERTYKEY DeviceInterfaceFriendlyName =
            new PROPERTYKEY(new Guid("026E516E-B814-414B-83CD-856D6FEF4822"), 2);

        // {1DA5D803-D492-4EDD-8C23-E0C0FFEE7F0E}, 0
        public static readonly PROPERTYKEY AudioEndpointFormFactor =
            new PROPERTYKEY(new Guid("1DA5D803-D492-4EDD-8C23-E0C0FFEE7F0E"), 0);

        // {A45C254E-DF1C-4EFD-8020-67D146A850E0}, 24 —— 设备由谁枚举出来：BTHENUM / USB / HDAUDIO / PCI / ROOT…
        public static readonly PROPERTYKEY DeviceEnumeratorName =
            new PROPERTYKEY(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 24);
    }

    // ------------------------------------------------------------------ COM 接口

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(EDataFlow dataFlow, DeviceState stateMask, out IMMDeviceCollection devices);

        [PreserveSig]
        int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice endpoint);

        [PreserveSig]
        int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);

        [PreserveSig]
        int RegisterEndpointNotificationCallback(IntPtr client);

        [PreserveSig]
        int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    internal class MMDeviceEnumeratorComObject
    {
    }

    [ComImport]
    [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceCollection
    {
        [PreserveSig]
        int GetCount(out int count);

        [PreserveSig]
        int Item(int index, out IMMDevice device);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, int clsCtx, IntPtr activationParams,
                     [MarshalAs(UnmanagedType.IUnknown)] out object iface);

        [PreserveSig]
        int OpenPropertyStore(int access, out IPropertyStore properties);

        [PreserveSig]
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);

        [PreserveSig]
        int GetState(out DeviceState state);
    }

    [ComImport]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPropertyStore
    {
        [PreserveSig]
        int GetCount(out uint count);

        [PreserveSig]
        int GetAt(uint index, out PROPERTYKEY key);

        [PreserveSig]
        int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);

        [PreserveSig]
        int SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);

        [PreserveSig]
        int Commit();
    }

    [ComImport]
    [Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioClient
    {
        [PreserveSig]
        int Initialize(AudioClientShareMode shareMode,
                       AudioClientStreamFlags streamFlags,
                       long bufferDuration,      // 100ns 单位
                       long periodicity,         // 100ns 单位
                       IntPtr format,            // WAVEFORMATEX*
                       IntPtr audioSessionGuid);

        [PreserveSig]
        int GetBufferSize(out uint bufferFrames);

        [PreserveSig]
        int GetStreamLatency(out long latency);

        [PreserveSig]
        int GetCurrentPadding(out uint paddingFrames);

        [PreserveSig]
        int IsFormatSupported(AudioClientShareMode shareMode, IntPtr format, out IntPtr closestMatch);

        [PreserveSig]
        int GetMixFormat(out IntPtr deviceFormat);

        [PreserveSig]
        int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);

        [PreserveSig]
        int Start();

        [PreserveSig]
        int Stop();

        [PreserveSig]
        int Reset();

        [PreserveSig]
        int SetEventHandle(IntPtr eventHandle);

        [PreserveSig]
        int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport]
    [Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioCaptureClient
    {
        [PreserveSig]
        int GetBuffer(out IntPtr data,
                      out uint framesAvailable,
                      out uint flags,
                      out long devicePosition,
                      out long qpcPosition);

        [PreserveSig]
        int ReleaseBuffer(uint frames);

        [PreserveSig]
        int GetNextPacketSize(out uint packetFrames);
    }

    [ComImport]
    [Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioRenderClient
    {
        [PreserveSig]
        int GetBuffer(uint framesRequested, out IntPtr data);

        [PreserveSig]
        int ReleaseBuffer(uint framesWritten, uint flags);
    }

    // ------------------------------------------------------------------ P/Invoke

    internal static class NativeMethods
    {
        [DllImport("ole32.dll", ExactSpelling = true)]
        public static extern int CoInitializeEx(IntPtr reserved, uint coInit);

        [DllImport("ole32.dll", ExactSpelling = true)]
        public static extern void CoUninitialize();

        [DllImport("ole32.dll", ExactSpelling = true)]
        public static extern int PropVariantClear(ref PROPVARIANT pv);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr CreateEvent(IntPtr attrs, bool manualReset, bool initialState, IntPtr name);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern int WaitForSingleObject(IntPtr handle, int milliseconds);

        public const uint COINIT_MULTITHREADED = 0x0;
        public const uint COINIT_APARTMENTTHREADED = 0x2;
    }

    // ------------------------------------------------------------------ 便捷封装

    internal static class Wasapi
    {
        public static readonly Guid IID_IAudioClient = new Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
        public static readonly Guid IID_IAudioCaptureClient = new Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317");
        public static readonly Guid IID_IAudioRenderClient = new Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2");

        public static IMMDeviceEnumerator CreateEnumerator()
        {
            return (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
        }

        public static IMMDevice GetDefaultEndpoint(EDataFlow flow, ERole role)
        {
            IMMDeviceEnumerator en = CreateEnumerator();
            IMMDevice dev;
            int hr = en.GetDefaultAudioEndpoint(flow, role, out dev);
            if (hr != 0 || dev == null) return null;
            return dev;
        }

        public static IAudioClient ActivateClient(IMMDevice device)
        {
            Guid iid = IID_IAudioClient;
            object obj;
            int hr = device.Activate(ref iid, ComConstants.CLSCTX_ALL, IntPtr.Zero, out obj);
            if (hr != 0 || obj == null)
            {
                Marshal.ThrowExceptionForHR(hr);
            }
            return (IAudioClient)obj;
        }

        public static IAudioCaptureClient GetCaptureClient(IAudioClient client)
        {
            Guid iid = IID_IAudioCaptureClient;
            object obj;
            int hr = client.GetService(ref iid, out obj);
            if (hr != 0 || obj == null)
            {
                Marshal.ThrowExceptionForHR(hr);
            }
            return (IAudioCaptureClient)obj;
        }

        public static IAudioRenderClient GetRenderClient(IAudioClient client)
        {
            Guid iid = IID_IAudioRenderClient;
            object obj;
            int hr = client.GetService(ref iid, out obj);
            if (hr != 0 || obj == null)
            {
                Marshal.ThrowExceptionForHR(hr);
            }
            return (IAudioRenderClient)obj;
        }

        /// <summary>读取设备友好名称（失败时返回空串，绝不抛异常）。</summary>
        public static string GetFriendlyName(IMMDevice device, PROPERTYKEY key)
        {
            IPropertyStore store = null;
            try
            {
                if (device.OpenPropertyStore(ComConstants.STGM_READ, out store) != 0 || store == null) return null;

                PROPVARIANT pv;
                if (store.GetValue(ref key, out pv) != 0) return null;

                string result = null;
                try
                {
                    if (pv.vt == ComConstants.VT_LPWSTR && pv.p1 != IntPtr.Zero)
                    {
                        result = Marshal.PtrToStringUni(pv.p1);
                    }
                }
                finally
                {
                    NativeMethods.PropVariantClear(ref pv);
                }
                return result;
            }
            catch (Exception)
            {
                return null;
            }
            finally
            {
                if (store != null) Marshal.ReleaseComObject(store);
            }
        }

        /// <summary>字符串文件名不安全字符替换，用于设置文件键。</summary>
        public static string SafeName(string s)
        {
            if (s == null) return "";
            return s.Replace("\r", " ").Replace("\n", " ").Replace("=", "-");
        }
    }
}
