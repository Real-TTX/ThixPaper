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
}
