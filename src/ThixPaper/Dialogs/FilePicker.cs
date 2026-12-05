using Avalonia.Controls;
using Avalonia.Platform.Storage;
using ThixPaper.Core.Files;

namespace ThixPaper.Dialogs;

/// <summary>The file dialog of the system (Explorer, Finder) for documents to add.</summary>
internal static class FilePicker
{
    /// <summary>Tests answer instead of the dialog of the system (empty: cancelled).</summary>
    internal static Func<string, IReadOnlyList<string>>? AnswerForTests { get; set; }

    public static async Task<IReadOnlyList<string>> PickDocumentsAsync(Control owner, string title)
    {
        if (AnswerForTests is { } answer)
        {
            return answer(title);
        }

        if (TopLevel.GetTopLevel(owner)?.StorageProvider is not { CanOpen: true } storage)
        {
            return [];
        }

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType("Dokumente") { Patterns = DocumentFormats.Patterns.ToList() },
                new FilePickerFileType("PDF") { Patterns = ["*.pdf"] },
            ],
        });
        return [.. files.Select(file => file.TryGetLocalPath()).OfType<string>()];
    }
}
