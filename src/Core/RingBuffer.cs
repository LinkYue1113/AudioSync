// 单写多读的音频环形缓冲。
// 生产者在“未来”写入，消费者按 pos = write - 延时 读取，永远落后至少 MIN_LEAD 帧，
// 因此读写区域不会重叠，无需加锁（写入点用 Volatile 发布）。
using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace AudioSync.Core
{
    internal sealed class RingBuffer
    {
        private readonly float[] _data;      // 交错存储
        private readonly int _channels;
        private readonly int _capacity;      // 帧数
        private long _writeFrames;           // 单调递增的已写帧数
        private readonly float[] _scratch;   // 原生格式 -> float 转换用

        public int Channels { get { return _channels; } }
        public int CapacityFrames { get { return _capacity; } }
        public int SampleRate { get; private set; }

        public long WriteFrames
        {
            get { return Volatile.Read(ref _writeFrames); }
        }

        public RingBuffer(int sampleRate, int channels, int capacityFrames)
        {
            SampleRate = sampleRate;
            _channels = channels;
            _capacity = Math.Max(4096, capacityFrames);
            _data = new float[(long)_capacity * _channels];
            _scratch = new float[65536 * Math.Max(1, channels)];
        }

        /// <summary>把非托管音频数据转换为 float 并写入。</summary>
        public void WriteNative(IntPtr src, int frames, WaveFormatInfo fmt)
        {
            if (src == IntPtr.Zero || frames <= 0) return;

            int ch = fmt.Channels;
            int need = frames * ch;
            if (_scratch.Length < need) return; // 包大小异常，丢弃

            bool isFloat = fmt.IsFloat;
            int bps = fmt.BytesPerSample;
            int validBits = fmt.ValidBits > 0 ? fmt.ValidBits : fmt.BitsPerSample;

            for (int i = 0; i < frames; i++)
            {
                IntPtr basePtr = new IntPtr(src.ToInt64() + (long)i * fmt.BlockAlign);
                int o = i * ch;
                for (int c = 0; c < ch; c++)
                {
                    IntPtr p = new IntPtr(basePtr.ToInt64() + (long)c * bps);
                    float v;
                    if (isFloat)
                    {
                        v = bps == 4 ? BitConverter.ToSingle(ReadBytes(p, 4), 0) : 0f;
                    }
                    else if (bps == 2)
                    {
                        v = Marshal.ReadInt16(p) / 32768f;
                    }
                    else if (bps == 4)
                    {
                        int s = Marshal.ReadInt32(p);
                        if (validBits <= 24) s = s >> 8; // 24-in-32 容器
                        v = s / 2147483648f;
                    }
                    else if (bps == 3)
                    {
                        int b0 = Marshal.ReadByte(p);
                        int b1 = Marshal.ReadByte(p, 1);
                        int b2 = Marshal.ReadByte(p, 2);
                        int s = (b2 << 24) | (b1 << 16) | (b0 << 8); // 补零到 32 位，再归一化
                        v = s / 2147483648f;
                    }
                    else
                    {
                        v = 0f;
                    }
                    _scratch[o + c] = v;
                }
            }
            WriteFloats(_scratch, frames, ch);
        }

        private static byte[] ReadBytes(IntPtr p, int count)
        {
            byte[] b = new byte[count];
            Marshal.Copy(p, b, 0, count);
            return b;
        }

        /// <summary>写入 float 数据；srcChannels 与环形缓冲声道数不同时做简单映射。</summary>
        public void WriteFloats(float[] src, int frames, int srcChannels)
        {
            if (frames <= 0) return;
            long w = Volatile.Read(ref _writeFrames);
            int cap = _capacity;
            int ch = _channels;

            for (int i = 0; i < frames; i++)
            {
                int idx = (int)((w + i) % cap) * ch;
                int si = i * srcChannels;
                if (srcChannels == ch)
                {
                    for (int c = 0; c < ch; c++) _data[idx + c] = src[si + c];
                }
                else
                {
                    for (int c = 0; c < ch; c++)
                    {
                        int sc = c < srcChannels ? c : (srcChannels == 1 ? 0 : -1);
                        _data[idx + c] = sc >= 0 ? src[si + sc] : 0f;
                    }
                }
            }
            Volatile.Write(ref _writeFrames, w + frames);
        }

        public void WriteSilence(int frames)
        {
            if (frames <= 0) return;
            long w = Volatile.Read(ref _writeFrames);
            int cap = _capacity;
            int ch = _channels;
            for (int i = 0; i < frames; i++)
            {
                int idx = (int)((w + i) % cap) * ch;
                for (int c = 0; c < ch; c++) _data[idx + c] = 0f;
            }
            Volatile.Write(ref _writeFrames, w + frames);
        }

        /// <summary>读取单声道的一个采样点（绝对帧号）。越界返回 0。</summary>
        public float Sample(int ch, long frame)
        {
            return SampleAt(ch, frame, Volatile.Read(ref _writeFrames));
        }

        /// <summary>批量读取时的快速版本：committed 由调用方一次性读取，避免重复的 volatile 访问。</summary>
        public float SampleAt(int ch, long frame, long committed)
        {
            if (frame < 0 || frame >= committed || frame <= committed - _capacity) return 0f;
            return _data[(int)(frame % _capacity) * _channels + ch];
        }
    }
}
