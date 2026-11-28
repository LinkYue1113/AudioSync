// 不用麦克风的延时估算：拿"设备类型 + 驱动上报的流延迟"当近似值，
// 把各设备的延时补齐到同一个基准。速度是毫秒级，精度是几十毫秒级（蓝牙尤其不准），
// 所以只作为初值，之后可以按听感用每行的 5ms 步进微调。
using System;
using System.Collections.Generic;

namespace AudioSync.Core
{
    internal sealed class EstimateEntry
    {
        public string Name;
        public string Enumerator;
        public int ReportedMs;
        public int BaseMs;
        public int OldDelayMs;
        public int NewDelayMs;

        public int TotalMs { get { return BaseMs + ReportedMs; } }
    }

    internal sealed class EstimateReport
    {
        public bool Ok;
        public string Error;
        public int BluetoothMs;
        public readonly List<EstimateEntry> Entries = new List<EstimateEntry>();
    }

    internal static class LatencyEstimate
    {
        /// <summary>按设备类型估算每台的声学延迟，并把延时补齐到最慢的那台。</summary>
        public static EstimateReport Run(List<DeviceSink> sinks, int bluetoothMs, Action<int, int> progress)
        {
            EstimateReport rep = new EstimateReport();
            rep.BluetoothMs = bluetoothMs;

            Dictionary<string, DeviceInfo> map = new Dictionary<string, DeviceInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (DeviceInfo d in DeviceCatalog.Enumerate(Interop.EDataFlow.Render, false))
            {
                if (d != null && d.Id != null) map[d.Id] = d;
            }

            int n = sinks.Count;
            for (int i = 0; i < n; i++)
            {
                DeviceSink s = sinks[i];
                if (progress != null) progress(i, n);

                EstimateEntry e = new EstimateEntry();
                e.Name = s.Name;
                e.OldDelayMs = s.DelayMs;

                DeviceInfo info;
                if (map.TryGetValue(s.Id, out info))
                {
                    e.Enumerator = info.Enumerator;
                    e.ReportedMs = info.ReportedLatencyMs;
                    e.BaseMs = BaseFor(info, bluetoothMs);
                }
                else
                {
                    e.Enumerator = "";
                    e.ReportedMs = 0;
                    e.BaseMs = 15;
                }
                rep.Entries.Add(e);
            }

            if (rep.Entries.Count == 0)
            {
                rep.Error = "没有可估算的设备。";
                return rep;
            }

            int max = 0;
            foreach (EstimateEntry e in rep.Entries)
            {
                if (e.TotalMs > max) max = e.TotalMs;
            }

            for (int i = 0; i < n; i++)
            {
                EstimateEntry e = rep.Entries[i];
                int need = (int)Math.Round((max - e.TotalMs) / 5.0) * 5;
                if (need < 0) need = 0;
                if (need > 2000) need = 2000;
                e.NewDelayMs = need;
                sinks[i].DelayMs = need;
            }

            rep.Ok = true;
            return rep;
        }

        /// <summary>按枚举器/名字猜一个典型延迟（ms）。</summary>
        public static int BaseFor(DeviceInfo d, int bluetoothMs)
        {
            string en = (d.Enumerator == null ? "" : d.Enumerator).ToUpperInvariant();
            string name = (d.Name == null ? "" : d.Name).ToUpperInvariant();

            if (en.Contains("BTHENUM") || en.Contains("BTH") || name.Contains("BLUETOOTH"))
            {
                return bluetoothMs;                     // 蓝牙 A2DP：编解码 + 传输，最大的一块
            }
            if (en.Contains("USB"))
            {
                return 12;                              // USB 声卡
            }
            if (name.Contains("HDMI") || name.Contains("DISPLAY") || name.Contains("NVIDIA")
                || name.Contains("AMD") || name.Contains("INTEL"))
            {
                return 25;                              // HDMI 出去还要过显示器的音频处理
            }
            if (name.Contains("虚拟") || name.Contains("VIRTUAL") || name.Contains("VOICE")
                || name.Contains("VB-AUDIO") || en.Contains("ROOT") || en.Contains("SWD"))
            {
                return 20;                              // 虚拟声卡（还会再被转发一层）
            }
            if (en.Contains("HDAUDIO"))
            {
                return 10;                              // 板载声卡
            }
            if (en.Contains("PCI"))
            {
                return 8;                               // 独立声卡
            }
            return 15;
        }
    }
}
