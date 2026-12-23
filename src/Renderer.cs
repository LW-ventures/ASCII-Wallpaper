using System.Diagnostics;

namespace AsciiWallpaper;

/// <summary>Eigener Thread, der alle Hintergrund-Fenster im eingestellten Takt zeichnet.</summary>
internal sealed class Renderer : IDisposable
{
    readonly object _gate = new();
    readonly Thread _thread;
    readonly SynchronizationContext _ui;
    volatile bool _running = true;

    // vom UI-Thread gesetzt
    List<TargetSpec>? _pendingSpecs;
    Action? _pendingReleased;
    HashSet<string> _pausedDevices = new();
    volatile int _scene, _cellW = 9, _cellH = 14, _fps = 30;
    volatile float _speed = 1f, _brightness = 1f, _glow = 1f;
    volatile float _pan = 0.5f;
    System.Numerics.Vector4 _dock;
    volatile bool _globalPause;
    volatile ClockState? _clock;
    Action<Bitmap?>? _shot;                      // nächstes Bild des Uhr-Bildschirms (ohne Uhr) für die Einstellungen

    /// <summary>Uhr des laufenden Motivs. Device = gewählter Bildschirm, null = automatisch.</summary>
    sealed record ClockState(ClockSettings Settings, string? Device);

    // nur im Render-Thread
    Gpu? _gpu;
    List<TargetSpec> _specs = new();
    readonly List<Target> _targets = new();
    double _time = 20.0;
    Task<VideoClip>? _clipLoad;
    int _clipLoadSceneId = -1;
    int _loadedClipSceneId = -1;
    long _clipRetryAt;
    double _videoTime, _clipLength = 1;
    (int Scene, int Version) _motif = (-1, 0);   // welche importierten Bilder gerade auf der Grafikkarte liegen
    long _motifRetryAt;
    (ClockSettings? Settings, string Day, string Time, int Cw, int Ch, Rectangle Screen, System.Numerics.Vector2 Offset) _maskKey;
    ClockLayout? _layout;
    (ClockState? Clock, string Text, int Scene) _shown;     // Stand der Uhr, der zuletzt gezeichnet wurde

    public Renderer(SynchronizationContext ui)
    {
        _ui = ui;
        _thread = new Thread(Loop) { IsBackground = true, Name = "Render", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    public void Apply(AppSettings s)
    {
        _scene = s.Scene;
        var scene = Scenes.Get(s.Scene);
        int cell = s.EffectiveCell(scene);
        _cellW = AppSettings.CellWidthFor(cell);
        _cellH = cell;
        // Kopie, weil das Einstellungsfenster weiter an seiner Fassung ändert
        _clock = s.ClockFor(scene) is { On: true } c && (c.Day || c.Time)
            ? new ClockState(c with { }, c.Screen == "" ? null : MonitorInfo.All(s).FirstOrDefault(m => m.Key == c.Screen)?.Device)
            : null;
        _fps = s.Fps;
        _speed = s.SpeedPercent / 100f;
        _pan = s.PanPercent / 100f;
        _dock = s.Dock ? new System.Numerics.Vector4(s.DockX, s.DockY, s.DockW, s.DockH) / 100f : default;
        _brightness = s.BrightnessPercent / 100f;
        _glow = s.GlowPercent / 100f;
    }

    public bool GlobalPause { get => _globalPause; set => _globalPause = value; }

    /// <summary>Den Bildschirm mit der Uhr fotografieren, aber ohne Uhr. <paramref name="done"/> läuft im Render-Thread.</summary>
    public void RequestShot(Action<Bitmap?> done) => Interlocked.Exchange(ref _shot, done)?.Invoke(null);

    public void SetPausedDevices(HashSet<string> devices)
    {
        lock (_gate) _pausedDevices = devices;
    }

    /// <summary>Neue Fenster übernehmen; <paramref name="released"/> läuft im UI-Thread, sobald die alten frei sind.</summary>
    public void SetTargets(List<TargetSpec> specs, Action released)
    {
        lock (_gate)
        {
            _pendingReleased?.Invoke();
            _pendingSpecs = specs;
            _pendingReleased = released;
        }
    }

    void Loop()
    {
        Native.timeBeginPeriod(1);
        var clock = Stopwatch.StartNew();
        double last = 0, next = 0;
        int failures = 0;

        while (_running)
        {
            double now = clock.Elapsed.TotalSeconds;
            double dt = Math.Min(now - last, 0.25);
            last = now;
            bool drew = false;

            try
            {
                TakePending();
                if (_gpu == null) CreateGpu();

                var uhr = _clock;
                string clockText = uhr == null ? "" : ClockLine(uhr.Settings);
                (ClockState? Clock, string Text, int Scene) show = (uhr, clockText, _scene);
                bool shot = Volatile.Read(ref _shot) != null;
                // Pausiert steht das Bild still, die Uhr muss trotzdem stimmen: neu zeichnen, wenn sich an ihr etwas ändert
                bool still = _globalPause;
                bool redraw = still && (shot || (uhr ?? _shown.Clock) != null && show != _shown);
                bool clockOnly = redraw && _shown.Scene == show.Scene;     // sonst müssen alle Bildschirme das neue Motiv zeigen

                if ((!still || redraw) && _targets.Count > 0)
                {
                    if (still) dt = 0;
                    HashSet<string> paused;
                    lock (_gate) paused = _pausedDevices;

                    _time += dt * _speed;
                    _gpu!.PanClock += dt * _speed * _pan;
                    _gpu.DockFrac = _dock;
                    if (_time > 20000) _time -= 20000;   // Genauigkeit im Shader erhalten

                    var scene = Scenes.Get(_scene);
                    if (!UpdateMotif(scene)) scene = Scenes.All[0];
                    int cw = _cellW, ch = _cellH;
                    UpdateVideo(scene, dt * _speed);
                    // Bei Pause wird nur einmal gezeichnet: erst, wenn das Video geladen ist, sonst bliebe das Bild schwarz
                    bool loading = still && _clipLoad != null;
                    var clockTarget = ClockTarget(uhr);
                    if (shot && !loading) TakeShot(clockTarget, scene, cw, ch);
                    bool Skip(Target t) => loading || paused.Contains(t.Spec.Device) || clockOnly && t != clockTarget;
                    foreach (var t in _targets)
                    {
                        if (Skip(t)) continue;
                        var (box, look) = t == clockTarget && uhr != null && scene.Id == show.Scene ? PlaceClock(uhr.Settings, t, cw, ch) : default;
                        _gpu!.Render(t, scene, cw, ch, (float)_time, _brightness, _glow, box, look);
                        if (t == clockTarget) _shown = show;
                        drew = true;
                    }
                    foreach (var t in _targets)
                    {
                        if (Skip(t)) continue;
                        t.Swap?.Present(0, Vortice.DXGI.PresentFlags.None).CheckError();
                    }
                }
                failures = 0;
            }
            catch (Exception ex)
            {
                Log.Error("Zeichnen", ex);
                DestroyGpu();
                failures++;
                Thread.Sleep(Math.Min(30000, 1000 * failures));
                next = clock.Elapsed.TotalSeconds;
                continue;
            }

            double frame = drew ? 1.0 / Math.Max(1, _fps) : 0.2;
            next = Math.Max(next + frame, clock.Elapsed.TotalSeconds - frame);
            double wait;
            while (_running && (wait = next - clock.Elapsed.TotalSeconds) > 0)
                Thread.Sleep(wait > 0.003 ? (int)(wait * 1000) - 1 : 0);
        }

        DestroyGpu();
        Native.timeEndPeriod(1);
    }

    // ------------------------------------------------------------ Uhr

    static string ClockLine(ClockSettings c)
    {
        var (day, time) = ClockFace.Text(c, DateTime.Now);
        return day + " " + time;
    }

    Target ClockTarget(ClockState? clock) =>
        _targets.FirstOrDefault(t => clock?.Device != null && t.Spec.Device == clock.Device)
        ?? _targets[ClockFace.AutoScreen(_targets.Select(t => t.Spec.Screen).ToList())];

    (System.Numerics.Vector4 Box, System.Numerics.Vector4 Look) PlaceClock(ClockSettings c, Target t, int cellW, int cellH)
    {
        var (cw, ch) = Gpu.CellOn(t.Spec, cellW, cellH);
        var (day, time) = ClockFace.Text(c, DateTime.Now);
        var key = (c, day, time, cw, ch, new Rectangle(0, 0, t.Width, t.Height), t.Spec.Offset);
        if (_maskKey != key)
        {
            _maskKey = key;
            try { _layout = ClockFace.Compose(c, day, time, t.Spec.Offset, t.Width, t.Height, cw, ch); }
            catch (Exception ex) { Log.Error("Uhr", ex); _layout = null; }     // lieber keine Uhr als kein Hintergrund
        }
        _gpu!.SetClock(_layout);
        return (_layout?.ShaderBox ?? default, c.ShaderLook);
    }

    void TakeShot(Target t, SceneInfo scene, int cw, int ch)
    {
        var done = Interlocked.Exchange(ref _shot, null);
        if (done == null) return;
        Bitmap? bmp = null;
        try
        {
            _gpu!.Render(t, scene, cw, ch, (float)_time, _brightness, _glow);
            bmp = _gpu.ReadBack(t);
        }
        finally { done(bmp); }
    }

    /// <summary>Bilder eines importierten Motivs laden oder wieder freigeben. false = Motiv kann nicht gezeigt werden.</summary>
    bool UpdateMotif(SceneInfo scene)
    {
        if (!scene.Imported)
        {
            if (_motif.Scene >= 0) { _gpu!.ReleaseMotif(); _motif = (-1, 0); }
            return true;
        }
        int version = Motif.Version;
        if (_motif == (scene.Id, version)) return true;
        if (Environment.TickCount64 < _motifRetryAt) return false;
        try
        {
            _gpu!.Prepare(scene);
            _gpu.UploadMotif(Motif.Load(scene.Id));
            _motif = (scene.Id, version);
            _motifRetryAt = 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or MotifException or InvalidOperationException)
        {
            Log.Error($"Motiv {scene.Name} laden", ex);
            _motifRetryAt = Environment.TickCount64 + 60_000;
            return false;
        }
        Memory.Trim();
        return true;
    }

    void UpdateVideo(SceneInfo scene, double dt)
    {
        if (!scene.Video)
        {
            if (_gpu?.HasClip == true) _gpu.ReleaseClip();
            _clipLoad = null;
            _clipLoadSceneId = -1;
            _loadedClipSceneId = -1;
            _videoTime = 0;
            return;
        }

        // Wichtig: Brandung und Miami Vice verwenden unterschiedliche Videodateien.
        // Ein bereits geladener Clip darf beim Motivwechsel nicht weiterverwendet werden.
        if (_gpu!.HasClip && _loadedClipSceneId != scene.Id)
        {
            _gpu.ReleaseClip();
            _loadedClipSceneId = -1;
            _videoTime = 0;
            _clipRetryAt = 0;
        }

        if (_gpu.HasClip && _loadedClipSceneId == scene.Id)
        {
            _videoTime = (_videoTime + dt) % _clipLength;
            _gpu.VideoTime = _videoTime;
            return;
        }

        // Einen eventuell noch laufenden Ladevorgang eines anderen Motivs nicht übernehmen.
        if (_clipLoad != null && _clipLoadSceneId != scene.Id)
        {
            _clipLoad = null;
            _clipLoadSceneId = -1;
            _clipRetryAt = 0;
        }

        // Video (neu) vorbereiten: einmal dekodieren, in die Grafikkarte laden.
        if (_clipLoad == null)
        {
            if (Environment.TickCount64 < _clipRetryAt) return;
            int requestedSceneId = scene.Id;
            _clipLoadSceneId = requestedSceneId;
            _clipLoad = Task.Run(() => VideoClip.Load(VideoAsset.PathForScene(requestedSceneId)));
        }
        if (!_clipLoad.IsCompleted) return;
        var load = _clipLoad;
        int loadedForScene = _clipLoadSceneId;
        _clipLoad = null;
        _clipLoadSceneId = -1;

        // Falls während des Dekodierens erneut umgeschaltet wurde, Ergebnis verwerfen.
        if (loadedForScene != scene.Id)
        {
            if (load.Status == TaskStatus.RanToCompletion)
                load.Result.Frames = Array.Empty<byte[]>();
            return;
        }
        if (load.IsFaulted)
        {
            Log.Error("Video laden", load.Exception!.GetBaseException());
            _clipRetryAt = Environment.TickCount64 + 60_000;
            return;
        }
        var clip = load.Result;
        _gpu.UploadClip(clip);
        _loadedClipSceneId = scene.Id;
        _clipLength = clip.Length;
        if (_videoTime >= _clipLength) _videoTime = 0;
        _gpu.VideoTime = _videoTime;
        clip.Frames = Array.Empty<byte[]>();
        Memory.Trim();   // Video liegt jetzt auf der Grafikkarte, die Kopien im RAM werden nicht mehr gebraucht
    }
    void TakePending()
    {
        List<TargetSpec>? specs;
        Action? released;
        lock (_gate)
        {
            specs = _pendingSpecs;
            released = _pendingReleased;
            _pendingSpecs = null;
            _pendingReleased = null;
        }
        if (specs == null) return;

        DisposeTargets();
        _specs = specs;
        if (_gpu != null) CreateTargets();
        if (released != null) _ui.Post(_ => released(), null);
    }

    void CreateGpu()
    {
        _gpu = new Gpu();
        CreateTargets();
    }

    void CreateTargets()
    {
        foreach (var spec in _specs)
        {
            try { _targets.Add(_gpu!.CreateWindowTarget(spec)); }
            catch (Exception ex) { Log.Error($"Fenster {spec.Device}", ex); }
        }
    }

    void DisposeTargets()
    {
        foreach (var t in _targets) t.Dispose();
        _targets.Clear();
        if (_gpu != null)
        {
            _gpu.Ctx.ClearState();
            _gpu.Ctx.Flush();
        }
    }

    void DestroyGpu()
    {
        try
        {
            DisposeTargets();
            _gpu?.Dispose();
        }
        catch (Exception ex) { Log.Error("Aufräumen", ex); }
        _gpu = null;
        _loadedClipSceneId = -1;
        _motif = (-1, 0);
    }

    public void Dispose()
    {
        _running = false;
        _thread.Join(3000);
    }
}
