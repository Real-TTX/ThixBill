using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using MatDesktop;
using ThixBill.Controls;
using ThixBill.Core.Business;
using ThixBill.Core.Models;
using ThixBill.Dialogs;

namespace ThixBill.Pages;

/// <summary>
/// Creates or edits a library in tabs: Allgemein (name and kind) and Verbindung (the folder, the share with its account, the folder of a cloud library, or
/// MatBill with its API key and "Verbindung prüfen"). Only the fields of the chosen kind show.
/// </summary>
public sealed class LibraryForm : UserControl
{
    private readonly PageFrame _frame = new("Neue Bibliothek");
    private readonly FormFields _fields = new();
    private readonly TabControl _tabs = new();
    private readonly TabItem _generalTab = new() { Header = "Allgemein" };
    private readonly TabItem _connectionTab = new() { Header = "Verbindung" };
    private readonly TextBox _name = new();
    private readonly ChoiceCards _kind = new("Art", [
        new CardChoice("cloud", "cloud", "ThixCloud", "Ein Ordner auf diesem Computer, den die ThixCloud auf all deinen Geräten gleich hält – auch offline."),
        new CardChoice("folder", "hard-drive", "Ordner", "Ein Ordner auf diesem Computer oder einem Laufwerk, nur hier."),
        new CardChoice("share", "network", "Netzwerkfreigabe", "Eine Freigabe auf der NAS (SMB) – mehrere Computer öffnen sie zugleich."),
        new CardChoice("matbill", "server", "MatBill", "Die Rechnungen deines MatBill-Servers – ThixBill arbeitet über dessen API."),
    ]);
    private readonly StackPanel _folderPart = new();
    private readonly StackPanel _sharePart = new();
    private readonly StackPanel _matBillPart = new();
    private readonly TextBox _folder = new();
    private readonly MatDesktop.MatFormField _folderField;
    private readonly TextBox _share = new() { Watermark = @"\\nas\buero  oder  smb://nas/buero" };
    private readonly TextBox _userName = new();
    private readonly TextBox _password = new() { PasswordChar = '●' };
    private readonly TextBox _serverUrl = new() { Watermark = "https://bill.example.com" };
    private readonly TextBox _apiKey = new() { PasswordChar = '●', Watermark = "mbk_…" };
    private readonly Button _check = Ui.Button("plug", "Verbindung prüfen");
    private readonly TextBlock _account = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _save = Ui.Button("save", "Speichern", "MatButton.Primary");
    private readonly Button _back = Ui.Button("back", "Zurück");
    private readonly Button _delete = Ui.Button("trash", "Entfernen", "MatButton.Danger");
    private string _accountName = "";
    private Guid? _id;

    public LibraryForm()
    {
        foreach (var (box, name) in new (Control, string)[] { (_name, "Name"), (_folder, "Ordner"), (_share, "Freigabe"), (_userName, "Benutzername"), (_password, "Passwort"), (_serverUrl, "Adresse"), (_apiKey, "API-Schlüssel") })
        {
            AutomationProperties.SetName(box, name);
        }

        _kind.SelectionChanged += (_, _) => ShowKind();
        var browse = Ui.Button("folder-open", "Durchsuchen …");
        browse.Margin = new Thickness(8, 0, 0, 0);
        browse.Click += async (_, _) =>
        {
            if (await FolderPicker.PickAsync(this, "Ordner der Bibliothek wählen", _folder.Text) is { } folder)
            {
                _folder.Text = folder;
                if (string.IsNullOrWhiteSpace(_name.Text))
                {
                    _name.Text = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                }
            }
        };

        _generalTab.Content = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                _fields.Add(nameof(LibraryInput.Name), "Name", _name, "So heißt die Bibliothek in ThixBill, z. B. „Büro“.", _generalTab),
                _fields.Add(nameof(LibraryInput.Kind), "Art", _kind, tab: _generalTab),
            },
        };

        _folderField = _fields.Add(nameof(LibraryInput.FolderPath), "Ordner", new DockPanel { Children = { Ui.Docked(browse, Dock.Right), _folder } },
            "Hier legt ThixBill lesbare Ordner an: Rechnungen, Angebote, Ausgaben, Kunden, Artikel – und .thixbill für das Änderungsprotokoll.", _connectionTab);
        _folderPart.Children.Add(_folderField);
        _sharePart.Children.Add(_fields.Add(nameof(LibraryInput.ShareAddress), "Freigabe", _share,
            "Jeder Computer mit derselben Freigabe sieht dieselbe Bibliothek. Eine Datenbank liegt dort nicht – nur lesbare Dateien.", _connectionTab));
        _sharePart.Children.Add(FormFields.Pair(
            _fields.Add(nameof(LibraryInput.UserName), "Benutzername", _userName, "Leer: die Anmeldung von Windows bzw. macOS.", _connectionTab),
            _fields.Add(nameof(LibraryInput.Password), "Passwort", _password, "Bleibt auf diesem Computer (verschlüsselt), nie in der Cloud.", _connectionTab)));
        _account.Themed("MatText.Muted");
        _check.Click += async (_, _) => await CheckAsync();
        _matBillPart.Children.Add(_fields.Add(nameof(LibraryInput.ServerUrl), "Adresse von MatBill", _serverUrl, tab: _connectionTab));
        _matBillPart.Children.Add(_fields.Add(nameof(LibraryInput.ApiKey), "API-Schlüssel", _apiKey,
            "In MatBill unter Einstellungen › API einen Client mit „Darf wie ein Programm alles lesen und ändern (ThixBill)“ anlegen. Bleibt verschlüsselt auf diesem Computer.", _connectionTab));
        _matBillPart.Children.Add(new ActionBar { Margin = new Thickness(0, 4, 0, 4), Children = { _check } });
        _matBillPart.Children.Add(_account);
        _connectionTab.Content = new StackPanel { Spacing = 4, Children = { _folderPart, _sharePart, _matBillPart } };

        _tabs.Items.Add(_generalTab);
        _tabs.Items.Add(_connectionTab);
        _save.IsDefault = true;
        _save.Click += async (_, _) => await SaveAsync();
        _back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        _delete.Click += async (_, _) =>
        {
            if (_id is { } id && LibraryService.Find(id) is { } library && await ConfirmDeleteAsync(this, library))
            {
                try
                {
                    LibraryService.Delete(id);
                    Closed?.Invoke(null);
                }
                catch (BusinessException exception)
                {
                    _frame.Message.Show(exception.Message, InfoSeverity.Error);
                }
            }
        };
        _frame.Body = PageFrame.FormBody(_tabs, 820);
        _frame.SetFooter(PageFrame.FormActions(_save, _back, _delete));
        Content = _frame;
    }

    /// <summary>Called with the saved library (null after removing it).</summary>
    public Action<Library?>? Closed { get; set; }

    internal TextBox NameBox => _name;

    internal TextBox FolderBox => _folder;

    internal ChoiceCards KindCards => _kind;

    internal TabControl Tabs => _tabs;

    internal Button SaveButton => _save;

    public static string IconOf(LibraryKind kind) => kind switch
    {
        LibraryKind.NetworkShare => "network",
        LibraryKind.MatBill => "server",
        LibraryKind.Cloud => "cloud",
        _ => "hard-drive",
    };

    public static string KindName(LibraryKind kind) => kind switch
    {
        LibraryKind.NetworkShare => "Netzwerkfreigabe",
        LibraryKind.MatBill => "MatBill",
        LibraryKind.Cloud => "ThixCloud",
        _ => "Ordner",
    };

    internal static Task<bool> ConfirmDeleteAsync(Control owner, Library library) => ConfirmDialog.AskAsync(Ui.WindowOf(owner), $"„{library.Name}“ entfernen?",
        "ThixBill vergisst die Bibliothek auf diesem Computer (mit der Cloud auf allen). Rechnungen, PDFs und Belege bleiben, wo sie sind – du kannst sie jederzeit wieder als Bibliothek anlegen.",
        "Entfernen", isDestructive: true);

    public void Load(Guid? id)
    {
        _id = id;
        _fields.Clear();
        _frame.Message.Hide();
        var library = id is { } known ? LibraryService.Find(known) : null;
        _frame.TitleText.Text = library is null ? "Neue Bibliothek" : $"Bibliothek „{library.Name}“";
        _frame.Subtitle = library is null ? "" : $"{KindName(library.Kind)} · {library.Address}";
        _name.Text = library?.Name ?? "";
        _kind.SelectedKey = library?.Kind switch
        {
            LibraryKind.NetworkShare => "share",
            LibraryKind.MatBill => "matbill",
            LibraryKind.Folder => "folder",
            LibraryKind.Cloud => "cloud",
            _ => CloudSyncService.IsConnected ? "cloud" : "folder",
        };
        _kind.IsEnabled = library is null;
        _folder.Text = library?.FolderPath ?? "";
        _folder.IsEnabled = library is not { Kind: LibraryKind.Cloud };
        _share.Text = library?.ShareAddress ?? "";
        _userName.Text = library?.UserName ?? "";
        _password.Text = "";
        _password.Watermark = library?.HasSecret == true && library.Kind == LibraryKind.NetworkShare ? "gespeichert – leer lassen, um es zu behalten" : "";
        _serverUrl.Text = library?.ServerUrl ?? "";
        _apiKey.Text = "";
        _apiKey.Watermark = library?.HasSecret == true && library.Kind == LibraryKind.MatBill ? "gespeichert – leer lassen, um ihn zu behalten" : "mbk_…";
        _accountName = library?.AccountName ?? "";
        _account.Text = _accountName.Length > 0 ? $"Verbunden als Client „{_accountName}“." : "";
        _delete.IsVisible = library is not null;
        _save.IsEnabled = _delete.IsEnabled = !AccessPolicy.IsConfigurationLocked;
        if (AccessPolicy.IsConfigurationLocked)
        {
            _frame.Message.Show("Von deiner Organisation festgelegt: Bibliotheken können nicht geändert werden (Richtlinie LockConfiguration).", InfoSeverity.Info);
        }

        _tabs.SelectedIndex = 0;
        ShowKind();
    }

    private LibraryKind Kind => _kind.SelectedKey switch
    {
        "share" => LibraryKind.NetworkShare,
        "matbill" => LibraryKind.MatBill,
        "cloud" => LibraryKind.Cloud,
        _ => LibraryKind.Folder,
    };

    private void ShowKind()
    {
        _folderPart.IsVisible = Kind is LibraryKind.Folder or LibraryKind.Cloud;
        _sharePart.IsVisible = Kind == LibraryKind.NetworkShare;
        _matBillPart.IsVisible = Kind == LibraryKind.MatBill;
        _folderField.Hint = Kind == LibraryKind.Cloud
            ? "Leer: Dokumente/ThixBill/<Name>. Hier liegt die lesbare Kopie; die ThixCloud gleicht sie mit deinen anderen Geräten ab."
            : "Hier legt ThixBill lesbare Ordner an: Rechnungen, Angebote, Ausgaben, Kunden, Artikel – und .thixbill für das Änderungsprotokoll.";
        if (Kind == LibraryKind.Cloud && !CloudSyncService.IsConnected)
        {
            _frame.Message.Show("Für eine Cloud-Bibliothek verbinde ThixBill zuerst mit der ThixCloud (Einstellungen › ThixCloud).", InfoSeverity.Warning);
        }
        else if (Kind == LibraryKind.MatBill && !AccessPolicy.IsLibraryKindAllowed(LibraryKind.MatBill))
        {
            _frame.Message.Show("Von deiner Organisation festgelegt: Bibliotheken in MatBill sind ausgeschaltet (Richtlinie DisableMatBill).", InfoSeverity.Warning);
        }
        else
        {
            _frame.Message.Hide();
        }
    }

    private async Task CheckAsync()
    {
        _fields.Clear();
        _frame.Message.Hide();
        var key = (_apiKey.Text ?? "").Trim();
        if (key.Length == 0)
        {
            _fields.ShowError(nameof(LibraryInput.ApiKey), "Gib den API-Schlüssel an, um die Verbindung zu prüfen.");
            return;
        }

        _check.IsEnabled = false;
        await PageActions.RunAsync(_frame.Message, async () =>
        {
            var info = await LibraryService.CheckMatBillAsync(_serverUrl.Text ?? "", key);
            _accountName = info.Client;
            _account.Text = $"Verbunden mit {info.Server} {info.Version} als Client „{info.Client}“.";
            if (string.IsNullOrWhiteSpace(_name.Text))
            {
                _name.Text = "MatBill";
            }
        }, "Die Verbindung steht. Speichere die Bibliothek.", _fields);
        _check.IsEnabled = true;
    }

    private async Task SaveAsync()
    {
        _fields.Clear();
        _frame.Message.Hide();
        var input = new LibraryInput
        {
            Id = _id,
            Name = (_name.Text ?? "").Trim(),
            Kind = Kind,
            FolderPath = (_folder.Text ?? "").Trim(),
            ShareAddress = (_share.Text ?? "").Trim(),
            UserName = (_userName.Text ?? "").Trim(),
            Password = string.IsNullOrEmpty(_password.Text) ? null : _password.Text,
            ServerUrl = (_serverUrl.Text ?? "").Trim(),
            ApiKey = string.IsNullOrEmpty(_apiKey.Text) ? null : _apiKey.Text,
            AccountName = _accountName,
        };
        Library? library = null;
        if (!await PageActions.RunAsync(_frame.Message, () =>
            {
                library = LibraryService.Save(input);
                return Task.CompletedTask;
            }, fields: _fields) || library is null)
        {
            return;
        }

        _password.Text = "";
        _apiKey.Text = "";
        if (_id is null || LibraryService.Current?.Id == library.Id)
        {
            if (Ui.MainOf(this) is { } window)
            {
                await window.OpenLibraryAsync(library.Id);
            }
            else
            {
                await LibraryService.OpenAsync(library.Id);
            }
        }

        Closed?.Invoke(library);
    }
}
