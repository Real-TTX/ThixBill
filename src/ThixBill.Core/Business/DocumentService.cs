using ThixBill.Core.Billing;
using ThixBill.Core.Documents;
using ThixBill.Core.Files;
using ThixBill.Core.Infrastructure;
using ThixBill.Core.Models;
using ThixBill.Core.Sources;

namespace ThixBill.Core.Business;

/// <summary>Which documents a list shows.</summary>
public enum DocumentFilter
{
    All = 0,
    Drafts = 1,
    Open = 2,
    Overdue = 3,
    Paid = 4,
    Cancelled = 5,
    Accepted = 6,
    Declined = 7,
}

/// <summary>
/// Invoices, cancellation invoices and quotes of the open library. A draft is edited freely; issuing gives the number, fixes the date and writes the PDF
/// (an invoice as a ZUGFeRD e-invoice); an issued document never changes again – an invoice is cancelled by a cancellation invoice, payments and the answer to
/// a quote are notes on it. Every rule is checked here, never only in the UI.
/// </summary>
public static class DocumentService
{
    public static IReadOnlyList<BillDocument> List(bool quotes, DocumentFilter filter = DocumentFilter.All, int? year = null)
    {
        if (LibraryService.Session is not { } session)
        {
            return [];
        }

        var today = AppClock.Today;
        return [.. session.Index.All<BillDocument>()
            .Where(document => document.IsQuote == quotes)
            .Where(document => year is null || document.Date.Year == year)
            .Where(document => filter switch
            {
                DocumentFilter.Drafts => document.IsDraft,
                DocumentFilter.Open => document.Status == DocumentStatus.Open,
                DocumentFilter.Overdue => document.IsOverdue(today),
                DocumentFilter.Paid => document.Status == DocumentStatus.Paid,
                DocumentFilter.Cancelled => document.Status == DocumentStatus.Cancelled,
                DocumentFilter.Accepted => document.Status is DocumentStatus.Accepted or DocumentStatus.Invoiced,
                DocumentFilter.Declined => document.Status == DocumentStatus.Declined,
                _ => true,
            })
            .OrderByDescending(document => document.IsDraft)
            .ThenByDescending(document => document.Date)
            .ThenByDescending(document => document.Number, StringComparer.Ordinal)];
    }

    /// <summary>The years that have documents (newest first) – the "Jahre" of the menu.</summary>
    public static IReadOnlyList<int> Years() => LibraryService.Session is { } session
        ? [.. session.Index.All<BillDocument>().Select(document => document.Date.Year).Concat(session.Index.All<Expense>().Select(expense => expense.Date.Year)).Distinct().OrderDescending()]
        : [];

    public static BillDocument? Find(Guid id) => LibraryService.Session?.Index.Find<BillDocument>(id);

    public static IReadOnlyList<JournalEntry> HistoryOf(Guid id) => LibraryService.Session?.Source.HistoryOf(id) ?? [];

    /// <summary>A new draft with the texts of the company (not saved yet), for a customer when one is given.</summary>
    public static BillDocument New(DocumentType type, Guid? customerId = null)
    {
        var company = CompanyService.Get();
        var today = AppClock.Today;
        var customer = customerId is { } id ? CustomerService.Find(id) : null;
        var isQuote = type == DocumentType.Quote;
        var term = customer?.PaymentTermDays ?? company.PaymentTermDays;
        return new BillDocument
        {
            Type = isQuote ? DocumentType.Quote : DocumentType.Invoice,
            Title = isQuote ? "Angebot" : "Rechnung",
            Date = today,
            ServiceFrom = isQuote ? null : today,
            PaymentTermDays = term,
            DueDate = isQuote ? null : InvoiceMath.DueDate(today, term),
            ValidUntil = isQuote ? today.AddDays(company.QuoteValidityDays) : null,
            CustomerId = customer?.Id,
            Recipient = customer?.ToRecipient() ?? new Recipient(),
            BuyerReference = customer?.BuyerReference ?? "",
            IntroText = isQuote ? company.QuoteIntroText : company.InvoiceIntroText,
            Terms = isQuote ? company.QuoteTerms : company.InvoiceTerms,
            ClosingText = isQuote ? company.QuoteClosingText : company.InvoiceClosingText,
            TaxExempt = company.SmallBusiness,
            Lines = [new DocumentLine { TaxRate = company.SmallBusiness ? 0m : company.DefaultTaxRate }],
        };
    }

    /// <summary>A new draft with the content of a document (positions, recipient, texts) – "Duplizieren".</summary>
    public static BillDocument CopyOf(BillDocument source)
    {
        var fresh = New(source.IsQuote ? DocumentType.Quote : DocumentType.Invoice, source.CustomerId);
        return fresh with
        {
            Title = source.Type == DocumentType.Cancellation ? fresh.Title : source.Title,
            Recipient = source.Recipient,
            CustomerId = source.CustomerId,
            BuyerReference = source.BuyerReference,
            IntroText = source.IntroText,
            Terms = source.Terms,
            ClosingText = source.ClosingText,
            Lines = [.. source.Lines.Select(line => source.Type == DocumentType.Cancellation ? line with { Quantity = -line.Quantity } : line)],
        };
    }

    /// <summary>Saves a draft (a new one or the change of the revision it was loaded with): the totals and the due date are worked out again.</summary>
    public static async Task<BillDocument> SaveDraftAsync(BillDocument draft)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        if (!draft.IsDraft || (draft.Revision > 0 && Find(draft.Id) is { IsDraft: false }))
        {
            throw new BusinessException("Ein ausgestelltes Dokument lässt sich nicht mehr ändern. Storniere die Rechnung und schreibe sie neu.");
        }

        var cleaned = Cleaned(draft, session.Index.Company);
        var saved = await session.ChangeOneByOneAsync(() => session.Source.SaveAsync(session.Index, cleaned, draft.Revision, draft.Revision == 0 ? "Entwurf angelegt" : "Entwurf geändert", session.Stopping));
        LibraryService.RaiseChanged();
        return saved;
    }

    /// <summary>What stands in the way of issuing a draft (German sentences); empty when it can be issued.</summary>
    public static IReadOnlyList<string> ProblemsOf(BillDocument draft, Company company)
    {
        var problems = new List<string>();
        if (company.Missing.Count > 0)
        {
            problems.Add($"In den Firmendaten fehlt: {string.Join(", ", company.Missing)}.");
        }

        if (draft.Recipient.Name.Trim().Length == 0)
        {
            problems.Add("Wähle einen Kunden oder gib den Empfänger an.");
        }
        else if (draft.Recipient.City.Trim().Length == 0)
        {
            problems.Add("Die Anschrift des Empfängers ist unvollständig (Ort fehlt).");
        }

        var lines = draft.Lines.Where(line => line.Name.Trim().Length > 0).ToList();
        if (lines.Count == 0)
        {
            problems.Add("Das Dokument braucht mindestens eine Position mit einer Bezeichnung.");
        }

        if (draft.Lines.Any(line => line.Name.Trim().Length == 0 && (line.UnitPrice != 0 || line.Description.Trim().Length > 0)))
        {
            problems.Add("Eine Position hat keine Bezeichnung.");
        }

        if (draft.Title.Trim().Length == 0)
        {
            problems.Add("Das Dokument braucht einen Titel.");
        }

        return problems;
    }

    /// <summary>
    /// Issues a draft: today's date, the due date (a quote: valid until), the next number of its range, the PDF (an invoice with the e-invoice inside unless the
    /// company switched it off) – all or nothing.
    /// </summary>
    public static async Task<BillDocument> IssueAsync(Guid id)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        var draft = Find(id) ?? throw new BusinessException("Diesen Entwurf gibt es nicht mehr.");
        if (!draft.IsDraft)
        {
            throw new BusinessException($"„{draft.Number}“ ist schon ausgestellt.");
        }

        var company = session.Index.Company;
        if (ProblemsOf(draft, company) is { Count: > 0 } problems)
        {
            throw new BusinessException(string.Join(" ", problems));
        }

        var today = AppClock.Today;
        var ready = Cleaned(draft, company) with
        {
            Status = DocumentStatus.Open,
            Date = today,
            IssuedAt = AppClock.Now,
            TaxExempt = company.SmallBusiness,
            Lines = [.. draft.Lines.Where(line => line.Name.Trim().Length > 0)],
        };
        ready = draft.IsQuote
            ? ready with { ValidUntil = ready.ValidUntil is { } valid && valid > today ? valid : today.AddDays(company.QuoteValidityDays) }
            : ready with { DueDate = InvoiceMath.DueDate(today, ready.PaymentTermDays), ServiceFrom = ready.ServiceFrom ?? (ready.ServiceTo is null ? today : null) };
        ready = WithTotals(ready);
        var logo = await session.Source.ReadLogoAsync(session.Index, session.Stopping);
        var pattern = draft.IsQuote ? company.QuoteNumberPattern : company.InvoiceNumberPattern;
        var issued = await session.ChangeOneByOneAsync(() => session.Source.IssueAsync(session.Index, ready, pattern, document => RenderIssued(document, company, logo), session.Stopping));
        LibraryService.RaiseChanged();
        return issued;
    }

    /// <summary>Cancels an issued invoice: a cancellation invoice with its own number and the negative positions; the invoice is cancelled for good.</summary>
    public static async Task<BillDocument> CancelAsync(Guid id, string reason)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        var invoice = Find(id) ?? throw new BusinessException("Diese Rechnung gibt es nicht mehr.");
        if (invoice.Type != DocumentType.Invoice || invoice.Status is not (DocumentStatus.Open or DocumentStatus.Paid))
        {
            throw new BusinessException(invoice.Type == DocumentType.Cancellation ? "Eine Stornorechnung lässt sich nicht stornieren." : "Nur eine ausgestellte Rechnung lässt sich stornieren.");
        }

        if (invoice.Payments.Count > 0)
        {
            throw new BusinessException("Die Rechnung hat Zahlungen. Nimm sie zuerst zurück (das Geld zahlst du außerhalb zurück).");
        }

        var company = session.Index.Company;
        var today = AppClock.Today;
        var cancellation = WithTotals(new BillDocument
        {
            Type = DocumentType.Cancellation,
            Status = DocumentStatus.Open,
            Title = "Stornorechnung",
            Date = today,
            IssuedAt = AppClock.Now,
            CustomerId = invoice.CustomerId,
            Recipient = invoice.Recipient,
            BuyerReference = invoice.BuyerReference,
            ServiceFrom = invoice.ServiceFrom,
            ServiceTo = invoice.ServiceTo,
            IntroText = $"Hiermit stornieren wir die Rechnung {invoice.Number} vom {DocumentFormat.Date(invoice.Date)}.",
            ClosingText = invoice.ClosingText,
            TaxExempt = invoice.TaxExempt,
            CancelsId = invoice.Id,
            CancelsNumber = invoice.Number,
            CancelReason = reason.Trim(),
            Lines = [.. invoice.Lines.Select(line => line with { Quantity = -line.Quantity })],
        });
        var logo = await session.Source.ReadLogoAsync(session.Index, session.Stopping);
        var (_, saved) = await session.ChangeOneByOneAsync(() => session.Source.CancelAsync(session.Index, invoice, cancellation, company.InvoiceNumberPattern,
            document => RenderIssued(document, company, logo), session.Stopping));
        LibraryService.RaiseChanged();
        return saved;
    }

    /// <summary>A payment of an issued invoice; when the payments reach the total it is paid.</summary>
    public static async Task<BillDocument> AddPaymentAsync(Guid id, DateOnly date, decimal amount, string method, string note)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        var invoice = Find(id) ?? throw new BusinessException("Diese Rechnung gibt es nicht mehr.");
        if (invoice.Type != DocumentType.Invoice || invoice.Status != DocumentStatus.Open)
        {
            throw new BusinessException("Zahlungen gibt es nur für offene Rechnungen.");
        }

        if (amount <= 0)
        {
            throw new BusinessException("Der Betrag muss größer als 0 sein.", nameof(Payment.Amount));
        }

        amount = InvoiceMath.Round(amount);
        if (amount > invoice.OpenAmount)
        {
            throw new BusinessException($"Offen sind nur noch {DocumentFormat.Money(invoice.OpenAmount)}.", nameof(Payment.Amount));
        }

        if (date > AppClock.Today.AddDays(1))
        {
            throw new BusinessException("Eine Zahlung liegt nicht in der Zukunft.", nameof(Payment.Date));
        }

        var payment = new Payment { Date = date, Amount = amount, Method = method.Trim().Length == 0 ? "Überweisung" : method.Trim(), Note = note.Trim() };
        var payments = invoice.Payments.Append(payment).ToList();
        var paid = payments.Sum(item => item.Amount) >= invoice.GrossTotal;
        var changed = invoice with { Payments = payments, Status = paid ? DocumentStatus.Paid : DocumentStatus.Open, PaidDate = paid ? date : null };
        var saved = await session.ChangeOneByOneAsync(() => session.Source.ApplyAsync(session.Index, changed,
            new DocumentAction.AddPayment(payment, $"Zahlung {DocumentFormat.Money(amount)} vom {DocumentFormat.Date(date)}"), session.Stopping));
        LibraryService.RaiseChanged();
        return saved;
    }

    /// <summary>Takes a payment back (a mistake, a payment that came back): the invoice is open again.</summary>
    public static async Task<BillDocument> RemovePaymentAsync(Guid id, Guid paymentId)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        var invoice = Find(id) ?? throw new BusinessException("Diese Rechnung gibt es nicht mehr.");
        var payment = invoice.Payments.FirstOrDefault(item => item.Id == paymentId) ?? throw new BusinessException("Diese Zahlung gibt es nicht mehr.");
        if (invoice.Status is not (DocumentStatus.Open or DocumentStatus.Paid))
        {
            throw new BusinessException("Diese Rechnung ist storniert.");
        }

        var changed = invoice with { Payments = [.. invoice.Payments.Where(item => item.Id != paymentId)], Status = DocumentStatus.Open, PaidDate = null };
        var saved = await session.ChangeOneByOneAsync(() => session.Source.ApplyAsync(session.Index, changed,
            new DocumentAction.RemovePayment(paymentId, $"Zahlung {DocumentFormat.Money(payment.Amount)} zurückgenommen"), session.Stopping));
        LibraryService.RaiseChanged();
        return saved;
    }

    /// <summary>The answer to an issued quote: angenommen, abgelehnt, or open again.</summary>
    public static async Task<BillDocument> SetQuoteStatusAsync(Guid id, DocumentStatus status)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        var quote = Find(id) ?? throw new BusinessException("Dieses Angebot gibt es nicht mehr.");
        if (!quote.IsQuote || quote.IsDraft || quote.Status == DocumentStatus.Invoiced)
        {
            throw new BusinessException(quote.Status == DocumentStatus.Invoiced ? "Aus dem Angebot wurde schon eine Rechnung." : "Stelle das Angebot zuerst aus.");
        }

        if (status is not (DocumentStatus.Open or DocumentStatus.Accepted or DocumentStatus.Declined))
        {
            throw new BusinessException("Ein Angebot ist offen, angenommen oder abgelehnt.");
        }

        var text = status switch { DocumentStatus.Accepted => "Angenommen", DocumentStatus.Declined => "Abgelehnt", _ => "Wieder offen" };
        var saved = await session.ChangeOneByOneAsync(() => session.Source.ApplyAsync(session.Index, quote with { Status = status }, new DocumentAction.SetStatus(status, text), session.Stopping));
        LibraryService.RaiseChanged();
        return saved;
    }

    /// <summary>A draft invoice made from an issued quote (once): its recipient, positions and texts; the quote is "In Rechnung".</summary>
    public static async Task<BillDocument> InvoiceQuoteAsync(Guid id)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        var quote = Find(id) ?? throw new BusinessException("Dieses Angebot gibt es nicht mehr.");
        if (!quote.IsQuote || quote.IsDraft)
        {
            throw new BusinessException("Stelle das Angebot zuerst aus.");
        }

        if (quote.Status == DocumentStatus.Invoiced)
        {
            throw new BusinessException("Aus diesem Angebot wurde schon eine Rechnung.");
        }

        var company = session.Index.Company;
        var invoice = New(DocumentType.Invoice, quote.CustomerId) with
        {
            Recipient = quote.Recipient,
            BuyerReference = quote.BuyerReference,
            Lines = quote.Lines,
            QuoteId = quote.Id,
            IntroText = company.InvoiceIntroText,
            Note = $"Aus Angebot {quote.Number}",
        };
        var saved = await session.ChangeOneByOneAsync(() => session.Source.InvoiceQuoteAsync(session.Index, quote, WithTotals(invoice), session.Stopping));
        LibraryService.RaiseChanged();
        return saved;
    }

    public static async Task<BillDocument> MarkSentAsync(Guid id)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        var document = Find(id) ?? throw new BusinessException("Dieses Dokument gibt es nicht mehr.");
        if (document.IsDraft)
        {
            throw new BusinessException("Stelle das Dokument zuerst aus.");
        }

        var saved = await session.ChangeOneByOneAsync(() => session.Source.ApplyAsync(session.Index, document with { SentAt = AppClock.Now }, new DocumentAction.MarkSent("Als versendet vermerkt"), session.Stopping));
        LibraryService.RaiseChanged();
        return saved;
    }

    /// <summary>Deletes a draft (an issued document is never deleted: an invoice is cancelled).</summary>
    public static async Task DeleteDraftAsync(Guid id)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        AccessPolicy.EnsureDeleteAllowed();
        var draft = Find(id) ?? throw new BusinessException("Diesen Entwurf gibt es nicht mehr.");
        if (!draft.IsDraft)
        {
            throw new BusinessException("Ein ausgestelltes Dokument wird nie gelöscht – storniere die Rechnung.");
        }

        await session.ChangeOneByOneAsync(async () =>
        {
            await session.Source.DeleteAsync(session.Index, draft, session.Stopping);
            return true;
        });
        LibraryService.RaiseChanged();
    }

    /// <summary>The PDF of a document: the stored one of an issued document, a fresh one (stamp ENTWURF) of a draft.</summary>
    public static async Task<byte[]> PdfAsync(BillDocument document)
    {
        var session = LibraryService.RequireSession();
        if (!document.IsDraft && await session.Source.ReadPdfAsync(session.Index, document, session.Stopping) is { } stored)
        {
            return stored;
        }

        var logo = await session.Source.ReadLogoAsync(session.Index, session.Stopping);
        var company = session.Index.Company;
        return await Task.Run(() => InvoicePdf.Render(Paper.Of(WithTotals(document), company), company, logo));
    }

    /// <summary>The pages of a document as PNG images for the preview (the paper as the PDF draws it).</summary>
    public static async Task<IReadOnlyList<byte[]>> PreviewAsync(BillDocument document, int dpi = 110)
    {
        var session = LibraryService.RequireSession();
        var logo = await session.Source.ReadLogoAsync(session.Index, session.Stopping);
        var company = session.Index.Company;
        return await Task.Run(() => (IReadOnlyList<byte[]>)[.. InvoicePdf.RenderImages(Paper.Of(WithTotals(document), company), company, logo, dpi)]);
    }

    /// <summary>The e-invoice of an issued invoice as XML (EN 16931, or XRechnung).</summary>
    public static byte[] Xml(BillDocument document, bool xrechnung) => EInvoice.Xml(document, CompanyService.Get(), xrechnung);

    /// <summary>The name of the PDF of a document as a person saves it ("RE-2026-0001 Beispiel GmbH.pdf").</summary>
    public static string FileNameOf(BillDocument document, string extension) =>
        LibraryLayout.SafeName(document.Number.Length > 0 ? $"{document.Number} {document.Recipient.Name}" : $"{document.Title} Entwurf {document.Recipient.Name}", document.Id) + extension;

    // ---- Rules -----------------------------------------------------------------------------------------------------

    /// <summary>The totals from the positions (tax once per rate) – stored in the file, worked out again at every save.</summary>
    public static BillDocument WithTotals(BillDocument document)
    {
        var totals = document.Totals();
        return document with { NetTotal = totals.Net, TaxTotal = totals.Tax, GrossTotal = totals.Gross };
    }

    private static BillDocument Cleaned(BillDocument draft, Company company)
    {
        if (draft.Title.Trim().Length > 120)
        {
            throw new BusinessException("Der Titel ist zu lang (höchstens 120 Zeichen).", nameof(BillDocument.Title));
        }

        if (draft.PaymentTermDays is < 0 or > 365)
        {
            throw new BusinessException("Das Zahlungsziel liegt zwischen 0 und 365 Tagen.", nameof(BillDocument.PaymentTermDays));
        }

        if (draft.ServiceFrom is { } from && draft.ServiceTo is { } to && to < from)
        {
            throw new BusinessException("Der Leistungszeitraum endet vor seinem Beginn.", nameof(BillDocument.ServiceTo));
        }

        if (draft.Lines.Count > 500)
        {
            throw new BusinessException("Ein Dokument hat höchstens 500 Positionen.");
        }

        if (draft.Lines.Any(line => line.TaxRate is < 0 or > 100))
        {
            throw new BusinessException("Ein Steuersatz liegt zwischen 0 und 100 %.");
        }

        var customer = draft.CustomerId is { } id ? CustomerService.Find(id) : null;
        var recipient = draft.Recipient.Name.Trim().Length == 0 && customer is not null ? customer.ToRecipient() : draft.Recipient;
        var cleaned = draft with
        {
            Title = draft.Title.Trim().Length == 0 ? (draft.IsQuote ? "Angebot" : "Rechnung") : draft.Title.Trim(),
            Recipient = recipient with { CustomerNumber = customer?.Number ?? recipient.CustomerNumber },
            CustomerId = customer?.Id,
            TaxExempt = company.SmallBusiness,
            DueDate = draft.IsQuote ? null : InvoiceMath.DueDate(draft.Date, draft.PaymentTermDays),
            Lines = [.. draft.Lines.Select(line => line with
            {
                Name = line.Name.Trim(),
                Description = line.Description.Trim(),
                Unit = line.Unit.Trim(),
                UnitPrice = Math.Round(line.UnitPrice, 4),
                Quantity = Math.Round(line.Quantity, 3),
                TaxRate = company.SmallBusiness ? 0m : line.TaxRate,
            })],
        };
        return WithTotals(cleaned);
    }

    /// <summary>The PDF of an issued document: an invoice (and a cancellation) as a ZUGFeRD PDF/A-3 with the XML inside, unless switched off or it fails.</summary>
    internal static byte[] RenderIssued(BillDocument document, Company company, LogoImage? logo)
    {
        var paper = Paper.Of(document, company);
        if (document.IsQuote || !company.ZugferdPdf)
        {
            return InvoicePdf.Render(paper, company, logo);
        }

        try
        {
            return EInvoice.Embed(InvoicePdf.Render(paper, company, logo, pdfA: true), EInvoice.Xml(document, company));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not BusinessException)
        {
            Log.Warning($"E-invoice of {document.Number} failed, a plain PDF instead: {ex.Message}");
            return InvoicePdf.Render(paper, company, logo);
        }
    }
}
