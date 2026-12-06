namespace ThixPaper.Core.Models;

/// <summary>
/// The lists of MatPaper's browser a document of a MatPaper library is in (<c>view=web</c>). <see cref="None"/>: the index decides by
/// <see cref="DocumentMeta.Reviewed"/> alone (a folder library, an older MatPaper).
/// </summary>
[Flags]
public enum DocumentViews
{
    None = 0,

    /// <summary>The document list (confirmed or waiting in the inbox, not ignored).</summary>
    Archive = 1,

    /// <summary>The inbox of the person (own documents and those of the common area that wait).</summary>
    Inbox = 2,

    /// <summary>Waved away in the inbox: shown only under "Ignoriert", never as filed.</summary>
    Ignored = 4,
}

/// <summary>Where MatPaper is with the text recognition of a document.</summary>
public enum DocumentProcessing
{
    Done = 0,

    /// <summary>Waiting for its turn.</summary>
    Queued = 1,

    /// <summary>Being read right now.</summary>
    Running = 2,

    /// <summary>A file a storage search found and nobody started yet ("Texterkennung starten").</summary>
    Deferred = 3,

    Failed = 4,
}

/// <summary>What MatPaper tells about a document beyond its metadata (the index keeps it with the document; a folder library has none).</summary>
public sealed record RemoteFacts
{
    public DocumentProcessing Processing { get; init; }

    public long? StorageLocationId { get; init; }

    /// <summary>Where it is filed (or meant to be filed while it waits in the inbox).</summary>
    public string? StorageLocation { get; init; }

    /// <summary>Whose it is (the display name).</summary>
    public string? Owner { get; init; }

    /// <summary>It lies in the common area: everybody sees and edits it.</summary>
    public bool IsCommon { get; init; }

    /// <summary>The person may change it (the rule of MatPaper's document page).</summary>
    public bool CanEdit { get; init; } = true;

    /// <summary>The person is its owner or an administrator: deleting, blocking, restoring and public links.</summary>
    public bool IsOwner { get; init; } = true;

    /// <summary>The original XML of an imported XRechnung can be fetched.</summary>
    public bool HasXml { get; init; }

    public string? SellerVatId { get; init; }

    public string? SellerIban { get; init; }

    public string? BuyerName { get; init; }

    public string? BuyerReference { get; init; }

    /// <summary>The text is still being read: the document cannot be taken over yet.</summary>
    public bool IsBeingRead => Processing is DocumentProcessing.Queued or DocumentProcessing.Running;

    public bool HasInvoiceFacts => SellerVatId is not null || SellerIban is not null || BuyerName is not null || BuyerReference is not null;
}

/// <summary>A place a library files into (MatPaper's storage locations: <c>local</c>, <c>smb</c>, <c>cloud</c>).</summary>
public sealed record StorageLocation(long Id, string Name, bool IsDefault, string Kind);

/// <summary>
/// What the library itself proposes for a document of its inbox (MatPaper's <c>/suggestions</c>): names for a correspondent that does not exist yet, the first
/// existing correspondent the text names, the archive number on a label of the first page.
/// </summary>
public sealed record InboxProposals(IReadOnlyList<string> NewCorrespondents, string? ExistingCorrespondent, long? ArchiveSerialNumber)
{
    public static readonly InboxProposals None = new([], null, null);
}

/// <summary>A public link of a document: anybody with <see cref="Url"/> sees and downloads it, until <see cref="Expires"/> (null: for good).</summary>
public sealed record ShareLink(string Id, string Url, DateTimeOffset? Expires, DateTimeOffset Created)
{
    public bool IsExpired(DateTimeOffset now) => Expires is { } expires && expires <= now;
}

/// <summary>The next free archive number and how it is written on a label (<c>ASN 00118</c>).</summary>
public sealed record ArchiveNumber(long Number, string Text);
