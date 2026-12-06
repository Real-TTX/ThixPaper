using System.Globalization;
using System.Text;
using ThixPaper.Core.Files;
using ThixPaper.Core.Infrastructure;
using ThixPaper.Core.Models;

namespace ThixPaper.Core.Business;

/// <summary>How an export writes its copies.</summary>
public sealed record ExportOptions(string TargetFolder, string PathTemplate, bool WithSidecar, bool WriteCsv);

/// <summary>
/// Copies documents of the open library into a folder outside it, named by a template (MatPaper's tokens), with the metadata file beside each copy and a list
/// <c>dokumente.csv</c> – for a backup, the tax adviser, a stick. Works for every library (a MatPaper library downloads the files). Only what is new or changed is
/// copied: a copy with the same size and content (SHA-256) stays; a changed document overwrites its earlier copy; a renamed one moves it. The target keeps a small
/// manifest (<c>.thixpaper-export.json</c>: document → path, size, hash) for that – it is outside the library, never part of its format.
/// </summary>
public static class ExportService
{
    public const string ManifestFileName = ".thixpaper-export.json";

    public const string CsvFileName = "dokumente.csv";

    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    /// <summary>
    /// "Exportieren …" of the document list: the documents of <paramref name="ids"/> into <paramref name="targetFolder"/> by the library's template, with the
    /// metadata files and the CSV list.
    /// </summary>
    public static Task<ExportResult> ExportAsync(IReadOnlyCollection<long> ids, string targetFolder, IProgress<WorkProgress>? progress = null,
        CancellationToken cancellationToken = default) => Task.Run(async () =>
    {
        var session = LibraryService.RequireSession();
        var target = (targetFolder ?? "").Trim();
        if (TargetProblem(target) is { } problem)
        {
            throw new BusinessException(problem, nameof(ExportTaskSettings.TargetFolder));
        }

        if (ids.Count == 0)
        {
            throw new BusinessException("Es ist kein Dokument gewählt und die Liste ist leer.");
        }

        var documents = Ordered(session.Index.FindMany(ids), ids);
        return await RunAsync(documents, new ExportOptions(target, session.Library.PathTemplate, WithSidecar: true, WriteCsv: true), progress, cancellationToken);
    }, cancellationToken);

    /// <summary>Why a folder cannot take an export (null: it can): an absolute path, outside every library.</summary>
    public static string? TargetProblem(string folder)
    {
        if (folder.Length == 0)
        {
            return "Wähle den Ordner, in den die Kopien kommen.";
        }

        if (!Path.IsPathFullyQualified(folder))
        {
            return $"„{folder}“ ist kein vollständiger Pfad eines Ordners.";
        }

        return TaskService.LibraryContaining(folder) is { } library ? $"Der Ordner liegt in der Bibliothek „{library}“ – wähle einen Ordner außerhalb." : null;
    }

    /// <summary>The documents of a selection in the open library (a saved search, or the selection's own filter), in the order of the library.</summary>
    public static IReadOnlyList<DocumentRecord> Select(ExportSelection selection)
    {
        var session = LibraryService.RequireSession();
        DocumentQuery query;
        if (selection.SavedSearchId is { } id)
        {
            var search = SearchService.Find(id) ?? throw new BusinessException("Die gespeicherte Suche gibt es in dieser Bibliothek nicht (mehr).", nameof(ExportTaskSettings.Selection));
            query = new DocumentQuery { Scope = search.Scope, Filter = search.Filter, Sort = DocumentSort.Oldest };
        }
        else
        {
            static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            query = new DocumentQuery
            {
                Scope = selection.Scope == ExportScope.Inbox ? DocumentScope.Inbox : DocumentScope.All,
                Sort = DocumentSort.Oldest,
                Filter = new DocumentFilter
                {
                    Text = selection.Text.Trim(),
                    Correspondent = Clean(selection.Correspondent),
                    DocumentType = Clean(selection.DocumentType),
                    Project = Clean(selection.Project),
                    Tags = Clean(selection.Tag) is { } tag ? [tag] : [],
                },
            };
        }

        var ids = session.Index.QueryIds(query);
        var documents = Ordered(session.Index.FindMany(ids), ids);
        return selection.SavedSearchId is null && selection.Scope == ExportScope.Reviewed ? [.. documents.Where(document => document.Meta.Reviewed)] : documents;
    }

    /// <summary>The export itself (on the thread pool already): copies, moves, metadata files, the CSV list and the manifest.</summary>
    internal static async Task<ExportResult> RunAsync(IReadOnlyList<DocumentRecord> documents, ExportOptions options, IProgress<WorkProgress>? progress,
        CancellationToken cancellationToken)
    {
        var session = LibraryService.RequireSession();
        var root = Path.GetFullPath(options.TargetFolder);
        try
        {
            Directory.CreateDirectory(root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new BusinessException($"Der Ordner „{root}“ ließ sich nicht anlegen: {ex.Message}", nameof(ExportTaskSettings.TargetFolder));
        }

        var template = string.IsNullOrWhiteSpace(options.PathTemplate) ? session.Library.PathTemplate : options.PathTemplate;
        var manifestPath = Path.Combine(root, ManifestFileName);
        var manifest = LibraryFiles.ReadJson<ExportManifest>(manifestPath) ?? new ExportManifest();
        var entries = manifest.Documents.GroupBy(entry => entry.Key).ToDictionary(group => group.Key, group => group.Last());
        var log = new List<string>();
        var failed = new List<string>();
        var rows = new List<(string Path, DocumentRecord Document)>();
        int copied = 0, moved = 0, updated = 0, unchanged = 0;

        // first every path: twins of one run and copies of documents outside this run keep their places, " (2)" makes room
        var keys = documents.Select(KeyOf).ToHashSet();
        var taken = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries.Values.Where(entry => !keys.Contains(entry.Key) && File.Exists(Local(root, entry.Path))))
        {
            taken[entry.Path] = entry.Key;
        }

        var planned = new List<(DocumentRecord Document, string Key, string Path)>();
        foreach (var document in documents)
        {
            var key = KeyOf(document);
            var path = Free(PathTemplate.Build(template, document.Meta, document.EffectiveDate, document.FileName), key, taken);
            taken[path] = key;
            planned.Add((document, key, path));
        }

        try
        {
            for (var index = 0; index < planned.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new WorkProgress(index, planned.Count));
                var (document, key, path) = planned[index];
                var local = Local(root, path);
                try
                {
                    entries.TryGetValue(key, out var entry);
                    // its earlier copy – unless another document of this run has that place now
                    var earlier = entry is not null && !entry.Path.Equals(path, StringComparison.Ordinal) &&
                                  !(taken.TryGetValue(entry.Path, out var owner) && owner != key)
                        ? Local(root, entry.Path)
                        : null;
                    var changed = false;

                    // renamed (another title, correspondent, date): its earlier copy moves along instead of a second one
                    if (earlier is not null && File.Exists(earlier) && !File.Exists(local))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(local)!);
                        File.Move(earlier, local);
                        if (File.Exists(DocumentSidecar.PathOf(earlier)))
                        {
                            File.Move(DocumentSidecar.PathOf(earlier), DocumentSidecar.PathOf(local), overwrite: true);
                        }

                        RemoveEmptyFolders(root, Path.GetDirectoryName(earlier)!);
                        log.Add($"Verschoben: {entry!.Path} → {path}");
                        moved++;
                        changed = true;
                        entry = entry with { Path = path };
                    }

                    var hash = document.ContentHash;
                    var same = File.Exists(local) && IsSame(local, entry is not null && entry.Path == path ? entry : null, document.Size, hash);
                    if (!same)
                    {
                        var source = await session.Source.GetLocalFileAsync(document, cancellationToken);
                        if (hash.Length == 0)
                        {
                            hash = ContentHash.Of(source);
                        }

                        same = File.Exists(local) && IsSame(local, null, new FileInfo(source).Length, hash);
                        if (!same)
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(local)!);
                            var temporary = local + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
                            File.Copy(source, temporary);
                            File.SetLastWriteTimeUtc(temporary, File.GetLastWriteTimeUtc(source));
                            File.Move(temporary, local, overwrite: true);
                            log.Add($"Kopiert: {path}");
                            copied++;
                            changed = true;
                        }
                    }

                    if (options.WithSidecar && WriteSidecarWhenChanged(local, document.Meta, hash) && !changed)
                    {
                        log.Add($"Metadaten aktualisiert: {path}");
                        updated++;
                        changed = true;
                    }

                    // an earlier copy of the same document that could not move (its new place was there already) goes
                    if (earlier is not null && File.Exists(earlier))
                    {
                        File.Delete(earlier);
                        if (File.Exists(DocumentSidecar.PathOf(earlier)))
                        {
                            File.Delete(DocumentSidecar.PathOf(earlier));
                        }

                        RemoveEmptyFolders(root, Path.GetDirectoryName(earlier)!);
                        log.Add($"Alte Kopie entfernt: {Path.GetRelativePath(root, earlier).Replace(Path.DirectorySeparatorChar, '/')}");
                    }

                    if (!changed)
                    {
                        unchanged++;
                    }

                    var file = new FileInfo(local);
                    entries[key] = new ExportManifestEntry
                    {
                        Key = key,
                        Path = path,
                        Title = document.DisplayTitle,
                        Size = file.Length,
                        ContentHash = hash,
                        Modified = new DateTimeOffset(file.LastWriteTimeUtc).ToUnixTimeMilliseconds(),
                        ExportDate = AppClock.Now,
                    };
                    rows.Add((path, document));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BusinessException or Platform.StorageException)
                {
                    failed.Add($"{document.DisplayTitle}: {ex.Message}");
                    log.Add($"Fehler: {document.DisplayTitle}: {ex.Message}");
                    Log.Warning($"Export of {document.Path} to {root}: {ex.Message}");
                }
            }

            progress?.Report(new WorkProgress(planned.Count, planned.Count));
            if (options.WriteCsv)
            {
                WriteCsv(Path.Combine(root, CsvFileName), rows);
            }
        }
        finally
        {
            LibraryFiles.WriteJson(manifestPath, manifest with
            {
                LibraryId = session.Library.Id,
                LibraryName = session.Library.Name,
                Generator = $"{AppInfo.ProductName} {AppInfo.Version}",
                UpdateDate = AppClock.Now,
                Documents = [.. entries.Values.OrderBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase)],
            });
            HideOnWindows(manifestPath);
        }

        if (unchanged > 0)
        {
            log.Add(unchanged == 1 ? "1 Dokument unverändert." : $"{unchanged} Dokumente unverändert.");
        }

        return new ExportResult(copied, moved, updated, unchanged, failed, log);
    }

    /// <summary>The key of a document in the manifest: MatPaper's id, else its token (kept through every move), else its path.</summary>
    private static string KeyOf(DocumentRecord document) =>
        document.RemoteId.Length > 0 ? "matpaper:" + document.RemoteId : document.Meta.Token is { } token ? token.ToString("D") : "path:" + document.Path;

    private static List<DocumentRecord> Ordered(IReadOnlyList<DocumentRecord> documents, IEnumerable<long> ids)
    {
        var byId = documents.ToDictionary(document => document.Id);
        return [.. ids.Distinct().Select(id => byId.GetValueOrDefault(id)).OfType<DocumentRecord>()];
    }

    private static string Local(string root, string path) => Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>The path itself, or "name (2).pdf" when another document has it.</summary>
    private static string Free(string path, string key, Dictionary<string, string> taken)
    {
        var candidate = path;
        var extension = System.IO.Path.GetExtension(path);
        var stem = path[..^extension.Length];
        for (var number = 2; taken.TryGetValue(candidate, out var owner) && owner != key; number++)
        {
            candidate = $"{stem} ({number}){extension}";
        }

        return candidate;
    }

    /// <summary>Whether the copy has the content already: the manifest's size, time and hash (no reading), else the same size and SHA-256.</summary>
    private static bool IsSame(string local, ExportManifestEntry? entry, long size, string hash)
    {
        if (hash.Length == 0)
        {
            return false;
        }

        var file = new FileInfo(local);
        if (file.Length != size)
        {
            return false;
        }

        if (entry is not null && entry.Size == file.Length && entry.ContentHash == hash &&
            entry.Modified == new DateTimeOffset(file.LastWriteTimeUtc).ToUnixTimeMilliseconds())
        {
            return true;
        }

        return string.Equals(ContentHash.Of(local), hash, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Writes the metadata file beside the copy when it says something else than the document now; true when it was written.</summary>
    private static bool WriteSidecarWhenChanged(string local, DocumentMeta meta, string hash)
    {
        var sidecar = DocumentSidecar.PathOf(local);
        if (DocumentSidecar.Read(sidecar) is { } existing && existing.Meta.Equivalent(meta) && existing.ContentHash == hash)
        {
            return false;
        }

        DocumentSidecar.Write(sidecar, meta, hash, $"{AppInfo.ProductName} {AppInfo.Version}");
        return true;
    }

    /// <summary>The list of the documents (semicolons and decimal commas, as German Excel opens it; UTF-8 with BOM). Written only when it changed.</summary>
    private static void WriteCsv(string path, IReadOnlyList<(string Path, DocumentRecord Document)> rows)
    {
        var text = new StringBuilder();
        text.AppendLine(string.Join(';', "Datei", "Titel", "Datum", "Korrespondent", "Dokumenttyp", "Projekt", "Tags", "Archivnummer", "Rechnungsnummer",
            "Netto", "Steuer", "Brutto", "Währung", "Fällig", "Übernommen", "Hinzugefügt", "Originaldatei", "SHA-256"));
        foreach (var (file, document) in rows.OrderBy(row => row.Path, StringComparer.OrdinalIgnoreCase))
        {
            var meta = document.Meta;
            text.AppendLine(string.Join(';', new[]
            {
                file, document.DisplayTitle, document.EffectiveDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), meta.Correspondent, meta.DocumentType,
                meta.Project, string.Join(", ", meta.Tags), meta.ArchiveSerialNumber?.ToString(CultureInfo.InvariantCulture), meta.InvoiceNumber,
                meta.NetAmount?.ToString("0.00", German), meta.TaxAmount?.ToString("0.00", German), meta.GrossAmount?.ToString("0.00", German), meta.Currency,
                meta.DueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), meta.Reviewed ? "ja" : "nein",
                document.AddedDate.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), meta.OriginalFileName, document.ContentHash,
            }.Select(Cell)));
        }

        var content = text.ToString();
        if (File.Exists(path) && File.ReadAllText(path, Encoding.UTF8) == content)
        {
            return;
        }

        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        File.WriteAllText(temporary, content, new UTF8Encoding(true));
        File.Move(temporary, path, overwrite: true);
    }

    private static string Cell(string? value)
    {
        value ??= "";
        return value.IndexOfAny([';', '"', '\n', '\r']) >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
    }

    private static void RemoveEmptyFolders(string root, string folder)
    {
        try
        {
            var current = new DirectoryInfo(folder);
            var top = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            while (current is not null && !Path.TrimEndingDirectorySeparator(current.FullName).Equals(top, StringComparison.OrdinalIgnoreCase) &&
                   current.Exists && !current.EnumerateFileSystemInfos().Any())
            {
                current.Delete();
                current = current.Parent;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // an empty folder left is harmless
        }
    }

    private static void HideOnWindows(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.Hidden);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // only cosmetic
        }
    }

    /// <summary>The manifest of an export target: which document lies where, with the size, time and hash of its copy.</summary>
    internal sealed record ExportManifest
    {
        public int Version { get; init; } = 1;

        public Guid LibraryId { get; init; }

        public string LibraryName { get; init; } = "";

        public string Generator { get; init; } = "";

        public DateTimeOffset UpdateDate { get; init; }

        public List<ExportManifestEntry> Documents { get; init; } = [];
    }

    internal sealed record ExportManifestEntry
    {
        public string Key { get; init; } = "";

        /// <summary>The path of the copy in the target (<c>/</c> between folders).</summary>
        public string Path { get; init; } = "";

        public string Title { get; init; } = "";

        public long Size { get; init; }

        public string ContentHash { get; init; } = "";

        /// <summary>The time of the copy (Unix milliseconds): unchanged size, time and hash spare reading it again.</summary>
        public long Modified { get; init; }

        public DateTimeOffset ExportDate { get; init; }
    }
}
