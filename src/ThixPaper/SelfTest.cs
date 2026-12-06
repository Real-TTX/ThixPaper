using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Threading;
using MatCloud.Contract;
using ThixPaper.Core.Business;
using ThixPaper.Core.Files;
using ThixPaper.Core.Infrastructure;
using ThixPaper.Core.Models;

namespace ThixPaper;

/// <summary>
/// "ThixPaper.exe --self-test &lt;report file&gt;": the published program checks itself – everything trimming or single-file packaging could break silently: JSON of
/// settings, sync and update manifest, SQLite with FTS5 (the index of a library), the metadata files (.matpaper.json), PdfPig, PDFium and Skia (text, pages,
/// thumbnails), the text of the sample letters and the suggestions, the protected token store, Windows shortcuts (COM) and every window of the app with its bindings (from the sample library). It
/// runs in a fresh temporary data folder (Program sets it), never touches the user's data, writes a report and ends with exit code 0 (all passed) or 1. CI runs it
/// on every Windows build.
/// </summary>
internal static class SelfTest
{
    public const string Argument = "--self-test";

    public static async Task<int> RunAsync(string reportPath)
    {
        var report = new StringBuilder($"ThixPaper {AppInfo.Version} self test, data folder {AppPaths.DataDirectory}{Environment.NewLine}");
        var failures = 0;

        async Task Check(string name, Func<Task<string>> check)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                var note = await check();
                report.AppendLine($"ok    {name} ({watch.ElapsedMilliseconds} ms){(note.Length > 0 ? " – " + note : "")}");
            }
            catch (Exception exception)
            {
                failures++;
                report.AppendLine($"FAIL  {name}: {exception}");
            }
        }

        await Check("settings (JSON)", () =>
        {
            SettingsService.Update(settings => settings with { ThumbnailSize = 240, Theme = ThemeChoice.Dark, WatchIntervalSeconds = 60 });
            SettingsStore.Reset();
            var read = SettingsService.Get();
            Ensure(read is { ThumbnailSize: 240, Theme: ThemeChoice.Dark, WatchIntervalSeconds: 60 }, "settings did not survive a save");
            return Task.FromResult("");
        });

        await Check("update manifest (JSON)", () =>
        {
            const string json = """{"version":"0.1.9-20261115","channel":"release","buildNumber":9,"setup":"ThixPaperSetup.exe","sha256":"AB","packages":{"win-x64":{"file":"ThixPaperSetup.exe","sha256":"AB"}}}""";
            var manifest = new HttpResponseMessage { Content = new StringContent(json, Encoding.UTF8, "application/json") }.Content
                .ReadFromJsonAsync<UpdateManifest>().GetAwaiter().GetResult();
            Ensure(manifest is { BuildNumber: 9 } && UpdateService.PackageFor(manifest, "win-x64")?.File == "ThixPaperSetup.exe", "manifest not read");
            return Task.FromResult("");
        });

        await Check("MatCloud contract (JSON)", () =>
        {
            var now = DateTimeOffset.UtcNow;
            var item = new SyncItemDto { Collection = "libraries", Key = Guid.NewGuid().ToString("D"), Data = "{\"name\":\"x\"}", UpdatedAt = now, Revision = 3 };
            var json = JsonSerializer.Serialize(new SyncChangeSet([item], 3, false), CloudContract.Json);
            var back = JsonSerializer.Deserialize<SyncChangeSet>(json, CloudContract.Json);
            Ensure(back is { Latest: 3 } && back.Items[0].Key == item.Key, "change set not read back");
            Ensure(CloudApps.Find(CloudApps.Paper)?.Name == "ThixPaper", "app id missing in the contract");
            return Task.FromResult("");
        });

        await Check("sample library (SQLite, FTS5, metadata files)", async () =>
        {
            var samples = Path.Combine(AppPaths.DataDirectory, "Familienablage");
            SampleDocuments.Create(samples);
            var library = LibraryService.Save(new LibraryInput { Name = "Familienablage", Kind = LibraryKind.Folder, FolderPath = samples });
            await LibraryService.OpenAsync(library.Id);
            await LibraryService.ScanAsync();
            var count = DocumentService.Count(DocumentScope.All);
            Ensure(count == SampleDocuments.All.Count, $"the index has {count} documents");
            var strom = DocumentService.Query(new DocumentQuery { Filter = new DocumentFilter { Correspondent = "Stadtwerke Lindenau", DocumentType = "Rechnung" } }).Items.Single();
            Ensure(strom.Meta.GrossAmount == 1424.50m, "the metadata file was not read");
            await DocumentService.SaveAsync(new DocumentInput
            {
                Id = strom.Id, Title = strom.Meta.Title, Date = strom.Meta.Date, Correspondent = strom.Meta.Correspondent, DocumentType = strom.Meta.DocumentType,
                Tags = [.. strom.Meta.Tags, "Selbsttest"], GrossAmount = strom.Meta.GrossAmount, Reviewed = true,
            });
            var sidecar = DocumentSidecar.Read(DocumentSidecar.PathOf(Path.Combine(samples, strom.Path.Replace('/', Path.DirectorySeparatorChar))));
            Ensure(sidecar?.Meta.Tags.Contains("Selbsttest") == true, "the tag is not in the metadata file");
            return $"{count} documents";
        });

        await Check("PDF (PdfPig text, PDFium pages, Skia PNG)", async () =>
        {
            Ensure(Core.Documents.PdfRenderer.IsAvailable, "PDFium could not be loaded");
            var pdf = SampleDocuments.WritePdf(SampleDocuments.All[0]);
            var content = await Core.Documents.DocumentReader.ReadPdfAsync(pdf, CancellationToken.None);
            Ensure(content.Text.Contains("Gesamtbetrag", StringComparison.Ordinal), "no text read from the PDF");
            var page = Core.Documents.PdfRenderer.Render(pdf, 0, 400);
            var png = Core.Documents.DocumentReader.EncodePng(page);
            Ensure(png.Length > 1000 && png[1] == (byte)'P', "no PNG of the page");
            var document = DocumentService.Query(new DocumentQuery()).Items[0];
            Ensure(await PreviewService.ThumbnailAsync(document) is { Length: > 1000 }, "no thumbnail");
            return $"{content.PageCount} page, {page.Width}x{page.Height}, recognition: {Core.Documents.TextRecognition.Description}";
        });

        await Check("full-text search and suggestions", async () =>
        {
            await TextService.WaitForAllAsync(new CancellationTokenSource(TimeSpan.FromMinutes(2)).Token);
            var found = DocumentService.Query(new DocumentQuery { Filter = new DocumentFilter { Text = "kwh" } }).Items;
            Ensure(found.Count == 1, $"the search found {found.Count} documents");
            var scan = DocumentService.Query(new DocumentQuery { Scope = DocumentScope.Inbox }).Items.First(each => each.FileName == "Scan_20261205_0001.pdf");
            Ensure(scan.Meta.Correspondent == "Telefonica Nord", "no correspondent suggested");
            return "";
        });

        await Check("content hash", () =>
        {
            Ensure(ContentHash.Of("abc"u8.ToArray()) == "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", "SHA-256 differs");
            return Task.FromResult("");
        });

        await Check("install options (installer.json, arguments)", () =>
        {
            Ensure(InstallerOptions.Config is { Autostart: not null, DesktopShortcut: not null, AutomaticUpdates: not null }, "installer.json not read");
            var request = InstallerOptions.Parse([InstallerOptions.QuietArgument, "--autostart=no", "--desktop-shortcut=yes"]);
            Ensure(request is { Action: SetupAction.Install, Choices: { Autostart: false, DesktopShortcut: true } }, "arguments not read");
            return Task.FromResult("");
        });

        await Check("token store", () =>
        {
            var stored = TokenStore.Save("self-test", "geheim");
            Ensure(TokenStore.Read("self-test", stored) == "geheim", "token not read back");
            TokenStore.Delete("self-test");
            return Task.FromResult("");
        });

        if (OperatingSystem.IsWindows())
        {
            await Check("shortcut (COM)", () =>
            {
                var link = Path.Combine(AppPaths.DataDirectory, "ThixPaper.lnk");
                Core.Platform.Windows.ShellLink.Write(link, App.ExecutablePath, AppPaths.DataDirectory, "Selbsttest", App.ExecutablePath);
                Ensure(File.Exists(link) && new FileInfo(link).Length > 0, "no .lnk written");
                return Task.FromResult("");
            });
        }

        await Check("windows and bindings", async () =>
        {
            var window = new MainWindow();
            window.ShowFromTray();
            window.ShowDocuments(DocumentScope.All);
            await Settle(30);
            var shown = window.DocumentsPage.List.ItemCount;
            Ensure(shown == SampleDocuments.All.Count, $"the list shows {shown} documents");
            var first = DocumentService.Query(new DocumentQuery()).Items[0];
            window.ShowDocument(first.Id, [first.Id]);
            await Settle(30);
            window.GoBack();
            await Settle();
            window.ShowDocuments(DocumentScope.Inbox);
            await Settle();
            window.ShowName(CatalogKind.Tag, "Steuer");
            await Settle();
            foreach (var kind in Enum.GetValues<CatalogKind>())
            {
                window.ShowCatalog(kind);
                await Settle();
            }

            Ensure(window.CatalogPage.Table.ItemCount > 0, "no project listed");
            window.ShowCatalogForm(CatalogKind.Tag, "Steuer");
            await Settle();
            window.ShowSearches();
            await Settle();
            window.ShowSearchForm(null, null);
            await Settle();
            window.ShowImport();
            await Settle();
            window.ShowTasks();
            await Settle();
            window.ShowTaskForm(null, LibraryTaskKind.Export);
            await Settle();
            window.ShowLibraries();
            await Settle();
            Ensure(window.LibrariesPage.Table.ItemCount == 1, "no library listed");
            window.ShowLibraryForm(LibraryService.Current!.Id);
            await Settle();
            window.ShowTrash();
            await Settle();
            window.ShowSettings();
            await Settle();
            window.ShowAbout();
            await Settle();
            if (OperatingSystem.IsWindows())
            {
                var setup = Setup.ThixPaperSetup.Create(isUninstall: false, InstallService.IsInstalled, InstallService.InstalledVersion, InstallService.ProgramFolder, _ => Task.CompletedTask);
                setup.Show();
                await Settle();
                setup.Close();
            }

            ProblemReports.WriteHang(TimeSpan.FromSeconds(9), withDump: false);
            Dialogs.ProblemReportDialog.ShowUnseen()?.Close();
            window.IsExiting = true;
            window.Close();
            return "";
        });

        report.AppendLine(failures == 0 ? "PASSED" : $"FAILED ({failures})");
        await File.WriteAllTextAsync(reportPath, report.ToString(), Encoding.UTF8);

        // The temporary data folder goes again (unless the report was written into it).
        Database.Close();
        if (!Path.GetFullPath(reportPath).StartsWith(Path.GetFullPath(AppPaths.DataDirectory), StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                Directory.Delete(AppPaths.DataDirectory, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        return failures == 0 ? 0 : 1;
    }

    private static void Ensure(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static async Task Settle(int rounds = 10)
    {
        for (var round = 0; round < rounds; round++)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            await Task.Delay(30);
        }
    }
}
