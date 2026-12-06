using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixPaper.Core.Business;
using ThixPaper.Core.Models;

namespace ThixPaper.Controls;

/// <summary>
/// The menu of ThixPaper in MatDesktop's look (the items are MatNavItems), like the sidebar of ThixPhoto and MatPaper: the views of the library (Alle Dokumente,
/// Eingang with the number waiting, Zuletzt hinzugefügt, Mit Betrag), then the names documents are sorted by – Korrespondenten, Dokumenttypen, Tags, Projekte, each
/// a heading that opens its list page and folds out its names (a name shows its documents) – and the saved searches; below the line Hinzufügen, Aufgaben, Bibliotheken,
/// Papierkorb and Einstellungen; at the foot the state, the version (About) and the fold to a rail. Documents dragged from the list onto a tag get that tag.
/// </summary>
public sealed class DocumentSidebar : Border
{
    public const string AllKey = "all";
    public const string InboxKey = "inbox";
    public const string RecentKey = "recent";
    public const string AmountKey = "amount";
    public const string TrashKey = "trash";
    public const string SearchesKey = "searches";
    public const string ImportKey = "import";
    public const string TasksKey = "tasks";
    public const string LibrariesKey = "libraries";
    public const string SettingsKey = "settings";

    /// <summary>The list page of a kind: <c>catalog:Tag</c>.</summary>
    public const string CatalogPrefix = "catalog:";

    /// <summary>The documents of a name: <c>name:Tag:Steuer</c>.</summary>
    public const string NamePrefix = "name:";

    public const string SearchPrefix = "search:";

    /// <summary>The format of dragged documents (their ids, comma separated).</summary>
    public static readonly DataFormat<string> DocumentIdsFormat = DataFormat.CreateStringApplicationFormat("ThixPaperDocumentIds");

    private static readonly CatalogKind[] Kinds = [CatalogKind.Correspondent, CatalogKind.DocumentType, CatalogKind.Tag, CatalogKind.Project];

    private readonly Dictionary<string, MatNavItem> _items = [];
    private readonly StackPanel _main = new() { Spacing = 2 };
    private readonly Dictionary<CatalogKind, StackPanel> _names = [];
    private readonly StackPanel _searches = new() { Spacing = 1 };
    private readonly StackPanel _bottom = new() { Spacing = 2 };
    private readonly HashSet<CatalogKind> _expanded = [CatalogKind.Correspondent, CatalogKind.Tag];
    private readonly Dictionary<CatalogKind, Button> _expandButtons = [];
    private readonly Button _addSearch = SmallButton("plus", "Neue Suche");
    private readonly TextBlock _versionText = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _version = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _updateText = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _update = new() { HorizontalAlignment = HorizontalAlignment.Left, IsVisible = false, Margin = new Thickness(0, 0, 0, 6) };
    private readonly Button _fold = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly ContentControl _foot = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly List<Control> _openOnly = [];
    private readonly TextBlock _inboxBadge = Badge();
    private Dictionary<CatalogKind, IReadOnlyList<CatalogEntry>> _entries = [];
    private string? _current;
    private bool _isFolded;
    private double _windowWidth = 1280;
    private TopLevel? _topLevel;

    public DocumentSidebar()
    {
        BorderThickness = new Thickness(0, 0, 1, 0);
        this.Use(BackgroundProperty, "Mat.NavBg");
        this.Use(BorderBrushProperty, "Mat.Border");
        var command = Ui.CommandKey.Name;
        _main.Children.Add(Item(AllKey, "file-text", "Alle Dokumente", $"{command}+1"));
        _main.Children.Add(Decorated(Item(InboxKey, "mail", "Eingang", $"{command}+2"), _inboxBadge));
        _main.Children.Add(Item(RecentKey, "clock", "Zuletzt hinzugefügt"));
        _main.Children.Add(Item(AmountKey, "currency", "Mit Betrag"));

        var scrolled = new StackPanel { Children = { _main, Line() } };
        foreach (var kind in Kinds)
        {
            var list = new StackPanel { Spacing = 1 };
            _names[kind] = list;
            var expand = SmallButton("chevron-down", "Aufklappen");
            var captured = kind;
            expand.Click += (_, _) =>
            {
                if (!_expanded.Remove(captured))
                {
                    _expanded.Add(captured);
                }

                BuildNames();
            };
            _expandButtons[kind] = expand;
            var header = Header(Item(CatalogPrefix + kind, IconOf(kind), CatalogService.KindPlural(kind)), expand);
            scrolled.Children.Add(header);
            scrolled.Children.Add(list);
            _openOnly.Add(expand);
            _openOnly.Add(list);
        }

        scrolled.Children.Add(new Border { Height = 8 });
        scrolled.Children.Add(Header(Item(SearchesKey, "search", "Gespeicherte Suchen"), _addSearch));
        scrolled.Children.Add(_searches);
        _openOnly.Add(_addSearch);
        _openOnly.Add(_searches);
        _addSearch.Click += (_, _) => AddSearchRequested?.Invoke(this, EventArgs.Empty);

        _bottom.Children.Add(Item(ImportKey, "upload", "Hinzufügen", $"{command}+I"));
        _bottom.Children.Add(Item(TasksKey, "list-checks", "Aufgaben"));
        _bottom.Children.Add(Item(LibrariesKey, "database", "Bibliotheken"));
        _bottom.Children.Add(Item(TrashKey, "trash", "Papierkorb"));
        _bottom.Children.Add(Line());
        _bottom.Children.Add(Item(SettingsKey, "settings", "Einstellungen", $"{command}+,"));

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

    /// <summary>An item was chosen: its key (<see cref="AllKey"/> …, <c>catalog:Tag</c>, <c>name:Tag:Steuer</c>, <c>search:&lt;id&gt;</c>).</summary>
    public event EventHandler<string>? Navigate;

    public event EventHandler? AboutRequested;

    public event EventHandler? UpdateRequested;

    public event EventHandler? AddSearchRequested;

    /// <summary>Documents were dropped on a tag (its name).</summary>
    public event EventHandler<(string Tag, IReadOnlyList<long> Ids)>? DocumentsDroppedOnTag;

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

    /// <summary>The item of a key (tests).</summary>
    public MatNavItem? ItemOf(string key) => _items.GetValueOrDefault(key);

    public static string NameKey(CatalogKind kind, string name) => $"{NamePrefix}{kind}:{name}";

    public static (CatalogKind Kind, string Name)? ParseNameKey(string key)
    {
        if (!key.StartsWith(NamePrefix, StringComparison.Ordinal))
        {
            return null;
        }

        var rest = key[NamePrefix.Length..];
        var colon = rest.IndexOf(':');
        return colon > 0 && Enum.TryParse<CatalogKind>(rest[..colon], out var kind) ? (kind, rest[(colon + 1)..]) : null;
    }

    public static string IconOf(CatalogKind kind) => kind switch
    {
        CatalogKind.Correspondent => "users",
        CatalogKind.DocumentType => "file",
        CatalogKind.Tag => "tag",
        _ => "briefcase",
    };

    /// <summary>Shows the number of documents waiting in the inbox beside "Eingang".</summary>
    public void ShowInboxCount(int count)
    {
        _inboxBadge.Text = count > 0 ? Formats.Count(count) : "";
        _inboxBadge.IsVisible = count > 0 && !_isFolded;
    }

    /// <summary>Shows the names of the open library.</summary>
    public void ShowCatalog(IReadOnlyDictionary<CatalogKind, IReadOnlyList<CatalogEntry>> entries)
    {
        _entries = new Dictionary<CatalogKind, IReadOnlyList<CatalogEntry>>(entries);
        BuildNames();
    }

    public void ShowSearches(IReadOnlyList<SavedSearch> searches)
    {
        foreach (var key in _items.Keys.Where(key => key.StartsWith(SearchPrefix, StringComparison.Ordinal)).ToList())
        {
            _items.Remove(key);
        }

        _searches.Children.Clear();
        foreach (var search in searches)
        {
            var item = Item(SearchPrefix + search.Id.ToString("D"), "filter", search.Name, isSmall: true);
            item.Margin = new Thickness(14, 0, 0, 0);
            _searches.Children.Add(item);
        }

        Refresh();
    }

    /// <summary>Opens the list of a kind (when one of its names is shown from somewhere else).</summary>
    public void Reveal(CatalogKind kind)
    {
        if (_expanded.Add(kind))
        {
            BuildNames();
        }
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

    private void BuildNames()
    {
        foreach (var key in _items.Keys.Where(key => key.StartsWith(NamePrefix, StringComparison.Ordinal)).ToList())
        {
            _items.Remove(key);
        }

        foreach (var kind in Kinds)
        {
            var list = _names[kind];
            list.Children.Clear();
            var entries = _entries.GetValueOrDefault(kind) ?? [];
            var isOpen = _expanded.Contains(kind);
            var expand = _expandButtons[kind];
            expand.Content = new MatIcon { Icon = isOpen ? "chevron-down" : "chevron-right", Size = 14 };
            expand.IsEnabled = entries.Count > 0;
            var name = isOpen ? "Zuklappen" : "Aufklappen";
            AutomationProperties.SetName(expand, $"{CatalogService.KindPlural(kind)} {name.ToLowerInvariant()}");
            ToolTip.SetTip(expand, name);
            if (!isOpen)
            {
                continue;
            }

            foreach (var entry in entries)
            {
                // a long name ends with … before the number (the whole name is the tool tip)
                var label = entry.Name.Length > 20 ? entry.Name[..19].TrimEnd() + "…" : entry.Name;
                var item = Item(NameKey(kind, entry.Name), kind == CatalogKind.Correspondent ? "user" : IconOf(kind), label, isSmall: true);
                ToolTip.SetTip(item, entry.DocumentCount == 1 ? $"{entry.Name} · 1 Dokument" : $"{entry.Name} · {Formats.Count(entry.DocumentCount)} Dokumente");
                var badge = Badge();
                badge.Text = entry.DocumentCount > 0 ? Formats.Count(entry.DocumentCount) : "";
                Ellipse? dot = null;
                if (entry.Color.Length > 0 && Color.TryParse(entry.Color, out var color))
                {
                    // the colour of a tag or project is its own: a dot before the number
                    dot = new Ellipse { Width = 8, Height = 8, Fill = new SolidColorBrush(color), VerticalAlignment = VerticalAlignment.Center };
                }

                var decorated = Decorated(item, badge, dot);
                decorated.Margin = new Thickness(14, 0, 0, 0);
                if (kind == CatalogKind.Tag)
                {
                    AcceptDocuments(decorated, entry.Name);
                }

                list.Children.Add(decorated);
            }
        }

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
            Current = key;
            Navigate?.Invoke(this, key);
        };
        _items[key] = item;
        return item;
    }

    private void AcceptDocuments(Control item, string tag)
    {
        DragDrop.SetAllowDrop(item, true);
        item.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            e.DragEffects = e.DataTransfer.Contains(DocumentIdsFormat) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        });
        item.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            e.Handled = true;
            if (e.DataTransfer.TryGetValue(DocumentIdsFormat) is { } text)
            {
                DocumentsDroppedOnTag?.Invoke(this, (tag, text.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(long.Parse).ToList()));
            }
        });
    }

    private void Refresh()
    {
        foreach (var item in _items.Values)
        {
            item.IsFolded = _isFolded;
        }

        // folded: the rail shows the views and the list pages; the names need the room of the open menu
        foreach (var control in _openOnly)
        {
            control.IsVisible = !_isFolded;
        }

        _inboxBadge.IsVisible = !_isFolded && _inboxBadge.Text is { Length: > 0 };

        _versionText.Text = _isFolded ? Version.Split('-')[0] : MatVersion.Format(Version, Channel);
        ToolTip.SetTip(_version, MatVersion.Format(Version, Channel));
        _update.IsVisible = _updateText.Text is { Length: > 0 };
        _fold.Content = new MatIcon { Icon = "sidebar", Size = 18 };
        ToolTip.SetTip(_fold, _isFolded ? $"Menü öffnen ({FoldShortcut})" : $"Menü einklappen ({FoldShortcut})");
        AutomationProperties.SetName(_fold, _isFolded ? "Menü öffnen" : "Menü einklappen");
        Grid.SetColumn(_fold, _isFolded ? 0 : 1);
        _version.IsVisible = !_isFolded;
    }

    /// <summary>A menu item with a number (and a colour dot) at its right, over the item, so a click still chooses it.</summary>
    private static Panel Decorated(MatNavItem item, TextBlock badge, Ellipse? dot = null)
    {
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0), IsHitTestVisible = false };
        if (dot is not null)
        {
            right.Children.Add(dot);
        }

        right.Children.Add(badge);
        return new Panel { Children = { item, right } };
    }

    private static TextBlock Badge()
    {
        var text = new TextBlock { FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center };
        text.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        return text;
    }

    private static Control Header(MatNavItem item, Button button) => new Grid
    {
        ColumnDefinitions = new ColumnDefinitions("*,Auto"),
        Children = { item, Ui.Cell(button, 0, 1) },
    };

    private static Button SmallButton(string icon, string name)
    {
        var button = new Button { Content = new MatIcon { Icon = icon, Size = 14 }, Padding = new Thickness(6), VerticalAlignment = VerticalAlignment.Center }.Themed("MatButton.Icon");
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
        return button;
    }

    private static Border Line() => new Border { Height = 1, Margin = new Thickness(12, 8, 12, 8) }.Use(Border.BackgroundProperty, "Mat.Border");
}
