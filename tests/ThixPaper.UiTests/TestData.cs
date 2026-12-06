using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using MatCloud.Contract;
using ThixPaper.Core.Business;
using ThixPaper.Core.Infrastructure;
using ThixPaper.Core.Models;
using ThixPaper.Dialogs;

[assembly: CollectionBehavior(DisableTestParallelization = true)]
[assembly: AvaloniaTestApplication(typeof(ThixPaper.UiTests.TestApp))]

namespace ThixPaper.UiTests;

/// <summary>The app of the tests: ThixPaper's App (theme, resources) headless with Skia, so the pages render real pixels.</summary>
public static class TestApp
{
    /// <summary>What the dispatcher of a test threw late (it is handled, so it never leaves a dead synchronization context for the next test).</summary>
    public static List<Exception> LateErrors { get; } = [];

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
        .AfterPlatformServicesSetup(_ => SynchronizationContext.SetSynchronizationContext(null))
        .AfterSetup(_ => Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            lock (LateErrors)
            {
                LateErrors.Add(e.Exception);
            }

            e.Handled = true;
        });
}

/// <summary>
/// Every test gets its own data folder, no libraries, a token store in memory, no machine policies and nothing running. Nothing a test does touches the real data,
/// settings, Keychain or registry, and no browser, folder dialog or folder is opened by the system.
/// </summary>
internal sealed class TestData : IDisposable
{
    public TestData()
    {
        Folder = Path.Combine(Path.GetTempPath(), "thixpaper-uitests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Folder);
        Database.Close();
        AppPaths.UseDirectoryForTests(Path.Combine(Folder, "data"));
        SettingsStore.Reset();
        SettingsService.Update(settings => settings with { WatchIntervalSeconds = 3600, ScanOnStart = false });
        TokenStore.UseMemoryForTests(true);
        CloudHandoff.Folder = Path.Combine(Folder, "handoff");
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        Core.Sources.MatPaperClient.HandlerForTests = null;
        LibraryService.SignInPollInterval = TimeSpan.Zero;
        Core.Documents.TextRecognition.IsDisabledForTests = true;
        AutostartService.UseInMemoryEntry(false);
        CloudClient.HandlerForTests = null;
        CloudSyncService.ResetForTests();
        Ui.OpenExternalForTests = Opened.Add;
        FolderPicker.AnswerForTests = _ => PickedFolder;
        FilePicker.AnswerForTests = _ => PickedFiles;
    }

    public string Folder { get; }

    /// <summary>What would have been opened in the browser or file manager.</summary>
    public List<string> Opened { get; } = [];

    /// <summary>What the folder dialog answers (null: cancelled).</summary>
    public string? PickedFolder { get; set; }

    /// <summary>What the file dialog answers (empty: cancelled).</summary>
    public IReadOnlyList<string> PickedFiles { get; set; } = [];

    /// <summary>The sample letters as the open library "Familienablage" (texts read).</summary>
    public async Task<string> OpenSamplesAsync()
    {
        var folder = Path.Combine(Folder, "Familienablage");
        SampleDocuments.Create(folder);
        var library = LibraryService.Save(new LibraryInput { Name = "Familienablage", Kind = LibraryKind.Folder, FolderPath = folder });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        // the background reader done (texts and the suggestions of the inbox): every test starts from the same state
        await TextService.WaitForAllAsync(new CancellationTokenSource(TimeSpan.FromMinutes(2)).Token);

        return folder;
    }

    /// <summary>A shown main window, laid out.</summary>
    public static async Task<MainWindow> WindowAsync()
    {
        var window = new MainWindow { Width = 1320, Height = 860 };
        window.Show();
        await SettleAsync();
        return window;
    }

    /// <summary>Lets the dispatcher, the layout and the background work run a moment.</summary>
    public static async Task SettleAsync(int rounds = 8)
    {
        for (var round = 0; round < rounds; round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            await Task.Delay(20);
        }
    }

    /// <summary>Waits (pumping the dispatcher) until the condition holds, at most a few seconds.</summary>
    public static async Task UntilAsync(Func<bool> condition, string what)
    {
        for (var round = 0; round < 250; round++)
        {
            if (condition())
            {
                return;
            }

            await SettleAsync(1);
        }

        Assert.Fail($"Waited in vain: {what}");
    }

    public void Dispose()
    {
        Ui.OpenExternalForTests = null;
        FolderPicker.AnswerForTests = null;
        FilePicker.AnswerForTests = null;
        Core.Documents.TextRecognition.IsDisabledForTests = false;
        CloudSyncService.Stop();
        Database.Close();
        Controls.DocumentImages.Clear();
        CloudClient.HandlerForTests = null;
        Core.Sources.MatPaperClient.HandlerForTests = null;
        LibraryService.SignInPollInterval = null;
        ImportService.StopWatching();
        LibraryService.Close();
        AccessPolicy.UsePolicyReaderForTests(null);
        AutostartService.UseInMemoryEntry(null);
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

/// <summary>Where the sources are, for the tests that read them: the folder of ThixPaper.slnx above the test run.</summary>
internal static class Repository
{
    public static string Root { get; } = Find();

    private static string Find()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "ThixPaper.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new DirectoryNotFoundException("ThixPaper.slnx was not found above " + AppContext.BaseDirectory);
    }
}
