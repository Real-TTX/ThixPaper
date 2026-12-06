using ThixPaper.Core.Files;
using ThixPaper.Core.Infrastructure;
using ThixPaper.Core.Models;

namespace ThixPaper.Core.Business;

/// <summary>
/// Brings files into the open library: chosen or dropped files and folders, and the watched folders of this computer (a scanner's folder, Downloads) – every
/// file lands in the inbox (<c>Eingang/</c>, MatPaper: the person's inbox) with its text read and suggestions made in the background. A file the library has
/// already (the same content, MatPaper's SHA-256) is left out when <see cref="AppSettings.ImportSkipsDuplicates"/>.
/// </summary>
public static class ImportService
{
    /// <summary>Where a watched folder puts what it took (the files are never deleted).</summary>
    public const string ImportedFolder = "Importiert";

    private static readonly SemaphoreSlim ImportGate = new(1, 1);
    private static CancellationTokenSource? _watch;

    /// <summary>Files of watched folders came in (any thread).</summary>
    public static event EventHandler<ImportResult>? WatchedImported;

    /// <summary>The documents among paths (folders are read with everything in them).</summary>
    public static IReadOnlyList<string> ExpandFiles(IEnumerable<string> paths)
    {
        var files = new List<string>();
        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                files.AddRange(Directory.EnumerateFiles(path, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                    .Where(file => DocumentFormats.IsDocument(file) && !file.Split(Path.DirectorySeparatorChar).Any(part => part.StartsWith('.')))
                    .Order(StringComparer.OrdinalIgnoreCase));
            }
            else if (File.Exists(path) && DocumentFormats.IsDocument(path))
            {
                files.Add(path);
            }
        }

        return [.. files.Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Adds files (and the documents in folders) to the inbox of the open library; the files themselves stay where they are.</summary>
    public static Task<ImportResult> AddAsync(IEnumerable<string> paths, IReadOnlyList<string>? tags = null, IProgress<WorkProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var list = paths.ToList();

        // on the thread pool: the gate is never held over the dispatcher of a window that may be gone meanwhile
        return Task.Run(() => AddOnPoolAsync(list, tags, progress, cancellationToken), cancellationToken);
    }

    private static async Task<ImportResult> AddOnPoolAsync(IReadOnlyList<string> paths, IReadOnlyList<string>? tags, IProgress<WorkProgress>? progress,
        CancellationToken cancellationToken)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        var files = ExpandFiles(paths);
        if (files.Count == 0)
        {
            throw new BusinessException("Darunter ist kein Dokument, das ThixPaper aufnimmt (PDF, Bilder, Office, Text).");
        }

        var added = new List<DocumentRecord>();
        var duplicates = new List<string>();
        var failed = new List<string>();
        var blocked = new List<string>();
        var seen = new HashSet<string>();
        var skipDuplicates = SettingsService.Get().ImportSkipsDuplicates;
        await ImportGate.WaitAsync(cancellationToken);
        try
        {
            for (var index = 0; index < files.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new WorkProgress(index, files.Count));
                var file = files[index];
                try
                {
                    var hash = await Task.Run(() => ContentHash.Of(file), cancellationToken);
                    if (session.Source.IsBlocked(hash))
                    {
                        blocked.Add(file);
                        continue;
                    }

                    if (!seen.Add(hash) || (skipDuplicates && session.Index.FindByHash(hash).Count > 0))
                    {
                        duplicates.Add(file);
                        continue;
                    }

                    var meta = new DocumentMeta
                    {
                        Title = Path.GetFileNameWithoutExtension(file),
                        OriginalFileName = Path.GetFileName(file),
                        Tags = tags ?? [],
                        Reviewed = false,
                    };
                    added.Add(await session.OneByOneAsync(() => session.Source.AddFileAsync(session.Index, file, meta, hash, cancellationToken), cancellationToken));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BusinessException or Platform.StorageException)
                {
                    failed.Add($"{Path.GetFileName(file)}: {ex.Message}");
                    Log.Warning($"Import of {file}: {ex.Message}");
                }
            }

            progress?.Report(new WorkProgress(files.Count, files.Count));
        }
        finally
        {
            ImportGate.Release();
        }

        if (added.Count > 0)
        {
            LibraryService.RaiseChanged();
            TextService.Kick();
        }

        return new ImportResult(added, duplicates, failed, blocked);
    }

    // ---- Watched folders -------------------------------------------------------------------------------------------

    /// <summary>Starts (or restarts) watching the folders of the settings; the app calls it at start and after the settings changed.</summary>
    public static void StartWatching()
    {
        _watch?.Cancel();
        var folders = SettingsService.Get().WatchFolders.Where(folder => folder.Length > 0).ToList();
        if (folders.Count == 0)
        {
            _watch = null;
            return;
        }

        var stop = new CancellationTokenSource();
        _watch = stop;
        _ = Task.Run(() => WatchAsync(stop.Token), CancellationToken.None);
    }

    public static void StopWatching()
    {
        _watch?.Cancel();
        _watch = null;
    }

    private static async Task WatchAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await TakeWatchedFilesAsync(cancellationToken);
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(5, SettingsService.Get().WatchIntervalSeconds)), cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // stopped
        }
    }

    /// <summary>One round over the watched folders: what lies there (and is not being written) goes into the inbox and then into the folder "Importiert".</summary>
    public static async Task<ImportResult> TakeWatchedFilesAsync(CancellationToken cancellationToken = default)
    {
        var none = new ImportResult([], [], []);
        if (LibraryService.Session is not { } session || !session.Source.CanWrite)
        {
            return none;
        }

        var files = new List<string>();
        foreach (var folder in SettingsService.Get().WatchFolders.Where(Directory.Exists))
        {
            try
            {
                files.AddRange(Directory.EnumerateFiles(folder)
                    .Where(DocumentFormats.IsDocument)
                    .Where(file => DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > TimeSpan.FromSeconds(3)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warning($"Watched folder {folder}: {ex.Message}");
            }
        }

        if (files.Count == 0)
        {
            return none;
        }

        var result = await AddAsync(files, cancellationToken: cancellationToken);
        var failedNames = result.Failed.Select(line => line.Split(':')[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files.Where(file => !failedNames.Contains(Path.GetFileName(file))))
        {
            try
            {
                var done = Path.Combine(Path.GetDirectoryName(file)!, ImportedFolder);
                Directory.CreateDirectory(done);
                var target = Path.Combine(done, Path.GetFileName(file));
                for (var number = 2; File.Exists(target); number++)
                {
                    target = Path.Combine(done, $"{Path.GetFileNameWithoutExtension(file)} ({number}){Path.GetExtension(file)}");
                }

                File.Move(file, target);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warning($"Watched file {file} stays: {ex.Message}");
            }
        }

        WatchedImported?.Invoke(null, result);
        return result;
    }
}
