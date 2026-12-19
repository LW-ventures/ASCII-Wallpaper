# ASCII-Wallpaper

Animierter Desktop-Hintergrund für Windows aus ASCII-Zeichen (C#, WinForms, Direct3D 11).

## Motive
- **Brandung** – Wellen aus einem Drohnenvideo (Pexels), in Zeichen umgesetzt
- **Koi-Teich** – komplett berechnet: Kois, Seerosen, fließendes Wasser, sanfter Kamera-Schwenk und ein Holzsteg als Ablage für die Desktop-Symbole

## Einstellungen
Über das Tray-Symbol: Motiv (oder zufällig bei jedem Start), mehrere Bildschirme mit Rahmenabstand, Zeichengröße, Tempo, Schwenken, Steg-Lage und -Größe, Helligkeit, Bildrate, Autostart.

## Bauen
```
dotnet publish src -c Release --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist
```
