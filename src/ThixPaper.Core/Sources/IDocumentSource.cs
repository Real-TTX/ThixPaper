using ThixPaper.Core.Files;
using ThixPaper.Core.Infrastructure;
using ThixPaper.Core.Models;

namespace ThixPaper.Core.Sources;

/// <summary>Where a document goes when its metadata is saved.</summary>
public enum FilingMode
{
    /// <summary>As the library decides: an inbox document is filed by the template when it is taken over; a filed one follows the template when it lay where the template put it.</summary>
    Automatic = 0,

    /// <summary>To the path of the template.</summary>
    ByTemplate = 1,

    /// <summary>The file stays where it is (a found file someone keeps in their own folder).</summary>
    KeepPlace = 2,
}

/// <summary>
/// Where the documents of a library live and how ThixPaper reaches them: a folder (this computer, a drive, a NAS share) or a MatPaper server. The business layer
/// talks only to this; it never knows whether a document is a file or a record on a server.
/// </summary>
internal interface IDocumentSource : IDisposable
{
    Library Library { get; }

    /// <summary>The folder of the library on this computer (a folder library), null for MatPaper.</summary>
    string? Root { get; }

    /// <summary>Where thumbnails and recognised texts are kept (the library's own cache folder, shared by every computer, or one on this computer).</summary>
    string CacheDirectory { get; }

    /// <summary>Whether documents can be changed and added at all (a read-only share, a MatPaper key that may only read).</summary>
    bool CanWrite { get; }

    /// <summary>
    /// Whether title, date, correspondent, type and project can be changed (MatPaper's API changes only tags, amounts, invoice number and due date: the others
    /// decide where its file lies).
    /// </summary>
    bool CanChangeFiling { get; }

    /// <summary>Whether the library has a trash ThixPaper lists (a folder library; MatPaper keeps its own).</summary>
    bool HasTrash { get; }

    /// <summary>Whether documents can be deleted from here (a folder library: into its trash; MatPaper with the feature <c>delete</c>).</summary>
    bool CanDelete { get; }

    /// <summary>The library's own thumbnail of a document (MatPaper's); null when ThixPaper draws it here.</summary>
    Task<byte[]?> GetLibraryThumbnailAsync(DocumentRecord document, CancellationToken cancellationToken);

    /// <summary>Connects (mounts the share, checks the server and the key) and makes the library's own folder when it is new.</summary>
    Task OpenAsync(CancellationToken cancellationToken);

    /// <summary>Brings the index up to date with the whole library.</summary>
    Task<ScanResult> ScanAsync(DocumentIndex index, IProgress<WorkProgress>? progress, CancellationToken cancellationToken);

    /// <summary>Takes what other computers changed since the last call (the journals and the inbox folder; MatPaper's <c>changedSince</c>); true when something changed.</summary>
    Task<bool> PollChangesAsync(DocumentIndex index, CancellationToken cancellationToken);

    /// <summary>A file of the document on this computer: the file itself, or a download (MatPaper, kept in the cache).</summary>
    Task<string> GetLocalFileAsync(DocumentRecord document, CancellationToken cancellationToken);

    /// <summary>The text the library has recognised itself (MatPaper's OCR); null when ThixPaper reads the text here.</summary>
    Task<string?> GetLibraryTextAsync(DocumentRecord document, CancellationToken cancellationToken);

    /// <summary>
    /// Writes the metadata of a document (its <c>.matpaper.json</c>, or MatPaper's API) and – in a folder library – moves the file where the template puts it.
    /// Returns the document as the index has it now.
    /// </summary>
    Task<DocumentRecord> SaveMetaAsync(DocumentIndex index, DocumentRecord document, DocumentMeta meta, FilingMode filing, CancellationToken cancellationToken);

    /// <summary>Adds a file to the library as a new document waiting in the inbox (a copy: the source stays). Returns it as the index has it.</summary>
    Task<DocumentRecord> AddFileAsync(DocumentIndex index, string sourcePath, DocumentMeta meta, string contentHash, CancellationToken cancellationToken);

    Task TrashAsync(DocumentIndex index, IReadOnlyList<DocumentRecord> documents, CancellationToken cancellationToken);

    Task<IReadOnlyList<TrashEntry>> ListTrashAsync(CancellationToken cancellationToken);

    Task RestoreAsync(DocumentIndex index, IReadOnlyList<TrashEntry> entries, CancellationToken cancellationToken);

    /// <summary>Deletes what is in the trash for good.</summary>
    Task EmptyTrashAsync(CancellationToken cancellationToken);

    /// <summary>Whether documents can be deleted and blocked ("Löschen und sperren"): a folder library, MatPaper with the feature <c>block</c>.</summary>
    bool CanBlock { get; }

    /// <summary>Deletes the documents (a folder library: into its trash) and blocks their contents, so the same files never come in again.</summary>
    Task BlockAsync(DocumentIndex index, IReadOnlyList<DocumentRecord> documents, CancellationToken cancellationToken);

    /// <summary>The blocked contents (MatPaper: only for an administrator, else none).</summary>
    Task<IReadOnlyList<BlockedEntry>> ListBlockedAsync(CancellationToken cancellationToken);

    /// <summary>Releases blocked contents: the files may come in again.</summary>
    Task ReleaseBlockedAsync(IReadOnlyList<BlockedEntry> entries, CancellationToken cancellationToken);

    /// <summary>Whether a content is blocked here (a folder library checks it before adding; MatPaper refuses a blocked upload itself).</summary>
    bool IsBlocked(string contentHash);

    /// <summary>The correspondents, types, tags and projects the library lists.</summary>
    Task<LibraryCatalog> LoadCatalogAsync(CancellationToken cancellationToken);

    /// <summary>Whether the catalog can be changed here (MatPaper keeps its own lists).</summary>
    bool CanEditCatalog { get; }

    Task SaveCatalogAsync(LibraryCatalog catalog, CancellationToken cancellationToken);

    Task<IReadOnlyList<SavedSearch>> LoadSearchesAsync(CancellationToken cancellationToken);

    Task SaveSearchAsync(SavedSearch search, CancellationToken cancellationToken);

    Task DeleteSearchAsync(Guid id, CancellationToken cancellationToken);

    // ---- What a library server does itself (MatPaper; a folder library keeps the defaults) -----------------------------------------------------------

    /// <summary>
    /// The library fills and proposes the metadata of its inbox itself (MatPaper's <c>inbox</c>): ThixPaper makes no suggestions of its own there, and
    /// documents can be ignored, analysed again, started and filed into a storage location.
    /// </summary>
    bool HasLibraryInbox => false;

    /// <summary>Whether the trash can be emptied for good (MatPaper's bin cannot).</summary>
    bool CanEmptyTrash => HasTrash;

    /// <summary>Whether the blocked contents can be listed and released here (MatPaper: an administrator).</summary>
    bool CanManageBlocklist => CanBlock;

    /// <summary>Whether documents get public links (MatPaper's <c>share</c>).</summary>
    bool CanShare => false;

    /// <summary>Whether documents have archive numbers (MatPaper: <c>archiveNumbers.enabled</c>).</summary>
    bool HasArchiveNumbers => true;

    /// <summary>The catalog lists exactly the library's own names (MatPaper with <c>names</c>), not every name a document uses as well.</summary>
    bool CatalogIsComplete => false;

    /// <summary>The library keeps the names of its documents itself (MatPaper: documents point at the entry), so a rename or delete changes no document here.</summary>
    bool CatalogKeepsDocuments => false;

    /// <summary>Whether a kind of names may be changed (MatPaper: document types are the administrators').</summary>
    bool CanEditCatalogKind(CatalogKind kind) => CanEditCatalog;

    /// <summary>Correspondents have e-mail, phone and address; projects belong to somebody and can be common (MatPaper's names).</summary>
    bool CatalogHasContacts => false;

    /// <summary>A project a document names must exist already (MatPaper never makes one through a document).</summary>
    bool ProjectsMustExist => false;

    /// <summary>Saves the metadata and – taking a document over – files it into <paramref name="storageLocationId"/> (MatPaper's storage locations).</summary>
    Task<DocumentRecord> SaveMetaAsync(DocumentIndex index, DocumentRecord document, DocumentMeta meta, FilingMode filing, long? storageLocationId,
        CancellationToken cancellationToken) => SaveMetaAsync(index, document, meta, filing, cancellationToken);

    Task<IReadOnlyList<StorageLocation>> ListStorageLocationsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<StorageLocation>>([]);

    /// <summary>Waves a document of the inbox away (<paramref name="ignored"/>) or brings it back into the inbox.</summary>
    Task<DocumentRecord> SetIgnoredAsync(DocumentIndex index, DocumentRecord document, bool ignored, CancellationToken cancellationToken) =>
        throw new BusinessException("Diese Bibliothek kennt keine ignorierten Dokumente.");

    /// <summary>Analyses a document again (the empty fields, all with <paramref name="overwrite"/>).</summary>
    Task<DocumentRecord> AnalyzeAsync(DocumentIndex index, DocumentRecord document, bool overwrite, CancellationToken cancellationToken) =>
        throw new BusinessException("Diese Bibliothek analysiert Dokumente nicht selbst.");

    /// <summary>Starts the text recognition of a found file nobody started yet.</summary>
    Task<DocumentRecord> StartRecognitionAsync(DocumentIndex index, DocumentRecord document, CancellationToken cancellationToken) =>
        throw new BusinessException("Diese Bibliothek liest Texte nicht selbst.");

    Task<InboxProposals> GetProposalsAsync(DocumentRecord document, CancellationToken cancellationToken) => Task.FromResult(InboxProposals.None);

    /// <summary>Saves a new (<paramref name="originalName"/> null) or changed name of the catalog in the library itself (<see cref="CatalogKeepsDocuments"/>).</summary>
    Task SaveCatalogEntryAsync(DocumentIndex index, CatalogKind kind, string? originalName, CatalogFileEntry entry, CancellationToken cancellationToken) =>
        throw new BusinessException("Diese Bibliothek speichert ihre Namen in catalog.json.");

    Task DeleteCatalogEntryAsync(DocumentIndex index, CatalogKind kind, string name, CancellationToken cancellationToken) =>
        throw new BusinessException("Diese Bibliothek speichert ihre Namen in catalog.json.");

    Task<IReadOnlyList<ShareLink>> ListShareLinksAsync(DocumentRecord document, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ShareLink>>([]);

    Task<ShareLink> CreateShareLinkAsync(DocumentRecord document, DateTimeOffset? expires, CancellationToken cancellationToken) =>
        throw new BusinessException("Diese Bibliothek kennt keine öffentlichen Links.");

    Task DeleteShareLinkAsync(string linkId, CancellationToken cancellationToken) => throw new BusinessException("Diese Bibliothek kennt keine öffentlichen Links.");

    /// <summary>The next free archive number (a folder library: one behind the highest its documents have).</summary>
    Task<ArchiveNumber> NextArchiveNumberAsync(DocumentIndex index, CancellationToken cancellationToken)
    {
        var next = index.MaxArchiveNumber() + 1;
        return Task.FromResult(new ArchiveNumber(next, next.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    /// <summary>Saves the original XML of an imported e-invoice (<see cref="RemoteFacts.HasXml"/>) into a file.</summary>
    Task SaveEInvoiceXmlAsync(DocumentRecord document, string targetPath, CancellationToken cancellationToken) =>
        throw new BusinessException("Zu diesem Dokument gibt es keine E-Rechnung als XML.");
}

/// <summary>The library refused a file it would have added: its content is blocked there, or it has it already (MatPaper decides that itself).</summary>
internal sealed class ContentRefusedException(string message, bool isBlocked) : Exception(message)
{
    public bool IsBlocked { get; } = isBlocked;
}
