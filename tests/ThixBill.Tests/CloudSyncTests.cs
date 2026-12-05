using ThixBill.Core.Business;
using ThixBill.Core.Infrastructure;
using ThixBill.Core.Models;

namespace ThixBill.Tests;

/// <summary>
/// ThixCloud (MatCloud, app "bill"): the libraries of one computer appear on the other – never a password or an API key –, a deletion is a tombstone, and a
/// cloud library carries every file of it to the other device, where it is a readable library of its own. Against <see cref="FakeCloud"/>.
/// </summary>
public sealed class CloudSyncTests : IDisposable
{
    private const string Server = "https://cloud.example.com";
    private readonly TestData _data = new();
    private readonly FakeCloud _cloud = new();

    public CloudSyncTests()
    {
        CloudClient.HandlerForTests = () => _cloud;
    }

    public void Dispose() => _data.Dispose();

    [Fact]
    public async Task Libraries_reach_the_other_computer_without_their_secrets()
    {
        var folder = _data.Path_("Büro");
        Directory.CreateDirectory(folder);
        await CloudSyncService.ConnectAsync(Server, FakeCloud.UserName, FakeCloud.Password, "Anna-PC");
        var library = LibraryService.Save(new LibraryInput { Name = "Büro", Kind = LibraryKind.Folder, FolderPath = folder });
        LibraryService.Save(new LibraryInput { Name = "NAS", Kind = LibraryKind.NetworkShare, ShareAddress = @"\\nas\buero", UserName = "anna", Password = "nas-geheim" });
        LibraryService.Save(new LibraryInput { Name = "MatBill", Kind = LibraryKind.MatBill, ServerUrl = "https://bill.example.com", ApiKey = "mbk_geheim" });
        await CloudSyncService.SyncOnceAsync();

        Assert.DoesNotContain(_cloud.Live("libraries"), item => item.Data!.Contains("geheim", StringComparison.Ordinal));
        Assert.Equal(3, _cloud.Live("libraries").Count);

        _data.UseComputer("ben-pc");
        CloudSyncService.ResetForTests();
        await CloudSyncService.ConnectAsync(Server, FakeCloud.UserName, FakeCloud.Password, "Ben-Laptop");
        await CloudSyncService.SyncOnceAsync();

        Assert.Equal(["Büro", "MatBill", "NAS"], LibraryService.List().Select(each => each.Name).Order());
        Assert.All(LibraryService.List(), each => Assert.False(each.HasSecret));
        Assert.Equal(folder, LibraryService.Find(library.Id)!.FolderPath);
    }

    [Fact]
    public async Task A_cloud_library_is_a_readable_library_on_every_device()
    {
        await CloudSyncService.ConnectAsync(Server, FakeCloud.UserName, FakeCloud.Password, "Anna-PC");
        var annaFolder = _data.Path_("anna", "Büro");
        var library = LibraryService.Save(new LibraryInput { Name = "Büro", Kind = LibraryKind.Cloud, FolderPath = annaFolder });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        await TestData.CompanyAsync();
        var customer = await TestData.CustomerAsync();
        var invoice = await DocumentService.IssueAsync((await TestData.DraftAsync(customer, 100m)).Id);
        await CloudSyncService.SyncOnceAsync();

        Assert.Contains(_cloud.Live("files"), item => item.Key.EndsWith($"{invoice.Number} Beispiel GmbH.pdf", StringComparison.Ordinal));
        Assert.Contains(_cloud.Live("files"), item => item.Key.EndsWith("/Firma.json", StringComparison.Ordinal));
        Assert.DoesNotContain(_cloud.Live("libraries"), item => item.Data!.Contains("anna", StringComparison.OrdinalIgnoreCase));

        // Ben's device: the library comes with the definition, its files with the files – a folder of his own choice
        _data.UseComputer("ben-pc");
        CloudSyncService.ResetForTests();
        await CloudSyncService.ConnectAsync(Server, FakeCloud.UserName, FakeCloud.Password, "Ben-Laptop");
        await CloudSyncService.SyncOnceAsync();
        var onBen = LibraryService.Find(library.Id)!;
        Assert.Equal(LibraryKind.Cloud, onBen.Kind);
        Assert.NotEqual(annaFolder, onBen.FolderPath);
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        Assert.Equal(invoice.Number, DocumentService.Find(invoice.Id)!.Number);
        Assert.StartsWith(_data.Folder, onBen.FolderPath, StringComparison.OrdinalIgnoreCase);
        Assert.Throws<BusinessException>(() => LibraryService.Save(new LibraryInput { Id = onBen.Id, Name = onBen.Name, Kind = LibraryKind.Cloud, FolderPath = _data.Path_("woanders") }));
        Assert.True(File.Exists(Path.Combine(onBen.FolderPath, "Rechnungen", AppClock.Today.Year.ToString(), $"{invoice.Number} Beispiel GmbH.pdf")));

        // a payment Ben notes goes back to Anna
        await DocumentService.AddPaymentAsync(invoice.Id, AppClock.Today, invoice.GrossTotal, "Überweisung", "");
        await CloudSyncService.SyncOnceAsync();
        _data.UseComputer("anna-pc");
        CloudSyncService.ResetForTests();
        await CloudSyncService.SyncOnceAsync();
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        Assert.Equal(DocumentStatus.Paid, DocumentService.Find(invoice.Id)!.Status);
    }

    [Fact]
    public void A_path_from_the_cloud_never_leaves_the_folder_of_its_library()
    {
        var id = Guid.NewGuid();
        Assert.True(CloudLibraryMirror.TryParseKey($"{id:N}/Rechnungen/2026/a.json", out var parsed, out var path));
        Assert.Equal(id, parsed);
        Assert.Equal("Rechnungen/2026/a.json", path);
        Assert.False(CloudLibraryMirror.TryParseKey($"{id:N}/../a.json", out _, out _));
        Assert.False(CloudLibraryMirror.TryParseKey($"{id:N}//etc/passwd", out _, out _));
        Assert.False(CloudLibraryMirror.TryParseKey($"{id:N}/C:/a.json", out _, out _));
        Assert.False(CloudLibraryMirror.TryParseKey("kein-guid/a.json", out _, out _));
    }

    [Fact]
    public async Task A_removed_library_goes_on_every_computer_but_its_files_stay()
    {
        var folder = _data.Path_("Büro");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "Firma.json"), "{}");
        await CloudSyncService.ConnectAsync(Server, FakeCloud.UserName, FakeCloud.Password, "Anna-PC");
        var library = LibraryService.Save(new LibraryInput { Name = "Büro", Kind = LibraryKind.Folder, FolderPath = folder });
        await CloudSyncService.SyncOnceAsync();

        _data.UseComputer("ben-pc");
        CloudSyncService.ResetForTests();
        await CloudSyncService.ConnectAsync(Server, FakeCloud.UserName, FakeCloud.Password, "Ben-Laptop");
        await CloudSyncService.SyncOnceAsync();
        LibraryService.Delete(library.Id);
        await CloudSyncService.SyncOnceAsync();

        _data.UseComputer("anna-pc");
        CloudSyncService.ResetForTests();
        await CloudSyncService.SyncOnceAsync();
        Assert.Empty(LibraryService.List());
        Assert.True(File.Exists(Path.Combine(folder, "Firma.json")));
    }
}
