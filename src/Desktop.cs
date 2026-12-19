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

internal static class ScreenLayout
{
    public sealed record Item(string Device, Rectangle Screen, Vector2 Offset, Vector2 Canvas, float Seed);

    public static List<Item> Compute(MonitorMode mode, int gap = 0)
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
