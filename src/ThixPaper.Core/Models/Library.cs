namespace ThixPaper.Core.Models;

/// <summary>Where the documents of a library live.</summary>
public enum LibraryKind
{
    /// <summary>A folder of this computer, an external drive or a share the system has mounted already (<c>\\nas\dokumente</c>, <c>/Volumes/Dokumente</c>).</summary>
    Folder = 0,

    /// <summary>A share of a NAS over SMB with its own sign-in: ThixPaper connects it itself (Windows: a network connection, macOS: a mount).</summary>
    NetworkShare = 1,

    /// <summary>A MatPaper server: the documents stay there, ThixPaper reads and changes them through MatPaper's API (<c>/api/v1</c>, a personal key).</summary>
    MatPaper = 2,
}

/// <summary>
/// A document library: a place where documents live as plain files in folders with human readable names
/// (<c>Stadtwerke/2025/Rechnung/2025-03-14 Stromabrechnung.pdf</c>), each with its metadata beside it (<c>….pdf.matpaper.json</c>, the format of MatPaper),
/// and the library's own data in <c>.thixpaper/</c> (see docs/FORMAT.md). Every computer that opens the same place sees the same library; the definition
/// travels through the ThixCloud (without the password or key, which stays protected on each computer).
/// </summary>
public sealed record Library
{
    /// <summary>MatPaper's default: the same paths in both programs.</summary>
    public const string DefaultPathTemplate = "{Correspondent}/{Year}/{DocumentType}/{Date} {Title}{Ext}";

    public Guid Id { get; init; } = Guid.NewGuid();

    public string Name { get; init; } = "";

    public LibraryKind Kind { get; init; }

    /// <summary><see cref="LibraryKind.Folder"/>: the folder (absolute path or UNC path).</summary>
    public string FolderPath { get; init; } = "";

    /// <summary><see cref="LibraryKind.NetworkShare"/>: the share as <c>\\server\share\path</c> or <c>smb://server/share/path</c>.</summary>
    public string ShareAddress { get; init; } = "";

    /// <summary><see cref="LibraryKind.NetworkShare"/>: the user name of the share (empty: as guest or with the sign-in of the system).</summary>
    public string UserName { get; init; } = "";

    /// <summary><see cref="LibraryKind.MatPaper"/>: the address of the MatPaper server.</summary>
    public string ServerUrl { get; init; } = "";

    /// <summary><see cref="LibraryKind.MatPaper"/>: the account the key belongs to (shown, not secret).</summary>
    public string AccountName { get; init; } = "";

    /// <summary>A password or an API key is kept for it on this computer (never in the cloud).</summary>
    public bool HasSecret { get; init; }

    /// <summary>Where a filed document goes (folder libraries): tokens <c>{Correspondent} {Year} {Month} {DocumentType} {Date} {Title} {Ext} {Asn}</c>.</summary>
    public string PathTemplate { get; init; } = DefaultPathTemplate;

    public DateTimeOffset CreateDate { get; init; }

    public DateTimeOffset UpdateDate { get; init; }

    /// <summary>The place in words (the folder, the share, the server).</summary>
    public string Address => Kind switch
    {
        LibraryKind.Folder => FolderPath,
        LibraryKind.NetworkShare => ShareAddress,
        _ => ServerUrl,
    };
}

/// <summary>A library as the list of libraries shows it: the definition and what this computer knows about it now.</summary>
public sealed record LibrarySummary(Library Library, int DocumentCount, DateTimeOffset? LastScan, bool IsCurrent);
