using ThixPaper.Core.Business;
using ThixPaper.Core.Files;
using ThixPaper.Core.Models;
using ThixPaper.Core.Sources;

namespace ThixPaper.Tests;

/// <summary>
/// Folder libraries: reading the sample library, the full-text search, saving metadata (into MatPaper's file, the file filed by the template), the inbox,
/// two computers on one share (journals, a scanner's file in the inbox folder), the catalog (a rename moves the documents), the trash, saved searches, the
/// import with its duplicate check and the watched folders.
/// </summary>
public sealed class LibraryTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose()
    {
        ImportService.StopWatching();
        LibraryService.Close();
        _data.Dispose();
    }

    [Fact]
    public async Task The_sample_library_is_read_with_its_metadata_and_inbox()
    {
        await TestData.OpenFolderAsync(_data.Samples());

        Assert.Equal(15, DocumentService.Count(DocumentScope.All));
        Assert.Equal(3, DocumentService.Count(DocumentScope.Inbox));
        var strom = TestData.Document("Stromabrechnung 2025");
        Assert.Equal("Stadtwerke Lindenau/2026/Rechnung/2026-03-14 Stromabrechnung 2025.pdf", strom.Path);
        Assert.Equal(1424.50m, strom.Meta.GrossAmount);
        Assert.Equal(["Haushalt", "Steuer"], strom.Meta.Tags);

        var scan = TestData.Document("Scan_20261205_0001");
        Assert.False(scan.Meta.Reviewed);
        Assert.Equal("Eingang/Scan_20261205_0001.pdf", scan.Path);

        var correspondents = CatalogService.List(CatalogKind.Correspondent);
        Assert.Equal(3, correspondents.Single(entry => entry.Name == "Telefonica Nord").DocumentCount); // two filed, the scan of the inbox by its text
        Assert.Equal("#c0392b", CatalogService.List(CatalogKind.Tag).Single(entry => entry.Name == "Steuer").Color);
        Assert.Equal(["Offene Rechnungen", "Steuer 2026"], SearchService.List().Select(search => search.Name));
    }

    [Fact]
    public async Task The_text_is_read_and_searched_and_the_inbox_gets_suggestions()
    {
        await TestData.OpenFolderAsync(_data.Samples());
        await TextService.WaitForAllAsync(CancellationToken.None);

        var found = DocumentService.Query(new DocumentQuery { Filter = new DocumentFilter { Text = "kwh" } }).Items;
        Assert.Equal("Stromabrechnung 2025", Assert.Single(found).DisplayTitle);
        Assert.Contains("3.412 kWh", DocumentService.GetText(found[0].Id), StringComparison.Ordinal);

        // a name of the catalog is searched too, the start of a word is enough
        Assert.Equal(2, DocumentService.Query(new DocumentQuery { Filter = new DocumentFilter { Text = "telefon mobilfunk" }, Scope = DocumentScope.All }).Items
            .Count(document => document.Meta.Reviewed));

        // the scanner's letters in the inbox: correspondent, type, date, amount from their text – still waiting to be taken over
        var scan = DocumentService.Query(new DocumentQuery { Scope = DocumentScope.Inbox }).Items.Single(document => document.FileName == "Scan_20261205_0001.pdf");
        Assert.Equal("Telefonica Nord", scan.Meta.Correspondent);
        Assert.Equal("Rechnung", scan.Meta.DocumentType);
        Assert.Equal(new DateOnly(2026, 12, 5), scan.Meta.Date);
        Assert.Equal(29.99m, scan.Meta.GrossAmount);
        Assert.Equal("TN-2026-130977", scan.Meta.InvoiceNumber);
        Assert.Equal("Rechnung Telefonica Nord", scan.Meta.Title);
        Assert.False(scan.Meta.Reviewed);
        Assert.True(File.Exists(Path.Combine(LibraryService.CurrentRoot!, "Eingang", "Scan_20261205_0001.pdf" + DocumentSidecar.Suffix)));

        var mahnung = DocumentService.Query(new DocumentQuery { Scope = DocumentScope.Inbox }).Items.Single(document => document.FileName == "Scan_20261205_0002.pdf");
        Assert.Equal("Mahnung", mahnung.Meta.DocumentType);
        Assert.Equal("Malerbetrieb Kunz", mahnung.Meta.Correspondent);
    }

    [Fact]
    public async Task Taking_over_files_the_document_by_the_template_with_its_metadata()
    {
        var root = _data.Samples();
        await TestData.OpenFolderAsync(root);
        var scan = TestData.Document("Scan_20261205_0001");

        var saved = await DocumentService.SaveAsync(new DocumentInput
        {
            Id = scan.Id,
            Title = "Mobilfunk Dezember",
            Date = new DateOnly(2026, 12, 5),
            Correspondent = "Telefonica Nord",
            DocumentType = "Rechnung",
            Tags = ["Haushalt"],
            GrossAmount = 29.99m,
            Reviewed = true,
        });

        Assert.Equal("Telefonica Nord/2026/Rechnung/2026-12-05 Mobilfunk Dezember.pdf", saved.Path);
        Assert.Equal(scan.Id, saved.Id);
        var local = Path.Combine(root, "Telefonica Nord", "2026", "Rechnung", "2026-12-05 Mobilfunk Dezember.pdf");
        Assert.True(File.Exists(local));
        Assert.False(File.Exists(Path.Combine(root, "Eingang", "Scan_20261205_0001.pdf")));
        var (meta, _) = DocumentSidecar.Read(local + DocumentSidecar.Suffix)!.Value;
        Assert.True(meta.Reviewed);
        Assert.Equal("Scan_20261205_0001.pdf", meta.OriginalFileName);
        Assert.Equal("EUR", meta.Currency);
        Assert.NotNull(meta.Token);
        Assert.Equal(2, DocumentService.Count(DocumentScope.Inbox));
        Assert.True(Directory.Exists(Path.Combine(root, "Eingang")), "the inbox folder stays");

        // a new correspondent moves it along; an empty folder left behind goes
        saved = await DocumentService.SaveAsync(new DocumentInput { Id = saved.Id, Title = "Mobilfunk Dezember", Date = new DateOnly(2026, 12, 5), Correspondent = "Telefonica", DocumentType = "Rechnung" });
        Assert.Equal("Telefonica/2026/Rechnung/2026-12-05 Mobilfunk Dezember.pdf", saved.Path);

        // a file kept in a place of its own stays there
        var kept = await DocumentService.SaveAsync(new DocumentInput { Id = TestData.Document("Beitragsrechnung Hausrat 2027").Id, Title = "Hausrat 2027", Reviewed = true, Filing = FilingMode.KeepPlace });
        Assert.Equal("Eingang/Beitragsrechnung Hausrat 2027.pdf", kept.Path);
        Assert.True(kept.Meta.Reviewed);
    }

    [Fact]
    public async Task Wrong_input_is_refused_at_its_field()
    {
        await TestData.OpenFolderAsync(_data.Samples());
        var document = TestData.Document("Zahnreinigung");

        var amounts = await Assert.ThrowsAsync<BusinessException>(() => DocumentService.SaveAsync(new DocumentInput
        {
            Id = document.Id, Title = "Zahnreinigung", NetAmount = 100m, TaxAmount = 19m, GrossAmount = 120m,
        }));
        Assert.Equal(nameof(DocumentInput.GrossAmount), amounts.Field);
        var currency = await Assert.ThrowsAsync<BusinessException>(() => DocumentService.SaveAsync(new DocumentInput { Id = document.Id, Title = "x", GrossAmount = 1m, Currency = "Euro" }));
        Assert.Equal(nameof(DocumentInput.Currency), currency.Field);

        // two of three amounts give the third
        var saved = await DocumentService.SaveAsync(new DocumentInput { Id = document.Id, Title = "Zahnreinigung", Date = document.Meta.Date, Correspondent = "Dr. Sommer", DocumentType = "Rechnung", NetAmount = 79.83m, GrossAmount = 95m });
        Assert.Equal(15.17m, saved.Meta.TaxAmount);
    }

    [Fact]
    public async Task Two_computers_on_one_share_see_each_others_changes()
    {
        var nas = _data.Samples("NAS");
        await TestData.OpenFolderAsync(nas);
        LibraryService.Close();

        _data.UseComputer("ben-pc");
        await TestData.OpenFolderAsync(nas);
        var vertrag = TestData.Document("Hausratversicherung");
        await DocumentService.SaveAsync(new DocumentInput { Id = vertrag.Id, Title = "Hausrat Versicherungsschein", Date = vertrag.Meta.Date, Correspondent = "Hausrat Union", DocumentType = "Vertrag", Tags = ["Versicherung"], Reviewed = true });
        await DocumentService.TrashAsync([TestData.Document("Kontoauszug Oktober").Id]);
        LibraryService.Close();

        _data.UseComputer("anna-pc");
        await LibraryService.OpenAsync();

        // a scanner drops a file into the inbox folder of the NAS meanwhile
        var scanned = Path.Combine(nas, "Eingang", "Scan_neu.pdf");
        File.WriteAllBytes(scanned, SampleDocuments.WritePdf(SampleDocuments.All[1]));
        File.SetLastWriteTimeUtc(scanned, DateTime.UtcNow.AddMinutes(-1));

        Assert.True(await LibraryService.PollAsync());
        Assert.Equal("Hausrat Union/2023/Vertrag/2023-05-01 Hausrat Versicherungsschein.pdf", TestData.Document("Hausrat Versicherungsschein").Path);
        Assert.DoesNotContain(DocumentService.Query(new DocumentQuery { PageSize = 100 }).Items, document => document.DisplayTitle == "Kontoauszug Oktober");
        Assert.Equal("Eingang/Scan_neu.pdf", TestData.Document("Scan_neu").Path);
        Assert.Equal(["Versicherung"], TestData.Document("Hausrat Versicherungsschein").Meta.Tags);
    }

    [Fact]
    public async Task A_renamed_correspondent_goes_into_every_document_and_moves_the_files()
    {
        var root = _data.Samples();
        await TestData.OpenFolderAsync(root);

        await CatalogService.SaveAsync(new CatalogInput { Kind = CatalogKind.Correspondent, OriginalName = "Malerbetrieb Kunz", Name = "Maler Kunz GmbH", MatchPattern = "Kunz" });

        var documents = DocumentService.Query(new DocumentQuery { Filter = new DocumentFilter { Correspondent = "Maler Kunz GmbH" } }).Items;
        Assert.Equal(3, documents.Count);

        // the two filed ones move along; the reminder of the inbox (its correspondent from its text) waits where it is
        Assert.Equal(2, documents.Count(document => document.Path.StartsWith("Maler Kunz GmbH/2026/", StringComparison.Ordinal)));
        Assert.Single(documents, document => document.Path == "Eingang/Scan_20261205_0002.pdf");
        Assert.False(Directory.Exists(Path.Combine(root, "Malerbetrieb Kunz")));
        Assert.Contains(LibraryFiles.ReadCatalog(root).Correspondents, entry => entry.Name == "Maler Kunz GmbH" && entry.Match == "Kunz");

        var taken = await Assert.ThrowsAsync<BusinessException>(() => CatalogService.SaveAsync(new CatalogInput { Kind = CatalogKind.Correspondent, Name = "dr. sommer" }));
        Assert.Equal(nameof(CatalogInput.Name), taken.Field);

        // a deleted tag leaves every document; the documents stay
        await CatalogService.DeleteAsync(CatalogKind.Tag, "Renovierung");
        Assert.DoesNotContain(CatalogService.List(CatalogKind.Tag), entry => entry.Name == "Renovierung");
        Assert.Equal(15, DocumentService.Count(DocumentScope.All));
    }

    [Fact]
    public async Task The_trash_keeps_a_document_with_its_metadata_until_it_is_emptied()
    {
        var root = _data.Samples();
        await TestData.OpenFolderAsync(root);
        var document = TestData.Document("Farbe und Rollen");

        await DocumentService.TrashAsync([document.Id]);
        Assert.False(File.Exists(Path.Combine(root, document.Path.Replace('/', Path.DirectorySeparatorChar))));
        var entry = Assert.Single(await DocumentService.ListTrashAsync());
        Assert.Equal("Farbe und Rollen", entry.Title);

        await DocumentService.RestoreAsync([entry]);
        var back = TestData.Document("Farbe und Rollen");
        Assert.Equal(document.Path, back.Path);
        Assert.Equal(86.45m, back.Meta.GrossAmount);

        AccessPolicyFor("DisableDelete");
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.TrashAsync([back.Id]));
    }

    [Fact]
    public async Task A_blocked_content_never_comes_in_again_until_it_is_released()
    {
        var root = _data.Samples();
        await TestData.OpenFolderAsync(root);
        var document = TestData.Document("Farbe und Rollen");
        var outside = _data.MakeTree("Downloads", new Dictionary<string, string>());
        var copy = Path.Combine(outside, "Maler Kopie.pdf");
        File.Copy(Path.Combine(root, document.Path.Replace('/', Path.DirectorySeparatorChar)), copy);
        Assert.True(DocumentService.CanBlock);

        await DocumentService.BlockAsync([document.Id]);
        Assert.DoesNotContain(DocumentService.Query(new DocumentQuery { PageSize = 100 }).Items, each => each.Id == document.Id);
        Assert.Single(await DocumentService.ListTrashAsync());
        var blocked = Assert.Single(await DocumentService.ListBlockedAsync());
        Assert.Equal("Farbe und Rollen", blocked.Name);
        Assert.True(File.Exists(Path.Combine(root, ".thixpaper", "blocklist.json")));

        // adding the same content: left out
        var result = await ImportService.AddAsync([copy]);
        Assert.Empty(result.Added);
        Assert.Equal([copy], result.Blocked);

        // a scanner drops it into the inbox folder: straight into the trash
        var scanned = Path.Combine(root, "Eingang", "Scan_wieder.pdf");
        File.Copy(copy, scanned);
        File.SetLastWriteTimeUtc(scanned, DateTime.UtcNow.AddMinutes(-1));
        await LibraryService.PollAsync();
        Assert.False(File.Exists(scanned));
        Assert.Equal(2, (await DocumentService.ListTrashAsync()).Count);

        await DocumentService.ReleaseBlockedAsync([blocked]);
        Assert.Empty(await DocumentService.ListBlockedAsync());
        Assert.Single((await ImportService.AddAsync([copy])).Added);

        AccessPolicyFor("DisableDelete");
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.BlockAsync([TestData.Document("Maler Kopie").Id]));
    }

    [Fact]
    public async Task Import_takes_files_into_the_inbox_and_leaves_duplicates_out()
    {
        await TestData.OpenFolderAsync(_data.Samples());
        var outside = _data.MakeTree("Downloads", new Dictionary<string, string> { ["notiz.txt"] = "Termin beim Notar am 12.01.2027", ["bild.xyz"] = "?" });
        var pdf = Path.Combine(outside, "Rechnung 4711.pdf");
        File.WriteAllBytes(pdf, SampleDocuments.WritePdf(SampleDocuments.All[10]));
        File.Copy(pdf, Path.Combine(outside, "Rechnung 4711 Kopie.pdf"));

        var result = await ImportService.AddAsync([outside], ["Neu"]);

        Assert.Equal(2, result.Added.Count);
        Assert.Single(result.Duplicates);
        Assert.All(result.Added, document => Assert.StartsWith("Eingang/", document.Path, StringComparison.Ordinal));
        Assert.Equal(["Neu"], result.Added[0].Meta.Tags);
        Assert.True(File.Exists(pdf), "the source stays");

        var again = await ImportService.AddAsync([pdf]);
        Assert.Empty(again.Added);
        Assert.Single(again.Duplicates);
        await Assert.ThrowsAsync<BusinessException>(() => ImportService.AddAsync([Path.Combine(outside, "bild.xyz")]));
    }

    [Fact]
    public async Task A_watched_folder_brings_its_files_into_the_inbox_and_keeps_them_in_Importiert()
    {
        await TestData.OpenFolderAsync(_data.Samples());
        var scanner = Path.Combine(_data.Folder, "Scanner");
        Directory.CreateDirectory(scanner);
        var file = Path.Combine(scanner, "scan-0815.pdf");
        File.WriteAllBytes(file, SampleDocuments.WritePdf(SampleDocuments.All[4]));
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-1));
        SettingsService.Update(settings => settings with { WatchFolders = [scanner] });

        var result = await ImportService.TakeWatchedFilesAsync();

        Assert.Equal("Eingang/scan-0815.pdf", Assert.Single(result.Added).Path);
        Assert.False(File.Exists(file));
        Assert.True(File.Exists(Path.Combine(scanner, ImportService.ImportedFolder, "scan-0815.pdf")));
        Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { WatchFolders = ["relativ"] }));
    }

    [Fact]
    public async Task Saved_searches_live_in_the_library_and_filter_the_list()
    {
        var root = _data.Samples();
        await TestData.OpenFolderAsync(root);
        var steuer = SearchService.List().Single(search => search.Name == "Steuer 2026");
        var page = DocumentService.Query(new DocumentQuery { Scope = steuer.Scope, Filter = steuer.Filter });
        Assert.Equal(["Einkommensteuerbescheid 2025", "Rechnung Wohnzimmer", "Stromabrechnung 2025", "Zahnreinigung"], page.Items.Select(document => document.DisplayTitle).Order());

        var totals = DocumentService.Totals(new DocumentQuery { Scope = steuer.Scope, Filter = steuer.Filter });
        Assert.Equal(1424.50m + 1912.80m + 95m, Assert.Single(totals).Gross);

        var saved = await SearchService.SaveAsync(new SavedSearch { Name = "Renovierung", Filter = new DocumentFilter { Project = "Renovierung 2026" } });
        Assert.True(File.Exists(LibraryFiles.SearchFile(root, saved.Id)));
        await Assert.ThrowsAsync<BusinessException>(() => SearchService.SaveAsync(new SavedSearch { Name = "renovierung" }));
        await SearchService.DeleteAsync(saved.Id);
        Assert.False(File.Exists(LibraryFiles.SearchFile(root, saved.Id)));
    }

    [Fact]
    public async Task A_new_library_starts_with_matpapers_document_types_and_an_inbox_folder()
    {
        var folder = Path.Combine(_data.Folder, "Leer");
        Directory.CreateDirectory(folder);
        await TestData.OpenFolderAsync(folder, "Neu");

        Assert.True(Directory.Exists(Path.Combine(folder, "Eingang")));
        Assert.True(File.Exists(LibraryLayout.ManifestFile(folder)));
        Assert.Contains(CatalogService.List(CatalogKind.DocumentType), entry => entry.Name == "Rechnung");
        var template = Assert.Throws<BusinessException>(() => LibraryService.Save(new LibraryInput { Name = "X", Kind = LibraryKind.Folder, FolderPath = folder, PathTemplate = "{Kunde}" }));
        Assert.Equal(nameof(LibraryInput.PathTemplate), template.Field);
    }

    private static void AccessPolicyFor(string policy) => AccessPolicy.UsePolicyReaderForTests(name => name == policy);
}
