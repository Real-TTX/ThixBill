using System.Text.Json.Serialization;

namespace ThixBill.Core.Models;

/// <summary>Where the logo stands in the head of a document.</summary>
public enum LogoPosition
{
    Left = 0,
    Center = 1,
    Right = 2,
}

public enum LogoSize
{
    Small = 0,
    Medium = 1,
    Large = 2,
}

/// <summary>The look of a document below the head: a grey heading over the positions, only fine lines, or the accent colour.</summary>
public enum DocumentDesign
{
    Classic = 0,
    Lines = 1,
    Accent = 2,
}

/// <summary>
/// The company of a library (<c>Firma.json</c> at its top): who writes the documents, the bank, the tax numbers, the look of the paper, the number ranges
/// and the texts a new document starts with. Every computer of the library uses the same – it travels with the library, not with the computer.
/// </summary>
public sealed record Company
{
    public string Name { get; init; } = "";

    /// <summary>A second line of the name ("Erika Mustermann" under "Nordlicht Design").</summary>
    public string NameLine2 { get; init; } = "";

    /// <summary>"Inhaber: …", "Geschäftsführer: …" – a line of the footer.</summary>
    public string Manager { get; init; } = "";

    public string Street { get; init; } = "";

    public string PostalCode { get; init; } = "";

    public string City { get; init; } = "";

    public string Country { get; init; } = "Deutschland";

    public string Email { get; init; } = "";

    public string Phone { get; init; } = "";

    public string Website { get; init; } = "";

    /// <summary>"Steuernummer": an invoice needs it or the VAT id.</summary>
    public string TaxNumber { get; init; } = "";

    public string VatId { get; init; } = "";

    /// <summary>Registry court and number ("Amtsgericht München, HRB 12345").</summary>
    public string Register { get; init; } = "";

    public string BankName { get; init; } = "";

    public string Iban { get; init; } = "";

    public string Bic { get; init; } = "";

    public string AccountHolder { get; init; } = "";

    /// <summary>Small business (§ 19 UStG): no VAT is charged, the document says why.</summary>
    public bool SmallBusiness { get; init; }

    public string SmallBusinessNote { get; init; } = "Gemäß § 19 UStG wird keine Umsatzsteuer berechnet.";

    public decimal DefaultTaxRate { get; init; } = 19m;

    // ---- The paper ----

    /// <summary>The colour of headings and the total on the document.</summary>
    public string AccentColor { get; init; } = "#1E3A8A";

    /// <summary>The file of the logo at the top of the library (<c>Logo.png</c>, <c>Logo.svg</c>); empty: the name is written instead.</summary>
    public string LogoFile { get; init; } = "";

    public LogoPosition LogoPosition { get; init; } = LogoPosition.Left;

    public LogoSize LogoSize { get; init; } = LogoSize.Medium;

    public DocumentDesign Design { get; init; } = DocumentDesign.Classic;

    /// <summary>A line under the closing text in the handwriting of the document ("Danke!"); empty shows nothing.</summary>
    public string Signature { get; init; } = "";

    /// <summary>Every issued invoice is a ZUGFeRD e-invoice: a PDF/A-3 with the structured data (EN 16931) inside.</summary>
    public bool ZugferdPdf { get; init; } = true;

    // ---- Number ranges ----

    public string InvoiceNumberPattern { get; init; } = "RE-{YYYY}-{NNNN}";

    public string QuoteNumberPattern { get; init; } = "AN-{YYYY}-{NNNN}";

    public string CustomerNumberPattern { get; init; } = "K-{NNNN}";

    // ---- Texts ----

    public int PaymentTermDays { get; init; } = 14;

    public string InvoiceIntroText { get; init; } = "Guten Tag,\nvielen Dank für die gute Zusammenarbeit. Hiermit berechnen wir folgende Leistungen:";

    /// <summary>{Days} becomes the days of the term, {DueDate} the due date.</summary>
    public string InvoiceTerms { get; init; } = "Bitte überweisen Sie den Rechnungsbetrag innerhalb von {Days} Tagen auf das unten angegebene Konto.";

    public string InvoiceClosingText { get; init; } = "Mit freundlichen Grüßen";

    public int QuoteValidityDays { get; init; } = 30;

    public string QuoteIntroText { get; init; } = "Guten Tag,\ngerne bieten wir Ihnen folgende Leistungen an:";

    /// <summary>{ValidUntil} becomes the last day of the quote.</summary>
    public string QuoteTerms { get; init; } = "Dieses Angebot ist gültig bis {ValidUntil}. Wir freuen uns auf Ihren Auftrag.";

    public string QuoteClosingText { get; init; } = "Mit freundlichen Grüßen";

    /// <summary>The categories of expenses (one list for the choice and the reports).</summary>
    public List<string> ExpenseCategories { get; init; } =
    [
        "Büro und Material", "Software und Abos", "Telefon und Internet", "Fremdleistungen", "Wareneinkauf", "Reisen", "Bewirtung", "Fahrzeug",
        "Miete und Nebenkosten", "Werbung", "Versicherungen", "Fortbildung", "Bankgebühren", "Sonstiges",
    ];

    public long Revision { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }

    public string UpdatedBy { get; init; } = "";

    /// <summary>The short sender line in the window of the envelope (DIN 5008).</summary>
    [JsonIgnore]
    public string SenderLine => string.Join(" · ", new[] { Name, NameLine2, Street, $"{PostalCode} {City}".Trim() }.Where(part => part.Trim().Length > 0));

    /// <summary>What a document needs before it can be issued (name, address, and a tax number or VAT id unless it is a small business); empty when complete.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> Missing
    {
        get
        {
            var missing = new List<string>();
            if (Name.Trim().Length == 0)
            {
                missing.Add("Name der Firma");
            }

            if (Street.Trim().Length == 0 || City.Trim().Length == 0)
            {
                missing.Add("Anschrift");
            }

            if (TaxNumber.Trim().Length == 0 && VatId.Trim().Length == 0 && !SmallBusiness)
            {
                missing.Add("Steuernummer oder USt-IdNr.");
            }

            return missing;
        }
    }
}
