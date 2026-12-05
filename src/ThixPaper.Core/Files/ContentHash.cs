using System.Security.Cryptography;

namespace ThixPaper.Core.Files;

/// <summary>
/// The fingerprint of a file's content (SHA-256 of the whole file, 64 lowercase hex digits) – MatPaper's duplicate check, so a hash MatPaper answers
/// (<c>contentHash</c>) compares with one ThixPaper made. It also keys the shared cache (thumbnails, recognised text): a file moved or renamed keeps them.
/// </summary>
public static class ContentHash
{
    /// <summary>The hash of a file (an <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when it cannot be read).</summary>
    public static string Of(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1024 * 1024, FileOptions.SequentialScan);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    public static string Of(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    /// <summary>Whether a text is such a hash.</summary>
    public static bool IsHash(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitLower);
}
