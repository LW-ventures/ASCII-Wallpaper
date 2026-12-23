using System.Drawing.Imaging;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace AsciiWallpaper;

/// <summary>Bild als Bildpunkte (je 4 Byte: Blau, Grün, Rot, Alpha).</summary>
internal sealed record MotifImage(int Width, int Height, byte[] Bgra);

internal sealed record MotifImages(MotifImage Base, MotifImage Parts);

/// <summary>Fehler beim Import, dessen Text direkt angezeigt werden kann.</summary>
internal sealed class MotifException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Importierte Motive. Sie liegen nur auf diesem PC: %LOCALAPPDATA%\AsciiWallpaper\Motive\5.motiv.
/// Eine .motiv-Datei ist ein ZIP mit motiv.json, grund.png, teile.png und vorschau.jpg. Zwei Arten:
///  Format 1: {"format":1,"szene":5} – die Bewegung bringt die App mit (scenes.hlsl), die Datei nur die Bilder.
///  Format 2: {"format":2,"szene":101,"name":"…","zeichen":[".:~+ox", …]} – dazu szene.hlsl mit der Bewegung
///            (Funktion Scene, siehe scenes.hlsl). So braucht ein neues Motiv keine neue App-Version.
///            Mit "uhr":{…} bekommt das Motiv eine Uhr, siehe ClockSettings.FromMotif.
///            Die Nummer (100 bis 9999) gehört fest zum Motiv: gleiche Nummer = ersetzt das alte.
/// Der Code in szene.hlsl läuft nur auf der Grafikkarte: Er rechnet Farben aus und kommt nicht an Dateien oder Netz.
/// </summary>
internal static class Motif
{
    public const string Extension = ".motiv";
    const int FirstOwn = 100, LastOwn = 9999;
    const int MaxCode = 256 << 10;
    const long MaxFile = 100L << 20, MaxEntry = 60L << 20;
    const int MaxSide = 8192;

    static int _version = 1;
    /// <summary>Zählt bei jedem Import hoch, damit schon geladene Bilder ersetzt werden.</summary>
    public static int Version => Volatile.Read(ref _version);

    static string Dir => Path.Combine(AppSettings.Dir, "Motive");
    static string FileFor(int scene) => Path.Combine(Dir, scene + Extension);

    public static bool Exists(int scene) => File.Exists(FileFor(scene));

    /// <summary>Datei prüfen und in den Ordner der App kopieren. Fehler kommen als <see cref="MotifException"/>.</summary>
    public static SceneInfo Import(string path)
    {
        try
        {
            if (new FileInfo(path).Length > MaxFile) throw new MotifException("Die Datei ist zu groß für ein Motiv.");
            byte[] data = File.ReadAllBytes(path);
            var scene = Read(data).Scene;     // liest alles einmal ganz: eine kaputte Datei fällt hier auf, nicht erst beim Zeichnen
            int id = scene.Id;
            if (scene.Code != null && Gpu.CheckCode(scene) is { } error)
                throw new MotifException("Die Bewegung in diesem Motiv ist fehlerhaft, es lässt sich nicht anzeigen.", new InvalidOperationException(error));

            Directory.CreateDirectory(Dir);
            string temp = FileFor(id) + ".neu";
            File.WriteAllBytes(temp, data);
            File.Move(temp, FileFor(id), true);
            Interlocked.Increment(ref _version);
            Scenes.Refresh();
            Log.Write($"Motiv importiert: {scene.Name}");
            return scene;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new MotifException("Die Datei konnte nicht gelesen oder gespeichert werden.", ex);
        }
    }

    public static void Remove(int scene)
    {
        File.Delete(FileFor(scene));
        Scenes.Refresh();
        Log.Write($"Motiv entfernt: {scene}");
    }

    public static MotifImages Load(int scene) => Load(FileFor(scene)).Images;

    public static (SceneInfo Scene, MotifImages Images) Load(string path) => Read(File.ReadAllBytes(path));

    /// <summary>Importierte Motive, die ihre Bewegung selbst mitbringen (ohne die Bilder zu laden).</summary>
    public static IEnumerable<SceneInfo> WithCode()
    {
        var found = new List<SceneInfo>();
        if (!Directory.Exists(Dir)) return found;
        foreach (string file in Directory.GetFiles(Dir, "*" + Extension))
        {
            if (!int.TryParse(Path.GetFileNameWithoutExtension(file), out int id) || id is < FirstOwn or > LastOwn) continue;
            try
            {
                using var zip = ZipFile.OpenRead(file);
                var scene = ReadInfo(zip);
                if (scene.Id == id) found.Add(scene);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or MotifException || IsBadFile(ex))
            {
                Log.Error($"Motiv {id} lesen", ex);
            }
        }
        return found.OrderBy(s => s.Id);
    }

    /// <summary>Vorschaubild fürs Einstellungsfenster (JPEG), null = keins da.</summary>
    public static byte[]? Preview(int scene)
    {
        try
        {
            using var zip = ZipFile.OpenRead(FileFor(scene));
            return Entry(zip, "vorschau.jpg");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or MotifException)
        {
            Log.Error("Vorschau des Motivs", ex);
            return null;
        }
    }

    static bool IsBadFile(Exception ex) => ex is InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException
        or FormatException or ArgumentException or ExternalException or OutOfMemoryException;

    static SceneInfo ReadInfo(ZipArchive zip)
    {
        using var json = JsonDocument.Parse(Entry(zip, "motiv.json"));
        var info = json.RootElement;
        int format = info.GetProperty("format").GetInt32(), id = info.GetProperty("szene").GetInt32();
        if (format == 1 && Scenes.Importable.FirstOrDefault(s => s.Id == id) is { } known) return known;
        if (format != 2) throw new MotifException("Dieses Motiv braucht eine neuere Version der App.");

        string name = info.GetProperty("name").GetString()?.Trim() ?? "";
        string[] ramps = info.GetProperty("zeichen").EnumerateArray().Select(z => z.GetString() ?? "").ToArray();
        byte[] code = Entry(zip, "szene.hlsl");
        if (id is < FirstOwn or > LastOwn || name.Length is 0 or > 60 || name.Any(char.IsControl) || code.Length > MaxCode
            || ramps.Length is 0 or > 8 || ramps.Any(r => r.Length is 0 or > 40 || r.Any(c => c is <= ' ' or > '~')))
            throw new FormatException("motiv.json: Angaben außerhalb des Erlaubten");
        return new SceneInfo(id, name, ramps, Imported: true, Code: System.Text.Encoding.UTF8.GetString(code).TrimStart('\uFEFF'),
            Clock: info.TryGetProperty("uhr", out var clock) ? ClockSettings.FromMotif(clock) : null);
    }

    static (SceneInfo Scene, MotifImages Images) Read(byte[] data)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
            var scene = ReadInfo(zip);
            Entry(zip, "vorschau.jpg");
            return (scene, new MotifImages(Decode(Entry(zip, "grund.png")), Decode(Entry(zip, "teile.png"))));
        }
        catch (Exception ex) when (IsBadFile(ex))
        {
            throw new MotifException("Das ist keine gültige Motiv-Datei oder sie ist beschädigt.", ex);
        }
    }

    static byte[] Entry(ZipArchive zip, string name)
    {
        var e = zip.GetEntry(name) ?? throw new MotifException($"In der Motiv-Datei fehlt {name}.");
        if (e.Length > MaxEntry) throw new MotifException("Die Bilder im Motiv sind zu groß.");
        var data = new byte[e.Length];
        using var s = e.Open();
        s.ReadExactly(data);
        return data;
    }

    static MotifImage Decode(byte[] png)
    {
        using var ms = new MemoryStream(png);
        using var bmp = new Bitmap(ms, useIcm: false);
        int w = bmp.Width, h = bmp.Height;
        if (w > MaxSide || h > MaxSide) throw new MotifException("Die Bilder im Motiv sind zu groß.");
        var data = new byte[w * h * 4];
        var bits = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < h; y++) Marshal.Copy(bits.Scan0 + y * bits.Stride, data, y * w * 4, w * 4);
        }
        finally { bmp.UnlockBits(bits); }
        return new MotifImage(w, h, data);
    }
}
