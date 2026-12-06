# CLAUDE.md

Guidance for working in this repository. Keep it in sync with the code: update it whenever architecture, interfaces or conventions change.

## What ThixBill is

An **invoicing app** for **Windows and macOS** (desktop app with a window; a tray / menu bar icon only with "Anwendung ins Tray minimieren",
off by default) – the desktop sister of MatBill
(`../MatBill`): invoices, quotes and cancellation invoices with ZUGFeRD / XRechnung, payments, series, expenses with receipts, customers,
products, the company, an export for the tax advisor. A **library** is a folder of human-readable files – every record a JSON file named
after what it is, the PDF beside it – with `.thixbill/` (manifest, journals per device, number claims, trash): [docs/FORMAT.md](docs/FORMAT.md).
**No database in the library**; each computer keeps an index (`index.json`) as a cache. A library lives in a **folder** here, in a **cloud
library** (a local folder ThixCloud mirrors file by file), on an **SMB share** (several computers at once) or in **MatBill** (its app API
`/api/app/v1`: [docs/MATBILL-API.md](docs/MATBILL-API.md), MatBill `docs/APP-API.md`). **ThixCloud** = MatCloud (sibling repository
`../MatCloud`, app id `bill`, contract 1.22.0, the general sync). UI language German, documents German; code, comments and identifiers English.

Stack: **.NET 10**, C#. Desktop: **Avalonia 11.3** with **MatDesktop** (the desktop toolkit of MatDesign), SQLite (Microsoft.Data.Sqlite, only
the list of libraries), **QuestPDF** (Community licence, set in `InvoicePdf`'s static constructor), **ZUGFeRD-csharp**, **PdfPig** – the same
document code as MatBill (`InvoicePdf`, `EInvoice` are ports of MatBill's `Services/InvoicePdf.cs` and `EInvoice.cs`; `Billing/` is a copy of
MatBill.Core's `Billing`: change both when the arithmetic, the paper or the e-invoice changes). The scaffolding (setup, updates, autostart, tray,
self test, snapshots, CI) came from ThixPhoto (ThixSync); the app follows MatDesign's rules DESK, TRAY, SETUP.

## Build / run / test

- `dotnet build ThixBill.slnx` – expected: 0 warnings, 0 errors. On Windows the projects target `net10.0-windows10.0.19041.0`, elsewhere
  `net10.0` (`DesktopTargetFramework` in `Directory.Build.props`).
- `dotnet test ThixBill.slnx`:
  - `tests/ThixBill.Tests` (no UI): the format (`FormatTests`: paths and safe names, the counter of a pattern, claims and their release, tax
    once per rate, series dates, amounts, texts, footer, journals), folder libraries (`LibraryTests`: readable files and the ZUGFeRD PDF read
    back, an issued document never changes, **two computers never give the same number** (40 claims at once), a change of another computer and an
    older save refused, cancelling, payments, quote → invoice, small business, a series making each date once on two computers, receipts renamed
    with their expense, a supplier's e-invoice as an expense, files written by hand, the index cache, the export, policies and a read-only library,
    the sample library), MatBill against `FakeMatBill` (`MatBillTests`: the sign-in in the browser (device/start, device/poll), key and right, the address of MatBill's web UI and of every item there (`/Open/<kind>/<id>`), numbers and PDFs of the server, the change feed, conflicts,
    no part payments and the 204 of a payment taken back, series never run here, receipts), ThixCloud against `FakeCloud` (`CloudSyncTests`:
    libraries without secrets, a cloud library carried file by file to another device and back, paths from the cloud never leaving the library,
    a removed library), setup/autostart/updates (`PlatformTests`). No internet, no accounts.
  - `tests/ThixBill.UiTests`: the UI rendered headless (`WindowTests`: first start, an invoice written, previewed, issued and paid in parts,
    cancelling with a reason, a customer form, receipts becoming expenses, the company page with patterns and the sample paper, the menu with the
    years and the keys, the overview, a read-only library, every page light/dark, About from the version, no colour of its own, "Anwendung ins Tray
    minimieren" off by default and turned on and off again, the setup's options; every test ends
    with no exception a handler threw on the dispatcher – `TestApp.LateErrors`), `TitleBarTests`, `LibrarySignInTests` (the MatBill form signs in
    in the browser: code card, MatBill's page opened, the key taken; „In MatBill öffnen“ of the list and the form opens MatBill's web UI), `OpenInMatBillTests` (the item pages of a MatBill
    library against `FakeMatBill`, linked from ThixBill.Tests: a customer and an invoice open `/Open/<kind>/<id>`; none for a new item or a folder library).
  Tests never touch real data, the Keychain, the registry or LaunchAgents (`TestData`). `SampleLibrary` (Core) makes "Nordlicht Design"
  through the services (company, four customers, four products, invoices paid/open/overdue/cancelled, quotes, a draft, a series, expenses):
  tests, self test and snapshots use it.
- **Snapshots:** `dotnet run --project src/ThixBill -- --snapshot docs/images` draws every window headless (light, dark) from the sample
  library with pinned clock 12.11.2026 14:32, version 1.0.0, computer ANNA-PC. A new page: add it to `Snapshot.cs` (`ThemedPictures`).
- `ThixBill.exe --self-test <report>` checks the published (trimmed) program (JSON, SQLite, the sample library, QuestPDF, ZUGFeRD read back with
  PdfPig, XRechnung, the export ZIP, token store, shortcuts, every window); CI runs it after every Windows publish.
- **The MatCloud contract** (`src/ThixBill.Core/MatCloud/`) is a COPY: never edit it here. Change it in MatCloud and copy it again with
  `node ../MatCloud/tools/contract-copy.js src/ThixBill.Core`. Collections: `libraries`, `files`.
- **MatDesktop** (`src/ThixBill/MatDesktop/`) is a COPY from MatDesign: never edit it here (the sidebar is our own `Controls/BillSidebar`).
- Icons: `cd tools && npm install && node logo.js && node render-icons.js` renders `branding/*.svg` into `branding/png` and `src/ThixBill/Assets`
  (accent `#1E3A8A`, a deeper navy than MatBill's blue). render-icons.js uses Playwright's headless shell, never Edge with a fresh profile.
- `THIXBILL_DATA_DIR=<folder>` runs an own instance with its own data (and its own device id: a second "computer").
- `scripts/package-macos.sh` builds `ThixBill.app`, the update zip and the dmg. Whether the app shows in the Dock is not in Info.plist:
  "Anwendung ins Tray minimieren" decides at run time (`TrayBehavior`).

## Map

```
src/ThixBill.Core      (no UI) models, business layer (static classes), library format, documents, sources, infrastructure, native code
  MatCloud/            COPY of MatCloud's contract (CloudApps.Bill, general sync, sign-in, CloudHandoff)
  Models/              Billing (IBillRecord with Id/Revision/UpdatedAt/UpdatedBy, Customer, Product, Recipient, DocumentLine, BillDocument with
                       DocumentType Invoice/Cancellation/Quote and DocumentStatus, Payment, RecurringInvoice, Expense), Company (Firma.json), Library
                       (LibraryKind Folder/NetworkShare/MatBill/Cloud), AppSettings, SyncState, InstallerConfig, BusinessException
  Billing/             COPY of MatBill.Core: InvoiceMath (tax once per rate), NumberPattern ({YYYY}{YY}{MM}{NNNN}, German problems), Amount, Recurrence
  Files/               the format: LibraryLayout (PathOf a record, SafeName, PdfOf, ReceiptPathOf, folders), LibraryFiles (JSON options of the format
                       and of MatBill's API, atomic writes), LibraryJournal (own file per device, whole lines, HistoryOf), NumberClaims (FileMode.CreateNew
                       per number; ranges rechnungen/angebote/kunden/serien)
  Documents/           Paper (a document as printed; DocumentFormat, DocumentFooter, DocumentTexts), InvoicePdf (QuestPDF, DIN 5008, PDF/A-3b,
                       RenderImages for the previews), EInvoice (CII XML, Embed as factur-x.xml, Read of a supplier's e-invoice or PDF)
  Sources/             IBillSource (the contract of a library: Scan/Poll, SaveAsync with the expected revision, Delete into the trash, Issue/Cancel with
                       a renderer, ApplyAsync of a DocumentAction (payment, status, sent), InvoiceQuote, PDFs, company and logo, receipts, TryClaimRun,
                       HistoryOf), FolderSource (folder, share, cloud folder: files named after their content, moved with PDF and receipts when the name
                       changes, a save over another revision refused, a journal line per change, numbers by claim), MatBillClient + MatBillSource (the
                       app API; the change feed with a cursor; German messages of MatBill's codes; a DELETE answers 204)
  Infrastructure/      LibraryIndex (records with path and file stamp in memory + index.json per library on this computer), AppStore (thixbill.db:
                       the libraries with their protected secrets and sync state), AppPaths, AppInfo, AppClock (Today is a DateOnly), SettingsStore,
                       TokenStore (DPAPI / Keychain), CloudClient, Log, ProblemReports
  Platform/            NetworkShares (SMB connect on Windows, mount on macOS), StorageException, FileSystemActions, Windows/, Mac/
  Business/            LibraryService (CRUD of libraries, open, scan, watch loop: journals every WatchIntervalSeconds, a full scan every two minutes,
                       the due series every 30 minutes; CheckMatBillAsync; WebUrl = MatBill's web UI of a MatBill library, WebUrlOf(item) = the item's page there,
                       `<server>/Open/<kind>/<id>` with MatBillKindOf (null outside MatBill and for an unsaved item); DefaultCloudFolder), LibrarySession (the open library; ChangeOneByOneAsync),
                       CustomerService + ProductService, DocumentService (New/CopyOf, SaveDraftAsync, ProblemsOf, IssueAsync, CancelAsync,
                       Add/RemovePaymentAsync, SetQuoteStatusAsync, InvoiceQuoteAsync, MarkSentAsync, DeleteDraftAsync, PdfAsync, PreviewAsync, Xml,
                       RenderIssued = ZUGFeRD PDF), RecurringService (RunDueAsync with claimed runs), ExpenseService (Amounts, CreateFromFileAsync,
                       receipts), CompanyService (Firma.json, logo, SamplePagesAsync), ReportService (OverviewOf, ExportYearAsync, CSVs), SampleLibrary,
                       CloudSyncService + CloudSyncItems (libraries) + CloudLibraryMirror (files of cloud libraries), AccessPolicy, SettingsService,
                       UpdateService, AutostartService, InstallService, InstallerOptions, MacAppBundle, Database, Format
src/ThixBill           the app (Avalonia): App (start, single instance, setup, tray; series and cloud files events), MainWindow (title bar with the
                       library chooser, BillSidebar, page host with history), Pages/ (OverviewPage, DocumentsPage + DocumentForm (draft in tabs Dokument,
                       Texte, Vorschau, Verlauf; issued: Dokument, Zahlungen, Verlauf; one action row whose buttons show by state), RecurringPage + Form,
                       ExpensesPage + Form (drop files), CustomersPage + Form, ProductsPage + Form, ExportPage, CompanyPage (tabs, sample paper),
                       LibrariesPage + LibraryForm („In MatBill öffnen“ in the action bar and beside the sign-in), SettingsPage, AboutPage; the item
                       forms have „In MatBill öffnen“ after „Zurück“: OpenInMatBill.Create/Update, PageFrame.FormActions(..., more)), Controls/ (BillSidebar (Ablage by year), LineEditor (positions with live
                       totals), PaperView (the pages of a PDF as pictures), BillCells (money, dates, state pills), PageActions (run with the message at
                       its field), PageFrame, EntryList, DataTable, ListToolbar, Pager, ActionBar, FormFields, StatePill/StatTile, …), Dialogs/
                       (ChooseDialog, ConfirmDialog, AskTextDialog, FilePicker, FolderPicker), Tray/, Setup/, SelfTest, Snapshot,
                       TrayBehavior ("Anwendung ins Tray minimieren": AppSettings.MinimizeToTray, installer.json `minimizeToTray` – off by default,
                       autostart off too: an ordinary program –, `--minimize-to-tray=yes|no`, the setup's option "tray", Einstellungen › Allgemein; on –
                       the tray icon, the X hides the window, a start in the background stays hidden, macOS: in the Dock only while the window is open
                       (NSApplication activation policy, objc) –; off – no tray icon, closing ends ThixBill like "Beenden" (MainWindow.ExitRequested →
                       App.ExitApplication), every start shows the window – also the restart after an update –, an ordinary Dock app; ApplyTrayIcon on
                       SettingsService.Changed – the TrayIcon object stays, notifications are MatNotification windows. The same option in every Thix app,
                       ThixLauncher asks it)
tests/                 ThixBill.Tests (FakeCloud, FakeMatBill), ThixBill.UiTests
docs/                  FORMAT.md, MATBILL-API.md, images/ (snapshots)
```

## Rules

- **The files are the truth.** The index is a cache per computer; never put a database on the share. Every write goes through `IBillSource`
  (the file atomically, then a journal line of THIS device), then the index. A save carries the revision it started from; another revision in the
  library is refused, naming the computer – nothing is locked, nothing overwritten.
- **Numbers are claimed, never counted locally**: `NumberClaims.Claim` makes the number's file exclusively; a number taken for a document that could
  not be written is released (only that record's claim). A series date is claimed the same way. MatBill gives its own numbers.
- **An issued document never changes**: only status, payments, `sentAt` and the link to its cancellation. A mistake is cancelled (a cancellation
  invoice with negative quantities). Drafts only are deleted (into the trash).
- **Cloud libraries**: a folder without `.thixbill/library.json` sends nothing (above all no deletions); the folder of an existing cloud library
  cannot change (its mirror state would look like everything deleted); paths from the cloud are checked (`CloudLibraryMirror.TryParseKey`).
- Business layer: **static classes** only; no SQL / file I/O in models or UI; **every permission and policy check in the business layer**
  (`AccessPolicy`, `LibrarySession.EnsureWritable`), the UI only hides what is not allowed.
- Names say what things are; avoid needless nesting; Microsoft C# conventions; `BusinessException(message, field)` for errors a person can fix
  (the UI shows it at the field via `FormFields` / `PageActions.RunAsync`).
- UI: CRUD = list page (toolbar with search/filter/sort above, actions below left from positive to negative with delete separated, pagination
  below right) + form page (Speichern, Zurück, gap, Löschen); tabs for areas; only the fields that matter show (a quote has no payment term, a
  small business no tax column); icons from the MatDesktop sprite; colours only from MatDesktop resources (`Use(...)`, checked by a UI test).
  A control that is added to a panel more than once must be built once (Avalonia refuses a second parent: build action rows and views in the
  constructor and switch visibility). About opens from the version at the foot of the menu. No command palette.
- Versioning: release `<major>.<minor>.<build>-<date>` (main), nightly `nightly-<build>-<date>` (dev), local `local-<date>`.
- Git: branches `main` (release) and `dev` (nightly). Commits only under the owner's name – no co-author trailers, no assistant names in commits,
  PRs or branch names.
