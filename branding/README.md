# ThixPaper – Logo

Ein **abgelegtes Blatt** mit Eselsohr vor einem zweiten Blatt (die Ablage, die Bibliothek), mit Textzeilen und einem Siegel (übernommen),
auf einer Kachel im Verlauf von frischem Blattgrün zum Grün des Akzents **#268538** – der Farbe, die auch MatPaper trägt.
Wortmarke: „Thix“ in der Textfarbe, „Paper“ im Akzent.

| Datei | Wofür | Detail |
|---|---|---|
| `logo-full.svg` | README, Über-Seite, Setup | Kachel + Wortmarke |
| `logo-icon.svg` | App-Symbol ab 48 px (Windows, macOS-Dock, Startmenü) | Kachel mit Verlauf, zwei Blätter, Zeilen, Siegel |
| `logo-small.svg` | Favicon / kleine Symbole 16–32 px | volle Kachel im Akzent, ein großes Blatt, zwei dicke Zeilen |
| `logo-tray.svg` | Infobereich / Menüleiste | einfarbiges Blatt, Eselsohr und Zeilen ausgeschnitten (macOS-Vorlage) |
| `logo-cloud.svg` | Eintrag in ThixCloud / ThixLauncher | Kachel ohne Rand (maskierbar) mit Wolke |

Erzeugt von `tools/logo.js`; `tools/render-icons.js` rendert alle Größen mit resvg (ohne Browser) nach `png/` (macOS-Varianten mit
Apples Rand) und die Programmsymbole nach `src/ThixPaper/Assets` (`thixpaper.ico`, `logo-256.png`, `logo-64.png`, `tray-windows.ico`,
`tray-macos.png`).

```powershell
cd tools; npm install; node logo.js; node render-icons.js
```
