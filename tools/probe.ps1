# Probelauf der fertigen .exe: Shader übersetzen, ein Motiv importieren, Einstellungsfenster zeichnen.
# Das Motiv besteht nur aus Platzhalter-Flächen; echte Motiv-Dateien gehören nicht ins Repo.
param([Parameter(Mandatory)][string]$Exe, [string]$Out = 'probe')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing, System.IO.Compression, System.IO.Compression.FileSystem
$Exe = (Resolve-Path $Exe).Path
New-Item -ItemType Directory -Force $Out | Out-Null
$Out = (Resolve-Path $Out).Path
$tmp = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid()); New-Item -ItemType Directory $tmp | Out-Null

function Fill($g, $a, $r, $gr, $b, $x, $y, $w, $h) {
    $br = [Drawing.SolidBrush]::new([Drawing.Color]::FromArgb($a, $r, $gr, $b)); $g.FillRectangle($br, $x, $y, $w, $h); $br.Dispose()
}
function Bild($w, $h, $file, [scriptblock]$draw) {
    $bmp = [Drawing.Bitmap]::new($w, $h, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($bmp); $g.CompositingMode = 'SourceCopy'
    & $draw $g
    $g.Dispose(); $bmp.Save((Join-Path $tmp $file)); $bmp.Dispose()
}
Bild 4096 2048 'grund.png' {
    param($g)
    for ($y = 0; $y -lt 1362; $y += 8) { $k = $y / 1362; Fill $g 255 ([int](200 * $k)) ([int](40 + 50 * $k)) ([int](110 - 50 * $k)) 0 $y 4096 8 }
    Fill $g 128 60 60 70 0 1362 4096 686          # Straße
    Fill $g 64 40 40 50 800 1520 650 280          # Auto
}
Bild 2048 1024 'teile.png' {
    param($g)
    Fill $g 255 10 12 14 100 150 650 130          # Jet
    Fill $g 200 150 180 200 700 610 500 110       # Jetflamme (Farbe schon mit Alpha verrechnet)
    Fill $g 200 20 140 200 1600 30 230 110        # Auspuffflammen
}
Bild 1280 360 'vorschau.png' { param($g) Fill $g 255 30 60 120 0 0 1280 360; Fill $g 255 200 220 255 300 160 260 50 }
$v = [Drawing.Image]::FromFile((Join-Path $tmp 'vorschau.png')); $v.Save((Join-Path $tmp 'vorschau.jpg'), [Drawing.Imaging.ImageFormat]::Jpeg); $v.Dispose()
'{"format":1,"szene":5}' | Set-Content (Join-Path $tmp 'motiv.json') -Encoding utf8NoBOM
function Packen($file, $names) {
    if (Test-Path $file) { Remove-Item $file }
    $zip = [IO.Compression.ZipFile]::Open($file, 'Create')
    foreach ($f in $names) { [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $tmp $f), $f) }
    $zip.Dispose()
}
$alle = 'motiv.json', 'grund.png', 'teile.png', 'vorschau.jpg'
$motiv = Join-Path $Out 'platzhalter.motiv'
Packen $motiv $alle

# Motiv mit eigener Bewegung (Format 2): Streifen, Grundbild und ein wanderndes Teil
'{"format":2,"szene":900,"name":"Probe <b>& eigene</b>","zeichen":[".:~+ox",".:~+*ox%#08@"],"uhr":{"x":70,"y":20,"tag":7,"zeit":14}}' | Set-Content (Join-Path $tmp 'motiv.json') -Encoding utf8NoBOM
@'
void Scene(float2 p, float2 cell, out float3 col, out float glyph)
{
    float2 q = p / float2(CanvasSize.x / CanvasSize.y, 1.0);
    float3 c = q.x < 0.5 ? BaseTex.SampleLevel(Lin, q, 3.0).rgb : float3(0.1, 0.3, 0.6) * (0.6 + 0.4 * sin(q.y * 40.0 + Time));
    float4 t = PartsTex.SampleLevel(Lin, frac(q + float2(Time * 0.05, 0.0)), 2.0);
    c = c * (1.0 - t.a) + t.rgb + 0.1 * fbm(p * 8.0);
    glyph = pick(q.x < 0.5 ? RAMP1 : RAMP0, dot(c, 0.333) * 1.6);
    col = c * 1.6;
}
'@ | Set-Content (Join-Path $tmp 'szene.hlsl') -Encoding utf8NoBOM
$eigen = Join-Path $Out 'eigene-bewegung.motiv'
Packen $eigen ($alle + 'szene.hlsl')
'void Scene(float2 p, float2 cell, out float3 col, out float glyph) { col = gibtEsNicht; glyph = 0; }' | Set-Content (Join-Path $tmp 'szene.hlsl')
Packen (Join-Path $tmp 'fehler.motiv') ($alle + 'szene.hlsl')
'{"format":3,"szene":901}' | Set-Content (Join-Path $tmp 'motiv.json') -Encoding utf8NoBOM
Packen (Join-Path $tmp 'zukunft.motiv') $alle

$ordner = Join-Path $env:LOCALAPPDATA 'AsciiWallpaper\Motive'
if ((Test-Path "$ordner\5.motiv") -or (Test-Path "$ordner\900.motiv")) { throw 'Hier ist schon ein Motiv importiert, der Probelauf würde es ersetzen.' }
$script:bad = 0
function Run($name, $want, [string[]]$a) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $p = Start-Process $Exe -ArgumentList ($a | ForEach-Object { '"' + $_ + '"' }) -PassThru
    if (-not $p.WaitForExit(120000)) { $p.Kill(); $code = 'hängt' } else { $code = $p.ExitCode }
    $ok = $code -eq $want
    if (-not $ok) { $script:bad++ }
    '{0}  {1} (Code {2}, {3:F1} s)' -f ($(if ($ok) { 'ok    ' } else { 'FEHLER' })), $name, $code, $sw.Elapsed.TotalSeconds
    Get-ChildItem $Out -Filter '*.error.txt' | ForEach-Object { Get-Content $_; Remove-Item $_ }
}

Run 'Zeichensatz' 0 '--atlas', "$Out\zeichen.png", '5', '5', '6', '8', '9', '10', '13', '16', '21'
Run 'Koi-Teich' 0 '--snapshot', "$Out\koi.png", '--scene', '3', '--size', '1280x720'
Run 'Afterburner, ein Bildschirm' 0 '--snapshot', "$Out\einzeln.png", '--scene', '5', '--motiv', $motiv, '--size', '1920x1080', '--cell', '8', '--time', '2.2'
Run 'Afterburner, übereinander' 0 '--snapshot', "$Out\ueber.png", '--scene', '5', '--motiv', $motiv, '--size', '1920x1834', '--cell', '8', '--time', '2.2'
Run 'Afterburner, nebeneinander rechts' 0 '--snapshot', "$Out\rechts.png", '--scene', '5', '--motiv', $motiv, '--size', '1920x1080', '--canvas', '3840x1080', '--offset', '1920,0', '--cell', '8', '--time', '2.2'
Run 'Fenster ohne Motiv' 0 '--settings-shot-web', "$Out\fenster-ohne.png"
Set-Content (Join-Path $tmp 'kaputt.motiv') 'das ist kein Motiv'
Run 'kaputte Datei wird abgelehnt' 1 '--import-motif', (Join-Path $tmp 'kaputt.motiv')
Run 'fehlerhafte Bewegung wird abgelehnt' 1 '--import-motif', (Join-Path $tmp 'fehler.motiv')
Run 'neueres Format wird abgelehnt' 1 '--import-motif', (Join-Path $tmp 'zukunft.motiv')
Run 'eigene Bewegung aus der Datei' 0 '--snapshot', "$Out\eigen.png", '--motiv', $eigen, '--size', '1920x1080', '--cell', '8', '--time', '2.2'

# Uhr: Lage und Größe aus der Motiv-Datei, eigene Werte und Schriften über eine JSON-Datei
$gross = '--motiv', $eigen, '--size', '1920x1080', '--cell', '8', '--time', '2.2'
function Uhr($datei, $werte) { $werte | ConvertTo-Json | Set-Content (Join-Path $tmp $datei) -Encoding utf8NoBOM; Join-Path $tmp $datei }
Run 'Uhr aus der Motiv-Datei' 0 (@('--snapshot', "$Out\uhr.png", '--uhr', '2026-12-23T14:32') + $gross)
Run 'Uhr schwarz, Englisch, am Rand' 0 (@('--snapshot', "$Out\uhr-schwarz.png", '--uhr', '2026-12-23T20:08', '--uhr-werte', (Uhr 'a.json' @{ Black = $true; English = $true; X = 100; Y = 100; DaySize = 14; TimeSize = 28; DaySpacing = 2 })) + $gross)
Run 'Uhr zu breit wird verkleinert' 0 (@('--snapshot', "$Out\uhr-breit.png", '--uhr', '2026-12-24T23:59', '--uhr-werte', (Uhr 'b.json' @{ DaySize = 60; TimeSize = 60; DaySpacing = 20 })) + $gross)
Run 'Uhr auf dem rechten von zwei Bildschirmen' 0 @('--snapshot', "$Out\uhr-rechts.png", '--uhr', '2026-12-23T14:32', '--motiv', $eigen, '--size', '1920x1080', '--canvas', '3840x1080', '--offset', '1920,0', '--cell', '8', '--time', '2.2')
$clips = Join-Path (Split-Path $PSScriptRoot) 'assets'
foreach ($m in @(0, 'brandung'), @(4, 'miami-vice'), @(6, 'top-gun')) {
    Run "Uhr bei $($m[1])" 0 '--snapshot', "$Out\uhr-$($m[1]).png", '--scene', "$($m[0])", '--video', "$clips\$($m[1]).mp4", '--size', '1920x1080', '--cell', '6', '--time', '4', '--uhr', '2026-12-23T14:32'
}
Run 'Uhr bei Afterburner' 0 '--snapshot', "$Out\uhr-afterburner.png", '--motiv', $motiv, '--size', '1920x1080', '--cell', '6', '--time', '2.2', '--uhr', '2026-12-23T14:32'
Copy-Item "$env:WINDIR\Fonts\georgiab.ttf" (Join-Path $tmp 'probe.ttf')
Run 'Schrift importieren' 0 '--import-font', (Join-Path $tmp 'probe.ttf')
Run 'Uhr mit importierter Schrift' 0 (@('--snapshot', "$Out\uhr-schrift.png", '--uhr', '2026-12-23T14:32', '--uhr-werte', (Uhr 'c.json' @{ DayFont = 'datei:probe.ttf'; TimeFont = 'datei:probe.ttf'; DaySize = 12; TimeSize = 20; Opacity = 70 })) + $gross)
Set-Content (Join-Path $tmp 'kaputt.ttf') 'das ist keine Schrift'
Run 'kaputte Schrift wird abgelehnt' 1 '--import-font', (Join-Path $tmp 'kaputt.ttf')
Remove-Item (Join-Path $env:LOCALAPPDATA 'AsciiWallpaper\Schriften\probe.ttf') -ErrorAction SilentlyContinue
Run 'Uhr mit fehlender Schrift' 0 (@('--snapshot', "$Out\uhr-ohne-schrift.png", '--uhr', '2026-12-23T14:32', '--uhr-werte', (Join-Path $tmp 'c.json')) + $gross)
Run 'Import eigene Bewegung' 0 '--import-motif', $eigen
Run 'eigene Bewegung nach dem Import' 0 '--snapshot', "$Out\eigen-importiert.png", '--scene', '900', '--size', '1920x1080', '--cell', '8', '--time', '2.2'
Run 'laufende Uhr, auch bei Pause' 0 '--uhr-lauf', $Out, '900'
if (Test-Path "$Out\uhr-lauf.txt") { Get-Content "$Out\uhr-lauf.txt" }
Run 'Fenster: Uhr' 0 '--settings-shot-web', "$Out\fenster-uhr.png", 'terminal', 'uhr', '900'
Run 'Fenster: Uhr (Windows-Look)' 0 '--settings-shot-web', "$Out\fenster-uhr-windows.png", 'windows', 'uhr', '900'
Run 'Import' 0 '--import-motif', $motiv
Run 'Afterburner nach dem Import' 0 '--snapshot', "$Out\importiert.png", '--scene', '5', '--size', '1920x1080', '--cell', '8', '--time', '2.2'
Run 'Fenster mit Motiv' 0 '--settings-shot-web', "$Out\fenster-terminal.png"
Run 'Fenster mit Motiv (Windows-Look)' 0 '--settings-shot-web', "$Out\fenster-windows.png", 'windows'
Run 'altes Fenster' 0 '--settings-shot', "$Out\fenster-alt.png"
# Nicht über die Prüfsumme: Windows zeichnet einzelne Zeichen nicht bei jedem Start auf den Bildpunkt gleich
function Gleich($name, $eins, $zwei) {
    $a = [Drawing.Bitmap]::new("$Out\$eins"); $b = [Drawing.Bitmap]::new("$Out\$zwei"); $anders = 0; $hell = 0
    for ($y = 1; $y -lt $a.Height; $y += 5) { for ($x = 1; $x -lt $a.Width; $x += 7) {
        $p = $a.GetPixel($x, $y); $q = $b.GetPixel($x, $y)
        if ($p.R + $p.G + $p.B -gt 60) { $hell++ }
        if ([Math]::Max([Math]::Max([Math]::Abs($p.R - $q.R), [Math]::Abs($p.G - $q.G)), [Math]::Abs($p.B - $q.B)) -gt 24) { $anders++ }
    } }
    $a.Dispose(); $b.Dispose()
    if ($anders -or -not $hell) { $script:bad++; "FEHLER  $($name): importiert sieht anders aus als die Datei ($anders Punkte) oder leer ($hell hell)" } else { "ok      $($name): importiert sieht aus wie die Datei" }
}
Gleich 'Afterburner' 'einzeln.png' 'importiert.png'
Gleich 'eigene Bewegung' 'eigen.png' 'eigen-importiert.png'
Remove-Item "$ordner\5.motiv", "$ordner\900.motiv" -ErrorAction SilentlyContinue
$log = Join-Path $env:LOCALAPPDATA 'AsciiWallpaper\AsciiWallpaper.log'
if (Test-Path $log) { '--- Log'; Get-Content $log }
if ($script:bad) { throw "$script:bad Prüfungen fehlgeschlagen" }
