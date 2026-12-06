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
/// Hinzufügen: a large field to drop files and folders on (or choose them), a line about the import tasks of this computer (a scanner's folder: what lands
/// there comes into the inbox by itself – set up under Aufgaben) and what the text recognition can do here. Everything added waits in the inbox until it is taken over.
/// </summary>
public sealed class ImportPage : UserControl
{
    private readonly PageFrame _frame = new("Hinzufügen", "Neue Dokumente kommen in den Eingang. Dort prüfst du die erkannten Angaben und übernimmst sie – dann legt ThixPaper sie nach der Vorlage ab.");
    private readonly Border _drop = new() { Padding = new Thickness(24, 40), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(2) };
    private readonly Button _choose = Ui.Button("file-new", "Dateien wählen …", "MatButton.Primary");
    private readonly Button _chooseFolder = Ui.Button("folder-open", "Ordner wählen …");
    private readonly TextBlock _tasks = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _openTasks = Ui.Button("list-checks", "Aufgaben öffnen");
    private readonly Button _newImportTask = Ui.Button("plus", "Neue Import-Aufgabe");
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

        _openTasks.Click += (_, _) => Ui.MainOf(this)?.ShowTasks();
        _newImportTask.Click += (_, _) => Ui.MainOf(this)?.ShowTaskForm(null, LibraryTaskKind.Import);
        _tasks.Themed("MatText.Muted");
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
                    FormFields.Section("Ordner überwachen"),
                    _tasks,
                    new ActionBar { Children = { _openTasks, _newImportTask } },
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
        UpdateActions();
        var imports = TaskService.List().Where(task => task is { Kind: LibraryTaskKind.Import, IsEnabled: true } && task.Schedule.Kind == ScheduleKind.Watch).ToList();
        _tasks.Text = imports.Count == 0
            ? "Ein Scanner, der in einen Ordner speichert, liefert direkt in den Eingang: Lege dafür eine Import-Aufgabe an. Sie holt neue Dateien von selbst und legt sie danach im Unterordner „Importiert“ ab – oder löscht sie."
            : (imports.Count == 1 ? "1 Import-Aufgabe überwacht einen Ordner: " : $"{imports.Count} Import-Aufgaben überwachen Ordner: ") +
              string.Join(", ", imports.Select(task => $"„{task.Name}“ ({task.Import?.Folder})")) + ". Neue Dateien dort kommen von selbst in den Eingang.";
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

    private void UpdateActions()
    {
        var canWrite = LibraryService.CanWrite;
        _choose.IsEnabled = _chooseFolder.IsEnabled = canWrite;
        _newImportTask.IsEnabled = !AccessPolicy.IsConfigurationLocked;
    }
}
