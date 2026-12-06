using System.Net;
using System.Text;
using Avalonia.Headless.XUnit;
using ThixBill.Core.Business;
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
