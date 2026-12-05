# ThixBill – Logo

Ein **Kassenbon** (ein weißes Blatt mit gezacktem Abrissrand) mit den ausgestanzten Zeilen einer Rechnung – Überschrift, zwei Positionen
mit Beträgen, die fette Zeile der Summe – auf einer Kachel im Verlauf von klarem Blau zum Marineblau des Akzents **#1E3A8A**, einer
dunkleren Schwester von MatBills Blau (weit genug von den Blautönen der anderen Thix-Apps in der MatCloud). Wortmarke: „Thix“ in der
Textfarbe, „Bill“ im Akzent.

| Datei | Wofür | Detail |
|---|---|---|
| `logo-full.svg` | README, Über-Seite, Setup | Kachel + Wortmarke |
| `logo-icon.svg` | App-Symbol ab 48 px (Windows, macOS-Dock, Startmenü) | Kachel mit Verlauf, alle Zeilen, sieben Zacken |
| `logo-small.svg` | Favicon / kleine Symbole 16–32 px | volle Kachel im Akzent, größeres Blatt, zwei dicke Zeilen, vier Zacken |
| `logo-tray.svg` | Infobereich / Menüleiste | einfarbiges Blatt (macOS-Vorlage: schwarz auf transparent) |
| `logo-cloud.svg` | Eintrag in ThixCloud / ThixLauncher | Kachel ohne Rand für runde Masken, mit Wolke |

Erzeugt von `tools/logo.js`; `tools/render-icons.js` rendert alle Größen nach `png/` (macOS-Varianten mit Apples Rand) und die
Programmsymbole nach `src/ThixBill/Assets` (`thixbill.ico`, `logo-256.png`, `logo-64.png`, `tray-windows.ico`, `tray-macos.png`).

```powershell
cd tools; npm install; node logo.js; node render-icons.js
```
