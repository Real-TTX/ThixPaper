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

    /// <summary>Tests answer instead of the save dialog of the system (null: cancelled).</summary>
    internal static Func<string, string?>? SaveAnswerForTests { get; set; }

    /// <summary>Where to save a file (the save dialog of the system); null when cancelled.</summary>
    public static async Task<string?> PickSaveAsync(Control owner, string title, string suggestedName, string typeName, string pattern)
    {
        if (SaveAnswerForTests is { } answer)
        {
            return answer(suggestedName);
        }

        if (TopLevel.GetTopLevel(owner)?.StorageProvider is not { CanSave: true } storage)
        {
            return null;
        }

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            FileTypeChoices = [new FilePickerFileType(typeName) { Patterns = [pattern] }],
        });
        return file?.TryGetLocalPath();
    }
}
