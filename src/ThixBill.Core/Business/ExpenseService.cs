using ThixBill.Core.Billing;
using ThixBill.Core.Documents;
using ThixBill.Core.Infrastructure;
using ThixBill.Core.Models;

namespace ThixBill.Core.Business;

/// <summary>Expenses with their receipts: typed by hand, or made from a file (an e-invoice fills every field exactly, a PDF is read as well as it goes).</summary>
public static class ExpenseService
{
    public static readonly string[] ReceiptExtensions = [".pdf", ".xml", ".png", ".jpg", ".jpeg", ".heic", ".tif", ".tiff", ".txt", ".eml"];

    public const long MaxReceiptBytes = 50L * 1024 * 1024;

    public static IReadOnlyList<Expense> List(int? year = null) =>
        LibraryService.Session is { } session
            ? [.. session.Index.All<Expense>().Where(expense => year is null || expense.Date.Year == year).OrderByDescending(expense => expense.Date).ThenBy(expense => expense.Supplier, StringComparer.CurrentCultureIgnoreCase)]
            : [];

    public static Expense? Find(Guid id) => LibraryService.Session?.Index.Find<Expense>(id);

    public static Expense New() => new()
    {
        Date = AppClock.Today,
        TaxRate = CompanyService.Get().SmallBusiness ? 0m : CompanyService.Get().DefaultTaxRate,
        PaidDate = AppClock.Today,
    };

    /// <summary>Net, tax and gross from what was typed: the gross and the rate (the usual receipt), or the net and the rate.</summary>
    public static (decimal Net, decimal Tax, decimal Gross) Amounts(decimal? net, decimal? gross, decimal rate)
    {
        if (gross is { } total)
        {
            var netOfGross = InvoiceMath.Round(total / (1 + rate / 100m));
            return (netOfGross, total - netOfGross, total);
        }

        var value = InvoiceMath.Round(net ?? 0m);
        var tax = InvoiceMath.Round(value * rate / 100m);
        return (value, tax, value + tax);
    }

    public static async Task<Expense> SaveAsync(Expense expense)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        if (expense.Supplier.Trim().Length == 0 && expense.Description.Trim().Length == 0)
        {
            throw new BusinessException("Gib den Lieferanten oder eine Beschreibung an.", nameof(Expense.Supplier));
        }

        if (expense.GrossAmount == 0)
        {
            throw new BusinessException("Gib den Betrag an.", nameof(Expense.GrossAmount));
        }

        if (expense.TaxRate is < 0 or > 100)
        {
            throw new BusinessException("Der Steuersatz liegt zwischen 0 und 100 %.", nameof(Expense.TaxRate));
        }

        if (InvoiceMath.Round(expense.NetAmount + expense.TaxAmount) != InvoiceMath.Round(expense.GrossAmount))
        {
            throw new BusinessException("Netto und Steuer ergeben nicht den Bruttobetrag.", nameof(Expense.TaxAmount));
        }

        var saved = await session.ChangeOneByOneAsync(() => session.Source.SaveAsync(session.Index, expense with
        {
            Supplier = expense.Supplier.Trim(),
            Description = expense.Description.Trim(),
            Category = expense.Category.Trim(),
            ReceiptNumber = expense.ReceiptNumber.Trim(),
            PaidDate = expense.Status == ExpenseStatus.Paid ? expense.PaidDate ?? expense.Date : null,
        }, expense.Revision, expense.Revision == 0 ? "Ausgabe angelegt" : "Ausgabe geändert", session.Stopping));
        LibraryService.RaiseChanged();
        return saved;
    }

    public static async Task DeleteAsync(Guid id)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        AccessPolicy.EnsureDeleteAllowed();
        var expense = Find(id) ?? throw new BusinessException("Diese Ausgabe gibt es nicht mehr.");
        await session.ChangeOneByOneAsync(async () =>
        {
            await session.Source.DeleteAsync(session.Index, expense, session.Stopping);
            return true;
        });
        LibraryService.RaiseChanged();
    }

    /// <summary>Adds a receipt file to a saved expense (copied into the library beside it).</summary>
    public static async Task<Expense> AddReceiptAsync(Guid id, string file)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        CheckReceipt(file);
        var expense = Find(id) ?? throw new BusinessException("Speichere die Ausgabe zuerst.");
        var saved = await session.ChangeOneByOneAsync(() => session.Source.AddReceiptAsync(session.Index, expense, file, session.Stopping));
        LibraryService.RaiseChanged();
        return saved;
    }

    /// <summary>
    /// An expense from a file: an e-invoice (XML or a PDF with the XML inside) fills supplier, number, date and amounts exactly; any other PDF is read as well as
    /// it goes and the expense is marked to be checked. The file becomes its receipt.
    /// </summary>
    public static async Task<Expense> CreateFromFileAsync(string file)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        CheckReceipt(file);
        var bytes = await File.ReadAllBytesAsync(file);
        var data = await Task.Run(() => EInvoice.Read(bytes, Path.GetFileName(file)));
        var company = session.Index.Company;
        var rate = company.SmallBusiness ? data?.TaxRate ?? 0m : data?.TaxRate ?? company.DefaultTaxRate;
        var (net, tax, gross) = data?.Gross is { } total ? (data.Net ?? Amounts(null, total, rate).Net, data.Tax ?? Amounts(null, total, rate).Tax, total) : (0m, 0m, 0m);
        var expense = New() with
        {
            Supplier = data?.Supplier ?? Path.GetFileNameWithoutExtension(file),
            ReceiptNumber = data?.Number ?? "",
            Date = data?.Date ?? AppClock.Today,
            PaidDate = data?.Date ?? AppClock.Today,
            TaxRate = rate,
            NetAmount = net,
            TaxAmount = tax,
            GrossAmount = gross,
            NeedsReview = data?.FromEInvoice != true,
        };
        var saved = await session.ChangeOneByOneAsync(async () =>
        {
            var first = await session.Source.SaveAsync(session.Index, expense, 0, $"Aus {Path.GetFileName(file)}", session.Stopping);
            return await session.Source.AddReceiptAsync(session.Index, first, file, session.Stopping);
        });
        LibraryService.RaiseChanged();
        return saved;
    }

    /// <summary>The file of a receipt on this computer, to open it.</summary>
    public static async Task<string> ReceiptFileAsync(Guid id, string name)
    {
        var session = LibraryService.RequireSession();
        var expense = Find(id) ?? throw new BusinessException("Diese Ausgabe gibt es nicht mehr.");
        return await session.Source.GetReceiptFileAsync(session.Index, expense, name, session.Stopping);
    }

    private static void CheckReceipt(string file)
    {
        if (!File.Exists(file))
        {
            throw new BusinessException($"Die Datei „{Path.GetFileName(file)}“ gibt es nicht.");
        }

        if (!ReceiptExtensions.Contains(Path.GetExtension(file).ToLowerInvariant()))
        {
            throw new BusinessException("Ein Beleg ist eine PDF-, XML-, Bild-, Text- oder Mail-Datei.");
        }

        if (new FileInfo(file).Length > MaxReceiptBytes)
        {
            throw new BusinessException("Der Beleg ist zu groß (höchstens 50 MB).");
        }
    }
}
