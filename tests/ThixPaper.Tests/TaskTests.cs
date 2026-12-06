using ThixPaper.Core.Business;
using ThixPaper.Core.Files;
using ThixPaper.Core.Infrastructure;
using ThixPaper.Core.Models;
using ThixPaper.Core.Sources;

namespace ThixPaper.Tests;

/// <summary>
/// The import and export tasks of this computer: wrong input at its field, an import task with its pattern, subfolders, defaults and what happens to the files
/// (moved into "Importiert", deleted), a blocked content left out, the watched folders of earlier versions becoming tasks, the schedule's next run and the
/// scheduler on a pinned clock, an export by a template with metadata files and the CSV list, a second run copying only what changed and moving a renamed
/// document, the export of a MatPaper library, the one-off export of the document list, and the policy LockConfiguration.
/// </summary>
public sealed class TaskTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose()
    {
        TaskService.Stop();
        AppClock.Pin(null);
        MatPaperClient.HandlerForTests = null;
        LibraryService.Close();
        _data.Dispose();
    }

    [Fact]
    public async Task Wrong_input_is_told_at_its_field()
    {
        var root = _data.Samples();
        await TestData.OpenFolderAsync(root);
        var scanner = Directory.CreateDirectory(Path.Combine(_data.Folder, "Scanner")).FullName;
        var import = TaskService.NewImport() with { Name = "Scanner", Import = new ImportTaskSettings { Folder = scanner } };
        var export = TaskService.NewExport() with { Name = "Sicherung", Export = new ExportTaskSettings { TargetFolder = Path.Combine(_data.Folder, "Sicherung") } };

        Field(nameof(LibraryTask.Name), import with { Name = "  " });
        Field(nameof(ImportTaskSettings.Folder), import with { Import = new ImportTaskSettings { Folder = "Scanner" } });
        Field(nameof(ImportTaskSettings.Folder), import with { Import = new ImportTaskSettings { Folder = Path.Combine(_data.Folder, "gibt-es-nicht") } });
        Field(nameof(ImportTaskSettings.Folder), import with { Import = new ImportTaskSettings { Folder = Path.Combine(root, "Eingang") } });
        Field(nameof(ImportTaskSettings.Pattern), import with { Import = new ImportTaskSettings { Folder = scanner, Pattern = "*.pdf; ../*.pdf" } });
        Field(nameof(ImportTaskSettings.Tags), import with { Import = new ImportTaskSettings { Folder = scanner, Tags = [new string('x', 61)] } });
        Field(nameof(LibraryTask.Schedule), import with { Schedule = new TaskSchedule { Kind = ScheduleKind.Daily } });
        Field(nameof(LibraryTask.Schedule), export with { Schedule = new TaskSchedule { Kind = ScheduleKind.Watch } });
        Field(nameof(LibraryTask.Schedule), export with { Schedule = new TaskSchedule { Kind = ScheduleKind.Hourly, Minute = 60 } });
        Field(nameof(ExportTaskSettings.TargetFolder), export with { Export = new ExportTaskSettings { TargetFolder = "" } });
        Field(nameof(ExportTaskSettings.TargetFolder), export with { Export = new ExportTaskSettings { TargetFolder = "relativ" } });
        Field(nameof(ExportTaskSettings.TargetFolder), export with { Export = new ExportTaskSettings { TargetFolder = Path.Combine(root, "Export") } });
        Field(nameof(ExportTaskSettings.PathTemplate), export with { Export = new ExportTaskSettings { TargetFolder = Path.Combine(_data.Folder, "x"), PathTemplate = "{Jahr}/{Title}" } });
        Field(nameof(ExportTaskSettings.Selection), export with { Export = new ExportTaskSettings { TargetFolder = Path.Combine(_data.Folder, "x"), Selection = new ExportSelection { SavedSearchId = Guid.NewGuid() } } });
        Field(nameof(LibraryTask.LibraryId), export with { LibraryId = Guid.NewGuid() });

        // saved once, the same name again is told; the parts of the other kind are dropped
        var saved = TaskService.Save(import with { Export = new ExportTaskSettings(), Import = new ImportTaskSettings { Folder = scanner, Pattern = " *.pdf ;*.jpg" } });
        Assert.Null(saved.Export);
        Assert.Equal("*.pdf; *.jpg", saved.Import!.Pattern);
        Field(nameof(LibraryTask.Name), export with { Name = "scanner" });
        Assert.True(File.Exists(Path.Combine(_data.Folder, "computers", "anna-pc", "tasks.json")));
    }

    [Fact]
    public async Task An_import_task_takes_the_matching_files_with_its_defaults_and_moves_or_deletes_them()
    {
        await TestData.OpenFolderAsync(_data.Samples());
        var scanner = _data.MakeTree("Scanner", new Dictionary<string, string> { ["notiz.txt"] = "Ein Text, aber kein PDF" });
        Letter(scanner, "Brief A.pdf", "Erster Brief");
        Letter(scanner, Path.Combine("Unterordner", "Brief B.pdf"), "Zweiter Brief");
        Letter(scanner, Path.Combine(".versteckt", "Brief C.pdf"), "Dritter Brief");
        var task = TaskService.Save(TaskService.NewImport() with
        {
            Name = "Scanner",
            Schedule = new TaskSchedule { Kind = ScheduleKind.Manual },
            Import = new ImportTaskSettings
            {
                Folder = scanner, Pattern = "*.pdf", Recursive = true, Tags = ["Scan", "Neu"], Correspondent = "Stadtwerke Lindenau", DocumentType = "Brief", Project = "Haus",
            },
        });

        var run = await TaskService.RunAsync(task.Id);

        Assert.Equal(TaskRunState.Success, run.State);
        Assert.Equal(2, run.Items);
        Assert.Contains("2 Dokumente in den Eingang", run.Summary, StringComparison.Ordinal);
        var added = DocumentService.Query(new DocumentQuery { Scope = DocumentScope.Inbox, PageSize = 100 }).Items.Where(document => document.Meta.OriginalFileName?.StartsWith("Brief", StringComparison.Ordinal) == true).ToList();
        Assert.Equal(["Brief A.pdf", "Brief B.pdf"], added.Select(document => document.Meta.OriginalFileName).Order());
        Assert.All(added, document =>
        {
            Assert.Equal(["Scan", "Neu"], document.Meta.Tags);
            Assert.Equal("Stadtwerke Lindenau", document.Meta.Correspondent);
            Assert.Equal("Brief", document.Meta.DocumentType);
            Assert.Equal("Haus", document.Meta.Project);
            Assert.False(document.Meta.Reviewed);
        });
        Assert.True(File.Exists(Path.Combine(scanner, ImportService.ImportedFolder, "Brief A.pdf")));
        Assert.True(File.Exists(Path.Combine(scanner, ImportService.ImportedFolder, "Unterordner", "Brief B.pdf")));
        Assert.False(File.Exists(Path.Combine(scanner, "Brief A.pdf")));
        Assert.True(File.Exists(Path.Combine(scanner, "notiz.txt")), "not *.pdf");
        Assert.True(File.Exists(Path.Combine(scanner, ".versteckt", "Brief C.pdf")), "a hidden folder is left alone");
        Assert.Equal(run.Id, TaskService.LastRun(task.Id)!.Id);
        Assert.Contains(TaskService.LastRun(task.Id)!.Log, line => line.StartsWith("Aufgenommen: Brief A.pdf", StringComparison.Ordinal));

        // a second round finds nothing new ("Importiert" is never read again)
        Assert.Equal(0, (await TaskService.RunAsync(task.Id)).Items);

        // without subfolders, deleting what it took
        var downloads = _data.MakeTree("Downloads", new Dictionary<string, string>());
        Letter(downloads, "Rechnung.pdf", "Eine Rechnung");
        Letter(downloads, Path.Combine("Alt", "Rechnung alt.pdf"), "Eine alte Rechnung");
        var deleting = TaskService.Save(TaskService.NewImport() with
        {
            Name = "Downloads",
            Import = new ImportTaskSettings { Folder = downloads, AfterImport = AfterImport.Delete },
        });
        var second = await TaskService.RunAsync(deleting.Id);
        Assert.Equal(1, second.Items);
        Assert.False(File.Exists(Path.Combine(downloads, "Rechnung.pdf")));
        Assert.False(Directory.Exists(Path.Combine(downloads, ImportService.ImportedFolder)));
        Assert.True(File.Exists(Path.Combine(downloads, "Alt", "Rechnung alt.pdf")));
    }

    [Fact]
    public async Task An_import_task_leaves_a_blocked_content_out()
    {
        var root = _data.Samples();
        await TestData.OpenFolderAsync(root);
        var document = TestData.Document("Farbe und Rollen");
        var scanner = _data.MakeTree("Scanner", new Dictionary<string, string>());
        var copy = Path.Combine(scanner, "Kassenbon.pdf");
        File.Copy(Path.Combine(root, document.Path.Replace('/', Path.DirectorySeparatorChar)), copy);
        File.SetLastWriteTimeUtc(copy, DateTime.UtcNow.AddMinutes(-1));
        await DocumentService.BlockAsync([document.Id]);
        var task = TaskService.Save(TaskService.NewImport() with { Name = "Scanner", Import = new ImportTaskSettings { Folder = scanner } });

        var run = await TaskService.RunAsync(task.Id);

        Assert.Equal(0, run.Items);
        Assert.Contains("1 gesperrt", run.Summary, StringComparison.Ordinal);
        Assert.Contains(run.Log, line => line.StartsWith("Gesperrt", StringComparison.Ordinal));
        Assert.DoesNotContain(DocumentService.Query(new DocumentQuery { PageSize = 100 }).Items, each => each.Meta.OriginalFileName == "Kassenbon.pdf");
        Assert.True(File.Exists(Path.Combine(scanner, ImportService.ImportedFolder, "Kassenbon.pdf")), "done with like a duplicate");
    }

    [Fact]
    public async Task The_watched_folders_of_an_earlier_version_become_import_tasks_once()
    {
        var scanner = _data.MakeTree("Scanner", new Dictionary<string, string>());
        SettingsService.Update(settings => settings with { WatchFolders = [scanner, scanner + Path.DirectorySeparatorChar + ".." + Path.DirectorySeparatorChar + "Scanner", "  "] });

        var task = Assert.Single(TaskService.List());

        Assert.Equal(LibraryTaskKind.Import, task.Kind);
        Assert.Equal(scanner, task.Import!.Folder);
        Assert.Equal(AfterImport.MoveToImported, task.Import.AfterImport);
        Assert.Equal(ScheduleKind.Watch, task.Schedule.Kind);
        Assert.Null(task.LibraryId);
        Assert.Equal("Ordner „Scanner“", task.Name);
        Assert.Empty(SettingsService.Get().WatchFolders);
        Assert.Single(TaskService.List());

        // it works for the library that is open, as the watched folder did
        await TestData.OpenFolderAsync(_data.Samples());
        Letter(scanner, "scan-0815.pdf", "Ein Scan");
        var run = await TaskService.RunAsync(task.Id);
        Assert.Equal(1, run.Items);
        Assert.True(File.Exists(Path.Combine(scanner, ImportService.ImportedFolder, "scan-0815.pdf")));
    }

    [Fact]
    public void The_schedule_knows_its_next_run()
    {
        var saturday = At(2026, 12, 5, 14, 32);
        Assert.Null(new TaskSchedule().NextRun(saturday));
        Assert.Equal(saturday.AddSeconds(30), new TaskSchedule { Kind = ScheduleKind.Watch }.NextRun(saturday, 30));
        Assert.Equal(At(2026, 12, 5, 14, 45), new TaskSchedule { Kind = ScheduleKind.Hourly, Minute = 45 }.NextRun(saturday));
        Assert.Equal(At(2026, 12, 5, 15, 15), new TaskSchedule { Kind = ScheduleKind.Hourly, Minute = 15 }.NextRun(saturday));
        Assert.Equal(At(2026, 12, 6, 2, 0), new TaskSchedule { Kind = ScheduleKind.Daily, Time = new TimeOnly(2, 0) }.NextRun(saturday));
        Assert.Equal(At(2026, 12, 5, 18, 0), new TaskSchedule { Kind = ScheduleKind.Daily, Time = new TimeOnly(18, 0) }.NextRun(saturday));
        Assert.Equal(At(2026, 12, 7, 2, 0), new TaskSchedule { Kind = ScheduleKind.Weekly, Day = DayOfWeek.Monday, Time = new TimeOnly(2, 0) }.NextRun(saturday));
        Assert.Equal(At(2026, 12, 12, 14, 32), new TaskSchedule { Kind = ScheduleKind.Weekly, Day = DayOfWeek.Saturday, Time = new TimeOnly(14, 32) }.NextRun(saturday));
        Assert.Equal(At(2027, 1, 1, 0, 0), new TaskSchedule { Kind = ScheduleKind.Daily, Time = new TimeOnly(0, 0) }.NextRun(At(2026, 12, 31, 23, 59)));
    }

    [Fact]
    public async Task The_scheduler_runs_a_daily_export_when_it_is_due()
    {
        AppClock.Pin(At(2026, 12, 5, 14, 32));
        await TestData.OpenFolderAsync(_data.Samples());
        var target = Path.Combine(_data.Folder, "Sicherung");
        var task = TaskService.Save(TaskService.NewExport() with
        {
            Name = "Sicherung",
            Schedule = new TaskSchedule { Kind = ScheduleKind.Daily, Time = new TimeOnly(2, 0) },
            Export = new ExportTaskSettings { TargetFolder = target, WriteCsv = false },
        });
        Assert.Equal(At(2026, 12, 6, 2, 0), TaskService.NextRun(task));
        Assert.Empty(TaskService.RunDue());

        AppClock.Pin(At(2026, 12, 6, 2, 0).AddSeconds(3));
        var run = await Assert.Single(TaskService.RunDue());
        Assert.Equal(TaskRunState.Success, run.State);
        Assert.Equal(15, run.Items);
        Assert.Equal(At(2026, 12, 7, 2, 0), TaskService.NextRun(task));
        Assert.Empty(TaskService.RunDue());

        // switched off: never by itself
        TaskService.SetEnabled(task.Id, false);
        AppClock.Pin(At(2026, 12, 9, 3, 0));
        Assert.Null(TaskService.NextRun(TaskService.Find(task.Id)!));
        Assert.Empty(TaskService.RunDue());
    }

    [Fact]
    public async Task A_watched_folder_that_is_gone_is_one_failure_in_the_history_not_one_per_round()
    {
        AppClock.Pin(At(2026, 12, 5, 14, 32));
        await TestData.OpenFolderAsync(_data.Samples());
        var scanner = _data.MakeTree("NAS-Scanner", new Dictionary<string, string>());
        var task = TaskService.Save(TaskService.NewImport() with { Name = "NAS", Import = new ImportTaskSettings { Folder = scanner } });
        Directory.Delete(scanner);

        foreach (var hours in new[] { 2, 4, 6 })
        {
            AppClock.Pin(At(2026, 12, 5, 14, 32).AddHours(hours));
            var run = await Assert.Single(TaskService.RunDue());
            Assert.Equal(TaskRunState.Failed, run.State);
        }

        Assert.Single(TaskService.Runs(task.Id));
    }

    [Fact]
    public async Task An_export_copies_by_the_template_with_metadata_files_and_a_csv_list_and_later_only_what_changed()
    {
        var root = _data.Samples();
        await TestData.OpenFolderAsync(root);
        var target = Path.Combine(_data.Folder, "Steuerberaterin");
        var task = TaskService.Save(TaskService.NewExport() with
        {
            Name = "Steuerberaterin",
            Export = new ExportTaskSettings
            {
                TargetFolder = target, PathTemplate = "{Correspondent}/{Year}/{Title}{Ext}", Selection = new ExportSelection { Scope = ExportScope.Reviewed },
            },
        });

        var first = await TaskService.RunAsync(task.Id);

        Assert.Equal(TaskRunState.Success, first.State);
        Assert.Equal(12, first.Items);
        var strom = Path.Combine(target, "Stadtwerke Lindenau", "2026", "Stromabrechnung 2025.pdf");
        Assert.True(File.Exists(strom));
        Assert.Equal(ContentHash.Of(Path.Combine(root, TestData.Document("Stromabrechnung 2025").Path.Replace('/', Path.DirectorySeparatorChar))), ContentHash.Of(strom));
        var sidecar = DocumentSidecar.Read(DocumentSidecar.PathOf(strom));
        Assert.Equal("Stromabrechnung 2025", sidecar!.Value.Meta.Title);
        Assert.Equal(1424.50m, sidecar.Value.Meta.GrossAmount);
        var csv = File.ReadAllLines(Path.Combine(target, ExportService.CsvFileName));
        Assert.Equal(13, csv.Length);
        Assert.StartsWith("Datei;Titel;Datum;Korrespondent", csv[0].TrimStart('﻿'), StringComparison.Ordinal);
        Assert.Contains(csv, line => line.StartsWith("Stadtwerke Lindenau/2026/Stromabrechnung 2025.pdf;Stromabrechnung 2025;2026-03-14;Stadtwerke Lindenau;Rechnung;;Haushalt, Steuer;", StringComparison.Ordinal) && line.Contains(";1424,50;", StringComparison.Ordinal));
        Assert.True(File.Exists(Path.Combine(target, ExportService.ManifestFileName)));
        Assert.DoesNotContain(Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories), file => file.Contains("Eingang", StringComparison.Ordinal) || file.Contains(".tmp-", StringComparison.Ordinal));

        // again: nothing to copy
        var second = await TaskService.RunAsync(task.Id);
        Assert.Equal(0, second.Items);
        Assert.Contains("12 unverändert", second.Summary, StringComparison.Ordinal);

        // a renamed document moves its copy; a changed file overwrites its copy
        var document = TestData.Document("Stromabrechnung 2025");
        await DocumentService.SaveAsync(new DocumentInput
        {
            Id = document.Id, Title = "Strom 2025", Date = document.Meta.Date, Correspondent = document.Meta.Correspondent, DocumentType = document.Meta.DocumentType,
            Tags = document.Meta.Tags, GrossAmount = document.Meta.GrossAmount, Currency = document.Meta.Currency, Reviewed = true,
        });
        var mobil = TestData.Document("Mobilfunk Oktober");
        var mobilFile = Path.Combine(root, mobil.Path.Replace('/', Path.DirectorySeparatorChar));
        File.WriteAllBytes(mobilFile, SampleDocuments.WritePdf(new SampleDocuments.Sample("Telefonica Nord", "Rechnung", "Mobilfunk Oktober", new DateOnly(2026, 10, 5), [], null, 31.99m,
            "Rechnung Mobilfunk Oktober 2026, korrigiert\nGesamtbetrag 31,99 EUR mit einem laengeren Text als vorher")));
        await LibraryService.ScanAsync();

        var third = await TaskService.RunAsync(task.Id);

        Assert.Contains("1 Dokument kopiert", third.Summary, StringComparison.Ordinal);
        Assert.Contains("1 verschoben", third.Summary, StringComparison.Ordinal);
        Assert.False(File.Exists(strom));
        Assert.False(File.Exists(DocumentSidecar.PathOf(strom)));
        var renamed = Path.Combine(target, "Stadtwerke Lindenau", "2026", "Strom 2025.pdf");
        Assert.True(File.Exists(renamed));
        Assert.Equal("Strom 2025", DocumentSidecar.Read(DocumentSidecar.PathOf(renamed))!.Value.Meta.Title);
        Assert.Equal(ContentHash.Of(mobilFile), ContentHash.Of(Path.Combine(target, "Telefonica Nord", "2026", "Mobilfunk Oktober.pdf")));
        Assert.Equal(12, Directory.EnumerateFiles(target, "*.pdf", SearchOption.AllDirectories).Count());
        Assert.Equal(3, TaskService.Runs(task.Id).Count);
    }

    [Fact]
    public async Task A_matpaper_library_is_exported_from_its_downloads()
    {
        var server = new FakeMatPaper();
        MatPaperClient.HandlerForTests = () => server;
        var account = await LibraryService.CheckMatPaperAsync(FakeMatPaper.Server, FakeMatPaper.WriteKey);
        var library = LibraryService.Save(new LibraryInput { Name = "MatPaper", Kind = LibraryKind.MatPaper, ServerUrl = FakeMatPaper.Server, ApiKey = FakeMatPaper.WriteKey, AccountName = account.DisplayName });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        var target = Path.Combine(_data.Folder, "Aus MatPaper");
        var task = TaskService.Save(TaskService.NewExport() with { Name = "MatPaper-Sicherung", Export = new ExportTaskSettings { TargetFolder = target } });

        var run = await TaskService.RunAsync(task.Id);

        Assert.Equal(TaskRunState.Success, run.State);
        Assert.Equal(2, run.Items);
        var strom = Path.Combine(target, "Stadtwerke", "2025", "Rechnung", "2025-03-14 Stromabrechnung 2025.pdf");
        Assert.Equal(server.Contents[100].File, File.ReadAllBytes(strom));
        Assert.Equal("Stromabrechnung 2025", DocumentSidecar.Read(DocumentSidecar.PathOf(strom))!.Value.Meta.Title);
        Assert.Equal(3, File.ReadAllLines(Path.Combine(target, ExportService.CsvFileName)).Length);

        var again = await TaskService.RunAsync(task.Id);
        Assert.Equal(0, again.Items);
    }

    [Fact]
    public async Task The_document_list_exports_once_by_the_library_template()
    {
        var root = _data.Samples();
        await TestData.OpenFolderAsync(root);
        var ids = DocumentService.QueryIds(new DocumentQuery { Filter = new DocumentFilter { Tags = ["Steuer"] } });
        var target = Path.Combine(_data.Folder, "Stick");

        var result = await ExportService.ExportAsync(ids, target);

        Assert.Equal(4, result.Copied);
        Assert.True(File.Exists(Path.Combine(target, "Stadtwerke Lindenau", "2026", "Rechnung", "2026-03-14 Stromabrechnung 2025.pdf.matpaper.json")));
        Assert.Equal(5, File.ReadAllLines(Path.Combine(target, ExportService.CsvFileName)).Length);
        Assert.Equal(nameof(ExportTaskSettings.TargetFolder), (await Assert.ThrowsAsync<BusinessException>(() => ExportService.ExportAsync(ids, "relativ"))).Field);
        Assert.Equal(nameof(ExportTaskSettings.TargetFolder), (await Assert.ThrowsAsync<BusinessException>(() => ExportService.ExportAsync(ids, Path.Combine(root, "Kopie")))).Field);
    }

    [Fact]
    public async Task Locked_configuration_keeps_the_tasks_as_they_are_but_they_still_run()
    {
        await TestData.OpenFolderAsync(_data.Samples());
        var task = TaskService.Save(TaskService.NewExport() with { Name = "Sicherung", Export = new ExportTaskSettings { TargetFolder = Path.Combine(_data.Folder, "Sicherung") } });
        AccessPolicy.UsePolicyReaderForTests(name => name == "LockConfiguration");

        Assert.Throws<BusinessException>(() => TaskService.Save(task with { Name = "Anders" }));
        Assert.Throws<BusinessException>(() => TaskService.SetEnabled(task.Id, false));
        await Assert.ThrowsAsync<BusinessException>(() => TaskService.DeleteAsync(task.Id));
        Assert.Equal("Sicherung", Assert.Single(TaskService.List()).Name);
        Assert.Equal(TaskRunState.Success, (await TaskService.RunAsync(task.Id)).State);
    }

    [Fact]
    public async Task A_task_runs_only_while_its_library_is_open()
    {
        var first = await TestData.OpenFolderAsync(_data.Samples("Erste"), "Erste");
        var task = TaskService.Save(TaskService.NewExport() with { Name = "Sicherung", Export = new ExportTaskSettings { TargetFolder = Path.Combine(_data.Folder, "Sicherung") } });
        Assert.Equal(first.Id, task.LibraryId);
        await TestData.OpenFolderAsync(_data.Samples("Zweite"), "Zweite");

        Assert.False(TaskService.CanRun(task));
        var refused = await Assert.ThrowsAsync<BusinessException>(() => TaskService.RunAsync(task.Id));
        Assert.Contains("Erste", refused.Message, StringComparison.Ordinal);
        Assert.Empty(TaskService.Runs(task.Id));
    }

    private static DateTimeOffset At(int year, int month, int day, int hour, int minute) => new(new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Local));

    private static void Field(string field, LibraryTask task)
    {
        var error = Assert.Throws<BusinessException>(() => TaskService.Save(task));
        Assert.Equal(field, error.Field);
    }

    /// <summary>A made-up letter (its own content, never a twin of the sample library) that was written a while ago.</summary>
    private static void Letter(string folder, string name, string body)
    {
        var path = Path.Combine(folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, SampleDocuments.WritePdf(new SampleDocuments.Sample("Absender", "Brief", Path.GetFileNameWithoutExtension(name), new DateOnly(2026, 11, 1), [], null, null, body)));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-1));
    }
}
