using ThixBill.Core.Business;
using ThixBill.Core.Models;
using ThixBill.Core.Sources;

namespace ThixBill.Tests;

/// <summary>A MatBill library against <see cref="FakeMatBill"/>: the key, the change feed, numbers and PDFs of the server, conflicts, payments, deletions.</summary>
public sealed class MatBillTests : IDisposable
{
    private const string Server = "https://bill.example.com";
    private readonly TestData _data = new();
    private readonly FakeMatBill _server = new();

    public MatBillTests()
    {
        MatBillClient.HandlerForTests = () => _server;
        LibraryService.SignInPollInterval = TimeSpan.FromMilliseconds(10);
    }

    public void Dispose()
    {
        LibraryService.SignInPollInterval = null;
        _data.Dispose();
    }

    private async Task<Library> OpenAsync()
    {
        var library = LibraryService.Save(new LibraryInput { Name = "MatBill", Kind = LibraryKind.MatBill, ServerUrl = Server, ApiKey = FakeMatBill.Key });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        return library;
    }

    [Fact]
    public async Task The_key_is_checked_and_a_key_without_the_right_is_told_in_german()
    {
        var info = await LibraryService.CheckMatBillAsync(Server, FakeMatBill.Key);
        Assert.Equal("ThixBill", info.Client);
        var unknown = await Assert.ThrowsAsync<BusinessException>(() => LibraryService.CheckMatBillAsync(Server, "mbk_falsch"));
        Assert.Contains("API-Schlüssel", unknown.Message);
        _server.CanUseApp = false;
        var forbidden = await Assert.ThrowsAsync<BusinessException>(() => LibraryService.CheckMatBillAsync(Server, FakeMatBill.Key));
        Assert.Contains("Darf wie ein Programm", forbidden.Message);
        Assert.Throws<BusinessException>(() => LibraryService.Save(new LibraryInput { Name = "X", Kind = LibraryKind.MatBill, ServerUrl = Server, ApiKey = "falsch" }));
    }

    [Theory]
    [InlineData("https://bill.example.com", "https://bill.example.com/")]
    [InlineData("  https://bill.example.com/  ", "https://bill.example.com/")]
    [InlineData("http://192.168.1.20:8080", "http://192.168.1.20:8080/")]
    [InlineData("https://example.com/matbill/", "https://example.com/matbill/")]
    [InlineData("", null)]
    [InlineData("bill.example.com", null)]
    [InlineData("https://", null)]
    [InlineData("ftp://bill.example.com", null)]
    [InlineData(@"C:\Rechnungen", null)]
    [InlineData("https://bill.example.com/?x=1", null)]
    public void The_web_ui_of_matbill_is_its_address(string typed, string? expected) => Assert.Equal(expected, LibraryService.WebUrl(typed));

    [Fact]
    public void Only_a_matbill_library_opens_in_matbill()
    {
        var matBill = LibraryService.Save(new LibraryInput { Name = "MatBill", Kind = LibraryKind.MatBill, ServerUrl = Server + "/", ApiKey = FakeMatBill.Key });
        Assert.Equal("https://bill.example.com/", LibraryService.WebUrl(matBill));
        var folder = Path.Combine(_data.Folder, "Büro");
        Directory.CreateDirectory(folder);
        var local = LibraryService.Save(new LibraryInput { Name = "Büro", Kind = LibraryKind.Folder, FolderPath = folder });
        Assert.Null(LibraryService.WebUrl(local));
        Assert.Null(LibraryService.WebUrl(local with { ServerUrl = Server }));
    }

    [Fact]
    public async Task Every_item_of_a_matbill_library_opens_its_page_in_matbill()
    {
        var library = await OpenAsync();
        var customer = await CustomerService.SaveAsync(new Customer { Name = "Beispiel GmbH", City = "Musterstadt" });
        var product = await ProductService.SaveAsync(new Product { Name = "Beratung", UnitPrice = 90m });
        var invoice = await DocumentService.IssueAsync((await TestData.DraftAsync(customer, 100m)).Id);
        var cancellation = await DocumentService.CancelAsync(invoice.Id, "Test");
        var quote = await DocumentService.SaveDraftAsync(DocumentService.New(DocumentType.Quote, customer.Id) with { Lines = [new DocumentLine { Name = "Angebot", UnitPrice = 10m }] });
        var series = await RecurringService.SaveAsync(RecurringService.New(customer.Id) with
        {
            Name = "Wartung",
            StartDate = new DateOnly(2027, 1, 1),
            Lines = [new DocumentLine { Name = "Wartung", UnitPrice = 10m }],
        });
        var (net, tax, gross) = ExpenseService.Amounts(null, 11.90m, 19m);
        var expense = await ExpenseService.SaveAsync(ExpenseService.New() with { Supplier = "Laden", GrossAmount = gross, NetAmount = net, TaxAmount = tax });

        foreach (var (record, kind) in new (IBillRecord, string)[]
        {
            (invoice, "invoice"), (cancellation, "invoice"), (quote, "quote"), (customer, "customer"), (expense, "expense"), (product, "product"), (series, "recurring"),
        })
        {
            Assert.Equal($"https://bill.example.com/Open/{kind}/{record.Id:D}", LibraryService.WebUrlOf(library, record));
            Assert.Equal(LibraryService.WebUrlOf(library, record), LibraryService.WebUrlOf(record));
        }

        // MatBill does not know an item that was never saved; a library behind a path keeps it
        Assert.Null(LibraryService.WebUrlOf(DocumentService.New(DocumentType.Invoice, customer.Id)));
        Assert.Null(LibraryService.WebUrlOf(new Customer { Name = "Neu" }));
        Assert.Null(LibraryService.WebUrlOf(customer with { Id = Guid.Empty }));
        var behindPath = library with { ServerUrl = "https://example.com/matbill/" };
        Assert.Equal($"https://example.com/matbill/Open/customer/{customer.Id:D}", LibraryService.WebUrlOf(behindPath, customer));
        Assert.Equal($"https://example.com/matbill/Open/quote/{quote.Id:D}", LibraryService.WebUrlOf("https://example.com/matbill/", "quote", quote.Id));

        // no item of another kind of library opens in MatBill, nor without an open library
        var folder = Path.Combine(_data.Folder, "Büro");
        Directory.CreateDirectory(folder);
        var local = LibraryService.Save(new LibraryInput { Name = "Büro", Kind = LibraryKind.Folder, FolderPath = folder });
        Assert.Null(LibraryService.WebUrlOf(local with { ServerUrl = Server }, customer));
        LibraryService.Close();
        Assert.Null(LibraryService.WebUrlOf(customer));
    }

    [Fact]
    public async Task This_computer_signs_in_in_the_browser_and_gets_its_own_key()
    {
        var start = await LibraryService.StartMatBillSignInAsync(Server + "/");
        Assert.Equal("WXYZ-1234", start.UserCode);
        Assert.Equal("thixbill", _server.LastSignIn!["client"]!.GetValue<string>());
        Assert.False(string.IsNullOrWhiteSpace(_server.LastSignIn!["deviceName"]!.GetValue<string>()));

        var waiting = LibraryService.WaitForMatBillSignInAsync(Server, start);
        await Task.Delay(100);
        Assert.False(waiting.IsCompleted);
        _server.Approve();
        var token = await waiting.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(FakeMatBill.Key, token.Token);
        Assert.Equal("Anna Admin", token.AccountName);

        // the key works as the library's, and the code is used up
        var library = LibraryService.Save(new LibraryInput { Name = "MatBill", Kind = LibraryKind.MatBill, ServerUrl = Server, ApiKey = token.Token });
        Assert.True(library.HasSecret);
        await Assert.ThrowsAsync<BusinessException>(() => LibraryService.WaitForMatBillSignInAsync(Server, start));
    }

    [Fact]
    public async Task A_denied_sign_in_and_an_old_matbill_are_told_in_german()
    {
        var start = await LibraryService.StartMatBillSignInAsync(Server);
        _server.Deny();
        var denied = await Assert.ThrowsAsync<BusinessException>(() => LibraryService.WaitForMatBillSignInAsync(Server, start));
        Assert.Contains("abgelehnt", denied.Message);

        var cancelled = new CancellationTokenSource(50);
        var again = await LibraryService.StartMatBillSignInAsync(Server);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => LibraryService.WaitForMatBillSignInAsync(Server, again, cancelled.Token));

        _server.SupportsSignIn = false;
        var old = await Assert.ThrowsAsync<BusinessException>(() => LibraryService.StartMatBillSignInAsync(Server));
        Assert.Contains("Update", old.Message);
        Assert.Equal(nameof(LibraryInput.ServerUrl), old.Field);

        var withoutKey = Assert.Throws<BusinessException>(() => LibraryService.Save(new LibraryInput { Name = "X", Kind = LibraryKind.MatBill, ServerUrl = Server }));
        Assert.Contains("Im Browser anmelden", withoutKey.Message);
    }

    [Fact]
    public async Task MatBill_gives_numbers_and_pdfs_and_its_company_is_read_only()
    {
        await OpenAsync();
        Assert.True(LibraryService.IsServer);
        Assert.Equal("MatBill GmbH", CompanyService.Get().Name);
        await Assert.ThrowsAsync<BusinessException>(() => CompanyService.SaveAsync(CompanyService.Get() with { Name = "Anders" }));

        var customer = await CustomerService.SaveAsync(new Customer { Name = "Beispiel GmbH", Street = "Hauptstraße 1", PostalCode = "12345", City = "Musterstadt" });
        Assert.Equal("K-0001", customer.Number);
        var draft = await TestData.DraftAsync(customer, 100m);
        Assert.NotNull(_server.Find(draft.Id));
        var issued = await DocumentService.IssueAsync(draft.Id);
        Assert.Equal("MB-2026-0001", issued.Number);
        Assert.Equal("%PDF-1.7 MatBill", System.Text.Encoding.ASCII.GetString(await DocumentService.PdfAsync(issued)));

        var cancellation = await DocumentService.CancelAsync(issued.Id, "Test");
        Assert.Equal(DocumentType.Cancellation, cancellation.Type);
        Assert.Equal(DocumentStatus.Cancelled, DocumentService.Find(issued.Id)!.Status);
    }

    [Fact]
    public async Task A_change_in_matbill_comes_with_the_feed_and_an_older_save_is_refused()
    {
        await OpenAsync();
        var customer = await CustomerService.SaveAsync(new Customer { Name = "Beispiel GmbH" });
        _server.ChangeOnServer(customer.Id, record => record["city"] = "Berlin");

        // the watch loop may have taken the change already: what counts is that it is here
        await LibraryService.PollAsync();
        Assert.Equal("Berlin", CustomerService.Find(customer.Id)!.City);
        var conflict = await Assert.ThrowsAsync<BusinessException>(() => CustomerService.SaveAsync(customer with { Phone = "1" }));
        Assert.Contains("inzwischen in MatBill", conflict.Message);

        await CustomerService.DeleteAsync(customer.Id);
        Assert.Null(CustomerService.Find(customer.Id));
        LibraryService.Close();
        await LibraryService.OpenAsync();
        await LibraryService.ScanAsync();
        Assert.Empty(CustomerService.List());
    }

    [Fact]
    public async Task Payments_follow_matbill_which_knows_no_part_payments()
    {
        await OpenAsync();
        var customer = await CustomerService.SaveAsync(new Customer { Name = "Beispiel GmbH", City = "Musterstadt" });
        var issued = await DocumentService.IssueAsync((await TestData.DraftAsync(customer, 100m)).Id);

        var part = await Assert.ThrowsAsync<BusinessException>(() => DocumentService.AddPaymentAsync(issued.Id, new DateOnly(2026, 12, 1), 50m, "", ""));
        Assert.Contains("Teilzahlungen", part.Message);
        var paid = await DocumentService.AddPaymentAsync(issued.Id, new DateOnly(2026, 12, 1), issued.GrossTotal, "Überweisung", "");
        Assert.Equal(DocumentStatus.Paid, paid.Status);

        // the payment id is MatBill's; taking it back answers 204 and the feed brings the invoice
        var open = await DocumentService.RemovePaymentAsync(issued.Id, paid.Payments[0].Id);
        Assert.Equal(DocumentStatus.Open, open.Status);
    }

    [Fact]
    public async Task Series_of_matbill_run_on_the_server_never_here()
    {
        await OpenAsync();
        var customer = await CustomerService.SaveAsync(new Customer { Name = "Beispiel GmbH" });
        await RecurringService.SaveAsync(RecurringService.New(customer.Id) with
        {
            Name = "Wartung",
            StartDate = new DateOnly(2026, 1, 1),
            Lines = [new DocumentLine { Name = "Wartung", UnitPrice = 10m }],
        });
        var run = await RecurringService.RunDueAsync();
        Assert.Equal(0, run.Created);
        Assert.DoesNotContain(_server.Calls, call => call.Contains("/issue", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_receipt_goes_to_matbill_and_comes_back_to_open()
    {
        await OpenAsync();
        var (net, tax, gross) = ExpenseService.Amounts(null, 11.90m, 19m);
        var expense = await ExpenseService.SaveAsync(ExpenseService.New() with { Supplier = "Laden", GrossAmount = gross, NetAmount = net, TaxAmount = tax });
        var file = Path.Combine(_data.Folder, "beleg.pdf");
        File.WriteAllText(file, "%PDF beleg");
        var saved = await ExpenseService.AddReceiptAsync(expense.Id, file);
        Assert.Equal(["beleg.pdf"], saved.Receipts);
        Assert.Equal("%PDF beleg", File.ReadAllText(await ExpenseService.ReceiptFileAsync(expense.Id, "beleg.pdf")));
    }
}
