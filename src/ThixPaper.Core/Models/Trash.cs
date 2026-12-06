namespace ThixPaper.Core.Models;

/// <summary>
/// A document in the trash of a library (<c>.thixpaper/trash/&lt;when&gt;/&lt;its path&gt;</c>, with its metadata file). Nothing is deleted for good until the
/// trash is emptied.
/// </summary>
public sealed record TrashEntry
{
    /// <summary>The key of the entry (the path inside the trash).</summary>
    public string Id { get; init; } = "";

    /// <summary>Where it was in the library (it goes back there).</summary>
    public string OriginalPath { get; init; } = "";

    public string FileName { get; init; } = "";

    /// <summary>The title of its metadata (else the file name).</summary>
    public string Title { get; init; } = "";

    public long Size { get; init; }

    public DateTimeOffset DeletedDate { get; init; }
}

/// <summary>What a scan found.</summary>
public sealed record ScanResult(int Added, int Changed, int Removed, int Failed, int Total)
{
    public static readonly ScanResult None = new(0, 0, 0, 0, 0);

    public bool HasChanges => Added + Changed + Removed > 0;
}

/// <summary>How far a long piece of work is.</summary>
public sealed record WorkProgress(int Done, int Total);

/// <summary>What adding files did (a file whose content is blocked is left out and named in <see cref="Blocked"/>).</summary>
public sealed record ImportResult(IReadOnlyList<DocumentRecord> Added, IReadOnlyList<string> Duplicates, IReadOnlyList<string> Failed, IReadOnlyList<string>? Blocked = null);

/// <summary>
/// A content that was deleted and blocked ("Löschen und sperren", like MatPaper's blocklist): the same file (by its SHA-256) is never taken in again – not by
/// adding, a watched folder or a scanner's file in <c>Eingang/</c> – until it is released.
/// </summary>
public sealed record BlockedEntry
{
    /// <summary>The id of the entry (MatPaper's id, or the hash in a folder library).</summary>
    public string Id { get; init; } = "";

    public string ContentHash { get; init; } = "";

    /// <summary>The title of the document when it was blocked.</summary>
    public string Name { get; init; } = "";

    public string? OriginalFileName { get; init; }

    public DateTimeOffset BlockedDate { get; init; }

    /// <summary>Who blocked it (the computer, or MatPaper's person).</summary>
    public string? BlockedBy { get; init; }
}
