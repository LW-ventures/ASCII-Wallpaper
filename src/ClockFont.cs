using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace AsciiWallpaper;

/// <summary>Bild aus Zeichenzellen: je Zelle ein Byte, wie viel davon Schrift ist (0 = nichts, 255 = ganz).</summary>
internal sealed class CellMask
{
    public readonly int W, H;
    public readonly byte[] Data;

    public CellMask(int w, int h) { W = Math.Max(1, w); H = Math.Max(1, h); Data = new byte[W * H]; }

    public void Paste(CellMask m, int x, int y)
    {
        for (int j = 0; j < m.H; j++)
            for (int i = 0; i < m.W; i++)
            {
                int tx = x + i, ty = y + j;
                if (tx >= 0 && ty >= 0 && tx < W && ty < H) Data[ty * W + tx] = Math.Max(Data[ty * W + tx], m.Data[j * m.W + i]);
            }
    }
}

/// <summary>Eine Schrift, die Text als Zeichenzellen liefert.</summary>
internal abstract class ClockFont
{
    public const string Letters = "ACDEFGHIMNORSTUWY";   // alles, was in Wochentagen vorkommt (deutsch und englisch)
    public const string Digits = "0123456789:";

    public abstract bool HasLetters { get; }
    public abstract bool HasDigits { get; }

    /// <summary>Nur in diesen Schritten ändert sich die Höhe wirklich.</summary>
    public virtual int Step { get { return 1; } }

    /// <summary>Kleinste Höhe, in der die Schrift lesbar ist.</summary>
    public int MinSize { get { return Math.Max(5, Step); } }

    /// <summary>Nächste Höhe, die die Schrift wirklich hat.</summary>
    public int Snap(int size) { return Math.Max(MinSize, (int)Math.Round(size / (double)Step) * Step); }

    /// <summary>Breite eines Zeichens in Zellen, dazu der Abstand, den die Schrift links und rechts davon vorsieht.</summary>
    protected sealed class Metric { public int W; public double Left, Right; }

    /// <param name="height">Höhe der Großbuchstaben bzw. Ziffern in Zellen.</param>
    /// <param name="aspect">Breite einer Zelle geteilt durch ihre Höhe.</param>
    protected abstract Metric[] Measure(string text, int height, double aspect);

    protected abstract CellMask[] Draw(string text, int height, double aspect);

    /// <summary>Linke Kante jedes Zeichens und die Gesamtbreite.</summary>
    int[] Layout(string text, int height, double aspect, int spacing, out int total)
    {
        Metric[] g = Measure(text, height, aspect);
        // Ziffern bekommen alle denselben Platz, sonst springt die Uhrzeit bei jeder 1 hin und her
        int slot = text.Any(char.IsDigit) ? Measure("0123456789", height, aspect).Max(x => x.W) : 0;
        var at = new int[g.Length];
        total = 0;
        for (int i = 0; i < g.Length; i++)
        {
            if (i > 0) total += Math.Max(1, (int)Math.Round(g[i - 1].Right + g[i].Left)) + spacing;
            int w = char.IsDigit(text[i]) ? slot : g[i].W;
            at[i] = total + (w - g[i].W) / 2;
            total += w;
        }
        return at;
    }

    public int Width(string text, int height, double aspect, int spacing)
    {
        int total;
        Layout(text, height, aspect, spacing, out total);
        return total;
    }

    /// <param name="spacing">Zusätzlicher Abstand zwischen den Zeichen in Zellen.</param>
    public CellMask Render(string text, int height, double aspect, int spacing)
    {
        int total;
        int[] at = Layout(text, height, aspect, spacing, out total);
        CellMask[] cells = Draw(text, height, aspect);
        var all = new CellMask(total, cells.Length == 0 ? 1 : cells[0].H);
        for (int i = 0; i < cells.Length; i++) all.Paste(cells[i], at[i], 0);
        return all;
    }
}

/// <summary>Eingebaute Lämpchen-Schrift, 5 × 7 Punkte. Bleibt auch in der kleinsten Größe lesbar.</summary>
internal sealed class LampFont : ClockFont
{
    // je Zeichen sieben Zeilen, das linke Lämpchen ist das höchste der fünf Bits
    static readonly Dictionary<char, byte[]> Rows = new Dictionary<char, byte[]>
    {
        { 'A', new byte[] { 14, 17, 17, 31, 17, 17, 17 } }, { 'C', new byte[] { 14, 17, 16, 16, 16, 17, 14 } },
        { 'D', new byte[] { 30, 17, 17, 17, 17, 17, 30 } }, { 'E', new byte[] { 31, 16, 16, 30, 16, 16, 31 } },
        { 'F', new byte[] { 31, 16, 16, 30, 16, 16, 16 } }, { 'G', new byte[] { 14, 17, 16, 23, 17, 17, 14 } },
        { 'H', new byte[] { 17, 17, 17, 31, 17, 17, 17 } }, { 'I', new byte[] { 14, 4, 4, 4, 4, 4, 14 } },
        { 'M', new byte[] { 17, 27, 21, 21, 17, 17, 17 } }, { 'N', new byte[] { 17, 25, 21, 19, 17, 17, 17 } },
        { 'O', new byte[] { 14, 17, 17, 17, 17, 17, 14 } }, { 'R', new byte[] { 30, 17, 17, 30, 20, 18, 17 } },
        { 'S', new byte[] { 15, 16, 16, 14, 1, 1, 30 } }, { 'T', new byte[] { 31, 4, 4, 4, 4, 4, 4 } },
        { 'U', new byte[] { 17, 17, 17, 17, 17, 17, 14 } }, { 'W', new byte[] { 17, 17, 17, 21, 21, 21, 10 } },
        { 'Y', new byte[] { 17, 17, 10, 4, 4, 4, 4 } },
        { '0', new byte[] { 14, 17, 17, 17, 17, 17, 14 } }, { '1', new byte[] { 4, 12, 4, 4, 4, 4, 14 } },
        { '2', new byte[] { 14, 17, 1, 2, 4, 8, 31 } }, { '3', new byte[] { 31, 2, 4, 2, 1, 17, 14 } },
        { '4', new byte[] { 2, 6, 10, 18, 31, 2, 2 } }, { '5', new byte[] { 31, 16, 30, 1, 1, 17, 14 } },
        { '6', new byte[] { 6, 8, 16, 30, 17, 17, 14 } }, { '7', new byte[] { 31, 1, 2, 4, 8, 8, 8 } },
        { '8', new byte[] { 14, 17, 17, 14, 17, 17, 14 } }, { '9', new byte[] { 14, 17, 17, 15, 1, 2, 12 } },
        { ':', new byte[] { 0, 4, 4, 0, 4, 4, 0 } },
    };

    public override bool HasLetters { get { return true; } }
    public override bool HasDigits { get { return true; } }

    public override int Step { get { return 7; } }

    int Lamp(int height) { return Snap(height) / 7; }          // ein Lämpchen = so viele Zellen breit und hoch
    static int Cols(char c) { return c == ':' ? 3 : 5; }

    protected override Metric[] Measure(string text, int height, double aspect)
    {
        int k = Lamp(height);
        return text.Select(c => new Metric { W = Cols(c) * k, Left = k / 2.0, Right = k / 2.0 }).ToArray();
    }

    protected override CellMask[] Draw(string text, int height, double aspect)
    {
        int k = Lamp(height);
        return text.Select(c =>
        {
            byte[] rows = Rows[c];
            int first = c == ':' ? 1 : 0;
            var m = new CellMask(Cols(c) * k, 7 * k);
            for (int y = 0; y < m.H; y++)
                for (int x = 0; x < m.W; x++)
                    if ((rows[y / k] >> (4 - first - x / k) & 1) != 0) m.Data[y * m.W + x] = 255;
            return m;
        }).ToArray();
    }
}

/// <summary>Fehler beim Laden einer Schrift, dessen Text direkt angezeigt werden kann.</summary>
internal sealed class ClockFontException : Exception
{
    public ClockFontException(string message) : base(message) { }
}

/// <summary>
/// Schrift aus einer .ttf- oder .otf-Datei. Gezeichnet wird mit GDI, weil GDI+ (System.Drawing) die meisten
/// .otf-Dateien nicht kann. Die Schrift gilt nur in dieser App und wird nicht in Windows installiert.
/// </summary>
internal sealed class FileFont : ClockFont
{
    const int Em = 256;          // Zeichengröße in Pixeln, bevor in Zellen umgerechnet wird
    const int Margin = Em;       // Platz ringsum für Schwünge, die über den Kegel ragen

    public readonly string Name;
    readonly int _weight;
    readonly bool _italic, _letters, _digits;
    readonly object _gate = new object();
    readonly Dictionary<char, Ink> _ink = new Dictionary<char, Ink>();

    sealed class Ink { public int Left, Right, Top, Bottom, Width; public byte[] Px = new byte[0]; public double Before, After; }

    public override bool HasLetters { get { return _letters; } }
    public override bool HasDigits { get { return _digits; } }

    public FileFont(byte[] file)
    {
        string name; int weight; bool italic;
        try { ReadNames(file, out name, out weight, out italic); }
        catch (IndexOutOfRangeException) { throw new ClockFontException("Die Schriftdatei ist beschädigt."); }
        Name = name; _weight = weight; _italic = italic;

        uint count;
        // bleibt geladen, bis die App endet
        if (AddFontMemResourceEx(file, (uint)file.Length, IntPtr.Zero, out count) == IntPtr.Zero || count == 0)
            throw new ClockFontException("Windows kann diese Schrift nicht lesen.");

        bool letters = false, digits = false, found = false;
        WithFont(dc =>
        {
            var face = new StringBuilder(64);
            GetTextFace(dc, face.Capacity, face);
            found = string.Equals(face.ToString(), FaceName, StringComparison.OrdinalIgnoreCase);
            letters = Has(dc, Letters);
            digits = Has(dc, Digits);
        });
        if (!found) throw new ClockFontException("Windows kann diese Schrift nicht verwenden.");
        _letters = letters; _digits = digits;
    }

    string FaceName { get { return Name.Length > 31 ? Name.Substring(0, 31) : Name; } }   // Grenze von GDI

    static bool Has(IntPtr dc, string chars)
    {
        var idx = new ushort[chars.Length];
        return GetGlyphIndices(dc, chars, chars.Length, idx, 1) != 0xFFFFFFFF && idx.All(i => i != 0xFFFF);
    }

    // ------------------------------------------------------------ Zeichnen

    /// <summary>Gezeichnete Zeichen samt gemeinsamer Ober- und Unterkante, damit alle auf einer Linie stehen.</summary>
    Ink[] Inks(string text, out int top, out int bottom)
    {
        string set = text.Any(char.IsLetter) ? Letters : Digits;
        lock (_gate)
        {
            if (set.Any(c => !_ink.ContainsKey(c))) WithFont(dc => { foreach (char c in set) if (!_ink.ContainsKey(c)) _ink[c] = Trace(dc, c); });
            var used = set.Select(c => _ink[c]).Where(i => i.Right > i.Left).ToList();
            top = used.Count == 0 ? 0 : used.Min(i => i.Top);
            bottom = used.Count == 0 ? 1 : used.Max(i => i.Bottom);
            return text.Select(c => _ink[c]).ToArray();
        }
    }

    protected override Metric[] Measure(string text, int height, double aspect)
    {
        int top, bottom;
        Ink[] inks = Inks(text, out top, out bottom);
        double cw = (bottom - top) / (double)height * aspect;
        return inks.Select(i => new Metric { W = CellsWide(i, cw), Left = i.Before / cw, Right = i.After / cw }).ToArray();
    }

    protected override CellMask[] Draw(string text, int height, double aspect)
    {
        int top, bottom;
        Ink[] inks = Inks(text, out top, out bottom);
        double ch = (bottom - top) / (double)height;
        return inks.Select(i => ToCells(i, top, height, ch, ch * aspect)).ToArray();
    }

    // Breite auf ganze Zellen: linke und rechte Kante werden scharf, gleiche Buchstaben sehen immer gleich aus
    static int CellsWide(Ink ink, double cw) { return Math.Max(1, (int)Math.Round((ink.Right - ink.Left) / cw)); }

    static CellMask ToCells(Ink ink, int top, int height, double ch, double cw)
    {
        int w = CellsWide(ink, cw);
        var m = new CellMask(w, height);
        if (ink.Right <= ink.Left) return m;
        double sx = (ink.Right - ink.Left) / (double)w;
        var sum = new double[w * height];
        double max = 0;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < w; x++)
            {
                double v = Average(ink, ink.Left + x * sx, ink.Left + (x + 1) * sx, top + y * ch, top + (y + 1) * ch);
                sum[y * w + x] = v;
                if (v > max) max = v;
            }
        // dünne Schriften füllen nie eine ganze Zelle: auf die kräftigste Stelle beziehen, sonst wären sie kaum zu sehen
        double gain = max > 0 ? 255.0 / Math.Max(max, 40) : 0;
        for (int i = 0; i < sum.Length; i++) m.Data[i] = (byte)Math.Min(255, sum[i] * gain);
        return m;
    }

    static double Average(Ink ink, double x0, double x1, double y0, double y1)
    {
        double total = 0;
        int h = ink.Px.Length / ink.Width;
        for (int y = Math.Max(0, (int)y0); y < y1 && y < h; y++)
        {
            double wy = Math.Min(y + 1, y1) - Math.Max(y, y0);
            for (int x = Math.Max(0, (int)x0); x < x1 && x < ink.Width; x++)
                total += ink.Px[y * ink.Width + x] * wy * (Math.Min(x + 1, x1) - Math.Max(x, x0));
        }
        return total / ((x1 - x0) * (y1 - y0));
    }

    static Ink Trace(IntPtr dc, char c)
    {
        SIZE size;
        string s = c.ToString();
        GetTextExtentPoint32(dc, s, 1, out size);
        int w = size.cx + 2 * Margin, h = size.cy + 2 * Margin;
        var info = new BITMAPINFO { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        IntPtr bits, bmp = CreateDIBSection(dc, ref info, 0, out bits, IntPtr.Zero, 0);
        if (bmp == IntPtr.Zero) throw new ClockFontException("Die Schrift konnte nicht gezeichnet werden.");
        var px = new byte[w * h];
        IntPtr old = SelectObject(dc, bmp);
        try
        {
            SetBkMode(dc, 1);
            SetTextColor(dc, 0xFFFFFF);
            TextOut(dc, Margin, Margin, s, 1);
            GdiFlush();
            var raw = new int[w * h];
            Marshal.Copy(bits, raw, 0, raw.Length);
            for (int i = 0; i < raw.Length; i++) px[i] = (byte)(raw[i] >> 8 & 255);
        }
        finally { SelectObject(dc, old); DeleteObject(bmp); }

        var ink = new Ink { Left = w, Right = 0, Top = h, Bottom = 0, Width = w, Px = px };
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (px[y * w + x] > 96)
                {
                    if (x < ink.Left) ink.Left = x;
                    if (x >= ink.Right) ink.Right = x + 1;
                    if (y < ink.Top) ink.Top = y;
                    if (y >= ink.Bottom) ink.Bottom = y + 1;
                }
        ink.Before = ink.Left - Margin;
        ink.After = Margin + size.cx - ink.Right;
        return ink;
    }

    void WithFont(Action<IntPtr> work)
    {
        IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
        IntPtr font = CreateFont(-Em, 0, 0, 0, _weight, _italic ? 1u : 0u, 0, 0, 1, 0, 0, 4 /* geglättet */, 0, FaceName);
        IntPtr old = SelectObject(dc, font);
        try { work(dc); }
        finally { SelectObject(dc, old); DeleteObject(font); DeleteDC(dc); }
    }

    // ------------------------------------------------------------ Name und Stärke aus der Datei lesen

    static int U16(byte[] d, int i) { return d[i] << 8 | d[i + 1]; }
    static int U32(byte[] d, int i) { return d[i] << 24 | d[i + 1] << 16 | d[i + 2] << 8 | d[i + 3]; }

    static void ReadNames(byte[] d, out string name, out int weight, out bool italic)
    {
        name = ""; weight = 400; italic = false;
        int kind = U32(d, 0);
        if (kind != 0x00010000 && kind != 0x4F54544F /* OTTO */ && kind != 0x74727565 /* true */)
            throw new ClockFontException("Das ist keine .ttf- oder .otf-Schrift.");
        int tables = U16(d, 4);
        for (int t = 0; t < tables; t++)
        {
            int rec = 12 + t * 16, tag = U32(d, rec), at = U32(d, rec + 8);
            if (at < 0) throw new ClockFontException("Die Schriftdatei ist beschädigt.");
            if (tag == 0x4F532F32)          // OS/2
            {
                weight = Math.Min(1000, Math.Max(1, U16(d, at + 4)));
                italic = (U16(d, at + 62) & 1) != 0;
            }
            else if (tag == 0x6E616D65)     // name
            {
                int count = U16(d, at + 2), text = at + U16(d, at + 4), best = 0;
                for (int i = 0; i < count; i++)
                {
                    int r = at + 6 + i * 12;
                    if (U16(d, r) != 3 || U16(d, r + 6) != 1) continue;         // Windows, Familienname
                    int rank = U16(d, r + 4) == 0x409 ? 2 : 1;                  // am liebsten der englische
                    if (rank <= best) continue;
                    int start = text + U16(d, r + 10), len = U16(d, r + 8);
                    if (start + len > d.Length) continue;
                    name = Encoding.BigEndianUnicode.GetString(d, start, len);
                    best = rank;
                }
            }
        }
        if (name.Trim().Length == 0) throw new ClockFontException("In der Schriftdatei steht kein Name.");
    }

    // ------------------------------------------------------------ GDI

    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFO
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant, colors;
    }

    [DllImport("gdi32.dll")] static extern IntPtr AddFontMemResourceEx(byte[] font, uint size, IntPtr reserved, out uint count);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern int SetBkMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] static extern uint SetTextColor(IntPtr dc, uint color);
    [DllImport("gdi32.dll")] static extern bool GdiFlush();
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFO info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateFontW")]
    static extern IntPtr CreateFont(int height, int width, int escapement, int orientation, int weight, uint italic, uint underline,
        uint strikeOut, uint charSet, uint outPrecision, uint clipPrecision, uint quality, uint pitchAndFamily, string face);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetTextFaceW")]
    static extern int GetTextFace(IntPtr dc, int count, StringBuilder name);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetGlyphIndicesW")]
    static extern uint GetGlyphIndices(IntPtr dc, string text, int count, [Out] ushort[] indices, uint flags);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetTextExtentPoint32W")]
    static extern bool GetTextExtentPoint32(IntPtr dc, string text, int count, out SIZE size);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, EntryPoint = "TextOutW")]
    static extern bool TextOut(IntPtr dc, int x, int y, string text, int count);
}
