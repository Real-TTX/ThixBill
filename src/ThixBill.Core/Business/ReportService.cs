using System.Globalization;
using System.IO.Compression;
using System.Text;
using ThixBill.Core.Billing;
using ThixBill.Core.Documents;
using ThixBill.Core.Infrastructure;
using ThixBill.Core.Models;

namespace ThixBill.Core.Business;

/// <summary>One month of the overview: what was invoiced (net, issued invoices and cancellations) and what was spent (net; a small business: gross).</summary>
public sealed record MonthFigures(int Month, decimal Revenue, decimal Expenses);

/// <summary>The overview of a year and of what waits now.</summary>
public sealed record Overview(
    int Year,
    decimal Revenue,
    decimal Expenses,
    decimal OpenAmount,
    int OpenCount,
    decimal OverdueAmount,
    int OverdueCount,
    int DraftCount,
    int OpenQuoteCount,
    decimal OpenQuoteAmount,
    int DueSeriesCount,
    int ReviewCount,
    IReadOnlyList<MonthFigures> Months,
    IReadOnlyList<BillDocument> Overdue,
    IReadOnlyList<BillDocument> Recent);

/// <summary>The overview and the export for the tax advisor.</summary>
public static class ReportService
{
    public static Overview OverviewOf(int year)
    {
        var session = LibraryService.Session;
        var documents = session?.Index.All<BillDocument>() ?? [];
        var expenses = session?.Index.All<Expense>() ?? [];
        var smallBusiness = session?.Index.Company.SmallBusiness ?? false;
        var today = AppClock.Today;
        var invoices = documents.Where(document => document.IsInvoice && !document.IsDraft).ToList();
        var months = Enumerable.Range(1, 12).Select(month => new MonthFigures(month,
            invoices.Where(document => document.Date.Year == year && document.Date.Month == month).Sum(document => document.NetTotal),
            expenses.Where(expense => expense.Date.Year == year && expense.Date.Month == month).Sum(expense => smallBusiness ? expense.GrossAmount : expense.NetAmount))).ToList();
        var open = invoices.Where(document => document.Type == DocumentType.Invoice && document.Status == DocumentStatus.Open).ToList();
        var overdue = open.Where(document => document.IsOverdue(today)).OrderBy(document => document.DueDate).ToList();
        var openQuotes = documents.Where(document => document.IsQuote && document.Status == DocumentStatus.Open).ToList();
        var series = session?.Index.All<RecurringInvoice>() ?? [];
        return new Overview(
            year,
            months.Sum(month => month.Revenue),
            months.Sum(month => month.Expenses),
            open.Sum(document => document.OpenAmount),
            open.Count,
            overdue.Sum(document => document.OpenAmount),
            overdue.Count,
            documents.Count(document => document.IsDraft),
            openQuotes.Count,
            openQuotes.Sum(document => document.GrossTotal),
            series.Count(item => item.Status == RecurringStatus.Active && item.NextRunDate is { } next && next <= today.AddDays(7)),
            expenses.Count(expense => expense.NeedsReview),
            months,
            [.. overdue.Take(8)],
            [.. documents.Where(document => !document.IsDraft).OrderByDescending(document => document.IssuedAt ?? DateTimeOffset.MinValue).Take(8)]);
    }

    /// <summary>
    /// The export of a year for the tax advisor as a ZIP: <c>Rechnungen.csv</c>, <c>Ausgaben.csv</c>, <c>Übersicht.csv</c> (German Excel: semicolons, decimal comma,
    /// UTF-8 with BOM) and the PDFs of the issued invoices and the receipts of the expenses.
    /// </summary>
    public static async Task<int> ExportYearAsync(int year, string zipFile, IProgress<WorkProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        var invoices = session.Index.All<BillDocument>().Where(document => document.IsInvoice && !document.IsDraft && document.Date.Year == year).OrderBy(document => document.Number, StringComparer.Ordinal).ToList();
        var expenses = session.Index.All<Expense>().Where(expense => expense.Date.Year == year).OrderBy(expense => expense.Date).ToList();
        if (invoices.Count == 0 && expenses.Count == 0)
        {
            throw new BusinessException($"Für {year} gibt es weder Rechnungen noch Ausgaben.");
        }

        var temporary = zipFile + ".part";
        var files = 0;
        await using (var stream = File.Create(temporary))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            Add(zip, "Rechnungen.csv", InvoicesCsv(invoices));
            Add(zip, "Ausgaben.csv", ExpensesCsv(expenses));
            Add(zip, "Übersicht.csv", OverviewCsv(OverviewOf(year), session.Index.Company.SmallBusiness));
            var done = 0;
            foreach (var invoice in invoices)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new WorkProgress(++done, invoices.Count + expenses.Count, invoice.Number));
                if (await session.Source.ReadPdfAsync(session.Index, invoice, cancellationToken) is { } pdf)
                {
                    AddBytes(zip, "Rechnungen/" + DocumentService.FileNameOf(invoice, ".pdf"), pdf);
                    files++;
                }
            }

            foreach (var expense in expenses)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new WorkProgress(++done, invoices.Count + expenses.Count, expense.Supplier));
                foreach (var receipt in expense.Receipts)
                {
                    try
                    {
                        var file = await session.Source.GetReceiptFileAsync(session.Index, expense, receipt, cancellationToken);
                        AddBytes(zip, "Belege/" + receipt, await File.ReadAllBytesAsync(file, cancellationToken));
                        files++;
                    }
                    catch (BusinessException ex)
                    {
                        Log.Warning($"Export {year}: {ex.Message}");
                    }
                }
            }
        }

        File.Move(temporary, zipFile, overwrite: true);
        return files;
    }

    public static string InvoicesCsv(IEnumerable<BillDocument> invoices)
    {
        var csv = new StringBuilder("Nummer;Art;Datum;Kunde;Kundennummer;Netto;Steuer;Brutto;Status;Fällig;Bezahlt am;Storno zu\r\n");
        foreach (var invoice in invoices)
        {
            csv.AppendJoin(';', Cell(invoice.Number), invoice.Type == DocumentType.Cancellation ? "Stornorechnung" : "Rechnung", DocumentFormat.Date(invoice.Date),
                Cell(invoice.Recipient.Name), Cell(invoice.Recipient.CustomerNumber), Money(invoice.NetTotal), Money(invoice.TaxTotal), Money(invoice.GrossTotal),
                StatusText(invoice), DocumentFormat.Date(invoice.DueDate), DocumentFormat.Date(invoice.PaidDate), Cell(invoice.CancelsNumber)).Append("\r\n");
        }

        return csv.ToString();
    }

    public static string ExpensesCsv(IEnumerable<Expense> expenses)
    {
        var csv = new StringBuilder("Datum;Lieferant;Beschreibung;Kategorie;Belegnummer;Netto;Steuersatz;Steuer;Brutto;Bezahlt am;Belege\r\n");
        foreach (var expense in expenses)
        {
            csv.AppendJoin(';', DocumentFormat.Date(expense.Date), Cell(expense.Supplier), Cell(expense.Description), Cell(expense.Category), Cell(expense.ReceiptNumber),
                Money(expense.NetAmount), Amount.Quantity(expense.TaxRate), Money(expense.TaxAmount), Money(expense.GrossAmount), DocumentFormat.Date(expense.PaidDate),
                Cell(string.Join(", ", expense.Receipts))).Append("\r\n");
        }

        return csv.ToString();
    }

    public static string StatusText(BillDocument document) => document.Status switch
    {
        DocumentStatus.Draft => "Entwurf",
        DocumentStatus.Open when document.Type == DocumentType.Cancellation => "Storno",
        DocumentStatus.Open when document.IsQuote => "Offen",
        DocumentStatus.Open when document.IsOverdue(AppClock.Today) => "Überfällig",
        DocumentStatus.Open when document.PaidAmount > 0 => "Teilweise bezahlt",
        DocumentStatus.Open => "Offen",
        DocumentStatus.Paid => "Bezahlt",
        DocumentStatus.Cancelled => "Storniert",
        DocumentStatus.Accepted => "Angenommen",
        DocumentStatus.Declined => "Abgelehnt",
        DocumentStatus.Invoiced => "In Rechnung",
        _ => document.Status.ToString(),
    };

    private static string OverviewCsv(Overview overview, bool smallBusiness)
    {
        var csv = new StringBuilder($"Monat;Umsatz netto;Ausgaben {(smallBusiness ? "brutto" : "netto")};Ergebnis\r\n");
        foreach (var month in overview.Months)
        {
            csv.AppendJoin(';', CultureInfo.GetCultureInfo("de-DE").DateTimeFormat.GetMonthName(month.Month), Money(month.Revenue), Money(month.Expenses), Money(month.Revenue - month.Expenses)).Append("\r\n");
        }

        csv.AppendJoin(';', "Summe", Money(overview.Revenue), Money(overview.Expenses), Money(overview.Revenue - overview.Expenses)).Append("\r\n");
        return csv.ToString();
    }

    private static string Money(decimal value) => value.ToString("0.00", DocumentFormat.Culture);

    private static string Cell(string text) => text.Contains(';') || text.Contains('"') || text.Contains('\n') ? "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : text;

    private static void Add(ZipArchive zip, string name, string text) => AddBytes(zip, name, [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text)]);

    private static void AddBytes(ZipArchive zip, string name, byte[] bytes)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        stream.Write(bytes);
    }
}
