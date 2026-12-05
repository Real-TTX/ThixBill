# The library format

A ThixBill library is a folder anyone can read without ThixBill: every record is a JSON file named after what it is, the PDF of an issued document lies
beside it, the receipts of an expense beside the expense. There is **no database in the library** – the index each computer keeps
(`index.json` in its own data folder) is a cache made again from the files at any time. Several computers open the same folder (a NAS share) at once.

```
Firma.json                                        the company: address, bank, tax, the paper, number ranges, texts
Logo.png | Logo.svg                               the logo of the paper (Firma.json names it)
Kunden/K-0001 Beispiel GmbH.json                  a customer
Artikel/L-100 Gestaltung.json                     a product or service
Rechnungen/2026/RE-2026-0001 Beispiel GmbH.json   an issued invoice or cancellation invoice
Rechnungen/2026/RE-2026-0001 Beispiel GmbH.pdf    its PDF as it was issued (ZUGFeRD PDF/A-3 with factur-x.xml inside)
Rechnungen/Entwürfe/2026-12-05 Beispiel GmbH 1a2b3c.json   a draft (no number yet; the end is the start of its id)
Angebote/2026/AN-2026-0001 Beispiel GmbH.json     an issued quote (+ .pdf); drafts in Angebote/Entwürfe
Serien/Wartung Beispiel GmbH.json                 the template of a series
Ausgaben/2026/2026-12-05 Telekom.json             an expense
Ausgaben/2026/2026-12-05 Telekom - Beleg.pdf      its receipt (a second one: "- Beleg 2.pdf")
.thixbill/library.json                            the library: id, name, created, format version
.thixbill/journal/<device>.jsonl                  what each computer did (one file per computer, one line per change)
.thixbill/numbers/<range>/<number>                a number given (made exclusively – see below)
.thixbill/numbers/serien/<series> <date>          a date of a series that was turned into an invoice
.thixbill/trash/<yyyy-MM-dd HHmmss>/…             what was deleted, with its PDF or receipts, in its old place
```

Names are made safe for every file system (no `/ \ : * ? " < > |`, no dot or space at the end, at most 90 characters). Two records that would get the
same name: the second one gets the start of its id (`… 1a2b3c.json`). **The identity of a record is the `id` inside the file, never its name**: a
customer renamed, an expense with another date, a draft that is issued move to their new name (with their PDF and receipts).

## The records

All files are UTF-8 JSON, indented, camelCase, enums as their names (`"status": "Open"`), dates as `yyyy-MM-dd`, money as numbers (`297.5`).
Unknown properties are ignored when read. The shapes are `src/ThixBill.Core/Models/Billing.cs` and `Company.cs`; MatBill's app API speaks the same
JSON (docs/MATBILL-API.md).

Every record has `id` (GUID), `revision` (raised by every save), `updatedAt` and `updatedBy` (the computer). A save carries the revision it started
from; when the file has another one now, the save is refused ("Das wurde inzwischen auf BEN-MAC geändert") – a share has no locks one can trust, so
nobody locks anything and nobody overwrites another computer's change.

| Record | Folder | What matters |
|---|---|---|
| `Customer` | `Kunden` | `number` from the customer range, `kind` Company/Person, address, `vatId`, `buyerReference` (Leitweg-ID), `paymentTermDays` |
| `Product` | `Artikel` | `name`, `unit`, `unitPrice` (net), `taxRate`, `isActive` |
| `BillDocument` | `Rechnungen`, `Angebote` | `type` Invoice/Cancellation/Quote, `status`, `number` (empty for a draft), `recipient` (a copy of the address), `lines`, the totals (`netTotal`, `taxTotal`, `grossTotal`, worked out again at every save: tax once per rate), `payments`, `cancelsId`/`cancellationId`, `quoteId`/`invoiceId`, `recurringId` + `recurringDate` |
| `RecurringInvoice` | `Serien` | `interval`, `startDate` (the anchor of every date), `nextRunDate`, `endDate`, `issueAutomatically`, the template |
| `Expense` | `Ausgaben` | `date`, `supplier`, amounts (`netAmount` + `taxAmount` = `grossAmount`), `receipts` (file names beside it), `needsReview` |
| `Company` | `Firma.json` | address, bank, tax, `smallBusiness`, the paper (`logoFile`, `accentColor`, `design`…), the number patterns, the texts |

**An issued document never changes again** – only its `status`, `payments`, `sentAt` and the link to its cancellation are written after it was issued.
A mistake is cancelled: a cancellation invoice of its own (`type` Cancellation, own number, negative quantities, `cancelsNumber`).

## Numbers

A number is taken by **making its file exclusively** (`.thixbill/numbers/rechnungen/RE-2026-0042`, `FileMode.CreateNew`): the file system – also the SMB
server of a NAS – lets exactly one computer make it, so two computers that issue at the same moment never get the same number; the second one takes the
next. The file says who took it (`{ number, recordId, device, time }`) and stays for good. The next counter of a period is above every claim of that period
and every number on a document (a document copied in by hand without a claim counts too). A number taken for a document that could not be written is
given back (its claim file removed) – a gap is possible, a number twice is not.

Ranges: `rechnungen` (invoices and cancellations), `angebote`, `kunden`. Patterns: `{YYYY}` `{YY}` `{MM}` and one counter `{NNNN}` (the Ns are the
digits); with the year the counter starts again every year, with the month every month (as in MatBill).

The runs of series are taken the same way (`.thixbill/numbers/serien/<series id> <date>`): every computer that has the library open makes the invoices of
due dates, and a date is turned into an invoice once.

## The journal

Every computer appends one line per change to **its own** file (`.thixbill/journal/<device id>.jsonl`), never to another's:

```json
{"t":"2026-12-05T10:14:03+01:00","c":"Issued","p":"Rechnungen/2026/RE-2026-0042 Beispiel GmbH.json","i":"7c0…","s":"Ausgestellt als RE-2026-0042","d":"ANNA-PC"}
```

`c` is Saved, Moved (`f` = from), Deleted, Issued, Cancelled, Payment, Number or Company. The others read only whole new lines (a line being written is
read next time), and look at the library again: that is how a change on one computer shows on the others within seconds. The journals are also the
history of a record (the tab "Verlauf"). The files are the truth; the journal only says where to look.

## Cloud libraries

A cloud library is such a folder on this computer; ThixCloud (MatCloud's general sync, app `bill`) keeps it the same on every device of the account:
collection `files`, key `<library id>/<path>`, data the file in base64, ContentHash its SHA-256. The last writer wins (by the time of the file). The
trash travels not; a file larger than one item (about 1.4 MB) stays on its computer and the status says so. A folder without its `.thixbill/library.json`
sends nothing – above all no deletions. What this computer sent or took is in `mirror.json` beside its index, never in the library.

## Versions

`.thixbill/library.json` has `formatVersion` (1). A ThixBill that finds a higher one opens the library read only.
