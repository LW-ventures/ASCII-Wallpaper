using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AsciiWallpaper;

/// <summary>Was TrayApp vom Einstellungsfenster braucht, egal welches gerade läuft.</summary>
internal interface ISettingsWindow
{
    void SyncFromSettings();
    void RefreshMonitors();
    void SetUpdateStatus(string text, bool ok);
}

/// <summary>
/// Einstellungsfenster als kleine Webseite (WebView2, ist bei Windows 11 dabei).
/// Die Seite liegt eingebettet in der .exe (ui/settings.html) und spricht über Nachrichten mit der App.
/// </summary>
internal sealed class WebSettingsForm : Form, ISettingsWindow
{
    const string Host = "https://app.local/";
    const string MotifImg = "motiv/";     // Vorschaubilder importierter Motive: motiv/5.jpg

    readonly AppSettings _s;
    readonly Action _changed, _layoutChanged, _checkUpdate;
    readonly Action<IWin32Window?> _importMotif;
    readonly Action<IWin32Window?, int> _removeMotif;
    readonly Action<Action<Bitmap?>> _requestShot;
    readonly WebView2 _web = new() { Dock = DockStyle.Fill };
    readonly TaskCompletionSource _ready = new();
    /// <summary>Der Knopf „App beenden“ im Fenster.</summary>
    public event Action? QuitRequested;
    string _update = "", _monitors = "";
    bool _updateOk, _fromUi, _loaded;

    /// <summary>Gibt es die WebView2-Laufzeit? Sonst nimmt TrayApp das einfache Fenster.</summary>
    public static bool Available
    {
        get
        {
            try { return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString()); }
            catch { return false; }
        }
    }

    public WebSettingsForm(AppSettings s, Icon icon, Action changed, Action layoutChanged, Action checkUpdate,
        Action<IWin32Window?> importMotif, Action<IWin32Window?, int> removeMotif,
        Action<Action<Bitmap?>> requestShot, string updateText, bool updateOk)
    {
        _s = s;
        _changed = changed;
        _layoutChanged = layoutChanged;
        _checkUpdate = checkUpdate;
        _importMotif = importMotif;
        _removeMotif = removeMotif;
        _requestShot = requestShot;
        _update = updateText;
        _updateOk = updateOk;
        _monitors = ScreenLayout.Describe();

        Text = "ASCII-Hintergrund";
        Icon = icon;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        ClientSize = new Size(1000, 680);
        MinimumSize = new Size(760, 520);
        BackColor = LookBack();
        _web.DefaultBackgroundColor = BackColor;
        Controls.Add(_web);
        HandleCreated += (_, _) => ApplyTitleBar();
        Load += async (_, _) => await InitAsync();
    }

    async Task InitAsync()
    {
        try
        {
            string data = Path.Combine(AppSettings.Dir, "WebView2");
            var env = await CoreWebView2Environment.CreateAsync(null, data);
            await _web.EnsureCoreWebView2Async(env);
            var core = _web.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Auto;
            core.AddWebResourceRequestedFilter(Host + "*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) => e.Response = Serve(env, e.Request.Uri);
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.NavigationStarting += (_, e) => { if (_loaded && !e.Uri.StartsWith(Host)) e.Cancel = true; };
            core.WebMessageReceived += (_, e) => OnMessage(e.WebMessageAsJson);
            core.Navigate(Host + "settings.html");
            _loaded = true;
        }
        catch (Exception ex)
        {
            Log.Error("Einstellungsfenster (WebView2)", ex);
            _ready.TrySetException(ex);
        }
    }

    static CoreWebView2WebResourceResponse Serve(CoreWebView2Environment env, string uri)
    {
        string path = Uri.UnescapeDataString(new Uri(uri).AbsolutePath.TrimStart('/'));
        Stream? stream = path.StartsWith(MotifImg) && int.TryParse(path[MotifImg.Length..].Replace(".jpg", ""), out int id)
            ? Motif.Preview(id) is { } jpg ? new MemoryStream(jpg) : null
            : typeof(WebSettingsForm).Assembly.GetManifestResourceStream("ui/" + path);
        if (stream == null) return env.CreateWebResourceResponse(null, 404, "Not Found", "");
        string type = Path.GetExtension(path) switch
        {
            ".html" => "text/html; charset=utf-8",
            ".jpg" => "image/jpeg",
            ".png" => "image/png",
            _ => "application/octet-stream",
        };
        return env.CreateWebResourceResponse(stream, 200, "OK", $"Content-Type: {type}\r\nCache-Control: no-store");
    }

    // ------------------------------------------------------------ Nachrichten von der Seite

    void OnMessage(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var m = doc.RootElement;
            switch (m.GetProperty("t").GetString())
            {
                case "ready": PushState(); _ready.TrySetResult(); break;
                case "set": Set(m.GetProperty("k").GetString() ?? "", m.GetProperty("v")); break;
                case "reset": BeginInvoke(ResetAll); break;
                case "update": SetUpdateStatus("suche …", false); _checkUpdate(); break;
                // Dialoge erst nach dieser Nachricht öffnen, sonst blockiert die Seite
                case "import": BeginInvoke(() => _importMotif(this)); break;
                case "remove": int id = m.GetProperty("id").GetInt32(); BeginInvoke(() => _removeMotif(this, id)); break;
                case "clock": SetClock(m.GetProperty("v")); break;
                case "clockReset": ResetClock(); break;
                case "shot": SendShot(); break;
                case "fontImport": string line = m.GetProperty("line").GetString() ?? ""; BeginInvoke(() => ImportFont(line)); break;
                case "fontRemove": string font = m.GetProperty("id").GetString() ?? ""; BeginInvoke(() => RemoveFont(font)); break;
                case "close": Close(); break;
                case "quit": BeginInvoke(() => QuitRequested?.Invoke()); break;
            }
        }
        catch (Exception ex) { Log.Error("Einstellungen (Nachricht)", ex); }
    }

    void Set(string k, JsonElement v)
    {
        bool layout = false;
        switch (k)
        {
            case "scene": _s.Scene = v.GetInt32(); _s.RandomScene = false; break;
            case "random": _s.RandomScene = v.GetBoolean(); break;
            case "exclude":
                var excl = v.EnumerateArray().Select(e => e.GetInt32()).Where(id => Scenes.All.Any(x => x.Id == id)).Distinct().ToArray();
                if (excl.Length >= Scenes.All.Length) { PushState(); return; }   // mindestens ein Motiv bleibt drin
                _s.RandomExclude = excl;
                break;
            case "cell": _s.CellHeight = v.GetInt32(); break;
            case "speed": _s.SpeedPercent = v.GetInt32(); break;
            case "bright": _s.BrightnessPercent = v.GetInt32(); break;
            case "glow": _s.GlowPercent = v.GetInt32(); break;
            case "fps": _s.Fps = v.GetInt32(); break;
            case "mode": _s.Monitors = (MonitorMode)v.GetInt32(); layout = true; break;
            case "gap": _s.BezelGap = v.GetInt32(); layout = true; break;
            case "real": _s.RealSize = v.GetBoolean(); layout = true; break;
            case "inches": Tune(v).Inches = v.GetProperty("v").GetDouble() is >= 5 and <= 120 and var inch ? inch : 0; layout = true; break;
            case "shift": Tune(v).ShiftMm = Math.Clamp(v.GetProperty("v").GetInt32(), -300, 300); layout = true; break;
            case "side": Tune(v).SideMm = Math.Clamp(v.GetProperty("v").GetInt32(), -300, 300); layout = true; break;
            case "pan": _s.PanPercent = v.GetInt32(); break;
            case "dock": _s.Dock = v.GetBoolean(); break;
            case "dockX": _s.DockX = v.GetInt32(); break;
            case "dockY": _s.DockY = v.GetInt32(); break;
            case "dockW": _s.DockW = v.GetInt32(); break;
            case "dockH": _s.DockH = v.GetInt32(); break;
            case "pauseFull": _s.PauseOnFullscreen = v.GetBoolean(); break;
            case "pauseMax": _s.PauseOnMaximized = v.GetBoolean(); break;
            case "autoUpdate": _s.AutoUpdate = v.GetBoolean(); break;
            case "look":
                _s.Look = v.GetString() == "windows" ? "windows" : "terminal";
                BackColor = _web.DefaultBackgroundColor = LookBack();
                ApplyTitleBar();
                break;
            case "autostart":
                try { Autostart.Set(v.GetBoolean()); }
                catch (Exception ex) { Log.Error("Autostart", ex); MessageBox.Show(this, "Autostart konnte nicht geändert werden.", Text); PushState(); }
                return;
            default: return;
        }
        _fromUi = true;
        try { if (layout) _layoutChanged(); else _changed(); }
        finally { _fromUi = false; }
        if (layout || k is "scene" or "cell") Post(new { t = "clock", clock = ClockState() });   // andere Größe oder andere Uhr
    }

    // ------------------------------------------------------------ Uhr

    /// <summary>Geänderte Felder der Uhr, Namen wie in <see cref="ClockState"/>.</summary>
    void SetClock(JsonElement v)
    {
        if (_s.ClockFor(Scenes.Get(_s.Scene)) is not { } old) return;
        var c = old with { };
        foreach (var p in v.EnumerateObject())
            switch (p.Name)
            {
                case "on": c.On = p.Value.GetBoolean(); break;
                case "day": c.Day = p.Value.GetBoolean(); break;
                case "time": c.Time = p.Value.GetBoolean(); break;
                case "daySize": c.DaySize = p.Value.GetInt32(); break;
                case "timeSize": c.TimeSize = p.Value.GetInt32(); break;
                case "daySpacing": c.DaySpacing = p.Value.GetInt32(); break;
                case "timeSpacing": c.TimeSpacing = p.Value.GetInt32(); break;
                case "dayFont": c.DayFont = p.Value.GetString() ?? ClockFonts.Lamp; break;
                case "timeFont": c.TimeFont = p.Value.GetString() ?? ClockFonts.Lamp; break;
                case "x": c.X = p.Value.GetDouble(); break;
                case "y": c.Y = p.Value.GetDouble(); break;
                case "dayX": c.DayX = p.Value.GetDouble(); break;
                case "dayY": c.DayY = p.Value.GetDouble(); break;
                case "split": c.Split = p.Value.GetBoolean(); break;
                case "screen": c.Screen = p.Value.GetString() ?? ""; break;
                case "black": c.Black = p.Value.GetBoolean(); break;
                case "opacity": c.Opacity = p.Value.GetInt32(); break;
                case "dayBlack": c.DayBlack = p.Value.GetBoolean(); break;
                case "dayOpacity": c.DayOpacity = p.Value.GetInt32(); break;
                case "english": c.English = p.Value.GetBoolean(); break;
            }
        if (c.Split && !old.Split)
        {
            // beim Trennen bleibt erst einmal beides, wo es gerade steht
            var now = LayoutOf(old with { Day = true, Time = true }, out var it, out int cw, out int ch);
            (c.DayX, c.DayY) = Center(now.DayBox, it, cw, ch);
            (c.X, c.Y) = Center(now.TimeBox, it, cw, ch);
        }
        _s.Clocks[_s.Scene] = c.Checked();
        ClockChanged();
    }

    /// <summary>Uhr dieses Motivs auf seine Vorgabe setzen; an oder aus bleibt sie dabei, wie sie ist.</summary>
    void ResetClock()
    {
        var scene = Scenes.Get(_s.Scene);
        if (scene.Clock is not { } preset || _s.ClockFor(scene) is not { } now) return;
        _s.Clocks[_s.Scene] = (preset with { On = now.On }).Checked();
        ClockChanged();
        PushState();
    }

    /// <summary>Die Uhr so, wie sie gerade auf ihrem Bildschirm steht.</summary>
    ClockLayout LayoutOf(ClockSettings c, out ScreenLayout.Item it, out int cw, out int ch)
    {
        var items = ScreenLayout.Compute(_s);
        string? device = c.Screen == "" ? null : MonitorInfo.All(_s).FirstOrDefault(m => m.Key == c.Screen)?.Device;
        it = items.FirstOrDefault(i => i.Device == device) ?? items[ClockFace.AutoScreen(items.Select(i => i.Screen).ToList())];
        int cell = _s.EffectiveCell(Scenes.Get(_s.Scene));
        (cw, ch) = Gpu.CellOn(new TargetSpec(IntPtr.Zero, it.Device, it.Screen, it.Offset, it.Canvas, it.Seed, it.Scale), AppSettings.CellWidthFor(cell), cell);
        var (day, time) = ClockFace.Text(c, DateTime.Now);
        return ClockFace.Compose(c, day, time, it.Offset, it.Screen.Width, it.Screen.Height, cw, ch);
    }

    static (double X, double Y) Center(Rectangle box, ScreenLayout.Item it, int cw, int ch) => (
        100 * ((box.X + box.Width / 2.0) * cw - it.Offset.X) / it.Screen.Width,
        100 * ((box.Y + box.Height / 2.0) * ch - it.Offset.Y) / it.Screen.Height);

    void ClockChanged()
    {
        _fromUi = true;
        try { _changed(); }
        finally { _fromUi = false; }
        Post(new { t = "clock", clock = ClockState() });
    }

    /// <summary>Zustand der Uhr samt Vorschau (Buchstaben als kleines Bild, Größe in % des Bildschirms); null = Motiv ohne Uhr.</summary>
    object? ClockState()
    {
        var scene = Scenes.Get(_s.Scene);
        if (_s.ClockFor(scene) is not { } c) return null;
        var l = LayoutOf(c, out var it, out int cw, out int ch);
        // Teile, die sich einzeln ziehen lassen: x/y heißen so wie die Felder, die dabei geändert werden
        object Part(string x, string y, CellMask mask, Rectangle box, Func<int, bool> isDay)
        {
            var (cx, cy) = Center(box, it, cw, ch);
            return new { x, y, cx, cy, w = 100.0 * mask.W * cw / it.Screen.Width, h = 100.0 * mask.H * ch / it.Screen.Height, img = MaskImage(mask, isDay, c) };
        }
        var parts = new List<object>();
        if (!c.Split) { if (l.Mask != null) parts.Add(Part("x", "y", l.Mask, l.Box, l.IsDay)); }
        else
        {
            if (l.Day.Mask != null) parts.Add(Part("dayX", "dayY", l.Day.Mask, l.DayBox, _ => true));
            if (l.Time.Mask != null) parts.Add(Part("x", "y", l.Time.Mask, l.TimeBox, _ => false));
        }
        return new
        {
            on = c.On, day = c.Day, time = c.Time, daySize = l.Day.Size, timeSize = l.Time.Size, daySpacing = c.DaySpacing, timeSpacing = c.TimeSpacing,
            dayFont = c.DayFont, timeFont = c.TimeFont, split = c.Split, screen = c.Screen, black = c.Black, opacity = c.Opacity, dayBlack = c.DayBlack ?? c.Black, dayOpacity = c.DayOpacity ?? c.Opacity, english = c.English,
            daySizes = new { min = l.Day.Min, max = l.Day.Max, step = l.Day.Step },
            timeSizes = new { min = l.Time.Min, max = l.Time.Max, step = l.Time.Step },
            parts, aspect = it.Screen.Width / (double)it.Screen.Height,
        };
    }

    static string MaskImage(CellMask m, Func<int, bool> isDay, ClockSettings c)
    {
        using var bmp = new Bitmap(m.W, m.H, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        for (int i = 0; i < m.Data.Length; i++)
        {
            bool day = isDay(i);
            int v = (day ? c.DayBlack ?? c.Black : c.Black) ? 0 : 255, opacity = day ? c.DayOpacity ?? c.Opacity : c.Opacity;
            bmp.SetPixel(i % m.W, i / m.W, Color.FromArgb(m.Data[i] * opacity / 100, v, v, v));
        }
        return DataUrl(bmp, System.Drawing.Imaging.ImageFormat.Png, "image/png");
    }

    static string DataUrl(Bitmap bmp, System.Drawing.Imaging.ImageFormat format, string type)
    {
        using var ms = new MemoryStream();
        bmp.Save(ms, format);
        return $"data:{type};base64,{Convert.ToBase64String(ms.ToArray())}";
    }

    /// <summary>Aktuelles Bild des Bildschirms mit der Uhr (ohne Uhr) als Untergrund zum Verschieben.</summary>
    void SendShot() => _requestShot(shot =>
    {
        if (shot == null) return;
        Task.Run(() =>
        {
            try
            {
                using (shot)
                using (var small = new Bitmap(shot, new Size(640, Math.Max(1, 640 * shot.Height / shot.Width))))
                    Post(new { t = "shot", img = DataUrl(small, System.Drawing.Imaging.ImageFormat.Jpeg, "image/jpeg") });
            }
            catch (Exception ex) { Log.Error("Vorschau der Uhr", ex); }
        });
    });

    void ImportFont(string line)
    {
        using var dlg = new OpenFileDialog { Title = "Schrift importieren", Filter = "Schrift (*.ttf, *.otf)|*.ttf;*.otf" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var f = ClockFonts.Import(dlg.FileName);
            bool day = line == "day";
            if (_s.ClockFor(Scenes.Get(_s.Scene)) is { } c && (day ? f.Letters : f.Digits))
            {
                _s.Clocks[_s.Scene] = day ? c with { DayFont = f.Id } : c with { TimeFont = f.Id };
                ClockChanged();
            }
            else
                MessageBox.Show(this, $"{f.Name} ist importiert, enthält aber keine {(day ? "passenden Buchstaben" : "Ziffern")} und geht deshalb nur für {(day ? "die Uhrzeit" : "den Wochentag")}.",
                    dlg.Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
            PushState();
        }
        catch (ClockFontException ex) { MessageBox.Show(this, ex.Message, dlg.Title, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    void RemoveFont(string id)
    {
        try { ClockFonts.Remove(id); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("Schrift entfernen", ex);
            MessageBox.Show(this, "Die Schrift konnte nicht entfernt werden.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        foreach (var (scene, c) in _s.Clocks.ToList())
            _s.Clocks[scene] = c with { DayFont = c.DayFont == id ? ClockFonts.Lamp : c.DayFont, TimeFont = c.TimeFont == id ? ClockFonts.Lamp : c.TimeFont };
        ClockChanged();
        PushState();
    }

    MonitorTune Tune(JsonElement v)
    {
        string key = v.GetProperty("key").GetString()!;
        if (!_s.MonitorTunes.TryGetValue(key, out var t)) _s.MonitorTunes[key] = t = new MonitorTune();
        return t;
    }

    void ResetAll()
    {
        var answer = MessageBox.Show(this,
            "Alle Einstellungen auf den Anfangszustand zurücksetzen?\n\n\"Mit Windows starten\" und das Aussehen dieses Fensters bleiben, wie sie sind.",
            Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.OK) return;
        string look = _s.Look;
        _s.ResetToDefaults();
        _s.Look = look;
        PushState();
        _layoutChanged();
    }

    // ------------------------------------------------------------ Zustand an die Seite

    public void SyncFromSettings()
    {
        if (_fromUi) return;     // kam gerade von der Seite selbst
        PushState();
    }

    public void RefreshMonitors()
    {
        _monitors = ScreenLayout.Describe();
        PushState();
    }

    public void SetUpdateStatus(string text, bool ok)
    {
        _update = text;
        _updateOk = ok;
        Post(new { t = "update", text, ok });
    }

    void PushState()
    {
        bool autostart = false;
        try { autostart = Autostart.IsEnabled; } catch { }
        var mons = MonitorInfo.All(_s);
        bool[] stacked = PhysicalLayout.Stacked(mons.Select(m => m.Bounds).ToList(), mons.Select(m => m.Primary).ToList());
        var scenes = Scenes.All.Select(x => new
        {
            id = x.Id,
            name = x.Name,
            img = x.Id == 6
                ? Host + "img/top-gun.jpg"
                : x.Imported
                    ? $"{Host}{MotifImg}{x.Id}.jpg?v={Motif.Version}"
                    : Host + "img/" + (x.Id switch { 3 => "koi", 4 => "miami", 7 => "quallen", 8 => "winternacht", _ => "brandung" }) + ".jpg",
            imported = x.Imported,
            pos = x.Id == 3 ? "75% 50%" : x.Imported ? "12% 50%" : "",
        });
        Post(new
        {
            t = "state",
            s = new
            {
                scenes,
                scene = _s.Scene, random = _s.RandomScene, exclude = _s.RandomExclude,
                cell = _s.CellHeight, speed = _s.SpeedPercent, bright = _s.BrightnessPercent, glow = _s.GlowPercent, fps = _s.Fps,
                mode = (int)_s.Monitors, gap = _s.BezelGap, real = _s.RealSize,
                screens = mons.Select((m, i) => new { key = m.Key, w = m.Bounds.Width, h = m.Bounds.Height, primary = m.Primary, auto = m.AutoInches, inches = m.ManualInches, shift = m.ShiftMm, side = m.SideMm, stacked = stacked[i] }),
                pan = _s.PanPercent, dock = _s.Dock, dockX = _s.DockX, dockY = _s.DockY, dockW = _s.DockW, dockH = _s.DockH,
                clock = ClockState(), cellMax = ClockSettings.MaxCell,
                fonts = ClockFonts.All().Select(f => new { id = f.Id, name = f.Name, letters = f.Letters, digits = f.Digits, imported = f.Imported }),
                autostart, pauseFull = _s.PauseOnFullscreen, pauseMax = _s.PauseOnMaximized, autoUpdate = _s.AutoUpdate,
                look = _s.Look,
                version = Updater.Current.ToString(3),
                monitors = _monitors,
                update = _update, updateOk = _updateOk,
            },
        });
    }

    void Post(object msg)
    {
        if (IsDisposed) return;
        if (InvokeRequired) { BeginInvoke(() => Post(msg)); return; }
        if (_web.CoreWebView2 == null) return;
        try { _web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(msg)); }
        catch (Exception ex) { Log.Error("Einstellungen (senden)", ex); }
    }

    // ------------------------------------------------------------ Aussehen des Fensterrahmens

    static bool SystemLight()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int v && v != 0;
        }
        catch { return false; }
    }

    bool Light => _s.Look == "windows" && SystemLight();

    Color LookBack() => _s.Look == "windows"
        ? (SystemLight() ? Color.FromArgb(243, 243, 243) : Color.FromArgb(32, 32, 32))
        : Color.FromArgb(10, 12, 12);

    void ApplyTitleBar()
    {
        if (!IsHandleCreated) return;
        int dark = Light ? 0 : 1;
        DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));          // DWMWA_USE_IMMERSIVE_DARK_MODE
        int caption = ColorTranslator.ToWin32(LookBack());
        DwmSetWindowAttribute(Handle, 35, ref caption, sizeof(int));       // DWMWA_CAPTION_COLOR (Windows 11)
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    // ------------------------------------------------------------ Bild für Tests (--settings-shot-web)

    string? _scrollTo;
    public void ScrollTo(string section) => _scrollTo = section;

    public async Task CaptureAsync(string path)
    {
        await _ready.Task;
        await Task.Delay(400);
        if (_scrollTo != null) { await _web.CoreWebView2.ExecuteScriptAsync($"document.getElementById('{_scrollTo}').scrollIntoView({{block:'start',behavior:'instant'}})"); }
        await Task.Delay(500);
        using var fs = File.Create(path);
        await _web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs);
    }
}
