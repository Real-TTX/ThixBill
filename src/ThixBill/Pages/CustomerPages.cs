using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixBill.Controls;
using ThixBill.Core.Business;
using ThixBill.Core.Models;
using ThixBill.Dialogs;

namespace ThixBill.Pages;

/// <summary>The customers: search, kind and archive filter, sort above; the list; Neu, Bearbeiten, Neue Rechnung, Neues Angebot and – apart – Löschen below.</summary>
public sealed class CustomersPage : UserControl
{
    private readonly PageFrame _frame = new("Kunden", "Wer deine Rechnungen bekommt. Ein Dokument übernimmt die Anschrift beim Schreiben – eine spätere Änderung ändert keine ausgestellte Rechnung.");
    private readonly EntryList<Customer> _list;
    private readonly Button _new = Ui.Button("plus", "Neuer Kunde", "MatButton.Primary");
    private readonly Button _edit = Ui.Button("edit", "Bearbeiten");
    private readonly Button _invoice = Ui.Button("file-text", "Neue Rechnung");
    private readonly Button _quote = Ui.Button("file", "Neues Angebot");
    private readonly Button _delete = Ui.Button("trash", "Löschen", "MatButton.Danger");

    public CustomersPage()
    {
        _list = new EntryList<Customer>("Kunden suchen", "Kunden", () => CustomerService.List(), Matches, customer => customer.Id);
        var kind = _list.Toolbar.AddChoice("Art", ["Alle Arten", "Firmen", "Personen"], 150);
        var archived = _list.Toolbar.AddSwitch("Archivierte zeigen");
        var sort = _list.Toolbar.AddChoice("Sortierung", ["Name", "Kundennummer", "Ort"], 150);
        _list.Arrange = entries =>
        {
            var shown = entries.Where(customer => archived.IsChecked == true || !customer.IsArchived)
                .Where(customer => kind.SelectedIndex == 0 || (int)customer.Kind == kind.SelectedIndex - 1);
            return sort.SelectedIndex switch
            {
                1 => shown.OrderBy(customer => customer.Number, StringComparer.Ordinal),
                2 => shown.OrderBy(customer => customer.City, StringComparer.CurrentCultureIgnoreCase),
                _ => shown.OrderBy(customer => customer.Name, StringComparer.CurrentCultureIgnoreCase),
            };
        };
        _list.Table
            .AddColumn("Kunde", "3*", Cell)
            .AddColumn("Nummer", "110", customer => DataTable<Customer>.TextCell(customer.Number, "Mat.TextMuted"))
            .AddColumn("Ort", "2*", customer => DataTable<Customer>.TextCell(customer.AddressLine, "Mat.TextMuted"))
            .AddColumn("E-Mail", "2*", customer => DataTable<Customer>.TextCell(customer.Email, "Mat.TextMuted"))
            .AddColumn("Offen", "120", customer => DataTable<Customer>.TextCell(OpenOf(customer) is var open && open > 0 ? BillCells.Money(open) : "–"), alignRight: true);
        _list.Table.EmptyText = "Noch kein Kunde – lege einen an.";
        _list.Table.ItemActivated += (_, customer) => Ui.MainOf(this)?.ShowCustomerForm(customer.Id);
        _list.Table.SelectionChanged += (_, _) => UpdateActions();
        _new.Click += (_, _) => Ui.MainOf(this)?.ShowCustomerForm(null);
        _edit.Click += (_, _) => Chosen(customer => Ui.MainOf(this)?.ShowCustomerForm(customer.Id));
        _invoice.Click += (_, _) => Chosen(customer => Ui.MainOf(this)?.ShowDocumentForm(null, DocumentType.Invoice, customer.Id));
        _quote.Click += (_, _) => Chosen(customer => Ui.MainOf(this)?.ShowDocumentForm(null, DocumentType.Quote, customer.Id));
        _delete.Click += async (_, _) =>
        {
            if (_list.Table.SelectedItem is { } customer && await CustomerForm.ConfirmDeleteAsync(this, customer))
            {
                await PageActions.RunAsync(_frame.Message, () => CustomerService.DeleteAsync(customer.Id), $"„{customer.Name}“ liegt im Papierkorb der Bibliothek.");
                Refresh();
            }
        };
        ActionBar.SetSeparated(_delete, true);
        _frame.SetToolbar(_list.Toolbar);
        _frame.Body = _list.Table;
        _frame.SetFooter(new ActionBar { Children = { _new, _edit, _invoice, _quote, _delete } }, _list.Pager);
        Content = _frame;
        Ui.WhileShown(this, () => LibraryService.Changed += OnChanged, () => LibraryService.Changed -= OnChanged, Refresh);
    }

    internal DataTable<Customer> Table => _list.Table;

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
    }

    private void Chosen(Action<Customer> action)
    {
        if (_list.Table.SelectedItem is { } customer)
        {
            action(customer);
        }
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);

    private void UpdateActions()
    {
        var chosen = _list.Table.SelectedItem is not null;
        var writable = LibraryService.CanWrite;
        _new.IsEnabled = writable;
        _edit.IsEnabled = chosen;
        _invoice.IsEnabled = _quote.IsEnabled = chosen && writable;
        _delete.IsEnabled = chosen && writable && !AccessPolicy.IsDeleteDisabled;
    }

    private static decimal OpenOf(Customer customer) => DocumentService.List(false, DocumentFilter.Open).Where(document => document.CustomerId == customer.Id).Sum(document => document.OpenAmount);

    private static bool Matches(Customer customer, string search) =>
        EntryList<Customer>.Has(customer.Name, search) || EntryList<Customer>.Has(customer.Number, search) || EntryList<Customer>.Has(customer.City, search)
        || EntryList<Customer>.Has(customer.Email, search) || EntryList<Customer>.Has(customer.ContactName, search);

    private static Control Cell(Customer customer)
    {
        var tile = Ui.IconTile(customer.Kind == CustomerKind.Person ? "user" : "briefcase", 32, 16);
        tile.Margin = new Thickness(0, 0, 12, 0);
        var name = new TextBlock { Text = customer.Name, FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis };
        var line = new TextBlock { Text = customer.IsArchived ? "archiviert" : customer.ContactName, FontSize = MatTokens.Type.FsXs, TextTrimming = TextTrimming.CharacterEllipsis }.Themed("MatText.Muted");
        return new DockPanel { Children = { Ui.Docked(tile, Dock.Left), new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, line } } } };
    }
}

/// <summary>A customer in tabs: Allgemein (kind, name, contact), Anschrift, Rechnung (term, VAT id, buyer reference) and Dokumente (what the customer got).</summary>
public sealed class CustomerForm : UserControl
{
    private readonly PageFrame _frame = new("Neuer Kunde");
    private readonly FormFields _fields = new();
    private readonly TabControl _tabs = new();
    private readonly TabItem _generalTab = new() { Header = "Allgemein" };
    private readonly TabItem _addressTab = new() { Header = "Anschrift" };
    private readonly TabItem _billingTab = new() { Header = "Rechnung" };
    private readonly TabItem _documentsTab = new() { Header = "Dokumente" };
    private readonly ChoiceCards _kind = new("Art", [
        new CardChoice("company", "briefcase", "Firma", "Ein Unternehmen, eine Behörde, ein Verein."),
        new CardChoice("person", "user", "Person", "Eine Privatperson."),
    ]);
    private readonly TextBox _name = new();
    private readonly TextBox _number = new();
    private readonly TextBox _contact = new();
    private readonly MatFormField _contactField;
    private readonly TextBox _email = new();
    private readonly TextBox _phone = new();
    private readonly TextBox _street = new();
    private readonly TextBox _postalCode = new();
    private readonly TextBox _city = new();
    private readonly TextBox _country = new();
    private readonly TextBox _term = new() { Watermark = "leer: wie in der Firma" };
    private readonly TextBox _vatId = new();
    private readonly TextBox _buyerReference = new();
    private readonly TextBox _note = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 76 };
    private readonly ToggleSwitch _archived = new() { OnContent = "", OffContent = "" };
    private readonly DataTable<BillDocument> _documents = new("Dokumente");
    private readonly Button _save = Ui.Button("save", "Speichern", "MatButton.Primary");
    private readonly Button _back = Ui.Button("back", "Zurück");
    private readonly Button _delete = Ui.Button("trash", "Löschen", "MatButton.Danger");
    private readonly Button _openInMatBill;
    private Customer _customer = new();

    public CustomerForm()
    {
        _openInMatBill = OpenInMatBill.Create(() => _customer);
        foreach (var (box, name) in new (Control, string)[] { (_name, "Name"), (_number, "Kundennummer"), (_contact, "Ansprechpartner"), (_email, "E-Mail"), (_phone, "Telefon"),
                     (_street, "Straße"), (_postalCode, "PLZ"), (_city, "Ort"), (_country, "Land"), (_term, "Zahlungsziel"), (_vatId, "USt-IdNr."), (_buyerReference, "Leitweg-ID"), (_note, "Notiz"), (_archived, "Archiviert") })
        {
            AutomationProperties.SetName(box, name);
        }

        _contactField = _fields.Add(nameof(Customer.ContactName), "Ansprechpartner", _contact, "„z. Hd.“ auf dem Dokument.", _generalTab);
        _kind.SelectionChanged += (_, _) => _contactField.IsVisible = _kind.SelectedKey != "person";
        _generalTab.Content = PageFrame.FormBody(new StackPanel
        {
            Spacing = 4,
            Children =
            {
                _fields.Add(nameof(Customer.Kind), "Art", _kind, tab: _generalTab),
                FormFields.Pair(_fields.Add(nameof(Customer.Name), "Name", _name, tab: _generalTab), _fields.Add(nameof(Customer.Number), "Kundennummer", _number, "Leer: die nächste aus dem Nummernkreis.", _generalTab)),
                _contactField,
                FormFields.Pair(_fields.Add(nameof(Customer.Email), "E-Mail", _email, tab: _generalTab), _fields.Add(nameof(Customer.Phone), "Telefon", _phone, tab: _generalTab)),
                _fields.Add(nameof(Customer.Note), "Notiz", _note, tab: _generalTab),
                FormFields.SwitchRow("Archiviert", "Wird bei neuen Dokumenten nicht mehr angeboten; seine Dokumente bleiben.", _archived, isLast: true),
            },
        });
        _addressTab.Content = PageFrame.FormBody(new StackPanel
        {
            Spacing = 4,
            Children =
            {
                _fields.Add(nameof(Customer.Street), "Straße und Hausnummer", _street, tab: _addressTab),
                FormFields.Pair(_fields.Add(nameof(Customer.PostalCode), "PLZ", _postalCode, tab: _addressTab), _fields.Add(nameof(Customer.City), "Ort", _city, tab: _addressTab)),
                _fields.Add(nameof(Customer.Country), "Land", _country, "Deutschland steht nicht auf dem Dokument.", _addressTab),
            },
        });
        _billingTab.Content = PageFrame.FormBody(new StackPanel
        {
            Spacing = 4,
            Children =
            {
                _fields.Add(nameof(Customer.PaymentTermDays), "Zahlungsziel (Tage)", _term, "Gilt für neue Rechnungen an diesen Kunden.", _billingTab),
                _fields.Add(nameof(Customer.VatId), "USt-IdNr. des Kunden", _vatId, "Für Rechnungen innerhalb der EU (Reverse Charge).", _billingTab),
                _fields.Add(nameof(Customer.BuyerReference), "Leitweg-ID / Käuferreferenz", _buyerReference, "Für Behörden: steht in jeder E-Rechnung (XRechnung).", _billingTab),
            },
        });
        _documents
            .AddColumn("Nummer", "150", document => DataTable<BillDocument>.TextCell(BillCells.Title(document), isStrong: true))
            .AddColumn("Titel", "2*", document => DataTable<BillDocument>.TextCell(document.Title))
            .AddColumn("Datum", "110", document => DataTable<BillDocument>.TextCell(BillCells.Date(document.Date), "Mat.TextMuted"))
            .AddColumn("Betrag", "130", document => DataTable<BillDocument>.TextCell(BillCells.Money(document.GrossTotal)), alignRight: true)
            .AddColumn("Zustand", "160", document => BillCells.Pill(document));
        _documents.EmptyText = "Noch kein Dokument an diesen Kunden.";
        _documents.ItemActivated += (_, document) => Ui.MainOf(this)?.ShowDocumentForm(document.Id, null, null);
        _documentsTab.Content = _documents;
        _tabs.Items.Add(_generalTab);
        _tabs.Items.Add(_addressTab);
        _tabs.Items.Add(_billingTab);
        _tabs.Items.Add(_documentsTab);
        _save.IsDefault = true;
        _save.Click += async (_, _) => await SaveAsync();
        _back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        _delete.Click += async (_, _) =>
        {
            if (await ConfirmDeleteAsync(this, _customer) && await PageActions.RunAsync(_frame.Message, () => CustomerService.DeleteAsync(_customer.Id)))
            {
                Closed?.Invoke(null);
            }
        };
        _frame.Body = _tabs;
        _frame.SetFooter(PageFrame.FormActions(_save, _back, _delete, _openInMatBill));
        Content = _frame;
    }

    public Action<Customer?>? Closed { get; set; }

    internal TextBox NameBox => _name;

    internal TextBox CityBox => _city;

    internal Button SaveButton => _save;

    internal TabControl Tabs => _tabs;

    internal Button OpenInMatBillButton => _openInMatBill;

    internal static Task<bool> ConfirmDeleteAsync(Control owner, Customer customer) => ConfirmDialog.AskAsync(Ui.WindowOf(owner), $"„{customer.Name}“ löschen?",
        "Der Kunde kommt in den Papierkorb der Bibliothek. Ausgestellte Dokumente behalten ihre Anschrift.", "Löschen", isDestructive: true);

    public void Load(Guid? id)
    {
        _fields.Clear();
        _frame.Message.Hide();
        _customer = (id is { } known ? CustomerService.Find(known) : null) ?? new Customer();
        var isNew = _customer.Revision == 0;
        _frame.TitleText.Text = isNew ? "Neuer Kunde" : _customer.Name;
        _frame.Subtitle = isNew ? "" : $"{_customer.Number} · {_customer.AddressLine}".Trim(' ', '·');
        _kind.SelectedKey = _customer.Kind == CustomerKind.Person ? "person" : "company";
        _name.Text = _customer.Name;
        _number.Text = _customer.Number;
        _number.IsReadOnly = LibraryService.IsServer;
        _contact.Text = _customer.ContactName;
        _email.Text = _customer.Email;
        _phone.Text = _customer.Phone;
        _street.Text = _customer.Street;
        _postalCode.Text = _customer.PostalCode;
        _city.Text = _customer.City;
        _country.Text = _customer.Country;
        _term.Text = _customer.PaymentTermDays?.ToString(CultureInfo.InvariantCulture) ?? "";
        _vatId.Text = _customer.VatId;
        _buyerReference.Text = _customer.BuyerReference;
        _note.Text = _customer.Note;
        _archived.IsChecked = _customer.IsArchived;
        _documents.SetItems(isNew ? [] : CustomerService.DocumentsOf(_customer.Id), document => document.Id, selectFirst: false);
        _documentsTab.IsVisible = !isNew;
        _delete.IsVisible = !isNew;
        OpenInMatBill.Update(_openInMatBill, _customer);
        _save.IsEnabled = _delete.IsEnabled = LibraryService.CanWrite;
        _tabs.SelectedIndex = 0;
    }

    private async Task SaveAsync()
    {
        _fields.Clear();
        int? term = null;
        if ((_term.Text ?? "").Trim().Length > 0)
        {
            if (!int.TryParse(_term.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var days))
            {
                _fields.ShowError(nameof(Customer.PaymentTermDays), "Gib die Tage als ganze Zahl an – oder lass das Feld leer.");
                return;
            }

            term = days;
        }

        var changed = _customer with
        {
            Kind = _kind.SelectedKey == "person" ? CustomerKind.Person : CustomerKind.Company,
            Name = _name.Text ?? "",
            Number = _number.Text ?? "",
            ContactName = _kind.SelectedKey == "person" ? "" : _contact.Text ?? "",
            Email = _email.Text ?? "",
            Phone = _phone.Text ?? "",
            Street = _street.Text ?? "",
            PostalCode = _postalCode.Text ?? "",
            City = _city.Text ?? "",
            Country = _country.Text ?? "",
            PaymentTermDays = term,
            VatId = _vatId.Text ?? "",
            BuyerReference = _buyerReference.Text ?? "",
            Note = _note.Text ?? "",
            IsArchived = _archived.IsChecked == true,
        };
        Customer? saved = null;
        if (await PageActions.RunAsync(_frame.Message, async () => saved = await CustomerService.SaveAsync(changed), fields: _fields) && saved is not null)
        {
            Closed?.Invoke(saved);
        }
    }
}

/// <summary>The products and services positions are taken from.</summary>
public sealed class ProductsPage : UserControl
{
    private readonly PageFrame _frame = new("Artikel", "Deine Leistungen und Produkte mit Preis und Steuersatz. Eine Position übernimmt sie – eine spätere Preisänderung ändert kein Dokument.");
    private readonly EntryList<Product> _list;
    private readonly Button _new = Ui.Button("plus", "Neuer Artikel", "MatButton.Primary");
    private readonly Button _edit = Ui.Button("edit", "Bearbeiten");
    private readonly Button _delete = Ui.Button("trash", "Löschen", "MatButton.Danger");

    public ProductsPage()
    {
        _list = new EntryList<Product>("Artikel suchen", "Artikel", () => ProductService.List(), (product, search) =>
            EntryList<Product>.Has(product.Name, search) || EntryList<Product>.Has(product.Number, search) || EntryList<Product>.Has(product.Description, search), product => product.Id);
        var kind = _list.Toolbar.AddChoice("Art", ["Alle Arten", "Leistungen", "Produkte"], 150);
        var inactive = _list.Toolbar.AddSwitch("Inaktive zeigen");
        var sort = _list.Toolbar.AddChoice("Sortierung", ["Name", "Preis", "Nummer"], 140);
        _list.Arrange = entries =>
        {
            var shown = entries.Where(product => inactive.IsChecked == true || product.IsActive).Where(product => kind.SelectedIndex == 0 || (int)product.Kind == kind.SelectedIndex - 1);
            return sort.SelectedIndex switch
            {
                1 => shown.OrderByDescending(product => product.UnitPrice),
                2 => shown.OrderBy(product => product.Number, StringComparer.Ordinal),
                _ => shown.OrderBy(product => product.Name, StringComparer.CurrentCultureIgnoreCase),
            };
        };
        _list.Table
            .AddColumn("Artikel", "3*", product => new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = product.Name, FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Text = product.IsActive ? product.Description : "inaktiv", FontSize = MatTokens.Type.FsXs, TextTrimming = TextTrimming.CharacterEllipsis }.Themed("MatText.Muted"),
                },
            })
            .AddColumn("Nummer", "110", product => DataTable<Product>.TextCell(product.Number, "Mat.TextMuted"))
            .AddColumn("Einheit", "110", product => DataTable<Product>.TextCell(product.Unit, "Mat.TextMuted"))
            .AddColumn("USt.", "80", product => DataTable<Product>.TextCell($"{ThixBill.Core.Billing.Amount.Quantity(product.TaxRate)} %", "Mat.TextMuted"), alignRight: true)
            .AddColumn("Preis (netto)", "140", product => DataTable<Product>.TextCell(BillCells.Money(product.UnitPrice), isStrong: true), alignRight: true);
        _list.Table.EmptyText = "Noch kein Artikel – lege deine Leistungen an.";
        _list.Table.ItemActivated += (_, product) => Ui.MainOf(this)?.ShowProductForm(product.Id);
        _list.Table.SelectionChanged += (_, _) => UpdateActions();
        _new.Click += (_, _) => Ui.MainOf(this)?.ShowProductForm(null);
        _edit.Click += (_, _) =>
        {
            if (_list.Table.SelectedItem is { } product)
            {
                Ui.MainOf(this)?.ShowProductForm(product.Id);
            }
        };
        _delete.Click += async (_, _) =>
        {
            if (_list.Table.SelectedItem is { } product && await ProductForm.ConfirmDeleteAsync(this, product))
            {
                await PageActions.RunAsync(_frame.Message, () => ProductService.DeleteAsync(product.Id), $"„{product.Name}“ liegt im Papierkorb der Bibliothek.");
                Refresh();
            }
        };
        ActionBar.SetSeparated(_delete, true);
        _frame.SetToolbar(_list.Toolbar);
        _frame.Body = _list.Table;
        _frame.SetFooter(new ActionBar { Children = { _new, _edit, _delete } }, _list.Pager);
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
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);

    private void UpdateActions()
    {
        var chosen = _list.Table.SelectedItem is not null;
        _new.IsEnabled = LibraryService.CanWrite;
        _edit.IsEnabled = chosen;
        _delete.IsEnabled = chosen && LibraryService.CanWrite && !AccessPolicy.IsDeleteDisabled;
    }
}

/// <summary>A product or service: name, number, kind, unit, net price, tax rate (not for a small business), active.</summary>
public sealed class ProductForm : UserControl
{
    private readonly PageFrame _frame = new("Neuer Artikel");
    private readonly FormFields _fields = new();
    private readonly ChoiceCards _kind = new("Art", [
        new CardChoice("service", "briefcase", "Leistung", "Arbeitszeit, Beratung, eine Pauschale."),
        new CardChoice("product", "box", "Produkt", "Eine Ware, ein Gerät, eine Lizenz."),
    ]);
    private readonly TextBox _name = new();
    private readonly TextBox _number = new();
    private readonly TextBox _description = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60 };
    private readonly TextBox _unit = new() { Watermark = "Stunde, Stück, Pauschal, Monat" };
    private readonly TextBox _price = new();
    private readonly TextBox _taxRate = new();
    private readonly MatFormField _taxField;
    private readonly ToggleSwitch _active = new() { OnContent = "", OffContent = "" };
    private readonly Button _save = Ui.Button("save", "Speichern", "MatButton.Primary");
    private readonly Button _back = Ui.Button("back", "Zurück");
    private readonly Button _delete = Ui.Button("trash", "Löschen", "MatButton.Danger");
    private readonly Button _openInMatBill;
    private Product _product = new();

    public ProductForm()
    {
        _openInMatBill = OpenInMatBill.Create(() => _product);
        foreach (var (box, name) in new (Control, string)[] { (_name, "Name"), (_number, "Artikelnummer"), (_description, "Beschreibung"), (_unit, "Einheit"), (_price, "Preis"), (_taxRate, "Steuersatz"), (_active, "Aktiv") })
        {
            AutomationProperties.SetName(box, name);
        }

        _taxField = _fields.Add(nameof(Product.TaxRate), "Steuersatz (%)", _taxRate, "19, 7 oder 0.");
        var body = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                _fields.Add(nameof(Product.Kind), "Art", _kind),
                FormFields.Pair(_fields.Add(nameof(Product.Name), "Bezeichnung", _name), _fields.Add(nameof(Product.Number), "Artikelnummer", _number, "Optional, deine eigene.")),
                _fields.Add(nameof(Product.Description), "Beschreibung", _description, "Steht unter der Bezeichnung auf dem Dokument."),
                FormFields.Pair(_fields.Add(nameof(Product.Unit), "Einheit", _unit), _fields.Add(nameof(Product.UnitPrice), "Preis netto (€)", _price, "Pro Einheit.")),
                _taxField,
                FormFields.SwitchRow("Aktiv", "Wird beim Schreiben eines Dokuments angeboten.", _active, isLast: true),
            },
        };
        _save.IsDefault = true;
        _save.Click += async (_, _) => await SaveAsync();
        _back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        _delete.Click += async (_, _) =>
        {
            if (await ConfirmDeleteAsync(this, _product) && await PageActions.RunAsync(_frame.Message, () => ProductService.DeleteAsync(_product.Id)))
            {
                Closed?.Invoke(null);
            }
        };
        _frame.Body = PageFrame.FormBody(body);
        _frame.SetFooter(PageFrame.FormActions(_save, _back, _delete, _openInMatBill));
        Content = _frame;
    }

    public Action<Product?>? Closed { get; set; }

    internal Button OpenInMatBillButton => _openInMatBill;

    internal TextBox NameBox => _name;

    internal TextBox PriceBox => _price;

    internal Button SaveButton => _save;

    internal static Task<bool> ConfirmDeleteAsync(Control owner, Product product) => ConfirmDialog.AskAsync(Ui.WindowOf(owner), $"„{product.Name}“ löschen?",
        "Der Artikel kommt in den Papierkorb der Bibliothek. Dokumente behalten ihre Positionen.", "Löschen", isDestructive: true);

    public void Load(Guid? id)
    {
        _fields.Clear();
        _frame.Message.Hide();
        var company = CompanyService.Get();
        _product = (id is { } known ? ProductService.Find(known) : null) ?? new Product { TaxRate = company.DefaultTaxRate };
        var isNew = _product.Revision == 0;
        _frame.TitleText.Text = isNew ? "Neuer Artikel" : _product.Name;
        _kind.SelectedKey = _product.Kind == ProductKind.Product ? "product" : "service";
        _name.Text = _product.Name;
        _number.Text = _product.Number;
        _description.Text = _product.Description;
        _unit.Text = _product.Unit;
        _price.Text = BillCells.Edit(_product.UnitPrice, _product.UnitPrice == Math.Round(_product.UnitPrice, 2) ? 2 : 4);
        _taxRate.Text = ThixBill.Core.Billing.Amount.Quantity(_product.TaxRate);
        _taxField.IsVisible = !company.SmallBusiness;
        _active.IsChecked = _product.IsActive;
        _delete.IsVisible = !isNew;
        OpenInMatBill.Update(_openInMatBill, _product);
        _save.IsEnabled = _delete.IsEnabled = LibraryService.CanWrite;
    }

    private async Task SaveAsync()
    {
        _fields.Clear();
        if (BillCells.Parse(_price.Text) is not { } price)
        {
            _fields.ShowError(nameof(Product.UnitPrice), "Gib den Preis an, z. B. 95,00.");
            return;
        }

        if (BillCells.Parse(_taxRate.Text) is not { } rate)
        {
            _fields.ShowError(nameof(Product.TaxRate), "Gib den Steuersatz an, z. B. 19.");
            return;
        }

        var changed = _product with
        {
            Kind = _kind.SelectedKey == "product" ? ProductKind.Product : ProductKind.Service,
            Name = _name.Text ?? "",
            Number = _number.Text ?? "",
            Description = _description.Text ?? "",
            Unit = _unit.Text ?? "",
            UnitPrice = price,
            TaxRate = CompanyService.Get().SmallBusiness ? 0m : rate,
            IsActive = _active.IsChecked == true,
        };
        Product? saved = null;
        if (await PageActions.RunAsync(_frame.Message, async () => saved = await ProductService.SaveAsync(changed), fields: _fields) && saved is not null)
        {
            Closed?.Invoke(saved);
        }
    }
}
