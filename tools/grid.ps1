# Mittlere Helligkeit (0..255) eines Bilds in Blöcken – zum Vergleich mit dem Vorbild
# grid.ps1 bild.png [blockbreite] [blockhöhe]
param([string]$Path, [int]$BW = 256, [int]$BH = 160)
$src = @'
using System; using System.Drawing; using System.Drawing.Imaging; using System.Runtime.InteropServices; using System.Text;
public static class HelligkeitsGitter {
  public static string Run(string path, int bw, int bh) {
    var bmp = new Bitmap(path);
    var d = bmp.LockBits(new Rectangle(0,0,bmp.Width,bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
    var buf = new byte[d.Stride*bmp.Height]; Marshal.Copy(d.Scan0, buf, 0, buf.Length); bmp.UnlockBits(d);
    var sb = new StringBuilder();
    for (int by=0; by+bh<=bmp.Height; by+=bh) {
      for (int bx=0; bx+bw<=bmp.Width; bx+=bw) {
        double s=0; for (int y=by;y<by+bh;y++) for (int x=bx;x<bx+bw;x++){int i=y*d.Stride+x*4; s+=0.11*buf[i]+0.59*buf[i+1]+0.30*buf[i+2];}
        sb.Append(((int)(s/(bw*bh))).ToString().PadLeft(4));
      }
      sb.AppendLine();
    }
    bmp.Dispose();
    return sb.ToString();
  }
}
'@
if (-not ('HelligkeitsGitter' -as [type])) { Add-Type -TypeDefinition $src -ReferencedAssemblies System.Drawing }
[HelligkeitsGitter]::Run((Resolve-Path $Path).Path, $BW, $BH)
