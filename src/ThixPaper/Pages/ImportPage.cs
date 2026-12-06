using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using MatDesktop;
using ThixPaper.Controls;
using ThixPaper.Core.Business;
using ThixPaper.Core.Documents;
using ThixPaper.Core.Models;
using ThixPaper.Dialogs;

namespace ThixPaper.Pages;

/// <summary>
/// Hinzufügen: a large field to drop files and folders on (or choose them), the watched folders of this computer (a scanner's folder: what lands there comes into
/// the inbox by itself) and what the text recognition can do here. Everything added waits in the inbox until it is taken over.
/// </summary>
public sealed class ImportPage : UserControl
{
    private readonly PageFrame _frame = new("Hinzufügen", "Neue Dokumente kommen in den Eingang. Dort prüfst du die erkannten Angaben und übernimmst sie – dann legt ThixPaper sie nach der Vorlage ab.");
    private readonly Border _drop = new() { Padding = new Thickness(24, 40), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(2) };
    private readonly Button _choose = Ui.Button("file-new", "Dateien wählen …", "MatButton.Primary");
    private readonly Button _chooseFolder = Ui.Button("folder-open", "Ordner wählen …");
    private readonly EntryList<string> _watched;
    private readonly Button _addWatched = Ui.Button("plus", "Ordner überwachen …");
    private readonly Button _takeNow = Ui.Button("refresh", "Jetzt abholen");
    private readonly Button _removeWatched = Ui.Button("trash", "Nicht mehr überwachen", "MatButton.Danger");
    private readonly TextBlock _ocr = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Controls.Spinner _working = new() { Width = 18, Height = 18, IsVisible = false };

    public ImportPage()
    {
        _drop.Use(Border.BorderBrushProperty, "Mat.Border");
        _drop.Use(Border.BackgroundProperty, "Mat.Surface2");
        _drop.Child = new StackPanel
        {
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                new MatIcon { Icon = "upload", Size = 34, HorizontalAlignment = HorizontalAlignment.Center },
                new TextBlock { Text = "Dateien oder Ordner hierher ziehen", FontWeight = FontWeight.SemiBold, FontSize = MatTokens.Type.FsLg, HorizontalAlignment = HorizontalAlignment.Center },
                new TextBlock { Text = "PDF, Bilder (JPG, PNG, TIFF), Office-Dateien und Text. Gleiche Dateien, die die Bibliothek schon hat, bleiben draußen.", TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 520 }.Themed("MatText.Muted"),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0), Children = { _choose, _chooseFolder, _working } },
            },
        };
        AutomationProperties.SetName(_drop, "Dateien hierher ziehen");
        DragDrop.SetAllowDrop(_drop, true);
        _drop.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            e.DragEffects = e.DataTransfer.Contains(DataFormat.File) && LibraryService.CanWrite ? DragDropEffects.Copy : DragDropEffects.None;
            _drop.Use(Border.BorderBrushProperty, "Mat.Accent");
        });
        _drop.AddHandler(DragDrop.DragLeaveEvent, (_, _) => _drop.Use(Border.BorderBrushProperty, "Mat.Border"));
        _drop.AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            _drop.Use(Border.BorderBrushProperty, "Mat.Border");
            if (e.DataTransfer.TryGetFiles() is { } items)
            {
                await AddAsync([.. items.Select(item => item.TryGetLocalPath()).OfType<string>()]);
            }
        });
        _choose.Click += async (_, _) => await AddAsync(await FilePicker.PickDocumentsAsync(this, "Dokumente hinzufügen"));
        _chooseFolder.Click += async (_, _) =>
        {
            if (await FolderPicker.PickAsync(this, "Ordner mit Dokumenten wählen") is { } folder)
            {
                await AddAsync([folder]);
            }
        };

        _watched = new EntryList<string>("Ordner suchen", "Überwachte Ordner", () => SettingsService.Get().WatchFolders, (folder, search) => EntryList<string>.Has(folder, search), folder => folder);
        _watched.Table
            .AddColumn("Ordner", "4*", folder => DataTable<string>.TextCell(folder))
            .AddColumn("Zustand", "200", folder => Directory.Exists(folder) ? new StatePill("Wird überwacht", "eye", Tone.Success) : new StatePill("Nicht erreichbar", "alert", Tone.Warning));
        _watched.Table.EmptyText = "Kein Ordner wird überwacht. Ein Scanner, der in einen Ordner speichert, liefert so direkt in den Eingang.";
        _watched.Table.MinHeight = 120;
        _watched.Table.SelectionChanged += (_, _) => UpdateActions();
        _addWatched.Click += async (_, _) =>
        {
            if (await FolderPicker.PickAsync(this, "Ordner überwachen") is { } folder)
            {
                ChangeWatched(folders => [.. folders.Where(existing => !existing.Equals(folder, StringComparison.OrdinalIgnoreCase)), folder]);
            }
        };
        _removeWatched.Click += (_, _) =>
        {
            if (_watched.Table.SelectedItem is { } folder)
            {
                ChangeWatched(folders => [.. folders.Where(existing => existing != folder)]);
            }
        };
        _takeNow.Click += async (_, _) => await RunAsync(async () => Describe(await ImportService.TakeWatchedFilesAsync()));
        ActionBar.SetSeparated(_removeWatched, true);
        _ocr.Themed("MatText.Muted");

        var body = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = new StackPanel
            {
                Spacing = 12,
                MaxWidth = 980,
                HorizontalAlignment = HorizontalAlignment.Left,
                Children =
                {
                    _drop,
                    FormFields.Section("Überwachte Ordner"),
                    new TextBlock { Text = "Neue Dateien in diesen Ordnern kommen von selbst in den Eingang; danach liegen sie dort im Unterordner „Importiert“ (nie gelöscht). Die Liste gilt nur für diesen Computer.", TextWrapping = TextWrapping.Wrap }.Themed("MatText.Muted"),
                    _watched.Table,
                    new ActionBar { Children = { _addWatched, _takeNow, _removeWatched } },
                    FormFields.Section("Texterkennung"),
                    _ocr,
                },
            },
        };
        _frame.Body = body;
        Content = _frame;
        Ui.WhileShown(this, () => { }, () => { }, Refresh);
    }

    public void ShowMessage(string message, InfoSeverity severity) => _frame.Message.Show(message, severity);

    /// <summary>What adding files did, in a sentence.</summary>
    public static string Describe(ImportResult result)
    {
        var parts = new List<string>();
        parts.Add(result.Added.Count switch
        {
            0 => "Nichts Neues",
            1 => "1 Dokument im Eingang",
            var count => $"{count} Dokumente im Eingang",
        });
        if (result.Duplicates.Count > 0)
        {
            parts.Add(result.Duplicates.Count == 1 ? "1 hatte die Bibliothek schon" : $"{result.Duplicates.Count} hatte die Bibliothek schon");
        }

        if (result.Blocked is { Count: > 0 } blocked)
        {
            parts.Add(blocked.Count == 1 ? "1 ist gesperrt" : $"{blocked.Count} sind gesperrt");
        }

        if (result.Failed.Count > 0)
        {
            parts.Add($"nicht aufgenommen: {string.Join("; ", result.Failed.Take(3))}");
        }

        return string.Join(" · ", parts) + ".";
    }

    public void Refresh()
    {
        _watched.Refresh();
        UpdateActions();
        _ocr.Text = $"Scans und Bilder ohne Text liest {TextRecognition.Description}. Die erkannten Texte liegen im Cache der Bibliothek, damit andere Computer sie nicht noch einmal lesen.";
        _frame.ShowTools(LibraryService.Current is not null);
    }

    private async Task AddAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
        {
            return;
        }

        await RunAsync(async () => Describe(await ImportService.AddAsync(paths)));
    }

    private async Task RunAsync(Func<Task<string>> work)
    {
        _working.IsVisible = true;
        _choose.IsEnabled = _chooseFolder.IsEnabled = false;
        try
        {
            ShowMessage(await work(), InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            ShowMessage(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            _working.IsVisible = false;
            UpdateActions();
        }
    }

    private void ChangeWatched(Func<IReadOnlyList<string>, IReadOnlyList<string>> change)
    {
        try
        {
            SettingsService.Update(settings => settings with { WatchFolders = change(settings.WatchFolders) });
            ImportService.StartWatching();
        }
        catch (BusinessException exception)
        {
            ShowMessage(exception.Message, InfoSeverity.Error);
        }

        Refresh();
    }

    private void UpdateActions()
    {
        var canWrite = LibraryService.CanWrite;
        var locked = AccessPolicy.IsConfigurationLocked;
        _choose.IsEnabled = _chooseFolder.IsEnabled = canWrite;
        _addWatched.IsEnabled = !locked;
        _takeNow.IsEnabled = canWrite && SettingsService.Get().WatchFolders.Count > 0;
        _removeWatched.IsEnabled = !locked && _watched.Table.SelectedItem is not null;
    }
}
