using System.Globalization;
using System.Numerics;

namespace AsciiWallpaper;

internal static class Program
{
    const string MutexName = "AsciiWallpaper.SingleInstance.v1";
    const string ShowEventName = "AsciiWallpaper.ShowSettings.v1";

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--snapshot") return Snapshot(args);
        if (args.Length > 1 && args[0] == "--bench-video") return BenchVideo(args[1]);
        if (args.Length > 1 && args[0] == "--analyze-video") return AnalyzeVideo(args[1], args.Contains("--diff-only"));
        if (args.Length > 1 && args[0] == "--write-icon") { AppIcon.WriteIco(args[1]); return 0; }
        if (args.Length > 1 && args[0] == "--icon-sheet") { AppIcon.Sheet(args[1]); return 0; }
        if (args.Length > 3 && args[0] == "--atlas") return AtlasSheet(args[1], int.Parse(args[2]), args[3..]);
        if (args.Length > 1 && args[0] == "--settings-shot") return SettingsShot(args[1]);
        if (args.Length > 1 && args[0] == "--import-motif") return ImportMotif(args[1]);
        if (args.Length > 1 && args[0] == "--import-font") return ImportFont(args[1]);
        if (args.Length > 2 && args[0] == "--uhr-lauf") return ClockRun(args[1], int.Parse(args[2]));
        if (args.Length > 1 && args[0] == "--mem-test") return MemTest(args[1]);
        if (args.Length > 1 && args[0] == "--settings-shot-web") return SettingsShotWeb(args[1], args.Length > 2 ? args[2] : "terminal", args.Length > 3 ? args[3] : null, args.Length > 4 ? int.Parse(args[4]) : 0);

        if (args.Length > 0 && args[0] == "--update-test")
        {
            // prüft und tauscht nur, ohne Neustart (Test des Update-Ablaufs)
            var r = Updater.CheckAsync().GetAwaiter().GetResult();
            Log.Write(r == null ? $"Update-Test: {Updater.Current} ist aktuell" : $"Update-Test: {Updater.Current} → {r.Version}, installiert: {Updater.InstallAsync(r).GetAwaiter().GetResult()}");
            return 0;
        }
        Updater.WaitForOld(args);   // nach einem Update: alte Version erst ganz beenden lassen
        using var mutex = new Mutex(true, MutexName, out bool first);
        if (!first)
        {
            // läuft schon: dort das Einstellungsfenster öffnen
            if (EventWaitHandle.TryOpenExisting(ShowEventName, out var ev)) { ev.Set(); ev.Dispose(); }
            return 0;
        }

        Updater.CleanupOld();
        if (Updater.Supported) Autostart.Repair();
        using var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        ApplicationConfiguration.Initialize();
        Application.SetColorMode(SystemColorMode.Dark);
        Application.ThreadException += (_, e) => Log.Error("UI", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("Unbehandelt", (Exception)e.ExceptionObject);

        bool openSettings = !args.Contains("--hidden") && !File.Exists(Path.Combine(AppSettings.Dir, "settings.json"));
        Application.Run(new TrayApp(showEvent, openSettings, Updater.JustUpdatedTo(args)));
        return 0;
    }

    /// <summary>Zeichensatz eines Motivs als Bild, je Zeichengröße eine Zeile: --atlas out.png 5 8 13 (Motiv, dann Größen)</summary>
    static int AtlasSheet(string path, int scene, string[] sizes)
    {
        string ramp = Scenes.BuiltIn.Concat(Scenes.Importable).First(x => x.Id == scene).Atlas;
        var rows = sizes.Select(s => int.Parse(s)).Select(ch => (H: ch, Data: Gpu.BuildAtlas(ramp, AppSettings.CellWidthFor(ch), ch, out int w), W: w)).ToArray();
        using var bmp = new Bitmap(rows.Max(r => r.W), rows.Sum(r => r.H));
        int top = 0;
        foreach (var r in rows)
        {
            for (int y = 0; y < r.H; y++) for (int x = 0; x < r.W; x++) { int v = r.Data[y * r.W + x]; bmp.SetPixel(x, top + y, Color.FromArgb(v, v, v)); }
            top += r.H;
        }
        bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        return 0;
    }

    /// <summary>Motiv ohne Fenster importieren (für Tests); 1 = abgelehnt, Grund steht im Log.</summary>
    static int ImportMotif(string path)
    {
        try { Motif.Import(path); return 0; }
        catch (MotifException ex) { Log.Error("Motiv importieren", ex); return 1; }
    }

    /// <summary>Schrift ohne Fenster importieren (für Tests); 1 = abgelehnt, Grund steht im Log.</summary>
    static int ImportFont(string path)
    {
        try { ClockFonts.Import(path); return 0; }
        catch (ClockFontException ex) { Log.Error("Schrift importieren", ex); return 1; }
    }

    /// <summary>Zeichnet das Einstellungsfenster in eine PNG-Datei (zum Prüfen des Aussehens, ändert nichts).</summary>
    static int SettingsShot(string path)
    {
        ApplicationConfiguration.Initialize();
        Application.SetColorMode(SystemColorMode.Dark);
        using var icon = new Icon(SystemIcons.Application, 32, 32);
        using var form = new SettingsForm(new AppSettings(), icon, () => { }, () => { });
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(-4000, -4000);
        form.ShowInTaskbar = false;
        form.Show();
        Application.DoEvents();
        using var bmp = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
        bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        form.Close();
        return 0;
    }

    /// <summary>Wie --settings-shot, aber für das neue Fenster: --settings-shot-web out.png [terminal|windows] [bereich] [motiv]</summary>
    static int SettingsShotWeb(string path, string look, string? section, int scene)
    {
        ApplicationConfiguration.Initialize();
        Application.SetColorMode(SystemColorMode.Dark);
        using var icon = new Icon(SystemIcons.Application, 32, 32);
        var s = new AppSettings { Look = look, BezelGap = 85, Scene = scene };
        using var form = new WebSettingsForm(s, icon, () => { }, () => { }, () => { }, _ => { }, (_, _) => { }, done => done(null), "aktuell, geprüft 12:00", true);
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(40, 40);
        form.ShowInTaskbar = false;
        int code = 0;
        form.Shown += async (_, _) =>
        {
            try
            {
                if (section != null) form.ScrollTo(section);
                await form.CaptureAsync(path);
            }
            catch (Exception ex) { File.WriteAllText(path + ".error.txt", ex.ToString()); code = 1; }
            form.Close();
        };
        Application.Run(form);
        return code;
    }

    /// <summary>
    /// Lässt die echte Zeichenschleife in einem Fenster laufen und prüft die Uhr, auch bei angehaltenem Bild:
    /// --uhr-lauf ordner motiv. Schreibt die Bilder in den Ordner; 1 = etwas stimmt nicht, Näheres in uhr-lauf.txt.
    /// </summary>
    static int ClockRun(string dir, int scene)
    {
        ApplicationConfiguration.Initialize();
        var report = new System.Text.StringBuilder();
        bool good = true;
        using var form = new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Location = new Point(0, 0), Size = new Size(960, 600), TopMost = true, ShowInTaskbar = false };
        form.Shown += async (_, _) =>
        {
            void Check(string what, bool ok) { report.AppendLine((ok ? "ok      " : "FEHLER  ") + what); good &= ok; }
            Bitmap Grab(string name)
            {
                var bmp = new Bitmap(form.Width, form.Height);
                using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(form.Location, Point.Empty, form.Size);
                bmp.Save(Path.Combine(dir, name));
                return bmp;
            }
            // Bildpunkte, die sich deutlich unterscheiden
            static int Diff(Bitmap a, Bitmap b)
            {
                int n = 0;
                for (int y = 0; y < a.Height; y += 2)
                    for (int x = 0; x < a.Width; x += 2)
                        if (Math.Abs(a.GetPixel(x, y).G - b.GetPixel(x, y).G) > 40) n++;
                return n;
            }
            var renderer = new Renderer(SynchronizationContext.Current!);
            try
            {
                var s = new AppSettings { Scene = scene, CellHeight = 30, Fps = 30 };
                string device = Screen.PrimaryScreen!.DeviceName;
                Check("Motiv hat eine Uhr", s.ClockFor(Scenes.Get(scene)) != null);
                Check("Zeichengröße mit Uhr begrenzt", s.EffectiveCell(Scenes.Get(scene)) == ClockSettings.MaxCell);
                s.CellHeight = 6;
                var c = new ClockSettings { X = 50, Y = 50, DaySize = 14, TimeSize = 28 };
                s.Clocks[scene] = c with { On = false };
                Check("Zeichengröße ohne Uhr frei", (s.CellHeight = 30) == s.EffectiveCell(Scenes.Get(scene)));
                s.CellHeight = 6;
                renderer.Apply(s);
                renderer.SetTargets(new() { new TargetSpec(form.Handle, device, form.Bounds, Vector2.Zero, new Vector2(form.Width, form.Height), 0f) }, () => { });
                await Task.Delay(4000);
                renderer.GlobalPause = true;
                await Task.Delay(700);
                using var off = Grab("lauf-1-pause-ohne-uhr.png");
                s.Clocks[scene] = c; renderer.Apply(s);
                await Task.Delay(1000);
                using var on = Grab("lauf-2-pause-mit-uhr.png");
                Check($"Uhr erscheint bei Pause ({Diff(off, on)} Punkte)", Diff(off, on) > 200);
                s.Clocks[scene] = c with { X = 20, Y = 90, Black = true }; renderer.Apply(s);
                await Task.Delay(1000);
                using var moved = Grab("lauf-3-pause-verschoben.png");
                Check($"Uhr wandert bei Pause ({Diff(on, moved)} Punkte)", Diff(on, moved) > 200);
                s.Clocks[scene] = c with { Split = true, X = 50, Y = 80, DayX = 85, DayY = 10 }; renderer.Apply(s);
                await Task.Delay(1000);
                using var apart = Grab("lauf-3b-pause-getrennt.png");
                Check($"Wochentag und Uhrzeit getrennt ({Diff(moved, apart)} Punkte)", Diff(moved, apart) > 200);
                s.Clocks[scene] = s.Clocks[scene] with { DayBlack = true, DayOpacity = 60 }; renderer.Apply(s);
                await Task.Delay(1000);
                using var tinted = Grab("lauf-3c-tag-schwarz.png");
                // der Wochentag steht oben, die Uhrzeit unten
                int Half(int from, int to)
                {
                    int n = 0;
                    for (int y = from; y < to; y += 2)
                        for (int x = 0; x < apart.Width; x += 2)
                            if (Math.Abs(apart.GetPixel(x, y).G - tinted.GetPixel(x, y).G) > 40) n++;
                    return n;
                }
                int upper = Half(0, apart.Height / 2), lower = Half(apart.Height / 2, apart.Height);
                Check($"Farbe des Wochentags ändert nur den Wochentag ({upper} Punkte oben, {lower} unten)", upper > 200 && lower == 0);
                var fonts = ClockFonts.All();
                Check($"vier Schriften dabei ({string.Join(", ", fonts.Select(f => f.Name))})", fonts.Count(f => !f.Imported && f.Letters && f.Digits) == 4);
                foreach (var f in fonts)
                {
                    // jede wählbare Höhe muss anders aussehen und jeder Text ganz auf den Bildschirm passen
                    ClockLayout At(int size) => ClockFace.Compose(c with { DayFont = f.Id, TimeFont = f.Id, DaySize = size, TimeSize = size }, "DONNERSTAG", "20:08", Vector2.Zero, 1920, 1080, 7, 9);
                    var (day, time) = (At(5).Day, At(5).Time);
                    bool steps = true, fits = true;
                    for (int h = day.Min; h <= day.Max; h += day.Step) { var l = At(h); steps &= l.Day.Mask!.H == h; fits &= l.DayBox.Width <= 1920 / 7; }
                    for (int h = time.Min; h <= time.Max; h += time.Step) { var l = At(h); steps &= l.Time.Mask!.H == h; fits &= l.TimeBox.Width <= 1920 / 7; }
                    Check($"{f.Name}: Wochentag {day.Min} bis {day.Max}, Uhrzeit {time.Min} bis {time.Max}, Schritt {day.Step}", steps && fits);
                }
                var shot = new TaskCompletionSource<Bitmap?>();
                renderer.RequestShot(b => shot.TrySetResult(b));
                bool came = await Task.WhenAny(shot.Task, Task.Delay(5000)) == shot.Task;
                Check("Vorschaufoto kommt", came && shot.Task.Result != null);
                if (came && shot.Task.Result is { } photo)
                {
                    photo.Save(Path.Combine(dir, "lauf-4-foto.png"));
                    Check($"Foto ist ohne Uhr ({Diff(off, photo)} Punkte)", Diff(off, photo) < 50);
                    photo.Dispose();
                }
                s.Clocks[scene] = c with { On = false }; renderer.Apply(s);
                await Task.Delay(1000);
                using var gone = Grab("lauf-5-pause-aus.png");
                Check($"Uhr verschwindet bei Pause ({Diff(off, gone)} Punkte)", Diff(off, gone) < 50);
                // Motiv wechseln und zurück: jedes behält seine eigene Uhr, auch über einen Neustart
                var own = c with { Time = false, Split = true, DayX = 30, DayY = 40, DaySize = 21, DayBlack = false, DayOpacity = 80 };
                s.Clocks[scene] = own; renderer.Apply(s);
                await Task.Delay(1000);
                using var mine = Grab("lauf-5b-eigene-uhr.png");
                s.Scene = 0;
                Check("Brandung bringt eine Uhr mit, die erst einmal aus ist", s.ClockFor(Scenes.Get(0)) is { On: false });
                renderer.Apply(s);
                await Task.Delay(6000);
                using var beach = Grab("lauf-5c-brandung-ohne-uhr.png");
                using var black = new Bitmap(beach.Width, beach.Height);
                Check($"Brandung erscheint auch bei Pause ({Diff(black, beach)} Punkte)", Diff(black, beach) > 200);
                s.Clocks[0] = s.ClockFor(Scenes.Get(0))! with { On = true, X = 80, Y = 80 }; renderer.Apply(s);
                await Task.Delay(1000);
                using var beachClock = Grab("lauf-5d-brandung-mit-uhr.png");
                Check($"Brandung zeigt ihre eigene Uhr ({Diff(beach, beachClock)} Punkte)", Diff(beach, beachClock) > 50);
                s.Clocks[0] = s.Clocks[0] with { On = false };
                s = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(System.Text.Json.JsonSerializer.Serialize(s))!;     // wie nach einem Neustart
                s.Scene = scene;
                Check("Einstellungen der Uhr sind nach dem Wechsel unverändert", s.ClockFor(Scenes.Get(scene)) == own);
                renderer.Apply(s);
                await Task.Delay(2500);
                using var back = Grab("lauf-5e-zurück.png");
                Check($"Uhr steht nach dem Wechsel wieder am selben Platz ({Diff(mine, back)} Punkte)", Diff(mine, back) < 50);
                Check("Koi-Teich hat keine Uhr", Scenes.Get(3).Clock == null);
                s.Clocks[scene] = c; renderer.Apply(s);
                renderer.GlobalPause = false;
                await Task.Delay(1500);
                using var run = Grab("lauf-6-läuft.png");
                Check($"Uhr läuft mit ({Diff(off, run)} Punkte)", Diff(off, run) > 200);
            }
            catch (Exception ex) { Check(ex.ToString(), false); }
            finally { renderer.Dispose(); }
            form.Close();
        };
        Application.Run(form);
        File.WriteAllText(Path.Combine(dir, "uhr-lauf.txt"), report.ToString());
        return good ? 0 : 1;
    }

    /// <summary>Misst den eigenen Speicher (privat) nach jedem Schritt: Start, Grafikkarte, Bildfläche 5120x1440, Video.</summary>
    static int MemTest(string outFile)
    {
        var sb = new System.Text.StringBuilder();
        void M(string what)
        {
            GC.Collect(2, GCCollectionMode.Aggressive, true, true);
            Thread.Sleep(1500);
            var p = System.Diagnostics.Process.GetCurrentProcess(); p.Refresh();
            sb.AppendLine($"{what,-28} RAM {p.WorkingSet64 / 1048576,5} MB   privat {p.PrivateMemorySize64 / 1048576,5} MB   .NET-Heap {GC.GetTotalMemory(false) / 1048576,4} MB   GC belegt {GC.GetGCMemoryInfo().TotalCommittedBytes / 1048576,4} MB");
        }
        M("Start");
        using var gpu = new Gpu(); M("Grafikkarte");
        var spec = new TargetSpec(IntPtr.Zero, "mem", new Rectangle(0, 0, 5120, 1440), Vector2.Zero, new Vector2(5120, 1440), 0f);
        using var target = gpu.CreateOffscreenTarget(spec); M("Bildfläche 5120x1440");
        gpu.Render(target, Scenes.Get(3), 10, 13, 1f, 1f, 1f); M("Koi gerendert");
        var clip = VideoClip.Load(VideoAsset.Path); M("Video dekodiert");
        gpu.UploadClip(clip); clip.Frames = Array.Empty<byte[]>(); M("Video hochgeladen + frei");
        gpu.Render(target, Scenes.Get(0), 10, 13, 1f, 1f, 1f); M("Brandung gerendert");
        Memory.Trim(); M("RAM geräumt");
        for (int k = 0; k < 300; k++) { gpu.VideoTime = k / 30f; gpu.Render(target, Scenes.Get(0), 10, 13, 1f, 1f, 1f); Thread.Sleep(16); }
        M("300 Bilder weitergezeichnet");
        File.WriteAllText(outFile, sb.ToString());
        return 0;
    }

    /// <summary>Lädt den Video-Clip und schreibt Dauer, CPU-Zeit und Speicher in eine Datei.</summary>
    static int BenchVideo(string outFile)
    {
        var proc = System.Diagnostics.Process.GetCurrentProcess();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var clip = VideoClip.Load(VideoAsset.Path);
        proc.Refresh();
        long bytes = clip.Frames.Length * (long)clip.FrameBytes;
        File.WriteAllText(outFile, $"Laden: {sw.Elapsed.TotalSeconds:F2} s, CPU {proc.TotalProcessorTime.TotalSeconds:F2} s, " +
            $"{clip.Frames.Length} Bilder {clip.Width}x{clip.Height}, Schleife {clip.Length:F2} s, Daten {bytes / 1e6:F1} MB, Arbeitsspeicher {proc.WorkingSet64 / 1e6:F0} MB");
        return 0;
    }
    /// <summary>Prüft den Clip: Sprünge zwischen Bildern und (ohne --diff-only) wie weit sich das Wasser je Streifen verschiebt.</summary>
    static int AnalyzeVideo(string outFile, bool diffOnly)
    {
        var clip = VideoClip.Load(VideoAsset.Path);
        int W = clip.Width, H = clip.Height, N = clip.Frames.Length;
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"{W}x{H}, {N} Bilder");
        {
            var diffs = new List<(int i, double d)>();
            for (int i = 0; i < N; i++)
            {
                byte[] A = clip.Frames[i], B = clip.Frames[(i + 1) % N];
                long t = 0; for (int k = 0; k < W * H; k++) t += Math.Abs(A[k] - B[k]);
                diffs.Add((i, (double)t / (W * H)));
            }
            sb.AppendLine("Unterschied Bild i -> i+1, Mittel " + diffs.Average(x => x.d).ToString("F2") + ", größte: " +
                string.Join("  ", diffs.OrderByDescending(x => x.d).Take(8).Select(x => $"{x.i}:{x.d:F2}")));
            sb.AppendLine("am Ende/Anfang: " + string.Join("  ", diffs.Where(x => x.i >= N - 4 || x.i < 4).Select(x => $"{x.i}:{x.d:F2}")));
        }
        if (diffOnly) { File.WriteAllText(outFile, sb.ToString()); return 0; }
        var mean = new double[W * H];
        foreach (var fr in clip.Frames) for (int i = 0; i < W * H; i++) mean[i] += fr[i];
        for (int i = 0; i < W * H; i++) mean[i] /= N;
        (double, double)[] bands = { (0.55, 0.70), (0.70, 0.82), (0.82, 0.90), (0.90, 0.99) };
        foreach (int k in new[] { 2, 6 })
        foreach (var (b0, b1) in bands)
        {
            int x0 = (int)(b0 * W), x1 = (int)(b1 * W);
            var list = new List<(int dx, int dy)>();
            for (int f = 0; f + k < N; f += 15)
            {
                byte[] A = clip.Frames[f], B = clip.Frames[f + k];
                double best = double.MinValue; int bx = 0, by = 0;
                for (int dy = -12; dy <= 12; dy++)
                for (int dx = -16; dx <= 8; dx++)
                {
                    double sab = 0, saa = 0, sbb = 0;
                    for (int y = 14; y < H - 14; y += 2)
                    for (int x = x0; x < x1; x++)
                    {
                        int xx = x + dx, yy = y + dy;
                        if (xx < 0 || xx >= W) continue;
                        double a = A[y * W + x] - mean[y * W + x], b = B[yy * W + xx] - mean[yy * W + xx];
                        sab += a * b; saa += a * a; sbb += b * b;
                    }
                    double m = sab / Math.Sqrt(saa * sbb + 1e-9);
                    if (m > best) { best = m; bx = dx; by = dy; }
                }
                list.Add((bx, by));
            }
            var dxs = list.Select(l => l.dx).OrderBy(v => v).ToArray();
            var dys = list.Select(l => l.dy).OrderBy(v => v).ToArray();
            sb.AppendLine($"k={k} Streifen {b0:F2}-{b1:F2}: dx Median {dxs[dxs.Length / 2]} (Q1 {dxs[dxs.Length / 4]}, Q3 {dxs[3 * dxs.Length / 4]}), dy Median {dys[dys.Length / 2]}  | " +
                string.Join(" ", list.Select(l => $"{l.dx},{l.dy}")));
        }
        File.WriteAllText(outFile, sb.ToString());
        return 0;
    }

    /// <summary>
    /// Rendert Einzelbilder als PNG, ohne den Desktop anzufassen:
    /// --snapshot out.png [--scene 0] [--time 10] [--size 5120x1440] [--cell 12] [--glow 1] [--frames 1] [--step 0.5]
    /// [--motiv datei.motiv (statt --scene)] [--canvas 3840x1080] [--offset 1920,0]   (Ausschnitt einer Fläche über mehrere Bildschirme)
    /// [--uhr 2026-12-23T14:32] [--uhr-werte datei.json]   (Uhr des Motivs zeigen; die JSON-Datei ersetzt seine Vorgabe, Felder wie ClockSettings)
    /// </summary>
    static int Snapshot(string[] args)
    {
        string Arg(string name, string def)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : def;
        }

        var inv = CultureInfo.InvariantCulture;
        string outPath = args.Length > 1 ? args[1] : "snapshot.png";
        int scene = int.Parse(Arg("--scene", "0"), inv);
        float time = float.Parse(Arg("--time", "10"), inv);
        string[] size = Arg("--size", "5120x1440").Split('x');
        int w = int.Parse(size[0], inv), h = int.Parse(size[1], inv);
        int ch = int.Parse(Arg("--cell", "14"), inv);
        int cw = int.Parse(Arg("--cellw", AppSettings.CellWidthFor(ch).ToString(inv)), inv);
        string? shader = Arg("--shader", "");
        if (shader.Length > 0) Gpu.SourceOverride = File.ReadAllText(shader);
        float glow = float.Parse(Arg("--glow", "1"), inv);
        int frames = int.Parse(Arg("--frames", "1"), inv);
        float step = float.Parse(Arg("--step", "0.5"), inv);

        try
        {
            using var gpu = new Gpu();
            string[] canvas = Arg("--canvas", $"{w}x{h}").Split('x'), offset = Arg("--offset", "0,0").Split(',');
            var spec = new TargetSpec(IntPtr.Zero, "snapshot", new Rectangle(0, 0, w, h),
                new Vector2(float.Parse(offset[0], inv), float.Parse(offset[1], inv)), new Vector2(float.Parse(canvas[0], inv), float.Parse(canvas[1], inv)), 0f);
            using var target = gpu.CreateOffscreenTarget(spec);
            string motif = Arg("--motiv", "");
            var info = Scenes.Get(scene);
            if (motif.Length > 0) { (info, var images) = Motif.Load(motif); gpu.UploadMotif(images); }
            else if (info.Imported) gpu.UploadMotif(Motif.Load(info.Id));
            gpu.VideoShore = float.Parse(Arg("--shore", gpu.VideoShore.ToString(inv)), inv);
            gpu.VideoMag = float.Parse(Arg("--mag", gpu.VideoMag.ToString(inv)), inv);
            gpu.Bloom = float.Parse(Arg("--bloom", gpu.Bloom.ToString(inv)), inv);
            string[] vel = Arg("--vel", $"{gpu.VideoVel.X.ToString(inv)},{gpu.VideoVel.Y.ToString(inv)}").Split(',');
            gpu.VideoVel = new Vector2(float.Parse(vel[0], inv), float.Parse(vel[1], inv));
            Vector4 clockBox = default, clockLook = default;
            string clockAt = Arg("--uhr", ""), clockFile = Arg("--uhr-werte", "");
            if (clockAt.Length > 0)
            {
                var c = clockFile.Length > 0 ? System.Text.Json.JsonSerializer.Deserialize<ClockSettings>(File.ReadAllText(clockFile))!.Checked() : info.Clock ?? new ClockSettings();
                var (day, clockTime) = ClockFace.Text(c, DateTime.Parse(clockAt, inv));
                var layout = ClockFace.Compose(c, day, clockTime, spec.Offset, w, h, cw, ch);
                gpu.SetClock(layout);
                clockBox = layout.ShaderBox;
                clockLook = c.ShaderLook;
            }
            VideoClip? clip = info.Video ? VideoClip.Load(Arg("--video", "") is { Length: > 0 } vp ? vp : VideoAsset.Path) : null;
            for (int f = 0; f < frames; f++)
            {
                float t = time + f * step;
                if (clip != null) { if (!gpu.HasClip) gpu.UploadClip(clip); gpu.VideoTime = t; }
                gpu.PanClock = t * 0.5;
                gpu.DockFrac = new Vector4(0.28f, 0.5f, 0.22f, 0.55f);
                gpu.Render(target, info, cw, ch, t, 1f, glow, clockBox, clockLook);
                using var bmp = gpu.ReadBack(target);
                string path = frames == 1 ? outPath
                    : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outPath))!, $"{Path.GetFileNameWithoutExtension(outPath)}_{f:000}.png");
                bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
            return 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(outPath + ".error.txt", ex.ToString());
            return 1;
        }
    }
}
