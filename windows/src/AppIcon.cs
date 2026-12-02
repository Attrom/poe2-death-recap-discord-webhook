using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace DeathRecapPoster
{
    /// <summary>The app's icon (a white skull on dark red), drawn in code so no image files are needed.</summary>
    internal static class AppIcon
    {
        static readonly Color Top = Color.FromArgb(196, 38, 38);
        static readonly Color Bottom = Color.FromArgb(112, 14, 14);
        static readonly Color Bone = Color.FromArgb(250, 246, 240);

        public static Bitmap Draw(int size)
        {
            var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);
                float s = size;
                using (GraphicsPath bg = RoundedRect(new RectangleF(0, 0, s, s), s * 0.2f))
                using (var brush = new LinearGradientBrush(new RectangleF(0, 0, s, s), Top, Bottom, 90f))
                {
                    g.FillPath(brush, bg);
                }
                using (var bone = new SolidBrush(Bone))
                using (var dark = new SolidBrush(Bottom))
                {
                    // cranium and jaw
                    g.FillEllipse(bone, s * 0.20f, s * 0.13f, s * 0.60f, s * 0.56f);
                    using (GraphicsPath jaw = RoundedRect(new RectangleF(s * 0.32f, s * 0.52f, s * 0.36f, s * 0.31f), s * 0.07f))
                    {
                        g.FillPath(bone, jaw);
                    }
                    // eyes and nose
                    g.FillEllipse(dark, s * 0.29f, s * 0.35f, s * 0.17f, s * 0.18f);
                    g.FillEllipse(dark, s * 0.54f, s * 0.35f, s * 0.17f, s * 0.18f);
                    g.FillPolygon(dark, new[]
                    {
                        new PointF(s * 0.50f, s * 0.54f),
                        new PointF(s * 0.45f, s * 0.63f),
                        new PointF(s * 0.55f, s * 0.63f),
                    });
                    if (size >= 32)
                    {
                        using (var pen = new Pen(Bottom, Math.Max(1f, s * 0.035f)))
                        {
                            for (int i = 1; i <= 3; i++)
                            {
                                float x = s * (0.32f + 0.09f * i);
                                g.DrawLine(pen, x, s * 0.71f, x, s * 0.82f);
                            }
                        }
                    }
                }
            }
            return bmp;
        }

        static GraphicsPath RoundedRect(RectangleF r, float radius)
        {
            var path = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        /// <summary>An icon of the given size. Keep it for the app's lifetime.</summary>
        public static Icon Create(int size)
        {
            using (var ms = new MemoryStream())
            {
                WriteIco(ms, new[] { size });
                ms.Position = 0;
                return new Icon(ms, size, size);
            }
        }

        /// <summary>Writes a .ico with the given sizes (bitmaps up to 64 px, PNG for larger).</summary>
        public static void WriteIco(Stream output, int[] sizes)
        {
            var images = new List<byte[]>();
            foreach (int size in sizes)
            {
                using (Bitmap bmp = Draw(size))
                {
                    images.Add(size > 64 ? Png(bmp) : Dib(bmp));
                }
            }
            var w = new BinaryWriter(output);
            w.Write((short)0);
            w.Write((short)1);
            w.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                int size = sizes[i];
                w.Write((byte)(size >= 256 ? 0 : size));
                w.Write((byte)(size >= 256 ? 0 : size));
                w.Write((byte)0);
                w.Write((byte)0);
                w.Write((short)1);
                w.Write((short)32);
                w.Write(images[i].Length);
                w.Write(offset);
                offset += images[i].Length;
            }
            foreach (byte[] image in images) w.Write(image);
            w.Flush();
        }

        static byte[] Png(Bitmap bmp)
        {
            using (var ms = new MemoryStream())
            {
                bmp.Save(ms, ImageFormat.Png);
                return ms.ToArray();
            }
        }

        /// <summary>The classic icon image: BITMAPINFOHEADER, bottom-up BGRA rows, AND mask.</summary>
        static byte[] Dib(Bitmap bmp)
        {
            int w = bmp.Width, h = bmp.Height;
            var pixels = new byte[w * h * 4];
            BitmapData data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < h; y++)
                {
                    Marshal.Copy(new IntPtr(data.Scan0.ToInt64() + (long)y * data.Stride), pixels, y * w * 4, w * 4);
                }
            }
            finally
            {
                bmp.UnlockBits(data);
            }
            int maskStride = ((w + 31) / 32) * 4;
            using (var ms = new MemoryStream())
            {
                var bw = new BinaryWriter(ms);
                bw.Write(40);
                bw.Write(w);
                bw.Write(h * 2);
                bw.Write((short)1);
                bw.Write((short)32);
                bw.Write(0);
                bw.Write(w * h * 4 + maskStride * h);
                bw.Write(0);
                bw.Write(0);
                bw.Write(0);
                bw.Write(0);
                for (int y = h - 1; y >= 0; y--) bw.Write(pixels, y * w * 4, w * 4);
                for (int y = h - 1; y >= 0; y--)
                {
                    var row = new byte[maskStride];
                    for (int x = 0; x < w; x++)
                    {
                        if (pixels[(y * w + x) * 4 + 3] == 0) row[x / 8] |= (byte)(0x80 >> (x % 8));
                    }
                    bw.Write(row);
                }
                bw.Flush();
                return ms.ToArray();
            }
        }
    }
}
