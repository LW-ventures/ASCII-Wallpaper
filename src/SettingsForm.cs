namespace AsciiWallpaper;

internal sealed class SettingsForm : Form, ISettingsWindow
{
    static readonly int[] FpsValues = { 24, 30, 60 };
    static readonly Color Muted = Color.FromArgb(150, 158, 156);
    static readonly Color Accent = Color.FromArgb(92, 214, 196);

    readonly AppSettings _s;
    readonly Action _changed, _layoutChanged;

    readonly ComboBox _scene = MakeCombo();
    readonly ComboBox _mode = MakeCombo();
    readonly ComboBox _fps = MakeCombo();
    readonly TrackBar _cell = MakeTrack(5, 32);
    readonly TrackBar _speed = MakeTrack(25, 200);
    readonly TrackBar _bright = MakeTrack(40, 160);
    readonly TrackBar _glow = MakeTrack(0, 200);
    readonly TrackBar _gap = MakeTrack(0, 300);
    readonly TrackBar _pan = MakeTrack(0, 200);
    readonly Label _panVal = MakeValue();
    readonly CheckBox _dock = MakeCheck("Holzsteg für die Desktop-Symbole (nur Koi-Teich)");
    readonly TrackBar _dockX = MakeTrack(0, 100), _dockY = MakeTrack(0, 100), _dockW = MakeTrack(5, 100), _dockH = MakeTrack(5, 100);
    readonly Label _dockXVal = MakeValue(), _dockYVal = MakeValue(), _dockWVal = MakeValue(), _dockHVal = MakeValue();
    readonly Label _gapVal = MakeValue();
    readonly Label _cellVal = MakeValue(), _speedVal = MakeValue(), _brightVal = MakeValue(), _glowVal = MakeValue();
    readonly Label _monitors = new() { AutoSize = true, ForeColor = Muted, Margin = new Padding(3, 0, 3, 10) };
    readonly CheckBox _real = MakeCheck("Unterschiedlich große Bildschirme ausgleichen");
    readonly CheckBox _autostart = MakeCheck("Mit Windows starten");
    readonly CheckBox _pauseFull = MakeCheck("Pausieren, solange ein Spiel oder Video im Vollbild läuft");
    readonly CheckBox _pauseMax = MakeCheck("Auch pausieren, wenn ein Fenster maximiert ist");
    readonly CheckBox _autoUpdate = MakeCheck("Neue Versionen automatisch installieren (von GitHub)");
    bool _loading;

    public SettingsForm(AppSettings s, Icon icon, Action changed, Action layoutChanged)
    {
        _s = s;
        _changed = changed;
        _layoutChanged = layoutChanged;

        Text = "ASCII-Hintergrund";
        Icon = icon;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        Font = new Font("Segoe UI", 10f);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(22, 18, 22, 18);

        _mode.Items.AddRange(new object[] { "Über alle Bildschirme spannen", "Jeder Bildschirm ein eigenes Bild", "Nur Hauptbildschirm" });
        foreach (int f in FpsValues) _fps.Items.Add($"{f} Bilder pro Sekunde");

        var t = new TableLayoutPanel
        {
            ColumnCount = 3,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
        };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 320));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 64));

        var title = new Label
        {
            Text = "ASCII-Hintergrund",
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 15f),
            ForeColor = Accent,
            Margin = new Padding(0, 0, 0, 2),
        };
        var subtitle = new Label
        {
            Text = "Änderungen werden sofort auf dem Desktop übernommen.",
            AutoSize = true,
            ForeColor = Muted,
            Margin = new Padding(2, 0, 0, 16),
        };
        AddSpan(t, title);
        AddSpan(t, subtitle);

        AddRow(t, "Motiv", _scene);
        AddRow(t, "Bildschirme", _mode);
        t.Controls.Add(new Label(), 0, t.RowCount);
        t.Controls.Add(_monitors, 1, t.RowCount);
        t.SetColumnSpan(_monitors, 2);
        t.RowCount++;
        AddSpan(t, _real);
        AddRow(t, "Abstand", _gap, _gapVal);
        t.Controls.Add(new Label(), 0, t.RowCount);
        var gapHint = new Label { AutoSize = true, ForeColor = Muted, Margin = new Padding(3, 0, 3, 10), Text = "Breite der Rahmen zwischen den Bildschirmen (nur beim Spannen).\nBei 27\" QHD sind 2 cm etwa 85 px." };
        t.Controls.Add(gapHint, 1, t.RowCount);
        t.SetColumnSpan(gapHint, 2);
        t.RowCount++;
        AddRow(t, "Zeichengröße", _cell, _cellVal);
        AddRow(t, "Tempo", _speed, _speedVal);
        AddRow(t, "Schwenken", _pan, _panVal);
        AddSpan(t, _dock);
        AddRow(t, "Steg links/rechts", _dockX, _dockXVal);
        AddRow(t, "Steg oben/unten", _dockY, _dockYVal);
        AddRow(t, "Steg-Breite", _dockW, _dockWVal);
        AddRow(t, "Steg-Höhe", _dockH, _dockHVal);
        AddRow(t, "Helligkeit", _bright, _brightVal);
        AddRow(t, "Leuchten", _glow, _glowVal);
        AddRow(t, "Bildrate", _fps);

        var spacer = new Label { Height = 8, AutoSize = false };
        AddSpan(t, spacer);
        AddSpan(t, _autostart);
        AddSpan(t, _pauseFull);
        AddSpan(t, _pauseMax);
        AddSpan(t, _autoUpdate);

        var close = MakeButton("Schließen");
        close.Click += (_, _) => Close();
        var reset = MakeButton("Zurücksetzen");
        reset.Click += (_, _) => ResetAll();
        var buttons = new TableLayoutPanel
        {
            ColumnCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 18, 0, 0),
        };
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        reset.Anchor = AnchorStyles.Left;
        close.Anchor = AnchorStyles.Right;
        buttons.Controls.Add(reset, 0, 0);
        buttons.Controls.Add(close, 1, 0);
        AddSpan(t, buttons);        CancelButton = close;

        Controls.Add(t);

        SyncFromSettings();
        RefreshMonitors();

        _scene.SelectedIndexChanged += (_, _) => Change(() =>
        {
            _s.RandomScene = _scene.SelectedIndex >= Scenes.All.Length;
            if (!_s.RandomScene) _s.Scene = Scenes.All[_scene.SelectedIndex].Id;
        });
        _pan.ValueChanged += (_, _) => Change(() => _s.PanPercent = _pan.Value);
        _dock.CheckedChanged += (_, _) => Change(() => _s.Dock = _dock.Checked);
        _dockX.ValueChanged += (_, _) => Change(() => _s.DockX = _dockX.Value);
        _dockY.ValueChanged += (_, _) => Change(() => _s.DockY = _dockY.Value);
        _dockW.ValueChanged += (_, _) => Change(() => _s.DockW = _dockW.Value);
        _dockH.ValueChanged += (_, _) => Change(() => _s.DockH = _dockH.Value);
        _mode.SelectedIndexChanged += (_, _) => Change(() => _s.Monitors = (MonitorMode)_mode.SelectedIndex, layout: true);
        _real.CheckedChanged += (_, _) => Change(() => _s.RealSize = _real.Checked, layout: true);
        _fps.SelectedIndexChanged += (_, _) => Change(() => _s.Fps = FpsValues[Math.Max(0, _fps.SelectedIndex)]);
        _gap.ValueChanged += (_, _) => Change(() => _s.BezelGap = _gap.Value, layout: true);
        _cell.ValueChanged += (_, _) => Change(() => _s.CellHeight = _cell.Value);
        _speed.ValueChanged += (_, _) => Change(() => _s.SpeedPercent = _speed.Value);
        _bright.ValueChanged += (_, _) => Change(() => _s.BrightnessPercent = _bright.Value);
        _glow.ValueChanged += (_, _) => Change(() => _s.GlowPercent = _glow.Value);
        _pauseFull.CheckedChanged += (_, _) => Change(() => _s.PauseOnFullscreen = _pauseFull.Checked);
        _pauseMax.CheckedChanged += (_, _) => Change(() => _s.PauseOnMaximized = _pauseMax.Checked);
        _autoUpdate.CheckedChanged += (_, _) => Change(() => _s.AutoUpdate = _autoUpdate.Checked);
        _autostart.CheckedChanged += (_, _) =>
        {
            if (_loading) return;
            try { Autostart.Set(_autostart.Checked); }
            catch (Exception ex) { Log.Error("Autostart", ex); MessageBox.Show(this, "Autostart konnte nicht geändert werden.", Text); }
        };
    }

    void Change(Action apply, bool layout = false)
    {
        if (_loading) return;
        apply();
        UpdateValueLabels();
        if (layout) _layoutChanged(); else _changed();
    }

    void ResetAll()
    {
        var answer = MessageBox.Show(this,
            "Alle Einstellungen auf den Anfangszustand zurücksetzen?\n\nMotiv, Bildschirme, Abstand, Zeichengröße, Tempo, Schwenken, Steg, Helligkeit, Leuchten, Bildrate und Pausieren. \"Mit Windows starten\" bleibt, wie es ist.",
            Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.OK) return;
        _s.ResetToDefaults();
        SyncFromSettings();
        _layoutChanged();      // Bildschirm-Aufteilung kann sich geändert haben; übernimmt auch alles andere
    }

    public void SyncFromSettings()
    {
        _loading = true;
        if (_scene.Items.Count != Scenes.All.Length + 1)      // auch nach einem Import oder Entfernen
        {
            _scene.Items.Clear();
            foreach (var sc in Scenes.All) _scene.Items.Add(sc.Name);
            _scene.Items.Add("Zufällig bei jedem Start");
        }
        _scene.SelectedIndex = _s.RandomScene ? Scenes.All.Length : Math.Max(0, Array.FindIndex(Scenes.All, x => x.Id == _s.Scene));
        _pan.Value = Math.Clamp(_s.PanPercent, _pan.Minimum, _pan.Maximum);
        _dock.Checked = _s.Dock;
        _dockX.Value = Math.Clamp(_s.DockX, 0, 100); _dockY.Value = Math.Clamp(_s.DockY, 0, 100);
        _dockW.Value = Math.Clamp(_s.DockW, 5, 100); _dockH.Value = Math.Clamp(_s.DockH, 5, 100);
        _mode.SelectedIndex = Math.Clamp((int)_s.Monitors, 0, _mode.Items.Count - 1);
        _real.Checked = _s.RealSize;
        int fi = Array.IndexOf(FpsValues, _s.Fps);
        _fps.SelectedIndex = fi < 0 ? 1 : fi;
        _cell.Value = Math.Clamp(_s.CellHeight, _cell.Minimum, _cell.Maximum);
        _gap.Value = Math.Clamp(_s.BezelGap, _gap.Minimum, _gap.Maximum);
        _speed.Value = Math.Clamp(_s.SpeedPercent, _speed.Minimum, _speed.Maximum);
        _bright.Value = Math.Clamp(_s.BrightnessPercent, _bright.Minimum, _bright.Maximum);
        _glow.Value = Math.Clamp(_s.GlowPercent, _glow.Minimum, _glow.Maximum);
        _pauseFull.Checked = _s.PauseOnFullscreen;
        _pauseMax.Checked = _s.PauseOnMaximized;
        _autoUpdate.Checked = _s.AutoUpdate;
        try { _autostart.Checked = Autostart.IsEnabled; } catch { }
        UpdateValueLabels();
        _loading = false;
    }

    public void RefreshMonitors() => _monitors.Text = ScreenLayout.Describe();

    public void SetUpdateStatus(string text, bool ok) { }

    void UpdateValueLabels()
    {
        _cellVal.Text = $"{_cell.Value} px";
        _gapVal.Text = $"{_gap.Value} px";
        _gap.Enabled = _mode.SelectedIndex == 0;
        _speedVal.Text = $"{_speed.Value} %";
        foreach (var (tb, lb) in new[] { (_dockX, _dockXVal), (_dockY, _dockYVal), (_dockW, _dockWVal), (_dockH, _dockHVal) })
        {
            lb.Text = $"{tb.Value} %";
            tb.Enabled = _dock.Checked;
        }
        _panVal.Text = _pan.Value == 0 ? "aus" : $"{_pan.Value} %";
        _brightVal.Text = $"{_bright.Value} %";
        _glowVal.Text = $"{_glow.Value} %";
    }

    // ------------------------------------------------------------ Bausteine

    static void AddRow(TableLayoutPanel t, string label, Control c, Control? extra = null)
    {
        var l = new Label
        {
            Text = label,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 6, 18, 6),
        };
        t.Controls.Add(l, 0, t.RowCount);
        t.Controls.Add(c, 1, t.RowCount);
        if (extra != null) t.Controls.Add(extra, 2, t.RowCount);
        else t.SetColumnSpan(c, 2);
        t.RowCount++;
    }

    static void AddSpan(TableLayoutPanel t, Control c)
    {
        t.Controls.Add(c, 0, t.RowCount);
        t.SetColumnSpan(c, 3);
        t.RowCount++;
    }

    static ComboBox MakeCombo() => new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList,
        Dock = DockStyle.Fill,
        Margin = new Padding(3, 5, 3, 5),
    };

    static TrackBar MakeTrack(int min, int max) => new()
    {
        Minimum = min,
        Maximum = max,
        TickStyle = TickStyle.None,
        Dock = DockStyle.Fill,
        AutoSize = false,
        Height = 30,
        SmallChange = 1,
        LargeChange = Math.Max(1, (max - min) / 10),
    };

    static Button MakeButton(string text)
    {
        var b = new Button
        {
            Text = text,
            AutoSize = true,
            Padding = new Padding(14, 3, 14, 3),
            Margin = new Padding(0),
            FlatStyle = FlatStyle.Flat,
        };
        b.FlatAppearance.BorderColor = Color.FromArgb(70, 76, 76);
        return b;
    }

    static Label MakeValue() => new()
    {
        AutoSize = true,
        Anchor = AnchorStyles.Left,
        ForeColor = Muted,
    };

    static CheckBox MakeCheck(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Margin = new Padding(0, 4, 0, 4),
    };
}
