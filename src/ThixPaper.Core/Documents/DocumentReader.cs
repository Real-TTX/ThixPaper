using System.Text;
using SkiaSharp;
using ThixPaper.Core.Files;
using ThixPaper.Core.Infrastructure;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace ThixPaper.Core.Documents;

/// <summary>What is read out of a file: its pages and its text.</summary>
public sealed record DocumentContent(int PageCount, string Text, bool FromOcr);

/// <summary>
/// Reads documents: the number of pages, the text (the text layer of a PDF with PdfPig; a scan without text and an image through the text recognition,
/// <see cref="TextRecognition"/>), thumbnails and pages as pixels (PDFium, Skia).
/// </summary>
public static class DocumentReader
{
    /// <summary>A page with less text than this counts as a scan and goes through the text recognition.</summary>
    private const int ScanTextThreshold = 20;

    /// <summary>At most this many pages of a scan are recognised (a thick scan would take minutes).</summary>
    private const int MaxOcrPages = 20;

    /// <summary>Reads pages and text of a file (an <see cref="IOException"/> when it cannot be read now).</summary>
    public static async Task<DocumentContent> ReadAsync(string path, CancellationToken cancellationToken)
    {
        if (DocumentFormats.IsPdf(path))
        {
            var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
            return await ReadPdfAsync(bytes, cancellationToken);
        }

        if (DocumentFormats.IsImage(path))
        {
            var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
            using var bitmap = SKBitmap.Decode(bytes);
            if (bitmap is null)
            {
                return new DocumentContent(1, "", false);
            }

            var text = await TextRecognition.RecognizeAsync(ToPage(bitmap), cancellationToken);
            return new DocumentContent(1, text, text.Length > 0);
        }

        if (DocumentFormats.IsPlainText(path) || Path.GetExtension(path).Equals(".xml", StringComparison.OrdinalIgnoreCase))
        {
            var text = await File.ReadAllTextAsync(path, cancellationToken);
            return new DocumentContent(1, text.Length > 200_000 ? text[..200_000] : text, false);
        }

        return new DocumentContent(0, "", false);
    }

    public static async Task<DocumentContent> ReadPdfAsync(byte[] pdf, CancellationToken cancellationToken)
    {
        var pages = new List<string>();
        try
        {
            using var document = PdfDocument.Open(pdf);
            foreach (var page in document.GetPages())
            {
                pages.Add(ContentOrderTextExtractor.GetText(page));
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // PdfPig cannot read every PDF (encrypted, broken): PDFium may still draw it
            Log.Warning($"PdfPig could not read a PDF: {exception.GetType().Name}: {exception.Message}");
            try
            {
                pages = [.. PdfRenderer.PageSizes(pdf).Select(_ => "")];
            }
            catch (Exception)
            {
                return new DocumentContent(0, "", false);
            }
        }

        var text = new StringBuilder();
        var fromOcr = false;
        for (var index = 0; index < pages.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pageText = pages[index];
            if (pageText.Trim().Length < ScanTextThreshold && index < MaxOcrPages && TextRecognition.IsAvailable)
            {
                try
                {
                    var rendered = PdfRenderer.Render(pdf, index, 2000);
                    var recognized = await TextRecognition.RecognizeAsync(rendered, cancellationToken);
                    if (recognized.Length > pageText.Trim().Length)
                    {
                        pageText = recognized;
                        fromOcr = true;
                    }
                }
                catch (Exception exception) when (exception is InvalidDataException or DllNotFoundException or EntryPointNotFoundException)
                {
                    Log.Warning($"Page {index + 1} could not be recognised: {exception.Message}");
                }
            }

            if (text.Length > 0)
            {
                text.Append("\n\f\n");
            }

            text.Append(pageText.Trim());
        }

        return new DocumentContent(pages.Count, text.ToString(), fromOcr);
    }

    /// <summary>A thumbnail (PNG, <paramref name="width"/> pixels wide) of the first page or the picture; null for files that have no picture (Office, text).</summary>
    public static async Task<byte[]?> ThumbnailAsync(string path, int width, CancellationToken cancellationToken)
    {
        var page = await RenderPageAsync(path, 0, width, cancellationToken);
        return page is null ? null : EncodePng(page);
    }

    /// <summary>A page of a PDF or the picture of an image as pixels; null for files without pages.</summary>
    public static async Task<RenderedPage?> RenderPageAsync(string path, int pageIndex, int width, CancellationToken cancellationToken)
    {
        if (DocumentFormats.IsPdf(path))
        {
            var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
            return await Task.Run(() => PdfRenderer.Render(bytes, pageIndex, width), cancellationToken);
        }

        if (DocumentFormats.IsImage(path) && pageIndex == 0)
        {
            var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
            return await Task.Run(() =>
            {
                using var bitmap = SKBitmap.Decode(bytes);
                if (bitmap is null)
                {
                    return null;
                }

                var height = Math.Max(1, (int)Math.Round((double)bitmap.Height * width / bitmap.Width));
                using var scaled = bitmap.Resize(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul), SKFilterQuality.High);
                return scaled is null ? null : ToPage(scaled);
            }, cancellationToken);
        }

        return null;
    }

    public static byte[] EncodePng(RenderedPage page)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(page.Width, page.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        System.Runtime.InteropServices.Marshal.Copy(page.Bgra, 0, bitmap.GetPixels(), page.Bgra.Length);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        return data.ToArray();
    }

    private static RenderedPage ToPage(SKBitmap bitmap)
    {
        using var converted = bitmap.ColorType == SKColorType.Bgra8888 ? bitmap.Copy() : bitmap.Copy(SKColorType.Bgra8888);
        var pixels = new byte[converted.Width * converted.Height * 4];
        for (var row = 0; row < converted.Height; row++)
        {
            System.Runtime.InteropServices.Marshal.Copy(converted.GetPixels() + (row * converted.RowBytes), pixels, row * converted.Width * 4, converted.Width * 4);
        }

        return new RenderedPage(converted.Width, converted.Height, pixels);
    }
}
