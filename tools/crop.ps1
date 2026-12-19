param($src, $dst, [int]$x, [int]$y, [int]$w, [int]$h)
Add-Type -AssemblyName System.Drawing
$i = [System.Drawing.Bitmap]::FromFile($src)
$c = $i.Clone([System.Drawing.Rectangle]::new($x,$y,$w,$h), $i.PixelFormat)
$c.Save($dst, [System.Drawing.Imaging.ImageFormat]::Png); $c.Dispose(); $i.Dispose()
