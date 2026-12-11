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
/// date, correspondent, type and project are read-only in an older MatPaper; a MatPaper of today fills its inbox itself: the card "Vom MatPaper-Server vorgeschlagen"
/// (its proposals, storage location, keep/refile, Neu analysieren, Texterkennung starten, Ignorieren / Wiederherstellen) replaces ThixPaper's suggestions, the
/// Rechnung tab shows the e-invoice facts and saves its XML, the Datei tab owner, common area, storage location and the public links; a document MatPaper
/// lets the person only see is read-only.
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
    private readonly Border _libraryCard = new() { IsVisible = false, Margin = new Thickness(0, 0, 0, 12) };
    private readonly MatIcon _libraryIcon = new() { Icon = "sparkles", Size = 16 };
    private readonly TextBlock _libraryTitle = new() { FontWeight = FontWeight.SemiBold };
    private readonly TextBlock _libraryText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly WrapPanel _proposals = new();
    private readonly ComboBox _storageLocation = new() { MinWidth = 240 };
    private readonly ComboBox _filingMode = new() { MinWidth = 240, ItemsSource = new[] { "Bleibt, wo die Datei liegt", "Nach der Vorlage des Speicherorts ablegen" }, SelectedIndex = 0 };
    private readonly StackPanel _takeOver = new() { Spacing = 4 };
    private readonly CheckBox _overwrite = new() { Content = "Vorhandene Angaben überschreiben", VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _analyze = Ui.Button("refresh", "Neu analysieren");
    private readonly Button _startRecognition = Ui.Button("play", "Texterkennung starten");
    private readonly Button _ignore = Ui.Button("eye-off", "Ignorieren");
    private readonly Button _unignore = Ui.Button("restore", "Wiederherstellen");
    private readonly StackPanel _invoiceFacts = new() { Spacing = 10 };
    private readonly Button _saveXml = Ui.Button("download", "E-Rechnung (XML) speichern …");
    private readonly StackPanel _sharePanel = new() { Spacing = 8, IsVisible = false };
    private readonly StackPanel _shareLinks = new() { Spacing = 6 };
    private readonly DateBox _shareExpires = new("Gültig bis");
    private readonly Button _createLink = Ui.Button("link", "Link erstellen");
    private readonly Button _nextAsn = IconButton("plus", "Nächste freie Nummer");
    private readonly MatFormField _asnField;
    private readonly MatFormField _projectField;
    private IReadOnlyList<StorageLocation> _locations = [];
    private int _libraryVersion;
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

        // MatPaper's inbox: its values are the suggestion, its proposals, analyse again, ignore, where it is filed
        AutomationProperties.SetName(_storageLocation, "Speicherort");
        AutomationProperties.SetName(_filingMode, "Ablage der Datei");
        _libraryText.Themed("MatText.Muted");
        _takeOver.Children.Add(FormFields.Pair(
            _fields.Add(nameof(DocumentInput.StorageLocationId), "Speicherort", _storageLocation, "Wohin MatPaper es beim Übernehmen ablegt.", _generalTab),
            _fields.Add(nameof(DocumentInput.Filing), "Datei", _filingMode, "Für eine Datei, die MatPaper in einem Speicherort gefunden hat.", _generalTab)));
        _analyze.Click += async (_, _) => await RunOnServerAsync(id => DocumentService.AnalyzeAsync(id, _overwrite.IsChecked == true), "Der MatPaper-Server hat es neu analysiert.");
        _startRecognition.Click += async (_, _) => await RunOnServerAsync(id => DocumentService.StartRecognitionAsync(id), "Die Texterkennung ist gestartet.");
        _ignore.Click += async (_, _) => await SetIgnoredAsync(true);
        _unignore.Click += async (_, _) => await SetIgnoredAsync(false);
        _libraryCard.Child = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _libraryIcon, _libraryTitle } },
                _libraryText,
                _proposals,
                _takeOver,
                new ActionBar { Children = { _analyze, _overwrite, _startRecognition, _ignore, _unignore } },
            },
        };
        _libraryCard.Themed("MatCard");
        _libraryCard.Padding = new Thickness(16);

        _nextAsn.Margin = new Thickness(6, 0, 0, 0);
        _nextAsn.Click += async (_, _) => await NextArchiveNumberAsync();
        _asnField = _fields.Add(nameof(DocumentInput.ArchiveSerialNumber), "Archivnummer", new DockPanel { Children = { Ui.Docked(_nextAsn, Dock.Right), _asn } },
            "Die Nummer des Papieroriginals (ASN).", _generalTab);
        _projectField = _fields.Add(nameof(DocumentInput.Project), "Projekt", _project, tab: _generalTab);
        _generalTab.Content = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                _suggestionCard,
                _libraryCard,
                _fields.Add(nameof(DocumentInput.Title), "Titel", _title, tab: _generalTab),
                FormFields.Pair(_fields.Add(nameof(DocumentInput.Date), "Datum", _date, "Das Datum des Schreibens.", _generalTab), _asnField),
                _fields.Add(nameof(DocumentInput.Correspondent), "Korrespondent", _correspondent, "Von wem es kommt. Ein neuer Name wird angelegt.", _generalTab),
                FormFields.Pair(_fields.Add(nameof(DocumentInput.DocumentType), "Dokumenttyp", _type, tab: _generalTab), _projectField),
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
                _invoiceFacts,
                new ActionBar { Children = { _saveXml } },
            },
        };
        _saveXml.Click += async (_, _) => await SaveXmlAsync();
        _text.Use(TextBox.FontFamilyProperty, "Mat.Mono");
        _textTab.Content = _text;
        _plannedPath.Themed("MatText.Muted");
        _openFile.Click += async (_, _) => await OpenFileAsync(reveal: false);
        _reveal.Click += async (_, _) => await OpenFileAsync(reveal: true);

        // the public links of a MatPaper document (its owner)
        _createLink.Click += async (_, _) => await CreateLinkAsync();
        _sharePanel.Children.Add(FormFields.Section("Öffentliche Links"));
        _sharePanel.Children.Add(Ui.Text("Wer einen Link hat, sieht und lädt das Dokument ohne Anmeldung – bis er abläuft oder gelöscht wird.", "MatText.Muted"));
        _sharePanel.Children.Add(_shareLinks);
        _sharePanel.Children.Add(new DockPanel
        {
            Children =
            {
                Ui.Docked(new ActionBar { Children = { _createLink }, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Bottom }, Dock.Right),
                _fields.Add("Expires", "Gültig bis", _shareExpires, "Leer: ohne Ablauf.", _fileTab),
            },
        });
        _fileTab.Content = new StackPanel { Spacing = 12, Children = { _fileFacts, _plannedPath, new ActionBar { Children = { _openFile, _reveal } }, _sharePanel } };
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

    internal Border LibraryCard => _libraryCard;

    internal TextBlock LibraryTitle => _libraryTitle;

    internal TextBlock LibraryText => _libraryText;

    internal WrapPanel Proposals => _proposals;

    internal ComboBox StorageLocationBox => _storageLocation;

    internal Button IgnoreButton => _ignore;

    internal Button UnignoreButton => _unignore;

    internal Button AnalyzeButton => _analyze;

    internal TextBox ArchiveNumberBox => _asn;

    internal MatFormField ArchiveNumberField => _asnField;

    internal Button NextArchiveNumberButton => _nextAsn;

    internal StackPanel InvoiceFacts => _invoiceFacts;

    internal Button SaveXmlButton => _saveXml;

    internal StackPanel SharePanel => _sharePanel;

    internal StackPanel ShareLinks => _shareLinks;

    internal DateBox ShareExpiresBox => _shareExpires;

    internal Button CreateLinkButton => _createLink;

    internal StackPanel FileFacts => _fileFacts;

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

        // MatPaper decides per document: canEdit (else everything read-only), isOwner (delete, block, share)
        var canWrite = LibraryService.CanWrite && document.CanEdit;
        var canFile = canWrite && DocumentService.CanChangeFiling;
        _title.IsReadOnly = !canFile;
        _date.IsReadOnly = !canFile;
        _correspondent.IsEnabled = _type.IsEnabled = _project.IsEnabled = canFile;
        _asn.IsReadOnly = !canFile;
        _asnField.IsVisible = DocumentService.HasArchiveNumbers;
        _nextAsn.IsVisible = canFile;
        _projectField.Hint = DocumentService.ProjectsMustExist ? "Nur ein Projekt, das es auf dem MatPaper-Server schon gibt – er legt Projekte nicht über ein Dokument an." : null;
        _tags.IsReadOnly = !canWrite;
        _net.IsReadOnly = _tax.IsReadOnly = _gross.IsReadOnly = _currency.IsReadOnly = _invoiceNumber.IsReadOnly = !canWrite || meta.IsEInvoice;
        _due.IsReadOnly = !canWrite || meta.IsEInvoice;
        _review.IsVisible = canFile && !meta.Reviewed && !document.IsIgnored;
        _review.IsEnabled = document.Remote?.IsBeingRead != true;
        _save.IsEnabled = canWrite;
        _save.Theme = _review.IsVisible ? Ui.Theme("MatButton.Ghost") : Ui.Theme("MatButton.Primary");
        _save.Classes.Set("primary", !_review.IsVisible);
        _trash.IsVisible = DocumentService.CanDelete;
        _trash.IsEnabled = LibraryService.CanWrite && document.IsOwner && !AccessPolicy.IsDeleteDisabled;
        _trash.Content = new IconLabel { Icon = "trash", Text = DocumentService.HasTrash ? "Papierkorb" : "Löschen" };
        _block.IsVisible = DocumentService.CanBlock;
        _block.IsEnabled = _trash.IsEnabled;
        _reveal.IsVisible = LibraryService.CurrentRoot is not null;
        _web.IsVisible = DocumentService.WebUrl(document) is not null;
        var index = _list.ToList().IndexOf(document.Id);
        _previous.IsEnabled = index > 0;
        _next.IsEnabled = index >= 0 && index < _list.Count - 1;
        if (LibraryService.CanWrite && !document.CanEdit)
        {
            _frame.Message.Show("Dieses Dokument darfst du auf dem MatPaper-Server nur ansehen.", InfoSeverity.Info);
        }
        else if (!canFile && canWrite)
        {
            _frame.Message.Show("Titel, Datum, Korrespondent, Typ und Projekt änderst du auf dem MatPaper-Server im Browser; Tags und Beträge hier.", InfoSeverity.Info);
        }
        else if (meta.IsEInvoice)
        {
            _frame.Message.Show("Eine E-Rechnung: ihre Beträge sind die des Rechnungsstellers und bleiben, wie sie sind.", InfoSeverity.Info);
        }

        FillFileFacts(document);
        FillInvoiceFacts(document);
        if (DocumentService.HasLibraryInbox)
        {
            _suggestion = null;
            _suggestionCard.IsVisible = false;
            ShowLibraryInbox(document, canFile);
        }
        else
        {
            _libraryCard.IsVisible = false;
            ShowSuggestion(document);
        }

        _ = LoadShareLinksAsync(document);
        ShowPlannedPath();
    }

    /// <summary>The e-invoice facts MatPaper read from its data (read-only) and its XML.</summary>
    private void FillInvoiceFacts(DocumentRecord document)
    {
        _invoiceFacts.Children.Clear();
        var facts = document.Remote;
        _saveXml.IsVisible = facts?.HasXml == true;
        if (facts is not { HasInvoiceFacts: true })
        {
            _invoiceFacts.IsVisible = false;
            return;
        }

        _invoiceFacts.IsVisible = true;
        _invoiceFacts.Children.Add(FormFields.Section("Aus der E-Rechnung"));
        AddFact(_invoiceFacts, "USt-IdNr. des Rechnungsstellers", facts.SellerVatId);
        AddFact(_invoiceFacts, "IBAN des Rechnungsstellers", facts.SellerIban);
        AddFact(_invoiceFacts, "Rechnungsempfänger", facts.BuyerName);
        AddFact(_invoiceFacts, "Leitweg-ID / Käuferreferenz", facts.BuyerReference);
    }

    private static void AddFact(Panel panel, string label, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        panel.Children.Add(new StackPanel { Spacing = 2, Children = { Ui.Text(label, "MatText.FieldLabel"), new SelectableTextBlock { Text = value, TextWrapping = TextWrapping.Wrap } } });
    }

    /// <summary>
    /// A document of MatPaper's inbox: MatPaper filled correspondent, type, date and amounts itself – they are its suggestion. The card says so, offers its
    /// proposals (new correspondent names, an existing one, the ASN on a label), "Neu analysieren", "Texterkennung starten" for a found file, "Ignorieren", the
    /// storage location and keep/refile for "Übernehmen"; an ignored document gets "Wiederherstellen".
    /// </summary>
    private void ShowLibraryInbox(DocumentRecord document, bool canFile)
    {
        var version = ++_libraryVersion;
        _proposals.Children.Clear();
        var pending = !document.Meta.Reviewed && !document.IsIgnored;
        _libraryCard.IsVisible = pending || document.IsIgnored;
        if (!_libraryCard.IsVisible)
        {
            return;
        }

        var processing = document.Remote?.Processing ?? DocumentProcessing.Done;
        _libraryIcon.Icon = document.IsIgnored ? "eye-off" : "sparkles";
        _libraryTitle.Text = document.IsIgnored ? "Ignoriert" : "Vom MatPaper-Server vorgeschlagen";
        _libraryText.Text = document.IsIgnored
            ? "Der MatPaper-Server bietet dieses Dokument nicht wieder an. „Wiederherstellen“ holt es in den Eingang zurück."
            : processing switch
            {
                DocumentProcessing.Queued or DocumentProcessing.Running => "Der MatPaper-Server liest den Text noch – übernehmen lässt es sich, sobald er gelesen ist.",
                DocumentProcessing.Deferred => "Eine Datei, die der MatPaper-Server in einem Speicherort gefunden hat; ihr Text ist noch nicht gelesen. „Texterkennung starten“ liest ihn jetzt, „Übernehmen“ auch.",
                DocumentProcessing.Failed => "Die Texterkennung auf dem MatPaper-Server ist fehlgeschlagen – trage die Angaben selbst ein.",
                _ => "Der MatPaper-Server hat Korrespondent, Typ, Datum und Beträge aus dem Text eingetragen. Prüfe sie und übernimm das Dokument.",
            };
        _takeOver.IsVisible = pending && canFile;
        _analyze.IsVisible = _overwrite.IsVisible = pending && canFile;
        _startRecognition.IsVisible = pending && canFile && processing == DocumentProcessing.Deferred;
        _ignore.IsVisible = pending && canFile;
        _unignore.IsVisible = document.IsIgnored && canFile;
        if (pending)
        {
            _ = LoadLibraryInboxAsync(document, canFile, version);
        }
    }

    private async Task LoadLibraryInboxAsync(DocumentRecord document, bool canFile, int version)
    {
        try
        {
            var proposals = await DocumentService.GetProposalsAsync(document.Id);
            var locations = canFile ? await DocumentService.ListStorageLocationsAsync() : [];
            if (version != _libraryVersion)
            {
                return;
            }

            _locations = locations;
            _storageLocation.ItemsSource = locations.Select(location => location.Name).ToList();
            var meant = locations.ToList().FindIndex(location => location.Id == document.Remote?.StorageLocationId);
            _storageLocation.SelectedIndex = locations.Count == 0 ? -1 : Math.Max(0, meant);
            _filingMode.SelectedIndex = 0;
            if (!canFile)
            {
                return;
            }

            foreach (var name in proposals.NewCorrespondents)
            {
                _proposals.Children.Add(Proposal("user", $"Neuer Korrespondent: {name}", () => _correspondent.Value = name));
            }

            if (proposals.ExistingCorrespondent is { } existing && !existing.Equals(_correspondent.Value, StringComparison.CurrentCultureIgnoreCase))
            {
                _proposals.Children.Add(Proposal("user", $"Korrespondent: {existing}", () => _correspondent.Value = existing));
            }

            if (proposals.ArchiveSerialNumber is { } asn && DocumentService.HasArchiveNumbers && asn.ToString(CultureInfo.InvariantCulture) != _asn.Text)
            {
                _proposals.Children.Add(Proposal("tag", $"Archivnummer vom Etikett: {asn}", () => _asn.Text = asn.ToString(CultureInfo.InvariantCulture)));
            }
        }
        catch (BusinessException exception)
        {
            if (version == _libraryVersion)
            {
                _libraryText.Text = exception.Message;
            }
        }
    }

    /// <summary>One proposal of MatPaper: a click fills the field.</summary>
    private Button Proposal(string icon, string text, Action fill)
    {
        var button = Ui.Button(icon, text);
        button.Margin = new Thickness(0, 0, 6, 6);
        button.Click += (_, _) =>
        {
            fill();
            button.IsVisible = false;
        };
        return button;
    }

    private async Task RunOnServerAsync(Func<long, Task<DocumentRecord>> change, string done)
    {
        if (_document is null)
        {
            return;
        }

        _frame.Message.Hide();
        try
        {
            var changed = await change(_document.Id);
            _document = changed;
            Fill(changed);
            _frame.Message.Show(done, InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            _frame.Message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private async Task SetIgnoredAsync(bool ignored)
    {
        if (_document is null)
        {
            return;
        }

        _frame.Message.Hide();
        try
        {
            await DocumentService.SetIgnoredAsync([_document.Id], ignored);
            if (DocumentService.Find(_document.Id) is { } changed)
            {
                _document = changed;
                Fill(changed);
            }

            _frame.Message.Show(ignored ? "Ignoriert – der MatPaper-Server bietet es nicht wieder an." : "Zurück im Eingang.", InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            _frame.Message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private async Task NextArchiveNumberAsync()
    {
        _fields.Clear();
        try
        {
            _asn.Text = (await DocumentService.NextArchiveNumberAsync()).Number.ToString(CultureInfo.InvariantCulture);
        }
        catch (BusinessException exception)
        {
            if (!_fields.ShowError(exception.Field, exception.Message))
            {
                _frame.Message.Show(exception.Message, InfoSeverity.Error);
            }
        }
    }

    private async Task SaveXmlAsync()
    {
        if (_document is not { } document)
        {
            return;
        }

        var name = Path.GetFileNameWithoutExtension(document.Meta.OriginalFileName ?? document.FileName) + ".xml";
        if (await FilePicker.PickSaveAsync(this, "E-Rechnung speichern", name, "XRechnung", "*.xml") is not { } target)
        {
            return;
        }

        try
        {
            await DocumentService.SaveEInvoiceXmlAsync(document.Id, target);
            _frame.Message.Show($"Gespeichert: {target}", InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            _frame.Message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- public links

    private async Task LoadShareLinksAsync(DocumentRecord document)
    {
        _shareLinks.Children.Clear();
        _sharePanel.IsVisible = DocumentService.CanShare && document.IsOwner;
        if (!_sharePanel.IsVisible)
        {
            return;
        }

        IReadOnlyList<ShareLink> links;
        try
        {
            links = await DocumentService.ListShareLinksAsync(document.Id);
        }
        catch (BusinessException exception)
        {
            _shareLinks.Children.Add(Ui.Text(exception.Message, "MatText.Muted"));
            return;
        }

        if (_document?.Id != document.Id)
        {
            return;
        }

        _shareLinks.Children.Clear();
        if (links.Count == 0)
        {
            _shareLinks.Children.Add(Ui.Text("Noch kein Link.", "MatText.Muted"));
        }

        var now = Core.Infrastructure.AppClock.Now;
        foreach (var link in links)
        {
            var copy = IconButton("copy", "Link kopieren");
            copy.Click += async (_, _) =>
            {
                await Ui.CopyTextAsync(this, link.Url);
                _frame.Message.Show("Der Link ist in der Zwischenablage.", InfoSeverity.Success);
            };
            var delete = IconButton("trash", "Link löschen");
            delete.Click += async (_, _) => await DeleteLinkAsync(link);
            var expiry = link.Expires is { } expires
                ? (link.IsExpired(now) ? "abgelaufen am " : "gültig bis ") + expires.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)
                : "ohne Ablauf";
            var url = new SelectableTextBlock { Text = link.Url, TextWrapping = TextWrapping.Wrap };
            var detail = Ui.Text($"{expiry} · erstellt {Formats.When(link.Created)}", "MatText.Muted");
            _shareLinks.Children.Add(new DockPanel
            {
                Tag = link.Id,
                Children =
                {
                    Ui.Docked(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { copy, delete } }, Dock.Right),
                    new StackPanel { Spacing = 2, Children = { url, detail } },
                },
            });
        }
    }

    private async Task CreateLinkAsync()
    {
        if (_document is not { } document)
        {
            return;
        }

        _fields.Clear();
        if (!_shareExpires.TryValue(out var expires))
        {
            _fields.ShowError("Expires", "Gib das Datum als TT.MM.JJJJ an, z. B. 31.12.2026.");
            return;
        }

        try
        {
            var link = await DocumentService.CreateShareLinkAsync(document.Id, expires);
            _shareExpires.Text = "";
            await Ui.CopyTextAsync(this, link.Url);
            _frame.Message.Show("Der Link ist erstellt und in der Zwischenablage.", InfoSeverity.Success);
            await LoadShareLinksAsync(document);
        }
        catch (BusinessException exception)
        {
            if (!_fields.ShowError(exception.Field, exception.Message))
            {
                _frame.Message.Show(exception.Message, InfoSeverity.Error);
            }
        }
    }

    private async Task DeleteLinkAsync(ShareLink link)
    {
        if (_document is not { } document ||
            !await ConfirmDialog.AskAsync(Ui.WindowOf(this), "Link löschen?", "Wer den Link hat, sieht das Dokument danach nicht mehr.", "Löschen", isDestructive: true))
        {
            return;
        }

        try
        {
            await DocumentService.DeleteShareLinkAsync(document.Id, link.Id);
            _frame.Message.Show("Der Link ist gelöscht.", InfoSeverity.Success);
            await LoadShareLinksAsync(document);
        }
        catch (BusinessException exception)
        {
            _frame.Message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private void FillFileFacts(DocumentRecord document)
    {
        _fileFacts.Children.Clear();
        void Fact(string label, string value)
        {
            var text = new SelectableTextBlock { Text = value, TextWrapping = TextWrapping.Wrap };
            _fileFacts.Children.Add(new StackPanel { Spacing = 2, Children = { Ui.Text(label, "MatText.FieldLabel"), text } });
        }

        Fact(LibraryService.CurrentRoot is null ? "Dokument auf dem MatPaper-Server" : "Liegt in der Bibliothek unter", document.RemoteId.Length > 0 ? $"Nr. {document.RemoteId} · {document.FileName}" : document.Path);
        Fact("Ursprünglicher Name", document.Meta.OriginalFileName ?? document.FileName);
        Fact("Art und Größe", $"{DocumentImages.KindLabel(document)} · {Formats.Bytes(document.Size)}" + (document.PageCount > 0 ? $" · {document.PageCount} {(document.PageCount == 1 ? "Seite" : "Seiten")}" : ""));
        Fact("Hinzugefügt", Formats.When(document.AddedDate));
        if (document.Remote is { } facts)
        {
            if (facts.StorageLocation is { } location)
            {
                Fact(document.Meta.Reviewed ? "Speicherort auf dem MatPaper-Server" : "Soll in den Speicherort", location);
            }

            if (facts.Owner is { } owner)
            {
                Fact("Gehört", owner + (facts.IsCommon ? " · gemeinsam (jeder sieht und bearbeitet es)" : ""));
            }
            else if (facts.IsCommon)
            {
                Fact("Gehört", "gemeinsam (jeder sieht und bearbeitet es)");
            }
        }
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

        if (review && DocumentService.HasLibraryInbox)
        {
            // MatPaper's inbox: into the storage location chosen, the found file kept or filed by the template
            input = input with
            {
                StorageLocationId = _storageLocation.SelectedIndex >= 0 && _storageLocation.SelectedIndex < _locations.Count ? _locations[_storageLocation.SelectedIndex].Id : null,
                Filing = _filingMode.SelectedIndex == 1 ? FilingMode.ByTemplate : FilingMode.KeepPlace,
            };
        }

        try
        {
            var saved = await DocumentService.SaveAsync(input with { Reviewed = review });
            _document = saved;
            Fill(saved);
            var filed = saved.Remote?.StorageLocation is { } location ? $"Übernommen und in „{location}“ abgelegt." : $"Übernommen und abgelegt: {saved.Path}";
            _frame.Message.Show(review ? filed : "Gespeichert.", InfoSeverity.Success);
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
