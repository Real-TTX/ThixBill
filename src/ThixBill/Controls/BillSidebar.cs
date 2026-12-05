using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;

namespace ThixBill.Controls;

/// <summary>
/// The menu of ThixBill in MatDesktop's look (the items are MatNavItems), like the sidebar of ThixPhoto: the views of the library (Übersicht, Rechnungen,
/// Angebote, Serien, Ausgaben, Kunden, Artikel), the "Ablage" as a tree of its years – the folders of the library: 2026 › Rechnungen, Angebote,
/// Ausgaben –; below the line Export, Bibliotheken, Firma, Einstellungen; at the foot the state, the version (About) and the fold to a rail.
/// </summary>
public sealed class BillSidebar : Border
{
    public const string OverviewKey = "overview";
    public const string InvoicesKey = "invoices";
    public const string QuotesKey = "quotes";
    public const string RecurringKey = "recurring";
    public const string ExpensesKey = "expenses";
    public const string CustomersKey = "customers";
    public const string ProductsKey = "products";
    public const string ExportKey = "export";
    public const string LibrariesKey = "libraries";
    public const string CompanyKey = "company";
    public const string SettingsKey = "settings";

    /// <summary>A year of the Ablage: <c>year:2026</c> (the year itself) or <c>year:2026:invoices</c>, <c>:quotes</c>, <c>:expenses</c>.</summary>
    public const string YearPrefix = "year:";

    private readonly Dictionary<string, MatNavItem> _items = [];
    private readonly StackPanel _main = new() { Spacing = 2 };
    private readonly StackPanel _years = new() { Spacing = 1 };
    private readonly StackPanel _bottom = new() { Spacing = 2 };
    private readonly HashSet<int> _expanded = [];
    private readonly Button _addDocument = AddButton("Neue Rechnung");
    private readonly TextBlock _versionText = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _version = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _updateText = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _update = new() { HorizontalAlignment = HorizontalAlignment.Left, IsVisible = false, Margin = new Thickness(0, 0, 0, 6) };
    private readonly Button _fold = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly ContentControl _foot = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly Control _yearsHeader;
    private IReadOnlyList<int> _yearList = [];
    private string? _current;
    private bool _isFolded;
    private double _windowWidth = 1280;
    private TopLevel? _topLevel;

    public BillSidebar()
    {
        BorderThickness = new Thickness(0, 0, 1, 0);
        this.Use(BackgroundProperty, "Mat.NavBg");
        this.Use(BorderBrushProperty, "Mat.Border");
        var command = Ui.CommandKey.Name;
        _main.Children.Add(Item(OverviewKey, "dashboard", "Übersicht", $"{command}+1"));
        _main.Children.Add(Header(Item(InvoicesKey, "file-text", "Rechnungen", $"{command}+2"), _addDocument));
        _main.Children.Add(Item(QuotesKey, "file", "Angebote", $"{command}+3"));
        _main.Children.Add(Item(RecurringKey, "refresh", "Serien"));
        _main.Children.Add(Item(ExpensesKey, "currency", "Ausgaben", $"{command}+4"));
        _main.Children.Add(Item(CustomersKey, "users", "Kunden", $"{command}+5"));
        _main.Children.Add(Item(ProductsKey, "box", "Artikel"));
        _yearsHeader = new TextBlock { Text = "Ablage", FontSize = MatTokens.Type.FsXs, FontWeight = FontWeight.SemiBold, Margin = new Thickness(12, 4, 0, 6) }.Themed("MatText.Muted");
        _addDocument.Click += (_, _) => AddDocumentRequested?.Invoke(this, EventArgs.Empty);
        _bottom.Children.Add(Item(ExportKey, "export", "Export"));
        _bottom.Children.Add(Item(LibrariesKey, "database", "Bibliotheken"));
        _bottom.Children.Add(Item(CompanyKey, "briefcase", "Firma"));
        _bottom.Children.Add(Line());
        _bottom.Children.Add(Item(SettingsKey, "settings", "Einstellungen", $"{command}+,"));

        var scrolled = new StackPanel { Children = { _main, Line(), _yearsHeader, _years } };
        var scroll = new ScrollViewer { Content = scrolled, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Margin = new Thickness(0, 0, -8, 0), Padding = new Thickness(0, 0, 8, 0) };

        _version.Themed("MatButton.Link");
        _version.Content = _versionText;
        _version.Click += (_, _) => AboutRequested?.Invoke(this, EventArgs.Empty);
        _update.Themed("MatButton.Link");
        _update.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new MatIcon { Icon = "download", Size = 16 }, _updateText } };
        _update.Click += (_, _) => UpdateRequested?.Invoke(this, EventArgs.Empty);
        _fold.Themed("MatButton.Icon");
        _fold.Click += (_, _) => IsFolded = !IsFolded;
        var versionRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { _version, Ui.Cell(_fold, 0, 1) } };
        var foot = new StackPanel { Children = { _bottom, _foot, _update, versionRow } };

        var dock = new DockPanel { Margin = new Thickness(12, 14, 12, 12) };
        dock.Children.Add(Ui.Docked(foot, Dock.Bottom));
        dock.Children.Add(scroll);
        Child = dock;
        AutomationProperties.SetName(this, "Menü");
        Refresh();
    }

    /// <summary>An item was chosen: its key (<see cref="OverviewKey"/> …, <c>year:2026:invoices</c>).</summary>
    public event EventHandler<string>? Navigate;

    public event EventHandler? AboutRequested;

    public event EventHandler? UpdateRequested;

    public event EventHandler? AddDocumentRequested;

    public event EventHandler<bool>? FoldChanged;

    public MatTitleBar? TitleBar { get; set; }

    public string Version { get; set; } = "0.0.0";

    public string Channel { get; set; } = MatVersion.Release;

    public string FoldShortcut { get; set; } = "";

    public Button VersionButton => _version;

    public Button FoldButton => _fold;

    /// <summary>The state of the library and the cloud above the version.</summary>
    public Control? Foot
    {
        get => _foot.Content as Control;
        set => _foot.Content = value;
    }

    /// <summary>The version of an update that waits (a link above the version), or null.</summary>
    public string? UpdateVersion
    {
        get => _update.IsVisible ? _updateText.Text : null;
        set
        {
            _update.IsVisible = value is not null;
            _updateText.Text = value is null ? "" : $"Update auf {value}";
            Refresh();
        }
    }

    public bool IsFolded
    {
        get => _isFolded;
        set
        {
            if (_isFolded == value)
            {
                return;
            }

            _isFolded = value;
            Refresh();
            ApplyWindowWidth(_windowWidth);
            FoldChanged?.Invoke(this, value);
        }
    }

    /// <summary>The key of the item shown now (its item has the accent tint), or null.</summary>
    public string? Current
    {
        get => _current;
        set
        {
            _current = value;
            foreach (var (key, item) in _items)
            {
                item.IsCurrent = key == value;
            }
        }
    }

    public MatNavItem? ItemOf(string key) => _items.GetValueOrDefault(key);

    /// <summary>The years of the library (newest first); the newest is open at first.</summary>
    public void ShowYears(IReadOnlyList<int> years)
    {
        if (_expanded.Count == 0 && years.Count > 0)
        {
            _expanded.Add(years[0]);
        }

        _yearList = years;
        BuildYears();
    }

    public static string YearKey(int year, string? part = null) => YearPrefix + year.ToString(CultureInfo.InvariantCulture) + (part is null ? "" : ":" + part);

    /// <summary>The year and the part of a year key (part null for the year itself).</summary>
    public static (int Year, string? Part)? ParseYearKey(string key)
    {
        if (!key.StartsWith(YearPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        var parts = key[YearPrefix.Length..].Split(':');
        return int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var year) ? (year, parts.Length > 1 ? parts[1] : null) : null;
    }

    public void ApplyWindowWidth(double windowWidth)
    {
        _windowWidth = windowWidth;
        Width = MatNav.WidthFor(_isFolded, windowWidth);
        if (TitleBar is not null)
        {
            TitleBar.BrandWidth = Width;
            TitleBar.IsNameVisible = !_isFolded || OperatingSystem.IsMacOS();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel is not null)
        {
            _topLevel.SizeChanged += OnTopLevelSizeChanged;
            ApplyWindowWidth(_topLevel.ClientSize.Width > 0 ? _topLevel.ClientSize.Width : _windowWidth);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_topLevel is not null)
        {
            _topLevel.SizeChanged -= OnTopLevelSizeChanged;
            _topLevel = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    private void OnTopLevelSizeChanged(object? sender, SizeChangedEventArgs e) => ApplyWindowWidth(e.NewSize.Width);

    private void BuildYears()
    {
        foreach (var key in _items.Keys.Where(key => key.StartsWith(YearPrefix, StringComparison.Ordinal)).ToList())
        {
            _items.Remove(key);
        }

        _years.Children.Clear();
        foreach (var year in _yearList)
        {
            var isOpen = _expanded.Contains(year);
            var item = Item(YearKey(year), isOpen ? "chevron-down" : "chevron-right", year.ToString(CultureInfo.InvariantCulture), isSmall: true);
            item.Margin = new Thickness(14, 0, 0, 0);
            var shown = year;
            item.Click += (_, _) =>
            {
                if (!_expanded.Remove(shown))
                {
                    _expanded.Add(shown);
                }

                BuildYears();
            };
            _years.Children.Add(item);
            if (!isOpen)
            {
                continue;
            }

            foreach (var (part, icon, label) in new[] { ("invoices", "file-text", "Rechnungen"), ("quotes", "file", "Angebote"), ("expenses", "currency", "Ausgaben") })
            {
                var child = Item(YearKey(year, part), icon, label, isSmall: true);
                child.Margin = new Thickness(28, 0, 0, 0);
                _years.Children.Add(child);
            }
        }

        _yearsHeader.IsVisible = _yearList.Count > 0 && !_isFolded;
        Refresh();
    }

    private MatNavItem Item(string key, string icon, string label, string? shortcut = null, bool isSmall = false)
    {
        var item = new MatNavItem(icon, label, shortcut) { IsCurrent = key == _current, IsFolded = _isFolded };
        if (isSmall)
        {
            item.MinHeight = 30;
            item.FontWeight = FontWeight.Normal;
        }

        item.Click += (_, _) =>
        {
            // a year only opens and closes; its parts are the pages
            if (ParseYearKey(key) is { Part: null })
            {
                return;
            }

            Current = key;
            Navigate?.Invoke(this, key);
        };
        _items[key] = item;
        return item;
    }

    private void Refresh()
    {
        foreach (var item in _items.Values)
        {
            item.IsFolded = _isFolded;
        }

        // folded: the rail shows the views and the list pages; the tree needs the room of the open menu
        _years.IsVisible = !_isFolded;
        _yearsHeader.IsVisible = _yearList.Count > 0 && !_isFolded;
        _addDocument.IsVisible = !_isFolded;
        _versionText.Text = _isFolded ? Version.Split('-')[0] : MatVersion.Format(Version, Channel);
        ToolTip.SetTip(_version, MatVersion.Format(Version, Channel));
        _update.IsVisible = _updateText.Text is { Length: > 0 };
        _fold.Content = new MatIcon { Icon = "sidebar", Size = 18 };
        ToolTip.SetTip(_fold, _isFolded ? $"Menü öffnen ({FoldShortcut})" : $"Menü einklappen ({FoldShortcut})");
        AutomationProperties.SetName(_fold, _isFolded ? "Menü öffnen" : "Menü einklappen");
        Grid.SetColumn(_fold, _isFolded ? 0 : 1);
        _version.IsVisible = !_isFolded;
    }

    private static Control Header(MatNavItem item, Button add) => new Grid
    {
        ColumnDefinitions = new ColumnDefinitions("*,Auto"),
        Children = { item, Ui.Cell(add, 0, 1) },
    };

    private static Button AddButton(string name)
    {
        var button = new Button { Content = new MatIcon { Icon = "plus", Size = 16 }, Padding = new Thickness(6), VerticalAlignment = VerticalAlignment.Center }.Themed("MatButton.Icon");
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
        return button;
    }

    private static Border Line() => new Border { Height = 1, Margin = new Thickness(12, 8, 12, 8) }.Use(Border.BackgroundProperty, "Mat.Border");
}
