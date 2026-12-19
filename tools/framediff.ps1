# Mittlere Änderung zwischen aufeinanderfolgenden Probebildern (name_000.png, name_001.png, ...)
# framediff.ps1 ordner\name   -> eine Zahl je Bildpaar (gleichmäßig = flüssig, Ausreißer = Sprung)
param([string]$Prefix)
$src = @'
using System; using System.Drawing; using System.Drawing.Imaging; using System.Runtime.InteropServices;
public static class BildAenderung {
  static byte[] Load(string p) { var b = new Bitmap(p); var d = b.LockBits(new Rectangle(0,0,b.Width,b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb); var buf = new byte[d.Stride*b.Height]; Marshal.Copy(d.Scan0, buf, 0, buf.Length); b.UnlockBits(d); b.Dispose(); return buf; }
  public static double Diff(string a, string b) { var A = Load(a); var B = Load(b); double t=0; for (int i=0;i<A.Length;i++) t+=Math.Abs(A[i]-B[i]); return t/A.Length; }
}
'@
if (-not ('BildAenderung' -as [type])) { Add-Type -TypeDefinition $src -ReferencedAssemblies System.Drawing }
$files = Get-ChildItem "$($Prefix)_*.png" | Sort-Object Name
$r = for ($i = 0; $i -lt $files.Count - 1; $i++) { "{0:N2}" -f [BildAenderung]::Diff($files[$i].FullName, $files[$i + 1].FullName) }
$r -join "  "
