// 生成 app.ico：先画一张 1024 的大图，再高质量缩到各个尺寸，小尺寸边缘才干净。
// 只依赖 System.Drawing，可用 csc 直接编译：
//   csc /nologo /target:exe /out:tools\bin\MakeIcon.exe /r:System.Drawing.dll tools\MakeIcon.cs
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

internal static class MakeIcon
{
    private static void Main(string[] args)
    {
        string outPath = args.Length > 0 ? args[0] : "app.ico";
        string pngPath = args.Length > 1 ? args[1] : null;
        int[] sizes = new int[] { 16, 20, 24, 32, 40, 48, 64, 128, 256 };

        List<byte[]> images = new List<byte[]>();
        using (Bitmap big = Render(1024))
        {
            if (pngPath != null)
            {
                using (Bitmap p = Scale(big, 256)) p.Save(pngPath, ImageFormat.Png);
            }

            foreach (int s in sizes)
            {
                using (Bitmap bmp = Scale(big, s))
                {
                    // 256 用 PNG 压缩（Vista+ 支持），其余用 32bpp DIB，兼容性最好
                    images.Add(s >= 256 ? ToPng(bmp) : ToDib(bmp));
                }
            }
        }

        using (FileStream fs = new FileStream(outPath, FileMode.Create, FileAccess.Write))
        using (BinaryWriter w = new BinaryWriter(fs))
        {
            w.Write((short)0);
            w.Write((short)1);
            w.Write((short)sizes.Length);

            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                int s = sizes[i];
                w.Write((byte)(s >= 256 ? 0 : s));
                w.Write((byte)(s >= 256 ? 0 : s));
                w.Write((byte)0);
                w.Write((byte)0);
                w.Write((short)1);
                w.Write((short)32);
                w.Write(images[i].Length);
                w.Write(offset);
                offset += images[i].Length;
            }

            foreach (byte[] img in images) w.Write(img);
        }

        Console.WriteLine("icon -> " + outPath);
        if (pngPath != null) Console.WriteLine("png  -> " + pngPath);
    }

    /// <summary>1024 的大图：蓝色圆角方块 + 白色喇叭 + 两道声波。</summary>
    private static Bitmap Render(int size)
    {
        Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.Clear(Color.Transparent);

            float s = size;
            float pad = s * 0.03f;
            RectangleF rect = new RectangleF(pad, pad, s - pad * 2, s - pad * 2);
            float r = s * 0.225f;

            // 背景：竖向渐变
            using (GraphicsPath bg = RoundedRect(rect, r))
            using (LinearGradientBrush b = new LinearGradientBrush(rect,
                       Color.FromArgb(255, 74, 170, 255), Color.FromArgb(255, 0, 76, 180), 90f))
            {
                // 三段渐变（上亮下暗），比"渐变 + 半透明高光"平滑，不会出现横向色带
                ColorBlend blend = new ColorBlend(3);
                blend.Colors = new Color[]
                {
                    Color.FromArgb(255, 86, 178, 255),
                    Color.FromArgb(255, 24, 116, 226),
                    Color.FromArgb(255, 0, 68, 168)
                };
                blend.Positions = new float[] { 0f, 0.46f, 1f };
                b.InterpolationColors = blend;
                g.FillPath(b, bg);

                // 内描边，让边缘更利落
                using (Pen edge = new Pen(Color.FromArgb(46, 255, 255, 255), s * 0.012f))
                {
                    g.DrawPath(edge, bg);
                }
            }

            // 喇叭（锥形 + 箱体）
            PointF[] cone = new PointF[]
            {
                new PointF(s * 0.215f, s * 0.395f),
                new PointF(s * 0.335f, s * 0.395f),
                new PointF(s * 0.505f, s * 0.245f),
                new PointF(s * 0.505f, s * 0.755f),
                new PointF(s * 0.335f, s * 0.605f),
                new PointF(s * 0.215f, s * 0.605f)
            };
            using (SolidBrush white = new SolidBrush(Color.White))
            {
                g.FillPolygon(white, cone);
            }

            // 两道声波
            float penW = s * 0.072f;
            using (Pen p = new Pen(Color.White, penW))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                for (int k = 0; k < 2; k++)
                {
                    float rr = s * (0.145f + 0.125f * k);
                    RectangleF arc = new RectangleF(s * 0.505f - rr, s * 0.5f - rr, rr * 2, rr * 2);
                    g.DrawArc(p, arc, -52f, 104f);
                }
            }
        }
        return bmp;
    }

    private static Bitmap Scale(Bitmap src, int size)
    {
        Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.Clear(Color.Transparent);
            g.DrawImage(src, new Rectangle(0, 0, size, size), new Rectangle(0, 0, src.Width, src.Height), GraphicsUnit.Pixel);
        }
        return bmp;
    }

    private static byte[] ToPng(Bitmap bmp)
    {
        using (MemoryStream ms = new MemoryStream())
        {
            bmp.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }
    }

    private static GraphicsPath RoundedRect(RectangleF rect, float radius)
    {
        GraphicsPath path = new GraphicsPath();
        float d = radius * 2;
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    // 转成 ICO 内的 DIB：BITMAPINFOHEADER + 32bpp BGRA（自下而上）+ AND 掩码
    private static byte[] ToDib(Bitmap bmp)
    {
        int w = bmp.Width, h = bmp.Height;
        int xorSize = w * h * 4;
        int maskRow = ((w + 31) / 32) * 4;
        int maskSize = maskRow * h;

        using (MemoryStream ms = new MemoryStream())
        using (BinaryWriter bw = new BinaryWriter(ms))
        {
            bw.Write(40);                 // biSize
            bw.Write(w);                  // biWidth
            bw.Write(h * 2);              // biHeight（XOR + AND）
            bw.Write((short)1);           // biPlanes
            bw.Write((short)32);          // biBitCount
            bw.Write(0);                  // biCompression = BI_RGB
            bw.Write(xorSize + maskSize); // biSizeImage
            bw.Write(0);                  // biXPelsPerMeter
            bw.Write(0);                  // biYPelsPerMeter
            bw.Write(0);                  // biClrUsed
            bw.Write(0);                  // biClrImportant

            for (int y = h - 1; y >= 0; y--)
            {
                for (int x = 0; x < w; x++)
                {
                    Color c = bmp.GetPixel(x, y);
                    bw.Write(c.B);
                    bw.Write(c.G);
                    bw.Write(c.R);
                    bw.Write(c.A);
                }
            }

            byte[] row = new byte[maskRow];
            for (int y = h - 1; y >= 0; y--)
            {
                for (int i = 0; i < maskRow; i++) row[i] = 0;
                for (int x = 0; x < w; x++)
                {
                    if (bmp.GetPixel(x, y).A < 128) row[x / 8] |= (byte)(0x80 >> (x % 8));
                }
                bw.Write(row);
            }

            bw.Flush();
            return ms.ToArray();
        }
    }
}
