using System.Text.Json;
using ThixBill.Core.Files;
using ThixBill.Core.Models;

namespace ThixBill.Core.Infrastructure;

/// <summary>How far a scan or an export is.</summary>
public sealed record WorkProgress(int Done, int Total, string Current)
{
    public double Fraction => Total == 0 ? 0 : (double)Done / Total;
}

/// <summary>What a scan found.</summary>
public sealed record ScanResult(int Added, int Changed, int Removed, int Failed, int Total)
{
    public static readonly ScanResult None = new(0, 0, 0, 0, 0);

    public bool HasChanges => Added + Changed + Removed > 0;
}

/// <summary>One record as the index knows it: the record, where it lies in the library, and the stamp of its file when it was read.</summary>
public sealed record IndexEntry(IBillRecord Record, string Path, string Stamp);

/// <summary>
/// What this computer knows about the open library: every record with its path – a cache, made again from the files at any time (a MatBill library: from
/// its change feed). It lives in memory and in <c>index.json</c> of the library's folder on this computer, so a library with thousands of documents opens at
/// once and the scan reads only the files that changed. Nothing of it is ever written into the library.
/// </summary>
public sealed class LibraryIndex
{
    private const int CacheVersion = 1;
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, IndexEntry> _byId = [];
    private readonly Dictionary<string, Guid> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _state = [];
    private readonly string? _cacheFile;
    private Company _company = new();
    private string _companyStamp = "";
    private long _version;

    public LibraryIndex(string? cacheFile)
    {
        _cacheFile = cacheFile;
        Load();
    }

    /// <summary>Grows with every change of the index: the pages compare it to know whether to draw again.</summary>
    public long Version => Interlocked.Read(ref _version);

    public Company Company
    {
        get
        {
            lock (_gate)
            {
                return _company;
            }
        }
    }

    public string CompanyStamp
    {
        get
        {
            lock (_gate)
            {
                return _companyStamp;
            }
        }
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _byId.Count;
            }
        }
    }

    public IReadOnlyList<T> All<T>()
        where T : IBillRecord
    {
        lock (_gate)
        {
            return [.. _byId.Values.Select(entry => entry.Record).OfType<T>()];
        }
    }

    public T? Find<T>(Guid id)
        where T : class, IBillRecord
    {
        lock (_gate)
        {
            return _byId.TryGetValue(id, out var entry) ? entry.Record as T : null;
        }
    }

    public IndexEntry? Entry(Guid id)
    {
        lock (_gate)
        {
            return _byId.GetValueOrDefault(id);
        }
    }

    public IndexEntry? EntryAt(string path)
    {
        lock (_gate)
        {
            return _byPath.TryGetValue(path, out var id) ? _byId.GetValueOrDefault(id) : null;
        }
    }

    /// <summary>Every path the index knows with the stamp of its file.</summary>
    public IReadOnlyDictionary<string, string> Stamps()
    {
        lock (_gate)
        {
            return _byPath.ToDictionary(pair => pair.Key, pair => _byId[pair.Value].Stamp, StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>Puts a record in (or over the one with its id, wherever that lay).</summary>
    public void Put(IBillRecord record, string path, string stamp)
    {
        lock (_gate)
        {
            if (_byId.TryGetValue(record.Id, out var old))
            {
                _byPath.Remove(old.Path);
            }

            if (_byPath.TryGetValue(path, out var other) && other != record.Id)
            {
                _byId.Remove(other);
            }

            _byId[record.Id] = new IndexEntry(record, path, stamp);
            _byPath[path] = record.Id;
            _version++;
        }
    }

    public void RemovePath(string path)
    {
        lock (_gate)
        {
            if (_byPath.Remove(path, out var id))
            {
                _byId.Remove(id);
                _version++;
            }
        }
    }

    public void Remove(Guid id)
    {
        lock (_gate)
        {
            if (_byId.Remove(id, out var entry))
            {
                _byPath.Remove(entry.Path);
                _version++;
            }
        }
    }

    /// <summary>Replaces everything (a MatBill library's full change feed).</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _byId.Clear();
            _byPath.Clear();
            _version++;
        }
    }

    public void PutCompany(Company company, string stamp)
    {
        lock (_gate)
        {
            _company = company;
            _companyStamp = stamp;
            _version++;
        }
    }

    public string? GetState(string key)
    {
        lock (_gate)
        {
            return _state.GetValueOrDefault(key);
        }
    }

    public void SetState(string key, string? value)
    {
        lock (_gate)
        {
            if (value is null)
            {
                _state.Remove(key);
            }
            else
            {
                _state[key] = value;
            }
        }
    }

    /// <summary>Keeps the index on this computer (index.json, atomically); a cache that cannot be written is only slower next time.</summary>
    public void Save()
    {
        if (_cacheFile is null)
        {
            return;
        }

        CacheFile cache;
        lock (_gate)
        {
            cache = new CacheFile
            {
                Version = CacheVersion,
                Company = _company,
                CompanyStamp = _companyStamp,
                State = new Dictionary<string, string>(_state),
                Entries = [.. _byId.Values.Select(entry => new CacheEntry(KindOf(entry.Record), entry.Path, entry.Stamp, JsonSerializer.SerializeToElement(entry.Record, entry.Record.GetType(), LibraryFiles.Options)))],
            };
        }

        try
        {
            LibraryFiles.WriteJson(_cacheFile, cache);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Index cache could not be written: {ex.Message}");
        }
    }

    public static RecordKind KindOf(IBillRecord record) => record switch
    {
        Customer => RecordKind.Customer,
        Product => RecordKind.Product,
        BillDocument => RecordKind.Document,
        RecurringInvoice => RecordKind.Recurring,
        _ => RecordKind.Expense,
    };

    public static Type TypeOf(RecordKind kind) => kind switch
    {
        RecordKind.Customer => typeof(Customer),
        RecordKind.Product => typeof(Product),
        RecordKind.Document => typeof(BillDocument),
        RecordKind.Recurring => typeof(RecurringInvoice),
        _ => typeof(Expense),
    };

    private void Load()
    {
        if (_cacheFile is null || LibraryFiles.ReadJson<CacheFile>(_cacheFile) is not { Version: CacheVersion } cache)
        {
            return;
        }

        _company = cache.Company ?? new Company();
        _companyStamp = cache.CompanyStamp;
        foreach (var (key, value) in cache.State)
        {
            _state[key] = value;
        }

        foreach (var entry in cache.Entries)
        {
            try
            {
                if (entry.Record.Deserialize(TypeOf(entry.Kind), LibraryFiles.Options) is IBillRecord record && !_byId.ContainsKey(record.Id))
                {
                    _byId[record.Id] = new IndexEntry(record, entry.Path, entry.Stamp);
                    _byPath[entry.Path] = record.Id;
                }
            }
            catch (JsonException)
            {
                // the scan reads that file again
            }
        }
    }

    private sealed record CacheEntry(RecordKind Kind, string Path, string Stamp, JsonElement Record);

    private sealed record CacheFile
    {
        public int Version { get; init; }

        public Company? Company { get; init; }

        public string CompanyStamp { get; init; } = "";

        public Dictionary<string, string> State { get; init; } = [];

        public List<CacheEntry> Entries { get; init; } = [];
    }
}
