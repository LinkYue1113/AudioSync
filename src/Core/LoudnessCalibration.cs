// 响度平衡：用麦克风逐台测量每个输出设备的实际响度，把音量补到"耳朵听起来一样大"。
using System;
using System.Collections.Generic;
using System.Threading;

namespace AudioSync.Core
{
    internal sealed class CalibrationEntry
    {
        public DeviceSink Sink;
        public string Name;
        public double MeasuredDb = -120;
        public double MeasuredDbAfter = -120;
        public int OldVolume;
        public int NewVolume;
        public string Note = "";
    }

    internal sealed class CalibrationReport
    {
        public bool Ok;
        public string Error;
        public string MicName = "";
        public double SpreadDb;
        public double BaseDb;
        public readonly List<CalibrationEntry> Entries = new List<CalibrationEntry>();
    }

    internal static class LoudnessCalibration
    {
        private const int SettleMs = 350;       // 每台设备开声后等待稳定
        private const int MeasureMs = 600;      // 测量窗口
        private const int MinVolume = 2;        // 最小音量（%），再小就等于没声音了
        private const double SilenceDb = -85;   // 低于这个视为"没测到声音"

        /// <summary>
        /// 逐台播放测试音、用麦克风测响度，再把各设备音量调到同一响度。
        /// progress(done, total) 会从工作线程回调。
        /// </summary>
        public static CalibrationReport Run(List<DeviceSink> sinks, string micId, string micName, Action<int, int> progress)
        {
            return Run(sinks, micId, micName, progress, false);
        }

        /// <summary>
        /// useLoopback=true 时不用麦克风，而是录"该设备自己的环回"，测的是纯数字电平
        /// （用于无人值守自检：验证测量->增益->复测这条链路是否算对）。
        /// </summary>
        public static CalibrationReport Run(List<DeviceSink> sinks, string micId, string micName, Action<int, int> progress, bool useLoopback)
        {
            CalibrationReport rep = new CalibrationReport();
            rep.MicName = useLoopback ? "环回（软件自检）" : micName;

            foreach (DeviceSink s in sinks)
            {
                CalibrationEntry e = new CalibrationEntry();
                e.Sink = s;
                e.Name = s.Name;
                e.OldVolume = s.VolumePercent;
                e.NewVolume = e.OldVolume;
                rep.Entries.Add(e);
            }

            CaptureWorker mic = null;
            if (!useLoopback)
            {
                mic = new CaptureWorker(micId, SourceKind.Input, 2000);
                mic.Start();
                if (!mic.WaitReady(6000) || mic.Error != null)
                {
                    mic.RequestStop();
                    mic.Join(1000);
                    rep.Error = "麦克风打不开：" + (mic.Error != null ? mic.Error : "超时");
                    return rep;
                }
            }

            try
            {
                // 第一遍：用麦克风时先把每台都开到 100%，测它们的"满音量响度"
                bool forceFull = !useLoopback;
                for (int i = 0; i < rep.Entries.Count; i++)
                {
                    if (progress != null) progress(i, rep.Entries.Count * 2);
                    rep.Entries[i].MeasuredDb = MeasureOne(rep.Entries[i].Sink, mic, forceFull);
                }

                // 只能往下压（音量最多 100%），所以基准取"最轻的那台"：
                // 把响的都压到和它一样，才不会有人被 100% 卡住。
                double maxDb = double.NegativeInfinity;
                double minDb = double.PositiveInfinity;
                foreach (CalibrationEntry e in rep.Entries)
                {
                    if (e.MeasuredDb <= SilenceDb) continue;
                    if (e.MeasuredDb > maxDb) maxDb = e.MeasuredDb;
                    if (e.MeasuredDb < minDb) minDb = e.MeasuredDb;
                }

                if (maxDb <= SilenceDb)
                {
                    rep.Error = "没有测到声音：请确认麦克风可用、扬声器未静音、音量不为 0。";
                    return rep;
                }

                rep.BaseDb = minDb;
                Correct(rep.Entries, minDb);

                // 复测；残差大就再修一轮（应对设备端动态处理这类非线性）
                for (int round = 0; round < 2; round++)
                {
                    double afterMax = double.NegativeInfinity;
                    double afterMin = double.PositiveInfinity;
                    for (int i = 0; i < rep.Entries.Count; i++)
                    {
                        if (progress != null) progress(rep.Entries.Count + i, rep.Entries.Count * 2);
                        CalibrationEntry e = rep.Entries[i];
                        if (e.MeasuredDb <= SilenceDb) continue;
                        e.MeasuredDbAfter = MeasureOne(e.Sink, mic, false);
                        if (e.MeasuredDbAfter > afterMax) afterMax = e.MeasuredDbAfter;
                        if (e.MeasuredDbAfter < afterMin) afterMin = e.MeasuredDbAfter;
                    }

                    rep.SpreadDb = afterMax > afterMin ? afterMax - afterMin : 0.0;
                    if (rep.SpreadDb <= 1.0 || round == 1) break;

                    // 用复测结果再修一次，目标仍是最响的那台
                    foreach (CalibrationEntry e in rep.Entries)
                    {
                        if (e.MeasuredDb > SilenceDb) e.MeasuredDb = e.MeasuredDbAfter;
                    }
                    Correct(rep.Entries, afterMin);
                }

                foreach (CalibrationEntry e in rep.Entries) e.NewVolume = e.Sink.VolumePercent;
                rep.Ok = true;
                return rep;
            }
            catch (Exception ex)
            {
                rep.Error = ex.Message;
                return rep;
            }
            finally
            {
                if (mic != null)
                {
                    mic.RequestStop();
                    mic.Join(1500);
                }
            }
        }

        /// <summary>按最新测量值把各设备音量往"最响的那台"对齐（乘法修正，可重复调用）。</summary>
        private static void Correct(List<CalibrationEntry> entries, double maxDb)
        {
            foreach (CalibrationEntry e in entries)
            {
                if (e.MeasuredDb <= SilenceDb)
                {
                    if (e.Note.Length == 0) e.Note = "没测到声音（设备未出声？）";
                    e.NewVolume = e.Sink.VolumePercent;
                    continue;
                }

                double gainDb = maxDb - e.MeasuredDb;
                int cur = e.Sink.VolumePercent;
                double target = cur * Math.Pow(10.0, gainDb / 20.0);
                int v = (int)Math.Round(target);
                if (v > 100) v = 100;
                if (v < MinVolume)
                {
                    v = MinVolume;
                    if (e.Note.Length == 0 && gainDb < -1.0) e.Note = "差 " + Math.Round(-gainDb) + "dB，已到最小音量";
                }
                e.Sink.VolumePercent = v;
                e.NewVolume = v;
            }
        }

        /// <summary>
        /// 挑一个真的能"听到声音"的录音设备：优先默认麦克风，但跳过"立体声混音"这类
        /// 只能听到本板载声卡的虚拟设备（用它们测其他声卡必然是静音）。
        /// </summary>
        public static DeviceInfo PickMic(List<DeviceInfo> caps)
        {
            if (caps == null || caps.Count == 0) return null;

            DeviceInfo def = null;
            DeviceInfo firstReal = null;
            DeviceInfo firstAny = caps[0];

            foreach (DeviceInfo d in caps)
            {
                if (d.IsDefault && def == null) def = d;
                if (firstReal == null && !IsStereoMix(d)) firstReal = d;
            }

            if (def != null && !IsStereoMix(def)) return def;
            if (firstReal != null) return firstReal;
            return def != null ? def : firstAny;
        }

        /// <summary>名字里带"混音/Mix/Loopback"的基本都是立体声混音（环回）设备。</summary>
        public static bool IsStereoMix(DeviceInfo d)
        {
            if (d == null) return false;
            string n = (d.Name == null ? "" : d.Name) + " " + (d.DisplayName == null ? "" : d.DisplayName);
            n = n.ToLowerInvariant();
            return n.Contains("混音") || n.Contains("stereo mix") || n.Contains("stereomix")
                || n.Contains("what u hear") || n.Contains("loopback") || n.Contains("立体声混音");
        }

        /// <summary>让一台设备单独以 100% 音量播放测试音，返回麦克风测到的 dBFS。</summary>
        /// <summary>仅自检用：注入"测量"结果，用来在没有任何声卡/麦克风的条件下验证算法。</summary>
        internal static Func<DeviceSink, double> MeasurementOverride;

        private static double MeasureOne(DeviceSink sink, CaptureWorker mic, bool forceFull)
        {
            if (MeasurementOverride != null)
            {
                if (forceFull) sink.VolumePercent = 100;
                return MeasurementOverride(sink);
            }
            if (mic == null) return MeasureOneLoopback(sink, forceFull);

            double rms = 0.0;
            AudioEngine engine = new AudioEngine();
            try
            {
                engine.MasterGain = 1f;
                sink.Muted = false;
                if (forceFull) sink.VolumePercent = 100;
                sink.DelayMs = 0;
                sink.RequestedEnabled = true;

                List<DeviceSink> one = new List<DeviceSink>();
                one.Add(sink);
                engine.Start("tone", SourceKind.Tone, one);

                Thread.Sleep(SettleMs);
                rms = MeasureMic(mic, MeasureMs);
            }
            catch (Exception)
            {
                rms = 0.0;
            }
            finally
            {
                engine.Dispose();
                sink.RequestedEnabled = false;
            }

            if (rms <= 1e-9) return -120.0;
            return 20.0 * Math.Log10(rms);
        }

        /// <summary>不用麦克风：录这台设备自己的环回，测它实际播出的数字电平。</summary>
        private static double MeasureOneLoopback(DeviceSink sink, bool forceFull)
        {
            double rms = 0.0;
            CaptureWorker cap = new CaptureWorker(sink.Id, SourceKind.Loopback, 2000);
            AudioEngine engine = new AudioEngine();
            try
            {
                cap.Start();
                if (!cap.WaitReady(5000) || cap.Error != null) return -120.0;

                engine.MasterGain = 1f;
                sink.Muted = false;
                if (forceFull) sink.VolumePercent = 100;
                sink.DelayMs = 0;
                sink.RequestedEnabled = true;

                List<DeviceSink> one = new List<DeviceSink>();
                one.Add(sink);
                engine.Start("tone", SourceKind.Tone, one);

                Thread.Sleep(SettleMs);
                rms = MeasureMic(cap, MeasureMs);
            }
            catch (Exception)
            {
                rms = 0.0;
            }
            finally
            {
                engine.Dispose();
                sink.RequestedEnabled = false;
                cap.RequestStop();
                cap.Join(1500);
            }

            if (rms <= 1e-9) return -120.0;
            return 20.0 * Math.Log10(rms);
        }

        /// <summary>在麦克风缓冲里取最近 ms 毫秒的 RMS（跳过末尾 20ms，避开未写完的数据）。</summary>
        private static double MeasureMic(CaptureWorker mic, int ms)
        {
            RingBuffer ring = mic.Ring;
            if (ring == null) return 0.0;

            long t0 = ring.WriteFrames;
            Thread.Sleep(ms);
            long t1 = ring.WriteFrames;

            long skip = ring.SampleRate / 50;
            long end = t1 - skip;
            long start = end - (long)ring.SampleRate * ms / 1000;
            if (start < t0) start = t0;
            if (end <= start) return 0.0;

            int ch = ring.Channels;
            double sum = 0.0;
            long count = 0;
            for (long f = start; f < end; f++)
            {
                for (int c = 0; c < ch; c++)
                {
                    float v = ring.SampleAt(c, f, t1);
                    sum += (double)v * v;
                    count++;
                }
            }
            if (count == 0) return 0.0;
            return Math.Sqrt(sum / count);
        }
    }
}
