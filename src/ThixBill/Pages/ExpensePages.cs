using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using MatDesktop;
using ThixBill.Controls;
using ThixBill.Core.Billing;
using ThixBill.Core.Business;
using ThixBill.Core.Infrastructure;
using ThixBill.Core.Models;
using ThixBill.Dialogs;

namespace ThixBill.Pages;

/// <summary>
/// The expenses: search, year, category and "to check" above; the list; Neu, "Aus Beleg …" (one expense per file – an e-invoice fills itself), Bearbeiten,
/// Beleg öffnen and – apart – Löschen below. Files dropped onto the list become expenses too.
/// </summary>
public sealed class ExpensesPage : UserControl
{
    private readonly PageFrame _frame = new("Ausgaben", "Belege deiner Lieferanten mit ihren Beträgen. Die Belegdateien liegen lesbar neben jeder Ausgabe in der Bibliothek.");
    private readonly EntryList<Expense> _list;
    private readonly ComboBox _year;
    private readonly ComboBox _category;
    private readonly Button _new = Ui.Button("plus", "Neue Ausgabe", "MatButton.Primary");
    private readonly Button _fromFile = Ui.Button("upload", "Aus Beleg …");
    private readonly Button _edit = Ui.Button("edit", "Bearbeiten");
    private readonly Button _openReceipt = Ui.Button("paperclip", "Beleg öffnen");
    private readonly Button _delete = Ui.Button("trash", "Löschen", "MatButton.Danger");
    private readonly TextBlock _sum = new() { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold };
    private IReadOnlyList<int> _years = [];

    public ExpensesPage()
    {
        _list = new EntryList<Expense>("Ausgaben suchen", "Ausgaben", () => ExpenseService.List(Year), (expense, search) =>
            EntryList<Expense>.Has(expense.Supplier, search) || EntryList<Expense>.Has(expense.Description, search) || EntryList<Expense>.Has(expense.Category, search)
            || EntryList<Expense>.Has(expense.ReceiptNumber, search) || EntryList<Expense>.Has(BillCells.Money(expense.GrossAmount), search), expense => expense.Id);
        _year = _list.Toolbar.AddChoice("Jahr", ["Alle Jahre"], 130);
        _category = _list.Toolbar.AddChoice("Kategorie", ["Alle Kategorien"], 200);
        var review = _list.Toolbar.AddSwitch("Nur zu prüfen");
        var sort = _list.Toolbar.AddChoice("Sortierung", ["Neueste zuerst", "Älteste zuerst", "Betrag", "Lieferant"], 160);
        _list.Arrange = entries =>
        {
            var category = _category.SelectedIndex > 0 ? _category.SelectedItem as string : null;
            var shown = entries.Where(expense => category is null || expense.Category == category).Where(expense => review.IsChecked != true || expense.NeedsReview);
            return sort.SelectedIndex switch
            {
                1 => shown.OrderBy(expense => expense.Date),
                2 => shown.OrderByDescending(expense => expense.GrossAmount),
                3 => shown.OrderBy(expense => expense.Supplier, StringComparer.CurrentCultureIgnoreCase),
                _ => shown,
            };
        };
        _list.Table
            .AddColumn("Lieferant", "3*", expense => new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = expense.Supplier.Length > 0 ? expense.Supplier : expense.Description, FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Text = expense.Supplier.Length > 0 ? expense.Description : "", FontSize = MatTokens.Type.FsXs, TextTrimming = TextTrimming.CharacterEllipsis }.Themed("MatText.Muted"),
                },
            })
            .AddColumn("Datum", "110", expense => DataTable<Expense>.TextCell(BillCells.Date(expense.Date), "Mat.TextMuted"))
            .AddColumn("Kategorie", "2*", expense => DataTable<Expense>.TextCell(expense.Category, "Mat.TextMuted"))
            .AddColumn("Beleg", "70", expense => expense.Receipts.Count > 0 ? new MatIcon { Icon = "paperclip", Size = 16, HorizontalAlignment = HorizontalAlignment.Center } : DataTable<Expense>.TextCell("–", "Mat.TextMuted"))
            .AddColumn("Brutto", "130", expense => DataTable<Expense>.TextCell(BillCells.Money(expense.GrossAmount), isStrong: true), alignRight: true)
            .AddColumn("Zustand", "130", expense => BillCells.Pill(expense));
        _list.Table.EmptyText = "Noch keine Ausgabe – lege eine an oder ziehe Belege hierher.";
        _list.Table.ItemActivated += (_, expense) => Ui.MainOf(this)?.ShowExpenseForm(expense.Id);
        _list.Table.SelectionChanged += (_, _) => UpdateActions();
        _new.Click += (_, _) => Ui.MainOf(this)?.ShowExpenseForm(null);
        _fromFile.Click += async (_, _) => await FromFilesAsync(await FilePicker.OpenAsync(this, "Belege wählen", "Belege", ExpenseService.ReceiptExtensions, allowMultiple: true));
        _edit.Click += (_, _) =>
        {
            if (_list.Table.SelectedItem is { } expense)
            {
                Ui.MainOf(this)?.ShowExpenseForm(expense.Id);
            }
        };
        _openReceipt.Click += async (_, _) =>
        {
            if (_list.Table.SelectedItem is { Receipts.Count: > 0 } expense)
            {
                await PageActions.RunAsync(_frame.Message, async () => Ui.OpenExternal(await ExpenseService.ReceiptFileAsync(expense.Id, expense.Receipts[0])));
            }
        };
        _delete.Click += async (_, _) =>
        {
            if (_list.Table.SelectedItem is { } expense && await ExpenseForm.ConfirmDeleteAsync(this, expense))
            {
                await PageActions.RunAsync(_frame.Message, () => ExpenseService.DeleteAsync(expense.Id), "Die Ausgabe liegt mit ihren Belegen im Papierkorb der Bibliothek.");
                Refresh();
            }
        };
        ActionBar.SetSeparated(_delete, true);
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = LibraryService.CanWrite && e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None);
        AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            var files = e.DataTransfer.TryGetFiles()?.Select(item => item.TryGetLocalPath()).OfType<string>().ToList() ?? [];
            await FromFilesAsync(files);
        });
        _frame.SetToolbar(_list.Toolbar);
        _frame.Body = _list.Table;
        _frame.SetFooter(new ActionBar { Children = { _new, _fromFile, _edit, _openReceipt, _delete } }, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { _sum, _list.Pager } });
        Content = _frame;
        Ui.WhileShown(this, () => LibraryService.Changed += OnChanged, () => LibraryService.Changed -= OnChanged, Refresh);
    }

    internal DataTable<Expense> Table => _list.Table;

    public void ShowMessage(string message, InfoSeverity severity) => _frame.Message.Show(message, severity);

    public void ShowYear(int? year)
    {
        RefreshChoices();
        _year.SelectedIndex = year is { } chosen && _years.Contains(chosen) ? _years.ToList().IndexOf(chosen) + 1 : 0;
        Refresh();
    }

    public void Choose(Guid id)
    {
        _list.ChosenKey = id;
        Refresh();
    }

    public void Refresh()
    {
        RefreshChoices();
        _list.Refresh();
        var smallBusiness = CompanyService.Get().SmallBusiness;
        _sum.Text = _list.Matching.Count == 0 ? "" : smallBusiness
            ? $"Summe {BillCells.Money(_list.Matching.Sum(expense => expense.GrossAmount))}"
            : $"Netto {BillCells.Money(_list.Matching.Sum(expense => expense.NetAmount))} · Vorsteuer {BillCells.Money(_list.Matching.Sum(expense => expense.TaxAmount))}";
        UpdateActions();
    }

    internal async Task FromFilesAsync(IReadOnlyList<string> files)
    {
        if (files.Count == 0)
        {
            return;
        }

        var made = 0;
        Expense? last = null;
        foreach (var file in files)
        {
            if (await PageActions.RunAsync(_frame.Message, async () => last = await ExpenseService.CreateFromFileAsync(file)))
            {
                made++;
            }
        }

        if (made > 0 && last is not null)
        {
            Choose(last.Id);
            _frame.Message.Show(made == 1
                ? last.NeedsReview ? $"Ausgabe „{last.Supplier}“ angelegt – prüfe die Beträge." : $"Ausgabe „{last.Supplier}“ aus der E-Rechnung angelegt."
                : $"{made} Ausgaben angelegt – die markierten prüfst du noch.", InfoSeverity.Success);
        }
    }

    private int? Year => _year.SelectedIndex > 0 && _year.SelectedIndex <= _years.Count ? _years[_year.SelectedIndex - 1] : null;

    private void RefreshChoices()
    {
        var years = ExpenseService.List().Select(expense => expense.Date.Year).Distinct().OrderDescending().ToList();
        if (!years.SequenceEqual(_years))
        {
            var chosen = Year;
            _years = years;
            _year.ItemsSource = new[] { "Alle Jahre" }.Concat(years.Select(year => year.ToString(CultureInfo.InvariantCulture))).ToList();
            _year.SelectedIndex = chosen is { } year && years.Contains(year) ? years.IndexOf(year) + 1 : 0;
        }

        var categories = new[] { "Alle Kategorien" }.Concat(CompanyService.Get().ExpenseCategories.Union(ExpenseService.List().Select(expense => expense.Category).Where(category => category.Length > 0))).ToList();
        if (_category.ItemsSource is not List<string> current || !current.SequenceEqual(categories))
        {
            var chosen = _category.SelectedItem as string;
            _category.ItemsSource = categories;
            _category.SelectedIndex = Math.Max(0, categories.IndexOf(chosen ?? ""));
        }
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);

    private void UpdateActions()
    {
        var chosen = _list.Table.SelectedItem;
        var writable = LibraryService.CanWrite;
        _new.IsEnabled = _fromFile.IsEnabled = writable;
        _edit.IsEnabled = chosen is not null;
        _openReceipt.IsEnabled = chosen is { Receipts.Count: > 0 };
        _delete.IsEnabled = chosen is not null && writable && !AccessPolicy.IsDeleteDisabled;
    }
}

/// <summary>An expense in tabs: Beleg (supplier, date, number, category, amounts, payment) and Dateien (the receipt files: add, open).</summary>
public sealed class ExpenseForm : UserControl
{
    private readonly PageFrame _frame = new("Neue Ausgabe");
    private readonly FormFields _fields = new();
    private readonly TabControl _tabs = new();
    private readonly TabItem _receiptTab = new() { Header = "Beleg" };
    private readonly TabItem _filesTab = new() { Header = "Dateien" };
    private readonly TextBox _supplier = new();
    private readonly TextBox _description = new();
    private readonly TextBox _date = new() { Watermark = "TT.MM.JJJJ" };
    private readonly TextBox _receiptNumber = new();
    private readonly ComboBox _category = new() { MinWidth = 260 };
    private readonly TextBox _gross = new();
    private readonly TextBox _taxRate = new();
    private readonly TextBlock _netAndTax = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly MatFormField _taxField;
    private readonly ToggleSwitch _paid = new() { OnContent = "", OffContent = "" };
    private readonly TextBox _paidDate = new() { Watermark = "TT.MM.JJJJ" };
    private readonly MatFormField _paidDateField;
    private readonly ComboBox _method = new() { MinWidth = 200, ItemsSource = new[] { "Überweisung", "Lastschrift", "Karte", "Bar", "PayPal" } };
    private readonly ToggleSwitch _reviewed = new() { OnContent = "", OffContent = "" };
    private readonly TextBox _note = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60 };
    private readonly StackPanel _files = new() { Spacing = 6 };
    private readonly Button _addFile = Ui.Button("paperclip", "Beleg hinzufügen …");
    private readonly Button _save = Ui.Button("save", "Speichern", "MatButton.Primary");
    private readonly Button _back = Ui.Button("back", "Zurück");
    private readonly Button _delete = Ui.Button("trash", "Löschen", "MatButton.Danger");
    private readonly Button _openInMatBill;
    private Expense _expense = new();

    public ExpenseForm()
    {
        _openInMatBill = OpenInMatBill.Create(() => _expense);
        foreach (var (box, name) in new (Control, string)[] { (_supplier, "Lieferant"), (_description, "Beschreibung"), (_date, "Datum"), (_receiptNumber, "Belegnummer"), (_category, "Kategorie"),
                     (_gross, "Bruttobetrag"), (_taxRate, "Steuersatz"), (_paid, "Bezahlt"), (_paidDate, "Bezahlt am"), (_method, "Zahlungsart"), (_reviewed, "Geprüft"), (_note, "Notiz") })
        {
            AutomationProperties.SetName(box, name);
        }

        _gross.TextChanged += (_, _) => ShowAmounts();
        _taxRate.TextChanged += (_, _) => ShowAmounts();
        _netAndTax.Themed("MatText.Muted");
        _taxField = _fields.Add(nameof(Expense.TaxRate), "Steuersatz (%)", _taxRate, tab: _receiptTab);
        _paidDateField = _fields.Add(nameof(Expense.PaidDate), "Bezahlt am", _paidDate, tab: _receiptTab);
        _paid.IsCheckedChanged += (_, _) => _paidDateField.IsVisible = _paid.IsChecked == true;
        _receiptTab.Content = PageFrame.FormBody(new StackPanel
        {
            Spacing = 4,
            Children =
            {
                FormFields.Pair(_fields.Add(nameof(Expense.Supplier), "Lieferant", _supplier, tab: _receiptTab), _fields.Add(nameof(Expense.Description), "Beschreibung", _description, tab: _receiptTab)),
                FormFields.Pair(_fields.Add(nameof(Expense.Date), "Belegdatum", _date, tab: _receiptTab), _fields.Add(nameof(Expense.ReceiptNumber), "Belegnummer", _receiptNumber, "Die Rechnungsnummer des Lieferanten.", _receiptTab)),
                _fields.Add(nameof(Expense.Category), "Kategorie", _category, tab: _receiptTab),
                FormFields.Section("Betrag"),
                FormFields.Pair(_fields.Add(nameof(Expense.GrossAmount), "Bruttobetrag (€)", _gross, "Der Betrag auf dem Beleg.", _receiptTab), _taxField),
                _netAndTax,
                FormFields.Section("Zahlung"),
                FormFields.SwitchRow("Bezahlt", null, _paid),
                FormFields.Pair(_paidDateField, _fields.Add(nameof(Expense.PaymentMethod), "Zahlungsart", _method, tab: _receiptTab)),
                FormFields.SwitchRow("Geprüft", "Aus einer Datei gelesene Beträge prüfst du einmal – dann verschwindet die Markierung.", _reviewed),
                _fields.Add(nameof(Expense.Note), "Notiz", _note, tab: _receiptTab),
            },
        });
        _addFile.Click += async (_, _) => await AddFilesAsync(await FilePicker.OpenAsync(this, "Beleg wählen", "Belege", ExpenseService.ReceiptExtensions, allowMultiple: true));
        _filesTab.Content = PageFrame.FormBody(new StackPanel { Spacing = 12, Children = { _files, new ActionBar { Children = { _addFile } } } });
        _tabs.Items.Add(_receiptTab);
        _tabs.Items.Add(_filesTab);
        _save.IsDefault = true;
        _save.Click += async (_, _) => await SaveAsync();
        _back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        _delete.Click += async (_, _) =>
        {
            if (await ConfirmDeleteAsync(this, _expense) && await PageActions.RunAsync(_frame.Message, () => ExpenseService.DeleteAsync(_expense.Id)))
            {
                Closed?.Invoke(null);
            }
        };
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = e.DataTransfer.Contains(DataFormat.File) && _expense.Revision > 0 ? DragDropEffects.Copy : DragDropEffects.None);
        AddHandler(DragDrop.DropEvent, async (_, e) => await AddFilesAsync(e.DataTransfer.TryGetFiles()?.Select(item => item.TryGetLocalPath()).OfType<string>().ToList() ?? []));
        _frame.Body = _tabs;
        _frame.SetFooter(PageFrame.FormActions(_save, _back, _delete, _openInMatBill));
        Content = _frame;
    }

    public Action<Expense?>? Closed { get; set; }

    internal Button OpenInMatBillButton => _openInMatBill;

    internal TextBox SupplierBox => _supplier;

    internal TextBox GrossBox => _gross;

    internal Button SaveButton => _save;

    internal static Task<bool> ConfirmDeleteAsync(Control owner, Expense expense) => ConfirmDialog.AskAsync(Ui.WindowOf(owner), "Ausgabe löschen?",
        $"„{expense.Supplier}“ über {BillCells.Money(expense.GrossAmount)} kommt mit den Belegdateien in den Papierkorb der Bibliothek.", "Löschen", isDestructive: true);

    public void Load(Guid? id)
    {
        _fields.Clear();
        _frame.Message.Hide();
        var company = CompanyService.Get();
        _expense = (id is { } known ? ExpenseService.Find(known) : null) ?? ExpenseService.New();
        var isNew = _expense.Revision == 0;
        _frame.TitleText.Text = isNew ? "Neue Ausgabe" : $"Ausgabe {_expense.Supplier}";
        _frame.Subtitle = isNew ? "" : $"{BillCells.Date(_expense.Date)} · {BillCells.Money(_expense.GrossAmount)}";
        _supplier.Text = _expense.Supplier;
        _description.Text = _expense.Description;
        _date.Text = BillCells.Date(_expense.Date);
        _receiptNumber.Text = _expense.ReceiptNumber;
        var categories = company.ExpenseCategories.ToList();
        if (_expense.Category.Length > 0 && !categories.Contains(_expense.Category))
        {
            categories.Add(_expense.Category);
        }

        _category.ItemsSource = categories;
        _category.SelectedItem = _expense.Category.Length > 0 ? _expense.Category : null;
        _gross.Text = _expense.GrossAmount == 0 ? "" : BillCells.Edit(_expense.GrossAmount);
        _taxRate.Text = Amount.Quantity(_expense.TaxRate);
        _taxField.IsVisible = !company.SmallBusiness;
        _paid.IsChecked = _expense.Status == ExpenseStatus.Paid;
        _paidDate.Text = BillCells.Date(_expense.PaidDate ?? _expense.Date);
        _paidDateField.IsVisible = _paid.IsChecked == true;
        _method.SelectedItem = _expense.PaymentMethod;
        _reviewed.IsChecked = !_expense.NeedsReview;
        _note.Text = _expense.Note;
        ShowFiles();
        _filesTab.Header = _expense.Receipts.Count > 0 ? $"Dateien ({_expense.Receipts.Count})" : "Dateien";
        _delete.IsVisible = !isNew;
        OpenInMatBill.Update(_openInMatBill, _expense);
        _save.IsEnabled = _delete.IsEnabled = _addFile.IsEnabled = LibraryService.CanWrite;
        _tabs.SelectedIndex = 0;
        ShowAmounts();
    }

    private void ShowAmounts()
    {
        var gross = BillCells.Parse(_gross.Text);
        var rate = CompanyService.Get().SmallBusiness ? 0m : BillCells.Parse(_taxRate.Text) ?? 0m;
        if (gross is null)
        {
            _netAndTax.Text = "";
            return;
        }

        var (net, tax, _) = ExpenseService.Amounts(null, gross, rate);
        _netAndTax.Text = CompanyService.Get().SmallBusiness ? "Als Kleinunternehmer zählt der Bruttobetrag." : $"Netto {BillCells.Money(net)} · Vorsteuer {BillCells.Money(tax)}";
    }

    private void ShowFiles()
    {
        _files.Children.Clear();
        if (_expense.Revision == 0)
        {
            _files.Children.Add(Ui.Text("Speichere die Ausgabe, dann kannst du Belegdateien anhängen (oder ziehe sie hierher).", "MatText.Muted"));
            return;
        }

        if (_expense.Receipts.Count == 0)
        {
            _files.Children.Add(Ui.Text("Noch keine Belegdatei – füge eine hinzu oder ziehe sie hierher.", "MatText.Muted"));
        }

        foreach (var receipt in _expense.Receipts)
        {
            var open = Ui.Button("external", "Öffnen");
            var name = receipt;
            open.Click += async (_, _) => await PageActions.RunAsync(_frame.Message, async () => Ui.OpenExternal(await ExpenseService.ReceiptFileAsync(_expense.Id, name)));
            var label = new TextBlock { Text = receipt, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            var icon = new MatIcon { Icon = "paperclip", Size = 16, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            _files.Children.Add(Ui.Card(new DockPanel { Children = { Ui.Docked(icon, Dock.Left), Ui.Docked(open, Dock.Right), label } }, new Thickness(14, 10)));
        }
    }

    private async Task AddFilesAsync(IReadOnlyList<string> files)
    {
        if (files.Count == 0)
        {
            return;
        }

        if (_expense.Revision == 0 && !await SaveCoreAsync())
        {
            return;
        }

        foreach (var file in files)
        {
            Expense? saved = null;
            if (await PageActions.RunAsync(_frame.Message, async () => saved = await ExpenseService.AddReceiptAsync(_expense.Id, file)) && saved is not null)
            {
                _expense = saved;
            }
        }

        Load(_expense.Id);
        _tabs.SelectedItem = _filesTab;
        _frame.Message.Show(files.Count == 1 ? "Der Beleg ist angehängt." : $"{files.Count} Belege sind angehängt.", InfoSeverity.Success);
    }

    private async Task SaveAsync()
    {
        if (await SaveCoreAsync())
        {
            Closed?.Invoke(_expense);
        }
    }

    private async Task<bool> SaveCoreAsync()
    {
        _fields.Clear();
        if (BillCells.ParseDate(_date.Text) is not { } date)
        {
            _fields.ShowError(nameof(Expense.Date), "Gib das Datum des Belegs an (TT.MM.JJJJ).");
            return false;
        }

        if (BillCells.Parse(_gross.Text) is not { } gross)
        {
            _fields.ShowError(nameof(Expense.GrossAmount), "Gib den Betrag an, z. B. 39,99.");
            return false;
        }

        var smallBusiness = CompanyService.Get().SmallBusiness;
        var rate = smallBusiness ? 0m : BillCells.Parse(_taxRate.Text) ?? -1m;
        if (rate < 0)
        {
            _fields.ShowError(nameof(Expense.TaxRate), "Gib den Steuersatz an, z. B. 19.");
            return false;
        }

        var paid = _paid.IsChecked == true;
        var paidDate = paid ? BillCells.ParseDate(_paidDate.Text) ?? date : (DateOnly?)null;
        var (net, tax, total) = ExpenseService.Amounts(null, gross, rate);
        var changed = _expense with
        {
            Supplier = _supplier.Text ?? "",
            Description = _description.Text ?? "",
            Date = date,
            ReceiptNumber = _receiptNumber.Text ?? "",
            Category = _category.SelectedItem as string ?? "",
            GrossAmount = total,
            NetAmount = net,
            TaxAmount = tax,
            TaxRate = rate,
            Status = paid ? ExpenseStatus.Paid : ExpenseStatus.Open,
            PaidDate = paidDate,
            PaymentMethod = _method.SelectedItem as string ?? "Überweisung",
            NeedsReview = _reviewed.IsChecked != true,
            Note = _note.Text ?? "",
        };
        Expense? saved = null;
        if (await PageActions.RunAsync(_frame.Message, async () => saved = await ExpenseService.SaveAsync(changed), fields: _fields) && saved is not null)
        {
            _expense = saved;
            return true;
        }

        return false;
    }
}
