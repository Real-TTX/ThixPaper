using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using ThixPaper.Core.Business;
using ThixPaper.Core.Documents;
using ThixPaper.Core.Models;

namespace ThixPaper.Controls;

/// <summary>
/// The pictures of documents for the UI: thumbnails (kept in memory by the content of the file, so a list scrolls without decoding again) and drawn pages as
/// Avalonia bitmaps.
/// </summary>
internal static class DocumentImages
{
    private const int MaxThumbnails = 600;
    private static readonly Dictionary<string, Bitmap?> Thumbnails = [];
    private static readonly LinkedList<string> Order = new();
    private static readonly Lock Gate = new();

    /// <summary>The thumbnail of a document (null: it has none, e.g. an Office file – the tile shows the kind of file).</summary>
    public static async Task<Bitmap?> ThumbnailAsync(DocumentRecord document)
    {
        var key = $"{document.Path}|{document.Size}|{document.FileModified}";
        lock (Gate)
        {
            if (Thumbnails.TryGetValue(key, out var known))
            {
                return known;
            }
        }

        var png = await PreviewService.ThumbnailAsync(document);
        Bitmap? bitmap = null;
        if (png is not null)
        {
            using var stream = new MemoryStream(png);
            bitmap = new Bitmap(stream);
        }

        lock (Gate)
        {
            Thumbnails[key] = bitmap;
            Order.AddLast(key);
            while (Order.Count > MaxThumbnails)
            {
                Thumbnails.Remove(Order.First!.Value);
                Order.RemoveFirst();
            }
        }

        return bitmap;
    }

    /// <summary>Forgets every thumbnail (another library).</summary>
    public static void Clear()
    {
        lock (Gate)
        {
            Thumbnails.Clear();
            Order.Clear();
        }
    }

    /// <summary>A drawn page as a bitmap Avalonia shows.</summary>
    public static unsafe WriteableBitmap ToBitmap(RenderedPage page)
    {
        var bitmap = new WriteableBitmap(new PixelSize(page.Width, page.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var buffer = bitmap.Lock();
        for (var row = 0; row < page.Height; row++)
        {
            System.Runtime.InteropServices.Marshal.Copy(page.Bgra, row * page.Width * 4, buffer.Address + (row * buffer.RowBytes), page.Width * 4);
        }

        return bitmap;
    }

    /// <summary>The short name of a kind of file for a tile without a picture (PDF, DOCX, TXT …).</summary>
    public static string KindLabel(DocumentRecord document) => Path.GetExtension(document.FileName).TrimStart('.').ToUpperInvariant() is { Length: > 0 } extension ? extension : "DATEI";
}
