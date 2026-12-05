using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixPaper.Controls;
using ThixPaper.Core.Business;
using ThixPaper.Core.Models;
using ThixPaper.Dialogs;

namespace ThixPaper.Pages;

/// <summary>
/// The list of one kind of names – Korrespondenten, Dokumenttypen, Tags or Projekte – in one code: the toolbar (search, sort), the table (name, colour, words that
/// point to it, number of documents), the actions below (Dokumente zeigen, Neu, Bearbeiten, gap, Löschen) and the pages.
/// </summary>
public sealed class CatalogPage : UserControl
{
    private static readonly string[] Sorts = ["Name", "Meiste Dokumente"];

    private readonly PageFrame _frame = new("Korrespondenten");
    private readonly EntryList<CatalogEntry> _list;
    private readonly ComboBox _sort;
    private readonly Button _show = Ui.Button("file-text", "Dokumente zeigen", "MatButton.Primary");
    private readonly Button _add = Ui.Button("plus", "Neu");
    private readonly Button _edit = Ui.Button("edit", "Bearbeiten");
    private readonly Button _delete = Ui.Button("trash", "Löschen", "MatButton.Danger");
    private CatalogKind _kind;

    public CatalogPage()
    {
        _list = new EntryList<CatalogEntry>("Suchen", "Einträge", () => CatalogService.List(_kind),
            (entry, search) => EntryList<CatalogEntry>.Has(entry.Name, search) || EntryList<CatalogEntry>.Has(entry.MatchPattern, search) || EntryList<CatalogEntry>.Has(entry.Notes, search),
            entry => entry.Name);
        _sort = _list.Toolbar.AddChoice("Sortierung", Sorts, 170);
        _list.Arrange = entries => _sort.SelectedIndex == 1
            ? entries.OrderByDescending(entry => entry.DocumentCount).ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
            : entries.OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase);
        _list.Table
            .AddColumn("Name", "3*", NameCell)
            .AddColumn("Erkennen an", "3*", entry => DataTable<CatalogEntry>.TextCell(entry.MatchPattern, "Mat.TextMuted"))
            .AddColumn("Dokumente", "110", entry => DataTable<CatalogEntry>.TextCell(Formats.Count(entry.DocumentCount)), alignRight: true);
        _list.Table.ItemActivated += (_, entry) => Ui.MainOf(this)?.ShowCatalogForm(_kind, entry.Name);
        _list.Table.SelectionChanged += (_, _) => UpdateActions();
        _show.Click += (_, _) =>
        {
            if (_list.Table.SelectedItem is { } entry)
            {
                Ui.MainOf(this)?.ShowName(_kind, entry.Name);
            }
        };
        _add.Click += (_, _) => Ui.MainOf(this)?.ShowCatalogForm(_kind, null);
        _edit.Click += (_, _) =>
        {
            if (_list.Table.SelectedItem is { } entry)
            {
                Ui.MainOf(this)?.ShowCatalogForm(_kind, entry.Name);
            }
        };
        _delete.Click += async (_, _) =>
        {
            if (_list.Table.SelectedItem is { } entry && await CatalogForm.ConfirmDeleteAsync(this, entry))
            {
                try
                {
                    await CatalogService.DeleteAsync(_kind, entry.Name);
                    ShowMessage($"„{entry.Name}“ ist gelöscht – die Dokumente bleiben.", InfoSeverity.Success);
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

    public CatalogKind Kind => _kind;

    internal DataTable<CatalogEntry> Table => _list.Table;

    public void Show(CatalogKind kind)
    {
        _kind = kind;
        _frame.TitleText.Text = CatalogService.KindPlural(kind);
        _frame.Subtitle = kind switch
        {
            CatalogKind.Correspondent => "Von wem deine Dokumente kommen. Neue Dokumente bekommen den Korrespondenten, dessen Name oder Wörter im Text stehen.",
            CatalogKind.DocumentType => "Rechnung, Vertrag, Bescheid … Der Typ ist Teil der Ablage und wird aus den Wörtern des Textes vorgeschlagen.",
            CatalogKind.Tag => "Schlagworte mit Farbe. Ein Dokument hat beliebig viele; ziehe Dokumente im Menü auf einen Tag.",
            _ => "Dokumente, die zu einem Vorhaben gehören – eine Renovierung, ein Umzug, ein Auftrag.",
        };
        _frame.Message.Hide();
        _list.Toolbar.SearchBox.Text = "";
        _list.Table.EmptyText = $"Noch keine {CatalogService.KindPlural(kind)}.";
        Refresh();
    }

    public void ShowMessage(string message, InfoSeverity severity) => _frame.Message.Show(message, severity);

    public void Refresh()
    {
        _list.Refresh();
        UpdateActions();
        if (!CatalogService.CanEdit && LibraryService.Current is { Kind: LibraryKind.MatPaper })
        {
            _frame.Message.Show($"Die {CatalogService.KindPlural(_kind)} einer MatPaper-Bibliothek werden in MatPaper verwaltet.", InfoSeverity.Info);
        }
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);

    private void UpdateActions()
    {
        var chosen = _list.Table.SelectedItem;
        var canEdit = CatalogService.CanEdit;
        _show.IsEnabled = chosen is not null;
        _add.IsEnabled = canEdit;
        _edit.IsEnabled = chosen is not null;
        _delete.IsEnabled = chosen is not null && canEdit && !AccessPolicy.IsDeleteDisabled;
    }

    private Control NameCell(CatalogEntry entry)
    {
        Control mark = entry.Color.Length > 0 && Color.TryParse(entry.Color, out var color)
            ? new Ellipse { Width = 12, Height = 12, Fill = new SolidColorBrush(color), Margin = new Thickness(4, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center }
            : new MatIcon { Icon = DocumentSidebar.IconOf(_kind), Size = 16, Margin = new Thickness(2, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock { Text = entry.Name, FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        return new DockPanel { Children = { Ui.Docked(mark, Dock.Left), name } };
    }
}

/// <summary>
/// Creates or edits a correspondent, type, tag or project: name; a colour for tags and projects; the words that point to a correspondent or type; notes. Only the
/// fields of the kind show. A new name goes into every document that had the old one.
/// </summary>
public sealed class CatalogForm : UserControl
{
    private static readonly string[] Palette = ["#c0392b", "#d35400", "#ef6c00", "#f9a825", "#2e7d32", "#00838f", "#1565c0", "#283593", "#6a1b9a", "#ad1457", "#5d4037", "#546e7a"];

    private readonly PageFrame _frame = new("Neuer Eintrag");
    private readonly FormFields _fields = new();
    private readonly TextBox _name = new();
    private readonly TextBox _color = new() { Watermark = "#2e7d32", MaxLength = 7 };
    private readonly WrapPanel _swatches = new();
    private readonly TextBox _match = new() { Watermark = "Stadtwerke, SWL" };
    private readonly TextBox _notes = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 80 };
    private readonly MatFormField _colorField;
    private readonly MatFormField _matchField;
    private readonly TextBlock _usage = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _save = Ui.Button("save", "Speichern", "MatButton.Primary");
    private readonly Button _back = Ui.Button("back", "Zurück");
    private readonly Button _delete = Ui.Button("trash", "Löschen", "MatButton.Danger");
    private CatalogKind _kind;
    private string? _original;

    public CatalogForm()
    {
        AutomationProperties.SetName(_name, "Name");
        AutomationProperties.SetName(_color, "Farbe");
        AutomationProperties.SetName(_match, "Erkennen an");
        AutomationProperties.SetName(_notes, "Notizen");
        foreach (var swatch in Palette)
        {
            var color = Color.Parse(swatch);
            var button = new Button { Width = 26, Height = 26, Padding = new Thickness(0), Margin = new Thickness(0, 0, 6, 6), Content = new Ellipse { Width = 18, Height = 18, Fill = new SolidColorBrush(color) } }.Themed("MatButton.Icon");
            AutomationProperties.SetName(button, $"Farbe {swatch}");
            button.Click += (_, _) => _color.Text = swatch;
            _swatches.Children.Add(button);
        }

        _colorField = _fields.Add(nameof(CatalogInput.Color), "Farbe", new StackPanel { Spacing = 6, Children = { _swatches, _color } }, "Leer: die Farbe von ThixPaper.");
        _matchField = _fields.Add(nameof(CatalogInput.MatchPattern), "Erkennen an", _match, "Wörter im Text, durch Komma getrennt. Leer: der Name selbst.");
        _usage.Themed("MatText.Muted");
        var body = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                _fields.Add(nameof(CatalogInput.Name), "Name", _name),
                _colorField,
                _matchField,
                _fields.Add(nameof(CatalogInput.Notes), "Notizen", _notes),
                _usage,
            },
        };
        _save.IsDefault = true;
        _save.Click += async (_, _) => await SaveAsync();
        _back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        _delete.Click += async (_, _) =>
        {
            if (_original is not null && CatalogService.Find(_kind, _original) is { } entry && await ConfirmDeleteAsync(this, entry))
            {
                try
                {
                    await CatalogService.DeleteAsync(_kind, entry.Name);
                    Closed?.Invoke(null);
                }
                catch (BusinessException exception)
                {
                    _frame.Message.Show(exception.Message, InfoSeverity.Error);
                }
            }
        };
        _frame.Body = PageFrame.FormBody(body, 640);
        _frame.SetFooter(PageFrame.FormActions(_save, _back, _delete));
        Content = _frame;
    }

    /// <summary>Called with the saved entry (null after deleting it).</summary>
    public Action<CatalogEntry?>? Closed { get; set; }

    internal TextBox NameBox => _name;

    internal TextBox ColorBox => _color;

    internal Button SaveButton => _save;

    internal static Task<bool> ConfirmDeleteAsync(Control owner, CatalogEntry entry) => ConfirmDialog.AskAsync(Ui.WindowOf(owner), $"„{entry.Name}“ löschen?",
        entry.DocumentCount == 0
            ? "Kein Dokument hat diesen Eintrag."
            : $"{(entry.DocumentCount == 1 ? "1 Dokument verliert" : $"{entry.DocumentCount} Dokumente verlieren")} ihn; die Dokumente selbst bleiben. Liegen sie nach der Ablagevorlage, ziehen sie um.",
        "Löschen", isDestructive: true);

    public void Load(CatalogKind kind, string? name)
    {
        _kind = kind;
        _original = name;
        _fields.Clear();
        _frame.Message.Hide();
        var entry = name is null ? null : CatalogService.Find(kind, name);
        var kindName = CatalogService.KindName(kind);
        _frame.TitleText.Text = entry is null ? (kind == CatalogKind.Project ? "Neues Projekt" : $"Neuer {kindName}") : $"{kindName} „{entry.Name}“";
        _frame.Subtitle = "";
        _name.Text = entry?.Name ?? "";
        _color.Text = entry?.Color ?? "";
        _match.Text = entry?.MatchPattern ?? "";
        _notes.Text = entry?.Notes ?? "";
        _colorField.IsVisible = kind is CatalogKind.Tag or CatalogKind.Project;
        _matchField.IsVisible = kind is CatalogKind.Correspondent or CatalogKind.DocumentType;
        _usage.Text = entry is null ? "" : entry.DocumentCount == 1 ? "1 Dokument hat diesen Eintrag." : $"{Formats.Count(entry.DocumentCount)} Dokumente haben diesen Eintrag. Ein neuer Name ändert sie alle.";
        _delete.IsVisible = entry is not null;
        _save.IsEnabled = _delete.IsEnabled = CatalogService.CanEdit;
        if (!CatalogService.CanEdit)
        {
            _frame.Message.Show("In dieser Bibliothek lassen sich die Einträge nicht ändern (MatPaper verwaltet sie, oder sie kann nur gelesen werden).", InfoSeverity.Info);
        }
    }

    private async Task SaveAsync()
    {
        _fields.Clear();
        _frame.Message.Hide();
        _save.IsEnabled = false;
        try
        {
            var saved = await CatalogService.SaveAsync(new CatalogInput
            {
                Kind = _kind,
                OriginalName = _original,
                Name = _name.Text ?? "",
                Color = _colorField.IsVisible ? _color.Text ?? "" : "",
                MatchPattern = _matchField.IsVisible ? _match.Text ?? "" : "",
                Notes = _notes.Text ?? "",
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
        finally
        {
            _save.IsEnabled = CatalogService.CanEdit;
        }
    }
}
