using System.Net;
using System.Text;
using Avalonia.Headless.XUnit;
using ThixBill.Core.Business;
using ThixBill.Core.Models;
using ThixBill.Core.Sources;

namespace ThixBill.UiTests;

/// <summary>A MatBill library is set up by signing this computer in in the browser: the form shows the code, opens MatBill's page and takes the key it gets.</summary>
public sealed class LibrarySignInTests : IDisposable
{
    private readonly TestData _data = new();
    private readonly SignInServer _server = new();

    public LibrarySignInTests()
    {
        MatBillClient.HandlerForTests = () => _server;
        LibraryService.SignInPollInterval = TimeSpan.FromMilliseconds(20);
    }

    public void Dispose()
    {
        LibraryService.SignInPollInterval = null;
        _data.Dispose();
    }

    [AvaloniaFact]
    public async Task The_matbill_form_signs_in_in_the_browser_without_a_key()
    {
        var window = await TestData.WindowAsync();
        window.ShowLibraryForm(null);
        var form = window.LibraryForm;
        form.KindCards.SelectedKey = "matbill";
        form.Tabs.SelectedIndex = 1;
        await TestData.SettleAsync();
        Assert.True(form.SignInButton.IsEffectivelyVisible);
        Assert.False(form.CodeCard.IsVisible);
        Assert.Equal("Noch nicht angemeldet.", form.AccountText.Text);

        form.ServerUrlBox.Text = "https://bill.example.com";
        WindowTests.Click(form.SignInButton);
        await TestData.UntilAsync(() => form.CodeCard.IsVisible && form.CodeText.Text == "WXYZ-1234", "the code is shown");
        Assert.True(form.CodeCard.IsEffectivelyVisible);
        Assert.False(form.SignInButton.IsEnabled);
        Assert.Contains("https://bill.example.com/Admin/Api/Link?code=WXYZ-1234", _data.Opened);

        _server.Approved = true;
        await TestData.UntilAsync(() => !form.CodeCard.IsVisible && form.SignInButton.IsEnabled, "the sign-in is done", () => form.AccountText.Text ?? "");
        Assert.StartsWith("Angemeldet bei MatBill", form.AccountText.Text);
        Assert.Equal("MatBill", form.NameBox.Text);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_matbill_library_opens_in_matbill_from_the_list_and_the_form()
    {
        var folder = Path.Combine(_data.Folder, "Büro");
        Directory.CreateDirectory(folder);
        var local = LibraryService.Save(new LibraryInput { Name = "Büro", Kind = LibraryKind.Folder, FolderPath = folder });
        var matBill = LibraryService.Save(new LibraryInput { Name = "MatBill", Kind = LibraryKind.MatBill, ServerUrl = "https://bill.example.com/", ApiKey = "mbk_test" });
        var window = await TestData.WindowAsync();
        window.ShowLibraries();
        await TestData.SettleAsync();
        var page = window.LibrariesPage;
        Assert.True(page.OpenInMatBillButton.IsVisible);

        page.Table.SelectedItem = page.Table.List.Items.Cast<LibrarySummary>().First(summary => summary.Library.Id == local.Id);
        await TestData.SettleAsync();
        Assert.False(page.OpenInMatBillButton.IsEnabled);
        page.Table.SelectedItem = page.Table.List.Items.Cast<LibrarySummary>().First(summary => summary.Library.Id == matBill.Id);
        await TestData.SettleAsync();
        Assert.True(page.OpenInMatBillButton.IsEnabled);
        WindowTests.Click(page.OpenInMatBillButton);
        Assert.Equal("https://bill.example.com/", Assert.Single(_data.Opened));

        window.ShowLibraryForm(matBill.Id);
        var form = window.LibraryForm;
        form.Tabs.SelectedIndex = 1;
        await TestData.SettleAsync();
        Assert.True(form.OpenInMatBillButton.IsEffectivelyVisible);
        Assert.True(form.OpenInMatBillButton.IsEnabled);
        WindowTests.Click(form.OpenInMatBillButton);
        Assert.Equal(2, _data.Opened.Count(url => url == "https://bill.example.com/"));

        window.ShowLibraryForm(null);
        form.KindCards.SelectedKey = "matbill";
        form.Tabs.SelectedIndex = 1;
        await TestData.SettleAsync();
        Assert.False(form.OpenInMatBillButton.IsEnabled);
        form.ServerUrlBox.Text = "http://192.168.1.20:8080";
        await TestData.SettleAsync();
        Assert.True(form.OpenInMatBillButton.IsEnabled);
        WindowTests.Click(form.OpenInMatBillButton);
        Assert.Equal("http://192.168.1.20:8080/", _data.Opened[^1]);
        WindowTests.Close(window);
    }

    /// <summary>The sign-in of MatBill's app API and its info call, nothing more.</summary>
    private sealed class SignInServer : HttpMessageHandler
    {
        public volatile bool Approved;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            return Task.FromResult(path switch
            {
                "/api/app/v1/device/start" => Json(HttpStatusCode.OK,
                    """{"deviceCode":"dc","userCode":"WXYZ-1234","verificationUrl":"https://bill.example.com/Admin/Api/Link?code=WXYZ-1234","interval":1,"expiresIn":600}"""),
                "/api/app/v1/device/poll" when !Approved => Json((HttpStatusCode)428, """{"error":"authorization_pending","message":"waiting"}"""),
                "/api/app/v1/device/poll" => Json(HttpStatusCode.OK, """{"token":"mbk_signed_in","accountName":"Anna Admin"}"""),
                "/api/app/v1/info" when request.Headers.Authorization?.Parameter == "mbk_signed_in" =>
                    Json(HttpStatusCode.OK, """{"server":"MatBill","version":"0.1.99","client":"ThixBill · TEST-PC","smallBusiness":false}"""),
                _ => Json(HttpStatusCode.Unauthorized, """{"error":"invalid_key","message":"no"}"""),
            });
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string json) => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }
}
