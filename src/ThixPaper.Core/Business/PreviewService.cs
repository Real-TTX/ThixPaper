using ThixPaper.Core.Documents;
using ThixPaper.Core.Files;
using ThixPaper.Core.Infrastructure;
using ThixPaper.Core.Models;

namespace ThixPaper.Core.Business;

/// <summary>
/// Thumbnails (PNG of the first page, kept by the content of the file in the library's shared cache or on this computer) and the pages of the document view
/// (drawn when they are shown).
/// </summary>
public static class PreviewService
{
    public const int ThumbnailWidth = 360;

    private static readonly SemaphoreSlim RenderGate = new(2, 2);

    /// <summary>The thumbnail of a document (PNG); null when the file has no picture (Office, text) or cannot be read.</summary>
    public static Task<byte[]?> ThumbnailAsync(DocumentRecord document, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.Session;
        if (session is null || !(document.IsPdf || document.IsImage))
        {
            return Task.FromResult<byte[]?>(null);
        }

        // the slot is taken and given back on the thread pool (never over the dispatcher of a window that may be gone meanwhile)
        return Task.Run(() => MakeThumbnailAsync(session, document, cancellationToken), cancellationToken);
    }

    private static async Task<byte[]?> MakeThumbnailAsync(LibrarySession session, DocumentRecord document, CancellationToken cancellationToken)
    {
        await RenderGate.WaitAsync(cancellationToken);
        try
        {
            // MatPaper's own thumbnail: no download of the whole file for a tile
            if (await session.Source.GetLibraryThumbnailAsync(document, cancellationToken) is { Length: > 0 } fromLibrary)
            {
                return fromLibrary;
            }

            var local = await session.Source.GetLocalFileAsync(document, cancellationToken);
            var hash = document.ContentHash;
            if (!ContentHash.IsHash(hash))
            {
                hash = await Task.Run(() => ContentHash.Of(local), cancellationToken);
                session.Index.SetContentHash(document.Id, hash);
            }

            var cacheFile = Path.Combine(session.Source.CacheDirectory, hash[..2], hash + ".png");
            if (File.Exists(cacheFile))
            {
                return await File.ReadAllBytesAsync(cacheFile, cancellationToken);
            }

            var png = await DocumentReader.ThumbnailAsync(local, ThumbnailWidth, cancellationToken);
            if (png is not null)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
                    var temporary = cacheFile + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
                    await File.WriteAllBytesAsync(temporary, png, cancellationToken);
                    File.Move(temporary, cacheFile, overwrite: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Warning($"Thumbnail cache: {ex.Message}");
                }
            }

            return png;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or BusinessException or Platform.StorageException
                                       or DllNotFoundException or EntryPointNotFoundException)
        {
            Log.Warning($"Thumbnail of {document.Path}: {ex.Message}");
            return null;
        }
        finally
        {
            RenderGate.Release();
        }
    }

    /// <summary>A page of a document drawn <paramref name="width"/> pixels wide; null when it has no pages to draw.</summary>
    public static Task<RenderedPage?> RenderPageAsync(DocumentRecord document, int pageIndex, int width, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        return Task.Run(async () =>
        {
            var local = await session.Source.GetLocalFileAsync(document, cancellationToken);
            await RenderGate.WaitAsync(cancellationToken);
            try
            {
                return await DocumentReader.RenderPageAsync(local, pageIndex, width, cancellationToken);
            }
            finally
            {
                RenderGate.Release();
            }
        }, cancellationToken);
    }

    /// <summary>The number of pages to show (from the index, else asked of the file).</summary>
    public static async Task<int> PageCountAsync(DocumentRecord document, CancellationToken cancellationToken = default)
    {
        if (document.PageCount > 0)
        {
            return document.PageCount;
        }

        if (document.IsImage)
        {
            return 1;
        }

        if (!document.IsPdf)
        {
            return 0;
        }

        var session = LibraryService.RequireSession();
        var local = await session.Source.GetLocalFileAsync(document, cancellationToken);
        var bytes = await File.ReadAllBytesAsync(local, cancellationToken);
        return await Task.Run(() => PdfRenderer.PageSizes(bytes).Count, cancellationToken);
    }
}
