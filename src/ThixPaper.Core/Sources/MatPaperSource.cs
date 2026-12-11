using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ThixPaper.Core.Files;
using ThixPaper.Core.Infrastructure;
using ThixPaper.Core.Models;
using ThixPaper.Core.Platform;

namespace ThixPaper.Core.Sources;

/// <summary>
/// A library in MatPaper: the documents stay on the server; ThixPaper lists them, shows and searches them (the files and MatPaper's recognised text are
/// downloaded into the cache of this computer), changes them and adds new ones (they land in the person's inbox in MatPaper). What it does beyond tags,
/// amounts and uploads depends on what MatPaper says in <c>GET me</c> (<c>features</c>) – an older MatPaper keeps today's behaviour:
/// <list type="bullet">
/// <item><c>filing</c>: title, date, correspondent, type, project, ASN and the inbox (new names are made); <c>delete</c>; <c>thumbnail</c>.</item>
/// <item><c>web-view</c>: the lists of the browser – the document list, the inbox (own and common) and the ignored ones – kept in step with
/// <c>changedSince</c> and <c>documents/removed</c>; without it everything the person may see (<c>review=any</c>).</item>
/// <item><c>inbox</c>: MatPaper's own suggestions (no analysis here), ignore and back, analyse again, start the text recognition, storage location and
/// keep/refile when taking over, processing, owner, common area and rights of each document.</item>
/// <item><c>trash</c>: MatPaper's bin (list, restore – it is never emptied); <c>block</c>: delete and block, the blocklist for an administrator.</item>
/// <item><c>names</c>: correspondents, tags, document types (administrators) and projects with all their fields; <c>share</c>: public links;
/// <c>upload-filing</c>: title and <c>createNames</c> of an upload; <c>archiveNumbers</c>: whether documents have archive numbers.</item>
/// </list>
/// Saved searches of a MatPaper library are kept on this computer.
/// </summary>
internal sealed class MatPaperSource(Library library, string? apiKey) : IDocumentSource
{
    /// <summary>The moment of the last list without <c>view=web</c> (an older MatPaper).</summary>
    private const string ChangedSinceKey = "matpaper-changed-since";

    /// <summary>Per list of the browser: the moment to send as the next <c>changedSince</c> and <c>since</c>.</summary>
    private const string ViewSincePrefix = "matpaper-since-";

    private static readonly (string Review, DocumentViews View)[] WebViews =
        [("archive", DocumentViews.Archive), ("pending", DocumentViews.Inbox), ("ignored", DocumentViews.Ignored)];

    private MatPaperClient? _client;
    private MatPaperAccount? _account;
    private LibraryCatalog _catalog = new();

    public Library Library { get; } = library;

    public string? Root => null;

    public string CacheDirectory => Path.Combine(AppPaths.LibraryDirectory(Library.Id), "cache");

    public bool CanWrite => _account?.CanWrite == true;

    public bool CanChangeFiling => _account is { CanWrite: true, CanFile: true };

    public bool HasTrash => _account?.HasTrash == true;

    public bool CanEmptyTrash => false;

    public bool CanDelete => _account is { CanWrite: true, CanDelete: true };

    public bool CanBlock => _account is { CanWrite: true, CanBlock: true };

    public bool CanManageBlocklist => CanBlock && _account!.IsAdmin;

    public bool CanEditCatalog => _account is { CanWrite: true, HasNames: true };

    public bool CatalogIsComplete => _account?.HasNames == true;

    public bool CatalogKeepsDocuments => true;

    public bool CatalogHasContacts => _account?.HasNames == true;

    public bool ProjectsMustExist => true;

    public bool HasLibraryInbox => _account?.HasInbox == true;

    public bool CanShare => _account is { CanWrite: true, CanShare: true };

    public bool HasArchiveNumbers => _account?.HasArchiveNumbers != false;

    public bool CanEditCatalogKind(CatalogKind kind) => CanEditCatalog && (kind != CatalogKind.DocumentType || _account!.IsAdmin);

    /// <summary>Whose key it is (tests, the pages).</summary>
    internal MatPaperAccount? Account => _account;

    private bool HasWebView => _account?.HasWebView == true;

    private MatPaperClient Client => _client ?? throw new InvalidOperationException("the library is not open");

    private string SearchesDirectory => Path.Combine(AppPaths.LibraryDirectory(Library.Id), "searches");

    public async Task OpenAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(apiKey))
        {
            throw new StorageException(StorageErrorKind.Authentication, "Dieser Computer ist beim MatPaper-Server nicht angemeldet. Melde ihn in der Bibliothek an (Im Browser anmelden).");
        }

        _client?.Dispose();
        _client = MatPaperClient.Create(Library.ServerUrl, apiKey);
        _account = await _client.GetAccountAsync(cancellationToken);
    }

    // ---- Keeping the index in step ---------------------------------------------------------------------------------------------------------------------

    public async Task<ScanResult> ScanAsync(DocumentIndex index, IProgress<WorkProgress>? progress, CancellationToken cancellationToken)
    {
        var started = AppClock.UtcNow;
        var web = HasWebView;
        var found = new Dictionary<long, (MatPaperDocument Item, DocumentViews Views)>();
        int seen = 0, expected = 0;
        foreach (var (review, view) in web ? WebViews : [("any", DocumentViews.None)])
        {
            var listed = 0;
            for (var page = 1; ; page++)
            {
                var answer = await Client.GetDocumentsAsync(page, null, cancellationToken, review, web);
                foreach (var item in answer.Items)
                {
                    var views = web ? view : ViewsWithoutWeb(item);
                    found[item.Id] = found.TryGetValue(item.Id, out var had) ? (item, had.Views | views) : (item, views);
                }

                seen += answer.Items.Count;
                listed += answer.Items.Count;
                progress?.Report(new WorkProgress(seen, expected + Math.Max(answer.Total, listed)));
                if (answer.Items.Count == 0 || page * answer.PageSize >= answer.Total)
                {
                    expected += Math.Max(answer.Total, listed);
                    break;
                }
            }
        }

        var known = index.All().Where(document => document.RemoteId.Length > 0).ToDictionary(document => document.RemoteId, StringComparer.Ordinal);
        int added = 0, changed = 0;
        foreach (var (id, (item, views)) in found)
        {
            known.Remove(id.ToString(CultureInfo.InvariantCulture), out var existing);
            var record = ToRecord(item, existing, views);
            if (existing is not null && Same(existing, record))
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

        // a document no longer listed was deleted, is no longer shared with the person (or, without view=web, ignored)
        foreach (var gone in known.Values)
        {
            index.Remove(gone.Id);
        }

        var moment = started.ToString("O", CultureInfo.InvariantCulture);
        if (web)
        {
            foreach (var (review, _) in WebViews)
            {
                index.SetState(ViewSincePrefix + review, moment);
            }
        }
        else
        {
            index.SetState(ChangedSinceKey, moment);
        }

        index.SetState("last-scan", AppClock.Now.ToString("O", CultureInfo.InvariantCulture));
        return new ScanResult(added, changed, known.Count, 0, found.Count);
    }

    public Task<bool> PollChangesAsync(DocumentIndex index, CancellationToken cancellationToken) =>
        HasWebView ? PollViewsAsync(index, cancellationToken) : PollEverythingAsync(index, cancellationToken);

    /// <summary>Per list of the browser: what is new or changed (<c>changedSince</c>) and what left it (<c>documents/removed</c>); <c>until</c> is the next moment.</summary>
    private async Task<bool> PollViewsAsync(DocumentIndex index, CancellationToken cancellationToken)
    {
        var moments = new Dictionary<string, DateTimeOffset>();
        foreach (var (review, _) in WebViews)
        {
            if (!DateTimeOffset.TryParse(index.GetState(ViewSincePrefix + review), CultureInfo.InvariantCulture, DateTimeStyles.None, out var moment))
            {
                // never read with view=web (a new library, an index of an older ThixPaper): once from the start
                await ScanAsync(index, null, cancellationToken);
                return true;
            }

            moments[review] = moment;
        }

        var updates = new Dictionary<long, (MatPaperDocument? Item, DocumentViews Set, DocumentViews Cleared)>();
        var untils = new Dictionary<string, DateTimeOffset>();
        foreach (var (review, view) in WebViews)
        {
            var since = moments[review];
            var removed = await Client.GetRemovedAsync(review, since, cancellationToken);
            foreach (var id in removed.Ids)
            {
                var update = updates.GetValueOrDefault(id);
                updates[id] = (update.Item, update.Set & ~view, update.Cleared | view);
            }

            for (var page = 1; ; page++)
            {
                var answer = await Client.GetDocumentsAsync(page, since.AddSeconds(-5), cancellationToken, review, web: true);
                foreach (var item in answer.Items)
                {
                    var update = updates.GetValueOrDefault(item.Id);
                    updates[item.Id] = (item, update.Set | view, update.Cleared & ~view);
                }

                if (answer.Items.Count == 0 || page * answer.PageSize >= answer.Total)
                {
                    break;
                }
            }

            untils[review] = removed.Until;
        }

        var changed = false;
        foreach (var (id, (item, set, cleared)) in updates)
        {
            var existing = index.FindByRemoteId(id.ToString(CultureInfo.InvariantCulture));
            if (existing is null && item is null)
            {
                continue; // it left a list this computer never had it in
            }

            var views = ((existing?.Views ?? DocumentViews.None) & ~cleared) | set;
            if (set.HasFlag(DocumentViews.Ignored))
            {
                views = DocumentViews.Ignored;
            }
            else if ((set & (DocumentViews.Archive | DocumentViews.Inbox)) != 0)
            {
                views &= ~DocumentViews.Ignored;
            }

            if (views == DocumentViews.None)
            {
                index.Remove(existing!.Id);
                changed = true;
                continue;
            }

            var record = item is null ? existing! with { Views = views } : ToRecord(item, existing, views);
            if (existing is not null && Same(existing, record))
            {
                continue;
            }

            Put(index, record, existing);
            changed = true;
        }

        foreach (var (review, until) in untils)
        {
            index.SetState(ViewSincePrefix + review, until.ToString("O", CultureInfo.InvariantCulture));
        }

        return changed;
    }

    /// <summary>An older MatPaper: everything the person may see that changed (what left the list is found by the full scan).</summary>
    private async Task<bool> PollEverythingAsync(DocumentIndex index, CancellationToken cancellationToken)
    {
        if (!DateTimeOffset.TryParse(index.GetState(ChangedSinceKey), CultureInfo.InvariantCulture, DateTimeStyles.None, out var since))
        {
            return false;
        }

        var started = AppClock.UtcNow;
        var changed = false;
        for (var page = 1; ; page++)
        {
            var answer = await Client.GetDocumentsAsync(page, since.AddSeconds(-5), cancellationToken);
            foreach (var item in answer.Items)
            {
                var existing = index.FindByRemoteId(item.Id.ToString(CultureInfo.InvariantCulture));
                var record = ToRecord(item, existing, ViewsWithoutWeb(item));
                if (existing is not null && Same(existing, record))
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

    // ---- Files and text --------------------------------------------------------------------------------------------------------------------------------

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

            await Client.DownloadFileAsync(RemoteId(document), local, cancellationToken);
        }

        return local;
    }

    public async Task<string?> GetLibraryTextAsync(DocumentRecord document, CancellationToken cancellationToken) =>
        await Client.GetTextAsync(RemoteId(document), cancellationToken);

    public async Task<byte[]?> GetLibraryThumbnailAsync(DocumentRecord document, CancellationToken cancellationToken) =>
        _account?.HasThumbnails == true ? await Client.GetThumbnailAsync(RemoteId(document), cancellationToken) : null;

    public async Task SaveEInvoiceXmlAsync(DocumentRecord document, string targetPath, CancellationToken cancellationToken)
    {
        if (document.Remote?.HasXml != true)
        {
            throw new BusinessException("Zu diesem Dokument gibt es keine E-Rechnung als XML.");
        }

        await Refused(async () =>
        {
            await Client.DownloadXmlAsync(RemoteId(document), targetPath, cancellationToken);
            return true;
        });
    }

    // ---- Changing documents ----------------------------------------------------------------------------------------------------------------------------

    public Task<DocumentRecord> SaveMetaAsync(DocumentIndex index, DocumentRecord document, DocumentMeta meta, FilingMode filing, CancellationToken cancellationToken) =>
        SaveMetaAsync(index, document, meta, filing, null, cancellationToken);

    public async Task<DocumentRecord> SaveMetaAsync(DocumentIndex index, DocumentRecord document, DocumentMeta meta, FilingMode filing, long? storageLocationId,
        CancellationToken cancellationToken)
    {
        var before = document.Meta;
        var filingChanged = before.Title != meta.Title || before.Date != meta.Date || before.Correspondent != meta.Correspondent ||
                            before.DocumentType != meta.DocumentType || before.Project != meta.Project || before.Reviewed != meta.Reviewed ||
                            before.ArchiveSerialNumber != meta.ArchiveSerialNumber;
        if (filingChanged && !CanChangeFiling)
        {
            throw new BusinessException("Titel, Datum, Korrespondent, Typ, Projekt und Eingang werden bei dieser Version des MatPaper-Servers dort im Browser geändert.");
        }

        if (!document.CanEdit)
        {
            throw new BusinessException("Dieses Dokument darfst du in MatPaper nur ansehen.");
        }

        var add = meta.Tags.Except(before.Tags, StringComparer.CurrentCultureIgnoreCase).ToList();
        var remove = before.Tags.Except(meta.Tags, StringComparer.CurrentCultureIgnoreCase).ToList();

        // new names (a new tag too) are made in MatPaper; without createNames it refuses a tag it doesn't know
        JsonObject? filingFields = filingChanged || add.Count > 0 ? new JsonObject { ["createNames"] = true } : null;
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

                // MatPaper's inbox: into which storage location, and whether a found file stays where it lies or moves by the template
                if (meta.Reviewed && HasLibraryInbox)
                {
                    if (storageLocationId is { } location)
                    {
                        filingFields["storageLocation"] = location;
                    }

                    if (filing is FilingMode.KeepPlace or FilingMode.ByTemplate)
                    {
                        filingFields["filingMode"] = filing == FilingMode.KeepPlace ? "keep" : "refile";
                    }
                }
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
        var answer = await Refused(() => Client.ChangeAsync(RemoteId(document), change, filingFields, cancellationToken));
        return Taken(index, answer, document);
    }

    public async Task<DocumentRecord> SetIgnoredAsync(DocumentIndex index, DocumentRecord document, bool ignored, CancellationToken cancellationToken)
    {
        if (!HasLibraryInbox)
        {
            throw new BusinessException("Diese Version des MatPaper-Servers kennt das Ignorieren noch nicht.");
        }

        var answer = await Refused(() => Client.ChangeAsync(RemoteId(document), new MatPaperChange(), new JsonObject { ["review"] = ignored ? "ignored" : "pending" },
            cancellationToken));
        return Taken(index, answer, document);
    }

    public async Task<DocumentRecord> AnalyzeAsync(DocumentIndex index, DocumentRecord document, bool overwrite, CancellationToken cancellationToken)
    {
        if (!HasLibraryInbox)
        {
            throw new BusinessException("Diese Version des MatPaper-Servers analysiert Dokumente noch nicht auf Anfrage.");
        }

        return Taken(index, await Refused(() => Client.AnalyzeAsync(RemoteId(document), overwrite, cancellationToken)), document);
    }

    public async Task<DocumentRecord> StartRecognitionAsync(DocumentIndex index, DocumentRecord document, CancellationToken cancellationToken)
    {
        if (!HasLibraryInbox)
        {
            throw new BusinessException("Diese Version des MatPaper-Servers startet die Texterkennung noch nicht auf Anfrage.");
        }

        return Taken(index, await Refused(() => Client.ProcessAsync(RemoteId(document), cancellationToken)), document);
    }

    public async Task<InboxProposals> GetProposalsAsync(DocumentRecord document, CancellationToken cancellationToken)
    {
        if (!HasLibraryInbox)
        {
            return InboxProposals.None;
        }

        var answer = await Refused(() => Client.GetSuggestionsAsync(RemoteId(document), cancellationToken));
        return new InboxProposals([.. answer.Correspondents ?? []], answer.ExistingCorrespondent?.Name, answer.ArchiveSerialNumber);
    }

    public async Task<IReadOnlyList<StorageLocation>> ListStorageLocationsAsync(CancellationToken cancellationToken)
    {
        if (!HasLibraryInbox)
        {
            return [];
        }

        var locations = await Refused(() => Client.GetStorageLocationsAsync(cancellationToken));
        return [.. locations.OrderByDescending(location => location.IsDefault).Select(location => new StorageLocation(location.Id, location.Name, location.IsDefault, location.Kind ?? ""))];
    }

    public async Task<DocumentRecord> AddFileAsync(DocumentIndex index, string sourcePath, DocumentMeta meta, string contentHash, CancellationToken cancellationToken)
    {
        var name = Path.GetFileName(sourcePath);
        var upload = new MatPaperUpload
        {
            Correspondent = meta.Correspondent,
            DocumentType = meta.DocumentType,
            Project = meta.Project,
            Tags = meta.Tags,
            Title = _account?.HasUploadFiling == true && meta.Title.Length > 0 ? meta.Title : null,
            CreateNames = _account?.HasUploadFiling == true,
        };
        var answer = await Refused(() => Client.UploadAsync(sourcePath, upload, cancellationToken));
        var uploaded = answer.Documents.FirstOrDefault()
            ?? throw new BusinessException(answer.Failed.FirstOrDefault() ?? $"Der MatPaper-Server hat „{name}“ nicht angenommen.");
        switch (uploaded.Status)
        {
            case "duplicate":
                throw new ContentRefusedException($"Der MatPaper-Server hat „{name}“ schon.", isBlocked: false);
            case "blocked":
                throw new ContentRefusedException($"„{name}“ ist auf dem MatPaper-Server gesperrt.", isBlocked: true);
            case "nostorage":
                throw new BusinessException($"Der MatPaper-Server hat keinen Speicherort für „{name}“ – ein Administrator richtet ihn unter System → Speicherorte ein.");
        }

        if (uploaded.Id is not { } id)
        {
            throw new BusinessException(answer.Failed.FirstOrDefault() ?? $"Der MatPaper-Server hat „{name}“ nicht angenommen.");
        }

        var document = await Refused(() => Client.GetDocumentAsync(id, cancellationToken));
        return Taken(index, document, null);
    }

    // ---- Deleting, the bin, blocking -------------------------------------------------------------------------------------------------------------------

    public async Task TrashAsync(DocumentIndex index, IReadOnlyList<DocumentRecord> documents, CancellationToken cancellationToken)
    {
        if (!CanDelete)
        {
            throw new BusinessException("Dokumente werden bei dieser Version des MatPaper-Servers dort im Browser gelöscht.");
        }

        foreach (var document in documents)
        {
            await Refused(async () =>
            {
                await Client.DeleteAsync(RemoteId(document), cancellationToken);
                return true;
            });
            index.Remove(document.Id);
        }
    }

    public async Task BlockAsync(DocumentIndex index, IReadOnlyList<DocumentRecord> documents, CancellationToken cancellationToken)
    {
        if (!CanBlock)
        {
            throw new BusinessException("Dokumente werden bei dieser Version des MatPaper-Servers dort im Browser gesperrt.");
        }

        foreach (var document in documents)
        {
            await Refused(async () =>
            {
                await Client.DeleteAsync(RemoteId(document), cancellationToken, block: true);
                return true;
            });
            index.Remove(document.Id);
        }
    }

    public async Task<IReadOnlyList<TrashEntry>> ListTrashAsync(CancellationToken cancellationToken)
    {
        if (!HasTrash)
        {
            return [];
        }

        var entries = new List<TrashEntry>();
        for (var page = 1; ; page++)
        {
            var answer = await Refused(() => Client.GetDocumentsAsync(page, null, cancellationToken, "deleted", HasWebView));
            entries.AddRange(answer.Items.Select(item => new TrashEntry
            {
                Id = item.Id.ToString(CultureInfo.InvariantCulture),
                OriginalPath = string.Join(" · ", new[] { item.Correspondent?.Name, item.DocumentType?.Name, item.StorageLocation?.Name }.Where(part => !string.IsNullOrEmpty(part)))
                    is { Length: > 0 } where ? where : $"MatPaper Nr. {item.Id}",
                FileName = item.FileName,
                Title = item.Title.Length > 0 ? item.Title : item.FileName,
                Size = item.FileSize,
                DeletedDate = new DateTimeOffset(DateTime.SpecifyKind(item.Modified, DateTimeKind.Utc)),
            }));
            if (answer.Items.Count == 0 || page * answer.PageSize >= answer.Total)
            {
                break;
            }
        }

        return entries;
    }

    public async Task RestoreAsync(DocumentIndex index, IReadOnlyList<TrashEntry> entries, CancellationToken cancellationToken)
    {
        if (!HasTrash)
        {
            throw new BusinessException("Gelöschte Dokumente stellst du bei dieser Version des MatPaper-Servers dort im Browser wieder her.");
        }

        foreach (var entry in entries)
        {
            var document = await Refused(() => Client.RestoreAsync(long.Parse(entry.Id, CultureInfo.InvariantCulture), cancellationToken));
            Taken(index, document, index.FindByRemoteId(entry.Id));
        }
    }

    public Task EmptyTrashAsync(CancellationToken cancellationToken) =>
        throw new BusinessException("Der MatPaper-Server leert seinen Papierkorb nicht: gelöschte Dokumente bleiben dort, bis jemand sie wiederherstellt.");

    public async Task<IReadOnlyList<BlockedEntry>> ListBlockedAsync(CancellationToken cancellationToken)
    {
        if (!CanManageBlocklist)
        {
            return [];
        }

        var blocked = await Refused(() => Client.GetBlocklistAsync(cancellationToken));
        return [.. blocked.Select(entry => new BlockedEntry
        {
            Id = entry.Id.ToString(CultureInfo.InvariantCulture),
            ContentHash = entry.ContentHash ?? "",
            Name = entry.Name ?? entry.OriginalFileName ?? $"Nr. {entry.Id}",
            OriginalFileName = entry.OriginalFileName,
            BlockedDate = entry.Created,
            BlockedBy = entry.Owner?.Name ?? "alle",
        })];
    }

    public async Task ReleaseBlockedAsync(IReadOnlyList<BlockedEntry> entries, CancellationToken cancellationToken)
    {
        if (!CanManageBlocklist)
        {
            throw new BusinessException("Die Sperrliste des MatPaper-Servers verwaltet ein Administrator.");
        }

        foreach (var entry in entries)
        {
            await Refused(async () =>
            {
                await Client.ReleaseBlockedAsync(long.Parse(entry.Id, CultureInfo.InvariantCulture), cancellationToken);
                return true;
            });
        }
    }

    public bool IsBlocked(string contentHash) => false;

    // ---- Names -----------------------------------------------------------------------------------------------------------------------------------------

    public async Task<LibraryCatalog> LoadCatalogAsync(CancellationToken cancellationToken)
    {
        var catalog = new LibraryCatalog();
        foreach (var kind in Enum.GetValues<CatalogKind>())
        {
            catalog.ListOf(kind).AddRange((await Client.GetNameEntriesAsync(ListName(kind), cancellationToken)).Select(name => new CatalogFileEntry
            {
                Name = name.Name,
                Color = name.Color,
                Match = name.MatchPattern,
                Notes = name.Notes,
                RemoteId = name.Id,
                Email = name.Email,
                Phone = name.Phone,
                Address = name.Address,
                IsCommon = name.IsCommon,
                Owner = name.Owner?.Name,
                CanEdit = name.CanEdit ?? true,
            }));
        }

        Volatile.Write(ref _catalog, catalog);
        return catalog;
    }

    public Task SaveCatalogAsync(LibraryCatalog catalog, CancellationToken cancellationToken) =>
        throw new BusinessException("Korrespondenten, Typen, Tags und Projekte einer MatPaper-Bibliothek werden auf dem MatPaper-Server verwaltet.");

    public async Task SaveCatalogEntryAsync(DocumentIndex index, CatalogKind kind, string? originalName, CatalogFileEntry entry, CancellationToken cancellationToken)
    {
        EnsureCatalogKind(kind);
        var body = new JsonObject { ["name"] = entry.Name };
        switch (kind)
        {
            case CatalogKind.Correspondent:
                body["matchPattern"] = entry.Match ?? "";
                body["email"] = entry.Email ?? "";
                body["phone"] = entry.Phone ?? "";
                body["address"] = entry.Address ?? "";
                body["notes"] = entry.Notes ?? "";
                break;
            case CatalogKind.Tag:
                body["color"] = entry.Color ?? "";
                break;
            case CatalogKind.DocumentType:
                body["matchPattern"] = entry.Match ?? "";
                break;
            default:
                body["color"] = entry.Color ?? "";
                body["isCommon"] = entry.IsCommon;
                break;
        }

        var list = ListName(kind);
        if (originalName is null)
        {
            await RefusedName(() => Client.CreateNameAsync(list, body, cancellationToken), entry.Name);
            return;
        }

        var existing = FindEntry(kind, originalName);
        await RefusedName(() => Client.ChangeNameAsync(list, existing.RemoteId!.Value, body, cancellationToken), entry.Name);

        // a rename keeps the documents in MatPaper (they point at the entry): the index shows the new name at once
        if (!originalName.Equals(entry.Name, StringComparison.Ordinal))
        {
            foreach (var document in index.WithName(kind, originalName))
            {
                index.UpdateMeta(document.Id, Renamed(document.Meta, kind, originalName, entry.Name), document.SidecarModified);
            }
        }
    }

    public async Task DeleteCatalogEntryAsync(DocumentIndex index, CatalogKind kind, string name, CancellationToken cancellationToken)
    {
        EnsureCatalogKind(kind);
        var existing = FindEntry(kind, name);
        await Refused(async () =>
        {
            await Client.DeleteNameAsync(ListName(kind), existing.RemoteId!.Value, cancellationToken);
            return true;
        });
    }

    private void EnsureCatalogKind(CatalogKind kind)
    {
        if (!CanEditCatalog)
        {
            throw new BusinessException("Korrespondenten, Typen, Tags und Projekte werden bei dieser Version des MatPaper-Servers dort im Browser verwaltet.");
        }

        if (!CanEditCatalogKind(kind))
        {
            throw new BusinessException("Dokumenttypen verwaltet auf dem MatPaper-Server ein Administrator.");
        }
    }

    private CatalogFileEntry FindEntry(CatalogKind kind, string name)
    {
        var entry = Volatile.Read(ref _catalog).ListOf(kind).FirstOrDefault(each => each.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase) && each.RemoteId is not null)
            ?? throw new BusinessException($"„{name}“ gibt es auf dem MatPaper-Server nicht (mehr).");
        if (kind == CatalogKind.Project && !entry.CanEdit)
        {
            throw new BusinessException($"Das Projekt „{name}“ ändert nur, wem es gehört ({entry.Owner ?? "jemand anderem"}), oder ein Administrator.");
        }

        return entry;
    }

    private static DocumentMeta Renamed(DocumentMeta meta, CatalogKind kind, string from, string to) => kind switch
    {
        CatalogKind.Correspondent => meta with { Correspondent = to },
        CatalogKind.DocumentType => meta with { DocumentType = to },
        CatalogKind.Project => meta with { Project = to },
        _ => meta with { Tags = [.. meta.Tags.Select(tag => tag.Equals(from, StringComparison.CurrentCultureIgnoreCase) ? to : tag).Distinct(StringComparer.CurrentCultureIgnoreCase)] },
    };

    private static string ListName(CatalogKind kind) => kind switch
    {
        CatalogKind.Correspondent => "correspondents",
        CatalogKind.DocumentType => "document-types",
        CatalogKind.Tag => "tags",
        _ => "projects",
    };

    // ---- Public links and archive numbers --------------------------------------------------------------------------------------------------------------

    public async Task<IReadOnlyList<ShareLink>> ListShareLinksAsync(DocumentRecord document, CancellationToken cancellationToken)
    {
        if (_account?.CanShare != true || !document.IsOwner)
        {
            return [];
        }

        var links = await Refused(() => Client.GetShareLinksAsync(RemoteId(document), cancellationToken));
        return [.. links.Select(ToLink)];
    }

    public async Task<ShareLink> CreateShareLinkAsync(DocumentRecord document, DateTimeOffset? expires, CancellationToken cancellationToken) =>
        ToLink(await Refused(() => Client.CreateShareLinkAsync(RemoteId(document), expires, cancellationToken), "expires", "Expires"));

    public async Task DeleteShareLinkAsync(string linkId, CancellationToken cancellationToken) =>
        await Refused(async () =>
        {
            await Client.DeleteShareLinkAsync(long.Parse(linkId, CultureInfo.InvariantCulture), cancellationToken);
            return true;
        });

    private static ShareLink ToLink(MatPaperShareLink link) => new(link.Id.ToString(CultureInfo.InvariantCulture), link.Url, link.Expires, link.Created);

    public async Task<ArchiveNumber> NextArchiveNumberAsync(DocumentIndex index, CancellationToken cancellationToken)
    {
        if (!HasArchiveNumbers)
        {
            throw new BusinessException("Archivnummern sind auf dem MatPaper-Server ausgeschaltet.", "ArchiveSerialNumber");
        }

        if (_account?.ArchiveNumbers is null)
        {
            // a MatPaper from before the endpoint: one behind the highest number this computer knows
            var next = index.MaxArchiveNumber() + 1;
            return new ArchiveNumber(next, next.ToString(CultureInfo.InvariantCulture));
        }

        var answer = await Refused(() => Client.GetNextArchiveNumberAsync(cancellationToken), "archiveNumbers", "ArchiveSerialNumber");
        return new ArchiveNumber(answer.Number, answer.Text ?? answer.Number.ToString(CultureInfo.InvariantCulture));
    }

    // ---- Saved searches (on this computer) -------------------------------------------------------------------------------------------------------------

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

    // ---- Plumbing --------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>The index row of a MatPaper document; the path is <c>matpaper/&lt;id&gt;/&lt;file name&gt;</c>, so names never collide.</summary>
    internal static DocumentRecord ToRecord(MatPaperDocument item, DocumentRecord? existing, DocumentViews views = DocumentViews.None) => new()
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
        Views = views,
        Remote = new RemoteFacts
        {
            Processing = item.Processing switch
            {
                "queued" => DocumentProcessing.Queued,
                "running" => DocumentProcessing.Running,
                "deferred" => DocumentProcessing.Deferred,
                "failed" => DocumentProcessing.Failed,
                _ => DocumentProcessing.Done,
            },
            StorageLocationId = item.StorageLocation?.Id,
            StorageLocation = item.StorageLocation?.Name,
            Owner = item.Owner?.Name,
            IsCommon = item.IsCommon,
            CanEdit = item.CanEdit ?? true,
            IsOwner = item.IsOwner ?? true,
            HasXml = item.Invoice?.HasXml == true,
            SellerVatId = Text(item.Invoice?.SellerVatId),
            SellerIban = Text(item.Invoice?.SellerIban),
            BuyerName = Text(item.Invoice?.BuyerName),
            BuyerReference = Text(item.Invoice?.BuyerReference),
        },
        Meta = new DocumentMeta
        {
            Title = item.Title,
            Date = item.Date,
            Correspondent = item.Correspondent?.Name,
            DocumentType = item.DocumentType?.Name,
            Project = item.Project?.Name,
            Tags = [.. item.Tags.Select(tag => tag.Name)],

            // an ignored document is neither filed nor waiting: DocumentViews.Ignored keeps it out of both lists
            Reviewed = item.Review == "reviewed",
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

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    /// <summary>Without <c>view=web</c>: an ignored document is only under "Ignoriert"; the rest as <see cref="DocumentMeta.Reviewed"/> says.</summary>
    private static DocumentViews ViewsWithoutWeb(MatPaperDocument item) => item.Review == "ignored" ? DocumentViews.Ignored : DocumentViews.None;

    /// <summary>
    /// The lists a document MatPaper just answered (a change, an upload, a restore) is in, as far as this computer can tell; the next poll corrects the rest.
    /// </summary>
    private DocumentViews ViewsAfter(MatPaperDocument item, DocumentRecord? existing)
    {
        if (!HasWebView)
        {
            return ViewsWithoutWeb(item);
        }

        switch (item.Review)
        {
            case "ignored":
                return DocumentViews.Ignored;
            case "reviewed":
                return DocumentViews.Archive;
        }

        var before = existing?.Views ?? DocumentViews.None;
        if (before.HasFlag(DocumentViews.Ignored))
        {
            return DocumentViews.Inbox; // back from "Ignoriert": a found file only the inbox shows
        }

        var views = before == DocumentViews.None ? DocumentViews.Archive : before;
        var mine = item.IsCommon || item.Owner is null || item.Owner.Id == _account?.Id;
        return mine ? views | DocumentViews.Inbox : views;
    }

    /// <summary>Puts what MatPaper answered into the index and returns it as the index has it.</summary>
    private DocumentRecord Taken(DocumentIndex index, MatPaperDocument item, DocumentRecord? existing)
    {
        var record = ToRecord(item, existing, ViewsAfter(item, existing));
        Put(index, record, existing);
        return index.FindByRemoteId(record.RemoteId) ?? record;
    }

    private static bool Same(DocumentRecord existing, DocumentRecord record) =>
        existing.FileModified == record.FileModified && existing.Path == record.Path && existing.Views == record.Views && existing.Remote == record.Remote;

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

    private static long RemoteId(DocumentRecord document) => long.Parse(document.RemoteId, CultureInfo.InvariantCulture);

    /// <summary>MatPaper's fields of a document, a name or a link, as the business layer names them (the UI shows a refusal at that field).</summary>
    private static readonly Dictionary<string, string> Fields = new(StringComparer.OrdinalIgnoreCase)
    {
        ["title"] = "Title",
        ["date"] = "Date",
        ["correspondent"] = "Correspondent",
        ["type"] = "DocumentType",
        ["project"] = "Project",
        ["archiveSerialNumber"] = "ArchiveSerialNumber",
        ["gross"] = "GrossAmount",
        ["net"] = "NetAmount",
        ["tax"] = "TaxAmount",
        ["currency"] = "Currency",
        ["dueDate"] = "DueDate",
        ["invoiceNumber"] = "InvoiceNumber",
        ["addTags"] = "Tags",
        ["storageLocation"] = "StorageLocationId",
        ["name"] = "Name",
        ["email"] = "Email",
        ["phone"] = "Phone",
        ["address"] = "Address",
        ["notes"] = "Notes",
        ["color"] = "Color",
        ["matchPattern"] = "MatchPattern",
    };

    /// <summary>
    /// Runs a call of MatPaper; a refusal a person can act on (400, 403, 404, 409) becomes a <see cref="BusinessException"/> at its field (MatPaper's words), the
    /// rest stays a <see cref="StorageException"/> (offline, signed out).
    /// </summary>
    private static async Task<T> Refused<T>(Func<Task<T>> call, string? matPaperField = null, string? field = null)
    {
        try
        {
            return await call();
        }
        catch (StorageException exception) when (exception.Status is 400 or 403 or 404 or 409 or 502)
        {
            var mapped = exception.Field is null ? null
                : matPaperField is not null && exception.Field.Equals(matPaperField, StringComparison.OrdinalIgnoreCase) ? field
                : Fields.GetValueOrDefault(exception.Field);
            throw new BusinessException(exception.Message, mapped);
        }
    }

    /// <summary>A name in use is said at the name (409), whatever words MatPaper chose.</summary>
    private static async Task RefusedName(Func<Task<MatPaperName>> call, string name)
    {
        try
        {
            await call();
        }
        catch (StorageException exception) when (exception.Status == 409)
        {
            throw new BusinessException($"„{name}“ gibt es schon.", "Name");
        }
        catch (StorageException exception) when (exception.Status is 400 or 403 or 404)
        {
            throw new BusinessException(exception.Message, exception.Field is null ? null : Fields.GetValueOrDefault(exception.Field));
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
