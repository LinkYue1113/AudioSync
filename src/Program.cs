using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace AudioSync
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (args != null && args.Length > 0)
            {
                if (string.Equals(args[0], "--selftest", StringComparison.OrdinalIgnoreCase))
                {
                    return Diagnostics.SelfTest.Run();
                }
                if (string.Equals(args[0], "--shot", StringComparison.OrdinalIgnoreCase))
                {
                    string mode = args.Length > 2 ? args[2] : "";
                    bool run = string.Equals(mode, "--run", StringComparison.OrdinalIgnoreCase);
                    bool volumes = string.Equals(mode, "--volumes", StringComparison.OrdinalIgnoreCase);
                    return TakeShot(args.Length > 1 ? args[1] : "ui-shot.png", run, volumes);
                }
                if (string.Equals(args[0], "--estimate", StringComparison.OrdinalIgnoreCase))
                {
                    return RunEstimate(args.Length > 1 ? args[1] : "180");
                }
                if (string.Equals(args[0], "--align", StringComparison.OrdinalIgnoreCase))
                {
                    return RunAlign(args.Length > 1 ? args[1] : null, args.Length > 2 ? args[2] : null);
                }
                if (string.Equals(args[0], "--alignalgotest", StringComparison.OrdinalIgnoreCase))
                {
                    return AlignAlgoTest();
                }
                if (string.Equals(args[0], "--algotest", StringComparison.OrdinalIgnoreCase))
                {
                    return AlgoTest();
                }
                if (string.Equals(args[0], "--sweep", StringComparison.OrdinalIgnoreCase))
                {
                    return Sweep(args.Length > 1 ? args[1] : null);
                }
                if (string.Equals(args[0], "--loopcheck", StringComparison.OrdinalIgnoreCase))
                {
                    return LoopCheck(args.Length > 1 ? args[1] : null);
                }
                if (string.Equals(args[0], "--miccheck", StringComparison.OrdinalIgnoreCase))
                {
                    return MicCheck(args.Length > 1 ? args[1] : null);
                }
                if (string.Equals(args[0], "--calibrate", StringComparison.OrdinalIgnoreCase))
                {
                    return RunCalibration(args.Length > 1 ? args[1] : null, args.Length > 2 ? args[2] : null);
                }
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
            return 0;
        }

        /// <summary>命令行跑一次"不用麦克风"的延时估算，打印每台设备的判定依据。</summary>
        private static int RunEstimate(string btText)
        {
            string log = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "estimate-report.txt");
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            try
            {
                int bt = 180;
                int parsed;
                if (int.TryParse(btText, out parsed) && parsed >= 0 && parsed <= 1000) bt = parsed;

                System.Collections.Generic.List<Core.DeviceInfo> outs = Core.DeviceCatalog.Enumerate(Interop.EDataFlow.Render, true);
                Core.AudioEngine engine = new Core.AudioEngine();
                System.Collections.Generic.List<Core.DeviceSink> sinks = new System.Collections.Generic.List<Core.DeviceSink>();
                foreach (Core.DeviceInfo d in outs) sinks.Add(new Core.DeviceSink(d.Id, d.Name, engine));

                Core.EstimateReport rep = Core.LatencyEstimate.Run(sinks, bt, null);
                sb.AppendLine("bluetooth assumed: " + bt + " ms");
                foreach (Core.EstimateEntry e in rep.Entries)
                {
                    sb.AppendLine(string.Format("{0,-42} type {1,-10} reported {2,3}ms base {3,3}ms total {4,3}ms -> delay {5,3}ms",
                        e.Name, e.Enumerator, e.ReportedMs, e.BaseMs, e.TotalMs, e.NewDelayMs));
                }
                foreach (Core.DeviceSink s in sinks) s.StopThread();
                engine.Dispose();
                System.IO.File.WriteAllText(log, sb.ToString(), new System.Text.UTF8Encoding(false));
                Console.WriteLine(sb.ToString());
                return rep.Ok ? 0 : 3;
            }
            catch (Exception ex)
            {
                System.IO.File.WriteAllText(log, sb.ToString() + ex, new System.Text.UTF8Encoding(false));
                Console.WriteLine("estimate failed: " + ex);
                return 1;
            }
        }

        /// <summary>命令行跑一次自动补齐延时（真机，需要麦克风）。</summary>
        private static int RunAlign(string micFilter, string outFilter)
        {
            string log = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "align-report.txt");
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            try
            {
                System.Collections.Generic.List<Core.DeviceInfo> outs = Core.DeviceCatalog.Enumerate(Interop.EDataFlow.Render, true);
                System.Collections.Generic.List<Core.DeviceInfo> ins = Core.DeviceCatalog.Enumerate(Interop.EDataFlow.Capture, true);
                if (!string.IsNullOrEmpty(outFilter))
                {
                    string[] toks = outFilter.Split(',');
                    System.Collections.Generic.List<Core.DeviceInfo> keep = new System.Collections.Generic.List<Core.DeviceInfo>();
                    foreach (Core.DeviceInfo d in outs)
                    {
                        foreach (string tok in toks)
                        {
                            if (tok.Length == 0) continue;
                            string dn = (d.Name == null ? "" : d.Name) + "|" + (d.DisplayName == null ? "" : d.DisplayName);
                            if (dn.IndexOf(tok, StringComparison.OrdinalIgnoreCase) >= 0) { keep.Add(d); break; }
                        }
                    }
                    outs = keep;
                }
                if (!string.IsNullOrEmpty(micFilter))
                {
                    System.Collections.Generic.List<Core.DeviceInfo> hits = new System.Collections.Generic.List<Core.DeviceInfo>();
                    foreach (Core.DeviceInfo d in ins)
                    {
                        if ((d.Name != null && d.Name.IndexOf(micFilter, StringComparison.OrdinalIgnoreCase) >= 0)
                            || (d.DisplayName != null && d.DisplayName.IndexOf(micFilter, StringComparison.OrdinalIgnoreCase) >= 0))
                            hits.Add(d);
                    }
                    ins = hits;
                }

                Core.DeviceInfo mic = Core.LoudnessCalibration.PickMic(ins);
                if (mic == null) { sb.AppendLine("no mic"); System.IO.File.WriteAllText(log, sb.ToString()); return 2; }
                if (outs.Count < 2) { sb.AppendLine("need >= 2 outputs"); System.IO.File.WriteAllText(log, sb.ToString()); return 2; }

                sb.AppendLine("mic: " + mic.DisplayName + "  outputs: " + outs.Count);
                Core.AudioEngine engine = new Core.AudioEngine();
                System.Collections.Generic.List<Core.DeviceSink> sinks = new System.Collections.Generic.List<Core.DeviceSink>();
                foreach (Core.DeviceInfo d in outs) sinks.Add(new Core.DeviceSink(d.Id, d.Name, engine));

                Core.AlignReport rep = Core.DelayAlignment.Run(sinks, mic.Id, mic.DisplayName,
                    delegate(int done, int total) { Console.WriteLine("progress " + done + "/" + total); });

                bool ok = rep.Ok;
                if (!rep.Ok) sb.AppendLine("FAIL " + rep.Error);
                else
                {
                    foreach (Core.AlignEntry e in rep.Entries)
                    {
                        sb.AppendLine(string.Format("{0,-40} arrival {1,6:0.0}ms  delay {2,3}ms -> {3,3}ms  {4}",
                            e.Name, e.ArrivalMs, e.OldDelayMs, e.NewDelayMs, e.Note));
                    }
                    sb.AppendLine("residual: " + rep.ResidualMs.ToString("0") + " ms");
                    if (rep.ResidualMs > 40) { ok = false; sb.AppendLine("FAIL residual too large"); }
                }
                foreach (Core.DeviceSink s in sinks) s.StopThread();
                engine.Dispose();
                System.IO.File.WriteAllText(log, sb.ToString(), new System.Text.UTF8Encoding(false));
                Console.WriteLine(sb.ToString());
                return ok ? 0 : 3;
            }
            catch (Exception ex)
            {
                System.IO.File.WriteAllText(log, sb.ToString() + ex, new System.Text.UTF8Encoding(false));
                Console.WriteLine("align failed: " + ex);
                return 1;
            }
        }

        /// <summary>纯算法自检：人造"每台设备到达时间"，检验补齐后的延时能不能把它们对齐。</summary>
        private static int AlignAlgoTest()
        {
            string log = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "alignalgotest.txt");
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            try
            {
                // 真实到达时刻（ms，相对同一时刻发声）：有早有晚，范围覆盖蓝牙级差异
                double[] latencies = new double[] { 0.0, 120.0, -60.0, 250.0, 35.0 };
                Core.AudioEngine engine = new Core.AudioEngine();
                System.Collections.Generic.List<Core.DeviceSink> sinks = new System.Collections.Generic.List<Core.DeviceSink>();
                System.Collections.Generic.Dictionary<string, double> lat = new System.Collections.Generic.Dictionary<string, double>();
                for (int i = 0; i < latencies.Length; i++)
                {
                    string id = "fake-" + i;
                    sinks.Add(new Core.DeviceSink(id, "模拟设备 " + (i + 1), engine));
                    lat[id] = latencies[i];
                }

                Core.DelayAlignment.GapOverride = delegate(Core.DeviceSink a, int da, Core.DeviceSink b, int db)
                {
                    return Math.Abs((lat[b.Id] + db) - (lat[a.Id] + da));
                };

                Core.AlignReport rep = Core.DelayAlignment.Run(sinks, null, "模拟", null);
                Core.DelayAlignment.GapOverride = null;

                bool ok = rep.Ok;
                if (!rep.Ok) sb.AppendLine("FAIL " + rep.Error);
                else
                {
                    double maxLat = -1e9;
                    foreach (double v in latencies) if (v > maxLat) maxLat = v;
                    for (int i = 0; i < latencies.Length; i++)
                    {
                        Core.AlignEntry e = rep.Entries[i];
                        double expect = maxLat - latencies[i];
                        int expectMs = (int)Math.Round(expect / 5.0) * 5;
                        sb.AppendLine(string.Format("{0}  latency {1,6:0}ms  实际延时 {2,3}ms  期望 {3,3}ms",
                            e.Name, latencies[i], e.NewDelayMs, expectMs));
                        if (Math.Abs(e.NewDelayMs - expectMs) > 5)
                        {
                            ok = false;
                            sb.AppendLine("FAIL wrong delay");
                        }
                    }
                    sb.AppendLine("residual: " + rep.ResidualMs.ToString("0") + " ms");
                    if (rep.ResidualMs > 1.0) { ok = false; sb.AppendLine("FAIL residual"); }
                }
                if (!DspCheck(sb)) ok = false;
                sb.AppendLine(ok ? "RESULT: PASS" : "RESULT: FAIL");
                System.IO.File.WriteAllText(log, sb.ToString(), new System.Text.UTF8Encoding(false));
                Console.WriteLine(sb.ToString());
                return ok ? 0 : 3;
            }
            catch (Exception ex)
            {
                System.IO.File.WriteAllText(log, sb.ToString() + ex, new System.Text.UTF8Encoding(false));
                Console.WriteLine("alignalgotest failed: " + ex);
                return 1;
            }
        }

        /// <summary>用合成信号检验"找两个咔哒"的定位精度（含噪声、不同间隔）。</summary>
        private static bool DspCheck(System.Text.StringBuilder sb)
        {
            bool ok = true;
            int[] gaps = new int[] { 400, 137, 63 };
            foreach (int gap in gaps)
            {
                const int rate = 48000;
                int total = rate * 2;
                Core.RingBuffer ring = new Core.RingBuffer(rate, 2, rate * 3);

                float[] buf = new float[total * 2];
                Random rnd = new Random(20260101);
                for (int i = 0; i < buf.Length; i++) buf[i] = (float)((rnd.NextDouble() - 0.5) * 0.004);

                int first = rate / 2;
                int second = first + (gap * rate) / 1000;
                AddBurst(buf, rate, first, 0.5);
                AddBurst(buf, rate, second, 0.35);

                ring.WriteFloats(buf, total, 2);
                double[] times = Core.DelayAlignment.DetectInRange(ring, 0, total, ring.WriteFrames);

                // 两道咔哒间隔小于 120ms 时按设计应判为"分不开"（真实测量里那叫回声/同一个脉冲）
                if (gap < 120)
                {
                    bool rejected = times == null || times.Length < 2;
                    sb.AppendLine("DSP gap " + gap + "ms: " + (rejected ? "按设计判为分不开 OK" : "被误判为两个 OK? FAIL"));
                    if (!rejected) ok = false;
                    continue;
                }

                if (times == null || times.Length < 2)
                {
                    sb.AppendLine("DSP gap " + gap + "ms: 没找到两个咔哒 FAIL");
                    ok = false;
                    continue;
                }

                double got = times[1] - times[0];
                bool good = Math.Abs(got - gap) <= 2.0 && Math.Abs(times[0] - first * 1000.0 / rate) <= 2.0;
                sb.AppendLine(string.Format("DSP gap {0,3}ms: 测得 t1={1:0}ms t2={2:0}ms 间隔 {3:0}ms {4}",
                    gap, times[0], times[1], got, good ? "OK" : "FAIL"));
                if (!good) ok = false;
            }
            return ok;
        }

        private static void AddBurst(float[] buf, int rate, int startFrame, double amp)
        {
            int len = rate * 4 / 1000;   // 4ms
            for (int i = 0; i < len; i++)
            {
                double t = i / (double)rate;
                double env = Math.Sin(Math.PI * i / (double)len);
                float v = (float)(amp * env * Math.Sin(2.0 * Math.PI * 3000.0 * t));
                int idx = (startFrame + i) * 2;
                if (idx + 1 < buf.Length)
                {
                    buf[idx] += v;
                    buf[idx + 1] += v;
                }
            }
        }

        /// <summary>
        /// 纯算法自检（不需要声卡/麦克风）：用一个人造声学模型喂给校准流程——
        /// 每台设备有不同效率，且带压缩（非线性）——检验它能否把响度拉平。
        /// </summary>
        private static int AlgoTest()
        {
            string log = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "algotest.txt");
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            try
            {
                // 设备 -> (满音量时的响度偏移 dB, 压缩指数)。alpha<1 模拟设备的动态压缩。
                double[] offsets = new double[] { 0.0, -12.0, -6.5, -20.0, -3.0 };
                double[] alphas = new double[] { 1.0, 0.8, 0.9, 0.75, 1.0 };
                double baseDb = -50.0;

                Core.AudioEngine engine = new Core.AudioEngine();
                System.Collections.Generic.List<Core.DeviceSink> sinks = new System.Collections.Generic.List<Core.DeviceSink>();
                System.Collections.Generic.Dictionary<string, int> index = new System.Collections.Generic.Dictionary<string, int>();
                for (int i = 0; i < offsets.Length; i++)
                {
                    string id = "fake-" + i;
                    Core.DeviceSink s = new Core.DeviceSink(id, "模拟设备 " + (i + 1), engine);
                    sinks.Add(s);
                    index[id] = i;
                }

                Core.LoudnessCalibration.MeasurementOverride = delegate(Core.DeviceSink s)
                {
                    int k = index[s.Id];
                    double x = 20.0 * Math.Log10(Math.Max(0.02, s.VolumePercent / 100.0));
                    return baseDb + offsets[k] + alphas[k] * x;
                };

                Core.CalibrationReport rep = Core.LoudnessCalibration.Run(sinks, null, "模拟", null, true);
                Core.LoudnessCalibration.MeasurementOverride = null;

                bool ok = rep.Ok;
                if (!rep.Ok) sb.AppendLine("FAIL " + rep.Error);
                else
                {
                    foreach (Core.CalibrationEntry e in rep.Entries)
                    {
                        sb.AppendLine(string.Format("{0}  vol {1,3}%  measured {2,7:0.0} -> {3,7:0.0} dB",
                            e.Name, e.NewVolume, e.MeasuredDb, e.MeasuredDbAfter));
                    }
                    sb.AppendLine("spread after: " + rep.SpreadDb.ToString("0.0") + " dB");
                    if (rep.SpreadDb > 1.5) { ok = false; sb.AppendLine("FAIL spread too large"); }
                    foreach (Core.CalibrationEntry e in rep.Entries)
                    {
                        if (e.MeasuredDbAfter < -100) { ok = false; sb.AppendLine("FAIL not measured: " + e.Name); }
                    }
                }
                sb.AppendLine(ok ? "RESULT: PASS" : "RESULT: FAIL");
                System.IO.File.WriteAllText(log, sb.ToString(), new System.Text.UTF8Encoding(false));
                Console.WriteLine(sb.ToString());
                return ok ? 0 : 3;
            }
            catch (Exception ex)
            {
                System.IO.File.WriteAllText(log, sb.ToString() + ex, new System.Text.UTF8Encoding(false));
                Console.WriteLine("algotest failed: " + ex);
                return 1;
            }
        }

        /// <summary>诊断：对一台设备按 100/50/25/12% 播放，看环回测到的电平是否线性。</summary>
        private static int Sweep(string outFilter)
        {
            string log = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sweep.txt");
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            try
            {
                System.Collections.Generic.List<Core.DeviceInfo> outs = Core.DeviceCatalog.Enumerate(Interop.EDataFlow.Render, true);
                Core.DeviceInfo dev = null;
                foreach (Core.DeviceInfo d in outs)
                {
                    if (outFilter == null
                        || (d.Name != null && d.Name.IndexOf(outFilter, StringComparison.OrdinalIgnoreCase) >= 0)
                        || (d.DisplayName != null && d.DisplayName.IndexOf(outFilter, StringComparison.OrdinalIgnoreCase) >= 0))
                    { dev = d; break; }
                }
                if (dev == null) { sb.AppendLine("no device"); }
                else
                {
                    sb.AppendLine("device: " + dev.DisplayName);
                    int[] vols = new int[] { 100, 50, 25, 12 };
                    foreach (int v in vols)
                    {
                        Core.AudioEngine eng = new Core.AudioEngine();
                        Core.DeviceSink sink = new Core.DeviceSink(dev.Id, dev.Name, eng);
                        sink.VolumePercent = v;
                        sink.RequestedEnabled = true;
                        System.Collections.Generic.List<Core.DeviceSink> one = new System.Collections.Generic.List<Core.DeviceSink>();
                        one.Add(sink);
                        eng.MasterGain = 1f;
                        eng.Start("tone", Core.SourceKind.Tone, one);
                        System.Threading.Thread.Sleep(400);

                        double rms = 0;
                        Core.CaptureWorker cap = new Core.CaptureWorker(dev.Id, Core.SourceKind.Loopback, 2000);
                        cap.Start();
                        if (!cap.WaitReady(4000)) { sb.AppendLine("vol " + v + "%: capture not ready"); cap.RequestStop(); eng.Dispose(); continue; }
                        System.Threading.Thread.Sleep(600);
                        Core.RingBuffer ring = cap.Ring;
                        long t1 = ring.WriteFrames;
                        long end = t1 - ring.SampleRate / 50;
                        long start = end - (long)ring.SampleRate / 2;
                        double sum = 0; long n = 0;
                        for (long fr = start; fr < end; fr++)
                        {
                            for (int c = 0; c < ring.Channels; c++)
                            {
                                float val = ring.SampleAt(c, fr, t1);
                                sum += (double)val * val; n++;
                            }
                        }
                        if (n > 0) rms = Math.Sqrt(sum / n);
                        cap.RequestStop(); cap.Join(1000);
                        eng.Dispose();

                        double db = rms > 1e-9 ? 20 * Math.Log10(rms) : -120;
                        sb.AppendLine(string.Format("vol {0,3}%  rms {1:0.000000}  {2,7:0.0} dB  sinkPeak {3:0.000}", v, rms, db, sink.Peak));
                    }
                }
            }
            catch (Exception ex) { sb.AppendLine("EX " + ex); }
            System.IO.File.WriteAllText(log, sb.ToString(), new System.Text.UTF8Encoding(false));
            Console.WriteLine(sb.ToString());
            return 0;
        }

        /// <summary>
        /// 无人值守自检：不用麦克风，改用每台设备自己的环回测量。
        /// 先把各设备音量人为设成 100/60/35/20/10%，再跑一遍校准，
        /// 若算法正确，校准后它们应被拉回同一响度（都接近 100%）。
        /// </summary>
        private static int LoopCheck(string outFilter)
        {
            string log = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "loopcheck.txt");
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            try
            {
                System.Collections.Generic.List<Core.DeviceInfo> outs = Core.DeviceCatalog.Enumerate(Interop.EDataFlow.Render, true);
                if (!string.IsNullOrEmpty(outFilter))
                {
                    string[] toks = outFilter.Split(',');
                    System.Collections.Generic.List<Core.DeviceInfo> keep = new System.Collections.Generic.List<Core.DeviceInfo>();
                    foreach (Core.DeviceInfo d in outs)
                    {
                        foreach (string tok in toks)
                        {
                            if (tok.Length == 0) continue;
                            string dn = (d.Name == null ? "" : d.Name) + "|" + (d.DisplayName == null ? "" : d.DisplayName);
                            if (dn.IndexOf(tok, StringComparison.OrdinalIgnoreCase) >= 0) { keep.Add(d); break; }
                        }
                    }
                    outs = keep;
                }
                if (outs.Count < 2) { sb.AppendLine("need >= 2 outputs"); System.IO.File.WriteAllText(log, sb.ToString()); return 2; }

                int[] presets = new int[] { 100, 60, 35, 20, 10, 8 };
                Core.AudioEngine engine = new Core.AudioEngine();
                System.Collections.Generic.List<Core.DeviceSink> sinks = new System.Collections.Generic.List<Core.DeviceSink>();
                for (int i = 0; i < outs.Count; i++)
                {
                    Core.DeviceInfo d = outs[i];
                    Core.DeviceSink s = new Core.DeviceSink(d.Id, d.Name, engine);
                    s.VolumePercent = presets[Math.Min(i, presets.Length - 1)];
                    sinks.Add(s);
                }

                sb.AppendLine("loopback check on " + sinks.Count + " outputs");
                Core.CalibrationReport rep = Core.LoudnessCalibration.Run(sinks, null, null, null, true);
                bool ok = rep.Ok;
                if (!rep.Ok) sb.AppendLine("FAIL " + rep.Error);
                else
                {
                    int vs = 0;
                    foreach (Core.CalibrationEntry e in rep.Entries)
                    {
                        sb.AppendLine(string.Format("{0,-40} vol {1,3}%  measured {2,7:0.0} -> {3,7:0.0} dB  new vol {4,3}%",
                            e.Name, e.OldVolume, e.MeasuredDb, e.MeasuredDbAfter, e.NewVolume));
                        vs++;
                    }
                    sb.AppendLine("spread after: " + rep.SpreadDb.ToString("0.0") + " dB");
                    // 判据只看"校准后是否一样响"。设备自带 DSP/压缩器时音量数字不必回到 100%
                    // （非线性端点会被推到更大的音量差异），这正是闭环修正要处理的。
                    if (rep.SpreadDb > 1.5) { ok = false; sb.AppendLine("FAIL spread too large"); }
                }

                sb.AppendLine(ok ? "RESULT: PASS" : "RESULT: FAIL");
                foreach (Core.DeviceSink s in sinks) s.StopThread();
                engine.Dispose();
                System.IO.File.WriteAllText(log, sb.ToString(), new System.Text.UTF8Encoding(false));
                Console.WriteLine(sb.ToString());
                return ok ? 0 : 3;
            }
            catch (Exception ex)
            {
                System.IO.File.WriteAllText(log, sb.ToString() + ex, new System.Text.UTF8Encoding(false));
                Console.WriteLine("loopcheck failed: " + ex);
                return 1;
            }
        }

        /// <summary>诊断：一边往默认输出设备放测试音，一边看麦克风到底收到了什么。</summary>
        private static int MicCheck(string micFilter)
        {
            string log = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "miccheck.txt");
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            Core.AudioEngine engine = new Core.AudioEngine();
            Core.CaptureWorker mic = null;
            try
            {
                System.Collections.Generic.List<Core.DeviceInfo> ins = Core.DeviceCatalog.Enumerate(Interop.EDataFlow.Capture, true);
                System.Collections.Generic.List<Core.DeviceInfo> outs = Core.DeviceCatalog.Enumerate(Interop.EDataFlow.Render, true);
                if (!string.IsNullOrEmpty(micFilter))
                {
                    System.Collections.Generic.List<Core.DeviceInfo> hits = new System.Collections.Generic.List<Core.DeviceInfo>();
                    foreach (Core.DeviceInfo d in ins)
                    {
                        if ((d.Name != null && d.Name.IndexOf(micFilter, StringComparison.OrdinalIgnoreCase) >= 0)
                            || (d.DisplayName != null && d.DisplayName.IndexOf(micFilter, StringComparison.OrdinalIgnoreCase) >= 0))
                            hits.Add(d);
                    }
                    ins = hits;
                }
                if (ins.Count == 0) { Console.WriteLine("no mic"); return 2; }

                Core.DeviceInfo mi = Core.LoudnessCalibration.PickMic(ins);
                if (mi == null) { Console.WriteLine("no mic picked"); return 2; }

                sb.AppendLine("mic: " + mi.DisplayName + "  format " + mi.MixFormat.ShortName);
                mic = new Core.CaptureWorker(mi.Id, Core.SourceKind.Input, 2000);
                mic.Start();
                bool ready = mic.WaitReady(6000);
                sb.AppendLine("ready=" + ready + " err=" + (mic.Error == null ? "none" : mic.Error));
                System.Threading.Thread.Sleep(300);
                sb.AppendLine("frames(quiet)=" + mic.FramesCaptured);

                Core.DeviceInfo spk = null;
                foreach (Core.DeviceInfo d in outs) if (d.IsDefault) { spk = d; break; }
                if (spk == null && outs.Count > 0) spk = outs[0];
                Core.DeviceSink sink = new Core.DeviceSink(spk.Id, spk.Name, engine);
                sink.RequestedEnabled = true;
                sink.VolumePercent = 100;
                System.Collections.Generic.List<Core.DeviceSink> one = new System.Collections.Generic.List<Core.DeviceSink>();
                one.Add(sink);
                engine.MasterGain = 1f;
                engine.Start("tone", Core.SourceKind.Tone, one);
                sb.AppendLine("render: " + spk.DisplayName + " running=" + sink.IsRunning + " status=" + sink.Status);

                for (int i = 0; i < 12; i++)
                {
                    System.Threading.Thread.Sleep(250);
                    double rms = 0;
                    double peakDb = 0;
                    if (mic.Ring != null)
                    {
                        Core.RingBuffer ring = mic.Ring;
                        long t1 = ring.WriteFrames;
                        long end = t1 - ring.SampleRate / 50;
                        long start = end - (long)ring.SampleRate / 4;
                        if (start < 0) start = 0;
                        double sum = 0; long n = 0; double pk = 0;
                        for (long fr = start; fr < end; fr++)
                        {
                            for (int c = 0; c < ring.Channels; c++)
                            {
                                float v = ring.SampleAt(c, fr, t1);
                                sum += (double)v * v; n++;
                                double a = Math.Abs((double)v); if (a > pk) pk = a;
                            }
                        }
                        if (n > 0) { rms = Math.Sqrt(sum / n); }
                        peakDb = pk > 0 ? 20 * Math.Log10(pk) : -120;
                    }
                    sb.AppendLine(string.Format("t={0,4}ms frames={1,8} rms={2,7:0.000000} peak={3,6:0.0}dB  sinkPeak={4:0.000}",
                        (i + 1) * 250, mic.FramesCaptured, rms, peakDb, sink.Peak));
                }
            }
            catch (Exception ex) { sb.AppendLine("EX " + ex); }
            finally
            {
                engine.Dispose();
                if (mic != null) { mic.RequestStop(); mic.Join(1500); }
            }
            System.IO.File.WriteAllText(log, sb.ToString(), new System.Text.UTF8Encoding(false));
            Console.WriteLine(sb.ToString());
            return 0;
        }

        /// <summary>命令行无人值守跑一次响度校准（验证算法用）。</summary>
        private static int RunCalibration(string micFilter, string outFilter)
        {
            string log = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "calibration-report.txt");
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            try
            {
                System.Collections.Generic.List<Core.DeviceInfo> outs = Core.DeviceCatalog.Enumerate(Interop.EDataFlow.Render, true);
                System.Collections.Generic.List<Core.DeviceInfo> ins = Core.DeviceCatalog.Enumerate(Interop.EDataFlow.Capture, true);
                if (ins.Count == 0) { Console.WriteLine("no microphone"); return 2; }

                if (!string.IsNullOrEmpty(outFilter))
                {
                    string[] toks = outFilter.Split(',');
                    System.Collections.Generic.List<Core.DeviceInfo> keep = new System.Collections.Generic.List<Core.DeviceInfo>();
                    foreach (Core.DeviceInfo d in outs)
                    {
                        foreach (string tok in toks)
                        {
                            if (tok.Length == 0) continue;
                            string dn = (d.Name == null ? "" : d.Name) + "|" + (d.DisplayName == null ? "" : d.DisplayName);
                            if (dn.IndexOf(tok, StringComparison.OrdinalIgnoreCase) >= 0) { keep.Add(d); break; }
                        }
                    }
                    if (keep.Count == 0) { Console.WriteLine("no output matches: " + outFilter); return 2; }
                    outs = keep;
                }

                if (!string.IsNullOrEmpty(micFilter))
                {
                    System.Collections.Generic.List<Core.DeviceInfo> hits = new System.Collections.Generic.List<Core.DeviceInfo>();
                    foreach (Core.DeviceInfo d in ins)
                    {
                        if ((d.Name != null && d.Name.IndexOf(micFilter, StringComparison.OrdinalIgnoreCase) >= 0)
                            || (d.DisplayName != null && d.DisplayName.IndexOf(micFilter, StringComparison.OrdinalIgnoreCase) >= 0))
                            hits.Add(d);
                    }
                    if (hits.Count == 0) { Console.WriteLine("no mic matches: " + micFilter); return 2; }
                    ins = hits;
                }

                Core.DeviceInfo mic = Core.LoudnessCalibration.PickMic(ins);
                if (mic == null) { Console.WriteLine("no microphone"); return 2; }

                System.Collections.Generic.List<Core.DeviceSink> sinks = new System.Collections.Generic.List<Core.DeviceSink>();
                Core.AudioEngine engine = new Core.AudioEngine();
                foreach (Core.DeviceInfo d in outs)
                {
                    Core.DeviceSink s = new Core.DeviceSink(d.Id, d.Name, engine);
                    sinks.Add(s);
                }

                sb.AppendLine("mic: " + mic.DisplayName + "  (" + outs.Count + " outputs)");
                Core.CalibrationReport rep = Core.LoudnessCalibration.Run(sinks, mic.Id, mic.DisplayName,
                    delegate(int done, int total) { Console.WriteLine("progress " + done + "/" + total); });

                if (!rep.Ok) { sb.AppendLine("FAIL " + rep.Error); Console.WriteLine(sb.ToString()); }
                else
                {
                    foreach (Core.CalibrationEntry e in rep.Entries)
                    {
                        sb.AppendLine(string.Format("{0,-40} {1,7:0.0} dB -> vol {2,3}%  after {3,7:0.0} dB  {4}",
                            e.Name, e.MeasuredDb, e.NewVolume, e.MeasuredDbAfter, e.Note));
                    }
                    sb.AppendLine("spread: " + rep.SpreadDb.ToString("0.0") + " dB");
                    Console.WriteLine(sb.ToString());
                }

                foreach (Core.DeviceSink s in sinks) s.StopThread();
                engine.Dispose();
                System.IO.File.WriteAllText(log, sb.ToString(), new System.Text.UTF8Encoding(false));
                return rep.Ok ? 0 : 3;
            }
            catch (Exception ex)
            {
                Console.WriteLine("calibrate failed: " + ex);
                try { System.IO.File.WriteAllText(log, sb.ToString() + ex, new System.Text.UTF8Encoding(false)); }
                catch (Exception) { }
                return 1;
            }
        }

        /// <summary>把主界面渲染成 PNG（用于无人值守的界面自检）。</summary>
        private static int TakeShot(string path, bool run, bool volumes)
        {
            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                using (MainForm form = new MainForm())
                {
                    form.StartPosition = FormStartPosition.Manual;
                    form.Location = new Point(0, 0);
                    form.Show();
                    form.Refresh();

                    if (volumes) form.DemoVolumes();
                    else if (run) form.DemoRun();

                    DateTime until = DateTime.Now.AddMilliseconds(run || volumes ? 3000 : 900);
                    while (DateTime.Now < until)
                    {
                        Application.DoEvents();
                        System.Threading.Thread.Sleep(15);
                    }

                    using (Bitmap bmp = new Bitmap(form.Width, form.Height))
                    {
                        form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                        bmp.Save(path, ImageFormat.Png);
                    }
                    form.Hide();
                }
                Console.WriteLine("screenshot -> " + path);
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine("shot failed: " + ex);
                return 1;
            }
        }
    }
}
