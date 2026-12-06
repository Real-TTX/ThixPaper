using System.Globalization;
using System.Text.Json;
using ThixPaper.Core.Files;
using ThixPaper.Core.Infrastructure;
using ThixPaper.Core.Models;
using ThixPaper.Core.Platform;

namespace ThixPaper.Core.Sources;

/// <summary>
/// A library in MatPaper: the documents stay on the server; ThixPaper lists them, shows and searches them (the files and MatPaper's recognised text are
/// downloaded into the cache of this computer), changes tags, amounts, invoice number and due date and adds new documents (they land in the person's
/// inbox in MatPaper). A MatPaper that says so in <c>GET me</c> (<c>features</c>) also takes title, date, correspondent, type, project, ASN and the inbox
/// (<c>filing</c>: it files the document as its own page does, new names are made), deletes (<c>delete</c>) and gives its thumbnails (<c>thumbnail</c>); an
/// older one keeps those fields read-only here. Its lists of names stay MatPaper's. Saved searches of a MatPaper library are kept on this computer.
/// </summary>
internal sealed class MatPaperSource(Library library, string? apiKey) : IDocumentSource
{
    private const string ChangedSinceKey = "matpaper-changed-since";
    private MatPaperClient? _client;
    private MatPaperAccount? _account;

    public Library Library { get; } = library;

    public string? Root => null;

    public string CacheDirectory => Path.Combine(AppPaths.LibraryDirectory(Library.Id), "cache");

    public bool CanWrite => _account?.CanWrite == true;

    public bool CanChangeFiling => _account is { CanWrite: true, CanFile: true };

    public bool HasTrash => false;

    public bool CanDelete => _account is { CanWrite: true, CanDelete: true };

    public bool CanEditCatalog => false;

    private MatPaperClient Client => _client ?? throw new InvalidOperationException("the library is not open");

    private string SearchesDirectory => Path.Combine(AppPaths.LibraryDirectory(Library.Id), "searches");

    public async Task OpenAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(apiKey))
        {
            throw new StorageException(StorageErrorKind.Authentication, "Dieser Computer ist bei MatPaper nicht angemeldet. Melde ihn in der Bibliothek an (Im Browser anmelden).");
        }

        _client?.Dispose();
        _client = MatPaperClient.Create(Library.ServerUrl, apiKey);
        _account = await _client.GetAccountAsync(cancellationToken);
    }

    public async Task<ScanResult> ScanAsync(DocumentIndex index, IProgress<WorkProgress>? progress, CancellationToken cancellationToken)
    {
        var started = AppClock.Now;
        var known = index.All().Where(document => document.RemoteId.Length > 0).ToDictionary(document => document.RemoteId, StringComparer.Ordinal);
        int added = 0, changed = 0, total = 0;
        for (var page = 1; ; page++)
        {
            var answer = await Client.GetDocumentsAsync(page, null, cancellationToken);
            foreach (var item in answer.Items)
            {
                total++;
                var remoteId = item.Id.ToString(CultureInfo.InvariantCulture);
                known.Remove(remoteId, out var existing);
                var record = ToRecord(item, existing);
                if (existing is not null && existing.FileModified == record.FileModified && existing.Path == record.Path)
                {
                    continue;
                }

                Put(index, record, existing);
                if (existing is null)
                {
                    added++;
                }
                else
                {
                    changed++;
                }
            }

            progress?.Report(new WorkProgress(total, answer.Total));
            if (answer.Items.Count == 0 || page * answer.PageSize >= answer.Total)
            {
                break;
            }
        }

        // a document no longer listed was deleted, ignored or is no longer shared with the person
        foreach (var gone in known.Values)
        {
            index.Remove(gone.Id);
        }

        index.SetState(ChangedSinceKey, started.ToString("O", CultureInfo.InvariantCulture));
        index.SetState("last-scan", AppClock.Now.ToString("O", CultureInfo.InvariantCulture));
        return new ScanResult(added, changed, known.Count, 0, total);
    }

    public async Task<bool> PollChangesAsync(DocumentIndex index, CancellationToken cancellationToken)
    {
        if (!DateTimeOffset.TryParse(index.GetState(ChangedSinceKey), CultureInfo.InvariantCulture, DateTimeStyles.None, out var since))
        {
            return false;
        }

        var started = AppClock.Now;
        var changed = false;
        for (var page = 1; ; page++)
        {
            var answer = await Client.GetDocumentsAsync(page, since.AddSeconds(-5), cancellationToken);
            foreach (var item in answer.Items)
            {
                var existing = index.FindByRemoteId(item.Id.ToString(CultureInfo.InvariantCulture));
                var record = ToRecord(item, existing);
                if (existing is not null && existing.FileModified == record.FileModified && existing.Path == record.Path)
                {
                    continue;
                }

                Put(index, record, existing);
                changed = true;
            }

            if (answer.Items.Count == 0 || page * answer.PageSize >= answer.Total)
            {
                break;
            }
        }

        index.SetState(ChangedSinceKey, started.ToString("O", CultureInfo.InvariantCulture));
        return changed;
    }

    public async Task<string> GetLocalFileAsync(DocumentRecord document, CancellationToken cancellationToken)
    {
        var folder = Path.Combine(CacheDirectory, "files");
        Directory.CreateDirectory(folder);
        var local = Path.Combine(folder, $"{document.RemoteId}-{document.FileModified}{Path.GetExtension(document.FileName)}");
        if (!File.Exists(local))
        {
            foreach (var older in Directory.EnumerateFiles(folder, document.RemoteId + "-*"))
            {
                TryDelete(older);
            }

            await Client.DownloadFileAsync(long.Parse(document.RemoteId, CultureInfo.InvariantCulture), local, cancellationToken);
        }

        return local;
    }

    public async Task<string?> GetLibraryTextAsync(DocumentRecord document, CancellationToken cancellationToken) =>
        await Client.GetTextAsync(long.Parse(document.RemoteId, CultureInfo.InvariantCulture), cancellationToken);

    public async Task<DocumentRecord> SaveMetaAsync(DocumentIndex index, DocumentRecord document, DocumentMeta meta, FilingMode filing, CancellationToken cancellationToken)
    {
        var before = document.Meta;
        var filingChanged = before.Title != meta.Title || before.Date != meta.Date || before.Correspondent != meta.Correspondent ||
                            before.DocumentType != meta.DocumentType || before.Project != meta.Project || before.Reviewed != meta.Reviewed ||
                            before.ArchiveSerialNumber != meta.ArchiveSerialNumber;
        if (filingChanged && !CanChangeFiling)
        {
            throw new BusinessException("Titel, Datum, Korrespondent, Typ, Projekt und Eingang werden in dieser MatPaper-Version in MatPaper selbst geändert.");
        }

        var add = meta.Tags.Except(before.Tags, StringComparer.CurrentCultureIgnoreCase).ToList();
        var remove = before.Tags.Except(meta.Tags, StringComparer.CurrentCultureIgnoreCase).ToList();

        // new names (a new tag too) are made in MatPaper; without createNames it refuses a tag it doesn't know
        System.Text.Json.Nodes.JsonObject? filingFields = filingChanged || add.Count > 0 ? new System.Text.Json.Nodes.JsonObject { ["createNames"] = true } : null;
        if (filingChanged && filingFields is not null)
        {
            if (before.Title != meta.Title)
            {
                filingFields["title"] = meta.Title.Length > 0 ? meta.Title : document.FileName;
            }

            if (before.Date != meta.Date)
            {
                filingFields["date"] = meta.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }

            if (before.Correspondent != meta.Correspondent)
            {
                filingFields["correspondent"] = meta.Correspondent;
            }

            if (before.DocumentType != meta.DocumentType)
            {
                filingFields["type"] = meta.DocumentType;
            }

            if (before.Project != meta.Project)
            {
                filingFields["project"] = meta.Project;
            }

            if (before.ArchiveSerialNumber != meta.ArchiveSerialNumber)
            {
                filingFields["archiveSerialNumber"] = meta.ArchiveSerialNumber;
            }

            if (before.Reviewed != meta.Reviewed)
            {
                filingFields["review"] = meta.Reviewed ? "reviewed" : "pending";
            }
        }

        // only what changed: MatPaper refuses every amount, currency, due date and invoice number of an e-invoice (they come from its data)
        var moneyChanged = !before.IsEInvoice && (before.GrossAmount != meta.GrossAmount || before.NetAmount != meta.NetAmount || before.TaxAmount != meta.TaxAmount ||
                                                  before.Currency != meta.Currency || before.DueDate != meta.DueDate);
        var amountsCleared = moneyChanged && before.HasAmount && !meta.HasAmount && meta.TaxAmount is null;
        var change = new MatPaperChange
        {
            Gross = moneyChanged && !amountsCleared ? meta.GrossAmount : null,
            Net = moneyChanged && !amountsCleared ? meta.NetAmount : null,
            Tax = moneyChanged && !amountsCleared && !(meta.GrossAmount is not null && meta.NetAmount is not null) ? meta.TaxAmount : null,
            Currency = moneyChanged && meta.HasAmount ? meta.Currency ?? "EUR" : null,
            DueDate = moneyChanged ? meta.DueDate : null,
            InvoiceNumber = !before.IsEInvoice && meta.InvoiceNumber != before.InvoiceNumber ? meta.InvoiceNumber ?? "" : null,
            ClearAmounts = amountsCleared,
            AddTags = add.Count > 0 ? add : null,
            RemoveTags = remove.Count > 0 ? remove : null,
        };
        var answer = await Client.ChangeAsync(long.Parse(document.RemoteId, CultureInfo.InvariantCulture), change, filingFields, cancellationToken);
        var record = ToRecord(answer, document);
        Put(index, record, document);
        return index.FindByRemoteId(document.RemoteId) ?? record;
    }

    public async Task<DocumentRecord> AddFileAsync(DocumentIndex index, string sourcePath, DocumentMeta meta, string contentHash, CancellationToken cancellationToken)
    {
        var answer = await Client.UploadAsync(sourcePath, meta.Correspondent, meta.DocumentType, meta.Tags, meta.Project, cancellationToken);
        var uploaded = answer.Documents.FirstOrDefault(document => document.Id is not null)
            ?? throw new BusinessException(answer.Failed.FirstOrDefault() ?? $"MatPaper hat „{Path.GetFileName(sourcePath)}“ nicht angenommen.");
        if (uploaded.Status == "duplicate")
        {
            throw new BusinessException($"MatPaper hat „{Path.GetFileName(sourcePath)}“ schon.");
        }

        var document = await Client.GetDocumentAsync(uploaded.Id!.Value, cancellationToken);
        var record = ToRecord(document, null);
        Put(index, record, null);
        return index.FindByRemoteId(record.RemoteId) ?? record;
    }

    public async Task TrashAsync(DocumentIndex index, IReadOnlyList<DocumentRecord> documents, CancellationToken cancellationToken)
    {
        if (!CanDelete)
        {
            throw new BusinessException("Dokumente werden in dieser MatPaper-Version in MatPaper gelöscht.");
        }

        foreach (var document in documents)
        {
            await Client.DeleteAsync(long.Parse(document.RemoteId, CultureInfo.InvariantCulture), cancellationToken);
            index.Remove(document.Id);
        }
    }

    public async Task<byte[]?> GetLibraryThumbnailAsync(DocumentRecord document, CancellationToken cancellationToken) =>
        _account?.HasThumbnails == true ? await Client.GetThumbnailAsync(long.Parse(document.RemoteId, CultureInfo.InvariantCulture), cancellationToken) : null;

    public Task<IReadOnlyList<TrashEntry>> ListTrashAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<TrashEntry>>([]);

    public Task RestoreAsync(DocumentIndex index, IReadOnlyList<TrashEntry> entries, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task EmptyTrashAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public bool CanBlock => false;

    public Task BlockAsync(DocumentIndex index, IReadOnlyList<DocumentRecord> documents, CancellationToken cancellationToken) =>
        throw new BusinessException("Dokumente werden in dieser MatPaper-Version in MatPaper gesperrt.");

    public Task<IReadOnlyList<BlockedEntry>> ListBlockedAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<BlockedEntry>>([]);

    public Task ReleaseBlockedAsync(IReadOnlyList<BlockedEntry> entries, CancellationToken cancellationToken) => Task.CompletedTask;

    public bool IsBlocked(string contentHash) => false;

    public async Task<LibraryCatalog> LoadCatalogAsync(CancellationToken cancellationToken)
    {
        var catalog = new LibraryCatalog();
        catalog.Correspondents.AddRange((await Client.GetNamesAsync("correspondents", cancellationToken)).Select(Entry));
        catalog.DocumentTypes.AddRange((await Client.GetNamesAsync("document-types", cancellationToken)).Select(Entry));
        catalog.Tags.AddRange((await Client.GetNamesAsync("tags", cancellationToken)).Select(Entry));
        catalog.Projects.AddRange((await Client.GetNamesAsync("projects", cancellationToken)).Select(Entry));
        return catalog;

        static CatalogFileEntry Entry(MatPaperNamed named) => new() { Name = named.Name, Color = named.Color };
    }

    public Task SaveCatalogAsync(LibraryCatalog catalog, CancellationToken cancellationToken) =>
        throw new BusinessException("Korrespondenten, Typen, Tags und Projekte einer MatPaper-Bibliothek werden in MatPaper verwaltet.");

    public Task<IReadOnlyList<SavedSearch>> LoadSearchesAsync(CancellationToken cancellationToken) => Task.Run(() =>
        Directory.Exists(SearchesDirectory)
            ? (IReadOnlyList<SavedSearch>)[.. Directory.EnumerateFiles(SearchesDirectory, "*.json").Select(LibraryFiles.ReadJson<SavedSearch>).OfType<SavedSearch>()
                .OrderBy(search => search.Name, StringComparer.CurrentCultureIgnoreCase)]
            : [], cancellationToken);

    public Task SaveSearchAsync(SavedSearch search, CancellationToken cancellationToken) => Task.Run(() =>
    {
        Directory.CreateDirectory(SearchesDirectory);
        LibraryFiles.WriteJson(Path.Combine(SearchesDirectory, search.Id.ToString("N") + ".json"), search);
    }, cancellationToken);

    public Task DeleteSearchAsync(Guid id, CancellationToken cancellationToken) => Task.Run(() => TryDelete(Path.Combine(SearchesDirectory, id.ToString("N") + ".json")), cancellationToken);

    public void Dispose() => _client?.Dispose();

    /// <summary>The index row of a MatPaper document; the path is <c>matpaper/&lt;id&gt;/&lt;file name&gt;</c>, so names never collide.</summary>
    internal static DocumentRecord ToRecord(MatPaperDocument item, DocumentRecord? existing) => new()
    {
        Id = existing?.Id ?? 0,
        Path = $"matpaper/{item.Id}/{(PathTemplate.SanitizeSegment(item.FileName) is { Length: > 0 } name ? name : "dokument")}",
        RemoteId = item.Id.ToString(CultureInfo.InvariantCulture),
        Size = item.FileSize,
        FileModified = new DateTimeOffset(DateTime.SpecifyKind(item.Modified, DateTimeKind.Utc)).ToUnixTimeMilliseconds(),
        ContentType = item.ContentType,
        PageCount = item.PageCount,
        ContentHash = item.ContentHash ?? "",
        AddedDate = new DateTimeOffset(DateTime.SpecifyKind(item.Added, DateTimeKind.Utc)),
        Meta = new DocumentMeta
        {
            Title = item.Title,
            Date = item.Date,
            Correspondent = item.Correspondent?.Name,
            DocumentType = item.DocumentType?.Name,
            Project = item.Project?.Name,
            Tags = [.. item.Tags.Select(tag => tag.Name)],
            Reviewed = item.Review != "pending",
            OriginalFileName = item.FileName,
            ArchiveSerialNumber = item.ArchiveSerialNumber,
            InvoiceNumber = item.Invoice?.Number,
            NetAmount = item.Invoice?.Net,
            TaxAmount = item.Invoice?.Tax,
            GrossAmount = item.Invoice?.Gross,
            Currency = item.Invoice?.Currency,
            DueDate = item.Invoice?.DueDate,
            IsEInvoice = item.Invoice?.FromEInvoice == true,
        },
    };

    private static void Put(DocumentIndex index, DocumentRecord record, DocumentRecord? existing)
    {
        if (existing is not null && existing.Path != record.Path)
        {
            index.Move(existing.Id, record.Path);
        }

        var id = index.Upsert(record);

        // MatPaper changed the document (it may have finished reading it after ThixPaper fetched an empty text): its text is fetched again
        if (existing is not null && existing.FileModified != record.FileModified)
        {
            index.ForgetText(id);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // next time
        }
    }

    internal static string Serialize(object value) => JsonSerializer.Serialize(value);
}
