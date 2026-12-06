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
using ThixPaper.Controls;
using ThixPaper.Core.Business;
using ThixPaper.Core.Infrastructure;
using ThixPaper.Core.Models;
using ThixPaper.Core.Platform;
using ThixPaper.Pages;

namespace ThixPaper;

/// <summary>
/// The main window: the documents of the library (all, the inbox, the newest, with an amount, of a correspondent, type, tag or project, a saved search), one
/// document, the lists of correspondents, types, tags and projects, the saved searches, Hinzufügen, the tasks, the libraries, the trash, the settings and About in one window.
/// Forms and the document open on top of a page and "Zurück" (or Esc) returns to it. Closing the window only hides it: ThixPaper keeps the library up to date in
/// the tray / menu bar. Keys: Ctrl/Cmd+1 Alle Dokumente, +2 Eingang, +I Hinzufügen, +F search, +, Einstellungen, +B fold the menu, F5 read the library again,
/// Esc back.
/// </summary>
public partial class MainWindow : MatWindow
{
    private readonly DocumentsPage _documents = new();
    private readonly Lazy<DocumentPage> _document = new(() => new DocumentPage());
    private readonly Lazy<CatalogPage> _catalog = new(() => new CatalogPage());
    private readonly Lazy<CatalogForm> _catalogForm = new(() => new CatalogForm());
    private readonly Lazy<SearchesPage> _searches = new(() => new SearchesPage());
    private readonly Lazy<SearchForm> _searchForm = new(() => new SearchForm());
    private readonly Lazy<ImportPage> _import = new(() => new ImportPage());
    private readonly Lazy<TasksPage> _tasks = new(() => new TasksPage());
    private readonly Lazy<TaskForm> _taskForm = new(() => new TaskForm());
    private readonly Lazy<MatPaperRuleForm> _matPaperRuleForm = new(() => new MatPaperRuleForm());
    private readonly Lazy<MatPaperGroupForm> _matPaperGroupForm = new(() => new MatPaperGroupForm());
    private readonly Lazy<MatPaperExportForm> _matPaperExportForm = new(() => new MatPaperExportForm());
    private readonly Lazy<MatPaperConnectionForm> _matPaperConnectionForm = new(() => new MatPaperConnectionForm());
    private readonly Lazy<LibrariesPage> _libraries = new(() => new LibrariesPage());
    private readonly Lazy<LibraryForm> _libraryForm = new(() => new LibraryForm());
    private readonly Lazy<TrashPage> _trash = new(() => new TrashPage());
    private readonly Lazy<BlocklistPage> _blocklist = new(() => new BlocklistPage());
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
        Sidebar.AddSearchRequested += (_, _) => ShowSearchForm(null, null);
        Sidebar.DocumentsDroppedOnTag += async (_, drop) => await _documents.RunAsync(async () =>
        {
            await DocumentService.ChangeTagAsync(drop.Ids, drop.Tag, add: true);
            return $"„{drop.Tag}“ an {(drop.Ids.Count == 1 ? "1 Dokument" : $"{drop.Ids.Count} Dokumente")}.";
        });
        Sidebar.FoldChanged += (_, folded) =>
        {
            SettingsService.Remember(current => current with { IsSidebarCollapsed = folded });
            ApplySidebar();
        };
        AddToMenuFoot();
        LibraryButton.Click += (_, _) => ShowLibraryMenu();
        Sidebar.Current = DocumentSidebar.AllKey;
        PageHost.Content = _documents;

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

    public DocumentSidebar Menu => Sidebar;

    public TextBlock CloudText { get; private set; } = null!;

    public TextBlock LibraryStateText { get; private set; } = null!;

    public string LibraryTitle => LibraryText.Text ?? "";

    public DocumentsPage DocumentsPage => _documents;

    public DocumentPage DocumentPage => _document.Value;

    public CatalogPage CatalogPage => _catalog.Value;

    public CatalogForm CatalogForm => _catalogForm.Value;

    public SearchesPage SearchesPage => _searches.Value;

    public SearchForm SearchForm => _searchForm.Value;

    public ImportPage ImportPage => _import.Value;

    public TasksPage TasksPage => _tasks.Value;

    public TaskForm TaskForm => _taskForm.Value;

    public MatPaperRuleForm MatPaperRuleForm => _matPaperRuleForm.Value;

    public MatPaperGroupForm MatPaperGroupForm => _matPaperGroupForm.Value;

    public MatPaperExportForm MatPaperExportForm => _matPaperExportForm.Value;

    public MatPaperConnectionForm MatPaperConnectionForm => _matPaperConnectionForm.Value;

    public LibrariesPage LibrariesPage => _libraries.Value;

    public LibraryForm LibraryForm => _libraryForm.Value;

    public TrashPage TrashPage => _trash.Value;

    public BlocklistPage BlocklistPage => _blocklist.Value;

    public SettingsPage SettingsPage => _settings.Value;

    public object? CurrentPage => PageHost.Content;

    private Button CloudStatus { get; set; } = null!;

    private Ellipse CloudDot { get; set; } = null!;

    private Ellipse LibraryStateDot { get; set; } = null!;

    public void ToggleSidebar() => Sidebar.IsFolded = !Sidebar.IsFolded;

    /// <summary>Opens another library (the title bar, the tray, the libraries, the form of a new one); true when it was not the open one.</summary>
    public async Task<bool> OpenLibraryAsync(Guid id)
    {
        var changes = LibraryService.Current is not { } open || open != LibraryService.Find(id);
        await LibraryService.OpenAsync(id);
        if (changes)
        {
            DocumentImages.Clear();
            if (PageHost.Content is Pages.DocumentPage || _history.Any(entry => entry.Page is Pages.DocumentPage))
            {
                ShowDocuments(DocumentScope.All);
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

    /// <summary>A view of the documents.</summary>
    public void ShowDocuments(DocumentScope scope)
    {
        var key = scope switch
        {
            DocumentScope.Inbox => DocumentSidebar.InboxKey,
            DocumentScope.Recent => DocumentSidebar.RecentKey,
            DocumentScope.WithAmount => DocumentSidebar.AmountKey,
            _ => DocumentSidebar.AllKey,
        };
        ShowSection(key, _documents);
        _documents.Show(scope);
    }

    /// <summary>The documents of a correspondent, type, tag or project.</summary>
    public void ShowName(CatalogKind kind, string name)
    {
        Sidebar.Reveal(kind);
        ShowSection(DocumentSidebar.NameKey(kind, name), _documents);
        _documents.Show(DocumentScope.All, (kind, name));
    }

    public void ShowSearch(Guid id)
    {
        if (SearchService.Find(id) is not { } search)
        {
            ShowDocuments(DocumentScope.All);
            return;
        }

        ShowSection(DocumentSidebar.SearchPrefix + id.ToString("D"), _documents);
        _documents.Show(search.Scope, search: search);
    }

    public void ShowCatalog(CatalogKind kind)
    {
        ShowSection(DocumentSidebar.CatalogPrefix + kind, _catalog.Value);
        _catalog.Value.Show(kind);
    }

    public void ShowSearches() => ShowSection(DocumentSidebar.SearchesKey, _searches.Value);

    public void ShowImport() => ShowSection(DocumentSidebar.ImportKey, _import.Value);

    public void ShowTasks() => ShowSection(DocumentSidebar.TasksKey, _tasks.Value);

    public void ShowLibraries() => ShowSection(DocumentSidebar.LibrariesKey, _libraries.Value);

    public void ShowTrash() => ShowSection(DocumentSidebar.TrashKey, _trash.Value);

    public void ShowSettings(string? tab = null)
    {
        ShowSection(DocumentSidebar.SettingsKey, _settings.Value);
        if (tab is not null)
        {
            _settings.Value.SelectTab(tab);
        }
    }

    public void ShowAbout() => ShowSection(null, _about.Value);

    // ---------------------------------------------------------------------------------------------------------------- pages on top

    /// <summary>One document; <paramref name="list"/> is the list it was opened from (previous and next).</summary>
    public void ShowDocument(long id, IReadOnlyList<long> list)
    {
        Push(_document.Value);
        _document.Value.Load(id, list);
    }

    public void ShowCatalogForm(CatalogKind kind, string? name)
    {
        _catalogForm.Value.Load(kind, name);
        Push(_catalogForm.Value);
    }

    /// <summary>A saved search (null: a new one, with what <paramref name="template"/> filters).</summary>
    public void ShowSearchForm(Guid? id, SavedSearch? template)
    {
        _searchForm.Value.Load(id, template);
        Push(_searchForm.Value);
    }

    /// <summary>The blocked contents, opened from the trash (Zurück goes back there).</summary>
    public void ShowBlocklist()
    {
        Push(_blocklist.Value);
        _ = _blocklist.Value.RefreshAsync();
    }

    /// <summary>A task of this computer (null: a new one of <paramref name="kind"/>).</summary>
    public void ShowTaskForm(Guid? id, LibraryTaskKind kind = LibraryTaskKind.Import)
    {
        _taskForm.Value.Load(id, kind);
        Push(_taskForm.Value);
    }

    /// <summary>An import rule of MatPaper (null: a new one, in the group <paramref name="groupId"/> when given).</summary>
    public void ShowMatPaperRuleForm(long? id, long? groupId)
    {
        _matPaperRuleForm.Value.Start(id, groupId: groupId);
        Push(_matPaperRuleForm.Value);
    }

    public void ShowMatPaperGroupForm(long? id)
    {
        _matPaperGroupForm.Value.Start(id);
        Push(_matPaperGroupForm.Value);
    }

    /// <summary>An export task of MatPaper (<paramref name="type"/>: <c>backup</c> or <c>export</c> for a new one).</summary>
    public void ShowMatPaperExportForm(long? id, string type)
    {
        _matPaperExportForm.Value.Start(id, type);
        Push(_matPaperExportForm.Value);
    }

    public void ShowMatPaperConnectionForm(long? id, string kind)
    {
        _matPaperConnectionForm.Value.Start(id, kind);
        Push(_matPaperConnectionForm.Value);
    }

    public void ShowLibraryForm(Guid? id)
    {
        _libraryForm.Value.Load(id);
        Push(_libraryForm.Value);
    }

    /// <summary>Back to the page a form or the document was opened from (the documents when there is none).</summary>
    public void GoBack()
    {
        if (_history.Count == 0)
        {
            ShowDocuments(DocumentScope.All);
            return;
        }

        var (page, key) = _history.Pop();
        Sidebar.Current = key;
        PageHost.Content = page;
        switch (page)
        {
            case Pages.DocumentsPage documents:
                documents.Reload();
                break;
            case Pages.CatalogPage catalog:
                catalog.Refresh();
                break;
            case Pages.SearchesPage searches:
                searches.Refresh();
                break;
            case Pages.LibrariesPage libraries:
                libraries.Refresh();
                break;
            case Pages.TasksPage tasks:
                tasks.Refresh();
                break;
        }
    }

    private void Navigate(string key)
    {
        switch (key)
        {
            case DocumentSidebar.InboxKey:
                ShowDocuments(DocumentScope.Inbox);
                break;
            case DocumentSidebar.RecentKey:
                ShowDocuments(DocumentScope.Recent);
                break;
            case DocumentSidebar.AmountKey:
                ShowDocuments(DocumentScope.WithAmount);
                break;
            case DocumentSidebar.TrashKey:
                ShowTrash();
                break;
            case DocumentSidebar.SearchesKey:
                ShowSearches();
                break;
            case DocumentSidebar.ImportKey:
                ShowImport();
                break;
            case DocumentSidebar.TasksKey:
                ShowTasks();
                break;
            case DocumentSidebar.LibrariesKey:
                ShowLibraries();
                break;
            case DocumentSidebar.SettingsKey:
                ShowSettings();
                break;
            case var catalog when catalog.StartsWith(DocumentSidebar.CatalogPrefix, StringComparison.Ordinal)
                                  && Enum.TryParse<CatalogKind>(catalog[DocumentSidebar.CatalogPrefix.Length..], out var kind):
                ShowCatalog(kind);
                break;
            case var name when DocumentSidebar.ParseNameKey(name) is { } parsed:
                ShowName(parsed.Kind, parsed.Name);
                break;
            case var search when search.StartsWith(DocumentSidebar.SearchPrefix, StringComparison.Ordinal)
                                 && Guid.TryParse(search[DocumentSidebar.SearchPrefix.Length..], out var id):
                ShowSearch(id);
                break;
            default:
                ShowDocuments(DocumentScope.All);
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

    /// <summary>What a form does when it is done: back to where it came from, with a message there.</summary>
    private void WireForms()
    {
        _catalogForm.Value.Closed = entry =>
        {
            RefreshSidebar(); // the new or renamed name is in the menu at once
            GoBack();
            if (PageHost.Content is Pages.CatalogPage catalog)
            {
                catalog.ShowMessage(entry is null ? "Gelöscht – die Dokumente bleiben." : $"„{entry.Name}“ ist gespeichert.", InfoSeverity.Success);
            }
        };
        _searchForm.Value.Closed = search =>
        {
            GoBack();
            if (search is not null)
            {
                RefreshSidebar(); // the new search is in the menu before it is chosen there
                ShowSearch(search.Id);
                _documents.ShowMessage($"„{search.Name}“ ist gespeichert und steht im Menü.", InfoSeverity.Success);
            }
            else if (PageHost.Content is Pages.SearchesPage searches)
            {
                searches.ShowMessage("Die Suche ist gelöscht.", InfoSeverity.Success);
            }
        };
        _libraryForm.Value.Closed = library =>
        {
            RefreshSidebar();
            GoBack();
            if (PageHost.Content is Pages.LibrariesPage libraries)
            {
                libraries.ShowMessage(library is null ? "Die Bibliothek ist entfernt – die Dokumente sind unberührt." : $"„{library.Name}“ ist gespeichert.", InfoSeverity.Success);
            }
        };
        _taskForm.Value.Closed = task =>
        {
            GoBack();
            if (PageHost.Content is Pages.TasksPage tasks)
            {
                tasks.ShowMessage(task is null ? "Die Aufgabe ist gelöscht." : $"„{task.Name}“ ist gespeichert.", InfoSeverity.Success);
            }
        };
        foreach (var form in new MatPaperForm[] { _matPaperRuleForm.Value, _matPaperGroupForm.Value, _matPaperExportForm.Value, _matPaperConnectionForm.Value })
        {
            form.Done = message =>
            {
                GoBack();
                if (PageHost.Content is Pages.TasksPage tasks)
                {
                    tasks.ShowMatPaper();
                    tasks.ShowMessage(message, InfoSeverity.Success);
                }
                else if (PageHost.Content is MatPaperGroupForm group)
                {
                    group.Start(group.GroupId);
                }
            };
        }

        _document.Value.Trashed = () =>
        {
            GoBack();
            ShowInfo("Das Dokument liegt im Papierkorb.", InfoSeverity.Success);
        };
    }

    /// <summary>A short message about what the person just did on the page shown (never a notification of the desktop: TRAY-04).</summary>
    internal void ShowInfo(string message, InfoSeverity severity)
    {
        switch (PageHost.Content)
        {
            case Pages.DocumentsPage documents:
                documents.ShowMessage(message, severity);
                break;
            case Pages.DocumentPage document:
                document.ShowMessage(message, severity);
                break;
            case Pages.SettingsPage settings:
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
        // The X (and Alt+F4) only hides: ThixPaper keeps running in the tray / menu bar – unless "Anwendung ins Tray minimieren" is off: then
        // it ends.
        if (!IsExiting)
        {
            e.Cancel = true;
            CloseToTrayOrExit();
        }

        base.OnClosing(e);
    }

    /// <summary>
    /// Raised when closing the window should end ThixPaper ("Anwendung ins Tray minimieren" is off); App ends it. Tests listen here instead of
    /// ending the test host.
    /// </summary>
    public event EventHandler? ExitRequested;

    /// <summary>The X, Alt+F4 and Cmd+W: into the tray when "Anwendung ins Tray minimieren" is on (macOS: out of the Dock as well), else ThixPaper ends.</summary>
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
                ShowDocuments(DocumentScope.All);
                break;
            case Key.D2 when withCommand:
                e.Handled = true;
                ShowDocuments(DocumentScope.Inbox);
                break;
            case Key.I when withCommand:
                e.Handled = true;
                ShowImport();
                break;
            case Key.F when withCommand:
                e.Handled = true;
                if (PageHost.Content is not Pages.DocumentsPage)
                {
                    ShowDocuments(DocumentScope.All);
                }

                _documents.Toolbar.SearchBox.Focus();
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
            case Key.Escape when OwnedWindows.Count == 0 && (_history.Count > 0 || PageHost.Content is not Pages.DocumentsPage):
                e.Handled = true;
                GoBack();
                break;
        }
    }

    private static async Task RescanAsync()
    {
        try
        {
            await LibraryService.ScanAsync();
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

    private void RefreshSidebar()
    {
        Sidebar.ShowCatalog(Enum.GetValues<CatalogKind>().ToDictionary(kind => kind, CatalogService.List));
        Sidebar.ShowSearches(SearchService.List());
        Sidebar.ShowInboxCount(DocumentService.Count(DocumentScope.Inbox));
    }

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
        ScanText.Text = status.Message;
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
                    ShowDocuments(DocumentScope.All);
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

        var tip = status.LastSync is { } last ? $"{status.Message} (zuletzt {last.ToLocalTime():HH:mm:ss})" : status.Message;
        ToolTip.SetTip(CloudStatus, IsSidebarCollapsed ? $"{CloudText.Text}\n{tip}" : tip);
        AutomationProperties.SetName(CloudStatus, CloudText.Text);
    }
}
