# Baut die App als einzelne .exe und legt sie in den Ordner "Release".
# Was vorher in "Release" lag, wandert nach "Alte-Versionen\dist-NN" (fortlaufend nummeriert).
# Danach liegt in "Release" nur noch die neueste AsciiWallpaper.exe.
#
#   powershell -ExecutionPolicy Bypass -File tools\release.ps1

$ErrorActionPreference = 'Stop'
$root    = Split-Path $PSScriptRoot -Parent
$release = Join-Path $root 'Release'
$archive = Join-Path $root 'Alte-Versionen'
$publish = Join-Path $root 'src\bin\publish'

Write-Host 'Baue die neue Version ...'
dotnet publish (Join-Path $root 'src\AsciiWallpaper.csproj') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none -o $publish | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'Bauen fehlgeschlagen.' }
$new = Join-Path $publish 'AsciiWallpaper.exe'
$version = (Get-Item $new).VersionInfo.ProductVersion.Split('+')[0]

# Nächste freie Archiv-Nummer
function Next-ArchiveName {
    New-Item -ItemType Directory -Force $archive | Out-Null
    $last = Get-ChildItem $archive -Directory -Filter 'dist-*' |
        ForEach-Object { [int]($_.Name -replace '\D', '') } | Measure-Object -Maximum
    'dist-{0:00}' -f ([int]$last.Maximum + 1)
}

$exe = Join-Path $release 'AsciiWallpaper.exe'
$running = Get-Process AsciiWallpaper -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }

if (Test-Path $exe) {
    $name = Next-ArchiveName
    $oldVersion = (Get-Item $exe).VersionInfo.ProductVersion.Split('+')[0]
    $oldDate = (Get-Item $exe).LastWriteTime.ToString('dd.MM.yyyy HH:mm')
    if ($running) {
        # Die laufende App nicht beenden: Kopie ins Archiv, die laufende exe nur umbenennen
        # (geht unter Windows auch im Betrieb). Die .old räumt die neue Version beim Start weg.
        New-Item -ItemType Directory (Join-Path $archive $name) | Out-Null
        Copy-Item $exe (Join-Path $archive $name)
        Remove-Item "$exe.old" -ErrorAction SilentlyContinue
        # Läuft gerade die .old selbst (schon einmal umbenannt), ist sie gesperrt. Dann ist die
        # AsciiWallpaper.exe frei und wird unten einfach überschrieben.
        if (-not (Test-Path "$exe.old")) { Rename-Item $exe 'AsciiWallpaper.exe.old' }
    } else {
        Move-Item $release (Join-Path $archive $name)
    }
    Add-Content (Join-Path $archive 'Uebersicht.txt') ("{0}  v{1}  {2}  (war Release)" -f $name, $oldVersion, $oldDate) -Encoding UTF8
    Write-Host "Alte Fassung v$oldVersion -> Alte-Versionen\$name"
}

New-Item -ItemType Directory -Force $release | Out-Null
Copy-Item $new $release
Write-Host "Fertig: Release\AsciiWallpaper.exe ist jetzt v$version"
if ($running) { Write-Host 'Die alte Version läuft noch. Über das Tray-Menü beenden und Release\AsciiWallpaper.exe neu starten.' }