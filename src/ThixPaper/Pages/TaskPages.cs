using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixPaper.Controls;
using ThixPaper.Core.Business;
using ThixPaper.Core.Models;
using ThixPaper.Dialogs;

namespace ThixPaper.Pages;

/// <summary>
/// Aufgaben: the import and export tasks in sections (<see cref="AddSection"/>). "Auf diesem Computer" lists the tasks of this computer
/// (<see cref="LocalTasksSection"/>); with a MatPaper library open, "In MatPaper" shows MatPaper's own import rules and groups, export tasks, history and
/// connections (<see cref="MatPaperTasksSection"/>, for its administrators). With one section the page shows it without tabs.
/// </summary>
public sealed class TasksPage : UserControl
{
    private readonly PageFrame _frame = new("Aufgaben",
        "Ordner, deren neue Dateien von selbst in den Eingang kommen (ein Scanner, Downloads), und Exporte in einen Ordner (eine Sicherung, die Steuerberaterin). Eine Aufgabe läuft, solange ihre Bibliothek geöffnet ist.");
    private readonly TabControl _tabs = new();
    private readonly List<(TabItem Tab, Func<bool> IsAvailable)> _sections = [];
    private List<TabItem> _shown = [];

    public TasksPage()
    {
        Local = new LocalTasksSection(this);
        MatPaper = new MatPaperTasksSection(this);
        AddSection("Auf diesem Computer", Local, () => true);
        AddSection("In MatPaper", MatPaper, () => MatPaperTaskService.IsMatPaperOpen);
        Content = _frame;
        Ui.WhileShown(this, Subscribe, Unsubscribe, Refresh);
    }

    /// <summary>The tasks of this computer.</summary>
    internal LocalTasksSection Local { get; }

    /// <summary>MatPaper's own tasks (a MatPaper library is open).</summary>
    internal MatPaperTasksSection MatPaper { get; }

    internal TabControl Sections => _tabs;

    public void ShowMessage(string message, InfoSeverity severity) => _frame.Message.Show(message, severity);

    public void HideMessage() => _frame.Message.Hide();

    /// <summary>A section of the page (a tab when there are several): its header, its content and when it shows (MatPaper's tasks: a MatPaper library).</summary>
    public void AddSection(string header, Control content, Func<bool> isAvailable)
    {
        _sections.Add((new TabItem { Header = header, Content = null, Tag = content }, isAvailable));
        ArrangeSections();
    }

    public void Refresh()
    {
        ArrangeSections();
        Local.Refresh();
        if (MatPaperTaskService.IsMatPaperOpen)
        {
            _ = MatPaper.ReloadAsync();
        }
    }

    /// <summary>Opens the section "In MatPaper" (when it shows).</summary>
    public void ShowMatPaper()
    {
        var tab = _sections.FirstOrDefault(section => section.Tab.Tag == MatPaper).Tab;
        if (tab is not null && _tabs.Items.Contains(tab))
        {
            _tabs.SelectedItem = tab;
        }
    }

    private void ArrangeSections()
    {
        var shown = _sections.Where(section => section.IsAvailable()).ToList();
        if (shown.Select(section => section.Tab).SequenceEqual(_shown) && _frame.Body is not null)
        {
            return;
        }

        var selected = _tabs.SelectedItem;
        _shown = [.. shown.Select(section => section.Tab)];
        foreach (var (tab, _) in _sections)
        {
            tab.Content = null;
        }

        _tabs.Items.Clear();
        if (shown.Count == 1)
        {
            _frame.Body = (Control)shown[0].Tab.Tag!;
            return;
        }

        _frame.Body = null;
        foreach (var (tab, _) in shown)
        {
            tab.Content = tab.Tag;
            _tabs.Items.Add(tab);
        }

        _frame.Body = _tabs;
        _tabs.SelectedItem = selected is TabItem known && _tabs.Items.Contains(known) ? known : _tabs.Items[0];
    }

    private void Subscribe()
    {
        TaskService.Changed += OnChanged;
        LibraryService.CurrentChanged += OnLibrary;
    }

    private void Unsubscribe()
    {
        TaskService.Changed -= OnChanged;
        LibraryService.CurrentChanged -= OnLibrary;
    }

    private void OnLibrary(object? sender, EventArgs e) => Ui.Post(Refresh);

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(() => Local.Refresh());
}

/// <summary>
/// The tasks of this computer as a list section: the toolbar (search, kind, order) above the table, the actions (Jetzt ausführen, Neue Import-Aufgabe, Neue
/// Export-Aufgabe, Bearbeiten, Ein/Ausschalten, gap, Löschen) and the pagination below.
/// </summary>
internal sealed class LocalTasksSection : DockPanel
{
    private readonly TasksPage _page;
    private readonly EntryList<LibraryTask> _list;
    private readonly Button _run = Ui.Button("play", "Jetzt ausführen", "MatButton.Primary");
    private readonly Button _newImport = Ui.Button("upload", "Neue Import-Aufgabe");
    private readonly Button _newExport = Ui.Button("export", "Neue Export-Aufgabe");
    private readonly Button _edit = Ui.Button("edit", "Bearbeiten");
    private readonly Button _toggle = Ui.Button("power", "Ausschalten");
    private readonly Button _delete = Ui.Button("trash", "Löschen", "MatButton.Danger");

    public LocalTasksSection(TasksPage page)
    {
        _page = page;
        _list = new EntryList<LibraryTask>("Aufgaben suchen", "Aufgaben", TaskService.List,
            (task, search) => EntryList<LibraryTask>.Has(task.Name, search) || EntryList<LibraryTask>.Has(TaskTexts.Describe(task), search), task => task.Id);
        var kind = _list.Toolbar.AddChoice("Art", ["Alle Arten", "Import", "Export"], 160);
        var sort = _list.Toolbar.AddChoice("Sortierung", ["Nach Name", "Zuletzt gelaufen", "Als Nächstes dran"], 180);
        _list.Arrange = tasks =>
        {
            var shown = kind.SelectedIndex > 0 ? tasks.Where(task => (int)task.Kind == kind.SelectedIndex - 1) : tasks;
            return sort.SelectedIndex switch
            {
                1 => shown.OrderByDescending(task => TaskService.LastRun(task.Id)?.Started ?? DateTimeOffset.MinValue),
                2 => shown.OrderBy(task => TaskService.NextRun(task) ?? DateTimeOffset.MaxValue),
                _ => shown,
            };
        };
        _list.Table
            .AddColumn("Aufgabe", "4*", NameCell)
            .AddColumn("Zeitplan", "2*", task => DataTable<LibraryTask>.TextCell(TaskTexts.Schedule(task.Schedule), "Mat.TextMuted"))
            .AddColumn("Letzter Lauf", "190", task => TaskTexts.LastRunCell(task))
            .AddColumn("Nächster Lauf", "150", task => DataTable<LibraryTask>.TextCell(TaskTexts.NextRun(task), "Mat.TextMuted"));
        _list.Table.EmptyText = "Noch keine Aufgabe. Eine Import-Aufgabe holt neue Dateien aus einem Ordner (einem Scanner), eine Export-Aufgabe kopiert Dokumente in einen Ordner.";
        _list.Table.ItemActivated += (_, task) => Ui.MainOf(this)?.ShowTaskForm(task.Id);
        _list.Table.SelectionChanged += (_, _) => UpdateActions();
        _run.Click += async (_, _) =>
        {
            if (_list.Table.SelectedItem is { } task)
            {
                await RunOrCancelAsync(task);
            }
        };
        _newImport.Click += (_, _) => Ui.MainOf(this)?.ShowTaskForm(null, LibraryTaskKind.Import);
        _newExport.Click += (_, _) => Ui.MainOf(this)?.ShowTaskForm(null, LibraryTaskKind.Export);
        _edit.Click += (_, _) =>
        {
            if (_list.Table.SelectedItem is { } task)
            {
                Ui.MainOf(this)?.ShowTaskForm(task.Id);
            }
        };
        _toggle.Click += (_, _) =>
        {
            if (_list.Table.SelectedItem is { } task)
            {
                try
                {
                    var saved = TaskService.SetEnabled(task.Id, !task.IsEnabled);
                    _page.ShowMessage(saved.IsEnabled ? $"„{saved.Name}“ ist eingeschaltet." : $"„{saved.Name}“ ist ausgeschaltet – sie läuft nur noch von Hand.", InfoSeverity.Success);
                }
                catch (BusinessException exception)
                {
                    _page.ShowMessage(exception.Message, InfoSeverity.Error);
                }

                Refresh();
            }
        };
        _delete.Click += async (_, _) =>
        {
            if (_list.Table.SelectedItem is { } task && await TaskForm.ConfirmDeleteAsync(this, task))
            {
                try
                {
                    await TaskService.DeleteAsync(task.Id);
                    _page.ShowMessage($"„{task.Name}“ ist gelöscht.", InfoSeverity.Success);
                }
                catch (BusinessException exception)
                {
                    _page.ShowMessage(exception.Message, InfoSeverity.Error);
                }

                Refresh();
            }
        };
        ActionBar.SetSeparated(_delete, true);

        var footer = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        footer.Children.Add(Ui.Docked(_list.Pager, Dock.Right));
        footer.Children.Add(new ActionBar { Children = { _run, _newImport, _newExport, _edit, _toggle, _delete } });
        _list.Toolbar.Margin = new Thickness(0, 2, 0, 14);
        Children.Add(Ui.Docked(_list.Toolbar, Dock.Top));
        Children.Add(Ui.Docked(footer, Dock.Bottom));
        Children.Add(_list.Table);
    }

    internal DataTable<LibraryTask> Table => _list.Table;

    internal ListToolbar Toolbar => _list.Toolbar;

    internal Button RunButton => _run;

    internal Button NewExportButton => _newExport;

    internal Button NewImportButton => _newImport;

    public void Refresh()
    {
        _list.Refresh();
        UpdateActions();
    }

    private async Task RunOrCancelAsync(LibraryTask task)
    {
        if (TaskService.IsRunning(task.Id))
        {
            await TaskService.CancelAsync(task.Id);
            return;
        }

        _page.ShowMessage($"„{task.Name}“ läuft …", InfoSeverity.Info);
        try
        {
            var run = await TaskService.RunAsync(task.Id);
            _page.ShowMessage($"„{task.Name}“: {run.Summary}", TaskTexts.Severity(run.State));
        }
        catch (BusinessException exception)
        {
            _page.ShowMessage(exception.Message, InfoSeverity.Error);
        }

        Refresh();
    }

    private void UpdateActions()
    {
        var chosen = _list.Table.SelectedItem;
        var locked = AccessPolicy.IsConfigurationLocked;
        var running = chosen is not null && TaskService.IsRunning(chosen.Id);
        _run.Content = new IconLabel { Icon = running ? "stop" : "play", Text = running ? "Abbrechen" : "Jetzt ausführen" };
        _run.IsEnabled = chosen is not null && (running || TaskService.CanRun(chosen));
        ToolTip.SetTip(_run, chosen is not null && !running && !TaskService.CanRun(chosen) ? TaskTexts.WhyNot(chosen) : null);
        _newImport.IsEnabled = _newExport.IsEnabled = !locked;
        _edit.IsEnabled = chosen is not null;
        _toggle.Content = new IconLabel { Icon = "power", Text = chosen is { IsEnabled: false } ? "Einschalten" : "Ausschalten" };
        _toggle.IsEnabled = chosen is not null && !locked;
        _delete.IsEnabled = chosen is not null && !locked;
    }

    private static Control NameCell(LibraryTask task)
    {
        var tile = Ui.IconTile(TaskTexts.IconOf(task.Kind), 34, 17);
        tile.Margin = new Thickness(0, 0, 12, 0);
        var name = new TextBlock { Text = task.Name, FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis };
        if (!task.IsEnabled)
        {
            name.Text += " (aus)";
            name.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        }

        var description = TaskTexts.Describe(task);
        var line = new TextBlock { Text = description, FontSize = MatTokens.Type.FsXs, TextTrimming = TextTrimming.CharacterEllipsis }.Themed("MatText.Muted");
        ToolTip.SetTip(line, description);
        return new DockPanel { Children = { Ui.Docked(tile, Dock.Left), new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, line } } } };
    }
}

/// <summary>
/// The runs of a task (newest first: start, state, duration, documents, result) and the lines of the chosen run below – the tab "Verlauf" of a task, made to show
/// MatPaper's task history the same way later.
/// </summary>
internal sealed class TaskRunsView : StackPanel
{
    private readonly DataTable<LibraryTaskRun> _runs = new("Läufe") { Height = 230 };
    private readonly SelectableTextBlock _log = new() { TextWrapping = TextWrapping.Wrap, FontSize = MatTokens.Type.FsSm };
    private readonly TextBlock _logTitle = new() { FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 16, 0, 8) };
    private readonly Border _logCard;

    public TaskRunsView()
    {
        Spacing = 0;
        _runs
            .AddColumn("Gestartet", "150", run => DataTable<LibraryTaskRun>.TextCell(Formats.When(run.Started)))
            .AddColumn("Zustand", "150", run => TaskTexts.StatePill(run.State, TaskTexts.StateName(run.State)))
            .AddColumn("Dauer", "90", run => DataTable<LibraryTaskRun>.TextCell(run.Finished is { } end ? Formats.Duration(end - run.Started) : "–", "Mat.TextMuted"))
            .AddColumn("Dokumente", "90", run => DataTable<LibraryTaskRun>.TextCell(Formats.Count(run.Items)), alignRight: true)
            .AddColumn("Ergebnis", "3*", run => DataTable<LibraryTaskRun>.TextCell(run.Summary, "Mat.TextMuted"));
        _runs.EmptyText = "Noch kein Lauf.";
        _runs.SelectionChanged += (_, _) => ShowLog();
        _log.Use(TextBlock.FontFamilyProperty, "Mat.Mono");
        AutomationProperties.SetName(_log, "Protokoll des Laufs");
        _logCard = Ui.Card(new ScrollViewer { Content = _log, MaxHeight = 260 }, new Thickness(14, 12));
        Children.Add(_runs);
        Children.Add(_logTitle);
        Children.Add(_logCard);
    }

    internal DataTable<LibraryTaskRun> Table => _runs;

    internal string LogText => _log.Text ?? "";

    public void Show(IReadOnlyList<LibraryTaskRun> runs)
    {
        _runs.SetItems(runs, run => run.Id);
        ShowLog();
    }

    private void ShowLog()
    {
        var run = _runs.SelectedItem;
        _logTitle.IsVisible = _logCard.IsVisible = run is not null;
        if (run is null)
        {
            return;
        }

        _logTitle.Text = $"Protokoll vom {run.Started.ToLocalTime():dd.MM.yyyy, HH:mm:ss}";
        _log.Text = run.Log.Count == 0 ? run.Summary : string.Join(Environment.NewLine, run.Log);
    }
}

/// <summary>
/// Creates or edits a task in tabs: Allgemein (name, library, on/off, schedule), Quelle (import: the folder, the pattern, subfolders, what happens afterwards) or
/// Ziel (export: the folder, the template with an example, metadata files, the CSV list), Ablage (import: tags and names of the new documents) or Auswahl (export:
/// a filter or a saved search), and Verlauf (the runs with their lines). Speichern, Jetzt ausführen, Zurück, gap, Löschen.
/// </summary>
public sealed class TaskForm : UserControl
{
    private static readonly string[] ImportSchedules = ["Ordner überwachen", "Nur von Hand"];
    private static readonly string[] ExportSchedules = ["Nur von Hand", "Stündlich", "Täglich", "Wöchentlich"];
    private static readonly string[] Days = ["Montag", "Dienstag", "Mittwoch", "Donnerstag", "Freitag", "Samstag", "Sonntag"];
    private const string Any = "Alle";

    private readonly PageFrame _frame = new("Neue Aufgabe");
    private readonly FormFields _fields = new();
    private readonly TabControl _tabs = new();
    private readonly TabItem _generalTab = new() { Header = "Allgemein" };
    private readonly TabItem _whereTab = new() { Header = "Quelle" };
    private readonly TabItem _whatTab = new() { Header = "Ablage" };
    private readonly TabItem _historyTab = new() { Header = "Verlauf" };

    // Allgemein
    private readonly TextBox _name = new();
    private readonly ComboBox _library = new() { MinWidth = 280 };
    private readonly ToggleSwitch _enabled = new();
    private readonly ComboBox _schedule = new() { MinWidth = 220 };
    private readonly NumericUpDown _minute = new() { Minimum = 0, Maximum = 59, Increment = 5, FormatString = "0", Width = 140 };
    private readonly TextBox _time = new() { Width = 120, Watermark = "02:00" };
    private readonly ComboBox _day = new() { ItemsSource = Days, MinWidth = 160 };
    private readonly MatFormField _minuteField;
    private readonly MatFormField _timeField;
    private readonly MatFormField _dayField;

    // Quelle and Ablage (import)
    private readonly StackPanel _importSource = new() { Spacing = 4 };
    private readonly StackPanel _importFiling = new() { Spacing = 4 };
    private readonly TextBox _folder = new();
    private readonly TextBox _pattern = new() { Watermark = "leer: alle Dokumente" };
    private readonly ToggleSwitch _recursive = new();
    private readonly ComboBox _afterImport = new() { ItemsSource = new[] { "In den Unterordner „Importiert“ verschieben", "Löschen" }, MinWidth = 320 };
    private readonly TagEditor _tags = new();
    private readonly NameBox _correspondent = new(CatalogKind.Correspondent, "Korrespondent");
    private readonly NameBox _type = new(CatalogKind.DocumentType, "Dokumenttyp");
    private readonly NameBox _project = new(CatalogKind.Project, "Projekt");

    // Ziel and Auswahl (export)
    private readonly StackPanel _exportTarget = new() { Spacing = 4 };
    private readonly StackPanel _exportSelection = new() { Spacing = 4 };
    private readonly TextBox _target = new();
    private readonly TextBox _template = new();
    private readonly TextBlock _templateExample = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ToggleSwitch _sidecar = new();
    private readonly ToggleSwitch _csv = new();
    private readonly ComboBox _selectionKind = new() { ItemsSource = new[] { "Nach eigener Auswahl", "Eine gespeicherte Suche" }, MinWidth = 240 };
    private readonly ComboBox _savedSearch = new() { MinWidth = 280 };
    private readonly ComboBox _scope = new() { ItemsSource = new[] { "Alle Dokumente", "Nur im Eingang", "Nur übernommene" }, MinWidth = 240 };
    private readonly TextBox _text = new() { Watermark = "Wörter im Titel, Text oder in den Namen" };
    private readonly ComboBox _filterCorrespondent = new() { MinWidth = 240 };
    private readonly ComboBox _filterType = new() { MinWidth = 240 };
    private readonly ComboBox _filterTag = new() { MinWidth = 240 };
    private readonly ComboBox _filterProject = new() { MinWidth = 240 };
    private readonly StackPanel _ownSelection = new() { Spacing = 4 };
    private readonly MatFormField _savedSearchField;

    private readonly TaskRunsView _runs = new();
    private readonly Button _save = Ui.Button("save", "Speichern", "MatButton.Primary");
    private readonly Button _run = Ui.Button("play", "Jetzt ausführen");
    private readonly Button _back = Ui.Button("back", "Zurück");
    private readonly Button _delete = Ui.Button("trash", "Löschen", "MatButton.Danger");
    private readonly List<Guid?> _libraryIds = [];
    private readonly List<Guid> _searchIds = [];
    private LibraryTask _task = TaskService.NewImport();
    private bool _isNew = true;

    public TaskForm()
    {
        AutomationProperties.SetName(_name, "Name");
        AutomationProperties.SetName(_library, "Bibliothek");
        AutomationProperties.SetName(_schedule, "Zeitplan");
        AutomationProperties.SetName(_minute, "Minute");
        AutomationProperties.SetName(_time, "Uhrzeit");
        AutomationProperties.SetName(_day, "Wochentag");
        AutomationProperties.SetName(_folder, "Ordner");
        AutomationProperties.SetName(_pattern, "Dateien");
        AutomationProperties.SetName(_afterImport, "Nach dem Import");
        AutomationProperties.SetName(_target, "Zielordner");
        AutomationProperties.SetName(_template, "Ablagevorlage");
        AutomationProperties.SetName(_selectionKind, "Auswahl");
        AutomationProperties.SetName(_savedSearch, "Gespeicherte Suche");
        AutomationProperties.SetName(_scope, "Umfang");
        AutomationProperties.SetName(_text, "Suchtext");
        AutomationProperties.SetName(_filterCorrespondent, "Korrespondent");
        AutomationProperties.SetName(_filterType, "Dokumenttyp");
        AutomationProperties.SetName(_filterTag, "Tag");
        AutomationProperties.SetName(_filterProject, "Projekt");

        // Allgemein
        _minuteField = _fields.Add("Minute", "Minute", _minute, "Läuft jede Stunde zu dieser Minute.", _generalTab);
        _timeField = _fields.Add("Time", "Uhrzeit", _time, "Als SS:MM, z. B. 02:00.", _generalTab);
        _dayField = _fields.Add("Day", "Wochentag", _day, tab: _generalTab);
        _schedule.SelectionChanged += (_, _) => ShowSchedule();
        _generalTab.Content = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                _fields.Add(nameof(LibraryTask.Name), "Name", _name, "So heißt die Aufgabe in der Liste, z. B. „Scanner im Flur“.", _generalTab),
                _fields.Add(nameof(LibraryTask.LibraryId), "Bibliothek", _library, "Die Aufgabe läuft, solange diese Bibliothek geöffnet ist.", _generalTab),
                _fields.Add(nameof(LibraryTask.Schedule), "Zeitplan", _schedule, null, _generalTab),
                new WrapPanel { Children = { Spaced(_minuteField), Spaced(_timeField), Spaced(_dayField) } },
                Ui.Card(new StackPanel { Children = { FormFields.SwitchRow("Eingeschaltet", "Aus: Die Aufgabe läuft nur, wenn du „Jetzt ausführen“ wählst.", _enabled, isLast: true) } }, new Thickness(16, 4)),
            },
        };

        // Quelle (import)
        var browseFolder = Browse("Ordner wählen, aus dem die Dokumente kommen", _folder);
        _importSource.Children.Add(_fields.Add(nameof(ImportTaskSettings.Folder), "Ordner", new DockPanel { Children = { Ui.Docked(browseFolder, Dock.Right), _folder } },
            "Ein Ordner dieses Computers oder der NAS, z. B. der Ordner, in den der Scanner speichert.", _whereTab));
        _importSource.Children.Add(_fields.Add(nameof(ImportTaskSettings.Pattern), "Dateien", _pattern,
            "Welche Dateien: *.pdf, mehrere mit Semikolon (Scan*.pdf; *.jpg). Leer: PDF, Bilder, Office-Dateien und Text.", _whereTab));
        _importSource.Children.Add(_fields.Add(nameof(ImportTaskSettings.AfterImport), "Nach dem Import", _afterImport,
            "Verschoben bleibt jede Datei im Ordner erhalten; gelöscht liegt sie nur noch in der Bibliothek.", _whereTab));
        _importSource.Children.Add(Ui.Card(new StackPanel { Children = { FormFields.SwitchRow("Unterordner einbeziehen", "Auch die Dateien in Unterordnern (nie „Importiert“ und versteckte Ordner).", _recursive, isLast: true) } },
            new Thickness(16, 4)));

        // Ablage (import)
        _importFiling.Children.Add(new TextBlock { Text = "Das bekommen alle Dokumente dieser Aufgabe im Eingang. Mit Korrespondent oder Typ macht MatPaper dazu keine Vorschläge mehr.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) }.Themed("MatText.Muted"));
        _importFiling.Children.Add(_fields.Add(nameof(ImportTaskSettings.Tags), "Tags", _tags, tab: _whatTab));
        _importFiling.Children.Add(FormFields.Pair(_fields.Add(nameof(ImportTaskSettings.Correspondent), "Korrespondent", _correspondent, tab: _whatTab),
            _fields.Add(nameof(ImportTaskSettings.DocumentType), "Dokumenttyp", _type, tab: _whatTab)));
        _importFiling.Children.Add(FormFields.Pair(_fields.Add(nameof(ImportTaskSettings.Project), "Projekt", _project, tab: _whatTab), new Panel()));

        // Ziel (export)
        var browseTarget = Browse("Ordner für die Kopien wählen", _target);
        _templateExample.Themed("MatText.Muted");
        _template.TextChanged += (_, _) => _templateExample.Text = TaskTexts.TemplateExample((_template.Text ?? "").Trim());
        var libraryTemplate = Ui.Button("restore", "Wie die Bibliothek");
        libraryTemplate.Click += (_, _) => _template.Text = LibraryOfForm()?.PathTemplate ?? Library.DefaultPathTemplate;
        _exportTarget.Children.Add(_fields.Add(nameof(ExportTaskSettings.TargetFolder), "Zielordner", new DockPanel { Children = { Ui.Docked(browseTarget, Dock.Right), _target } },
            "Ein Ordner außerhalb der Bibliothek: ein USB-Stick, die NAS, ein Ordner zum Teilen. Kopiert wird nur, was neu ist oder sich geändert hat.", _whereTab));
        _exportTarget.Children.Add(_fields.Add(nameof(ExportTaskSettings.PathTemplate), "Ablagevorlage", _template,
            "Wie die Kopien heißen. Platzhalter: " + string.Join(" ", Core.Files.PathTemplate.Tokens) + ". Leer: die Vorlage der Bibliothek.", _whereTab));
        _exportTarget.Children.Add(_templateExample);
        _exportTarget.Children.Add(new ActionBar { Margin = new Thickness(0, 8, 0, 12), Children = { libraryTemplate } });
        _exportTarget.Children.Add(Ui.Card(new StackPanel
        {
            Children =
            {
                FormFields.SwitchRow("Metadaten neben jede Kopie", "Die Datei .matpaper.json mit Titel, Datum, Korrespondent, Tags und Beträgen – der MatPaper-Server und MatPaper Desktop lesen sie.", _sidecar),
                FormFields.SwitchRow("Liste „dokumente.csv“", "Eine Tabelle aller Dokumente mit ihren Angaben im Zielordner (öffnet sich in Excel).", _csv, isLast: true),
            },
        }, new Thickness(16, 4)));

        // Auswahl (export)
        _selectionKind.SelectionChanged += (_, _) => ShowSelection();
        _savedSearchField = _fields.Add(nameof(ExportTaskSettings.Selection), "Gespeicherte Suche", _savedSearch, "Die Dokumente, die diese Suche gerade findet.", _whatTab);
        _ownSelection.Children.Add(FormFields.Pair(_fields.Add("Scope", "Umfang", _scope, tab: _whatTab), _fields.Add("Text", "Suchtext", _text, tab: _whatTab)));
        _ownSelection.Children.Add(FormFields.Pair(_fields.Add("FilterCorrespondent", "Korrespondent", _filterCorrespondent, tab: _whatTab),
            _fields.Add("FilterDocumentType", "Dokumenttyp", _filterType, tab: _whatTab)));
        _ownSelection.Children.Add(FormFields.Pair(_fields.Add("FilterTag", "Tag", _filterTag, tab: _whatTab), _fields.Add("FilterProject", "Projekt", _filterProject, tab: _whatTab)));
        _exportSelection.Children.Add(_fields.Add("SelectionKind", "Welche Dokumente", _selectionKind, tab: _whatTab));
        _exportSelection.Children.Add(_savedSearchField);
        _exportSelection.Children.Add(_ownSelection);

        _whereTab.Content = new StackPanel { Children = { _importSource, _exportTarget } };
        _whatTab.Content = new StackPanel { Children = { _importFiling, _exportSelection } };
        _historyTab.Content = _runs;
        _tabs.Items.Add(_generalTab);
        _tabs.Items.Add(_whereTab);
        _tabs.Items.Add(_whatTab);
        _tabs.Items.Add(_historyTab);

        _save.IsDefault = true;
        _save.Click += (_, _) =>
        {
            if (Save() is { } saved)
            {
                Closed?.Invoke(saved);
            }
        };
        _run.Click += async (_, _) => await RunAsync();
        _back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        _delete.Click += async (_, _) =>
        {
            if (!_isNew && await ConfirmDeleteAsync(this, _task))
            {
                try
                {
                    await TaskService.DeleteAsync(_task.Id);
                    Closed?.Invoke(null);
                }
                catch (BusinessException exception)
                {
                    _frame.Message.Show(exception.Message, InfoSeverity.Error);
                }
            }
        };
        var actions = new ActionBar { Children = { _save, _run, _back, _delete } };
        ActionBar.SetSeparated(_delete, true);
        _frame.Body = PageFrame.FormBody(_tabs, 860);
        _frame.SetFooter(actions);
        Content = _frame;
        Ui.WhileShown(this, () => TaskService.Changed += OnChanged, () => TaskService.Changed -= OnChanged, () => { });
    }

    /// <summary>Called with the saved task (null after deleting it).</summary>
    public Action<LibraryTask?>? Closed { get; set; }

    internal TextBox NameBox => _name;

    internal TextBox FolderBox => _folder;

    internal TextBox PatternBox => _pattern;

    internal TextBox TargetBox => _target;

    internal TextBox TemplateBox => _template;

    internal ComboBox ScheduleBox => _schedule;

    internal TextBox TimeBox => _time;

    internal TabControl Tabs => _tabs;

    internal Button SaveButton => _save;

    internal Button RunButton => _run;

    internal FormFields Fields => _fields;

    internal TaskRunsView Runs => _runs;

    internal static Task<bool> ConfirmDeleteAsync(Control owner, LibraryTask task) => ConfirmDialog.AskAsync(Ui.WindowOf(owner), $"„{task.Name}“ löschen?",
        task.Kind == LibraryTaskKind.Import
            ? "Die Aufgabe und ihr Verlauf gehen; der Ordner und die Dokumente der Bibliothek bleiben."
            : "Die Aufgabe und ihr Verlauf gehen; die Kopien im Zielordner bleiben.",
        "Löschen", isDestructive: true);

    /// <summary>The task of <paramref name="id"/>, or a new one of <paramref name="kind"/> for the open library.</summary>
    public void Load(Guid? id, LibraryTaskKind kind = LibraryTaskKind.Import)
    {
        _fields.Clear();
        _frame.Message.Hide();
        var existing = id is { } known ? TaskService.Find(known) : null;
        _isNew = existing is null;
        _task = existing ?? (kind == LibraryTaskKind.Import ? TaskService.NewImport() : TaskService.NewExport());
        var isImport = _task.Kind == LibraryTaskKind.Import;
        _frame.TitleText.Text = _isNew ? (isImport ? "Neue Import-Aufgabe" : "Neue Export-Aufgabe") : $"Aufgabe „{_task.Name}“";
        _frame.Subtitle = isImport
            ? "Neue Dateien eines Ordners kommen in den Eingang der Bibliothek – mit Tags und Namen, die du hier festlegst."
            : "Dokumente der Bibliothek als Kopie in einen Ordner – nach einer Vorlage benannt, mit Metadaten und einer Liste.";
        _whereTab.Header = isImport ? "Quelle" : "Ziel";
        _whatTab.Header = isImport ? "Ablage" : "Auswahl";
        _importSource.IsVisible = _importFiling.IsVisible = isImport;
        _exportTarget.IsVisible = _exportSelection.IsVisible = !isImport;
        _historyTab.IsVisible = !_isNew;

        _name.Text = _task.Name;
        FillLibraries(_task.LibraryId);
        _enabled.IsChecked = _task.IsEnabled;
        _schedule.ItemsSource = isImport ? ImportSchedules : ExportSchedules;
        _schedule.SelectedIndex = ScheduleIndex(_task);
        _minute.Value = _task.Schedule.Minute;
        _time.Text = _task.Schedule.Time.ToString("HH:mm", Formats.German);
        _day.SelectedIndex = ((int)_task.Schedule.Day + 6) % 7;

        var import = _task.Import ?? new ImportTaskSettings();
        _folder.Text = import.Folder;
        _pattern.Text = import.Pattern;
        _recursive.IsChecked = import.Recursive;
        _afterImport.SelectedIndex = (int)import.AfterImport;
        _tags.Tags = import.Tags;
        _correspondent.Value = import.Correspondent;
        _type.Value = import.DocumentType;
        _project.Value = import.Project;

        var export = _task.Export ?? new ExportTaskSettings();
        _target.Text = export.TargetFolder;
        _template.Text = export.PathTemplate;
        _templateExample.Text = TaskTexts.TemplateExample(export.PathTemplate);
        _sidecar.IsChecked = export.WithSidecar;
        _csv.IsChecked = export.WriteCsv;
        var selection = export.Selection;
        FillSearches(selection.SavedSearchId);
        _selectionKind.SelectedIndex = selection.SavedSearchId is null ? 0 : 1;
        _scope.SelectedIndex = (int)selection.Scope;
        _text.Text = selection.Text;
        Fill(_filterCorrespondent, CatalogKind.Correspondent, selection.Correspondent);
        Fill(_filterType, CatalogKind.DocumentType, selection.DocumentType);
        Fill(_filterTag, CatalogKind.Tag, selection.Tag);
        Fill(_filterProject, CatalogKind.Project, selection.Project);

        var locked = AccessPolicy.IsConfigurationLocked;
        _save.IsEnabled = _delete.IsEnabled = !locked;
        _delete.IsVisible = !_isNew;
        if (locked)
        {
            _frame.Message.Show("Von deiner Organisation festgelegt: Aufgaben können nicht geändert werden (Richtlinie LockConfiguration).", InfoSeverity.Info);
        }

        _tabs.SelectedIndex = 0;
        ShowSchedule();
        ShowSelection();
        ShowRuns();
    }

    /// <summary>Opens the tab "Verlauf" (the snapshot, after a run).</summary>
    internal void ShowHistory() => _tabs.SelectedItem = _historyTab;

    private static Control Spaced(Control control)
    {
        control.Margin = new Thickness(0, 0, 16, 0);
        return control;
    }

    private Button Browse(string title, TextBox box)
    {
        var browse = Ui.Button("folder-open", "Durchsuchen …");
        browse.Margin = new Thickness(8, 0, 0, 0);
        browse.Click += async (_, _) =>
        {
            if (await FolderPicker.PickAsync(this, title, box.Text) is { } folder)
            {
                box.Text = folder;
                if (string.IsNullOrWhiteSpace(_name.Text))
                {
                    _name.Text = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                }
            }
        };
        return browse;
    }

    private static int ScheduleIndex(LibraryTask task) => task.Kind == LibraryTaskKind.Import
        ? task.Schedule.Kind == ScheduleKind.Manual ? 1 : 0
        : task.Schedule.Kind switch { ScheduleKind.Hourly => 1, ScheduleKind.Daily => 2, ScheduleKind.Weekly => 3, _ => 0 };

    private ScheduleKind ChosenSchedule() => _task.Kind == LibraryTaskKind.Import
        ? _schedule.SelectedIndex == 1 ? ScheduleKind.Manual : ScheduleKind.Watch
        : _schedule.SelectedIndex switch { 1 => ScheduleKind.Hourly, 2 => ScheduleKind.Daily, 3 => ScheduleKind.Weekly, _ => ScheduleKind.Manual };

    private void ShowSchedule()
    {
        var kind = ChosenSchedule();
        _minuteField.IsVisible = kind == ScheduleKind.Hourly;
        _timeField.IsVisible = kind is ScheduleKind.Daily or ScheduleKind.Weekly;
        _dayField.IsVisible = kind == ScheduleKind.Weekly;
        var hint = kind == ScheduleKind.Watch
            ? $"MatPaper sieht alle {SettingsService.Get().WatchIntervalSeconds} Sekunden in den Ordner (Einstellungen › Bibliothek)."
            : kind == ScheduleKind.Manual ? "Nur wenn du „Jetzt ausführen“ wählst." : "War MatPaper zur Zeit aus, läuft die Aufgabe beim nächsten Start.";
        _fields.Find(nameof(LibraryTask.Schedule))!.Hint = hint;
    }

    private void ShowSelection()
    {
        var bySearch = _selectionKind.SelectedIndex == 1;
        _savedSearchField.IsVisible = bySearch;
        _ownSelection.IsVisible = !bySearch;
    }

    private void ShowRuns()
    {
        if (!_isNew)
        {
            _runs.Show(TaskService.Runs(_task.Id));
        }

        var running = !_isNew && TaskService.IsRunning(_task.Id);
        _run.Content = new IconLabel { Icon = running ? "stop" : "play", Text = running ? "Abbrechen" : "Jetzt ausführen" };
        _run.IsEnabled = running || TaskService.CanRun(_task with { LibraryId = SelectedLibraryId() });
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(ShowRuns);

    private void FillLibraries(Guid? chosen)
    {
        _libraryIds.Clear();
        var names = new List<string>();
        foreach (var library in LibraryService.List().OrderBy(library => library.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            _libraryIds.Add(library.Id);
            names.Add(library.Name);
        }

        _libraryIds.Add(null);
        names.Add("Jede geöffnete Bibliothek");
        _library.ItemsSource = names;
        _library.SelectedIndex = Math.Max(0, _libraryIds.IndexOf(chosen));
    }

    private Guid? SelectedLibraryId() => _library.SelectedIndex >= 0 && _library.SelectedIndex < _libraryIds.Count ? _libraryIds[_library.SelectedIndex] : null;

    private Library? LibraryOfForm() => SelectedLibraryId() is { } id ? LibraryService.Find(id) : LibraryService.Current;

    private void FillSearches(Guid? chosen)
    {
        _searchIds.Clear();
        var names = new List<string>();
        foreach (var search in SearchService.List())
        {
            _searchIds.Add(search.Id);
            names.Add(search.Name);
        }

        if (chosen is { } id && !_searchIds.Contains(id))
        {
            _searchIds.Add(id);
            names.Add("(nicht in der geöffneten Bibliothek)");
        }

        _savedSearch.ItemsSource = names;
        _savedSearch.SelectedIndex = chosen is { } wanted ? _searchIds.IndexOf(wanted) : names.Count > 0 ? 0 : -1;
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

    /// <summary>What the form says now as a task (null: a value the form itself cannot read, shown at its field).</summary>
    private LibraryTask? Read()
    {
        var kind = ChosenSchedule();
        var time = _task.Schedule.Time;
        if (kind is ScheduleKind.Daily or ScheduleKind.Weekly &&
            !TimeOnly.TryParseExact((_time.Text ?? "").Trim(), ["H:mm", "HH:mm", "H.mm", "HH.mm"], Formats.German, System.Globalization.DateTimeStyles.None, out time))
        {
            _fields.ShowError("Time", "Gib die Uhrzeit als SS:MM an, z. B. 02:00.");
            return null;
        }

        var schedule = new TaskSchedule
        {
            Kind = kind,
            Minute = (int)(_minute.Value ?? 0),
            Time = time,
            Day = (DayOfWeek)((Math.Max(0, _day.SelectedIndex) + 1) % 7),
        };
        var task = _task with
        {
            Name = _name.Text ?? "",
            LibraryId = SelectedLibraryId(),
            IsEnabled = _enabled.IsChecked == true,
            Schedule = schedule,
        };
        if (_task.Kind == LibraryTaskKind.Import)
        {
            return task with
            {
                Import = new ImportTaskSettings
                {
                    Folder = _folder.Text ?? "",
                    Pattern = _pattern.Text ?? "",
                    Recursive = _recursive.IsChecked == true,
                    AfterImport = (AfterImport)Math.Max(0, _afterImport.SelectedIndex),
                    Tags = _tags.Tags,
                    Correspondent = _correspondent.Value,
                    DocumentType = _type.Value,
                    Project = _project.Value,
                },
            };
        }

        var bySearch = _selectionKind.SelectedIndex == 1;
        if (bySearch && (_savedSearch.SelectedIndex < 0 || _savedSearch.SelectedIndex >= _searchIds.Count))
        {
            _fields.ShowError(nameof(ExportTaskSettings.Selection), "Wähle eine gespeicherte Suche – oder eine eigene Auswahl.");
            return null;
        }

        return task with
        {
            Export = new ExportTaskSettings
            {
                TargetFolder = _target.Text ?? "",
                PathTemplate = _template.Text ?? "",
                WithSidecar = _sidecar.IsChecked == true,
                WriteCsv = _csv.IsChecked == true,
                Selection = bySearch
                    ? new ExportSelection { SavedSearchId = _searchIds[_savedSearch.SelectedIndex] }
                    : new ExportSelection
                    {
                        Scope = (ExportScope)Math.Max(0, _scope.SelectedIndex),
                        Text = _text.Text ?? "",
                        Correspondent = Picked(_filterCorrespondent),
                        DocumentType = Picked(_filterType),
                        Tag = Picked(_filterTag),
                        Project = Picked(_filterProject),
                    },
            },
        };
    }

    /// <summary>Saves what the form says; the saved task, or null with the error at its field.</summary>
    private LibraryTask? Save()
    {
        _fields.Clear();
        _frame.Message.Hide();
        if (Read() is not { } task)
        {
            return null;
        }

        try
        {
            var saved = TaskService.Save(task);
            _task = saved;
            _isNew = false;
            return saved;
        }
        catch (BusinessException exception)
        {
            if (!_fields.ShowError(exception.Field, exception.Message))
            {
                _frame.Message.Show(exception.Message, InfoSeverity.Error);
            }

            return null;
        }
    }

    /// <summary>"Jetzt ausführen": saves what the form says (when it may), runs the task and shows its run in "Verlauf".</summary>
    private async Task RunAsync()
    {
        if (!_isNew && TaskService.IsRunning(_task.Id))
        {
            await TaskService.CancelAsync(_task.Id);
            return;
        }

        if (!AccessPolicy.IsConfigurationLocked)
        {
            if (Save() is null)
            {
                return;
            }
        }
        else if (_isNew)
        {
            return;
        }

        _frame.TitleText.Text = $"Aufgabe „{_task.Name}“";
        _delete.IsVisible = _historyTab.IsVisible = true;
        _frame.Message.Show($"„{_task.Name}“ läuft …", InfoSeverity.Info);
        var atField = false;
        try
        {
            var run = await TaskService.RunAsync(_task.Id);
            _frame.Message.Show(run.Summary, TaskTexts.Severity(run.State));
        }
        catch (BusinessException exception)
        {
            atField = _fields.ShowError(exception.Field, exception.Message);
            if (!atField)
            {
                _frame.Message.Show(exception.Message, InfoSeverity.Error);
            }
        }

        ShowRuns();
        if (!atField)
        {
            ShowHistory();
        }
    }
}

/// <summary>The words of the task pages: what a task does, its schedule, its last and next run, the result of an export.</summary>
internal static class TaskTexts
{
    public static string IconOf(LibraryTaskKind kind) => kind == LibraryTaskKind.Import ? "upload" : "export";

    /// <summary>What a task does in one line ("Import · C:\Scans (*.pdf) → Eingang · danach nach „Importiert“ · Tags Scan").</summary>
    public static string Describe(LibraryTask task)
    {
        var parts = new List<string>();
        if (task.Kind == LibraryTaskKind.Import && task.Import is { } import)
        {
            parts.Add($"Import aus {import.Folder}{(import.Recursive ? " mit Unterordnern" : "")}{(import.Pattern.Length > 0 ? $" ({import.Pattern})" : "")} → Eingang");
            parts.Add(import.AfterImport == AfterImport.Delete ? "danach löschen" : "danach nach „Importiert“");
            if (import.Tags.Count > 0)
            {
                parts.Add("Tags " + string.Join(", ", import.Tags));
            }

            parts.AddRange(new[] { import.Correspondent, import.DocumentType, import.Project }.OfType<string>());
        }
        else if (task.Export is { } export)
        {
            parts.Add($"Export: {Selection(export.Selection)} → {export.TargetFolder}");
            if (export.WithSidecar)
            {
                parts.Add("mit Metadaten");
            }

            if (export.WriteCsv)
            {
                parts.Add("mit CSV");
            }
        }

        if (task.LibraryId is null)
        {
            parts.Add("jede Bibliothek");
        }
        else if (task.LibraryId != LibraryService.Current?.Id)
        {
            parts.Add("Bibliothek " + (LibraryService.Find(task.LibraryId.Value)?.Name ?? "(entfernt)"));
        }

        return string.Join(" · ", parts);
    }

    /// <summary>Which documents an export takes, in words.</summary>
    public static string Selection(ExportSelection selection)
    {
        if (selection.SavedSearchId is { } id)
        {
            return SearchService.Find(id) is { } search ? $"Suche „{search.Name}“" : "eine gespeicherte Suche";
        }

        var parts = new List<string>
        {
            selection.Scope switch { ExportScope.Inbox => "Dokumente im Eingang", ExportScope.Reviewed => "übernommene Dokumente", _ => "alle Dokumente" },
        };
        if (selection.Text.Length > 0)
        {
            parts.Add($"„{selection.Text}“");
        }

        if (selection.Correspondent is { } correspondent)
        {
            parts.Add($"von {correspondent}");
        }

        parts.AddRange(new[] { selection.DocumentType, selection.Project }.OfType<string>());
        if (selection.Tag is { } tag)
        {
            parts.Add("#" + tag);
        }

        return string.Join(" ", parts);
    }

    public static string Schedule(TaskSchedule schedule) => schedule.Kind switch
    {
        ScheduleKind.Watch => $"Überwacht (alle {SettingsService.Get().WatchIntervalSeconds} s)",
        ScheduleKind.Hourly => $"Stündlich zur Minute {schedule.Minute}",
        ScheduleKind.Daily => $"Täglich um {schedule.Time.ToString("HH:mm", Formats.German)}",
        ScheduleKind.Weekly => $"{Formats.German.DateTimeFormat.GetDayName(schedule.Day)}s um {schedule.Time.ToString("HH:mm", Formats.German)}",
        _ => "Von Hand",
    };

    public static string NextRun(LibraryTask task)
    {
        if (!task.IsEnabled)
        {
            return "Ausgeschaltet";
        }

        if (task.Schedule.Kind == ScheduleKind.Manual)
        {
            return "Von Hand";
        }

        if (!TaskService.CanRun(task))
        {
            return "Wenn die Bibliothek offen ist";
        }

        if (task.Schedule.Kind == ScheduleKind.Watch)
        {
            return "Laufend";
        }

        return TaskService.NextRun(task) is { } next && next > Core.Infrastructure.AppClock.Now ? Formats.When(next) : "Gleich";
    }

    /// <summary>Why a task cannot run now (a tool tip).</summary>
    public static string WhyNot(LibraryTask task) => LibraryService.Current is null
        ? "Es ist keine Bibliothek geöffnet."
        : task.LibraryId is { } id && id != LibraryService.Current.Id
            ? $"Die Aufgabe gehört zur Bibliothek „{LibraryService.Find(id)?.Name ?? "?"}“."
            : "Diese Bibliothek darf hier nicht geändert werden.";

    public static Control LastRunCell(LibraryTask task)
    {
        if (TaskService.IsRunning(task.Id))
        {
            return new StatePill("Läuft …", "refresh", Tone.Accent);
        }

        if (TaskService.LastRun(task.Id) is not { } run)
        {
            return DataTable<LibraryTask>.TextCell("Noch nie", "Mat.TextMuted");
        }

        var pill = StatePill(run.State, Formats.When(run.Started));
        ToolTip.SetTip(pill, $"{StateName(run.State)}: {run.Summary}");
        return pill;
    }

    public static StatePill StatePill(TaskRunState state, string text) => state switch
    {
        TaskRunState.Success => new StatePill(text, "check-circle", Tone.Success),
        TaskRunState.Failed => new StatePill(text, "alert", Tone.Danger),
        TaskRunState.Cancelled => new StatePill(text, "x-circle", Tone.Muted),
        _ => new StatePill(text, "refresh", Tone.Accent),
    };

    public static string StateName(TaskRunState state) => state switch
    {
        TaskRunState.Success => "Erfolgreich",
        TaskRunState.Failed => "Fehler",
        TaskRunState.Cancelled => "Abgebrochen",
        _ => "Läuft",
    };

    public static InfoSeverity Severity(TaskRunState state) => state switch
    {
        TaskRunState.Success => InfoSeverity.Success,
        TaskRunState.Failed => InfoSeverity.Error,
        _ => InfoSeverity.Info,
    };

    /// <summary>"Beispiel: Stadtwerke/2026/…" for a template (empty: the library's), or what is wrong with it.</summary>
    public static string TemplateExample(string template)
    {
        var used = template.Length > 0 ? template : LibraryService.Current?.PathTemplate ?? Library.DefaultPathTemplate;
        if (Core.Files.PathTemplate.Problem(used) is { } problem)
        {
            return problem;
        }

        return "Beispiel: " + Core.Files.PathTemplate.Build(used, new DocumentMeta
        {
            Title = "Stromabrechnung", Correspondent = "Stadtwerke", DocumentType = "Rechnung", ArchiveSerialNumber = 117,
        }, new DateOnly(2026, 3, 14), "scan.pdf");
    }

    /// <summary>What an export did, in a sentence.</summary>
    public static string Describe(ExportResult result, string folder)
    {
        var parts = new List<string>
        {
            result.Total == 1 ? $"1 Dokument nach {folder} exportiert" : $"{Formats.Count(result.Total)} Dokumente nach {folder} exportiert",
        };
        var details = new List<string>();
        if (result.Copied > 0)
        {
            details.Add($"{result.Copied} kopiert");
        }

        if (result.Moved > 0)
        {
            details.Add($"{result.Moved} verschoben");
        }

        if (result.Updated > 0)
        {
            details.Add($"{result.Updated} mit neuen Metadaten");
        }

        if (result.Unchanged > 0)
        {
            details.Add($"{result.Unchanged} unverändert");
        }

        if (details.Count > 0)
        {
            parts[0] += $" ({string.Join(", ", details)})";
        }

        if (result.Failed.Count > 0)
        {
            parts.Add($"nicht exportiert: {string.Join("; ", result.Failed.Take(3))}");
        }

        return string.Join(" · ", parts) + ".";
    }
}
