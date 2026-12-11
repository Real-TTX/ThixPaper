using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MatDesktop;
using ThixPaper.Controls;
using ThixPaper.Core.Business;
using ThixPaper.Core.Models;
using ThixPaper.Dialogs;

namespace ThixPaper.Pages;

/// <summary>
/// "In MatPaper" on the page Aufgaben (a MatPaper library is open): MatPaper's own imports and exports, instance-wide, as System in MatPaper's browser – tabs
/// Import-Regeln (the groups with their rules), Export-Aufgaben, Verlauf and Verbindungen. Somebody who is no administrator of that MatPaper sees a short
/// note and "In MatPaper öffnen" instead. While a task waits or runs (<c>busy</c>) the lists ask again every few seconds.
/// </summary>
internal sealed class MatPaperTasksSection : Panel
{
    private readonly TasksPage _page;
    private readonly StackPanel _note = new() { Spacing = 12, MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBlock _noteText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _openWeb = Ui.Button("external", "In MatPaper öffnen");
    private readonly TabControl _tabs = new();
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(3) };
    private bool _loading;
    private bool _again;

    public MatPaperTasksSection(TasksPage page)
    {
        _page = page;
        Rules = new MatPaperRulesView(page);
        Exports = new MatPaperExportsView(page);
        Runs = new MatPaperRunsView(page);
        Connections = new MatPaperConnectionsView(page);
        _tabs.Items.Add(new TabItem { Header = "Import-Regeln", Content = Rules });
        _tabs.Items.Add(new TabItem { Header = "Export-Aufgaben", Content = Exports });
        _tabs.Items.Add(new TabItem { Header = "Verlauf", Content = Runs });
        _tabs.Items.Add(new TabItem { Header = "Verbindungen", Content = Connections });
        _tabs.IsVisible = false;
        _noteText.Themed("MatText.Muted");
        _openWeb.Click += (_, _) =>
        {
            if (MatPaperTaskService.WebPage() is { } url)
            {
                Ui.OpenExternal(url);
            }
        };
        _note.Children.Add(_noteText);
        _note.Children.Add(new ActionBar { Children = { _openWeb } });
        Children.Add(_note);
        Children.Add(_tabs);
        _poll.Tick += async (_, _) =>
        {
            if (Rules.HasBusy || Exports.HasBusy || Runs.HasRunning)
            {
                await ReloadAsync(quiet: true);
            }
        };
        AttachedToVisualTree += (_, _) => _poll.Start();
        DetachedFromVisualTree += (_, _) => _poll.Stop();
    }

    internal MatPaperRulesView Rules { get; }

    internal MatPaperExportsView Exports { get; }

    internal MatPaperRunsView Runs { get; }

    internal MatPaperConnectionsView Connections { get; }

    internal TabControl Tabs => _tabs;

    internal TextBlock NoteText => _noteText;

    /// <summary>Asks MatPaper again: whether the account may manage the tasks, then every list.</summary>
    public async Task ReloadAsync(bool quiet = false)
    {
        if (_loading)
        {
            _again |= !quiet; // asked again while a round runs (back from a form): one more round afterwards
            return;
        }

        _loading = true;
        try
        {
            if (!quiet)
            {
                _noteText.Text = "Frage den MatPaper-Server …";
            }

            var access = await MatPaperTaskService.GetAccessAsync(refresh: !quiet);
            _tabs.IsVisible = access.CanManage;
            _note.IsVisible = !access.CanManage;
            _openWeb.IsVisible = MatPaperTaskService.WebPage() is not null;
            if (!access.CanManage)
            {
                _noteText.Text = access.IsAdmin
                    ? "Dieser MatPaper-Server kennt die Aufgaben über die API noch nicht – er braucht ein Update. Bis dahin richtest du Import und Export dort im Browser ein."
                    : MatPaperTaskService.NoAdminMessage + $" Die Anmeldung dieses Computers gehört {(access.AccountName.Length > 0 ? access.AccountName : "einem Konto")}, das kein Administrator ist.";
                return;
            }

            await Task.WhenAll(Rules.ReloadAsync(), Exports.ReloadAsync(), Runs.ReloadAsync(), Connections.ReloadAsync());
        }
        catch (BusinessException exception)
        {
            _tabs.IsVisible = false;
            _note.IsVisible = true;
            _noteText.Text = exception.Message;
        }
        finally
        {
            _loading = false;
        }

        if (_again)
        {
            _again = false;
            await ReloadAsync();
        }
    }
}

/// <summary>A list of the section: toolbar above, table, actions and pager below; the entries come from MatPaper (asked again by <see cref="ReloadAsync"/>).</summary>
internal abstract class MatPaperListView<T> : DockPanel
    where T : class
{
    private readonly DockPanel _footer = new() { Margin = new Thickness(0, 14, 0, 0) };

    protected MatPaperListView(TasksPage page, string searchWatermark, string tableName, Func<T, string, bool> matches, Func<T, object> keyOf)
    {
        Page = page;
        List = new EntryList<T>(searchWatermark, tableName, () => Items, matches, keyOf);
        List.Toolbar.Margin = new Thickness(0, 2, 0, 14);
        List.Table.SelectionChanged += (_, _) => UpdateActions();
        _footer.Children.Add(Ui.Docked(List.Pager, Dock.Right));
        Children.Add(Ui.Docked(List.Toolbar, Dock.Top));
        Children.Add(Ui.Docked(_footer, Dock.Bottom));
    }

    protected TasksPage Page { get; }

    protected EntryList<T> List { get; }

    protected IReadOnlyList<T> Items { get; private set; } = [];

    internal DataTable<T> Table => List.Table;

    internal ListToolbar Toolbar => List.Toolbar;

    public async Task ReloadAsync()
    {
        try
        {
            Items = await LoadAsync();
        }
        catch (BusinessException exception)
        {
            Page.ShowMessage(exception.Message, InfoSeverity.Error);
        }

        List.Refresh();
        UpdateActions();
    }

    /// <summary>The actions below the table (from positive to negative; a delete button with a gap).</summary>
    protected void SetActions(ActionBar actions) => _footer.Children.Add(actions);

    /// <summary>The body between the table and the actions (the log of the history).</summary>
    protected void SetBody(Control table, Control? below = null)
    {
        if (below is not null)
        {
            Children.Add(Ui.Docked(below, Dock.Bottom));
        }

        Children.Add(table);
    }

    protected abstract Task<IReadOnlyList<T>> LoadAsync();

    protected abstract void UpdateActions();

    /// <summary>Runs an action of MatPaper and shows its message (or why not), then asks the list again.</summary>
    protected async Task ActAsync(Func<Task<string>> action)
    {
        try
        {
            var message = await action();
            if (message.Length > 0)
            {
                Page.ShowMessage(message, InfoSeverity.Success);
            }
        }
        catch (BusinessException exception)
        {
            Page.ShowMessage(exception.Message, InfoSeverity.Error);
        }

        await ReloadAsync();
    }
}

/// <summary>A line of the import list: a group (with its rules below it, indented) or a rule.</summary>
internal sealed record MatPaperImportRow(MatPaperImportGroup? Group, MatPaperImportRule? Rule)
{
    public string Key => Group is { } group ? $"group:{group.Id}" : $"rule:{Rule!.Id}";

    public string Name => Group?.Name ?? Rule!.Name;

    public bool Enabled => Group?.Enabled ?? Rule!.Enabled;

    public bool Busy => Group?.Busy ?? Rule!.Busy;

    // a group that never ran, or runs only on demand, has null here: never fall through to the rule a group line does not have
    public string? Cron => Group is { } group ? group.Cron : Rule!.Cron;

    public MatPaperRunInfo? LastRun => Group is { } group ? group.LastRun : Rule!.LastRun;

    public DateTimeOffset? NextRun => Group is { } group ? group.NextRun : Rule!.NextRun;

    public bool InGroup => Rule?.Group is not null;
}

/// <summary>Import-Regeln: the groups with their rules in running order, then the single rules.</summary>
internal sealed class MatPaperRulesView : MatPaperListView<MatPaperImportRow>
{
    private static readonly string[] Types = ["Alle Arten", "Ordner", "IMAP", "POP3", "Netzwerkfreigabe", "Gruppen"];
    private static readonly string[] TypeKeys = ["", "filesystem", "imap", "pop3", "smb", "group"];
    private readonly Button _run = Ui.Button("play", "Jetzt ausführen", "MatButton.Primary");
    private readonly Button _newRule = Ui.Button("plus", "Neue Regel");
    private readonly Button _newGroup = Ui.Button("layers", "Neue Gruppe");
    private readonly Button _edit = Ui.Button("edit", "Bearbeiten");
    private readonly Button _toggle = Ui.Button("power", "Ausschalten");
    private readonly Button _reset = Ui.Button("restore", "Neu beginnen");
    private readonly Button _delete = Ui.Button("trash", "Löschen", "MatButton.Danger");

    public MatPaperRulesView(TasksPage page)
        : base(page, "Regeln suchen", "Import-Regeln", (row, search) => EntryList<MatPaperImportRow>.Has(row.Name, search), row => row.Key)
    {
        var type = List.Toolbar.AddChoice("Art", Types, 170);
        var state = List.Toolbar.AddChoice("Zustand", ["Alle", "Eingeschaltet", "Ausgeschaltet", "Läuft oder wartet"], 170);
        List.Arrange = rows => rows.Where(row =>
            (type.SelectedIndex == 0 || (TypeKeys[type.SelectedIndex] == "group" ? row.Group is not null : row.Rule?.Type == TypeKeys[type.SelectedIndex])) &&
            state.SelectedIndex switch { 1 => row.Enabled, 2 => !row.Enabled, 3 => row.Busy, _ => true });
        List.Table
            .AddColumn("Regel", "4*", NameCell)
            .AddColumn("Zeitplan", "2*", row => DataTable<MatPaperImportRow>.TextCell(row.InGroup ? "Mit der Gruppe" : MatPaperTexts.Cron(row.Cron), "Mat.TextMuted"))
            .AddColumn("Letzter Lauf", "190", row => MatPaperTexts.LastRunCell(row.Busy, row.LastRun))
            .AddColumn("Nächster Lauf", "150", row => DataTable<MatPaperImportRow>.TextCell(MatPaperTexts.NextRun(row.Enabled, row.NextRun), "Mat.TextMuted"));
        List.Table.EmptyText = "Noch keine Import-Regel. Eine Regel holt Dokumente aus einem Ordner des Servers, einem Postfach oder einer Netzwerkfreigabe.";
        List.Table.ItemActivated += (_, row) => Edit(row);
        _run.Click += async (_, _) =>
        {
            if (List.Table.SelectedItem is not { } row)
            {
                return;
            }

            var (kind, id) = row.Group is { } group ? ("importgroup", group.Id) : ("import", row.Rule!.Id);
            await ActAsync(() => row.Busy
                ? MatPaperTaskService.CancelTaskAsync(kind, id)
                : row.Group is not null ? MatPaperTaskService.RunGroupAsync(id) : MatPaperTaskService.RunImportAsync(id));
        };
        _newRule.Click += (_, _) => Ui.MainOf(this)?.ShowMatPaperRuleForm(null, List.Table.SelectedItem?.Group?.Id ?? List.Table.SelectedItem?.Rule?.Group?.Id);
        _newGroup.Click += (_, _) => Ui.MainOf(this)?.ShowMatPaperGroupForm(null);
        _edit.Click += (_, _) =>
        {
            if (List.Table.SelectedItem is { } row)
            {
                Edit(row);
            }
        };
        _toggle.Click += async (_, _) =>
        {
            if (List.Table.SelectedItem is { } row)
            {
                await ActAsync(async () =>
                {
                    if (row.Group is { } group)
                    {
                        await MatPaperTaskService.SetGroupEnabledAsync(group.Id, !group.Enabled);
                    }
                    else
                    {
                        await MatPaperTaskService.SetImportEnabledAsync(row.Rule!.Id, !row.Rule.Enabled);
                    }

                    return row.Enabled ? $"„{row.Name}“ ist ausgeschaltet." : $"„{row.Name}“ ist eingeschaltet.";
                });
            }
        };
        _reset.Click += async (_, _) =>
        {
            if (List.Table.SelectedItem is { } row && await ConfirmDialog.AskAsync(Ui.WindowOf(this), $"„{row.Name}“ neu beginnen?",
                    "Die Regel vergisst, wo sie stehen geblieben ist, und kann Dokumente, die seither gelöscht wurden, noch einmal holen.", "Neu beginnen"))
            {
                await ActAsync(() => row.Group is { } group ? MatPaperTaskService.ResetGroupAsync(group.Id) : MatPaperTaskService.ResetImportAsync(row.Rule!.Id));
            }
        };
        _delete.Click += async (_, _) =>
        {
            if (List.Table.SelectedItem is { } row && await ConfirmDialog.AskAsync(Ui.WindowOf(this), $"„{row.Name}“ löschen?",
                    row.Group is not null ? "Die Gruppe geht; ihre Regeln bleiben als einzelne Regeln." : "Die Regel geht auf dem MatPaper-Server; die Dokumente, die sie geholt hat, bleiben.", "Löschen", isDestructive: true))
            {
                await ActAsync(async () =>
                {
                    if (row.Group is { } group)
                    {
                        await MatPaperTaskService.DeleteGroupAsync(group.Id);
                    }
                    else
                    {
                        await MatPaperTaskService.DeleteImportAsync(row.Rule!.Id);
                    }

                    return $"„{row.Name}“ ist gelöscht.";
                });
            }
        };
        ActionBar.SetSeparated(_delete, true);
        SetActions(new ActionBar { Children = { _run, _newRule, _newGroup, _edit, _toggle, _reset, _delete } });
        SetBody(List.Table);
    }

    public bool HasBusy => Items.Any(row => row.Busy);

    internal Button RunButton => _run;

    internal Button NewRuleButton => _newRule;

    protected override async Task<IReadOnlyList<MatPaperImportRow>> LoadAsync()
    {
        var rules = MatPaperTaskService.ListImportsAsync();
        var groups = MatPaperTaskService.ListGroupsAsync();
        await Task.WhenAll(rules, groups);
        var rows = new List<MatPaperImportRow>();
        foreach (var group in groups.Result.OrderBy(group => group.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            rows.Add(new MatPaperImportRow(group, null));
            rows.AddRange(rules.Result.Where(rule => rule.Group?.Id == group.Id).OrderBy(rule => rule.Priority).Select(rule => new MatPaperImportRow(null, rule)));
        }

        rows.AddRange(rules.Result.Where(rule => rule.Group is null || groups.Result.All(group => group.Id != rule.Group.Id))
            .OrderBy(rule => rule.Name, StringComparer.CurrentCultureIgnoreCase).Select(rule => new MatPaperImportRow(null, rule)));
        return rows;
    }

    protected override void UpdateActions()
    {
        var chosen = List.Table.SelectedItem;
        _run.Content = new IconLabel { Icon = chosen?.Busy == true ? "stop" : "play", Text = chosen?.Busy == true ? "Abbrechen" : "Jetzt ausführen" };
        _run.IsEnabled = _edit.IsEnabled = _toggle.IsEnabled = _reset.IsEnabled = _delete.IsEnabled = chosen is not null;
        _toggle.Content = new IconLabel { Icon = "power", Text = chosen is { Enabled: false } ? "Einschalten" : "Ausschalten" };
        _reset.IsEnabled = chosen is not null && !chosen.Busy;
    }

    private void Edit(MatPaperImportRow row)
    {
        if (row.Group is { } group)
        {
            Ui.MainOf(this)?.ShowMatPaperGroupForm(group.Id);
        }
        else
        {
            Ui.MainOf(this)?.ShowMatPaperRuleForm(row.Rule!.Id, null);
        }
    }

    private Control NameCell(MatPaperImportRow row)
    {
        var tile = Ui.IconTile(row.Group is not null ? "layers" : MatPaperTexts.RuleIcon(row.Rule!.Type), 34, 17);
        tile.Margin = new Thickness(row.InGroup ? 28 : 0, 0, 12, 0);
        var name = new TextBlock { Text = row.Name + (row.Enabled ? "" : " (aus)"), FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis };
        if (!row.Enabled)
        {
            name.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        }

        var line = row.Group is { } group
            ? $"Gruppe · {(group.Rules.Count == 1 ? "1 Regel" : $"{group.Rules.Count} Regeln")}" +
              (group.Source is { } source ? $" · gemeinsame Quelle: {MatPaperTexts.RuleType(source.Type)}{(source.Connection is { } connection ? " " + connection.Name : "")}{(source.Path is { Length: > 0 } path ? " " + path : "")}" : "")
            : $"{MatPaperTexts.RuleType(row.Rule!.Type)}{(row.Rule.Group is { } inGroup ? $" · {row.Rule.Priority + 1}. in „{inGroup.Name}“" : "")}";
        var detail = new TextBlock { Text = line, FontSize = MatTokens.Type.FsXs, TextTrimming = TextTrimming.CharacterEllipsis }.Themed("MatText.Muted");
        return new DockPanel { Children = { Ui.Docked(tile, Dock.Left), new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, detail } } } };
    }
}

/// <summary>Export-Aufgaben: backups of MatPaper and exports into a storage location.</summary>
internal sealed class MatPaperExportsView : MatPaperListView<MatPaperExportTask>
{
    private readonly Button _run = Ui.Button("play", "Jetzt ausführen", "MatButton.Primary");
    private readonly Button _newBackup = Ui.Button("archive", "Neue Sicherung");
    private readonly Button _newExport = Ui.Button("export", "Neuer Export");
    private readonly Button _edit = Ui.Button("edit", "Bearbeiten");
    private readonly Button _toggle = Ui.Button("power", "Ausschalten");
    private readonly Button _delete = Ui.Button("trash", "Löschen", "MatButton.Danger");

    public MatPaperExportsView(TasksPage page)
        : base(page, "Aufgaben suchen", "Export-Aufgaben", (task, search) => EntryList<MatPaperExportTask>.Has(task.Name, search), task => task.Id)
    {
        var type = List.Toolbar.AddChoice("Art", ["Alle Arten", "Sicherungen", "Exporte"], 170);
        var state = List.Toolbar.AddChoice("Zustand", ["Alle", "Eingeschaltet", "Ausgeschaltet"], 160);
        List.Arrange = tasks => tasks.Where(task =>
            (type.SelectedIndex == 0 || (type.SelectedIndex == 1) == (task.Type == "backup")) &&
            state.SelectedIndex switch { 1 => task.Enabled, 2 => !task.Enabled, _ => true });
        List.Table
            .AddColumn("Aufgabe", "4*", NameCell)
            .AddColumn("Zeitplan", "2*", task => DataTable<MatPaperExportTask>.TextCell(MatPaperTexts.Cron(task.Cron), "Mat.TextMuted"))
            .AddColumn("Letzter Lauf", "190", task => MatPaperTexts.LastRunCell(task.Busy, task.LastRun))
            .AddColumn("Nächster Lauf", "150", task => DataTable<MatPaperExportTask>.TextCell(MatPaperTexts.NextRun(task.Enabled, task.NextRun), "Mat.TextMuted"));
        List.Table.EmptyText = "Noch keine Export-Aufgabe. Eine Sicherung schreibt der MatPaper-Server in einen seiner Ordner, ein Export kopiert Dokumente in einen Speicherort.";
        List.Table.ItemActivated += (_, task) => Ui.MainOf(this)?.ShowMatPaperExportForm(task.Id, task.Type);
        _run.Click += async (_, _) =>
        {
            if (List.Table.SelectedItem is { } task)
            {
                await ActAsync(() => task.Busy ? MatPaperTaskService.CancelTaskAsync("export", task.Id) : MatPaperTaskService.RunExportAsync(task.Id));
            }
        };
        _newBackup.Click += (_, _) => Ui.MainOf(this)?.ShowMatPaperExportForm(null, "backup");
        _newExport.Click += (_, _) => Ui.MainOf(this)?.ShowMatPaperExportForm(null, "export");
        _edit.Click += (_, _) =>
        {
            if (List.Table.SelectedItem is { } task)
            {
                Ui.MainOf(this)?.ShowMatPaperExportForm(task.Id, task.Type);
            }
        };
        _toggle.Click += async (_, _) =>
        {
            if (List.Table.SelectedItem is { } task)
            {
                await ActAsync(async () =>
                {
                    await MatPaperTaskService.SetExportEnabledAsync(task.Id, !task.Enabled);
                    return task.Enabled ? $"„{task.Name}“ ist ausgeschaltet." : $"„{task.Name}“ ist eingeschaltet.";
                });
            }
        };
        _delete.Click += async (_, _) =>
        {
            if (List.Table.SelectedItem is { } task && await ConfirmDialog.AskAsync(Ui.WindowOf(this), $"„{task.Name}“ löschen?",
                    "Die Aufgabe geht auf dem MatPaper-Server; was sie schon geschrieben hat, bleibt.", "Löschen", isDestructive: true))
            {
                await ActAsync(async () =>
                {
                    await MatPaperTaskService.DeleteExportAsync(task.Id);
                    return $"„{task.Name}“ ist gelöscht.";
                });
            }
        };
        ActionBar.SetSeparated(_delete, true);
        SetActions(new ActionBar { Children = { _run, _newBackup, _newExport, _edit, _toggle, _delete } });
        SetBody(List.Table);
    }

    public bool HasBusy => Items.Any(task => task.Busy);

    protected override async Task<IReadOnlyList<MatPaperExportTask>> LoadAsync() =>
        [.. (await MatPaperTaskService.ListExportsAsync()).OrderBy(task => task.Name, StringComparer.CurrentCultureIgnoreCase)];

    protected override void UpdateActions()
    {
        var chosen = List.Table.SelectedItem;
        _run.Content = new IconLabel { Icon = chosen?.Busy == true ? "stop" : "play", Text = chosen?.Busy == true ? "Abbrechen" : "Jetzt ausführen" };
        _run.IsEnabled = _edit.IsEnabled = _toggle.IsEnabled = _delete.IsEnabled = chosen is not null;
        _toggle.Content = new IconLabel { Icon = "power", Text = chosen is { Enabled: false } ? "Einschalten" : "Ausschalten" };
    }

    private static Control NameCell(MatPaperExportTask task)
    {
        var tile = Ui.IconTile(task.Type == "backup" ? "archive" : "export", 34, 17);
        tile.Margin = new Thickness(0, 0, 12, 0);
        var name = new TextBlock { Text = task.Name + (task.Enabled ? "" : " (aus)"), FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis };
        var line = new TextBlock { Text = task.Type == "backup" ? "Sicherung des MatPaper-Servers" : "Export in einen Speicherort", FontSize = MatTokens.Type.FsXs }.Themed("MatText.Muted");
        return new DockPanel { Children = { Ui.Docked(tile, Dock.Left), new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, line } } } };
    }
}

/// <summary>Verlauf: the task history of MatPaper (imports, groups, exports, searches of storage locations), filtered, with the log of the chosen run.</summary>
internal sealed class MatPaperRunsView : MatPaperListView<MatPaperTaskRun>
{
    private static readonly string[] KindKeys = ["", "import", "importgroup", "export", "scan", "align"];
    private static readonly string[] StateKeys = ["", "running", "success", "failed", "cancelled"];
    private readonly Button _cancel = Ui.Button("stop", "Abbrechen");
    private readonly Button _refresh = Ui.Button("refresh", "Aktualisieren", "MatButton.Primary");
    private readonly SelectableTextBlock _log = new() { TextWrapping = TextWrapping.Wrap, FontSize = MatTokens.Type.FsSm };
    private readonly TextBlock _logTitle = new() { FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 14, 0, 8) };
    private long? _logOf;

    public MatPaperRunsView(TasksPage page)
        : base(page, "Aufgabe suchen", "Verlauf", (run, search) => EntryList<MatPaperTaskRun>.Has(run.TaskName, search), run => run.Id)
    {
        var kind = List.Toolbar.AddChoice("Art", ["Alle Arten", "Import-Regeln", "Gruppen", "Exporte", "Speicherorte durchsuchen", "Ausrichten"], 200);
        var state = List.Toolbar.AddChoice("Zustand", ["Alle", "Läuft", "Erfolgreich", "Fehler", "Abgebrochen"], 160);
        List.Arrange = runs => runs.Where(run => (kind.SelectedIndex == 0 || run.Kind == KindKeys[kind.SelectedIndex]) && (state.SelectedIndex == 0 || run.State == StateKeys[state.SelectedIndex]));
        List.Table
            .AddColumn("Gestartet", "150", run => DataTable<MatPaperTaskRun>.TextCell(Formats.When(run.StartedAt)))
            .AddColumn("Aufgabe", "3*", run =>
            {
                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                text.Children.Add(new TextBlock { Text = run.TaskName, FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis });
                text.Children.Add(new TextBlock { Text = MatPaperTexts.RunKind(run.Kind), FontSize = MatTokens.Type.FsXs }.Themed("MatText.Muted"));
                return text;
            })
            .AddColumn("Zustand", "150", run => MatPaperTexts.StatePill(run.State, MatPaperTexts.StateName(run.State)))
            .AddColumn("Dauer", "100", run => DataTable<MatPaperTaskRun>.TextCell(run.DurationSeconds is { } seconds ? Formats.Duration(TimeSpan.FromSeconds(seconds)) : "–", "Mat.TextMuted"))
            .AddColumn("Dokumente", "100", run => DataTable<MatPaperTaskRun>.TextCell(Formats.Count(run.ItemsProcessed)), alignRight: true);
        List.Table.EmptyText = "Noch kein Lauf.";
        List.Table.SelectionChanged += async (_, _) => await ShowLogAsync();
        _cancel.Click += async (_, _) =>
        {
            if (List.Table.SelectedItem is { State: "running" } run)
            {
                await ActAsync(() => MatPaperTaskService.CancelRunAsync(run.Id));
            }
        };
        _refresh.Click += async (_, _) => await ReloadAsync();
        _log.Use(TextBlock.FontFamilyProperty, "Mat.Mono");
        AutomationProperties.SetName(_log, "Protokoll des Laufs");
        var logPart = new StackPanel { Children = { _logTitle, Ui.Card(new ScrollViewer { Content = _log, Height = 150 }, new Thickness(14, 12)) } };
        SetActions(new ActionBar { Children = { _refresh, _cancel } });
        SetBody(List.Table, logPart);
    }

    public bool HasRunning => Items.Any(run => run.State == "running");

    internal string LogText => _log.Text ?? "";

    protected override async Task<IReadOnlyList<MatPaperTaskRun>> LoadAsync() => (await MatPaperTaskService.ListRunsAsync(pageSize: 300)).Items;

    protected override void UpdateActions() => _cancel.IsEnabled = List.Table.SelectedItem is { State: "running" };

    private async Task ShowLogAsync()
    {
        if (List.Table.SelectedItem is not { } run)
        {
            _logTitle.Text = "Protokoll";
            _log.Text = "Wähle einen Lauf.";
            _logOf = null;
            return;
        }

        if (_logOf == run.Id && run.State != "running")
        {
            return;
        }

        _logOf = run.Id;
        _logTitle.Text = $"Protokoll: {run.TaskName}, {Formats.When(run.StartedAt)}";
        try
        {
            var full = await MatPaperTaskService.GetRunAsync(run.Id);
            if (_logOf == run.Id)
            {
                _log.Text = string.IsNullOrWhiteSpace(full.Log) ? "(kein Protokoll)" : full.Log;
            }
        }
        catch (BusinessException exception)
        {
            _log.Text = exception.Message;
        }
    }
}

/// <summary>Verbindungen: the saved SMB shares, mailboxes and cloud drives of MatPaper (secrets are never shown, only whether there is one).</summary>
internal sealed class MatPaperConnectionsView : MatPaperListView<MatPaperConnection>
{
    private static readonly string[] KindKeys = ["", "imap", "pop3", "smb", "googledrive", "onedrive"];
    private readonly Button _add = Ui.Button("plus", "Neue Verbindung", "MatButton.Primary");
    private readonly Button _edit = Ui.Button("edit", "Bearbeiten");
    private readonly Button _connect = Ui.Button("globe", "Im Browser verbinden");
    private readonly Button _delete = Ui.Button("trash", "Löschen", "MatButton.Danger");

    public MatPaperConnectionsView(TasksPage page)
        : base(page, "Verbindungen suchen", "Verbindungen",
            (connection, search) => EntryList<MatPaperConnection>.Has(connection.Name, search) || EntryList<MatPaperConnection>.Has(connection.Username, search), connection => connection.Id)
    {
        var kind = List.Toolbar.AddChoice("Art", ["Alle Arten", "IMAP", "POP3", "Netzwerkfreigabe", "Google Drive", "OneDrive"], 180);
        List.Arrange = connections => connections.Where(connection => kind.SelectedIndex == 0 || connection.Kind == KindKeys[kind.SelectedIndex]);
        List.Table
            .AddColumn("Verbindung", "3*", NameCell)
            .AddColumn("Konto", "3*", connection => DataTable<MatPaperConnection>.TextCell(MatPaperTexts.Account(connection), "Mat.TextMuted"))
            .AddColumn("Anmeldung", "220", MatPaperTexts.SignInPill);
        List.Table.EmptyText = "Noch keine Verbindung. Eine Verbindung merkt sich ein Postfach, eine Freigabe oder ein Cloud-Laufwerk für mehrere Regeln.";
        List.Table.ItemActivated += (_, connection) => Ui.MainOf(this)?.ShowMatPaperConnectionForm(connection.Id, connection.Kind);
        _add.Click += (_, _) => Ui.MainOf(this)?.ShowMatPaperConnectionForm(null, "imap");
        _edit.Click += (_, _) =>
        {
            if (List.Table.SelectedItem is { } connection)
            {
                Ui.MainOf(this)?.ShowMatPaperConnectionForm(connection.Id, connection.Kind);
            }
        };
        _connect.Click += (_, _) =>
        {
            if (List.Table.SelectedItem is { ConnectUrl: { } url })
            {
                Ui.OpenExternal(url);
            }
        };
        _delete.Click += async (_, _) =>
        {
            if (List.Table.SelectedItem is { } connection && await ConfirmDialog.AskAsync(Ui.WindowOf(this), $"„{connection.Name}“ löschen?",
                    "Die Verbindung geht auf dem MatPaper-Server mit ihrem gespeicherten Passwort oder Zugang. Regeln, die sie nutzen, brauchen dann eine andere.", "Löschen", isDestructive: true))
            {
                await ActAsync(async () =>
                {
                    await MatPaperTaskService.DeleteConnectionAsync(connection.Id);
                    return $"„{connection.Name}“ ist gelöscht.";
                });
            }
        };
        ActionBar.SetSeparated(_delete, true);
        SetActions(new ActionBar { Children = { _add, _edit, _connect, _delete } });
        SetBody(List.Table);
    }

    protected override async Task<IReadOnlyList<MatPaperConnection>> LoadAsync() =>
        [.. (await MatPaperTaskService.ListConnectionsAsync()).OrderBy(connection => connection.Name, StringComparer.CurrentCultureIgnoreCase)];

    protected override void UpdateActions()
    {
        var chosen = List.Table.SelectedItem;
        _edit.IsEnabled = _delete.IsEnabled = chosen is not null;
        _connect.IsVisible = chosen is { AuthMode: "oauth2" };
        _connect.IsEnabled = chosen?.ConnectUrl is not null;
    }

    private static Control NameCell(MatPaperConnection connection)
    {
        var tile = Ui.IconTile(MatPaperTexts.ConnectionIcon(connection.Kind), 34, 17);
        tile.Margin = new Thickness(0, 0, 12, 0);
        var name = new TextBlock { Text = connection.Name, FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis };
        var line = new TextBlock { Text = MatPaperTexts.ConnectionKind(connection.Kind), FontSize = MatTokens.Type.FsXs }.Themed("MatText.Muted");
        return new DockPanel { Children = { Ui.Docked(tile, Dock.Left), new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, line } } } };
    }
}

/// <summary>The words and pills of MatPaper's tasks.</summary>
internal static class MatPaperTexts
{
    public static string RuleType(string type) => type switch
    {
        "imap" => "IMAP-Postfach",
        "pop3" => "POP3-Postfach",
        "smb" => "Netzwerkfreigabe",
        _ => "Ordner des Servers",
    };

    public static string RuleIcon(string type) => type switch
    {
        "imap" or "pop3" => "mail",
        "smb" => "network",
        _ => "folder",
    };

    public static string ConnectionKind(string kind) => kind switch
    {
        "imap" => "IMAP-Postfach",
        "pop3" => "POP3-Postfach",
        "smb" => "Netzwerkfreigabe (SMB)",
        "googledrive" => "Google Drive",
        "onedrive" => "OneDrive",
        _ => kind,
    };

    public static string ConnectionIcon(string kind) => kind switch
    {
        "imap" or "pop3" => "mail",
        "smb" => "network",
        _ => "cloud",
    };

    public static string Account(MatPaperConnection connection)
    {
        var parts = new[] { connection.Username, connection.Host, connection.Share }.Where(part => !string.IsNullOrWhiteSpace(part));
        return string.Join(" · ", parts);
    }

    public static Control SignInPill(MatPaperConnection connection) => connection.AuthMode == "oauth2"
        ? connection.IsOAuthConnected ? new StatePill("Verbunden", "check-circle", Tone.Success) : new StatePill("Nicht verbunden", "alert", Tone.Warning)
        : connection.HasPassword ? new StatePill("Passwort gespeichert", "key", Tone.Success) : new StatePill("Kein Passwort", "alert", Tone.Warning);

    public static string RunKind(string kind) => kind switch
    {
        "import" => "Import-Regel",
        "importgroup" => "Import-Gruppe",
        "export" => "Export-Aufgabe",
        "scan" => "Speicherort durchsuchen",
        "align" => "Speicherort ausrichten",
        _ => kind,
    };

    public static string StateName(string state) => state switch
    {
        "success" => "Erfolgreich",
        "failed" => "Fehler",
        "cancelled" => "Abgebrochen",
        "running" => "Läuft",
        _ => state,
    };

    public static StatePill StatePill(string state, string text) => state switch
    {
        "success" => new StatePill(text, "check-circle", Tone.Success),
        "failed" => new StatePill(text, "alert", Tone.Danger),
        "cancelled" => new StatePill(text, "x-circle", Tone.Muted),
        _ => new StatePill(text, "refresh", Tone.Accent),
    };

    public static Control LastRunCell(bool busy, MatPaperRunInfo? run)
    {
        if (busy)
        {
            return new StatePill(run?.State == "running" ? "Läuft …" : "Wartet …", "refresh", Tone.Accent);
        }

        if (run is null)
        {
            return DataTable<object>.TextCell("Noch nie", "Mat.TextMuted");
        }

        var pill = StatePill(run.State, Formats.When(run.StartedAt));
        ToolTip.SetTip(pill, $"{StateName(run.State)} · {Formats.Count(run.ItemsProcessed)} Dokumente");
        return pill;
    }

    public static string Cron(string? cron) => MatPaperTaskService.DescribeCron(cron);

    public static string NextRun(bool enabled, DateTimeOffset? next) => !enabled ? "Ausgeschaltet" : next is { } at ? Formats.When(at) : "Von Hand";
}
