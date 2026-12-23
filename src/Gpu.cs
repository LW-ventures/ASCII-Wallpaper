using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using SharpGen.Runtime;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace AsciiWallpaper;

[StructLayout(LayoutKind.Sequential)]
internal struct FrameParams
{
    public Vector2 WinSize, WinOffset, CanvasSize, CellSize, FirstCell, GridSize;
    public float Time, Brightness, Glow, Seed;
    public Vector2 VideoSize;
    public float VideoShore, VideoMag;
    public float VideoFrame, VideoFrames;
    public Vector2 VideoVel;
    public float Bloom;
    public Vector3 Pad;
    public Vector4 Dock;   // Steg: links, oben, rechts, unten (Pixel der Gesamtfläche); 0 = kein Steg
    public Vector4 Picture; // Motiv aus Bildern: Lage des Grundbilds (Pixel der Gesamtfläche)
    public Vector4 ClockBox, ClockLook;   // Uhr: Lage im Zeichenraster (Breite 0 = keine); Deckkraft und schwarz für Uhrzeit, dann Wochentag
}

/// <summary>Ein Fenster (oder ein Offscreen-Bild), in das gezeichnet wird.</summary>
internal sealed record TargetSpec(IntPtr Hwnd, string Device, Rectangle Screen, Vector2 Offset, Vector2 Canvas, float Seed, float Scale = 1f);

internal sealed class Target : IDisposable
{
    public required TargetSpec Spec;
    public int Width, Height;
    public IDXGISwapChain1? Swap;
    public ID3D11Texture2D? Color;
    public ID3D11RenderTargetView? Rtv;

    public ID3D11Texture2D? GridTex;
    public ID3D11RenderTargetView? GridRtv;
    public ID3D11ShaderResourceView? GridSrv;
    public int GridW, GridH, GridCellW, GridCellH;
    public Vector2 FirstCell;

    public void DisposeGrid()
    {
        GridSrv?.Dispose(); GridSrv = null;
        GridRtv?.Dispose(); GridRtv = null;
        GridTex?.Dispose(); GridTex = null;
        GridW = GridH = 0;
    }

    public void Dispose()
    {
        DisposeGrid();
        Rtv?.Dispose(); Rtv = null;
        Color?.Dispose(); Color = null;
        Swap?.Dispose(); Swap = null;
    }
}

/// <summary>Direct3D-11-Gerät, Shader und Schrift-Atlas.</summary>
internal sealed class Gpu : IDisposable
{
    public readonly ID3D11Device Device;
    public readonly ID3D11DeviceContext Ctx;
    readonly IDXGIFactory2 _factory;
    readonly ID3D11Buffer _cb;
    readonly ID3D11VertexShader _vs;
    // je Motiv und Durchgang; mit Quelltext, weil ein neu importiertes Motiv unter derselben Nummer anders aussehen kann
    readonly Dictionary<(int Scene, string Entry), (string Key, ID3D11PixelShader Shader)> _shaders = new();
    readonly ID3D11SamplerState _linear;

    // je Zeichengröße einer: Bildschirme mit anderer Pixeldichte brauchen gleichzeitig einen eigenen
    readonly Dictionary<(string Ramp, int W, int H), (ID3D11Texture2D Tex, ID3D11ShaderResourceView Srv)> _atlases = new();

    ID3D11Texture2D? _video, _videoUV;
    ID3D11ShaderResourceView? _videoSrv, _videoUVSrv;
    int _videoW, _videoH, _videoN;
    double _videoFps = 30;

    ID3D11Texture2D? _base, _parts;                  // Bilder eines importierten Motivs
    ID3D11ShaderResourceView? _baseSrv, _partsSrv;

    ID3D11Texture2D? _clock;                         // Uhr: ein Bildpunkt je Zeichenzelle
    ID3D11ShaderResourceView? _clockSrv;
    ClockLayout? _clockLayout;                       // was gerade als Uhr auf der Grafikkarte liegt

    /// <summary>Zum Ausprobieren: Shader aus einer Datei statt aus der Anwendung.</summary>
    public static string? SourceOverride;
    static string Source => SourceOverride ?? EmbeddedSource;
    static readonly string EmbeddedSource = LoadSource();

    public Gpu()
    {
        _factory = DXGI.CreateDXGIFactory1<IDXGIFactory2>();
        FeatureLevel[] levels = { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0 };
        var flags = DeviceCreationFlags.BgraSupport;
        if (D3D11.D3D11CreateDevice(null, DriverType.Hardware, flags, levels, out ID3D11Device? dev, out ID3D11DeviceContext? ctx).Failure)
            D3D11.D3D11CreateDevice(null, DriverType.Warp, flags, levels, out dev, out ctx).CheckError();
        Device = dev!;
        Ctx = ctx!;

        _cb = Device.CreateBuffer(new BufferDescription((uint)Marshal.SizeOf<FrameParams>(), BindFlags.ConstantBuffer, ResourceUsage.Default));
        _vs = Device.CreateVertexShader(Compile("VS", "vs_4_0", null));
        _linear = Device.CreateSamplerState(SamplerDescription.LinearClamp);
    }

    static string LoadSource()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("scenes.hlsl")!;
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    const string CodeMark = "//@MOTIV@";

    static byte[] Compile(string entry, string profile, SceneInfo? scene)
    {
        string src = (scene == null ? "#define SCENE 99\n" : $"#define SCENE {scene.Id}\n#define HAS_SCENE 1\n{scene.Defines}")
            + (scene?.Code == null ? Source : Source.Replace(CodeMark, scene.Code));
        Result hr = Compiler.Compile(src, entry, "scenes.hlsl", profile, out Blob? blob, out Blob? err);
        if (hr.Failure || blob == null)
            throw new InvalidOperationException($"Shader {entry} (Szene {scene?.Name}): {err?.AsString() ?? hr.ToString()}");
        byte[] bytes = blob.AsBytes();
        blob.Dispose();
        err?.Dispose();
        return bytes;
    }

    ID3D11PixelShader Shader(SceneInfo scene, string entry)
    {
        string key = scene.Atlas + scene.Code;
        if (_shaders.TryGetValue((scene.Id, entry), out var have))
        {
            if (have.Key == key) return have.Shader;
            _shaders.Remove((scene.Id, entry));
            have.Shader.Dispose();
        }
        var shader = Device.CreatePixelShader(Compile(entry, "ps_4_0", scene));
        _shaders[(scene.Id, entry)] = (key, shader);
        return shader;
    }

    /// <summary>Shader eines Motivs jetzt schon übersetzen; <see cref="InvalidOperationException"/>, wenn das nicht geht.</summary>
    public void Prepare(SceneInfo scene)
    {
        Shader(scene, "PSScene");
        Shader(scene, "PSGlyph");
    }

    /// <summary>Lässt sich die Bewegung eines Motivs übersetzen? Braucht keine Grafikkarte. null = ja, sonst der Fehler.</summary>
    public static string? CheckCode(SceneInfo scene)
    {
        try { Compile("PSScene", "ps_4_0", scene); Compile("PSGlyph", "ps_4_0", scene); return null; }
        catch (InvalidOperationException ex) { return ex.Message; }
    }

    // ------------------------------------------------------------ Atlas

    void DisposeAtlases()
    {
        foreach (var (tex, srv) in _atlases.Values) { srv.Dispose(); tex.Dispose(); }
        _atlases.Clear();
    }

    ID3D11ShaderResourceView EnsureAtlas(string ramp, int cw, int ch)
    {
        if (_atlases.TryGetValue((ramp, cw, ch), out var have)) return have.Srv;
        if (_atlases.Count >= 8) DisposeAtlases();   // alte Größen/Motive wegräumen

        byte[] data = BuildAtlas(ramp, cw, ch, out int width);
        var desc = new Texture2DDescription(Format.R8_UNorm, (uint)width, (uint)ch, 1, 1, BindFlags.ShaderResource, ResourceUsage.Immutable);
        ID3D11Texture2D tex;
        var handle = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            tex = Device.CreateTexture2D(desc, new[] { new SubresourceData(handle.AddrOfPinnedObject(), (uint)width) });
        }
        finally { handle.Free(); }
        var srv = Device.CreateShaderResourceView(tex);
        _atlases[(ramp, cw, ch)] = (tex, srv);
        return srv;
    }

    /// <summary>Zeichnet die Zeichen der Reihe nach in ein Graustufenbild (eine Zelle je Zeichen).</summary>
    public static byte[] BuildAtlas(string ramp, int cw, int ch, out int width)
    {
        width = cw * ramp.Length;
        using var bmp = new Bitmap(width, ch, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(System.Drawing.Color.Black);
            g.TextRenderingHint = ch >= 12 ? TextRenderingHint.AntiAliasGridFit : TextRenderingHint.AntiAlias;
            g.SmoothingMode = SmoothingMode.HighQuality;
            using var font = new Font("Consolas", ch * 0.95f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var fmt = new StringFormat(StringFormat.GenericTypographic)
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
            };
            fmt.FormatFlags |= StringFormatFlags.NoClip;
            for (int i = 0; i < ramp.Length; i++)
                g.DrawString(ramp[i].ToString(), font, Brushes.White, new RectangleF(i * cw, -ch * 0.04f, cw, ch), fmt);
        }

        var bits = bmp.LockBits(new Rectangle(0, 0, width, ch), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var row = new byte[bits.Stride];
        var data = new byte[width * ch];
        for (int y = 0; y < ch; y++)
        {
            Marshal.Copy(bits.Scan0 + y * bits.Stride, row, 0, row.Length);
            for (int x = 0; x < width; x++)
                data[y * width + x] = row[x * 4 + 2];
        }
        bmp.UnlockBits(bits);
        return data;
    }

    // ------------------------------------------------------------ Video

    /// <summary>
    /// Das ganze Video als Bilderstapel in die Grafikkarte laden (Helligkeit und Farbe je mit
    /// verkleinerten Stufen). Danach wählt der Shader die Bilder selbst aus; pro Bild wird nichts
    /// mehr hochgeladen. Ein Stapel kann höchstens 2048 Bilder haben.
    /// </summary>
    public void UploadClip(VideoClip clip)
    {
        DisposeVideo();
        // Direct3D 10 erlaubt nur 512 Ebenen je Stapel (11: 2048) – dann nur jedes zweite (dritte …) Bild
        int maxSlices = (Device.FeatureLevel >= FeatureLevel.Level_11_0 ? 2048 : 512) - 1;
        int step = (clip.Frames.Length + maxSlices - 1) / maxSlices;
        int w = clip.Width, h = clip.Height, n = clip.Frames.Length / step;
        _video = MakeVideoTexture(w, h, n + 1, Format.R8_UNorm);          // letzte Ebene: Mittelbild
        _videoUV = MakeVideoTexture(w / 2, h / 2, n + 1, Format.R8G8_UNorm);
        _videoSrv = Device.CreateShaderResourceView(_video);
        _videoUVSrv = Device.CreateShaderResourceView(_videoUV);
        uint mipsY = _video.Description.MipLevels, mipsUV = _videoUV.Description.MipLevels;
        for (int i = 0; i <= n; i++)
        {
            var handle = GCHandle.Alloc(i < n ? clip.Frames[i * step] : clip.Mean, GCHandleType.Pinned);
            try
            {
                IntPtr p = handle.AddrOfPinnedObject();
                Ctx.UpdateSubresource(_video, D3D11.CalculateSubResourceIndex(0, (uint)i, mipsY), null, p, (uint)w, 0);
                Ctx.UpdateSubresource(_videoUV, D3D11.CalculateSubResourceIndex(0, (uint)i, mipsUV), null, p + w * h, (uint)w, 0);
            }
            finally { handle.Free(); }
        }
        Ctx.GenerateMips(_videoSrv);
        Ctx.GenerateMips(_videoUVSrv);
        Ctx.Flush();   // Treiber kann seine Zwischenkopien der Hochladedaten freigeben
        _videoW = w;
        _videoH = h;
        _videoN = n;
        _videoFps = VideoClip.Fps / step;
    }

    public void ReleaseClip() => DisposeVideo();
    public bool HasClip => _videoN > 0;

    /// <summary>Aktuelle Bildnummer in [0, Anzahl) – auch nach der Umwandlung in float nie gleich der Anzahl.</summary>
    float FrameIndex()
    {
        if (_videoN <= 0) return 0f;
        double f = (VideoTime * _videoFps) % _videoN;
        if (f < 0) f += _videoN;
        float r = (float)f;
        return r >= _videoN ? 0f : r;
    }

    ID3D11Texture2D MakeVideoTexture(int w, int h, int n, Format f) => Device.CreateTexture2D(new Texture2DDescription
    {
        Width = (uint)w,
        Height = (uint)h,
        MipLevels = 0,
        ArraySize = (uint)n,
        Format = f,
        SampleDescription = new SampleDescription(1, 0),
        Usage = ResourceUsage.Default,
        BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
        MiscFlags = ResourceOptionFlags.GenerateMips,
    });
    void DisposeVideo()
    {
        _videoSrv?.Dispose(); _videoSrv = null;
        _videoUVSrv?.Dispose(); _videoUVSrv = null;
        _video?.Dispose(); _video = null;
        _videoUV?.Dispose(); _videoUV = null;
        _videoN = 0;
    }

    // ------------------------------------------------------------ Bilder eines importierten Motivs

    public void UploadMotif(MotifImages m)
    {
        ReleaseMotif();
        (_base, _baseSrv) = MakeImage(m.Base);
        (_parts, _partsSrv) = MakeImage(m.Parts);
        Ctx.Flush();
    }

    public void ReleaseMotif()
    {
        _baseSrv?.Dispose(); _baseSrv = null;
        _partsSrv?.Dispose(); _partsSrv = null;
        _base?.Dispose(); _base = null;
        _parts?.Dispose(); _parts = null;
    }

    (ID3D11Texture2D, ID3D11ShaderResourceView) MakeImage(MotifImage img)
    {
        var tex = MakeVideoTexture(img.Width, img.Height, 1, Format.B8G8R8A8_UNorm);
        var srv = Device.CreateShaderResourceView(tex);
        var handle = GCHandle.Alloc(img.Bgra, GCHandleType.Pinned);
        try { Ctx.UpdateSubresource(tex, 0, null, handle.AddrOfPinnedObject(), (uint)img.Width * 4, 0); }
        finally { handle.Free(); }
        Ctx.GenerateMips(srv);
        return (tex, srv);
    }

    // ------------------------------------------------------------ Uhr

    public void SetClock(ClockLayout? layout)
    {
        if (ReferenceEquals(layout, _clockLayout)) return;
        _clockSrv?.Dispose(); _clockSrv = null;
        _clock?.Dispose(); _clock = null;
        _clockLayout = layout;
        if (layout?.Mask is not { } m) return;
        var data = new byte[m.Data.Length * 2];          // je Zelle: Schrift, gehört zum Wochentag
        for (int i = 0; i < m.Data.Length; i++) { data[2 * i] = m.Data[i]; data[2 * i + 1] = layout.IsDay(i) ? (byte)255 : (byte)0; }
        var desc = new Texture2DDescription(Format.R8G8_UNorm, (uint)m.W, (uint)m.H, 1, 1, BindFlags.ShaderResource, ResourceUsage.Immutable);
        var handle = GCHandle.Alloc(data, GCHandleType.Pinned);
        try { _clock = Device.CreateTexture2D(desc, new[] { new SubresourceData(handle.AddrOfPinnedObject(), (uint)m.W * 2) }); }
        finally { handle.Free(); }
        _clockSrv = Device.CreateShaderResourceView(_clock);
    }

    /// <summary>Größe einer Zeichenzelle auf diesem Bildschirm in Pixeln.</summary>
    public static (int W, int H) CellOn(TargetSpec spec, int cw, int ch) =>
        (Math.Max(4, (int)MathF.Round(cw * spec.Scale)), Math.Max(4, (int)MathF.Round(ch * spec.Scale)));

    // ------------------------------------------------------------ Ziele

    public Target CreateWindowTarget(TargetSpec spec)
    {
        var t = new Target { Spec = spec, Width = spec.Screen.Width, Height = spec.Screen.Height };
        var desc = new SwapChainDescription1
        {
            Width = (uint)t.Width,
            Height = (uint)t.Height,
            Format = Format.B8G8R8A8_UNorm,
            BufferCount = 2,
            BufferUsage = Usage.RenderTargetOutput,
            SampleDescription = new SampleDescription(1, 0),
            SwapEffect = SwapEffect.FlipDiscard,
            Scaling = Scaling.Stretch,
            AlphaMode = AlphaMode.Ignore,
        };
        try
        {
            t.Swap = _factory.CreateSwapChainForHwnd(Device, spec.Hwnd, desc);
        }
        catch (Exception ex)
        {
            Log.Error("Flip-Swapchain, nehme Discard", ex);
            desc.SwapEffect = SwapEffect.Discard;
            desc.BufferCount = 1;
            t.Swap = _factory.CreateSwapChainForHwnd(Device, spec.Hwnd, desc);
        }
        _factory.MakeWindowAssociation(spec.Hwnd, WindowAssociationFlags.IgnoreAll);
        t.Color = t.Swap.GetBuffer<ID3D11Texture2D>(0);
        t.Rtv = Device.CreateRenderTargetView(t.Color);
        return t;
    }

    public Target CreateOffscreenTarget(TargetSpec spec)
    {
        var t = new Target { Spec = spec, Width = spec.Screen.Width, Height = spec.Screen.Height };
        t.Color = Device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)t.Width, (uint)t.Height, 1, 1,
            BindFlags.RenderTarget, ResourceUsage.Default));
        t.Rtv = Device.CreateRenderTargetView(t.Color);
        return t;
    }

    void EnsureGrid(Target t, int cw, int ch)
    {
        // Rand von einigen Zellen rundum, damit die Kamera (Schwenken) das Raster verschieben kann
        const int M = 12;
        var first = new Vector2(MathF.Floor(t.Spec.Offset.X / cw) - M, MathF.Floor(t.Spec.Offset.Y / ch) - M);
        int gw = (int)MathF.Floor((t.Spec.Offset.X + t.Width - 1) / cw) - (int)first.X + 1 + M;
        int gh = (int)MathF.Floor((t.Spec.Offset.Y + t.Height - 1) / ch) - (int)first.Y + 1 + M;
        if (t.GridTex != null && t.GridW == gw && t.GridH == gh && t.GridCellW == cw && t.GridCellH == ch) return;

        t.DisposeGrid();
        t.GridTex = Device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)gw,
            Height = (uint)gh,
            MipLevels = 0,
            ArraySize = 1,
            Format = Format.R16G16B16A16_Float,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
            MiscFlags = ResourceOptionFlags.GenerateMips,
        });
        t.GridRtv = Device.CreateRenderTargetView(t.GridTex);
        t.GridSrv = Device.CreateShaderResourceView(t.GridTex);
        t.GridW = gw;
        t.GridH = gh;
        t.GridCellW = cw;
        t.GridCellH = ch;
        t.FirstCell = first;
    }

    // ------------------------------------------------------------ Zeichnen

    /// <summary>Lage der Brandung im Video (Anteil der Breite) und Vergrößerung.</summary>
    public float VideoShore = 0.62f, VideoMag = 1f;
    /// <summary>Laufzeit des Videos in Sekunden (wird auf die Schleife umgerechnet).</summary>
    public double VideoTime;
    /// <summary>Wie schnell Wellen draußen auf die Küste zulaufen (Videopixel je Bild; x zur Küste negativ).</summary>
    public Vector2 VideoVel = new(-0.5f, 0f);
    /// <summary>Schein um sehr helle Stellen (nur Brandung).</summary>
    public float Bloom = 0.6f;

    /// <summary>Schwenk-Uhr in Sekunden (läuft mit dem eingestellten Schwenk-Tempo).</summary>
    public double PanClock;
    /// <summary>Steg als Anteil der Gesamtfläche: Mitte x, Mitte y, Breite, Höhe (Breite 0 = kein Steg).</summary>
    public Vector4 DockFrac;

    /// <summary>Kamera fährt ein Rechteck ab: immer nur eine Achse, an jeder Ecke sanft abbremsen und wieder anfahren.</summary>
    Vector4 DockRect(Vector2 canvas)
    {
        float w = DockFrac.Z * canvas.X, h = DockFrac.W * canvas.Y;
        float cx = Math.Clamp(DockFrac.X * canvas.X, w / 2, canvas.X - w / 2);
        float cy = Math.Clamp(DockFrac.Y * canvas.Y, h / 2, canvas.Y - h / 2);
        return new Vector4(cx - w / 2, cy - h / 2, cx + w / 2, cy + h / 2);
    }

    public static Vector3 KoiCam(double clock)
    {
        const float W = 80f, H = 40f, V = 14f, R = 2.5f;   // Pixel, Pixel je Sekunde, Sekunden zum Anfahren/Bremsen
        float tw = W / V + R, th = H / V + R;
        float t = (float)(clock % (2 * (tw + th)));
        static float Ease(float t, float len, float dur)   // Weg auf einer Seite: anfahren, gleiten, bremsen
        {
            float v = len / (dur - R);
            if (t < R) return 0.5f * v * t * t / R;
            if (t > dur - R) { float u = dur - t; return len - 0.5f * v * u * u / R; }
            return v * (t - 0.5f * R);
        }
        float x, y;
        if (t < tw) { x = Ease(t, W, tw); y = 0; }
        else if ((t -= tw) < th) { x = W; y = Ease(t, H, th); }
        else if ((t -= th) < tw) { x = W - Ease(t, W, tw); y = H; }
        else { t -= tw; x = 0; y = H - Ease(t, H, th); }
        return new Vector3(x - W / 2, y - H / 2, 0f);
    }

    public void Render(Target t, SceneInfo scene, int cw, int ch, float time, float brightness, float glow, Vector4 clockBox = default, Vector4 clockLook = default)
    {
        float scale = t.Spec.Scale;
        (cw, ch) = CellOn(t.Spec, cw, ch);
        var atlas = EnsureAtlas(scene.Atlas, cw, ch);
        EnsureGrid(t, cw, ch);

        var p = new FrameParams
        {
            WinSize = new Vector2(t.Width, t.Height),
            WinOffset = t.Spec.Offset,
            CanvasSize = t.Spec.Canvas,
            CellSize = new Vector2(cw, ch),
            FirstCell = t.FirstCell,
            GridSize = new Vector2(t.GridW, t.GridH),
            Time = time,
            Brightness = brightness,
            Glow = glow,
            Seed = t.Spec.Seed,
            VideoSize = scene.Video && _video != null ? new Vector2(_videoW, _videoH) : Vector2.Zero,
            VideoShore = VideoShore,
            VideoMag = VideoMag,
            VideoFrame = FrameIndex(),
            VideoFrames = _videoN,
            VideoVel = VideoVel,
            Bloom = scene.Video ? Bloom : scene.Imported ? 0.3f : 0f,
            // Koi-Teich: leichtes Schwenken wie im Wind (Pixel); Zeichen werden nur verschoben, nicht neu gesetzt
            Pad = scene.Id == 3 ? KoiCam(PanClock) * scale : Vector3.Zero,
            Dock = scene.Id == 3 && DockFrac.Z > 0 ? DockRect(t.Spec.Canvas) : Vector4.Zero,
            // Top Gun uses one full-frame photograph (16:9), unlike Afterburner which uses a two-square layout.
            // Keep the entire Top Gun image inside the canvas instead of applying the Afterburner crop.
            Picture = scene.Id == 6
                ? new Vector4(0, 0, t.Spec.Canvas.X, t.Spec.Canvas.Y)
                : scene.Imported ? PictureLayout.Rect(t.Spec.Canvas, new Vector2(t.Width, t.Height)) : Vector4.Zero,
            ClockBox = _clockSrv != null ? clockBox : Vector4.Zero,
            ClockLook = clockLook,
        };
        Ctx.UpdateSubresource(in p, _cb);

        Ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        Ctx.VSSetShader(_vs);
        Ctx.PSSetConstantBuffer(0, _cb);

        // 1) Szene pro Zeichenzelle
        Ctx.PSSetShaderResource(1, null!);
        Ctx.PSSetShaderResource(2, scene.Video ? _videoSrv! : scene.Imported ? _partsSrv! : null!);
        Ctx.PSSetShaderResource(3, scene.Video ? _videoUVSrv! : scene.Imported ? _baseSrv! : null!);
        Ctx.PSSetShaderResource(4, _clockSrv!);
        Ctx.PSSetSampler(0, _linear);
        Ctx.OMSetRenderTargets(t.GridRtv!);
        Ctx.RSSetViewport(0, 0, t.GridW, t.GridH);
        Ctx.PSSetShader(Shader(scene, "PSScene"));
        Ctx.Draw(3, 0);

        // 2) Zeichen einsetzen, verkleinerte Stufen fürs Leuchten erzeugen
        Ctx.OMSetRenderTargets(t.Rtv!);
        Ctx.GenerateMips(t.GridSrv!);
        Ctx.PSSetSampler(0, _linear);
        Ctx.RSSetViewport(0, 0, t.Width, t.Height);
        Ctx.PSSetShader(Shader(scene, "PSGlyph"));
        Ctx.PSSetShaderResource(0, atlas);
        Ctx.PSSetShaderResource(1, t.GridSrv!);
        Ctx.Draw(3, 0);
        Ctx.PSSetShaderResource(1, null!);
    }

    public Bitmap ReadBack(Target t)
    {
        using var staging = Device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)t.Width, (uint)t.Height, 1, 1,
            BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
        Ctx.CopyResource(staging, t.Color!);
        var map = Ctx.Map(staging, 0, MapMode.Read);
        var bmp = new Bitmap(t.Width, t.Height, PixelFormat.Format32bppRgb);
        var bits = bmp.LockBits(new Rectangle(0, 0, t.Width, t.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        var row = new byte[t.Width * 4];
        for (int y = 0; y < t.Height; y++)
        {
            Marshal.Copy(map.DataPointer + (nint)(y * map.RowPitch), row, 0, row.Length);
            Marshal.Copy(row, 0, bits.Scan0 + y * bits.Stride, row.Length);
        }
        bmp.UnlockBits(bits);
        Ctx.Unmap(staging, 0);
        return bmp;
    }

    public void Dispose()
    {
        Ctx.ClearState();
        Ctx.Flush();
        DisposeAtlases();
        DisposeVideo();
        ReleaseMotif();
        SetClock(null);
        foreach (var (_, shader) in _shaders.Values) shader.Dispose();
        _linear.Dispose();
        _vs.Dispose();
        _cb.Dispose();
        Ctx.Dispose();
        Device.Dispose();
        _factory.Dispose();
    }
}
