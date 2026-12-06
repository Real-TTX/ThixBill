using Avalonia.Headless.XUnit;
using ThixBill.Core.Business;
using ThixBill.Core.Models;
using ThixBill.Core.Sources;
using ThixBill.Tests;

namespace ThixBill.UiTests;

/// <summary>„In MatBill öffnen“ on an item's page: only in a MatBill library and only for an item MatBill knows; it opens <c>&lt;server&gt;/Open/&lt;kind&gt;/&lt;id&gt;</c>.</summary>
public sealed class OpenInMatBillTests : IDisposable
{
    private readonly TestData _data = new();
    private readonly FakeMatBill _server = new();

    public OpenInMatBillTests() => MatBillClient.HandlerForTests = () => _server;

    public void Dispose() => _data.Dispose();

    [AvaloniaFact]
    public async Task The_page_of_a_customer_of_a_matbill_library_opens_it_in_matbill()
    {
        var library = LibraryService.Save(new LibraryInput { Name = "MatBill", Kind = LibraryKind.MatBill, ServerUrl = "https://bill.example.com", ApiKey = FakeMatBill.Key });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        var customer = await CustomerService.SaveAsync(new Customer { Name = "Beispiel GmbH", City = "Musterstadt" });
        var window = await TestData.WindowAsync();

        // a new customer is not in MatBill yet
        window.ShowCustomerForm(null);
        await TestData.SettleAsync();
        Assert.False(window.CustomerForm.OpenInMatBillButton.IsVisible);

        window.ShowCustomerForm(customer.Id);
        await TestData.SettleAsync();
        var button = window.CustomerForm.OpenInMatBillButton;
        Assert.True(button.IsEffectivelyVisible);
        Assert.True(button.IsEnabled);
        WindowTests.Click(button);
        Assert.Equal($"https://bill.example.com/Open/customer/{customer.Id:D}", Assert.Single(_data.Opened));

        // an invoice of the customer: its page has the button too, as a MatBill invoice
        var draft = await DocumentService.SaveDraftAsync(DocumentService.New(DocumentType.Invoice, customer.Id) with { Lines = [new DocumentLine { Name = "Beratung", UnitPrice = 90m }] });
        window.ShowDocumentForm(draft.Id, null, null);
        await TestData.SettleAsync();
        Assert.True(window.DocumentForm.OpenInMatBillButton.IsEffectivelyVisible);
        WindowTests.Click(window.DocumentForm.OpenInMatBillButton);
        Assert.Equal($"https://bill.example.com/Open/invoice/{draft.Id:D}", _data.Opened[^1]);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task The_page_of_a_customer_of_a_folder_library_has_no_matbill()
    {
        await _data.OpenEmptyAsync();
        var customer = await CustomerService.SaveAsync(new Customer { Name = "Beispiel GmbH", City = "Musterstadt" });
        var window = await TestData.WindowAsync();
        window.ShowCustomerForm(customer.Id);
        await TestData.SettleAsync();
        Assert.False(window.CustomerForm.OpenInMatBillButton.IsVisible);
        WindowTests.Close(window);
    }
}
