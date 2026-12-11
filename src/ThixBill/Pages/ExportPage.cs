using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixBill.Controls;
using ThixBill.Core.Business;
using ThixBill.Core.Infrastructure;
using ThixBill.Dialogs;

namespace ThixBill.Pages;

/// <summary>
/// The export for the tax advisor: one year as a ZIP with Rechnungen.csv, Ausgaben.csv, Übersicht.csv (German Excel) and the PDFs and receipts – and the
/// figures of that year beside it.
/// </summary>
public sealed class ExportPage : UserControl
{
    private readonly PageFrame _frame = new("Export", "Ein Jahr für die Steuerberatung: Listen als CSV (Excel) und alle Rechnungs-PDFs und Belege in einer ZIP-Datei.");
    private readonly ComboBox _year = new() { MinWidth = 140 };
    private readonly StatTile _revenue = new("chart-column", "Umsatz netto", isCompact: true);
    private readonly StatTile _expenses = new("currency", "Ausgaben", Tone.Muted, isCompact: true);
    private readonly StatTile _result = new("sum", "Ergebnis", Tone.Success, isCompact: true);
    private readonly TextBlock _contents = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _export = Ui.Button("export", "Jahr exportieren …", "MatButton.Primary");
    private readonly Button _invoicesCsv = Ui.Button("table", "Nur Rechnungen (CSV) …");
    private readonly Button _expensesCsv = Ui.Button("table", "Nur Ausgaben (CSV) …");
    private IReadOnlyList<int> _years = [];

    public ExportPage()
    {
        AutomationProperties.SetName(_year, "Jahr");
        _year.SelectionChanged += (_, _) => ShowYear();
        _contents.Themed("MatText.Muted");
        var tiles = new UniformGrid { Columns = 3, Children = { Spaced(_revenue), Spaced(_expenses), Spaced(_result) } };
        var body = new StackPanel
        {
            Spacing = 16,
            Children =
            {
                new MatFormField { Label = "Jahr", Content = _year, HorizontalAlignment = HorizontalAlignment.Left },
                tiles,
                Ui.Card(new StackPanel { Spacing = 8, Children = { new TextBlock { Text = "In der ZIP-Datei", FontWeight = FontWeight.SemiBold }, _contents } }),
            },
        };
        _export.Click += async (_, _) => await ExportAsync();
        _invoicesCsv.Click += async (_, _) => await CsvAsync("Rechnungen", year => ReportService.InvoicesCsv(DocumentService.List(false, year: year).Where(document => !document.IsDraft).OrderBy(document => document.Number, StringComparer.Ordinal)));
        _expensesCsv.Click += async (_, _) => await CsvAsync("Ausgaben", year => ReportService.ExpensesCsv(ExpenseService.List(year).OrderBy(expense => expense.Date)));
        _frame.Body = PageFrame.FormBody(body, 900);
        _frame.SetFooter(new ActionBar { Children = { _export, _invoicesCsv, _expensesCsv } });
        Content = _frame;
        Ui.WhileShown(this, () => LibraryService.Changed += OnChanged, () => LibraryService.Changed -= OnChanged, Refresh);
    }

    public void ShowMessage(string message, InfoSeverity severity) => _frame.Message.Show(message, severity);

    public void Refresh()
    {
        var years = DocumentService.Years();
        if (!years.SequenceEqual(_years))
        {
            _years = years;
            _year.ItemsSource = years.Select(year => year.ToString(CultureInfo.InvariantCulture)).ToList();
            _year.SelectedIndex = years.Count == 0 ? -1 : years.Contains(AppClock.Today.Year - 1) && AppClock.Today.Month <= 6 ? years.ToList().IndexOf(AppClock.Today.Year - 1) : 0;
        }

        ShowYear();
    }

    private int? Year => _year.SelectedIndex >= 0 && _year.SelectedIndex < _years.Count ? _years[_year.SelectedIndex] : null;

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);

    private void ShowYear()
    {
        var has = Year is not null;
        _export.IsEnabled = _invoicesCsv.IsEnabled = _expensesCsv.IsEnabled = has;
        if (Year is not { } year)
        {
            _contents.Text = "Noch keine Rechnungen oder Ausgaben.";
            return;
        }

        var overview = ReportService.OverviewOf(year);
        _revenue.Show(BillCells.Money(overview.Revenue));
        _expenses.Show(BillCells.Money(overview.Expenses));
        _result.Show(BillCells.Money(overview.Revenue - overview.Expenses));
        var invoices = DocumentService.List(false, year: year).Count(document => !document.IsDraft);
        var expenses = ExpenseService.List(year);
        _contents.Text = $"Rechnungen.csv mit {invoices} {(invoices == 1 ? "Rechnung" : "Rechnungen")} und ihre PDFs · Ausgaben.csv mit {expenses.Count} {(expenses.Count == 1 ? "Ausgabe" : "Ausgaben")} " +
                         $"und {expenses.Sum(expense => expense.Receipts.Count)} Belegen · Übersicht.csv mit Umsatz, Ausgaben und Ergebnis je Monat.";
    }

    private async Task ExportAsync()
    {
        if (Year is not { } year)
        {
            return;
        }

        var file = await FilePicker.SaveAsync(this, "Export speichern", $"{AppInfo.DisplayName} {LibraryService.Current?.Name} {year}.zip", "ZIP-Datei", ".zip", SettingsService.Get().ExportFolder);
        if (file is null)
        {
            return;
        }

        _export.IsEnabled = false;
        var count = 0;
        await PageActions.RunAsync(_frame.Message, async () =>
        {
            count = await ReportService.ExportYearAsync(year, file);
            SettingsService.Remember(settings => settings with { ExportFolder = Path.GetDirectoryName(file) ?? "" });
        });
        _export.IsEnabled = true;
        if (count >= 0 && File.Exists(file))
        {
            _frame.Message.Show($"Exportiert: {Path.GetFileName(file)} mit {count} Dateien.", InfoSeverity.Success);
        }
    }

    private async Task CsvAsync(string name, Func<int, string> csv)
    {
        if (Year is not { } year)
        {
            return;
        }

        var file = await FilePicker.SaveAsync(this, $"{name} speichern", $"{name} {year}.csv", "CSV (Excel)", ".csv", SettingsService.Get().ExportFolder);
        if (file is not null)
        {
            await PageActions.RunAsync(_frame.Message, () => File.WriteAllTextAsync(file, csv(year), new System.Text.UTF8Encoding(true)), $"Gespeichert: {Path.GetFileName(file)}");
        }
    }

    private static Control Spaced(Control tile)
    {
        tile.Margin = new Thickness(0, 0, 12, 0);
        return tile;
    }
}
