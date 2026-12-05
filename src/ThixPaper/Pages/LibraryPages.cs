using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixPaper.Controls;
using ThixPaper.Core.Business;
using ThixPaper.Core.Models;
using ThixPaper.Core.Sources;
using ThixPaper.Dialogs;

namespace ThixPaper.Pages;

/// <summary>
/// The libraries of this computer (with the cloud: of every computer): a folder here, a share of the NAS that several computers open at the same time, or a
/// MatPaper server. One is open; Öffnen switches.
/// </summary>
public sealed class LibrariesPage : UserControl
{
    private readonly PageFrame _frame = new("Bibliotheken", "Wo deine Dokumente liegen. Jeder Computer mit derselben Verbindung sieht dieselbe Bibliothek – mit Korrespondenten, Tags und Eingang.");
    private readonly EntryList<LibrarySummary> _list;
    private readonly Button _open = Ui.Button("folder-open", "Öffnen", "MatButton.Primary");
    private readonly Button _add = Ui.Button("plus", "Neue Bibliothek");
    private readonly Button _edit = Ui.Button("edit", "Bearbeiten");
    private readonly Button _scan = Ui.Button("refresh", "Neu einlesen");
    private readonly Button _delete = Ui.Button("trash", "Entfernen", "MatButton.Danger");

    public LibrariesPage()
    {
        _list = new EntryList<LibrarySummary>("Bibliotheken suchen", "Bibliotheken", LibraryService.Summaries,
            (summary, search) => EntryList<LibrarySummary>.Has(summary.Library.Name, search) || EntryList<LibrarySummary>.Has(summary.Library.Address, search), summary => summary.Library.Id);
        var kind = _list.Toolbar.AddChoice("Art", ["Alle Arten", "Ordner", "Netzwerkfreigabe", "MatPaper"], 180);
        _list.Arrange = entries => (kind.SelectedIndex > 0 ? entries.Where(summary => (int)summary.Library.Kind == kind.SelectedIndex - 1) : entries)
            .OrderByDescending(summary => summary.IsCurrent).ThenBy(summary => summary.Library.Name, StringComparer.CurrentCultureIgnoreCase);
        _list.Table
            .AddColumn("Bibliothek", "2*", Cell)
            .AddColumn("Ort", "3*", summary => DataTable<LibrarySummary>.TextCell(summary.Library.Address, "Mat.TextMuted"))
            .AddColumn("Dokumente", "110", summary => DataTable<LibrarySummary>.TextCell(summary.DocumentCount >= 0 ? Formats.Count(summary.DocumentCount) : "–"), alignRight: true)
            .AddColumn("Zustand", "200", summary => State(summary));
        _list.Table.EmptyText = "Noch keine Bibliothek – lege eine an.";
        _list.Table.ItemActivated += async (_, summary) => await OpenAsync(summary.Library);
        _list.Table.SelectionChanged += (_, _) => UpdateActions();
        _open.Click += async (_, _) =>
        {
            if (_list.Table.SelectedItem is { } summary)
            {
                await OpenAsync(summary.Library);
            }
        };
        _add.Click += (_, _) => Ui.MainOf(this)?.ShowLibraryForm(null);
        _edit.Click += (_, _) =>
        {
            if (_list.Table.SelectedItem is { } summary)
            {
                Ui.MainOf(this)?.ShowLibraryForm(summary.Library.Id);
            }
        };
        _scan.Click += async (_, _) =>
        {
            try
            {
                var result = await LibraryService.ScanAsync();
                ShowMessage(result.HasChanges ? $"Eingelesen: {result.Added} neu, {result.Changed} geändert, {result.Removed} entfernt." : "Eingelesen – nichts hat sich geändert.", InfoSeverity.Success);
            }
            catch (BusinessException exception)
            {
                ShowMessage(exception.Message, InfoSeverity.Error);
            }

            Refresh();
        };
        _delete.Click += async (_, _) =>
        {
            if (_list.Table.SelectedItem is { } summary && await LibraryForm.ConfirmDeleteAsync(this, summary.Library))
            {
                try
                {
                    LibraryService.Delete(summary.Library.Id);
                    ShowMessage($"„{summary.Library.Name}“ ist entfernt – die Dokumente sind unberührt.", InfoSeverity.Success);
                }
                catch (BusinessException exception)
                {
                    ShowMessage(exception.Message, InfoSeverity.Error);
                }

                Refresh();
            }
        };
        ActionBar.SetSeparated(_delete, true);
        _frame.SetToolbar(_list.Toolbar);
        _frame.Body = _list.Table;
        _frame.SetFooter(new ActionBar { Children = { _open, _add, _edit, _scan, _delete } }, _list.Pager);
        Content = _frame;
        Ui.WhileShown(this, Subscribe, Unsubscribe, Refresh);
    }

    internal DataTable<LibrarySummary> Table => _list.Table;

    public void ShowMessage(string message, InfoSeverity severity) => _frame.Message.Show(message, severity);

    public void Refresh()
    {
        _list.Refresh();
        UpdateActions();
    }

    private void Subscribe()
    {
        LibraryService.ListChanged += OnChanged;
        LibraryService.CurrentChanged += OnChanged;
        LibraryService.StatusChanged += OnStatus;
    }

    private void Unsubscribe()
    {
        LibraryService.ListChanged -= OnChanged;
        LibraryService.CurrentChanged -= OnChanged;
        LibraryService.StatusChanged -= OnStatus;
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);

    private void OnStatus(object? sender, LibraryStatus status) => Ui.Post(() =>
    {
        if (status.State is LibraryState.Ready or LibraryState.Offline)
        {
            Refresh();
        }
    });

    private void UpdateActions()
    {
        var chosen = _list.Table.SelectedItem;
        var locked = AccessPolicy.IsConfigurationLocked;
        _open.IsEnabled = chosen is { IsCurrent: false };
        _add.IsEnabled = !locked;
        _edit.IsEnabled = chosen is not null;
        _scan.IsEnabled = chosen is { IsCurrent: true } && LibraryService.Status.State is LibraryState.Ready or LibraryState.Offline;
        _delete.IsEnabled = chosen is not null && !locked;
    }

    private async Task OpenAsync(Library library)
    {
        if (Ui.MainOf(this) is { } window)
        {
            await window.OpenLibraryAsync(library.Id);
        }
        else
        {
            await LibraryService.OpenAsync(library.Id);
        }

        Ui.MainOf(this)?.ShowDocuments(DocumentScope.All);
    }

    private static Control Cell(LibrarySummary summary)
    {
        var tile = Ui.IconTile(LibraryForm.IconOf(summary.Library.Kind), 34, 17);
        tile.Margin = new Thickness(0, 0, 12, 0);
        var name = new TextBlock { Text = summary.Library.Name, FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis };
        var line = new TextBlock { Text = LibraryForm.KindName(summary.Library.Kind) + (summary.IsCurrent ? " · geöffnet" : ""), FontSize = MatTokens.Type.FsXs }.Themed("MatText.Muted");
        return new DockPanel { Children = { Ui.Docked(tile, Dock.Left), new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, line } } } };
    }

    private static Control State(LibrarySummary summary)
    {
        if (!summary.IsCurrent)
        {
            return DataTable<LibrarySummary>.TextCell("Nicht geöffnet", "Mat.TextMuted");
        }

        var status = LibraryService.Status;
        return status.State switch
        {
            LibraryState.Ready => new StatePill("Bereit", "check-circle", Tone.Success),
            LibraryState.Offline => new StatePill("Nicht erreichbar", "alert", Tone.Warning),
            LibraryState.Scanning => new StatePill("Liest ein …", "refresh", Tone.Accent),
            _ => new StatePill("Öffnet …", "refresh", Tone.Accent),
        };
    }
}

/// <summary>
/// Creates or edits a library in tabs: Allgemein (name and kind), Verbindung (the folder, the share with its account, or MatPaper with its address and API key)
/// and Ablage (the template of the paths – not for MatPaper, which files by its own). Only the fields of the chosen kind show.
/// </summary>
public sealed class LibraryForm : UserControl
{
    private readonly PageFrame _frame = new("Neue Bibliothek");
    private readonly FormFields _fields = new();
    private readonly TabControl _tabs = new();
    private readonly TabItem _generalTab = new() { Header = "Allgemein" };
    private readonly TabItem _connectionTab = new() { Header = "Verbindung" };
    private readonly TabItem _filingTab = new() { Header = "Ablage" };
    private readonly TextBox _name = new();
    private readonly ChoiceCards _kind = new("Art", [
        new CardChoice("folder", "hard-drive", "Ordner", "Ein Ordner auf diesem Computer oder einem Laufwerk."),
        new CardChoice("share", "network", "Netzwerkfreigabe", "Eine Freigabe auf der NAS (SMB) – mehrere Computer öffnen sie zugleich."),
        new CardChoice("matpaper", "server", "MatPaper", "Die Dokumente deines MatPaper-Servers."),
    ]);
    private readonly StackPanel _folderPart = new();
    private readonly StackPanel _sharePart = new();
    private readonly StackPanel _matPaperPart = new();
    private readonly TextBox _folder = new();
    private readonly TextBox _share = new() { Watermark = @"\\nas\dokumente  oder  smb://nas/dokumente" };
    private readonly TextBox _userName = new();
    private readonly TextBox _password = new() { PasswordChar = '●' };
    private readonly TextBox _serverUrl = new() { Watermark = "https://paper.example.com" };
    private readonly TextBox _apiKey = new() { PasswordChar = '●', Watermark = "mp_…" };
    private readonly Button _check = Ui.Button("plug", "Verbindung prüfen");
    private readonly TextBlock _account = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _template = new();
    private readonly TextBlock _templateExample = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _save = Ui.Button("save", "Speichern", "MatButton.Primary");
    private readonly Button _back = Ui.Button("back", "Zurück");
    private readonly Button _delete = Ui.Button("trash", "Entfernen", "MatButton.Danger");
    private string _accountName = "";
    private Guid? _id;

    public LibraryForm()
    {
        AutomationProperties.SetName(_name, "Name");
        AutomationProperties.SetName(_folder, "Ordner");
        AutomationProperties.SetName(_share, "Freigabe");
        AutomationProperties.SetName(_userName, "Benutzername");
        AutomationProperties.SetName(_password, "Passwort");
        AutomationProperties.SetName(_serverUrl, "Adresse");
        AutomationProperties.SetName(_apiKey, "API-Schlüssel");
        AutomationProperties.SetName(_template, "Ablagevorlage");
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
                _fields.Add(nameof(LibraryInput.Name), "Name", _name, "So heißt die Bibliothek in ThixPaper, z. B. „Familienablage“.", _generalTab),
                _fields.Add(nameof(LibraryInput.Kind), "Art", _kind, tab: _generalTab),
            },
        };

        _folderPart.Children.Add(_fields.Add(nameof(LibraryInput.FolderPath), "Ordner", new DockPanel { Children = { Ui.Docked(browse, Dock.Right), _folder } },
            "Der Ordner mit den Dokumenten. ThixPaper legt darin „Eingang“ und den Ordner .thixpaper an (Korrespondenten, Tags, Änderungsprotokoll, Vorschaubilder).", _connectionTab));
        _sharePart.Children.Add(_fields.Add(nameof(LibraryInput.ShareAddress), "Freigabe", _share,
            "Die Freigabe auf der NAS. Jeder Computer mit derselben Freigabe sieht dieselbe Bibliothek; die Angaben stehen lesbar in .matpaper.json neben den Dokumenten.", _connectionTab));
        _sharePart.Children.Add(FormFields.Pair(
            _fields.Add(nameof(LibraryInput.UserName), "Benutzername", _userName, "Leer: die Anmeldung von Windows bzw. macOS.", _connectionTab),
            _fields.Add(nameof(LibraryInput.Password), "Passwort", _password, "Bleibt auf diesem Computer (verschlüsselt), nie in der Cloud.", _connectionTab)));

        _account.Themed("MatText.Muted");
        _check.Click += async (_, _) => await CheckAsync();
        _matPaperPart.Children.Add(_fields.Add(nameof(LibraryInput.ServerUrl), "Adresse von MatPaper", _serverUrl, tab: _connectionTab));
        _matPaperPart.Children.Add(_fields.Add(nameof(LibraryInput.ApiKey), "API-Schlüssel", _apiKey,
            "In MatPaper unter Konto → API anlegen. Bleibt auf diesem Computer (verschlüsselt), nie in der Cloud. Ein Schlüssel ohne Schreibrecht zeigt die Dokumente nur an.", _connectionTab));
        _matPaperPart.Children.Add(new ActionBar { Margin = new Thickness(0, 4, 0, 4), Children = { _check } });
        _matPaperPart.Children.Add(_account);
        _connectionTab.Content = new StackPanel { Spacing = 4, Children = { _folderPart, _sharePart, _matPaperPart } };

        _templateExample.Themed("MatText.Muted");
        _template.TextChanged += (_, _) => ShowExample();
        var reset = Ui.Button("restore", "Wie MatPaper");
        reset.Click += (_, _) => _template.Text = Library.DefaultPathTemplate;
        _filingTab.Content = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                _fields.Add(nameof(LibraryInput.PathTemplate), "Ablagevorlage", _template,
                    "Wohin ein übernommenes Dokument kommt. Platzhalter: " + string.Join(" ", Core.Files.PathTemplate.Tokens) + ". Ändert sich ein Korrespondent oder Titel, zieht die Datei mit um.", _filingTab),
                _templateExample,
                new ActionBar { Margin = new Thickness(0, 8, 0, 0), Children = { reset } },
            },
        };

        _tabs.Items.Add(_generalTab);
        _tabs.Items.Add(_connectionTab);
        _tabs.Items.Add(_filingTab);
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
        LibraryKind.MatPaper => "server",
        _ => "hard-drive",
    };

    public static string KindName(LibraryKind kind) => kind switch
    {
        LibraryKind.NetworkShare => "Netzwerkfreigabe",
        LibraryKind.MatPaper => "MatPaper",
        _ => "Ordner",
    };

    internal static Task<bool> ConfirmDeleteAsync(Control owner, Library library) => ConfirmDialog.AskAsync(Ui.WindowOf(owner), $"„{library.Name}“ entfernen?",
        "ThixPaper vergisst die Bibliothek auf diesem Computer (mit der Cloud auf allen). Die Dokumente und ihre .matpaper.json bleiben, wo sie sind – du kannst sie jederzeit wieder als Bibliothek anlegen.",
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
        _kind.SelectedKey = library?.Kind switch { LibraryKind.NetworkShare => "share", LibraryKind.MatPaper => "matpaper", _ => "folder" };
        _kind.IsEnabled = library is null;
        _folder.Text = library?.FolderPath ?? "";
        _share.Text = library?.ShareAddress ?? "";
        _userName.Text = library?.UserName ?? "";
        _password.Text = "";
        _password.Watermark = library is { HasSecret: true, Kind: LibraryKind.NetworkShare } ? "gespeichert – leer lassen, um es zu behalten" : "";
        _serverUrl.Text = library?.ServerUrl ?? "";
        _apiKey.Text = "";
        _apiKey.Watermark = library is { HasSecret: true, Kind: LibraryKind.MatPaper } ? "gespeichert – leer lassen, um ihn zu behalten" : "mp_…";
        _accountName = library?.AccountName ?? "";
        _account.Text = _accountName.Length > 0 ? $"Schlüssel von {_accountName}." : "";
        _template.Text = library?.PathTemplate ?? Library.DefaultPathTemplate;
        _delete.IsVisible = library is not null;
        _save.IsEnabled = _delete.IsEnabled = !AccessPolicy.IsConfigurationLocked;
        if (AccessPolicy.IsConfigurationLocked)
        {
            _frame.Message.Show("Von deiner Organisation festgelegt: Bibliotheken können nicht geändert werden (Richtlinie LockConfiguration).", InfoSeverity.Info);
        }

        _tabs.SelectedIndex = 0;
        ShowKind();
    }

    private LibraryKind Kind => _kind.SelectedKey switch { "share" => LibraryKind.NetworkShare, "matpaper" => LibraryKind.MatPaper, _ => LibraryKind.Folder };

    private void ShowKind()
    {
        _folderPart.IsVisible = Kind == LibraryKind.Folder;
        _sharePart.IsVisible = Kind == LibraryKind.NetworkShare;
        _matPaperPart.IsVisible = Kind == LibraryKind.MatPaper;

        // MatPaper files its documents by its own storage locations
        _filingTab.IsVisible = Kind != LibraryKind.MatPaper;
        if (Kind == LibraryKind.MatPaper && !AccessPolicy.IsLibraryKindAllowed(LibraryKind.MatPaper))
        {
            _frame.Message.Show("Von deiner Organisation festgelegt: Bibliotheken in MatPaper sind ausgeschaltet (Richtlinie DisableMatPaper).", InfoSeverity.Warning);
        }

        ShowExample();
    }

    private void ShowExample()
    {
        var template = (_template.Text ?? "").Trim();
        if (Core.Files.PathTemplate.Problem(template) is { } problem)
        {
            _templateExample.Text = problem;
            return;
        }

        var example = Core.Files.PathTemplate.Build(template, new DocumentMeta
        {
            Title = "Stromabrechnung", Correspondent = "Stadtwerke", DocumentType = "Rechnung", ArchiveSerialNumber = 117,
        }, new DateOnly(2026, 3, 14), "scan.pdf");
        _templateExample.Text = "Beispiel: " + example;
    }

    private async Task CheckAsync()
    {
        _fields.Clear();
        _frame.Message.Hide();
        _check.IsEnabled = false;
        try
        {
            var key = (_apiKey.Text ?? "").Trim();
            if (key.Length == 0 && _id is { } id && LibraryService.Find(id) is { HasSecret: true })
            {
                _frame.Message.Show("Der gespeicherte Schlüssel wird beim Öffnen geprüft. Gib einen neuen ein, um ihn hier zu prüfen.", InfoSeverity.Info);
                return;
            }

            var account = await LibraryService.CheckMatPaperAsync((_serverUrl.Text ?? "").Trim(), key);
            _accountName = account.DisplayName.Length > 0 ? account.DisplayName : account.Username;
            _account.Text = account.CanWrite
                ? $"Schlüssel „{account.KeyName}“ von {_accountName} – darf lesen und schreiben."
                : $"Schlüssel „{account.KeyName}“ von {_accountName} – darf nur lesen.";
            if (string.IsNullOrWhiteSpace(_name.Text))
            {
                _name.Text = "MatPaper";
            }

            _frame.Message.Show("Die Verbindung zu MatPaper steht.", InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            if (!_fields.ShowError(exception.Field, exception.Message))
            {
                _frame.Message.Show(exception.Message, InfoSeverity.Error);
            }
        }
        finally
        {
            _check.IsEnabled = true;
        }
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
            AccountName = _accountName,
            ApiKey = string.IsNullOrWhiteSpace(_apiKey.Text) ? null : _apiKey.Text.Trim(),
            PathTemplate = (_template.Text ?? "").Trim(),
        };
        try
        {
            var library = LibraryService.Save(input);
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
        catch (BusinessException exception)
        {
            if (!_fields.ShowError(exception.Field, exception.Message))
            {
                _frame.Message.Show(exception.Message, InfoSeverity.Error);
            }
        }
    }
}
