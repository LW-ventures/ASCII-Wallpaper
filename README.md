# ASCII-Wallpaper

Animierter Desktop-Hintergrund für Windows aus ASCII-Zeichen (C#, WinForms, Direct3D 11).

## Motive
- **Brandung** – Wellen aus einem Drohnenvideo (Pexels), in Zeichen umgesetzt
- **Koi-Teich** – komplett berechnet: Kois, Seerosen, fließendes Wasser, sanfter Kamera-Schwenk und ein Holzsteg als Ablage für die Desktop-Symbole
- **Miami Vice – Sunset Boulevard** – prozedurale Miami-Skyline im Sonnenuntergang mit Palmen, bewegten Wasserreflexen und einem offenen schwarzen Ferrari 365 GTB/4 Daytona Spider

## Einstellungen
Über das Tray-Symbol: Motiv (oder zufällig bei jedem Start), mehrere Bildschirme mit Rahmenabstand, Zeichengröße, Tempo, Schwenken, Steg-Lage und -Größe, Helligkeit, Bildrate, Autostart.

## Bauen
```
dotnet publish src -c Release --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist
```

## Miami Vice

Das Motiv verwendet das Referenzbild als eingebetteten, statischen MP4-Clip und läuft durch dieselbe vorhandene NV12-/ASCII-Pipeline wie „Brandung“. Es wurde kein neuer Programmeinstiegspunkt und keine zusätzliche GPU-Texturverwaltung eingeführt.

## Updates
Die App prüft beim Start (nach 20 s) und danach alle 6 Stunden die neueste GitHub-Release. Ist sie neuer und hängt dort eine Datei **AsciiWallpaper.exe**, lädt die App sie, prüft Größe und Prüfsumme, tauscht sich selbst aus und startet neu – ohne Klick. Einstellungen und Autostart bleiben erhalten. Abschalten im Einstellungsfenster („Neue Versionen automatisch installieren“), von Hand über das Tray-Menü „Nach Updates suchen“.

### Neue Version veröffentlichen
1. Änderungen auf main bringen.
2. Tag mit höherer Versionsnummer pushen, z. B.:
   ```
   git tag v1.3.0
   git push origin v1.3.0
   ```
3. Die Aktion **Release (exe für Auto-Update)** baut AsciiWallpaper.exe mit genau dieser Version und hängt sie an die Release. Ab dann aktualisieren sich alle laufenden Apps.

Wichtig: Der Dateiname der Release-Datei muss AsciiWallpaper.exe sein (kein ZIP), und die Versionsnummer im Tag muss höher sein als die installierte.
