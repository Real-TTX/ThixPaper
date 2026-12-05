using MatCloud.Contract;
using ThixPaper.Core.Business;
using ThixPaper.Core.Documents;
using ThixPaper.Core.Infrastructure;
using ThixPaper.Core.Models;
using ThixPaper.Core.Platform;
using ThixPaper.Core.Sources;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace ThixPaper.Tests;

/// <summary>
/// Every test gets its own data folder (one per "computer"), no libraries, a token store in memory and no machine policies. Nothing a test does touches the real
/// data, settings, Keychain or registry, and no file is opened, shown or moved to the trash by the system.
/// </summary>
internal sealed class TestData : IDisposable
{
    public TestData()
    {
        Folder = Path.Combine(Path.GetTempPath(), "thixpaper-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Folder);
        Database.Close();
        TokenStore.UseMemoryForTests(true);
        CloudHandoff.Folder = Path.Combine(Folder, "handoff"); // never the sign-in a real ThixLauncher left
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        CloudClient.HandlerForTests = null;
        MatPaperClient.HandlerForTests = null;
        TextRecognition.IsDisabledForTests = true;
        FileSystemActions.ForTests = (action, path) => Actions.Add((action, path));
        CloudSyncService.ResetForTests();
        UseComputer("anna-pc");
    }

    public string Folder { get; }

    /// <summary>What the system would have done (open, reveal, trash) with which path.</summary>
    public List<(string Action, string Path)> Actions { get; } = [];

    /// <summary>
    /// Switches to another computer: its own data folder (settings, device id, the list of libraries, the indexes), the open library closed. Libraries in
    /// <see cref="Folder"/> stay where they are – as a NAS would.
    /// </summary>
    public void UseComputer(string name)
    {
        Database.Close();
        AppPaths.UseDirectoryForTests(Path.Combine(Folder, "computers", name));
        SettingsStore.Reset();
        SettingsService.Update(settings => settings with { WatchIntervalSeconds = 3600, ScanOnStart = false });
    }

    /// <summary>The sample library (made-up letters as PDFs, filed and in the inbox) in a folder of the test.</summary>
    public string Samples(string name = "Bibliothek")
    {
        var folder = Path.Combine(Folder, name);
        SampleDocuments.Create(folder);
        return folder;
    }

    /// <summary>Creates a folder library on <paramref name="folder"/> on this computer, opens it and reads it.</summary>
    public static async Task<Library> OpenFolderAsync(string folder, string name = "Familienablage")
    {
        var library = LibraryService.Save(new LibraryInput { Name = name, Kind = LibraryKind.Folder, FolderPath = folder });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();

        // the background reader done: every test starts from the same state (the scans of the inbox with the suggestions of their text)
        await TextService.WaitForAllAsync(CancellationToken.None);
        await Task.Delay(100);
        return library;
    }

    /// <summary>
    /// The document of a title or a file name (with or without its extension) in the open library – a scan of the inbox may have got the title its text
    /// suggests meanwhile (TextService runs in the background), its file name stays.
    /// </summary>
    public static DocumentRecord Document(string title) =>
        DocumentService.Query(new DocumentQuery { PageSize = 1000 }).Items.Single(document =>
            document.FileName == title || Path.GetFileNameWithoutExtension(document.FileName) == title || (document.DisplayTitle == title && !document.FileName.StartsWith("Scan", StringComparison.Ordinal)));

    public string MakeTree(string name, IReadOnlyDictionary<string, string> files)
    {
        var root = Path.Combine(Folder, name);
        Directory.CreateDirectory(root);
        foreach (var (file, content) in files)
        {
            var path = Path.Combine(root, file.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }

        return root;
    }

    public void Dispose()
    {
        CloudSyncService.Stop();
        Database.Close();
        CloudClient.HandlerForTests = null;
        MatPaperClient.HandlerForTests = null;
        TextRecognition.IsDisabledForTests = false;
        FileSystemActions.ForTests = null;
        AccessPolicy.UsePolicyReaderForTests(null);
        TokenStore.UseMemoryForTests(false);
        CloudHandoff.Folder = CloudHandoff.DefaultFolder();
        SettingsStore.Reset();
        AppPaths.UseDirectoryForTests(null);
        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
