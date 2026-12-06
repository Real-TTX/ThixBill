# MatBill as a library: the app API

ThixBill opens a **MatBill** server as a library: the documents stay in MatBill (one place where numbers are given), ThixBill lists, edits,
issues and cancels them through this API. It is MatBill's API for apps (`/api/app/v1`), next to the invoice requests of other programs
(`/api/v1`, MatBill `docs/API.md`). The JSON shapes are **ThixBill's library format** (docs/FORMAT.md, camelCase, enums as strings), so a
record from MatBill and one from a folder library are the same thing for ThixBill.

## Access

Each computer **signs in in the browser** – nobody copies a key (like ThixPhoto and ThixPaper):

1. ThixBill's library form (MatBill, „Im Browser anmelden“) calls `POST /api/app/v1/device/start` without a key:
   `{ "client": "thixbill", "deviceName": "ANNA-PC" }` → `{ "deviceCode", "userCode": "WXYZ-1234", "verificationUrl", "interval", "expiresIn" }`.
   A MatBill from before the sign-in answers 401/404 – ThixBill says it needs an update.
2. ThixBill shows the `userCode` and opens `verificationUrl` (MatBill `/Admin/Api/Link?code=…`); an **administrator** of MatBill, signed in as
   always, compares the code and allows (or denies) this computer.
3. Meanwhile ThixBill polls `POST /api/app/v1/device/poll` `{ "deviceCode" }` every `interval` seconds: `428 authorization_pending` while waiting,
   `200 { "token": "mbk_…", "accountName" }` once, `400 access_denied` / `400 expired_token` when denied, expired or fetched already.

The key is a normal API client of MatBill (*Einstellungen › API*, named „ThixBill · ANNA-PC“) with only the right **„Darf wie ein Programm alles
lesen und ändern (ThixBill)“** (`CanUseApp`); signing in the same computer again replaces its old key, revoking it there disconnects the computer.
ThixBill keeps the key protected on that computer (DPAPI / Keychain), never in the cloud; a library made with a hand-copied key keeps working.
Every call: `Authorization: Bearer mbk_…`. A key without the right answers `403 app_not_allowed`. Errors are JSON as in `/api/v1`:
`{ "error": "<code>", "message": "<sentence>" }`. The rate limit of `/api/v1` applies (120 calls a minute per address).

Every change through this API is done **as the client** ("API: ThixBill auf ANNA-PC") and goes to MatBill's activity log.

## Identities and revisions

- Every record has a GUID `id` (MatBill column `AppId`, unique, made for every existing row by the migration). A client may choose the id of a new
  record (`PUT` of an unknown id creates it), so ThixBill can save offline-made records without a second round trip.
- `revision` is a number that grows with every change of the record (MatBill: the ticks of `UpdatedDate`). A `PUT` carries the revision it
  started from; another one answers **`409 conflict`** with the record as it is now in `current` – nothing is saved.
- Numbers (customer, invoice, quote) are always given by MatBill; a number sent by the client is ignored.

## Calls

| Call | Answer |
|---|---|
| `GET /info` | `{ "server": "MatBill", "version": "0.1.123", "client": "ThixBill", "smallBusiness": false }` |
| `GET /company` | the company in ThixBill's `Company` shape (Firma.json), read only |
| `GET /company/logo` | the logo (`image/png`, `image/svg+xml` …) or `404` |
| `GET /changes?since=<cursor>` | everything changed after the cursor (empty: everything) – see below |
| `PUT /customers/{id}` | create or change a customer → the customer as saved |
| `DELETE /customers/{id}` | soft delete (`409 in_use` while a draft or series uses it) |
| `PUT /products/{id}` · `DELETE /products/{id}` | the same for products |
| `PUT /documents/{id}` | create or change a **draft** invoice or quote (`409 not_draft` for an issued one) |
| `DELETE /documents/{id}` | deletes a draft (`409 not_draft`) |
| `POST /documents/{id}/issue` | issues: number, date, stored PDF (ZUGFeRD as set in MatBill) → the document |
| `POST /documents/{id}/cancel` `{ "reason": "…" }` | cancels an issued invoice → `{ "cancelled": {…}, "cancellation": {…} }` |
| `POST /documents/{id}/payments` `{ Payment }` | a payment; MatBill knows no part payments: an amount below what is open is `422 partial_not_supported`; enough marks it paid → the document |
| `DELETE /documents/{id}/payments/{paymentId}` | takes the payment back (open again) → the document |
| `POST /documents/{id}/status` `{ "status": "Accepted" \| "Declined" \| "Open" }` | the answer to a quote → the document |
| `POST /documents/{id}/invoice` | a draft invoice made from a quote (once; the quote becomes `Invoiced`) → the invoice |
| `POST /documents/{id}/sent` | notes that it was sent → the document |
| `GET /documents/{id}/pdf` | the stored PDF of an issued document; for a draft a preview with the stamp ENTWURF |
| `PUT /recurring/{id}` · `DELETE /recurring/{id}` | the template of a series (MatBill runs the series itself, ThixBill never does) |
| `PUT /expenses/{id}` · `DELETE /expenses/{id}` | expenses |
| `POST /expenses/{id}/receipts` (multipart `file`) | adds a receipt file → the expense (its `receipts` names the files) |
| `GET /expenses/{id}/receipts/{name}` | the file of a receipt |

### The change feed

```json
{
  "cursor": "638999999999999999",
  "full": false,
  "hasMore": false,
  "customers": [ { Customer } ],
  "products": [ { Product } ],
  "documents": [ { BillDocument } ],
  "recurring": [ { RecurringInvoice } ],
  "expenses": [ { Expense } ],
  "deleted": [ { "kind": "Customer", "id": "…" } ]
}
```

Without `since` (or with a cursor the server no longer knows: `full: true`) it is the whole library; ThixBill replaces its index then. ThixBill
asks every few seconds while the library is open. At most 2000 records per answer; `hasMore: true` asks again with the new cursor (records saved at
the same moment as the last one all come along, so an answer can hold a few more). `deleted` names soft-deleted records and test invoices MatBill
deleted for good; `kind` is `Customer`, `Product`, `Document`, `Recurring` or `Expense`.

As built in MatBill: the cursor (the ticks of a time) stays **30 seconds behind MatBill's clock**, so that a save that committed late is not lost.
What changed within the last 30 seconds therefore comes again with the **same `revision`**: ThixBill takes a record whose revision it has as no
change. A cursor that is not a number or lies in the future is not known: `full: true`.

A `DELETE` answers `204`. Codes besides those above: `400 invalid_json`, `401 invalid_key`, `404 not_found`, `409 deleted` (a `PUT` of an id whose
record was deleted in MatBill – an id is never used again), `409 in_use`, `409 not_draft`, `409 not_cancellable`, `409 not_open`, `409 not_a_quote`,
`409 not_an_invoice`, `409 not_issued`, `409 already_invoiced`, `409 not_answerable`, `413 too_large` (a body above 4 MB), `422 invalid_request` with
`problems`, `422 type_mismatch` (an invoice cannot become a quote), `422 unknown_customer`, `422 not_issuable` with `problems`, `422 invalid_file`,
`429 rate_limited`. A `PUT` must carry exactly the revision MatBill has (`0` for a new record); any other answers `409 conflict` with `current`.

## How MatBill maps its data

- `BillDocument.type`: `Invoice`/`Cancellation` = MatBill `Invoice` (`Kind`), `Quote` = MatBill `Quote`.
- `status`: MatBill invoice `Draft/Open/Paid/Cancelled`, quote `Draft/Open/Accepted/Declined/Invoiced` (as MatBill names them).
- `payments`: a paid invoice has one payment (date = `PaidDate`, amount = the total, method "Überweisung" – also when a bank transaction paid it).
- `terms` = `PaymentTerms` of an invoice, `Terms` of a quote.
- Expenses: `receipts` are the names of the stored receipt files.
- A cancellation invoice is `Paid` at once in MatBill (it settles the pair) and has no `payments`.
- `updatedBy`: the MatBill user who changed it last; "MatBill" for a change through this API or by MatBill's scheduler (its activity log names the client).

## What MatBill cannot do (deviations, as built)

These fields are not kept by MatBill: it answers them as written here and ignores what ThixBill sends (MatBill `docs/APP-API.md` has the same list).

| Field | MatBill |
|---|---|
| `Customer.isArchived` | no archived customers: always `false` |
| `BillDocument.note` | no internal note on documents: always `""` |
| `BillDocument.recipient.vatId`, `recipient.customerNumber` | not on the document: the customer's (read only) |
| `BillDocument.buyerReference`, `serviceFrom`, `serviceTo` of a **quote** | a quote has none: empty (kept for invoices) |
| `BillDocument.paymentTermDays` of a quote | MatBill's invoice default; a quote's validity is `validUntil - date` (1 to 365 days; without `validUntil` MatBill's default) |
| `Payment` | one payment per paid invoice: its `id` is made by MatBill from the document's id (the id sent is not kept – take the id of the answer), `method` "Überweisung", no `note` |
| `RecurringInvoice.issueAutomatically` | MatBill issues every invoice of a series at once: always `true` |
| `RecurringInvoice.recipient` | the customer's address (read only); `customerId` is required (`422 unknown_customer`) |
| `Expense.paymentMethod` | not kept: always "Überweisung" |
| `Expense.receipts` | one file per expense: a second upload takes the place of the first |
| `Expense.category` | one of MatBill's categories (`GET /company` → `expenseCategories`), else "Sonstiges" |
| `Expense` amounts | kept as sent when `netAmount + taxAmount = grossAmount`, else worked out from the gross (from the net without one) |
| `Company` | read only; `revision` = the time of MatBill's settings file, `quoteClosingText` = MatBill's closing text of invoices |
| `DocumentLine.productId` | a product MatBill does not know is dropped from the position (the position stays) |

## MatBill's web UI ("In MatBill öffnen")

The libraries page (action bar) and the library form (beside „Im Browser anmelden“) open MatBill's web UI in the browser:
`LibraryService.WebUrl(library)` = the server address with a slash (`https://bill.example.com/`, MatBill `Pages/Index.cshtml`, the dashboard).

The detail pages of invoices, cancellation invoices, quotes, customers, products, expenses and series have „In MatBill öffnen“ too (icon
`external`, after „Zurück“; `Controls/OpenInMatBill`): it opens the item's page in MatBill. MatBill's record pages take its own row number
(`/Invoices/Edit?id=17`), which this API does not give; MatBill's page `GET /Open/{kind}/{appId}` takes the GUID (`AppId` = the item's `id`
here) and redirects to the edit page after MatBill's normal sign-in (MatBill `docs/APP-API.md`, "Opening a record in the web interface").
`LibraryService.WebUrlOf(item)` (the open library) / `WebUrlOf(library, item)` = `<server>/Open/<kind>/<id>`, `MatBillKindOf`:

| ThixBill | `kind` |
|---|---|
| `BillDocument` of type `Invoice` or `Cancellation` | `invoice` |
| `BillDocument` of type `Quote` | `quote` |
| `Customer` · `Product` · `Expense` · `RecurringInvoice` | `customer` · `product` · `expense` · `recurring` |

The button shows only in a MatBill library and for an item MatBill knows (saved: `revision` > 0, an `id`); a new item has none. An item
MatBill no longer has (deleted there meanwhile) opens MatBill's not-found page.
