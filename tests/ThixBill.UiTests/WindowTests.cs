using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ThixBill.Controls;
using ThixBill.Core.Business;
using ThixBill.Core.Files;
using ThixBill.Core.Infrastructure;
using ThixBill.Core.Models;
using ThixBill.Dialogs;
using ThixBill.Pages;

namespace ThixBill.UiTests;

/// <summary>The main window as a person uses it: the first start, writing and issuing an invoice, payments, cancelling, customers, expenses, the company, the menu.</summary>
public sealed class WindowTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [AvaloniaFact]
    public async Task Anwendung_ins_Tray_minimieren_turned_off_takes_the_tray_icon_away_and_closing_ends_ThixBill()
    {
        var icon = new Avalonia.Controls.TrayIcon();
        Avalonia.Controls.TrayIcon.SetIcons(Avalonia.Application.Current!, [icon]);
        var window = await TestData.WindowAsync();
        var exits = 0;
        window.ExitRequested += (_, _) => exits++;
        try
        {
            // off by default (an ordinary program): no icon, the X ends ThixBill instead of hiding into a tray that is not there
            Assert.False(SettingsService.Get().MinimizeToTray);
            TrayBehavior.ApplyTrayIcon();
            Assert.False(icon.IsVisible);
            window.ShowSettings();
            await TestData.SettleAsync();
            var page = window.SettingsPage;
            Assert.False(page.TraySwitch.IsChecked);
            Assert.Contains("Schließen beendet ThixBill", page.TrayRow.Description);
            window.Close();
            await TestData.SettleAsync();
            Assert.Equal(1, exits);
            Assert.True(window.IsVisible);

            // turned on in Einstellungen › Allgemein: the icon is there, the X only hides
            page.TraySwitch.IsChecked = true;
            await TestData.SettleAsync();
            Assert.True(SettingsService.Get().MinimizeToTray);
            TrayBehavior.ApplyTrayIcon();
            Assert.True(icon.IsVisible);
            window.CloseToTrayOrExit();
            await TestData.SettleAsync();
            Assert.False(window.IsVisible);
            Assert.Equal(1, exits);

            // off again: the icon goes, the X ends ThixBill
            window.ShowFromTray();
            await TestData.SettleAsync();
            page.TraySwitch.IsChecked = false;
            await TestData.SettleAsync();
            Assert.False(SettingsService.Get().MinimizeToTray);
            TrayBehavior.ApplyTrayIcon();
            Assert.False(icon.IsVisible);
            window.Close();
            await TestData.SettleAsync();
            Assert.Equal(2, exits);
            Assert.True(window.IsVisible);
        }
        finally
        {
            Avalonia.Controls.TrayIcon.SetIcons(Avalonia.Application.Current!, []);
            icon.Dispose();
        }

        Close(window);
    }

    [Fact]
    public void The_setup_assistant_asks_what_installer_json_offers_with_its_defaults()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var options = Setup.ThixBillSetup.Options().ToDictionary(option => option.Key, option => option.IsOn);
        Assert.Equal(new Dictionary<string, bool> { ["autostart"] = false, ["tray"] = false, ["shortcut"] = true, ["updates"] = true }, options);
        Assert.Equal(new InstallChoices(true, false, true, MinimizeToTray: false), Setup.ThixBillSetup.Choices(options));
    }

    [AvaloniaFact]
    public async Task The_first_start_invites_to_create_a_library_and_the_form_shows_errors_at_their_field()
    {
        var window = await TestData.WindowAsync();
        Assert.IsType<OverviewPage>(window.CurrentPage);
        Assert.True(Shows(window, "Lege eine Bibliothek an – einen Ordner, eine Freigabe der NAS, die ThixCloud oder MatBill."));

        window.ShowLibraryForm(null);
        await TestData.SettleAsync();
        Click(window.LibraryForm.SaveButton);
        await TestData.SettleAsync();
        Assert.Empty(LibraryService.List());

        _data.PickedFolder = Path.Combine(_data.Folder, "Büro");
        Directory.CreateDirectory(_data.PickedFolder);
        window.LibraryForm.NameBox.Text = "Büro";
        window.LibraryForm.Tabs.SelectedIndex = 1;
        window.LibraryForm.FolderBox.Text = _data.PickedFolder;
        Click(window.LibraryForm.SaveButton);
        await TestData.UntilAsync(() => LibraryService.Current?.Name == "Büro", "the new library is open");
        Assert.True(File.Exists(LibraryLayout.ManifestFile(_data.PickedFolder)));
        Close(window);
    }

    [AvaloniaFact]
    public async Task An_invoice_is_written_in_its_form_previewed_issued_and_paid()
    {
        await _data.OpenEmptyAsync();
        var customer = await CustomerService.SaveAsync(new Customer { Name = "Beispiel GmbH", Street = "Hauptstraße 1", PostalCode = "12345", City = "Musterstadt" });
        var window = await TestData.WindowAsync();

        window.ShowDocumentForm(null, DocumentType.Invoice, customer.Id);
        await TestData.SettleAsync();
        var form = window.DocumentForm;
        Assert.Equal("Beispiel GmbH", form.RecipientBox.Text);
        var row = form.LineEditor.Rows.Single();
        row.Name.Text = "Gestaltung";
        row.Quantity.Text = "2,5";
        row.UnitPrice.Text = "80";
        await TestData.SettleAsync();
        Assert.Equal(238m, form.LineEditor.Lines.Sum(line => line.Net) * 1.19m);
        Assert.True(form.IsDirty);

        // the preview draws the paper as the PDF does
        form.Tabs.SelectedIndex = 2;
        await TestData.UntilAsync(() => form.GetVisualDescendants().OfType<PaperView>().Any(view => view.PageCount > 0), "the preview has a page");
        form.Tabs.SelectedIndex = 0;

        Click(form.SaveButton);
        await TestData.UntilAsync(() => DocumentService.List(false).Count == 1 && !form.IsBusy && form.Document.Revision > 0, "the draft is saved and shown");
        Assert.True(DocumentService.List(false)[0].IsDraft);

        Click(form.IssueButton);
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null, "the question before issuing", () => Said(form));
        ConfirmDialog.Current!.Answer(true);
        await TestData.UntilAsync(() => DocumentService.List(false)[0].Number.Length > 0, "the invoice is issued");
        var issued = DocumentService.List(false)[0];
        Assert.Equal($"RE-{AppClock.Today.Year}-0001", issued.Number);
        Assert.Equal(238m, issued.GrossTotal);

        // a part payment, then the rest
        form.Tabs.SelectedIndex = 3;
        await TestData.SettleAsync();
        form.PaymentAmountBox.Text = "100,00";
        Click(form.AddPaymentButton);
        await TestData.UntilAsync(() => DocumentService.Find(issued.Id)!.PaidAmount == 100m && !form.IsBusy, "the part payment shown");
        Assert.Equal("138,00", form.PaymentAmountBox.Text);
        Click(form.AddPaymentButton);
        await TestData.UntilAsync(() => DocumentService.Find(issued.Id)!.Status == DocumentStatus.Paid && !form.IsBusy, "paid");
        Close(window);
    }

    [AvaloniaFact]
    public async Task Cancelling_asks_for_a_reason_and_the_list_shows_the_cancellation()
    {
        await _data.OpenEmptyAsync();
        var customer = await CustomerService.SaveAsync(new Customer { Name = "Beispiel GmbH", City = "Musterstadt" });
        var draft = await DocumentService.SaveDraftAsync(DocumentService.New(DocumentType.Invoice, customer.Id) with { Lines = [new DocumentLine { Name = "X", UnitPrice = 10m }] });
        var invoice = await DocumentService.IssueAsync(draft.Id);
        var window = await TestData.WindowAsync();

        window.ShowDocumentForm(invoice.Id, null, null);
        await TestData.SettleAsync();
        Click(window.DocumentForm.CancelButton);
        await TestData.UntilAsync(() => AskTextDialog.Current is not null, "the question for the reason");
        AskTextDialog.Current!.Answer("Doppelt");
        await TestData.UntilAsync(() => DocumentService.Find(invoice.Id)!.Status == DocumentStatus.Cancelled, "cancelled");

        window.ShowDocuments(false);
        await TestData.SettleAsync();
        Assert.Equal(2, window.InvoicesPage.Table.ItemCount);
        Assert.True(Shows(window, "Storno"));
        Assert.True(Shows(window, "Storniert"));
        Close(window);
    }

    [AvaloniaFact]
    public async Task A_customer_is_made_in_its_form_and_gets_the_next_number()
    {
        await _data.OpenEmptyAsync();
        var window = await TestData.WindowAsync();
        window.ShowCustomers();
        await TestData.SettleAsync();
        window.ShowCustomerForm(null);
        await TestData.SettleAsync();

        Click(window.CustomerForm.SaveButton);
        await TestData.SettleAsync();
        Assert.Empty(CustomerService.List());

        window.CustomerForm.NameBox.Text = "Café Morgenrot";
        window.CustomerForm.CityBox.Text = "Hamburg";
        Click(window.CustomerForm.SaveButton);
        await TestData.UntilAsync(() => window.CurrentPage is CustomersPage, "back on the list");
        Assert.Equal("K-0001", CustomerService.List().Single().Number);
        Assert.True(Shows(window, "„Café Morgenrot“ ist gespeichert (K-0001)."));
        Close(window);
    }

    [AvaloniaFact]
    public async Task Receipts_become_expenses_and_open_with_the_program_of_the_system()
    {
        await _data.OpenEmptyAsync();
        var receipt = Path.Combine(_data.Folder, "Beleg Telekom.pdf");
        File.WriteAllText(receipt, "%PDF-1.4 kein echter Beleg");
        var window = await TestData.WindowAsync();
        window.ShowExpenses(null);
        await TestData.SettleAsync();

        await window.ExpensesPage.FromFilesAsync([receipt]);
        await TestData.SettleAsync();
        var expense = ExpenseService.List().Single();
        Assert.True(expense.NeedsReview);
        Assert.Single(expense.Receipts);
        Assert.Equal(1, window.ExpensesPage.Table.ItemCount);
        Assert.True(Shows(window, "Prüfen"));

        window.ShowExpenseForm(expense.Id);
        await TestData.SettleAsync();
        window.ExpenseForm.GrossBox.Text = "39,99";
        Click(window.ExpenseForm.SaveButton);
        await TestData.UntilAsync(() => ExpenseService.List().Single().GrossAmount == 39.99m, "the amount is saved");
        Assert.Equal(6.38m, ExpenseService.List().Single().TaxAmount);
        Close(window);
    }

    [AvaloniaFact]
    public async Task The_company_page_saves_the_company_and_shows_the_next_numbers()
    {
        await _data.OpenEmptyAsync();
        var window = await TestData.WindowAsync();
        window.ShowCompany();
        await TestData.SettleAsync();
        var page = window.CompanyPage;
        page.Box(nameof(Company.InvoiceNumberPattern)).Text = "R{YY}{MM}-{NNN}";
        page.Box(nameof(Company.QuoteNumberPattern)).Text = "R{YY}{MM}-{NNN}";
        Click(page.SaveButton);
        await TestData.SettleAsync();
        Assert.Equal("RE-{YYYY}-{NNNN}", CompanyService.Get().InvoiceNumberPattern);

        page.Box(nameof(Company.QuoteNumberPattern)).Text = "A{YY}-{NNN}";
        Click(page.SaveButton);
        await TestData.UntilAsync(() => CompanyService.Get().InvoiceNumberPattern == "R{YY}{MM}-{NNN}", "the company is saved");
        Assert.True(File.ReadAllText(Path.Combine(LibraryService.CurrentRoot!, "Firma.json")).Contains("R{YY}{MM}-{NNN}", StringComparison.Ordinal));

        page.SelectTab(CompanyPage.PaperTab);
        await TestData.UntilAsync(() => page.GetVisualDescendants().OfType<PaperView>().Any(view => view.PageCount > 0), "the sample invoice is drawn");

        // a save on the paper tab draws the sample again, it never stays empty
        Click(page.SaveButton);
        await TestData.SettleAsync();
        await TestData.UntilAsync(() => page.GetVisualDescendants().OfType<PaperView>().Any(view => view.PageCount > 0), "the sample invoice is drawn again after a save");
        Close(window);
    }

    [AvaloniaFact]
    public async Task The_menu_shows_the_years_of_the_library_and_opens_their_lists()
    {
        await _data.OpenSampleAsync();
        var window = await TestData.WindowAsync();
        await TestData.SettleAsync();
        var year = AppClock.Today.Year;
        Assert.NotNull(window.Menu.ItemOf(BillSidebar.YearKey(year, "invoices")));
        Click(window.Menu.ItemOf(BillSidebar.YearKey(year, "expenses"))!);
        await TestData.SettleAsync();
        Assert.IsType<ExpensesPage>(window.CurrentPage);
        Assert.Equal(5, window.ExpensesPage.Table.ItemCount);

        Press(window, Key.D2, Ui.CommandKey.Modifier);
        await TestData.SettleAsync();
        Assert.IsType<DocumentsPage>(window.CurrentPage);
        Press(window, Key.Escape);
        await TestData.SettleAsync();
        Assert.IsType<OverviewPage>(window.CurrentPage);
        Close(window);
    }

    [AvaloniaFact]
    public async Task The_overview_tells_what_waits_and_leads_there()
    {
        await _data.OpenSampleAsync();
        var window = await TestData.WindowAsync();
        window.ShowOverview();
        await TestData.SettleAsync();
        Assert.True(Shows(window, "1 Entwurf wartet aufs Ausstellen."));
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains("überfällig", StringComparison.Ordinal) == true && text.IsEffectivelyVisible);
        Close(window);
    }

    [AvaloniaFact]
    public async Task In_a_read_only_library_nothing_that_would_change_something_can_be_pressed()
    {
        var folder = await _data.OpenSampleAsync();
        LibraryFiles.WriteManifest(folder, LibraryFiles.ReadManifest(folder)! with { FormatVersion = LibraryLayout.FormatVersion + 1 });
        LibraryService.Close();
        await LibraryService.OpenAsync();
        var window = await TestData.WindowAsync();
        window.ShowDocuments(false);
        await TestData.SettleAsync();
        Assert.False(window.InvoicesPage.NewButton.IsEnabled);
        var draft = DocumentService.List(false, DocumentFilter.Drafts).Single();
        window.ShowDocumentForm(draft.Id, null, null);
        await TestData.SettleAsync();
        Assert.False(window.DocumentForm.SaveButton.IsEnabled);
        Assert.False(window.DocumentForm.IssueButton.IsEnabled);
        Close(window);
    }

    [AvaloniaFact]
    public async Task Every_page_opens_in_light_and_dark()
    {
        await _data.OpenSampleAsync();
        var window = await TestData.WindowAsync();
        foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
        {
            Avalonia.Application.Current!.RequestedThemeVariant = theme;
            window.ShowOverview();
            await TestData.SettleAsync();
            window.ShowDocuments(false);
            window.ShowDocumentForm(DocumentService.List(false, DocumentFilter.Paid)[0].Id, null, null);
            await TestData.SettleAsync();
            window.ShowDocuments(true);
            window.ShowRecurring();
            window.ShowRecurringForm(RecurringService.List()[0].Id);
            window.ShowExpenses(null);
            window.ShowExpenseForm(null);
            window.ShowCustomers();
            window.ShowCustomerForm(CustomerService.List()[0].Id);
            window.ShowProducts();
            window.ShowProductForm(null);
            window.ShowExport();
            window.ShowCompany();
            window.ShowLibraries();
            window.ShowLibraryForm(null);
            foreach (var tab in new[] { SettingsPage.GeneralTab, SettingsPage.LibraryTab, SettingsPage.CloudTab, SettingsPage.UpdatesTab, SettingsPage.AdvancedTab })
            {
                window.ShowSettings(tab);
                await TestData.SettleAsync(2);
            }

            window.ShowAbout();
            await TestData.SettleAsync();
            Assert.NotNull(window.CaptureRenderedFrame());
        }

        Avalonia.Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;
        Close(window);
    }

    [AvaloniaFact]
    public async Task The_version_at_the_foot_of_the_menu_opens_about()
    {
        var window = await TestData.WindowAsync();
        Click(window.VersionButton);
        await TestData.SettleAsync();
        Assert.IsType<AboutPage>(window.CurrentPage);
        Close(window);
    }

    [AvaloniaFact]
    public void No_window_writes_a_colour_of_its_own()
    {
        var sources = Directory.EnumerateFiles(Path.Combine(Repository.Root, "src", "ThixBill"), "*.cs", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Combine(Repository.Root, "src", "ThixBill"), "*.axaml", SearchOption.AllDirectories))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}MatDesktop{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
        var offenders = sources.Where(file => System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(file), "(Color\\.Parse|Color\\.FromRgb|SolidColorBrush\\(|\"#[0-9A-Fa-f]{6}\")")).Select(Path.GetFileName).ToList();
        Assert.DoesNotContain(offenders, name => name is not "App.axaml.cs");
    }

    internal static void Click(Control control) => control.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Press(Control target, Key key, KeyModifiers modifiers = KeyModifiers.None) =>
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers, Source = target });

    /// <summary>What a page says in its message bars now (for a test that waited in vain).</summary>
    private static string Said(Control page) => string.Join(" | ", page.GetVisualDescendants().OfType<InfoBar>().Where(bar => bar.IsVisible)
        .SelectMany(bar => bar.GetVisualDescendants().OfType<TextBlock>()).Select(text => text.Text).Where(text => !string.IsNullOrEmpty(text)));

    /// <summary>Whether the window shows this text where a person sees it.</summary>
    private static bool Shows(Control root, string text) => root.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == text && block.IsEffectivelyVisible);

    /// <summary>Closes the window – and nothing a handler threw on the dispatcher went unseen meanwhile.</summary>
    internal static void Close(MainWindow window)
    {
        window.IsExiting = true;
        window.Close();
        var errors = TestApp.LateErrors.ToList();
        TestApp.LateErrors.Clear();
        Assert.Empty(errors.Select(error => error.ToString()));
    }
}
