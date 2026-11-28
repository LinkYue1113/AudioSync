// 自检：不发声地跑通“音源采集 -> 环形缓冲 -> 每设备延时/重采样 -> 多设备输出”全链路。
// 日志逐行落盘（程序目录 selftest-report.txt），即使中途卡死也能看出卡在哪一步。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using AudioSync.Core;
using AudioSync.Interop;

namespace AudioSync.Diagnostics
{
    internal static class SelfTest
    {
        private static string _path;
        private static readonly object _lock = new object();
        private static readonly Stopwatch _clock = Stopwatch.StartNew();
        private static int _failures;

        private static void Line(string s)
        {
            string text = "[" + _clock.ElapsedMilliseconds.ToString("00000") + "ms] " + s;
            lock (_lock)
            {
                try { File.AppendAllText(_path, text + "\r\n", new UTF8Encoding(false)); }
                catch (Exception) { }
            }
        }

        public static int Run()
        {
            _path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "selftest-report.txt");
            try { File.Delete(_path); }
            catch (Exception) { }

            Line("AudioSync 自检开始");
            Line("OS: " + Environment.OSVersion.VersionString + "  CLR: " + Environment.Version);

            try
            {
                List<DeviceInfo> render = DeviceCatalog.Enumerate(EDataFlow.Render, true);
                List<DeviceInfo> capture = DeviceCatalog.Enumerate(EDataFlow.Capture, true);

                Line("");
                Line("=== 输出设备 (" + render.Count + ") ===");
                foreach (DeviceInfo d in render)
                {
                    Line("  " + d.DisplayName);
                    Line("      id  : " + d.Id);
                    Line("      fmt : " + (d.MixFormat != null ? d.MixFormat.ToString() : "<读取失败>"));
                }

                Line("");
                Line("=== 输入设备 (" + capture.Count + ") ===");
                foreach (DeviceInfo d in capture)
                {
                    Line("  " + d.DisplayName + "  " + (d.MixFormat != null ? d.MixFormat.ShortName : ""));
                }

                if (render.Count == 0)
                {
                    Line("");
                    Line("!! 没有可用的输出设备，无法验证输出链路。");
                    _failures++;
                }
                else
                {
                    PhaseTone(render);
                }

                PhaseLoopback();
            }
            catch (Exception ex)
            {
                Line("");
                Line("!! 自检异常: " + ex);
                _failures++;
            }

            Line("");
            Line(_failures == 0 ? "结果: PASS" : "结果: FAIL (" + _failures + " 项)");
            return _failures == 0 ? 0 : 1;
        }

        // 阶段 1：内置测试音 -> 所有输出设备（主音量置 0，静音运行 4s）
        private static void PhaseTone(List<DeviceInfo> render)
        {
            Line("");
            Line("=== 阶段1：测试音 -> 全部输出设备（静音运行 4s） ===");

            AudioEngine engine = new AudioEngine();
            try
            {
                engine.MasterGain = 0f;

                List<DeviceSink> sinks = new List<DeviceSink>();
                int index = 0;
                foreach (DeviceInfo d in render)
                {
                    DeviceSink s = new DeviceSink(d.Id, d.Name, engine);
                    s.RequestedEnabled = true;
                    s.DelayMs = index * 60;
                    s.VolumePercent = 100;
                    sinks.Add(s);
                    index++;
                }

                Line("  启动引擎…");
                engine.Start("tone", SourceKind.Tone, sinks);
                Line("  引擎已启动，等待 4 秒填充缓冲…");
                Thread.Sleep(4000);
                Line("  等待完成，开始核对…");

                foreach (DeviceSink s in sinks)
                {
                    int expect = s.DelayMs;
                    bool okRun = s.IsRunning && s.Status == "运行中";
                    bool okPeak = s.SourcePeak > 0.02f;   // 自检时总音量是 0，读源电平判断信号是否到了设备
                    bool okBuf = Math.Abs(s.BufferMs - expect) <= 80;
                    bool okErr = s.Underruns <= 2;

                    Line(string.Format("  [{0}] {1}", okRun && okPeak && okBuf && okErr ? "OK  " : "FAIL", s.Name));
                    Line(string.Format("        延时设定 {0}ms / 实测延时 {1}ms (期望≈{2}) / 峰值 {3:F3} / 欠载 {4} / 状态 {5} / 格式 {6}",
                        s.DelayMs, s.BufferMs, expect, s.SourcePeak, s.Underruns, s.Status, s.FormatText));
                    Line(string.Format("        原始: lag起 {0}ms / lag止 {1}ms / 目标 {2}ms / 块长 {3}ms",
                        s.LagStartMs, s.LagEndMs, s.TargetLagMs, s.BlockMs));

                    if (!okRun) _failures++;
                    if (!okPeak) _failures++;
                    if (!okBuf) _failures++;
                    if (!okErr) _failures++;
                }
            }
            finally
            {
                Line("  停止引擎…");
                engine.Stop();
                engine.Dispose();
                Line("  引擎已停止。");
            }
        }

        // 阶段 2：系统声音环回采集，验证采集侧通路（1.5s）
        private static void PhaseLoopback()
        {
            Line("");
            Line("=== 阶段2：默认输出设备环回采集（1.5s） ===");

            try
            {
                List<DeviceInfo> render = DeviceCatalog.Enumerate(EDataFlow.Render, true);
                DeviceInfo def = null;
                foreach (DeviceInfo d in render) { if (d.IsDefault) { def = d; break; } }
                if (def == null && render.Count > 0) def = render[0];
                if (def == null)
                {
                    Line("  跳过：无输出设备");
                    return;
                }

                AudioEngine engine = new AudioEngine();
                try
                {
                    engine.MasterGain = 0f;
                    List<DeviceSink> sinks = new List<DeviceSink>();
                    engine.Start(def.Id, SourceKind.Loopback, sinks);
                    Thread.Sleep(1500);

                    CaptureWorker cap = engine.Capture;
                    long frames = cap != null ? cap.FramesCaptured : 0;
                    bool ok = frames > 0;
                    Line(string.Format("  [{0}] {1} 采集帧数 {2} / 错误 {3}",
                        ok ? "OK  " : "FAIL", def.DisplayName, frames, cap != null && cap.Error != null ? cap.Error : "无"));
                    if (!ok) _failures++;
                }
                finally
                {
                    engine.Stop();
                    engine.Dispose();
                }
            }
            catch (Exception ex)
            {
                Line("  FAIL 环回采集异常: " + ex.Message);
                _failures++;
            }
        }
    }
}
