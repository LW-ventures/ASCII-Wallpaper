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
    /// <summary>Bildschirm (MonitorInfo.Key), leer = automatisch.</summary>
    public string Screen { get; set; } = "";
    public bool Black { get; set; }
    public int Opacity { get; set; } = 90;
    public bool English { get; set; }

    public const int MinSize = 5, MaxSize = 60, MaxSpacing = 20;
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
        X = double.IsFinite(X) ? Math.Clamp(X, 0, 100) : 50,
        Y = double.IsFinite(Y) ? Math.Clamp(Y, 0, 100) : 12,
        Opacity = Math.Clamp(Opacity, 20, 100),
    };

    /// <summary>
    /// Vorgabe aus motiv.json, alles darin ist freiwillig:
    /// "uhr": {"an":true,"x":90,"y":10,"tag":7,"zeit":14,"schwarz":false,"deckkraft":90,"sprache":"en"}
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
            DaySize = (int)Num("tag", d.DaySize),
            TimeSize = (int)Num("zeit", d.TimeSize),
            Black = Flag("schwarz", d.Black),
            Opacity = (int)Num("deckkraft", d.Opacity),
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

    /// <param name="cw">Größe einer Zelle in Pixeln.</param>
    /// <param name="cols">So viele Zellen hat der Bildschirm nebeneinander; breitere Zeilen werden kleiner gesetzt.</param>
    /// <returns>null, wenn nichts anzuzeigen ist.</returns>
    public static CellMask? Build(ClockSettings c, string day, string time, int cw, int ch, int cols)
    {
        double aspect = cw / (double)ch;
        CellMask? a = day == "" ? null : Line(c.DayFont, day, c.DaySize, c.DaySpacing, aspect, cols);
        CellMask? b = time == "" ? null : Line(c.TimeFont, time, c.TimeSize, c.TimeSpacing, aspect, cols);
        if (a == null || b == null) return a ?? b;
        int gap = Math.Max(2, (a.H + b.H) / 6);
        var all = new CellMask(Math.Max(a.W, b.W), a.H + gap + b.H);
        all.Paste(a, (all.W - a.W) / 2, 0);
        all.Paste(b, (all.W - b.W) / 2, a.H + gap);
        return all;
    }

    static CellMask Line(string fontId, string text, int size, int spacing, double aspect, int cols)
    {
        var font = ClockFonts.Get(fontId, text);
        int room = Math.Max(10, cols - 2);
        while (true)
        {
            var m = font.Render(text, size, aspect, spacing);
            if (m.W <= room || (size <= ClockSettings.MinSize && spacing == 0)) return m;
            if (spacing > 0) spacing--; else size--;
        }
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

    /// <summary>Lage im Zeichenraster der Gesamtfläche: erste Zelle x, y, Breite, Höhe. Die Uhr bleibt immer ganz auf dem Bildschirm.</summary>
    public static Vector4 Place(ClockSettings c, CellMask m, Vector2 offset, int width, int height, int cw, int ch)
    {
        static float Fit(double center, int size, double from, double to)
        {
            int min = (int)Math.Ceiling(from), max = (int)Math.Floor(to) - size;
            return Math.Max(min, Math.Min(max, (int)Math.Round(center - size / 2.0)));
        }
        return new Vector4(
            Fit((offset.X + c.X / 100 * width) / cw, m.W, offset.X / (double)cw, (offset.X + width) / (double)cw),
            Fit((offset.Y + c.Y / 100 * height) / ch, m.H, offset.Y / (double)ch, (offset.Y + height) / (double)ch),
            m.W, m.H);
    }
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
