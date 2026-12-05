using ThixBill.Core.Billing;
using ThixBill.Core.Infrastructure;
using ThixBill.Core.Models;

namespace ThixBill.Core.Business;

/// <summary>What a run of the series did.</summary>
public sealed record RecurringRunResult(int Created, int Issued, IReadOnlyList<string> Problems);

/// <summary>
/// Series: the templates of invoices that come again (monthly maintenance, a yearly licence). While ThixBill runs, every due date of an active series becomes an
/// invoice – a draft for a look, or issued at once. Several computers of one library never make the same invoice twice: the run of a date is taken
/// exclusively (<c>.thixbill/numbers/serien</c>). A MatBill library runs its series on the server; ThixBill only edits them.
/// </summary>
public static class RecurringService
{
    private static readonly SemaphoreSlim RunGate = new(1, 1);

    public static IReadOnlyList<RecurringInvoice> List() =>
        LibraryService.Session is { } session ? [.. session.Index.All<RecurringInvoice>().OrderBy(series => series.Status).ThenBy(series => series.NextRunDate ?? DateOnly.MaxValue).ThenBy(series => series.Name, StringComparer.CurrentCultureIgnoreCase)] : [];

    public static RecurringInvoice? Find(Guid id) => LibraryService.Session?.Index.Find<RecurringInvoice>(id);

    /// <summary>The invoices a series made (newest first).</summary>
    public static IReadOnlyList<BillDocument> InvoicesOf(Guid id) =>
        LibraryService.Session is { } session ? [.. session.Index.All<BillDocument>().Where(document => document.RecurringId == id).OrderByDescending(document => document.RecurringDate)] : [];

    /// <summary>The next dates of a series (for the form).</summary>
    public static IReadOnlyList<DateOnly> Upcoming(RecurringInvoice series, int count = 5) =>
        series.Status == RecurringStatus.Active && series.NextRunDate is { } next ? Recurrence.Upcoming(series.StartDate, series.Interval, next, count, series.EndDate) : [];

    public static RecurringInvoice New(Guid? customerId = null)
    {
        var company = CompanyService.Get();
        var customer = customerId is { } id ? CustomerService.Find(id) : null;
        var start = AppClock.Today.AddDays(1);
        return new RecurringInvoice
        {
            Name = customer is null ? "" : $"Monatlich {customer.Name}",
            CustomerId = customer?.Id,
            Recipient = customer?.ToRecipient() ?? new Recipient(),
            StartDate = start,
            NextRunDate = start,
            PaymentTermDays = customer?.PaymentTermDays ?? company.PaymentTermDays,
            IntroText = company.InvoiceIntroText,
            Terms = company.InvoiceTerms,
            ClosingText = company.InvoiceClosingText,
            Lines = [new DocumentLine { TaxRate = company.SmallBusiness ? 0m : company.DefaultTaxRate }],
        };
    }

    public static async Task<RecurringInvoice> SaveAsync(RecurringInvoice series)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        if (series.Name.Trim().Length == 0)
        {
            throw new BusinessException("Gib der Serie einen Namen, z. B. „Wartung Beispiel GmbH“.", nameof(RecurringInvoice.Name));
        }

        var customer = series.CustomerId is { } id ? CustomerService.Find(id) : null;
        if (customer is null && series.Recipient.Name.Trim().Length == 0)
        {
            throw new BusinessException("Wähle den Kunden der Serie.", nameof(RecurringInvoice.CustomerId));
        }

        if (series.EndDate is { } end && end < series.StartDate)
        {
            throw new BusinessException("Die Serie endet vor ihrem Beginn.", nameof(RecurringInvoice.EndDate));
        }

        if (!series.Lines.Any(line => line.Name.Trim().Length > 0))
        {
            throw new BusinessException("Die Serie braucht mindestens eine Position mit einer Bezeichnung.");
        }

        if (series.PaymentTermDays is < 0 or > 365)
        {
            throw new BusinessException("Das Zahlungsziel liegt zwischen 0 und 365 Tagen.", nameof(RecurringInvoice.PaymentTermDays));
        }

        var old = Find(series.Id);
        var next = series.Status == RecurringStatus.Ended ? null : NextDate(series, old);
        var cleaned = series with
        {
            Name = series.Name.Trim(),
            Recipient = customer?.ToRecipient() ?? series.Recipient,
            NextRunDate = next,
            Status = next is null ? RecurringStatus.Ended : series.Status,
            Lines = [.. series.Lines.Where(line => line.Name.Trim().Length > 0).Select(line => line with { Name = line.Name.Trim() })],
        };
        var saved = await session.ChangeOneByOneAsync(() => session.Source.SaveAsync(session.Index, cleaned, series.Revision, series.Revision == 0 ? "Serie angelegt" : "Serie geändert", session.Stopping));
        LibraryService.RaiseChanged();
        return saved;
    }

    public static async Task DeleteAsync(Guid id)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        AccessPolicy.EnsureDeleteAllowed();
        var series = Find(id) ?? throw new BusinessException("Diese Serie gibt es nicht mehr.");
        await session.ChangeOneByOneAsync(async () =>
        {
            await session.Source.DeleteAsync(session.Index, series, session.Stopping);
            return true;
        });
        LibraryService.RaiseChanged();
    }

    /// <summary>
    /// Makes the invoices of every due date of the active series (a folder library; at start and every hour while the library is open). A date another
    /// computer took is left to it; a series that fails keeps its date and says why (<see cref="RecurringInvoice.LastError"/>).
    /// </summary>
    public static async Task<RecurringRunResult> RunDueAsync(CancellationToken cancellationToken = default)
    {
        var session = LibraryService.Session;
        if (session is null || session.Source.IsServer || !session.Source.CanWrite)
        {
            return new RecurringRunResult(0, 0, []);
        }

        if (!await RunGate.WaitAsync(0, cancellationToken))
        {
            return new RecurringRunResult(0, 0, []);
        }

        int created = 0, issued = 0;
        var problems = new List<string>();
        try
        {
            var today = AppClock.Today;
            foreach (var series in session.Index.All<RecurringInvoice>().Where(series => series.Status == RecurringStatus.Active && series.NextRunDate is { } next && next <= today).ToList())
            {
                var current = series;
                while (current.Status == RecurringStatus.Active && current.NextRunDate is { } date && date <= today)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        var made = session.Index.All<BillDocument>().Any(document => document.RecurringId == current.Id && document.RecurringDate == date);
                        if (!made && await session.Source.TryClaimRunAsync(current.Id, date, cancellationToken))
                        {
                            var draft = await DocumentService.SaveDraftAsync(InvoiceOf(current, date));
                            created++;
                            if (current.IssueAutomatically)
                            {
                                await DocumentService.IssueAsync(draft.Id);
                                issued++;
                            }
                        }

                        var after = Recurrence.After(current.StartDate, current.Interval, date);
                        var ended = current.EndDate is { } end && after > end;
                        current = await session.Source.SaveAsync(session.Index, current with
                        {
                            NextRunDate = ended ? null : after,
                            Status = ended ? RecurringStatus.Ended : RecurringStatus.Active,
                            CreatedCount = current.CreatedCount + (made ? 0 : 1),
                            LastRunAt = AppClock.Now,
                            LastError = "",
                        }, current.Revision, $"Rechnung zum {date:dd.MM.yyyy}", cancellationToken);
                    }
                    catch (BusinessException ex)
                    {
                        problems.Add($"{current.Name}: {ex.Message}");
                        await RememberProblemAsync(session, current, ex.Message, cancellationToken);
                        break;
                    }
                }
            }
        }
        finally
        {
            RunGate.Release();
        }

        if (created > 0)
        {
            LibraryService.RaiseChanged();
        }

        return new RecurringRunResult(created, issued, problems);
    }

    /// <summary>The invoice of a date of a series: the template with the period it covers.</summary>
    public static BillDocument InvoiceOf(RecurringInvoice series, DateOnly date)
    {
        var (from, to) = Recurrence.Period(series.StartDate, series.Interval, date);
        return new BillDocument
        {
            Type = DocumentType.Invoice,
            Title = series.Title,
            Date = date,
            CustomerId = series.CustomerId,
            Recipient = series.CustomerId is { } id && CustomerService.Find(id) is { } customer ? customer.ToRecipient() : series.Recipient,
            ServiceFrom = series.StatePeriod ? from : date,
            ServiceTo = series.StatePeriod ? to : null,
            PaymentTermDays = series.PaymentTermDays,
            IntroText = series.IntroText,
            Terms = series.Terms,
            ClosingText = series.ClosingText,
            Lines = series.Lines,
            RecurringId = series.Id,
            RecurringDate = date,
            Note = $"Aus der Serie „{series.Name}“",
        };
    }

    private static DateOnly? NextDate(RecurringInvoice series, RecurringInvoice? old)
    {
        // a changed start or interval counts again from the start; else the series goes on where it was
        var from = old is not null && old.StartDate == series.StartDate && old.Interval == series.Interval && old.NextRunDate is { } next ? next : series.StartDate;
        if (series.Status == RecurringStatus.Active && old?.Status == RecurringStatus.Paused)
        {
            from = AppClock.Today > from ? AppClock.Today : from;
        }

        var date = Recurrence.OnOrAfter(series.StartDate, series.Interval, from);
        return series.EndDate is { } end && date > end ? null : date;
    }

    private static async Task RememberProblemAsync(LibrarySession session, RecurringInvoice series, string message, CancellationToken cancellationToken)
    {
        try
        {
            if (session.Index.Find<RecurringInvoice>(series.Id) is { } current)
            {
                await session.Source.SaveAsync(session.Index, current with { LastError = message, LastRunAt = AppClock.Now }, current.Revision, $"Fehler: {message}", cancellationToken);
            }
        }
        catch (BusinessException)
        {
            // another computer changed the series meanwhile: it says its own state
        }
    }
}
