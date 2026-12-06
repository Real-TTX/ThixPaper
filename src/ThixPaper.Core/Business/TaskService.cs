using System.Collections.Concurrent;
using ThixPaper.Core.Infrastructure;
using ThixPaper.Core.Models;

namespace ThixPaper.Core.Business;

/// <summary>
/// The import and export tasks of this computer ("Aufgaben"): a folder whose files come into the inbox (a scanner's folder – the watched folders of earlier
/// versions are tasks now), or documents copied out into a folder by a template (a backup, the tax adviser). Every change is checked here (the fields, the policy
/// LockConfiguration); a run needs the task's library open, an import a library that may be changed. The app starts the scheduler (<see cref="Start"/>): it runs
/// what is due while the library of a task is open, one run at a time per task.
/// </summary>
public static class TaskService
{
    private static readonly ConcurrentDictionary<Guid, CancellationTokenSource> Running = new();
    private static readonly ConcurrentDictionary<Guid, Task<LibraryTaskRun>> RunningTasks = new();
    private static readonly ConcurrentDictionary<Guid, DateTimeOffset> LastLook = new();
    private static readonly object MigrationGate = new();
    private static CancellationTokenSource? _scheduler;

    /// <summary>Tasks or runs changed (a run started or ended; any thread).</summary>
    public static event EventHandler? Changed;

    /// <summary>A run ended (any thread).</summary>
    public static event EventHandler<LibraryTaskRun>? RunFinished;

    /// <summary>Every task of this computer (the watched folders of an earlier version become import tasks the first time).</summary>
    public static IReadOnlyList<LibraryTask> List()
    {
        MigrateWatchFolders();
        return [.. TaskStore.LoadTasks().OrderBy(task => task.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    public static LibraryTask? Find(Guid id) => List().FirstOrDefault(task => task.Id == id);

    /// <summary>A new import task for the open library (not saved): watching its folder, files moved into "Importiert" afterwards.</summary>
    public static LibraryTask NewImport() => new()
    {
        Kind = LibraryTaskKind.Import,
        LibraryId = LibraryService.Current?.Id,
        Schedule = new TaskSchedule { Kind = ScheduleKind.Watch },
        Import = new ImportTaskSettings(),
    };

    /// <summary>A new export task for the open library (not saved): by hand, the library's template, metadata files and the CSV list.</summary>
    public static LibraryTask NewExport() => new()
    {
        Kind = LibraryTaskKind.Export,
        LibraryId = LibraryService.Current?.Id,
        Schedule = new TaskSchedule { Kind = ScheduleKind.Manual },
        Export = new ExportTaskSettings { PathTemplate = LibraryService.Current?.PathTemplate ?? Library.DefaultPathTemplate },
    };

    /// <summary>Saves a task (checked here, whatever the form allowed) and returns it as it is stored.</summary>
    public static LibraryTask Save(LibraryTask task)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var clean = Normalize(task);
        Validate(clean);
        var existing = TaskStore.LoadTasks().FirstOrDefault(other => other.Id == clean.Id);
        var saved = clean with { CreateDate = existing?.CreateDate ?? AppClock.Now, UpdateDate = AppClock.Now };
        TaskStore.UpdateTasks(tasks => [.. tasks.Where(other => other.Id != saved.Id), saved]);
        RaiseChanged();
        return saved;
    }

    /// <summary>Switches a task on or off (off: it runs only by hand).</summary>
    public static LibraryTask SetEnabled(Guid id, bool enabled)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var task = Find(id) ?? throw new BusinessException("Diese Aufgabe gibt es nicht mehr.");
        var saved = task with { IsEnabled = enabled, UpdateDate = AppClock.Now };
        TaskStore.UpdateTasks(tasks => [.. tasks.Where(other => other.Id != id), saved]);
        RaiseChanged();
        return saved;
    }

    /// <summary>Deletes a task with its runs (a run that is going on is stopped first).</summary>
    public static async Task DeleteAsync(Guid id)
    {
        AccessPolicy.EnsureConfigurationEditable();
        await CancelAsync(id);
        TaskStore.UpdateTasks(tasks => [.. tasks.Where(task => task.Id != id)]);
        TaskStore.UpdateRuns(runs => [.. runs.Where(run => run.TaskId != id)]);
        LastLook.TryRemove(id, out _);
        RaiseChanged();
    }

    /// <summary>The runs of a task, the newest first.</summary>
    public static IReadOnlyList<LibraryTaskRun> Runs(Guid taskId) =>
        [.. TaskStore.LoadRuns().Where(run => run.TaskId == taskId).OrderByDescending(run => run.Started)];

    public static LibraryTaskRun? LastRun(Guid taskId) => Runs(taskId).FirstOrDefault();

    public static bool IsRunning(Guid taskId) => Running.ContainsKey(taskId);

    /// <summary>When the task runs by itself next (null: by hand only or switched off).</summary>
    public static DateTimeOffset? NextRun(LibraryTask task)
    {
        if (!task.IsEnabled || task.Schedule.Kind == ScheduleKind.Manual)
        {
            return null;
        }

        var basis = task.UpdateDate;
        if (LastRun(task.Id) is { } last && last.Started > basis)
        {
            basis = last.Started;
        }

        if (LastLook.TryGetValue(task.Id, out var look) && look > basis)
        {
            basis = look;
        }

        return task.Schedule.NextRun(basis, SettingsService.Get().WatchIntervalSeconds);
    }

    /// <summary>Whether the task can run now: its library is open (and may be changed, for an import).</summary>
    public static bool CanRun(LibraryTask task) =>
        LibraryService.Current is { } open && (task.LibraryId is null || task.LibraryId == open.Id) && (task.Kind == LibraryTaskKind.Export || LibraryService.CanWrite);

    /// <summary>
    /// Runs a task now (on the thread pool; one run at a time per task) and returns the run as it ended. An error of the whole run (the folder gone, the library
    /// not open) is a failed run in the history and a <see cref="BusinessException"/>.
    /// </summary>
    public static Task<LibraryTaskRun> RunAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var task = Find(id) ?? throw new BusinessException("Diese Aufgabe gibt es nicht mehr.");
        EnsureRunnable(task);
        return Start(task, quietWhenEmpty: false, cancellationToken);
    }

    /// <summary>Stops a run that is going on and waits until it ended.</summary>
    public static async Task CancelAsync(Guid id)
    {
        if (Running.TryGetValue(id, out var stop))
        {
            await stop.CancelAsync();
        }

        if (RunningTasks.TryGetValue(id, out var running))
        {
            try
            {
                await running;
            }
            catch (Exception ex) when (ex is OperationCanceledException or BusinessException)
            {
                // it ended
            }
        }
    }

    /// <summary>Starts the scheduler (the app at its start): runs what is due every few seconds while the library of a task is open.</summary>
    public static void Start()
    {
        Stop();
        MarkInterruptedRuns();
        var stop = new CancellationTokenSource();
        _scheduler = stop;
        _ = Task.Run(() => ScheduleAsync(stop.Token), CancellationToken.None);
    }

    public static void Stop()
    {
        _scheduler?.Cancel();
        _scheduler = null;
    }

    /// <summary>One round of the scheduler: starts every task that is due now; returns the runs it started (tests wait for them).</summary>
    public static IReadOnlyList<Task<LibraryTaskRun>> RunDue()
    {
        var started = new List<Task<LibraryTaskRun>>();
        var now = AppClock.Now;
        foreach (var task in List().Where(task => task.IsEnabled && task.Schedule.Kind != ScheduleKind.Manual && CanRun(task) && !IsRunning(task.Id)))
        {
            if (NextRun(task) is { } next && next <= now)
            {
                LastLook[task.Id] = now;
                started.Add(Start(task, quietWhenEmpty: task.Schedule.Kind == ScheduleKind.Watch, CancellationToken.None));
            }
        }

        return started;
    }

    /// <summary>The name of the library a folder lies in (null: none) – no import from and no export into a library.</summary>
    internal static string? LibraryContaining(string folder)
    {
        string full;
        try
        {
            full = Path.GetFullPath(folder);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        var roots = LibraryService.List()
            .Select(library => (library.Name, Root: library.Kind switch
            {
                LibraryKind.Folder => library.FolderPath,
                LibraryKind.NetworkShare => library.ShareAddress,
                _ => "",
            }))
            .ToList();
        if (LibraryService.Current is { } open && LibraryService.CurrentRoot is { } root)
        {
            roots.Add((open.Name, root));
        }

        foreach (var (name, path) in roots.Where(root => root.Root.Length > 0 && Path.IsPathFullyQualified(root.Root)))
        {
            var libraryRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) + Path.DirectorySeparatorChar;
            if ((Path.TrimEndingDirectorySeparator(full) + Path.DirectorySeparatorChar).StartsWith(libraryRoot, StringComparison.OrdinalIgnoreCase))
            {
                return name;
            }
        }

        return null;
    }

    /// <summary>The checks of <see cref="Save"/> (fields as the form names them: Name, Folder, Pattern, Tags, TargetFolder, PathTemplate, Schedule, Selection).</summary>
    internal static void Validate(LibraryTask task)
    {
        if (task.Name.Length == 0)
        {
            throw new BusinessException("Gib der Aufgabe einen Namen.", nameof(LibraryTask.Name));
        }

        if (task.Name.Length > 80)
        {
            throw new BusinessException("Der Name ist zu lang (höchstens 80 Zeichen).", nameof(LibraryTask.Name));
        }

        if (TaskStore.LoadTasks().Any(other => other.Id != task.Id && other.Name.Equals(task.Name, StringComparison.CurrentCultureIgnoreCase)))
        {
            throw new BusinessException($"Eine Aufgabe „{task.Name}“ gibt es schon.", nameof(LibraryTask.Name));
        }

        if (task.LibraryId is { } libraryId && LibraryService.Find(libraryId) is null)
        {
            throw new BusinessException("Diese Bibliothek gibt es auf diesem Computer nicht mehr.", nameof(LibraryTask.LibraryId));
        }

        var schedule = task.Schedule;
        var allowed = task.Kind == LibraryTaskKind.Import
            ? schedule.Kind is ScheduleKind.Watch or ScheduleKind.Manual
            : schedule.Kind is ScheduleKind.Manual or ScheduleKind.Hourly or ScheduleKind.Daily or ScheduleKind.Weekly;
        if (!allowed || !Enum.IsDefined(schedule.Day))
        {
            throw new BusinessException(task.Kind == LibraryTaskKind.Import
                ? "Ein Import überwacht seinen Ordner oder läuft von Hand."
                : "Ein Export läuft von Hand, stündlich, täglich oder wöchentlich.", nameof(LibraryTask.Schedule));
        }

        if (schedule.Minute is < 0 or > 59)
        {
            throw new BusinessException("Die Minute ist eine Zahl von 0 bis 59.", nameof(LibraryTask.Schedule));
        }

        if (task.Kind == LibraryTaskKind.Import)
        {
            ValidateImport(task.Import!);
        }
        else
        {
            ValidateExport(task.Export!);
            if (task.Export!.Selection.SavedSearchId is { } searchId && LibraryService.Current is { } open && (task.LibraryId is null || task.LibraryId == open.Id) &&
                SearchService.Find(searchId) is null)
            {
                throw new BusinessException("Diese gespeicherte Suche gibt es in der Bibliothek nicht (mehr).", nameof(ExportTaskSettings.Selection));
            }
        }
    }

    internal static void RaiseChanged() => Changed?.Invoke(null, EventArgs.Empty);

    private static void ValidateImport(ImportTaskSettings import)
    {
        const string Folder = nameof(ImportTaskSettings.Folder);
        if (import.Folder.Length == 0)
        {
            throw new BusinessException("Wähle den Ordner, aus dem die Dokumente kommen.", Folder);
        }

        if (!Path.IsPathFullyQualified(import.Folder))
        {
            throw new BusinessException($"„{import.Folder}“ ist kein vollständiger Pfad eines Ordners.", Folder);
        }

        if (!Directory.Exists(import.Folder))
        {
            throw new BusinessException($"Den Ordner „{import.Folder}“ gibt es nicht (oder er ist gerade nicht erreichbar).", Folder);
        }

        if (LibraryContaining(import.Folder) is { } library)
        {
            throw new BusinessException($"Der Ordner liegt in der Bibliothek „{library}“ – neue Dateien dort findet ThixPaper von selbst.", Folder);
        }

        var invalid = Path.GetInvalidFileNameChars().Where(ch => ch is not '*' and not '?').ToArray();
        foreach (var pattern in ImportService.Patterns(import.Pattern))
        {
            if (pattern.IndexOfAny(invalid) >= 0 || pattern.Contains('/') || pattern.Contains('\\') || pattern.Contains("..", StringComparison.Ordinal))
            {
                throw new BusinessException($"„{pattern}“ ist kein Muster für Dateinamen. Beispiele: *.pdf  oder  Scan*.pdf; *.jpg", nameof(ImportTaskSettings.Pattern));
            }
        }

        if (!Enum.IsDefined(import.AfterImport))
        {
            throw new BusinessException("Diese Auswahl gibt es nicht.", nameof(ImportTaskSettings.AfterImport));
        }

        if (import.Tags.Any(tag => tag.Length is 0 or > 60))
        {
            throw new BusinessException("Ein Tag hat 1 bis 60 Zeichen.", nameof(ImportTaskSettings.Tags));
        }
    }

    private static void ValidateExport(ExportTaskSettings export)
    {
        if (ExportService.TargetProblem(export.TargetFolder) is { } problem)
        {
            throw new BusinessException(problem, nameof(ExportTaskSettings.TargetFolder));
        }

        if (export.PathTemplate.Length > 0 && Files.PathTemplate.Problem(export.PathTemplate) is { } templateProblem)
        {
            throw new BusinessException(templateProblem, nameof(ExportTaskSettings.PathTemplate));
        }

        if (!Enum.IsDefined(export.Selection.Scope))
        {
            throw new BusinessException("Diese Auswahl gibt es nicht.", nameof(ExportTaskSettings.Selection));
        }
    }

    /// <summary>Trimmed values; only the part of its kind (an import has no export part and the other way round).</summary>
    private static LibraryTask Normalize(LibraryTask task)
    {
        static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        var name = task.Name.Trim();
        if (task.Kind == LibraryTaskKind.Import)
        {
            var import = task.Import ?? new ImportTaskSettings();
            return task with
            {
                Name = name,
                Export = null,
                Import = import with
                {
                    Folder = import.Folder.Trim(),
                    Pattern = string.Join("; ", ImportService.Patterns(import.Pattern)),
                    Tags = [.. import.Tags.Select(tag => tag.Trim()).Distinct(StringComparer.CurrentCultureIgnoreCase)],
                    Correspondent = Clean(import.Correspondent),
                    DocumentType = Clean(import.DocumentType),
                    Project = Clean(import.Project),
                },
            };
        }

        var export = task.Export ?? new ExportTaskSettings();
        var selection = export.Selection;
        return task with
        {
            Name = name,
            Import = null,
            Export = export with
            {
                TargetFolder = export.TargetFolder.Trim(),
                PathTemplate = export.PathTemplate.Trim(),
                Selection = selection.SavedSearchId is not null
                    ? new ExportSelection { SavedSearchId = selection.SavedSearchId }
                    : selection with
                    {
                        Correspondent = Clean(selection.Correspondent),
                        DocumentType = Clean(selection.DocumentType),
                        Tag = Clean(selection.Tag),
                        Project = Clean(selection.Project),
                        Text = selection.Text.Trim(),
                    },
            },
        };
    }

    private static void EnsureRunnable(LibraryTask task)
    {
        var session = LibraryService.RequireSession();
        if (task.LibraryId is { } libraryId && libraryId != session.Library.Id)
        {
            var name = LibraryService.Find(libraryId)?.Name ?? "einer anderen Bibliothek";
            throw new BusinessException($"„{task.Name}“ gehört zur Bibliothek „{name}“ – öffne sie, um die Aufgabe auszuführen.");
        }

        if (task.Kind == LibraryTaskKind.Import)
        {
            session.EnsureWritable();
        }
    }

    private static Task<LibraryTaskRun> Start(LibraryTask task, bool quietWhenEmpty, CancellationToken cancellationToken)
    {
        var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (!Running.TryAdd(task.Id, stop))
        {
            stop.Dispose();
            throw new BusinessException($"„{task.Name}“ läuft gerade.");
        }

        var run = Task.Run(() => RunOnPoolAsync(task, quietWhenEmpty, stop), CancellationToken.None);
        RunningTasks[task.Id] = run;
        return run;
    }

    private static async Task<LibraryTaskRun> RunOnPoolAsync(LibraryTask task, bool quietWhenEmpty, CancellationTokenSource stop)
    {
        var run = new LibraryTaskRun { TaskId = task.Id, Started = AppClock.Now, State = TaskRunState.Running };
        if (!quietWhenEmpty)
        {
            TaskStore.SaveRun(run);
            RaiseChanged();
        }

        BusinessException? error = null;
        try
        {
            EnsureRunnable(task);
            run = task.Kind == LibraryTaskKind.Import
                ? await RunImportAsync(task, run, stop.Token)
                : await RunExportAsync(task, run, stop.Token);
        }
        catch (OperationCanceledException)
        {
            run = run with { State = TaskRunState.Cancelled, Summary = "Abgebrochen.", Log = [.. run.Log, "Abgebrochen."] };
        }
        catch (Exception ex) when (ex is BusinessException or IOException or UnauthorizedAccessException or Platform.StorageException)
        {
            error = ex as BusinessException ?? new BusinessException(ex.Message);
            run = run with { State = TaskRunState.Failed, Summary = ex.Message, Log = [.. run.Log, "Fehler: " + ex.Message] };
            Log.Warning($"Task {task.Name}: {ex.Message}");
        }
        finally
        {
            Running.TryRemove(task.Id, out _);
            RunningTasks.TryRemove(task.Id, out _);
            stop.Dispose();
        }

        run = run with { Finished = AppClock.Now };

        // a watch round keeps the history for what it did: nothing found is not written, the same failure again (a folder on a NAS that is off) only once
        var repeated = quietWhenEmpty && run.State == TaskRunState.Failed && LastRun(task.Id) is { State: TaskRunState.Failed } last && last.Summary == run.Summary;
        if (!repeated && (!quietWhenEmpty || run.Items > 0 || run.State != TaskRunState.Success))
        {
            TaskStore.SaveRun(run);
        }

        RaiseChanged();
        RunFinished?.Invoke(null, run);
        if (error is not null && !quietWhenEmpty)
        {
            throw error;
        }

        return run;
    }

    private static async Task<LibraryTaskRun> RunImportAsync(LibraryTask task, LibraryTaskRun run, CancellationToken cancellationToken)
    {
        var import = task.Import ?? throw new BusinessException("Der Aufgabe fehlt der Ordner.", nameof(ImportTaskSettings.Folder));
        var taken = await ImportService.TakeFolderAsync(import, cancellationToken);
        var result = taken.Result;
        var parts = new List<string>
        {
            result.Added.Count switch { 0 => "Nichts Neues", 1 => "1 Dokument in den Eingang", var count => $"{count} Dokumente in den Eingang" },
        };
        if (result.Duplicates.Count > 0)
        {
            parts.Add(result.Duplicates.Count == 1 ? "1 hatte die Bibliothek schon" : $"{result.Duplicates.Count} hatte die Bibliothek schon");
        }

        if (result.Blocked is { Count: > 0 } blocked)
        {
            parts.Add(blocked.Count == 1 ? "1 gesperrt" : $"{blocked.Count} gesperrt");
        }

        if (result.Failed.Count > 0)
        {
            parts.Add(result.Failed.Count == 1 ? "1 Fehler" : $"{result.Failed.Count} Fehler");
        }

        var log = taken.Log.ToList();
        if (taken.Moved > 0)
        {
            log.Add(taken.Moved == 1 ? $"1 Datei nach „{ImportService.ImportedFolder}“ verschoben." : $"{taken.Moved} Dateien nach „{ImportService.ImportedFolder}“ verschoben.");
        }

        if (taken.Deleted > 0)
        {
            log.Add(taken.Deleted == 1 ? "1 Datei im Ordner gelöscht." : $"{taken.Deleted} Dateien im Ordner gelöscht.");
        }

        return run with
        {
            State = result.Failed.Count > 0 ? TaskRunState.Failed : TaskRunState.Success,
            Items = result.Added.Count,
            Summary = string.Join(" · ", parts) + ".",
            Log = log,
        };
    }

    private static async Task<LibraryTaskRun> RunExportAsync(LibraryTask task, LibraryTaskRun run, CancellationToken cancellationToken)
    {
        var export = task.Export ?? throw new BusinessException("Der Aufgabe fehlt der Zielordner.", nameof(ExportTaskSettings.TargetFolder));
        if (ExportService.TargetProblem(export.TargetFolder) is { } problem)
        {
            throw new BusinessException(problem, nameof(ExportTaskSettings.TargetFolder));
        }

        var documents = ExportService.Select(export.Selection);
        var result = await ExportService.RunAsync(documents, new ExportOptions(export.TargetFolder, export.PathTemplate, export.WithSidecar, export.WriteCsv), null,
            cancellationToken);
        var parts = new List<string>
        {
            result.Copied switch { 0 => "Nichts kopiert", 1 => "1 Dokument kopiert", var count => $"{count} Dokumente kopiert" },
        };
        if (result.Moved > 0)
        {
            parts.Add($"{result.Moved} verschoben");
        }

        if (result.Updated > 0)
        {
            parts.Add($"{result.Updated} mit neuen Metadaten");
        }

        if (result.Unchanged > 0)
        {
            parts.Add($"{result.Unchanged} unverändert");
        }

        if (result.Failed.Count > 0)
        {
            parts.Add(result.Failed.Count == 1 ? "1 Fehler" : $"{result.Failed.Count} Fehler");
        }

        return run with
        {
            State = result.Failed.Count > 0 ? TaskRunState.Failed : TaskRunState.Success,
            Items = result.Changed,
            Summary = string.Join(" · ", parts) + ".",
            Log = [$"{documents.Count} Dokumente nach {export.TargetFolder}", .. result.Log],
        };
    }

    private static async Task ScheduleAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    RunDue();
                }
                catch (Exception ex) when (ex is BusinessException or IOException or UnauthorizedAccessException)
                {
                    Log.Warning($"Task scheduler: {ex.Message}");
                }

                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // stopped
        }
    }

    /// <summary>A run that was going on when ThixPaper ended last time did not end well.</summary>
    private static void MarkInterruptedRuns()
    {
        if (!TaskStore.LoadRuns().Any(run => run.State == TaskRunState.Running && !Running.ContainsKey(run.TaskId)))
        {
            return;
        }

        TaskStore.UpdateRuns(runs => [.. runs.Select(run => run.State == TaskRunState.Running && !Running.ContainsKey(run.TaskId)
            ? run with { State = TaskRunState.Cancelled, Finished = run.Started, Summary = "Unterbrochen: ThixPaper wurde beendet.", Log = [.. run.Log, "Unterbrochen: ThixPaper wurde beendet."] }
            : run)]);
    }

    /// <summary>
    /// The watched folders of an earlier version (<see cref="AppSettings.WatchFolders"/>) become import tasks once – watching, files moved into "Importiert",
    /// for whichever library is open (as before) – and the setting is emptied.
    /// </summary>
    private static void MigrateWatchFolders()
    {
        if (SettingsStore.Read().WatchFolders.Count == 0)
        {
            return;
        }

        lock (MigrationGate)
        {
            var folders = SettingsStore.Read().WatchFolders
                .Select(folder => folder.Trim())
                .Where(Path.IsPathFullyQualified)
                .Select(folder => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (folders.Count == 0)
            {
                SettingsStore.Update(settings => settings with { WatchFolders = [] });
                return;
            }

            var now = AppClock.Now;
            TaskStore.UpdateTasks(tasks =>
            {
                foreach (var folder in folders.Where(folder => !tasks.Any(task => task.Import?.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase) == true)))
                {
                    var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
                    var unique = name.Length > 0 ? $"Ordner „{name}“" : "Überwachter Ordner";
                    for (var number = 2; tasks.Any(task => task.Name.Equals(unique, StringComparison.CurrentCultureIgnoreCase)); number++)
                    {
                        unique = $"{(name.Length > 0 ? $"Ordner „{name}“" : "Überwachter Ordner")} ({number})";
                    }

                    tasks.Add(new LibraryTask
                    {
                        Name = unique,
                        Kind = LibraryTaskKind.Import,
                        Schedule = new TaskSchedule { Kind = ScheduleKind.Watch },
                        Import = new ImportTaskSettings { Folder = folder, AfterImport = AfterImport.MoveToImported },
                        CreateDate = now,
                        UpdateDate = now.AddMinutes(-1), // due at once, as the watched folder was
                    });
                }

                return tasks;
            });
            SettingsStore.Update(settings => settings with { WatchFolders = [] });
            Log.Info($"{folders.Count} watched folder(s) became import tasks");
        }
    }
}
