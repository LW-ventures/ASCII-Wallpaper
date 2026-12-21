using System.Runtime.InteropServices;

namespace AsciiWallpaper;

/// <summary>
/// Gibt Arbeitsspeicher an Windows zurück, den die App gerade nicht anfasst
/// (z. B. die Treiber-Kopie des Videos nach dem Hochladen auf die Grafikkarte).
/// Windows holt Seiten bei Bedarf von selbst zurück, es geht also nichts verloren.
/// </summary>
internal static class Memory
{
    [DllImport("kernel32.dll")]
    static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);

    public static void Trim()
    {
        try
        {
            GC.Collect(2, GCCollectionMode.Aggressive, true, true);
            GC.WaitForPendingFinalizers();
            SetProcessWorkingSetSize(System.Diagnostics.Process.GetCurrentProcess().Handle, -1, -1);
        }
        catch { }
    }
}
