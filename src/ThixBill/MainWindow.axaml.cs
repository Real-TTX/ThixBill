using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using MatDesktop;
using ThixBill.Controls;
using ThixBill.Core.Business;
using ThixBill.Core.Infrastructure;
using ThixBill.Core.Models;
using ThixBill.Core.Platform;
using ThixBill.Pages;

namespace ThixBill;

/// <summary>
/// The main window: the overview, invoices, quotes, series, expenses, customers, products, the export, the libraries, the company, the settings and About in
/// one window. Forms open on top of a page and "Zurück" (or Esc) returns to it. Closing the window only hides it: ThixBill keeps the library up to date and
/// makes the invoices of due series in the tray / menu bar. Keys: Ctrl/Cmd+1 Übersicht, +2 Rechnungen, +3 Angebote, +4 Ausgaben, +5 Kunden, +N Neue Rechnung,
/// +, Einstellungen, +B fold the menu, F5 read the library again, Esc back.
/// </summary>
public partial class MainWindow : MatWindow
{
    private readonly OverviewPage _overview = new();
    private readonly Lazy<DocumentsPage> _invoices = new(() => new DocumentsPage(quotes: false));
    private readonly Lazy<DocumentsPage> _quotes = new(() => new DocumentsPage(quotes: true));
    private readonly Lazy<DocumentForm> _documentForm = new(() => new DocumentForm());
    private readonly Lazy<RecurringPage> _recurring = new(() => new RecurringPage());
    private readonly Lazy<RecurringForm> _recurringForm = new(() => new RecurringForm());
    private readonly Lazy<ExpensesPage> _expenses = new(() => new ExpensesPage());
    private readonly Lazy<ExpenseForm> _expenseForm = new(() => new ExpenseForm());
    private readonly Lazy<CustomersPage> _customers = new(() => new CustomersPage());
    private readonly Lazy<CustomerForm> _customerForm = new(() => new CustomerForm());
    private readonly Lazy<ProductsPage> _products = new(() => new ProductsPage());
    private readonly Lazy<ProductForm> _productForm = new(() => new ProductForm());
    private readonly Lazy<ExportPage> _export = new(() => new ExportPage());
    private readonly Lazy<LibrariesPage> _libraries = new(() => new LibrariesPage());
    private readonly Lazy<LibraryForm> _libraryForm = new(() => new LibraryForm());
    private readonly Lazy<CompanyPage> _company = new(() => new CompanyPage());
    private readonly Lazy<SettingsPage> _settings = new(() => new SettingsPage());
    private readonly Lazy<AboutPage> _about = new(() => new AboutPage());
    private readonly Stack<(Control Page, string? NavKey)> _history = new();
    private readonly Avalonia.Threading.DispatcherTimer _sizeTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private bool _sidebarRefreshPosted;

    public MainWindow()
    {
        InitializeComponent();
        UseOwnTitleBar();
        var settings = SettingsService.Get();
        Width = settings.WindowWidth;
        Height = settings.WindowHeight;

        TitleBar.Logo = Ui.Logo;
        TitleBar.CloseRequested += (_, e) =>
        {
            e.Handled = true;
            CloseToTrayOrExit();
        };

        Sidebar.Version = AppInfo.Version;
        Sidebar.Channel = AppInfo.Channel;
        Sidebar.TitleBar = TitleBar;
        Sidebar.FoldShortcut = $"{Ui.CommandKey.Name}+B";
        Sidebar.IsFolded = settings.IsSidebarCollapsed;
        Sidebar.Navigate += (_, key) => Navigate(key);
        Sidebar.AboutRequested += (_, _) => ShowAbout();
        Sidebar.UpdateRequested += (_, _) => ShowSettings(SettingsPage.UpdatesTab);
        Sidebar.AddDocumentRequested += (_, _) => ShowDocumentForm(null, DocumentType.Invoice, null);
        Sidebar.FoldChanged += (_, folded) =>
        {
            SettingsService.Remember(current => current with { IsSidebarCollapsed = folded });
            ApplySidebar();
        };
        AddToMenuFoot();
        LibraryButton.Click += (_, _) => ShowLibraryMenu();
        Sidebar.Current = BillSidebar.OverviewKey;
        PageHost.Content = _overview;

        _sizeTimer.Tick += (_, _) =>
        {
            _sizeTimer.Stop();
            if (WindowState == WindowState.Normal)
            {
                SettingsService.Remember(current => current with { WindowWidth = Width, WindowHeight = Height });
            }
        };
        Resized += (_, _) =>
        {
            _sizeTimer.Stop();
            _sizeTimer.Start();
        };

        WireForms();
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        LibraryService.CurrentChanged += OnLibrary;
        LibraryService.Changed += OnLibrary;
        LibraryService.ListChanged += OnLibrary;
        LibraryService.StatusChanged += OnStatus;
        UpdateCoordinator.Checked += (_, _) => Ui.Post(ApplySidebar);
        CloudSyncService.StatusChanged += (_, _) => Ui.Post(RefreshCloudStatus);
        SettingsService.Changed += (_, _) => Ui.Post(RefreshCloudStatus);
        Closed += (_, _) =>
        {
            LibraryService.CurrentChanged -= OnLibrary;
            LibraryService.Changed -= OnLibrary;
            LibraryService.ListChanged -= OnLibrary;
            LibraryService.StatusChanged -= OnStatus;
        };
        ApplySidebar();
        RefreshSidebar();
        RefreshStatus();
    }

    /// <summary>Set by App when the application ends: then the window really closes.</summary>
    public bool IsExiting { get; set; }

    public bool IsSidebarCollapsed => Sidebar.IsFolded;

    public Button SidebarToggle => Sidebar.FoldButton;

    /// <summary>The version at the foot of the menu (<c>Version 1.0.0 · release</c>, SETUP-07): it opens About.</summary>
    public Button VersionButton => Sidebar.VersionButton;

    public BillSidebar Menu => Sidebar;

    public TextBlock CloudText { get; private set; } = null!;

    public TextBlock LibraryStateText { get; private set; } = null!;

    public string LibraryTitle => LibraryText.Text ?? "";

    public OverviewPage OverviewPage => _overview;

    public DocumentsPage InvoicesPage => _invoices.Value;

    public DocumentsPage QuotesPage => _quotes.Value;

    public DocumentForm DocumentForm => _documentForm.Value;

    public RecurringPage RecurringPage => _recurring.Value;

    public RecurringForm RecurringForm => _recurringForm.Value;

    public ExpensesPage ExpensesPage => _expenses.Value;

    public ExpenseForm ExpenseForm => _expenseForm.Value;

    public CustomersPage CustomersPage => _customers.Value;

    public CustomerForm CustomerForm => _customerForm.Value;

    public ProductsPage ProductsPage => _products.Value;

    public ProductForm ProductForm => _productForm.Value;

    public ExportPage ExportPage => _export.Value;

    public LibrariesPage LibrariesPage => _libraries.Value;

    public LibraryForm LibraryForm => _libraryForm.Value;

    public CompanyPage CompanyPage => _company.Value;

    public SettingsPage SettingsPage => _settings.Value;

    public object? CurrentPage => PageHost.Content;

    private Button CloudStatus { get; set; } = null!;

    private Ellipse CloudDot { get; set; } = null!;

    private Ellipse LibraryStateDot { get; set; } = null!;

    public void ToggleSidebar() => Sidebar.IsFolded = !Sidebar.IsFolded;

    /// <summary>Opens another library (the title bar, the tray, the libraries, the form of a new one); true when it changed.</summary>
    public async Task<bool> OpenLibraryAsync(Guid id)
    {
        var changes = LibraryService.Current is not { } open || open != LibraryService.Find(id);
        await LibraryService.OpenAsync(id);
        if (changes)
        {
            // a form of the library before has nothing to say about this one
            _history.Clear();
            if (PageHost.Content is Pages.DocumentForm or Pages.CustomerForm or Pages.ProductForm or Pages.ExpenseForm or Pages.RecurringForm)
            {
                ShowOverview();
            }
        }

        return changes;
    }

    /// <summary>Tray, second start, Dock: show the window in front.</summary>
    public void ShowFromTray()
    {
        TrayBehavior.ApplyDock(windowShown: true);
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        WindowActivation.BringToFront(TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
    }

    // ---------------------------------------------------------------------------------------------------------------- sections

    public void ShowOverview()
    {
        ShowSection(BillSidebar.OverviewKey, _overview);
        _overview.Refresh();
    }

    public void ShowDocuments(bool quotes, DocumentFilter? filter = null, int? year = null)
    {
        var page = quotes ? _quotes.Value : _invoices.Value;
        ShowSection(year is { } shown ? BillSidebar.YearKey(shown, quotes ? "quotes" : "invoices") : quotes ? BillSidebar.QuotesKey : BillSidebar.InvoicesKey, page);
        if (filter is { } state)
        {
            page.ShowFilter(state);
        }
        else
        {
            page.ShowYear(year);
        }
    }

    public void ShowRecurring() => ShowSection(BillSidebar.RecurringKey, _recurring.Value);

    public void ShowExpenses(int? year)
    {
        ShowSection(year is { } shown ? BillSidebar.YearKey(shown, "expenses") : BillSidebar.ExpensesKey, _expenses.Value);
        _expenses.Value.ShowYear(year);
    }

    public void ShowCustomers() => ShowSection(BillSidebar.CustomersKey, _customers.Value);

    public void ShowProducts() => ShowSection(BillSidebar.ProductsKey, _products.Value);

    public void ShowExport() => ShowSection(BillSidebar.ExportKey, _export.Value);

    public void ShowLibraries() => ShowSection(BillSidebar.LibrariesKey, _libraries.Value);

    public void ShowCompany(string? tab = null)
    {
        ShowSection(BillSidebar.CompanyKey, _company.Value);
        if (tab is not null)
        {
            _company.Value.SelectTab(tab);
        }
    }

    public void ShowSettings(string? tab = null)
    {
        ShowSection(BillSidebar.SettingsKey, _settings.Value);
        if (tab is not null)
        {
            _settings.Value.SelectTab(tab);
        }
    }

    public void ShowAbout() => ShowSection(null, _about.Value);

    // ---------------------------------------------------------------------------------------------------------------- pages on top

    /// <summary>A document (null: a new one of <paramref name="type"/>, for <paramref name="customerId"/> when given).</summary>
    public void ShowDocumentForm(Guid? id, DocumentType? type, Guid? customerId)
    {
        _documentForm.Value.Load(id, type, customerId);
        Push(_documentForm.Value);
    }

    /// <summary>A new draft with the content of another document.</summary>
    public void ShowDocumentCopy(BillDocument copy)
    {
        _documentForm.Value.LoadCopy(copy);
        Push(_documentForm.Value);
    }

    public void ShowRecurringForm(Guid? id, Guid? customerId = null)
    {
        _recurringForm.Value.Load(id, customerId);
        Push(_recurringForm.Value);
    }

    public void ShowExpenseForm(Guid? id)
    {
        _expenseForm.Value.Load(id);
        Push(_expenseForm.Value);
    }

    public void ShowCustomerForm(Guid? id)
    {
        _customerForm.Value.Load(id);
        Push(_customerForm.Value);
    }

    public void ShowProductForm(Guid? id)
    {
        _productForm.Value.Load(id);
        Push(_productForm.Value);
    }

    public void ShowLibraryForm(Guid? id)
    {
        _libraryForm.Value.Load(id);
        Push(_libraryForm.Value);
    }

    /// <summary>Back to the page a form was opened from (the overview when there is none).</summary>
    public void GoBack()
    {
        if (_history.Count == 0)
        {
            ShowOverview();
            return;
        }

        var (page, key) = _history.Pop();
        Sidebar.Current = key;
        PageHost.Content = page;
        switch (page)
        {
            case OverviewPage overview:
                overview.Refresh();
                break;
            case DocumentsPage documents:
                documents.Refresh();
                break;
            case CustomersPage customers:
                customers.Refresh();
                break;
            case ProductsPage products:
                products.Refresh();
                break;
            case ExpensesPage expenses:
                expenses.Refresh();
                break;
            case RecurringPage recurring:
                recurring.Refresh();
                break;
            case LibrariesPage libraries:
                libraries.Refresh();
                break;
        }
    }

    private void Navigate(string key)
    {
        switch (key)
        {
            case BillSidebar.OverviewKey:
                ShowOverview();
                break;
            case BillSidebar.InvoicesKey:
                ShowDocuments(false);
                break;
            case BillSidebar.QuotesKey:
                ShowDocuments(true);
                break;
            case BillSidebar.RecurringKey:
                ShowRecurring();
                break;
            case BillSidebar.ExpensesKey:
                ShowExpenses(null);
                break;
            case BillSidebar.CustomersKey:
                ShowCustomers();
                break;
            case BillSidebar.ProductsKey:
                ShowProducts();
                break;
            case BillSidebar.ExportKey:
                ShowExport();
                break;
            case BillSidebar.LibrariesKey:
                ShowLibraries();
                break;
            case BillSidebar.CompanyKey:
                ShowCompany();
                break;
            case BillSidebar.SettingsKey:
                ShowSettings();
                break;
            default:
                if (BillSidebar.ParseYearKey(key) is { Part: { } part } year)
                {
                    if (part == "expenses")
                    {
                        ShowExpenses(year.Year);
                    }
                    else
                    {
                        ShowDocuments(part == "quotes", year: year.Year);
                    }
                }
                else
                {
                    ShowOverview();
                }

                break;
        }
    }

    private void ShowSection(string? key, Control page)
    {
        _history.Clear();
        Sidebar.Current = key;
        PageHost.Content = page;
    }

    private void Push(Control page)
    {
        if (PageHost.Content is Control current && current != page)
        {
            _history.Push((current, Sidebar.Current));
        }

        PageHost.Content = page;
    }

    /// <summary>What a form does when it is done: back to where it came from, with a message there and the record chosen.</summary>
    private void WireForms()
    {
        _documentForm.Value.Closed = document =>
        {
            GoBack();
            ShowInfo(document is null ? "Der Entwurf liegt im Papierkorb der Bibliothek." : $"„{BillCells.Title(document)}“ ist gespeichert.", InfoSeverity.Success);
        };
        _customerForm.Value.Closed = customer =>
        {
            GoBack();
            if (customer is not null && PageHost.Content is CustomersPage customers)
            {
                customers.Choose(customer.Id);
            }

            ShowInfo(customer is null ? "Der Kunde liegt im Papierkorb der Bibliothek." : $"„{customer.Name}“ ist gespeichert{(customer.Number.Length > 0 ? $" ({customer.Number})" : "")}.", InfoSeverity.Success);
        };
        _productForm.Value.Closed = product =>
        {
            GoBack();
            if (product is not null && PageHost.Content is ProductsPage products)
            {
                products.Choose(product.Id);
            }

            ShowInfo(product is null ? "Der Artikel liegt im Papierkorb der Bibliothek." : $"„{product.Name}“ ist gespeichert.", InfoSeverity.Success);
        };
        _expenseForm.Value.Closed = expense =>
        {
            GoBack();
            if (expense is not null && PageHost.Content is ExpensesPage expenses)
            {
                expenses.Choose(expense.Id);
            }

            ShowInfo(expense is null ? "Die Ausgabe liegt im Papierkorb der Bibliothek." : "Die Ausgabe ist gespeichert.", InfoSeverity.Success);
        };
        _recurringForm.Value.Closed = series =>
        {
            GoBack();
            if (series is not null && PageHost.Content is RecurringPage recurring)
            {
                recurring.Choose(series.Id);
            }

            ShowInfo(series is null ? "Die Serie liegt im Papierkorb der Bibliothek." : $"„{series.Name}“ ist gespeichert{(series.NextRunDate is { } next ? $" – nächste Rechnung am {BillCells.Date(next)}" : "")}.", InfoSeverity.Success);
        };
        _libraryForm.Value.Closed = library =>
        {
            GoBack();
            if (PageHost.Content is LibrariesPage libraries)
            {
                libraries.ShowMessage(library is null ? "Die Bibliothek ist entfernt – ihre Dateien sind unberührt." : $"„{library.Name}“ ist gespeichert.", InfoSeverity.Success);
            }
        };
    }

    /// <summary>
    /// A short message about what the person just did on the page shown (its message bar) – never as a notification of the desktop, which is only for what the
    /// person did not cause (TRAY-04).
    /// </summary>
    internal void ShowInfo(string message, InfoSeverity severity)
    {
        switch (PageHost.Content)
        {
            case SettingsPage settings:
                settings.ShowMessage(message, severity);
                break;
            case AboutPage about:
                about.ShowMessage(message, severity);
                break;
            case Control page when page.GetLogicalDescendants().OfType<PageFrame>().FirstOrDefault() is { } frame:
                frame.Message.Show(message, severity);
                break;
            default:
                Log.Warning($"Window: no place for a message on {PageHost.Content?.GetType().Name ?? "no page"}");
                break;
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // The X (and Alt+F4) only hides: ThixBill keeps running in the tray / menu bar – unless "Anwendung ins Tray minimieren" is off: then
        // it ends.
        if (!IsExiting)
        {
            e.Cancel = true;
            CloseToTrayOrExit();
        }

        base.OnClosing(e);
    }

    /// <summary>
    /// Raised when closing the window should end ThixBill ("Anwendung ins Tray minimieren" is off); App ends it. Tests listen here instead of
    /// ending the test host.
    /// </summary>
    public event EventHandler? ExitRequested;

    /// <summary>The X, Alt+F4 and Cmd+W: into the tray when "Anwendung ins Tray minimieren" is on (macOS: out of the Dock as well), else ThixBill ends.</summary>
    public void CloseToTrayOrExit()
    {
        if (!TrayBehavior.MinimizeToTray)
        {
            ExitRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        Hide();
        TrayBehavior.ApplyDock(windowShown: false);
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        var withCommand = e.KeyModifiers.HasFlag(Ui.CommandKey.Modifier);
        switch (e.Key)
        {
            case Key.D1 when withCommand:
                e.Handled = true;
                ShowOverview();
                break;
            case Key.D2 when withCommand:
                e.Handled = true;
                ShowDocuments(false);
                break;
            case Key.D3 when withCommand:
                e.Handled = true;
                ShowDocuments(true);
                break;
            case Key.D4 when withCommand:
                e.Handled = true;
                ShowExpenses(null);
                break;
            case Key.D5 when withCommand:
                e.Handled = true;
                ShowCustomers();
                break;
            case Key.N when withCommand && LibraryService.CanWrite:
                e.Handled = true;
                ShowDocumentForm(null, DocumentType.Invoice, null);
                break;
            case Key.OemComma when withCommand:
                e.Handled = true;
                ShowSettings();
                break;
            case Key.B when withCommand:
                e.Handled = true;
                ToggleSidebar();
                break;
            case Key.F5:
                e.Handled = true;
                _ = RescanAsync();
                break;
            case Key.Escape when OwnedWindows.Count == 0 && (_history.Count > 0 || PageHost.Content is not Pages.OverviewPage):
                e.Handled = true;
                GoBack();
                break;
        }
    }

    private static async Task RescanAsync()
    {
        try
        {
            if (LibraryService.Current is not null)
            {
                await LibraryService.ScanAsync();
            }
        }
        catch (BusinessException exception)
        {
            Log.Warning($"Rescan: {exception.Message}");
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- library and state

    private void OnLibrary(object? sender, EventArgs e)
    {
        if (_sidebarRefreshPosted)
        {
            return;
        }

        _sidebarRefreshPosted = true;
        Ui.Post(() =>
        {
            _sidebarRefreshPosted = false;
            RefreshSidebar();
            RefreshStatus();
        });
    }

    private void OnStatus(object? sender, LibraryStatus status) => Ui.Post(RefreshStatus);

    private void RefreshSidebar() => Sidebar.ShowYears(DocumentService.Years());

    /// <summary>The open library in the title bar and at the foot of the menu, with what it does.</summary>
    private void RefreshStatus()
    {
        var library = LibraryService.Current;
        var status = LibraryService.Status;
        LibraryText.Text = library?.Name ?? "Keine Bibliothek";
        var (dot, text) = status.State switch
        {
            LibraryState.Ready => ("Mat.Success", status.Message),
            LibraryState.Scanning => ("Mat.Accent", status.Message),
            LibraryState.Opening => ("Mat.Accent", "Öffnet …"),
            LibraryState.Offline => ("Mat.Warning", status.Message),
            _ => ("Mat.TextFaint", "Keine Bibliothek geöffnet"),
        };
        LibraryDot.Use(Shape.FillProperty, dot);
        LibraryStateDot.Use(Shape.FillProperty, dot);
        ToolTip.SetTip(LibraryButton, library is null ? "Bibliothek anlegen" : $"{library.Name} · {library.Address}\n{text}");
        ScanStatus.IsVisible = status.State is LibraryState.Scanning or LibraryState.Opening;
        ScanText.Text = status.Progress is { Total: > 0 } progress ? $"{status.Message} {Formats.Percent(progress.Fraction)}" : status.Message;
        LibraryStateText.Text = library is null ? "Keine Bibliothek" : text;
        AutomationProperties.SetName(LibraryButton, $"Bibliothek {LibraryText.Text} – wechseln");
    }

    private void ShowLibraryMenu()
    {
        var menu = new MenuFlyout();
        foreach (var library in LibraryService.List().OrderBy(library => library.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var id = library.Id;
            var item = new MenuItem
            {
                Header = library.Name,
                Icon = new MatIcon { Icon = LibraryService.Current?.Id == id ? "check" : LibraryForm.IconOf(library.Kind), Size = 16 },
            };
            item.Click += async (_, _) =>
            {
                if (await OpenLibraryAsync(id))
                {
                    ShowOverview();
                }
            };
            menu.Items.Add(item);
        }

        if (menu.Items.Count > 0)
        {
            menu.Items.Add(new Separator());
        }

        var manage = new MenuItem { Header = "Bibliotheken verwalten …", Icon = new MatIcon { Icon = "database", Size = 16 } };
        manage.Click += (_, _) => ShowLibraries();
        var add = new MenuItem { Header = "Neue Bibliothek …", Icon = new MatIcon { Icon = "plus", Size = 16 } };
        add.Click += (_, _) => ShowLibraryForm(null);
        menu.Items.Add(manage);
        menu.Items.Add(add);
        menu.ShowAt(LibraryButton);
    }

    /// <summary>The state of the library and of the cloud at the foot of the menu (above the version).</summary>
    private void AddToMenuFoot()
    {
        LibraryStateDot = new Ellipse { Width = 8, Height = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -2, -1) };
        LibraryStateText = new TextBlock { FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 170 };
        var libraryState = FootButton("database", LibraryStateDot, LibraryStateText);
        libraryState.Click += (_, _) => ShowLibraries();
        AutomationProperties.SetName(libraryState, "Zustand der Bibliothek");

        CloudDot = new Ellipse { Width = 8, Height = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -2, -1) };
        CloudText = new TextBlock { FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 170 };
        CloudStatus = FootButton("cloud", CloudDot, CloudText);
        CloudStatus.Click += (_, _) => ShowSettings(SettingsPage.CloudTab);
        Sidebar.Foot = new StackPanel { Spacing = 2, Margin = new Thickness(0, 10, 0, 8), Children = { libraryState, CloudStatus } };
    }

    private static Button FootButton(string icon, Ellipse dot, TextBlock text) => new Button
    {
        HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Left,
        Padding = new Thickness(8, 0),
        Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 9,
            Children = { new Panel { Children = { new MatIcon { Icon = icon, Size = 18 }, dot } }, text },
        },
    }.Themed("MatButton.Ghost");

    private void ApplySidebar()
    {
        var folded = IsSidebarCollapsed;
        CloudText.IsVisible = LibraryStateText.IsVisible = !folded;
        Sidebar.UpdateVersion = UpdateService.LastResult is { IsUpdateAvailable: true, Manifest: { } manifest } ? manifest.Version : null;
        RefreshCloudStatus();
    }

    private void RefreshCloudStatus()
    {
        var cloud = SettingsService.Get().Cloud;
        var status = CloudSyncService.Status;
        (CloudText.Text, var dot) = status.State switch
        {
            CloudState.Online => ($"Abgeglichen · {cloud.UserName}", "Mat.Success"),
            CloudState.Syncing => ("Gleiche ab …", "Mat.Accent"),
            CloudState.Connecting => ("Verbinde …", "Mat.Accent"),
            CloudState.Offline => ("Cloud nicht erreichbar", "Mat.Warning"),
            CloudState.SignedOut => ("Abgemeldet – neu anmelden", "Mat.Danger"),
            _ => cloud.IsConnected ? ("Cloud verbunden", "Mat.Success") : ("Mit ThixCloud verbinden", (string?)null),
        };
        CloudDot.IsVisible = dot is not null;
        if (dot is not null)
        {
            CloudDot.Use(Shape.FillProperty, dot);
        }

        var tooLarge = CloudLibraryMirror.TooLarge;
        var tip = status.LastSync is { } last ? $"{status.Message} (zuletzt {last.ToLocalTime():HH:mm:ss})" : status.Message;
        if (tooLarge.Count > 0)
        {
            tip += $"\n{tooLarge.Count} {(tooLarge.Count == 1 ? "Datei ist" : "Dateien sind")} zu groß für die Cloud (über 1,4 MB) und bleiben auf diesem Computer.";
        }

        ToolTip.SetTip(CloudStatus, IsSidebarCollapsed ? $"{CloudText.Text}\n{tip}" : tip);
        AutomationProperties.SetName(CloudStatus, CloudText.Text);
    }
}
