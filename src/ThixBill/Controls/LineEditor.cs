using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixBill.Core.Billing;
using ThixBill.Core.Models;

namespace ThixBill.Controls;

/// <summary>
/// The positions of a document or of the template of a series: one row per position (Bezeichnung with its description below, Menge, Einheit, Einzelpreis,
/// USt, Gesamt), moved up and down or removed with the buttons at its end; below them "Position hinzufügen", "Aus Artikeln …" and the totals, worked out
/// the way the paper does (tax once per rate). A small business has no tax column. Several of them can live on one page.
/// </summary>
public sealed class LineEditor : UserControl
{
    private readonly StackPanel _rows = new() { Spacing = 8 };
    private readonly List<LineRow> _lineRows = [];
    private readonly StackPanel _totals = new() { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 300 };
    private readonly Button _add = Ui.Button("plus", "Position hinzufügen");
    private readonly Button _fromProducts = Ui.Button("box", "Aus Artikeln …");
    private readonly Grid _header;
    private bool _taxExempt;
    private bool _isReadOnly;
    private decimal _defaultTaxRate = 19m;

    public LineEditor()
    {
        _header = HeaderRow();
        _add.Click += (_, _) =>
        {
            AddRow(new DocumentLine { TaxRate = _taxExempt ? 0m : _defaultTaxRate }).Name.Focus();
            OnChanged();
        };
        _fromProducts.Click += (_, _) => ProductsRequested?.Invoke(this, EventArgs.Empty);
        var actions = new ActionBar { Children = { _add, _fromProducts } };
        Content = new StackPanel
        {
            Spacing = 10,
            Children = { _header, _rows, new DockPanel { Children = { Ui.Docked(_totals, Dock.Right), actions } } },
        };
        AutomationProperties.SetName(this, "Positionen");
    }

    /// <summary>A position was added, changed, moved or removed.</summary>
    public event EventHandler? Changed;

    /// <summary>"Aus Artikeln …" was pressed: the page lets the person choose and calls <see cref="AddLine"/>.</summary>
    public event EventHandler? ProductsRequested;

    /// <summary>The positions as typed; a row whose amounts cannot be read keeps its last good value (the field is marked).</summary>
    public List<DocumentLine> Lines => [.. _lineRows.Select(row => row.Read())];

    public bool TaxExempt
    {
        get => _taxExempt;
        set
        {
            _taxExempt = value;
            ApplyColumns();
            UpdateTotals();
        }
    }

    public decimal DefaultTaxRate
    {
        get => _defaultTaxRate;
        set => _defaultTaxRate = value;
    }

    public bool IsReadOnly
    {
        get => _isReadOnly;
        set
        {
            _isReadOnly = value;
            _add.IsVisible = _fromProducts.IsVisible = !value;
            foreach (var row in _lineRows)
            {
                row.SetReadOnly(value);
            }
        }
    }

    internal IReadOnlyList<LineRow> Rows => _lineRows;

    public void SetLines(IEnumerable<DocumentLine> lines)
    {
        _rows.Children.Clear();
        _lineRows.Clear();
        foreach (var line in lines)
        {
            AddRow(line);
        }

        if (_lineRows.Count == 0 && !_isReadOnly)
        {
            AddRow(new DocumentLine { TaxRate = _taxExempt ? 0m : _defaultTaxRate });
        }

        ApplyColumns();
        UpdateTotals();
    }

    /// <summary>Adds a position (from a product); an empty first row is used for it.</summary>
    public void AddLine(DocumentLine line)
    {
        if (_lineRows.Count == 1 && _lineRows[0].IsEmpty)
        {
            _rows.Children.Clear();
            _lineRows.Clear();
        }

        AddRow(line);
        ApplyColumns();
        OnChanged();
    }

    private LineRow AddRow(DocumentLine line)
    {
        var row = new LineRow(line);
        row.Changed += (_, _) => OnChanged();
        row.Remove.Click += (_, _) =>
        {
            _rows.Children.Remove(row.View);
            _lineRows.Remove(row);
            OnChanged();
        };
        row.Up.Click += (_, _) => Move(row, -1);
        row.Down.Click += (_, _) => Move(row, +1);
        row.SetReadOnly(_isReadOnly);
        _lineRows.Add(row);
        _rows.Children.Add(row.View);
        row.ShowTax(!_taxExempt);
        return row;
    }

    private void Move(LineRow row, int step)
    {
        var index = _lineRows.IndexOf(row);
        var target = index + step;
        if (index < 0 || target < 0 || target >= _lineRows.Count)
        {
            return;
        }

        _lineRows.RemoveAt(index);
        _lineRows.Insert(target, row);
        _rows.Children.RemoveAt(index);
        _rows.Children.Insert(target, row.View);
        OnChanged();
    }

    private void OnChanged()
    {
        UpdateTotals();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void ApplyColumns()
    {
        foreach (var row in _lineRows)
        {
            row.ShowTax(!_taxExempt);
        }

        _header.ColumnDefinitions[4].Width = _taxExempt ? new GridLength(0) : new GridLength(LineRow.TaxWidth);
        _header.Children.OfType<TextBlock>().First(text => Grid.GetColumn(text) == 4).IsVisible = !_taxExempt;
    }

    private void UpdateTotals()
    {
        var lines = Lines;
        foreach (var (row, line) in _lineRows.Zip(lines))
        {
            row.ShowNet(line.Net);
        }

        var totals = InvoiceMath.Totals(lines.Select(line => line.Amounts), _taxExempt);
        _totals.Children.Clear();
        if (!_taxExempt)
        {
            _totals.Children.Add(TotalRow("Zwischensumme", BillCells.Money(totals.Net)));
            foreach (var group in totals.Taxes.Where(group => group.Rate > 0))
            {
                _totals.Children.Add(TotalRow($"Umsatzsteuer {Amount.Quantity(group.Rate)} %", BillCells.Money(group.Tax)));
            }
        }

        _totals.Children.Add(TotalRow("Gesamtbetrag", BillCells.Money(totals.Gross), isStrong: true));
    }

    private static Grid TotalRow(string label, string value, bool isStrong = false)
    {
        var text = new TextBlock { Text = label, FontWeight = isStrong ? FontWeight.SemiBold : FontWeight.Normal };
        if (!isStrong)
        {
            text.Themed("MatText.Muted");
        }

        var amount = new TextBlock { Text = value, FontWeight = isStrong ? FontWeight.Bold : FontWeight.Normal, FontSize = isStrong ? MatTokens.Type.FsLg : MatTokens.Type.FsMd, HorizontalAlignment = HorizontalAlignment.Right };
        if (isStrong)
        {
            amount.Use(TextBlock.ForegroundProperty, "Mat.AccentText");
        }

        return new Grid { ColumnDefinitions = new ColumnDefinitions("*,16,Auto"), Children = { text, Ui.Cell(amount, 0, 2) } };
    }

    private static Grid HeaderRow()
    {
        var grid = LineRow.Columns();
        string[] titles = ["Leistung", "Menge", "Einheit", "Einzelpreis", "USt. %", "Gesamt"];
        for (var column = 0; column < titles.Length; column++)
        {
            var text = new TextBlock { Text = titles[column], FontSize = MatTokens.Type.FsXs, FontWeight = FontWeight.SemiBold, Margin = new Thickness(column == 0 ? 2 : 6, 0) }.Themed("MatText.Muted");
            if (column is 1 or 3 or 4 or 5)
            {
                text.HorizontalAlignment = HorizontalAlignment.Right;
            }

            grid.Children.Add(Ui.Cell(text, 0, column));
        }

        return grid;
    }

    /// <summary>One position: its fields and buttons.</summary>
    internal sealed class LineRow
    {
        public const double TaxWidth = 80;

        private readonly Guid? _productId;
        private readonly TextBlock _net = new() { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.Medium, Margin = new Thickness(6, 0) };
        private DocumentLine _last;

        public LineRow(DocumentLine line)
        {
            _last = line;
            _productId = line.ProductId;
            Name.Text = line.Name;
            Description.Text = line.Description;
            Quantity.Text = Amount.Quantity(line.Quantity);
            Unit.Text = line.Unit;
            UnitPrice.Text = Amount.Edit(line.UnitPrice, line.UnitPrice == Math.Round(line.UnitPrice, 2) ? 2 : 4);
            TaxRate.Text = Amount.Quantity(line.TaxRate);
            Name.Watermark = "Bezeichnung";
            Description.Watermark = "Beschreibung (optional)";
            foreach (var (box, name) in new[] { (Name, "Bezeichnung"), (Description, "Beschreibung"), (Quantity, "Menge"), (Unit, "Einheit"), (UnitPrice, "Einzelpreis"), (TaxRate, "Steuersatz") })
            {
                AutomationProperties.SetName(box, name);
                box.TextChanged += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
            }

            foreach (var box in new[] { Quantity, UnitPrice, TaxRate })
            {
                box.TextAlignment = TextAlignment.Right;
            }

            Description.FontSize = MatTokens.Type.FsSm;
            Description.Margin = new Thickness(0, 4, 0, 0);
            var grid = Columns();
            grid.Children.Add(Ui.Cell(new StackPanel { Children = { Name, Description } }, 0, 0));
            grid.Children.Add(Ui.Cell(Pad(Quantity), 0, 1));
            grid.Children.Add(Ui.Cell(Pad(Unit), 0, 2));
            grid.Children.Add(Ui.Cell(Pad(UnitPrice), 0, 3));
            grid.Children.Add(Ui.Cell(Pad(TaxRate), 0, 4));
            grid.Children.Add(Ui.Cell(_net, 0, 5));
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Children = { Up, Down, Remove } };
            grid.Children.Add(Ui.Cell(buttons, 0, 6));
            foreach (var (button, icon, name) in new[] { (Up, "chevron-up", "Nach oben"), (Down, "chevron-down", "Nach unten"), (Remove, "trash", "Position entfernen") })
            {
                button.Content = new MatIcon { Icon = icon, Size = 15 };
                button.Padding = new Thickness(5);
                button.Themed("MatButton.Icon");
                AutomationProperties.SetName(button, name);
                ToolTip.SetTip(button, name);
            }

            View = new Border { Child = grid, Padding = new Thickness(0, 0, 0, 8), BorderThickness = new Thickness(0, 0, 0, 1) }.Use(Border.BorderBrushProperty, "Mat.Border");
        }

        public event EventHandler? Changed;

        public Border View { get; }

        public TextBox Name { get; } = new();

        public TextBox Description { get; } = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };

        public TextBox Quantity { get; } = new();

        public TextBox Unit { get; } = new();

        public TextBox UnitPrice { get; } = new();

        public TextBox TaxRate { get; } = new();

        public Button Up { get; } = new();

        public Button Down { get; } = new();

        public Button Remove { get; } = new();

        public bool IsEmpty => (Name.Text ?? "").Trim().Length == 0 && (Description.Text ?? "").Trim().Length == 0 && (BillCells.Parse(UnitPrice.Text) ?? 0) == 0;

        public static Grid Columns() => new()
        {
            ColumnDefinitions = new ColumnDefinitions($"*,90,100,120,{TaxWidth},120,Auto"),
        };

        /// <summary>The position as typed; a field that cannot be read keeps its last good value and is marked.</summary>
        public DocumentLine Read()
        {
            var quantity = BillCells.Parse(Quantity.Text);
            var price = BillCells.Parse(UnitPrice.Text);
            var rate = BillCells.Parse(TaxRate.Text);
            Mark(Quantity, quantity is null && (Quantity.Text ?? "").Trim().Length > 0);
            Mark(UnitPrice, price is null && (UnitPrice.Text ?? "").Trim().Length > 0);
            Mark(TaxRate, rate is null or < 0 or > 100 && (TaxRate.Text ?? "").Trim().Length > 0);
            _last = _last with
            {
                ProductId = _productId,
                Name = Name.Text ?? "",
                Description = Description.Text ?? "",
                Unit = Unit.Text ?? "",
                Quantity = quantity ?? ((Quantity.Text ?? "").Trim().Length == 0 ? 1m : _last.Quantity),
                UnitPrice = price ?? ((UnitPrice.Text ?? "").Trim().Length == 0 ? 0m : _last.UnitPrice),
                TaxRate = rate is >= 0 and <= 100 ? rate.Value : _last.TaxRate,
            };
            return _last;
        }

        public void ShowNet(decimal net) => _net.Text = BillCells.Money(net);

        public void ShowTax(bool visible)
        {
            TaxRate.IsVisible = visible;
            if (TaxRate.Parent is Control parent && parent.Parent is Grid grid)
            {
                grid.ColumnDefinitions[4].Width = visible ? new GridLength(TaxWidth) : new GridLength(0);
            }
        }

        public void SetReadOnly(bool readOnly)
        {
            foreach (var box in new[] { Name, Description, Quantity, Unit, UnitPrice, TaxRate })
            {
                box.IsReadOnly = readOnly;
            }

            Up.IsVisible = Down.IsVisible = Remove.IsVisible = !readOnly;
        }

        private static Control Pad(Control control)
        {
            control.Margin = new Thickness(6, 0);
            control.VerticalAlignment = VerticalAlignment.Top;
            return control;
        }

        private static void Mark(TextBox box, bool isWrong)
        {
            box.Classes.Set("error", isWrong);
            ToolTip.SetTip(box, isWrong ? "Diese Zahl lässt sich nicht lesen, z. B. 1.200,50" : null);
        }
    }
}
