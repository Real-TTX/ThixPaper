using ThixPaper.Core.Files;
using ThixPaper.Core.Models;

namespace ThixPaper.Core.Infrastructure;

/// <summary>
/// The import and export tasks of this computer and their runs, as readable JSON in its data folder: <c>tasks.json</c> (<c>{"version":1,"tasks":[…]}</c>) and
/// <c>task-runs.json</c> (<c>{"version":1,"runs":[…]}</c>, the last <see cref="RunsKept"/> runs of every task). Only <see cref="Business.TaskService"/> uses it.
/// Writes are atomic (a temporary file, then a move).
/// </summary>
internal static class TaskStore
{
    public const int RunsKept = 50;

    /// <summary>A run keeps at most so many lines (the first ones and the end).</summary>
    public const int LogLinesKept = 400;

    private static readonly object Gate = new();
    private static (string Path, List<LibraryTask> Tasks)? _tasks;
    private static (string Path, List<LibraryTaskRun> Runs)? _runs;

    public static string TasksFile => Path.Combine(AppPaths.DataDirectory, "tasks.json");

    public static string RunsFile => Path.Combine(AppPaths.DataDirectory, "task-runs.json");

    public static IReadOnlyList<LibraryTask> LoadTasks()
    {
        lock (Gate)
        {
            return [.. Tasks()];
        }
    }

    /// <summary>Changes the list of tasks in one step and saves it.</summary>
    public static IReadOnlyList<LibraryTask> UpdateTasks(Func<List<LibraryTask>, List<LibraryTask>> change)
    {
        lock (Gate)
        {
            var next = change([.. Tasks()]);
            Directory.CreateDirectory(AppPaths.DataDirectory);
            LibraryFiles.WriteJson(TasksFile, new TasksFileContent { Tasks = next });
            _tasks = (TasksFile, next);
            return [.. next];
        }
    }

    public static IReadOnlyList<LibraryTaskRun> LoadRuns()
    {
        lock (Gate)
        {
            return [.. Runs()];
        }
    }

    /// <summary>Adds or replaces a run (by its id) and keeps the newest <see cref="RunsKept"/> of its task.</summary>
    public static void SaveRun(LibraryTaskRun run)
    {
        UpdateRuns(runs =>
        {
            runs.RemoveAll(existing => existing.Id == run.Id);
            runs.Add(run with { Log = Shorten(run.Log) });
            var old = runs.Where(existing => existing.TaskId == run.TaskId).OrderByDescending(existing => existing.Started).Skip(RunsKept).Select(existing => existing.Id).ToHashSet();
            runs.RemoveAll(existing => old.Contains(existing.Id));
            return runs;
        });
    }

    public static void UpdateRuns(Func<List<LibraryTaskRun>, List<LibraryTaskRun>> change)
    {
        lock (Gate)
        {
            var next = change([.. Runs()]);
            Directory.CreateDirectory(AppPaths.DataDirectory);
            LibraryFiles.WriteJson(RunsFile, new RunsFileContent { Runs = [.. next.OrderBy(run => run.Started)] });
            _runs = (RunsFile, next);
        }
    }

    private static List<LibraryTask> Tasks()
    {
        if (_tasks is not { } cached || cached.Path != TasksFile)
        {
            cached = (TasksFile, LibraryFiles.ReadJson<TasksFileContent>(TasksFile)?.Tasks ?? []);
            _tasks = cached;
        }

        return cached.Tasks;
    }

    private static List<LibraryTaskRun> Runs()
    {
        if (_runs is not { } cached || cached.Path != RunsFile)
        {
            cached = (RunsFile, LibraryFiles.ReadJson<RunsFileContent>(RunsFile)?.Runs ?? []);
            _runs = cached;
        }

        return cached.Runs;
    }

    private static IReadOnlyList<string> Shorten(IReadOnlyList<string> log) => log.Count <= LogLinesKept
        ? log
        : [.. log.Take(LogLinesKept - 51), $"… {log.Count - LogLinesKept + 1} Zeilen ausgelassen …", .. log.TakeLast(50)];

    private sealed record TasksFileContent
    {
        public int Version { get; init; } = 1;

        public List<LibraryTask> Tasks { get; init; } = [];
    }

    private sealed record RunsFileContent
    {
        public int Version { get; init; } = 1;

        public List<LibraryTaskRun> Runs { get; init; } = [];
    }
}
