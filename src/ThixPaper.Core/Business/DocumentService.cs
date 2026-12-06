using System.Globalization;
using ThixPaper.Core.Infrastructure;
using ThixPaper.Core.Models;
using ThixPaper.Core.Sources;

namespace ThixPaper.Core.Business;

/// <summary>What a person enters on the page of a document.</summary>
public sealed record DocumentInput
{
    public long Id { get; init; }

    public string Title { get; init; } = "";

    public DateOnly? Date { get; init; }

    public string? Correspondent { get; init; }

    public string? DocumentType { get; init; }

    public string? Project { get; init; }

    public IReadOnlyList<string> Tags { get; init; } = [];

    public long? ArchiveSerialNumber { get; init; }

    public string? InvoiceNumber { get; init; }

    public decimal? NetAmount { get; init; }

    public decimal? TaxAmount { get; init; }

    public decimal? GrossAmount { get; init; }

    public string? Currency { get; init; }

    public DateOnly? DueDate { get; init; }

    /// <summary>Take the document over (out of the inbox); false leaves it as it is (an inbox document stays there).</summary>
    public bool Reviewed { get; init; }

    public FilingMode Filing { get; init; }
}

/// <summary>The documents of the open library: the list, one document, its text and file, changes, the inbox, the trash.</summary>
public static class DocumentService
{
    public static DocumentResults Query(DocumentQuery query) => LibraryService.Session?.Index.Query(query) ?? new DocumentResults([], 0, 1, query.PageSize);

    public static IReadOnlyList<long> QueryIds(DocumentQuery query) => LibraryService.Session?.Index.QueryIds(query) ?? [];

    public static IReadOnlyList<AmountTotal> Totals(DocumentQuery query) => LibraryService.Session?.Index.Totals(query) ?? [];

    public static int Count(DocumentScope scope) => LibraryService.Session?.Index.Count(scope) ?? 0;

    public static DocumentRecord? Find(long id) => LibraryService.Session?.Index.Find(id);

    /// <summary>The page of a document in MatPaper's web app (to open in the browser); null outside a MatPaper library.</summary>
    public static string? WebUrl(DocumentRecord document) =>
        document.RemoteId.Length > 0 ? LibraryService.WebPage("Documents/Edit?id=" + Uri.EscapeDataString(document.RemoteId)) : null;

    public static IReadOnlyList<DocumentRecord> FindMany(IEnumerable<long> ids) => LibraryService.Session?.Index.FindMany(ids) ?? [];

    /// <summary>Whether title, date, correspondent, type and project can be changed in the open library (not in MatPaper).</summary>
    public static bool CanChangeFiling => LibraryService.Session?.Source.CanChangeFiling == true;

    /// <summary>Whether the open library has a trash ThixPaper lists (a folder library).</summary>
    public static bool HasTrash => LibraryService.Session?.Source.HasTrash == true;

    /// <summary>Whether documents can be deleted from here (a folder library into its trash; a MatPaper that deletes through its API).</summary>
    public static bool CanDelete => LibraryService.Session?.Source.CanDelete == true;

    /// <summary>Whether documents can be deleted and blocked here ("Löschen und sperren").</summary>
    public static bool CanBlock => LibraryService.Session?.Source.CanBlock == true;

    /// <summary>The recognised text of a document (empty while it is read).</summary>
    public static string GetText(long id) => LibraryService.Session?.Index.GetText(id) ?? "";

    /// <summary>A file of the document on this computer (to open it with another program or to draw it).</summary>
    public static async Task<string> GetLocalFileAsync(long id, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        var document = session.Index.Find(id) ?? throw new BusinessException("Dieses Dokument gibt es nicht mehr.");
        try
        {
            return await session.Source.GetLocalFileAsync(document, cancellationToken);
        }
        catch (Platform.StorageException ex)
        {
            throw new BusinessException(ex.Message);
        }
    }

    /// <summary>The path where the template of the library puts a document with this metadata (shown under the form).</summary>
    public static string? PlannedPath(DocumentRecord document, DocumentInput input)
    {
        var session = LibraryService.Session;
        if (session is null || !session.Source.CanChangeFiling || session.Source.Root is null)
        {
            return null; // MatPaper files by its own storage locations
        }

        var meta = ToMeta(document, input);
        return Files.PathTemplate.Build(session.Library.PathTemplate, meta, meta.Date ?? document.EffectiveDate, document.FileName);
    }

    /// <summary>Saves what a person entered (checked here, whatever the form allowed) and returns the document as it is now.</summary>
    public static async Task<DocumentRecord> SaveAsync(DocumentInput input, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        var document = session.Index.Find(input.Id) ?? throw new BusinessException("Dieses Dokument gibt es nicht mehr.");
        Validate(input);
        var meta = ToMeta(document, input);
        if (!session.Source.CanChangeFiling && !FilingUnchanged(document.Meta, meta))
        {
            throw new BusinessException("Titel, Datum, Korrespondent, Typ und Projekt werden in dieser MatPaper-Version in MatPaper selbst geändert.");
        }

        var saved = await session.OneByOneAsync(async () =>
        {
            try
            {
                return await session.Source.SaveMetaAsync(session.Index, document, meta, input.Filing, cancellationToken);
            }
            catch (Platform.StorageException ex)
            {
                throw new BusinessException(ex.Message);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new BusinessException($"„{document.FileName}“ ließ sich nicht speichern: {ex.Message}");
            }
        }, cancellationToken);
        LibraryService.RaiseChanged();
        return saved;
    }

    /// <summary>Takes documents over (out of the inbox) with what they have now; in a folder library they are filed by the template.</summary>
    public static async Task<int> ReviewAsync(IReadOnlyCollection<long> ids, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        if (!session.Source.CanChangeFiling)
        {
            throw new BusinessException("Dokumente werden in dieser MatPaper-Version in MatPaper aus dem Eingang übernommen.");
        }

        var done = 0;
        foreach (var document in session.Index.FindMany(ids).Where(document => !document.Meta.Reviewed))
        {
            await session.OneByOneAsync(() => session.Source.SaveMetaAsync(session.Index, document, document.Meta with { Reviewed = true }, FilingMode.Automatic, cancellationToken),
                cancellationToken);
            done++;
        }

        LibraryService.RaiseChanged();
        return done;
    }

    /// <summary>Adds or removes a tag on several documents.</summary>
    public static async Task ChangeTagAsync(IReadOnlyCollection<long> ids, string tag, bool add, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        tag = tag.Trim();
        if (tag.Length == 0)
        {
            throw new BusinessException("Wähle einen Tag.");
        }

        foreach (var document in session.Index.FindMany(ids))
        {
            var tags = add
                ? document.Meta.Tags.Append(tag).Distinct(StringComparer.CurrentCultureIgnoreCase).ToList()
                : document.Meta.Tags.Where(existing => !existing.Equals(tag, StringComparison.CurrentCultureIgnoreCase)).ToList();
            if (tags.Count == document.Meta.Tags.Count && (!add || document.Meta.Tags.Contains(tag, StringComparer.CurrentCultureIgnoreCase)))
            {
                continue;
            }

            await session.OneByOneAsync(() => session.Source.SaveMetaAsync(session.Index, document, document.Meta with { Tags = tags }, FilingMode.KeepPlace, cancellationToken),
                cancellationToken);
        }

        LibraryService.RaiseChanged();
    }

    /// <summary>Moves documents into the trash of the library.</summary>
    public static async Task TrashAsync(IReadOnlyCollection<long> ids, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        AccessPolicy.EnsureDeleteAllowed();
        if (!session.Source.CanDelete)
        {
            throw new BusinessException("Dokumente werden in dieser MatPaper-Version in MatPaper gelöscht.");
        }

        var documents = session.Index.FindMany(ids);
        await session.OneByOneAsync(async () =>
        {
            await session.Source.TrashAsync(session.Index, documents, cancellationToken);
            return true;
        }, cancellationToken);
        LibraryService.RaiseChanged();
    }

    /// <summary>
    /// Deletes documents and blocks their contents ("Löschen und sperren", like MatPaper): the same files never come in again – not by adding, a watched folder or a
    /// scanner – until the content is released. A folder library keeps them in its trash.
    /// </summary>
    public static async Task BlockAsync(IReadOnlyCollection<long> ids, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        AccessPolicy.EnsureDeleteAllowed();
        if (!session.Source.CanBlock)
        {
            throw new BusinessException("Diese Bibliothek kann Dokumente nicht sperren (MatPaper braucht dafür ein Update).");
        }

        var documents = session.Index.FindMany(ids);
        await session.OneByOneAsync(async () =>
        {
            await session.Source.BlockAsync(session.Index, documents, cancellationToken);
            return true;
        }, cancellationToken);
        LibraryService.RaiseChanged();
    }

    /// <summary>The blocked contents of the open library (MatPaper shows them only to an administrator).</summary>
    public static async Task<IReadOnlyList<BlockedEntry>> ListBlockedAsync(CancellationToken cancellationToken = default)
    {
        var session = LibraryService.Session;
        return session is null || !session.Source.CanBlock ? [] : await session.Source.ListBlockedAsync(cancellationToken);
    }

    /// <summary>Releases blocked contents: the files may come in again.</summary>
    public static async Task ReleaseBlockedAsync(IReadOnlyList<BlockedEntry> entries, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        await session.Source.ReleaseBlockedAsync(entries, cancellationToken);
    }

    public static async Task<IReadOnlyList<TrashEntry>> ListTrashAsync(CancellationToken cancellationToken = default)
    {
        var session = LibraryService.Session;
        return session is null ? [] : await session.Source.ListTrashAsync(cancellationToken);
    }

    public static async Task RestoreAsync(IReadOnlyList<TrashEntry> entries, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        await session.Source.RestoreAsync(session.Index, entries, cancellationToken);
        LibraryService.RaiseChanged();
        TextService.Kick();
    }

    public static async Task EmptyTrashAsync(CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        AccessPolicy.EnsureDeleteAllowed();
        await session.Source.EmptyTrashAsync(cancellationToken);
    }

    /// <summary>Suggestions for a document from its text (the inbox shows them).</summary>
    public static DocumentSuggestion Suggest(long id)
    {
        var session = LibraryService.RequireSession();
        var document = session.Index.Find(id) ?? throw new BusinessException("Dieses Dokument gibt es nicht mehr.");
        return Documents.DocumentAnalyzer.Suggest(session.Index.GetText(id), document.FileName, CatalogService.List(), DateOnly.FromDateTime(AppClock.Now.LocalDateTime));
    }

    internal static void Validate(DocumentInput input)
    {
        if (input.Title.Trim().Length > 200)
        {
            throw new BusinessException("Der Titel ist zu lang (höchstens 200 Zeichen).", nameof(DocumentInput.Title));
        }

        if (input.Date is { Year: < 1800 or > 2200 })
        {
            throw new BusinessException("Dieses Datum gibt es so nicht.", nameof(DocumentInput.Date));
        }

        if (input.ArchiveSerialNumber is < 1)
        {
            throw new BusinessException("Die Archivnummer ist eine Zahl ab 1.", nameof(DocumentInput.ArchiveSerialNumber));
        }

        if (input.Currency is { Length: > 0 } currency && (currency.Trim().Length != 3 || !currency.Trim().All(char.IsAsciiLetter)))
        {
            throw new BusinessException("Die Währung ist ein Code aus drei Buchstaben (EUR).", nameof(DocumentInput.Currency));
        }

        if (input.NetAmount is { } net && input.TaxAmount is { } tax && input.GrossAmount is { } gross && Math.Abs(net + tax - gross) > 0.01m)
        {
            throw new BusinessException(
                $"Netto und Steuer ergeben {(net + tax).ToString("N2", CultureInfo.GetCultureInfo("de-DE"))}, nicht {gross.ToString("N2", CultureInfo.GetCultureInfo("de-DE"))}.",
                nameof(DocumentInput.GrossAmount));
        }

        foreach (var tag in input.Tags)
        {
            if (tag.Trim().Length is 0 or > 60)
            {
                throw new BusinessException("Ein Tag hat 1 bis 60 Zeichen.", nameof(DocumentInput.Tags));
            }
        }
    }

    internal static DocumentMeta ToMeta(DocumentRecord document, DocumentInput input)
    {
        static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        // two of net, tax and gross give the third (MatPaper's rule)
        var net = input.NetAmount;
        var tax = input.TaxAmount;
        var gross = input.GrossAmount;
        if (gross is null && net is not null && tax is not null)
        {
            gross = net + tax;
        }
        else if (net is null && gross is not null && tax is not null)
        {
            net = gross - tax;
        }
        else if (tax is null && gross is not null && net is not null)
        {
            tax = gross - net;
        }

        var hasAmount = gross is not null || net is not null;
        return document.Meta with
        {
            Title = input.Title.Trim(),
            Date = input.Date,
            Correspondent = Clean(input.Correspondent),
            DocumentType = Clean(input.DocumentType),
            Project = Clean(input.Project),
            Tags = [.. input.Tags.Select(tag => tag.Trim()).Where(tag => tag.Length > 0).Distinct(StringComparer.CurrentCultureIgnoreCase)],
            ArchiveSerialNumber = input.ArchiveSerialNumber,
            InvoiceNumber = Clean(input.InvoiceNumber),
            NetAmount = net,
            TaxAmount = tax,
            GrossAmount = gross,
            Currency = hasAmount ? Clean(input.Currency)?.ToUpperInvariant() ?? "EUR" : null,
            DueDate = input.DueDate,
            Reviewed = document.Meta.Reviewed || input.Reviewed,
        };
    }

    private static bool FilingUnchanged(DocumentMeta before, DocumentMeta after) =>
        before.Title == after.Title && before.Date == after.Date && before.Correspondent == after.Correspondent && before.DocumentType == after.DocumentType &&
        before.Project == after.Project && before.Reviewed == after.Reviewed && before.ArchiveSerialNumber == after.ArchiveSerialNumber;
}
