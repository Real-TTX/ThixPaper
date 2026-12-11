using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using MatDesktop;
using ThixPaper.Controls;
using ThixPaper.Core.Business;
using ThixPaper.Core.Models;
using ThixPaper.Dialogs;

namespace ThixPaper.Pages;

/// <summary>
/// The documents of the open library: all, the inbox, the newest, those with an amount, the documents of a correspondent, type, tag or project, or a saved search.
/// The toolbar above filters (search in the text, correspondent, type, tag, time) and sorts and switches between tiles and a list; below the list the actions on
/// the chosen documents (Öffnen, Übernehmen, Tag …, Im Ordner zeigen, gap, Papierkorb) and the pages. Files dropped on the page are added to the inbox; documents
/// dragged onto a tag in the menu get that tag.
/// </summary>
public sealed class DocumentsPage : UserControl
{
    private const string AllCorrespondents = "Alle Korrespondenten";
    private const string AllTypes = "Alle Typen";
    private const string AllTags = "Alle Tags";
    private static readonly string[] Periods = ["Jeder Zeitraum", "Dieses Jahr", "Letztes Jahr", "Letzte 30 Tage", "Letzte 12 Monate"];
    private static readonly string[] Sorts = ["Neu hinzugefügt", "Datum: neueste zuerst", "Datum: älteste zuerst", "Titel", "Korrespondent", "Betrag"];

    private readonly PageFrame _frame = new("Alle Dokumente");
    private readonly ListToolbar _toolbar = new("In Dokumenten suchen (Titel, Text, Namen)");
    private readonly ComboBox _correspondent;
    private readonly ComboBox _type;
    private readonly ComboBox _tag;
    private readonly ComboBox _period;
    private readonly ComboBox _sort;
    private readonly ComboBox _inboxView;
    private readonly ToggleButton _listToggle = new() { Content = new MatIcon { Icon = "list", Size = 16 } };
    private readonly Button _saveSearch = Ui.Button("filter", "Als Suche speichern");
    private readonly ListBox _documents = new() { SelectionMode = SelectionMode.Multiple };
    private readonly Border _listHeader = new();
    private readonly TextBlock _empty = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 460 };
    private readonly Pager _pager = new(hideWhenSingle: true);
    private readonly Button _open = Ui.Button("eye", "Öffnen", "MatButton.Primary");
    private readonly Button _review = Ui.Button("check", "Übernehmen");
    private readonly Button _addTag = Ui.Button("tag", "Tag …");
    private readonly Button _openFile = Ui.Button("external", "Mit Programm öffnen");
    private readonly Button _reveal = Ui.Button("folder-open", "Im Ordner zeigen");
    private readonly Button _export = Ui.Button("export", "Exportieren …");
    private readonly Button _trash = Ui.Button("trash", "Papierkorb", "MatButton.Danger");
    private readonly Button _block = Ui.Button("x-circle", "Löschen und sperren", "MatButton.Danger");
    private readonly Button _add = Ui.Button("upload", "Hinzufügen", "MatButton.Primary");
    private readonly Controls.Spinner _working = new() { Width = 16, Height = 16, IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
    private DocumentQuery _query = new();
    private string _title = "Alle Dokumente";
    private Guid? _searchId;
    private bool _refreshPosted;
    private bool _filling;

    public DocumentsPage()
    {
        _correspondent = _toolbar.AddChoice("Korrespondent", [AllCorrespondents], 190);
        _type = _toolbar.AddChoice("Dokumenttyp", [AllTypes], 150);
        _tag = _toolbar.AddChoice("Tag", [AllTags], 140);
        _period = _toolbar.AddChoice("Zeitraum", Periods, 150);
        _sort = _toolbar.AddChoice("Sortierung", Sorts, 190);
        _inboxView = _toolbar.AddChoice("Eingang", ["Wartend", "Ignoriert"], 130);
        _inboxView.IsVisible = false;
        _listToggle.Themed("MatButton.Icon");
        AutomationProperties.SetName(_listToggle, "Als Liste zeigen");
        ToolTip.SetTip(_listToggle, "Liste oder Kacheln");
        _listToggle.IsChecked = SettingsService.Get().ListView;
        _listToggle.IsCheckedChanged += (_, _) =>
        {
            SettingsService.Remember(settings => settings with { ListView = _listToggle.IsChecked == true });
            ApplyView();
            Load();
        };
        _toolbar.AddItem(_listToggle);
        _toolbar.AddItem(_saveSearch);
        _toolbar.Changed += (_, _) =>
        {
            if (!_filling)
            {
                _query = _query with { Page = 1 };
                Load();
            }
        };
        _pager.PageChanged += (_, index) =>
        {
            _query = _query with { Page = index + 1 };
            Load();
        };

        _documents.Themed("MatList");
        _documents.Background = Brushes.Transparent;
        _documents.ItemTemplate = new FuncDataTemplate<DocumentRecord>((document, _) => document is null ? new Panel() : IsList ? Row(document) : Tile(document), supportsRecycling: false);
        _documents.SelectionChanged += (_, _) => UpdateActions();
        _documents.DoubleTapped += (_, e) =>
        {
            if (e.Source is Visual visual && visual.FindAncestorOfType<ListBoxItem>() is { DataContext: DocumentRecord document })
            {
                OpenDocument(document);
            }
        };
        _documents.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _documents.SelectedItem is DocumentRecord document)
            {
                e.Handled = true;
                OpenDocument(document);
            }
            else if (e.Key == Key.Delete && _trash.IsEnabled)
            {
                e.Handled = true;
                _ = TrashAsync();
            }
        };
        AutomationProperties.SetName(_documents, "Dokumente");
        AllowDrag();

        _empty.Themed("MatText.Muted");
        _listHeader.Child = ListHeader();
        _listHeader.Use(Border.BackgroundProperty, "Mat.Surface2");
        _listHeader.Use(Border.BorderBrushProperty, "Mat.Border");
        _listHeader.BorderThickness = new Thickness(0, 0, 0, 1);
        var body = new DockPanel { Children = { Ui.Docked(_listHeader, Dock.Top), new Panel { Children = { _documents, _empty } } } };
        var card = new Border { Child = body, ClipToBounds = true, Padding = new Thickness(0) }.Themed("MatCard");

        _open.Click += (_, _) =>
        {
            if (Chosen.FirstOrDefault() is { } document)
            {
                OpenDocument(document);
            }
        };
        _review.Click += async (_, _) => await RunAsync(async () =>
        {
            var count = await DocumentService.ReviewAsync([.. Chosen.Select(document => document.Id)]);
            return count == 1 ? "1 Dokument übernommen und abgelegt." : $"{count} Dokumente übernommen und abgelegt.";
        });
        _addTag.Click += async (_, _) => await AddTagAsync();
        _openFile.Click += async (_, _) => await OpenFileAsync(reveal: false);
        _reveal.Click += async (_, _) => await OpenFileAsync(reveal: true);
        _export.Click += async (_, _) => await ExportAsync();
        _trash.Click += async (_, _) => await TrashAsync();
        _block.Click += async (_, _) => await BlockAsync();
        _add.Click += async (_, _) => await AddFilesAsync(await FilePicker.PickDocumentsAsync(this, "Dokumente hinzufügen"));
        _saveSearch.Click += (_, _) => Ui.MainOf(this)?.ShowSearchForm(_searchId, _searchId is null ? new SavedSearch { Scope = _query.Scope, Filter = CurrentFilter() } : null);
        ActionBar.SetSeparated(_trash, true);
        _frame.AddHeaderButton(_working);
        _frame.AddHeaderButton(_export);
        _frame.AddHeaderButton(_add);
        _frame.SetToolbar(_toolbar);
        _frame.Body = card;
        _frame.SetFooter(new ActionBar { Children = { _open, _review, _addTag, _openFile, _reveal, _trash, _block } }, _pager);
        Content = _frame;

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = e.DataTransfer.Contains(DataFormat.File) && LibraryService.CanWrite ? DragDropEffects.Copy : DragDropEffects.None);
        AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            if (e.DataTransfer.TryGetFiles() is { } items)
            {
                e.Handled = true;
                await AddFilesAsync([.. items.Select(item => item.TryGetLocalPath()).OfType<string>()]);
            }
        });

        ApplyView();
        Ui.WhileShown(this, Subscribe, Unsubscribe, Reload);
    }

    public DocumentQuery Query => _query;

    internal ListBox List => _documents;

    internal ListToolbar Toolbar => _toolbar;

    internal ComboBox InboxView => _inboxView;

    internal Button ReviewButton => _review;

    internal Button TrashButton => _trash;

    internal Button BlockButton => _block;

    internal Button ExportButton => _export;

    internal Pager Pager => _pager;

    internal IReadOnlyList<DocumentRecord> Chosen => [.. _documents.SelectedItems?.OfType<DocumentRecord>() ?? []];

    private bool IsList => _listToggle.IsChecked == true;

    public void ShowMessage(string message, InfoSeverity severity) => _frame.Message.Show(message, severity);

    /// <summary>Takes tiles or list from the settings (the snapshot switches them).</summary>
    public void ApplyListSetting() => _listToggle.IsChecked = SettingsService.Get().ListView;

    /// <summary>Shows a view of the library: a scope, a name of the catalog, or a saved search.</summary>
    public void Show(DocumentScope scope, (CatalogKind Kind, string Name)? name = null, SavedSearch? search = null)
    {
        _frame.Message.Hide();
        _searchId = search?.Id;
        var filter = search?.Filter ?? new DocumentFilter();
        if (name is { } chosen)
        {
            filter = chosen.Kind switch
            {
                CatalogKind.Correspondent => filter with { Correspondent = chosen.Name },
                CatalogKind.DocumentType => filter with { DocumentType = chosen.Name },
                CatalogKind.Tag => filter with { Tags = [chosen.Name] },
                _ => filter with { Project = chosen.Name },
            };
        }

        _title = search?.Name ?? name?.Name ?? scope switch
        {
            DocumentScope.Inbox or DocumentScope.Ignored => "Eingang",
            DocumentScope.Recent => "Zuletzt hinzugefügt",
            DocumentScope.WithAmount => "Mit Betrag",
            _ => "Alle Dokumente",
        };
        _query = new DocumentQuery { Scope = search?.Scope ?? scope, Filter = filter, Sort = scope == DocumentScope.Inbox ? DocumentSort.Added : _query.Sort };

        // MatPaper's inbox has its ignored documents beside the waiting ones
        _filling = true;
        _inboxView.IsVisible = search is null && name is null && scope is DocumentScope.Inbox or DocumentScope.Ignored && DocumentService.HasLibraryInbox;
        _inboxView.SelectedIndex = scope == DocumentScope.Ignored ? 1 : 0;
        _filling = false;
        _saveSearch.Content = new IconLabel { Icon = "filter", Text = search is null ? "Als Suche speichern" : "Suche bearbeiten" };
        FillChoices(filter);
        _documents.SelectedItems?.Clear();
        Load();
    }

    /// <summary>Loads the page again (after a change).</summary>
    public void Reload()
    {
        FillChoices(CurrentFilter());
        Load();
    }

    /// <summary>Runs a change and shows what it did (or why it could not).</summary>
    public async Task RunAsync(Func<Task<string>> change)
    {
        _working.IsVisible = true;
        try
        {
            ShowMessage(await change(), InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            ShowMessage(exception.Message, InfoSeverity.Error);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Core.Platform.StorageException)
        {
            ShowMessage($"Das ging nicht: {exception.Message}", InfoSeverity.Error);
        }
        finally
        {
            _working.IsVisible = false;
            Load();
        }
    }

    /// <summary>Adds files (and folders) to the inbox.</summary>
    public async Task AddFilesAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
        {
            return;
        }

        await RunAsync(async () =>
        {
            var result = await ImportService.AddAsync(paths);
            return ImportPage.Describe(result);
        });
    }

    private DocumentFilter CurrentFilter()
    {
        var filter = _query.Filter with
        {
            Text = _toolbar.SearchText,
            Correspondent = Picked(_correspondent) ?? (_correspondent.IsEnabled ? null : _query.Filter.Correspondent),
            DocumentType = Picked(_type) ?? (_type.IsEnabled ? null : _query.Filter.DocumentType),
            Tags = Picked(_tag) is { } tag ? [tag] : _tag.IsEnabled ? [] : _query.Filter.Tags,
        };
        var today = DateOnly.FromDateTime(Core.Infrastructure.AppClock.Now.LocalDateTime);
        return _period.SelectedIndex switch
        {
            1 => filter with { From = new DateOnly(today.Year, 1, 1), To = new DateOnly(today.Year, 12, 31) },
            2 => filter with { From = new DateOnly(today.Year - 1, 1, 1), To = new DateOnly(today.Year - 1, 12, 31) },
            3 => filter with { From = today.AddDays(-30), To = today },
            4 => filter with { From = today.AddMonths(-12), To = today },
            _ => _searchId is not null ? filter : filter with { From = null, To = null },
        };
    }

    private static string? Picked(ComboBox box) => box.SelectedIndex > 0 && box.SelectedItem is string name ? name : null;

    /// <summary>The choices of the toolbar: the names of the library; a name the view is about is fixed (the page of a correspondent filters by it).</summary>
    private void FillChoices(DocumentFilter filter)
    {
        _filling = true;
        try
        {
            Fill(_correspondent, CatalogKind.Correspondent, filter.Correspondent, AllCorrespondents);
            Fill(_type, CatalogKind.DocumentType, filter.DocumentType, AllTypes);
            Fill(_tag, CatalogKind.Tag, filter.Tags.FirstOrDefault(), AllTags);
            _sort.SelectedIndex = (int)_query.Sort;
            _period.SelectedIndex = 0;
        }
        finally
        {
            _filling = false;
        }

        void Fill(ComboBox box, CatalogKind kind, string? chosen, string all)
        {
            var names = new List<string> { all };
            names.AddRange(CatalogService.List(kind).Select(entry => entry.Name));
            if (chosen is not null && !names.Contains(chosen))
            {
                names.Add(chosen);
            }

            box.ItemsSource = names;
            box.SelectedIndex = chosen is null ? 0 : names.IndexOf(chosen);
        }
    }

    private void Load()
    {
        if (_filling)
        {
            return;
        }

        if (_inboxView.IsVisible)
        {
            _query = _query with { Scope = _inboxView.SelectedIndex == 1 ? DocumentScope.Ignored : DocumentScope.Inbox };
        }

        var query = _query with { Filter = CurrentFilter(), Sort = (DocumentSort)Math.Max(0, _sort.SelectedIndex), PageSize = IsList ? 100 : 60 };
        var page = DocumentService.Query(query);
        var chosenIds = Chosen.Select(document => document.Id).ToHashSet();
        _documents.ItemsSource = page.Items;
        foreach (var document in page.Items.Where(document => chosenIds.Contains(document.Id)))
        {
            _documents.SelectedItems?.Add(document);
        }

        _pager.Show(page.Page - 1, page.PageCount, page.Total, page.PageSize);
        var hasLibrary = LibraryService.Current is not null;
        _empty.IsVisible = page.Total == 0;
        _empty.Text = !hasLibrary
            ? "Noch keine Bibliothek. Lege unter Bibliotheken eine an – einen Ordner, eine Freigabe der NAS oder einen MatPaper-Server."
            : query.Scope == DocumentScope.Ignored && query.Filter.IsEmpty
                ? "Kein ignoriertes Dokument. Was du im Eingang ignorierst, bietet der MatPaper-Server nicht wieder an – hier holst du es zurück."
            : query.Scope == DocumentScope.Inbox && query.Filter.IsEmpty
                ? "Der Eingang ist leer. Ziehe Dokumente hierher oder füge sie mit „Hinzufügen“ hinzu."
                : query.Filter.IsEmpty ? "Noch keine Dokumente. Ziehe Dateien hierher oder füge sie mit „Hinzufügen“ hinzu." : "Keine Dokumente passen dazu.";
        _frame.TitleText.Text = _title;
        _frame.Subtitle = Summary(query, page.Total);
        _frame.ShowTools(hasLibrary);
        UpdateActions();
    }

    /// <summary>"12 Dokumente · 1.424,50 EUR" – the sum of the amounts of the whole list, never only of a page.</summary>
    private static string Summary(DocumentQuery query, int total)
    {
        var text = total == 1 ? "1 Dokument" : $"{Formats.Count(total)} Dokumente";
        var totals = DocumentService.Totals(query);
        if (totals.Count > 0)
        {
            text += " · " + string.Join(" · ", totals.Select(sum => $"{sum.Gross.ToString("N2", Formats.German)} {sum.Currency} ({Formats.Count(sum.Count)} mit Betrag)"));
        }

        return text;
    }

    private void ApplyView()
    {
        _listHeader.IsVisible = IsList;
        _documents.ItemsPanel = IsList
            ? new FuncTemplate<Panel?>(() => new VirtualizingStackPanel())
            : new FuncTemplate<Panel?>(() => new WrapPanel { Margin = new Thickness(8) });
        _documents.ItemContainerTheme = new ControlTheme(typeof(ListBoxItem))
        {
            BasedOn = Ui.Theme(IsList ? "MatChoiceRow" : "MatCardRow"),
            Setters =
            {
                new Setter(MarginProperty, IsList ? new Thickness(6, 0, 6, 1) : new Thickness(6)),
                new Setter(PaddingProperty, IsList ? new Thickness(10, 0) : new Thickness(10)),
            },
        };
        _documents.Padding = IsList ? new Thickness(0, 4) : new Thickness(0);
        AutomationProperties.SetName(_listToggle, IsList ? "Als Kacheln zeigen" : "Als Liste zeigen");
    }

    private void UpdateActions()
    {
        var chosen = Chosen;
        var canWrite = LibraryService.CanWrite;
        _open.IsEnabled = chosen.Count == 1;
        _review.IsVisible = DocumentService.CanChangeFiling;
        _review.IsEnabled = canWrite && chosen.Any(document => !document.Meta.Reviewed && !document.IsIgnored && document.CanEdit && document.Remote?.IsBeingRead != true);
        _addTag.IsEnabled = canWrite && chosen.Count > 0;
        _openFile.IsEnabled = chosen.Count == 1;
        _reveal.IsVisible = LibraryService.CurrentRoot is not null;
        _reveal.IsEnabled = chosen.Count == 1;
        _export.IsEnabled = LibraryService.Current is not null && (chosen.Count > 0 || _documents.ItemCount > 0);
        ToolTip.SetTip(_export, chosen.Count > 0 ? "Die gewählten Dokumente in einen Ordner kopieren" : "Alle Dokumente dieser Liste in einen Ordner kopieren");
        _trash.IsVisible = DocumentService.CanDelete;
        _trash.IsEnabled = canWrite && chosen.Count > 0 && chosen.All(document => document.IsOwner) && !AccessPolicy.IsDeleteDisabled;
        _trash.Content = new IconLabel { Icon = "trash", Text = DocumentService.HasTrash ? "Papierkorb" : "Löschen" };
        _block.IsVisible = DocumentService.CanBlock;
        _block.IsEnabled = _trash.IsEnabled;
        _add.IsEnabled = canWrite;
    }

    /// <summary>"Exportieren …": the chosen documents (none chosen: the whole list, every page) into a folder, by the library's template, with metadata files and a CSV list.</summary>
    private async Task ExportAsync()
    {
        var chosen = Chosen;
        var ids = chosen.Count > 0
            ? chosen.Select(document => document.Id).ToList()
            : DocumentService.QueryIds(_query with { Filter = CurrentFilter(), Sort = (DocumentSort)Math.Max(0, _sort.SelectedIndex) });
        if (await FolderPicker.PickAsync(this, ids.Count == 1 ? "Ordner für das Dokument wählen" : $"Ordner für {ids.Count} Dokumente wählen") is not { } folder)
        {
            return;
        }

        await RunAsync(async () => TaskTexts.Describe(await ExportService.ExportAsync(ids, folder), folder));
    }

    private void OpenDocument(DocumentRecord document)
    {
        var all = _documents.ItemsSource as IReadOnlyList<DocumentRecord> ?? [document];
        Ui.MainOf(this)?.ShowDocument(document.Id, all.Select(each => each.Id).ToList());
    }

    private async Task AddTagAsync()
    {
        var tags = CatalogService.List(CatalogKind.Tag);
        var entries = tags.Select(tag => new ChoiceEntry(tag.Name, "tag", tag.Name, tag.DocumentCount == 1 ? "1 Dokument" : $"{Formats.Count(tag.DocumentCount)} Dokumente")).ToList();
        if (entries.Count == 0)
        {
            ShowMessage("Die Bibliothek hat noch keine Tags. Lege unter Tags einen an.", InfoSeverity.Info);
            return;
        }

        if (await ChooseDialog.ShowAsync(Ui.WindowOf(this), "Tag hinzufügen", "Hinzufügen", entries) is { } tag)
        {
            var ids = Chosen.Select(document => document.Id).ToList();
            await RunAsync(async () =>
            {
                await DocumentService.ChangeTagAsync(ids, tag, add: true);
                return $"„{tag}“ an {(ids.Count == 1 ? "1 Dokument" : $"{ids.Count} Dokumente")}.";
            });
        }
    }

    private async Task OpenFileAsync(bool reveal)
    {
        if (Chosen.FirstOrDefault() is not { } document)
        {
            return;
        }

        try
        {
            var local = await DocumentService.GetLocalFileAsync(document.Id);
            if (reveal)
            {
                Core.Platform.FileSystemActions.Reveal(local);
            }
            else
            {
                Core.Platform.FileSystemActions.Open(local);
            }
        }
        catch (BusinessException exception)
        {
            ShowMessage(exception.Message, InfoSeverity.Error);
        }
    }

    private async Task TrashAsync()
    {
        var chosen = Chosen;
        if (chosen.Count == 0)
        {
            return;
        }

        var what = chosen.Count == 1 ? $"„{chosen[0].DisplayTitle}“" : $"{chosen.Count} Dokumente";
        if (!await DeleteQuestions.AskTrashAsync(this, what, chosen.Count > 1))
        {
            return;
        }

        await RunAsync(async () =>
        {
            await DocumentService.TrashAsync([.. chosen.Select(document => document.Id)]);
            return DocumentService.HasTrash ? $"{what} im Papierkorb." : $"{what} gelöscht.";
        });
    }

    private async Task BlockAsync()
    {
        var chosen = Chosen;
        if (chosen.Count == 0)
        {
            return;
        }

        var what = chosen.Count == 1 ? $"„{chosen[0].DisplayTitle}“" : $"{chosen.Count} Dokumente";
        if (!await DeleteQuestions.AskBlockAsync(this, what))
        {
            return;
        }

        await RunAsync(async () =>
        {
            await DocumentService.BlockAsync([.. chosen.Select(document => document.Id)]);
            return $"{what} gelöscht und gesperrt.";
        });
    }

    private void AllowDrag()
    {
        Point? start = null;
        _documents.AddHandler(PointerPressedEvent, (_, e) => start = e.GetCurrentPoint(_documents).Properties.IsLeftButtonPressed ? e.GetPosition(_documents) : null, RoutingStrategies.Tunnel);
        _documents.AddHandler(PointerReleasedEvent, (_, _) => start = null, RoutingStrategies.Tunnel);
        _documents.AddHandler(PointerMovedEvent, async (_, e) =>
        {
            if (start is not { } from || Chosen.Count == 0)
            {
                return;
            }

            var position = e.GetPosition(_documents);
            if (Math.Abs(position.X - from.X) < 10 && Math.Abs(position.Y - from.Y) < 10)
            {
                return;
            }

            start = null;
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(DocumentSidebar.DocumentIdsFormat, string.Join(",", Chosen.Select(document => document.Id))));
            await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Copy);
        }, RoutingStrategies.Tunnel);
    }

    private void Subscribe()
    {
        LibraryService.Changed += OnChanged;
        LibraryService.CurrentChanged += OnChanged;
        TextService.TextRead += OnTextRead;
    }

    private void Unsubscribe()
    {
        LibraryService.Changed -= OnChanged;
        LibraryService.CurrentChanged -= OnChanged;
        TextService.TextRead -= OnTextRead;
    }

    private void OnTextRead(object? sender, long id) => OnChanged(sender, EventArgs.Empty);

    private void OnChanged(object? sender, EventArgs e)
    {
        if (_refreshPosted)
        {
            return;
        }

        _refreshPosted = true;
        Ui.Post(() =>
        {
            _refreshPosted = false;
            Reload();
        });
    }

    // ---------------------------------------------------------------------------------------------------------------- tiles and rows

    private static Control Tile(DocumentRecord document)
    {
        var width = SettingsService.Get().ThumbnailSize;
        var picture = new Border { Width = width, Height = width * 1.33, CornerRadius = new CornerRadius(6), ClipToBounds = true, BorderThickness = new Thickness(1) };
        picture.Use(Border.BackgroundProperty, "Mat.Surface2");
        picture.Use(Border.BorderBrushProperty, "Mat.Border");
        var kind = Ui.Text(DocumentImages.KindLabel(document), "MatText.Muted", MatTokens.Type.FsLg, FontWeight.SemiBold);
        kind.HorizontalAlignment = HorizontalAlignment.Center;
        kind.VerticalAlignment = VerticalAlignment.Center;
        picture.Child = kind;
        _ = LoadThumbnailAsync(picture, document);

        var title = new TextBlock { Text = document.DisplayTitle, FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = width, Margin = new Thickness(0, 8, 0, 0) };
        ToolTip.SetTip(title, document.DisplayTitle);
        var line = new TextBlock
        {
            Text = string.Join(" · ", new[] { document.Meta.Correspondent, document.EffectiveDate.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) }.Where(part => !string.IsNullOrEmpty(part))),
            FontSize = MatTokens.Type.FsXs,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = width,
        }.Themed("MatText.Muted");
        var panel = new StackPanel { Width = width, Children = { new Panel { Children = { picture, Badges(document) } }, title, line } };
        AutomationProperties.SetName(panel, document.DisplayTitle);
        return panel;
    }

    /// <summary>On a tile: "Eingang" while it waits, the amount, the first tags.</summary>
    private static Control Badges(DocumentRecord document)
    {
        var badges = new StackPanel { Orientation = Orientation.Vertical, Spacing = 4, Margin = new Thickness(6), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom };
        if (!document.Meta.Reviewed)
        {
            badges.Children.Add(new StatePill("Eingang", "mail", Tone.Accent));
        }

        if (document.Meta.GrossAmount is { } gross)
        {
            badges.Children.Add(new StatePill($"{gross.ToString("N2", Formats.German)} {document.Meta.Currency ?? "EUR"}", "currency", Tone.Muted));
        }

        return badges;
    }

    private static async Task LoadThumbnailAsync(Border picture, DocumentRecord document)
    {
        if (await DocumentImages.ThumbnailAsync(document) is { } bitmap)
        {
            picture.Child = new Image { Source = bitmap, Stretch = Stretch.UniformToFill, VerticalAlignment = VerticalAlignment.Top };
        }
    }

    private const string RowColumns = "36,3*,2*,*,90,2*,110";

    private static Control ListHeader()
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(RowColumns), Margin = new Thickness(16, 9, 16, 9) };
        var titles = new[] { "", "Titel", "Korrespondent", "Typ", "Datum", "Tags", "Betrag" };
        for (var index = 0; index < titles.Length; index++)
        {
            var text = new TextBlock { Text = titles[index], FontSize = MatTokens.Type.FsSm, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 12, 0) };
            text.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
            if (index == titles.Length - 1)
            {
                text.HorizontalAlignment = HorizontalAlignment.Right;
            }

            grid.Children.Add(Ui.Cell(text, 0, index));
        }

        return grid;
    }

    private static Control Row(DocumentRecord document)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(RowColumns), MinHeight = 44 };
        var picture = new Border { Width = 26, Height = 34, CornerRadius = new CornerRadius(3), ClipToBounds = true, BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center };
        picture.Use(Border.BackgroundProperty, "Mat.Surface2");
        picture.Use(Border.BorderBrushProperty, "Mat.Border");
        _ = LoadThumbnailAsync(picture, document);
        grid.Children.Add(Ui.Cell(picture, 0, 0));

        var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        title.Children.Add(new TextBlock { Text = document.DisplayTitle, FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis });
        if (!document.Meta.Reviewed)
        {
            title.Children.Add(new TextBlock { Text = "Im Eingang", FontSize = MatTokens.Type.FsXs }.Use(TextBlock.ForegroundProperty, "Mat.AccentText"));
        }

        grid.Children.Add(Ui.Cell(title, 0, 1));
        grid.Children.Add(Ui.Cell(Cell(document.Meta.Correspondent ?? "–"), 0, 2));
        grid.Children.Add(Ui.Cell(Cell(document.Meta.DocumentType ?? "–"), 0, 3));
        grid.Children.Add(Ui.Cell(Cell(document.EffectiveDate.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)), 0, 4));
        var tags = new WrapPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 12, 4) };
        var colours = CatalogService.List(CatalogKind.Tag).ToDictionary(entry => entry.Name, entry => entry.Color, StringComparer.CurrentCultureIgnoreCase);
        foreach (var tag in document.Meta.Tags.Take(3))
        {
            var chip = TagEditor.Chip(tag, colours.GetValueOrDefault(tag, ""));
            chip.Margin = new Thickness(0, 1, 4, 1);
            tags.Children.Add(chip);
        }

        grid.Children.Add(Ui.Cell(tags, 0, 5));
        var amount = Cell(document.Meta.GrossAmount is { } gross ? $"{gross.ToString("N2", Formats.German)} {document.Meta.Currency ?? "EUR"}" : "");
        amount.HorizontalAlignment = HorizontalAlignment.Right;
        grid.Children.Add(Ui.Cell(amount, 0, 6));
        AutomationProperties.SetName(grid, document.DisplayTitle);
        return grid;
    }

    private static TextBlock Cell(string text) => new() { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
}
