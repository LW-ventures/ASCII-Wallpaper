using System.Numerics;
using System.Text;
using static AsciiWallpaper.Native;

namespace AsciiWallpaper;

/// <summary>Findet die Ebene zwischen Hintergrundbild und Desktop-Symbolen.</summary>
internal static class DesktopHost
{
    public readonly record struct Host(IntPtr Parent, IntPtr InsertAfter, string Model);

    public static Host Prepare()
    {
        IntPtr progman = FindWindow("Progman", null);
        // Explorer anweisen, die WorkerW-Ebene hinter den Symbolen anzulegen
        SendMessageTimeout(progman, 0x052C, new IntPtr(0xD), new IntPtr(0x1), SMTO_NORMAL, 1000, out _);
        SendMessageTimeout(progman, 0x052C, IntPtr.Zero, IntPtr.Zero, SMTO_NORMAL, 1000, out _);

        // Windows 11 24H2 und neuer: Symbole (SHELLDLL_DefView) und WorkerW sind Kinder von Progman
        IntPtr defView = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        IntPtr innerWorker = FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
        if (defView != IntPtr.Zero && innerWorker != IntPtr.Zero)
            return new Host(progman, defView, "Progman (24H2)");

        // ältere Versionen: eigenes WorkerW-Fenster hinter dem Fenster mit den Symbolen
        IntPtr worker = IntPtr.Zero;
        EnumWindows((top, _) =>
        {
            if (FindWindowEx(top, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
                worker = FindWindowEx(IntPtr.Zero, top, "WorkerW", null);
            return true;
        }, IntPtr.Zero);
        if (worker != IntPtr.Zero)
            return new Host(worker, IntPtr.Zero, "WorkerW (klassisch)");

        return new Host(progman, defView, "Progman (Notlösung)");
    }

    /// <summary>Lässt Windows das normale Hintergrundbild neu zeichnen.</summary>
    public static void Restore()
    {
        try
        {
            var sb = new StringBuilder(1024);
            if (SystemParametersInfoGet(SPI_GETDESKWALLPAPER, (uint)sb.Capacity, sb, 0))
                SystemParametersInfoSet(SPI_SETDESKWALLPAPER, 0, sb.ToString(), 0);
            IntPtr progman = FindWindow("Progman", null);
            RedrawWindow(progman, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_ERASE | RDW_ALLCHILDREN | RDW_UPDATENOW);
        }
        catch (Exception ex) { Log.Error("Hintergrund wiederherstellen", ex); }
    }

    static readonly HashSet<string> ShellClasses = new(StringComparer.Ordinal)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland", "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow",
    };

    public static bool IsShell(IntPtr hwnd) => ShellClasses.Contains(ClassOf(hwnd));
}

/// <summary>Kindfenster hinter den Desktop-Symbolen; zeichnet nichts selbst, nimmt keine Eingaben an.</summary>
internal sealed class WallpaperWindow : NativeWindow
{
    public WallpaperWindow(DesktopHost.Host host, Rectangle screen)
    {
        var pt = new POINT { X = screen.X, Y = screen.Y };
        ScreenToClient(host.Parent, ref pt);
        CreateHandle(new CreateParams
        {
            Caption = "ASCII-Hintergrund",
            X = pt.X,
            Y = pt.Y,
            Width = screen.Width,
            Height = screen.Height,
            Parent = host.Parent,
            Style = WS_CHILD | WS_VISIBLE | WS_DISABLED | WS_CLIPSIBLINGS,
            ExStyle = WS_EX_NOACTIVATE,
        });
        if (host.InsertAfter != IntPtr.Zero)
            SetWindowPos(Handle, host.InsertAfter, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case WM_ERASEBKGND:
                m.Result = 1;
                return;
            case WM_PAINT:
                ValidateRect(m.HWnd, IntPtr.Zero);
                m.Result = IntPtr.Zero;
                return;
            case WM_NCHITTEST:
                m.Result = new IntPtr(HTTRANSPARENT);
                return;
        }
        base.WndProc(ref m);
    }
}

/// <summary>Ein Bildschirm mit seiner echten Größe. Key bleibt auch nach Neustart und Umstecken gleich.</summary>
internal sealed record MonitorInfo(string Key, string Device, Rectangle Bounds, bool Primary, double AutoInches, double ManualInches, int ShiftMm, int SideMm)
{
    /// <summary>Diagonale in Zoll; 0 = unbekannt.</summary>
    public double Inches => ManualInches > 0 ? ManualInches : AutoInches;
    public double Dpi => Inches > 0 ? Math.Sqrt((double)Bounds.Width * Bounds.Width + (double)Bounds.Height * Bounds.Height) / Inches : 0;

    public static List<MonitorInfo> All(AppSettings s) => Screen.AllScreens.Select(x =>
    {
        string key = KeyOf(x.DeviceName);
        s.MonitorTunes.TryGetValue(key, out var tune);
        return new MonitorInfo(key, x.DeviceName, x.Bounds, x.Primary, Measure(x.Bounds), tune?.Inches ?? 0, tune?.ShiftMm ?? 0, tune?.SideMm ?? 0);
    }).ToList();

    static string KeyOf(string device)
    {
        var dd = new DISPLAY_DEVICE { cb = System.Runtime.InteropServices.Marshal.SizeOf<DISPLAY_DEVICE>() };
        return EnumDisplayDevices(device, 0, ref dd, EDD_GET_DEVICE_INTERFACE_NAME) && !string.IsNullOrEmpty(dd.DeviceID) ? dd.DeviceID : device;
    }

    /// <summary>Diagonale, die der Bildschirm selbst meldet (0, wenn nichts oder Unsinn kommt).</summary>
    static double Measure(Rectangle b)
    {
        try
        {
            IntPtr mon = MonitorFromPoint(new POINT { X = b.X + b.Width / 2, Y = b.Y + b.Height / 2 }, MONITOR_DEFAULTTONEAREST);
            if (GetDpiForMonitor(mon, MDT_RAW_DPI, out uint dx, out uint dy) != 0 || dx == 0 || dy == 0) return 0;
            double w = b.Width / (double)dx, h = b.Height / (double)dy, inches = Math.Sqrt(w * w + h * h);
            return inches is >= 9 and <= 120 ? Math.Round(inches, 1) : 0;   // manche Fernseher und Beamer melden nur ein Seitenverhältnis
        }
        catch { return 0; }
    }
}

internal static class ScreenLayout
{
    /// <param name="Scale">Faktor für die Zeichengröße, damit Zeichen auf allen Bildschirmen gleich groß aussehen.</param>
    public sealed record Item(string Device, Rectangle Screen, Vector2 Offset, Vector2 Canvas, float Seed, float Scale = 1f);

    public static List<Item> Compute(AppSettings s)
    {
        if (s.RealSize && s.Monitors != MonitorMode.PrimaryOnly)
        {
            var mons = MonitorInfo.All(s);
            if (mons.Count > 1 && mons.All(m => m.Dpi > 0))
            {
                var input = mons.Select(m => new PhysicalLayout.In(m.Bounds, m.Dpi, m.Primary, m.ShiftMm, m.SideMm)).ToList();
                float[] scales = PhysicalLayout.Scales(input);
                if (s.Monitors == MonitorMode.PerMonitor)
                    return mons.Select((m, i) => new Item(m.Device, m.Bounds, Vector2.Zero, new Vector2(m.Bounds.Width, m.Bounds.Height), i * 7.31f, scales[i])).ToList();
                // Gleiche Dichte und nichts verschoben: die Pixel-Aufteilung unten stimmt schon genau
                bool[] stacked = PhysicalLayout.Stacked(mons.Select(m => m.Bounds).ToList(), mons.Select(m => m.Primary).ToList());
                bool moved = mons.Where((m, i) => !m.Primary && (stacked[i] ? m.SideMm != 0 || s.BezelGap > 0 : m.ShiftMm != 0)).Any();
                if (scales.Any(x => x != 1f) || moved)
                {
                    var o = PhysicalLayout.Span(input, Math.Max(0, s.BezelGap));
                    return mons.Select((m, i) => new Item(m.Device, m.Bounds, o[i].Offset, o[i].Canvas, 0f, o[i].Scale)).ToList();
                }
            }
        }
        return ComputePixels(s.Monitors, s.BezelGap);
    }

    /// <summary>Aufteilung nur nach Pixeln, so wie Windows die Bildschirme anordnet.</summary>
    static List<Item> ComputePixels(MonitorMode mode, int gap)
    {
        Screen[] screens = mode == MonitorMode.PrimaryOnly && Screen.PrimaryScreen != null
            ? new[] { Screen.PrimaryScreen }
            : Screen.AllScreens;

        var list = new List<Item>();
        if (mode == MonitorMode.Span)
        {
            Rectangle all = screens[0].Bounds;
            foreach (var s in screens) all = Rectangle.Union(all, s.Bounds);
            // Lücke zwischen den Bildschirmen: jeder Bildschirm rückt um so viele Lücken nach rechts,
            // wie Bildschirme ganz links von ihm stehen. Das Bild läuft dann "hinter dem Rahmen" weiter.
            gap = Math.Max(0, gap);
            int Left(Screen s) => screens.Count(o => o.Bounds.Right <= s.Bounds.Left);
            int cols = screens.Max(Left);
            foreach (var s in screens)
                list.Add(new Item(s.DeviceName, s.Bounds,
                    new Vector2(s.Bounds.X - all.X + Left(s) * gap, s.Bounds.Y - all.Y),
                    new Vector2(all.Width + cols * gap, all.Height), 0f));
        }
        else
        {
            int i = 0;
            foreach (var s in screens)
                list.Add(new Item(s.DeviceName, s.Bounds, Vector2.Zero, new Vector2(s.Bounds.Width, s.Bounds.Height), i++ * 7.31f));
        }
        return list;
    }

    public static string Describe()
    {
        var screens = Screen.AllScreens;
        Rectangle all = screens[0].Bounds;
        foreach (var s in screens) all = Rectangle.Union(all, s.Bounds);
        string sizes = string.Join(" + ", screens.Select(s => $"{s.Bounds.Width}×{s.Bounds.Height}"));
        string count = screens.Length == 1 ? "1 Bildschirm" : $"{screens.Length} Bildschirme";
        return $"{count} erkannt: {sizes}  ·  Gesamtfläche {all.Width}×{all.Height}";
    }
}
