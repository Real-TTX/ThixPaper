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

/// <summary>What adding files did.</summary>
public sealed record ImportResult(IReadOnlyList<DocumentRecord> Added, IReadOnlyList<string> Duplicates, IReadOnlyList<string> Failed);
