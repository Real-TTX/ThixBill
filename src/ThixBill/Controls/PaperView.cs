using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using MatDesktop;

namespace ThixBill.Controls;

/// <summary>
/// The paper of a document as the PDF draws it (its pages as pictures, one under the other, on a grey desk), so what one sees is what the customer gets.
/// A page is never stretched: it keeps its A4 shape and fits the width that is there.
/// </summary>
public sealed class PaperView : UserControl
{
    private readonly StackPanel _pages = new() { Spacing = 16, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(24) };
    private readonly TextBlock _message = new() { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 40), TextWrapping = TextWrapping.Wrap };
    private long _shown;

    public PaperView()
    {
        _message.Themed("MatText.Muted");
        var desk = new Border { Child = new Panel { Children = { _message, _pages } } }.Use(Border.BackgroundProperty, "Mat.Bg2");
        Content = new ScrollViewer { Content = desk, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        AutomationProperties.SetName(this, "Vorschau");
    }

    /// <summary>The largest width of a page (device-independent pixels).</summary>
    public double PageWidth { get; set; } = 760;

    public int PageCount => _pages.Children.Count;

    /// <summary>Draws the pages that <paramref name="render"/> makes; a later call wins over one that is still drawing.</summary>
    public async Task ShowAsync(Func<Task<IReadOnlyList<byte[]>>> render)
    {
        var ticket = ++_shown;
        _message.Text = "Vorschau wird gezeichnet …";
        _message.IsVisible = _pages.Children.Count == 0;
        try
        {
            var pages = await render();
            if (ticket != _shown)
            {
                return;
            }

            _pages.Children.Clear();
            foreach (var bytes in pages)
            {
                using var stream = new MemoryStream(bytes);
                var bitmap = new Bitmap(stream);
                var image = new Image { Source = bitmap, Stretch = Stretch.Uniform, MaxWidth = PageWidth };
                RenderOptions.SetBitmapInterpolationMode(image, Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
                _pages.Children.Add(new Border { Child = image, BorderThickness = new Thickness(1) }.Use(Border.BorderBrushProperty, "Mat.Border"));
            }

            _message.IsVisible = false;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if (ticket == _shown)
            {
                _message.Text = $"Die Vorschau ging nicht: {exception.Message}";
                _message.IsVisible = true;
            }
        }
    }

    public void Clear()
    {
        _shown++;
        _pages.Children.Clear();
        _message.IsVisible = false;
    }
}
