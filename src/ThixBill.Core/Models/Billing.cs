using System.Text.Json.Serialization;
using ThixBill.Core.Billing;

namespace ThixBill.Core.Models;

/// <summary>
/// What every record of a library has: its id (the identity – never the file name, which follows the content), the revision that every save raises
/// (a save that started from an older revision is refused: another computer changed it meanwhile), when and on which computer it was saved last.
/// </summary>
public interface IBillRecord
{
    Guid Id { get; }

    long Revision { get; }

    DateTimeOffset UpdatedAt { get; }

    string UpdatedBy { get; }
}

/// <summary>The kinds of records of a library, each a folder of its own (docs/FORMAT.md).</summary>
public enum RecordKind
{
    Customer = 0,
    Product = 1,
    Document = 2,
    Recurring = 3,
    Expense = 4,
}

public enum CustomerKind
{
    Company = 0,
    Person = 1,
}

/// <summary>Who receives invoices. A document copies the address when it is written, so a later change of the customer never changes an issued invoice.</summary>
public sealed record Customer : IBillRecord
{
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>The customer number ("K-0001"), from the number range of the customers.</summary>
    public string Number { get; init; } = "";

    public CustomerKind Kind { get; init; } = CustomerKind.Company;

    /// <summary>The company, or the full name of a person.</summary>
    public string Name { get; init; } = "";

    /// <summary>The person to address at a company ("z. Hd. Frau Keller").</summary>
    public string ContactName { get; init; } = "";

    public string Email { get; init; } = "";

    public string Phone { get; init; } = "";

    public string Street { get; init; } = "";

    public string PostalCode { get; init; } = "";

    public string City { get; init; } = "";

    public string Country { get; init; } = "Deutschland";

    /// <summary>The VAT identification number of the customer (reverse charge within the EU).</summary>
    public string VatId { get; init; } = "";

    /// <summary>The Leitweg-ID of a public authority (or another buyer reference): every e-invoice to this customer carries it.</summary>
    public string BuyerReference { get; init; } = "";

    /// <summary>The payment term of this customer in days; null takes the one of the company.</summary>
    public int? PaymentTermDays { get; init; }

    public string Note { get; init; } = "";

    /// <summary>No longer offered in the pickers; its documents stay.</summary>
    public bool IsArchived { get; init; }

    public long Revision { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }

    public string UpdatedBy { get; init; } = "";

    [JsonIgnore]
    public string AddressLine => string.Join(", ", new[] { Street, $"{PostalCode} {City}".Trim() }.Where(part => part.Length > 0));

    /// <summary>The address as a document copies it.</summary>
    public Recipient ToRecipient() => new()
    {
        Name = Name,
        Contact = ContactName,
        Street = Street,
        PostalCode = PostalCode,
        City = City,
        Country = Country,
        Email = Email,
        VatId = VatId,
        CustomerNumber = Number,
    };
}

public enum ProductKind
{
    Service = 0,
    Product = 1,
}

/// <summary>A product or a service a position can be taken from. The position copies it: a later price change never changes a document.</summary>
public sealed record Product : IBillRecord
{
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>An item number of your own, optional.</summary>
    public string Number { get; init; } = "";

    public string Name { get; init; } = "";

    public string Description { get; init; } = "";

    public ProductKind Kind { get; init; } = ProductKind.Service;

    /// <summary>"Stunde", "Stück", "Pauschal", "Monat" …</summary>
    public string Unit { get; init; } = "";

    /// <summary>The net price of one unit.</summary>
    public decimal UnitPrice { get; init; }

    /// <summary>In percent: 19, 7 or 0.</summary>
    public decimal TaxRate { get; init; } = 19m;

    public bool IsActive { get; init; } = true;

    public long Revision { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }

    public string UpdatedBy { get; init; } = "";
}

/// <summary>The address as it stands on a document: copied from the customer when it is written, then the document's own.</summary>
public sealed record Recipient
{
    public string Name { get; init; } = "";

    public string Contact { get; init; } = "";

    public string Street { get; init; } = "";

    public string PostalCode { get; init; } = "";

    public string City { get; init; } = "";

    public string Country { get; init; } = "Deutschland";

    public string Email { get; init; } = "";

    public string VatId { get; init; } = "";

    public string CustomerNumber { get; init; } = "";

    /// <summary>The lines of the address field (DIN 5008); Germany is not written.</summary>
    public IReadOnlyList<string> Lines() => [.. new[]
    {
        Name,
        Contact,
        Street,
        $"{PostalCode} {City}".Trim(),
        string.Equals(Country, "Deutschland", StringComparison.OrdinalIgnoreCase) ? "" : Country,
    }.Where(line => line.Trim().Length > 0)];
}

/// <summary>One position of a document or of the template of a series.</summary>
public sealed record DocumentLine
{
    public Guid? ProductId { get; init; }

    public string Name { get; init; } = "";

    public string Description { get; init; } = "";

    public decimal Quantity { get; init; } = 1m;

    public string Unit { get; init; } = "";

    public decimal UnitPrice { get; init; }

    public decimal TaxRate { get; init; } = 19m;

    [JsonIgnore]
    public decimal Net => InvoiceMath.LineNet(Quantity, UnitPrice);

    [JsonIgnore]
    public LineAmounts Amounts => new(Quantity, UnitPrice, TaxRate);
}

/// <summary>An invoice, the cancellation of one, or a quote: they share the paper, the positions and the arithmetic.</summary>
public enum DocumentType
{
    Invoice = 0,

    /// <summary>A cancellation invoice: its own number, negative amounts, it names the invoice it cancels.</summary>
    Cancellation = 1,

    Quote = 2,
}

/// <summary>
/// Draft: it can be changed, has no number and can be deleted. Open: issued (number, date and the PDF are fixed for good): an invoice waits for the money, a
/// quote for an answer. The rest ends it. An issued document never changes again: an invoice is cancelled and written anew.
/// </summary>
public enum DocumentStatus
{
    Draft = 0,
    Open = 1,

    /// <summary>An invoice whose payments add up to its total.</summary>
    Paid = 2,

    /// <summary>An invoice with a cancellation invoice.</summary>
    Cancelled = 3,

    /// <summary>A quote the customer took.</summary>
    Accepted = 4,

    /// <summary>A quote the customer did not take.</summary>
    Declined = 5,

    /// <summary>A quote an invoice was made of.</summary>
    Invoiced = 6,
}

/// <summary>Money that came in for an invoice (a part or the whole).</summary>
public sealed record Payment
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public DateOnly Date { get; init; }

    public decimal Amount { get; init; }

    /// <summary>"Überweisung", "Bar", "PayPal" …</summary>
    public string Method { get; init; } = "Überweisung";

    public string Note { get; init; } = "";
}

/// <summary>
/// An invoice, a cancellation invoice or a quote. The totals are stored as well (a person reading the file sees them; the index lists them), but always
/// worked out again from the positions when it is saved.
/// </summary>
public sealed record BillDocument : IBillRecord
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public DocumentType Type { get; init; } = DocumentType.Invoice;

    /// <summary>The number; empty while it is a draft (it is given when the document is issued, so the range has no gaps).</summary>
    public string Number { get; init; } = "";

    public DocumentStatus Status { get; init; } = DocumentStatus.Draft;

    public Guid? CustomerId { get; init; }

    public Recipient Recipient { get; init; } = new();

    public string Title { get; init; } = "Rechnung";

    public DateOnly Date { get; init; }

    /// <summary>The date (or period) of the service: a German invoice has to name it.</summary>
    public DateOnly? ServiceFrom { get; init; }

    public DateOnly? ServiceTo { get; init; }

    /// <summary>An invoice: the days to pay.</summary>
    public int PaymentTermDays { get; init; } = 14;

    /// <summary>An invoice: by when it is to be paid.</summary>
    public DateOnly? DueDate { get; init; }

    /// <summary>A quote: the last day it stands.</summary>
    public DateOnly? ValidUntil { get; init; }

    public string IntroText { get; init; } = "";

    /// <summary>The payment terms of an invoice, the terms of a quote ({Days}, {DueDate}, {ValidUntil} are filled in on the paper).</summary>
    public string Terms { get; init; } = "";

    public string ClosingText { get; init; } = "";

    /// <summary>The reference of the buyer (Leitweg-ID, an order number): in the e-invoice (BT-10).</summary>
    public string BuyerReference { get; init; } = "";

    /// <summary>No tax is charged (small business, § 19 UStG); fixed when the document is issued.</summary>
    public bool TaxExempt { get; init; }

    public List<DocumentLine> Lines { get; init; } = [];

    public decimal NetTotal { get; init; }

    public decimal TaxTotal { get; init; }

    public decimal GrossTotal { get; init; }

    public List<Payment> Payments { get; init; } = [];

    public DateTimeOffset? IssuedAt { get; init; }

    /// <summary>When the last payment made it paid.</summary>
    public DateOnly? PaidDate { get; init; }

    public DateTimeOffset? CancelledAt { get; init; }

    public string CancelReason { get; init; } = "";

    /// <summary>A cancellation invoice: the invoice it cancels and its number (printed).</summary>
    public Guid? CancelsId { get; init; }

    public string CancelsNumber { get; init; } = "";

    /// <summary>A cancelled invoice: its cancellation invoice.</summary>
    public Guid? CancellationId { get; init; }

    /// <summary>An invoice made from a quote, and the quote's invoice.</summary>
    public Guid? QuoteId { get; init; }

    public Guid? InvoiceId { get; init; }

    /// <summary>The series that made it and the date of the series it stands for (a date is never invoiced twice).</summary>
    public Guid? RecurringId { get; init; }

    public DateOnly? RecurringDate { get; init; }

    /// <summary>A note for the people of the company (never printed).</summary>
    public string Note { get; init; } = "";

    /// <summary>When it was sent (by mail or by hand), as the person noted it.</summary>
    public DateTimeOffset? SentAt { get; init; }

    public long Revision { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }

    public string UpdatedBy { get; init; } = "";

    [JsonIgnore]
    public bool IsDraft => Status == DocumentStatus.Draft;

    [JsonIgnore]
    public bool IsQuote => Type == DocumentType.Quote;

    [JsonIgnore]
    public bool IsInvoice => Type is DocumentType.Invoice or DocumentType.Cancellation;

    [JsonIgnore]
    public decimal PaidAmount => Payments.Sum(payment => payment.Amount);

    /// <summary>What is still to be paid (0 for a draft, a quote or a cancelled invoice).</summary>
    [JsonIgnore]
    public decimal OpenAmount => Type == DocumentType.Invoice && Status is DocumentStatus.Open ? GrossTotal - PaidAmount : 0m;

    public bool IsOverdue(DateOnly today) => Type == DocumentType.Invoice && Status == DocumentStatus.Open && DueDate is { } due && due < today;

    public InvoiceTotals Totals() => InvoiceMath.Totals(Lines.Select(line => line.Amounts), TaxExempt);
}

public enum RecurringStatus
{
    Active = 0,
    Paused = 1,
    Ended = 2,
}

/// <summary>
/// A series: the template of future invoices. Each run makes an invoice of its own from the template; changing the template changes only what comes next.
/// </summary>
public sealed record RecurringInvoice : IBillRecord
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public string Name { get; init; } = "";

    public Guid? CustomerId { get; init; }

    public Recipient Recipient { get; init; } = new();

    public RecurrenceInterval Interval { get; init; } = RecurrenceInterval.Monthly;

    /// <summary>The first date of the series and the anchor of every later one.</summary>
    public DateOnly StartDate { get; init; }

    /// <summary>The last day on which an invoice may be made; null runs without end.</summary>
    public DateOnly? EndDate { get; init; }

    /// <summary>The date of the next invoice; null when the series has ended.</summary>
    public DateOnly? NextRunDate { get; init; }

    public RecurringStatus Status { get; init; } = RecurringStatus.Active;

    /// <summary>Issue each new invoice at once (number and PDF); otherwise it waits as a draft for a look.</summary>
    public bool IssueAutomatically { get; init; }

    public string Title { get; init; } = "Rechnung";

    public string IntroText { get; init; } = "";

    public string Terms { get; init; } = "";

    public string ClosingText { get; init; } = "";

    public int PaymentTermDays { get; init; } = 14;

    /// <summary>The invoice names the period it covers ("Leistungszeitraum 01.11. bis 30.11.2026").</summary>
    public bool StatePeriod { get; init; } = true;

    public List<DocumentLine> Lines { get; init; } = [];

    public int CreatedCount { get; init; }

    public DateTimeOffset? LastRunAt { get; init; }

    /// <summary>The problem of the last attempt; empty after a run that worked.</summary>
    public string LastError { get; init; } = "";

    public long Revision { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }

    public string UpdatedBy { get; init; } = "";

    [JsonIgnore]
    public decimal NetTotal => InvoiceMath.Totals(Lines.Select(line => line.Amounts)).Net;
}

public enum ExpenseStatus
{
    Open = 0,
    Paid = 1,
}

/// <summary>An expense: a receipt of a supplier with its amounts, the files of the receipt lie beside it.</summary>
public sealed record Expense : IBillRecord
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public DateOnly Date { get; init; }

    public string Supplier { get; init; } = "";

    public string Description { get; init; } = "";

    public string Category { get; init; } = "";

    /// <summary>The number of the supplier's invoice.</summary>
    public string ReceiptNumber { get; init; } = "";

    public decimal NetAmount { get; init; }

    public decimal TaxRate { get; init; } = 19m;

    public decimal TaxAmount { get; init; }

    public decimal GrossAmount { get; init; }

    public ExpenseStatus Status { get; init; } = ExpenseStatus.Paid;

    public DateOnly? PaidDate { get; init; }

    public string PaymentMethod { get; init; } = "Überweisung";

    /// <summary>The files of the receipt (their names in the folder of the expenses: <c>2026-12-05 Telekom - Beleg.pdf</c>).</summary>
    public List<string> Receipts { get; init; } = [];

    /// <summary>Read from a file and not checked yet by a person.</summary>
    public bool NeedsReview { get; init; }

    public string Note { get; init; } = "";

    public long Revision { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }

    public string UpdatedBy { get; init; } = "";
}
