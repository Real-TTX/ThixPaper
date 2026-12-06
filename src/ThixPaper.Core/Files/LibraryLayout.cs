namespace ThixPaper.Core.Files;

/// <summary>
/// Where a library keeps what is not a document (docs/FORMAT.md). Everything sits in one hidden folder at the top of the library, readable with any editor:
/// <code>
/// .thixpaper/library.json              the library: id, name, created, format version
/// .thixpaper/catalog.json              correspondents, document types, tags, projects (names, colours, words that point to them)
/// .thixpaper/searches/&lt;id&gt;.json      a saved search (name and filter)
/// .thixpaper/journal/&lt;device&gt;.jsonl  what each computer changed (one line per change; each computer writes only its own file)
/// .thixpaper/cache/&lt;xx&gt;/&lt;hash&gt;.*     thumbnails (.png) and recognised text (.txt) by the content of the file, shared by every computer
/// .thixpaper/trash/&lt;date&gt;/…           deleted documents (with their metadata), until the trash is emptied
/// </code>
/// The metadata of each document lives beside it (<c>Rechnung.pdf.matpaper.json</c>). New documents wait in <c>Eingang/</c> until someone files them.
/// </summary>
public static class LibraryLayout
{
    /// <summary>The hidden folder of the library's own data (MatPaper and every scan skip folders that start with a dot).</summary>
    public const string DataFolder = ".thixpaper";

    /// <summary>Where new documents wait until they are filed (the inbox), at the top of the library.</summary>
    public const string InboxFolder = "Eingang";

    public const int FormatVersion = 1;

    public static string DataDirectory(string root) => Path.Combine(root, DataFolder);

    public static string ManifestFile(string root) => Path.Combine(root, DataFolder, "library.json");

    public static string CatalogFile(string root) => Path.Combine(root, DataFolder, "catalog.json");

    public static string SearchesDirectory(string root) => Path.Combine(root, DataFolder, "searches");

    public static string JournalDirectory(string root) => Path.Combine(root, DataFolder, "journal");

    public static string CacheDirectory(string root) => Path.Combine(root, DataFolder, "cache");

    public static string TrashDirectory(string root) => Path.Combine(root, DataFolder, "trash");

    /// <summary>The blocked contents of the library (<c>.thixpaper/blocklist.json</c>), the same for every computer.</summary>
    public static string BlocklistFile(string root) => Path.Combine(root, DataFolder, "blocklist.json");

    /// <summary>A path of the library (<c>a/b/c.pdf</c>) on this computer.</summary>
    public static string ToLocal(string root, string libraryPath) =>
        libraryPath.Length == 0 ? root : Path.Combine(root, libraryPath.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>A path on this computer as a path of the library (<c>/</c>, relative to the top).</summary>
    public static string ToLibrary(string root, string localPath) =>
        Path.GetRelativePath(root, localPath).Replace(Path.DirectorySeparatorChar, '/').Replace('\\', '/') is var relative && relative == "." ? "" : relative;

    /// <summary>The folder a file lies in (<c>a/b/c.pdf</c> → <c>a/b</c>).</summary>
    public static string ParentOf(string libraryPath)
    {
        var slash = libraryPath.LastIndexOf('/');
        return slash < 0 ? "" : libraryPath[..slash];
    }

    public static string Join(string folder, string name) => folder.Length == 0 ? name : $"{folder}/{name}";

    /// <summary>A path in the inbox folder.</summary>
    public static bool IsInInbox(string libraryPath) => libraryPath.StartsWith(InboxFolder + "/", StringComparison.OrdinalIgnoreCase);
}
