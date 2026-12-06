using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.Threading;
using MatDesktop;
using ThixPaper.Core.Business;
using ThixPaper.Core.Infrastructure;
using ThixPaper.Core.Models;
using ThixPaper.Core.Documents;
using ThixPaper.Pages;

namespace ThixPaper;

/// <summary>
/// "ThixPaper --snapshot &lt;folder&gt;": draws the windows of ThixPaper into PNG files without a screen (Avalonia headless with Skia, the
/// real windows, themes and fonts of the machine), in light and dark, at 1x and their natural size – the pictures of docs/images and of
/// ThixLauncher's store, in MatDesktop's look. It works in a temporary data folder (Program sets it) with the sample letters of
/// <see cref="SampleDocuments"/> (filed documents, three in the inbox, tags, a project, two saved searches) and two more libraries that are not opened
/// (a share of the NAS, MatPaper), with a pinned clock, version 1.0.0 on the release channel and a fixed computer name. No real drive, tray icon,
/// registry value, network or update check is touched.
/// </summary>
internal static class Snapshot
{
    public const string Argument = "--snapshot";

    /// <summary>What every picture shows as version, channel and computer.</summary>
    public const string Version = "1.0.0";

    public const string Channel = "release";

    public const string MachineName = "ANNA-PC";

    /// <summary>"Now" in every picture (local time): Saturday, 5 December 2026, 14:32.</summary>
    public static readonly DateTimeOffset Moment = new(new DateTime(2026, 12, 5, 14, 32, 0, DateTimeKind.Local));

    private const string ProgramFolder = @"C:\Users\Anna\AppData\Local\Programs\ThixPaper";
    private const string DataFolder = @"C:\Users\Anna\AppData\Local\ThixPaper";
    private const string CloudAddress = "https://cloud.example.com";

    private static readonly string[] Themes = ["light", "dark"];

    private static readonly string[] SettingsTabs = [SettingsPage.GeneralTab, SettingsPage.LibraryTab, SettingsPage.ImportTab, SettingsPage.CloudTab, SettingsPage.UpdatesTab, SettingsPage.AdvancedTab];

    private static readonly string[] ThemedPictures =
    [
        "setup-welcome", "setup-options", "setup-progress", "setup-finish", "setup-update", "setup-uninstall",
        "main-documents", "main-documents-list", "main-inbox", "main-tag", "main-document", "main-document-invoice", "main-document-text", "main-document-inbox",
        "main-correspondents", "main-correspondent-form", "main-tags", "main-tag-form", "main-searches", "main-search-form", "main-import",
        "main-tasks", "main-task-form", "main-task-history",
        "main-libraries", "main-library-form", "main-library-connection", "main-library-matpaper", "main-library-filing", "main-trash",
        .. SettingsTabs.Select(tab => $"main-settings-{tab}"),
        "main-about", "main-folded", "toast",
    ];

    /// <summary>Every file a snapshot writes (the tray icons are the same in both themes).</summary>
    public static IReadOnlyList<string> FileNames { get; } =
    [
        .. ThemedPictures.SelectMany(name => Themes.Select(theme => $"{name}-{theme}.png")),
        "tray-icon-windows.png", "tray-icon-windows-running.png", "tray-icon-macos.png", "tray-icon-macos-running.png",
    ];

    /// <summary>True while the pictures are drawn.</summary>
    public static bool IsDrawing { get; private set; }

    /// <summary>The command: sets Avalonia up headless, draws every picture into the folder, ends with 0 (all written) or 1.</summary>
    public static int Run(string[] args)
    {
        var index = Array.IndexOf(args, Argument);
        if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            Console.Error.WriteLine($"Usage: ThixPaper {Argument} <folder>");
            return 2;
        }

        var folder = Path.GetFullPath(args[index + 1]);
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
        AvaloniaSynchronizationContext.InstallIfNeeded();

        int exitCode;
        try
        {
            var report = Render(folder);
            foreach (var file in report.Written)
            {
                Console.WriteLine($"written  {Path.Combine(folder, file)}");
            }

            foreach (var (file, reason) in report.Skipped)
            {
                Console.WriteLine($"skipped  {file}: {reason}");
            }

            exitCode = report.Written.Count + report.Skipped.Count == FileNames.Count ? 0 : 1;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Snapshot failed: {exception}");
            exitCode = 1;
        }

        // The temporary data folder goes again.
        Database.Close();
        try
        {
            Directory.Delete(AppPaths.DataDirectory, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }

        return exitCode;
    }

    /// <summary>
    /// Draws every picture into <paramref name="folder"/> (Avalonia must run headless, the data folder must be a fresh
    /// one: the command and the UI tests take care of both). Existing files of the same names are replaced.
    /// </summary>
    public static SnapshotReport Render(string folder)
    {
        Directory.CreateDirectory(folder);
        var report = new SnapshotReport();
        var previousTheme = Application.Current!.RequestedThemeVariant;
        using (Isolate())
        {
            CreateSamples();
            foreach (var theme in Themes)
            {
                Application.Current.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
                RenderSetup(folder, theme, report);
                RenderMainWindow(folder, theme, report);
                RenderToast(folder, theme, report);
            }

            RenderTrayIcons(folder, report);
        }

        Application.Current.RequestedThemeVariant = previousTheme;
        return report;
    }

    private static void RenderSetup(string folder, string theme, SnapshotReport report)
    {
        foreach (var page in Enum.GetValues<SetupSnapshotPage>())
        {
            var name = $"setup-{page.ToString().ToLowerInvariant()}";
            if (!OperatingSystem.IsWindows())
            {
                report.Skipped.Add(($"{name}-{theme}.png", "the setup assistant exists on Windows only (macOS: the app bundle and the dmg)"));
                continue;
            }

            RenderSetupPage(folder, $"{name}-{theme}.png", page, report);
        }
    }

    /// <summary>
    /// One page of the setup with fixed values (MatSetupWindow, ThixPaperSetup.Create): nothing is installed, removed or asked
    /// from the system. Progress shows the steps of an installation two thirds along (the running bar would show wherever its
    /// animation happens to be), Finish the end of one that worked.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void RenderSetupPage(string folder, string file, SetupSnapshotPage page, SnapshotReport report)
    {
        // An update brings 1.0.0 over 0.9.0; the uninstall removes the installed 1.0.0.
        var installed = page == SetupSnapshotPage.Update ? "0.9.0" : Version;
        var hold = new TaskCompletionSource();
        var window = Setup.ThixPaperSetup.Create(page == SetupSnapshotPage.Uninstall, page == SetupSnapshotPage.Update, installed, ProgramFolder, async run =>
        {
            if (page != SetupSnapshotPage.Progress)
            {
                return;
            }

            run.Progress.Report(new MatSetupReport($"Installiere ThixPaper nach {ProgramFolder}", MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport("Programmdatei kopiert", MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport("Startmenü-Eintrag angelegt", MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport("Autostart bei der Windows-Anmeldung eingerichtet", MatSetupStepState.Running, 65));
            await hold.Task;
        });
        window.Show();
        Settle(window);
        if (page == SetupSnapshotPage.Options)
        {
            window.GoTo(MatSetupStepKind.Options);
        }
        else if (page is SetupSnapshotPage.Progress or SetupSnapshotPage.Finish)
        {
            _ = window.RunAsync();
        }

        Settle(window);
        Save(window, folder, file, report);
        hold.TrySetResult();
        Settle(window);
        window.Close();
    }

    /// <summary>The sample library "Familienablage" (opened, read, its texts and thumbnails made) and two libraries that stay closed (the NAS, MatPaper).</summary>
    private static void CreateSamples()
    {
        var folder = Path.Combine(AppPaths.DataDirectory, "Familienablage");
        SampleDocuments.Create(folder);
        var library = LibraryService.Save(new LibraryInput { Name = "Familienablage", Kind = LibraryKind.Folder, FolderPath = folder });
        LibraryService.Save(new LibraryInput { Name = "Firma auf der NAS", Kind = LibraryKind.NetworkShare, ShareAddress = @"\\nas\dokumente\Firma", UserName = "anna" });
        LibraryService.Save(new LibraryInput { Name = "MatPaper", Kind = LibraryKind.MatPaper, ServerUrl = "https://paper.example.com", AccountName = "Anna", ApiKey = "mp_snapshot" });
        Wait(LibraryService.OpenAsync(library.Id));
        Wait(LibraryService.ScanAsync());
        Wait(TextService.WaitForAllAsync(new CancellationTokenSource(TimeSpan.FromMinutes(3)).Token));
        foreach (var document in DocumentService.Query(new DocumentQuery { PageSize = 1000 }).Items)
        {
            Wait(PreviewService.ThumbnailAsync(document));
        }

        // one in the trash
        var receipt = DocumentService.Query(new DocumentQuery { Filter = new DocumentFilter { Text = "Kassenbon" } }).Items.Single();
        Wait(DocumentService.TrashAsync([receipt.Id]));
        // three tasks of this computer: the scanner's folder, a nightly backup onto the NAS, the documents for the tax adviser
        var mac = OperatingSystem.IsMacOS();
        SampleDocuments.CreateTasks(library.Id, mac ? "/Users/anna/Scans" : @"C:\Users\Anna\Scans", mac ? "/Volumes/Sicherung/Familienablage" : @"\\nas\sicherung\Familienablage",
            mac ? "/Users/anna/Desktop/Steuer 2026" : @"C:\Users\Anna\Desktop\Steuer 2026");
    }

    private static void RenderMainWindow(string folder, string theme, SnapshotReport report)
    {
        var settings = SettingsService.Get();
        var window = new MainWindow();
        window.ShowFromTray();
        window.Width = settings.WindowWidth;
        window.Height = settings.WindowHeight;

        // the documents as tiles, then as a list; the inbox; a tag
        SettingsService.Remember(current => current with { ListView = false });
        window.ShowDocuments(DocumentScope.All);
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-documents-{theme}.png", report);
        SettingsService.Remember(current => current with { ListView = true });
        window.DocumentsPage.ApplyListSetting();
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-documents-list-{theme}.png", report);
        SettingsService.Remember(current => current with { ListView = false });
        window.DocumentsPage.ApplyListSetting();

        window.ShowDocuments(DocumentScope.Inbox);
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-inbox-{theme}.png", report);

        window.ShowName(CatalogKind.Tag, "Steuer");
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-tag-{theme}.png", report);

        // a filed invoice, and a scan of the inbox with its suggestions
        var strom = DocumentService.Query(new DocumentQuery { Filter = new DocumentFilter { Text = "kwh" } }).Items.Single();
        window.ShowDocument(strom.Id, [strom.Id]);
        Settle(window, waitLonger: true);
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-document-{theme}.png", report);
        window.DocumentPage.Tabs.SelectedIndex = 1;
        Settle(window);
        Save(window, folder, $"main-document-invoice-{theme}.png", report);
        window.DocumentPage.Tabs.SelectedIndex = 2;
        Settle(window);
        Save(window, folder, $"main-document-text-{theme}.png", report);
        window.GoBack();
        var scan = DocumentService.Query(new DocumentQuery { Scope = DocumentScope.Inbox }).Items.First(document => document.FileName == "Scan_20261205_0002.pdf");
        window.ShowDocument(scan.Id, [scan.Id]);
        Settle(window, waitLonger: true);
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-document-inbox-{theme}.png", report);
        window.GoBack();

        window.ShowCatalog(CatalogKind.Correspondent);
        Settle(window);
        Save(window, folder, $"main-correspondents-{theme}.png", report);
        window.ShowCatalogForm(CatalogKind.Correspondent, "Telefonica Nord");
        Settle(window);
        Save(window, folder, $"main-correspondent-form-{theme}.png", report);
        window.ShowCatalog(CatalogKind.Tag);
        Settle(window);
        Save(window, folder, $"main-tags-{theme}.png", report);
        window.ShowCatalogForm(CatalogKind.Tag, "Steuer");
        Settle(window);
        Save(window, folder, $"main-tag-form-{theme}.png", report);

        window.ShowSearches();
        Settle(window);
        Save(window, folder, $"main-searches-{theme}.png", report);
        window.ShowSearchForm(SearchService.List().First(search => search.Name == "Steuer 2026").Id, null);
        Settle(window);
        Save(window, folder, $"main-search-form-{theme}.png", report);

        window.ShowImport();
        Settle(window);
        Save(window, folder, $"main-import-{theme}.png", report);

        window.ShowTasks();
        Settle(window);
        Save(window, folder, $"main-tasks-{theme}.png", report);
        var backup = TaskService.List().First(task => task.Kind == LibraryTaskKind.Export && task.Schedule.Kind == ScheduleKind.Daily);
        window.ShowTaskForm(backup.Id);
        window.TaskForm.Tabs.SelectedIndex = 1;
        Settle(window);
        Save(window, folder, $"main-task-form-{theme}.png", report);
        window.TaskForm.ShowHistory();
        Settle(window);
        Save(window, folder, $"main-task-history-{theme}.png", report);

        window.ShowLibraries();
        Settle(window);
        Save(window, folder, $"main-libraries-{theme}.png", report);
        window.ShowLibraryForm(LibraryService.List().First(library => library.Kind == LibraryKind.NetworkShare).Id);
        Settle(window);
        Save(window, folder, $"main-library-form-{theme}.png", report);
        window.LibraryForm.Tabs.SelectedIndex = 1;
        Settle(window);
        Save(window, folder, $"main-library-connection-{theme}.png", report);
        window.LibraryForm.Tabs.SelectedIndex = 2;
        Settle(window);
        Save(window, folder, $"main-library-filing-{theme}.png", report);
        window.ShowLibraryForm(LibraryService.List().First(library => library.Kind == LibraryKind.MatPaper).Id);
        window.LibraryForm.Tabs.SelectedIndex = 1;
        window.LibraryForm.ShowCodeForSnapshot("WXYZ-1234");
        Settle(window);
        Save(window, folder, $"main-library-matpaper-{theme}.png", report);

        window.ShowTrash();
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-trash-{theme}.png", report);

        // Einstellungen, every tab: Cloud with the address typed
        var settingsPage = window.SettingsPage;
        settingsPage.ServerUrlBox.Text = CloudAddress;
        foreach (var tab in SettingsTabs)
        {
            window.ShowSettings(tab);

            // the data folder of a typical installation, not the temporary one of the pictures
            settingsPage.DataFolderRow.Description = OperatingSystem.IsMacOS() ? "/Users/anna/Library/Application Support/ThixPaper" : DataFolder;
            Settle(window);
            Save(window, folder, $"main-settings-{tab}-{theme}.png", report);
        }

        // The about page tells this machine's system and folder: the pictures show a typical installation instead.
        window.ShowAbout();
        var about = (AboutPage)window.CurrentPage!;
        about.SystemText.Text = OperatingSystem.IsMacOS()
            ? $"macOS 15.5 ({UpdateService.PlatformKey}), .NET 10.0.0"
            : $"Microsoft Windows 10.0.26100 ({UpdateService.PlatformKey}), .NET 10.0.0";
        about.DataText.Text = OperatingSystem.IsMacOS() ? "/Users/anna/Library/Application Support/ThixPaper" : DataFolder;
        Settle(window);
        Save(window, folder, $"main-about-{theme}.png", report);

        window.ShowDocuments(DocumentScope.All);
        window.ToggleSidebar();
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-folded-{theme}.png", report);
        window.ToggleSidebar();
        Settle(window);

        window.IsExiting = true;
        window.Close();
    }

    private static void RenderToast(string folder, string theme, SnapshotReport report)
    {
        var toast = MatNotification.Show("Bibliothek nicht erreichbar", "„Firma auf der NAS“ antwortet nicht – ThixPaper zeigt, was es kennt, und öffnet sie wieder, sobald die NAS da ist.", isWarning: true);
        Settle(toast);
        Save(toast, folder, $"toast-{theme}.png", report);
        toast.Close();
        Settle(toast);
    }

    /// <summary>
    /// The tray / menu bar icons at 64 px, as MatDesktop draws them (TRAY-02): the mark with the dot of the state – ready green,
    /// running in the accent – and on macOS the template image.
    /// </summary>
    private static void RenderTrayIcons(string folder, SnapshotReport report)
    {
        foreach (var (template, platform) in new[] { (false, "windows"), (true, "macos") })
        {
            foreach (var running in new[] { false, true })
            {
                var name = running ? $"tray-icon-{platform}-running.png" : $"tray-icon-{platform}.png";
                var state = running ? MatState.Custom("Liest „Familienablage“ ein …", "--mat-accent", MatStateMark.Dot) : MatState.Running;
                using var mark = Tray.TrayIcon.Mark(template);
                File.WriteAllBytes(Path.Combine(folder, name), MatTrayIcons.Png(mark, state, template));
                report.Written.Add(name);
            }
        }
    }

    /// <summary>Runs the dispatcher until the task is done (the business layer continues on the UI thread).</summary>
    private static void Wait(Task task)
    {
        while (!task.IsCompleted)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }

        task.GetAwaiter().GetResult();
    }

    private static T Wait<T>(Task<T> task)
    {
        Wait((Task)task);
        return task.Result;
    }

    /// <summary>Lets the dispatcher, the layout and the render timer run; longer for the background image decoding and animations.</summary>
    private static void Settle(TopLevel topLevel, bool waitLonger = false)
    {
        for (var round = 0; round < (waitLonger ? 40 : 8); round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(waitLonger ? 40 : 15);
        }

        Dispatcher.UIThread.RunJobs();
        topLevel.UpdateLayout();
    }

    private static void Save(TopLevel topLevel, string folder, string name, SnapshotReport report)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = topLevel.CaptureRenderedFrame() ?? throw new InvalidOperationException($"{name}: no frame was rendered");
        frame.Save(Path.Combine(folder, name));
        report.Written.Add(name);
    }

    /// <summary>Pins clock, version and computer name and keeps tokens, policies and autostart in memory.</summary>
    private static IDisposable Isolate()
    {
        IsDrawing = true;
        AppClock.Pin(Moment);
        AppInfo.Pin(Version, Channel, buildNumber: 0, MachineName);
        AutostartService.UseInMemoryEntry(true);
        TokenStore.UseMemoryForTests(true);
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        return new Restore(() =>
        {
            AccessPolicy.UsePolicyReaderForTests(null);
            TokenStore.UseMemoryForTests(false);
            AutostartService.UseInMemoryEntry(null);
            AppInfo.Pin(null);
            AppClock.Pin(null);
            IsDrawing = false;
        });
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }
}

/// <summary>What a snapshot wrote (file names) and what it left out, with the reason.</summary>
internal sealed class SnapshotReport
{
    public List<string> Written { get; } = [];

    public List<(string File, string Reason)> Skipped { get; } = [];
}

/// <summary>The pages of the setup that "ThixPaper --snapshot" draws (setup-welcome ... setup-uninstall).</summary>
internal enum SetupSnapshotPage
{
    Welcome,
    Options,
    Progress,
    Finish,
    Update,
    Uninstall,
}
