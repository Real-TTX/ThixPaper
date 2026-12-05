using System.Text.Json;
using ThixPaper.Core.Documents;
using ThixPaper.Core.Files;
using ThixPaper.Core.Infrastructure;
using ThixPaper.Core.Models;
using ThixPaper.Core.Sources;

namespace ThixPaper.Core.Business;

/// <summary>
/// Reads the text of documents in the background, one after the other: from the library's shared cache (another computer read it already), from MatPaper
/// (its OCR), or here (PdfPig, the text recognition). The text goes into the full-text index. A new document in the inbox gets the suggestions of its text
/// (date, correspondent, type, amount) into its metadata, which the person confirms when taking it over.
/// </summary>
public static class TextService
{
    private static readonly SemaphoreSlim Signal = new(0, int.MaxValue);
    private static readonly Lock Gate = new();
    private static Task? _worker;
    private static int _reading;

    /// <summary>A document's text was read (the views show the suggestions) (any thread).</summary>
    public static event EventHandler<long>? TextRead;

    /// <summary>Tests: wait until every text of the open library is read.</summary>
    internal static async Task WaitForAllAsync(CancellationToken cancellationToken)
    {
        while (LibraryService.Session is { } session && (session.Index.WithoutText(1).Count > 0 || Volatile.Read(ref _reading) > 0))
        {
            Kick();
            await Task.Delay(50, cancellationToken);
        }
    }

    /// <summary>Wakes the reader (after a scan, an import, a change of another computer).</summary>
    public static void Kick()
    {
        lock (Gate)
        {
            _worker ??= Task.Run(RunAsync);
        }

        Signal.Release();
    }

    private static async Task RunAsync()
    {
        while (true)
        {
            await Signal.WaitAsync();
            while (Signal.CurrentCount > 0)
            {
                await Signal.WaitAsync(); // many kicks are one round
            }

            var session = LibraryService.Session;
            if (session is null)
            {
                continue;
            }

            Interlocked.Increment(ref _reading);
            try
            {
                await ReadAllAsync(session);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                // the library was closed
            }
            catch (Exception ex)
            {
                Log.Warning($"Reading texts: {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                Interlocked.Decrement(ref _reading);
            }
        }
    }

    private static async Task ReadAllAsync(LibrarySession session)
    {
        var failed = new HashSet<long>();
        while (!session.Stopping.IsCancellationRequested && ReferenceEquals(LibraryService.Session, session))
        {
            var next = session.Index.WithoutText(20).FirstOrDefault(document => !failed.Contains(document.Id));
            if (next is null)
            {
                return;
            }

            try
            {
                await ReadOneAsync(session, next, session.Stopping);
                TextRead?.Invoke(null, next.Id);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Platform.StorageException or InvalidDataException or BusinessException)
            {
                failed.Add(next.Id);
                Log.Warning($"Text of {next.Path}: {ex.Message}");
            }
        }
    }

    internal static async Task ReadOneAsync(LibrarySession session, DocumentRecord document, CancellationToken cancellationToken)
    {
        string text;
        var pages = document.PageCount;
        var libraryText = await session.Source.GetLibraryTextAsync(document, cancellationToken);
        if (libraryText is not null)
        {
            text = libraryText;
        }
        else
        {
            var local = await session.Source.GetLocalFileAsync(document, cancellationToken);
            var hash = document.ContentHash;
            if (!ContentHash.IsHash(hash))
            {
                hash = await Task.Run(() => ContentHash.Of(local), cancellationToken);
                session.Index.SetContentHash(document.Id, hash);
            }

            var cached = ReadCachedText(session.Source.CacheDirectory, hash);
            if (cached is null)
            {
                var content = await DocumentReader.ReadAsync(local, cancellationToken);
                cached = new CachedText(content.PageCount, content.Text, content.FromOcr);
                WriteCachedText(session.Source.CacheDirectory, hash, cached);
            }

            text = cached.Text;
            pages = cached.Pages;
        }

        session.Index.SetText(document.Id, text, pages);
        await ApplySuggestionsAsync(session, document, text, cancellationToken);
    }

    /// <summary>
    /// A document in the inbox whose metadata nobody filled yet (no date, no correspondent, no type) gets the suggestions of its text – only one ThixPaper took in
    /// (the inbox folder): a found file elsewhere keeps its folder free of new files until someone changes it.
    /// </summary>
    private static async Task ApplySuggestionsAsync(LibrarySession session, DocumentRecord document, string text, CancellationToken cancellationToken)
    {
        var current = session.Index.Find(document.Id);
        if (current is null || current.Meta.Reviewed || !session.Source.CanWrite || !session.Source.CanChangeFiling || text.Length == 0 ||
            !LibraryLayout.IsInInbox(current.Path) || current.Meta.Date is not null || current.Meta.Correspondent is not null || current.Meta.DocumentType is not null)
        {
            return;
        }

        var suggestion = DocumentAnalyzer.Suggest(text, current.FileName, CatalogService.List(), DateOnly.FromDateTime(AppClock.Now.LocalDateTime));
        if (suggestion.Date is null && suggestion.Correspondent is null && suggestion.DocumentType is null && suggestion.GrossAmount is null)
        {
            return;
        }

        var meta = current.Meta with
        {
            Title = string.IsNullOrWhiteSpace(current.Meta.Title) || current.Meta.Title == Path.GetFileNameWithoutExtension(current.FileName)
                ? suggestion.Title ?? current.Meta.Title
                : current.Meta.Title,
            Date = suggestion.Date,
            Correspondent = suggestion.Correspondent,
            DocumentType = suggestion.DocumentType,
            GrossAmount = current.Meta.GrossAmount ?? suggestion.GrossAmount,
            Currency = current.Meta.Currency ?? suggestion.Currency,
            InvoiceNumber = current.Meta.InvoiceNumber ?? suggestion.InvoiceNumber,
        };
        await session.OneByOneAsync(() => session.Source.SaveMetaAsync(session.Index, current, meta, FilingMode.KeepPlace, cancellationToken), cancellationToken);
        LibraryService.RaiseChanged();
    }

    private sealed record CachedText(int Pages, string Text, bool Ocr);

    private static string CacheFile(string cacheDirectory, string hash) => Path.Combine(cacheDirectory, hash[..2], hash + ".text.json");

    private static CachedText? ReadCachedText(string cacheDirectory, string hash)
    {
        try
        {
            var path = CacheFile(cacheDirectory, hash);
            return File.Exists(path) ? JsonSerializer.Deserialize<CachedText>(File.ReadAllText(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void WriteCachedText(string cacheDirectory, string hash, CachedText text)
    {
        try
        {
            var path = CacheFile(cacheDirectory, hash);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
            File.WriteAllText(temporary, JsonSerializer.Serialize(text));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Text cache: {ex.Message}");
        }
    }
}
