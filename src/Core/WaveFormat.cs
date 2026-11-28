// WAVEFORMATEX / WAVEFORMATEXTENSIBLE 的读取与构造（纯手工，避免结构体封送歧义）。
using System;
using System.Runtime.InteropServices;

namespace AudioSync.Core
{
    internal static class AudioSubFormats
    {
        public static readonly Guid IeeeFloat = new Guid("00000003-0000-0010-8000-00AA00389B71");
        public static readonly Guid Pcm = new Guid("00000001-0000-0010-8000-00AA00389B71");

        public const ushort WAVE_FORMAT_PCM = 1;
        public const ushort WAVE_FORMAT_IEEE_FLOAT = 3;
        public const ushort WAVE_FORMAT_EXTENSIBLE = 0xFFFE;

        public const uint SPEAKER_FRONT_LEFT = 0x1;
        public const uint SPEAKER_FRONT_RIGHT = 0x2;
        public const uint SPEAKER_MONO = 0x4;
        public const uint SPEAKER_STEREO = 0x3;
    }

    internal sealed class WaveFormatInfo
    {
        public ushort FormatTag;
        public ushort Channels;
        public uint SampleRate;
        public ushort BitsPerSample;
        public ushort BlockAlign;
        public ushort ExtraSize;
        public bool IsExtensible;
        public ushort ValidBits;
        public uint ChannelMask;
        public Guid SubFormat;

        public int BytesPerSample
        {
            get { return BitsPerSample / 8; }
        }

        public bool IsFloat
        {
            get
            {
                if (IsExtensible) return SubFormat == AudioSubFormats.IeeeFloat;
                return FormatTag == AudioSubFormats.WAVE_FORMAT_IEEE_FLOAT;
            }
        }

        public bool IsPcm
        {
            get
            {
                if (IsExtensible) return SubFormat == AudioSubFormats.Pcm;
                return FormatTag == AudioSubFormats.WAVE_FORMAT_PCM;
            }
        }

        /// <summary>把设备返回的 WAVEFORMATEX* 解析成托管对象。</summary>
        public static WaveFormatInfo FromNative(IntPtr p)
        {
            if (p == IntPtr.Zero) throw new ArgumentNullException("p");

            WaveFormatInfo f = new WaveFormatInfo();
            f.FormatTag = (ushort)Marshal.ReadInt16(p, 0);
            f.Channels = (ushort)Marshal.ReadInt16(p, 2);
            f.SampleRate = (uint)Marshal.ReadInt32(p, 4);
            f.BlockAlign = (ushort)Marshal.ReadInt16(p, 12);
            f.BitsPerSample = (ushort)Marshal.ReadInt16(p, 14);
            f.ExtraSize = (ushort)Marshal.ReadInt16(p, 16);

            if (f.FormatTag == AudioSubFormats.WAVE_FORMAT_EXTENSIBLE && f.ExtraSize >= 22)
            {
                f.IsExtensible = true;
                f.ValidBits = (ushort)Marshal.ReadInt16(p, 18);
                f.ChannelMask = (uint)Marshal.ReadInt32(p, 20);
                byte[] g = new byte[16];
                Marshal.Copy(new IntPtr(p.ToInt64() + 24), g, 0, 16);
                f.SubFormat = new Guid(g);
            }
            else
            {
                f.ValidBits = f.BitsPerSample;
                f.ChannelMask = f.Channels == 1 ? AudioSubFormats.SPEAKER_MONO
                               : f.Channels == 2 ? AudioSubFormats.SPEAKER_STEREO : 0;
                f.SubFormat = f.FormatTag == AudioSubFormats.WAVE_FORMAT_IEEE_FLOAT
                              ? AudioSubFormats.IeeeFloat : AudioSubFormats.Pcm;
            }
            return f;
        }

        /// <summary>分配一块非托管 WAVEFORMATEX(EXTENSIBLE)，调用方负责 Marshal.FreeHGlobal。</summary>
        public IntPtr AllocateNative()
        {
            int size = IsExtensible ? 40 : 18;
            IntPtr p = Marshal.AllocHGlobal(size);
            Marshal.WriteInt16(p, 0, (short)FormatTag);
            Marshal.WriteInt16(p, 2, (short)Channels);
            Marshal.WriteInt32(p, 4, (int)SampleRate);
            ushort blockAlign = (ushort)(Channels * BytesPerSample);
            Marshal.WriteInt32(p, 8, (int)(SampleRate * blockAlign));
            Marshal.WriteInt16(p, 12, (short)blockAlign);
            Marshal.WriteInt16(p, 14, (short)BitsPerSample);
            Marshal.WriteInt16(p, 16, (short)(IsExtensible ? 22 : 0));

            if (IsExtensible)
            {
                Marshal.WriteInt16(p, 18, (short)ValidBits);
                Marshal.WriteInt32(p, 20, (int)ChannelMask);
                byte[] g = SubFormat.ToByteArray();
                Marshal.Copy(g, 0, new IntPtr(p.ToInt64() + 24), 16);
            }
            return p;
        }

        public override string ToString()
        {
            string kind = IsFloat ? "float" : (IsPcm ? "pcm" : "0x" + FormatTag.ToString("X4"));
            return string.Format("{0} Hz / {1} ch / {2} bit {3}", SampleRate, Channels, BitsPerSample, kind);
        }

        public string ShortName
        {
            get { return string.Format("{0}kHz/{1}ch", SampleRate / 1000.0, Channels); }
        }
    }
}
