using ThixBill.Core.Billing;
using ThixBill.Core.Infrastructure;
using ThixBill.Core.Models;

namespace ThixBill.Core.Business;

/// <summary>
/// A sample library ("Nordlicht Design", invented people and companies, test IBAN) made through the services, so its files are what a person would make:
/// the company, four customers, four products, invoices of the year (paid, open, overdue, one cancelled), quotes, a draft, a series and expenses. The tests,
/// the self test and the snapshots use it. Dates are made by standing the clock where the document was issued.
/// </summary>
public static class SampleLibrary
{
    public const string LibraryName = "Nordlicht Design";

    public static async Task<Library> CreateAsync(string folder, string name = LibraryName)
    {
        Directory.CreateDirectory(folder);
        var library = LibraryService.Save(new LibraryInput { Name = name, Kind = LibraryKind.Folder, FolderPath = folder });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        await FillAsync();
        return library;
    }

    /// <summary>Fills the open (empty) library with the sample records.</summary>
    public static async Task FillAsync()
    {
        var before = AppClock.Pinned;
        var now = before ?? AppClock.Now;
        var year = now.Year;
        try
        {
            await CompanyService.SaveAsync(CompanyService.Get() with
            {
                Name = "Nordlicht Design",
                NameLine2 = "Erika Mustermann",
                Manager = "Inhaberin: Erika Mustermann",
                Street = "Hafenstraße 12",
                PostalCode = "20457",
                City = "Hamburg",
                Email = "hallo@nordlicht.example",
                Phone = "040 123456",
                Website = "nordlicht.example",
                TaxNumber = "22/815/08150",
                VatId = "DE123456789",
                BankName = "Musterbank",
                Iban = "DE02120300000000202051",
                Bic = "BYLADEM1001",
                Signature = "Danke!",
            });

            var beispiel = await CustomerService.SaveAsync(new Customer { Name = "Beispiel GmbH", ContactName = "Frau Keller", Street = "Hauptstraße 1", PostalCode = "12345", City = "Musterstadt", Email = "rechnung@beispiel.example", PaymentTermDays = 14 });
            var cafe = await CustomerService.SaveAsync(new Customer { Name = "Café Morgenrot", ContactName = "Herr Petersen", Street = "Lange Reihe 7", PostalCode = "20099", City = "Hamburg", Email = "info@morgenrot.example" });
            var stadt = await CustomerService.SaveAsync(new Customer { Name = "Stadt Musterhausen", ContactName = "Amt für Kultur", Street = "Rathausplatz 1", PostalCode = "54321", City = "Musterhausen", BuyerReference = "04011000-12345-67", PaymentTermDays = 30 });
            var jonas = await CustomerService.SaveAsync(new Customer { Kind = CustomerKind.Person, Name = "Jonas Beispiel", Street = "Birkenweg 3", PostalCode = "22085", City = "Hamburg", Email = "jonas@beispiel.example" });

            var design = await ProductService.SaveAsync(new Product { Name = "Gestaltung", Description = "Konzept, Entwurf und Reinzeichnung", Unit = "Stunde", UnitPrice = 85m, Number = "L-100" });
            var consulting = await ProductService.SaveAsync(new Product { Name = "Beratung", Unit = "Stunde", UnitPrice = 95m, Number = "L-110" });
            var hosting = await ProductService.SaveAsync(new Product { Name = "Website-Pflege", Description = "Updates, Sicherung und kleine Änderungen", Unit = "Monat", UnitPrice = 49m, Number = "L-200" });
            var print = await ProductService.SaveAsync(new Product { Kind = ProductKind.Product, Name = "Visitenkarten (250 Stück)", Unit = "Stück", UnitPrice = 39m, TaxRate = 19m, Number = "P-300" });

            DocumentLine Line(Product product, decimal quantity) => ProductService.LineOf(product, false) with { Quantity = quantity };

            // issued in the past: the clock stands on the day
            async Task<BillDocument> IssueOn(DateOnly date, BillDocument draft)
            {
                AppClock.Pin(new DateTimeOffset(date.ToDateTime(new TimeOnly(10, 0)), now.Offset));
                var saved = await DocumentService.SaveDraftAsync(draft with { Date = date, ServiceFrom = date });
                return await DocumentService.IssueAsync(saved.Id);
            }

            async Task PayOn(BillDocument invoice, DateOnly date, decimal amount, string note = "")
            {
                AppClock.Pin(new DateTimeOffset(date.ToDateTime(new TimeOnly(9, 0)), now.Offset));
                await DocumentService.AddPaymentAsync(invoice.Id, date, amount, "Überweisung", note);
            }

            var month = new DateOnly(year, Math.Max(1, now.Month - 3), 6);
            var first = await IssueOn(month, DocumentService.New(DocumentType.Invoice, beispiel.Id) with { Lines = [Line(design, 12), Line(consulting, 2)] });
            await PayOn(first, month.AddDays(10), first.GrossTotal);
            var second = await IssueOn(month.AddDays(20), DocumentService.New(DocumentType.Invoice, cafe.Id) with { Title = "Rechnung Speisekarte", Lines = [Line(design, 6), Line(print, 2)] });
            await PayOn(second, month.AddDays(28), second.GrossTotal);
            var third = await IssueOn(month.AddMonths(1), DocumentService.New(DocumentType.Invoice, stadt.Id) with { Title = "Rechnung Plakate Stadtfest", Lines = [Line(design, 20)] });
            await PayOn(third, month.AddMonths(1).AddDays(25), 1000m, "Erste Rate");
            var wrong = await IssueOn(month.AddMonths(1).AddDays(5), DocumentService.New(DocumentType.Invoice, jonas.Id) with { Lines = [Line(consulting, 3)] });
            AppClock.Pin(new DateTimeOffset(month.AddMonths(1).AddDays(6).ToDateTime(new TimeOnly(9, 0)), now.Offset));
            await DocumentService.CancelAsync(wrong.Id, "Falscher Empfänger");
            await IssueOn(DateOnly.FromDateTime(now.Date).AddDays(-24), DocumentService.New(DocumentType.Invoice, beispiel.Id) with { Title = "Rechnung Website-Relaunch", Lines = [Line(design, 18), Line(consulting, 4)] });
            await IssueOn(DateOnly.FromDateTime(now.Date).AddDays(-3), DocumentService.New(DocumentType.Invoice, cafe.Id) with { Lines = [Line(hosting, 1)] });

            var quote = await IssueOn(DateOnly.FromDateTime(now.Date).AddDays(-8), DocumentService.New(DocumentType.Quote, stadt.Id) with { Title = "Angebot Jahresbericht", Lines = [Line(design, 40), Line(print, 4)] });
            var accepted = await IssueOn(DateOnly.FromDateTime(now.Date).AddDays(-30), DocumentService.New(DocumentType.Quote, jonas.Id) with { Title = "Angebot Logo", Lines = [Line(design, 8)] });
            AppClock.Pin(before ?? now);
            await DocumentService.SetQuoteStatusAsync(accepted.Id, DocumentStatus.Accepted);
            _ = quote;
            await DocumentService.SaveDraftAsync(DocumentService.New(DocumentType.Invoice, cafe.Id) with { Title = "Rechnung Wochenkarte", Lines = [Line(design, 3)] });

            await RecurringService.SaveAsync(RecurringService.New(cafe.Id) with
            {
                Name = "Website-Pflege Café Morgenrot",
                StartDate = new DateOnly(year, now.Month, 1).AddMonths(1),
                IssueAutomatically = true,
                Lines = [Line(hosting, 1)],
            });

            foreach (var (days, supplier, category, gross, description) in new (int, string, string, decimal, string)[]
            {
                (-70, "Funknetz Musterland", "Telefon und Internet", 39.99m, "Mobilfunk"),
                (-52, "Bürobedarf Hansen", "Büro und Material", 86.30m, "Papier, Toner"),
                (-40, "Softwarehaus Beispiel", "Software und Abos", 59.50m, "Designsoftware, Jahresabo"),
                (-21, "Musterbahn", "Reisen", 124.90m, "Fahrt zum Kunden"),
                (-6, "Druckerei Muster", "Fremdleistungen", 297.50m, "Druck Plakate"),
            })
            {
                var date = DateOnly.FromDateTime(now.Date).AddDays(days);
                var (net, tax, total) = ExpenseService.Amounts(null, gross, 19m);
                await ExpenseService.SaveAsync(ExpenseService.New() with
                {
                    Date = date,
                    PaidDate = date,
                    Supplier = supplier,
                    Category = category,
                    Description = description,
                    GrossAmount = total,
                    NetAmount = net,
                    TaxAmount = tax,
                    TaxRate = 19m,
                    NeedsReview = days == -6,
                });
            }
        }
        finally
        {
            AppClock.Pin(before);
        }
    }
}
