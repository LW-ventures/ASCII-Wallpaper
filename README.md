# ASCII-Wallpaper

Animierter Desktop-Hintergrund für Windows aus ASCII-Zeichen (C#, WinForms, Direct3D 11).

## Motive
- **Brandung** – Wellen aus einem Drohnenvideo (Pexels), in Zeichen umgesetzt
- **Koi-Teich** – komplett berechnet: Kois, Seerosen, fließendes Wasser, sanfter Kamera-Schwenk und ein Holzsteg als Ablage für die Desktop-Symbole
- **Miami Vice – Sunset Boulevard** – prozedurale Miami-Skyline im Sonnenuntergang mit Palmen, bewegten Wasserreflexen und einem offenen schwarzen Ferrari 365 GTB/4 Daytona Spider
- **Afterburner** – Kampfjet mit Nachbrenner im Abendhimmel, darunter ein Sportwagen mit Flammen aus dem Auspuff. Erscheint erst, wenn man die passende Motiv-Datei importiert

### Motiv importieren
Weitere Motive kommen aus einer **.motiv**-Datei: Einstellungen > Motiv > **Motiv importieren …** (oder im Tray-Menü). Die Datei wird nach `%LOCALAPPDATA%\AsciiWallpaper\Motive` kopiert, bleibt bei Updates erhalten und wird nirgendwohin hochgeladen. Motiv-Dateien gehören nicht in dieses Repo.

Eine Motiv-Datei ist ein ZIP mit `motiv.json`, `grund.png`, `teile.png` und `vorschau.jpg`. Es gibt zwei Arten:
- **Format 1** – nur Bilder, die Bewegung bringt die App mit (Afterburner): `{"format":1,"szene":5}`
- **Format 2** – mit eigener Bewegung in `szene.hlsl`: `{"format":2,"szene":900,"name":"…","zeichen":[".:~+ox"]}`. Die Nummer (100 bis 9999) gehört fest zum Motiv. `szene.hlsl` enthält die Funktion `Scene` und darf die Werkzeuge aus `src/Shaders/scenes.hlsl` benutzen; ein kleines Beispiel steht in `tools/probe.ps1`. Neue Motive dieser Art brauchen keine neue App-Version.

Mit `"uhr":{…}` in `motiv.json` bekommt ein Motiv eine Uhr. Alles darin ist freiwillig: `"an":true,"x":88,"y":12,"tag":7,"zeit":14,"schwarz":false,"deckkraft":90,"sprache":"de"` (Lage der Mitte in % des Bildschirms, Höhen in Zeichen), für den Wochentag allein dazu `"getrennt":true,"tagX":90,"tagY":5,"tagSchwarz":true,"tagDeckkraft":50`. Das ist nur die Vorgabe, im Einstellungsfenster lässt sich alles ändern.

Der Code in `szene.hlsl` läuft nur auf der Grafikkarte und kommt nicht an Dateien oder Netz, könnte sie aber ausbremsen. Deshalb nur Motive aus vertrauenswürdiger Quelle importieren.

## Uhr
Brandung, Miami Vice, Top Gun, Afterburner und importierte Motive mit eigener Vorgabe können Wochentag und Uhrzeit anzeigen, gebaut aus denselben Zeichen wie das Bild. Jedes Motiv merkt sich seine eigene Uhr, bei den mitgelieferten ist sie anfangs aus. Unter Einstellungen > **Uhr** schaltet man beides einzeln ein, zieht die Uhr in der Vorschau an ihren Platz und wählt Größe, Abstand, Schrift, Farbe (Weiß oder Schwarz) und Deckkraft für Wochentag und Uhrzeit getrennt. Auf Wunsch stehen beide auch an verschiedenen Stellen. Solange die Uhr an ist, geht die Zeichengröße nur bis 13 px.

Mitgeliefert sind eine eigene Lämpchen-Schrift und drei freie Schriften: [Michroma](https://github.com/googlefonts/Michroma-font), [Bebas Neue](https://github.com/dharmatype/Bebas-Neue) und Limelight (Sorkin Type). Sie stehen unter der SIL Open Font License 1.1, die Lizenztexte liegen in `assets/schriften`.

Eigene Schriften (.ttf, .otf) kommen über **Importieren …** dazu. Sie werden nach `%LOCALAPPDATA%\AsciiWallpaper\Schriften` kopiert, bleiben auf diesem PC und werden nicht in Windows installiert. Fehlen einer Schrift Buchstaben oder Ziffern, steht sie nur für die passende Zeile zur Auswahl.

## Einstellungen
Über das Tray-Symbol: Motiv (oder zufällig bei jedem Start), mehrere Bildschirme mit Rahmenabstand, Zeichengröße, Tempo, Schwenken, Steg-Lage und -Größe, Helligkeit, Bildrate, Autostart, Updates.

Das Fenster ist eine eingebettete Seite (`src/ui/settings.html`, angezeigt mit WebView2) mit zwei Looks: **Terminal** (Standard) und **Windows 11** (folgt Hell/Dunkel von Windows), umschaltbar unter System > Aussehen. Fehlt WebView2, öffnet sich das einfache Fenster.

Einstellungen, Log und Browser-Daten liegen unter `%LOCALAPPDATA%\AsciiWallpaper`, neben der .exe liegt nur die .exe.

### Unterschiedliche Bildschirme
Bei Bildschirmen mit verschiedener Größe und Auflösung gleicht **Größen ausgleichen** (Bildschirme, standardmäßig an) die Pixeldichte aus: Zeichen sind überall gleich groß und das Bild läuft beim Spannen passend durch. Die Diagonale meldet der Bildschirm meist selbst, sonst trägt man sie ein; mit **Höhe versetzt** (nebeneinander) bzw. **Seitlich versetzt** (übereinander) stellt man die Lage nach. Zeichengröße und Rahmenabstand gelten in Pixeln des gröbsten Bildschirms.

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
   git tag v1.4.1
   git push origin v1.4.1
   ```
3. Die Aktion **Release (exe für Auto-Update)** baut AsciiWallpaper.exe mit genau dieser Version und hängt sie an die Release. Ab dann aktualisieren sich alle laufenden Apps.

Wichtig: Der Dateiname der Release-Datei muss AsciiWallpaper.exe sein (kein ZIP), und die Versionsnummer im Tag muss höher sein als die installierte.
