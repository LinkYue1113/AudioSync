// 音源采集线程：WASAPI 环回采集（系统声音）、普通输入设备采集，或内置测试音。
using System;
using System.Diagnostics;
using System.Threading;
using AudioSync.Interop;

namespace AudioSync.Core
{
    internal enum SourceKind
    {
        Loopback,   // 采集某个放音设备的环回（即“系统声音”）
        Input,      // 采集麦克风等输入设备
        Tone,       // 内置测试音（1kHz 正弦 + 每秒一次咔哒），用于人工校时
        Click       // 只有咔哒（其余静音），供自动延时对齐测量到达时刻
    }

    internal sealed class CaptureWorker
    {
        private readonly string _deviceId;
        private readonly SourceKind _kind;
        private readonly int _capacityMs;
        private readonly ManualResetEventSlim _ready = new ManualResetEventSlim(false);
        private volatile bool _stop;
        private Thread _thread;

        public volatile RingBuffer Ring;
        public volatile string Error;
        public volatile bool Running;
        public long FramesCaptured;

        private long _toneFrames;

        public CaptureWorker(string deviceId, SourceKind kind, int capacityMs)
        {
            _deviceId = deviceId;
            _kind = kind;
            _capacityMs = capacityMs;
        }

        public void Start()
        {
            _thread = new Thread(Body);
            _thread.IsBackground = true;
            _thread.Name = "AudioCapture";
            _thread.Priority = ThreadPriority.Highest;
            _thread.Start();
        }

        public bool WaitReady(int milliseconds)
        {
            return _ready.Wait(milliseconds);
        }

        public void RequestStop()
        {
            _stop = true;
        }

        public void Join(int milliseconds)
        {
            if (_thread != null) _thread.Join(milliseconds);
        }

        private void Body()
        {
            try
            {
                NativeMethods.CoInitializeEx(IntPtr.Zero, NativeMethods.COINIT_MULTITHREADED);
                try
                {
                    if (_kind == SourceKind.Tone || _kind == SourceKind.Click) RunTone();
                    else RunWasapi();
                }
                finally
                {
                    NativeMethods.CoUninitialize();
                }
            }
            catch (Exception ex)
            {
                Error = ex.Message;
                _ready.Set();
            }
            finally
            {
                Running = false;
            }
        }

        // ------------------------------------------------------------ 测试音

        private void RunTone()
        {
            const int rate = 48000;
            const int channels = 2;
            Ring = new RingBuffer(rate, channels, _capacityMs * rate / 1000);
            Running = true;
            _ready.Set();

            float[] block = new float[960 * channels];
            long t0 = Stopwatch.GetTimestamp();
            while (!_stop)
            {
                double elapsed = (Stopwatch.GetTimestamp() - t0) / (double)Stopwatch.Frequency;
                long target = (long)(elapsed * rate);
                long gap = target - Ring.WriteFrames;
                if (gap > 0)
                {
                    if (gap > 4800) gap = 4800;
                    int frames = (int)gap;
                    for (int i = 0; i < frames; i++)
                    {
                        float v = NextToneSample();
                        block[i * 2] = v;
                        block[i * 2 + 1] = v;
                    }
                    Ring.WriteFloats(block, frames, channels);
                    FramesCaptured += frames;
                }
                else
                {
                    Thread.Sleep(2);
                }
            }
        }

        private float NextToneSample()
        {
            const double rate = 48000.0;
            const double clickLen = 0.004;                                // 4ms
            double t = _toneFrames / rate;
            _toneFrames++;
            double phaseInSecond = t - Math.Floor(t);

            if (_kind == SourceKind.Click)
            {
                // 纯咔哒：3kHz 短脉冲 + 升余弦包络，其余全部静音，便于用能量法定位到达时刻
                if (phaseInSecond >= clickLen) return 0f;
                double env = Math.Sin(Math.PI * phaseInSecond / clickLen);
                return (float)(0.6 * env * Math.Sin(2.0 * Math.PI * 3000.0 * t));
            }

            double v = 0.08 * Math.Sin(2.0 * Math.PI * 1000.0 * t);      // 常驻 1kHz 底音
            if (phaseInSecond < 0.004)                                    // 每秒一次咔哒
            {
                v += 0.55 * Math.Sin(2.0 * Math.PI * 2000.0 * t);
            }
            return (float)v;
        }

        // ------------------------------------------------------------ WASAPI

        private void RunWasapi()
        {
            IMMDevice device = DeviceCatalog.Open(_deviceId);
            if (device == null) throw new InvalidOperationException("找不到音频设备（可能已拔出）");

            IAudioClient client = null;
            IAudioCaptureClient capture = null;
            IntPtr evt = IntPtr.Zero;
            IntPtr fmtPtr = IntPtr.Zero;
            try
            {
                client = Wasapi.ActivateClient(device);
                int hr = client.GetMixFormat(out fmtPtr);
                if (hr != 0 || fmtPtr == IntPtr.Zero) throw new InvalidOperationException("读取设备格式失败");
                WaveFormatInfo fmt = WaveFormatInfo.FromNative(fmtPtr);

                int capacityFrames = _capacityMs * (int)fmt.SampleRate / 1000;
                Ring = new RingBuffer((int)fmt.SampleRate, fmt.Channels, capacityFrames);

                AudioClientStreamFlags flags = AudioClientStreamFlags.EventCallback;
                if (_kind == SourceKind.Loopback) flags |= AudioClientStreamFlags.Loopback;

                long bufferDuration = 200L * 10000L; // 200ms
                hr = client.Initialize(AudioClientShareMode.Shared, flags, bufferDuration, 0, fmtPtr, IntPtr.Zero);
                if (hr != 0)
                {
                    throw new InvalidOperationException("打开采集流失败 HRESULT=0x" + hr.ToString("X8"));
                }

                capture = Wasapi.GetCaptureClient(client);
                evt = NativeMethods.CreateEvent(IntPtr.Zero, false, false, IntPtr.Zero);
                client.SetEventHandle(evt);
                hr = client.Start();
                if (hr != 0) throw new InvalidOperationException("启动采集失败 HRESULT=0x" + hr.ToString("X8"));

                Running = true;
                _ready.Set();

                long t0 = Stopwatch.GetTimestamp();
                long lastData = t0;

                while (!_stop)
                {
                    NativeMethods.WaitForSingleObject(evt, 50);

                    bool got = false;
                    while (true)
                    {
                        uint packet;
                        if (capture.GetNextPacketSize(out packet) != 0) break;
                        if (packet == 0) break;

                        IntPtr data;
                        uint frames;
                        uint flagsBuf;
                        long devPos, qpcPos;
                        if (capture.GetBuffer(out data, out frames, out flagsBuf, out devPos, out qpcPos) != 0) break;
                        if (frames > 0 && data != IntPtr.Zero)
                        {
                            Ring.WriteNative(data, (int)frames, fmt);
                            FramesCaptured += frames;
                            got = true;
                        }
                        capture.ReleaseBuffer(frames);
                    }

                    long now = Stopwatch.GetTimestamp();
                    if (got)
                    {
                        lastData = now;
                    }
                    else if ((now - lastData) * 1000.0 / Stopwatch.Frequency > 30.0)
                    {
                        // 系统处于静音/空闲时环回不送数据：按墙钟补静音，保证下游不断流
                        PadSilence(t0, now, (int)fmt.SampleRate);
                    }
                }
            }
            finally
            {
                if (client != null)
                {
                    try { client.Stop(); } catch (Exception) { }
                    Marshal_Release(client);
                }
                if (capture != null) Marshal_Release(capture);
                if (evt != IntPtr.Zero) NativeMethods.CloseHandle(evt);
                if (fmtPtr != IntPtr.Zero) System.Runtime.InteropServices.Marshal.FreeCoTaskMem(fmtPtr);
                if (device != null) System.Runtime.InteropServices.Marshal.ReleaseComObject(device);
            }
        }

        private static void Marshal_Release(object comObject)
        {
            try { System.Runtime.InteropServices.Marshal.ReleaseComObject(comObject); }
            catch (Exception) { }
        }

        private void PadSilence(long t0, long now, int rate)
        {
            double elapsed = (now - t0) / (double)Stopwatch.Frequency;
            long target = (long)(elapsed * rate);
            long gap = target - Ring.WriteFrames;
            if (gap <= rate / 100) return;          // 小于 10ms 不补
            if (gap > rate) gap = rate;             // 单次最多补 1 秒
            Ring.WriteSilence((int)gap);
        }
    }
}
