using System.Reflection;
using System.Runtime.InteropServices;
using Vortice.MediaFoundation;

namespace AsciiWallpaper;

/// <summary>Das mitgelieferte Strandvideo: liegt in der .exe und wird beim ersten Mal ausgepackt.</summary>
internal static class VideoAsset
{
    static readonly object Gate = new();
    static bool _started;

    // Rückwärtskompatibilität: Program.cs verwendet weiterhin Path für Brandung/Standardvideo.
    public static string Path => PathForScene(0);

    // Die vorhandene Video-Infrastruktur bedient sowohl Brandung als auch das statische Miami-Bild.
    public static string PathForScene(int sceneId)
    {
        string resource = sceneId switch
        {
            4 => "miami-vice.mp4",
            6 => "top-gun.mp4",
            _ => "brandung.mp4"
        };
        lock (Gate)
        {
            string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AsciiWallpaper");
            Directory.CreateDirectory(dir);
            string path = System.IO.Path.Combine(dir, resource);
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource)
                ?? throw new FileNotFoundException($"Video fehlt in der Anwendung: {resource}");
            if (!File.Exists(path) || new FileInfo(path).Length != s.Length)
            {
                string tmp = path + ".tmp";
                using (var f = File.Create(tmp)) s.CopyTo(f);
                File.Move(tmp, path, true);
            }
            return path;
        }
    }

    public static void Startup()
    {
        lock (Gate)
        {
            if (_started) return;
            MediaFactory.MFStartup().CheckError();
            _started = true;
        }
    }
}

/// <summary>Liest ein Video Bild für Bild als BGRA (oben nach unten).</summary>
internal sealed class VideoReader : IDisposable
{
    readonly IMFSourceReader _r;
    IMFSample? _sample;
    public readonly int Width, Height;
    public readonly double Duration;
    public double Time { get; private set; }

    /// <summary>NV12: Helligkeit in voller Größe, darunter Farbe (U,V abwechselnd) in halber Größe.</summary>
    public int FrameBytes => Width * Height * 3 / 2;

    public VideoReader(string path)
    {
        VideoAsset.Startup();
        _r = MediaFactory.MFCreateSourceReaderFromURL(path, null);
        _r.SetStreamSelection(SourceReaderIndex.AllStreams, false);
        _r.SetStreamSelection(SourceReaderIndex.FirstVideoStream, true);
        using (var mt = MediaFactory.MFCreateMediaType())
        {
            mt.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
            mt.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.NV12);   // Rohformat des Dekoders: Farbe rechnet die Grafikkarte
            _r.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, mt);
        }
        using (var cur = _r.GetCurrentMediaType(SourceReaderIndex.FirstVideoStream))
        {
            ulong fs = cur.GetUInt64(MediaTypeAttributeKeys.FrameSize);
            Width = (int)(fs >> 32);
            Height = (int)(fs & 0xFFFFFFFF);
        }
        Duration = Mp4Duration(path);
    }

    /// <summary>Länge aus dem "mvhd"-Kasten der MP4-Datei.</summary>
    static double Mp4Duration(string path)
    {
        using var f = File.OpenRead(path);
        var head = new byte[Math.Min(f.Length, 4 << 20)];
        f.ReadExactly(head);
        if (Find(head, out int at)) return Parse(head, at);
        // "moov" kann am Ende liegen
        f.Seek(Math.Max(0, f.Length - head.Length), SeekOrigin.Begin);
        f.ReadExactly(head);
        if (Find(head, out at)) return Parse(head, at);
        throw new InvalidDataException("Videolänge nicht gefunden");

        static bool Find(byte[] b, out int at)
        {
            for (at = 0; at + 4 < b.Length; at++)
                if (b[at] == 'm' && b[at + 1] == 'v' && b[at + 2] == 'h' && b[at + 3] == 'd') return true;
            return false;
        }
        static uint U32(byte[] b, int i) => (uint)(b[i] << 24 | b[i + 1] << 16 | b[i + 2] << 8 | b[i + 3]);
        static double Parse(byte[] b, int at)
        {
            int p = at + 4;
            if (b[p] == 1)
                return (double)((ulong)U32(b, p + 24) << 32 | U32(b, p + 28)) / U32(b, p + 20);
            return (double)U32(b, p + 16) / U32(b, p + 12);
        }
    }

    /// <summary>Springt in die Nähe der Zeit und liest dann bis genau dorthin.</summary>
    public bool SeekExact(double seconds)
    {
        _r.SetCurrentPosition((long)(seconds * 1e7));
        while (Next())
            if (Time >= seconds - 0.008) return true;
        return false;
    }

    /// <summary>Dekodiert das nächste Bild. false am Ende des Videos.</summary>
    public bool Next()
    {
        while (true)
        {
            var sample = _r.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None,
                out _, out SourceReaderFlag flags, out long ts);
            if ((flags & SourceReaderFlag.Error) != 0) { sample?.Dispose(); throw new InvalidOperationException("Video: Lesefehler"); }
            if ((flags & SourceReaderFlag.EndOfStream) != 0) { sample?.Dispose(); return false; }
            if (sample == null) continue;
            _sample?.Dispose();
            _sample = sample;
            Time = ts / 1e7;
            return true;
        }
    }

    /// <summary>Kopiert das zuletzt dekodierte Bild (NV12, ohne Zeilenpolster).</summary>
    public void CopyTo(byte[] dst)
    {
        if (_sample == null) return;
        using var buf = _sample.ConvertToContiguousBuffer();
        int rows = Height + Height / 2;
        using var b2 = buf.QueryInterfaceOrNull<IMF2DBuffer>();
        if (b2 != null)
        {
            b2.Lock2D(out IntPtr scan0, out int pitch);
            try
            {
                for (int y = 0; y < rows; y++)
                    Marshal.Copy(scan0 + (nint)y * pitch, dst, y * Width, Width);
            }
            finally { b2.Unlock2D(); }
            return;
        }
        buf.Lock(out IntPtr p, out _, out int len);
        try
        {
            for (int y = 0; y < rows && (y + 1) * Width <= len; y++)
                Marshal.Copy(p + (nint)y * Width, dst, y * Width, Width);
        }
        finally { buf.Unlock(); }
    }
    public void Dispose()
    {
        _sample?.Dispose();
        _r.Dispose();
    }
}

/// <summary>
/// Das ganze Video einmal dekodiert, verkleinert (der Shader fasst ohnehin mehrere Videopixel
/// je Zeichen zusammen) und auf 30 Bilder/s gebracht. Das Ende ist weich in den Anfang
/// übergeblendet, die Schleife springt also nicht. Abspielen kostet danach fast nichts.
/// </summary>
internal sealed class VideoClip
{
    public const double Fps = 30.0;
    public int Width, Height;               // Größe des Helligkeitsbilds
    public byte[][] Frames = Array.Empty<byte[]>();   // je Bild: Helligkeit (W·H), dann Farbe U,V abwechselnd (W/2·H/2·2)
    public byte[] Mean = Array.Empty<byte>();          // Mittel über alle Bilder (nur das Feststehende)

    public int FrameBytes => Width * Height * 3 / 2;
    public double Length => Frames.Length / Fps;

    public byte[] FrameAt(double seconds)
    {
        int n = Frames.Length;
        int i = (int)Math.Floor(seconds * Fps) % n;
        return Frames[i < 0 ? i + n : i];
    }

    public static VideoClip Load(string path, int factor = 4, double fade = 1.0)
    {
        using var r = new VideoReader(path);
        int sw = r.Width, sh = r.Height;
        // NV12 benötigt gerade Bildabmessungen. Bei 1672x940 und Faktor 4
        // ergab die alte Rechnung 418x235 (ungerade Höhe), wodurch die
        // Y- und UV-Ebenen nicht mehr sauber zueinander passten.
        int w = (sw / factor) & ~1;
        int h = (sh / factor) & ~1;
        var raw = new byte[r.FrameBytes];
        var all = new List<byte[]>();
        double next = 0;
        while (r.Next())
        {
            if (r.Time < next - 0.004) continue;
            next += 1.0 / Fps;
            r.CopyTo(raw);
            all.Add(Shrink(raw, sw, sh, factor));
        }
        if (all.Count < 2) throw new InvalidDataException("Video enthält keine Bilder");

        // Überblendung: die ersten F Bilder mischen das Ende mit dem Anfang
        int F = Math.Clamp((int)(fade * Fps), 1, all.Count / 3);
        int L = all.Count - F;
        var frames = new byte[L][];
        for (int i = 0; i < L; i++)
        {
            if (i >= F) { frames[i] = all[i]; continue; }
            var tail = all[L + i];
            var head = all[i];
            var o = new byte[head.Length];
            int wgt = (int)(256.0 * (i + 0.5) / F);
            for (int k = 0; k < o.Length; k++) o[k] = (byte)((tail[k] * (256 - wgt) + head[k] * wgt) >> 8);
            frames[i] = o;
        }
        // Mittelbild
        var sum = new int[frames[0].Length];
        foreach (var fr in frames) for (int k = 0; k < sum.Length; k++) sum[k] += fr[k];
        var mean = new byte[sum.Length];
        for (int k = 0; k < sum.Length; k++) mean[k] = (byte)((sum[k] + frames.Length / 2) / frames.Length);
        return new VideoClip { Width = w, Height = h, Frames = frames, Mean = mean };
    }

    /// <summary>NV12 um <paramref name="f"/> verkleinern (Mittelwert über f×f Pixel).</summary>
    static byte[] Shrink(byte[] src, int sw, int sh, int f)
    {
        // NV12 verlangt gerade Breite und Höhe. Dieselben geraden Maße müssen
        // sowohl beim Allocieren als auch beim Schreiben der Y-/UV-Ebenen gelten.
        int w = (sw / f) & ~1;
        int h = (sh / f) & ~1;
        var dst = new byte[w * h * 3 / 2];
        int area = f * f;
        Parallel.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
            {
                int sum = 0;
                for (int dy = 0; dy < f; dy++)
                {
                    int row = (y * f + dy) * sw + x * f;
                    for (int dx = 0; dx < f; dx++) sum += src[row + dx];
                }
                dst[y * w + x] = (byte)(sum / area);
            }
        });
        // Farbebene: Quelle sw/2 × sh/2 Paare (U,V), Ziel w/2 × h/2 Paare
        int uvSrc = sw * sh, uvDst = w * h;
        int cw = w / 2, chh = h / 2;
        Parallel.For(0, chh, y =>
        {
            for (int x = 0; x < cw; x++)
            {
                int su = 0, sv = 0;
                for (int dy = 0; dy < f; dy++)
                {
                    int row = uvSrc + (y * f + dy) * sw + x * f * 2;
                    for (int dx = 0; dx < f; dx++) { su += src[row + dx * 2]; sv += src[row + dx * 2 + 1]; }
                }
                dst[uvDst + y * w + x * 2] = (byte)(su / area);
                dst[uvDst + y * w + x * 2 + 1] = (byte)(sv / area);
            }
        });
        return dst;
    }
}