using System.Text.RegularExpressions;
using ThixPaper.Core.Files;
using ThixPaper.Core.Models;
using ThixPaper.Core.Sources;

namespace ThixPaper.Core.Business;

/// <summary>What a person enters for a correspondent, type, tag or project. <see cref="OriginalName"/>: the name it had (null: a new one).</summary>
public sealed record CatalogInput
{
    public CatalogKind Kind { get; init; }

    public string? OriginalName { get; init; }

    public string Name { get; init; } = "";

    public string Color { get; init; } = "";

    public string MatchPattern { get; init; } = "";

    public string Notes { get; init; } = "";
}

/// <summary>
/// The correspondents, document types, tags and projects of the open library: what <c>catalog.json</c> lists plus every name a document uses. A rename or a
/// delete changes the metadata of every document with that name (and a document filed by the template moves with a new correspondent or type name).
/// </summary>
public static partial class CatalogService
{
    public static string KindName(CatalogKind kind) => kind switch
    {
        CatalogKind.Correspondent => "Korrespondent",
        CatalogKind.DocumentType => "Dokumenttyp",
        CatalogKind.Tag => "Tag",
        _ => "Projekt",
    };

    public static string KindPlural(CatalogKind kind) => kind switch
    {
        CatalogKind.Correspondent => "Korrespondenten",
        CatalogKind.DocumentType => "Dokumenttypen",
        CatalogKind.Tag => "Tags",
        _ => "Projekte",
    };

    /// <summary>Whether the lists can be changed here (not in a MatPaper library, not a read-only one).</summary>
    public static bool CanEdit => LibraryService.Session?.Source is { CanEditCatalog: true, CanWrite: true };

    /// <summary>Every entry of every kind.</summary>
    public static IReadOnlyList<CatalogEntry> List() =>
        [.. Enum.GetValues<CatalogKind>().SelectMany(List)];

    /// <summary>The entries of a kind, by name, with the number of documents.</summary>
    public static IReadOnlyList<CatalogEntry> List(CatalogKind kind)
    {
        var session = LibraryService.Session;
        if (session is null)
        {
            return [];
        }

        var inUse = session.Index.NamesInUse(kind);
        var entries = new Dictionary<string, CatalogEntry>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var entry in session.Catalog.ListOf(kind))
        {
            if (entry.Name.Trim().Length == 0 || entries.ContainsKey(entry.Name.Trim()))
            {
                continue;
            }

            entries[entry.Name.Trim()] = new CatalogEntry
            {
                Kind = kind,
                Name = entry.Name.Trim(),
                Color = entry.Color ?? "",
                MatchPattern = entry.Match ?? "",
                Notes = entry.Notes ?? "",
                DocumentCount = inUse.GetValueOrDefault(entry.Name.Trim()),
            };
        }

        foreach (var (name, count) in inUse)
        {
            entries.TryAdd(name, new CatalogEntry { Kind = kind, Name = name, DocumentCount = count });
        }

        return [.. entries.Values.OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    public static CatalogEntry? Find(CatalogKind kind, string name) =>
        List(kind).FirstOrDefault(entry => entry.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>Saves a new or changed entry; a new name of an existing one goes into every document that had the old one.</summary>
    public static async Task<CatalogEntry> SaveAsync(CatalogInput input, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        EnsureEditable(session);
        var name = input.Name.Trim();
        if (name.Length == 0)
        {
            throw new BusinessException("Gib einen Namen an.", nameof(CatalogInput.Name));
        }

        if (name.Length > 100)
        {
            throw new BusinessException("Der Name ist zu lang (höchstens 100 Zeichen).", nameof(CatalogInput.Name));
        }

        if (PathTemplate.SanitizeTokenValue(name).Trim().Length == 0)
        {
            throw new BusinessException("Der Name braucht Buchstaben oder Ziffern.", nameof(CatalogInput.Name));
        }

        var color = input.Color.Trim();
        if (color.Length > 0 && !HexColor().IsMatch(color))
        {
            throw new BusinessException("Die Farbe ist ein Wert wie #c0392b.", nameof(CatalogInput.Color));
        }

        var original = input.OriginalName?.Trim();
        var existing = List(input.Kind);
        if (original is not null && !existing.Any(entry => entry.Name.Equals(original, StringComparison.CurrentCultureIgnoreCase)))
        {
            throw new BusinessException($"„{original}“ gibt es nicht mehr.");
        }

        if (existing.Any(entry => entry.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase) &&
                                  !entry.Name.Equals(original ?? "", StringComparison.CurrentCultureIgnoreCase)))
        {
            throw new BusinessException($"„{name}“ gibt es schon.", nameof(CatalogInput.Name));
        }

        var catalog = await session.Source.LoadCatalogAsync(cancellationToken);
        var list = catalog.ListOf(input.Kind);
        list.RemoveAll(entry => entry.Name.Equals(original ?? name, StringComparison.CurrentCultureIgnoreCase));
        list.Add(new CatalogFileEntry
        {
            Name = name,
            Color = color.Length > 0 ? color.ToLowerInvariant() : null,
            Match = input.MatchPattern.Trim() is { Length: > 0 } match ? match : null,
            Notes = input.Notes.Trim() is { Length: > 0 } notes ? notes : null,
        });
        list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        await session.Source.SaveCatalogAsync(catalog, cancellationToken);
        session.SetCatalog(catalog);

        if (original is not null && original != name)
        {
            await RenameInDocumentsAsync(session, input.Kind, original, name, cancellationToken);
        }

        LibraryService.RaiseChanged();
        return Find(input.Kind, name)!;
    }

    /// <summary>Deletes an entry; the documents with it lose it (they stay).</summary>
    public static async Task DeleteAsync(CatalogKind kind, string name, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        EnsureEditable(session);
        AccessPolicy.EnsureDeleteAllowed();
        var catalog = await session.Source.LoadCatalogAsync(cancellationToken);
        catalog.ListOf(kind).RemoveAll(entry => entry.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase));
        await session.Source.SaveCatalogAsync(catalog, cancellationToken);
        session.SetCatalog(catalog);
        await RenameInDocumentsAsync(session, kind, name, null, cancellationToken);
        LibraryService.RaiseChanged();
    }

    private static async Task RenameInDocumentsAsync(LibrarySession session, CatalogKind kind, string from, string? to, CancellationToken cancellationToken)
    {
        foreach (var document in session.Index.WithName(kind, from))
        {
            var meta = kind switch
            {
                CatalogKind.Correspondent => document.Meta with { Correspondent = to },
                CatalogKind.DocumentType => document.Meta with { DocumentType = to },
                CatalogKind.Project => document.Meta with { Project = to },
                _ => document.Meta with
                {
                    Tags = [.. document.Meta.Tags.Select(tag => tag.Equals(from, StringComparison.CurrentCultureIgnoreCase) ? to : tag).OfType<string>()
                        .Distinct(StringComparer.CurrentCultureIgnoreCase)],
                },
            };
            await session.OneByOneAsync(() => session.Source.SaveMetaAsync(session.Index, document, meta, FilingMode.Automatic, cancellationToken), cancellationToken);
        }
    }

    private static void EnsureEditable(LibrarySession session)
    {
        session.EnsureWritable();
        if (!session.Source.CanEditCatalog)
        {
            throw new BusinessException("Korrespondenten, Typen, Tags und Projekte einer MatPaper-Bibliothek werden in MatPaper verwaltet.");
        }
    }

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    private static partial Regex HexColor();
}
