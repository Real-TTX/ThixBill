using MatCloud.Contract;
using ThixBill.Core.Business;
using ThixBill.Core.Infrastructure;
using ThixBill.Core.Models;
using ThixBill.Core.Platform;
using ThixBill.Core.Sources;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace ThixBill.Tests;

/// <summary>
/// A test's own world: a temporary folder, a data folder per "computer" (<see cref="UseComputer"/>: two computers on one share), the token store in memory,
/// no policies, no real cloud, MatBill or file system actions. Tests never touch real data, the Keychain, the registry or LaunchAgents.
/// </summary>
internal sealed class TestData : IDisposable
{
    public TestData()
    {
        Folder = Path.Combine(Path.GetTempPath(), "thixbill-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Folder);
        LibraryService.Close();
        Database.Close();
        TokenStore.UseMemoryForTests(true);
        CloudHandoff.Folder = Path.Combine(Folder, "handoff"); // never the sign-in a real ThixLauncher left
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        CloudClient.HandlerForTests = null;
        MatBillClient.HandlerForTests = null;
        FileSystemActions.ForTests = (action, path) => Actions.Add((action, path));
        CloudSyncService.ResetForTests();
        LibraryService.RunsSeriesInBackground = false;
        LibraryService.WatchesInBackground = false;
        CloudSyncService.RunsInBackground = false;
        AppClock.Pin(null);
        UseComputer("anna-pc");
    }

    public string Folder { get; }

    public List<(string Action, string Path)> Actions { get; } = [];

    /// <summary>Another computer: its own data folder (settings, device id, index) – the library folder is the same "share".</summary>
    public void UseComputer(string name)
    {
        LibraryService.Close();
        Database.Close();
        AppPaths.UseDirectoryForTests(Path.Combine(Folder, "computers", name));
        AppInfo.UseMachineNameForTests(name.ToUpperInvariant());
        SettingsStore.Reset();
        SettingsService.Update(settings => settings with { WatchIntervalSeconds = 3600 });
    }

    /// <summary>A new, empty folder library opened on the current computer.</summary>
    public async Task<Library> OpenNewAsync(string name = "Büro")
    {
        var folder = Path.Combine(Folder, name);
        Directory.CreateDirectory(folder);
        return await OpenFolderAsync(folder, name);
    }

    public static async Task<Library> OpenFolderAsync(string folder, string name = "Büro")
    {
        var library = LibraryService.List().FirstOrDefault(item => item.FolderPath == folder)
            ?? LibraryService.Save(new LibraryInput { Name = name, Kind = LibraryKind.Folder, FolderPath = folder });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        return library;
    }

    /// <summary>The company every issuing test needs (name, address, tax number).</summary>
    public static Task<Company> CompanyAsync(bool smallBusiness = false) => CompanyService.SaveAsync(CompanyService.Get() with
    {
        Name = "Test GmbH",
        Street = "Teststraße 1",
        PostalCode = "12345",
        City = "Teststadt",
        TaxNumber = "12/345/67890",
        Iban = "DE02120300000000202051",
        SmallBusiness = smallBusiness,
    });

    public static async Task<Customer> CustomerAsync(string name = "Beispiel GmbH") =>
        await CustomerService.SaveAsync(new Customer { Name = name, Street = "Hauptstraße 1", PostalCode = "12345", City = "Musterstadt" });

    /// <summary>A saved draft invoice (or quote) for a customer with one position.</summary>
    public static async Task<BillDocument> DraftAsync(Customer customer, decimal price = 100m, DocumentType type = DocumentType.Invoice, decimal quantity = 1m) =>
        await DocumentService.SaveDraftAsync(DocumentService.New(type, customer.Id) with
        {
            Lines = [new DocumentLine { Name = "Beratung", Quantity = quantity, Unit = "Stunde", UnitPrice = price, TaxRate = 19m }],
        });

    public string Path_(params string[] parts) => Path.Combine([Folder, .. parts]);

    public void Dispose()
    {
        CloudSyncService.Stop();
        LibraryService.Close();
        Database.Close();
        CloudClient.HandlerForTests = null;
        MatBillClient.HandlerForTests = null;
        FileSystemActions.ForTests = null;
        AccessPolicy.UsePolicyReaderForTests(null);
        TokenStore.UseMemoryForTests(false);
        CloudHandoff.Folder = CloudHandoff.DefaultFolder();
        SettingsStore.Reset();
        AppPaths.UseDirectoryForTests(null);
        AppInfo.UseMachineNameForTests(null);
        AppClock.Pin(null);
        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
