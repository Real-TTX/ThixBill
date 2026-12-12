using MatBill.Domain.Billing;
using MatBill.Core.Documents;
using MatBill.Core.Models;
using MatBill.Core.Sources;

namespace MatBill.Core.Business;

/// <summary>The company of the open library (Firma.json): who writes the documents, the paper, the number ranges, the texts.</summary>
public static class CompanyService
{
    public static readonly string[] LogoExtensions = [".png", ".jpg", ".jpeg", ".svg"];

    public static Company Get() => LibraryService.Session?.Index.Company ?? new Company();

    public static async Task<Company> SaveAsync(Company company)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        if (session.Source.IsServer)
        {
            throw new BusinessException("Die Firmendaten einer MatBill-Bibliothek änderst du in MatBill (Einstellungen › Firma).");
        }

        if (company.Name.Trim().Length == 0)
        {
            throw new BusinessException("Gib den Namen der Firma an.", nameof(Company.Name));
        }

        foreach (var (pattern, field) in new[] { (company.InvoiceNumberPattern, nameof(Company.InvoiceNumberPattern)), (company.QuoteNumberPattern, nameof(Company.QuoteNumberPattern)), (company.CustomerNumberPattern, nameof(Company.CustomerNumberPattern)) })
        {
            if (NumberPattern.Problem(pattern) is { } problem)
            {
                throw new BusinessException(NumberPattern.Describe(problem), field);
            }
        }

        if (company.InvoiceNumberPattern.Trim().Equals(company.QuoteNumberPattern.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessException("Angebote brauchen ein anderes Muster als Rechnungen.", nameof(Company.QuoteNumberPattern));
        }

        if (company.PaymentTermDays is < 0 or > 365)
        {
            throw new BusinessException("Das Zahlungsziel liegt zwischen 0 und 365 Tagen.", nameof(Company.PaymentTermDays));
        }

        if (company.QuoteValidityDays is < 1 or > 365)
        {
            throw new BusinessException("Ein Angebot gilt zwischen 1 und 365 Tagen.", nameof(Company.QuoteValidityDays));
        }

        if (company.DefaultTaxRate is < 0 or > 100)
        {
            throw new BusinessException("Der Steuersatz liegt zwischen 0 und 100 %.", nameof(Company.DefaultTaxRate));
        }

        if (!InvoicePdf.IsColour(company.AccentColor))
        {
            throw new BusinessException("Die Farbe ist ein Wert wie #1E3A8A.", nameof(Company.AccentColor));
        }

        var categories = company.ExpenseCategories.Select(category => category.Trim()).Where(category => category.Length > 0).Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();
        var saved = await session.ChangeOneByOneAsync(() => session.Source.SaveCompanyAsync(session.Index, company with
        {
            Name = company.Name.Trim(),
            Iban = company.Iban.Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant(),
            Bic = company.Bic.Trim().ToUpperInvariant(),
            InvoiceNumberPattern = company.InvoiceNumberPattern.Trim(),
            QuoteNumberPattern = company.QuoteNumberPattern.Trim(),
            CustomerNumberPattern = company.CustomerNumberPattern.Trim(),
            ExpenseCategories = categories,
        }, company.Revision, session.Stopping));
        LibraryService.RaiseChanged();
        return saved;
    }

    /// <summary>Puts a logo file (PNG, JPEG, SVG up to 2 MB) into the library; null removes it.</summary>
    public static async Task<Company> SetLogoAsync(string? file)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        if (session.Source.IsServer)
        {
            throw new BusinessException("Das Logo einer MatBill-Bibliothek änderst du in MatBill.");
        }

        byte[]? bytes = null;
        var extension = "";
        if (file is not null)
        {
            extension = Path.GetExtension(file).ToLowerInvariant();
            if (!LogoExtensions.Contains(extension))
            {
                throw new BusinessException("Das Logo ist eine PNG-, JPEG- oder SVG-Datei.");
            }

            if (new FileInfo(file).Length > 2 * 1024 * 1024)
            {
                throw new BusinessException("Das Logo ist zu groß (höchstens 2 MB).");
            }

            bytes = await File.ReadAllBytesAsync(file);
            extension = extension == ".jpeg" ? ".jpg" : extension;
        }

        var saved = await session.ChangeOneByOneAsync(() => session.Source.SaveLogoAsync(session.Index, bytes, extension, session.Stopping));
        LibraryService.RaiseChanged();
        return saved;
    }

    public static async Task<LogoImage?> LogoAsync()
    {
        var session = LibraryService.Session;
        return session is null ? null : await session.Source.ReadLogoAsync(session.Index, session.Stopping);
    }

    /// <summary>A sample invoice in the look of the company (the preview of the paper settings): PNG pages.</summary>
    public static async Task<IReadOnlyList<byte[]>> SamplePagesAsync(Company company)
    {
        var logo = await LogoAsync();
        var sample = new BillDocument
        {
            Title = "Rechnung",
            Number = "RE-2026-0042",
            Status = DocumentStatus.Open,
            Date = new DateOnly(2026, 11, 12),
            DueDate = new DateOnly(2026, 11, 26),
            ServiceFrom = new DateOnly(2026, 10, 1),
            ServiceTo = new DateOnly(2026, 10, 31),
            PaymentTermDays = company.PaymentTermDays,
            Recipient = new Recipient { Name = "Beispiel GmbH", Contact = "Frau Keller", Street = "Hauptstraße 1", PostalCode = "12345", City = "Musterstadt", CustomerNumber = "K-0007" },
            IntroText = company.InvoiceIntroText,
            Terms = company.InvoiceTerms,
            ClosingText = company.InvoiceClosingText,
            TaxExempt = company.SmallBusiness,
            Lines =
            [
                new DocumentLine { Name = "Beratung", Description = "Konzept und Abstimmung", Quantity = 6, Unit = "Stunde", UnitPrice = 95m, TaxRate = company.DefaultTaxRate },
                new DocumentLine { Name = "Umsetzung", Quantity = 1, Unit = "Pauschal", UnitPrice = 1200m, TaxRate = company.DefaultTaxRate },
            ],
        };
        return await Task.Run(() => (IReadOnlyList<byte[]>)[.. InvoicePdf.RenderImages(Paper.Of(sample, company), company, logo, 110)]);
    }
}
