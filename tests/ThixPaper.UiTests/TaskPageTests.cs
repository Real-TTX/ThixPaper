using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MatDesktop;
using ThixPaper.Core.Business;
using ThixPaper.Core.Models;
using ThixPaper.Pages;

namespace ThixPaper.UiTests;

/// <summary>
/// The page "Aufgaben" rendered headless: the tasks listed and filtered by the toolbar, a new export task saved and run (its run in "Verlauf"), wrong input at
/// its field on its tab, and the one-off "Exportieren …" of the document list.
/// </summary>
public sealed class TaskPageTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [AvaloniaFact]
    public async Task The_tasks_are_listed_and_the_toolbar_filters_them()
    {
        await _data.OpenSamplesAsync();
        SampleDocuments.CreateTasks(LibraryService.Current!.Id, Path.Combine(_data.Folder, "Scans"), Path.Combine(_data.Folder, "Sicherung"), Path.Combine(_data.Folder, "Steuer"));
        var window = await TestData.WindowAsync();
        window.Menu.ItemOf(Controls.DocumentSidebar.TasksKey)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.SettleAsync();
        Assert.IsType<TasksPage>(window.CurrentPage);
        var section = window.TasksPage.Local;
        Assert.Equal(3, section.Table.ItemCount);

        section.Toolbar.Children.OfType<ComboBox>().First().SelectedIndex = 2; // Export
        await TestData.SettleAsync();
        Assert.Equal(2, section.Table.ItemCount);

        section.Toolbar.Children.OfType<ComboBox>().First().SelectedIndex = 0;
        section.Toolbar.SearchBox.Text = "Scanner";
        await TestData.UntilAsync(() => section.Table.ItemCount == 1, "the search for Scanner");
        Assert.Contains(window.TasksPage.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains("Überwacht (alle", StringComparison.Ordinal) == true);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_new_export_task_is_saved_and_run_and_its_run_shows_in_the_history()
    {
        await _data.OpenSamplesAsync();
        var target = Path.Combine(_data.Folder, "Stick");
        var window = await TestData.WindowAsync();
        window.ShowTasks();
        await TestData.SettleAsync();
        window.TasksPage.Local.NewExportButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.SettleAsync();
        var form = Assert.IsType<TaskForm>(window.CurrentPage);
        form.NameBox.Text = "Stick";
        form.TargetBox.Text = target;
        form.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => window.CurrentPage is TasksPage, "back on the list");
        var task = Assert.Single(TaskService.List());
        Assert.Equal(1, window.TasksPage.Local.Table.ItemCount);

        window.TasksPage.Local.Table.SelectedItem = window.TasksPage.Local.Table.List.Items.OfType<LibraryTask>().Single();
        window.TasksPage.Local.RunButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => TaskService.LastRun(task.Id) is { State: TaskRunState.Success }, "the run done");
        Assert.True(File.Exists(Path.Combine(target, Core.Business.ExportService.CsvFileName)));
        Assert.Equal(15, Directory.EnumerateFiles(target, "*.pdf", SearchOption.AllDirectories).Count());

        window.ShowTaskForm(task.Id);
        await TestData.SettleAsync();
        window.TaskForm.ShowHistory();
        await TestData.SettleAsync();
        Assert.Equal(1, window.TaskForm.Runs.Table.ItemCount);
        Assert.Contains("Kopiert:", window.TaskForm.Runs.LogText, StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Wrong_input_is_told_at_the_field_on_its_tab()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        window.ShowTasks();
        window.ShowTaskForm(null, LibraryTaskKind.Import);
        await TestData.SettleAsync();
        var form = window.TaskForm;
        form.NameBox.Text = "Scanner";
        form.FolderBox.Text = "Scans";
        form.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.SettleAsync();
        Assert.IsType<TaskForm>(window.CurrentPage);
        Assert.Equal(1, form.Tabs.SelectedIndex);
        Assert.Contains("kein vollständiger Pfad", form.Fields.Find(nameof(ImportTaskSettings.Folder))!.Error, StringComparison.Ordinal);

        // an export at a time that does not exist
        window.ShowTaskForm(null, LibraryTaskKind.Export);
        await TestData.SettleAsync();
        form.NameBox.Text = "Sicherung";
        form.TargetBox.Text = Path.Combine(_data.Folder, "Sicherung");
        form.ScheduleBox.SelectedIndex = 2; // Täglich
        form.Tabs.SelectedIndex = 1;
        await TestData.SettleAsync();
        form.TimeBox.Text = "25:99";
        form.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.SettleAsync();
        Assert.Equal(0, form.Tabs.SelectedIndex);
        Assert.NotNull(form.Fields.Find("Time")!.Error);
        Assert.Empty(TaskService.List());
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_document_list_exports_into_a_chosen_folder()
    {
        await _data.OpenSamplesAsync();
        _data.PickedFolder = Path.Combine(_data.Folder, "Export");
        var window = await TestData.WindowAsync();
        window.ShowName(CatalogKind.Tag, "Steuer");
        await TestData.SettleAsync();
        window.DocumentsPage.List.SelectedItems?.Clear();
        await TestData.SettleAsync();
        Assert.True(window.DocumentsPage.ExportButton.IsEnabled);
        window.DocumentsPage.ExportButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => Directory.Exists(_data.PickedFolder) && Directory.EnumerateFiles(_data.PickedFolder, "*.pdf", SearchOption.AllDirectories).Count() == 4,
            "the four documents of the tag exported");
        await TestData.UntilAsync(() => window.DocumentsPage.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text?.Contains("4 Dokumente nach", StringComparison.Ordinal) == true), "the message");
        window.Close();
    }
}
