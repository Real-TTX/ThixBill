using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Avalonia.Threading;
using MatCloud.Contract;
using ThixBill.Core.Business;
using ThixBill.Core.Files;
using ThixBill.Core.Infrastructure;
using ThixBill.Core.Models;
using ThixBill.Core.Sources;

namespace ThixBill;

/// <summary>
/// "ThixBill.exe --self-test &lt;report file&gt;": the published program checks itself – everything trimming or single-file packaging could break silently: JSON of
/// settings, sync and update manifest, SQLite (the libraries), the library format (the sample library written through the services), QuestPDF with its native
/// library, the e-invoice (ZUGFeRD XML embedded and read back with PdfPig), the export ZIP, the protected token store, Windows shortcuts (COM) and every window of
/// the app with its bindings. It
/// runs in a fresh temporary data folder (Program sets it), never touches the user's data, writes a report and ends with exit code 0 (all passed) or 1. CI runs it
/// on every Windows build.
/// </summary>
internal static class SelfTest
{
    public const string Argument = "--self-test";

    public static async Task<int> RunAsync(string reportPath)
    {
        var report = new StringBuilder($"ThixBill {AppInfo.Version} self test, data folder {AppPaths.DataDirectory}{Environment.NewLine}");
        var failures = 0;

        async Task Check(string name, Func<Task<string>> check)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                var note = await check();
                report.AppendLine($"ok    {name} ({watch.ElapsedMilliseconds} ms){(note.Length > 0 ? " – " + note : "")}");
            }
            catch (Exception exception)
            {
                failures++;
                report.AppendLine($"FAIL  {name}: {exception}");
            }
        }

        await Check("settings (JSON)", () =>
        {
            SettingsService.Update(settings => settings with { Theme = ThemeChoice.Dark, WatchIntervalSeconds = 60 });
            SettingsStore.Reset();
            var read = SettingsService.Get();
            Ensure(read is { Theme: ThemeChoice.Dark, WatchIntervalSeconds: 60 }, "settings did not survive a save");
            return Task.FromResult("");
        });

        await Check("update manifest (JSON)", () =>
        {
            const string json = """{"version":"0.1.9-20261115","channel":"release","buildNumber":9,"setup":"ThixBillSetup.exe","sha256":"AB","packages":{"win-x64":{"file":"ThixBillSetup.exe","sha256":"AB"}}}""";
            var manifest = new HttpResponseMessage { Content = new StringContent(json, Encoding.UTF8, "application/json") }.Content
                .ReadFromJsonAsync<UpdateManifest>().GetAwaiter().GetResult();
            Ensure(manifest is { BuildNumber: 9 } && UpdateService.PackageFor(manifest, "win-x64")?.File == "ThixBillSetup.exe", "manifest not read");
            return Task.FromResult("");
        });

        await Check("MatCloud contract (JSON)", () =>
        {
            var now = DateTimeOffset.UtcNow;
            var item = new SyncItemDto { Collection = "libraries", Key = Guid.NewGuid().ToString("D"), Data = "{\"name\":\"x\"}", UpdatedAt = now, Revision = 3 };
            var json = JsonSerializer.Serialize(new SyncChangeSet([item], 3, false), CloudContract.Json);
            var back = JsonSerializer.Deserialize<SyncChangeSet>(json, CloudContract.Json);
            Ensure(back is { Latest: 3 } && back.Items[0].Key == item.Key, "change set not read back");
            Ensure(CloudApps.Find(CloudApps.Bill)?.Name == "ThixBill", "app id missing in the contract");
            return Task.FromResult("");
        });

        await Check("MatBill app API (JSON, sign-in in the browser)", () =>
        {
            var start = JsonSerializer.Deserialize<MatBillDeviceStart>(
                """{"deviceCode":"d","userCode":"WXYZ-1234","verificationUrl":"https://bill.example.com/Admin/Api/Link?code=WXYZ-1234","interval":5,"expiresIn":600}""", LibraryFiles.Options);
            Ensure(start is { UserCode: "WXYZ-1234", Interval: 5, ExpiresIn: 600 } && start.VerificationUrl.EndsWith("WXYZ-1234", StringComparison.Ordinal), "device start not read");
            var token = JsonSerializer.Deserialize<MatBillDeviceToken>("""{"token":"mbk_x","accountName":"Anna"}""", LibraryFiles.Options);
            Ensure(token is { Token: "mbk_x", AccountName: "Anna" }, "device token not read");
            var info = JsonSerializer.Deserialize<MatBillInfo>("""{"server":"MatBill","version":"1.0","client":"ThixBill","smallBusiness":true}""", LibraryFiles.Options);
            Ensure(info is { Client: "ThixBill", SmallBusiness: true }, "info not read");
            return Task.FromResult("");
        });

        var sampleFolder = Path.Combine(AppPaths.DataDirectory, "Beispiel");
        await Check("sample library (format, SQLite, index, numbers)", async () =>
        {
            await SampleLibrary.CreateAsync(sampleFolder);
            var invoices = DocumentService.List(quotes: false);
            Ensure(invoices.Count(document => !document.IsDraft) >= 6, $"{invoices.Count} invoices");
            Ensure(File.Exists(Path.Combine(sampleFolder, LibraryLayout.CompanyFileName)), "Firma.json missing");
            Ensure(Directory.EnumerateFiles(Path.Combine(sampleFolder, LibraryLayout.InvoicesFolder), "*.pdf", SearchOption.AllDirectories).Count() >= 6, "PDFs missing");
            Ensure(invoices.Select(document => document.Number).Where(number => number.Length > 0).Distinct().Count() == invoices.Count(document => document.Number.Length > 0), "a number twice");
            return $"{invoices.Count} invoices, {CustomerService.List().Count} customers, {ExpenseService.List().Count} expenses";
        });

        await Check("PDF and e-invoice (QuestPDF, ZUGFeRD, PdfPig)", async () =>
        {
            var invoice = DocumentService.List(quotes: false, DocumentFilter.Paid).First();
            var pdf = await DocumentService.PdfAsync(invoice);
            Ensure(pdf.Length > 10_000 && pdf[0] == '%' && pdf[1] == 'P', "no PDF");
            var read = Core.Documents.EInvoice.Read(pdf, "x.pdf");
            Ensure(read is { FromEInvoice: true } && read.Number == invoice.Number && read.Gross == invoice.GrossTotal, "the e-invoice inside the PDF was not read back");
            var xml = DocumentService.Xml(invoice, xrechnung: true);
            Ensure(Encoding.UTF8.GetString(xml).Contains(invoice.Number, StringComparison.Ordinal), "no XRechnung");
            var pages = await DocumentService.PreviewAsync(invoice, 48);
            Ensure(pages.Count >= 1 && pages[0].Length > 1000, "no preview picture");
            return $"{pdf.Length / 1024} KB";
        });

        await Check("export (ZIP, CSV)", async () =>
        {
            var zip = Path.Combine(AppPaths.DataDirectory, "export.zip");
            var files = await ReportService.ExportYearAsync(AppClock.Today.Year, zip);
            using var archive = System.IO.Compression.ZipFile.OpenRead(zip);
            Ensure(archive.Entries.Any(entry => entry.FullName == "Rechnungen.csv") && files >= 6, "export incomplete");
            return $"{archive.Entries.Count} entries";
        });

        await Check("install options (installer.json, arguments)", () =>
        {
            Ensure(InstallerOptions.Config is { Autostart: not null, DesktopShortcut: not null, AutomaticUpdates: not null }, "installer.json not read");
            var request = InstallerOptions.Parse([InstallerOptions.QuietArgument, "--autostart=no", "--desktop-shortcut=yes"]);
            Ensure(request is { Action: SetupAction.Install, Choices: { Autostart: false, DesktopShortcut: true } }, "arguments not read");
            return Task.FromResult("");
        });

        await Check("token store", () =>
        {
            var stored = TokenStore.Save("self-test", "geheim");
            Ensure(TokenStore.Read("self-test", stored) == "geheim", "token not read back");
            TokenStore.Delete("self-test");
            return Task.FromResult("");
        });

        if (OperatingSystem.IsWindows())
        {
            await Check("shortcut (COM)", () =>
            {
                var link = Path.Combine(AppPaths.DataDirectory, "ThixBill.lnk");
                Core.Platform.Windows.ShellLink.Write(link, App.ExecutablePath, AppPaths.DataDirectory, "Selbsttest", App.ExecutablePath);
                Ensure(File.Exists(link) && new FileInfo(link).Length > 0, "no .lnk written");
                return Task.FromResult("");
            });
        }

        await Check("windows and bindings", async () =>
        {
            var window = new MainWindow();
            window.ShowFromTray();
            window.ShowOverview();
            await Settle(20);
            window.ShowDocuments(false);
            await Settle();
            Ensure(window.InvoicesPage.Table.ItemCount >= 6, $"the list shows {window.InvoicesPage.Table.ItemCount} invoices");
            var issued = DocumentService.List(false, DocumentFilter.Paid).First();
            window.ShowDocumentForm(issued.Id, null, null);
            await Settle(30);
            window.GoBack();
            window.ShowDocumentForm(null, Core.Models.DocumentType.Invoice, null);
            await Settle(20);
            window.GoBack();
            window.ShowDocuments(true);
            await Settle();
            window.ShowRecurring();
            await Settle();
            window.ShowRecurringForm(RecurringService.List()[0].Id);
            await Settle();
            window.ShowExpenses(null);
            await Settle();
            window.ShowExpenseForm(ExpenseService.List()[0].Id);
            await Settle();
            window.ShowCustomers();
            await Settle();
            window.ShowCustomerForm(CustomerService.List()[0].Id);
            await Settle();
            window.ShowProducts();
            await Settle();
            window.ShowProductForm(null);
            await Settle();
            window.ShowExport();
            await Settle();
            window.ShowCompany(Pages.CompanyPage.PaperTab);
            await Settle(30);
            window.ShowLibraries();
            await Settle();
            Ensure(window.LibrariesPage.Table.ItemCount == 1, "no library listed");
            window.ShowLibraryForm(LibraryService.Current!.Id);
            await Settle();
            window.ShowSettings();
            await Settle();
            window.ShowAbout();
            await Settle();
            if (OperatingSystem.IsWindows())
            {
                var setup = Setup.ThixBillSetup.Create(isUninstall: false, InstallService.IsInstalled, InstallService.InstalledVersion, InstallService.ProgramFolder, _ => Task.CompletedTask);
                setup.Show();
                await Settle();
                setup.Close();
            }

            ProblemReports.WriteHang(TimeSpan.FromSeconds(9), withDump: false);
            Dialogs.ProblemReportDialog.ShowUnseen()?.Close();
            window.IsExiting = true;
            window.Close();
            return "";
        });

        report.AppendLine(failures == 0 ? "PASSED" : $"FAILED ({failures})");
        await File.WriteAllTextAsync(reportPath, report.ToString(), Encoding.UTF8);

        // The temporary data folder goes again (unless the report was written into it).
        Database.Close();
        if (!Path.GetFullPath(reportPath).StartsWith(Path.GetFullPath(AppPaths.DataDirectory), StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                Directory.Delete(AppPaths.DataDirectory, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        return failures == 0 ? 0 : 1;
    }

    private static void Ensure(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static async Task Settle(int rounds = 10)
    {
        for (var round = 0; round < rounds; round++)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            await Task.Delay(30);
        }
    }
}
