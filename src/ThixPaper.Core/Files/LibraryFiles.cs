using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ThixPaper.Core.Models;

namespace ThixPaper.Core.Files;

/// <summary>The description of a library in its own folder (<c>.thixpaper/library.json</c>): another computer that opens the folder knows it is the same library.</summary>
public sealed record LibraryManifest
{
    public Guid Id { get; init; }

    public string Name { get; init; } = "";

    public int FormatVersion { get; init; } = LibraryLayout.FormatVersion;

    public DateTimeOffset CreateDate { get; init; }

    /// <summary>The program that made it (<c>ThixPaper 0.1.12-20261205</c>).</summary>
    public string CreatedBy { get; init; } = "";
}

/// <summary>The names of a library (<c>.thixpaper/catalog.json</c>): one list per kind, as people read it.</summary>
public sealed record LibraryCatalog
{
    public List<CatalogFileEntry> Correspondents { get; init; } = [];

    public List<CatalogFileEntry> DocumentTypes { get; init; } = [];

    public List<CatalogFileEntry> Tags { get; init; } = [];

    public List<CatalogFileEntry> Projects { get; init; } = [];

    public List<CatalogFileEntry> ListOf(CatalogKind kind) => kind switch
    {
        CatalogKind.Correspondent => Correspondents,
        CatalogKind.DocumentType => DocumentTypes,
        CatalogKind.Tag => Tags,
        _ => Projects,
    };
}

/// <summary>One name in <c>catalog.json</c>; the properties of MatPaper's names are only in memory (a MatPaper library), never in the file.</summary>
public sealed record CatalogFileEntry
{
    public string Name { get; init; } = "";

    public string? Color { get; init; }

    public string? Match { get; init; }

    public string? Notes { get; init; }

    /// <summary>MatPaper: the id of the entry.</summary>
    [JsonIgnore]
    public long? RemoteId { get; init; }

    [JsonIgnore]
    public string? Email { get; init; }

    [JsonIgnore]
    public string? Phone { get; init; }

    [JsonIgnore]
    public string? Address { get; init; }

    [JsonIgnore]
    public bool IsCommon { get; init; }

    [JsonIgnore]
    public string? Owner { get; init; }

    /// <summary>MatPaper: false for a project of somebody else.</summary>
    [JsonIgnore]
    public bool CanEdit { get; init; } = true;
}

/// <summary>Reads and writes the JSON files of a library (manifest, catalog, saved searches): indented and readable, written atomically.</summary>
public static class LibraryFiles
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static LibraryManifest? ReadManifest(string root) => ReadJson<LibraryManifest>(LibraryLayout.ManifestFile(root));

    public static void WriteManifest(string root, LibraryManifest manifest)
    {
        Directory.CreateDirectory(LibraryLayout.DataDirectory(root));
        WriteJson(LibraryLayout.ManifestFile(root), manifest);
        HideDataFolder(root);
    }

    /// <summary>The correspondents, types, tags and projects of the library (a missing or broken file: none).</summary>
    public static LibraryCatalog ReadCatalog(string root) => ReadJson<LibraryCatalog>(LibraryLayout.CatalogFile(root)) ?? new LibraryCatalog();

    public static void WriteCatalog(string root, LibraryCatalog catalog)
    {
        Directory.CreateDirectory(LibraryLayout.DataDirectory(root));
        WriteJson(LibraryLayout.CatalogFile(root), catalog);
    }

    /// <summary>The blocked contents of the library (a missing or broken file: none).</summary>
    public static List<BlockedEntry> ReadBlocklist(string root) => ReadJson<BlocklistFile>(LibraryLayout.BlocklistFile(root))?.Blocked ?? [];

    public static void WriteBlocklist(string root, IEnumerable<BlockedEntry> entries)
    {
        Directory.CreateDirectory(LibraryLayout.DataDirectory(root));
        WriteJson(LibraryLayout.BlocklistFile(root), new BlocklistFile { Blocked = [.. entries.OrderBy(entry => entry.BlockedDate)] });
    }

    private sealed record BlocklistFile
    {
        public int Version { get; init; } = 1;

        public List<BlockedEntry> Blocked { get; init; } = [];
    }

    /// <summary>Every saved search of the library (a broken file is left out).</summary>
    public static IReadOnlyList<SavedSearch> ReadSearches(string root)
    {
        var directory = LibraryLayout.SearchesDirectory(root);
        if (!Directory.Exists(directory))
        {
            return [];
        }

        return [.. Directory.EnumerateFiles(directory, "*.json")
            .Select(ReadJson<SavedSearch>)
            .OfType<SavedSearch>()
            .OrderBy(search => search.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    public static void WriteSearch(string root, SavedSearch search)
    {
        Directory.CreateDirectory(LibraryLayout.SearchesDirectory(root));
        WriteJson(SearchFile(root, search.Id), search);
    }

    public static void DeleteSearch(string root, Guid id)
    {
        var path = SearchFile(root, id);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    public static string SearchFile(string root, Guid id) => Path.Combine(LibraryLayout.SearchesDirectory(root), id.ToString("N") + ".json");

    public static T? ReadJson<T>(string path)
        where T : class
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static void WriteJson<T>(string path, T value)
    {
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        File.WriteAllText(temporary, JsonSerializer.Serialize(value, Options) + "\n", new UTF8Encoding(false));
        File.Move(temporary, path, overwrite: true);
    }

    public static string ToJson<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? FromJson<T>(string json)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The data folder is hidden on Windows too (a dot hides it on macOS and on the NAS).</summary>
    private static void HideDataFolder(string root)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            var info = new DirectoryInfo(LibraryLayout.DataDirectory(root));
            info.Attributes |= FileAttributes.Hidden;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // only cosmetic
        }
    }
}
