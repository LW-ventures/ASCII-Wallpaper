using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace AsciiWallpaper;

/// <summary>Programmsymbol: zwei Wellenlinien über Sandpunkten auf Schwarz.</summary>
internal static class AppIcon
{
    public static Bitmap Draw(int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        float s = size;
        using (var bg = new SolidBrush(Color.FromArgb(255, 9, 13, 14)))
            g.FillRectangle(bg, 0, 0, s, s);

        void Wave(float y, float amp, float width, Color c)
        {
            var pts = new PointF[33];
            for (int i = 0; i < pts.Length; i++)
            {
                float x = i / 32f;
                pts[i] = new PointF(s * (0.12f + 0.76f * x), s * y + MathF.Sin(x * MathF.PI * 3f) * s * amp);
            }
            using var pen = new Pen(c, Math.Max(1.2f, s * width)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawLines(pen, pts);
        }

        Wave(0.30f, 0.055f, 0.10f, Color.FromArgb(225, 250, 244));
        Wave(0.53f, 0.055f, 0.10f, Color.FromArgb(70, 200, 184));

        using (var sand = new SolidBrush(Color.FromArgb(232, 138, 52)))
        {
            float d = Math.Max(1.5f, s * 0.11f);
            for (int i = 0; i < 3; i++)
                g.FillRectangle(sand, s * (0.20f + i * 0.25f), s * 0.74f, d, d);
        }
        return bmp;
    }

    public static Icon Create(int size)
    {
        using var bmp = Draw(size);
        return Icon.FromHandle(bmp.GetHicon());
    }

    /// <summary>Schreibt eine .ico-Datei mit mehreren Größen (PNG-komprimiert).</summary>
    public static void WriteIco(string path)
    {
        int[] sizes = { 16, 20, 24, 32, 48, 64, 256 };
        var images = sizes.Select(sz =>
        {
            using var bmp = Draw(sz);
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }).ToArray();

        using var fs = File.Create(path);
        using var w = new BinaryWriter(fs);
        w.Write((short)0);
        w.Write((short)1);
        w.Write((short)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)0);
            w.Write((byte)0);
            w.Write((short)1);
            w.Write((short)32);
            w.Write(images[i].Length);
            w.Write(offset);
            offset += images[i].Length;
        }
        foreach (var img in images) w.Write(img);
    }
}
