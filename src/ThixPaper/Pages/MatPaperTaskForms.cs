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
/// The frame of a MatPaper form: tabs, the message line, Speichern (+ the form's own buttons), Zurück, gap, Löschen. It loads what the form chooses from
/// (<see cref="MatPaperTaskChoices"/>) and shows MatPaper's refusals at their fields – several at once, as MatPaper names them.
/// </summary>
public abstract class MatPaperForm : UserControl
{
    private readonly ActionBar _actions = new();

    protected MatPaperForm(string title)
    {
        Frame = new PageFrame(title);
        SaveButton.IsDefault = true;
        SaveButton.Click += async (_, _) => await SaveAsync();
        BackButton.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        DeleteButton.Click += async (_, _) => await DeleteAsync();
        _actions.Children.Add(SaveButton);
        _actions.Children.Add(BackButton);
        ActionBar.SetSeparated(DeleteButton, true);
        _actions.Children.Add(DeleteButton);
        Frame.Body = PageFrame.FormBody(Tabs, 900);
        Frame.SetFooter(_actions);
        Content = Frame;
    }

    /// <summary>Called with a sentence for the list after saving or deleting.</summary>
    public Action<string>? Done { get; set; }

    /// <summary>The load of the form now (tests wait for it).</summary>
    internal Task Loading { get; private set; } = Task.CompletedTask;

    internal PageFrame Frame { get; }

    internal FormFields Fields { get; } = new();

    internal TabControl Tabs { get; } = new();

    internal Button SaveButton { get; } = Ui.Button("save", "Speichern", "MatButton.Primary");

    internal Button BackButton { get; } = Ui.Button("back", "Zurück");

    internal Button DeleteButton { get; } = Ui.Button("trash", "Löschen", "MatButton.Danger");

    protected MatPaperTaskChoices Choices { get; private set; } = new();

    /// <summary>Starts loading the entry (null: a new one).</summary>
    public void Start(long? id, string? kind = null, long? groupId = null)
    {
        Fields.Clear();
        Frame.Message.Hide();
        Tabs.SelectedIndex = 0;
        Loading = LoadAllAsync(id, kind, groupId);
    }

    /// <summary>A button of the form's own right after Speichern ("Jetzt ausführen").</summary>
    protected void AddAction(Button button) => _actions.Children.Insert(1, button);

    protected abstract Task LoadAsync(long? id, string? kind, long? groupId);

    protected abstract Task SaveAsync();

    protected abstract Task DeleteAsync();

    /// <summary>MatPaper's refusal at its fields (else in the message line).</summary>
    protected void ShowError(BusinessException exception)
    {
        if (exception.Errors.Count > 0 && Fields.ShowErrors(exception.Errors))
        {
            return;
        }

        if (!Fields.ShowError(exception.Field, exception.Message))
        {
            Frame.Message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    /// <summary>Runs a call of MatPaper; a refusal is shown, false then.</summary>
    protected async Task<bool> TryAsync(Func<Task> work)
    {
        try
        {
            await work();
            return true;
        }
        catch (BusinessException exception)
        {
            ShowError(exception);
            return false;
        }
    }

    protected Task<bool> ConfirmAsync(string title, string text) => ConfirmDialog.AskAsync(Ui.WindowOf(this), title, text, "Löschen", isDestructive: true);

    /// <summary>A labelled field on a tab, registered under MatPaper's name of it (<c>mail.host</c>) and under any further names (<paramref name="aliases"/>).</summary>
    protected MatFormField Field(string name, string label, Control content, TabItem tab, string? hint = null, params string[] aliases)
    {
        var field = Fields.Add(name, label, content, hint, tab);
        foreach (var alias in aliases)
        {
            Fields.Register(alias, field, tab);
        }

        return field;
    }

    protected static StackPanel Panel(params Control[] children)
    {
        var panel = new StackPanel { Spacing = 4 };
        foreach (var child in children)
        {
            panel.Children.Add(child);
        }

        return panel;
    }

    protected static Border Switches(params MatSettingRow[] rows)
    {
        var panel = new StackPanel();
        foreach (var row in rows)
        {
            panel.Children.Add(row);
        }

        if (rows.Length > 0)
        {
            rows[^1].BorderThickness = new Thickness(0);
        }

        return Ui.Card(panel, new Thickness(16, 4));
    }

    protected static TextBlock Note(string text = "") => new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) }.Themed("MatText.Muted");

    protected Button BrowseButton(Func<Task> pick)
    {
        var button = Ui.Button("folder-open", "Durchsuchen …");
        button.Margin = new Thickness(8, 0, 0, 0);
        button.Click += async (_, _) => await pick();
        return button;
    }

    protected static DockPanel WithButton(Control box, Button button) => new() { Children = { Ui.Docked(button, Dock.Right), box } };

    protected static string? Text(TextBox box) => string.IsNullOrWhiteSpace(box.Text) ? null : box.Text.Trim();

    private async Task LoadAllAsync(long? id, string? kind, long? groupId)
    {
        try
        {
            Choices = await MatPaperTaskService.GetChoicesAsync();
            await LoadAsync(id, kind, groupId);
        }
        catch (BusinessException exception)
        {
            Frame.Message.Show(exception.Message, InfoSeverity.Error);
        }
    }
}

/// <summary>The runs of a MatPaper task with the log of the chosen one, and (for a rule or group) the documents it brought in.</summary>
internal sealed class MatPaperHistoryView : StackPanel
{
    private readonly DataTable<MatPaperTaskRun> _runs = new("Läufe") { Height = 210 };
    private readonly SelectableTextBlock _log = new() { TextWrapping = TextWrapping.Wrap, FontSize = MatTokens.Type.FsSm };
    private readonly DataTable<MatPaperImportedDocument> _documents = new("Geholte Dokumente") { Height = 170 };
    private readonly TextBlock _documentsTitle = FormFields.Section("Geholte Dokumente");

    public MatPaperHistoryView()
    {
        _runs
            .AddColumn("Gestartet", "150", run => DataTable<MatPaperTaskRun>.TextCell(Formats.When(run.StartedAt)))
            .AddColumn("Zustand", "150", run => MatPaperTexts.StatePill(run.State, MatPaperTexts.StateName(run.State)))
            .AddColumn("Dauer", "100", run => DataTable<MatPaperTaskRun>.TextCell(run.DurationSeconds is { } seconds ? Formats.Duration(TimeSpan.FromSeconds(seconds)) : "–", "Mat.TextMuted"))
            .AddColumn("Dokumente", "100", run => DataTable<MatPaperTaskRun>.TextCell(Formats.Count(run.ItemsProcessed)), alignRight: true)
            .AddColumn("Art", "2*", run => DataTable<MatPaperTaskRun>.TextCell(MatPaperTexts.RunKind(run.Kind), "Mat.TextMuted"));
        _runs.EmptyText = "Noch kein Lauf.";
        _runs.SelectionChanged += async (_, _) => await ShowLogAsync();
        _documents
            .AddColumn("Dokument", "3*", document => DataTable<MatPaperImportedDocument>.TextCell(document.Title, isStrong: true))
            .AddColumn("Geholt", "160", document => DataTable<MatPaperImportedDocument>.TextCell(Formats.When(document.Added), "Mat.TextMuted"));
        _documents.EmptyText = "Noch kein Dokument.";
        _log.Use(TextBlock.FontFamilyProperty, "Mat.Mono");
        AutomationProperties.SetName(_log, "Protokoll des Laufs");
        Children.Add(_runs);
        Children.Add(FormFields.Section("Protokoll"));
        Children.Add(Ui.Card(new ScrollViewer { Content = _log, MaxHeight = 200 }, new Thickness(14, 12)));
        Children.Add(_documentsTitle);
        Children.Add(_documents);
    }

    internal DataTable<MatPaperTaskRun> Table => _runs;

    internal string LogText => _log.Text ?? "";

    public async Task ShowAsync(Func<Task<IReadOnlyList<MatPaperTaskRun>>> runs, Func<Task<MatPaperImportedDocuments>>? documents)
    {
        _documentsTitle.IsVisible = _documents.IsVisible = documents is not null;
        try
        {
            _runs.SetItems(await runs(), run => run.Id);
            if (documents is not null)
            {
                var brought = await documents();
                _documentsTitle.Text = $"Geholte Dokumente ({Formats.Count(brought.Total)})";
                _documents.SetItems(brought.Items, document => document.Id, selectFirst: false);
            }
        }
        catch (BusinessException exception)
        {
            _log.Text = exception.Message;
        }
    }

    private async Task ShowLogAsync()
    {
        if (_runs.SelectedItem is not { } run)
        {
            _log.Text = "";
            return;
        }

        try
        {
            var full = await MatPaperTaskService.GetRunAsync(run.Id);
            _log.Text = string.IsNullOrWhiteSpace(full.Log) ? "(kein Protokoll)" : full.Log;
        }
        catch (BusinessException exception)
        {
            _log.Text = exception.Message;
        }
    }
}

/// <summary>
/// An import rule of MatPaper in tabs: Allgemein (name, kind, on/off, group, schedule), Quelle (the folder of the server, the mailbox or the share – a saved
/// connection or its own server –, Durchsuchen, Verbindung testen), Auswahl (the pattern or the mail filters, the period, at most per run, Vorschau), Danach
/// (what happens to a file or mail), Ablage (storage location, names, tags, owner, common area, past the inbox) and Verlauf.
/// </summary>
public sealed class MatPaperRuleForm : MatPaperForm
{
    private static readonly string[] TypeKeys = ["filesystem", "imap", "pop3", "smb"];
    private static readonly string[] LookbackKeys = ["all", "days", "date"];
    private static readonly string[] FilterWhereKeys = ["auto", "server", "local"];
    private static readonly string[] FileActionKeys = ["none", "delete", "move"];
    private static readonly string[] MailActionKeys = ["none", "move", "delete"];
    private static readonly int[] Windows = [200, 500, 1000, 2000, 5000];

    private readonly TabItem _general = new() { Header = "Allgemein" };
    private readonly TabItem _source = new() { Header = "Quelle" };
    private readonly TabItem _selection = new() { Header = "Auswahl" };
    private readonly TabItem _after = new() { Header = "Danach" };
    private readonly TabItem _filing = new() { Header = "Ablage" };
    private readonly TabItem _history = new() { Header = "Verlauf" };

    private readonly TextBox _name = new();
    private readonly ComboBox _type = new() { MinWidth = 260, ItemsSource = new[] { "Ordner des Servers", "IMAP-Postfach", "POP3-Postfach", "Netzwerkfreigabe (SMB)" } };
    private readonly ToggleSwitch _enabled = new();
    private readonly RefBox _group = new("Gruppe");
    private readonly CronBox _cron = new();
    private readonly MatFormField _cronField;
    private readonly TextBlock _groupScheduleNote = Note();

    private readonly TextBlock _groupSourceNote = Note();
    private readonly StackPanel _fileSource;
    private readonly StackPanel _mailSource;
    private readonly StackPanel _smbSource;
    private readonly TextBox _sourcePath = new() { Watermark = "/import/scanner" };
    private readonly RefBox _mailConnection = new("Verbindung des Postfachs", 280);
    private readonly StackPanel _mailServer;
    private readonly TextBox _mailHost = new() { Watermark = "imap.example.com" };
    private readonly NumericUpDown _mailPort = new() { Minimum = 1, Maximum = 65535, FormatString = "0", Width = 140 };
    private readonly ToggleSwitch _mailSsl = new();
    private readonly TextBox _mailUser = new();
    private readonly TextBox _mailPassword = new() { PasswordChar = '●' };
    private readonly TextBox _mailFolder = new() { Watermark = "INBOX" };
    private readonly MatFormField _mailFolderField;
    private readonly RefBox _smbConnection = new("Verbindung der Freigabe", 280);
    private readonly StackPanel _smbServer;
    private readonly TextBox _smbHost = new() { Watermark = "nas.local" };
    private readonly TextBox _smbDomain = new();
    private readonly TextBox _smbUser = new();
    private readonly TextBox _smbPassword = new() { PasswordChar = '●' };
    private readonly TextBox _smbShare = new() { Watermark = "Scans" };
    private readonly TextBox _smbPath = new() { Watermark = "Eingang" };
    private readonly Button _test = Ui.Button("plug", "Verbindung testen");
    private readonly TextBlock _testResult = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };

    private readonly StackPanel _fileFilter;
    private readonly StackPanel _mailFilter;
    private readonly TextBox _pattern = new() { Watermark = "*" };
    private readonly ToggleSwitch _recursive = new();
    private readonly ToggleSwitch _onlyUnread = new();
    private readonly MatSettingRow _onlyUnreadRow;
    private readonly TextBox _fromFilter = new() { Watermark = "rechnung@, billing@" };
    private readonly TextBox _toFilter = new();
    private readonly TextBox _subjectFilter = new();
    private readonly TextBox _senderRegex = new();
    private readonly TextBox _subjectRegex = new();
    private readonly ComboBox _filterWhere = new() { MinWidth = 220, ItemsSource = new[] { "Wie es am besten geht", "Auf dem Server", "Auf dem MatPaper-Server" } };
    private readonly TextBox _extensions = new() { Watermark = ".pdf,.png,.jpg" };
    private readonly ToggleSwitch _bodyAsPdf = new();
    private readonly ComboBox _lookback = new() { MinWidth = 220, ItemsSource = new[] { "Alles", "Die letzten Tage", "Ab einem Datum" } };
    private readonly NumericUpDown _lookbackDays = new() { Minimum = 1, Maximum = 36500, FormatString = "0", Width = 140 };
    private readonly DateBox _lookbackDate = new("Ab dem Datum");
    private readonly MatFormField _lookbackDaysField;
    private readonly MatFormField _lookbackDateField;
    private readonly NumericUpDown _maxPerRun = new() { Minimum = 0, Maximum = 100000, FormatString = "0", Width = 140 };
    private readonly ComboBox _window = new() { MinWidth = 160, ItemsSource = new[] { "Neueste 200", "Neueste 500", "Neueste 1.000", "Neueste 2.000", "Neueste 5.000" }, SelectedIndex = 1 };
    private readonly Button _preview = Ui.Button("eye", "Vorschau");
    private readonly TextBlock _previewResult = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
    private readonly DataTable<MatPaperPreviewItem> _previewTable = new("Vorschau") { Height = 200, IsVisible = false };

    private readonly StackPanel _fileAfter;
    private readonly StackPanel _mailAfter;
    private readonly ComboBox _fileAction = new() { MinWidth = 240, ItemsSource = new[] { "Liegen lassen", "Löschen", "Verschieben" } };
    private readonly TextBox _moveToPath = new();
    private readonly MatFormField _moveToPathField;
    private readonly ToggleSwitch _markSeen = new();
    private readonly ToggleSwitch _flag = new();
    private readonly MatSettingRow _flagRow;
    private readonly ComboBox _mailAction = new() { MinWidth = 240, ItemsSource = new[] { "Im Postfach lassen", "In einen Ordner verschieben", "Löschen" } };
    private readonly TextBox _moveToFolder = new() { Watermark = "Erledigt" };
    private readonly MatFormField _moveToFolderField;

    private readonly TextBlock _groupFilingNote = Note();
    private readonly RefBox _location = new("Speicherort");
    private readonly RefBox _correspondent = new("Korrespondent");
    private readonly RefBox _documentType = new("Dokumenttyp");
    private readonly RefBox _project = new("Projekt");
    private readonly TagChecks _tags = new("Tags");
    private readonly RefBox _owner = new("Besitzer");
    private readonly ToggleSwitch _isCommon = new();
    private readonly ToggleSwitch _skipInbox = new();
    private readonly Border _filingSwitches;

    private readonly MatPaperHistoryView _runs = new();
    private readonly Button _runNow = Ui.Button("play", "Jetzt ausführen");
    private MatPaperImportRule _rule = new();

    public MatPaperRuleForm()
        : base("Neue Import-Regel")
    {
        AutomationProperties.SetName(_name, "Name");
        AutomationProperties.SetName(_type, "Art");
        AutomationProperties.SetName(_sourcePath, "Ordner des Servers");
        AutomationProperties.SetName(_mailHost, "Server");
        AutomationProperties.SetName(_mailUser, "Benutzername");
        AutomationProperties.SetName(_mailPassword, "Passwort");
        AutomationProperties.SetName(_mailFolder, "Ordner im Postfach");
        AutomationProperties.SetName(_smbHost, "Server");
        AutomationProperties.SetName(_smbShare, "Freigabe");
        AutomationProperties.SetName(_smbPath, "Pfad");
        AutomationProperties.SetName(_pattern, "Dateien");
        AutomationProperties.SetName(_lookback, "Zeitraum");
        AutomationProperties.SetName(_window, "Umfang der Vorschau");
        _type.SelectionChanged += (_, _) => ShowKind();
        _group.SelectionChanged += (_, _) => ShowKind();
        _mailConnection.SelectionChanged += (_, _) => ShowKind();
        _smbConnection.SelectionChanged += (_, _) => ShowKind();
        _lookback.SelectionChanged += (_, _) => ShowKind();
        _fileAction.SelectionChanged += (_, _) => ShowKind();
        _mailAction.SelectionChanged += (_, _) => ShowKind();

        // Allgemein
        _cronField = Field("cron", "Zeitplan", _cron, _general, "Die fünf Cron-Felder (Minute, Stunde, Tag, Monat, Wochentag). Leer: nur von Hand.");
        _general.Content = Panel(
            Field("name", "Name", _name, _general, "So heißt die Regel auf dem MatPaper-Server, z. B. „Rechnungen Postfach“."),
            FormFields.Pair(Field("type", "Art", _type, _general), Field("groupId", "Gruppe", _group, _general, "Eine Gruppe teilt Ziel und Zeitplan; ihre Regeln laufen der Reihe nach.")),
            _cronField,
            _groupScheduleNote,
            Switches(FormFields.SwitchRow("Eingeschaltet", "Aus: Die Regel läuft nur, wenn du „Jetzt ausführen“ wählst.", _enabled)));

        // Quelle
        _fileSource = Panel(Field("filesystem.sourcePath", "Ordner des Servers", WithButton(_sourcePath, BrowseButton(() => BrowseAsync("local-folders", _sourcePath, "Ordner des Servers wählen"))), _source,
            "Ein Ordner, den der MatPaper-Server bei sich sieht (ein Scanner speichert hinein)."));
        _mailServer = Panel(
            FormFields.Pair(Field("mail.host", "Server", _mailHost, _source), Field("mail.port", "Port", _mailPort, _source)),
            FormFields.Pair(Field("mail.username", "Benutzername", _mailUser, _source), Field("mail.password", "Passwort", _mailPassword, _source, "Bleibt auf dem MatPaper-Server; leer lassen behält das gespeicherte.")),
            Switches(FormFields.SwitchRow("Verschlüsselt (SSL/TLS)", null, _mailSsl)));
        _mailFolderField = Field("mail.folder", "Ordner im Postfach", WithButton(_mailFolder, BrowseButton(() => BrowseAsync("mail-folders", _mailFolder, "Ordner des Postfachs wählen"))), _source);
        _mailSource = Panel(Field("mail.connectionId", "Verbindung", _mailConnection, _source, "Eine gespeicherte Verbindung (Verbindungen) – oder eigene Angaben."), _mailServer, _mailFolderField);
        _smbServer = Panel(
            FormFields.Pair(Field("smb.host", "Server", _smbHost, _source), Field("smb.domain", "Domäne", _smbDomain, _source)),
            FormFields.Pair(Field("smb.username", "Benutzername", _smbUser, _source), Field("smb.password", "Passwort", _smbPassword, _source, "Bleibt auf dem MatPaper-Server; leer lassen behält das gespeicherte.")));
        _smbSource = Panel(
            Field("smb.connectionId", "Verbindung", _smbConnection, _source, "Eine gespeicherte Verbindung (Verbindungen) – oder eigene Angaben."),
            _smbServer,
            FormFields.Pair(
                Field("smb.share", "Freigabe", WithButton(_smbShare, BrowseButton(() => BrowseAsync("smb-shares", _smbShare, "Freigabe wählen"))), _source),
                Field("smb.path", "Pfad in der Freigabe", WithButton(_smbPath, BrowseButton(() => BrowseAsync("smb-folders", _smbPath, "Ordner der Freigabe wählen"))), _source)));
        _test.Click += async (_, _) => await TestAsync();
        _testResult.Themed("MatText.Muted");
        _source.Content = Panel(_groupSourceNote, _fileSource, _mailSource, _smbSource,
            new DockPanel { Margin = new Thickness(0, 10, 0, 0), Children = { Ui.Docked(_test, Dock.Left), _testResult } });

        // Auswahl
        _onlyUnreadRow = FormFields.SwitchRow("Nur ungelesene Mails", null, _onlyUnread);
        _fileFilter = Panel(
            Field("filesystem.pattern", "Dateien", _pattern, _selection, "Ein Muster wie *.pdf; * nimmt alles.", "smb.pattern"),
            Switches(FormFields.SwitchRow("Unterordner einbeziehen", null, _recursive)));
        _mailFilter = Panel(
            FormFields.Pair(Field("mail.fromFilter", "Absender enthält", _fromFilter, _selection, "Mehrere mit Komma; eins genügt."), Field("mail.toFilter", "Empfänger enthält", _toFilter, _selection)),
            FormFields.Pair(Field("mail.subjectFilter", "Betreff enthält", _subjectFilter, _selection), Field("mail.filterWhere", "Filtern", _filterWhere, _selection)),
            FormFields.Pair(Field("mail.senderRegex", "Absender (regulärer Ausdruck)", _senderRegex, _selection), Field("mail.subjectRegex", "Betreff (regulärer Ausdruck)", _subjectRegex, _selection)),
            Field("mail.attachmentExtensions", "Anhänge", _extensions, _selection, "Welche Anhänge der MatPaper-Server nimmt (Endungen mit Komma)."),
            Switches(_onlyUnreadRow, FormFields.SwitchRow("Mailtext als PDF", "Auch der Text der Mail kommt als Dokument.", _bodyAsPdf)));
        _lookbackDaysField = Field("lookbackDays", "Tage", _lookbackDays, _selection);
        _lookbackDateField = Field("lookbackDate", "Ab dem Datum", _lookbackDate, _selection);
        _preview.Click += async (_, _) => await PreviewAsync();
        _previewResult.Themed("MatText.Muted");
        _previewTable
            .AddColumn("Was", "3*", item => DataTable<MatPaperPreviewItem>.TextCell(item.Title, isStrong: true))
            .AddColumn("Von", "2*", item => DataTable<MatPaperPreviewItem>.TextCell(item.Detail ?? "", "Mat.TextMuted"))
            .AddColumn("Datum", "140", item => DataTable<MatPaperPreviewItem>.TextCell(item.Date is { } date ? Formats.When(date) : "–", "Mat.TextMuted"))
            .AddColumn("Datei", "2*", item => DataTable<MatPaperPreviewItem>.TextCell(item.Extra ?? "", "Mat.TextMuted"));
        _previewTable.EmptyText = "Nichts, was die Regel jetzt holen würde.";
        _selection.Content = Panel(_fileFilter, _mailFilter,
            FormFields.Section("Zeitraum"),
            FormFields.Pair(Field("lookbackMode", "Was die Regel holt", _lookback, _selection), new WrapPanel { Children = { _lookbackDaysField, _lookbackDateField } }),
            Field("maxPerRun", "Höchstens pro Lauf", _maxPerRun, _selection, "0: ohne Grenze. Der nächste Lauf macht weiter."),
            FormFields.Section("Vorschau"),
            Note("Was die Regel mit diesen Angaben jetzt holen würde – es ändert nichts."),
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Field("window", "Durchsuchen", _window, _selection), _preview } },
            _previewResult, _previewTable);

        // Danach
        _flagRow = FormFields.SwitchRow("Mit Stern markieren", null, _flag);
        _moveToPathField = Field("filesystem.moveToPath", "Verschieben nach", _moveToPath, _after, "Ein Ordner auf dem Server bzw. in der Freigabe.", "smb.moveToPath");
        _fileAfter = Panel(Field("filesystem.postAction", "Mit der Datei", _fileAction, _after, null, "smb.postAction"), _moveToPathField);
        _moveToFolderField = Field("mail.moveToFolder", "In den Ordner", WithButton(_moveToFolder, BrowseButton(() => BrowseAsync("mail-folders", _moveToFolder, "Ordner des Postfachs wählen"))), _after);
        _mailAfter = Panel(Field("mail.postAction", "Mit der Mail", _mailAction, _after), _moveToFolderField,
            Switches(FormFields.SwitchRow("Als gelesen markieren", null, _markSeen), _flagRow));
        _after.Content = Panel(Note("Was nach dem Import mit der Datei oder Mail geschieht."), _fileAfter, _mailAfter);

        // Ablage
        _filingSwitches = Switches(
            FormFields.SwitchRow("Gemeinsamer Bereich", "Die Dokumente gehören allen, nicht nur dem Besitzer.", _isCommon),
            FormFields.SwitchRow("Am Eingang vorbei", "Gleich ins Archiv ablegen (braucht einen Speicherort).", _skipInbox));
        _filing.Content = Panel(
            _groupFilingNote,
            FormFields.Pair(Field("storageLocationId", "Speicherort", _location, _filing), Field("ownerUserId", "Besitzer", _owner, _filing, "In wessen Eingang die Dokumente kommen.")),
            FormFields.Pair(Field("correspondentId", "Korrespondent", _correspondent, _filing), Field("documentTypeId", "Dokumenttyp", _documentType, _filing)),
            FormFields.Pair(Field("projectId", "Projekt", _project, _filing), new Panel()),
            Field("tags", "Tags", _tags, _filing),
            _filingSwitches);

        // Verlauf
        _history.Content = _runs;
        Tabs.Items.Add(_general);
        Tabs.Items.Add(_source);
        Tabs.Items.Add(_selection);
        Tabs.Items.Add(_after);
        Tabs.Items.Add(_filing);
        Tabs.Items.Add(_history);
        _runNow.Click += async (_, _) =>
        {
            if (_rule.Id > 0 && await TryAsync(async () => Frame.Message.Show(await MatPaperTaskService.RunImportAsync(_rule.Id), InfoSeverity.Success)))
            {
                await _runs.ShowAsync(() => MatPaperTaskService.ImportRunsAsync(_rule.Id), () => MatPaperTaskService.ImportDocumentsAsync(_rule.Id));
            }
        };
        AddAction(_runNow);
    }

    internal TextBox NameBox => _name;

    internal ComboBox TypeBox => _type;

    internal TextBox SourcePathBox => _sourcePath;

    internal TextBox MailHostBox => _mailHost;

    internal TextBox MailUserBox => _mailUser;

    internal RefBox MailConnectionBox => _mailConnection;

    internal Button TestButton => _test;

    internal TextBlock TestResult => _testResult;

    internal Button PreviewButton => _preview;

    internal DataTable<MatPaperPreviewItem> PreviewTable => _previewTable;

    internal MatPaperHistoryView Runs => _runs;

    internal CronBox CronBox => _cron;

    protected override async Task LoadAsync(long? id, string? kind, long? groupId)
    {
        _rule = id is { } known ? await MatPaperTaskService.GetImportAsync(known) : new MatPaperImportRule { Group = groupId is { } inGroup ? new MatPaperRef(inGroup) : null };
        var rule = _rule;
        var isNew = rule.Id == 0;
        Frame.TitleText.Text = isNew ? "Neue Import-Regel" : $"Import-Regel „{rule.Name}“";
        Frame.Subtitle = isNew ? "Eine Regel holt Dokumente aus einem Ordner des Servers, einem Postfach oder einer Netzwerkfreigabe auf dem MatPaper-Server." : $"{MatPaperTexts.RuleType(rule.Type)} · {rule.DocumentCount} Dokumente geholt";
        _name.Text = rule.Name;
        _type.SelectedIndex = Math.Max(0, Array.IndexOf(TypeKeys, rule.Type));
        _enabled.IsChecked = rule.Enabled;
        _group.Fill(Choices.Groups.Select(group => new MatPaperRef(group.Id, group.Name)), rule.Group, "Keine Gruppe");
        _cron.Show(rule.Cron, rule.Group is null ? rule.NextRun : null);

        var folder = rule.Filesystem ?? new MatPaperFilesystemSource();
        var mail = rule.Mail ?? new MatPaperMailSource();
        var smb = rule.Smb ?? new MatPaperSmbSource();
        _sourcePath.Text = folder.SourcePath;
        _mailConnection.Fill(Choices.Connections.Where(connection => connection.Kind is "imap" or "pop3").Select(connection => new MatPaperRef(connection.Id, connection.Name)), mail.Connection, "Eigene Angaben");
        _mailHost.Text = mail.Host;
        _mailPort.Value = mail.Port;
        _mailSsl.IsChecked = mail.UseSsl;
        _mailUser.Text = mail.Username;
        _mailPassword.Text = "";
        _mailPassword.Watermark = mail.HasPassword ? "gespeichert – leer lassen, um es zu behalten" : "";
        _mailFolder.Text = mail.Folder;
        _smbConnection.Fill(Choices.Connections.Where(connection => connection.Kind == "smb").Select(connection => new MatPaperRef(connection.Id, connection.Name)), smb.Connection, "Eigene Angaben");
        _smbHost.Text = smb.Host;
        _smbDomain.Text = smb.Domain;
        _smbUser.Text = smb.Username;
        _smbPassword.Text = "";
        _smbPassword.Watermark = smb.HasPassword ? "gespeichert – leer lassen, um es zu behalten" : "";
        _smbShare.Text = smb.Share;
        _smbPath.Text = smb.Path;
        _testResult.Text = "";

        var isSmb = rule.Type == "smb";
        _pattern.Text = isSmb ? smb.Pattern : folder.Pattern;
        _recursive.IsChecked = isSmb ? smb.Recursive : folder.Recursive;
        _onlyUnread.IsChecked = mail.OnlyUnread;
        _fromFilter.Text = mail.FromFilter;
        _toFilter.Text = mail.ToFilter;
        _subjectFilter.Text = mail.SubjectFilter;
        _senderRegex.Text = mail.SenderRegex;
        _subjectRegex.Text = mail.SubjectRegex;
        _filterWhere.SelectedIndex = Math.Max(0, Array.IndexOf(FilterWhereKeys, mail.FilterWhere));
        _extensions.Text = mail.AttachmentExtensions;
        _bodyAsPdf.IsChecked = mail.ImportBodyAsPdf;
        _lookback.SelectedIndex = Math.Max(0, Array.IndexOf(LookbackKeys, rule.LookbackMode));
        _lookbackDays.Value = rule.LookbackDays;
        _lookbackDate.Value = rule.LookbackDate;
        _maxPerRun.Value = rule.MaxPerRun;
        _previewResult.Text = "";
        _previewTable.IsVisible = false;

        _fileAction.SelectedIndex = Math.Max(0, Array.IndexOf(FileActionKeys, isSmb ? smb.PostAction : folder.PostAction));
        _moveToPath.Text = isSmb ? smb.MoveToPath : folder.MoveToPath;
        _markSeen.IsChecked = mail.MarkSeen;
        _flag.IsChecked = mail.Flag;
        _mailAction.SelectedIndex = Math.Max(0, Array.IndexOf(MailActionKeys, mail.PostAction));
        _moveToFolder.Text = mail.MoveToFolder;

        _location.Fill(Choices.StorageLocations.Select(location => new MatPaperRef(location.Id, location.Name)), rule.StorageLocation, "Standard-Speicherort");
        _correspondent.Fill(Choices.Correspondents, rule.Correspondent);
        _documentType.Fill(Choices.DocumentTypes, rule.DocumentType);
        _project.Fill(Choices.Projects, rule.Project);
        _tags.Fill(Choices.Tags, rule.Tags);
        _owner.Fill(Choices.Users, rule.Owner, "Wer die Regel angelegt hat");
        _isCommon.IsChecked = rule.IsCommon;
        _skipInbox.IsChecked = rule.SkipInbox;

        _history.IsVisible = !isNew;
        DeleteButton.IsVisible = _runNow.IsVisible = !isNew;
        ShowKind();
        if (!isNew)
        {
            await _runs.ShowAsync(() => MatPaperTaskService.ImportRunsAsync(rule.Id), () => MatPaperTaskService.ImportDocumentsAsync(rule.Id));
        }
    }

    protected override async Task SaveAsync()
    {
        Fields.Clear();
        Frame.Message.Hide();
        if (Read() is not { } rule)
        {
            return;
        }

        MatPaperImportRule? saved = null;
        if (await TryAsync(async () => saved = await MatPaperTaskService.SaveImportAsync(rule)))
        {
            Done?.Invoke($"„{saved!.Name}“ ist auf dem MatPaper-Server gespeichert.");
        }
    }

    protected override async Task DeleteAsync()
    {
        if (_rule.Id > 0 && await ConfirmAsync($"„{_rule.Name}“ löschen?", "Die Regel geht auf dem MatPaper-Server; die Dokumente, die sie geholt hat, bleiben.") &&
            await TryAsync(() => MatPaperTaskService.DeleteImportAsync(_rule.Id)))
        {
            Done?.Invoke($"„{_rule.Name}“ ist gelöscht.");
        }
    }

    private string Type => TypeKeys[Math.Max(0, _type.SelectedIndex)];

    private MatPaperImportGroup? Group => _group.Value is { } chosen ? Choices.Groups.FirstOrDefault(group => group.Id == chosen.Id) : null;

    private void ShowKind()
    {
        var type = Type;
        var group = Group;
        var groupSource = group?.Source is not null;
        _cronField.IsVisible = group is null;
        _groupScheduleNote.IsVisible = group is not null;
        _groupScheduleNote.Text = group is null ? "" : $"Die Regel läuft mit der Gruppe „{group.Name}“ ({MatPaperTaskService.DescribeCron(group.Cron)}).";
        _groupSourceNote.IsVisible = groupSource;
        _groupSourceNote.Text = groupSource ? $"Die Gruppe „{group!.Name}“ gibt die Quelle vor ({MatPaperTexts.RuleType(group.Source!.Type)}{(group.Source.Connection is { } connection ? ", " + connection.Name : "")})." : "";
        _fileSource.IsVisible = !groupSource && type == "filesystem";
        _mailSource.IsVisible = !groupSource && type is "imap" or "pop3";
        _smbSource.IsVisible = !groupSource && type == "smb";
        _mailServer.IsVisible = _mailConnection.Value is null;
        _smbServer.IsVisible = _smbConnection.Value is null;
        _mailFolderField.IsVisible = type == "imap";
        _test.IsVisible = type != "filesystem";
        _fileFilter.IsVisible = type is "filesystem" or "smb";
        _mailFilter.IsVisible = type is "imap" or "pop3";
        _onlyUnreadRow.IsVisible = _flagRow.IsVisible = type == "imap";
        _lookbackDaysField.IsVisible = _lookback.SelectedIndex == 1;
        _lookbackDateField.IsVisible = _lookback.SelectedIndex == 2;
        _fileAfter.IsVisible = type is "filesystem" or "smb";
        _mailAfter.IsVisible = type is "imap" or "pop3";
        _moveToPathField.IsVisible = _fileAction.SelectedIndex == 2;
        _moveToFolderField.IsVisible = _mailAction.SelectedIndex == 1;
        _groupFilingNote.IsVisible = group is not null;
        _groupFilingNote.Text = group is null ? "" : $"Was hier leer bleibt (Speicherort, Besitzer, Projekt), gibt die Gruppe „{group.Name}“ vor; ihre Tags kommen dazu.";
        _filingSwitches.IsVisible = group is null;
    }

    /// <summary>What the form says as a rule (null: a value the form cannot read, shown at its field).</summary>
    private MatPaperImportRule? Read()
    {
        if (!_lookbackDate.TryValue(out var lookbackDate))
        {
            Fields.ShowError("lookbackDate", "Gib das Datum als TT.MM.JJJJ an.");
            return null;
        }

        var type = Type;
        var fileAction = FileActionKeys[Math.Max(0, _fileAction.SelectedIndex)];
        return _rule with
        {
            Name = (_name.Text ?? "").Trim(),
            Type = type,
            Enabled = _enabled.IsChecked == true,
            Group = _group.Value,
            Cron = _cron.Cron,
            StorageLocation = _location.Value,
            Correspondent = _correspondent.Value,
            DocumentType = _documentType.Value,
            Project = _project.Value,
            Tags = _tags.Value,
            Owner = _owner.Value,
            IsCommon = _isCommon.IsChecked == true,
            SkipInbox = _skipInbox.IsChecked == true,
            LookbackMode = LookbackKeys[Math.Max(0, _lookback.SelectedIndex)],
            LookbackDays = (int)(_lookbackDays.Value ?? 30),
            LookbackDate = lookbackDate,
            MaxPerRun = (int)(_maxPerRun.Value ?? 0),
            Filesystem = type == "filesystem"
                ? new MatPaperFilesystemSource { SourcePath = (_sourcePath.Text ?? "").Trim(), Pattern = Text(_pattern) ?? "*", Recursive = _recursive.IsChecked == true, PostAction = fileAction, MoveToPath = Text(_moveToPath) }
                : null,
            Mail = type is "imap" or "pop3"
                ? new MatPaperMailSource
                {
                    Connection = _mailConnection.Value, Host = Text(_mailHost), Port = (int)(_mailPort.Value ?? 993), UseSsl = _mailSsl.IsChecked == true, Username = Text(_mailUser),
                    Password = string.IsNullOrEmpty(_mailPassword.Text) ? null : _mailPassword.Text, Folder = Text(_mailFolder), OnlyUnread = _onlyUnread.IsChecked == true,
                    FromFilter = Text(_fromFilter), ToFilter = Text(_toFilter), SubjectFilter = Text(_subjectFilter), SenderRegex = Text(_senderRegex), SubjectRegex = Text(_subjectRegex),
                    FilterWhere = FilterWhereKeys[Math.Max(0, _filterWhere.SelectedIndex)], AttachmentExtensions = Text(_extensions), ImportBodyAsPdf = _bodyAsPdf.IsChecked == true,
                    MarkSeen = _markSeen.IsChecked == true, Flag = _flag.IsChecked == true, PostAction = MailActionKeys[Math.Max(0, _mailAction.SelectedIndex)], MoveToFolder = Text(_moveToFolder),
                }
                : null,
            Smb = type == "smb"
                ? new MatPaperSmbSource
                {
                    Connection = _smbConnection.Value, Host = Text(_smbHost), Domain = Text(_smbDomain), Username = Text(_smbUser),
                    Password = string.IsNullOrEmpty(_smbPassword.Text) ? null : _smbPassword.Text, Share = Text(_smbShare), Path = Text(_smbPath),
                    Pattern = Text(_pattern) ?? "*", Recursive = _recursive.IsChecked == true, PostAction = fileAction, MoveToPath = Text(_moveToPath),
                }
                : null,
        };
    }

    private async Task TestAsync()
    {
        Fields.Clear();
        if (Read() is not { } rule)
        {
            return;
        }

        _testResult.Text = "Teste …";
        await TryAsync(async () =>
        {
            var result = await MatPaperTaskService.TestImportAsync(rule);
            _testResult.Text = result.Message;
            Frame.Message.Show(result.Ok ? $"Verbindung in Ordnung: {result.Message}" : $"Die Verbindung klappt nicht: {result.Message}", result.Ok ? InfoSeverity.Success : InfoSeverity.Warning);
        });
    }

    private async Task PreviewAsync()
    {
        Fields.Clear();
        if (Read() is not { } rule)
        {
            return;
        }

        _previewResult.Text = "Der MatPaper-Server sieht nach …";
        await TryAsync(async () =>
        {
            var preview = await MatPaperTaskService.PreviewImportAsync(rule, Windows[Math.Max(0, _window.SelectedIndex)]);
            _previewResult.Text = !preview.Ok
                ? preview.Error ?? "Der MatPaper-Server erreicht die Quelle nicht."
                : $"{(preview.Total == 1 ? "1 Treffer" : $"{Formats.Count(preview.Total)} Treffer")} unter den neuesten {Formats.Count(preview.Scanned)}{(preview.Truncated ? " (nicht alle gezeigt)" : "")}.";
            _previewTable.SetItems(preview.Items, selectFirst: false);
            _previewTable.IsVisible = preview.Ok;
        });
    }

    private async Task BrowseAsync(string scope, TextBox target, string title)
    {
        Fields.Clear();
        if (Read() is not { } rule)
        {
            return;
        }

        if (await BrowseDialog.PickAsync(this, title, path => MatPaperTaskService.BrowseImportAsync(rule, scope, path), Text(target)) is { } chosen)
        {
            target.Text = chosen;
        }
    }
}

/// <summary>
/// An import group of MatPaper: Allgemein (name, on/off, schedule), Quelle (each rule its own, or one source for all), Ablage (what its rules get), Regeln
/// (their running order: up, down, take a rule in, put it on its own again) and Verlauf.
/// </summary>
public sealed class MatPaperGroupForm : MatPaperForm
{
    private static readonly string[] SourceTypes = ["imap", "pop3", "smb", "filesystem"];
    private readonly TabItem _general = new() { Header = "Allgemein" };
    private readonly TabItem _source = new() { Header = "Quelle" };
    private readonly TabItem _filing = new() { Header = "Ablage" };
    private readonly TabItem _rulesTab = new() { Header = "Regeln" };
    private readonly TabItem _history = new() { Header = "Verlauf" };
    private readonly TextBox _name = new();
    private readonly ToggleSwitch _enabled = new();
    private readonly CronBox _cron = new();
    private readonly ComboBox _sourceKind = new() { MinWidth = 300, ItemsSource = new[] { "Jede Regel hat ihre eigene Quelle", "Eine gemeinsame Quelle für alle Regeln" } };
    private readonly StackPanel _sourceParts;
    private readonly ComboBox _sourceType = new() { MinWidth = 240, ItemsSource = new[] { "IMAP-Postfach", "POP3-Postfach", "Netzwerkfreigabe (SMB)", "Ordner des Servers" } };
    private readonly RefBox _connection = new("Verbindung", 280);
    private readonly MatFormField _connectionField;
    private readonly TextBox _share = new();
    private readonly MatFormField _shareField;
    private readonly TextBox _path = new();
    private readonly Button _test = Ui.Button("plug", "Verbindung testen");
    private readonly TextBlock _testResult = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    private readonly RefBox _location = new("Speicherort");
    private readonly RefBox _owner = new("Besitzer");
    private readonly RefBox _project = new("Projekt");
    private readonly TagChecks _tags = new("Tags");
    private readonly ToggleSwitch _isCommon = new();
    private readonly ToggleSwitch _skipInbox = new();
    private readonly DataTable<MatPaperGroupRule> _rules = new("Regeln der Gruppe") { Height = 260 };
    private readonly Button _up = Ui.Button("arrow-up", "Nach oben");
    private readonly Button _down = Ui.Button("arrow-down", "Nach unten");
    private readonly Button _take = Ui.Button("plus", "Regel aufnehmen …");
    private readonly Button _editRule = Ui.Button("edit", "Regel bearbeiten");
    private readonly Button _release = Ui.Button("x", "Aus der Gruppe nehmen", "MatButton.Danger");
    private readonly MatPaperHistoryView _runs = new();
    private MatPaperImportGroup _group = new();

    public MatPaperGroupForm()
        : base("Neue Import-Gruppe")
    {
        AutomationProperties.SetName(_name, "Name");
        AutomationProperties.SetName(_sourceKind, "Quelle");
        AutomationProperties.SetName(_sourceType, "Art der Quelle");
        AutomationProperties.SetName(_share, "Freigabe");
        AutomationProperties.SetName(_path, "Pfad");
        _sourceKind.SelectionChanged += (_, _) => ShowSource();
        _sourceType.SelectionChanged += (_, _) => ShowSource();

        _general.Content = Panel(
            Field("name", "Name", _name, _general, "So heißt die Gruppe, z. B. das Postfach, das ihre Regeln teilen."),
            Field("cron", "Zeitplan", _cron, _general, "Die Regeln der Gruppe laufen zusammen nach diesem Zeitplan, von oben nach unten."),
            Switches(FormFields.SwitchRow("Eingeschaltet", "Aus: Die Gruppe läuft nur, wenn du „Jetzt ausführen“ wählst.", _enabled)));

        _connectionField = Field("source.connectionId", "Verbindung", _connection, _source);
        _shareField = Field("source.share", "Freigabe", WithButton(_share, BrowseButton(() => BrowseAsync("smb-shares", _share, "Freigabe wählen"))), _source);
        _test.Click += async (_, _) => await TestAsync();
        _testResult.Themed("MatText.Muted");
        _sourceParts = Panel(
            Field("source.type", "Art", _sourceType, _source),
            _connectionField,
            _shareField,
            Field("source.path", "Ordner", WithButton(_path, BrowseButton(() => BrowseAsync(Scope(), _path, "Ordner wählen"))), _source, "Der Ordner des Servers, der Ordner in der Freigabe oder der Ordner im Postfach."),
            new DockPanel { Margin = new Thickness(0, 10, 0, 0), Children = { Ui.Docked(_test, Dock.Left), _testResult } });
        _source.Content = Panel(Field("source", "Quelle", _sourceKind, _source, "Eine gemeinsame Quelle legt Art, Verbindung und Ordner für alle Regeln fest."), _sourceParts);

        _filing.Content = Panel(
            Note("Was eine Regel leer lässt (Speicherort, Besitzer, Projekt), kommt von hier; die Tags und die Schalter gelten für alle Regeln."),
            FormFields.Pair(Field("storageLocationId", "Speicherort", _location, _filing), Field("ownerUserId", "Besitzer", _owner, _filing)),
            FormFields.Pair(Field("projectId", "Projekt", _project, _filing), new Panel()),
            Field("tags", "Tags", _tags, _filing),
            Switches(FormFields.SwitchRow("Gemeinsamer Bereich", null, _isCommon), FormFields.SwitchRow("Am Eingang vorbei", "Gleich ins Archiv ablegen.", _skipInbox)));

        _rules
            .AddColumn("Reihenfolge", "110", rule => DataTable<MatPaperGroupRule>.TextCell($"{rule.Priority + 1}."))
            .AddColumn("Regel", "3*", rule => DataTable<MatPaperGroupRule>.TextCell(rule.Name + (rule.Enabled ? "" : " (aus)"), isStrong: true))
            .AddColumn("Art", "2*", rule => DataTable<MatPaperGroupRule>.TextCell(MatPaperTexts.RuleType(rule.Type), "Mat.TextMuted"))
            .AddColumn("Letzter Lauf", "190", rule => MatPaperTexts.LastRunCell(false, rule.LastRun));
        _rules.EmptyText = "Noch keine Regel in der Gruppe. „Regel aufnehmen …“ holt eine einzelne Regel herein.";
        _rules.SelectionChanged += (_, _) => UpdateRuleActions();
        _rules.ItemActivated += (_, rule) => Ui.MainOf(this)?.ShowMatPaperRuleForm(rule.Id, null);
        _up.Click += async (_, _) => await MoveAsync(up: true);
        _down.Click += async (_, _) => await MoveAsync(up: false);
        _take.Click += async (_, _) => await TakeAsync();
        _editRule.Click += (_, _) =>
        {
            if (_rules.SelectedItem is { } rule)
            {
                Ui.MainOf(this)?.ShowMatPaperRuleForm(rule.Id, null);
            }
        };
        _release.Click += async (_, _) =>
        {
            if (_rules.SelectedItem is { } rule && await TryAsync(async () => _group = await MatPaperTaskService.RemoveRuleFromGroupAsync(_group.Id, rule.Id)))
            {
                ShowRules();
                Frame.Message.Show($"„{rule.Name}“ ist wieder eine einzelne Regel.", InfoSeverity.Success);
            }
        };
        ActionBar.SetSeparated(_release, true);
        _rulesTab.Content = Panel(Note("Die Regeln laufen von oben nach unten: Die obere bekommt eine Mail zuerst, bevor eine Sammelregel sie sieht."), _rules,
            new ActionBar { Margin = new Thickness(0, 10, 0, 0), Children = { _up, _down, _take, _editRule, _release } });
        _history.Content = _runs;
        Tabs.Items.Add(_general);
        Tabs.Items.Add(_source);
        Tabs.Items.Add(_filing);
        Tabs.Items.Add(_rulesTab);
        Tabs.Items.Add(_history);
    }

    internal TextBox NameBox => _name;

    internal DataTable<MatPaperGroupRule> RulesTable => _rules;

    internal Button UpButton => _up;

    /// <summary>The group shown (null: a new one).</summary>
    internal long? GroupId => _group.Id > 0 ? _group.Id : null;

    protected override async Task LoadAsync(long? id, string? kind, long? groupId)
    {
        _group = id is { } known ? await MatPaperTaskService.GetGroupAsync(known) : new MatPaperImportGroup();
        var group = _group;
        var isNew = group.Id == 0;
        Frame.TitleText.Text = isNew ? "Neue Import-Gruppe" : $"Import-Gruppe „{group.Name}“";
        Frame.Subtitle = "Eine Gruppe teilt Ziel, Zeitplan und auf Wunsch die Quelle unter mehreren Regeln.";
        _name.Text = group.Name;
        _enabled.IsChecked = group.Enabled;
        _cron.Show(group.Cron, group.NextRun);
        _sourceKind.SelectedIndex = group.Source is null ? 0 : 1;
        _sourceType.SelectedIndex = Math.Max(0, Array.IndexOf(SourceTypes, group.Source?.Type ?? "imap"));
        _share.Text = group.Source?.Share;
        _path.Text = group.Source?.Path;
        _testResult.Text = "";
        _location.Fill(Choices.StorageLocations.Select(location => new MatPaperRef(location.Id, location.Name)), group.StorageLocation, "Standard-Speicherort");
        _owner.Fill(Choices.Users, group.Owner, "Wer die Regel angelegt hat");
        _project.Fill(Choices.Projects, group.Project);
        _tags.Fill(Choices.Tags, group.Tags);
        _isCommon.IsChecked = group.IsCommon;
        _skipInbox.IsChecked = group.SkipInbox;
        _rulesTab.IsVisible = _history.IsVisible = DeleteButton.IsVisible = !isNew;
        ShowSource();
        ShowRules();
        if (!isNew)
        {
            await _runs.ShowAsync(() => MatPaperTaskService.GroupRunsAsync(group.Id), null);
        }
    }

    protected override async Task SaveAsync()
    {
        Fields.Clear();
        Frame.Message.Hide();
        MatPaperImportGroup? saved = null;
        if (await TryAsync(async () => saved = await MatPaperTaskService.SaveGroupAsync(Read())))
        {
            Done?.Invoke($"„{saved!.Name}“ ist auf dem MatPaper-Server gespeichert.");
        }
    }

    protected override async Task DeleteAsync()
    {
        if (_group.Id > 0 && await ConfirmAsync($"„{_group.Name}“ löschen?", "Die Gruppe geht; ihre Regeln bleiben als einzelne Regeln.") &&
            await TryAsync(() => MatPaperTaskService.DeleteGroupAsync(_group.Id)))
        {
            Done?.Invoke($"„{_group.Name}“ ist gelöscht.");
        }
    }

    private string SourceType => SourceTypes[Math.Max(0, _sourceType.SelectedIndex)];

    private string Scope() => SourceType switch { "smb" => "smb-folders", "filesystem" => "local-folders", _ => "mail-folders" };

    private void ShowSource()
    {
        _sourceParts.IsVisible = _sourceKind.SelectedIndex == 1;
        var type = SourceType;
        _connectionField.IsVisible = type != "filesystem";
        _shareField.IsVisible = type == "smb";
        _test.IsVisible = true;
        _connection.Fill(Choices.Connections.Where(connection => type == "smb" ? connection.Kind == "smb" : connection.Kind is "imap" or "pop3").Select(connection => new MatPaperRef(connection.Id, connection.Name)),
            _group.Source?.Connection, "Wählen …");
    }

    private MatPaperImportGroup Read() => _group with
    {
        Name = (_name.Text ?? "").Trim(),
        Enabled = _enabled.IsChecked == true,
        Cron = _cron.Cron,
        Source = _sourceKind.SelectedIndex == 1
            ? new MatPaperGroupSource { Type = SourceType, Connection = SourceType == "filesystem" ? null : _connection.Value, Share = SourceType == "smb" ? Text(_share) : null, Path = Text(_path) }
            : null,
        StorageLocation = _location.Value,
        Owner = _owner.Value,
        Project = _project.Value,
        Tags = _tags.Value,
        IsCommon = _isCommon.IsChecked == true,
        SkipInbox = _skipInbox.IsChecked == true,
    };

    private void ShowRules()
    {
        _rules.SetItems([.. _group.Rules.OrderBy(rule => rule.Priority)], rule => rule.Id);
        UpdateRuleActions();
    }

    private void UpdateRuleActions()
    {
        var chosen = _rules.SelectedItem;
        var count = _group.Rules.Count;
        _up.IsEnabled = chosen is not null && chosen.Priority > 0;
        _down.IsEnabled = chosen is not null && chosen.Priority < count - 1;
        _editRule.IsEnabled = _release.IsEnabled = chosen is not null;
    }

    private async Task MoveAsync(bool up)
    {
        if (_rules.SelectedItem is { } rule && await TryAsync(async () => _group = await MatPaperTaskService.MoveRuleAsync(_group.Id, rule.Id, up)))
        {
            ShowRules();
            _rules.SelectedItem = _group.Rules.FirstOrDefault(each => each.Id == rule.Id);
        }
    }

    private async Task TakeAsync()
    {
        IReadOnlyList<MatPaperImportRule> single = [];
        if (!await TryAsync(async () => single = [.. (await MatPaperTaskService.ListImportsAsync()).Where(rule => rule.Group is null)]))
        {
            return;
        }

        if (single.Count == 0)
        {
            Frame.Message.Show("Es gibt keine einzelne Regel, die die Gruppe aufnehmen könnte.", InfoSeverity.Info);
            return;
        }

        var entries = single.Select(rule => new ChoiceEntry(rule.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), MatPaperTexts.RuleIcon(rule.Type), rule.Name, MatPaperTexts.RuleType(rule.Type))).ToList();
        if (await ChooseDialog.ShowAsync(Ui.WindowOf(this), "Regel aufnehmen", "Aufnehmen", entries) is { } key &&
            await TryAsync(async () => _group = await MatPaperTaskService.AddRuleToGroupAsync(_group.Id, long.Parse(key, System.Globalization.CultureInfo.InvariantCulture))))
        {
            ShowRules();
        }
    }

    private async Task TestAsync()
    {
        _testResult.Text = "Teste …";
        await TryAsync(async () =>
        {
            var result = await MatPaperTaskService.TestGroupAsync(Read());
            _testResult.Text = result.Message;
            Frame.Message.Show(result.Ok ? $"Verbindung in Ordnung: {result.Message}" : $"Die Verbindung klappt nicht: {result.Message}", result.Ok ? InfoSeverity.Success : InfoSeverity.Warning);
        });
    }

    private async Task BrowseAsync(string scope, TextBox target, string title)
    {
        var group = Read();
        if (await BrowseDialog.PickAsync(this, title, path => MatPaperTaskService.BrowseGroupAsync(group, scope, path), Text(target)) is { } chosen)
        {
            target.Text = chosen;
        }
    }
}

/// <summary>An export task of MatPaper: a backup (into a folder of the server, how many are kept) or an export (which documents, into which storage location, by which template).</summary>
public sealed class MatPaperExportForm : MatPaperForm
{
    private readonly TabItem _general = new() { Header = "Allgemein" };
    private readonly TabItem _backupTab = new() { Header = "Sicherung" };
    private readonly TabItem _selectionTab = new() { Header = "Auswahl" };
    private readonly TabItem _targetTab = new() { Header = "Ziel" };
    private readonly TabItem _history = new() { Header = "Verlauf" };
    private readonly TextBox _name = new();
    private readonly ToggleSwitch _enabled = new();
    private readonly CronBox _cron = new();
    private readonly TextBox _targetPath = new() { Watermark = "/backup" };
    private readonly ToggleSwitch _includeConfig = new();
    private readonly ToggleSwitch _includeDocuments = new();
    private readonly NumericUpDown _retention = new() { Minimum = 0, Maximum = 1000, FormatString = "0", Width = 140 };
    private readonly TagChecks _tags = new("Tags");
    private readonly RefBox _correspondent = new("Korrespondent");
    private readonly RefBox _documentType = new("Dokumenttyp");
    private readonly RefBox _project = new("Projekt");
    private readonly RefBox _owner = new("Besitzer");
    private readonly RefBox _sourceLocation = new("Aus dem Speicherort");
    private readonly TextBox _sourceFolder = new();
    private readonly RefBox _targetLocation = new("Zielspeicherort");
    private readonly TextBox _pathTemplate = new() { Watermark = "{Year}/{Title}{Ext}" };
    private readonly MatPaperHistoryView _runs = new();
    private MatPaperExportTask _task = new();

    public MatPaperExportForm()
        : base("Neue Export-Aufgabe")
    {
        AutomationProperties.SetName(_name, "Name");
        AutomationProperties.SetName(_targetPath, "Zielordner");
        AutomationProperties.SetName(_pathTemplate, "Ablagevorlage");
        _general.Content = Panel(
            Field("name", "Name", _name, _general),
            Field("cron", "Zeitplan", _cron, _general),
            Switches(FormFields.SwitchRow("Eingeschaltet", "Aus: Die Aufgabe läuft nur, wenn du „Jetzt ausführen“ wählst.", _enabled)));
        _backupTab.Content = Panel(
            Field("backup.targetPath", "Zielordner", WithButton(_targetPath, BrowseButton(BrowseTargetAsync)), _backupTab, "Ein Ordner auf dem MatPaper-Server."),
            Field("backup.retention", "Aufbewahren", _retention, _backupTab, "So viele Sicherungen bleiben, ältere gehen."),
            Switches(FormFields.SwitchRow("Einstellungen sichern", "Konfiguration, Benutzer, Regeln und Namen.", _includeConfig),
                FormFields.SwitchRow("Dokumente sichern", "Auch alle Dateien – das kann groß werden.", _includeDocuments)));
        _selectionTab.Content = Panel(
            Note("Die Filter gelten zusammen; leer: alle Dokumente."),
            FormFields.Pair(Field("export.correspondentId", "Korrespondent", _correspondent, _selectionTab), Field("export.documentTypeId", "Dokumenttyp", _documentType, _selectionTab)),
            FormFields.Pair(Field("export.projectId", "Projekt", _project, _selectionTab), Field("export.ownerUserId", "Besitzer", _owner, _selectionTab)),
            FormFields.Pair(Field("export.sourceLocationId", "Aus dem Speicherort", _sourceLocation, _selectionTab), Field("export.sourceFolder", "Aus dem Ordner", _sourceFolder, _selectionTab)),
            Field("export.tags", "Tags", _tags, _selectionTab));
        _targetTab.Content = Panel(
            Field("export.targetLocationId", "Zielspeicherort", _targetLocation, _targetTab, "Wohin die Kopien kommen (nicht der Speicherort, aus dem sie stammen)."),
            Field("export.pathTemplate", "Ablagevorlage", _pathTemplate, _targetTab, "Platzhalter eines Speicherorts wie {Year} {Correspondent} {DocumentType} {Title} {Ext}. Leer: {Year}/{Title}{Ext}."));
        _history.Content = _runs;
        Tabs.Items.Add(_general);
        Tabs.Items.Add(_backupTab);
        Tabs.Items.Add(_selectionTab);
        Tabs.Items.Add(_targetTab);
        Tabs.Items.Add(_history);
    }

    internal TextBox NameBox => _name;

    internal RefBox TargetLocationBox => _targetLocation;

    protected override async Task LoadAsync(long? id, string? kind, long? groupId)
    {
        _task = id is { } known ? await MatPaperTaskService.GetExportAsync(known) : new MatPaperExportTask { Type = kind == "backup" ? "backup" : "export" };
        var task = _task;
        var isNew = task.Id == 0;
        var isBackup = task.Type == "backup";
        Frame.TitleText.Text = isNew ? (isBackup ? "Neue Sicherung" : "Neuer Export") : $"{(isBackup ? "Sicherung" : "Export")} „{task.Name}“";
        Frame.Subtitle = isBackup ? "Der MatPaper-Server sichert sich selbst in einen seiner Ordner." : "Der MatPaper-Server kopiert Dokumente nach einer Vorlage in einen anderen Speicherort.";
        _name.Text = task.Name;
        _enabled.IsChecked = task.Enabled;
        _cron.Show(task.Cron, task.NextRun);
        var backup = task.Backup ?? new MatPaperBackupSettings();
        _targetPath.Text = backup.TargetPath;
        _includeConfig.IsChecked = backup.IncludeConfig;
        _includeDocuments.IsChecked = backup.IncludeDocuments;
        _retention.Value = backup.Retention;
        var export = task.Export ?? new MatPaperExportSettings();
        var locations = Choices.StorageLocations.Select(location => new MatPaperRef(location.Id, location.Name)).ToList();
        _tags.Fill(Choices.Tags, export.Tags);
        _correspondent.Fill(Choices.Correspondents, export.Correspondent, "Alle");
        _documentType.Fill(Choices.DocumentTypes, export.DocumentType, "Alle");
        _project.Fill(Choices.Projects, export.Project, "Alle");
        _owner.Fill(Choices.Users, export.Owner, "Alle");
        _sourceLocation.Fill(locations, export.SourceLocation, "Alle");
        _sourceFolder.Text = export.SourceFolder;
        _targetLocation.Fill(locations, export.TargetLocation, "Wählen …");
        _pathTemplate.Text = export.PathTemplate;
        _backupTab.IsVisible = isBackup;
        _selectionTab.IsVisible = _targetTab.IsVisible = !isBackup;
        _history.IsVisible = DeleteButton.IsVisible = !isNew;
        if (!isNew)
        {
            await _runs.ShowAsync(() => MatPaperTaskService.ExportRunsAsync(task.Id), null);
        }
    }

    protected override async Task SaveAsync()
    {
        Fields.Clear();
        Frame.Message.Hide();
        var task = _task with
        {
            Name = (_name.Text ?? "").Trim(),
            Enabled = _enabled.IsChecked == true,
            Cron = _cron.Cron,
            Backup = _task.Type == "backup"
                ? new MatPaperBackupSettings { TargetPath = (_targetPath.Text ?? "").Trim(), IncludeConfig = _includeConfig.IsChecked == true, IncludeDocuments = _includeDocuments.IsChecked == true, Retention = (int)(_retention.Value ?? 7) }
                : null,
            Export = _task.Type == "backup"
                ? null
                : new MatPaperExportSettings
                {
                    Tags = _tags.Value, Correspondent = _correspondent.Value, DocumentType = _documentType.Value, Project = _project.Value, Owner = _owner.Value,
                    SourceLocation = _sourceLocation.Value, SourceFolder = Text(_sourceFolder), TargetLocation = _targetLocation.Value, PathTemplate = Text(_pathTemplate),
                },
        };
        MatPaperExportTask? saved = null;
        if (await TryAsync(async () => saved = await MatPaperTaskService.SaveExportAsync(task)))
        {
            Done?.Invoke($"„{saved!.Name}“ ist auf dem MatPaper-Server gespeichert.");
        }
    }

    protected override async Task DeleteAsync()
    {
        if (_task.Id > 0 && await ConfirmAsync($"„{_task.Name}“ löschen?", "Die Aufgabe geht auf dem MatPaper-Server; was sie schon geschrieben hat, bleibt.") &&
            await TryAsync(() => MatPaperTaskService.DeleteExportAsync(_task.Id)))
        {
            Done?.Invoke($"„{_task.Name}“ ist gelöscht.");
        }
    }

    private async Task BrowseTargetAsync()
    {
        var server = new MatPaperImportRule { Type = "filesystem", Filesystem = new MatPaperFilesystemSource() };
        if (await BrowseDialog.PickAsync(this, "Ordner des Servers wählen", path => MatPaperTaskService.BrowseImportAsync(server, "local-folders", path), Text(_targetPath)) is { } chosen)
        {
            _targetPath.Text = chosen;
        }
    }
}

/// <summary>
/// A connection of MatPaper: Allgemein (name, kind, server, share, folders of a cloud drive) and Anmeldung (a password – written only – or OAuth with the
/// client id and secret; the account itself is connected in the browser at MatPaper's page, "Im Browser verbinden").
/// </summary>
public sealed class MatPaperConnectionForm : MatPaperForm
{
    private static readonly string[] Kinds = ["imap", "pop3", "smb", "googledrive", "onedrive"];
    private readonly TabItem _general = new() { Header = "Allgemein" };
    private readonly TabItem _signIn = new() { Header = "Anmeldung" };
    private readonly TextBox _name = new();
    private readonly ComboBox _kind = new() { MinWidth = 260, ItemsSource = new[] { "IMAP-Postfach", "POP3-Postfach", "Netzwerkfreigabe (SMB)", "Google Drive", "OneDrive" } };
    private readonly TextBox _host = new();
    private readonly NumericUpDown _port = new() { Minimum = 1, Maximum = 65535, FormatString = "0", Width = 140 };
    private readonly ToggleSwitch _ssl = new();
    private readonly TextBox _share = new() { Watermark = "Dokumente/MatPaper" };
    private readonly TextBox _domain = new();
    private readonly TextBox _rootFolder = new();
    private readonly TextBox _driveId = new();
    private readonly TextBox _rootItem = new();
    private readonly ComboBox _authMode = new() { MinWidth = 240, ItemsSource = new[] { "Passwort", "OAuth (Google oder Microsoft)" } };
    private readonly ComboBox _provider = new() { MinWidth = 200, ItemsSource = new[] { "Google", "Microsoft" } };
    private readonly TextBox _username = new();
    private readonly TextBox _password = new() { PasswordChar = '●' };
    private readonly TextBox _clientId = new();
    private readonly TextBox _clientSecret = new() { PasswordChar = '●' };
    private readonly TextBox _redirect = new() { IsReadOnly = true };
    private readonly TextBlock _oauthState = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _connect = Ui.Button("globe", "Im Browser verbinden", "MatButton.Primary");
    private readonly StackPanel _mailParts;
    private readonly StackPanel _smbParts;
    private readonly MatFormField _hostField;
    private readonly MatFormField _rootFolderField;
    private readonly StackPanel _oneDriveParts;
    private readonly MatFormField _authField;
    private readonly MatFormField _providerField;
    private readonly MatFormField _usernameField;
    private readonly MatFormField _passwordField;
    private readonly StackPanel _oauthParts;
    private MatPaperConnection _connection = new();

    public MatPaperConnectionForm()
        : base("Neue Verbindung")
    {
        AutomationProperties.SetName(_name, "Name");
        AutomationProperties.SetName(_kind, "Art");
        AutomationProperties.SetName(_host, "Server");
        AutomationProperties.SetName(_username, "Benutzername");
        AutomationProperties.SetName(_password, "Passwort");
        AutomationProperties.SetName(_clientId, "Client-ID");
        AutomationProperties.SetName(_clientSecret, "Client-Secret");
        _kind.SelectionChanged += (_, _) => ShowKind();
        _authMode.SelectionChanged += (_, _) => ShowKind();
        _hostField = Field("host", "Server", _host, _general);
        _mailParts = Panel(FormFields.Pair(Field("port", "Port", _port, _general), new Panel()), Switches(FormFields.SwitchRow("Verschlüsselt (SSL/TLS)", null, _ssl)));
        _smbParts = Panel(FormFields.Pair(Field("share", "Freigabe", _share, _general, "Die Freigabe, auf Wunsch mit einem Ordner darin (Dokumente/MatPaper)."), Field("domain", "Domäne", _domain, _general)));
        _rootFolderField = Field("rootFolderId", "Ordner-ID", _rootFolder, _general, "Der Ordner, an dem die Verbindung beginnt; leer: Meine Ablage.");
        _oneDriveParts = Panel(FormFields.Pair(Field("driveId", "Laufwerk-ID", _driveId, _general, "Ein anderes Laufwerk (eine SharePoint-Bibliothek); leer: das eigene OneDrive."),
            Field("rootItemId", "Ordner-ID", _rootItem, _general, "Leer: die oberste Ebene.")));
        _general.Content = Panel(
            Field("name", "Name", _name, _general, "So heißt die Verbindung in den Regeln, z. B. „Postfach Anna“."),
            Field("kind", "Art", _kind, _general),
            _hostField, _mailParts, _smbParts, _rootFolderField, _oneDriveParts);

        _authField = Field("authMode", "Anmeldung", _authMode, _signIn);
        _providerField = Field("provider", "Anbieter", _provider, _signIn);
        _usernameField = Field("username", "Benutzername", _username, _signIn);
        _passwordField = Field("password", "Passwort", _password, _signIn, "Bleibt auf dem MatPaper-Server und wird nie wieder angezeigt.");
        _connect.Click += (_, _) =>
        {
            if (_connection.ConnectUrl is { } url)
            {
                Ui.OpenExternal(url);
            }
        };
        _oauthState.Themed("MatText.Muted");
        _oauthParts = Panel(
            FormFields.Pair(Field("oauthClientId", "Client-ID", _clientId, _signIn), Field("oauthClientSecret", "Client-Secret", _clientSecret, _signIn, "Bleibt auf dem MatPaper-Server; leer lassen behält das gespeicherte.")),
            Field("redirectUri", "Weiterleitungs-Adresse", _redirect, _signIn, "Diese Adresse trägst du bei Google oder Microsoft für die App ein."),
            _oauthState,
            new ActionBar { Margin = new Thickness(0, 8, 0, 0), Children = { _connect } });
        _signIn.Content = Panel(_authField, _providerField, _usernameField, _passwordField, _oauthParts);
        Tabs.Items.Add(_general);
        Tabs.Items.Add(_signIn);
    }

    internal TextBox NameBox => _name;

    internal ComboBox KindBox => _kind;

    internal TextBox HostBox => _host;

    internal TextBox UserBox => _username;

    internal TextBox PasswordBox => _password;

    internal Button ConnectButton => _connect;

    protected override Task LoadAsync(long? id, string? kind, long? groupId) => LoadConnectionAsync(id, kind);

    protected override async Task SaveAsync()
    {
        Fields.Clear();
        Frame.Message.Hide();
        var kind = Kind;
        var oauth = kind is "googledrive" or "onedrive" || (kind is "imap" or "pop3" && _authMode.SelectedIndex == 1);
        var connection = _connection with
        {
            Name = (_name.Text ?? "").Trim(),
            Kind = kind,
            AuthMode = oauth ? "oauth2" : "password",
            Provider = oauth ? (kind == "googledrive" ? "google" : kind == "onedrive" ? "microsoft" : _provider.SelectedIndex == 1 ? "microsoft" : "google") : "none",
            Username = Text(_username),
            Host = kind is "imap" or "pop3" or "smb" ? Text(_host) : null,
            Port = kind is "imap" or "pop3" ? (int)(_port.Value ?? 993) : null,
            UseSsl = kind is "imap" or "pop3" ? _ssl.IsChecked == true : null,
            Share = kind == "smb" ? Text(_share) : null,
            Domain = kind == "smb" ? Text(_domain) : null,
            RootFolderId = kind == "googledrive" ? Text(_rootFolder) : null,
            DriveId = kind == "onedrive" ? Text(_driveId) : null,
            RootItemId = kind == "onedrive" ? Text(_rootItem) : null,
            OauthClientId = oauth ? Text(_clientId) : null,
            Password = oauth || string.IsNullOrEmpty(_password.Text) ? null : _password.Text,
            OauthClientSecret = oauth && !string.IsNullOrEmpty(_clientSecret.Text) ? _clientSecret.Text : null,
        };
        MatPaperConnection? saved = null;
        if (!await TryAsync(async () => saved = await MatPaperTaskService.SaveConnectionAsync(connection)))
        {
            return;
        }

        if (saved!.AuthMode == "oauth2" && !saved.IsOAuthConnected)
        {
            // stay: the account is connected in the browser next
            await LoadConnectionAsync(saved.Id, saved.Kind);
            Tabs.SelectedItem = _signIn;
            Frame.Message.Show($"„{saved.Name}“ ist gespeichert. Verbinde jetzt das Konto im Browser.", InfoSeverity.Success);
            return;
        }

        Done?.Invoke($"„{saved.Name}“ ist auf dem MatPaper-Server gespeichert.");
    }

    protected override async Task DeleteAsync()
    {
        if (_connection.Id > 0 && await ConfirmAsync($"„{_connection.Name}“ löschen?", "Die Verbindung geht auf dem MatPaper-Server mit ihrem gespeicherten Zugang.") &&
            await TryAsync(() => MatPaperTaskService.DeleteConnectionAsync(_connection.Id)))
        {
            Done?.Invoke($"„{_connection.Name}“ ist gelöscht.");
        }
    }

    private string Kind => Kinds[Math.Max(0, _kind.SelectedIndex)];

    private async Task LoadConnectionAsync(long? id, string? kind)
    {
        _connection = id is { } known ? await MatPaperTaskService.GetConnectionAsync(known) : new MatPaperConnection { Kind = kind ?? "imap", Port = 993, UseSsl = true };
        var connection = _connection;
        var isNew = connection.Id == 0;
        Frame.TitleText.Text = isNew ? "Neue Verbindung" : $"Verbindung „{connection.Name}“";
        Frame.Subtitle = "Eine Verbindung merkt sich ein Postfach, eine Freigabe oder ein Cloud-Laufwerk; Passwörter und Zugänge bleiben auf dem MatPaper-Server.";
        _name.Text = connection.Name;
        _kind.SelectedIndex = Math.Max(0, Array.IndexOf(Kinds, connection.Kind));
        _kind.IsEnabled = isNew;
        _host.Text = connection.Host;
        _port.Value = connection.Port ?? 993;
        _ssl.IsChecked = connection.UseSsl ?? true;
        _share.Text = connection.Share;
        _domain.Text = connection.Domain;
        _rootFolder.Text = connection.RootFolderId;
        _driveId.Text = connection.DriveId;
        _rootItem.Text = connection.RootItemId;
        _authMode.SelectedIndex = connection.AuthMode == "oauth2" ? 1 : 0;
        _provider.SelectedIndex = connection.Provider == "microsoft" ? 1 : 0;
        _username.Text = connection.Username;
        _password.Text = "";
        _password.Watermark = connection.HasPassword ? "gespeichert – leer lassen, um es zu behalten" : "";
        _clientId.Text = connection.OauthClientId;
        _clientSecret.Text = "";
        _clientSecret.Watermark = connection.HasClientSecret ? "gespeichert – leer lassen, um es zu behalten" : "";
        _redirect.Text = connection.RedirectUri ?? "(erst mit einer öffentlichen Adresse des MatPaper-Servers, System → Einstellungen)";
        _oauthState.Text = connection.IsOAuthConnected
            ? $"Das Konto ist verbunden{(connection.OauthConnectedAt is { } at ? $" (seit {Formats.When(at)})" : "")}."
            : isNew ? "Speichere die Verbindung; dann verbindest du das Konto im Browser bei Google oder Microsoft." : "Das Konto ist noch nicht verbunden – „Im Browser verbinden“ öffnet den MatPaper-Server, dort stimmst du bei Google oder Microsoft zu.";
        _connect.IsEnabled = connection.ConnectUrl is not null;
        DeleteButton.IsVisible = !isNew;
        ShowKind();
    }

    private void ShowKind()
    {
        var kind = Kind;
        var drive = kind is "googledrive" or "onedrive";
        var oauth = drive || (kind is "imap" or "pop3" && _authMode.SelectedIndex == 1);
        _hostField.IsVisible = !drive;
        _mailParts.IsVisible = kind is "imap" or "pop3";
        _smbParts.IsVisible = kind == "smb";
        _rootFolderField.IsVisible = kind == "googledrive";
        _oneDriveParts.IsVisible = kind == "onedrive";
        _authField.IsVisible = kind is "imap" or "pop3";
        _providerField.IsVisible = kind is "imap" or "pop3" && oauth;
        _usernameField.Label = oauth ? "E-Mail-Adresse des Kontos" : "Benutzername";
        _passwordField.IsVisible = !oauth;
        _oauthParts.IsVisible = oauth;
    }
}
