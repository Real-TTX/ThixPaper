using ThixPaper.Core.Files;
using ThixPaper.Core.Infrastructure;
using ThixPaper.Core.Models;
using ThixPaper.Core.Sources;

namespace ThixPaper.Core.Business;

/// <summary>The library that is open: its definition, where its documents are (the source), its index on this computer, its catalog and its saved searches.</summary>
internal sealed class LibrarySession : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _changeGate = new(1, 1);
    private LibraryCatalog _catalog = new();
    private IReadOnlyList<SavedSearch> _searches = [];

    public LibrarySession(Library library, IDocumentSource source)
    {
        Library = library;
        Source = source;
        Index = new DocumentIndex(Path.Combine(AppPaths.LibraryDirectory(library.Id), "index.db"));
    }

    public Library Library { get; }

    public IDocumentSource Source { get; }

    public DocumentIndex Index { get; }

    public CancellationToken Stopping => _stop.Token;

    public LibraryCatalog Catalog => Volatile.Read(ref _catalog);

    public IReadOnlyList<SavedSearch> Searches => Volatile.Read(ref _searches);

    /// <summary>Reads catalog and saved searches again (after a scan or a change of another computer).</summary>
    public async Task ReloadAsync(CancellationToken cancellationToken)
    {
        var catalog = await Source.LoadCatalogAsync(cancellationToken);
        var searches = await Source.LoadSearchesAsync(cancellationToken);
        Volatile.Write(ref _catalog, catalog);
        Volatile.Write(ref _searches, searches);
    }

    public void SetCatalog(LibraryCatalog catalog) => Volatile.Write(ref _catalog, catalog);

    public void SetSearches(IReadOnlyList<SavedSearch> searches) => Volatile.Write(ref _searches, searches);

    /// <summary>
    /// Runs one change after the other (each reads what the one before wrote). The gate is taken, used and given back on the thread pool: a change that ends
    /// after the dispatcher of the caller is gone (a closed window, the end of a UI test) never keeps its slot.
    /// </summary>
    public Task<T> OneByOneAsync<T>(Func<Task<T>> change, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await _changeGate.WaitAsync(cancellationToken);
        try
        {
            return await change();
        }
        finally
        {
            _changeGate.Release();
        }
    }, cancellationToken);

    /// <summary>Changes are allowed (checked by every service before it writes).</summary>
    public void EnsureWritable() => AccessPolicy.EnsureLibraryWritable(Source.CanWrite, Library.Name);

    public void Dispose()
    {
        _stop.Cancel();
        Source.Dispose();
        Index.Dispose();
        _stop.Dispose();
    }
}
