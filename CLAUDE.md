# CLAUDE.md

Guidance for working in this repository. Keep it in sync with the code: update it whenever architecture, interfaces or conventions change.

## What MatPaper is

A **document management** for **Windows and macOS** (desktop app with a window and a tray / menu bar icon) – the desktop sibling of MatPaper
(`../MatPaper`). A **library** is a folder of plain files in human-readable folders, filed by a template (`{Correspondent}/{Year}/{DocumentType}/{Date}
{Title}{Ext}`), with **MatPaper's metadata file** beside each document (`<file>.matpaper.json`: title, date, correspondent, type, project, tags, inbox,
ASN, amounts) and `.thixpaper/` (manifest, catalog, saved searches, per-device journals, shared cache of thumbnails and recognised text, trash, the blocked
contents `blocklist.json`) –
[docs/FORMAT.md](docs/FORMAT.md). A library lives in a **folder** here, on an **SMB share** (several computers open the same NAS library at once) or
in **MatPaper** (its `/api/v1`; the computer signs in **in the browser** – `device/start` gives a code, the person allows it on MatPaper's page
`/Account/Apps/Link`, `device/poll` gives the computer its own key `mp_…`, listed in MatPaper under Konto → Verbundene Apps). New documents wait in `Eingang/` (the inbox) until someone takes them over.
**ThixCloud** = MatCloud (sibling repository `../MatCloud`, app id `paper`, contract 1.21.0, the general sync) keeps the libraries the same on every
device (never passwords or API keys). UI language German; code, comments and identifiers English.

Stack: **.NET 10**, C#. Desktop: **Avalonia 11.3** with **MatDesktop** (the desktop toolkit of MatDesign), SQLite (Microsoft.Data.Sqlite, FTS5 for
the full-text search), **PdfPig** (text layer, the sample PDFs), **PDFium** (bblanchon.PDFium.Win32/macOS, P/Invoke in `PdfRenderer`: pages and
thumbnails), **SkiaSharp 2.88** (images, PNG), text recognition: `Windows.Media.Ocr` on Windows, Vision on macOS (`Platform/Mac/MacTextRecognition`), else Tesseract when installed. The scaffolding
(setup, updates, autostart, tray, self test, snapshots, CI) comes from MatPhoto/ThixSync; the app follows MatDesign's rules DESK, TRAY, SETUP.

## Build / run / test

- `dotnet build MatPaper.slnx` – expected: 0 warnings, 0 errors. On Windows the projects target `net10.0-windows10.0.19041.0`, elsewhere
  `net10.0` (`DesktopTargetFramework` in `Directory.Build.props`).
- `dotnet test MatPaper.slnx`:
  - `tests/MatPaper.Tests` (no UI): the format (`FormatTests`: MatPaper's sidecar read and written with foreign properties kept, the template,
    the analysis of a letter's text, the FTS query, PdfPig and PDFium on a sample), folder libraries (`LibraryTests`: the sample library, text and
    suggestions, taking over files by the template and moving along, "am Ort belassen", wrong input at its field, **two computers on one share** via
    `TestData.UseComputer` incl. a scanner's file in `Eingang/`, a renamed correspondent moving files, trash, import with duplicates,
    saved searches and totals, a new library), the import and export tasks (`TaskTests`: wrong input at its field, an import task with pattern,
    subfolders, defaults, moved or deleted files, a blocked content left out, the migration of the old watched folders, `TaskSchedule.NextRun` and the
    scheduler on a pinned `AppClock`, an export by a template with sidecars and `dokumente.csv`, a second run copying only what changed and moving a renamed
    document, the export of a MatPaper library, the one-off export, LockConfiguration, a task of another library), MatPaper against `FakeMatPaper` (`MatPaperTests`: also the sign-in in the browser allowed, denied, an older MatPaper;
    `MatPaperClientTests`: a MatPaper of today – `FakeMatPaper.UseCurrentMatPaper()` – with the web lists and documents/removed, ignored documents, the
    inbox with its values, proposals, analyze, ignore/restore, a storage location, processing blocking the takeover, the bin, block and the blocklist of an
    administrator, the names with their rules, e-invoice facts and XML, share links, archive numbers, uploads, an older MatPaper; `FakeMatPaper` is partial:
    the document API in `FakeMatPaper.Documents.cs`), MatPaper's own imports, exports and connections (`MatPaperTaskTests` against the task API of the fake in
    `FakeMatPaper.Tasks.cs`, `UseTaskAdmin()`: lists, MatPaper's errors at their dotted fields, a group sent only when it changes, run now → busy →
    cancelled, the history and a log, start over, groups and their order, exports and backups, secrets only written, a non-administrator and a read key
    refused), ThixCloud against `FakeCloud` (`CloudSyncTests`),
    setup/autostart/updates (`PlatformTests`). No internet, no accounts.
  - `tests/MatPaper.UiTests`: the UI rendered headless (`WindowTests`: first start, tiles/list and the toolbar, the menu's names, an inbox document
    taken over, errors at the field, catalog form, saved search into the menu, files from the file dialog, keys, a MatPaper library signed in through the browser, a MatPaper library read-only where
    MatPaper decides, every snapshot picture in light and dark, "Anwendung ins Tray minimieren" turned off and on again, the setup's options;
    `MatPaperPageTests`: a document of MatPaper's inbox with its suggestion, proposals and
    ignored, no takeover while it reads, the catalog form of a MatPaper correspondent, public links, e-invoice facts + XML + next ASN, the bin and blocklist;
    `TitleBarTests`; `TaskPageTests`: the tasks listed and filtered, a new export task saved and run with its
    run in "Verlauf", wrong input at the field on its tab, "Exportieren …" of the document list; `MatPaperTaskPageTests`: the section "In MatPaper" – the four lists, run now, a rule saved, MatPaper's errors at their fields, a
    connection test and the dry run, a connection whose password never comes back, the note for a non-administrator).
  `TestApp` clears the synchronization context and handles late dispatcher errors; static gates (`LibrarySession.OneByOneAsync`, `PreviewService`,
  `ImportService.AddAsync`/`TakeFolderAsync`, `LibraryService.ScanAsync`, `TaskService.RunAsync`, `ExportService.ExportAsync`, every call of `MatPaperTaskService`) run on the thread pool – a UI test's dispatcher that ends never keeps a slot.
  Tests never touch real data, the Keychain, the registry or LaunchAgents (`TestData`); the text recognition is off in tests
  (`TextRecognition.IsDisabledForTests`). `SampleDocuments` (Core) writes 15 made-up letters (12 filed, 3 in the inbox), a catalog with colours and two
  saved searches: tests, self test and snapshots use it (`SampleDocuments.CreateTasks`: three sample tasks with runs for the snapshots).
- **Snapshots:** `dotnet run --project src/MatPaper -- --snapshot docs/images` draws every window headless (light, dark) from the sample library
  "Familienablage" (+ a NAS and a MatPaper library that stay closed) with pinned clock 05.12.2026 14:32, version 1.0.0, computer ANNA-PC. A new page:
  add it to `Snapshot.cs` (`ThemedPictures`).
- `MatPaper.exe --self-test <report>` checks the published (trimmed) program (JSON, SQLite/FTS5, sidecars, PdfPig, PDFium, Skia, text and
  suggestions, token store, shortcuts, every window); CI runs it after every Windows publish.
- **The MatCloud contract** (`src/MatPaper.Core/MatCloud/`) is a COPY: never edit it here. Change it in MatCloud and copy it again with
  `node ../MatCloud/tools/contract-copy.js src/MatPaper.Core`. Sync collection: `libraries`.
- **MatDesktop** (`src/MatPaper/MatDesktop/`) is a COPY from MatDesign (0.5.1): never edit it here (the sidebar is our own `Controls/DocumentSidebar` built
  from `MatNavItem`s with numbers and colour dots laid over them).
  The macOS menu of the program is MatDesktop's (`DisableDefaultApplicationMenuItems = true` in the MacOSPlatformOptions of `Program.BuildAvaloniaApp` – not `UseMatAppMenu()`: Avalonia keeps only the last options of a type –, `MatAppMenu.Install` in `App.Initialize`):
  "Über MatPaper" opens the About page, "Einstellungen …" (⌘,) the settings page – both bring the main window to the front first –, "MatPaper beenden" (⌘Q) the end of the tray's "Beenden".
- **The sidecar and the template are MatPaper's**: `Files/DocumentSidecar` mirrors MatPaper's `DocumentSidecar` (Services/DocumentSidecarService.cs),
  `Files/PathTemplate` its `DocumentStorageService.BuildRelativePath`. Change both repositories together.
- Icons: `cd tools && npm install && node logo.js && node render-icons.js` renders `branding/*.svg` with resvg (no browser) into `branding/png` and
  `src/MatPaper/Assets` (accent `#268538`, the green MatPaper wears).
- `MATPAPER_DATA_DIR=<folder>` runs an own instance with its own data (and its own device id: a second "computer").
- `scripts/package-macos.sh` builds `MatPaper.app`, the update zip and the dmg. Whether the app shows in the Dock is not in Info.plist:
  "Anwendung ins Tray minimieren" decides at run time (`TrayBehavior`).

## Map

```
src/MatPaper.Core     (no UI) models, business layer (static classes), library format, documents, sources, infrastructure, native code
  MatCloud/            COPY of MatCloud's contract (CloudApps.Paper, general sync, sign-in, CloudHandoff)
  Models/              Document (DocumentMeta, DocumentRecord, CatalogKind/CatalogEntry, DocumentScope/Sort/Filter/Query, DocumentResults,
                       SavedSearch, AmountTotal, DocumentSuggestion), ServerFacts (DocumentViews, DocumentProcessing, RemoteFacts – MatPaper's
                       facts of a document –, StorageLocation, InboxProposals, ShareLink, ArchiveNumber), Library, Trash (TrashEntry, ScanResult, WorkProgress, ImportResult),
                       LibraryTask (LibraryTaskKind, TaskSchedule with NextRun, ImportTaskSettings, ExportTaskSettings + ExportSelection, LibraryTaskRun,
                       ExportResult, FolderImportResult), MatPaperTasks (MatPaper's import rules + sources, groups, export tasks, runs, connections,
                       storage locations, test/browse/preview answers, MatPaperTaskAccess, MatPaperTaskChoices – the same records go back as bodies;
                       secrets only written),
                       AppSettings, SyncState, InstallerConfig, BusinessException
  Files/               the format: LibraryLayout (paths, Eingang), DocumentSidecar (MatPaper's .matpaper.json, foreign properties kept),
                       PathTemplate (MatPaper's template), DocumentFormats, ContentHash (SHA-256), LibraryJournal (own file per device),
                       LibraryFiles (manifest, catalog.json, searches)
  Documents/           PdfRenderer (PDFium P/Invoke, one lock), DocumentReader (pages + text: PdfPig, OCR for pages with almost no text,
                       images, plain text; thumbnails), TextRecognition (Windows.Media.Ocr / Tesseract), DocumentAnalyzer (date, correspondent
                       by its match words, type, amount, invoice number, title; MatPaper's default types)
  Sources/             IDocumentSource (the contract of a library), FolderSource (folder and SMB share: scan, journals + new files of Eingang/,
                       SaveMetaAsync files by the template – FilingMode Automatic/ByTemplate/KeepPlace –, add, trash, catalog, searches),
                       MatPaperClient + MatPaperSource (/api/v1: the sign-in of the device – device/start, device/poll: 428 waits, 200 the key once,
                       400 denied/expired; LibraryService.StartMatPaperSignInAsync/WaitForMatPaperSignInAsync –, list with changedSince, file, text, PATCH tags/amounts, upload; GET me tells
                       isAdmin, archiveNumbers and `features` – every capability switches on its flag, an older MatPaper keeps today's behaviour:
                       `filing` – PATCH of title, date, correspondent, type, project, ASN, review with createNames, a cleared field sent as JSON null –,
                       `delete`, `thumbnail` – its WebP for the tiles –, `web-view` – the lists of the browser (archive, pending = own + common, ignored)
                       per list with changedSince + documents/removed (`until` is the next moment; DocumentViews in the index, a full scan as the safety
                       net; without it review=any) –, `inbox` – HasLibraryInbox: no own suggestions, proposals (/suggestions), analyze, process, ignore
                       and back, storage location + keep/refile on taking over, RemoteFacts (processing, owner, common, canEdit, isOwner, storage
                       location, e-invoice facts) –, `trash` – the bin, restore, CanEmptyTrash false –, `block` – DELETE ?block=true, the blocklist for
                       an administrator (CanManageBlocklist), an upload's `blocked`/`duplicate` as ContentRefusedException –, `names` – CanEditCatalog,
                       CatalogIsComplete, CatalogKeepsDocuments, CatalogHasContacts, types the administrators' (CanEditCatalogKind) –, `share`,
                       `upload-filing` – title + createNames –; ProjectsMustExist; a refusal at its field via StorageException.Field/Status.
                       The MatPaper-only members of IDocumentSource are default interface members: FolderSource keeps the defaults),
                       MatPaperTaskClient (`/api/v1/tasks/…` of an administrator: own HttpClient through MatPaperClient.HandlerForTests, bodies with ids and
                       JSON null, a secret only when typed, a refusal = MatPaperTaskRefusal with every dotted field)
  Infrastructure/      AppStore (matpaper.db: libraries, sync state), DocumentIndex (index.db per library: documents, tags, FTS5 text – a cache; schema 2
                       adds Views and Remote for MatPaper, migrated from 1; the scopes follow MatPaper's lists, DocumentScope.Ignored),
                       AppPaths, AppInfo, SettingsStore, TokenStore (DPAPI / Keychain), CloudClient, Log, ProblemReports, TaskStore (tasks.json,
                       task-runs.json in the data folder of this computer, the last 50 runs per task)
  Platform/            NetworkShares (SMB connect on Windows, mount on macOS), StorageException, FileSystemActions, Windows/, Mac/
  Business/            LibraryService (CRUD, open, scan, WebUrl/WebPage – MatPaper's web pages –, watch loop: journals every WatchIntervalSeconds, full scan every 15 min, MatPaper check),
                       LibrarySession (the open library, its catalog and searches, OneByOneAsync), DocumentService (query, totals, save with
                       validation – two of net/tax/gross give the third –, review, tags, trash, BlockAsync/ListBlockedAsync/ReleaseBlockedAsync – "Löschen und
                       sperren": FolderSource keeps the hashes in blocklist.json, ImportService and the inbox folder leave a blocked content out –, WebUrl of a document;
                       MatPaper: canEdit/isOwner checked, no taking over while it reads, SetIgnoredAsync, AnalyzeAsync, StartRecognitionAsync, GetProposalsAsync,
                       ListStorageLocationsAsync, share links, NextArchiveNumberAsync – a folder library: highest + 1 –, SaveEInvoiceXmlAsync, an unknown project
                       or a new type of somebody who is no administrator refused at the field), CatalogService (names: catalog.json ∪ names in use;
                       a rename or delete goes into every document; MatPaper with `names`: its own lists with e-mail/phone/address/common, through its API,
                       CanEditKind/CanEditEntry), SearchService, ImportService (files and folders into the inbox, duplicates by
                       hash; TakeFolderAsync: the folder of an import task with its pattern and defaults → "Importiert" or deleted), ExportService (documents
                       into a folder outside the library by a template, sidecars, dokumente.csv, the target's manifest .thixpaper-export.json: only new or
                       changed files, a renamed document moves its copy), TaskService (the tasks of this computer: CRUD with validation, RunAsync one at a
                       time per task, CancelAsync, Runs, NextRun, the scheduler Start/Stop/RunDue, the old AppSettings.WatchFolders migrated once), MatPaperTaskService (MatPaper's
                       own tasks of the open MatPaper library: checks a MatPaper library, an administrator with the feature `tasks`, a key that may write for a
                       change – /me through MatPaperClient (MatPaperAccount.IsAdmin, `tasks`), LibraryService.SecretOf gives the key –; rules, groups with their order, exports, the history, cancel, connections, the choices of
                       the forms; MatPaper's field errors as BusinessException.Errors keyed by its dotted names, which the forms use as field names), TextService (background reader: library cache, MatPaper's text or here; suggestions into
                       an untouched inbox document of Eingang/), PreviewService (thumbnails in the cache, pages), SampleDocuments, SettingsService,
                       AccessPolicy (LockConfiguration, DisableCloud, DisableUpdates, DisableDelete, DisableMatPaper), CloudSyncService +
                       CloudSyncItems, UpdateService, AutostartService, InstallService, InstallerOptions, MacAppBundle, Database
src/MatPaper          the app (Avalonia): App (start, single instance, setup, tray, the task scheduler), MainWindow (title bar with the library chooser,
                       DocumentSidebar, page host with history), Pages/ (DocumentsPage: tiles or list, toolbar, actions, drop of files, drag onto a
                       tag, "Exportieren …", the inbox's filter "Wartend/Ignoriert" for MatPaper; DocumentPage: pages + form in tabs, suggestions, Übernehmen –
                       MatPaper: the card "Von MatPaper vorgeschlagen" with proposals, storage location, keep/refile, Neu analysieren, Texterkennung starten,
                       Ignorieren/Wiederherstellen; e-invoice facts + XML on Rechnung; owner, common, storage location and the public links on Datei;
                       Nächste freie Nummer –; CatalogPage + CatalogForm for all four kinds (MatPaper: e-mail, phone, address, gemeinsam); SearchesPage +
                       SearchForm; ImportPage (drop field, a line about the import tasks); TaskPages: TasksPage (sections –
                       "Auf diesem Computer" = LocalTasksSection, "In MatPaper" = MatPaperTasksSection with a MatPaper library open, tabs only with more
                       than one) + TaskForm (Allgemein, Quelle/Ziel, Ablage/Auswahl, Verlauf = TaskRunsView) + TaskTexts; MatPaperTaskPages (the section:
                       tabs Import-Regeln – groups with their rules –, Export-Aufgaben, Verlauf with the log, Verbindungen; a note + "In MatPaper öffnen"
                       for a non-administrator; asks again every 3 s while something is busy) + MatPaperTaskForms (MatPaperForm base; rule form: Allgemein,
                       Quelle, Auswahl with Vorschau, Danach, Ablage, Verlauf; group form with Regeln up/down/take/release; export form backup/export;
                       connection form with "Im Browser verbinden" for OAuth); LibrariesPage + LibraryForm (In MatPaper öffnen); TrashPage + BlocklistPage (Gesperrte Inhalte); DeleteQuestions; SettingsPage; AboutPage),
                       Controls/ (DocumentSidebar, DocumentImages, NameBox, TagEditor, DateBox, PageFrame, EntryList, DataTable, ListToolbar, Pager,
                       ActionBar, FormFields with ShowErrors, MatPaperPickers: RefBox, TagChecks, CronBox, …), Dialogs/ (ChooseDialog, ConfirmDialog, FolderPicker, FilePicker,
                       BrowseDialog – MatPaper's folder, share and mailbox pickers), Tray/, Setup/, SelfTest, Snapshot,
                       TrayBehavior ("Anwendung ins Tray minimieren": AppSettings.MinimizeToTray, installer.json `minimizeToTray` – on by default,
                       autostart off –, `--minimize-to-tray=yes|no`, the setup's option "tray", Einstellungen › Allgemein; on – the tray icon, the X
                       hides the window, a start in the background stays hidden, macOS: in the Dock only while the window is open (NSApplication
                       activation policy, objc) –; off – no tray icon, closing ends MatPaper like "Beenden" (MainWindow.ExitRequested →
                       App.ExitApplication), every start shows the window, an ordinary Dock app; ApplyTrayIcon on SettingsService.Changed – the
                       TrayIcon object stays, notifications are MatNotification windows. The same option in every desktop app, MatLauncher asks it)
tests/                 MatPaper.Tests, MatPaper.UiTests
docs/                  FORMAT.md (the library format), images/ (snapshots)
```

## Rules

- **The files are the truth.** The index (`DocumentIndex`) is a cache per computer; never put a database on the share. Every write to a library
  goes through `IDocumentSource` (the file moved, the sidecar written atomically, then a journal line of THIS device), then the index.
- Business layer: **static classes** only; no SQL / file I/O in models or UI; **every permission and policy check in the business layer**
  (`AccessPolicy`, `LibrarySession.EnsureWritable`, `CanChangeFiling`), the UI only hides what is not allowed.
- Names say what things are; avoid needless nesting; Microsoft C# conventions; `BusinessException(message, field)` for errors a person can fix
  (the UI shows it at the field via `FormFields`).
- UI: CRUD = list page (toolbar with search/filter/sort above, actions below left from positive to negative with delete separated, pagination
  below right) + form page (Speichern, Zurück, gap, Löschen); tabs for areas; only the fields that matter show; icons from the MatDesktop sprite;
  colours only from MatDesktop resources (`Use(...)`), except the colours of tags/projects (the person's own) and the white of a page.
  About opens from the version at the foot of the menu. No command palette.
- **Tasks** (Aufgaben) belong to this computer (its data folder, never the cloud or the library: the folders are this computer's); a task runs only while
  its library is open (`LibraryId` null: any – the migrated watched folders). Import folders and export targets must lie outside every library; the export
  manifest `.thixpaper-export.json` lives in the target, not in the library format. MatPaper's own server-side tasks are the second section of
  `TasksPage` (`MatPaperTasksSection`, `MatPaperTaskService`), never mixed into `TaskService`: they are instance-wide, for MatPaper's administrators, and
  MatPaper checks their values – the forms register their fields under MatPaper's dotted names (`mail.host`), so every refusal lands at its field.
- Versioning: release `<major>.<minor>.<build>-<date>` (main), nightly `nightly-<build>-<date>` (dev), local `local-<date>`.
- Git: branches `main` (release) and `dev` (nightly). Commits only under the owner's name – no co-author trailers, no assistant names in commits,
  PRs or branch names.
