namespace ThixPaper.Core.Models;

/// <summary>What a task does: bring files of a folder in, or copy documents out into a folder.</summary>
public enum LibraryTaskKind
{
    Import = 0,
    Export = 1,
}

/// <summary>When a task runs by itself.</summary>
public enum ScheduleKind
{
    /// <summary>Only when someone chooses "Jetzt ausführen".</summary>
    Manual = 0,

    /// <summary>An import looks into its folder every <see cref="AppSettings.WatchIntervalSeconds"/> (a scanner's folder).</summary>
    Watch = 1,

    /// <summary>Every hour at <see cref="TaskSchedule.Minute"/>.</summary>
    Hourly = 2,

    /// <summary>Every day at <see cref="TaskSchedule.Time"/>.</summary>
    Daily = 3,

    /// <summary>Every week on <see cref="TaskSchedule.Day"/> at <see cref="TaskSchedule.Time"/>.</summary>
    Weekly = 4,
}

/// <summary>When a task runs: by hand, watching its folder, hourly, daily or weekly at a local time.</summary>
public sealed record TaskSchedule
{
    public ScheduleKind Kind { get; init; }

    /// <summary>Hourly: the minute past the hour (0–59).</summary>
    public int Minute { get; init; }

    /// <summary>Daily and weekly: the time of day (local time of this computer).</summary>
    public TimeOnly Time { get; init; } = new(2, 0);

    /// <summary>Weekly: the day.</summary>
    public DayOfWeek Day { get; init; } = DayOfWeek.Monday;

    /// <summary>
    /// The first moment after <paramref name="after"/> the schedule runs (null: by hand only). Hourly, daily and weekly runs keep to the local clock of this
    /// computer; a watch runs <paramref name="watchIntervalSeconds"/> after the last look.
    /// </summary>
    public DateTimeOffset? NextRun(DateTimeOffset after, int watchIntervalSeconds = 30)
    {
        var local = after.ToLocalTime().DateTime;
        switch (Kind)
        {
            case ScheduleKind.Watch:
                return after + TimeSpan.FromSeconds(Math.Max(5, watchIntervalSeconds));
            case ScheduleKind.Hourly:
            {
                var candidate = new DateTime(local.Year, local.Month, local.Day, local.Hour, Math.Clamp(Minute, 0, 59), 0, DateTimeKind.Local);
                return Local(candidate > local ? candidate : candidate.AddHours(1));
            }

            case ScheduleKind.Daily:
            {
                var candidate = local.Date + Time.ToTimeSpan();
                return Local(candidate > local ? candidate : candidate.AddDays(1));
            }

            case ScheduleKind.Weekly:
            {
                var candidate = local.Date.AddDays(((int)Day - (int)local.DayOfWeek + 7) % 7) + Time.ToTimeSpan();
                return Local(candidate > local ? candidate : candidate.AddDays(7));
            }

            default:
                return null;
        }
    }

    private static DateTimeOffset Local(DateTime clock)
    {
        var time = DateTime.SpecifyKind(clock, DateTimeKind.Local);
        return new DateTimeOffset(time, TimeZoneInfo.Local.GetUtcOffset(time));
    }
}

/// <summary>What an import does with a file it took.</summary>
public enum AfterImport
{
    /// <summary>Into the subfolder "Importiert" of the folder (nothing is lost).</summary>
    MoveToImported = 0,

    /// <summary>Deleted (the library has its copy).</summary>
    Delete = 1,
}

/// <summary>The import part of a task: which files of which folder, what happens to them, and what the new documents get.</summary>
public sealed record ImportTaskSettings
{
    /// <summary>The folder of this computer (absolute path).</summary>
    public string Folder { get; init; } = "";

    /// <summary>Which files: <c>*.pdf</c>, several separated by <c>;</c>; empty: every document ThixPaper takes.</summary>
    public string Pattern { get; init; } = "";

    /// <summary>The subfolders too (never "Importiert" and hidden folders).</summary>
    public bool Recursive { get; init; }

    public AfterImport AfterImport { get; init; }

    /// <summary>Tags of every new document.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    public string? Correspondent { get; init; }

    public string? DocumentType { get; init; }

    public string? Project { get; init; }
}

/// <summary>Which documents an export takes without a saved search.</summary>
public enum ExportScope
{
    All = 0,

    /// <summary>Only those waiting in the inbox.</summary>
    Inbox = 1,

    /// <summary>Only those taken over (filed).</summary>
    Reviewed = 2,
}

/// <summary>The documents of an export: a saved search of the library, or a filter of its own.</summary>
public sealed record ExportSelection
{
    /// <summary>A saved search (its filter counts, the rest of this selection not).</summary>
    public Guid? SavedSearchId { get; init; }

    public ExportScope Scope { get; init; }

    public string? Correspondent { get; init; }

    public string? DocumentType { get; init; }

    public string? Tag { get; init; }

    public string? Project { get; init; }

    public string Text { get; init; } = "";
}

/// <summary>The export part of a task: where to, which documents, how the copies are named, and what lies beside them.</summary>
public sealed record ExportTaskSettings
{
    /// <summary>The folder the copies go into (absolute path, outside the library).</summary>
    public string TargetFolder { get; init; } = "";

    public ExportSelection Selection { get; init; } = new();

    /// <summary>The paths of the copies (MatPaper's tokens); empty: the template of the library.</summary>
    public string PathTemplate { get; init; } = "";

    /// <summary>The metadata file (<c>.matpaper.json</c>) beside every copy.</summary>
    public bool WithSidecar { get; init; } = true;

    /// <summary>A list <c>dokumente.csv</c> with the metadata of every document in the target.</summary>
    public bool WriteCsv { get; init; } = true;
}

/// <summary>
/// An import or export task of this computer (<c>tasks.json</c> in its data folder, never in the cloud: the folders are this computer's). It belongs to one
/// library and runs while that library is open (<see cref="LibraryId"/> null: whichever is open – the watched folders of earlier versions).
/// </summary>
public sealed record LibraryTask
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public string Name { get; init; } = "";

    public LibraryTaskKind Kind { get; init; }

    /// <summary>Off: it runs only by hand.</summary>
    public bool IsEnabled { get; init; } = true;

    public Guid? LibraryId { get; init; }

    public TaskSchedule Schedule { get; init; } = new();

    /// <summary>The import part (only for <see cref="LibraryTaskKind.Import"/>).</summary>
    public ImportTaskSettings? Import { get; init; }

    /// <summary>The export part (only for <see cref="LibraryTaskKind.Export"/>).</summary>
    public ExportTaskSettings? Export { get; init; }

    public DateTimeOffset CreateDate { get; init; }

    /// <summary>The last change (a schedule counts from here until the first run after it).</summary>
    public DateTimeOffset UpdateDate { get; init; }
}

public enum TaskRunState
{
    Running = 0,
    Success = 1,
    Failed = 2,
    Cancelled = 3,
}

/// <summary>One run of a task (<c>task-runs.json</c>, the last 50 of every task): when, how it ended, how many documents and what it did line by line.</summary>
public sealed record LibraryTaskRun
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public Guid TaskId { get; init; }

    public DateTimeOffset Started { get; init; }

    public DateTimeOffset? Finished { get; init; }

    public TaskRunState State { get; init; }

    /// <summary>Documents taken in, copied, moved or updated.</summary>
    public int Items { get; init; }

    /// <summary>What it did in one sentence.</summary>
    public string Summary { get; init; } = "";

    public IReadOnlyList<string> Log { get; init; } = [];
}

/// <summary>What an export did.</summary>
public sealed record ExportResult(int Copied, int Moved, int Updated, int Unchanged, IReadOnlyList<string> Failed, IReadOnlyList<string> Log)
{
    /// <summary>Documents copied, moved or with new metadata.</summary>
    public int Changed => Copied + Moved + Updated;

    public int Total => Changed + Unchanged + Failed.Count;
}

/// <summary>What an import of a folder did: the import, and what happened to the files taken.</summary>
public sealed record FolderImportResult(ImportResult Result, int Moved, int Deleted, IReadOnlyList<string> Log);
