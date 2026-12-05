using System.Text.Json;
using MatCloud.Contract;
using ThixBill.Core.Infrastructure;
using ThixBill.Core.Models;

namespace ThixBill.Core.Business;

/// <summary>
/// ThixBill's items in the general sync of MatCloud (app <see cref="AppId"/>): collection "libraries" (key = the GUID, data = JSON of the definition – never the
/// password or the API key, which stay on each computer) and "files" (the files of the cloud libraries, <see cref="CloudLibraryMirror"/>). Deleting is a
/// tombstone. The last writer wins by UpdatedAt (MatCloud's rule). The records of folder, share and MatBill libraries never go to the cloud: they live in the library.
/// </summary>
internal static class CloudSyncItems
{
    /// <summary>ThixBill's app id in MatCloud.</summary>
    public const string AppId = CloudApps.Bill;

    public const string Libraries = "libraries";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The table of a pending row.</summary>
    public static string TableOf(PendingRow row) => row.Kind;

    /// <summary>The item for a pending row (null when the row is gone meanwhile or too large for the cloud).</summary>
    public static SyncItemDto? ToItem(PendingRow row)
    {
        if (row.IsDeleted)
        {
            return new SyncItemDto { Collection = Libraries, Key = row.Id.ToString("D"), UpdatedAt = row.ClientUpdateDate, IsDeleted = true };
        }

        var data = LibraryData(row.Id);
        if (data is null || data.Length > SyncContract.MaxDataLength)
        {
            return null;
        }

        return new SyncItemDto { Collection = Libraries, Key = row.Id.ToString("D"), Data = data, UpdatedAt = row.ClientUpdateDate };
    }

    /// <summary>Applies an item of the cloud here (when it is newer than what this computer has).</summary>
    public static void Apply(SyncItemDto item)
    {
        if (item.Collection == CloudLibraryMirror.FilesCollection)
        {
            CloudLibraryMirror.Apply(item);
            return;
        }

        if (item.Collection != Libraries || !Guid.TryParse(item.Key, out var id))
        {
            return;
        }

        var local = AppStore.ClientUpdateDate(AppStore.LibraryTable, id);
        if (local is { } known && known >= item.UpdatedAt)
        {
            return;
        }

        try
        {
            if (item.IsDeleted || item.Data is null)
            {
                if (local is not null)
                {
                    LibraryService.ApplyRemoteDelete(id);
                }

                return;
            }

            var data = JsonSerializer.Deserialize<LibraryDto>(item.Data, Json) ?? throw new JsonException("empty");
            if (!Enum.IsDefined(data.Kind))
            {
                return; // a kind of a newer ThixBill: it stays in the cloud until this computer knows it
            }

            LibraryService.ApplyRemote(new Library
            {
                Id = id,
                Name = data.Name,
                Kind = data.Kind,
                FolderPath = data.FolderPath ?? "",
                ShareAddress = data.ShareAddress ?? "",
                UserName = data.UserName ?? "",
                ServerUrl = data.ServerUrl ?? "",
                AccountName = data.AccountName ?? "",
                CreateDate = data.CreateDate ?? item.UpdatedAt,
                UpdateDate = item.UpdatedAt,
            });
        }
        catch (Exception exception) when (exception is JsonException or FormatException or NotSupportedException)
        {
            Log.Warning($"Sync: item {item.Collection}/{item.Key} could not be read ({exception.GetType().Name})");
        }
    }

    private static string? LibraryData(Guid id)
    {
        var library = AppStore.FindLibrary(id, out var isDeleted);
        if (library is null || isDeleted)
        {
            return null;
        }

        // the folder of a cloud library is this computer's own choice: the others choose theirs
        var folder = library.Kind == LibraryKind.Cloud ? null : library.FolderPath;
        return JsonSerializer.Serialize(new LibraryDto(library.Name, library.Kind, folder, library.ShareAddress, library.UserName, library.ServerUrl,
            library.AccountName, library.CreateDate), Json);
    }

    private sealed record LibraryDto(string Name, LibraryKind Kind, string? FolderPath, string? ShareAddress, string? UserName, string? ServerUrl,
        string? AccountName, DateTimeOffset? CreateDate);
}
