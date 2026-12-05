using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixBill.Controls;
using ThixBill.Core.Business;
using ThixBill.Core.Infrastructure;
using ThixBill.Core.Models;

namespace ThixBill.Pages;

/// <summary>
/// The start page: what waits (open and overdue invoices, drafts, quotes, receipts to check, series due), the year in figures (revenue and expenses per month
/// on one axis, a legend and a tooltip per bar), the overdue invoices and what was issued last. Quick actions in one row.
/// </summary>
public sealed class OverviewPage : UserControl
{
    private readonly PageFrame _frame = new("Übersicht");
    private readonly StatTile _revenue = new("chart-column", "Umsatz netto");
    private readonly StatTile _open = new("clock", "Offen", Tone.Accent);
    private readonly StatTile _overdue = new("alert", "Überfällig", Tone.Danger);
    private readonly StatTile _expenses = new("currency", "Ausgaben", Tone.Muted);
    private readonly ComboBox _year = new() { MinWidth = 120 };
    private readonly Grid _chart = new() { Height = 200 };
    private readonly StackPanel _todo = new() { Spacing = 6 };
    private readonly DataTable<BillDocument> _overdueList = new("Überfällige Rechnungen");
    private readonly DataTable<BillDocument> _recent = new("Zuletzt ausgestellt");
    private readonly Button _newInvoice = Ui.Button("file-text", "Neue Rechnung", "MatButton.Primary");
    private readonly Button _newQuote = Ui.Button("file", "Neues Angebot");
    private readonly Button _newExpense = Ui.Button("currency", "Ausgabe erfassen");
    private readonly Button _company = Ui.Button("briefcase", "Firmendaten");
    private IReadOnlyList<int> _years = [];

    public OverviewPage()
    {
        AutomationProperties.SetName(_year, "Jahr");
        _year.SelectionChanged += (_, _) => Refresh();
        _frame.AddHeaderButton(_year);
        foreach (var table in new[] { _overdueList, _recent })
        {
            table
                .AddColumn("Nummer", "150", document => DataTable<BillDocument>.TextCell(BillCells.Title(document), isStrong: true))
                .AddColumn("Kunde", "2*", document => DataTable<BillDocument>.TextCell(document.Recipient.Name))
                .AddColumn(table == _overdueList ? "Fällig" : "Datum", "110", document => DataTable<BillDocument>.TextCell(BillCells.Date(table == _overdueList ? document.DueDate : document.Date), "Mat.TextMuted"))
                .AddColumn("Betrag", "120", document => DataTable<BillDocument>.TextCell(BillCells.Money(table == _overdueList ? document.OpenAmount : document.GrossTotal)), alignRight: true);
            table.MinHeight = 120;
            table.ItemActivated += (_, document) => Ui.MainOf(this)?.ShowDocumentForm(document.Id, null, null);
        }

        _overdueList.EmptyText = "Nichts ist überfällig.";
        _recent.EmptyText = "Noch nichts ausgestellt.";
        _newInvoice.Click += (_, _) => Ui.MainOf(this)?.ShowDocumentForm(null, DocumentType.Invoice, null);
        _newQuote.Click += (_, _) => Ui.MainOf(this)?.ShowDocumentForm(null, DocumentType.Quote, null);
        _newExpense.Click += (_, _) => Ui.MainOf(this)?.ShowExpenseForm(null);
        _company.Click += (_, _) => Ui.MainOf(this)?.ShowCompany();

        var tiles = new UniformGrid { Columns = 4, Children = { Spaced(_revenue), Spaced(_open), Spaced(_overdue), Spaced(_expenses) } };
        var chartCard = Ui.Card(new StackPanel
        {
            Spacing = 10,
            Children = { Heading("Umsatz und Ausgaben je Monat"), Legend(), _chart },
        });
        var lists = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,16,*"),
            Children =
            {
                Ui.Card(new StackPanel { Spacing = 8, Children = { Heading("Überfällig"), _overdueList } }),
                Ui.Cell(Ui.Card(new StackPanel { Spacing = 8, Children = { Heading("Zuletzt ausgestellt"), _recent } }), 0, 2),
            },
        };
        var body = new StackPanel
        {
            Spacing = 16,
            Margin = new Thickness(0, 0, 0, 16),
            Children = { tiles, Ui.Card(new StackPanel { Spacing = 8, Children = { Heading("Zu tun"), _todo } }), chartCard, lists },
        };
        _frame.Body = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        _frame.SetFooter(new ActionBar { Children = { _newInvoice, _newQuote, _newExpense, _company } });
        Content = _frame;
        Ui.WhileShown(this, () => LibraryService.Changed += OnChanged, () => LibraryService.Changed -= OnChanged, Refresh);
    }

    public void ShowMessage(string message, InfoSeverity severity) => _frame.Message.Show(message, severity);

    public void Refresh()
    {
        var years = DocumentService.Years().Append(AppClock.Today.Year).Distinct().OrderDescending().ToList();
        if (!years.SequenceEqual(_years))
        {
            var chosen = Year;
            _years = years;
            _year.ItemsSource = years.Select(year => year.ToString(CultureInfo.InvariantCulture)).ToList();
            _year.SelectedIndex = Math.Max(0, years.IndexOf(chosen));
            return; // the selection draws again
        }

        var overview = ReportService.OverviewOf(Year);
        var company = CompanyService.Get();
        _frame.Subtitle = LibraryService.Current is { } library ? $"{(company.Name.Length > 0 ? company.Name : library.Name)} · {Year}" : "Keine Bibliothek geöffnet";
        _revenue.Show(BillCells.Money(overview.Revenue), $"im Jahr {Year}");
        _open.Show(BillCells.Money(overview.OpenAmount), overview.OpenCount == 1 ? "1 Rechnung" : $"{overview.OpenCount} Rechnungen");
        _overdue.Show(BillCells.Money(overview.OverdueAmount), overview.OverdueCount == 1 ? "1 Rechnung" : $"{overview.OverdueCount} Rechnungen");
        _expenses.Show(BillCells.Money(overview.Expenses), company.SmallBusiness ? "brutto" : "netto");
        ShowTodo(overview, company);
        DrawChart(overview);
        _overdueList.SetItems(overview.Overdue, document => document.Id, selectFirst: false);
        _recent.SetItems(overview.Recent, document => document.Id, selectFirst: false);
        var writable = LibraryService.CanWrite;
        _newInvoice.IsEnabled = _newQuote.IsEnabled = _newExpense.IsEnabled = writable;
    }

    private int Year => _year.SelectedIndex >= 0 && _year.SelectedIndex < _years.Count ? _years[_year.SelectedIndex] : AppClock.Today.Year;

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);

    private void ShowTodo(Overview overview, Company company)
    {
        _todo.Children.Clear();
        if (LibraryService.Current is null)
        {
            _todo.Children.Add(TodoRow("database", "Lege eine Bibliothek an – einen Ordner, eine Freigabe der NAS, die ThixCloud oder MatBill.", "Bibliothek anlegen", () => Ui.MainOf(this)?.ShowLibraryForm(null)));
            return;
        }

        if (company.Missing.Count > 0 && !LibraryService.IsServer)
        {
            _todo.Children.Add(TodoRow("briefcase", $"In den Firmendaten fehlt noch: {string.Join(", ", company.Missing)}.", "Firmendaten", () => Ui.MainOf(this)?.ShowCompany()));
        }

        if (overview.OverdueCount > 0)
        {
            _todo.Children.Add(TodoRow("alert", $"{overview.OverdueCount} {(overview.OverdueCount == 1 ? "Rechnung ist" : "Rechnungen sind")} überfällig ({BillCells.Money(overview.OverdueAmount)}).", "Ansehen", () => Ui.MainOf(this)?.ShowDocuments(false, DocumentFilter.Overdue)));
        }

        if (overview.DraftCount > 0)
        {
            _todo.Children.Add(TodoRow("edit", $"{overview.DraftCount} {(overview.DraftCount == 1 ? "Entwurf wartet" : "Entwürfe warten")} aufs Ausstellen.", "Ansehen", () => Ui.MainOf(this)?.ShowDocuments(false, DocumentFilter.Drafts)));
        }

        if (overview.OpenQuoteCount > 0)
        {
            _todo.Children.Add(TodoRow("file", $"{overview.OpenQuoteCount} {(overview.OpenQuoteCount == 1 ? "Angebot wartet" : "Angebote warten")} auf eine Antwort ({BillCells.Money(overview.OpenQuoteAmount)}).", "Ansehen", () => Ui.MainOf(this)?.ShowDocuments(true, DocumentFilter.Open)));
        }

        if (overview.ReviewCount > 0)
        {
            _todo.Children.Add(TodoRow("paperclip", $"{overview.ReviewCount} {(overview.ReviewCount == 1 ? "Ausgabe" : "Ausgaben")} aus Belegen {(overview.ReviewCount == 1 ? "ist" : "sind")} noch zu prüfen.", "Ansehen", () => Ui.MainOf(this)?.ShowExpenses(null)));
        }

        if (overview.DueSeriesCount > 0)
        {
            _todo.Children.Add(TodoRow("refresh", $"{overview.DueSeriesCount} {(overview.DueSeriesCount == 1 ? "Serie wird" : "Serien werden")} in den nächsten 7 Tagen fällig.", "Serien", () => Ui.MainOf(this)?.ShowRecurring()));
        }

        if (_todo.Children.Count == 0)
        {
            _todo.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { new MatIcon { Icon = "check-circle", Size = 16 }.Use(MatIcon.ForegroundProperty, "Mat.SuccessText"), Ui.Text("Alles erledigt.", "MatText.Muted") },
            });
        }
    }

    /// <summary>Two bars per month on one axis (revenue in the accent, expenses in the faint ink), a value line at the top, a tooltip per bar.</summary>
    private void DrawChart(Overview overview)
    {
        _chart.Children.Clear();
        _chart.ColumnDefinitions.Clear();
        _chart.RowDefinitions = new RowDefinitions("*,Auto");
        var highest = Math.Max(1m, overview.Months.Max(month => Math.Max(month.Revenue, month.Expenses)));
        const double barHeight = 170;
        var german = CultureInfo.GetCultureInfo("de-DE");
        for (var index = 0; index < 12; index++)
        {
            _chart.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            var month = overview.Months[index];
            var name = german.DateTimeFormat.GetAbbreviatedMonthName(month.Month).TrimEnd('.');
            var bars = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom };
            bars.Children.Add(Bar(month.Revenue, highest, barHeight, "Mat.Accent", $"{name}: Umsatz {BillCells.Money(month.Revenue)}"));
            bars.Children.Add(Bar(month.Expenses, highest, barHeight, "Mat.TextFaint", $"{name}: Ausgaben {BillCells.Money(month.Expenses)}"));
            _chart.Children.Add(Ui.Cell(bars, 0, index));
            var label = new TextBlock { Text = name, FontSize = MatTokens.Type.FsXs, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) }.Themed("MatText.Muted");
            _chart.Children.Add(Ui.Cell(label, 1, index));
        }

        var baseline = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Bottom }.Use(Border.BackgroundProperty, "Mat.Border");
        Grid.SetColumnSpan(baseline, 12);
        _chart.Children.Add(baseline);
        AutomationProperties.SetName(_chart, $"Umsatz {BillCells.Money(overview.Revenue)}, Ausgaben {BillCells.Money(overview.Expenses)} im Jahr {overview.Year}");
    }

    private static Control Bar(decimal value, decimal highest, double maxHeight, string brush, string tip)
    {
        var height = value <= 0 ? 0 : Math.Max(3, (double)(value / highest) * maxHeight);
        var bar = new Border { Width = 14, Height = height, CornerRadius = new CornerRadius(4, 4, 0, 0), VerticalAlignment = VerticalAlignment.Bottom }.Use(Border.BackgroundProperty, brush);

        // the hit target is the whole column of the bar, not only the bar
        var target = new Panel { Width = 16, Height = maxHeight, Background = Brushes.Transparent, Children = { bar } };
        ToolTip.SetTip(target, tip);
        ToolTip.SetShowDelay(target, 100);
        return target;
    }

    private static Control Legend()
    {
        static Control Entry(string brush, string text) => new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { new Rectangle { Width = 10, Height = 10, RadiusX = 2, RadiusY = 2, VerticalAlignment = VerticalAlignment.Center }.Use(Shape.FillProperty, brush), Ui.Text(text, "MatText.Muted", MatTokens.Type.FsSm) },
        };

        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, Children = { Entry("Mat.Accent", "Umsatz netto"), Entry("Mat.TextFaint", "Ausgaben") } };
    }

    private Control TodoRow(string icon, string text, string action, Action go)
    {
        var button = Ui.Button("chevron-right", action);
        button.Click += (_, _) => go();
        var label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        var symbol = new MatIcon { Icon = icon, Size = 16, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        return new DockPanel { Children = { Ui.Docked(symbol, Dock.Left), Ui.Docked(button, Dock.Right), label } };
    }

    private static TextBlock Heading(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, FontSize = MatTokens.Type.FsMd };

    private static Control Spaced(Control tile)
    {
        tile.Margin = new Thickness(0, 0, 12, 0);
        return tile;
    }
}
