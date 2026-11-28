// 自动补齐延时：用麦克风听"两台设备各响一下"的时间差，算出它们的到达差，
// 再把需要等的那台加上延时，让所有设备同一时刻出声。
using System;
using System.Collections.Generic;
using System.Threading;

namespace AudioSync.Core
{
    internal sealed class AlignEntry
    {
        public DeviceSink Sink;
        public string Name;
        public int OldDelayMs;
        public int NewDelayMs;
        public double ArrivalMs;      // 相对参考设备的到达差（正=更晚）
        public bool Measured;
        public string Note = "";
    }

    internal sealed class AlignReport
    {
        public bool Ok;
        public string Error;
        public string MicName = "";
        public double ResidualMs = -1;  // 补齐后复测的最大偏差
        public readonly List<AlignEntry> Entries = new List<AlignEntry>();
    }

    internal static class DelayAlignment
    {
        private const int ProbeMs = 400;     // 测量时人为错开的时间（两台设备不会重叠）
        private const int SettleMs = 450;    // 起流后等它稳定
        private const int ListenMs = 1300;   // 采集时长（咔哒每秒一次，够覆盖一对）
        private const int MinGapMs = 120;    // 两个咔哒至少要隔这么远才算分开
        private const double ClickEnergy = 2e-5;

        /// <summary>仅自检用：直接给出"两台设备各响一下的间隔"，跳过声卡。</summary>
        internal static Func<DeviceSink, int, DeviceSink, int, double> GapOverride;

        /// <summary>测所有设备相对参考设备的到达差，并把延时补齐到"同时响"。</summary>
        public static AlignReport Run(List<DeviceSink> sinks, string micId, string micName, Action<int, int> progress)
        {
            AlignReport rep = new AlignReport();
            rep.MicName = micName;

            foreach (DeviceSink s in sinks)
            {
                AlignEntry e = new AlignEntry();
                e.Sink = s;
                e.Name = s.Name;
                e.OldDelayMs = s.DelayMs;
                e.NewDelayMs = e.OldDelayMs;
                rep.Entries.Add(e);
            }

            if (rep.Entries.Count < 2)
            {
                rep.Error = "至少需要两台设备。";
                return rep;
            }

            CaptureWorker mic = null;
            if (GapOverride == null)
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

            int total = (rep.Entries.Count - 1) * 3;
            try
            {
                DeviceSink reference = rep.Entries[0].Sink;
                rep.Entries[0].Measured = true;
                rep.Entries[0].ArrivalMs = 0;

                for (int i = 1; i < rep.Entries.Count; i++)
                {
                    if (progress != null) progress(i - 1, total);
                    AlignEntry e = rep.Entries[i];

                    double forward, reverse;
                    if (!TryGap(reference, 0, e.Sink, ProbeMs, mic, out forward) ||
                        !TryGap(reference, ProbeMs, e.Sink, 0, mic, out reverse))
                    {
                        e.Note = "没听到这台设备（麦克风离太远？）";
                        continue;
                    }

                    // 两次采集的间隔理论上是 400±Δ，任何一次贴到 120ms 说明两边差得太远、分不开
                    if (forward < MinGapMs || reverse < MinGapMs)
                    {
                        e.Note = "与参考设备相差超过 400ms，测不准，请手动设一次再点自动延时";
                        continue;
                    }

                    e.ArrivalMs = (forward - reverse) / 2.0;
                    e.Measured = true;
                }

                // 能测到的设备里，最晚到达的那台作为时间基准（其它设备往它对齐）
                double maxArrival = 0;
                foreach (AlignEntry e in rep.Entries)
                {
                    if (e.Measured && e.ArrivalMs > maxArrival) maxArrival = e.ArrivalMs;
                }

                foreach (AlignEntry e in rep.Entries)
                {
                    if (!e.Measured) { e.NewDelayMs = e.OldDelayMs; continue; }
                    double need = maxArrival - e.ArrivalMs;
                    int ms = (int)Math.Round(need / 5.0) * 5;
                    if (ms < 0) ms = 0;
                    if (ms > 2000)
                    {
                        ms = 2000;
                        e.Note = "需要 " + Math.Round(need) + "ms，已到上限 2000ms";
                    }
                    e.NewDelayMs = ms;
                    e.Sink.DelayMs = ms;
                }

                // 复测：把每台设备的延时临时再加 400ms，量出的间隔减去 400 就是残差
                double worst = 0;
                for (int i = 1; i < rep.Entries.Count; i++)
                {
                    if (progress != null) progress(rep.Entries.Count - 1 + i, total);
                    AlignEntry e = rep.Entries[i];
                    if (!e.Measured) continue;

                    double gap;
                    if (!TryGap(reference, rep.Entries[0].NewDelayMs, e.Sink, e.NewDelayMs + ProbeMs, mic, out gap))
                    {
                        continue;
                    }
                    double residual = Math.Abs(gap - ProbeMs);
                    if (residual > worst) worst = residual;
                }

                rep.ResidualMs = worst;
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

        /// <summary>让 a、b 各响一下（b 晚 delayB 毫秒），返回麦克风听到的两个咔哒间隔。</summary>
        private static bool TryGap(DeviceSink a, int delayA, DeviceSink b, int delayB, CaptureWorker mic, out double gapMs)
        {
            gapMs = 0;
            if (GapOverride != null)
            {
                gapMs = GapOverride(a, delayA, b, delayB);
                return gapMs > 20;
            }

            AudioEngine engine = new AudioEngine();
            try
            {
                a.Muted = false;
                b.Muted = false;
                a.VolumePercent = 100;
                b.VolumePercent = 100;
                a.DelayMs = delayA;
                b.DelayMs = delayB;
                a.RequestedEnabled = true;
                b.RequestedEnabled = true;

                List<DeviceSink> two = new List<DeviceSink>();
                two.Add(a);
                two.Add(b);
                engine.MasterGain = 1f;
                engine.Start("click", SourceKind.Click, two);

                Thread.Sleep(SettleMs);
                double[] times = DetectClicks(mic, ListenMs);
                if (times == null || times.Length < 2) return false;

                gapMs = times[1] - times[0];
                return gapMs > 20;
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                engine.Dispose();
                a.RequestedEnabled = false;
                b.RequestedEnabled = false;
            }
        }

        /// <summary>在麦克风缓冲里找最近 ms 毫秒内的两个最强咔哒，返回它们的时刻（毫秒，升序）。</summary>
        private static double[] DetectClicks(CaptureWorker mic, int ms)
        {
            RingBuffer ring = mic.Ring;
            if (ring == null) return null;

            long t0 = ring.WriteFrames;
            Thread.Sleep(ms);
            long t1 = ring.WriteFrames;

            long skip = ring.SampleRate / 50;
            long start = t0 + skip;
            long end = t1 - skip;
            if (end - start < ring.SampleRate / 10) return null;

            return DetectInRange(ring, start, end, t1);
        }

        /// <summary>在 ring 的 [startFrames, endFrames) 里找两个最强咔哒（毫秒，升序）。</summary>
        internal static double[] DetectInRange(RingBuffer ring, long start, long end, long committed)
        {
            int hop = ring.SampleRate / 1000;
            int channels = ring.Channels;
            int n = (int)((end - start) / hop);
            if (n < 50) return null;

            double[] energy = new double[n];
            for (int k = 0; k < n; k++)
            {
                long f0 = start + (long)k * hop;
                double sum = 0.0;
                for (int i = 0; i < hop; i++)
                {
                    long f = f0 + i;
                    for (int c = 0; c < channels; c++)
                    {
                        double v = ring.SampleAt(c, f, committed);
                        sum += v * v;
                    }
                }
                energy[k] = sum / (hop * channels);
            }

            int first = -1;
            double best = 0.0;
            for (int k = 0; k < n; k++)
            {
                if (energy[k] > best) { best = energy[k]; first = k; }
            }
            if (best < ClickEnergy) return null;

            int second = -1;
            double secondBest = 0.0;
            int guard = MinGapMs;   // 1ms 一格
            for (int k = 0; k < n; k++)
            {
                if (Math.Abs(k - first) < guard) continue;
                if (energy[k] > secondBest) { secondBest = energy[k]; second = k; }
            }
            if (second < 0 || secondBest < ClickEnergy) return null;

            // 两个咔哒响度差太多 → 多半是同一台的余音/回声，不算
            if (secondBest * 20.0 < best) return null;

            int lo = Math.Min(first, second);
            int hi = Math.Max(first, second);
            return new double[] { lo, hi };
        }
    }
}
