using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using MatBill.Controls;
using MatBill.Domain.Billing;
using MatBill.Core.Business;
using MatBill.Core.Infrastructure;
using MatBill.Core.Models;
using MatBill.Dialogs;

namespace MatBill.Pages;

/// <summary>
/// The company of the library (Firma.json, the same on every computer): tabs Firma, Bank und Steuer, Papier (logo, colour, layout, a sample invoice drawn as
/// the PDF), Nummernkreise (with a preview of the next number), Texte, Kategorien. A MatBill library shows MatBill's company read only.
/// </summary>
public sealed class CompanyPage : UserControl
{
    public const string PaperTab = "paper";

    private readonly PageFrame _frame = new("Firma", "Wer die Dokumente schreibt. Die Firmendaten liegen in der Bibliothek (Firma.json) – jeder Computer nutzt dieselben.");
    private readonly FormFields _fields = new();
    private readonly TabControl _tabs = new();
    private readonly TabItem _companyTab = new() { Header = "Firma" };
    private readonly TabItem _bankTab = new() { Header = "Bank und Steuer" };
    private readonly TabItem _paperTab = new() { Header = "Papier" };
    private readonly TabItem _numbersTab = new() { Header = "Nummernkreise" };
    private readonly TabItem _textsTab = new() { Header = "Texte" };
    private readonly TabItem _categoriesTab = new() { Header = "Kategorien" };
    private readonly Dictionary<string, TextBox> _boxes = [];
    private readonly ToggleSwitch _smallBusiness = new() { OnContent = "", OffContent = "" };
    private readonly ToggleSwitch _zugferd = new() { OnContent = "", OffContent = "" };
    private readonly ComboBox _position = new() { MinWidth = 180, ItemsSource = new[] { "Links", "Mitte", "Rechts" } };
    private readonly ComboBox _logoSize = new() { MinWidth = 180, ItemsSource = new[] { "Klein", "Mittel", "Groß" } };
    private readonly ComboBox _design = new() { MinWidth = 180, ItemsSource = new[] { "Klassisch", "Linien", "Akzent" } };
    private readonly TextBlock _logoText = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _chooseLogo = Ui.Button("image", "Logo wählen …");
    private readonly Button _removeLogo = Ui.Button("x", "Logo entfernen");
    private readonly PaperView _sample = new() { PageWidth = 520 };
    private readonly TextBlock _numberPreview = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _save = Ui.Button("save", "Speichern", "MatButton.Primary");
    private readonly Button _preview = Ui.Button("eye", "Vorschau aktualisieren");
    private Company _company = new();

    public CompanyPage()
    {
        _companyTab.Content = Body(
            Pair("Name", nameof(Company.Name), "Name der Firma", "NameLine2", "Zweite Zeile", "z. B. der Name der Inhaberin unter dem Firmennamen."),
            Single(nameof(Company.Manager), "Inhaber / Geschäftsführer", "Eine Zeile der Fußzeile, z. B. „Inhaberin: Erika Mustermann“.", _companyTab),
            Single(nameof(Company.Street), "Straße und Hausnummer", null, _companyTab),
            Pair(nameof(Company.PostalCode), nameof(Company.PostalCode), "PLZ", nameof(Company.City), "Ort", null),
            Single(nameof(Company.Country), "Land", null, _companyTab),
            Pair(nameof(Company.Email), nameof(Company.Email), "E-Mail", nameof(Company.Phone), "Telefon", null),
            Single(nameof(Company.Website), "Website", null, _companyTab));
        _bankTab.Content = Body(
            FormFields.Section("Bank", isFirst: true),
            Pair(nameof(Company.BankName), nameof(Company.BankName), "Bank", nameof(Company.AccountHolder), "Kontoinhaber", "Leer: der Name der Firma."),
            Pair(nameof(Company.Iban), nameof(Company.Iban), "IBAN", nameof(Company.Bic), "BIC", null),
            FormFields.Section("Steuer"),
            Pair(nameof(Company.TaxNumber), nameof(Company.TaxNumber), "Steuernummer", nameof(Company.VatId), "USt-IdNr.", "Eine Rechnung braucht eins von beiden."),
            Single(nameof(Company.Register), "Handelsregister", "z. B. „Amtsgericht München, HRB 12345“.", _bankTab),
            FormFields.SwitchRow("Kleinunternehmer (§ 19 UStG)", "Keine Umsatzsteuer auf den Dokumenten; sie nennen den Grund.", _smallBusiness),
            Single(nameof(Company.SmallBusinessNote), "Hinweis für Kleinunternehmer", null, _bankTab),
            Single(nameof(Company.DefaultTaxRate), "Steuersatz für neue Positionen (%)", null, _bankTab),
            FormFields.SwitchRow("E-Rechnung im PDF (ZUGFeRD)", "Jede ausgestellte Rechnung ist ein PDF/A-3 mit den strukturierten Daten (EN 16931) darin.", _zugferd, isLast: true));

        _chooseLogo.Click += async (_, _) =>
        {
            var files = await FilePicker.OpenAsync(this, "Logo wählen", "Bilder", CompanyService.LogoExtensions, allowMultiple: false);
            if (files.Count == 1 && await PageActions.RunAsync(_frame.Message, async () => _company = await CompanyService.SetLogoAsync(files[0]), "Das Logo ist gespeichert."))
            {
                ShowLogo();
                await ShowSampleAsync();
            }
        };
        _removeLogo.Click += async (_, _) =>
        {
            if (await PageActions.RunAsync(_frame.Message, async () => _company = await CompanyService.SetLogoAsync(null), "Das Logo ist entfernt – der Name steht im Kopf."))
            {
                ShowLogo();
                await ShowSampleAsync();
            }
        };
        _logoText.Themed("MatText.Muted");
        _preview.Click += async (_, _) => await ShowSampleAsync();
        foreach (var (control, name) in new (Control, string)[] { (_position, "Position des Logos"), (_logoSize, "Größe des Logos"), (_design, "Gestaltung"), (_smallBusiness, "Kleinunternehmer"), (_zugferd, "ZUGFeRD") })
        {
            AutomationProperties.SetName(control, name);
        }

        var paperSettings = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                FormFields.Section("Logo", isFirst: true),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _chooseLogo, _removeLogo } },
                _logoText,
                _fields.Add(nameof(Company.LogoPosition), "Position", _position, tab: _paperTab),
                _fields.Add(nameof(Company.LogoSize), "Größe", _logoSize, tab: _paperTab),
                FormFields.Section("Gestaltung"),
                _fields.Add(nameof(Company.Design), "Stil", _design, tab: _paperTab),
                Single(nameof(Company.AccentColor), "Farbe", "Überschriften und Summe, z. B. #1E3A8A.", _paperTab),
                Single(nameof(Company.Signature), "Gruß in Handschrift", "Unter dem Schlusstext, z. B. „Danke!“; leer: keiner.", _paperTab),
                new ActionBar { Margin = new Thickness(0, 8, 0, 0), Children = { _preview } },
            },
        };
        var settingsScroll = new ScrollViewer { Content = paperSettings, Padding = new Thickness(0, 0, 16, 0), HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        _paperTab.Content = new Grid { ColumnDefinitions = new ColumnDefinitions("380,16,*"), Children = { settingsScroll, Ui.Cell(_sample, 0, 2) } };

        _numberPreview.Themed("MatText.Muted");
        _numbersTab.Content = Body(
            Single(nameof(Company.InvoiceNumberPattern), "Rechnungen", "{YYYY} Jahr, {YY} zweistellig, {MM} Monat, {NNNN} Zähler – mit Jahr beginnt er jedes Jahr bei 1.", _numbersTab),
            Single(nameof(Company.QuoteNumberPattern), "Angebote", null, _numbersTab),
            Single(nameof(Company.CustomerNumberPattern), "Kunden", null, _numbersTab),
            _numberPreview,
            FormFields.Section("Fristen"),
            Pair(nameof(Company.PaymentTermDays), nameof(Company.PaymentTermDays), "Zahlungsziel (Tage)", nameof(Company.QuoteValidityDays), "Angebote gültig (Tage)", null));
        foreach (var key in new[] { nameof(Company.InvoiceNumberPattern), nameof(Company.QuoteNumberPattern), nameof(Company.CustomerNumberPattern) })
        {
            _boxes[key].TextChanged += (_, _) => ShowNumberPreview();
        }

        _textsTab.Content = Body(
            FormFields.Section("Rechnungen", isFirst: true),
            Multi(nameof(Company.InvoiceIntroText), "Einleitung", null),
            Multi(nameof(Company.InvoiceTerms), "Zahlungsbedingungen", "{Days} = Tage des Zahlungsziels, {DueDate} = Fälligkeit."),
            Multi(nameof(Company.InvoiceClosingText), "Schlusstext", null),
            FormFields.Section("Angebote"),
            Multi(nameof(Company.QuoteIntroText), "Einleitung", null),
            Multi(nameof(Company.QuoteTerms), "Bedingungen", "{ValidUntil} = Gültig bis."),
            Multi(nameof(Company.QuoteClosingText), "Schlusstext", null));
        _categoriesTab.Content = Body(Multi(nameof(Company.ExpenseCategories), "Kategorien der Ausgaben", "Eine je Zeile."));

        foreach (var tab in new[] { _companyTab, _bankTab, _paperTab, _numbersTab, _textsTab, _categoriesTab })
        {
            _tabs.Items.Add(tab);
        }

        _tabs.SelectionChanged += async (_, _) =>
        {
            if (_tabs.SelectedItem == _paperTab && _sample.PageCount == 0)
            {
                await ShowSampleAsync();
            }
        };
        _save.IsDefault = true;
        _save.Click += async (_, _) => await SaveAsync();
        _frame.Body = _tabs;
        _frame.SetFooter(new ActionBar { Children = { _save } });
        Content = _frame;
        Ui.WhileShown(this, () => { }, () => { }, Load);
    }

    internal TextBox Box(string key) => _boxes[key];

    internal Button SaveButton => _save;

    internal TabControl Tabs => _tabs;

    public void ShowMessage(string message, InfoSeverity severity) => _frame.Message.Show(message, severity);

    public void SelectTab(string tab) => _tabs.SelectedItem = tab == PaperTab ? _paperTab : _companyTab;

    public void Load()
    {
        _fields.Clear();
        _company = CompanyService.Get();
        foreach (var (key, box) in _boxes)
        {
            box.Text = Value(key);
        }

        _smallBusiness.IsChecked = _company.SmallBusiness;
        _zugferd.IsChecked = _company.ZugferdPdf;
        _position.SelectedIndex = (int)_company.LogoPosition;
        _logoSize.SelectedIndex = (int)_company.LogoSize;
        _design.SelectedIndex = (int)_company.Design;
        ShowLogo();
        ShowNumberPreview();

        // the sample shows the company as it is now: drawn again at once when its tab is open (after a save on it), else when the tab opens
        _sample.Clear();
        if (_tabs.SelectedItem == _paperTab)
        {
            _ = ShowSampleAsync();
        }

        var readOnly = LibraryService.IsServer || !LibraryService.CanWrite;
        _save.IsEnabled = _chooseLogo.IsEnabled = _removeLogo.IsEnabled = !readOnly && LibraryService.Current is not null;
        if (LibraryService.Current is null)
        {
            _frame.Message.Show("Es ist keine Bibliothek geöffnet.", InfoSeverity.Info);
        }
        else if (LibraryService.IsServer)
        {
            _frame.Message.Show("Die Firmendaten dieser Bibliothek kommen aus MatBill und werden dort geändert (Einstellungen › Firma).", InfoSeverity.Info);
        }
        else if (_company.Missing.Count > 0)
        {
            _frame.Message.Show($"Zum Ausstellen fehlt noch: {string.Join(", ", _company.Missing)}.", InfoSeverity.Warning);
        }
        else
        {
            _frame.Message.Hide();
        }
    }

    private Company Gather()
    {
        string Text(string key) => (_boxes[key].Text ?? "").Trim();
        int Number(string key, int fallback) => int.TryParse(Text(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;
        return _company with
        {
            Name = Text(nameof(Company.Name)),
            NameLine2 = Text("NameLine2"),
            Manager = Text(nameof(Company.Manager)),
            Street = Text(nameof(Company.Street)),
            PostalCode = Text(nameof(Company.PostalCode)),
            City = Text(nameof(Company.City)),
            Country = Text(nameof(Company.Country)),
            Email = Text(nameof(Company.Email)),
            Phone = Text(nameof(Company.Phone)),
            Website = Text(nameof(Company.Website)),
            BankName = Text(nameof(Company.BankName)),
            AccountHolder = Text(nameof(Company.AccountHolder)),
            Iban = Text(nameof(Company.Iban)),
            Bic = Text(nameof(Company.Bic)),
            TaxNumber = Text(nameof(Company.TaxNumber)),
            VatId = Text(nameof(Company.VatId)),
            Register = Text(nameof(Company.Register)),
            SmallBusiness = _smallBusiness.IsChecked == true,
            SmallBusinessNote = Text(nameof(Company.SmallBusinessNote)),
            DefaultTaxRate = BillCells.Parse(Text(nameof(Company.DefaultTaxRate))) ?? -1m,
            ZugferdPdf = _zugferd.IsChecked == true,
            LogoPosition = (LogoPosition)Math.Max(0, _position.SelectedIndex),
            LogoSize = (LogoSize)Math.Max(0, _logoSize.SelectedIndex),
            Design = (DocumentDesign)Math.Max(0, _design.SelectedIndex),
            AccentColor = Text(nameof(Company.AccentColor)),
            Signature = Text(nameof(Company.Signature)),
            InvoiceNumberPattern = Text(nameof(Company.InvoiceNumberPattern)),
            QuoteNumberPattern = Text(nameof(Company.QuoteNumberPattern)),
            CustomerNumberPattern = Text(nameof(Company.CustomerNumberPattern)),
            PaymentTermDays = Number(nameof(Company.PaymentTermDays), -1),
            QuoteValidityDays = Number(nameof(Company.QuoteValidityDays), -1),
            InvoiceIntroText = _boxes[nameof(Company.InvoiceIntroText)].Text ?? "",
            InvoiceTerms = _boxes[nameof(Company.InvoiceTerms)].Text ?? "",
            InvoiceClosingText = _boxes[nameof(Company.InvoiceClosingText)].Text ?? "",
            QuoteIntroText = _boxes[nameof(Company.QuoteIntroText)].Text ?? "",
            QuoteTerms = _boxes[nameof(Company.QuoteTerms)].Text ?? "",
            QuoteClosingText = _boxes[nameof(Company.QuoteClosingText)].Text ?? "",
            ExpenseCategories = [.. (_boxes[nameof(Company.ExpenseCategories)].Text ?? "").Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0)],
        };
    }

    private async Task SaveAsync()
    {
        if (await PageActions.RunAsync(_frame.Message, async () => _company = await CompanyService.SaveAsync(Gather()), "Die Firmendaten sind gespeichert.", _fields))
        {
            Load();
            _frame.Message.Show("Die Firmendaten sind gespeichert.", InfoSeverity.Success);
        }
    }

    private async Task ShowSampleAsync()
    {
        if (LibraryService.Current is null)
        {
            return;
        }

        var company = Gather();
        if (!InvoicePdfColour(company.AccentColor))
        {
            company = company with { AccentColor = _company.AccentColor };
        }

        await _sample.ShowAsync(() => CompanyService.SamplePagesAsync(company with { DefaultTaxRate = company.DefaultTaxRate < 0 ? 19m : company.DefaultTaxRate, PaymentTermDays = Math.Max(0, company.PaymentTermDays) }));
    }

    private static bool InvoicePdfColour(string value) => MatBill.Core.Documents.InvoicePdf.IsColour(value);

    private void ShowLogo()
    {
        _logoText.Text = _company.LogoFile.Length > 0 ? $"In der Bibliothek: {_company.LogoFile}" : "Kein Logo – der Name der Firma steht im Kopf.";
        _removeLogo.IsVisible = _company.LogoFile.Length > 0;
    }

    private void ShowNumberPreview()
    {
        var today = AppClock.Today;
        string Preview(string key)
        {
            var pattern = (_boxes[key].Text ?? "").Trim();
            return NumberPattern.Problem(pattern) is { } problem ? NumberPattern.Describe(problem) : NumberPattern.Format(pattern, today, 1);
        }

        _numberPreview.Text = $"So sehen sie aus: {Preview(nameof(Company.InvoiceNumberPattern))} · {Preview(nameof(Company.QuoteNumberPattern))} · {Preview(nameof(Company.CustomerNumberPattern))}";
    }

    private string Value(string key) => key switch
    {
        nameof(Company.Name) => _company.Name,
        "NameLine2" => _company.NameLine2,
        nameof(Company.Manager) => _company.Manager,
        nameof(Company.Street) => _company.Street,
        nameof(Company.PostalCode) => _company.PostalCode,
        nameof(Company.City) => _company.City,
        nameof(Company.Country) => _company.Country,
        nameof(Company.Email) => _company.Email,
        nameof(Company.Phone) => _company.Phone,
        nameof(Company.Website) => _company.Website,
        nameof(Company.BankName) => _company.BankName,
        nameof(Company.AccountHolder) => _company.AccountHolder,
        nameof(Company.Iban) => _company.Iban,
        nameof(Company.Bic) => _company.Bic,
        nameof(Company.TaxNumber) => _company.TaxNumber,
        nameof(Company.VatId) => _company.VatId,
        nameof(Company.Register) => _company.Register,
        nameof(Company.SmallBusinessNote) => _company.SmallBusinessNote,
        nameof(Company.DefaultTaxRate) => Amount.Quantity(_company.DefaultTaxRate),
        nameof(Company.AccentColor) => _company.AccentColor,
        nameof(Company.Signature) => _company.Signature,
        nameof(Company.InvoiceNumberPattern) => _company.InvoiceNumberPattern,
        nameof(Company.QuoteNumberPattern) => _company.QuoteNumberPattern,
        nameof(Company.CustomerNumberPattern) => _company.CustomerNumberPattern,
        nameof(Company.PaymentTermDays) => _company.PaymentTermDays.ToString(CultureInfo.InvariantCulture),
        nameof(Company.QuoteValidityDays) => _company.QuoteValidityDays.ToString(CultureInfo.InvariantCulture),
        nameof(Company.InvoiceIntroText) => _company.InvoiceIntroText,
        nameof(Company.InvoiceTerms) => _company.InvoiceTerms,
        nameof(Company.InvoiceClosingText) => _company.InvoiceClosingText,
        nameof(Company.QuoteIntroText) => _company.QuoteIntroText,
        nameof(Company.QuoteTerms) => _company.QuoteTerms,
        nameof(Company.QuoteClosingText) => _company.QuoteClosingText,
        nameof(Company.ExpenseCategories) => string.Join("\n", _company.ExpenseCategories),
        _ => "",
    };

    private TextBox NewBox(string key, string label, bool multiLine = false)
    {
        var box = multiLine ? new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 76 } : new TextBox();
        AutomationProperties.SetName(box, label);
        _boxes[key] = box;
        return box;
    }

    private MatFormField Single(string key, string label, string? hint, TabItem tab) => _fields.Add(key, label, NewBox(key, label), hint, tab);

    private MatFormField Multi(string key, string label, string? hint) => _fields.Add(key, label, NewBox(key, label, multiLine: true), hint, CurrentTab(key));

    private Grid Pair(string _, string left, string leftLabel, string right, string rightLabel, string? rightHint)
    {
        var tab = CurrentTab(left);
        return FormFields.Pair(_fields.Add(left, leftLabel, NewBox(left, leftLabel), tab: tab), _fields.Add(right, rightLabel, NewBox(right, rightLabel), rightHint, tab));
    }

    private TabItem CurrentTab(string key) => key switch
    {
        nameof(Company.BankName) or nameof(Company.Iban) or nameof(Company.TaxNumber) => _bankTab,
        nameof(Company.PaymentTermDays) => _numbersTab,
        nameof(Company.ExpenseCategories) => _categoriesTab,
        _ when key.StartsWith("Invoice", StringComparison.Ordinal) || key.StartsWith("Quote", StringComparison.Ordinal) => _textsTab,
        _ => _companyTab,
    };

    private static ScrollViewer Body(params Control[] children)
    {
        var panel = new StackPanel { Spacing = 4 };
        foreach (var child in children)
        {
            panel.Children.Add(child);
        }

        return PageFrame.FormBody(panel, 860);
    }
}
