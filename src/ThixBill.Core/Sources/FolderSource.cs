using System.Globalization;
using System.Text.Json;
using ThixBill.Core.Files;
using ThixBill.Core.Infrastructure;
using ThixBill.Core.Models;
using ThixBill.Core.Platform;

namespace ThixBill.Core.Sources;

/// <summary>
/// A library in a folder: of this computer, of a drive, of a NAS share (connected by ThixBill with its own sign-in), or the local copy of a cloud library.
/// Every record is a JSON file named after what it is (<see cref="LibraryLayout"/>), written atomically; every change goes into the journal of THIS computer;
/// numbers are taken exclusively (<see cref="NumberClaims"/>). Several computers open the same share at once – nobody locks anything, a save that started
/// from an older revision of the file is refused.
/// </summary>
internal sealed class FolderSource(Library library, Guid deviceId, string deviceName, string? password) : IBillSource
{
    private const string JournalOffsetsKey = "journal-offsets";
    private const string TrashStampFormat = "yyyy-MM-dd HHmmss";
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private string? _root;

    public Library Library { get; } = library;

    public string? Root => _root;

    public bool CanWrite { get; private set; }

    public bool IsServer => false;

    private string RootOrThrow => _root ?? throw new InvalidOperationException("the library is not open");

    public async Task OpenAsync(CancellationToken cancellationToken)
    {
        if (Library.Kind == LibraryKind.NetworkShare)
        {
            var address = NetworkShares.Parse(Library.ShareAddress)
                ?? throw new StorageException(StorageErrorKind.Unreachable, $"„{Library.ShareAddress}“ ist keine Adresse einer Freigabe.");
            _root = await NetworkShares.ConnectAsync(address, Library.UserName, password, Library.Id, cancellationToken);
        }
        else
        {
            _root = Library.FolderPath;
            if (Library.Kind == LibraryKind.Cloud)
            {
                // the local copy of a cloud library is made when it is not there yet (a new device of the account)
                Directory.CreateDirectory(_root);
            }
        }

        if (!Directory.Exists(_root))
        {
            throw new StorageException(StorageErrorKind.Unreachable, $"Der Ordner „{_root}“ ist nicht erreichbar.");
        }

        // a library of a newer ThixBill (a newer format) is only read: this one does not know what the newer one writes
        if (LibraryFiles.ReadManifest(_root) is { FormatVersion: > LibraryLayout.FormatVersion } newer)
        {
            CanWrite = false;
            Log.Warning($"Library {Library.Id}: format {newer.FormatVersion} of a newer ThixBill, read only");
            return;
        }

        try
        {
            if (LibraryFiles.ReadManifest(_root) is null)
            {
                LibraryFiles.WriteManifest(_root, new LibraryManifest
                {
                    Id = Library.Id,
                    Name = Library.Name,
                    CreateDate = AppClock.Now,
                    CreatedBy = $"{AppInfo.ProductName} {AppInfo.Version}",
                });
            }

            Directory.CreateDirectory(LibraryLayout.JournalDirectory(_root));
            CanWrite = true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            CanWrite = false;
            Log.Warning($"Library {Library.Id}: read only ({ex.GetType().Name})");
        }
    }

    // ---- Read ------------------------------------------------------------------------------------------------------

    public Task<ScanResult> ScanAsync(LibraryIndex index, IProgress<WorkProgress>? progress, CancellationToken cancellationToken) =>
        Task.Run(() => Scan(index, progress, cancellationToken), cancellationToken);

    private ScanResult Scan(LibraryIndex index, IProgress<WorkProgress>? progress, CancellationToken cancellationToken)
    {
        var root = RootOrThrow;
        if (!Directory.Exists(root))
        {
            throw new StorageException(StorageErrorKind.Unreachable, $"Der Ordner „{root}“ ist nicht erreichbar.");
        }

        var known = index.Stamps();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new List<(string Path, RecordKind Kind, FileInfo File)>();
        foreach (var (folder, kind) in LibraryLayout.RecordFolders)
        {
            var directory = new DirectoryInfo(LibraryLayout.ToLocal(root, folder));
            if (!directory.Exists)
            {
                continue;
            }

            foreach (var file in directory.EnumerateFiles("*" + LibraryLayout.RecordExtension, SearchOption.AllDirectories))
            {
                if (file.Name.StartsWith('.') || file.Name.Contains(".tmp-", StringComparison.Ordinal))
                {
                    continue;
                }

                files.Add((LibraryLayout.ToLibrary(root, file.FullName), kind, file));
            }
        }

        int added = 0, changed = 0, removed = 0, failed = 0, done = 0;
        foreach (var (path, kind, file) in files.OrderBy(file => file.Path, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            seen.Add(path);
            var stamp = StampOf(file);
            if (known.TryGetValue(path, out var knownStamp) && knownStamp == stamp)
            {
                continue;
            }

            if (ReadRecord(file.FullName, kind) is not { } record)
            {
                failed++;
                continue;
            }

            // a copy of a file under another name (the id twice): the first path keeps it
            if (index.Entry(record.Id) is { } other && !other.Path.Equals(path, StringComparison.OrdinalIgnoreCase) && seen.Contains(other.Path))
            {
                Log.Warning($"Library {Library.Id}: {path} has the id of {other.Path}, left out");
                failed++;
                continue;
            }

            if (known.ContainsKey(path))
            {
                changed++;
            }
            else
            {
                added++;
            }

            index.Put(record, path, stamp);
            if (++done % 50 == 0)
            {
                progress?.Report(new WorkProgress(done, files.Count, path));
            }
        }

        foreach (var path in known.Keys.Where(path => !seen.Contains(path)).ToList())
        {
            index.RemovePath(path);
            removed++;
        }

        var companyFile = new FileInfo(LibraryLayout.CompanyFile(root));
        var companyStamp = companyFile.Exists ? StampOf(companyFile) : "";
        if (companyStamp != index.CompanyStamp)
        {
            index.PutCompany(companyFile.Exists ? LibraryFiles.ReadJson<Company>(companyFile.FullName) ?? index.Company : new Company(), companyStamp);
            changed++;
        }

        // what the journals say until now is read with this scan
        var (_, offsets) = LibraryJournal.ReadNew(root, deviceId, ReadOffsets(index));
        index.SetState(JournalOffsetsKey, JsonSerializer.Serialize(offsets));
        index.SetState("last-scan", AppClock.Now.ToString("O", CultureInfo.InvariantCulture));
        index.Save();
        return new ScanResult(added, changed, removed, failed, index.Count);
    }

    public async Task<bool> PollAsync(LibraryIndex index, CancellationToken cancellationToken)
    {
        var root = RootOrThrow;
        var (entries, _) = await Task.Run(() => LibraryJournal.ReadNew(root, deviceId, ReadOffsets(index)), cancellationToken);
        if (entries.Count == 0)
        {
            return false;
        }

        var result = await ScanAsync(index, null, cancellationToken);
        return result.HasChanges;
    }

    private static IReadOnlyDictionary<string, long> ReadOffsets(LibraryIndex index)
    {
        try
        {
            return index.GetState(JournalOffsetsKey) is { } json ? JsonSerializer.Deserialize<Dictionary<string, long>>(json) ?? [] : [];
        }
        catch (JsonException)
        {
            return new Dictionary<string, long>();
        }
    }

    // ---- Write -----------------------------------------------------------------------------------------------------

    public async Task<T> SaveAsync<T>(LibraryIndex index, T record, long expectedRevision, string summary, CancellationToken cancellationToken)
        where T : class, IBillRecord
    {
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(() => Save(index, record, expectedRevision, summary, JournalChange.Saved), cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>Writes a record over the revision it started from; moves it (with its PDF and receipts) when its name changed. The caller holds the gate.</summary>
    private T Save<T>(LibraryIndex index, T record, long expectedRevision, string summary, JournalChange change)
        where T : class, IBillRecord
    {
        var root = RootOrThrow;
        var existing = index.Entry(record.Id);
        if (existing is not null)
        {
            // the file as it is now, not as the index read it: another computer may have changed it a moment ago
            var current = ReadRecord(LibraryLayout.ToLocal(root, existing.Path), IndexKindOf(record)) ?? existing.Record;
            if (current.Revision != expectedRevision)
            {
                throw new BusinessException($"Das wurde inzwischen auf {Who(current)} geändert ({current.UpdatedAt.ToLocalTime():dd.MM.yyyy HH:mm}). Lade es neu und ändere es dann.");
            }
        }
        else if (expectedRevision != 0)
        {
            throw new BusinessException("Das gibt es in der Bibliothek nicht mehr – ein anderer Computer hat es gelöscht.");
        }

        var saved = Stamped(record, expectedRevision + 1);
        var path = FreePath(index, saved);
        if (existing is not null && !existing.Path.Equals(path, StringComparison.Ordinal))
        {
            saved = MoveCompanions(root, saved, existing.Path, path);
        }

        var local = LibraryLayout.ToLocal(root, path);
        LibraryFiles.WriteJson(local, (object)saved);
        if (existing is not null && !existing.Path.Equals(path, StringComparison.Ordinal))
        {
            DeleteFile(LibraryLayout.ToLocal(root, existing.Path));
            Journal(new JournalEntry { Change = JournalChange.Moved, Path = path, From = existing.Path, Id = saved.Id });
        }

        Journal(new JournalEntry { Change = change, Path = path, Id = saved.Id, Summary = summary });
        index.Put(saved, path, StampOf(new FileInfo(local)));
        index.Save();
        return saved;
    }

    public async Task DeleteAsync(LibraryIndex index, IBillRecord record, CancellationToken cancellationToken)
    {
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await Task.Run(() =>
            {
                var root = RootOrThrow;
                var entry = index.Entry(record.Id) ?? throw new BusinessException("Das gibt es in der Bibliothek nicht mehr.");
                var batch = Path.Combine(LibraryLayout.TrashDirectory(root), AppClock.Now.ToString(TrashStampFormat, CultureInfo.InvariantCulture));
                foreach (var path in CompanionsOf(root, entry.Record, entry.Path).Prepend(entry.Path))
                {
                    var source = LibraryLayout.ToLocal(root, path);
                    if (!File.Exists(source))
                    {
                        continue;
                    }

                    var target = LibraryLayout.ToLocal(batch, path);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Move(source, target, overwrite: true);
                }

                Journal(new JournalEntry { Change = JournalChange.Deleted, Path = entry.Path, Id = record.Id, Summary = "In den Papierkorb gelegt" });
                index.Remove(record.Id);
                index.Save();
            }, cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<BillDocument> IssueAsync(LibraryIndex index, BillDocument draft, string numberPattern, Func<BillDocument, byte[]> renderPdf, CancellationToken cancellationToken)
    {
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(() =>
            {
                var root = RootOrThrow;
                var range = draft.IsQuote ? NumberClaims.QuoteRange : NumberClaims.InvoiceRange;
                var number = TakeNumber(index, range, numberPattern, draft.Date, draft.Id, draft.IsQuote);
                try
                {
                    var issued = draft with { Number = number };
                    var pdf = renderPdf(issued);
                    var path = LibraryLayout.PathOf(issued);
                    LibraryFiles.WriteBytes(LibraryLayout.ToLocal(root, LibraryLayout.PdfOf(path)), pdf);
                    var saved = Save(index, issued, draft.Revision, $"Ausgestellt als {number}", JournalChange.Issued);
                    Journal(new JournalEntry { Change = JournalChange.Number, Path = number, Id = draft.Id, Summary = $"Nummer {number} vergeben" });
                    return saved;
                }
                catch
                {
                    NumberClaims.Release(root, range, number, draft.Id);
                    throw;
                }
            }, cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<(BillDocument Cancelled, BillDocument Cancellation)> CancelAsync(LibraryIndex index, BillDocument invoice, BillDocument cancellation, string numberPattern,
        Func<BillDocument, byte[]> renderPdf, CancellationToken cancellationToken)
    {
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(() =>
            {
                var root = RootOrThrow;
                var number = TakeNumber(index, NumberClaims.InvoiceRange, numberPattern, cancellation.Date, cancellation.Id, quote: false);
                BillDocument savedCancellation;
                try
                {
                    var issued = cancellation with { Number = number };
                    var path = LibraryLayout.PathOf(issued);
                    LibraryFiles.WriteBytes(LibraryLayout.ToLocal(root, LibraryLayout.PdfOf(path)), renderPdf(issued));
                    savedCancellation = Save(index, issued, 0, $"Stornorechnung {number} zu {invoice.Number}", JournalChange.Issued);
                }
                catch
                {
                    NumberClaims.Release(root, NumberClaims.InvoiceRange, number, cancellation.Id);
                    throw;
                }

                var cancelled = Save(index, invoice with
                {
                    Status = DocumentStatus.Cancelled,
                    CancelledAt = AppClock.Now,
                    CancelReason = cancellation.CancelReason,
                    CancellationId = savedCancellation.Id,
                }, invoice.Revision, $"Storniert mit {number}", JournalChange.Cancelled);
                return (cancelled, savedCancellation);
            }, cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<BillDocument> ApplyAsync(LibraryIndex index, BillDocument changed, DocumentAction action, CancellationToken cancellationToken)
    {
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            var change = action is DocumentAction.AddPayment or DocumentAction.RemovePayment ? JournalChange.Payment : JournalChange.Saved;
            return await Task.Run(() => Save(index, changed, changed.Revision, action.Summary, change), cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<BillDocument> InvoiceQuoteAsync(LibraryIndex index, BillDocument quote, BillDocument invoice, CancellationToken cancellationToken)
    {
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(() =>
            {
                var saved = Save(index, invoice, 0, $"Aus Angebot {quote.Number}", JournalChange.Saved);
                Save(index, quote with { Status = DocumentStatus.Invoiced, InvoiceId = saved.Id }, quote.Revision, "In eine Rechnung übernommen", JournalChange.Saved);
                return saved;
            }, cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public Task<byte[]?> ReadPdfAsync(LibraryIndex index, BillDocument document, CancellationToken cancellationToken) => Task.Run(() =>
    {
        if (index.Entry(document.Id) is not { } entry)
        {
            return null;
        }

        var file = LibraryLayout.ToLocal(RootOrThrow, LibraryLayout.PdfOf(entry.Path));
        return File.Exists(file) ? File.ReadAllBytes(file) : null;
    }, cancellationToken);

    public async Task<string> NextCustomerNumberAsync(string pattern, Guid customerId, CancellationToken cancellationToken)
    {
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            // customer numbers are given for good like document numbers (a customer number is printed on documents)
            return await Task.Run(() => NumberClaims.Claim(RootOrThrow, NumberClaims.CustomerRange, pattern, AppClock.Today, customerId, deviceName, [], AppClock.Now), cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<Company> SaveCompanyAsync(LibraryIndex index, Company company, long expectedRevision, CancellationToken cancellationToken)
    {
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(() =>
            {
                var file = LibraryLayout.CompanyFile(RootOrThrow);
                var current = LibraryFiles.ReadJson<Company>(file);
                if ((current?.Revision ?? 0) != expectedRevision)
                {
                    throw new BusinessException($"Die Firmendaten wurden inzwischen auf {current?.UpdatedBy} geändert. Lade sie neu und ändere sie dann.");
                }

                var saved = company with { Revision = expectedRevision + 1, UpdatedAt = AppClock.Now, UpdatedBy = deviceName };
                LibraryFiles.WriteJson(file, saved);
                Journal(new JournalEntry { Change = JournalChange.Company, Path = LibraryLayout.CompanyFileName, Summary = "Firmendaten geändert" });
                index.PutCompany(saved, StampOf(new FileInfo(file)));
                index.Save();
                return saved;
            }, cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public Task<LogoImage?> ReadLogoAsync(LibraryIndex index, CancellationToken cancellationToken) => Task.Run(() =>
    {
        var name = index.Company.LogoFile;
        if (name.Length == 0 || name.Contains('/') || name.Contains('\\'))
        {
            return null;
        }

        var file = Path.Combine(RootOrThrow, name);
        return File.Exists(file) ? new LogoImage(File.ReadAllBytes(file), name.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) : null;
    }, cancellationToken);

    public async Task<Company> SaveLogoAsync(LibraryIndex index, byte[]? bytes, string extension, CancellationToken cancellationToken)
    {
        var root = RootOrThrow;
        var company = index.Company;
        await Task.Run(() =>
        {
            foreach (var old in Directory.EnumerateFiles(root, "Logo.*"))
            {
                DeleteFile(old);
            }

            if (bytes is not null)
            {
                LibraryFiles.WriteBytes(Path.Combine(root, "Logo" + extension.ToLowerInvariant()), bytes);
            }
        }, cancellationToken);
        return await SaveCompanyAsync(index, company with { LogoFile = bytes is null ? "" : "Logo" + extension.ToLowerInvariant() }, company.Revision, cancellationToken);
    }

    public async Task<Expense> AddReceiptAsync(LibraryIndex index, Expense expense, string sourceFile, CancellationToken cancellationToken)
    {
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(() =>
            {
                var root = RootOrThrow;
                var path = index.Entry(expense.Id)?.Path ?? throw new BusinessException("Speichere die Ausgabe zuerst.");
                var extension = Path.GetExtension(sourceFile);
                var number = 1;
                string target;
                do
                {
                    target = LibraryLayout.ReceiptPathOf(path, number++, extension);
                }
                while (File.Exists(LibraryLayout.ToLocal(root, target)));

                File.Copy(sourceFile, LibraryLayout.ToLocal(root, target));
                var receipts = expense.Receipts.Append(LibraryLayout.NameOf(target)).ToList();
                return Save(index, expense with { Receipts = receipts }, expense.Revision, $"Beleg {Path.GetFileName(sourceFile)} hinzugefügt", JournalChange.Saved);
            }, cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public Task<string> GetReceiptFileAsync(LibraryIndex index, Expense expense, string name, CancellationToken cancellationToken)
    {
        var path = index.Entry(expense.Id)?.Path ?? throw new BusinessException("Diese Ausgabe gibt es nicht mehr.");
        var file = LibraryLayout.ToLocal(RootOrThrow, LibraryLayout.Join(LibraryLayout.ParentOf(path), LibraryLayout.SafeName(name, expense.Id)));
        return File.Exists(file) ? Task.FromResult(file) : throw new BusinessException($"Den Beleg „{name}“ gibt es nicht mehr.");
    }

    public Task<bool> TryClaimRunAsync(Guid seriesId, DateOnly date, CancellationToken cancellationToken) => Task.Run(() =>
    {
        var directory = Path.Combine(LibraryLayout.NumbersDirectory(RootOrThrow), NumberClaims.RecurringRange);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"{seriesId:N} {date:yyyy-MM-dd}");
        try
        {
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.Write(System.Text.Encoding.UTF8.GetBytes(deviceName + Environment.NewLine));
            return true;
        }
        catch (IOException) when (File.Exists(path))
        {
            return false;
        }
    }, cancellationToken);

    public IReadOnlyList<JournalEntry> HistoryOf(Guid id) => _root is null ? [] : LibraryJournal.HistoryOf(_root, id);

    public void Dispose() => _writeGate.Dispose();

    // ---- Helpers ---------------------------------------------------------------------------------------------------

    private string TakeNumber(LibraryIndex index, string range, string pattern, DateOnly date, Guid recordId, bool quote)
    {
        var inUse = index.All<BillDocument>().Where(document => document.IsQuote == quote && document.Number.Length > 0).Select(document => document.Number);
        return NumberClaims.Claim(RootOrThrow, range, pattern, date, recordId, deviceName, inUse, AppClock.Now);
    }

    /// <summary>The path for a record: its name, or – when another record has that name – its name with a short part of its id.</summary>
    private string FreePath(LibraryIndex index, IBillRecord record)
    {
        var path = LibraryLayout.PathOf(record);
        var holder = index.EntryAt(path);
        var takenOnDisk = holder is null && File.Exists(LibraryLayout.ToLocal(RootOrThrow, path)) && index.Entry(record.Id)?.Path.Equals(path, StringComparison.OrdinalIgnoreCase) != true;
        return (holder is not null && holder.Record.Id != record.Id) || takenOnDisk ? LibraryLayout.UniquePathOf(record) : path;
    }

    /// <summary>The PDF of a document and the receipts of an expense go with it when it gets another name.</summary>
    private T MoveCompanions<T>(string root, T record, string from, string to)
        where T : class, IBillRecord
    {
        var pdfFrom = LibraryLayout.ToLocal(root, LibraryLayout.PdfOf(from));
        var pdfTo = LibraryLayout.ToLocal(root, LibraryLayout.PdfOf(to));
        if (record is BillDocument && File.Exists(pdfFrom) && !File.Exists(pdfTo))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(pdfTo)!);
            File.Move(pdfFrom, pdfTo);
        }

        if (record is not Expense expense || expense.Receipts.Count == 0)
        {
            return record;
        }

        var renamed = new List<string>();
        var number = 1;
        foreach (var receipt in expense.Receipts)
        {
            var source = LibraryLayout.ToLocal(root, LibraryLayout.Join(LibraryLayout.ParentOf(from), receipt));
            var target = LibraryLayout.ReceiptPathOf(to, number++, Path.GetExtension(receipt));
            var targetLocal = LibraryLayout.ToLocal(root, target);
            if (File.Exists(source) && !File.Exists(targetLocal))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(targetLocal)!);
                File.Move(source, targetLocal);
                renamed.Add(LibraryLayout.NameOf(target));
            }
            else
            {
                renamed.Add(receipt);
            }
        }

        return (T)(object)(expense with { Receipts = renamed });
    }

    private static IEnumerable<string> CompanionsOf(string root, IBillRecord record, string path)
    {
        if (record is BillDocument)
        {
            yield return LibraryLayout.PdfOf(path);
        }

        if (record is Expense expense)
        {
            foreach (var receipt in expense.Receipts)
            {
                yield return LibraryLayout.Join(LibraryLayout.ParentOf(path), receipt);
            }
        }
    }

    private T Stamped<T>(T record, long revision)
        where T : class, IBillRecord => record switch
        {
            Customer customer => (T)(object)(customer with { Revision = revision, UpdatedAt = AppClock.Now, UpdatedBy = deviceName }),
            Product product => (T)(object)(product with { Revision = revision, UpdatedAt = AppClock.Now, UpdatedBy = deviceName }),
            BillDocument document => (T)(object)(document with { Revision = revision, UpdatedAt = AppClock.Now, UpdatedBy = deviceName }),
            RecurringInvoice series => (T)(object)(series with { Revision = revision, UpdatedAt = AppClock.Now, UpdatedBy = deviceName }),
            Expense expense => (T)(object)(expense with { Revision = revision, UpdatedAt = AppClock.Now, UpdatedBy = deviceName }),
            _ => throw new ArgumentException($"unknown record {record.GetType().Name}", nameof(record)),
        };

    private static RecordKind IndexKindOf(IBillRecord record) => LibraryIndex.KindOf(record);

    private static IBillRecord? ReadRecord(string file, RecordKind kind)
    {
        try
        {
            return File.Exists(file) ? LibraryFiles.FromJson(File.ReadAllText(file), LibraryIndex.TypeOf(kind)) as IBillRecord : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string Who(IBillRecord record) => record.UpdatedBy.Length > 0 ? record.UpdatedBy : "einem anderen Computer";

    private static string StampOf(FileInfo file) => $"{file.Length}:{file.LastWriteTimeUtc.Ticks}";

    private static void DeleteFile(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private void Journal(JournalEntry entry) => LibraryJournal.Append(RootOrThrow, deviceId, [entry with { Time = AppClock.Now, Device = deviceName }]);
}
