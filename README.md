# WandKiosk

Kleine Windows-App, die [Ambiframe](https://github.com/diggi-85/ambiframe) im Vollbild zeigt und sich über die
Fully-Kiosk-Integration von Home Assistant steuern lässt: Bildschirm, Helligkeit, Akkustand, Neuladen.
Dazu Wischen zwischen den Seiten, Leiste zum Springen, Listen bearbeiten, Nachrichtenartikel lesen, Wecken per Kamera und automatische Updates.

Einrichtung: siehe `LIESMICH.txt`. `version.json` nennt die aktuelle Version, die Programmdatei und ihre SHA-256-Prüfsumme;
installierte Geräte lesen sie nachts und aktualisieren sich selbst.

Enthält Microsoft.Web.WebView2 (Copyright Microsoft Corporation). Kein Produkt von Fully Kiosk oder Home Assistant.

## Aufbau der Updates

`version.json` nennt das Programm (`file`) und die Oberfläche (`ui`). Die Oberfläche (`src/bridge.js`, `src/dock.js`,
`src/article.js`) tauscht WandKiosk im laufenden Betrieb aus, das Programm selbst startet dafür nicht neu.
