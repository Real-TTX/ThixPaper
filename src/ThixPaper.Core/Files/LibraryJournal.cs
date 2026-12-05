using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ThixPaper.Core.Files;

/// <summary>What a computer changed in a library.</summary>
public enum JournalChange
{
    /// <summary>The metadata of a document (its .matpaper.json).</summary>
    Document,

    /// <summary>A document came into the library.</summary>
    Added,

    /// <summary>A document moved or was renamed (<see cref="JournalEntry.From"/> → <see cref="JournalEntry.Path"/>), with its metadata file.</summary>
    Moved,

    /// <summary>A document went into the trash.</summary>
    Trashed,

    /// <summary>A document came back from the trash.</summary>
    Restored,

    /// <summary>The catalog (correspondents, types, tags, projects) changed.</summary>
    Catalog,

    /// <summary>A saved search changed (<see cref="JournalEntry.Path"/> = its id).</summary>
    Search,
}

/// <summary>One line of a journal.</summary>
public sealed record JournalEntry
{
    [JsonPropertyName("t")]
    public DateTimeOffset Time { get; init; }

    [JsonPropertyName("c")]
    [JsonConverter(typeof(JsonStringEnumConverter<JournalChange>))]
    public JournalChange Change { get; init; }

    [JsonPropertyName("p")]
    public string Path { get; init; } = "";

    [JsonPropertyName("f")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? From { get; init; }

    /// <summary>The computer that wrote the line (its name, for people who read the file).</summary>
    [JsonPropertyName("d")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Device { get; init; }
}

/// <summary>
/// The journals of a library (<c>.thixpaper/journal/&lt;device&gt;.jsonl</c>): every computer appends one line per change to its OWN file, so no two computers
/// ever write the same file (a share has no locks one can trust). The others read the lines they have not read yet and look at those documents again – that is
/// how a change on one computer shows on every other one within seconds, without scanning the whole NAS. The files are the truth; the journal only says where to look.
/// </summary>
public static class LibraryJournal
{
    private static readonly JsonSerializerOptions Options = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly Lock WriteLock = new();

    /// <summary>The journal of this computer in a library.</summary>
    public static string FileOf(string root, Guid deviceId) => Path.Combine(LibraryLayout.JournalDirectory(root), deviceId.ToString("N") + ".jsonl");

    /// <summary>Appends changes to the journal of this computer.</summary>
    public static void Append(string root, Guid deviceId, IEnumerable<JournalEntry> entries)
    {
        var text = new StringBuilder();
        foreach (var entry in entries)
        {
            text.Append(JsonSerializer.Serialize(entry, Options)).Append('\n');
        }

        if (text.Length == 0)
        {
            return;
        }

        lock (WriteLock)
        {
            Directory.CreateDirectory(LibraryLayout.JournalDirectory(root));
            File.AppendAllText(FileOf(root, deviceId), text.ToString(), new UTF8Encoding(false));
        }
    }

    /// <summary>
    /// The lines of the other computers' journals after the offsets this computer has read (per file name: bytes), and the new offsets. Only whole lines are
    /// read: a line another computer is writing right now is read next time.
    /// </summary>
    public static (IReadOnlyList<JournalEntry> Entries, IReadOnlyDictionary<string, long> Offsets) ReadNew(string root, Guid deviceId, IReadOnlyDictionary<string, long> offsets)
    {
        var entries = new List<JournalEntry>();
        var newOffsets = new Dictionary<string, long>(offsets, StringComparer.OrdinalIgnoreCase);
        var directory = LibraryLayout.JournalDirectory(root);
        if (!Directory.Exists(directory))
        {
            return (entries, newOffsets);
        }

        var own = deviceId.ToString("N") + ".jsonl";
        foreach (var file in Directory.EnumerateFiles(directory, "*.jsonl"))
        {
            var name = Path.GetFileName(file);
            if (name.Equals(own, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var offset = offsets.TryGetValue(name, out var known) ? known : 0;
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (stream.Length < offset)
                {
                    offset = 0; // the file was replaced: read it again
                }

                if (stream.Length == offset)
                {
                    continue;
                }

                stream.Position = offset;
                var buffer = new byte[stream.Length - offset];
                stream.ReadExactly(buffer);
                var end = Array.LastIndexOf(buffer, (byte)'\n');
                if (end < 0)
                {
                    continue;
                }

                foreach (var line in Encoding.UTF8.GetString(buffer, 0, end).Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    try
                    {
                        if (JsonSerializer.Deserialize<JournalEntry>(line, Options) is { } entry)
                        {
                            entries.Add(entry);
                        }
                    }
                    catch (JsonException)
                    {
                        // a broken line is skipped
                    }
                }

                newOffsets[name] = offset + end + 1;
            }
            catch (IOException)
            {
                // the share is away for a moment: next time
            }
        }

        entries.Sort((a, b) => a.Time.CompareTo(b.Time));
        return (entries, newOffsets);
    }
}
