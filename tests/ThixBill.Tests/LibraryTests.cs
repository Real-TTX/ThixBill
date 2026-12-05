using System.Text.Json;
using ThixBill.Core.Business;
using ThixBill.Core.Documents;
using ThixBill.Core.Files;
using ThixBill.Core.Infrastructure;
using ThixBill.Core.Models;

namespace ThixBill.Tests;

/// <summary>Folder libraries: the readable files, saving with revisions, two computers on one share, issuing, cancelling, payments, quotes, series, expenses.</summary>
public sealed class LibraryTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Fact]
    public async Task Records_are_readable_files_named_after_what_they_are()
    {
        await _data.OpenNewAsync();
        await TestData.CompanyAsync();
        var customer = await TestData.CustomerAsync();
        var draft = await TestData.DraftAsync(customer, 250m);
        var root = LibraryService.CurrentRoot!;

        Assert.Equal("K-0001", customer.Number);
        Assert.True(File.Exists(Path.Combine(root, "Kunden", "K-0001 Beispiel GmbH.json")));
        Assert.True(File.Exists(Path.Combine(root, "Firma.json")));
        var draftFile = Directory.GetFiles(Path.Combine(root, "Rechnungen", "Entwürfe")).Single();
        Assert.Contains("Beispiel GmbH", Path.GetFileName(draftFile));

        // the file is plain JSON a person can read: umlauts as they are, enums as words, the totals worked out
        var json = File.ReadAllText(draftFile);
        Assert.Contains("\"status\": \"Draft\"", json);
        Assert.Contains("\"grossTotal\": 297.5", json);
        Assert.Contains("Musterstadt", json);

        var issued = await DocumentService.IssueAsync(draft.Id);
        var year = AppClock.Today.Year;
        Assert.Equal($"RE-{year}-0001", issued.Number);
        Assert.False(File.Exists(draftFile));
        Assert.True(File.Exists(Path.Combine(root, "Rechnungen", year.ToString(), $"RE-{year}-0001 Beispiel GmbH.json")));
        var pdf = Path.Combine(root, "Rechnungen", year.ToString(), $"RE-{year}-0001 Beispiel GmbH.pdf");
        Assert.True(File.Exists(pdf));

        // the PDF is a ZUGFeRD e-invoice: its XML reads back as the same invoice
        var read = EInvoice.Read(File.ReadAllBytes(pdf), "x.pdf");
        Assert.NotNull(read);
        Assert.True(read.FromEInvoice);
        Assert.Equal(issued.Number, read.Number);
        Assert.Equal(297.50m, read.Gross);
    }

    [Fact]
    public async Task An_issued_document_never_changes_and_a_draft_needs_what_an_invoice_needs()
    {
        await _data.OpenNewAsync();
        var customer = await TestData.CustomerAsync();
        var draft = await TestData.DraftAsync(customer);

        // no company yet: the business layer refuses, whatever the UI shows
        var refused = await Assert.ThrowsAsync<BusinessException>(() => DocumentService.IssueAsync(draft.Id));
        Assert.Contains("Firmendaten", refused.Message);

        await TestData.CompanyAsync();
        var issued = await DocumentService.IssueAsync(draft.Id);
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.SaveDraftAsync(issued with { Status = DocumentStatus.Draft, Title = "anders" }));
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.DeleteDraftAsync(issued.Id));
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.IssueAsync(issued.Id));

        var empty = await DocumentService.SaveDraftAsync(DocumentService.New(DocumentType.Invoice) with { Lines = [] });
        var problems = await Assert.ThrowsAsync<BusinessException>(() => DocumentService.IssueAsync(empty.Id));
        Assert.Contains("Empfänger", problems.Message);
    }

    [Fact]
    public async Task Two_computers_on_one_share_never_give_the_same_number()
    {
        var library = await _data.OpenNewAsync();
        await TestData.CompanyAsync();
        var customer = await TestData.CustomerAsync();
        var folder = LibraryService.CurrentRoot!;
        var drafts = new List<Guid>();
        for (var index = 0; index < 6; index++)
        {
            drafts.Add((await TestData.DraftAsync(customer, 10m + index)).Id);
        }

        // both computers take numbers at the same moment from the same folder
        var claims = await Task.WhenAll(Enumerable.Range(0, 40).Select(index => Task.Run(() =>
            NumberClaims.Claim(folder, NumberClaims.InvoiceRange, "RE-{YYYY}-{NNNN}", AppClock.Today, Guid.NewGuid(), index % 2 == 0 ? "ANNA-PC" : "BEN-MAC", [], AppClock.Now))));
        Assert.Equal(40, claims.Distinct().Count());

        // a claim file says who took the number
        var claim = JsonSerializer.Deserialize<NumberClaim>(File.ReadAllText(Path.Combine(folder, ".thixbill", "numbers", "rechnungen", claims[0])));
        Assert.Equal(claims[0], claim!.Number);

        // the issued invoices continue after every claim and after every number on a document
        var issued = await DocumentService.IssueAsync(drafts[0]);
        Assert.Equal($"RE-{AppClock.Today.Year}-0041", issued.Number);
        _ = library;
    }

    [Fact]
    public async Task A_change_of_another_computer_shows_here_and_an_older_save_is_refused()
    {
        await _data.OpenNewAsync();
        var folder = LibraryService.CurrentRoot!;
        var customer = await TestData.CustomerAsync();

        _data.UseComputer("ben-mac");
        await TestData.OpenFolderAsync(folder);
        var onBen = CustomerService.Find(customer.Id)!;
        Assert.Equal("Beispiel GmbH", onBen.Name);
        await CustomerService.SaveAsync(onBen with { City = "Hamburg" });

        _data.UseComputer("anna-pc");
        await TestData.OpenFolderAsync(folder);
        Assert.True(await LibraryService.PollAsync() || CustomerService.Find(customer.Id)!.City == "Hamburg");
        Assert.Equal("Hamburg", CustomerService.Find(customer.Id)!.City);
        Assert.Equal("BEN-MAC", CustomerService.Find(customer.Id)!.UpdatedBy);

        // Anna's form still shows the old revision: her save does not overwrite Ben's change
        var conflict = await Assert.ThrowsAsync<BusinessException>(() => CustomerService.SaveAsync(customer with { Phone = "040 1" }));
        Assert.Contains("BEN-MAC", conflict.Message);

        // the history names both computers
        var entries = LibraryJournal.HistoryOf(folder, customer.Id);
        Assert.Contains(entries, entry => entry.Device == "ANNA-PC");
        Assert.Contains(entries, entry => entry.Device == "BEN-MAC");
    }

    [Fact]
    public async Task Cancelling_issues_a_cancellation_with_its_own_number_and_negative_amounts()
    {
        await _data.OpenNewAsync();
        await TestData.CompanyAsync();
        var customer = await TestData.CustomerAsync();
        var invoice = await DocumentService.IssueAsync((await TestData.DraftAsync(customer, 100m, quantity: 2)).Id);

        var cancellation = await DocumentService.CancelAsync(invoice.Id, "Falscher Betrag");

        Assert.Equal(DocumentType.Cancellation, cancellation.Type);
        Assert.Equal($"RE-{AppClock.Today.Year}-0002", cancellation.Number);
        Assert.Equal(-238m, cancellation.GrossTotal);
        Assert.Equal(invoice.Number, cancellation.CancelsNumber);
        var cancelled = DocumentService.Find(invoice.Id)!;
        Assert.Equal(DocumentStatus.Cancelled, cancelled.Status);
        Assert.Equal(cancellation.Id, cancelled.CancellationId);
        Assert.Equal("Falscher Betrag", cancelled.CancelReason);
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.CancelAsync(cancellation.Id, ""));
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.CancelAsync(invoice.Id, ""));

        var read = EInvoice.Read((await DocumentService.PdfAsync(cancellation))!, "x.pdf");
        Assert.Equal(-238m, read!.Gross);
    }

    [Fact]
    public async Task Payments_add_up_to_paid_and_can_be_taken_back()
    {
        await _data.OpenNewAsync();
        await TestData.CompanyAsync();
        var customer = await TestData.CustomerAsync();
        var invoice = await DocumentService.IssueAsync((await TestData.DraftAsync(customer, 100m)).Id);

        var part = await DocumentService.AddPaymentAsync(invoice.Id, AppClock.Today, 19m, "Bar", "Anzahlung");
        Assert.Equal(DocumentStatus.Open, part.Status);
        Assert.Equal(100m, part.OpenAmount);
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.AddPaymentAsync(invoice.Id, AppClock.Today, 150m, "", ""));
        var paid = await DocumentService.AddPaymentAsync(invoice.Id, AppClock.Today, 100m, "Überweisung", "");
        Assert.Equal(DocumentStatus.Paid, paid.Status);
        Assert.Equal(AppClock.Today, paid.PaidDate);
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.AddPaymentAsync(invoice.Id, AppClock.Today, 1m, "", ""));
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.CancelAsync(invoice.Id, ""));

        var back = await DocumentService.RemovePaymentAsync(invoice.Id, paid.Payments[0].Id);
        Assert.Equal(DocumentStatus.Open, back.Status);
        Assert.Equal(19m, back.OpenAmount);
    }

    [Fact]
    public async Task A_quote_has_its_own_range_and_becomes_one_invoice()
    {
        await _data.OpenNewAsync();
        await TestData.CompanyAsync();
        var customer = await TestData.CustomerAsync();
        var quote = await DocumentService.IssueAsync((await TestData.DraftAsync(customer, 500m, DocumentType.Quote)).Id);
        Assert.Equal($"AN-{AppClock.Today.Year}-0001", quote.Number);
        Assert.True(File.Exists(Path.Combine(LibraryService.CurrentRoot!, "Angebote", AppClock.Today.Year.ToString(), $"{quote.Number} Beispiel GmbH.pdf")));

        await DocumentService.SetQuoteStatusAsync(quote.Id, DocumentStatus.Accepted);
        var invoice = await DocumentService.InvoiceQuoteAsync(quote.Id);
        Assert.True(invoice.IsDraft);
        Assert.Equal(quote.Id, invoice.QuoteId);
        Assert.Equal(595m, invoice.GrossTotal);
        Assert.Equal(DocumentStatus.Invoiced, DocumentService.Find(quote.Id)!.Status);
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.InvoiceQuoteAsync(quote.Id));
    }

    [Fact]
    public async Task A_small_business_charges_no_tax_and_says_why()
    {
        await _data.OpenNewAsync();
        await TestData.CompanyAsync(smallBusiness: true);
        var customer = await TestData.CustomerAsync();
        var invoice = await DocumentService.IssueAsync((await TestData.DraftAsync(customer, 100m)).Id);
        Assert.True(invoice.TaxExempt);
        Assert.Equal(100m, invoice.GrossTotal);
        Assert.Equal(0m, invoice.TaxTotal);
        Assert.Equal("Gemäß § 19 UStG wird keine Umsatzsteuer berechnet.", Paper.Of(invoice, CompanyService.Get()).TaxExemptNote);
    }

    [Fact]
    public async Task A_series_makes_each_date_once_also_with_two_computers()
    {
        await _data.OpenNewAsync();
        var folder = LibraryService.CurrentRoot!;
        await TestData.CompanyAsync();
        var customer = await TestData.CustomerAsync();
        var today = AppClock.Today;
        var series = await RecurringService.SaveAsync(RecurringService.New(customer.Id) with
        {
            Name = "Wartung",
            StartDate = today.AddMonths(-2),
            IssueAutomatically = true,
            Lines = [new DocumentLine { Name = "Wartung", UnitPrice = 49m, TaxRate = 19m }],
        });
        Assert.Equal(today.AddMonths(-2), series.NextRunDate);

        // Ben's computer took the date of last month already (a claim on the share)
        await LibraryService.Session!.Source.TryClaimRunAsync(series.Id, today.AddMonths(-1), CancellationToken.None);

        var run = await RecurringService.RunDueAsync();
        Assert.Equal(2, run.Created);
        Assert.Equal(2, run.Issued);
        var made = RecurringService.InvoicesOf(series.Id);
        Assert.Equal([today, today.AddMonths(-2)], made.Select(document => document.RecurringDate!.Value));
        Assert.All(made, document => Assert.False(document.IsDraft));
        Assert.Equal(today.AddMonths(1), RecurringService.Find(series.Id)!.NextRunDate);

        // a second run (or a second computer) makes nothing more
        Assert.Equal(0, (await RecurringService.RunDueAsync()).Created);
        _data.UseComputer("ben-mac");
        await TestData.OpenFolderAsync(folder);
        Assert.Equal(0, (await RecurringService.RunDueAsync()).Created);
        Assert.Equal(2, RecurringService.InvoicesOf(series.Id).Count);
    }

    [Fact]
    public async Task An_expense_keeps_its_receipts_beside_it_also_when_it_gets_another_name()
    {
        await _data.OpenNewAsync();
        var root = LibraryService.CurrentRoot!;
        var receipt = Path.Combine(_data.Folder, "beleg.txt");
        File.WriteAllText(receipt, "Telekom 39,99");
        var (net, tax, gross) = ExpenseService.Amounts(null, 39.99m, 19m);
        Assert.Equal((33.61m, 6.38m, 39.99m), (net, tax, gross));
        var expense = await ExpenseService.SaveAsync(ExpenseService.New() with { Date = new DateOnly(2026, 3, 4), Supplier = "Funknetz", GrossAmount = gross, NetAmount = net, TaxAmount = tax });
        expense = await ExpenseService.AddReceiptAsync(expense.Id, receipt);
        Assert.Equal(["2026-03-04 Funknetz - Beleg.txt"], expense.Receipts);
        Assert.True(File.Exists(Path.Combine(root, "Ausgaben", "2026", "2026-03-04 Funknetz - Beleg.txt")));

        var renamed = await ExpenseService.SaveAsync(expense with { Supplier = "Funknetz Musterland" });
        Assert.Equal(["2026-03-04 Funknetz Musterland - Beleg.txt"], renamed.Receipts);
        Assert.True(File.Exists(Path.Combine(root, "Ausgaben", "2026", "2026-03-04 Funknetz Musterland.json")));
        Assert.True(File.Exists(Path.Combine(root, "Ausgaben", "2026", "2026-03-04 Funknetz Musterland - Beleg.txt")));
        Assert.False(File.Exists(Path.Combine(root, "Ausgaben", "2026", "2026-03-04 Funknetz.json")));
        Assert.Equal("Telekom 39,99", File.ReadAllText(await ExpenseService.ReceiptFileAsync(expense.Id, renamed.Receipts[0])));

        await Assert.ThrowsAsync<BusinessException>(() => ExpenseService.SaveAsync(renamed with { TaxAmount = 1m }));
        await ExpenseService.DeleteAsync(expense.Id);
        Assert.Empty(ExpenseService.List());
        Assert.Equal(2, Directory.GetFiles(Path.Combine(root, ".thixbill", "trash"), "*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public async Task An_e_invoice_of_a_supplier_fills_the_expense_exactly()
    {
        await _data.OpenNewAsync();
        await TestData.CompanyAsync();
        var customer = await TestData.CustomerAsync("Lieferant Muster");
        var invoice = await DocumentService.IssueAsync((await TestData.DraftAsync(customer, 80m)).Id);
        var file = Path.Combine(_data.Folder, "rechnung.pdf");
        File.WriteAllBytes(file, await DocumentService.PdfAsync(invoice));

        var expense = await ExpenseService.CreateFromFileAsync(file);
        Assert.False(expense.NeedsReview);
        Assert.Equal("Test GmbH", expense.Supplier);
        Assert.Equal(invoice.Number, expense.ReceiptNumber);
        Assert.Equal(95.20m, expense.GrossAmount);
        Assert.Equal(15.20m, expense.TaxAmount);
        Assert.Single(expense.Receipts);
    }

    [Fact]
    public async Task A_record_written_by_hand_or_copied_in_is_found_and_a_broken_file_is_left_out()
    {
        await _data.OpenNewAsync();
        var root = LibraryService.CurrentRoot!;
        var product = new Product { Name = "Von Hand", UnitPrice = 12m, Revision = 1 };
        Directory.CreateDirectory(Path.Combine(root, "Artikel"));
        File.WriteAllText(Path.Combine(root, "Artikel", "Von Hand.json"), LibraryFiles.ToJson(product));
        File.WriteAllText(Path.Combine(root, "Artikel", "Kaputt.json"), "{ nicht json");

        var result = await LibraryService.ScanAsync();
        Assert.Equal(1, result.Added);
        Assert.Equal(1, result.Failed);
        Assert.Equal("Von Hand", ProductService.Find(product.Id)!.Name);

        File.Delete(Path.Combine(root, "Artikel", "Von Hand.json"));
        Assert.Equal(1, (await LibraryService.ScanAsync()).Removed);
        Assert.Null(ProductService.Find(product.Id));
    }

    [Fact]
    public async Task The_index_on_this_computer_opens_the_library_without_reading_every_file_again()
    {
        await _data.OpenNewAsync();
        var folder = LibraryService.CurrentRoot!;
        await TestData.CustomerAsync();
        LibraryService.Close();

        await TestData.OpenFolderAsync(folder);
        Assert.Single(CustomerService.List());
        Assert.False((await LibraryService.ScanAsync()).HasChanges);
    }

    [Fact]
    public async Task The_export_of_a_year_holds_the_lists_and_the_pdfs()
    {
        await _data.OpenNewAsync();
        await TestData.CompanyAsync();
        var customer = await TestData.CustomerAsync("Kunde; mit Semikolon");
        await DocumentService.IssueAsync((await TestData.DraftAsync(customer, 100m)).Id);
        var zip = Path.Combine(_data.Folder, "export.zip");

        var files = await ReportService.ExportYearAsync(AppClock.Today.Year, zip);

        Assert.Equal(1, files);
        using var archive = System.IO.Compression.ZipFile.OpenRead(zip);
        Assert.Contains(archive.Entries, entry => entry.FullName.StartsWith("Rechnungen/RE-", StringComparison.Ordinal));
        using var reader = new StreamReader(archive.GetEntry("Rechnungen.csv")!.Open());
        var csv = reader.ReadToEnd();
        Assert.Contains("\"Kunde; mit Semikolon\"", csv);
        Assert.Contains("119,00", csv);
        await Assert.ThrowsAsync<BusinessException>(() => ReportService.ExportYearAsync(1999, zip));
    }

    [Fact]
    public async Task Policies_and_a_read_only_library_are_checked_in_the_business_layer()
    {
        await _data.OpenNewAsync();
        var customer = await TestData.CustomerAsync();
        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableDelete");
        await Assert.ThrowsAsync<BusinessException>(() => CustomerService.DeleteAsync(customer.Id));
        AccessPolicy.UsePolicyReaderForTests(name => name == "LockConfiguration");
        Assert.Throws<BusinessException>(() => LibraryService.Save(new LibraryInput { Name = "Neu", Kind = LibraryKind.Folder, FolderPath = _data.Folder }));
        AccessPolicy.UsePolicyReaderForTests(_ => false);

        // a library of a newer ThixBill is only read
        var root = LibraryService.CurrentRoot!;
        LibraryFiles.WriteManifest(root, LibraryFiles.ReadManifest(root)! with { FormatVersion = LibraryLayout.FormatVersion + 1 });
        LibraryService.Close();
        await TestData.OpenFolderAsync(root);
        Assert.False(LibraryService.CanWrite);
        await Assert.ThrowsAsync<BusinessException>(() => TestData.CustomerAsync("Noch einer"));
    }

    [Fact]
    public async Task The_sample_library_has_every_kind_of_record()
    {
        await SampleLibrary.CreateAsync(Path.Combine(_data.Folder, "Beispiel"));
        var overview = ReportService.OverviewOf(AppClock.Today.Year);
        Assert.True(overview.OverdueCount >= 1);
        Assert.Equal(1, overview.DraftCount);
        Assert.Equal(1, overview.OpenQuoteCount);
        Assert.Equal(1, overview.ReviewCount);
        Assert.Contains(DocumentService.List(false), document => document.Type == DocumentType.Cancellation);
        Assert.Single(RecurringService.List());
        Assert.Equal(4, CustomerService.List().Count);
    }
}
