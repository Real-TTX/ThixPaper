using System.Runtime.InteropServices;
using System.Text;

namespace ThixPaper.Core.Documents;

/// <summary>A page drawn into pixels: BGRA, 4 bytes a pixel, rows of <see cref="Width"/> × 4 bytes, opaque.</summary>
public sealed record RenderedPage(int Width, int Height, byte[] Bgra);

/// <summary>
/// Draws the pages of a PDF with PDFium (the engine of Chrome; BSD licence – the native library comes from the bblanchon.PDFium packages for Windows x64/arm64
/// and macOS x64/arm64). PDFium is not thread-safe: every call holds one lock. A password-protected or broken PDF is an <see cref="InvalidDataException"/>.
/// </summary>
public static partial class PdfRenderer
{
    private const string Library = "pdfium";
    private const int RenderAnnotations = 0x01;
    private const int RenderLcdText = 0x02;

    private static readonly Lock Gate = new();
    private static bool _initialized;

    /// <summary>Whether the native library can be loaded on this computer (the self test asks).</summary>
    public static bool IsAvailable
    {
        get
        {
            try
            {
                lock (Gate)
                {
                    EnsureInitialized();
                }

                return true;
            }
            catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                return false;
            }
        }
    }

    /// <summary>The number of pages and the size of each page in points (1/72 inch).</summary>
    public static IReadOnlyList<(float Width, float Height)> PageSizes(byte[] pdf)
    {
        lock (Gate)
        {
            using var document = Open(pdf);
            var count = FPDF_GetPageCount(document.Handle);
            var sizes = new List<(float, float)>(count);
            for (var index = 0; index < count; index++)
            {
                var page = FPDF_LoadPage(document.Handle, index);
                if (page == IntPtr.Zero)
                {
                    sizes.Add((595, 842));
                    continue;
                }

                sizes.Add((FPDF_GetPageWidthF(page), FPDF_GetPageHeightF(page)));
                FPDF_ClosePage(page);
            }

            return sizes;
        }
    }

    /// <summary>Draws one page (from 0) so that it is <paramref name="width"/> pixels wide (the height follows the page).</summary>
    public static RenderedPage Render(byte[] pdf, int pageIndex, int width)
    {
        lock (Gate)
        {
            using var document = Open(pdf);
            var count = FPDF_GetPageCount(document.Handle);
            if (pageIndex < 0 || pageIndex >= count)
            {
                throw new ArgumentOutOfRangeException(nameof(pageIndex), $"The PDF has {count} pages.");
            }

            var page = FPDF_LoadPage(document.Handle, pageIndex);
            if (page == IntPtr.Zero)
            {
                throw new InvalidDataException("Die Seite lässt sich nicht lesen.");
            }

            try
            {
                var pageWidth = Math.Max(1f, FPDF_GetPageWidthF(page));
                var pageHeight = Math.Max(1f, FPDF_GetPageHeightF(page));
                width = Math.Clamp(width, 16, 6000);
                var height = Math.Clamp((int)Math.Round(width * pageHeight / pageWidth), 16, 12000);
                var bitmap = FPDFBitmap_Create(width, height, 1);
                if (bitmap == IntPtr.Zero)
                {
                    throw new InvalidDataException("Für die Seite ist nicht genug Speicher frei.");
                }

                try
                {
                    FPDFBitmap_FillRect(bitmap, 0, 0, width, height, 0xFFFFFFFF);
                    FPDF_RenderPageBitmap(bitmap, page, 0, 0, width, height, 0, RenderAnnotations | RenderLcdText);
                    var stride = FPDFBitmap_GetStride(bitmap);
                    var buffer = FPDFBitmap_GetBuffer(bitmap);
                    var pixels = new byte[width * height * 4];
                    for (var row = 0; row < height; row++)
                    {
                        Marshal.Copy(buffer + (row * stride), pixels, row * width * 4, width * 4);
                    }

                    return new RenderedPage(width, height, pixels);
                }
                finally
                {
                    FPDFBitmap_Destroy(bitmap);
                }
            }
            finally
            {
                FPDF_ClosePage(page);
            }
        }
    }

    private static PdfHandle Open(byte[] pdf)
    {
        EnsureInitialized();
        var pinned = GCHandle.Alloc(pdf, GCHandleType.Pinned);
        var document = FPDF_LoadMemDocument(pinned.AddrOfPinnedObject(), pdf.Length, null);
        if (document == IntPtr.Zero)
        {
            var error = FPDF_GetLastError();
            pinned.Free();
            throw new InvalidDataException(error == 4 ? "Das PDF ist mit einem Passwort geschützt." : "Das PDF lässt sich nicht lesen.");
        }

        return new PdfHandle(document, pinned);
    }

    private static void EnsureInitialized()
    {
        if (!_initialized)
        {
            FPDF_InitLibrary();
            _initialized = true;
        }
    }

    private sealed class PdfHandle(IntPtr handle, GCHandle pinned) : IDisposable
    {
        public IntPtr Handle { get; } = handle;

        public void Dispose()
        {
            FPDF_CloseDocument(Handle);
            pinned.Free();
        }
    }

    [LibraryImport(Library)]
    private static partial void FPDF_InitLibrary();

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr FPDF_LoadMemDocument(IntPtr data, int size, string? password);

    [LibraryImport(Library)]
    private static partial uint FPDF_GetLastError();

    [LibraryImport(Library)]
    private static partial void FPDF_CloseDocument(IntPtr document);

    [LibraryImport(Library)]
    private static partial int FPDF_GetPageCount(IntPtr document);

    [LibraryImport(Library)]
    private static partial IntPtr FPDF_LoadPage(IntPtr document, int index);

    [LibraryImport(Library)]
    private static partial void FPDF_ClosePage(IntPtr page);

    [LibraryImport(Library)]
    private static partial float FPDF_GetPageWidthF(IntPtr page);

    [LibraryImport(Library)]
    private static partial float FPDF_GetPageHeightF(IntPtr page);

    [LibraryImport(Library)]
    private static partial IntPtr FPDFBitmap_Create(int width, int height, int alpha);

    [LibraryImport(Library)]
    private static partial void FPDFBitmap_FillRect(IntPtr bitmap, int left, int top, int width, int height, uint color);

    [LibraryImport(Library)]
    private static partial void FPDF_RenderPageBitmap(IntPtr bitmap, IntPtr page, int startX, int startY, int sizeX, int sizeY, int rotate, int flags);

    [LibraryImport(Library)]
    private static partial IntPtr FPDFBitmap_GetBuffer(IntPtr bitmap);

    [LibraryImport(Library)]
    private static partial int FPDFBitmap_GetStride(IntPtr bitmap);

    [LibraryImport(Library)]
    private static partial void FPDFBitmap_Destroy(IntPtr bitmap);
}
