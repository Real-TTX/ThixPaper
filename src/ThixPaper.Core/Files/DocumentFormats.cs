namespace ThixPaper.Core.Files;

/// <summary>The files a library takes as documents and what they are.</summary>
public static class DocumentFormats
{
    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".tif"] = "image/tiff",
        [".tiff"] = "image/tiff",
        [".webp"] = "image/webp",
        [".gif"] = "image/gif",
        [".bmp"] = "image/bmp",
        [".txt"] = "text/plain",
        [".md"] = "text/markdown",
        [".csv"] = "text/csv",
        [".xml"] = "application/xml",
        [".eml"] = "message/rfc822",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".doc"] = "application/msword",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".xls"] = "application/vnd.ms-excel",
        [".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        [".odt"] = "application/vnd.oasis.opendocument.text",
        [".ods"] = "application/vnd.oasis.opendocument.spreadsheet",
        [".rtf"] = "application/rtf",
    };

    /// <summary>The file dialogs' filter (<c>*.pdf</c>, …).</summary>
    public static IReadOnlyList<string> Patterns => [.. ContentTypes.Keys.Select(extension => "*" + extension)];

    public static bool IsDocument(string path) =>
        ContentTypes.ContainsKey(Path.GetExtension(path)) && !DocumentSidecar.IsSidecar(path) && !IsSystemLeftover(Path.GetFileName(path));

    public static string ContentTypeOf(string path) => ContentTypes.GetValueOrDefault(Path.GetExtension(path), "application/octet-stream");

    public static bool IsImage(string path) => ContentTypeOf(path).StartsWith("image/", StringComparison.Ordinal);

    public static bool IsPdf(string path) => Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase);

    public static bool IsPlainText(string path) => ContentTypeOf(path).StartsWith("text/", StringComparison.Ordinal);

    /// <summary>Files and folders a system or a NAS leaves by itself (never documents, never kept for a folder).</summary>
    public static bool IsSystemLeftover(string name) =>
        name.StartsWith("._", StringComparison.Ordinal) || name.StartsWith("~$", StringComparison.Ordinal) ||
        name is ".DS_Store" or "Thumbs.db" or "desktop.ini" or "@eaDir" or "#recycle" or "#snapshot" or "$RECYCLE.BIN" or "System Volume Information";

    /// <summary>A folder a scan does not go into: the library's own, hidden ones, those of a NAS.</summary>
    public static bool IsSkippedFolder(string name) => name.StartsWith('.') || name.StartsWith('@') || name.StartsWith('#') || IsSystemLeftover(name);
}
