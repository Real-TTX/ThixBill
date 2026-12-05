using ThixBill.Core.Files;
using ThixBill.Core.Infrastructure;
using ThixBill.Core.Models;

namespace ThixBill.Core.Sources;

/// <summary>A change of an issued document that is no edit of its content: a payment, the answer to a quote, a note that it was sent.</summary>
public abstract record DocumentAction(string Summary)
{
    public sealed record AddPayment(Payment Payment, string Text) : DocumentAction(Text);

    public sealed record RemovePayment(Guid PaymentId, string Text) : DocumentAction(Text);

    public sealed record SetStatus(DocumentStatus Status, string Text) : DocumentAction(Text);

    public sealed record MarkSent(string Text) : DocumentAction(Text);
}

/// <summary>The logo of the company as the paper needs it: the bytes and whether they are an SVG.</summary>
public sealed record LogoImage(byte[] Bytes, bool IsSvg);

/// <summary>
/// Where the records of a library live and how ThixBill reaches them: a folder (this computer, a drive, a NAS share, the local copy of a cloud library) or a
/// MatBill server. The business layer talks only to this; it checks every rule before, the source only keeps what it was given (a MatBill server checks again).
/// </summary>
internal interface IBillSource : IDisposable
{
    Library Library { get; }

    /// <summary>The folder of the library on this computer (a folder library), null for MatBill.</summary>
    string? Root { get; }

    /// <summary>Whether records can be changed (a read-only share, a library of a newer ThixBill).</summary>
    bool CanWrite { get; }

    /// <summary>The server gives numbers, draws the PDF and runs the series itself (MatBill); ThixBill only asks.</summary>
    bool IsServer { get; }

    /// <summary>Connects (mounts the share, checks the server) and makes the library's own folder when it is new.</summary>
    Task OpenAsync(CancellationToken cancellationToken);

    /// <summary>Brings the index up to date with the whole library.</summary>
    Task<ScanResult> ScanAsync(LibraryIndex index, IProgress<WorkProgress>? progress, CancellationToken cancellationToken);

    /// <summary>Takes what other computers changed since the last call (their journals, MatBill's change feed); true when something changed.</summary>
    Task<bool> PollAsync(LibraryIndex index, CancellationToken cancellationToken);

    /// <summary>
    /// Saves a record (a new one, or a change of the revision <paramref name="expectedRevision"/>; another revision in the library is a <see cref="BusinessException"/>
    /// naming who changed it). Returns the record as saved (its new revision) and puts it into the index.
    /// </summary>
    Task<T> SaveAsync<T>(LibraryIndex index, T record, long expectedRevision, string summary, CancellationToken cancellationToken)
        where T : class, IBillRecord;

    /// <summary>Moves a record (with its PDF or receipts) into the trash of the library.</summary>
    Task DeleteAsync(LibraryIndex index, IBillRecord record, CancellationToken cancellationToken);

    /// <summary>
    /// Issues a draft: the next number of its range, the date, the PDF drawn by <paramref name="renderPdf"/> (a folder library; MatBill draws its own) – in one
    /// step, so a number is given only to a document that is written.
    /// </summary>
    Task<BillDocument> IssueAsync(LibraryIndex index, BillDocument draft, string numberPattern, Func<BillDocument, byte[]> renderPdf, CancellationToken cancellationToken);

    /// <summary>Cancels an issued invoice with the cancellation invoice <paramref name="cancellation"/> (a folder library gives its number and draws its PDF).</summary>
    Task<(BillDocument Cancelled, BillDocument Cancellation)> CancelAsync(LibraryIndex index, BillDocument invoice, BillDocument cancellation, string numberPattern,
        Func<BillDocument, byte[]> renderPdf, CancellationToken cancellationToken);

    /// <summary>A payment, the answer to a quote, a note that it was sent: <paramref name="changed"/> is the document as it is after it (a folder library writes it).</summary>
    Task<BillDocument> ApplyAsync(LibraryIndex index, BillDocument changed, DocumentAction action, CancellationToken cancellationToken);

    /// <summary>A draft invoice made from a quote (the quote becomes <see cref="DocumentStatus.Invoiced"/>).</summary>
    Task<BillDocument> InvoiceQuoteAsync(LibraryIndex index, BillDocument quote, BillDocument invoice, CancellationToken cancellationToken);

    /// <summary>The PDF of an issued document as it was issued; null when the library has none.</summary>
    Task<byte[]?> ReadPdfAsync(LibraryIndex index, BillDocument document, CancellationToken cancellationToken);

    /// <summary>The next customer number of the pattern (a folder library gives it exclusively, MatBill when the customer is saved: empty).</summary>
    Task<string> NextCustomerNumberAsync(string pattern, Guid customerId, CancellationToken cancellationToken);

    Task<Company> SaveCompanyAsync(LibraryIndex index, Company company, long expectedRevision, CancellationToken cancellationToken);

    Task<LogoImage?> ReadLogoAsync(LibraryIndex index, CancellationToken cancellationToken);

    /// <summary>Puts the logo into the library (null removes it) and returns the company with its <see cref="Company.LogoFile"/>.</summary>
    Task<Company> SaveLogoAsync(LibraryIndex index, byte[]? bytes, string extension, CancellationToken cancellationToken);

    /// <summary>Adds the file of a receipt to an expense (copied beside it) and returns the expense as saved.</summary>
    Task<Expense> AddReceiptAsync(LibraryIndex index, Expense expense, string sourceFile, CancellationToken cancellationToken);

    /// <summary>A file of a receipt on this computer (the file itself, or a download).</summary>
    Task<string> GetReceiptFileAsync(LibraryIndex index, Expense expense, string name, CancellationToken cancellationToken);

    /// <summary>
    /// Takes the run of a series for a date exclusively (a folder library: a claim file, like a number) – false when another computer took it, or when the server
    /// runs the series itself (MatBill).
    /// </summary>
    Task<bool> TryClaimRunAsync(Guid seriesId, DateOnly date, CancellationToken cancellationToken);

    /// <summary>The history of a record (the journals of every computer; MatBill: none here).</summary>
    IReadOnlyList<JournalEntry> HistoryOf(Guid id);
}
