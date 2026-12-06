namespace ThixPaper.Core.Platform;

/// <summary>Why a place of documents cannot be used.</summary>
public enum StorageErrorKind
{
    Unknown = 0,

    /// <summary>The server, the share or the folder cannot be reached (offline, wrong address).</summary>
    Unreachable = 1,

    /// <summary>The user name or the password is wrong.</summary>
    Authentication = 2,

    /// <summary>Signed in, but not allowed to read or write there.</summary>
    AccessDenied = 3,
}

/// <summary>A place of documents (a folder, a share, a MatPaper server) cannot be used; the message is German and meant for the user.</summary>
public sealed class StorageException(StorageErrorKind kind, string message, Exception? inner = null) : Exception(message, inner)
{
    public StorageErrorKind Kind { get; } = kind;

    /// <summary>The field a server's refusal names (MatPaper's <c>{"errors": {"name": …}}</c>); null when none.</summary>
    public string? Field { get; init; }

    /// <summary>The HTTP status of a server's refusal (409: in use or not allowed in this state); 0 when there was no answer.</summary>
    public int Status { get; init; }
}
