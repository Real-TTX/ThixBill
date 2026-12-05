namespace ThixBill.Core.Models;

/// <summary>Where the documents of a library live.</summary>
public enum LibraryKind
{
    /// <summary>A folder of this computer, an external drive or a share the system has mounted already (<c>\\nas\buero</c>, <c>/Volumes/Buero</c>).</summary>
    Folder = 0,

    /// <summary>A share of a NAS over SMB with its own sign-in: ThixBill connects it itself (Windows: a network connection, macOS: a mount).</summary>
    NetworkShare = 1,

    /// <summary>A MatBill server: the documents stay there, ThixBill reads and changes them through MatBill's API for apps (docs/MATBILL-API.md).</summary>
    MatBill = 2,

    /// <summary>
    /// A folder on this computer that the ThixCloud keeps the same on every device of the account: one works locally (also offline), every file goes to the
    /// cloud and comes down on the other devices.
    /// </summary>
    Cloud = 3,
}

/// <summary>
/// A library: the place where the invoices, quotes, expenses, customers and products of a company live as human readable files
/// (<c>Rechnungen/2026/RE-2026-0001 Beispiel GmbH.json</c> + <c>.pdf</c>) with the library's own data in <c>.thixbill/</c> beside them (docs/FORMAT.md).
/// Every computer that opens the same place sees the same library; the definition travels through the ThixCloud (without the password, which stays
/// protected on each computer).
/// </summary>
public sealed record Library
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public string Name { get; init; } = "";

    public LibraryKind Kind { get; init; }

    /// <summary><see cref="LibraryKind.Folder"/> and <see cref="LibraryKind.Cloud"/>: the folder (absolute path or UNC path).</summary>
    public string FolderPath { get; init; } = "";

    /// <summary><see cref="LibraryKind.NetworkShare"/>: the share as <c>\\server\share\path</c> or <c>smb://server/share/path</c>.</summary>
    public string ShareAddress { get; init; } = "";

    /// <summary><see cref="LibraryKind.NetworkShare"/>: the user name of the share (empty: as guest or with the sign-in of the system).</summary>
    public string UserName { get; init; } = "";

    /// <summary><see cref="LibraryKind.MatBill"/>: the address of the MatBill server.</summary>
    public string ServerUrl { get; init; } = "";

    /// <summary><see cref="LibraryKind.MatBill"/>: the name of the API client of the key (shown, not secret).</summary>
    public string AccountName { get; init; } = "";

    /// <summary>A password or an API key is kept for it on this computer (never in the cloud).</summary>
    public bool HasSecret { get; init; }

    public DateTimeOffset CreateDate { get; init; }

    public DateTimeOffset UpdateDate { get; init; }

    /// <summary>The place in words (the folder, the share, the server).</summary>
    public string Address => Kind switch
    {
        LibraryKind.Folder or LibraryKind.Cloud => FolderPath,
        LibraryKind.NetworkShare => ShareAddress,
        _ => ServerUrl,
    };
}

/// <summary>A library as the list of libraries shows it: the definition and what this computer knows about it now.</summary>
public sealed record LibrarySummary(Library Library, int DocumentCount, DateTimeOffset? LastScan, bool IsCurrent);
