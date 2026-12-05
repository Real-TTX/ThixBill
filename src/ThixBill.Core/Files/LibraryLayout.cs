using System.Globalization;
using System.Text;
using ThixBill.Core.Models;

namespace ThixBill.Core.Files;

/// <summary>
/// Where a library keeps what (docs/FORMAT.md). Every record is a JSON file named after what it is, so a person finds an invoice with the Explorer or
/// the Finder, and its PDF lies beside it:
/// <code>
/// Firma.json                                       the company, the number ranges, the texts
/// Logo.png | Logo.svg                              the logo of the paper
/// Kunden/K-0001 Beispiel GmbH.json                 a customer
/// Artikel/Beratung.json                            a product or service
/// Rechnungen/2026/RE-2026-0001 Beispiel GmbH.json  an issued invoice (+ .pdf, the ZUGFeRD PDF as it was issued)
/// Rechnungen/Entwürfe/2026-12-05 Beispiel GmbH 1a2b3c.json   a draft (no number yet)
/// Angebote/2026/AN-2026-0001 Beispiel GmbH.json    a quote (+ .pdf); drafts in Angebote/Entwürfe
/// Serien/Wartung Beispiel GmbH.json                the template of a series
/// Ausgaben/2026/2026-12-05 Telekom.json            an expense, its receipts beside it (2026-12-05 Telekom - Beleg.pdf)
/// .thixbill/library.json                           the library: id, name, created, format version
/// .thixbill/journal/&lt;device&gt;.jsonl              what each computer changed (each computer writes only its own file)
/// .thixbill/numbers/&lt;number&gt;                       a number given (made exclusively: two computers never give the same number)
/// .thixbill/trash/&lt;date&gt;/…                        deleted drafts, customers, products, expenses
/// </code>
/// </summary>
public static class LibraryLayout
{
    /// <summary>The hidden folder of the library's own data.</summary>
    public const string DataFolder = ".thixbill";

    public const int FormatVersion = 1;

    public const string CompanyFileName = "Firma.json";

    public const string CustomersFolder = "Kunden";

    public const string ProductsFolder = "Artikel";

    public const string InvoicesFolder = "Rechnungen";

    public const string QuotesFolder = "Angebote";

    public const string RecurringFolder = "Serien";

    public const string ExpensesFolder = "Ausgaben";

    public const string DraftsFolder = "Entwürfe";

    public const string RecordExtension = ".json";

    /// <summary>The longest name of a file (without its extension): a share and an old Windows keep paths short.</summary>
    public const int MaxNameLength = 90;

    public static string DataDirectory(string root) => Path.Combine(root, DataFolder);

    public static string ManifestFile(string root) => Path.Combine(root, DataFolder, "library.json");

    public static string JournalDirectory(string root) => Path.Combine(root, DataFolder, "journal");

    public static string NumbersDirectory(string root) => Path.Combine(root, DataFolder, "numbers");

    public static string TrashDirectory(string root) => Path.Combine(root, DataFolder, "trash");

    public static string CompanyFile(string root) => Path.Combine(root, CompanyFileName);

    /// <summary>The folders a scan reads, each with the kind of its records.</summary>
    public static IReadOnlyList<(string Folder, RecordKind Kind)> RecordFolders { get; } =
    [
        (CustomersFolder, RecordKind.Customer),
        (ProductsFolder, RecordKind.Product),
        (InvoicesFolder, RecordKind.Document),
        (QuotesFolder, RecordKind.Document),
        (RecurringFolder, RecordKind.Recurring),
        (ExpensesFolder, RecordKind.Expense),
    ];

    /// <summary>
    /// The path of a record in the library (<c>Rechnungen/2026/RE-2026-0001 Beispiel GmbH.json</c>), without the suffix a second record of the same name gets.
    /// </summary>
    public static string PathOf(IBillRecord record) => record switch
    {
        Customer customer => Join(CustomersFolder, SafeName(Words(customer.Number, customer.Name), customer.Id)) + RecordExtension,
        Product product => Join(ProductsFolder, SafeName(Words(product.Number, product.Name), product.Id)) + RecordExtension,
        BillDocument document => DocumentFolder(document) + "/" + SafeName(DocumentName(document), document.Id) + RecordExtension,
        RecurringInvoice series => Join(RecurringFolder, SafeName(Words(series.Name, series.Name.Contains(series.Recipient.Name, StringComparison.CurrentCultureIgnoreCase) ? "" : series.Recipient.Name), series.Id)) + RecordExtension,
        Expense expense => Join(Join(ExpensesFolder, Year(expense.Date)), SafeName(Words(Iso(expense.Date), expense.Supplier.Length > 0 ? expense.Supplier : expense.Description), expense.Id)) + RecordExtension,
        _ => throw new ArgumentException($"no place for {record.GetType().Name}", nameof(record)),
    };

    /// <summary>The same path with a short part of the id: the name of a second record that would get the same name.</summary>
    public static string UniquePathOf(IBillRecord record)
    {
        var path = PathOf(record);
        return path[..^RecordExtension.Length] + " " + record.Id.ToString("N")[..6] + RecordExtension;
    }

    /// <summary>The PDF of a document: beside its JSON, with the same name.</summary>
    public static string PdfOf(string recordPath) => Path.ChangeExtension(recordPath, ".pdf").Replace('\\', '/');

    /// <summary>The name of the <paramref name="index"/>th receipt file of an expense (from 1): <c>2026-12-05 Telekom - Beleg.pdf</c>, <c>… - Beleg 2.pdf</c>.</summary>
    public static string ReceiptPathOf(string recordPath, int index, string extension)
    {
        var stem = recordPath[..^RecordExtension.Length];
        return $"{stem} - Beleg{(index > 1 ? " " + index.ToString(CultureInfo.InvariantCulture) : "")}{extension.ToLowerInvariant()}";
    }

    public static string KindOf(string libraryPath) => libraryPath.Split('/')[0];

    public static string DocumentFolder(BillDocument document)
    {
        var top = document.IsQuote ? QuotesFolder : InvoicesFolder;
        return document.IsDraft ? Join(top, DraftsFolder) : Join(top, Year(document.Date));
    }

    private static string DocumentName(BillDocument document) => document.IsDraft
        ? Words(Iso(document.Date), document.Recipient.Name.Length > 0 ? document.Recipient.Name : document.Title, document.Id.ToString("N")[..6])
        : Words(document.Number, document.Recipient.Name);

    /// <summary>A path of the library (<c>a/b/c.json</c>) on this computer.</summary>
    public static string ToLocal(string root, string libraryPath) =>
        libraryPath.Length == 0 ? root : Path.Combine(root, libraryPath.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>A path on this computer as a path of the library (<c>/</c>, relative to the top).</summary>
    public static string ToLibrary(string root, string localPath) =>
        Path.GetRelativePath(root, localPath).Replace(Path.DirectorySeparatorChar, '/').Replace('\\', '/') is var relative && relative == "." ? "" : relative;

    public static string Join(string folder, string name) => folder.Length == 0 ? name : $"{folder}/{name}";

    public static string ParentOf(string libraryPath)
    {
        var slash = libraryPath.LastIndexOf('/');
        return slash < 0 ? "" : libraryPath[..slash];
    }

    public static string NameOf(string libraryPath)
    {
        var slash = libraryPath.LastIndexOf('/');
        return slash < 0 ? libraryPath : libraryPath[(slash + 1)..];
    }

    /// <summary>
    /// A name that every file system takes: no <c>/ \ : * ? " &lt; &gt; |</c>, no control characters, no dot or space at the end, not too long; empty becomes
    /// the start of the id.
    /// </summary>
    public static string SafeName(string text, Guid id)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var character in text.Normalize(NormalizationForm.FormC))
        {
            builder.Append(char.IsControl(character) || "/\\:*?\"<>|".Contains(character) ? ' ' : character);
        }

        var name = string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (name.Length > MaxNameLength)
        {
            name = name[..MaxNameLength];
        }

        name = name.TrimEnd('.', ' ');
        return name.Length == 0 ? id.ToString("N")[..8] : name;
    }

    /// <summary>The number of a document as the name of a file in <c>.thixbill/numbers</c>.</summary>
    public static string NumberFileOf(string root, string number) => Path.Combine(NumbersDirectory(root), SafeName(number, Guid.Empty));

    private static string Words(params string[] parts) => string.Join(' ', parts.Where(part => part.Trim().Length > 0).Select(part => part.Trim()));

    private static string Year(DateOnly date) => date.Year.ToString("0000", CultureInfo.InvariantCulture);

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
