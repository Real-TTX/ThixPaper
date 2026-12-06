namespace ThixPaper.Core.Models;

/// <summary>
/// What a person knows about a document – the same fields MatPaper keeps (its <c>.matpaper.json</c>). Correspondent, type, project and tags are NAMES, so the
/// metadata means the same in any library and any MatPaper.
/// </summary>
public sealed record DocumentMeta
{
    public static readonly DocumentMeta Empty = new();

    /// <summary>The document's own id (MatPaper's token), made once and kept through every move.</summary>
    public Guid? Token { get; init; }

    public string Title { get; init; } = "";

    /// <summary>The date of the document (the invoice date, the letter's date); null: the day it was added counts.</summary>
    public DateOnly? Date { get; init; }

    public string? Correspondent { get; init; }

    public string? DocumentType { get; init; }

    public string? Project { get; init; }

    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>Someone took the document over (it is no longer waiting in the inbox).</summary>
    public bool Reviewed { get; init; }

    public string? OriginalFileName { get; init; }

    /// <summary>The number of the paper original (archive serial number).</summary>
    public long? ArchiveSerialNumber { get; init; }

    public string? InvoiceNumber { get; init; }

    public decimal? NetAmount { get; init; }

    public decimal? TaxAmount { get; init; }

    public decimal? GrossAmount { get; init; }

    /// <summary>A three-letter code (<c>EUR</c>).</summary>
    public string? Currency { get; init; }

    public DateOnly? DueDate { get; init; }

    /// <summary>An e-invoice (XRechnung, ZUGFeRD): its amounts are the supplier's own.</summary>
    public bool IsEInvoice { get; init; }

    public bool HasAmount => GrossAmount is not null || NetAmount is not null;

    public bool Equivalent(DocumentMeta other) =>
        Token == other.Token && Title == other.Title && Date == other.Date && Correspondent == other.Correspondent && DocumentType == other.DocumentType &&
        Project == other.Project && Tags.SequenceEqual(other.Tags) && Reviewed == other.Reviewed && OriginalFileName == other.OriginalFileName &&
        ArchiveSerialNumber == other.ArchiveSerialNumber && InvoiceNumber == other.InvoiceNumber && NetAmount == other.NetAmount && TaxAmount == other.TaxAmount &&
        GrossAmount == other.GrossAmount && Currency == other.Currency && DueDate == other.DueDate && IsEInvoice == other.IsEInvoice;
}

/// <summary>A document as the index of this computer knows it.</summary>
public sealed record DocumentRecord
{
    public long Id { get; init; }

    /// <summary>Its path in the library (<c>Stadtwerke/2025/Rechnung/2025-03-14 Strom.pdf</c>); in a MatPaper library <c>matpaper/&lt;id&gt;/&lt;file name&gt;</c>.</summary>
    public string Path { get; init; } = "";

    /// <summary>MatPaper: the id of the document on the server (empty in a folder library).</summary>
    public string RemoteId { get; init; } = "";

    public string FileName => System.IO.Path.GetFileName(Path);

    public long Size { get; init; }

    /// <summary>The time of the file (folder) or of the last change on the server (MatPaper), Unix milliseconds.</summary>
    public long FileModified { get; init; }

    /// <summary>The time of the metadata file the index read (0: none).</summary>
    public long SidecarModified { get; init; }

    public string ContentType { get; init; } = "";

    public int PageCount { get; init; }

    /// <summary>SHA-256 of the file (hex), MatPaper's duplicate check; empty until it is known.</summary>
    public string ContentHash { get; init; } = "";

    public DateTimeOffset AddedDate { get; init; }

    public DocumentMeta Meta { get; init; } = DocumentMeta.Empty;

    /// <summary>The recognised text is in the index (else it is read in the background).</summary>
    public bool HasText { get; init; }

    /// <summary>MatPaper: the lists of its browser the document is in (<see cref="DocumentViews.None"/>: as <see cref="DocumentMeta.Reviewed"/> says).</summary>
    public DocumentViews Views { get; init; }

    /// <summary>MatPaper: what it tells beyond the metadata (processing, storage location, owner, rights, e-invoice facts); null in a folder library.</summary>
    public RemoteFacts? Remote { get; init; }

    /// <summary>Waved away in MatPaper's inbox: never shown as filed.</summary>
    public bool IsIgnored => Views.HasFlag(DocumentViews.Ignored);

    /// <summary>The person may change it (always in a folder library; MatPaper's <c>canEdit</c>).</summary>
    public bool CanEdit => Remote?.CanEdit != false;

    /// <summary>The person may delete, block, restore and share it (always in a folder library; MatPaper's <c>isOwner</c>: owner or administrator).</summary>
    public bool IsOwner => Remote?.IsOwner != false;

    /// <summary>The date that counts: the document's date, else the day it was added.</summary>
    public DateOnly EffectiveDate => Meta.Date ?? DateOnly.FromDateTime(AddedDate.LocalDateTime);

    public string DisplayTitle => Meta.Title.Length > 0 ? Meta.Title : System.IO.Path.GetFileNameWithoutExtension(Path);

    public bool IsPdf => ContentType == "application/pdf";

    public bool IsImage => ContentType.StartsWith("image/", StringComparison.Ordinal);
}

/// <summary>The four kinds of names documents are sorted by.</summary>
public enum CatalogKind
{
    Correspondent = 0,
    DocumentType = 1,
    Tag = 2,
    Project = 3,
}

/// <summary>
/// A correspondent, document type, tag or project of a library (<c>.thixpaper/catalog.json</c>). Documents name them; a name used by a document that the
/// catalog does not list yet is listed too.
/// </summary>
public sealed record CatalogEntry
{
    public CatalogKind Kind { get; init; }

    public string Name { get; init; } = "";

    /// <summary>A colour (<c>#c0392b</c>) of a tag or project; empty: the accent.</summary>
    public string Color { get; init; } = "";

    /// <summary>Correspondents (and types): words of the text that point to it, comma separated (<c>Stadtwerke, SWM</c>); empty: its name.</summary>
    public string MatchPattern { get; init; } = "";

    public string Notes { get; init; } = "";

    /// <summary>The number of documents with it (from the index).</summary>
    public int DocumentCount { get; init; }

    /// <summary>MatPaper: a correspondent's e-mail address.</summary>
    public string Email { get; init; } = "";

    /// <summary>MatPaper: a correspondent's phone number.</summary>
    public string Phone { get; init; } = "";

    /// <summary>MatPaper: a correspondent's postal address.</summary>
    public string Address { get; init; } = "";

    /// <summary>MatPaper: a project of the common area (everybody sees it).</summary>
    public bool IsCommon { get; init; }

    /// <summary>MatPaper: whose project it is (the display name).</summary>
    public string? Owner { get; init; }

    /// <summary>The person may rename and delete it (MatPaper: a project only its owner or an administrator).</summary>
    public bool CanEdit { get; init; } = true;
}

/// <summary>Which documents a view shows.</summary>
public enum DocumentScope
{
    All = 0,

    /// <summary>Waiting in the inbox (not reviewed).</summary>
    Inbox = 1,

    /// <summary>Added within the last 30 days.</summary>
    Recent = 2,

    /// <summary>With an invoice amount.</summary>
    WithAmount = 3,

    /// <summary>Waved away in MatPaper's inbox ("Ignoriert").</summary>
    Ignored = 4,
}

public enum DocumentSort
{
    /// <summary>Newest added first.</summary>
    Added = 0,
    Newest = 1,
    Oldest = 2,
    Title = 3,
    Correspondent = 4,
    Amount = 5,
}

/// <summary>A filter of the document list (the toolbar, a saved search, the sidebar).</summary>
public sealed record DocumentFilter
{
    public string Text { get; init; } = "";

    public string? Correspondent { get; init; }

    public string? DocumentType { get; init; }

    public string? Project { get; init; }

    public IReadOnlyList<string> Tags { get; init; } = [];

    public DateOnly? From { get; init; }

    public DateOnly? To { get; init; }

    public bool IsEmpty => Text.Length == 0 && Correspondent is null && DocumentType is null && Project is null && Tags.Count == 0 && From is null && To is null;
}

public sealed record DocumentQuery
{
    public DocumentScope Scope { get; init; }

    public DocumentFilter Filter { get; init; } = new();

    public DocumentSort Sort { get; init; }

    public int Page { get; init; } = 1;

    public int PageSize { get; init; } = 60;
}

public sealed record DocumentResults(IReadOnlyList<DocumentRecord> Items, int Total, int Page, int PageSize)
{
    public int PageCount => Math.Max(1, (Total + PageSize - 1) / PageSize);
}

/// <summary>A saved search of a library (<c>.thixpaper/searches/&lt;id&gt;.json</c>): a name and a filter, shown in the sidebar.</summary>
public sealed record SavedSearch
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public string Name { get; init; } = "";

    public DocumentScope Scope { get; init; }

    public DocumentFilter Filter { get; init; } = new();

    public DateTimeOffset UpdateDate { get; init; }
}

/// <summary>Sums of the amounts of a list (one row per currency).</summary>
public sealed record AmountTotal(string Currency, int Count, decimal Gross);

/// <summary>What the analysis of a new document suggests (the person confirms it in the inbox).</summary>
public sealed record DocumentSuggestion
{
    public string? Title { get; init; }

    public DateOnly? Date { get; init; }

    public string? Correspondent { get; init; }

    public string? DocumentType { get; init; }

    public decimal? GrossAmount { get; init; }

    public string? Currency { get; init; }

    public string? InvoiceNumber { get; init; }
}
