using System.Globalization;
using Avalonia.Controls;
using ThixBill.Core.Billing;
using ThixBill.Core.Business;
using ThixBill.Core.Infrastructure;
using ThixBill.Core.Models;

namespace ThixBill.Controls;

/// <summary>Money, dates and states of records as the pages show them (German, like the documents).</summary>
public static class BillCells
{
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    public static string Money(decimal amount) => amount.ToString("N2", German) + " €";

    public static string Date(DateOnly? date) => date?.ToString("dd.MM.yyyy", German) ?? "–";

    /// <summary>An amount for a field: "1.200,00".</summary>
    public static string Edit(decimal amount, int decimals = 2) => Amount.Edit(amount, decimals);

    /// <summary>Reads an amount typed in a field ("1.200,50", "12.5"); null when it is not one.</summary>
    public static decimal? Parse(string? text) => Amount.TryParse(text, out var value) ? value : null;

    public static DateOnly? ParseDate(string? text) =>
        DateOnly.TryParseExact((text ?? "").Trim(), ["dd.MM.yyyy", "d.M.yyyy", "yyyy-MM-dd", "d.M.yy"], German, DateTimeStyles.None, out var date) ? date : null;

    public static string Title(BillDocument document) => document.Number.Length > 0 ? document.Number : "Entwurf";

    public static (string Text, string Icon, Tone Tone) StateOf(BillDocument document) => document.Status switch
    {
        DocumentStatus.Draft => ("Entwurf", "edit", Tone.Muted),
        DocumentStatus.Open when document.Type == DocumentType.Cancellation => ("Storno", "x-circle", Tone.Muted),
        DocumentStatus.Open when document.IsQuote => ("Offen", "clock", Tone.Accent),
        DocumentStatus.Open when document.IsOverdue(AppClock.Today) => ("Überfällig", "alert", Tone.Danger),
        DocumentStatus.Open when document.PaidAmount > 0 => ("Teilweise bezahlt", "clock", Tone.Warning),
        DocumentStatus.Open => ("Offen", "clock", Tone.Accent),
        DocumentStatus.Paid => ("Bezahlt", "check-circle", Tone.Success),
        DocumentStatus.Cancelled => ("Storniert", "x-circle", Tone.Muted),
        DocumentStatus.Accepted => ("Angenommen", "check-circle", Tone.Success),
        DocumentStatus.Declined => ("Abgelehnt", "x-circle", Tone.Danger),
        DocumentStatus.Invoiced => ("In Rechnung", "file-text", Tone.Success),
        _ => (ReportService.StatusText(document), "info", Tone.Muted),
    };

    public static StatePill Pill(BillDocument document)
    {
        var (text, icon, tone) = StateOf(document);
        return new StatePill(text, icon, tone);
    }

    public static StatePill Pill(Expense expense) => expense.NeedsReview
        ? new StatePill("Prüfen", "alert", Tone.Warning)
        : expense.Status == ExpenseStatus.Paid ? new StatePill("Bezahlt", "check-circle", Tone.Success) : new StatePill("Offen", "clock", Tone.Accent);

    public static StatePill Pill(RecurringInvoice series) => series.LastError.Length > 0
        ? new StatePill("Fehler", "alert", Tone.Danger)
        : series.Status switch
        {
            RecurringStatus.Active => new StatePill("Aktiv", "play", Tone.Success),
            RecurringStatus.Paused => new StatePill("Pausiert", "pause", Tone.Warning),
            _ => new StatePill("Beendet", "stop", Tone.Muted),
        };

    /// <summary>A text cell with an amount, right aligned in its column.</summary>
    public static TextBlock MoneyCell(decimal amount, bool isStrong = false) => DataTable<object>.TextCell(Money(amount), isStrong: isStrong);

    public static string IntervalText(RecurrenceInterval interval) => interval switch
    {
        RecurrenceInterval.Weekly => "Wöchentlich",
        RecurrenceInterval.Monthly => "Monatlich",
        RecurrenceInterval.Quarterly => "Vierteljährlich",
        RecurrenceInterval.HalfYearly => "Halbjährlich",
        _ => "Jährlich",
    };
}
