using Avalonia.Controls;
using ThixBill.Core.Business;
using ThixBill.Core.Models;

namespace ThixBill.Controls;

/// <summary>
/// „In MatBill öffnen“ of an item's form: opens the item's page in MatBill's web UI (<see cref="LibraryService.WebUrlOf(IBillRecord)"/>). It shows only
/// in a MatBill library for an item MatBill knows (saved); the form calls <see cref="Update"/> whenever it shows another item.
/// </summary>
internal static class OpenInMatBill
{
    /// <summary>The button (icon <c>external</c>, like the libraries page) for the item <paramref name="record"/> gives when it is clicked.</summary>
    public static Button Create(Func<IBillRecord> record)
    {
        var button = Ui.Button("external", "In MatBill öffnen");
        button.IsVisible = false;
        button.Click += (_, _) =>
        {
            if (LibraryService.WebUrlOf(record()) is { } url)
            {
                Ui.OpenExternal(url);
            }
        };
        return button;
    }

    public static void Update(Button button, IBillRecord record) => button.IsVisible = LibraryService.WebUrlOf(record) is not null;
}
