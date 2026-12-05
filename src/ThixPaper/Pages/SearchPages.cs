using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using MatDesktop;
using ThixPaper.Controls;
using ThixPaper.Core.Business;
using ThixPaper.Core.Models;

namespace ThixPaper.Pages;

/// <summary>The saved searches of the library: the table with what each one filters, the actions below (Zeigen, Neu, Bearbeiten, gap, Löschen).</summary>
public sealed class SearchesPage : UserControl
{
    private readonly PageFrame _frame = new("Gespeicherte Suchen", "Eine Suche merkt sich Filter und Suchtext; sie steht im Menü und in der Bibliothek, also auf allen Computern.");
    private readonly EntryList<SavedSearch> _list;
    private readonly Button _show = Ui.Button("eye", "Zeigen", "MatButton.Primary");
    private readonly Button _add = Ui.Button("plus", "Neu");
    private readonly Button _edit = Ui.Button("edit", "Bearbeiten");
    private readonly Button _delete = Ui.Button("trash", "Löschen", "MatButton.Danger");

    public SearchesPage()
    {
        _list = new EntryList<SavedSearch>("Suchen", "Gespeicherte Suchen", SearchService.List, (search, text) => EntryList<SavedSearch>.Has(search.Name, text), search => search.Id);
        _list.Table
            .AddColumn("Name", "2*", search => DataTable<SavedSearch>.TextCell(search.Name, isStrong: true))
            .AddColumn("Filter", "4*", search => DataTable<SavedSearch>.TextCell(Describe(search), "Mat.TextMuted"))
            .AddColumn("Dokumente", "110", search => DataTable<SavedSearch>.TextCell(Formats.Count(DocumentService.Query(new DocumentQuery { Scope = search.Scope, Filter = search.Filter, PageSize = 1 }).Total)), alignRight: true);
        _list.Table.EmptyText = "Noch keine gespeicherte Suche. Filtere die Dokumente und wähle „Als Suche speichern“.";
        _list.Table.ItemActivated += (_, search) => Ui.MainOf(this)?.ShowSearch(search.Id);
        _list.Table.SelectionChanged += (_, _) => UpdateActions();
        _show.Click += (_, _) =>
        {
            if (_list.Table.SelectedItem is { } search)
            {
                Ui.MainOf(this)?.ShowSearch(search.Id);
            }
        };
        _add.Click += (_, _) => Ui.MainOf(this)?.ShowSearchForm(null, null);
        _edit.Click += (_, _) =>
        {
            if (_list.Table.SelectedItem is { } search)
            {
                Ui.MainOf(this)?.ShowSearchForm(search.Id, null);
            }
        };
        _delete.Click += async (_, _) =>
        {
            if (_list.Table.SelectedItem is { } search && await Dialogs.ConfirmDialog.AskAsync(Ui.WindowOf(this), $"„{search.Name}“ löschen?", "Die Suche geht; die Dokumente bleiben.", "Löschen", isDestructive: true))
            {
                try
                {
                    await SearchService.DeleteAsync(search.Id);
                    ShowMessage($"„{search.Name}“ ist gelöscht.", InfoSeverity.Success);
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
        _frame.SetFooter(new ActionBar { Children = { _show, _add, _edit, _delete } }, _list.Pager);
        Content = _frame;
        Ui.WhileShown(this, () => LibraryService.Changed += OnChanged, () => LibraryService.Changed -= OnChanged, Refresh);
    }

    public void ShowMessage(string message, InfoSeverity severity) => _frame.Message.Show(message, severity);

    public void Refresh()
    {
        _list.Refresh();
        UpdateActions();
    }

    /// <summary>What a search filters, in words.</summary>
    public static string Describe(SavedSearch search)
    {
        var parts = new List<string>();
        parts.Add(search.Scope switch
        {
            DocumentScope.Inbox => "im Eingang",
            DocumentScope.Recent => "zuletzt hinzugefügt",
            DocumentScope.WithAmount => "mit Betrag",
            _ => "alle",
        });
        var filter = search.Filter;
        if (filter.Text.Length > 0)
        {
            parts.Add($"„{filter.Text}“");
        }

        if (filter.Correspondent is { } correspondent)
        {
            parts.Add($"von {correspondent}");
        }

        if (filter.DocumentType is { } type)
        {
            parts.Add(type);
        }

        if (filter.Project is { } project)
        {
            parts.Add($"Projekt {project}");
        }

        parts.AddRange(filter.Tags.Select(tag => $"#{tag}"));
        if (filter.From is { } from || filter.To is not null)
        {
            parts.Add($"{filter.From?.ToString("dd.MM.yyyy") ?? "…"} – {filter.To?.ToString("dd.MM.yyyy") ?? "…"}");
        }

        return string.Join(" · ", parts);
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);

    private void UpdateActions()
    {
        var chosen = _list.Table.SelectedItem;
        _show.IsEnabled = _edit.IsEnabled = chosen is not null;
        _delete.IsEnabled = chosen is not null;
        _add.IsEnabled = LibraryService.Current is not null;
    }
}

/// <summary>Creates or edits a saved search: name, what it shows, the text and the names it filters by and a time span.</summary>
public sealed class SearchForm : UserControl
{
    private const string Any = "Alle";
    private static readonly string[] Scopes = ["Alle Dokumente", "Im Eingang", "Zuletzt hinzugefügt", "Mit Betrag"];

    private readonly PageFrame _frame = new("Neue Suche");
    private readonly FormFields _fields = new();
    private readonly TextBox _name = new();
    private readonly ComboBox _scope = new() { ItemsSource = Scopes, MinWidth = 240 };
    private readonly TextBox _text = new() { Watermark = "Wörter im Titel, Text oder in den Namen" };
    private readonly ComboBox _correspondent = new() { MinWidth = 240 };
    private readonly ComboBox _type = new() { MinWidth = 240 };
    private readonly ComboBox _project = new() { MinWidth = 240 };
    private readonly ComboBox _tag = new() { MinWidth = 240 };
    private readonly DateBox _from = new("Datum ab");
    private readonly DateBox _to = new("Datum bis");
    private readonly Button _save = Ui.Button("save", "Speichern", "MatButton.Primary");
    private readonly Button _back = Ui.Button("back", "Zurück");
    private readonly Button _delete = Ui.Button("trash", "Löschen", "MatButton.Danger");
    private Guid? _id;

    public SearchForm()
    {
        AutomationProperties.SetName(_name, "Name");
        AutomationProperties.SetName(_scope, "Zeigt");
        AutomationProperties.SetName(_text, "Suchtext");
        AutomationProperties.SetName(_correspondent, "Korrespondent");
        AutomationProperties.SetName(_type, "Dokumenttyp");
        AutomationProperties.SetName(_project, "Projekt");
        AutomationProperties.SetName(_tag, "Tag");
        var body = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                _fields.Add(nameof(SavedSearch.Name), "Name", _name, "So heißt die Suche im Menü."),
                FormFields.Pair(_fields.Add(nameof(SavedSearch.Scope), "Zeigt", _scope), _fields.Add("Text", "Suchtext", _text)),
                FormFields.Pair(_fields.Add("Correspondent", "Korrespondent", _correspondent), _fields.Add("DocumentType", "Dokumenttyp", _type)),
                FormFields.Pair(_fields.Add("Tag", "Tag", _tag), _fields.Add("Project", "Projekt", _project)),
                FormFields.Pair(_fields.Add("From", "Datum ab", _from), _fields.Add("To", "Datum bis", _to)),
            },
        };
        _save.IsDefault = true;
        _save.Click += async (_, _) => await SaveAsync();
        _back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        _delete.Click += async (_, _) =>
        {
            if (_id is { } id && SearchService.Find(id) is { } search && await Dialogs.ConfirmDialog.AskAsync(Ui.WindowOf(this), $"„{search.Name}“ löschen?", "Die Suche geht; die Dokumente bleiben.", "Löschen", isDestructive: true))
            {
                try
                {
                    await SearchService.DeleteAsync(id);
                    Closed?.Invoke(null);
                }
                catch (BusinessException exception)
                {
                    _frame.Message.Show(exception.Message, InfoSeverity.Error);
                }
            }
        };
        _frame.Body = PageFrame.FormBody(body, 760);
        _frame.SetFooter(PageFrame.FormActions(_save, _back, _delete));
        Content = _frame;
    }

    /// <summary>Called with the saved search (null after deleting it).</summary>
    public Action<SavedSearch?>? Closed { get; set; }

    internal TextBox NameBox => _name;

    internal Button SaveButton => _save;

    /// <summary>The search of <paramref name="id"/>, or a new one (with what the document list filters now: <paramref name="template"/>).</summary>
    public void Load(Guid? id, SavedSearch? template)
    {
        _fields.Clear();
        _frame.Message.Hide();
        var search = id is { } known ? SearchService.Find(known) : null;
        _id = search?.Id;
        var shown = search ?? template ?? new SavedSearch();
        _frame.TitleText.Text = search is null ? "Neue Suche" : $"Suche „{search.Name}“";
        _name.Text = search?.Name ?? "";
        _scope.SelectedIndex = (int)shown.Scope;
        _text.Text = shown.Filter.Text;
        Fill(_correspondent, CatalogKind.Correspondent, shown.Filter.Correspondent);
        Fill(_type, CatalogKind.DocumentType, shown.Filter.DocumentType);
        Fill(_project, CatalogKind.Project, shown.Filter.Project);
        Fill(_tag, CatalogKind.Tag, shown.Filter.Tags.FirstOrDefault());
        _from.Value = shown.Filter.From;
        _to.Value = shown.Filter.To;
        _delete.IsVisible = search is not null;
    }

    private static void Fill(ComboBox box, CatalogKind kind, string? chosen)
    {
        var names = new List<string> { Any };
        names.AddRange(CatalogService.List(kind).Select(entry => entry.Name));
        if (chosen is not null && !names.Contains(chosen))
        {
            names.Add(chosen);
        }

        box.ItemsSource = names;
        box.SelectedIndex = chosen is null ? 0 : names.IndexOf(chosen);
    }

    private static string? Picked(ComboBox box) => box.SelectedIndex > 0 ? box.SelectedItem as string : null;

    private async Task SaveAsync()
    {
        _fields.Clear();
        _frame.Message.Hide();
        if (!_from.TryValue(out var from) || !_to.TryValue(out var to))
        {
            _fields.ShowError(_from.TryValue(out _) ? "To" : "From", "Gib das Datum als TT.MM.JJJJ an, z. B. 01.01.2026.");
            return;
        }

        try
        {
            var saved = await SearchService.SaveAsync(new SavedSearch
            {
                Id = _id ?? Guid.NewGuid(),
                Name = _name.Text ?? "",
                Scope = (DocumentScope)Math.Max(0, _scope.SelectedIndex),
                Filter = new DocumentFilter
                {
                    Text = (_text.Text ?? "").Trim(),
                    Correspondent = Picked(_correspondent),
                    DocumentType = Picked(_type),
                    Project = Picked(_project),
                    Tags = Picked(_tag) is { } tag ? [tag] : [],
                    From = from,
                    To = to,
                },
            });
            Closed?.Invoke(saved);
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
