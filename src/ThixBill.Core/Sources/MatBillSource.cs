using System.Globalization;
using ThixBill.Core.Files;
using ThixBill.Core.Infrastructure;
using ThixBill.Core.Models;
using ThixBill.Core.Platform;

namespace ThixBill.Core.Sources;

/// <summary>
/// A library in MatBill: the records stay on the server, the index follows its change feed. MatBill gives the numbers, draws the PDFs (ZUGFeRD as set
/// there), keeps the company and runs the series; ThixBill sends what a person did and takes what MatBill answers (docs/MATBILL-API.md).
/// </summary>
internal sealed class MatBillSource(Library library, string? apiKey) : IBillSource
{
    private const string CursorKey = "matbill-cursor";
    private readonly MatBillClient _client = MatBillClient.Create(library.ServerUrl, apiKey);
    private readonly string _receiptDirectory = Path.Combine(AppPaths.LibraryDirectory(library.Id), "receipts");
    private LogoImage? _logo;
    private bool _logoRead;

    public Library Library { get; } = library;

    public string? Root => null;

    public bool CanWrite { get; private set; }

    public bool IsServer => true;

    public async Task OpenAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(apiKey))
        {
            throw new StorageException(StorageErrorKind.Authentication, "Für diese Bibliothek ist auf diesem Computer kein API-Schlüssel gespeichert. Trage ihn in der Bibliothek ein.");
        }

        await _client.InfoAsync(cancellationToken);
        CanWrite = true;
    }

    public async Task<ScanResult> ScanAsync(LibraryIndex index, IProgress<WorkProgress>? progress, CancellationToken cancellationToken)
    {
        var company = await _client.CompanyAsync(cancellationToken);
        index.PutCompany(company, company.Revision.ToString(CultureInfo.InvariantCulture));
        _logoRead = false;
        var (added, changed, removed) = await TakeChangesAsync(index, index.GetState(CursorKey), cancellationToken);
        index.SetState("last-scan", AppClock.Now.ToString("O", CultureInfo.InvariantCulture));
        index.Save();
        return new ScanResult(added, changed, removed, 0, index.Count);
    }

    public async Task<bool> PollAsync(LibraryIndex index, CancellationToken cancellationToken)
    {
        var (added, changed, removed) = await TakeChangesAsync(index, index.GetState(CursorKey), cancellationToken);
        if (added + changed + removed > 0)
        {
            index.Save();
            return true;
        }

        return false;
    }

    private async Task<(int Added, int Changed, int Removed)> TakeChangesAsync(LibraryIndex index, string? cursor, CancellationToken cancellationToken)
    {
        int added = 0, changed = 0, removed = 0;
        for (var round = 0; round < 50; round++)
        {
            var changes = await _client.ChangesAsync(cursor, cancellationToken);
            if (changes.Full && round == 0)
            {
                removed += index.Count;
                index.Clear();
            }

            foreach (var record in changes.Customers.Cast<IBillRecord>().Concat(changes.Products).Concat(changes.Documents).Concat(changes.Recurring).Concat(changes.Expenses))
            {
                if (index.Entry(record.Id) is null)
                {
                    added++;
                }
                else
                {
                    changed++;
                }

                Put(index, record);
            }

            foreach (var deleted in changes.Deleted)
            {
                if (index.Entry(deleted.Id) is not null)
                {
                    index.Remove(deleted.Id);
                    removed++;
                }
            }

            cursor = changes.Cursor;
            index.SetState(CursorKey, cursor);
            if (!changes.HasMore)
            {
                break;
            }
        }

        return (added, changed, removed);
    }

    public async Task<T> SaveAsync<T>(LibraryIndex index, T record, long expectedRevision, string summary, CancellationToken cancellationToken)
        where T : class, IBillRecord
    {
        var path = record switch
        {
            Customer => "customers",
            Product => "products",
            BillDocument => "documents",
            RecurringInvoice => "recurring",
            Expense => "expenses",
            _ => throw new ArgumentException("unknown record", nameof(record)),
        };

        // MatBill compares the revision the change started from; the record carries it
        var sent = WithRevision(record, expectedRevision);
        var saved = await _client.PutAsync($"{path}/{record.Id:D}", sent, cancellationToken);
        Put(index, saved);
        return saved;
    }

    public async Task DeleteAsync(LibraryIndex index, IBillRecord record, CancellationToken cancellationToken)
    {
        var path = record switch
        {
            Customer => "customers",
            Product => "products",
            BillDocument => "documents",
            RecurringInvoice => "recurring",
            _ => "expenses",
        };
        await _client.DeleteAsync($"{path}/{record.Id:D}", cancellationToken);
        index.Remove(record.Id);
    }

    public async Task<BillDocument> IssueAsync(LibraryIndex index, BillDocument draft, string numberPattern, Func<BillDocument, byte[]> renderPdf, CancellationToken cancellationToken)
    {
        // the draft as ThixBill knows it goes first (MatBill issues what it has), then MatBill issues it with its own number and PDF
        var current = index.Find<BillDocument>(draft.Id);
        if (current is not null)
        {
            var asDraft = draft with { Status = DocumentStatus.Draft, IssuedAt = null, Revision = current.Revision };
            var saved = await _client.PutAsync($"documents/{draft.Id:D}", asDraft, cancellationToken);
            Put(index, saved);
        }

        var issued = await _client.PostAsync<BillDocument>($"documents/{draft.Id:D}/issue", null, cancellationToken);
        Put(index, issued);
        return issued;
    }

    public async Task<(BillDocument Cancelled, BillDocument Cancellation)> CancelAsync(LibraryIndex index, BillDocument invoice, BillDocument cancellation, string numberPattern,
        Func<BillDocument, byte[]> renderPdf, CancellationToken cancellationToken)
    {
        var result = await _client.PostAsync<MatBillCancelResult>($"documents/{invoice.Id:D}/cancel", new { reason = cancellation.CancelReason }, cancellationToken);
        Put(index, result.Cancelled);
        Put(index, result.Cancellation);
        return (result.Cancelled, result.Cancellation);
    }

    public async Task<BillDocument> ApplyAsync(LibraryIndex index, BillDocument changed, DocumentAction action, CancellationToken cancellationToken)
    {
        var id = changed.Id.ToString("D");
        var saved = action switch
        {
            DocumentAction.AddPayment payment => await _client.PostAsync<BillDocument>($"documents/{id}/payments", payment.Payment, cancellationToken),
            DocumentAction.RemovePayment payment => await RemovePaymentAsync(index, id, payment.PaymentId, cancellationToken),
            DocumentAction.SetStatus status => await _client.PostAsync<BillDocument>($"documents/{id}/status", new { status = status.Status.ToString() }, cancellationToken),
            DocumentAction.MarkSent => await _client.PostAsync<BillDocument>($"documents/{id}/sent", null, cancellationToken),
            _ => throw new ArgumentException("unknown action", nameof(action)),
        };
        Put(index, saved);
        return saved;
    }

    /// <summary>MatBill answers a taken-back payment with 204: the invoice as it is then comes with the change feed.</summary>
    private async Task<BillDocument> RemovePaymentAsync(LibraryIndex index, string id, Guid paymentId, CancellationToken cancellationToken)
    {
        await _client.DeleteAsync($"documents/{id}/payments/{paymentId:D}", cancellationToken);
        await PollAsync(index, cancellationToken);
        return index.Find<BillDocument>(Guid.Parse(id)) ?? throw new BusinessException("Die Rechnung gibt es in MatBill nicht mehr.");
    }

    public async Task<BillDocument> InvoiceQuoteAsync(LibraryIndex index, BillDocument quote, BillDocument invoice, CancellationToken cancellationToken)
    {
        var made = await _client.PostAsync<BillDocument>($"documents/{quote.Id:D}/invoice", null, cancellationToken);
        Put(index, made);
        await PollAsync(index, cancellationToken);
        return made;
    }

    public async Task<byte[]?> ReadPdfAsync(LibraryIndex index, BillDocument document, CancellationToken cancellationToken) =>
        (await _client.GetBytesAsync($"documents/{document.Id:D}/pdf", cancellationToken))?.Bytes;

    public Task<string> NextCustomerNumberAsync(string pattern, Guid customerId, CancellationToken cancellationToken) => Task.FromResult("");

    public Task<Company> SaveCompanyAsync(LibraryIndex index, Company company, long expectedRevision, CancellationToken cancellationToken) =>
        throw new BusinessException("Die Firmendaten einer MatBill-Bibliothek änderst du in MatBill.");

    public async Task<LogoImage?> ReadLogoAsync(LibraryIndex index, CancellationToken cancellationToken)
    {
        if (!_logoRead)
        {
            var file = await _client.GetBytesAsync("company/logo", cancellationToken);
            _logo = file is { } logo ? new LogoImage(logo.Bytes, logo.ContentType.Contains("svg", StringComparison.OrdinalIgnoreCase)) : null;
            _logoRead = true;
        }

        return _logo;
    }

    public Task<Company> SaveLogoAsync(LibraryIndex index, byte[]? bytes, string extension, CancellationToken cancellationToken) =>
        throw new BusinessException("Das Logo einer MatBill-Bibliothek änderst du in MatBill.");

    public async Task<Expense> AddReceiptAsync(LibraryIndex index, Expense expense, string sourceFile, CancellationToken cancellationToken)
    {
        var saved = await _client.UploadAsync<Expense>($"expenses/{expense.Id:D}/receipts", sourceFile, cancellationToken);
        Put(index, saved);
        return saved;
    }

    public async Task<string> GetReceiptFileAsync(LibraryIndex index, Expense expense, string name, CancellationToken cancellationToken)
    {
        var target = Path.Combine(_receiptDirectory, expense.Id.ToString("N"), LibraryLayout.SafeName(name, expense.Id));
        if (File.Exists(target))
        {
            return target;
        }

        var file = await _client.GetBytesAsync($"expenses/{expense.Id:D}/receipts/{Uri.EscapeDataString(name)}", cancellationToken)
            ?? throw new BusinessException($"Den Beleg „{name}“ gibt es in MatBill nicht mehr.");
        LibraryFiles.WriteBytes(target, file.Bytes);
        return target;
    }

    public Task<bool> TryClaimRunAsync(Guid seriesId, DateOnly date, CancellationToken cancellationToken) => Task.FromResult(false);

    public IReadOnlyList<JournalEntry> HistoryOf(Guid id) => [];

    public void Dispose() => _client.Dispose();

    private static void Put(LibraryIndex index, IBillRecord record) =>
        index.Put(record, $"matbill/{LibraryIndex.KindOf(record)}/{record.Id:N}", record.Revision.ToString(CultureInfo.InvariantCulture));

    private static T WithRevision<T>(T record, long revision)
        where T : class, IBillRecord => record switch
        {
            Customer customer => (T)(object)(customer with { Revision = revision }),
            Product product => (T)(object)(product with { Revision = revision }),
            BillDocument document => (T)(object)(document with { Revision = revision }),
            RecurringInvoice series => (T)(object)(series with { Revision = revision }),
            Expense expense => (T)(object)(expense with { Revision = revision }),
            _ => record,
        };
}
