// 单个输出设备的工作线程：
//   共享模式下持续把环形缓冲里“当前应当播放”的音频写入设备，并做两件事：
//     1) 按用户设定的延时偏移读取位置；
//     2) 用 ±0.5% 的微速率修正抵消设备间时钟漂移（听不出来），
//        用户拖动延时滑块时则用 20ms 交叉淡入淡出平滑跳转，避免爆音。
using System;
using System.Runtime.InteropServices;
using System.Threading;
using AudioSync.Interop;

namespace AudioSync.Core
{
    internal sealed class DeviceSink
    {
        public readonly string Id;
        public readonly string Name;

        private readonly AudioEngine _engine;

        private volatile int _delayMs;
        private volatile float _volume = 1f;
        private volatile bool _muted;
        private volatile bool _enabled;
        private volatile bool _stop;
        private volatile string _status = "未启用";
        private int _delayGen;
        private int _lastGen;

        private Thread _thread;
        private RingBuffer _ring;
        private float[] _mix = new float[0];
        private float[] _frameA = new float[8];
        private float[] _frameB = new float[8];
        private readonly float[] _coeff = new float[SincResampler.Taps];
        private int[] _chanMap = new int[0];
        private int _dstChannels = 2;

        private double _pos;
        private double _oldPos;
        private int _fadeLeft;
        private int _fadeLen;
        private bool _primed;

        private long _framesRendered;
        private volatile float _peak;
        private volatile float _sourcePeak;
        private int _underruns;
        private int _bufferMs;
        private int _lagStartMs;
        private int _lagEndMs;
        private int _targetLagMs;
        private int _blockMs;
        private string _formatText = "";
        private volatile bool _running;

        public DeviceSink(string id, string name, AudioEngine engine)
        {
            Id = id;
            Name = name;
            _engine = engine;
        }

        // ------------------------------------------------------------ 可调参数

        public int DelayMs
        {
            get { return _delayMs; }
            set
            {
                int v = value < 0 ? 0 : (value > 2000 ? 2000 : value);
                if (v != _delayMs)
                {
                    _delayMs = v;
                    Interlocked.Increment(ref _delayGen);
                }
            }
        }

        public int VolumePercent
        {
            get { return (int)Math.Round(_volume * 100f); }
            set
            {
                int v = value < 0 ? 0 : (value > 100 ? 100 : value);
                _volume = v / 100f;
            }
        }

        public bool Muted
        {
            get { return _muted; }
            set { _muted = value; }
        }

        public bool RequestedEnabled
        {
            get { return _enabled; }
            set { _enabled = value; }
        }

        public bool IsRunning { get { return _running; } }
        public string Status { get { return _status; } }

        /// <summary>最近一次填充的峰值（0..1，带衰减），用于界面电平显示与自检。</summary>
        public float Peak { get { return _peak; } }

        /// <summary>音源本身的电平（不含设备音量/总音量），只给自检用：静音跑自检时也能确认信号到了。</summary>
        public float SourcePeak { get { return _sourcePeak; } }

        public void Attach(RingBuffer ring)
        {
            _ring = ring;
        }
        public int Underruns { get { return _underruns; } }
        public int BufferMs { get { return _bufferMs; } }

        /// <summary>调试用：填充前的写头-读点距离（ms）、填充后的距离、目标距离、本块时长。</summary>
        public int LagStartMs { get { return _lagStartMs; } }
        public int LagEndMs { get { return _lagEndMs; } }
        public int TargetLagMs { get { return _targetLagMs; } }
        public int BlockMs { get { return _blockMs; } }
        public string FormatText { get { return _formatText; } }

        // ------------------------------------------------------------ 生命周期

        public void StartThread()
        {
            if (_thread != null) return;
            _stop = false;
            _primed = false;
            _thread = new Thread(Run);
            _thread.IsBackground = true;
            _thread.Name = "Sink:" + Name;
            _thread.Priority = ThreadPriority.AboveNormal;
            _thread.Start();
        }

        public void StopThread()
        {
            _stop = true;
            Thread t = _thread;
            if (t != null)
            {
                try { t.Join(2000); }
                catch (Exception) { }
            }
            _thread = null;
            _running = false;
            _peak = 0f;               // 停止后电平表立刻归零，不要停在最后一帧
            _sourcePeak = 0f;
        }

        // ------------------------------------------------------------ 主循环

        private void Run()
        {
            IntPtr evt = IntPtr.Zero;
            IAudioClient client = null;
            IAudioRenderClient render = null;
            IMMDevice device = null;
            IntPtr fmtPtr = IntPtr.Zero;

            try
            {
                NativeMethods.CoInitializeEx(IntPtr.Zero, NativeMethods.COINIT_MULTITHREADED);

                device = DeviceCatalog.Open(Id);
                if (device == null) throw new InvalidOperationException("设备不存在或已拔出");

                client = Wasapi.ActivateClient(device);
                int hr = client.GetMixFormat(out fmtPtr);
                if (hr != 0 || fmtPtr == IntPtr.Zero) throw new InvalidOperationException("读取设备格式失败");
                WaveFormatInfo fmt = WaveFormatInfo.FromNative(fmtPtr);
                _formatText = fmt.ToString();

                IntPtr outFmt = fmt.AllocateNative();
                try
                {
                    hr = client.Initialize(AudioClientShareMode.Shared,
                                           AudioClientStreamFlags.EventCallback,
                                           40L * 10000L, 0, outFmt, IntPtr.Zero);
                }
                finally
                {
                    Marshal.FreeHGlobal(outFmt);
                }
                if (hr != 0) throw new InvalidOperationException("打开输出流失败 HRESULT=0x" + hr.ToString("X8"));

                uint bufferFrames;
                client.GetBufferSize(out bufferFrames);
                if (bufferFrames == 0) throw new InvalidOperationException("设备缓冲为 0");

                _dstChannels = fmt.Channels;
                _mix = new float[bufferFrames * _dstChannels];
                _frameA = new float[_dstChannels];
                _frameB = new float[_dstChannels];
                _chanMap = BuildChannelMap(_ring.Channels, _dstChannels);

                render = Wasapi.GetRenderClient(client);

                evt = NativeMethods.CreateEvent(IntPtr.Zero, false, false, IntPtr.Zero);
                bool eventMode = evt != IntPtr.Zero && client.SetEventHandle(evt) == 0;

                hr = client.Start();
                if (hr != 0) throw new InvalidOperationException("启动输出失败 HRESULT=0x" + hr.ToString("X8"));

                _running = true;
                _status = "运行中";
                _primed = false;

                int idleTicks = 0;

                while (!_stop)
                {
                    if (eventMode) NativeMethods.WaitForSingleObject(evt, 100);
                    else Thread.Sleep(2);
                    if (_stop) break;

                    uint padding;
                    if (client.GetCurrentPadding(out padding) != 0)
                    {
                        Interlocked.Increment(ref _underruns);
                        Thread.Sleep(2);
                        continue;
                    }

                    int avail = (int)bufferFrames - (int)padding;
                    if (avail <= 0)
                    {
                        // 设备不消费数据（未接显示器、被独占、虚拟设备无宿主）
                        idleTicks++;
                        if (idleTicks > 12 && _status == "运行中") _status = "无输出（设备未在播放）";
                        continue;
                    }

                    if (idleTicks > 12 && _status == "无输出（设备未在播放）") _status = "运行中";
                    idleTicks = 0;

                    IntPtr data;
                    if (render.GetBuffer((uint)avail, out data) != 0 || data == IntPtr.Zero)
                    {
                        Interlocked.Increment(ref _underruns);
                        continue;
                    }

                    FillBuffer(avail, data, fmt);
                    render.ReleaseBuffer((uint)avail, 0);
                }
            }
            catch (Exception ex)
            {
                _status = "错误：" + ex.Message;
            }
            finally
            {
                _running = false;
                if (client != null)
                {
                    try { client.Stop(); } catch (Exception) { }
                }
                if (render != null) Release(render);
                if (client != null) Release(client);
                if (device != null)
                {
                    try { Marshal.ReleaseComObject(device); } catch (Exception) { }
                }
                if (evt != IntPtr.Zero) NativeMethods.CloseHandle(evt);
                if (fmtPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(fmtPtr);
                try { NativeMethods.CoUninitialize(); } catch (Exception) { }
                if (!_stop) _status = "已断开";
            }
        }

        private static void Release(object o)
        {
            try { Marshal.ReleaseComObject(o); }
            catch (Exception) { }
        }

        // ------------------------------------------------------------ 核心：填数据

        private void FillBuffer(int frames, IntPtr dst, WaveFormatInfo fmt)
        {
            RingBuffer ring = _ring;
            if (ring == null) return;

            long committed = ring.WriteFrames;
            double srcRate = ring.SampleRate;
            int dstCh = fmt.Channels;

            double delayFrames = _delayMs * srcRate / 1000.0;
            double safety = srcRate * 0.05;                       // 预留 50ms 安全余量
            double target = committed - delayFrames - safety;

            if (!_primed)
            {
                _pos = target;
                _oldPos = target;
                _primed = true;
                _lastGen = Volatile.Read(ref _delayGen);
            }

            int gen = Volatile.Read(ref _delayGen);
            double drift = target - _pos;

            // 改延时、或偏差超过 40ms：直接跳到目标位置（20ms 交叉淡入淡出遮住跳变）。
            // 偏差在 40ms 以内时交给下面的微速率 PLL 平滑收敛，听感上不会有跳。
            if (gen != _lastGen || Math.Abs(drift) > srcRate * 0.04)
            {
                _oldPos = _pos;
                _pos = target;
                _fadeLen = (int)(srcRate * 0.02);
                _fadeLeft = _fadeLen;
                _lastGen = gen;
                drift = 0;
            }

            // 绝不能读到写头前面，也不能超出环形缓冲容量
            double maxPos = committed - SincResampler.Taps - 4;
            if (_pos > maxPos) _pos = maxPos;
            double minPos = committed - ring.CapacityFrames + SincResampler.Taps + 4;
            if (_pos < minPos) _pos = minPos;

            // 实测延时 = 写头与本设备当前读取位置之间的距离（这段音频正是即将送进设备的）
            _lagStartMs = (int)Math.Round((committed - _pos) * 1000.0 / srcRate);
            _targetLagMs = (int)Math.Round((committed - target) * 1000.0 / srcRate);
            _blockMs = (int)Math.Round(frames * 1000.0 / srcRate);
            _bufferMs = _lagStartMs - 50;
            if (_bufferMs < 0) _bufferMs = 0;

            // 慢速 PLL：把时钟漂移（设备与采集时钟不同步）压到 1% 以内，听不出来
            double corr = drift / (srcRate * 0.75);
            if (corr > 0.01) corr = 0.01;
            if (corr < -0.01) corr = -0.01;

            double baseStep = srcRate / fmt.SampleRate;
            double step = baseStep * (1.0 + corr);

            float gain = _muted ? 0f : _volume * _engine.MasterGain;
            if (gain < 0f) gain = 0f;
            if (gain > 2f) gain = 2f;

            float[] mix = _mix;
            float[] a = _frameA;
            float[] b = _frameB;
            int fadeLen = _fadeLen;
            double sumSq = 0.0;
            long sampleCount = 0;
            double sumSqIn = 0.0;
            long sampleCountIn = 0;

            for (int i = 0; i < frames; i++)
            {
                ReadFrame(_pos, a, committed);

                for (int c = 0; c < dstCh; c++)
                {
                    float src = a[c];
                    sumSqIn += (double)src * src;
                    sampleCountIn++;
                }

                int o = i * dstCh;
                if (_fadeLeft > 0 && fadeLen > 0)
                {
                    ReadFrame(_oldPos, b, committed);
                    float k = _fadeLeft / (float)fadeLen;          // 1 -> 0
                    float kk = 1f - k;
                    for (int c = 0; c < dstCh; c++)
                    {
                        mix[o + c] = (a[c] * kk + b[c] * k) * gain;
                    }
                    _oldPos += baseStep;
                    _fadeLeft--;
                }
                else
                {
                    for (int c = 0; c < dstCh; c++) mix[o + c] = a[c] * gain;
                }

                // 电平取"送进声卡的最终样本"（过了设备音量 / 静音 / 总音量），并且算 RMS 而不是峰值：
                // RMS 更接近人耳感受，也不会被每秒一次的咔哒声顶满，界面上的表才跟得上音量条。
                for (int c = 0; c < dstCh; c++)
                {
                    float m = mix[o + c];
                    sumSq += (double)m * m;
                    sampleCount++;
                }

                _pos += step;
            }

            WriteNative(dst, mix, frames * dstCh, fmt);

            _lagEndMs = (int)Math.Round((committed - _pos) * 1000.0 / srcRate);

            float level = sampleCount > 0 ? (float)Math.Sqrt(sumSq / sampleCount) : 0f;
            float decayed = _peak * 0.9f;
            _peak = level > decayed ? level : decayed;

            float inLevel = sampleCountIn > 0 ? (float)Math.Sqrt(sumSqIn / sampleCountIn) : 0f;
            float inDecayed = _sourcePeak * 0.9f;
            _sourcePeak = inLevel > inDecayed ? inLevel : inDecayed;

            _framesRendered += frames;
        }

        private void ReadFrame(double pos, float[] outFrame, long committed)
        {
            long baseIdx = (long)Math.Floor(pos);
            double frac = pos - baseIdx;
            SincResampler.FillCoefficients(frac, _coeff);

            RingBuffer ring = _ring;
            long start = baseIdx - 15;
            int dstCh = _dstChannels;

            for (int c = 0; c < dstCh; c++)
            {
                int sc = _chanMap[c];
                if (sc < 0) { outFrame[c] = 0f; continue; }
                float acc = 0f;
                for (int k = 0; k < SincResampler.Taps; k++)
                {
                    acc += ring.SampleAt(sc, start + k, committed) * _coeff[k];
                }
                outFrame[c] = acc;
            }
        }

        private static int[] BuildChannelMap(int srcChannels, int dstChannels)
        {
            int[] map = new int[dstChannels];
            for (int c = 0; c < dstChannels; c++)
            {
                if (srcChannels == 1) map[c] = 0;
                else if (c < srcChannels && c < 2) map[c] = c;      // 前左/前右直通
                else map[c] = -1;                                   // 其余声道补静音
            }
            return map;
        }

        private static void WriteNative(IntPtr dst, float[] mix, int count, WaveFormatInfo fmt)
        {
            if (fmt.IsFloat && fmt.BytesPerSample == 4)
            {
                Marshal.Copy(mix, 0, dst, count);
                return;
            }

            int bps = fmt.BytesPerSample;
            if (bps == 2)
            {
                for (int i = 0; i < count; i++)
                {
                    float v = mix[i];
                    if (v > 1f) v = 1f; else if (v < -1f) v = -1f;
                    Marshal.WriteInt16(dst, i * 2, (short)(v * 32767f));
                }
            }
            else if (bps == 4)
            {
                bool isFloat = fmt.IsFloat;
                for (int i = 0; i < count; i++)
                {
                    float v = mix[i];
                    if (v > 1f) v = 1f; else if (v < -1f) v = -1f;
                    if (isFloat) Marshal.WriteInt32(dst, i * 4, BitConverter.ToInt32(BitConverter.GetBytes(v), 0));
                    else Marshal.WriteInt32(dst, i * 4, (int)(v * 2147483647f));
                }
            }
            else if (bps == 3)
            {
                for (int i = 0; i < count; i++)
                {
                    float v = mix[i];
                    if (v > 1f) v = 1f; else if (v < -1f) v = -1f;
                    int s = (int)(v * 8388607f);
                    IntPtr p = new IntPtr(dst.ToInt64() + i * 3);
                    Marshal.WriteByte(p, 0, (byte)(s & 0xFF));
                    Marshal.WriteByte(p, 1, (byte)((s >> 8) & 0xFF));
                    Marshal.WriteByte(p, 2, (byte)((s >> 16) & 0xFF));
                }
            }
        }
    }
}
