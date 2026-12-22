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
/// Importierte Motive. Die App bringt nur die Bewegung mit (scenes.hlsl), die Bilder kommen aus einer
/// .motiv-Datei und liegen danach nur auf diesem PC: %LOCALAPPDATA%\AsciiWallpaper\Motive\5.motiv.
/// Eine .motiv-Datei ist ein ZIP mit motiv.json ({"format":1,"szene":5}), grund.png, teile.png und vorschau.jpg.
/// </summary>
internal static class Motif
{
    public const string Extension = ".motiv";
    const int Format = 1;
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
            int id = Read(data).Scene;     // liest alles einmal ganz: eine kaputte Datei fällt hier auf, nicht erst beim Zeichnen
            var scene = Scenes.Importable.First(s => s.Id == id);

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

    public static MotifImages Load(int scene) => Load(FileFor(scene));

    public static MotifImages Load(string path) => Read(File.ReadAllBytes(path)).Images;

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

    static (int Scene, MotifImages Images) Read(byte[] data)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
            using var info = JsonDocument.Parse(Entry(zip, "motiv.json"));
            int format = info.RootElement.GetProperty("format").GetInt32(), scene = info.RootElement.GetProperty("szene").GetInt32();
            if (format != Format || Scenes.Importable.All(s => s.Id != scene))
                throw new MotifException("Dieses Motiv braucht eine neuere Version der App.");
            Entry(zip, "vorschau.jpg");
            return (scene, new MotifImages(Decode(Entry(zip, "grund.png")), Decode(Entry(zip, "teile.png"))));
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException
                                      or FormatException or ArgumentException or ExternalException or OutOfMemoryException)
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
