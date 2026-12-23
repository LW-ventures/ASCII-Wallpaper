using System.Drawing;
using System.Globalization;
using System.Numerics;
using System.Text.Json;

namespace AsciiWallpaper;

/// <summary>Uhr eines Motivs: Wochentag und Uhrzeit, beide einzeln schaltbar, mit eigener Größe und Schrift.</summary>
internal sealed record ClockSettings
{
    public bool On { get; set; } = true;
    public bool Day { get; set; } = true;
    public bool Time { get; set; } = true;
    public int DaySize { get; set; } = 7;          // Höhe in Zeichen
    public int TimeSize { get; set; } = 14;
    public int DaySpacing { get; set; }            // zusätzlicher Abstand der Buchstaben in Zeichen
    public int TimeSpacing { get; set; }
    public string DayFont { get; set; } = ClockFonts.Lamp;
    public string TimeFont { get; set; } = ClockFonts.Lamp;
    public double X { get; set; } = 50;            // Mitte der Uhr, % des Bildschirms
    public double Y { get; set; } = 12;
    /// <summary>Wochentag und Uhrzeit einzeln platziert: X/Y gilt dann nur für die Uhrzeit, DayX/DayY für den Wochentag.</summary>
    public bool Split { get; set; }
    public double DayX { get; set; } = 50;
    public double DayY { get; set; } = 6;
    /// <summary>Bildschirm (MonitorInfo.Key), leer = automatisch.</summary>
    public string Screen { get; set; } = "";
    public bool Black { get; set; }                // Uhrzeit
    public int Opacity { get; set; } = 90;
    public bool? DayBlack { get; set; }            // Wochentag; null = wie die Uhrzeit
    public int? DayOpacity { get; set; }
    public bool English { get; set; }

    public const int MinSize = 5, MaxSize = 63, MaxSpacing = 20, MinOpacity = 10;
    /// <summary>Gröbere Zeichen machen die Uhr riesig; solange sie an ist, gilt höchstens diese Zeichengröße.</summary>
    public const int MaxCell = 13;

    /// <summary>Werte aus Dateien in den erlaubten Bereich holen.</summary>
    public ClockSettings Checked() => this with
    {
        DaySize = Math.Clamp(DaySize, MinSize, MaxSize),
        TimeSize = Math.Clamp(TimeSize, MinSize, MaxSize),
        DaySpacing = Math.Clamp(DaySpacing, 0, MaxSpacing),
        TimeSpacing = Math.Clamp(TimeSpacing, 0, MaxSpacing),
        DayFont = DayFont ?? ClockFonts.Lamp,
        TimeFont = TimeFont ?? ClockFonts.Lamp,
        Screen = Screen ?? "",
        X = Percent(X, 50),
        Y = Percent(Y, 12),
        DayX = Percent(DayX, 50),
        DayY = Percent(DayY, 6),
        Opacity = Math.Clamp(Opacity, MinOpacity, 100),
        DayBlack = DayBlack ?? Black,
        DayOpacity = Math.Clamp(DayOpacity ?? Opacity, MinOpacity, 100),
    };

    /// <summary>Deckkraft (0 bis 1) und schwarz: erst Uhrzeit, dann Wochentag, so wie der Shader es erwartet.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Vector4 ShaderLook => new(Opacity / 100f, Black ? 1 : 0, (DayOpacity ?? Opacity) / 100f, DayBlack ?? Black ? 1 : 0);

    static double Percent(double v, double def) => double.IsFinite(v) ? Math.Clamp(v, 0, 100) : def;

    /// <summary>
    /// Vorgabe aus motiv.json, alles darin ist freiwillig:
    /// "uhr": {"an":true,"x":90,"y":10,"tag":7,"zeit":14,"schwarz":false,"deckkraft":90,"sprache":"en"}
    /// und für den Wochentag allein "getrennt":true,"tagX":90,"tagY":5,"tagSchwarz":true,"tagDeckkraft":50
    /// </summary>
    public static ClockSettings FromMotif(JsonElement e)
    {
        var d = new ClockSettings();
        double Num(string k, double def) => e.TryGetProperty(k, out var v) ? v.GetDouble() : def;
        bool Flag(string k, bool def) => e.TryGetProperty(k, out var v) ? v.GetBoolean() : def;
        return (d with
        {
            On = Flag("an", d.On),
            X = Num("x", d.X),
            Y = Num("y", d.Y),
            Split = Flag("getrennt", d.Split),
            DayX = Num("tagX", d.DayX),
            DayY = Num("tagY", d.DayY),
            DaySize = (int)Num("tag", d.DaySize),
            TimeSize = (int)Num("zeit", d.TimeSize),
            Black = Flag("schwarz", d.Black),
            Opacity = (int)Num("deckkraft", d.Opacity),
            DayBlack = e.TryGetProperty("tagSchwarz", out var db) ? db.GetBoolean() : null,
            DayOpacity = e.TryGetProperty("tagDeckkraft", out var dd) ? (int)dd.GetDouble() : null,
            English = e.TryGetProperty("sprache", out var s) && s.GetString() == "en",
        }).Checked();
    }
}

/// <summary>Setzt Wochentag und Uhrzeit zu einem Bild aus Zeichenzellen zusammen und legt es auf den Bildschirm.</summary>
internal static class ClockFace
{
    static readonly string[] De = { "SONNTAG", "MONTAG", "DIENSTAG", "MITTWOCH", "DONNERSTAG", "FREITAG", "SAMSTAG" };
    static readonly string[] En = { "SUNDAY", "MONDAY", "TUESDAY", "WEDNESDAY", "THURSDAY", "FRIDAY", "SATURDAY" };

    public static (string Day, string Time) Text(ClockSettings c, DateTime now) =>
        (c.Day ? (c.English ? En : De)[(int)now.DayOfWeek] : "", c.Time ? now.ToString("HH':'mm", CultureInfo.InvariantCulture) : "");

    /// <summary>Größte Höhe, in der jeder Wochentag bzw. jede Uhrzeit auf den Bildschirm passt.</summary>
    static int MaxSize(ClockFont font, string[] texts, int spacing, double aspect, int cols, int rows)
    {
        for (int size = font.Snap(ClockSettings.MaxSize); size > font.MinSize; size -= font.Step)
            if (size <= rows && texts.All(t => font.Width(t, size, aspect, spacing) <= cols)) return size;
        return font.MinSize;
    }

    static ClockLine Line(string fontId, string text, string[] all, int size, int spacing, double aspect, int cols, int rows)
    {
        var font = ClockFonts.Get(fontId, all[0]);
        int max = MaxSize(font, all, spacing, aspect, cols, rows);
        size = Math.Min(font.Snap(size), max);
        while (spacing > 0 && all.Any(t => font.Width(t, size, aspect, spacing) > cols)) spacing--;
        return new ClockLine(text == "" ? null : font.Render(text, size, aspect, spacing), size, font.MinSize, max, font.Step);
    }

    /// <param name="offset">Lage des Bildschirms in der Gesamtfläche, in Pixeln.</param>
    /// <param name="cw">Größe einer Zelle in Pixeln.</param>
    public static ClockLayout Compose(ClockSettings c, string day, string time, Vector2 offset, int width, int height, int cw, int ch)
    {
        double aspect = cw / (double)ch;
        int cols = Math.Max(10, width / cw - 2), rows = Math.Max(7, height / ch - 2);
        var a = Line(c.DayFont, day, c.English ? En : De, c.DaySize, c.DaySpacing, aspect, cols, rows);
        var b = Line(c.TimeFont, time, new[] { "00:00" }, c.TimeSize, c.TimeSpacing, aspect, cols, rows);

        // Lage im Zeichenraster der Gesamtfläche; alles bleibt ganz auf dem Bildschirm
        static int Fit(double center, int size, double from, double to) =>
            Math.Max((int)Math.Ceiling(from), Math.Min((int)Math.Floor(to) - size, (int)Math.Round(center - size / 2.0)));
        Rectangle Place(double x, double y, int w, int h) => new(
            Fit((offset.X + x / 100 * width) / cw, w, offset.X / (double)cw, (offset.X + width) / (double)cw),
            Fit((offset.Y + y / 100 * height) / ch, h, offset.Y / (double)ch, (offset.Y + height) / (double)ch), w, h);

        Rectangle ra = default, rb = default;
        if (a.Mask != null && b.Mask != null && !c.Split)
        {
            int gap = Math.Max(2, (a.Mask.H + b.Mask.H) / 6), w = Math.Max(a.Mask.W, b.Mask.W);
            var block = Place(c.X, c.Y, w, a.Mask.H + gap + b.Mask.H);
            ra = new Rectangle(block.X + (w - a.Mask.W) / 2, block.Y, a.Mask.W, a.Mask.H);
            rb = new Rectangle(block.X + (w - b.Mask.W) / 2, block.Y + a.Mask.H + gap, b.Mask.W, b.Mask.H);
        }
        else
        {
            if (a.Mask != null) ra = c.Split ? Place(c.DayX, c.DayY, a.Mask.W, a.Mask.H) : Place(c.X, c.Y, a.Mask.W, a.Mask.H);
            if (b.Mask != null) rb = Place(c.X, c.Y, b.Mask.W, b.Mask.H);
        }
        var box = a.Mask == null ? rb : b.Mask == null ? ra : Rectangle.Union(ra, rb);
        CellMask? all = null;
        if (box.Width > 0)
        {
            all = new CellMask(box.Width, box.Height);
            if (a.Mask != null) all.Paste(a.Mask, ra.X - box.X, ra.Y - box.Y);
            if (b.Mask != null) all.Paste(b.Mask, rb.X - box.X, rb.Y - box.Y);
        }
        return new ClockLayout(all, box, a, ra, b, rb);
    }

    /// <summary>
    /// Bildschirm ohne eigene Wahl: einer, über dem kein anderer steht (dort ist meistens Himmel), am liebsten der Hauptbildschirm.
    /// </summary>
    public static int AutoScreen(IReadOnlyList<Rectangle> s)
    {
        int best = -1;
        for (int i = 0; i < s.Count; i++)
        {
            bool covered = false;
            for (int k = 0; k < s.Count; k++)
                covered |= k != i && s[k].Bottom <= s[i].Top + 8 && s[k].Left < s[i].Right && s[k].Right > s[i].Left;
            if (covered) continue;
            bool main = s[i].Location == Point.Empty;     // der Hauptbildschirm liegt in Windows immer bei 0/0
            if (best < 0 || main || (s[best].Location != Point.Empty && s[i].Left < s[best].Left)) best = i;
        }
        return Math.Max(best, 0);
    }
}

/// <summary>Eine Zeile der Uhr. Mask = null: ausgeschaltet. Size ist die wirkliche Höhe, Min/Max/Step sind die wählbaren Höhen.</summary>
internal sealed record ClockLine(CellMask? Mask, int Size, int Min, int Max, int Step);

/// <summary>Fertige Uhr: Bild und Lage im Zeichenraster der Gesamtfläche (Mask = null: nichts anzuzeigen).</summary>
internal sealed record ClockLayout(CellMask? Mask, Rectangle Box, ClockLine Day, Rectangle DayBox, ClockLine Time, Rectangle TimeBox)
{
    /// <summary>Gehört diese Zelle von Mask zum Wochentag? Wo sich beide überdecken, zählt die kräftigere Schrift.</summary>
    public bool IsDay(int i)
    {
        if (Mask == null || Day.Mask == null) return false;
        int x = Box.X + i % Mask.W - DayBox.X, y = Box.Y + i / Mask.W - DayBox.Y;
        if (x < 0 || y < 0 || x >= Day.Mask.W || y >= Day.Mask.H) return false;
        int v = Day.Mask.Data[y * Day.Mask.W + x];
        return v > 0 && v == Mask.Data[i];
    }

    /// <summary>Lage für den Shader.</summary>
    public Vector4 ShaderBox => Mask == null ? Vector4.Zero : new Vector4(Box.X, Box.Y, Box.Width, Box.Height);
}

/// <summary>
/// Alle Schriften für die Uhr: die eingebaute Lämpchen-Schrift, mitgelieferte (eingebettet unter schriften/)
/// und importierte (%LOCALAPPDATA%\AsciiWallpaper\Schriften, nur auf diesem PC).
/// </summary>
internal static class ClockFonts
{
    public const string Lamp = "lampe";
    const string BuiltIn = "app:", Own = "datei:", Resource = "schriften/";
    const long MaxFile = 20L << 20;

    public sealed record Info(string Id, string Name, bool Letters, bool Digits, bool Imported);

    static readonly LampFont LampFont = new();
    static readonly Dictionary<string, FileFont?> Loaded = new();     // null = ließ sich nicht laden
    static readonly object Gate = new();

    static string Dir => Path.Combine(AppSettings.Dir, "Schriften");

    /// <summary>Schrift für diesen Text. Fehlt sie oder fehlen ihr Zeichen, springt die Lämpchen-Schrift ein.</summary>
    public static ClockFont Get(string id, string text)
    {
        var f = Load(id);
        return f != null && (text.Any(char.IsLetter) ? f.HasLetters : f.HasDigits) ? f : LampFont;
    }

    public static List<Info> All()
    {
        var ids = typeof(ClockFonts).Assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith(Resource)).OrderBy(n => n).Select(n => BuiltIn + n[Resource.Length..]).ToList();
        if (Directory.Exists(Dir)) ids.AddRange(Directory.GetFiles(Dir).Where(IsFont).Select(f => Own + Path.GetFileName(f)).Order());
        var list = new List<Info> { new(Lamp, "Lämpchen", true, true, false) };
        foreach (string id in ids)
            if (Load(id) is { } f) list.Add(new Info(id, f.Name, f.HasLetters, f.HasDigits, id.StartsWith(Own)));
        return list;
    }

    static bool IsFont(string path) => Path.GetExtension(path).ToLowerInvariant() is ".ttf" or ".otf";

    static FileFont? Load(string id)
    {
        if (id == Lamp) return null;
        lock (Gate)
        {
            if (Loaded.TryGetValue(id, out var have)) return have;
            FileFont? f = null;
            try { if (Read(id) is { } data) f = new FileFont(data); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ClockFontException) { Log.Error($"Schrift {id}", ex); }
            return Loaded[id] = f;
        }
    }

    static byte[]? Read(string id)
    {
        if (id.StartsWith(BuiltIn))
        {
            using var s = typeof(ClockFonts).Assembly.GetManifestResourceStream(Resource + id[BuiltIn.Length..]);
            if (s == null) return null;
            var data = new byte[s.Length];
            s.ReadExactly(data);
            return data;
        }
        if (!id.StartsWith(Own)) return null;
        string path = Path.Combine(Dir, Path.GetFileName(id[Own.Length..]));   // nur aus dem eigenen Ordner
        return File.Exists(path) ? File.ReadAllBytes(path) : null;
    }

    /// <summary>Schriftdatei prüfen und übernehmen. Fehler kommen als <see cref="ClockFontException"/>.</summary>
    public static Info Import(string path)
    {
        try
        {
            if (!IsFont(path)) throw new ClockFontException("Das ist keine .ttf- oder .otf-Schrift.");
            if (new FileInfo(path).Length > MaxFile) throw new ClockFontException("Die Schriftdatei ist zu groß.");
            byte[] data = File.ReadAllBytes(path);
            var font = new FileFont(data);
            if (!font.HasLetters && !font.HasDigits)
                throw new ClockFontException("Dieser Schrift fehlen Buchstaben und Ziffern, die die Uhr braucht.");
            Directory.CreateDirectory(Dir);
            string name = Path.GetFileName(path), id = Own + name;
            File.WriteAllBytes(Path.Combine(Dir, name), data);
            lock (Gate) Loaded[id] = font;
            Log.Write($"Schrift importiert: {font.Name}");
            return new Info(id, font.Name, font.HasLetters, font.HasDigits, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("Schrift importieren", ex);
            throw new ClockFontException("Die Datei konnte nicht gelesen oder gespeichert werden.");
        }
    }

    public static void Remove(string id)
    {
        if (!id.StartsWith(Own)) return;
        File.Delete(Path.Combine(Dir, Path.GetFileName(id[Own.Length..])));
        lock (Gate) Loaded.Remove(id);
        Log.Write($"Schrift entfernt: {id}");
    }
}
