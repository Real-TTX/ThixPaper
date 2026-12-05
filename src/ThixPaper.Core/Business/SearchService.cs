using ThixPaper.Core.Infrastructure;
using ThixPaper.Core.Models;

namespace ThixPaper.Core.Business;

/// <summary>The saved searches of the open library (in the sidebar): a name and a filter, kept in the library so every computer has them.</summary>
public static class SearchService
{
    public static IReadOnlyList<SavedSearch> List() => LibraryService.Session?.Searches ?? [];

    public static SavedSearch? Find(Guid id) => List().FirstOrDefault(search => search.Id == id);

    public static async Task<SavedSearch> SaveAsync(SavedSearch search, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        if (session.Source.Root is not null)
        {
            session.EnsureWritable(); // a MatPaper library keeps its searches on this computer
        }

        var name = search.Name.Trim();
        if (name.Length == 0)
        {
            throw new BusinessException("Gib der Suche einen Namen.", nameof(SavedSearch.Name));
        }

        if (name.Length > 80)
        {
            throw new BusinessException("Der Name ist zu lang (höchstens 80 Zeichen).", nameof(SavedSearch.Name));
        }

        if (List().Any(other => other.Id != search.Id && other.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)))
        {
            throw new BusinessException($"Eine Suche „{name}“ gibt es schon.", nameof(SavedSearch.Name));
        }

        var saved = search with { Name = name, UpdateDate = AppClock.Now };
        await session.Source.SaveSearchAsync(saved, cancellationToken);
        session.SetSearches([.. List().Where(other => other.Id != saved.Id).Append(saved).OrderBy(other => other.Name, StringComparer.CurrentCultureIgnoreCase)]);
        LibraryService.RaiseChanged();
        return saved;
    }

    public static async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        if (session.Source.Root is not null)
        {
            session.EnsureWritable();
        }

        await session.Source.DeleteSearchAsync(id, cancellationToken);
        session.SetSearches([.. List().Where(search => search.Id != id)]);
        LibraryService.RaiseChanged();
    }
}
