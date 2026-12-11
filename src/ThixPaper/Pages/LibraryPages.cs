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
    private readonly Button _web = Ui.Button("external", "In MatPaper öffnen");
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
        _web.Click += (_, _) =>
        {
            if (_list.Table.SelectedItem is { } summary && LibraryService.WebUrl(summary.Library) is { } url)
            {
                Ui.OpenExternal(url);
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
        _frame.SetFooter(new ActionBar { Children = { _open, _add, _edit, _scan, _web, _delete } }, _list.Pager);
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
        _web.IsEnabled = chosen is not null && LibraryService.WebUrl(chosen.Library) is not null;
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
/// Creates or edits a library in tabs: Allgemein (name and kind), Verbindung (the folder, the share with its account, or MatPaper with its address and the sign-in of this computer in the browser – a code confirmed there)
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
    private readonly Button _signIn = Ui.Button("globe", "Im Browser anmelden", "MatButton.Primary");
    private readonly Button _openWeb = Ui.Button("external", "In MatPaper öffnen");
    private readonly Border _codeCard = new() { IsVisible = false };
    private readonly TextBlock _code = new() { FontSize = MatTokens.Type.Fs2xl, FontWeight = FontWeight.SemiBold, LetterSpacing = 3 };
    private readonly TextBlock _account = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _template = new();
    private readonly TextBlock _templateExample = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _save = Ui.Button("save", "Speichern", "MatButton.Primary");
    private readonly Button _back = Ui.Button("back", "Zurück");
    private readonly Button _delete = Ui.Button("trash", "Entfernen", "MatButton.Danger");
    private string _accountName = "";
    private string? _token;
    private Guid? _id;
    private CancellationTokenSource? _signingIn;

    public LibraryForm()
    {
        AutomationProperties.SetName(_name, "Name");
        AutomationProperties.SetName(_folder, "Ordner");
        AutomationProperties.SetName(_share, "Freigabe");
        AutomationProperties.SetName(_userName, "Benutzername");
        AutomationProperties.SetName(_password, "Passwort");
        AutomationProperties.SetName(_serverUrl, "Adresse");
        AutomationProperties.SetName(_code, "Code für die Anmeldung");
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
                _fields.Add(nameof(LibraryInput.Name), "Name", _name, "So heißt die Bibliothek in MatPaper, z. B. „Familienablage“.", _generalTab),
                _fields.Add(nameof(LibraryInput.Kind), "Art", _kind, tab: _generalTab),
            },
        };

        _folderPart.Children.Add(_fields.Add(nameof(LibraryInput.FolderPath), "Ordner", new DockPanel { Children = { Ui.Docked(browse, Dock.Right), _folder } },
            "Der Ordner mit den Dokumenten. MatPaper legt darin „Eingang“ und den Ordner .thixpaper an (Korrespondenten, Tags, Änderungsprotokoll, Vorschaubilder).", _connectionTab));
        _sharePart.Children.Add(_fields.Add(nameof(LibraryInput.ShareAddress), "Freigabe", _share,
            "Die Freigabe auf der NAS. Jeder Computer mit derselben Freigabe sieht dieselbe Bibliothek; die Angaben stehen lesbar in .matpaper.json neben den Dokumenten.", _connectionTab));
        _sharePart.Children.Add(FormFields.Pair(
            _fields.Add(nameof(LibraryInput.UserName), "Benutzername", _userName, "Leer: die Anmeldung von Windows bzw. macOS.", _connectionTab),
            _fields.Add(nameof(LibraryInput.Password), "Passwort", _password, "Bleibt auf diesem Computer (verschlüsselt), nie in der Cloud.", _connectionTab)));

        var codeHint = new TextBlock { Text = "Bestätige diesen Code im Browser. Die App verbindet sich, sobald du dort „Erlauben“ gewählt hast.", TextWrapping = TextWrapping.Wrap }
            .Themed("MatText.Muted");
        var cancelSignIn = Ui.Button("x", "Abbrechen");
        cancelSignIn.Click += (_, _) => _signingIn?.Cancel();
        _code.Use(TextBlock.ForegroundProperty, "Mat.AccentText");
        _code.FontFamily = (FontFamily?)Application.Current?.FindResource("Mat.Mono") ?? FontFamily.Default;
        _codeCard.Child = new StackPanel { Spacing = 8, Children = { Ui.Text("Dein Code", "MatText.Muted"), _code, codeHint, new ActionBar { Children = { cancelSignIn } } } };
        _codeCard.Themed("MatCard");
        _codeCard.Margin = new Thickness(0, 8, 0, 8);
        _signIn.Click += async (_, _) => await SignInAsync();
        _openWeb.Margin = new Thickness(8, 0, 0, 0);
        _openWeb.Click += (_, _) =>
        {
            if (LibraryService.WebUrl(_serverUrl.Text) is { } url)
            {
                Ui.OpenExternal(url);
            }
        };
        _serverUrl.TextChanged += (_, _) => _openWeb.IsEnabled = LibraryService.WebUrl(_serverUrl.Text) is not null;
        _account.Themed("MatText.Muted");
        _account.Margin = new Thickness(12, 0, 0, 0);
        _matPaperPart.Children.Add(_fields.Add(nameof(LibraryInput.ServerUrl), "Adresse des MatPaper-Servers", _serverUrl, tab: _connectionTab));
        _matPaperPart.Children.Add(_fields.Add(nameof(LibraryInput.ApiKey), "Anmeldung", new DockPanel { Children = { Ui.Docked(_signIn, Dock.Left), Ui.Docked(_openWeb, Dock.Right), _account } },
            "Die App öffnet den MatPaper-Server im Browser; dort erlaubst du diesen Computer. Er bekommt einen eigenen Schlüssel, der verschlüsselt auf diesem Computer bleibt, nie in der Cloud. " +
            "Auf dem MatPaper-Server unter Konto → Verbundene Apps trennst du ihn wieder.", _connectionTab));
        _matPaperPart.Children.Add(_codeCard);
        _connectionTab.Content = new StackPanel { Spacing = 4, Children = { _folderPart, _sharePart, _matPaperPart } };

        _templateExample.Themed("MatText.Muted");
        _template.TextChanged += (_, _) => ShowExample();
        var reset = Ui.Button("restore", "Wie der MatPaper-Server");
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
        DetachedFromVisualTree += (_, _) => _signingIn?.Cancel();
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

    internal TextBox ServerUrlBox => _serverUrl;

    internal Button SignInButton => _signIn;

    internal TextBlock CodeText => _code;

    internal TextBlock AccountText => _account;

    internal Button OpenWebButton => _openWeb;

    /// <summary>The snapshot draws the form while a sign-in waits for the browser.</summary>
    internal void ShowCodeForSnapshot(string code)
    {
        _code.Text = code;
        _codeCard.IsVisible = true;
        _signIn.IsEnabled = false;
    }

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
        "MatPaper vergisst die Bibliothek auf diesem Computer (mit der Cloud auf allen). Die Dokumente und ihre .matpaper.json bleiben, wo sie sind – du kannst sie jederzeit wieder als Bibliothek anlegen.",
        "Entfernen", isDestructive: true);

    public void Load(Guid? id)
    {
        _signingIn?.Cancel();
        _id = id;
        _token = null;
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
        _accountName = library?.AccountName ?? "";
        var signedIn = library is { HasSecret: true, Kind: LibraryKind.MatPaper };
        _account.Text = signedIn ? (_accountName.Length > 0 ? $"Angemeldet als {_accountName}." : "Angemeldet.") : "Noch nicht angemeldet.";
        SetSignInLabel(signedIn ? "Neu anmelden" : "Im Browser anmelden");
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
            _frame.Message.Show("Von deiner Organisation festgelegt: Bibliotheken auf einem MatPaper-Server sind ausgeschaltet (Richtlinie DisableMatPaper).", InfoSeverity.Warning);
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

    private void SetSignInLabel(string text)
    {
        _signIn.Content = new IconLabel { Icon = "globe", Text = text };
        AutomationProperties.SetName(_signIn, text);
    }

    /// <summary>
    /// The sign-in of this computer: MatPaper answers a code, the browser opens MatPaper's page to allow it, ThixPaper asks until the person said yes and then
    /// checks the key it got (whose it is, what it may).
    /// </summary>
    private async Task SignInAsync()
    {
        if (_signingIn is not null)
        {
            return;
        }

        _fields.Clear();
        _frame.Message.Hide();
        _signingIn = new CancellationTokenSource();
        _signIn.IsEnabled = false;
        var serverUrl = (_serverUrl.Text ?? "").Trim();
        try
        {
            var start = await LibraryService.StartMatPaperSignInAsync(serverUrl, _signingIn.Token);
            _code.Text = start.UserCode;
            _codeCard.IsVisible = true;
            Ui.OpenExternal(start.VerificationUrl);
            var token = await LibraryService.WaitForMatPaperSignInAsync(serverUrl, start, _signingIn.Token);
            var account = await LibraryService.CheckMatPaperAsync(serverUrl, token.Token, _signingIn.Token);
            _token = token.Token;
            _accountName = account.DisplayName.Length > 0 ? account.DisplayName : account.Username;
            _account.Text = account.CanWrite ? $"Angemeldet als {_accountName} – darf lesen und schreiben." : $"Angemeldet als {_accountName} – darf nur lesen.";
            SetSignInLabel("Neu anmelden");
            if (string.IsNullOrWhiteSpace(_name.Text))
            {
                _name.Text = "MatPaper";
            }

            _frame.Message.Show("Angemeldet. Speichere die Bibliothek, um sie zu öffnen.", InfoSeverity.Success);
        }
        catch (OperationCanceledException)
        {
            _frame.Message.Show("Die Anmeldung wurde abgebrochen.", InfoSeverity.Info);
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
            _codeCard.IsVisible = false;
            _signIn.IsEnabled = true;
            _signingIn.Dispose();
            _signingIn = null;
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
            ApiKey = Kind == LibraryKind.MatPaper ? _token : null,
            PathTemplate = (_template.Text ?? "").Trim(),
        };
        try
        {
            var library = LibraryService.Save(input);
            _password.Text = "";
            _token = null;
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
