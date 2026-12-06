using ThixPaper.Core.Files;
using ThixPaper.Core.Infrastructure;
using ThixPaper.Core.Models;

namespace ThixPaper.Core.Business;

/// <summary>
/// Brings files into the open library: chosen or dropped files and folders, and the folders of import tasks (a scanner's folder, Downloads –
/// <see cref="TaskService"/> runs them) – every file lands in the inbox (<c>Eingang/</c>, MatPaper: the person's inbox) with its text read and suggestions made
/// in the background. A file the library has already (the same content, MatPaper's SHA-256) is left out when <see cref="AppSettings.ImportSkipsDuplicates"/>;
/// a blocked content always.
/// </summary>
public static class ImportService
{
    /// <summary>Where an import task puts what it took (unless it deletes it).</summary>
    public const string ImportedFolder = "Importiert";

    private static readonly SemaphoreSlim ImportGate = new(1, 1);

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
        return Task.Run(async () =>
        {
            var files = ExpandFiles(list);
            if (files.Count == 0)
            {
                LibraryService.RequireSession().EnsureWritable();
                throw new BusinessException("Darunter ist kein Dokument, das ThixPaper aufnimmt (PDF, Bilder, Office, Text).");
            }

            return (await AddOnPoolAsync(files, new DocumentMeta { Tags = tags ?? [] }, progress, cancellationToken)).Result;
        }, cancellationToken);
    }

    /// <summary>
    /// One round over the folder of an import task: the files that match (and are not being written) go into the inbox with the task's defaults, then into the
    /// subfolder "Importiert" or away. A file that failed stays for the next round; a duplicate or a blocked content is done with like a taken one.
    /// </summary>
    public static Task<FolderImportResult> TakeFolderAsync(ImportTaskSettings settings, CancellationToken cancellationToken = default) =>
        Task.Run(() => TakeFolderOnPoolAsync(settings, cancellationToken), cancellationToken);

    /// <summary>The files of an import folder that match its pattern (the subfolders when recursive; never "Importiert", hidden folders or a file being written).</summary>
    public static IReadOnlyList<string> MatchingFiles(ImportTaskSettings settings)
    {
        var folder = Path.GetFullPath(settings.Folder);
        var imported = Path.Combine(folder, ImportedFolder) + Path.DirectorySeparatorChar;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = settings.Recursive,
            IgnoreInaccessible = true,
            MatchCasing = MatchCasing.CaseInsensitive,
            MatchType = MatchType.Simple,
        };
        var patterns = Patterns(settings.Pattern);
        return [.. (patterns.Count == 0 ? ["*"] : patterns)
            .SelectMany(pattern => Directory.EnumerateFiles(folder, pattern, options))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(file => DocumentFormats.IsDocument(file) && !DocumentSidecar.IsSidecar(file))
            .Where(file => !file.StartsWith(imported, StringComparison.OrdinalIgnoreCase))
            .Where(file => !Path.GetRelativePath(folder, file).Split(Path.DirectorySeparatorChar).Any(part => part.StartsWith('.')))
            .Where(file => DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > TimeSpan.FromSeconds(3))
            .Order(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The single patterns of a pattern text (<c>*.pdf; *.jpg</c>).</summary>
    public static IReadOnlyList<string> Patterns(string pattern) =>
        [.. pattern.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    private static async Task<FolderImportResult> TakeFolderOnPoolAsync(ImportTaskSettings settings, CancellationToken cancellationToken)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        if (!Directory.Exists(settings.Folder))
        {
            throw new BusinessException($"Den Ordner „{settings.Folder}“ gibt es nicht oder er ist gerade nicht erreichbar.", nameof(ImportTaskSettings.Folder));
        }

        var log = new List<string>();
        IReadOnlyList<string> files;
        try
        {
            files = MatchingFiles(settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new BusinessException($"Der Ordner „{settings.Folder}“ ließ sich nicht lesen: {ex.Message}", nameof(ImportTaskSettings.Folder));
        }

        if (files.Count == 0)
        {
            return new FolderImportResult(new ImportResult([], [], []), 0, 0, log);
        }

        static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        var defaults = new DocumentMeta
        {
            Tags = [.. settings.Tags.Select(tag => tag.Trim()).Where(tag => tag.Length > 0).Distinct(StringComparer.CurrentCultureIgnoreCase)],
            Correspondent = Clean(settings.Correspondent),
            DocumentType = Clean(settings.DocumentType),
            Project = Clean(settings.Project),
        };
        var (result, taken) = await AddOnPoolAsync(files, defaults, null, cancellationToken);
        log.AddRange(result.Added.Select(document => $"Aufgenommen: {document.Meta.OriginalFileName ?? document.FileName} → {document.Path}"));
        log.AddRange(result.Duplicates.Select(file => $"Schon in der Bibliothek: {Path.GetFileName(file)}"));
        log.AddRange((result.Blocked ?? []).Select(file => $"Gesperrt, nicht aufgenommen: {Path.GetFileName(file)}"));
        log.AddRange(result.Failed.Select(line => $"Fehler: {line}"));

        var moved = 0;
        var deleted = 0;
        foreach (var file in taken)
        {
            try
            {
                if (settings.AfterImport == AfterImport.Delete)
                {
                    File.Delete(file);
                    deleted++;
                    continue;
                }

                var relative = Path.GetRelativePath(settings.Folder, Path.GetDirectoryName(file)!);
                var done = Path.Combine(settings.Folder, ImportedFolder, relative == "." ? "" : relative);
                Directory.CreateDirectory(done);
                var target = Path.Combine(done, Path.GetFileName(file));
                for (var number = 2; File.Exists(target); number++)
                {
                    target = Path.Combine(done, $"{Path.GetFileNameWithoutExtension(file)} ({number}){Path.GetExtension(file)}");
                }

                File.Move(file, target);
                moved++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log.Add($"Bleibt liegen: {Path.GetFileName(file)}: {ex.Message}");
                Log.Warning($"Imported file {file} stays: {ex.Message}");
            }
        }

        return new FolderImportResult(result, moved, deleted, log);
    }

    /// <summary>Adds the files with <paramref name="defaults"/> (tags, names); returns what happened and the files that are done with (all but the failed ones).</summary>
    private static async Task<(ImportResult Result, IReadOnlyList<string> Taken)> AddOnPoolAsync(IReadOnlyList<string> files, DocumentMeta defaults,
        IProgress<WorkProgress>? progress, CancellationToken cancellationToken)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        var added = new List<DocumentRecord>();
        var duplicates = new List<string>();
        var failed = new List<string>();
        var blocked = new List<string>();
        var taken = new List<string>();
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
                        taken.Add(file);
                        continue;
                    }

                    if (!seen.Add(hash) || (skipDuplicates && session.Index.FindByHash(hash).Count > 0))
                    {
                        duplicates.Add(file);
                        taken.Add(file);
                        continue;
                    }

                    var meta = defaults with
                    {
                        Title = Path.GetFileNameWithoutExtension(file),
                        OriginalFileName = Path.GetFileName(file),
                        Reviewed = false,
                    };
                    added.Add(await session.OneByOneAsync(() => session.Source.AddFileAsync(session.Index, file, meta, hash, cancellationToken), cancellationToken));
                    taken.Add(file);
                }
                catch (Sources.ContentRefusedException refused)
                {
                    // MatPaper decides itself: its blocklist ("gesperrt") or a file it has already
                    (refused.IsBlocked ? blocked : duplicates).Add(file);
                    taken.Add(file);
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

        return (new ImportResult(added, duplicates, failed, blocked), taken);
    }
}
