using System.Globalization;
using ThixBill.Core.Infrastructure;
using ThixBill.Core.Models;
using ThixBill.Core.Platform;
using ThixBill.Core.Sources;

namespace ThixBill.Core.Business;

/// <summary>What the open library is doing.</summary>
public enum LibraryState
{
    /// <summary>No library is open (none defined, or none chosen).</summary>
    None = 0,
    Opening = 1,
    Scanning = 2,
    Ready = 3,

    /// <summary>The place cannot be reached (NAS off, server away): the index still shows what it knew.</summary>
    Offline = 4,
}

public sealed record LibraryStatus(LibraryState State, string Message, WorkProgress? Progress = null);

/// <summary>What a person enters for a library (the page Bibliothek). A password or key of null keeps the one that is saved.</summary>
public sealed record LibraryInput
{
    public Guid? Id { get; init; }

    public string Name { get; init; } = "";

    public LibraryKind Kind { get; init; }

    public string FolderPath { get; init; } = "";

    public string ShareAddress { get; init; } = "";

    public string UserName { get; init; } = "";

    public string? Password { get; init; }

    public string ServerUrl { get; init; } = "";

    /// <summary>The key of this computer in MatBill (<c>mbk_…</c>): what the sign-in in the browser gave (<see cref="LibraryService.WaitForMatBillSignInAsync"/>).</summary>
    public string? ApiKey { get; init; }

    public string AccountName { get; init; } = "";
}

/// <summary>
/// The libraries of this computer and the one that is open. Opening a library connects to its place, brings the index up to date (scan) and then looks for
/// changes of other computers every few seconds (<see cref="AppSettings.WatchIntervalSeconds"/>), scans the whole library again every two minutes and makes
/// the invoices of due series. The definitions travel through the ThixCloud (without passwords and keys).
/// </summary>
public static class LibraryService
{
    private static readonly TimeSpan FullScanInterval = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan SeriesInterval = TimeSpan.FromMinutes(30);
    private static readonly Lock Gate = new();
    private static readonly SemaphoreSlim ScanGate = new(1, 1);
    private static LibrarySession? _session;
    private static LibraryStatus _status = new(LibraryState.None, "Keine Bibliothek geöffnet");

    /// <summary>Another library was opened or the open one was closed (any thread).</summary>
    public static event EventHandler? CurrentChanged;

    /// <summary>Records of the open library changed (a scan, another computer, a change here) (any thread).</summary>
    public static event EventHandler? Changed;

    /// <summary>The list of libraries changed (saved, deleted, from the cloud) (any thread).</summary>
    public static event EventHandler? ListChanged;

    public static event EventHandler<LibraryStatus>? StatusChanged;

    public static LibraryStatus Status => _status;

    public static Library? Current => _session?.Library;

    public static bool CanWrite => _session?.Source.CanWrite == true;

    /// <summary>The open library is a MatBill server (numbers, PDFs, series and company are MatBill's).</summary>
    public static bool IsServer => _session?.Source.IsServer == true;

    /// <summary>The folder of the open library on this computer (null for MatBill).</summary>
    public static string? CurrentRoot => _session?.Source.Root;

    /// <summary>Grows with every change of the open library's index.</summary>
    public static long Version => _session?.Index.Version ?? 0;

    public static IReadOnlyList<Library> List() => AppStore.LoadLibraries();

    public static Library? Find(Guid id) => AppStore.FindLibrary(id, out var isDeleted) is { } library && !isDeleted ? library : null;

    /// <summary>The libraries with what this computer knows of them (the number of records of the open one, the last scan).</summary>
    public static IReadOnlyList<LibrarySummary> Summaries()
    {
        var current = _session;
        return [.. List().Select(library =>
        {
            if (current?.Library.Id == library.Id)
            {
                var lastScan = DateTimeOffset.TryParse(current.Index.GetState("last-scan"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var when) ? when : (DateTimeOffset?)null;
                return new LibrarySummary(library, current.Index.All<BillDocument>().Count, lastScan, true);
            }

            return new LibrarySummary(library, -1, null, false);
        })];
    }

    /// <summary>The folder a new cloud library gets on this computer (Dokumente/ThixBill/&lt;name&gt;).</summary>
    public static string DefaultCloudFolder(string name) => Path.Combine(
        AppPaths.HasOverride ? Path.Combine(AppPaths.DataDirectory, "Bibliotheken") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ThixBill"),
        Files.LibraryLayout.SafeName(name.Trim().Length == 0 ? "Bibliothek" : name.Trim(), Guid.Empty));

    // ---- Create, change, delete ------------------------------------------------------------------------------------

    public static Library Save(LibraryInput input)
    {
        AccessPolicy.EnsureConfigurationEditable();
        AccessPolicy.EnsureLibraryKindAllowed(input.Kind);
        var existing = input.Id is { } id ? Find(id) ?? throw new BusinessException("Diese Bibliothek gibt es nicht mehr.") : null;
        var name = input.Name.Trim();
        if (name.Length == 0)
        {
            throw new BusinessException("Gib der Bibliothek einen Namen.", nameof(LibraryInput.Name));
        }

        if (name.Length > 80)
        {
            throw new BusinessException("Der Name ist zu lang (höchstens 80 Zeichen).", nameof(LibraryInput.Name));
        }

        if (List().Any(library => library.Id != existing?.Id && library.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)))
        {
            throw new BusinessException($"Eine Bibliothek „{name}“ gibt es schon.", nameof(LibraryInput.Name));
        }

        if (!Enum.IsDefined(input.Kind))
        {
            throw new BusinessException("Diese Art von Bibliothek gibt es nicht.", nameof(LibraryInput.Kind));
        }

        if (existing is not null && existing.Kind != input.Kind)
        {
            throw new BusinessException("Die Art einer Bibliothek lässt sich nicht ändern. Lege eine neue an.", nameof(LibraryInput.Kind));
        }

        var folder = input.FolderPath.Trim();
        var share = input.ShareAddress.Trim();
        var server = input.ServerUrl.Trim().TrimEnd('/');
        string? secret = null;
        switch (input.Kind)
        {
            case LibraryKind.Folder:
                if (!Path.IsPathFullyQualified(folder))
                {
                    throw new BusinessException("Wähle einen Ordner (ein vollständiger Pfad, z. B. D:\\Büro oder \\\\nas\\buero).", nameof(LibraryInput.FolderPath));
                }

                if (!Directory.Exists(folder))
                {
                    throw new BusinessException($"Den Ordner „{folder}“ gibt es nicht oder er ist nicht erreichbar.", nameof(LibraryInput.FolderPath));
                }

                break;
            case LibraryKind.Cloud:
                AccessPolicy.EnsureCloudAllowed();
                if (!CloudSyncService.IsConnected)
                {
                    throw new BusinessException("Verbinde ThixBill zuerst mit der ThixCloud (Einstellungen › ThixCloud).", nameof(LibraryInput.Kind));
                }

                folder = folder.Length == 0 ? existing?.FolderPath ?? DefaultCloudFolder(name) : folder;
                if (existing is not null && !string.Equals(Path.GetFullPath(folder), Path.GetFullPath(existing.FolderPath), StringComparison.OrdinalIgnoreCase))
                {
                    // the cloud knows which files this computer sent from that folder: another folder would look like everything deleted
                    throw new BusinessException("Der Ordner einer Cloud-Bibliothek lässt sich nicht ändern. Entferne die Bibliothek auf diesem Computer und lege sie mit dem neuen Ordner wieder an.", nameof(LibraryInput.FolderPath));
                }
                if (!Path.IsPathFullyQualified(folder))
                {
                    throw new BusinessException("Wähle einen Ordner auf diesem Computer für die Kopie der Bibliothek.", nameof(LibraryInput.FolderPath));
                }

                break;
            case LibraryKind.NetworkShare:
                if (NetworkShares.Parse(share) is null)
                {
                    throw new BusinessException("Gib die Freigabe als \\\\server\\freigabe\\ordner oder smb://server/freigabe/ordner an.", nameof(LibraryInput.ShareAddress));
                }

                secret = input.Password;
                break;
            case LibraryKind.MatBill:
                if (!Uri.TryCreate(server, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                {
                    throw new BusinessException("Gib die Adresse von MatBill an (https://…).", nameof(LibraryInput.ServerUrl));
                }

                if (existing is null && string.IsNullOrWhiteSpace(input.ApiKey))
                {
                    throw new BusinessException(SignInFirst, nameof(LibraryInput.ApiKey));
                }

                if (input.ApiKey is { Length: > 0 } key && !key.Trim().StartsWith("mbk_", StringComparison.Ordinal))
                {
                    throw new BusinessException("Ein Schlüssel von MatBill beginnt mit „mbk_“.", nameof(LibraryInput.ApiKey));
                }

                secret = input.ApiKey?.Trim();
                break;
        }

        var now = AppClock.Now;
        var library = new Library
        {
            Id = existing?.Id ?? Guid.NewGuid(),
            Name = name,
            Kind = input.Kind,
            FolderPath = input.Kind is LibraryKind.Folder or LibraryKind.Cloud ? folder : "",
            ShareAddress = input.Kind == LibraryKind.NetworkShare ? share : "",
            UserName = input.Kind == LibraryKind.NetworkShare ? input.UserName.Trim() : "",
            ServerUrl = input.Kind == LibraryKind.MatBill ? server : "",
            AccountName = input.Kind == LibraryKind.MatBill ? input.AccountName.Trim() : "",
            HasSecret = secret is not null ? secret.Length > 0 : existing?.HasSecret ?? false,
            CreateDate = existing?.CreateDate ?? now,
            UpdateDate = now,
        };

        var protectedSecret = secret is null ? null : secret.Length == 0 ? "" : TokenStore.Save(SecretAccount(library.Id), secret);
        AppStore.SaveLibrary(library, protectedSecret);
        ListChanged?.Invoke(null, EventArgs.Empty);
        CloudSyncService.Kick();
        return library;
    }

    /// <summary>Removes a library from this computer and the cloud. The documents and everything in the library's folder stay where they are.</summary>
    public static void Delete(Guid id)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var library = Find(id) ?? throw new BusinessException("Diese Bibliothek gibt es nicht mehr.");
        if (_session?.Library.Id == id)
        {
            Close();
        }

        TokenStore.Delete(SecretAccount(id));
        AppStore.DeleteLibrary(id, AppClock.Now, keepTombstone: CloudSyncService.IsConnected);
        ForgetIndex(id);
        if (SettingsService.Get().CurrentLibraryId == library.Id)
        {
            SettingsService.Remember(settings => settings with { CurrentLibraryId = null });
        }

        ListChanged?.Invoke(null, EventArgs.Empty);
        CloudSyncService.Kick();
    }

    // ---- MatBill ---------------------------------------------------------------------------------------------------

    private const string SignInFirst = "Melde diesen Computer bei MatBill an: „Im Browser anmelden“.";

    /// <summary>
    /// Starts the sign-in of this computer in MatBill: MatBill answers a code; the person opens <see cref="MatBillDeviceStart.VerificationUrl"/> in the browser
    /// (signed in to MatBill as an administrator) and allows this computer. No key is copied by hand.
    /// </summary>
    public static async Task<MatBillDeviceStart> StartMatBillSignInAsync(string serverUrl, CancellationToken cancellationToken = default)
    {
        var url = CheckMatBillUrl(serverUrl);
        using var client = MatBillClient.Create(url, null);
        try
        {
            return await client.StartDeviceSignInAsync(AppInfo.MachineName, cancellationToken);
        }
        catch (StorageException ex)
        {
            throw new BusinessException(ex.Message, nameof(LibraryInput.ServerUrl));
        }
    }

    /// <summary>Waits until the person allowed this computer in the browser (or it expired, or they said no) and returns its key.</summary>
    public static async Task<MatBillDeviceToken> WaitForMatBillSignInAsync(string serverUrl, MatBillDeviceStart start, CancellationToken cancellationToken = default)
    {
        using var client = MatBillClient.Create(CheckMatBillUrl(serverUrl), null);
        var until = DateTime.UtcNow.AddSeconds(Math.Max(30, start.ExpiresIn));
        while (DateTime.UtcNow < until)
        {
            await Task.Delay(SignInPollInterval ?? TimeSpan.FromSeconds(Math.Clamp(start.Interval, 1, 10)), cancellationToken);
            try
            {
                if (await client.PollDeviceSignInAsync(start.DeviceCode, cancellationToken) is { } token)
                {
                    return token;
                }
            }
            catch (StorageException ex) when (ex.Kind == StorageErrorKind.Unreachable)
            {
                // a short break of the network: ask again
            }
            catch (StorageException ex)
            {
                throw new BusinessException(ex.Message, nameof(LibraryInput.ApiKey));
            }
        }

        throw new BusinessException("Die Anmeldung ist abgelaufen. Bitte noch einmal.", nameof(LibraryInput.ApiKey));
    }

    /// <summary>Tests ask without the pause of MatBill's interval.</summary>
    internal static TimeSpan? SignInPollInterval { get; set; }

    /// <summary>Asks a MatBill server with a key whether it can be a library (its app API answers and the key may use it).</summary>
    public static async Task<MatBillInfo> CheckMatBillAsync(string serverUrl, string apiKey, CancellationToken cancellationToken = default)
    {
        var url = CheckMatBillUrl(serverUrl);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new BusinessException(SignInFirst, nameof(LibraryInput.ApiKey));
        }

        using var client = MatBillClient.Create(url, apiKey.Trim());
        try
        {
            return await client.InfoAsync(cancellationToken);
        }
        catch (StorageException ex)
        {
            throw new BusinessException(ex.Message, ex.Kind == StorageErrorKind.Unreachable ? nameof(LibraryInput.ServerUrl) : nameof(LibraryInput.ApiKey));
        }
    }

    /// <summary>
    /// MatBill's web UI of a MatBill library (its dashboard at the server address, e.g. <c>https://bill.example.com/</c>); null for the other kinds.
    /// A single item opens with <see cref="WebUrlOf(Library, IBillRecord)"/>.
    /// </summary>
    public static string? WebUrl(Library library) => library.Kind == LibraryKind.MatBill ? WebUrl(library.ServerUrl) : null;

    /// <summary>The page of an item of the open library in MatBill's web UI (<see cref="WebUrlOf(Library, IBillRecord)"/>); null without an open MatBill library.</summary>
    public static string? WebUrlOf(IBillRecord record) => Current is { } library ? WebUrlOf(library, record) : null;

    /// <summary>
    /// The page of an item in MatBill's web UI: <c>&lt;server&gt;/Open/&lt;kind&gt;/&lt;id&gt;</c> (MatBill redirects to the item's edit page after its
    /// sign-in; docs/MATBILL-API.md). Null for a library that is no MatBill library and for an item MatBill does not know yet (never saved: revision 0) –
    /// the id of an item of a MatBill library is MatBill's <c>AppId</c>.
    /// </summary>
    public static string? WebUrlOf(Library library, IBillRecord record)
        => WebUrl(library) is { } server && record.Id != Guid.Empty && record.Revision > 0 ? WebUrlOf(server, MatBillKindOf(record), record.Id) : null;

    /// <summary><c>&lt;server&gt;/Open/&lt;kind&gt;/&lt;appId&gt;</c> at MatBill's web UI <paramref name="server"/> (as <see cref="WebUrl(Library)"/> gives it, ending in a slash).</summary>
    public static string WebUrlOf(string server, string kind, Guid appId) => $"{server.TrimEnd('/')}/Open/{kind}/{appId:D}";

    /// <summary>The kind of <c>/Open/{kind}/{appId}</c> in MatBill: a cancellation is a MatBill invoice, a quote a MatBill quote.</summary>
    public static string MatBillKindOf(IBillRecord record) => record switch
    {
        BillDocument { Type: DocumentType.Quote } => "quote",
        BillDocument => "invoice",
        Customer => "customer",
        Product => "product",
        Expense => "expense",
        RecurringInvoice => "recurring",
        _ => throw new ArgumentOutOfRangeException(nameof(record), record.GetType().Name, "MatBill has no page for this kind of record."),
    };

    /// <summary>MatBill's web UI at an address as typed (the form before saving); null while it is no http(s) address.</summary>
    public static string? WebUrl(string serverUrl)
    {
        var url = serverUrl.Trim().TrimEnd('/');
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is ("http" or "https") && uri.Host.Length > 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0
            ? url + "/"
            : null;
    }

    private static string CheckMatBillUrl(string serverUrl)
    {
        AccessPolicy.EnsureLibraryKindAllowed(LibraryKind.MatBill);
        var url = serverUrl.Trim().TrimEnd('/');
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            throw new BusinessException("Gib die Adresse von MatBill an (https://…).", nameof(LibraryInput.ServerUrl));
        }

        return url;
    }

    // ---- Open, scan, watch -----------------------------------------------------------------------------------------

    /// <summary>
    /// Opens a library (null: the one of last time, else the first) and starts the scan and the watching in the background. False when there is no library;
    /// a place that cannot be reached leaves the library open with what its index knows (<see cref="LibraryState.Offline"/>).
    /// </summary>
    public static async Task<bool> OpenAsync(Guid? id = null, CancellationToken cancellationToken = default)
    {
        var libraries = List();
        var wanted = id ?? SettingsService.Get().CurrentLibraryId;
        var library = libraries.FirstOrDefault(item => item.Id == wanted) ?? libraries.FirstOrDefault();
        if (library is null)
        {
            Close();
            return false;
        }

        AccessPolicy.EnsureLibraryKindAllowed(library.Kind);
        if (_session?.Library.Id == library.Id && _session.Library == library)
        {
            return true;
        }

        Close();
        var source = CreateSource(library);
        var session = new LibrarySession(library, source);
        lock (Gate)
        {
            _session = session;
        }

        SettingsService.Remember(settings => settings with { CurrentLibraryId = library.Id });
        SetStatus(new LibraryStatus(LibraryState.Opening, $"„{library.Name}“ wird geöffnet …"));
        CurrentChanged?.Invoke(null, EventArgs.Empty);

        try
        {
            await source.OpenAsync(cancellationToken);
            SetStatus(new LibraryStatus(LibraryState.Ready, Ready(session)));
        }
        catch (StorageException ex)
        {
            SetStatus(new LibraryStatus(LibraryState.Offline, ex.Message));
        }

        Changed?.Invoke(null, EventArgs.Empty);
        if (WatchesInBackground)
        {
            _ = Task.Run(() => WatchAsync(session), CancellationToken.None);
        }
        return true;
    }

    /// <summary>Closes the open library (the index stays for the next time).</summary>
    public static void Close()
    {
        LibrarySession? session;
        lock (Gate)
        {
            session = _session;
            _session = null;
        }

        if (session is null)
        {
            return;
        }

        session.Index.Save();
        session.Dispose();
        SetStatus(new LibraryStatus(LibraryState.None, "Keine Bibliothek geöffnet"));
        CurrentChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Checks the whole library now (new, changed and removed files); a scan that runs already is waited for first.</summary>
    public static async Task<ScanResult> ScanAsync(CancellationToken cancellationToken = default)
    {
        var session = RequireSession();
        await ScanGate.WaitAsync(cancellationToken);
        try
        {
            if (!ReferenceEquals(_session, session))
            {
                return ScanResult.None; // another library was opened meanwhile
            }

            if (_status.State == LibraryState.Offline)
            {
                await session.Source.OpenAsync(cancellationToken);
            }

            var progress = new Progress<WorkProgress>(step => SetStatus(new LibraryStatus(LibraryState.Scanning,
                step.Total > 0 ? $"{Format.Count(step.Done)} von {Format.Count(step.Total)} Dateien gelesen" : "Bibliothek wird geprüft …", step)));
            if (session.Index.Count == 0)
            {
                SetStatus(new LibraryStatus(LibraryState.Scanning, "Bibliothek wird gelesen …"));
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, session.Stopping);
            var result = await session.Source.ScanAsync(session.Index, progress, linked.Token);
            if (ReferenceEquals(_session, session))
            {
                SetStatus(new LibraryStatus(LibraryState.Ready, Ready(session)));
                if (result.HasChanges)
                {
                    Changed?.Invoke(null, EventArgs.Empty);
                }
            }

            return result;
        }
        catch (StorageException ex)
        {
            SetStatus(new LibraryStatus(LibraryState.Offline, ex.Message));
            throw new BusinessException(ex.Message);
        }
        catch (OperationCanceledException) when (session.Stopping.IsCancellationRequested)
        {
            return ScanResult.None;
        }
        finally
        {
            ScanGate.Release();
        }
    }

    /// <summary>Looks for changes of other computers now (the watch loop does it every few seconds); true when something changed.</summary>
    public static async Task<bool> PollAsync(CancellationToken cancellationToken = default)
    {
        var session = RequireSession();
        if (!await session.Source.PollAsync(session.Index, cancellationToken))
        {
            return false;
        }

        RaiseChanged();
        return true;
    }

    /// <summary>The loop of an open library: the first scan, then the journals of other computers, a full scan now and then, the due series.</summary>
    private static async Task WatchAsync(LibrarySession session)
    {
        var lastFullScan = DateTimeOffset.MinValue;
        var lastSeries = DateTimeOffset.MinValue;
        try
        {
            await TryScanAsync();
            lastFullScan = AppClock.UtcNow;
            while (!session.Stopping.IsCancellationRequested)
            {
                if (RunsSeriesInBackground && AppClock.UtcNow - lastSeries > SeriesInterval && _status.State == LibraryState.Ready && ReferenceEquals(_session, session))
                {
                    lastSeries = AppClock.UtcNow;
                    var run = await RecurringService.RunDueAsync(session.Stopping);
                    if (run.Created > 0 || run.Problems.Count > 0)
                    {
                        SeriesRan?.Invoke(null, run);
                    }
                }

                await Task.Delay(TimeSpan.FromSeconds(Math.Max(3, SettingsService.Get().WatchIntervalSeconds)), session.Stopping);
                if (AppClock.UtcNow - lastFullScan > FullScanInterval || _status.State == LibraryState.Offline)
                {
                    await TryScanAsync();
                    lastFullScan = AppClock.UtcNow;
                    continue;
                }

                try
                {
                    if (await session.Source.PollAsync(session.Index, session.Stopping))
                    {
                        RaiseChanged();
                    }
                }
                catch (StorageException ex)
                {
                    SetStatus(new LibraryStatus(LibraryState.Offline, ex.Message));
                }
                catch (IOException ex)
                {
                    Log.Warning($"Watching {session.Library.Id}: {ex.Message}");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // closed
        }
        catch (ObjectDisposedException)
        {
            // closed while it looked
        }

        async Task TryScanAsync()
        {
            try
            {
                if (ReferenceEquals(_session, session))
                {
                    await ScanAsync(session.Stopping);
                }
            }
            catch (BusinessException)
            {
                // offline: the status says it
            }
        }
    }

    /// <summary>The watch loop makes the invoices of due series (the tests run them themselves, at a moment they choose).</summary>
    internal static bool RunsSeriesInBackground { get; set; } = true;

    /// <summary>
    /// An open library is watched (first scan, journals of other computers, full scans). The core tests scan themselves: a first scan of the loop that
    /// starts late on a slow machine would otherwise take the files a test is about to scan for.
    /// </summary>
    internal static bool WatchesInBackground { get; set; } = true;

    /// <summary>Series made invoices or failed while the library was watched (the tray tells it).</summary>
    public static event EventHandler<RecurringRunResult>? SeriesRan;

    // ---- For the other services and the cloud ----------------------------------------------------------------------

    internal static LibrarySession RequireSession() => _session ?? throw new BusinessException("Es ist keine Bibliothek geöffnet.");

    internal static LibrarySession? Session => _session;

    /// <summary>Tells the views that records changed (after a change of this computer).</summary>
    internal static void RaiseChanged()
    {
        RefreshReady();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>The count in the status of a ready library follows what the library holds now.</summary>
    private static void RefreshReady()
    {
        if (_session is { } session && _status.State == LibraryState.Ready && Ready(session) is var text && text != _status.Message)
        {
            SetStatus(new LibraryStatus(LibraryState.Ready, text));
        }
    }

    /// <summary>A library from the cloud (newer than the one here): saved without touching the secret of this computer.</summary>
    internal static void ApplyRemote(Library library)
    {
        var existing = AppStore.FindLibrary(library.Id, out _);

        // a cloud library keeps the folder this computer chose for its copy
        var local = library.Kind == LibraryKind.Cloud
            ? library with { FolderPath = existing?.FolderPath is { Length: > 0 } mine ? mine : DefaultCloudFolder(library.Name) }
            : library;
        AppStore.SaveLibrary(local with { HasSecret = existing?.HasSecret ?? false }, null, SyncState.Synced);
        ListChanged?.Invoke(null, EventArgs.Empty);
        if (_session?.Library.Id == library.Id)
        {
            _ = OpenAsync(library.Id);
        }
    }

    internal static void ApplyRemoteDelete(Guid id)
    {
        if (_session?.Library.Id == id)
        {
            Close();
        }

        TokenStore.Delete(SecretAccount(id));
        AppStore.DeleteLibrary(id, AppClock.Now, keepTombstone: false);
        ForgetIndex(id);
        ListChanged?.Invoke(null, EventArgs.Empty);
    }

    private static IBillSource CreateSource(Library library)
    {
        var secret = library.HasSecret ? TokenStore.Read(SecretAccount(library.Id), AppStore.ReadProtectedSecret(library.Id)) : null;
        return library.Kind == LibraryKind.MatBill
            ? new MatBillSource(library, secret)
            : new FolderSource(library, SettingsService.DeviceId(), AppInfo.MachineName, secret);
    }

    private static string Ready(LibrarySession session)
    {
        var count = session.Index.All<BillDocument>().Count;
        return count == 1 ? "1 Dokument" : $"{Format.Count(count)} Dokumente";
    }

    private static void ForgetIndex(Guid id)
    {
        try
        {
            var directory = AppPaths.LibraryDirectory(id);
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Index of {id} could not be removed: {ex.Message}");
        }
    }

    private static string SecretAccount(Guid id) => $"library:{id:N}";

    private static void SetStatus(LibraryStatus status)
    {
        _status = status;
        StatusChanged?.Invoke(null, status);
    }
}
