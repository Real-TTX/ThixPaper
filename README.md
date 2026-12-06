<p align="center"><img src="branding/png/thixpaper-full.png" alt="ThixPaper" width="380"></p>

**ThixPaper** is a document management for **Windows and macOS** – the desktop sibling of [MatPaper](https://github.com/Real-TTX/MatPaper). It
works with documents on this computer, on a **NAS** that several computers open at the same time, or directly in **MatPaper**. There is no database
on the share: the documents are plain files in readable folders (`Stadtwerke/2026/Rechnung/2026-03-14 Stromabrechnung.pdf`) and their metadata lies
beside each one in MatPaper's own format (`….pdf.matpaper.json`) – a ThixPaper library is a MatPaper storage location and the other way round.

![Documents](docs/images/main-documents-light.png)

## What it does

- **Libraries**: a folder, an SMB share of the NAS (with its own sign-in) or a MatPaper server – signed in **in the browser** like ThixPhoto in MatPhoto:
  ThixPaper shows a code, MatPaper asks "Erlauben?", and the computer appears in MatPaper under Konto → Verbundene Apps. Every computer with the same
  connection sees the same library – correspondents, types, tags, projects, saved searches, inbox and trash included.
- **Sidebar** like ThixPhoto: Alle Dokumente, Eingang, Zuletzt hinzugefügt, Mit Betrag, then Korrespondenten, Dokumenttypen, Tags (with colours) and
  Projekte with their names, and the saved searches.
- **Inbox**: new documents (dropped on the window, chosen, from an import task watching a scanner's folder, or saved by a scanner into `Eingang/` on the NAS)
  are read – the text layer of a PDF, scans through the text recognition of Windows or macOS (else Tesseract) – and get **suggestions**: date, correspondent, type,
  amount, invoice number. "Übernehmen" files them by the **template** of the library (`{Correspondent}/{Year}/{DocumentType}/{Date} {Title}{Ext}`).
- **Löschen und sperren** (like MatPaper's blocklist): the document goes, and the same content never comes in again – not by adding, an import task or a
  scanner's file in `Eingang/` – until it is released under Papierkorb → Gesperrte Inhalte (`.thixpaper/blocklist.json`, the same on every computer).
- **Aufgaben** (tasks of this computer, for every library): **import tasks** take the files of a folder (a pattern such as `*.pdf`, subfolders if wanted)
  into the inbox with tags, correspondent, type and project of their own and then move them into "Importiert" or delete them – watching the folder or by
  hand; **export tasks** copy documents (a filter or a saved search) into a folder outside the library by a template, with the `.matpaper.json` beside
  each copy and a list `dokumente.csv` – by hand, hourly, daily or weekly, copying only what is new or changed (a renamed document moves its copy). Each
  run with its lines under "Verlauf". "Exportieren …" copies the chosen documents (or the whole list) once.
- **Aufgaben → In MatPaper** (a MatPaper library, its administrators): MatPaper's own **import rules** (a folder of the server, IMAP/POP3 mailboxes
  with their filters, SMB shares – with "Verbindung testen", "Durchsuchen" and a dry run "Vorschau"), **import groups** (shared target, schedule and
  source, rules in running order), **backups and exports**, the **task history** with each log (cancel a running one) and the **connections** (passwords
  are only ever written; Google Drive, OneDrive and OAuth mailboxes are connected in the browser). Run now, start over, on/off; MatPaper's own checks show
  at their fields. Somebody who is no administrator gets a note and "In MatPaper öffnen".
- **In MatPaper öffnen**: a MatPaper library (from the list of libraries and its form) and each of its documents open in MatPaper's web app.
- **Full-text search** over title, text and names (umlauts folded, the start of a word is enough), filters for correspondent, type, tag and time,
  sums of the amounts of every list.
- **Document view**: the pages (PDFium), the metadata in tabs (Allgemein, Rechnung, Text, Datei), previous / next.
- **MatPaper**: its documents, text, files and thumbnails; title, date, correspondent, type, project, tags, amounts and the inbox are changed through its API
  (MatPaper files the document itself), documents are deleted there, new ones land in its inbox (with their title; new names are made). A MatPaper of
  today makes ThixPaper a full client – each part switches on only when MatPaper says it can, an older one keeps the rest as it was:
  - the **lists of the browser**: the documents, the inbox (own and common) and the ignored ones, kept in step with what changed and what left a list;
  - **its inbox**: MatPaper's own values are the suggestion ("Von MatPaper vorgeschlagen"), its proposals of new correspondent names and the archive
    number on a label fill a field with one click, "Neu analysieren", "Texterkennung starten" for a found file, "Ignorieren" / "Wiederherstellen" (the
    inbox's filter "Ignoriert"), "Übernehmen" into a storage location – a found file stays where it lies or moves by the template; no taking over while
    MatPaper still reads the text;
  - **its bin** (Wiederherstellen; MatPaper never empties it), **Löschen und sperren** with MatPaper's blocklist (administrators release);
  - **its names** with all their fields: correspondents with match words, e-mail, phone, address and notes, tags with colour, document types
    (administrators), projects with colour and "gemeinsam" (their owner) – a rename keeps the documents;
  - **public links** of a document (with an expiry, copied to the clipboard), the **e-invoice** facts (VAT id, IBAN, buyer, buyer reference) and its XML,
    owner, common area and storage location, **Nächste freie Nummer** for the archive number (hidden when MatPaper has archive numbers off), the rights of
    each document (read-only where MatPaper says so).
- **ThixCloud** (MatCloud, app id `paper`): the libraries are the same on every computer (never passwords or API keys).
- Setup, autostart (off by default), tray / menu bar, OTA updates (optionally fully automatic), policies for administrators.
- **Anwendung ins Tray minimieren** (Einstellungen › Allgemein, also asked when installing, on by default): on – closing the window keeps ThixPaper
  running in the tray / menu bar (the library stays up to date, the tasks run); on the Mac it is in the Dock only while its window is open. Off – no
  icon in the tray, closing ends ThixPaper, on the Mac an ordinary app in the Dock.

| | |
|---|---|
| ![Inbox](docs/images/main-document-inbox-light.png) | ![List](docs/images/main-documents-list-dark.png) |
| **Inbox** – a scan with what its text says | **List** – with tags and amounts |
| ![Correspondents](docs/images/main-correspondents-light.png) | ![Library](docs/images/main-library-filing-light.png) |
| **Korrespondenten** – recognised by their words | **Ablage** – the template of a library |
| ![MatPaper](docs/images/main-library-matpaper-light.png) | ![Tasks](docs/images/main-tasks-light.png) |
| **MatPaper** – this computer signed in through the browser | **Aufgaben** – a scanner's folder, a nightly backup, the documents for the tax adviser |

## Download

The [releases](https://github.com/Real-TTX/ThixPaper/releases) carry `ThixPaperSetup.exe` (Windows; the program is its own setup) and
`ThixPaper-macOS-<arm64|x64>.dmg`. Versions: release `<major>.<minor>.<build>-<date>` from `main`, nightly `nightly-<build>-<date>` from `dev`,
local builds `local-<date>`.

## Build

```bash
dotnet build ThixPaper.slnx
dotnet test ThixPaper.slnx
dotnet run --project src/ThixPaper
dotnet run --project src/ThixPaper -- --snapshot docs/images   # every window, light and dark
```

.NET 10, Avalonia 11.3 with MatDesktop, SQLite (FTS5), PdfPig, PDFium, SkiaSharp. The library format: [docs/FORMAT.md](docs/FORMAT.md).

© Matthias Schmoldt
