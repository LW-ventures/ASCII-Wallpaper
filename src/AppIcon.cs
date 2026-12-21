using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace AsciiWallpaper;

/// <summary>
/// Programmsymbol: eine Leinwand im Querformat auf einer Staffelei, alles aus farbigen Punkten auf Schwarz.
/// Auf der Leinwand ein Sonnenuntergang über dem Meer. Kleine Größen nutzen ein gröberes Raster mit
/// eckigen Punkten, damit das Symbol im Tray scharf bleibt.
/// </summary>
internal static class AppIcon
{
    static readonly Color Sky1 = C(0x5b3a8c), Sky2 = C(0xc4508f), Sky3 = C(0xff7a59), Sun = C(0xffd166),
        Sea = C(0x2b8c9e), Sea2 = C(0x5cd6c4), Frame = C(0xe6efec), Wood = C(0xb07a4a);
    static Color C(int rgb) => Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);

    // Leinwand von X0..X1 / Y0..Y1 (Anteile der Symbolgröße), Beine darunter
    const float X0 = 0.05f, X1 = 0.95f, Y0 = 0.16f, Y1 = 0.62f, Bottom = 0.95f;

    static (Color c, float v)? Scene(float u, float v)
    {
        float d = MathF.Sqrt(MathF.Pow((u - 0.64f) * 1.7f, 2) + MathF.Pow(v - 0.45f, 2));
        if (v < 0.58f)
        {
            if (d < 0.2f) return (Sun, 1f);
            return (v < 0.2f ? Sky1 : v < 0.4f ? Sky2 : Sky3, 0.55f + v * 0.6f);
        }
        if (v < 0.66f) return (Sea2, 0.9f);
        float w = MathF.Sin(u * 16 + v * 9) * 0.5f + 0.5f;
        return (w > 0.5f ? Sea2 : Sea, 0.45f + 0.4f * w);
    }

    static (Color c, float v)? Pixel(float u, float v, float edge, float leg, float mid)
    {
        if (u > X0 && u < X1 && v > Y0 && v < Y1)
        {
            if (u < X0 + edge || u > X1 - edge || v < Y0 + edge || v > Y1 - edge) return (Frame, 0.6f);
            return Scene((u - X0 - edge) / (X1 - X0 - 2 * edge), (v - Y0 - edge) / (Y1 - Y0 - 2 * edge));
        }
        bool Leg(float a, float b) { float t = (v - Y1) / (Bottom - Y1); return MathF.Abs(u - (a + (b - a) * t)) < leg; }
        if (v >= Y1 && v < Bottom && (Leg(0.3f, 0.16f) || Leg(0.7f, 0.84f) || Leg(mid, mid))) return (Wood, 0.65f);
        if (v > 0.1f && v <= Y0 && MathF.Abs(u - mid) < leg) return (Wood, 0.65f);
        return null;
    }

    public static Bitmap Draw(int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.FromArgb(255, 10, 12, 12));

        // Bis 64 px: Raster aus eckigen Punkten genau auf den Pixeln, damit nichts verschwimmt
        // (16-32 px: Punkt = 2 Pixel ohne Lücke, 48-64 px: Punkt = 2 Pixel plus 1 Pixel Lücke).
        // Größer: feines Raster mit runden Punkten, deren Größe die Helligkeit zeigt.
        bool small = size <= 64, gap = size > 32 && size <= 64;
        int n = !small ? 21 : gap ? size / 3 : size / 2;
        float cell = size / (float)n;
        float edge = size <= 16 ? 0f : small ? 1.01f / n : 0.045f;
        float leg = small ? 0.55f / n : 0.035f;
        float mid = small ? (n / 2 + 0.5f) / n : 0.5f;   // Mittelbein genau auf eine Punktspalte
        g.SmoothingMode = small ? SmoothingMode.None : SmoothingMode.AntiAlias;
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                float u = (i + 0.5f) / n, v = (j + 0.5f) / n;
                var p = Pixel(u, v, edge, leg, mid);
                if (p == null) continue;
                var (col, val) = p.Value;
                if (small)
                {
                    // Helligkeit über die Farbe statt über die Punktgröße
                    float k = 0.55f + 0.45f * val;
                    using var b = new SolidBrush(Color.FromArgb(255, (int)(col.R * k), (int)(col.G * k), (int)(col.B * k)));
                    int px = (int)MathF.Round(i * cell), py = (int)MathF.Round(j * cell);
                    int w = (int)MathF.Round((i + 1) * cell) - px - (gap ? 1 : 0);
                    int h = (int)MathF.Round((j + 1) * cell) - py - (gap ? 1 : 0);
                    g.FillRectangle(b, px, py, w, h);
                }
                else
                {
                    float r = cell * (0.16f + 0.36f * val);
                    using var b = new SolidBrush(col);
                    g.FillEllipse(b, (i + 0.5f) * cell - r, (j + 0.5f) * cell - r, 2 * r, 2 * r);
                }
            }
        return bmp;
    }
    /// <summary>Testbild: alle Größen nebeneinander, kleine pixelgenau vergrößert.</summary>
    public static void Sheet(string path)
    {
        int[] sizes = { 16, 24, 32, 48, 64, 256 };
        using var sheet = new Bitmap(10 + sizes.Length * 138, 150);
        using var g = Graphics.FromImage(sheet);
        g.Clear(Color.FromArgb(48, 48, 48));
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        int x = 10;
        foreach (int sz in sizes)
        {
            using var b = Draw(sz);
            g.DrawImage(b, x, 10, 128, 128);
            x += 138;
        }
        sheet.Save(path, ImageFormat.Png);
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
