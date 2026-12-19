# Zeigt die Fenster der Desktop-Ebene (Progman) in Stapel-Reihenfolge – zur Fehlersuche.
Add-Type -TypeDefinition @'
using System; using System.Text; using System.Runtime.InteropServices; using System.Collections.Generic;
public static class DeskTree {
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(string c, string n);
  [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder sb, int n);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder sb, int n);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  public struct RECT { public int L, T, R, B; }
  public static string Describe(IntPtr c) {
    var sb = new StringBuilder(256); GetClassName(c, sb, 256); var tb = new StringBuilder(256); GetWindowText(c, tb, 256);
    RECT r; GetWindowRect(c, out r); uint pid; GetWindowThreadProcessId(c, out pid);
    return string.Format("{0,-26} '{1}' pid={2} sichtbar={3} [{4},{5} {6}x{7}]", sb, tb, pid, IsWindowVisible(c), r.L, r.T, r.R - r.L, r.B - r.T);
  }
  public static List<string> Children(IntPtr parent) {
    var list = new List<string>(); IntPtr c = GetWindow(parent, 5);
    while (c != IntPtr.Zero) { list.Add(Describe(c)); c = GetWindow(c, 2); }
    return list;
  }
}
'@
$pm = [DeskTree]::FindWindow("Progman", $null)
"Progman: " + [DeskTree]::Describe($pm)
"Kinder von Progman (oben nach unten):"
[DeskTree]::Children($pm) | ForEach-Object { "  $_" }
