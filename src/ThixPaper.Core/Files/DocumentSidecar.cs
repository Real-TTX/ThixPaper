using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ThixPaper.Core.Models;

namespace ThixPaper.Core.Files;

/// <summary>
/// The metadata file beside a document: <c>{file}.matpaper.json</c>, the format of MatPaper (its <c>DocumentSidecar</c>, version 1). ThixPaper reads and
/// writes exactly that shape, so a ThixPaper library on a NAS is a storage location MatPaper can read, and a MatPaper location is a library ThixPaper can
/// open. Properties of a newer MatPaper (or anyone else) that ThixPaper does not know are kept as they are.
/// </summary>
public static class DocumentSidecar
{
    public const string Suffix = ".matpaper.json";

    public const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>The fields ThixPaper writes; every other property of the file is kept.</summary>
    private static readonly string[] OwnFields =
    [
        "version", "token", "title", "documentDate", "documentType", "correspondent", "project", "tags", "reviewed", "originalFileName", "contentHash",
        "archiveSerialNumber", "invoiceNumber", "isEInvoice", "netAmount", "taxAmount", "grossAmount", "currency", "dueDate", "writtenUtc", "generator",
    ];

    public static string PathOf(string documentPath) => documentPath + Suffix;

    public static bool IsSidecar(string path) => path.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase);

    /// <summary>The document a metadata file belongs to (<c>a.pdf.matpaper.json</c> → <c>a.pdf</c>).</summary>
    public static string DocumentOf(string sidecarPath) => sidecarPath[..^Suffix.Length];

    /// <summary>Reads the metadata of a file; null when it has none or the file is not of this shape. An <see cref="IOException"/> when it cannot be read now.</summary>
    public static (DocumentMeta Meta, string ContentHash)? Read(string sidecarPath)
    {
        if (!File.Exists(sidecarPath))
        {
            return null;
        }

        return Parse(File.ReadAllText(sidecarPath));
    }

    public static (DocumentMeta Meta, string ContentHash)? Parse(string json)
    {
        JsonObject? root;
        try
        {
            root = JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }

        if (root is null)
        {
            return null;
        }

        var meta = new DocumentMeta
        {
            Token = Guid.TryParse(Text(root, "token"), out var token) ? token : null,
            Title = Text(root, "title") ?? "",
            Date = Day(root, "documentDate"),
            DocumentType = Name(root, "documentType"),
            Correspondent = Name(root, "correspondent"),
            Project = Name(root, "project"),
            Tags = root["tags"] is JsonArray tags
                ? [.. tags.Select(tag => tag?.GetValueKind() == JsonValueKind.String ? tag.GetValue<string>().Trim() : "").Where(tag => tag.Length > 0).Distinct(StringComparer.CurrentCultureIgnoreCase)]
                : [],
            Reviewed = root["reviewed"]?.GetValueKind() == JsonValueKind.True,
            OriginalFileName = Text(root, "originalFileName"),
            ArchiveSerialNumber = Number(root, "archiveSerialNumber") is { } asn ? (long)asn : null,
            InvoiceNumber = Text(root, "invoiceNumber"),
            IsEInvoice = root["isEInvoice"]?.GetValueKind() == JsonValueKind.True,
            NetAmount = Number(root, "netAmount"),
            TaxAmount = Number(root, "taxAmount"),
            GrossAmount = Number(root, "grossAmount"),
            Currency = Text(root, "currency"),
            DueDate = Day(root, "dueDate"),
        };
        return (meta, Text(root, "contentHash") ?? "");
    }

    /// <summary>
    /// Writes the metadata (atomically: a temporary file, then a move). What the file had besides ThixPaper's fields stays. Returns the time of the file now.
    /// </summary>
    public static long Write(string sidecarPath, DocumentMeta meta, string contentHash, string generator)
    {
        JsonObject root;
        try
        {
            root = File.Exists(sidecarPath) && JsonNode.Parse(File.ReadAllText(sidecarPath)) is JsonObject existing ? existing : new JsonObject();
        }
        catch (JsonException)
        {
            root = new JsonObject(); // a broken file is replaced
        }

        foreach (var field in OwnFields)
        {
            root.Remove(field);
        }

        var written = new JsonObject
        {
            ["version"] = CurrentVersion,
        };
        if (meta.Token is { } token)
        {
            written["token"] = token.ToString("D");
        }

        Put(written, "title", meta.Title.Length > 0 ? meta.Title : null);
        Put(written, "documentDate", meta.Date?.ToDateTime(TimeOnly.MinValue).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture));
        Put(written, "documentType", meta.DocumentType);
        Put(written, "correspondent", meta.Correspondent);
        Put(written, "project", meta.Project);
        written["tags"] = new JsonArray([.. meta.Tags.Select(tag => (JsonNode?)JsonValue.Create(tag))]);
        written["reviewed"] = meta.Reviewed;
        Put(written, "originalFileName", meta.OriginalFileName);
        Put(written, "contentHash", contentHash.Length > 0 ? contentHash : null);
        if (meta.ArchiveSerialNumber is { } asn)
        {
            written["archiveSerialNumber"] = asn;
        }

        Put(written, "invoiceNumber", meta.InvoiceNumber);
        written["isEInvoice"] = meta.IsEInvoice;
        PutAmount(written, "netAmount", meta.NetAmount);
        PutAmount(written, "taxAmount", meta.TaxAmount);
        PutAmount(written, "grossAmount", meta.GrossAmount);
        Put(written, "currency", meta.Currency);
        Put(written, "dueDate", meta.DueDate?.ToDateTime(TimeOnly.MinValue).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture));
        written["writtenUtc"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        written["generator"] = generator;

        // ThixPaper's fields first, then the foreign ones in their order
        foreach (var (key, value) in root.ToList())
        {
            root.Remove(key);
            written[key] = value;
        }

        var temporary = sidecarPath + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        File.WriteAllText(temporary, written.ToJsonString(Options) + "\n", new System.Text.UTF8Encoding(false));
        File.Move(temporary, sidecarPath, overwrite: true);
        return new DateTimeOffset(File.GetLastWriteTimeUtc(sidecarPath)).ToUnixTimeMilliseconds();
    }

    private static void Put(JsonObject root, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            root[name] = value;
        }
    }

    private static void PutAmount(JsonObject root, string name, decimal? value)
    {
        if (value is { } amount)
        {
            root[name] = Math.Round(amount, 2);
        }
    }

    private static string? Text(JsonObject root, string name) =>
        root[name] is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    private static string? Name(JsonObject root, string name) => Text(root, name)?.Trim() is { Length: > 0 } text ? text : null;

    private static decimal? Number(JsonObject root, string name) =>
        root[name] is JsonValue value && value.GetValueKind() == JsonValueKind.Number && value.TryGetValue<decimal>(out var number) ? number : null;

    /// <summary>MatPaper writes dates as DateTime (<c>2025-03-14T00:00:00</c>, maybe with a zone); the day is what counts.</summary>
    private static DateOnly? Day(JsonObject root, string name)
    {
        var text = Text(root, name);
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (text.Length >= 10 && DateOnly.TryParseExact(text[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        {
            return day;
        }

        return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? DateOnly.FromDateTime(time) : null;
    }
}
