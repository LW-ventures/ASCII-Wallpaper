using System.Text.Json;
using Microsoft.Win32;

namespace AsciiWallpaper;

internal enum MonitorMode { Span = 0, PerMonitor = 1, PrimaryOnly = 2 }

/// <summary>Ein Motiv mit seinen Zeichensätzen (je von dünn nach dicht).</summary>
/// <param name="Imported">Die Bilder stecken nicht in der App, sondern in einer importierten .motiv-Datei.</param>
/// <param name="Code">Auch die Bewegung (HLSL mit einer Funktion Scene) kommt aus der .motiv-Datei; null = steht in scenes.hlsl.</param>
/// <param name="Clock">Vorgabe für die Uhr; null = dieses Motiv hat (noch) keine.</param>
internal sealed record SceneInfo(int Id, string Name, string[] Ramps, bool Video = false, bool Imported = false, string? Code = null, ClockSettings? Clock = null)
{
    /// <summary>Alle Zeichen hintereinander; Stelle 0 ist immer das Leerzeichen.</summary>
    public string Atlas => " " + string.Concat(Ramps) + ClockRamp;

    /// <summary>Zeichen, aus denen die Uhr besteht (dünn nach dicht).</summary>
    const string ClockRamp = ".:~+*ox%#08@";

    /// <summary>#defines, damit der Shader weiß, wo welcher Zeichensatz im Atlas liegt.</summary>
    public string Defines
    {
        get
        {
            var sb = new System.Text.StringBuilder();
            int start = 1;
            for (int i = 0; i < Ramps.Length; i++)
            {
                sb.Append($"#define RAMP{i} float2({start}.0, {Ramps[i].Length}.0)\n");
                start += Ramps[i].Length;
            }
            sb.Append($"#define UHR_RAMP float2({start}.0, {ClockRamp.Length}.0)\n");
            return sb.ToString();
        }
    }
}

internal static class Scenes
{
    // Startplatz der Uhr je Motiv; sie ist erst einmal aus, damit nach einem Update niemand ungefragt eine Uhr im Bild hat
    static ClockSettings ClockAt(double x, double y) => new() { On = false, X = x, Y = y };

    /// <summary>Motive, die fertig in der App stecken. Der Koi-Teich hat keine Uhr, weil sie dort mit der Kamera mitwandern würde.</summary>
    public static readonly SceneInfo[] BuiltIn =
    {
        //                       Wasser, Schaum,        Sand, Funkeln     – aus dem Strandvideo
        new(0, "Brandung",   new[] { "-=~+",  ".:~+*ox%#08@",  ".:,'", "*+o'" }, Video: true, Clock: ClockAt(88, 12)),
        //                       Wasser,        Fische/Blätter, Funkeln – komplett berechnet, ohne Video
        new(3, "Koi-Teich",  new[] { "-=+*", ".oO0@", "+*#%", "*", "-=|#O" }),
        // Miami Vice: Himmel/Wasser, Skyline, Silhouetten und Lichtreflexe
        new(4, "Miami Vice", new[] { "-=~+", ".:~+*ox%#08@", ".:,'", "*+o'" }, Video: true, Clock: ClockAt(90, 10)),
        // Top Gun: F-14 auf dem Flugzeugträger bei Sonnenuntergang (WanGP-Video)
        new(6, "Top Gun", new[] { ".:~+ox", ".:~+*ox%#08@", ".+*o" }, Video: true, Clock: ClockAt(84, 12)),
        // Quallen: Schirm (fern, nah), Fäden, Mundarme, Meeresschnee und Plankton – komplett berechnet
        new(7, "Quallen", new[] { ".:-=+*#%@", ".:|(){}", "%8", ".'+*" }, Clock: ClockAt(88, 12)),
        // Winternacht: Mond, Schneehügel mit ein paar Tannen, Schneefall – komplett berechnet
        new(8, "Winternacht", new[] { ".:-=+*#%@", ".:=+#%/\\", ".'+*", ".+" }, Clock: ClockAt(88, 12)),
    };

    /// <summary>Motive, für die die App nur die Bewegung mitbringt; die Bilder kommen per Import dazu.</summary>
    public static readonly SceneInfo[] Importable =
    {
        // Afterburner: Himmel (ohne *, das sitzt in Consolas zu hoch und macht ihn körnig), Straße/Auto/Jet, Sterne
        new(5, "Afterburner", new[] { ".:~+ox", ".:~+*ox%#08@", ".+*o" }, Imported: true, Clock: ClockAt(88, 12)),
    };

    /// <summary>Alle Motive, die auf diesem PC laufen können.</summary>
    public static SceneInfo[] All { get; private set; } = Available();

    static SceneInfo[] Available() => BuiltIn.Concat(Importable.Where(s => Motif.Exists(s.Id))).Concat(Motif.WithCode()).ToArray();

    /// <summary>Nach einem Import oder dem Entfernen eines Motivs.</summary>
    public static void Refresh() => All = Available();

    public static SceneInfo Get(int id) => All.FirstOrDefault(s => s.Id == id) ?? All[0];
}

/// <summary>Handkorrektur für einen Bildschirm.</summary>
internal sealed class MonitorTune
{
    public double Inches { get; set; }   // Diagonale in Zoll, 0 = vom Bildschirm gemeldet
    public int ShiftMm { get; set; }     // nebeneinander: steht so viele Millimeter tiefer als angenommen
    public int SideMm { get; set; }      // übereinander: steht so viele Millimeter weiter rechts
}

internal sealed class AppSettings
{
    public int Scene { get; set; } = 0;
    /// <summary>Bei jedem Start zufällig eines der Motive wählen.</summary>
    public bool RandomScene { get; set; } = false;
    /// <summary>Motive (Ids), die beim Zufall nicht drankommen sollen. Leer = alle. So sind neue Motive automatisch dabei.</summary>
    public int[] RandomExclude { get; set; } = Array.Empty<int>();

    /// <summary>Motive, aus denen der Zufall wählt (nie leer).</summary>
    public SceneInfo[] RandomPool()
    {
        var pool = Scenes.All.Where(x => !RandomExclude.Contains(x.Id)).ToArray();
        return pool.Length > 0 ? pool : Scenes.All;
    }
    /// <summary>Tempo des Kamera-Schwenks im Koi-Teich (0 = aus).</summary>
    public int PanPercent { get; set; } = 50;
    /// <summary>Holzsteg im Koi-Teich als Ablage für die Desktop-Symbole.</summary>
    public bool Dock { get; set; } = true;
    public int DockX { get; set; } = 28;       // Mitte, % der Gesamtbreite
    public int DockY { get; set; } = 50;       // Mitte, % der Gesamthöhe
    public int DockW { get; set; } = 22;       // % der Gesamtbreite
    public int DockH { get; set; } = 55;       // % der Gesamthöhe
    public MonitorMode Monitors { get; set; } = MonitorMode.Span;
    public int CellHeight { get; set; } = 13;
    /// <summary>Breite der Lücke zwischen nebeneinanderstehenden Bildschirmen (Rahmen), in Pixeln.</summary>
    public int BezelGap { get; set; } = 0;
    /// <summary>Unterschiedlich große/scharfe Bildschirme ausgleichen: Zeichen und Bild in echter Größe.</summary>
    public bool RealSize { get; set; } = true;
    /// <summary>Handkorrekturen je Bildschirm (Schlüssel: MonitorInfo.Key).</summary>
    public Dictionary<string, MonitorTune> MonitorTunes { get; set; } = new();
    public int SpeedPercent { get; set; } = 100;
    public int BrightnessPercent { get; set; } = 100;
    public int GlowPercent { get; set; } = 100;
    public int Fps { get; set; } = 30;
    public bool PauseOnFullscreen { get; set; } = true;
    public bool PauseOnMaximized { get; set; } = false;
    public bool AutoUpdate { get; set; } = true;     // neue Versionen von GitHub selbst laden und neu starten
    /// <summary>Aussehen des Einstellungsfensters: "terminal" (Standard) oder "windows" (wie Windows 11).</summary>
    public string Look { get; set; } = "terminal";

    /// <summary>Uhr je Motiv (Schlüssel: Nummer des Motivs), nur wenn etwas an der Vorgabe geändert wurde.</summary>
    public Dictionary<int, ClockSettings> Clocks { get; set; } = new();

    /// <summary>Uhr eines Motivs mit allen Änderungen; null = das Motiv hat keine.</summary>
    public ClockSettings? ClockFor(SceneInfo scene) =>
        scene.Clock == null ? null : Clocks.TryGetValue(scene.Id, out var own) ? own : scene.Clock;

    /// <summary>Zeichengröße, die wirklich gilt: Mit Uhr ist bei <see cref="ClockSettings.MaxCell"/> Schluss.</summary>
    public int EffectiveCell(SceneInfo scene) =>
        ClockFor(scene) is { On: true } ? Math.Min(CellHeight, ClockSettings.MaxCell) : CellHeight;

    /// <summary>Alles auf die Werte zurück, mit denen die App ausgeliefert wird.</summary>
    public void ResetToDefaults()
    {
        var d = new AppSettings();
        Scene = d.Scene; RandomScene = d.RandomScene; RandomExclude = d.RandomExclude; PanPercent = d.PanPercent; Dock = d.Dock; DockX = d.DockX; DockY = d.DockY; DockW = d.DockW; DockH = d.DockH; Monitors = d.Monitors; BezelGap = d.BezelGap; RealSize = d.RealSize; MonitorTunes = d.MonitorTunes; CellHeight = d.CellHeight; SpeedPercent = d.SpeedPercent;
        BrightnessPercent = d.BrightnessPercent; GlowPercent = d.GlowPercent; Fps = d.Fps;
        PauseOnFullscreen = d.PauseOnFullscreen; PauseOnMaximized = d.PauseOnMaximized; AutoUpdate = d.AutoUpdate; Clocks = d.Clocks;
    }

    public static int CellWidthFor(int cellHeight) => Math.Max(4, (int)Math.Round(cellHeight * 0.78));

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string Dir { get; } = ResolveDir();
    static string FilePath => Path.Combine(Dir, "settings.json");

    // Einstellungen, Log und Browser-Daten liegen unter %LOCALAPPDATA%\AsciiWallpaper, damit neben der .exe
    // nur die .exe selbst liegt. Eine settings.json von früher (neben der .exe) wird einmal übernommen.
    static string ResolveDir()
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AsciiWallpaper");
        Directory.CreateDirectory(dir);
        try
        {
            string old = Path.Combine(AppContext.BaseDirectory, "settings.json");
            string now = Path.Combine(dir, "settings.json");
            if (File.Exists(old) && !File.Exists(now)) File.Copy(old, now);
            if (File.Exists(old) && File.Exists(now)) File.Delete(old);
        }
        catch { }
        return dir;
    }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new AppSettings();
                s.MonitorTunes ??= new();
                s.RandomExclude ??= Array.Empty<int>();
                s.Clocks = (s.Clocks ?? new()).Where(c => c.Value != null).ToDictionary(c => c.Key, c => c.Value.Checked());
                if (!Scenes.All.Any(x => x.Id == s.Scene)) s.Scene = 0;
                if (s.RandomScene) { var pool = s.RandomPool(); s.Scene = pool[Random.Shared.Next(pool.Length)].Id; }   // jedes Mal ein anderes Motiv aus der Auswahl
                return s;
            }
        }
        catch (Exception ex) { Log.Error("Einstellungen laden", ex); }
        return new AppSettings();
    }

    public void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json)); }
        catch (Exception ex) { Log.Error("Einstellungen speichern", ex); }
    }
}

internal static class Autostart
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "AsciiWallpaper";

    static string Command => $"\"{Environment.ProcessPath}\"";

    public static bool IsEnabled
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(Key);
            return k?.GetValue(Name) is string v && string.Equals(v, Command, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Wurde die App verschoben (z. B. in den Release-Ordner), zeigt der Autostart-Eintrag dorthin.</summary>
    public static void Repair()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(Key, true);
            if (k?.GetValue(Name) is string v && !string.Equals(v, Command, StringComparison.OrdinalIgnoreCase))
            {
                k.SetValue(Name, Command);
                Log.Write($"Autostart umgestellt: {v} -> {Command}");
            }
        }
        catch (Exception ex) { Log.Error("Autostart reparieren", ex); }
    }

    public static void Set(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(Key);
        if (on) k.SetValue(Name, Command);
        else k.DeleteValue(Name, false);
    }
}

internal static class Log
{
    static readonly object Gate = new();

    public static void Error(string what, Exception ex) => Write($"FEHLER {what}: {ex}");

    public static void Write(string line)
    {
        try
        {
            lock (Gate)
            {
                string path = Path.Combine(AppSettings.Dir, "AsciiWallpaper.log");
                if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024) File.Delete(path);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {line}{Environment.NewLine}");
            }
        }
        catch { }
    }
}
