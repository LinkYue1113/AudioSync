// 音频设备枚举与查询。
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AudioSync.Interop;

namespace AudioSync.Core
{
    internal sealed class DeviceInfo
    {
        public string Id;
        public string Name;
        public EDataFlow Flow;
        public DeviceState State;
        public WaveFormatInfo MixFormat;
        public bool IsDefault;
        public string Enumerator = "";      // BTHENUM / USB / HDAUDIO / PCI / ROOT …
        public int ReportedLatencyMs;       // 驱动上报的流延迟（不含蓝牙编解码/音箱处理）

        public string DisplayName
        {
            get
            {
                string n = string.IsNullOrEmpty(Name) ? Id : Name;
                return IsDefault ? n + "  ★默认" : n;
            }
        }

        public override string ToString()
        {
            return DisplayName;
        }
    }

    internal static class DeviceCatalog
    {
        /// <summary>枚举所有“活动”端点；inactive 时也包含被禁用/未插入的设备。</summary>
        public static List<DeviceInfo> Enumerate(EDataFlow flow, bool onlyActive)
        {
            List<DeviceInfo> result = new List<DeviceInfo>();
            IMMDeviceEnumerator en = null;
            IMMDeviceCollection col = null;
            try
            {
                en = Wasapi.CreateEnumerator();
                int hr = en.EnumAudioEndpoints(flow, onlyActive ? DeviceState.Active : DeviceState.All, out col);
                if (hr != 0 || col == null) return result;

                string defaultId = GetDefaultId(en, flow);

                int count;
                if (col.GetCount(out count) != 0) return result;

                for (int i = 0; i < count; i++)
                {
                    IMMDevice dev;
                    if (col.Item(i, out dev) != 0 || dev == null) continue;
                    try
                    {
                        DeviceInfo info = Describe(dev, flow);
                        if (info == null) continue;
                        info.IsDefault = defaultId != null && info.Id == defaultId;
                        result.Add(info);
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(dev);
                    }
                }
            }
            catch (Exception)
            {
                // 枚举失败时返回已收集到的部分
            }
            finally
            {
                if (col != null) Marshal.ReleaseComObject(col);
                if (en != null) Marshal.ReleaseComObject(en);
            }
            return result;
        }

        private static string GetDefaultId(IMMDeviceEnumerator en, EDataFlow flow)
        {
            IMMDevice dev = null;
            try
            {
                if (en.GetDefaultAudioEndpoint(flow, ERole.Console, out dev) != 0 || dev == null) return null;
                string id;
                if (dev.GetId(out id) != 0) return null;
                return id;
            }
            catch (Exception)
            {
                return null;
            }
            finally
            {
                if (dev != null) Marshal.ReleaseComObject(dev);
            }
        }

        public static DeviceInfo Describe(IMMDevice dev, EDataFlow flow)
        {
            DeviceInfo info = new DeviceInfo();
            info.Flow = flow;

            string id;
            if (dev.GetId(out id) != 0 || string.IsNullOrEmpty(id)) return null;
            info.Id = id;

            DeviceState state;
            dev.GetState(out state);
            info.State = state;

            string name = Wasapi.GetFriendlyName(dev, PropertyKeys.DeviceFriendlyName);
            if (string.IsNullOrEmpty(name))
            {
                name = Wasapi.GetFriendlyName(dev, PropertyKeys.DeviceInterfaceFriendlyName);
            }
            info.Name = string.IsNullOrEmpty(name) ? id : name;

            string enumerator = Wasapi.GetFriendlyName(dev, PropertyKeys.DeviceEnumeratorName);
            info.Enumerator = enumerator == null ? "" : enumerator.Trim();

            try
            {
                IAudioClient client = Wasapi.ActivateClient(dev);
                if (client != null)
                {
                    IntPtr p;
                    if (client.GetMixFormat(out p) == 0 && p != IntPtr.Zero)
                    {
                        info.MixFormat = WaveFormatInfo.FromNative(p);
                        Marshal.FreeCoTaskMem(p);
                    }

                    long latency;
                    if (client.GetStreamLatency(out latency) == 0 && latency > 0)
                    {
                        info.ReportedLatencyMs = (int)Math.Round(latency / 10000.0);
                    }
                    Marshal.ReleaseComObject(client);
                }
            }
            catch (Exception)
            {
                info.MixFormat = null;
            }

            return info;
        }

        public static IMMDevice Open(string id)
        {
            IMMDeviceEnumerator en = Wasapi.CreateEnumerator();
            try
            {
                IMMDevice dev;
                if (en.GetDevice(id, out dev) != 0) return null;
                return dev;
            }
            finally
            {
                Marshal.ReleaseComObject(en);
            }
        }
    }
}
