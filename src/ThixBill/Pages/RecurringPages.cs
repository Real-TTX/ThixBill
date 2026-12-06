using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixBill.Controls;
using ThixBill.Core.Billing;
using ThixBill.Core.Business;
using ThixBill.Core.Models;
using ThixBill.Dialogs;

namespace ThixBill.Pages;

/// <summary>The series: the templates of invoices that come again. Neu, Bearbeiten, "Fällige jetzt erstellen" and – apart – Löschen.</summary>
public sealed class RecurringPage : UserControl
{
    private readonly PageFrame _frame = new("Serien", "Rechnungen, die wiederkommen: monatliche Wartung, jährliche Lizenz. Solange ThixBill läuft, wird aus jedem fälligen Termin eine Rechnung – auf mehreren Computern nie doppelt.");
    private readonly EntryList<RecurringInvoice> _list;
    private readonly Button _new = Ui.Button("plus", "Neue Serie", "MatButton.Primary");
    private readonly Button _edit = Ui.Button("edit", "Bearbeiten");
    private readonly Button _run = Ui.Button("play", "Fällige jetzt erstellen");
    private readonly Button _delete = Ui.Button("trash", "Löschen", "MatButton.Danger");

    public RecurringPage()
    {
        _list = new EntryList<RecurringInvoice>("Serien suchen", "Serien", RecurringService.List, (series, search) =>
            EntryList<RecurringInvoice>.Has(series.Name, search) || EntryList<RecurringInvoice>.Has(series.Recipient.Name, search), series => series.Id);
        var state = _list.Toolbar.AddChoice("Zustand", ["Alle Zustände", "Aktiv", "Pausiert", "Beendet"], 160);
        var sort = _list.Toolbar.AddChoice("Sortierung", ["Nächster Termin", "Name", "Betrag"], 160);
        _list.Arrange = entries =>
        {
            var shown = entries.Where(series => state.SelectedIndex == 0 || (int)series.Status == state.SelectedIndex - 1);
            return sort.SelectedIndex switch
            {
                1 => shown.OrderBy(series => series.Name, StringComparer.CurrentCultureIgnoreCase),
                2 => shown.OrderByDescending(series => series.NetTotal),
                _ => shown,
            };
        };
        _list.Table
            .AddColumn("Serie", "3*", series => new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = series.Name, FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Text = series.LastError.Length > 0 ? series.LastError : series.Recipient.Name, FontSize = MatTokens.Type.FsXs, TextTrimming = TextTrimming.CharacterEllipsis }.Themed("MatText.Muted"),
                },
            })
            .AddColumn("Rhythmus", "130", series => DataTable<RecurringInvoice>.TextCell(BillCells.IntervalText(series.Interval), "Mat.TextMuted"))
            .AddColumn("Nächste", "110", series => DataTable<RecurringInvoice>.TextCell(series.NextRunDate is { } next ? BillCells.Date(next) : "–", "Mat.TextMuted"))
            .AddColumn("Erstellt", "90", series => DataTable<RecurringInvoice>.TextCell(series.CreatedCount.ToString(CultureInfo.InvariantCulture), "Mat.TextMuted"), alignRight: true)
            .AddColumn("Netto", "130", series => DataTable<RecurringInvoice>.TextCell(BillCells.Money(series.NetTotal), isStrong: true), alignRight: true)
            .AddColumn("Zustand", "130", series => BillCells.Pill(series));
        _list.Table.EmptyText = "Noch keine Serie – lege eine an.";
        _list.Table.ItemActivated += (_, series) => Ui.MainOf(this)?.ShowRecurringForm(series.Id);
        _list.Table.SelectionChanged += (_, _) => UpdateActions();
        _new.Click += (_, _) => Ui.MainOf(this)?.ShowRecurringForm(null);
        _edit.Click += (_, _) =>
        {
            if (_list.Table.SelectedItem is { } series)
            {
                Ui.MainOf(this)?.ShowRecurringForm(series.Id);
            }
        };
        _run.Click += async (_, _) =>
        {
            RecurringRunResult? result = null;
            if (await PageActions.RunAsync(_frame.Message, async () => result = await RecurringService.RunDueAsync()) && result is not null)
            {
                ShowMessage(result.Problems.Count > 0 ? string.Join(" ", result.Problems)
                    : result.Created == 0 ? "Nichts ist fällig." : $"{result.Created} {(result.Created == 1 ? "Rechnung" : "Rechnungen")} erstellt{(result.Issued > 0 ? $", {result.Issued} davon ausgestellt" : "")}.",
                    result.Problems.Count > 0 ? InfoSeverity.Error : InfoSeverity.Success);
            }

            Refresh();
        };
        _delete.Click += async (_, _) =>
        {
            if (_list.Table.SelectedItem is { } series && await RecurringForm.ConfirmDeleteAsync(this, series))
            {
                await PageActions.RunAsync(_frame.Message, () => RecurringService.DeleteAsync(series.Id), $"„{series.Name}“ liegt im Papierkorb der Bibliothek. Ihre Rechnungen bleiben.");
                Refresh();
            }
        };
        ActionBar.SetSeparated(_delete, true);
        _frame.SetToolbar(_list.Toolbar);
        _frame.Body = _list.Table;
        _frame.SetFooter(new ActionBar { Children = { _new, _edit, _run, _delete } }, _list.Pager);
        Content = _frame;
        Ui.WhileShown(this, () => LibraryService.Changed += OnChanged, () => LibraryService.Changed -= OnChanged, Refresh);
    }

    public void ShowMessage(string message, InfoSeverity severity) => _frame.Message.Show(message, severity);

    public void Choose(Guid id)
    {
        _list.ChosenKey = id;
        Refresh();
    }

    public void Refresh()
    {
        _list.Refresh();
        UpdateActions();
        if (LibraryService.IsServer)
        {
            _frame.Message.Show("Die Serien einer MatBill-Bibliothek führt MatBill selbst aus; hier bearbeitest du sie.", InfoSeverity.Info);
        }
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);

    private void UpdateActions()
    {
        var chosen = _list.Table.SelectedItem is not null;
        var writable = LibraryService.CanWrite;
        _new.IsEnabled = writable;
        _edit.IsEnabled = chosen;
        _run.IsVisible = !LibraryService.IsServer;
        _run.IsEnabled = writable;
        _delete.IsEnabled = chosen && writable && !AccessPolicy.IsDeleteDisabled;
    }
}

/// <summary>A series in tabs: Allgemein (name, customer, rhythm, dates, state), Positionen, Texte, Rechnungen (what it made).</summary>
public sealed class RecurringForm : UserControl
{
    private readonly PageFrame _frame = new("Neue Serie");
    private readonly FormFields _fields = new();
    private readonly TabControl _tabs = new();
    private readonly TabItem _generalTab = new() { Header = "Allgemein" };
    private readonly TabItem _linesTab = new() { Header = "Positionen" };
    private readonly TabItem _textsTab = new() { Header = "Texte" };
    private readonly TabItem _invoicesTab = new() { Header = "Rechnungen" };
    private readonly TextBox _name = new();
    private readonly Button _chooseCustomer = Ui.Button("users", "Kunde wählen …");
    private readonly TextBlock _customer = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
    private readonly ComboBox _interval = new() { MinWidth = 200, ItemsSource = Enum.GetValues<RecurrenceInterval>().Select(BillCells.IntervalText).ToList() };
    private readonly TextBox _start = new() { Watermark = "TT.MM.JJJJ" };
    private readonly TextBox _end = new() { Watermark = "leer: ohne Ende" };
    private readonly ComboBox _state = new() { MinWidth = 200, ItemsSource = new[] { "Aktiv", "Pausiert", "Beendet" } };
    private readonly ToggleSwitch _issue = new() { OnContent = "", OffContent = "" };
    private readonly ToggleSwitch _period = new() { OnContent = "", OffContent = "" };
    private readonly TextBox _term = new();
    private readonly TextBlock _upcoming = new() { TextWrapping = TextWrapping.Wrap };
    private readonly LineEditor _lines = new();
    private readonly TextBox _title = new();
    private readonly TextBox _intro = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 70 };
    private readonly TextBox _terms = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 70 };
    private readonly TextBox _closing = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 70 };
    private readonly DataTable<BillDocument> _invoices = new("Rechnungen der Serie");
    private readonly Button _save = Ui.Button("save", "Speichern", "MatButton.Primary");
    private readonly Button _back = Ui.Button("back", "Zurück");
    private readonly Button _delete = Ui.Button("trash", "Löschen", "MatButton.Danger");
    private readonly Button _openInMatBill;
    private RecurringInvoice _series = new();

    public RecurringForm()
    {
        _openInMatBill = OpenInMatBill.Create(() => _series);
        foreach (var (box, name) in new (Control, string)[] { (_name, "Name"), (_interval, "Rhythmus"), (_start, "Erster Termin"), (_end, "Letzter Termin"), (_state, "Zustand"),
                     (_issue, "Sofort ausstellen"), (_period, "Leistungszeitraum nennen"), (_term, "Zahlungsziel"), (_title, "Titel"), (_intro, "Einleitung"), (_terms, "Zahlungsbedingungen"), (_closing, "Schlusstext") })
        {
            AutomationProperties.SetName(box, name);
        }

        _customer.Themed("MatText.Muted");
        _upcoming.Themed("MatText.Muted");
        _chooseCustomer.Click += async (_, _) => await ChooseCustomerAsync();
        _generalTab.Content = PageFrame.FormBody(new StackPanel
        {
            Spacing = 4,
            Children =
            {
                _fields.Add(nameof(RecurringInvoice.Name), "Name", _name, "z. B. „Wartung Beispiel GmbH“.", _generalTab),
                new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 8), Children = { _chooseCustomer, _customer } },
                FormFields.Pair(_fields.Add(nameof(RecurringInvoice.Interval), "Rhythmus", _interval, tab: _generalTab), _fields.Add(nameof(RecurringInvoice.Status), "Zustand", _state, tab: _generalTab)),
                FormFields.Pair(_fields.Add(nameof(RecurringInvoice.StartDate), "Erster Termin", _start, "Jeder Termin zählt von ihm aus (31.01. → 28.02. → 31.03.).", _generalTab),
                    _fields.Add(nameof(RecurringInvoice.EndDate), "Letzter Termin", _end, tab: _generalTab)),
                _fields.Add(nameof(RecurringInvoice.PaymentTermDays), "Zahlungsziel (Tage)", _term, tab: _generalTab),
                FormFields.SwitchRow("Sofort ausstellen", "Aus: jede Rechnung wartet als Entwurf auf einen Blick. An: sie wird gleich mit Nummer und PDF ausgestellt.", _issue),
                FormFields.SwitchRow("Leistungszeitraum nennen", "„Leistungszeitraum 01.11.2026 bis 30.11.2026“ auf jeder Rechnung.", _period, isLast: true),
                _upcoming,
            },
        });
        _linesTab.Content = PageFrame.FormBody(_lines, 1100);
        _textsTab.Content = PageFrame.FormBody(new StackPanel
        {
            Spacing = 4,
            Children =
            {
                _fields.Add(nameof(RecurringInvoice.Title), "Titel", _title, tab: _textsTab),
                _fields.Add(nameof(RecurringInvoice.IntroText), "Einleitung", _intro, tab: _textsTab),
                _fields.Add(nameof(RecurringInvoice.Terms), "Zahlungsbedingungen", _terms, "{Days} = Tage des Zahlungsziels, {DueDate} = Fälligkeit.", _textsTab),
                _fields.Add(nameof(RecurringInvoice.ClosingText), "Schlusstext", _closing, tab: _textsTab),
            },
        });
        _invoices
            .AddColumn("Termin", "120", document => DataTable<BillDocument>.TextCell(BillCells.Date(document.RecurringDate)))
            .AddColumn("Nummer", "160", document => DataTable<BillDocument>.TextCell(BillCells.Title(document), isStrong: true))
            .AddColumn("Betrag", "130", document => DataTable<BillDocument>.TextCell(BillCells.Money(document.GrossTotal)), alignRight: true)
            .AddColumn("Zustand", "160", document => BillCells.Pill(document));
        _invoices.EmptyText = "Diese Serie hat noch keine Rechnung erstellt.";
        _invoices.ItemActivated += (_, document) => Ui.MainOf(this)?.ShowDocumentForm(document.Id, null, null);
        _invoicesTab.Content = _invoices;
        _lines.ProductsRequested += async (_, _) =>
        {
            var entries = ProductService.List(onlyActive: true).Select(product => new ChoiceEntry(product.Id.ToString("D"), "box", product.Name, BillCells.Money(product.UnitPrice))).ToList();
            if (await ChooseDialog.ShowAsync(Ui.WindowOf(this), "Artikel wählen", "Hinzufügen", entries) is { } key && ProductService.Find(Guid.Parse(key)) is { } product)
            {
                _lines.AddLine(ProductService.LineOf(product, CompanyService.Get().SmallBusiness));
            }
        };
        foreach (var tab in new[] { _generalTab, _linesTab, _textsTab, _invoicesTab })
        {
            _tabs.Items.Add(tab);
        }

        _save.IsDefault = true;
        _save.Click += async (_, _) => await SaveAsync();
        _back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        _delete.Click += async (_, _) =>
        {
            if (await ConfirmDeleteAsync(this, _series) && await PageActions.RunAsync(_frame.Message, () => RecurringService.DeleteAsync(_series.Id)))
            {
                Closed?.Invoke(null);
            }
        };
        _frame.Body = _tabs;
        _frame.SetFooter(PageFrame.FormActions(_save, _back, _delete, _openInMatBill));
        Content = _frame;
    }

    public Action<RecurringInvoice?>? Closed { get; set; }

    internal Button OpenInMatBillButton => _openInMatBill;

    internal TextBox NameBox => _name;

    internal LineEditor LineEditor => _lines;

    internal Button SaveButton => _save;

    internal static Task<bool> ConfirmDeleteAsync(Control owner, RecurringInvoice series) => ConfirmDialog.AskAsync(Ui.WindowOf(owner), $"„{series.Name}“ löschen?",
        "Die Serie kommt in den Papierkorb der Bibliothek und erstellt keine Rechnung mehr. Ihre Rechnungen bleiben.", "Löschen", isDestructive: true);

    public void Load(Guid? id, Guid? customerId = null)
    {
        _fields.Clear();
        _frame.Message.Hide();
        var company = CompanyService.Get();
        _series = (id is { } known ? RecurringService.Find(known) : null) ?? RecurringService.New(customerId);
        var isNew = _series.Revision == 0;
        _frame.TitleText.Text = isNew ? "Neue Serie" : _series.Name;
        _frame.Subtitle = isNew ? "" : $"{BillCells.IntervalText(_series.Interval)} · {_series.Recipient.Name}";
        _name.Text = _series.Name;
        _customer.Text = _series.Recipient.Name.Length > 0 ? _series.Recipient.Name : "Kein Kunde gewählt.";
        _interval.SelectedIndex = (int)_series.Interval;
        _start.Text = BillCells.Date(_series.StartDate);
        _end.Text = _series.EndDate is { } end ? BillCells.Date(end) : "";
        _state.SelectedIndex = (int)_series.Status;
        _issue.IsChecked = _series.IssueAutomatically;
        _issue.IsEnabled = !LibraryService.IsServer;
        _period.IsChecked = _series.StatePeriod;
        _term.Text = _series.PaymentTermDays.ToString(CultureInfo.InvariantCulture);
        _lines.TaxExempt = company.SmallBusiness;
        _lines.DefaultTaxRate = company.DefaultTaxRate;
        _lines.SetLines(_series.Lines);
        _title.Text = _series.Title;
        _intro.Text = _series.IntroText;
        _terms.Text = _series.Terms;
        _closing.Text = _series.ClosingText;
        var upcoming = RecurringService.Upcoming(_series);
        _upcoming.Text = upcoming.Count > 0 ? $"Nächste Termine: {string.Join(", ", upcoming.Select(date => BillCells.Date(date)))}" : "";
        _invoices.SetItems(isNew ? [] : RecurringService.InvoicesOf(_series.Id), document => document.Id, selectFirst: false);
        _invoicesTab.IsVisible = !isNew;
        _delete.IsVisible = !isNew;
        OpenInMatBill.Update(_openInMatBill, _series);
        _save.IsEnabled = _delete.IsEnabled = LibraryService.CanWrite;
        if (_series.LastError.Length > 0)
        {
            _frame.Message.Show($"Der letzte Lauf ging nicht: {_series.LastError}", InfoSeverity.Error);
        }

        _tabs.SelectedIndex = 0;
    }

    private async Task ChooseCustomerAsync()
    {
        var entries = CustomerService.List(withArchived: false).Select(customer => new ChoiceEntry(customer.Id.ToString("D"), "briefcase", customer.Name, customer.AddressLine)).ToList();
        if (await ChooseDialog.ShowAsync(Ui.WindowOf(this), "Kunde wählen", "Wählen", entries, _series.CustomerId?.ToString("D")) is { } key && CustomerService.Find(Guid.Parse(key)) is { } customer)
        {
            _series = _series with { CustomerId = customer.Id, Recipient = customer.ToRecipient() };
            _customer.Text = customer.Name;
            if ((_name.Text ?? "").Trim().Length == 0)
            {
                _name.Text = $"{BillCells.IntervalText((RecurrenceInterval)Math.Max(0, _interval.SelectedIndex))} {customer.Name}";
            }
        }
    }

    private async Task SaveAsync()
    {
        _fields.Clear();
        if (BillCells.ParseDate(_start.Text) is not { } start)
        {
            _fields.ShowError(nameof(RecurringInvoice.StartDate), "Gib den ersten Termin an (TT.MM.JJJJ).");
            return;
        }

        DateOnly? end = null;
        if ((_end.Text ?? "").Trim().Length > 0)
        {
            end = BillCells.ParseDate(_end.Text);
            if (end is null)
            {
                _fields.ShowError(nameof(RecurringInvoice.EndDate), "Dieses Datum lässt sich nicht lesen (TT.MM.JJJJ).");
                return;
            }
        }

        if (!int.TryParse(_term.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var term))
        {
            _fields.ShowError(nameof(RecurringInvoice.PaymentTermDays), "Gib die Tage als ganze Zahl an.");
            return;
        }

        var changed = _series with
        {
            Name = _name.Text ?? "",
            Interval = (RecurrenceInterval)Math.Max(0, _interval.SelectedIndex),
            StartDate = start,
            EndDate = end,
            Status = (RecurringStatus)Math.Max(0, _state.SelectedIndex),
            IssueAutomatically = _issue.IsChecked == true,
            StatePeriod = _period.IsChecked == true,
            PaymentTermDays = term,
            Lines = _lines.Lines,
            Title = _title.Text ?? "Rechnung",
            IntroText = _intro.Text ?? "",
            Terms = _terms.Text ?? "",
            ClosingText = _closing.Text ?? "",
        };
        RecurringInvoice? saved = null;
        if (await PageActions.RunAsync(_frame.Message, async () => saved = await RecurringService.SaveAsync(changed), fields: _fields) && saved is not null)
        {
            Closed?.Invoke(saved);
        }
    }
}
