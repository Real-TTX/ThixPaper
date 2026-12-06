using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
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
/// One document: its pages at the left (drawn as they come into view, zoom to fit or larger), its metadata at the right in tabs – Allgemein (title, date,
/// correspondent, type, project, tags, archive number), Rechnung (amounts, currency, invoice number, due date), Text (what was recognised) and Datei (where it lies,
/// where it will go, the original name, size, pages). A document in the inbox shows the suggestions of its text and "Übernehmen" (save and file it). The buttons:
/// Übernehmen / Speichern, Zurück, gap, Papierkorb; at the top the previous and next document of the list it came from (Alt+← →). In a MatPaper library title,
/// date, correspondent, type and project are read-only (MatPaper changes them).
/// </summary>
public sealed class DocumentPage : UserControl
{
    private const double MinZoom = 0.5;
    private const double MaxZoom = 3;

    private readonly PageFrame _frame = new("Dokument");
    private readonly FormFields _fields = new();
    private readonly TabControl _tabs = new();
    private readonly TabItem _generalTab = new() { Header = "Allgemein" };
    private readonly TabItem _invoiceTab = new() { Header = "Rechnung" };
    private readonly TabItem _textTab = new() { Header = "Text" };
    private readonly TabItem _fileTab = new() { Header = "Datei" };
    private readonly TextBox _title = new();
    private readonly DateBox _date = new("Datum");
    private readonly NameBox _correspondent = new(CatalogKind.Correspondent, "Korrespondent");
    private readonly NameBox _type = new(CatalogKind.DocumentType, "Dokumenttyp");
    private readonly NameBox _project = new(CatalogKind.Project, "Projekt");
    private readonly TagEditor _tags = new();
    private readonly TextBox _asn = new() { Watermark = "–" };
    private readonly TextBox _net = new() { Watermark = "0,00" };
    private readonly TextBox _tax = new() { Watermark = "0,00" };
    private readonly TextBox _gross = new() { Watermark = "0,00" };
    private readonly TextBox _currency = new() { Watermark = "EUR", MaxLength = 3 };
    private readonly TextBox _invoiceNumber = new();
    private readonly DateBox _due = new("Fällig am");
    private readonly TextBox _text = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MinHeight = 300 };
    private readonly StackPanel _fileFacts = new() { Spacing = 10 };
    private readonly TextBlock _plannedPath = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Border _suggestionCard = new() { IsVisible = false, Margin = new Thickness(0, 0, 0, 12) };
    private readonly TextBlock _suggestionText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _pages = new() { Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(16) };
    private readonly ScrollViewer _pageScroll = new() { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
    private readonly TextBlock _zoomText = new() { VerticalAlignment = VerticalAlignment.Center, MinWidth = 48, TextAlignment = TextAlignment.Center };
    private readonly TextBlock _pageInfo = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _review = Ui.Button("check", "Übernehmen", "MatButton.Primary");
    private readonly Button _save = Ui.Button("save", "Speichern");
    private readonly Button _back = Ui.Button("back", "Zurück");
    private readonly Button _trash = Ui.Button("trash", "Papierkorb", "MatButton.Danger");
    private readonly Button _web = Ui.Button("external", "In MatPaper öffnen");
    private readonly Button _block = Ui.Button("x-circle", "Löschen und sperren", "MatButton.Danger");
    private readonly Button _previous = IconButton("chevron-left", "Vorheriges Dokument (Alt+←)");
    private readonly Button _next = IconButton("chevron-right", "Nächstes Dokument (Alt+→)");
    private readonly Button _openFile = Ui.Button("external", "Mit Programm öffnen");
    private readonly Button _reveal = Ui.Button("folder-open", "Im Ordner zeigen");
    private IReadOnlyList<long> _list = [];
    private DocumentRecord? _document;
    private DocumentSuggestion? _suggestion;
    private double _zoom = 1;
    private int _loadVersion;

    public DocumentPage()
    {
        AutomationProperties.SetName(_title, "Titel");
        AutomationProperties.SetName(_asn, "Archivnummer");
        AutomationProperties.SetName(_net, "Netto");
        AutomationProperties.SetName(_tax, "Steuer");
        AutomationProperties.SetName(_gross, "Brutto");
        AutomationProperties.SetName(_currency, "Währung");
        AutomationProperties.SetName(_invoiceNumber, "Rechnungsnummer");
        AutomationProperties.SetName(_text, "Erkannter Text");

        var takeSuggestion = Ui.Button("sparkles", "Vorschläge übernehmen");
        takeSuggestion.Click += (_, _) => ApplySuggestion();
        _suggestionText.Themed("MatText.Muted");
        _suggestionCard.Child = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new MatIcon { Icon = "sparkles", Size = 16 }, Ui.Text("Aus dem Text erkannt", weight: FontWeight.SemiBold) } },
                _suggestionText,
                new ActionBar { Children = { takeSuggestion } },
            },
        };
        _suggestionCard.Themed("MatCard");
        _suggestionCard.Padding = new Thickness(16);

        _generalTab.Content = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                _suggestionCard,
                _fields.Add(nameof(DocumentInput.Title), "Titel", _title, tab: _generalTab),
                FormFields.Pair(
                    _fields.Add(nameof(DocumentInput.Date), "Datum", _date, "Das Datum des Schreibens.", _generalTab),
                    _fields.Add(nameof(DocumentInput.ArchiveSerialNumber), "Archivnummer", _asn, "Die Nummer des Papieroriginals (ASN).", _generalTab)),
                _fields.Add(nameof(DocumentInput.Correspondent), "Korrespondent", _correspondent, "Von wem es kommt. Ein neuer Name wird angelegt.", _generalTab),
                FormFields.Pair(
                    _fields.Add(nameof(DocumentInput.DocumentType), "Dokumenttyp", _type, tab: _generalTab),
                    _fields.Add(nameof(DocumentInput.Project), "Projekt", _project, tab: _generalTab)),
                _fields.Add(nameof(DocumentInput.Tags), "Tags", _tags, tab: _generalTab),
            },
        };
        _invoiceTab.Content = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                FormFields.Pair(
                    _fields.Add(nameof(DocumentInput.GrossAmount), "Brutto", _gross, "Der Betrag, der zu zahlen ist. Zwei der drei Beträge ergeben den dritten.", _invoiceTab),
                    _fields.Add(nameof(DocumentInput.Currency), "Währung", _currency, tab: _invoiceTab)),
                FormFields.Pair(
                    _fields.Add(nameof(DocumentInput.NetAmount), "Netto", _net, tab: _invoiceTab),
                    _fields.Add(nameof(DocumentInput.TaxAmount), "Steuer", _tax, tab: _invoiceTab)),
                FormFields.Pair(
                    _fields.Add(nameof(DocumentInput.InvoiceNumber), "Rechnungsnummer", _invoiceNumber, tab: _invoiceTab),
                    _fields.Add(nameof(DocumentInput.DueDate), "Fällig am", _due, tab: _invoiceTab)),
            },
        };
        _text.Use(TextBox.FontFamilyProperty, "Mat.Mono");
        _textTab.Content = _text;
        _plannedPath.Themed("MatText.Muted");
        _openFile.Click += async (_, _) => await OpenFileAsync(reveal: false);
        _reveal.Click += async (_, _) => await OpenFileAsync(reveal: true);
        _fileTab.Content = new StackPanel { Spacing = 12, Children = { _fileFacts, _plannedPath, new ActionBar { Children = { _openFile, _reveal } } } };
        _tabs.Items.Add(_generalTab);
        _tabs.Items.Add(_invoiceTab);
        _tabs.Items.Add(_textTab);
        _tabs.Items.Add(_fileTab);
        _title.TextChanged += (_, _) => ShowPlannedPath();
        _correspondent.TextChanged += (_, _) => ShowPlannedPath();
        _type.TextChanged += (_, _) => ShowPlannedPath();
        _date.TextChanged += (_, _) => ShowPlannedPath();

        // the pages
        var zoomOut = IconButton("zoom-out", "Verkleinern");
        var zoomIn = IconButton("zoom-in", "Vergrößern");
        var fit = IconButton("columns", "Seitenbreite");
        zoomOut.Click += (_, _) => SetZoom(_zoom / 1.25);
        zoomIn.Click += (_, _) => SetZoom(_zoom * 1.25);
        fit.Click += (_, _) => SetZoom(1);
        _pageInfo.Themed("MatText.Muted");
        var pageBar = new DockPanel { Margin = new Thickness(12, 8), Children = { Ui.Docked(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { zoomOut, _zoomText, zoomIn, fit } }, Dock.Right), _pageInfo } };
        _pageScroll.Content = _pages;
        _pageScroll.ScrollChanged += (_, _) => DrawVisiblePages();
        _pageScroll.SizeChanged += (_, e) =>
        {
            if (Math.Abs(e.PreviousSize.Width - e.NewSize.Width) > 24)
            {
                LayoutPages();
            }
        };
        var viewer = new Border { ClipToBounds = true, Padding = new Thickness(0), Child = new DockPanel { Children = { Ui.Docked(pageBar, Dock.Top), _pageScroll } } }.Themed("MatCard");
        viewer.Use(Border.BackgroundProperty, "Mat.Surface2");

        var form = PageFrame.FormBody(_tabs, 640);
        var split = new Grid { ColumnDefinitions = new ColumnDefinitions("5*,16,4*") };
        split.Children.Add(Ui.Cell(viewer, 0, 0));
        split.Children.Add(Ui.Cell(new GridSplitter { Background = Brushes.Transparent, ResizeDirection = GridResizeDirection.Columns }, 0, 1));
        split.Children.Add(Ui.Cell(form, 0, 2));

        _review.Click += async (_, _) => await SaveAsync(review: true);
        _save.Click += async (_, _) => await SaveAsync(review: false);
        _back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        _trash.Click += async (_, _) => await TrashAsync();
        _previous.Click += (_, _) => Step(-1);
        _next.Click += (_, _) => Step(1);
        _frame.AddHeaderButton(_previous);
        _frame.AddHeaderButton(_next);
        _frame.Body = split;
        _web.Click += (_, _) =>
        {
            if (_document is not null && DocumentService.WebUrl(_document) is { } url)
            {
                Ui.OpenExternal(url);
            }
        };
        _block.Click += async (_, _) => await BlockAsync();
        var actions = new ActionBar { Children = { _review, _save, _back, _web, _trash, _block } };
        ActionBar.SetSeparated(_trash, true);
        _frame.SetFooter(actions);
        Content = _frame;
        KeyDown += (_, e) =>
        {
            if (e.KeyModifiers == KeyModifiers.Alt && e.Key is Key.Left or Key.Right)
            {
                e.Handled = true;
                Step(e.Key == Key.Left ? -1 : 1);
            }
            else if (e.KeyModifiers.HasFlag(Ui.CommandKey.Modifier) && e.Key == Key.S)
            {
                e.Handled = true;
                _ = SaveAsync(review: false);
            }
        };
    }

    /// <summary>Called after the document went into the trash.</summary>
    public Action? Trashed { get; set; }

    public DocumentRecord? Document => _document;

    internal Button WebButton => _web;

    internal Button BlockButton => _block;

    internal TextBox TitleBox => _title;

    internal NameBox CorrespondentBox => _correspondent;

    internal TextBox GrossBox => _gross;

    internal TagEditor TagBox => _tags;

    internal TabControl Tabs => _tabs;

    internal Button ReviewButton => _review;

    internal Button SaveButton => _save;

    internal Border SuggestionCard => _suggestionCard;

    internal int PageCount => _pages.Children.Count;

    public void ShowMessage(string message, InfoSeverity severity) => _frame.Message.Show(message, severity);

    /// <summary>Shows a document; <paramref name="list"/> is the list it came from (previous and next).</summary>
    public void Load(long id, IReadOnlyList<long> list)
    {
        _list = list;
        _frame.Message.Hide();
        _fields.Clear();
        _document = DocumentService.Find(id);
        if (_document is null)
        {
            _frame.TitleText.Text = "Dokument";
            _frame.Message.Show("Dieses Dokument gibt es nicht mehr.", InfoSeverity.Warning);
            return;
        }

        Fill(_document);
        _tabs.SelectedIndex = 0;
        _zoom = 1;
        _ = LoadPagesAsync(_document);
    }

    private void Fill(DocumentRecord document)
    {
        var meta = document.Meta;
        _frame.TitleText.Text = document.DisplayTitle;
        _frame.Subtitle = string.Join(" · ", new[]
        {
            meta.Reviewed ? null : "Im Eingang",
            meta.Correspondent,
            meta.DocumentType,
            document.EffectiveDate.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
        }.Where(part => !string.IsNullOrEmpty(part)));
        _title.Text = meta.Title;
        _date.Value = meta.Date;
        _correspondent.Value = meta.Correspondent;
        _type.Value = meta.DocumentType;
        _project.Value = meta.Project;
        _tags.Tags = meta.Tags;
        _asn.Text = meta.ArchiveSerialNumber?.ToString(CultureInfo.InvariantCulture) ?? "";
        _net.Text = Money(meta.NetAmount);
        _tax.Text = Money(meta.TaxAmount);
        _gross.Text = Money(meta.GrossAmount);
        _currency.Text = meta.Currency ?? "";
        _invoiceNumber.Text = meta.InvoiceNumber ?? "";
        _due.Value = meta.DueDate;
        _text.Text = DocumentService.GetText(document.Id) is { Length: > 0 } text ? text : document.HasText ? "Kein Text erkannt." : "Der Text wird gerade gelesen …";

        var canWrite = LibraryService.CanWrite;
        var canFile = canWrite && DocumentService.CanChangeFiling;
        _title.IsReadOnly = !canFile;
        _date.IsReadOnly = !canFile;
        _correspondent.IsEnabled = _type.IsEnabled = _project.IsEnabled = canFile;
        _asn.IsReadOnly = !canFile;
        _tags.IsReadOnly = !canWrite;
        _net.IsReadOnly = _tax.IsReadOnly = _gross.IsReadOnly = _currency.IsReadOnly = _invoiceNumber.IsReadOnly = !canWrite || meta.IsEInvoice;
        _due.IsReadOnly = !canWrite || meta.IsEInvoice;
        _review.IsVisible = canFile && !meta.Reviewed;
        _save.IsEnabled = canWrite;
        _save.Theme = _review.IsVisible ? Ui.Theme("MatButton.Ghost") : Ui.Theme("MatButton.Primary");
        _save.Classes.Set("primary", !_review.IsVisible);
        _trash.IsVisible = DocumentService.CanDelete;
        _trash.IsEnabled = canWrite && !AccessPolicy.IsDeleteDisabled;
        _trash.Content = new IconLabel { Icon = "trash", Text = DocumentService.HasTrash ? "Papierkorb" : "Löschen" };
        _block.IsVisible = DocumentService.CanBlock;
        _block.IsEnabled = _trash.IsEnabled;
        _reveal.IsVisible = LibraryService.CurrentRoot is not null;
        _web.IsVisible = DocumentService.WebUrl(document) is not null;
        var index = _list.ToList().IndexOf(document.Id);
        _previous.IsEnabled = index > 0;
        _next.IsEnabled = index >= 0 && index < _list.Count - 1;
        if (!canFile && canWrite)
        {
            _frame.Message.Show("Titel, Datum, Korrespondent, Typ und Projekt änderst du in MatPaper selbst; Tags und Beträge hier.", InfoSeverity.Info);
        }
        else if (meta.IsEInvoice)
        {
            _frame.Message.Show("Eine E-Rechnung: ihre Beträge sind die des Rechnungsstellers und bleiben, wie sie sind.", InfoSeverity.Info);
        }

        FillFileFacts(document);
        ShowSuggestion(document);
        ShowPlannedPath();
    }

    private void FillFileFacts(DocumentRecord document)
    {
        _fileFacts.Children.Clear();
        void Fact(string label, string value)
        {
            var text = new SelectableTextBlock { Text = value, TextWrapping = TextWrapping.Wrap };
            _fileFacts.Children.Add(new StackPanel { Spacing = 2, Children = { Ui.Text(label, "MatText.FieldLabel"), text } });
        }

        Fact(LibraryService.CurrentRoot is null ? "Dokument in MatPaper" : "Liegt in der Bibliothek unter", document.RemoteId.Length > 0 ? $"Nr. {document.RemoteId} · {document.FileName}" : document.Path);
        Fact("Ursprünglicher Name", document.Meta.OriginalFileName ?? document.FileName);
        Fact("Art und Größe", $"{DocumentImages.KindLabel(document)} · {Formats.Bytes(document.Size)}" + (document.PageCount > 0 ? $" · {document.PageCount} {(document.PageCount == 1 ? "Seite" : "Seiten")}" : ""));
        Fact("Hinzugefügt", Formats.When(document.AddedDate));
        if (document.ContentHash.Length > 0)
        {
            Fact("Prüfsumme (SHA-256)", document.ContentHash);
        }
    }

    private void ShowSuggestion(DocumentRecord document)
    {
        _suggestion = null;
        _suggestionCard.IsVisible = false;
        if (document.Meta.Reviewed || !LibraryService.CanWrite || !DocumentService.CanChangeFiling || !document.HasText)
        {
            return;
        }

        var suggestion = DocumentService.Suggest(document.Id);
        var parts = new List<string>();
        if (suggestion.Correspondent is { } correspondent && correspondent != document.Meta.Correspondent)
        {
            parts.Add($"Korrespondent {correspondent}");
        }

        if (suggestion.DocumentType is { } type && type != document.Meta.DocumentType)
        {
            parts.Add($"Typ {type}");
        }

        if (suggestion.Date is { } date && date != document.Meta.Date)
        {
            parts.Add($"Datum {date:dd.MM.yyyy}");
        }

        if (suggestion.GrossAmount is { } gross && gross != document.Meta.GrossAmount)
        {
            parts.Add($"Betrag {gross.ToString("N2", Formats.German)} {suggestion.Currency}");
        }

        if (parts.Count == 0)
        {
            return;
        }

        _suggestion = suggestion;
        _suggestionText.Text = string.Join(" · ", parts);
        _suggestionCard.IsVisible = true;
    }

    private void ApplySuggestion()
    {
        if (_suggestion is not { } suggestion)
        {
            return;
        }

        _correspondent.Value = suggestion.Correspondent ?? _correspondent.Value;
        _type.Value = suggestion.DocumentType ?? _type.Value;
        if (suggestion.Date is { } date)
        {
            _date.Value = date;
        }

        if (suggestion.GrossAmount is { } gross)
        {
            _gross.Text = Money(gross);
            _currency.Text = suggestion.Currency ?? "EUR";
        }

        if (suggestion.InvoiceNumber is { } number && string.IsNullOrWhiteSpace(_invoiceNumber.Text))
        {
            _invoiceNumber.Text = number;
        }

        if (suggestion.Title is { } title && (string.IsNullOrWhiteSpace(_title.Text) || _title.Text == Path.GetFileNameWithoutExtension(_document?.FileName)))
        {
            _title.Text = title;
        }

        _suggestionCard.IsVisible = false;
    }

    private void ShowPlannedPath()
    {
        if (_document is null || !TryInput(out var input, quiet: true))
        {
            _plannedPath.IsVisible = false;
            return;
        }

        var planned = DocumentService.PlannedPath(_document, input with { Reviewed = true });
        _plannedPath.IsVisible = planned is not null;
        _plannedPath.Text = planned is null ? "" : _document.Meta.Reviewed && planned == _document.Path
            ? "Liegt, wo die Ablagevorlage es hinlegt."
            : $"Beim Übernehmen kommt es nach: {planned}";
    }

    private async Task SaveAsync(bool review)
    {
        if (_document is null)
        {
            return;
        }

        _fields.Clear();
        _frame.Message.Hide();
        if (!TryInput(out var input, quiet: false))
        {
            return;
        }

        try
        {
            var saved = await DocumentService.SaveAsync(input with { Reviewed = review });
            _document = saved;
            Fill(saved);
            _frame.Message.Show(review ? $"Übernommen und abgelegt: {saved.Path}" : "Gespeichert.", InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            if (!_fields.ShowError(exception.Field, exception.Message))
            {
                _frame.Message.Show(exception.Message, InfoSeverity.Error);
            }
        }
    }

    private bool TryInput(out DocumentInput input, bool quiet)
    {
        input = new DocumentInput();
        if (_document is null)
        {
            return false;
        }

        if (!_date.TryValue(out var date) || !_due.TryValue(out var due))
        {
            if (!quiet)
            {
                _fields.ShowError(_date.TryValue(out _) ? nameof(DocumentInput.DueDate) : nameof(DocumentInput.Date), "Gib das Datum als TT.MM.JJJJ an, z. B. 14.03.2026.");
            }

            return false;
        }

        if (!TryMoney(_net, nameof(DocumentInput.NetAmount), quiet, out var net) || !TryMoney(_tax, nameof(DocumentInput.TaxAmount), quiet, out var tax) ||
            !TryMoney(_gross, nameof(DocumentInput.GrossAmount), quiet, out var gross))
        {
            return false;
        }

        long? asn = null;
        if (!string.IsNullOrWhiteSpace(_asn.Text))
        {
            if (!long.TryParse(_asn.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
            {
                if (!quiet)
                {
                    _fields.ShowError(nameof(DocumentInput.ArchiveSerialNumber), "Die Archivnummer ist eine Zahl.");
                }

                return false;
            }

            asn = number;
        }

        input = new DocumentInput
        {
            Id = _document.Id,
            Title = _title.Text ?? "",
            Date = date,
            Correspondent = _correspondent.Value,
            DocumentType = _type.Value,
            Project = _project.Value,
            Tags = _tags.Tags,
            ArchiveSerialNumber = asn,
            InvoiceNumber = _invoiceNumber.Text,
            NetAmount = net,
            TaxAmount = tax,
            GrossAmount = gross,
            Currency = _currency.Text,
            DueDate = due,
        };
        return true;
    }

    private bool TryMoney(TextBox box, string field, bool quiet, out decimal? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(box.Text))
        {
            return true;
        }

        if (Core.Documents.DocumentAnalyzer.ParseAmount(box.Text.Replace("€", "", StringComparison.Ordinal).Trim()) is { } amount)
        {
            value = amount;
            return true;
        }

        if (!quiet)
        {
            _fields.ShowError(field, "Gib einen Betrag an, z. B. 119,00.");
        }

        return false;
    }

    private static string Money(decimal? value) => value?.ToString("N2", Formats.German) ?? "";

    private async Task TrashAsync()
    {
        if (_document is not { } document || !await DeleteQuestions.AskTrashAsync(this, $"„{document.DisplayTitle}“", many: false))
        {
            return;
        }

        try
        {
            await DocumentService.TrashAsync([document.Id]);
            Trashed?.Invoke();
        }
        catch (BusinessException exception)
        {
            _frame.Message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private async Task BlockAsync()
    {
        if (_document is not { } document || !await DeleteQuestions.AskBlockAsync(this, $"„{document.DisplayTitle}“"))
        {
            return;
        }

        try
        {
            await DocumentService.BlockAsync([document.Id]);
            Trashed?.Invoke();
        }
        catch (BusinessException exception)
        {
            _frame.Message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private async Task OpenFileAsync(bool reveal)
    {
        if (_document is null)
        {
            return;
        }

        try
        {
            var local = await DocumentService.GetLocalFileAsync(_document.Id);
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
            _frame.Message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private void Step(int direction)
    {
        if (_document is null)
        {
            return;
        }

        var index = _list.ToList().IndexOf(_document.Id) + direction;
        if (index >= 0 && index < _list.Count)
        {
            Load(_list[index], _list);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- pages

    private async Task LoadPagesAsync(DocumentRecord document)
    {
        var version = ++_loadVersion;
        _pages.Children.Clear();
        _pageInfo.Text = "Lädt …";
        int count;
        try
        {
            count = await PreviewService.PageCountAsync(document);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or BusinessException or Core.Platform.StorageException
                                              or DllNotFoundException)
        {
            if (version == _loadVersion)
            {
                _pageInfo.Text = "";
                _pages.Children.Add(Placeholder($"Die Seiten lassen sich nicht zeigen: {exception.Message}"));
            }

            return;
        }

        if (version != _loadVersion)
        {
            return;
        }

        if (count == 0)
        {
            _pageInfo.Text = DocumentImages.KindLabel(document);
            _pages.Children.Add(Placeholder("Für diese Art von Datei gibt es keine Vorschau. „Mit Programm öffnen“ zeigt sie."));
            return;
        }

        _pageInfo.Text = count == 1 ? "1 Seite" : $"{count} Seiten";
        for (var index = 0; index < Math.Min(count, 500); index++)
        {
            var frame = new Border { BoxShadow = BoxShadows.Parse("0 1 4 0 #33000000"), Tag = index, Background = Brushes.White };
            AutomationProperties.SetName(frame, $"Seite {index + 1}");
            _pages.Children.Add(frame);
        }

        LayoutPages();
    }

    private static Control Placeholder(string text) => new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 360, Margin = new Thickness(24, 60), TextAlignment = TextAlignment.Center }.Themed("MatText.Muted");

    private double PageWidth => Math.Max(200, (_pageScroll.Bounds.Width > 0 ? _pageScroll.Bounds.Width : 640) - 48) * _zoom;

    private void SetZoom(double zoom)
    {
        _zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        LayoutPages();
    }

    /// <summary>Every page gets its size (A4 until drawn); the ones in view are drawn at that width.</summary>
    private void LayoutPages()
    {
        _zoomText.Text = Formats.Percent(_zoom / 1);
        var width = PageWidth;
        foreach (var frame in _pages.Children.OfType<Border>().Where(frame => frame.Tag is int))
        {
            var ratio = frame.Child is Image { Source: { } source } ? source.Size.Height / source.Size.Width : 1.414;
            frame.Width = width;
            frame.Height = width * ratio;
            if (frame.Child is Image image && image.Tag is int drawnWidth && Math.Abs(drawnWidth - width) > 40)
            {
                image.Tag = null; // drawn again sharper
            }
        }

        Avalonia.Threading.Dispatcher.UIThread.Post(DrawVisiblePages, Avalonia.Threading.DispatcherPriority.Background);
    }

    private void DrawVisiblePages()
    {
        if (_document is not { } document)
        {
            return;
        }

        var top = _pageScroll.Offset.Y;
        var bottom = top + _pageScroll.Viewport.Height + 400;
        foreach (var frame in _pages.Children.OfType<Border>())
        {
            if (frame.Tag is not int index || frame.Bounds.Bottom < top - 400 || frame.Bounds.Top > bottom || frame.Child is Image { Tag: int })
            {
                continue;
            }

            _ = DrawPageAsync(document, frame, index, _loadVersion);
        }
    }

    private async Task DrawPageAsync(DocumentRecord document, Border frame, int index, int version)
    {
        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var width = (int)Math.Round(PageWidth * scaling);
        var placeholder = new Image { Tag = width };
        frame.Child = frame.Child as Image ?? placeholder;
        if (frame.Child is Image marker)
        {
            marker.Tag = width;
        }

        try
        {
            var page = await PreviewService.RenderPageAsync(document, index, width);
            if (page is null || version != _loadVersion)
            {
                return;
            }

            var bitmap = DocumentImages.ToBitmap(page);
            frame.Child = new Image { Source = bitmap, Tag = width, Stretch = Stretch.Uniform };
            frame.Height = frame.Width * page.Height / page.Width;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or BusinessException or Core.Platform.StorageException or ArgumentOutOfRangeException
                                              or DllNotFoundException)
        {
            frame.Child = Placeholder($"Seite {index + 1}: {exception.Message}");
        }
    }

    private static Button IconButton(string icon, string name)
    {
        var button = new Button { Content = new MatIcon { Icon = icon, Size = 16 } }.Themed("MatButton.Icon");
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
        return button;
    }
}
