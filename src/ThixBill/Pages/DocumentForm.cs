using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixBill.Controls;
using ThixBill.Core.Billing;
using ThixBill.Core.Business;
using ThixBill.Core.Infrastructure;
using ThixBill.Core.Models;
using ThixBill.Dialogs;

namespace ThixBill.Pages;

/// <summary>
/// One invoice, cancellation or quote. A draft is a form in tabs – Dokument (recipient, dates, positions), Texte, Vorschau (the paper as the PDF draws it) –
/// with Speichern, Ausstellen, Zurück and, apart, Löschen. An issued document is read: its paper, its payments (an invoice), its history, and the actions
/// that are left (PDF, e-invoice, payment, answer of a quote, cancel). Only the fields that matter for the type show.
/// </summary>
public sealed class DocumentForm : UserControl
{
    private readonly PageFrame _frame = new("Rechnung");
    private readonly FormFields _fields = new();
    private readonly TabControl _tabs = new();
    private readonly TabItem _documentTab = new() { Header = "Dokument" };
    private readonly TabItem _textsTab = new() { Header = "Texte" };
    private readonly TabItem _previewTab = new() { Header = "Vorschau" };
    private readonly TabItem _paymentsTab = new() { Header = "Zahlungen" };
    private readonly TabItem _historyTab = new() { Header = "Verlauf" };

    // the draft
    private readonly Button _chooseCustomer = Ui.Button("users", "Kunde wählen …");
    private readonly TextBlock _customerText = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
    private readonly TextBox _recipientName = new();
    private readonly TextBox _recipientContact = new();
    private readonly TextBox _recipientStreet = new();
    private readonly TextBox _recipientPostalCode = new();
    private readonly TextBox _recipientCity = new();
    private readonly TextBox _recipientCountry = new();
    private readonly TextBox _recipientEmail = new();
    private readonly TextBox _title = new();
    private readonly TextBox _date = new() { Watermark = "TT.MM.JJJJ" };
    private readonly TextBox _serviceFrom = new() { Watermark = "TT.MM.JJJJ" };
    private readonly TextBox _serviceTo = new() { Watermark = "leer: ein Tag" };
    private readonly TextBox _paymentTerm = new();
    private readonly TextBox _validUntil = new() { Watermark = "TT.MM.JJJJ" };
    private readonly TextBox _buyerReference = new();
    private readonly StackPanel _invoiceFields = new() { Spacing = 4 };
    private readonly StackPanel _quoteFields = new() { Spacing = 4 };
    private readonly LineEditor _lines = new();
    private readonly TextBox _intro = MultiLine();
    private readonly TextBox _terms = MultiLine();
    private readonly TextBox _closing = MultiLine();
    private readonly TextBox _note = MultiLine();
    private readonly MatFormField _termsField;
    private readonly PaperView _paper = new();
    private readonly Control _draftBody;

    // the issued document
    private readonly PaperView _issuedPaper = new();
    private readonly InfoBar _issuedNote = new();
    private readonly DockPanel _issuedView;
    private readonly DataTable<Payment> _payments = new("Zahlungen");
    private readonly TextBox _paymentDate = new() { Watermark = "TT.MM.JJJJ" };
    private readonly TextBox _paymentAmount = new();
    private readonly ComboBox _paymentMethod = new() { MinWidth = 170, ItemsSource = new[] { "Überweisung", "Bar", "Lastschrift", "PayPal", "Karte", "Verrechnung" }, SelectedIndex = 0 };
    private readonly TextBox _paymentNote = new();
    private readonly Button _addPayment = Ui.Button("plus", "Zahlung erfassen", "MatButton.Primary");
    private readonly Button _removePayment = Ui.Button("undo", "Zahlung zurücknehmen", "MatButton.Danger");
    private readonly TextBlock _paymentSummary = new() { FontWeight = FontWeight.SemiBold };
    private readonly StackPanel _paymentEntry = new() { Spacing = 4 };
    private readonly StackPanel _history = new() { Spacing = 6 };

    // the actions
    private readonly Button _save = Ui.Button("save", "Speichern", "MatButton.Primary");
    private readonly Button _issue = Ui.Button("check", "Ausstellen");
    private readonly Button _openPdf = Ui.Button("file-text", "PDF öffnen", "MatButton.Primary");
    private readonly Button _savePdf = Ui.Button("download", "PDF speichern …");
    private readonly Button _xml = Ui.Button("code", "E-Rechnung …");
    private readonly Button _sent = Ui.Button("mail", "Als versendet");
    private readonly Button _accept = Ui.Button("check-circle", "Angenommen");
    private readonly Button _decline = Ui.Button("x-circle", "Abgelehnt");
    private readonly Button _reopen = Ui.Button("refresh", "Wieder offen");
    private readonly Button _toInvoice = Ui.Button("file-text", "In Rechnung übernehmen");
    private readonly Button _duplicate = Ui.Button("copy", "Duplizieren");
    private readonly Button _back = Ui.Button("back", "Zurück");
    private readonly Button _delete = Ui.Button("trash", "Löschen", "MatButton.Danger");
    private readonly Button _cancel = Ui.Button("x-circle", "Stornieren …", "MatButton.Danger");

    private readonly Button _openInMatBill;

    private BillDocument _document = new();

    /// <summary>An action of the form runs: a second click (on the same or another button) waits for nothing and does nothing – it would start from the state before.</summary>
    private bool _busy;
    private bool _isLoading;
    private bool _isDirty;

    public DocumentForm()
    {
        _openInMatBill = OpenInMatBill.Create(() => _document);
        foreach (var (box, name) in new (Control, string)[]
        {
            (_recipientName, "Empfänger"), (_recipientContact, "Ansprechpartner"), (_recipientStreet, "Straße"), (_recipientPostalCode, "PLZ"), (_recipientCity, "Ort"),
            (_recipientCountry, "Land"), (_recipientEmail, "E-Mail"), (_title, "Titel"), (_date, "Datum"), (_serviceFrom, "Leistung ab"), (_serviceTo, "Leistung bis"),
            (_paymentTerm, "Zahlungsziel in Tagen"), (_validUntil, "Gültig bis"), (_buyerReference, "Ihre Referenz"), (_intro, "Einleitung"), (_terms, "Bedingungen"),
            (_closing, "Schlusstext"), (_note, "Notiz"), (_paymentDate, "Datum der Zahlung"), (_paymentAmount, "Betrag"), (_paymentMethod, "Zahlungsart"), (_paymentNote, "Notiz zur Zahlung"),
        })
        {
            AutomationProperties.SetName(box, name);
            if (box is TextBox text)
            {
                text.TextChanged += (_, _) => MarkDirty();
            }
        }

        _lines.Changed += (_, _) => MarkDirty();
        _lines.ProductsRequested += async (_, _) => await AddProductsAsync();
        _chooseCustomer.Click += async (_, _) => await ChooseCustomerAsync();
        _customerText.Themed("MatText.Muted");

        var customerRow = new StackPanel { Orientation = Orientation.Horizontal, Children = { _chooseCustomer, _customerText }, Margin = new Thickness(0, 0, 0, 8) };
        var recipient = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                FormFields.Section("Empfänger", isFirst: true),
                customerRow,
                FormFields.Pair(_fields.Add("Recipient", "Name", _recipientName, tab: _documentTab), _fields.Add("Contact", "Ansprechpartner", _recipientContact, tab: _documentTab)),
                _fields.Add("Street", "Straße und Hausnummer", _recipientStreet, tab: _documentTab),
                FormFields.Pair(_fields.Add("PostalCode", "PLZ", _recipientPostalCode, tab: _documentTab), _fields.Add("City", "Ort", _recipientCity, tab: _documentTab)),
                FormFields.Pair(_fields.Add("Country", "Land", _recipientCountry, tab: _documentTab), _fields.Add("Email", "E-Mail", _recipientEmail, tab: _documentTab)),
            },
        };
        _invoiceFields.Children.Add(FormFields.Pair(
            _fields.Add(nameof(BillDocument.ServiceFrom), "Leistungsdatum (ab)", _serviceFrom, "Eine deutsche Rechnung nennt das Datum der Leistung.", _documentTab),
            _fields.Add(nameof(BillDocument.ServiceTo), "Leistung bis", _serviceTo, "Für einen Leistungszeitraum.", _documentTab)));
        _invoiceFields.Children.Add(FormFields.Pair(
            _fields.Add(nameof(BillDocument.PaymentTermDays), "Zahlungsziel (Tage)", _paymentTerm, "0 = sofort fällig.", _documentTab),
            _fields.Add(nameof(BillDocument.BuyerReference), "Ihre Referenz / Leitweg-ID", _buyerReference, "Steht in der E-Rechnung (BT-10).", _documentTab)));
        _quoteFields.Children.Add(_fields.Add(nameof(BillDocument.ValidUntil), "Gültig bis", _validUntil, tab: _documentTab));
        var facts = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                FormFields.Section("Dokument"),
                FormFields.Pair(_fields.Add(nameof(BillDocument.Title), "Titel", _title, tab: _documentTab), _fields.Add(nameof(BillDocument.Date), "Datum", _date, "Beim Ausstellen wird es heute.", _documentTab)),
                _invoiceFields,
                _quoteFields,
                FormFields.Section("Positionen"),
                _lines,
            },
        };
        _documentTab.Content = PageFrame.FormBody(new StackPanel { Spacing = 8, Children = { recipient, facts } }, 1100);

        _termsField = _fields.Add(nameof(BillDocument.Terms), "Zahlungsbedingungen", _terms, "{Days} = Tage des Zahlungsziels, {DueDate} = Fälligkeit.", _textsTab);
        _textsTab.Content = PageFrame.FormBody(new StackPanel
        {
            Spacing = 4,
            Children =
            {
                _fields.Add(nameof(BillDocument.IntroText), "Einleitung", _intro, tab: _textsTab),
                _termsField,
                _fields.Add(nameof(BillDocument.ClosingText), "Schlusstext", _closing, tab: _textsTab),
                _fields.Add(nameof(BillDocument.Note), "Interne Notiz", _note, "Nur für dich und deine Kollegen – steht nie auf dem Papier.", _textsTab),
            },
        }, 900);
        _previewTab.Content = _paper;
        _tabs.SelectionChanged += async (_, _) =>
        {
            if (_tabs.SelectedItem == _previewTab && _document.IsDraft)
            {
                await _paper.ShowAsync(() => DocumentService.PreviewAsync(Gather()));
            }
        };

        // the payments of an issued invoice
        _payments
            .AddColumn("Datum", "120", payment => DataTable<Payment>.TextCell(BillCells.Date(payment.Date)))
            .AddColumn("Art", "2*", payment => DataTable<Payment>.TextCell(payment.Method))
            .AddColumn("Notiz", "3*", payment => DataTable<Payment>.TextCell(payment.Note, "Mat.TextMuted"))
            .AddColumn("Betrag", "140", payment => DataTable<Payment>.TextCell(BillCells.Money(payment.Amount), isStrong: true), alignRight: true);
        _payments.EmptyText = "Noch keine Zahlung.";
        _payments.MinHeight = 140;
        _payments.SelectionChanged += (_, _) => _removePayment.IsEnabled = _payments.SelectedItem is not null && LibraryService.CanWrite;
        _addPayment.Click += async (_, _) => await OnceAsync(AddPaymentAsync);
        _removePayment.Click += async (_, _) => await OnceAsync(RemovePaymentAsync);
        ActionBar.SetSeparated(_removePayment, true);
        _paymentEntry.Children.Add(FormFields.Section("Zahlung erfassen"));
        _paymentEntry.Children.Add(FormFields.Pair(_fields.Add(nameof(Payment.Date), "Datum", _paymentDate, tab: _paymentsTab), _fields.Add(nameof(Payment.Amount), "Betrag (€)", _paymentAmount, tab: _paymentsTab)));
        _paymentEntry.Children.Add(FormFields.Pair(_fields.Add("Method", "Zahlungsart", _paymentMethod, tab: _paymentsTab), _fields.Add("PaymentNote", "Notiz", _paymentNote, tab: _paymentsTab)));
        _paymentsTab.Content = PageFrame.FormBody(new StackPanel
        {
            Spacing = 10,
            Children = { _paymentSummary, _payments, new ActionBar { Children = { _addPayment, _removePayment } }, _paymentEntry },
        }, 900);
        _historyTab.Content = PageFrame.FormBody(_history, 900);

        _tabs.Items.Add(_documentTab);
        _tabs.Items.Add(_textsTab);
        _tabs.Items.Add(_previewTab);
        _tabs.Items.Add(_paymentsTab);
        _tabs.Items.Add(_historyTab);
        _draftBody = _tabs;

        _save.IsDefault = true;
        _save.Click += async (_, _) => await OnceAsync(SaveAsync);
        _issue.Click += async (_, _) => await OnceAsync(IssueAsync);
        _openPdf.Click += async (_, _) => await PageActions.RunAsync(_frame.Message, async () => await PageActions.OpenBytesAsync(await DocumentService.PdfAsync(_document), DocumentService.FileNameOf(_document, ".pdf")));
        _savePdf.Click += async (_, _) => await SavePdfAsync(this, _frame.Message, _document);
        _xml.Click += async (_, _) => await SaveXmlAsync();
        _sent.Click += async (_, _) => await OnceAsync(() => ActAsync(() => DocumentService.MarkSentAsync(_document.Id), "Als versendet vermerkt."));
        _accept.Click += async (_, _) => await OnceAsync(() => ActAsync(() => DocumentService.SetQuoteStatusAsync(_document.Id, DocumentStatus.Accepted), "Das Angebot ist angenommen."));
        _decline.Click += async (_, _) => await OnceAsync(() => ActAsync(() => DocumentService.SetQuoteStatusAsync(_document.Id, DocumentStatus.Declined), "Das Angebot ist abgelehnt."));
        _reopen.Click += async (_, _) => await OnceAsync(() => ActAsync(() => DocumentService.SetQuoteStatusAsync(_document.Id, DocumentStatus.Open), "Das Angebot ist wieder offen."));
        _toInvoice.Click += async (_, _) =>
        {
            BillDocument? invoice = null;
            if (await PageActions.RunAsync(_frame.Message, async () => invoice = await DocumentService.InvoiceQuoteAsync(_document.Id)) && invoice is not null)
            {
                Load(invoice.Id, null, null);
                _frame.Message.Show($"Der Rechnungsentwurf aus Angebot {DocumentService.Find(invoice.QuoteId ?? Guid.Empty)?.Number} ist angelegt. Prüfe ihn und stelle ihn aus.", InfoSeverity.Success);
            }
        };
        _duplicate.Click += (_, _) => LoadCopy(DocumentService.CopyOf(_document));
        _back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        _delete.Click += async (_, _) =>
        {
            if (await ConfirmDeleteAsync(this, _document) && await PageActions.RunAsync(_frame.Message, () => DocumentService.DeleteDraftAsync(_document.Id)))
            {
                Closed?.Invoke(null);
            }
        };
        _cancel.Click += async (_, _) => await OnceAsync(CancelAsync);
        ActionBar.SetSeparated(_delete, true);
        ActionBar.SetSeparated(_cancel, true);
        _frame.Body = _draftBody;

        // one row for every state: what does not fit the document shows not (UpdateActions)
        _frame.SetFooter(new ActionBar { Children = { _save, _issue, _openPdf, _savePdf, _xml, _sent, _accept, _decline, _reopen, _toInvoice, _duplicate, _back, _openInMatBill, _delete, _cancel } });
        _issuedView = new DockPanel { Children = { Ui.Docked(_issuedNote, Dock.Top), _issuedPaper } };
        Content = _frame;
    }

    /// <summary>Called with the saved document (null after deleting it) when the form is done.</summary>
    public Action<BillDocument?>? Closed { get; set; }

    internal BillDocument Document => _document;

    internal LineEditor LineEditor => _lines;

    internal TabControl Tabs => _tabs;

    internal TextBox RecipientBox => _recipientName;

    internal TextBox CityBox => _recipientCity;

    internal Button SaveButton => _save;

    internal Button IssueButton => _issue;

    internal Button AddPaymentButton => _addPayment;

    internal TextBox PaymentAmountBox => _paymentAmount;

    internal Button CancelButton => _cancel;

    internal Button OpenInMatBillButton => _openInMatBill;

    internal InfoBar Message => _frame.Message;

    /// <summary>An action of the form is under way (tests wait for its end).</summary>
    internal bool IsBusy => _busy;

    public void ShowMessage(string message, InfoSeverity severity) => _frame.Message.Show(message, severity);

    /// <summary>A document (null: a new one of <paramref name="type"/>, for <paramref name="customerId"/> when given).</summary>
    public void Load(Guid? id, DocumentType? type, Guid? customerId)
    {
        var document = id is { } known ? DocumentService.Find(known) : null;
        Show(document ?? DocumentService.New(type ?? DocumentType.Invoice, customerId));
    }

    /// <summary>A new draft with the content of another document (Duplizieren).</summary>
    public void LoadCopy(BillDocument copy)
    {
        Show(copy);
        _frame.Message.Show("Eine Kopie als neuer Entwurf – noch nicht gespeichert.", InfoSeverity.Info);
    }

    /// <summary>Whether the draft has changes that are not saved.</summary>
    public bool IsDirty => _isDirty;

    private void Show(BillDocument document)
    {
        _isLoading = true;
        _document = document;
        _fields.Clear();
        _frame.Message.Hide();
        var noun = document.Type switch { DocumentType.Quote => "Angebot", DocumentType.Cancellation => "Stornorechnung", _ => "Rechnung" };
        _frame.TitleText.Text = document.IsDraft ? (document.Revision == 0 ? $"Neue{(document.IsQuote ? "s" : "")} {noun}" : $"{noun} (Entwurf)") : $"{noun} {document.Number}";
        _frame.Subtitle = document.IsDraft
            ? document.Recipient.Name.Length > 0 ? $"an {document.Recipient.Name}" : ""
            : $"{document.Recipient.Name} · {BillCells.Date(document.Date)} · {BillCells.Money(document.GrossTotal)} · {BillCells.StateOf(document).Text}";
        if (document.IsDraft)
        {
            ShowDraft(document);
        }
        else
        {
            ShowIssued(document);
        }

        _isLoading = false;
        _isDirty = false;
        UpdateActions();
    }

    private void ShowDraft(BillDocument document)
    {
        var company = CompanyService.Get();
        _frame.Body = _draftBody;
        _previewTab.Header = "Vorschau";
        _previewTab.Content = _paper;
        _documentTab.IsVisible = _textsTab.IsVisible = _previewTab.IsVisible = true;
        _paymentsTab.IsVisible = false;
        _historyTab.IsVisible = document.Revision > 0;
        if (document.Revision > 0)
        {
            ShowHistory(document);
        }

        _customerText.Text = document.CustomerId is { } id && CustomerService.Find(id) is { } customer ? $"{customer.Number} {customer.Name}".Trim() : "Kein Kunde gewählt – oder trage den Empfänger ein.";
        _recipientName.Text = document.Recipient.Name;
        _recipientContact.Text = document.Recipient.Contact;
        _recipientStreet.Text = document.Recipient.Street;
        _recipientPostalCode.Text = document.Recipient.PostalCode;
        _recipientCity.Text = document.Recipient.City;
        _recipientCountry.Text = document.Recipient.Country;
        _recipientEmail.Text = document.Recipient.Email;
        _title.Text = document.Title;
        _date.Text = BillCells.Date(document.Date);
        _serviceFrom.Text = document.ServiceFrom is { } from ? BillCells.Date(from) : "";
        _serviceTo.Text = document.ServiceTo is { } to ? BillCells.Date(to) : "";
        _paymentTerm.Text = document.PaymentTermDays.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _validUntil.Text = document.ValidUntil is { } valid ? BillCells.Date(valid) : "";
        _buyerReference.Text = document.BuyerReference;
        _invoiceFields.IsVisible = !document.IsQuote;
        _quoteFields.IsVisible = document.IsQuote;
        _termsField.Label = document.IsQuote ? "Bedingungen" : "Zahlungsbedingungen";
        _termsField.Hint = document.IsQuote ? "{ValidUntil} = Gültig bis." : "{Days} = Tage des Zahlungsziels, {DueDate} = Fälligkeit.";
        _lines.TaxExempt = company.SmallBusiness;
        _lines.DefaultTaxRate = company.DefaultTaxRate;
        _lines.IsReadOnly = false;
        _lines.SetLines(document.Lines);
        _intro.Text = document.IntroText;
        _terms.Text = document.Terms;
        _closing.Text = document.ClosingText;
        _note.Text = document.Note;
        _paper.Clear();
        _tabs.SelectedItem = _documentTab;
        if (!LibraryService.CanWrite)
        {
            _frame.Message.Show("Diese Bibliothek kann nur gelesen werden.", InfoSeverity.Info);
        }
        else if (company.Missing.Count > 0 && !LibraryService.IsServer)
        {
            _frame.Message.Show($"Zum Ausstellen fehlt in den Firmendaten noch: {string.Join(", ", company.Missing)} (Firma).", InfoSeverity.Warning);
        }
    }

    private void ShowIssued(BillDocument document)
    {
        _frame.Body = _tabs;
        _documentTab.IsVisible = _textsTab.IsVisible = false;
        _paymentsTab.IsVisible = document.Type == DocumentType.Invoice;
        _historyTab.IsVisible = true;
        _previewTab.IsVisible = true;
        _previewTab.Header = "Dokument";
        _previewTab.Content = _issuedView;
        _issuedNote.Show(document.Status == DocumentStatus.Cancelled
            ? $"Storniert am {document.CancelledAt?.ToLocalTime():dd.MM.yyyy}{(document.CancelReason.Length > 0 ? $" – {document.CancelReason}" : "")}. Die Stornorechnung steht in der Liste."
            : "So wurde das Dokument ausgestellt. „PDF öffnen“ zeigt das gespeicherte PDF, wie es der Kunde bekommt.", document.Status == DocumentStatus.Cancelled ? InfoSeverity.Warning : InfoSeverity.Info);
        _ = _issuedPaper.ShowAsync(() => DocumentService.PreviewAsync(document));
        ShowPayments(document);
        ShowHistory(document);
        _tabs.SelectedItem = _previewTab;
    }

    private void ShowPayments(BillDocument document)
    {
        _payments.SetItems(document.Payments, payment => payment.Id, selectFirst: false);
        _paymentSummary.Text = document.Status == DocumentStatus.Paid
            ? $"Bezahlt am {BillCells.Date(document.PaidDate)} – {BillCells.Money(document.PaidAmount)}"
            : $"Bezahlt {BillCells.Money(document.PaidAmount)} von {BillCells.Money(document.GrossTotal)} · offen {BillCells.Money(document.OpenAmount)}";
        _paymentEntry.IsVisible = _addPayment.IsVisible = document.Status == DocumentStatus.Open && LibraryService.CanWrite;
        _paymentDate.Text = BillCells.Date(AppClock.Today);
        _paymentAmount.Text = BillCells.Edit(document.OpenAmount);
        _paymentNote.Text = "";
        _removePayment.IsVisible = document.Payments.Count > 0 && document.Status != DocumentStatus.Cancelled;
        _removePayment.IsEnabled = false;
    }

    private void ShowHistory(BillDocument document)
    {
        _history.Children.Clear();
        var entries = DocumentService.HistoryOf(document.Id);
        if (entries.Count == 0)
        {
            _history.Children.Add(Ui.Text(LibraryService.IsServer ? "Den Verlauf führt MatBill (Aktivitätsprotokoll)." : "Noch kein Eintrag.", "MatText.Muted"));
            return;
        }

        foreach (var entry in entries.Reverse())
        {
            var when = new TextBlock { Text = Formats.When(entry.Time), Width = 170 }.Themed("MatText.Muted");
            var what = new TextBlock { Text = entry.Summary ?? entry.Change.ToString(), FontWeight = FontWeight.Medium, TextWrapping = TextWrapping.Wrap };
            var who = new TextBlock { Text = entry.Device ?? "", Margin = new Thickness(12, 0, 0, 0) }.Themed("MatText.Muted");
            _history.Children.Add(new DockPanel { Children = { Ui.Docked(when, Dock.Left), Ui.Docked(who, Dock.Right), what } });
        }
    }

    private void UpdateActions()
    {
        var writable = LibraryService.CanWrite;
        var document = _document;
        var draft = document.IsDraft;
        var invoice = document.Type == DocumentType.Invoice;
        var quote = document.IsQuote;
        _save.IsVisible = _issue.IsVisible = draft;
        _save.IsEnabled = _issue.IsEnabled = writable;
        _delete.IsVisible = draft && document.Revision > 0;
        _delete.IsEnabled = writable && !AccessPolicy.IsDeleteDisabled;
        _openPdf.IsVisible = _savePdf.IsVisible = !draft;
        _xml.IsVisible = !draft && document.IsInvoice;
        _sent.IsVisible = !draft && document.SentAt is null && document.Status is not DocumentStatus.Cancelled;
        _accept.IsVisible = quote && !draft && document.Status is DocumentStatus.Open or DocumentStatus.Declined;
        _decline.IsVisible = quote && !draft && document.Status is DocumentStatus.Open or DocumentStatus.Accepted;
        _reopen.IsVisible = quote && !draft && document.Status is DocumentStatus.Accepted or DocumentStatus.Declined;
        _toInvoice.IsVisible = quote && !draft && document.Status is DocumentStatus.Open or DocumentStatus.Accepted;
        _duplicate.IsVisible = document.Revision > 0;
        _cancel.IsVisible = invoice && document.Status is DocumentStatus.Open or DocumentStatus.Paid;
        OpenInMatBill.Update(_openInMatBill, document);
        foreach (var button in new[] { _sent, _accept, _decline, _reopen, _toInvoice, _duplicate, _cancel })
        {
            button.IsEnabled = writable;
        }

    }

    private void MarkDirty()
    {
        if (!_isLoading)
        {
            _isDirty = true;
        }
    }

    /// <summary>The draft as the form shows it (fields that cannot be read are reported by <see cref="ReadDates"/>).</summary>
    private BillDocument Gather()
    {
        var (date, from, to, valid, _) = ReadDates(report: false);
        return _document with
        {
            Recipient = _document.Recipient with
            {
                Name = _recipientName.Text ?? "",
                Contact = _recipientContact.Text ?? "",
                Street = _recipientStreet.Text ?? "",
                PostalCode = _recipientPostalCode.Text ?? "",
                City = _recipientCity.Text ?? "",
                Country = _recipientCountry.Text ?? "",
                Email = _recipientEmail.Text ?? "",
            },
            Title = _title.Text ?? "",
            Date = date ?? _document.Date,
            ServiceFrom = from,
            ServiceTo = to,
            ValidUntil = _document.IsQuote ? valid : null,
            PaymentTermDays = int.TryParse(_paymentTerm.Text, out var days) ? days : _document.PaymentTermDays,
            BuyerReference = _buyerReference.Text ?? "",
            Lines = _lines.Lines,
            IntroText = _intro.Text ?? "",
            Terms = _terms.Text ?? "",
            ClosingText = _closing.Text ?? "",
            Note = _note.Text ?? "",
        };
    }

    private (DateOnly? Date, DateOnly? From, DateOnly? To, DateOnly? Valid, bool Ok) ReadDates(bool report)
    {
        var ok = true;
        DateOnly? Read(TextBox box, string field, bool required)
        {
            var text = (box.Text ?? "").Trim();
            if (text.Length == 0)
            {
                if (required && report)
                {
                    _fields.ShowError(field, "Gib ein Datum an (TT.MM.JJJJ).");
                    ok = false;
                }

                return null;
            }

            if (BillCells.ParseDate(text) is { } date)
            {
                return date;
            }

            if (report)
            {
                _fields.ShowError(field, "Dieses Datum lässt sich nicht lesen (TT.MM.JJJJ).");
            }

            ok = false;
            return null;
        }

        var date = Read(_date, nameof(BillDocument.Date), true);
        var from = _document.IsQuote ? null : Read(_serviceFrom, nameof(BillDocument.ServiceFrom), false);
        var to = _document.IsQuote ? null : Read(_serviceTo, nameof(BillDocument.ServiceTo), false);
        var valid = _document.IsQuote ? Read(_validUntil, nameof(BillDocument.ValidUntil), false) : null;
        if (!_document.IsQuote && !int.TryParse(_paymentTerm.Text, out _))
        {
            if (report)
            {
                _fields.ShowError(nameof(BillDocument.PaymentTermDays), "Gib die Tage als ganze Zahl an (0 = sofort).");
            }

            ok = false;
        }

        return (date, from, to, valid, ok);
    }

    private async Task OnceAsync(Func<Task> action)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        try
        {
            await action();
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task<bool> SaveAsync()
    {
        _fields.Clear();
        _frame.Message.Hide();
        if (!ReadDates(report: true).Ok)
        {
            _tabs.SelectedItem = _documentTab;
            return false;
        }

        BillDocument? saved = null;
        if (await PageActions.RunAsync(_frame.Message, async () => saved = await DocumentService.SaveDraftAsync(Gather()), fields: _fields) && saved is not null)
        {
            Show(saved);
            _frame.Message.Show("Der Entwurf ist gespeichert.", InfoSeverity.Success);
            return true;
        }

        return false;
    }

    private async Task IssueAsync()
    {
        if (_isDirty || _document.Revision == 0)
        {
            if (!await SaveAsync())
            {
                return;
            }
        }

        var problems = DocumentService.ProblemsOf(_document, CompanyService.Get());
        if (problems.Count > 0 && !LibraryService.IsServer)
        {
            _frame.Message.Show(string.Join(" ", problems), InfoSeverity.Error);
            return;
        }

        var noun = _document.IsQuote ? "das Angebot" : "die Rechnung";
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), $"{(_document.IsQuote ? "Angebot" : "Rechnung")} ausstellen?",
                $"Danach sind Nummer, Datum ({BillCells.Date(AppClock.Today)}) und PDF fest – {noun} lässt sich nicht mehr ändern{(_document.IsQuote ? "" : ", nur noch stornieren")}. Betrag: {BillCells.Money(_document.GrossTotal)}.",
                "Ausstellen"))
        {
            return;
        }

        BillDocument? issued = null;
        if (await PageActions.RunAsync(_frame.Message, async () => issued = await DocumentService.IssueAsync(_document.Id)) && issued is not null)
        {
            Show(issued);
            _frame.Message.Show($"Ausgestellt als {issued.Number}. Das PDF liegt in der Bibliothek.", InfoSeverity.Success);
        }
    }

    private async Task CancelAsync()
    {
        var reason = await AskTextDialog.AskAsync(Ui.WindowOf(this), $"Rechnung {_document.Number} stornieren?",
            "ThixBill stellt eine Stornorechnung mit eigener Nummer und negativen Beträgen aus. Die Rechnung bleibt, wie sie ist, und gilt als storniert.",
            "Grund (optional, z. B. „falscher Betrag“)", "Stornieren", isDestructive: true);
        if (reason is null)
        {
            return;
        }

        BillDocument? cancellation = null;
        if (await PageActions.RunAsync(_frame.Message, async () => cancellation = await DocumentService.CancelAsync(_document.Id, reason)) && cancellation is not null)
        {
            Show(DocumentService.Find(_document.Id) ?? _document);
            _frame.Message.Show($"Storniert mit der Stornorechnung {cancellation.Number}.", InfoSeverity.Success);
        }
    }

    private async Task AddPaymentAsync()
    {
        _fields.Clear();
        var date = BillCells.ParseDate(_paymentDate.Text);
        if (date is null)
        {
            _fields.ShowError(nameof(Payment.Date), "Gib das Datum an (TT.MM.JJJJ).");
            return;
        }

        if (BillCells.Parse(_paymentAmount.Text) is not { } amount)
        {
            _fields.ShowError(nameof(Payment.Amount), "Gib den Betrag an, z. B. 119,00.");
            return;
        }

        BillDocument? saved = null;
        if (await PageActions.RunAsync(_frame.Message, async () => saved = await DocumentService.AddPaymentAsync(_document.Id, date.Value, amount, _paymentMethod.SelectedItem as string ?? "", _paymentNote.Text ?? ""), fields: _fields)
            && saved is not null)
        {
            Show(saved);
            _tabs.SelectedItem = _paymentsTab;
            _frame.Message.Show(saved.Status == DocumentStatus.Paid ? "Die Rechnung ist bezahlt." : $"Zahlung erfasst – offen sind noch {BillCells.Money(saved.OpenAmount)}.", InfoSeverity.Success);
        }
    }

    private async Task RemovePaymentAsync()
    {
        if (_payments.SelectedItem is not { } payment
            || !await ConfirmDialog.AskAsync(Ui.WindowOf(this), "Zahlung zurücknehmen?", $"Die Zahlung über {BillCells.Money(payment.Amount)} vom {BillCells.Date(payment.Date)} wird entfernt; die Rechnung ist wieder offen.", "Zurücknehmen", isDestructive: true))
        {
            return;
        }

        BillDocument? saved = null;
        if (await PageActions.RunAsync(_frame.Message, async () => saved = await DocumentService.RemovePaymentAsync(_document.Id, payment.Id)) && saved is not null)
        {
            Show(saved);
            _tabs.SelectedItem = _paymentsTab;
            _frame.Message.Show("Die Zahlung ist zurückgenommen.", InfoSeverity.Success);
        }
    }

    private async Task ActAsync(Func<Task<BillDocument>> action, string success)
    {
        BillDocument? saved = null;
        if (await PageActions.RunAsync(_frame.Message, async () => saved = await action()) && saved is not null)
        {
            Show(saved);
            _frame.Message.Show(success, InfoSeverity.Success);
        }
    }

    private async Task SaveXmlAsync()
    {
        var file = await FilePicker.SaveAsync(this, "E-Rechnung speichern", DocumentService.FileNameOf(_document, ".xml"), "E-Rechnung (XML)", ".xml", SettingsService.Get().ExportFolder);
        if (file is null)
        {
            return;
        }

        var xrechnung = _document.BuyerReference.Length > 0 && await ConfirmDialog.AskAsync(Ui.WindowOf(this), "Als XRechnung?",
            "Die Rechnung hat eine Referenz (Leitweg-ID?). Für eine Behörde schreibt ThixBill sie als XRechnung, sonst als ZUGFeRD (EN 16931).", "XRechnung");
        await PageActions.RunAsync(_frame.Message, async () =>
        {
            await File.WriteAllBytesAsync(file, DocumentService.Xml(_document, xrechnung));
            SettingsService.Remember(settings => settings with { ExportFolder = Path.GetDirectoryName(file) ?? "" });
        }, $"Gespeichert: {Path.GetFileName(file)}");
    }

    internal static async Task SavePdfAsync(Control owner, InfoBar message, BillDocument document)
    {
        var file = await FilePicker.SaveAsync(owner, "PDF speichern", DocumentService.FileNameOf(document, ".pdf"), "PDF", ".pdf", SettingsService.Get().ExportFolder);
        if (file is null)
        {
            return;
        }

        await PageActions.RunAsync(message, async () =>
        {
            await File.WriteAllBytesAsync(file, await DocumentService.PdfAsync(document));
            SettingsService.Remember(settings => settings with { ExportFolder = Path.GetDirectoryName(file) ?? "" });
        }, $"Gespeichert: {Path.GetFileName(file)}");
    }

    internal static Task<bool> ConfirmDeleteAsync(Control owner, BillDocument document) => ConfirmDialog.AskAsync(Ui.WindowOf(owner), "Entwurf löschen?",
        $"Der Entwurf{(document.Recipient.Name.Length > 0 ? $" an {document.Recipient.Name}" : "")} über {BillCells.Money(document.GrossTotal)} kommt in den Papierkorb der Bibliothek.", "Löschen", isDestructive: true);

    private async Task ChooseCustomerAsync()
    {
        var entries = CustomerService.List(withArchived: false)
            .Select(customer => new ChoiceEntry(customer.Id.ToString("D"), customer.Kind == CustomerKind.Person ? "user" : "briefcase", $"{customer.Name}", $"{customer.Number} · {customer.AddressLine}".Trim(' ', '·')))
            .ToList();
        if (entries.Count == 0)
        {
            _frame.Message.Show("Noch kein Kunde – lege unter „Kunden“ einen an oder trage den Empfänger direkt ein.", InfoSeverity.Info);
            return;
        }

        if (await ChooseDialog.ShowAsync(Ui.WindowOf(this), "Kunde wählen", "Wählen", entries, _document.CustomerId?.ToString("D")) is not { } key
            || CustomerService.Find(Guid.Parse(key)) is not { } customer)
        {
            return;
        }

        var current = Gather();
        _document = current with
        {
            CustomerId = customer.Id,
            Recipient = customer.ToRecipient(),
            PaymentTermDays = current.IsQuote ? current.PaymentTermDays : customer.PaymentTermDays ?? CompanyService.Get().PaymentTermDays,
            BuyerReference = customer.BuyerReference.Length > 0 ? customer.BuyerReference : current.BuyerReference,
        };
        _isLoading = true;
        ShowDraft(_document);
        _isLoading = false;
        _isDirty = true;
    }

    private async Task AddProductsAsync()
    {
        var entries = ProductService.List(onlyActive: true)
            .Select(product => new ChoiceEntry(product.Id.ToString("D"), product.Kind == ProductKind.Product ? "box" : "briefcase", product.Name,
                $"{BillCells.Money(product.UnitPrice)}{(product.Unit.Length > 0 ? " / " + product.Unit : "")}{(product.Number.Length > 0 ? " · " + product.Number : "")}"))
            .ToList();
        if (entries.Count == 0)
        {
            _frame.Message.Show("Noch kein Artikel – lege unter „Artikel“ deine Leistungen und Produkte an.", InfoSeverity.Info);
            return;
        }

        if (await ChooseDialog.ShowAsync(Ui.WindowOf(this), "Artikel wählen", "Hinzufügen", entries) is { } key && ProductService.Find(Guid.Parse(key)) is { } product)
        {
            _lines.AddLine(ProductService.LineOf(product, CompanyService.Get().SmallBusiness));
        }
    }

    private static TextBox MultiLine() => new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 76 };
}
