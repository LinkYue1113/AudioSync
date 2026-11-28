// 32 抽头 Kaiser 窗 sinc 插值器（相位表 + 相邻相位线性混合）。
// 用途：1) 不同采样率设备之间的转换；2) 微小的读指针速率修正（时钟漂移对齐），
// 修正量限制在 ±3%，听感上表现为极其微小、不可察觉的音高变化。
using System;

namespace AudioSync.Core
{
    internal static class SincResampler
    {
        public const int Taps = 32;
        private const int Phases = 512;
        private const int ZeroCrossings = 15;   // 系数下标 k 对应 offset = k - 15
        private const double Beta = 9.0;

        private static readonly float[] Table = BuildTable();

        private static float[] BuildTable()
        {
            int rows = Phases + 1;
            float[] t = new float[rows * Taps];
            double denom = BesselI0(Beta);

            for (int p = 0; p < rows; p++)
            {
                double frac = p / (double)Phases;
                double sum = 0.0;
                for (int k = 0; k < Taps; k++)
                {
                    double x = frac - (k - ZeroCrossings);
                    double v;
                    if (Math.Abs(x) < 1e-9)
                    {
                        v = 1.0;
                    }
                    else if (Math.Abs(x) >= 16.0)
                    {
                        v = 0.0;
                    }
                    else
                    {
                        double sinc = Math.Sin(Math.PI * x) / (Math.PI * x);
                        double r = x / 16.0;
                        double w = BesselI0(Beta * Math.Sqrt(1.0 - r * r)) / denom;
                        v = sinc * w;
                    }
                    t[p * Taps + k] = (float)v;
                    sum += v;
                }
                if (sum != 0.0)
                {
                    for (int k = 0; k < Taps; k++) t[p * Taps + k] = (float)(t[p * Taps + k] / sum);
                }
            }
            return t;
        }

        private static double BesselI0(double x)
        {
            double sum = 1.0;
            double term = 1.0;
            double y = x * x / 4.0;
            for (int k = 1; k < 64; k++)
            {
                term *= y / ((double)k * k);
                sum += term;
                if (term < 1e-14 * sum) break;
            }
            return sum;
        }

        /// <summary>按小数相位 frac∈[0,1) 生成 32 个插值系数。</summary>
        public static void FillCoefficients(double frac, float[] dst)
        {
            if (frac < 0) frac = 0;
            if (frac >= 1.0) frac = 0.999999;
            double xf = frac * Phases;
            int i0 = (int)xf;
            if (i0 > Phases - 1) i0 = Phases - 1;
            double a = xf - i0;
            int r0 = i0 * Taps;
            int r1 = (i0 + 1) * Taps;
            float fa = (float)a;
            float fb = 1f - fa;
            for (int k = 0; k < Taps; k++)
            {
                dst[k] = Table[r0 + k] * fb + Table[r1 + k] * fa;
            }
        }

        /// <summary>从环形缓冲按绝对小数位置 pos 读取一个声道的一个采样。</summary>
        public static float Read(RingBuffer ring, int channel, double pos, float[] coeffs)
        {
            long baseIdx = (long)Math.Floor(pos);
            double frac = pos - baseIdx;
            FillCoefficients(frac, coeffs);

            float acc = 0f;
            long start = baseIdx - ZeroCrossings;
            for (int k = 0; k < Taps; k++)
            {
                float s = ring.Sample(channel, start + k);
                if (s != 0f) acc += s * coeffs[k];
            }
            return acc;
        }
    }
}
