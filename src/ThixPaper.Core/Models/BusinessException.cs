namespace ThixPaper.Core.Models;

/// <summary>
/// A rule of the business layer was not met (validation, permission, state). The message is German and meant for the
/// user; <see cref="Field"/> names the input it belongs to, so the UI can show it right there. <see cref="Errors"/> holds several fields at once
/// (MatPaper checks a whole form and names every field that is wrong); <see cref="Field"/> is then the first of them.
/// </summary>
public sealed class BusinessException(string message, string? field = null) : Exception(message)
{
    public string? Field { get; } = field;

    /// <summary>Every field with its message (empty: only <see cref="Field"/>).</summary>
    public IReadOnlyDictionary<string, string> Errors { get; init; } = new Dictionary<string, string>();
}
