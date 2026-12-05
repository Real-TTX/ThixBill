using System.Globalization;
using System.Text.RegularExpressions;
using ThixBill.Core.Billing;
using ThixBill.Core.Models;

namespace ThixBill.Core.Documents;

/// <summary>One position as the paper prints it.</summary>
public sealed record PaperLine(int Position, string Name, string Description, decimal Quantity, string Unit, decimal UnitPrice, decimal TaxRate, decimal Net);

/// <summary>
/// A document as it is printed: the one model the PDF and the preview draw. Made from an invoice, a cancellation, a quote, a draft or the template of a series
/// (a draft has no number yet and carries the stamp ENTWURF). Documents are German, whatever the computer speaks.
/// </summary>
public sealed record Paper
{
    public DocumentType Type { get; init; } = DocumentType.Invoice;

    public string Title { get; init; } = "Rechnung";

    public string Number { get; init; } = "";

    public string CustomerNumber { get; init; } = "";

    public DateOnly? Date { get; init; }

    public DateOnly? DueDate { get; init; }

    public int PaymentTermDays { get; init; }

    public DateOnly? ServiceFrom { get; init; }

    public DateOnly? ServiceTo { get; init; }

    public DateOnly? ValidUntil { get; init; }

    public IReadOnlyList<string> RecipientLines { get; init; } = [];

    public string IntroText { get; init; } = "";

    public string Terms { get; init; } = "";

    public string ClosingText { get; init; } = "";

    public IReadOnlyList<PaperLine> Lines { get; init; } = [];

    public InvoiceTotals Totals { get; init; } = InvoiceTotals.Empty;

    public bool TaxExempt { get; init; }

    public string TaxExemptNote { get; init; } = "";

    public bool IsDraft { get; init; }

    public bool IsCancelled { get; init; }

    public string CancelsNumber { get; init; } = "";

    public string BuyerReference { get; init; } = "";

    public string NumberLabel => Type == DocumentType.Quote ? "Angebotsnummer" : "Rechnungsnummer";

    public string DateLabel => Type == DocumentType.Quote ? "Angebotsdatum" : "Rechnungsdatum";

    public string TermsLabel => Type == DocumentType.Quote ? "Bedingungen" : "Zahlungsbedingungen";

    /// <summary>The stamp across a page that is no valid document (yet or any more).</summary>
    public string? Stamp => IsDraft ? "ENTWURF" : IsCancelled ? "STORNIERT" : null;

    /// <summary>"17.10.2026" or "01.10.2026 bis 31.10.2026"; null when there is none.</summary>
    public string? ServiceText => (ServiceFrom, ServiceTo) switch
    {
        ({ } from, { } to) when from != to => $"{DocumentFormat.Date(from)} bis {DocumentFormat.Date(to)}",
        ({ } from, _) => DocumentFormat.Date(from),
        (null, { } to) => DocumentFormat.Date(to),
        _ => null,
    };

    public string ServiceLabel => ServiceFrom is { } from && ServiceTo is { } to && from != to ? "Leistungszeitraum" : "Leistungsdatum";

    public static Paper Of(BillDocument document, Company company)
    {
        var exempt = document.TaxExempt;
        return new Paper
        {
            Type = document.Type,
            Title = document.Title,
            Number = document.Number,
            CustomerNumber = document.Recipient.CustomerNumber,
            Date = document.Date,
            DueDate = document.DueDate,
            PaymentTermDays = document.PaymentTermDays,
            ServiceFrom = document.ServiceFrom,
            ServiceTo = document.ServiceTo,
            ValidUntil = document.ValidUntil,
            RecipientLines = document.Recipient.Lines(),
            IntroText = document.IntroText,
            Terms = document.IsQuote
                ? DocumentTexts.ExpandQuote(document.Terms, document.ValidUntil)
                : document.Type == DocumentType.Cancellation ? "" : DocumentTexts.Expand(document.Terms, document.PaymentTermDays, document.DueDate),
            ClosingText = document.ClosingText,
            Lines = [.. document.Lines.Select((line, index) => new PaperLine(index + 1, line.Name, line.Description, line.Quantity, line.Unit, line.UnitPrice, exempt ? 0m : line.TaxRate, line.Net))],
            Totals = document.Totals(),
            TaxExempt = exempt,
            TaxExemptNote = exempt ? company.SmallBusinessNote : "",
            IsDraft = document.IsDraft,
            IsCancelled = document.Status == DocumentStatus.Cancelled,
            CancelsNumber = document.CancelsNumber,
            BuyerReference = document.BuyerReference,
        };
    }
}

/// <summary>Dates and money on documents: always German (de-DE).</summary>
public static class DocumentFormat
{
    public static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("de-DE");

    public static string Date(DateOnly? date) => date?.ToString("dd.MM.yyyy", Culture) ?? "";

    public static string Money(decimal amount) => amount.ToString("N2", Culture) + " €";
}

/// <summary>
/// The footer of every document: the company with its address, how to reach it, the bank, tax and register – each a column of lines; an empty column and a line
/// whose values are all empty are left out. The one place where the paper shows the full address (the head carries the logo, the window the sender line).
/// </summary>
public static class DocumentFooter
{
    public static List<List<string>> Columns(Company company)
    {
        var columns = new List<List<string>>
        {
            Lines(company.Name, company.NameLine2, company.Street, $"{company.PostalCode} {company.City}".Trim(), company.Manager),
            Lines(Labeled("Tel. ", company.Phone), company.Email, company.Website),
            Lines(company.BankName, Labeled("IBAN ", company.Iban), Labeled("BIC ", company.Bic), Labeled("Kontoinhaber: ", company.AccountHolder)),
            Lines(Labeled("Steuernummer ", company.TaxNumber), Labeled("USt-IdNr. ", company.VatId), company.Register),
        };
        return [.. columns.Where(column => column.Count > 0)];
    }

    /// <summary>How much of the width a column gets: as much as its longest line needs (within bounds), so an IBAN stays on one line.</summary>
    public static int Weight(List<string> column) => Math.Clamp(column.Count == 0 ? 10 : column.Max(line => line.Length), 10, 48);

    private static string Labeled(string label, string value) => value.Trim().Length == 0 ? "" : label + value.Trim();

    private static List<string> Lines(params string[] lines) => [.. lines.Where(line => line.Trim().Length > 0).Select(line => line.Trim())];
}

/// <summary>The placeholders of the texts of a document: {Days}, {DueDate}, {ValidUntil} (and MatBill's older German names {Tage}, {Faellig}, {Gueltig}).</summary>
public static partial class DocumentTexts
{
    /// <summary>The payment terms with the days and the due date filled in; "innerhalb von {Days} Tagen" with 0 days becomes "sofort".</summary>
    public static string Expand(string? text, int days, DateOnly? due)
    {
        var value = text ?? "";
        value = days == 0 ? ImmediatelyRegex().Replace(value, "sofort") : days == 1 ? OneDayRegex().Replace(value, "$1Tag") : value;
        return Fill(value, ("Days", "Tage", days.ToString(DocumentFormat.Culture)), ("DueDate", "Faellig", DocumentFormat.Date(due)));
    }

    public static string ExpandQuote(string? text, DateOnly? validUntil) => Fill(text ?? "", ("ValidUntil", "Gueltig", DocumentFormat.Date(validUntil)));

    private static string Fill(string text, params (string Name, string Legacy, string Value)[] values)
    {
        foreach (var (name, legacy, value) in values)
        {
            text = text.Replace("{" + name + "}", value, StringComparison.Ordinal).Replace("{" + legacy + "}", value, StringComparison.Ordinal);
        }

        return text;
    }

    [GeneratedRegex(@"(?:innerhalb von|binnen)\s+\{(?:Days|Tage)\}\s+(?:Tagen|Tage)", RegexOptions.IgnoreCase)]
    private static partial Regex ImmediatelyRegex();

    [GeneratedRegex(@"(\{(?:Days|Tage)\}\s+)(Tagen|Tage)\b")]
    private static partial Regex OneDayRegex();
}
