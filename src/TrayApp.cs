using System.Runtime.InteropServices;
using Microsoft.Win32;
using static AsciiWallpaper.Native;

namespace AsciiWallpaper;

/// <summary>Läuft im Infobereich, hält die Hintergrund-Fenster und reagiert auf Bildschirm-Änderungen.</summary>
internal sealed class TrayApp : ApplicationContext
{
    readonly AppSettings _s = AppSettings.Load();
    readonly Control _sync = new();
    readonly Renderer _renderer;
    readonly NotifyIcon _tray;
    readonly Icon _icon;
    readonly MessageWindow _msg;
    readonly RegisteredWaitHandle _showWait;
    readonly List<WallpaperWindow> _windows = new();
    readonly List<ToolStripMenuItem> _sceneItems = new();
    readonly ToolStripMenuItem _pauseItem = new("Pausieren");
    readonly System.Windows.Forms.Timer _watch = new() { Interval = 1000 };
    readonly System.Windows.Forms.Timer _rebuild = new() { Interval = 1500 };
    readonly System.Windows.Forms.Timer _save = new() { Interval = 800 };
    readonly System.Windows.Forms.Timer _update = new() { Interval = 6 * 60 * 60 * 1000 };   // alle 6 Stunden
    bool _updating;
    Form? _form;
    ISettingsWindow? View => _form as ISettingsWindow;
    string _updText = Updater.Supported ? "noch nicht geprüft" : "entwicklungs-build";
    bool _updOk;
    bool _userPaused, _locked, _exiting;

    public TrayApp(EventWaitHandle showEvent, bool openSettings, string? justUpdated = null)
    {
        _sync.CreateControl();
        _renderer = new Renderer(SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext());
        _renderer.Apply(_s);

        _icon = AppIcon.Create(32);
        _tray = new NotifyIcon
        {
            Icon = _icon,
            Text = "ASCII-Hintergrund",
            ContextMenuStrip = BuildMenu(),
            Visible = true,
        };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowSettings(); };

        _watch.Tick += (_, _) => Watch();
        _rebuild.Tick += (_, _) => { _rebuild.Stop(); BuildWallpaper(); View?.RefreshMonitors(); };
        _save.Tick += (_, _) => { _save.Stop(); _s.Save(); };

        _msg = new MessageWindow(ScheduleRebuild);
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        _showWait = ThreadPool.RegisterWaitForSingleObject(showEvent,
            (_, _) => _sync.BeginInvoke(ShowSettings), null, Timeout.Infinite, false);

        BuildWallpaper();
        _watch.Start();
        if (openSettings) _sync.BeginInvoke(ShowSettings);

        if (justUpdated != null)
            _tray.ShowBalloonTip(4000, "ASCII-Hintergrund", $"Auf Version {justUpdated} aktualisiert.", ToolTipIcon.Info);
        _update.Tick += (_, _) => _ = CheckForUpdate(manual: false);
        _update.Start();
        _sync.BeginInvoke(async () => { await Task.Delay(15_000); Memory.Trim(); await Task.Delay(5_000); await CheckForUpdate(manual: false); });
    }

    // ------------------------------------------------------------ Aktualisieren

    async Task CheckForUpdate(bool manual)
    {
        if (_updating || _exiting) return;
        if (!Updater.Supported)
        {
            if (manual) _tray.ShowBalloonTip(4000, "ASCII-Hintergrund", "Diese Fassung aktualisiert sich nicht selbst (Entwicklungs-Build).", ToolTipIcon.Info);
            Status("entwicklungs-build", false);
            return;
        }
        if (!manual && !_s.AutoUpdate) return;
        _updating = true;
        try
        {
            var r = await Updater.CheckAsync();
            if (r == null)
            {
                if (manual) _tray.ShowBalloonTip(4000, "ASCII-Hintergrund", $"Version {Updater.Current} ist aktuell.", ToolTipIcon.Info);
                Status($"aktuell, geprüft {DateTime.Now:HH:mm}", true);
                return;
            }
            Log.Write($"Neue Version {r.Version} gefunden, wird geladen");
            Status($"v{r.Version} wird geladen …", false);
            if (manual) _tray.ShowBalloonTip(4000, "ASCII-Hintergrund", $"Version {r.Version} wird geladen …", ToolTipIcon.Info);
            if (await Updater.InstallAsync(r) && !_exiting)
            {
                Updater.StartNewVersion(r.Version);
                ExitApp();
            }
            else
            {
                Status("update fehlgeschlagen", false);
                if (manual) _tray.ShowBalloonTip(4000, "ASCII-Hintergrund", "Update fehlgeschlagen, Details im Log.", ToolTipIcon.Warning);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Update prüfen", ex);   // kein Internet o. ä.: beim nächsten Mal wieder
            Status("github nicht erreichbar", false);
            if (manual) _tray.ShowBalloonTip(4000, "ASCII-Hintergrund", "GitHub nicht erreichbar.", ToolTipIcon.Warning);
        }
        finally { _updating = false; }
    }

    void Status(string text, bool ok)
    {
        _updText = text; _updOk = ok;
        View?.SetUpdateStatus(text, ok);
    }

    // ------------------------------------------------------------ Hintergrund

    void BuildWallpaper()
    {
        if (_exiting) return;
        try
        {
            var host = DesktopHost.Prepare();
            var created = new List<WallpaperWindow>();
            var specs = new List<TargetSpec>();
            foreach (var it in ScreenLayout.Compute(_s))
            {
                var w = new WallpaperWindow(host, it.Screen);
                created.Add(w);
                specs.Add(new TargetSpec(w.Handle, it.Device, it.Screen, it.Offset, it.Canvas, it.Seed, it.Scale));
                Log.Write($"  {it.Device}: {it.Screen.Width}×{it.Screen.Height}, Lage {it.Offset.X:F0}/{it.Offset.Y:F0} in {it.Canvas.X:F0}×{it.Canvas.Y:F0}, Zeichen ×{it.Scale:F2}");
            }
            Log.Write($"Desktop-Ebene: {host.Model}, {specs.Count} Fenster, {ScreenLayout.Describe()}");

            var old = _windows.ToList();
            _windows.Clear();
            _windows.AddRange(created);
            _renderer.SetTargets(specs, () => { foreach (var w in old) w.DestroyHandle(); });
        }
        catch (Exception ex) { Log.Error("Hintergrund einrichten", ex); }
    }

    void ScheduleRebuild()
    {
        _rebuild.Stop();
        _rebuild.Start();
    }

    void OnDisplayChanged(object? sender, EventArgs e) => _sync.BeginInvoke(ScheduleRebuild);

    void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        _sync.BeginInvoke(() =>
        {
            if (e.Reason == SessionSwitchReason.SessionLock) _locked = true;
            else if (e.Reason == SessionSwitchReason.SessionUnlock) _locked = false;
            Watch();
        });
    }

    /// <summary>Pausiert Bildschirme, auf denen ein Spiel/Video im Vollbild (oder ein maximiertes Fenster) läuft.</summary>
    void Watch()
    {
        var paused = new HashSet<string>();
        try
        {
            if (_s.PauseOnFullscreen && SHQueryUserNotificationState(out int state) == 0 && (state == 3 || state == 4))
                foreach (var s in Screen.AllScreens) paused.Add(s.DeviceName);

            IntPtr fg = GetForegroundWindow();
            if ((_s.PauseOnFullscreen || _s.PauseOnMaximized) && fg != IntPtr.Zero && IsWindowVisible(fg) && !DesktopHost.IsShell(fg))
            {
                var screen = Screen.FromHandle(fg);
                Rectangle r = Rectangle.Empty;
                if (DwmGetWindowAttribute(fg, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT rc, Marshal.SizeOf<RECT>()) == 0) r = rc.ToRectangle();
                else if (GetWindowRect(fg, out rc)) r = rc.ToRectangle();

                bool full = r.Contains(screen.Bounds);
                bool max = IsZoomed(fg);
                if ((full && _s.PauseOnFullscreen) || (max && _s.PauseOnMaximized)) paused.Add(screen.DeviceName);
            }
        }
        catch (Exception ex) { Log.Error("Vollbild-Prüfung", ex); }

        _renderer.SetPausedDevices(paused);
        _renderer.GlobalPause = _userPaused || _locked;
    }

    // ------------------------------------------------------------ Einstellungen

    void SettingsChanged()
    {
        _renderer.Apply(_s);
        UpdateMenu();
        View?.SyncFromSettings();
        _save.Stop();
        _save.Start();
        Watch();
    }

    void LayoutChanged()
    {
        SettingsChanged();
        _rebuild.Stop(); _rebuild.Start();   // kurz warten, damit ein gezogener Regler nicht bei jedem Schritt neu aufbaut
    }

    /// <summary>Eine .motiv-Datei auswählen, übernehmen und gleich anzeigen.</summary>
    void ImportMotif(IWin32Window? owner)
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Motiv importieren",
            Filter = $"Motiv (*{Motif.Extension})|*{Motif.Extension}",
        };
        if (dlg.ShowDialog(owner) != DialogResult.OK) return;
        try
        {
            var scene = Motif.Import(dlg.FileName);
            _s.Scene = scene.Id;
            _s.RandomScene = false;
            ScenesChanged();
        }
        catch (MotifException ex)
        {
            Log.Error("Motiv importieren", ex);
            MessageBox.Show(owner, ex.Message, "Motiv importieren", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    void RemoveMotif(IWin32Window? owner, int id)
    {
        var scene = Scenes.All.FirstOrDefault(x => x.Id == id && x.Imported);
        if (scene == null) return;
        var answer = MessageBox.Show(owner, $"{scene.Name} von diesem PC entfernen?\n\nMit der Motiv-Datei kannst du es jederzeit wieder importieren.",
            "Motiv entfernen", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.OK) return;
        try { Motif.Remove(id); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("Motiv entfernen", ex);
            MessageBox.Show(owner, "Das Motiv konnte nicht entfernt werden.", "Motiv entfernen", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (_s.Scene == id) _s.Scene = Scenes.All[0].Id;
        _s.RandomExclude = _s.RandomExclude.Where(x => x != id).ToArray();
        if (_s.RandomExclude.Length >= Scenes.All.Length) _s.RandomExclude = Array.Empty<int>();
        ScenesChanged();
    }

    void ScenesChanged()
    {
        FillScenes(_tray.ContextMenuStrip!);
        SettingsChanged();
    }

    void ShowSettings()
    {
        if (_exiting) return;
        if (_form == null || _form.IsDisposed)
        {
            _form = WebSettingsForm.Available
                ? new WebSettingsForm(_s, _icon, SettingsChanged, LayoutChanged, () => _ = CheckForUpdate(manual: true), ImportMotif, RemoveMotif, _renderer.RequestShot, _updText, _updOk)
                : new SettingsForm(_s, _icon, SettingsChanged, LayoutChanged);
            if (_form is WebSettingsForm web) web.QuitRequested += () => _sync.BeginInvoke(new Action(ExitApp));
            _form.FormClosed += (_, _) => { _form = null; _sync.BeginInvoke(async () => { await Task.Delay(3000); Memory.Trim(); }); };
        }
        if (_form.WindowState == FormWindowState.Minimized) _form.WindowState = FormWindowState.Normal;
        _form.Show();
        _form.Activate();
    }

    // ------------------------------------------------------------ Menü

    ContextMenuStrip BuildMenu()
    {
        var m = new ContextMenuStrip { Renderer = new ToolStripProfessionalRenderer(new DarkColors()), ShowImageMargin = false };
        m.ForeColor = Color.FromArgb(230, 232, 230);
        m.Items.Add(new ToolStripMenuItem("ASCII-Hintergrund") { Enabled = false });
        m.Items.Add(new ToolStripSeparator());
        FillScenes(m);
        m.Items.Add("Motiv importieren …", null, (_, _) => ImportMotif(null));
        m.Items.Add(new ToolStripSeparator());
        _pauseItem.Click += (_, _) => { _userPaused = !_userPaused; UpdateMenu(); Watch(); };
        m.Items.Add(_pauseItem);
        m.Items.Add("Einstellungen …", null, (_, _) => ShowSettings());
        m.Items.Add("Nach Updates suchen", null, (_, _) => _ = CheckForUpdate(manual: true));
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Beenden", null, (_, _) => ExitApp());
        m.Opening += (_, _) => UpdateMenu();
        UpdateMenu();
        return m;
    }

    /// <summary>Motive ins Menü setzen (nach den beiden ersten Zeilen); nach einem Import noch einmal.</summary>
    void FillScenes(ContextMenuStrip m)
    {
        foreach (var old in _sceneItems) { m.Items.Remove(old); old.Dispose(); }
        _sceneItems.Clear();
        foreach (var sc in Scenes.All)
        {
            var it = new ToolStripMenuItem(sc.Name);
            int id = sc.Id;
            it.Click += (_, _) => { _s.Scene = id; _s.RandomScene = false; SettingsChanged(); };
            m.Items.Insert(2 + _sceneItems.Count, it);
            _sceneItems.Add(it);
        }
    }

    void UpdateMenu()
    {
        for (int i = 0; i < _sceneItems.Count; i++)
        {
            bool on = Scenes.All[i].Id == _s.Scene;
            _sceneItems[i].Text = (on ? "●  " : "     ") + Scenes.All[i].Name;
            _sceneItems[i].Font = new Font(_sceneItems[i].Font, on ? FontStyle.Bold : FontStyle.Regular);
        }
        _pauseItem.Text = _userPaused ? "Fortsetzen" : "Pausieren";
        if (_tray == null) return;   // Menü wird gebaut, bevor das Symbol existiert
        _tray.Text = _userPaused ? "ASCII-Hintergrund (pausiert)" : $"ASCII-Hintergrund – {Scenes.Get(_s.Scene).Name}";
    }

    void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;
        _watch.Stop();
        _rebuild.Stop();
        _update.Stop();
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _showWait.Unregister(null);
        _form?.Close();
        _s.Save();

        _renderer.Dispose();
        foreach (var w in _windows) w.DestroyHandle();
        _windows.Clear();
        DesktopHost.Restore();

        _tray.Visible = false;
        _tray.Dispose();
        _msg.DestroyHandle();
        ExitThread();
    }

    /// <summary>Unsichtbares Fenster, das einen Neustart des Explorers bemerkt.</summary>
    sealed class MessageWindow : NativeWindow
    {
        readonly uint _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        readonly Action _onExplorerRestart;

        public MessageWindow(Action onExplorerRestart)
        {
            _onExplorerRestart = onExplorerRestart;
            CreateHandle(new CreateParams { Caption = "AsciiWallpaper.Nachrichten" });
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == (int)_taskbarCreated || m.Msg == WM_DISPLAYCHANGE) _onExplorerRestart();
            base.WndProc(ref m);
        }
    }

    sealed class DarkColors : ProfessionalColorTable
    {
        static readonly Color Bg = Color.FromArgb(28, 30, 31);
        static readonly Color Hi = Color.FromArgb(46, 74, 72);
        static readonly Color Line = Color.FromArgb(58, 62, 63);
        public override Color ToolStripDropDownBackground => Bg;
        public override Color ImageMarginGradientBegin => Bg;
        public override Color ImageMarginGradientMiddle => Bg;
        public override Color ImageMarginGradientEnd => Bg;
        public override Color MenuBorder => Line;
        public override Color MenuItemBorder => Hi;
        public override Color MenuItemSelected => Hi;
        public override Color MenuItemSelectedGradientBegin => Hi;
        public override Color MenuItemSelectedGradientEnd => Hi;
        public override Color SeparatorDark => Line;
        public override Color SeparatorLight => Line;
    }
}
