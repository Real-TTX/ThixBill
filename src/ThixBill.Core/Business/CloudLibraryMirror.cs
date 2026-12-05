using System.Globalization;
using System.Security.Cryptography;
using MatCloud.Contract;
using ThixBill.Core.Files;
using ThixBill.Core.Infrastructure;
using ThixBill.Core.Models;

namespace ThixBill.Core.Business;

/// <summary>
/// The files of a cloud library (<see cref="LibraryKind.Cloud"/>) in the general sync of MatCloud: collection <c>files</c>, key <c>&lt;library id&gt;/&lt;path&gt;</c>,
/// data = the file in base64, ContentHash = its SHA-256. The folder on this computer is a full, human readable library – one works in it as in any folder
/// library (also offline); every round of the sync sends what changed in it and writes what came from the other devices. The last writer wins (by the time
/// of the file), like everywhere in MatCloud. A file larger than an item may be (about 1.4 MB) stays on this computer only and is named in the status.
/// What this computer knows it sent or took is kept in <c>mirror.json</c> beside the index, never in the library.
/// </summary>
public static class CloudLibraryMirror
{
    public const string FilesCollection = "files";

    /// <summary>The largest file that fits into one item (base64 of it within <see cref="SyncContract.MaxDataLength"/>).</summary>
    public const long MaxFileBytes = SyncContract.MaxDataLength / 4 * 3 - 1024;

    private static readonly Lock Gate = new();

    /// <summary>Files of cloud libraries that are too large for the cloud (path per library), for the status.</summary>
    public static IReadOnlyList<string> TooLarge { get; private set; } = [];

    /// <summary>Files came from the cloud into the open library (the index reads them).</summary>
    public static event EventHandler? FilesArrived;

    /// <summary>The changed files of every cloud library of this computer as items to push (at most <paramref name="limit"/>).</summary>
    internal static List<SyncItemDto> PendingItems(int limit)
    {
        var items = new List<SyncItemDto>();
        var tooLarge = new List<string>();
        // a folder without the manifest of its library (gone, emptied, a drive not there) sends nothing – above all no deletions
        foreach (var library in AppStore.LoadLibraries().Where(library => library.Kind == LibraryKind.Cloud && File.Exists(LibraryLayout.ManifestFile(library.FolderPath))))
        {
            var state = Load(library.Id);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in Files(library.FolderPath))
            {
                var path = LibraryLayout.ToLibrary(library.FolderPath, file.FullName);
                seen.Add(path);
                var stamp = Stamp(file);
                if (state.Files.TryGetValue(path, out var known) && known.Stamp == stamp && !known.IsDeleted)
                {
                    continue;
                }

                if (file.Length > MaxFileBytes)
                {
                    tooLarge.Add($"{library.Name}: {path}");
                    continue;
                }

                byte[] bytes;
                try
                {
                    bytes = File.ReadAllBytes(file.FullName);
                }
                catch (IOException)
                {
                    continue; // being written: next round
                }

                var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
                if (known is { IsDeleted: false } && known.Hash == hash)
                {
                    // only the time changed (a copy, a touch): nothing to send
                    Remember(library.Id, path, known with { Stamp = stamp });
                    continue;
                }

                items.Add(new SyncItemDto
                {
                    Collection = FilesCollection,
                    Key = KeyOf(library.Id, path),
                    Data = Convert.ToBase64String(bytes),
                    ContentHash = hash,
                    UpdatedAt = new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero),
                });
                if (items.Count >= limit)
                {
                    TooLarge = tooLarge;
                    return items;
                }
            }

            foreach (var (path, known) in state.Files.Where(pair => !pair.Value.IsDeleted && !seen.Contains(pair.Key)))
            {
                items.Add(new SyncItemDto { Collection = FilesCollection, Key = KeyOf(library.Id, path), UpdatedAt = AppClock.UtcNow, IsDeleted = true });
                if (items.Count >= limit)
                {
                    break;
                }
            }
        }

        TooLarge = tooLarge;
        return items;
    }

    /// <summary>The cloud took (or refused in favour of a newer) item: remember what it has now.</summary>
    internal static void Pushed(SyncItemDto item, SyncPushResult result)
    {
        if (!TryParseKey(item.Key, out var libraryId, out var path) || AppStore.FindLibrary(libraryId, out _) is not { Kind: LibraryKind.Cloud } library)
        {
            return;
        }

        if (!result.Applied && result.Current is { } newer)
        {
            Apply(newer);
            return;
        }

        var file = new FileInfo(LibraryLayout.ToLocal(library.FolderPath, path));
        Remember(libraryId, path, item.IsDeleted
            ? new MirrorFile("", "", true)
            : new MirrorFile(item.ContentHash ?? "", file.Exists ? Stamp(file) : "", false));
    }

    /// <summary>A file (or its deletion) from another device: written into the folder of the library on this computer, unless this computer has a newer one.</summary>
    internal static void Apply(SyncItemDto item)
    {
        if (!TryParseKey(item.Key, out var libraryId, out var path) || AppStore.FindLibrary(libraryId, out var deleted) is not { Kind: LibraryKind.Cloud } library || deleted)
        {
            return;
        }

        var local = new FileInfo(LibraryLayout.ToLocal(library.FolderPath, path));
        var state = Load(libraryId);
        state.Files.TryGetValue(path, out var known);
        var changedHere = local.Exists && (known is null || known.Stamp != Stamp(local));
        if (changedHere && local.LastWriteTimeUtc >= item.UpdatedAt.UtcDateTime)
        {
            return; // this computer's file is newer: it goes up with the next push
        }

        try
        {
            if (item.IsDeleted || item.Data is null)
            {
                if (local.Exists)
                {
                    local.Delete();
                }

                Remember(libraryId, path, new MirrorFile("", "", true));
            }
            else
            {
                var bytes = Convert.FromBase64String(item.Data);
                LibraryFiles.WriteBytes(local.FullName, bytes);
                File.SetLastWriteTimeUtc(local.FullName, item.UpdatedAt.UtcDateTime);
                local.Refresh();
                Remember(libraryId, path, new MirrorFile(item.ContentHash ?? Convert.ToHexStringLower(SHA256.HashData(bytes)), Stamp(local), false));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            Log.Warning($"Cloud library {libraryId}: {path} could not be written ({ex.Message})");
            return;
        }

        if (LibraryService.Current?.Id == libraryId)
        {
            FilesArrived?.Invoke(null, EventArgs.Empty);
        }
    }

    /// <summary>Forgets what this computer sent of a library (a new connection sends everything again).</summary>
    internal static void Forget(Guid libraryId)
    {
        lock (Gate)
        {
            var file = StateFile(libraryId);
            if (File.Exists(file))
            {
                File.Delete(file);
            }
        }
    }

    internal static string KeyOf(Guid libraryId, string path) => $"{libraryId:N}/{path}";

    internal static bool TryParseKey(string key, out Guid libraryId, out string path)
    {
        libraryId = Guid.Empty;
        path = "";
        var slash = key.IndexOf('/');
        if (slash < 0 || !Guid.TryParseExact(key[..slash], "N", out libraryId))
        {
            return false;
        }

        path = key[(slash + 1)..];

        // a path from the cloud never leaves the folder of its library
        return path.Length > 0 && !path.StartsWith('/') && !path.Contains('\\') && !path.Contains(':') && !path.Split('/').Any(part => part is "" or "." or "..");
    }

    /// <summary>Every file of a library folder that travels: the records, PDFs, receipts, the company, the logo, the manifest, journals and numbers – not the trash.</summary>
    private static IEnumerable<FileInfo> Files(string root)
    {
        var trash = LibraryLayout.TrashDirectory(root) + Path.DirectorySeparatorChar;
        IEnumerable<FileInfo> all;
        try
        {
            all = new DirectoryInfo(root).EnumerateFiles("*", SearchOption.AllDirectories).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (var file in all)
        {
            if (file.FullName.StartsWith(trash, StringComparison.OrdinalIgnoreCase) || file.Name.Contains(".tmp-", StringComparison.Ordinal)
                || file.Name is "desktop.ini" or "Thumbs.db" or ".DS_Store")
            {
                continue;
            }

            yield return file;
        }
    }

    private static string Stamp(FileInfo file) => $"{file.Length}:{file.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture)}";

    private static string StateFile(Guid libraryId) => Path.Combine(AppPaths.LibraryDirectory(libraryId), "mirror.json");

    private static MirrorState Load(Guid libraryId)
    {
        lock (Gate)
        {
            return LibraryFiles.ReadJson<MirrorState>(StateFile(libraryId)) ?? new MirrorState();
        }
    }

    private static void Remember(Guid libraryId, string path, MirrorFile file)
    {
        lock (Gate)
        {
            var state = LibraryFiles.ReadJson<MirrorState>(StateFile(libraryId)) ?? new MirrorState();
            state.Files[path] = file;
            LibraryFiles.WriteJson(StateFile(libraryId), state);
        }
    }

    private sealed record MirrorFile(string Hash, string Stamp, bool IsDeleted);

    private sealed record MirrorState
    {
        public Dictionary<string, MirrorFile> Files { get; init; } = new(StringComparer.Ordinal);
    }
}
