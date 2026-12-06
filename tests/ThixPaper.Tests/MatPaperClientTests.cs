using System.Text.Json.Nodes;
using ThixPaper.Core.Business;
using ThixPaper.Core.Models;
using ThixPaper.Core.Sources;

namespace ThixPaper.Tests;

/// <summary>
/// ThixPaper as a full client of a MatPaper of today (<see cref="FakeMatPaper.UseCurrentMatPaper"/>): the lists of the browser kept in step (<c>view=web</c>,
/// <c>documents/removed</c>, the ignored ones never filed), MatPaper's inbox (its values, its proposals, analyse again, ignore and back, a storage location and
/// keep/refile, the processing that blocks taking over, starting a found file), the bin, delete and block with the blocklist of an administrator, the names
/// with all their fields (types the administrators', projects their owner's), the e-invoice facts and XML, public links, archive numbers, uploads with title,
/// <c>createNames</c> and MatPaper's statuses – and an older MatPaper that keeps today's behaviour.
/// </summary>
public sealed class MatPaperClientTests : IDisposable
{
    private readonly TestData _data = new();
    private readonly FakeMatPaper _server = new();

    public MatPaperClientTests()
    {
        MatPaperClient.HandlerForTests = () => _server;
    }

    public void Dispose()
    {
        LibraryService.Close();
        _data.Dispose();
    }

    private static async Task OpenAsync()
    {
        var library = LibraryService.Save(new LibraryInput { Name = "MatPaper", Kind = LibraryKind.MatPaper, ServerUrl = FakeMatPaper.Server, ApiKey = FakeMatPaper.WriteKey, AccountName = "Anna" });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
    }

    private static DocumentRecord? Find(string title) => DocumentService.FindMany(DocumentService.QueryIds(new DocumentQuery { Scope = DocumentScope.All }))
        .Concat(DocumentService.Query(new DocumentQuery { Scope = DocumentScope.Inbox, PageSize = 500 }).Items)
        .Concat(DocumentService.Query(new DocumentQuery { Scope = DocumentScope.Ignored, PageSize = 500 }).Items)
        .FirstOrDefault(document => document.Meta.Title == title);

    private static IReadOnlyList<string> Titles(DocumentScope scope) =>
        [.. DocumentService.Query(new DocumentQuery { Scope = scope, PageSize = 500 }).Items.Select(document => document.Meta.Title).Order()];

    private JsonObject AddPending(string title, Action<JsonObject>? change = null)
    {
        var document = _server.Add(title, title.ToLowerInvariant().Replace(' ', '-') + ".pdf", null, null, [], "pending", null,
            SampleDocuments.WritePdf(SampleDocuments.All[(int)(_server.Documents.Count % SampleDocuments.All.Count)] with { Title = title }), "Text von " + title);
        change?.Invoke(document);
        return document;
    }

    [Fact]
    public async Task The_lists_of_the_browser_are_kept_in_step_and_ignored_documents_are_never_filed()
    {
        _server.UseCurrentMatPaper();
        AddPending("Werbung", document => document["review"] = "ignored");
        AddPending("Bernds Brief", document => document["owner"] = new JsonObject { ["id"] = 9, ["name"] = "Bernd" });
        AddPending("Gemeinsamer Brief", document =>
        {
            document["owner"] = new JsonObject { ["id"] = 9, ["name"] = "Bernd" };
            document["isCommon"] = true;
        });
        AddPending("Gefundene Datei", document =>
        {
            document["found"] = true;
            document["processing"] = "deferred";
        });
        var lost = AddPending("Geteilter Vertrag", document => document["review"] = "reviewed");
        await OpenAsync();

        Assert.Contains(_server.Requests, line => line.Contains("view=web", StringComparison.Ordinal) && line.Contains("review=pending", StringComparison.Ordinal));
        Assert.Equal(["Bernds Brief", "Gemeinsamer Brief", "Geteilter Vertrag", "Scan vom Drucker", "Stromabrechnung 2025"], Titles(DocumentScope.All));

        // the inbox of the browser: own and common – not a document of somebody else, but a found file nobody took over
        Assert.Equal(["Gefundene Datei", "Gemeinsamer Brief", "Scan vom Drucker"], Titles(DocumentScope.Inbox));
        Assert.Equal(3, DocumentService.Count(DocumentScope.Inbox));
        Assert.Equal(["Werbung"], Titles(DocumentScope.Ignored));
        Assert.False(Find("Werbung")!.Meta.Reviewed);

        // another device: the scan ignored, the bill deleted, a share revoked
        _server.Document("Scan vom Drucker")["review"] = "ignored";
        _server.Touch(_server.Document("Scan vom Drucker"));
        _server.Document("Stromabrechnung 2025")["deleted"] = true;
        _server.Touch(_server.Document("Stromabrechnung 2025"));
        _server.Documents.Remove(lost);
        _server.SightLost.Add(((long)lost["id"]!, DateTime.UtcNow.AddSeconds(1)));
        await Task.Delay(20);

        Assert.True(await LibraryService.PollAsync());
        Assert.Contains(_server.Requests, line => line.StartsWith("GET /api/v1/documents/removed?view=web&review=archive&since=", StringComparison.Ordinal));
        Assert.Equal(["Bernds Brief", "Gemeinsamer Brief"], Titles(DocumentScope.All));
        Assert.Equal(["Scan vom Drucker", "Werbung"], Titles(DocumentScope.Ignored));
        Assert.Equal(["Gefundene Datei", "Gemeinsamer Brief"], Titles(DocumentScope.Inbox));
        Assert.Null(Find("Geteilter Vertrag"));
        Assert.Null(Find("Stromabrechnung 2025"));

        // the full scan is the safety net: the same picture
        Assert.False((await LibraryService.ScanAsync()).HasChanges);
    }

    [Fact]
    public async Task The_inbox_shows_matpapers_values_and_proposals_and_analyses_ignores_and_restores()
    {
        _server.UseCurrentMatPaper();
        var scan = _server.Document("Scan vom Drucker");
        scan["correspondent"] = new JsonObject { ["id"] = 8, ["name"] = "Telefonica Nord" };
        _server.Suggestions[(long)scan["id"]!] = new JsonObject
        {
            ["correspondents"] = new JsonArray("Muster Energie GmbH"),
            ["existingCorrespondent"] = new JsonObject { ["id"] = 7, ["name"] = "Stadtwerke" },
            ["archiveSerialNumber"] = 117,
        };
        await OpenAsync();
        Assert.True(DocumentService.HasLibraryInbox);
        var document = Find("Scan vom Drucker")!;

        // MatPaper's values are the suggestion: ThixPaper does not analyse the text itself
        Assert.Equal("Telefonica Nord", document.Meta.Correspondent);
        await TextService.WaitForAllAsync(CancellationToken.None);
        Assert.Equal(new DocumentSuggestion(), DocumentService.Suggest(document.Id));

        var proposals = await DocumentService.GetProposalsAsync(document.Id);
        Assert.Equal(["Muster Energie GmbH"], proposals.NewCorrespondents);
        Assert.Equal("Stadtwerke", proposals.ExistingCorrespondent);
        Assert.Equal(117, proposals.ArchiveSerialNumber);

        // "Neu analysieren": only the empty fields, all of them with overwrite
        document = await DocumentService.AnalyzeAsync(document.Id, overwrite: false);
        Assert.Equal("Telefonica Nord", document.Meta.Correspondent);
        Assert.Equal("Rechnung", document.Meta.DocumentType);
        Assert.Contains(_server.Requests, line => line == $"POST /api/v1/documents/{document.RemoteId}/analyze");

        // ignored and back
        Assert.Equal(1, await DocumentService.SetIgnoredAsync([document.Id], ignored: true));
        Assert.Equal(0, DocumentService.Count(DocumentScope.Inbox));
        Assert.Equal(1, DocumentService.Count(DocumentScope.Ignored));
        Assert.DoesNotContain("Scan vom Drucker", Titles(DocumentScope.All));
        var refused = await Assert.ThrowsAsync<BusinessException>(() => DocumentService.ReviewAsync([document.Id]));
        Assert.Contains("ignoriert", refused.Message, StringComparison.Ordinal);
        Assert.Equal(1, await DocumentService.SetIgnoredAsync([document.Id], ignored: false));
        Assert.Equal(1, DocumentService.Count(DocumentScope.Inbox));
        Assert.Equal("pending", (string?)_server.LastChange!["review"]);
    }

    [Fact]
    public async Task A_document_is_taken_over_into_a_storage_location_but_not_while_matpaper_reads_it()
    {
        _server.UseCurrentMatPaper();
        var found = AddPending("Gefundene Datei", document =>
        {
            document["found"] = true;
            document["processing"] = "deferred";
        });
        await OpenAsync();
        var locations = await DocumentService.ListStorageLocationsAsync();
        Assert.Equal(["NAS Archiv", "Google Drive"], locations.Select(location => location.Name));
        Assert.True(locations[0].IsDefault);

        // MatPaper still reads the scan: it cannot be taken over
        _server.Document("Scan vom Drucker")["processing"] = "running";
        _server.Touch(_server.Document("Scan vom Drucker"));
        await Task.Delay(20);
        await LibraryService.PollAsync();
        var scan = Find("Scan vom Drucker")!;
        Assert.True(scan.Remote!.IsBeingRead);
        var input = new DocumentInput { Id = scan.Id, Title = scan.Meta.Title, Reviewed = true };
        var reading = await Assert.ThrowsAsync<BusinessException>(() => DocumentService.SaveAsync(input));
        Assert.Contains("liest", reading.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.ReviewAsync([scan.Id]));

        // read: into "Google Drive", the found file stays where it lies
        _server.Document("Scan vom Drucker")["processing"] = "done";
        _server.Touch(_server.Document("Scan vom Drucker"));
        await Task.Delay(20);
        await LibraryService.PollAsync();
        var saved = await DocumentService.SaveAsync(input with { StorageLocationId = 3, Filing = FilingMode.KeepPlace });
        Assert.True(saved.Meta.Reviewed);
        Assert.Equal("Google Drive", saved.Remote!.StorageLocation);
        Assert.Equal(3, (long)_server.LastChange!["storageLocation"]!);
        Assert.Equal("keep", (string?)_server.LastChange!["filingMode"]);
        Assert.Contains("Scan vom Drucker", Titles(DocumentScope.All));
        Assert.DoesNotContain("Scan vom Drucker", Titles(DocumentScope.Inbox));

        // a found file nobody started: "Texterkennung starten", then by the template of its location
        var file = Find("Gefundene Datei")!;
        Assert.Equal(DocumentProcessing.Deferred, file.Remote!.Processing);
        file = await DocumentService.StartRecognitionAsync(file.Id);
        Assert.Equal(DocumentProcessing.Queued, file.Remote!.Processing);
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.StartRecognitionAsync(file.Id));
        Assert.Equal("queued", (string?)found["processing"]);
    }

    [Fact]
    public async Task The_bin_of_matpaper_lists_and_restores_but_is_never_emptied()
    {
        _server.UseCurrentMatPaper();
        await OpenAsync();
        Assert.True(DocumentService.HasTrash);
        Assert.False(DocumentService.CanEmptyTrash);
        var strom = Find("Stromabrechnung 2025")!;
        await DocumentService.TrashAsync([strom.Id]);
        Assert.Null(Find("Stromabrechnung 2025"));

        var entry = Assert.Single(await DocumentService.ListTrashAsync());
        Assert.Equal("Stromabrechnung 2025", entry.Title);
        Assert.Contains("Stadtwerke", entry.OriginalPath, StringComparison.Ordinal);
        Assert.Contains(_server.Requests, line => line.Contains("review=deleted", StringComparison.Ordinal));

        await DocumentService.RestoreAsync([entry]);
        Assert.NotNull(Find("Stromabrechnung 2025"));
        Assert.Empty(await DocumentService.ListTrashAsync());
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.EmptyTrashAsync());

        // somebody else's document: only its owner or an administrator deletes it
        _server.Document("Stromabrechnung 2025")["isOwner"] = false;
        _server.Touch(_server.Document("Stromabrechnung 2025"));
        await Task.Delay(20);
        await LibraryService.PollAsync();
        var foreign = await Assert.ThrowsAsync<BusinessException>(() => DocumentService.TrashAsync([Find("Stromabrechnung 2025")!.Id]));
        Assert.Contains("gehört", foreign.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Delete_and_block_goes_to_matpaper_and_only_an_administrator_manages_the_blocklist()
    {
        _server.UseCurrentMatPaper();
        await OpenAsync();
        Assert.True(DocumentService.CanBlock);
        Assert.False(DocumentService.CanManageBlocklist);
        var strom = Find("Stromabrechnung 2025")!;
        await DocumentService.BlockAsync([strom.Id]);
        Assert.Null(Find("Stromabrechnung 2025"));
        Assert.Contains(_server.Requests, line => line == $"DELETE /api/v1/documents/{strom.RemoteId}?block=true");
        Assert.Single(_server.Blocklist);

        // not an administrator: no list, no release
        Assert.Empty(await DocumentService.ListBlockedAsync());
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.ReleaseBlockedAsync([new BlockedEntry { Id = "5" }]));

        // an administrator sees the blocklist and releases
        LibraryService.Close();
        _server.IsAdmin = true;
        await LibraryService.OpenAsync(LibraryService.List()[0].Id);
        Assert.True(DocumentService.CanManageBlocklist);
        var blocked = Assert.Single(await DocumentService.ListBlockedAsync());
        Assert.Equal("Stromabrechnung 2025", blocked.Name);
        Assert.Equal("Anna", blocked.BlockedBy);
        await DocumentService.ReleaseBlockedAsync([blocked]);
        Assert.Empty(_server.Blocklist);

        // an upload MatPaper answers "blocked" is told as gesperrt; "nostorage" fails with a reason
        var folder = _data.MakeTree("Neu", new Dictionary<string, string>());
        var file = Path.Combine(folder, "Werbung.pdf");
        File.WriteAllBytes(file, SampleDocuments.WritePdf(SampleDocuments.All[7]));
        _server.BlockedUploads.Add(Core.Files.ContentHash.Of(file));
        var result = await ImportService.AddAsync([file]);
        Assert.Equal([file], result.Blocked);
        Assert.Empty(result.Failed);

        _server.BlockedUploads.Clear();
        _server.NoStorage = true;
        result = await ImportService.AddAsync([file]);
        Assert.Contains("Speicherort", Assert.Single(result.Failed), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_names_are_matpapers_with_all_their_fields_and_its_rules()
    {
        _server.UseCurrentMatPaper();
        await OpenAsync();
        Assert.True(CatalogService.CanEdit);
        Assert.True(CatalogService.HasContacts);
        Assert.False(CatalogService.CanEditKind(CatalogKind.DocumentType));
        var stadtwerke = CatalogService.Find(CatalogKind.Correspondent, "Stadtwerke")!;
        Assert.Equal("Stadtwerke, SWM", stadtwerke.MatchPattern);
        Assert.Equal("info@stadtwerke.de", stadtwerke.Email);

        // a new correspondent with match words, e-mail, phone, address, notes
        var created = await CatalogService.SaveAsync(new CatalogInput
        {
            Kind = CatalogKind.Correspondent, Name = "Hausverwaltung Nord", MatchPattern = "HV Nord, Hausverwaltung", Email = "info@hv-nord.de", Phone = "040 123",
            Address = "Hafenstraße 1, Hamburg", Notes = "Nebenkosten",
        });
        Assert.Equal("info@hv-nord.de", created.Email);
        var onServer = _server.Names["correspondents"].Single(entry => (string)entry["name"]! == "Hausverwaltung Nord");
        Assert.Equal("HV Nord, Hausverwaltung", (string?)onServer["matchPattern"]);
        Assert.Equal("Hafenstraße 1, Hamburg", (string?)onServer["address"]);

        // ThixPaper's own matching has MatPaper's match words
        Assert.Equal("Hausverwaltung Nord", Core.Documents.DocumentAnalyzer.FindCorrespondent("Ihre HV Nord informiert", CatalogService.List(CatalogKind.Correspondent)));

        // a rename keeps the documents (MatPaper points them at the entry): no PATCH, the index shows the new name
        var patches = _server.Requests.Count(line => line.StartsWith("PATCH /api/v1/documents", StringComparison.Ordinal));
        await CatalogService.SaveAsync(new CatalogInput { Kind = CatalogKind.Correspondent, OriginalName = "Stadtwerke", Name = "Stadtwerke Köln", MatchPattern = "Stadtwerke" });
        Assert.Equal("Stadtwerke Köln", Find("Stromabrechnung 2025")!.Meta.Correspondent);
        Assert.Equal(patches, _server.Requests.Count(line => line.StartsWith("PATCH /api/v1/documents", StringComparison.Ordinal)));
        Assert.Contains(_server.Requests, line => line == "PATCH /api/v1/correspondents/7");

        // a name in use, a wrong e-mail: at the field
        var twin = await Assert.ThrowsAsync<BusinessException>(() => CatalogService.SaveAsync(new CatalogInput { Kind = CatalogKind.Tag, Name = "finanzamt" }));
        Assert.Equal(nameof(CatalogInput.Name), twin.Field);
        var mail = await Assert.ThrowsAsync<BusinessException>(() => CatalogService.SaveAsync(new CatalogInput { Kind = CatalogKind.Correspondent, Name = "X", Email = "kein-mail" }));
        Assert.Equal(nameof(CatalogInput.Email), mail.Field);

        // tags with colour, deleted
        await CatalogService.SaveAsync(new CatalogInput { Kind = CatalogKind.Tag, Name = "Versicherung", Color = "#1565C0" });
        Assert.Equal("#1565c0", (string?)_server.Names["tags"].Single(entry => (string)entry["name"]! == "Versicherung")["color"]);
        await CatalogService.DeleteAsync(CatalogKind.Tag, "Versicherung");
        Assert.Null(CatalogService.Find(CatalogKind.Tag, "Versicherung"));

        // document types are the administrators'; a project of somebody else stays theirs; "gemeinsam"
        await Assert.ThrowsAsync<BusinessException>(() => CatalogService.SaveAsync(new CatalogInput { Kind = CatalogKind.DocumentType, Name = "Bescheid" }));
        var garden = CatalogService.Find(CatalogKind.Project, "Gartenhaus")!;
        Assert.False(garden.CanEdit);
        Assert.True(garden.IsCommon);
        Assert.Equal("Bernd", garden.Owner);
        await Assert.ThrowsAsync<BusinessException>(() => CatalogService.SaveAsync(new CatalogInput { Kind = CatalogKind.Project, OriginalName = "Gartenhaus", Name = "Garten" }));
        await Assert.ThrowsAsync<BusinessException>(() => CatalogService.DeleteAsync(CatalogKind.Project, "Gartenhaus"));
        var project = await CatalogService.SaveAsync(new CatalogInput { Kind = CatalogKind.Project, OriginalName = "Renovierung", Name = "Renovierung", Color = "#ef6c00", IsCommon = true });
        Assert.True(project.IsCommon);

        // on a document: only an existing project; a new type only by an administrator
        var strom = Find("Stromabrechnung 2025")!;
        var input = new DocumentInput { Id = strom.Id, Title = strom.Meta.Title, Date = strom.Meta.Date, Correspondent = strom.Meta.Correspondent, DocumentType = strom.Meta.DocumentType, Tags = strom.Meta.Tags, GrossAmount = strom.Meta.GrossAmount, Currency = "EUR" };
        var newProject = await Assert.ThrowsAsync<BusinessException>(() => DocumentService.SaveAsync(input with { Project = "Umzug" }));
        Assert.Equal(nameof(DocumentInput.Project), newProject.Field);
        var newType = await Assert.ThrowsAsync<BusinessException>(() => DocumentService.SaveAsync(input with { DocumentType = "Bescheid" }));
        Assert.Equal(nameof(DocumentInput.DocumentType), newType.Field);
        Assert.Equal("Renovierung", (await DocumentService.SaveAsync(input with { Project = "Renovierung" })).Meta.Project);
    }

    [Fact]
    public async Task An_administrator_makes_document_types()
    {
        _server.UseCurrentMatPaper();
        _server.IsAdmin = true;
        await OpenAsync();
        Assert.True(CatalogService.CanEditKind(CatalogKind.DocumentType));
        var type = await CatalogService.SaveAsync(new CatalogInput { Kind = CatalogKind.DocumentType, Name = "Bescheid", MatchPattern = "Bescheid, Festsetzung" });
        Assert.Equal("Bescheid, Festsetzung", type.MatchPattern);
        Assert.Contains(_server.Names["document-types"], entry => (string)entry["name"]! == "Bescheid");
    }

    [Fact]
    public async Task The_facts_of_an_e_invoice_its_xml_the_owner_and_rights_come_along()
    {
        _server.UseCurrentMatPaper();
        var strom = _server.Document("Stromabrechnung 2025");
        strom["invoice"] = new JsonObject
        {
            ["gross"] = 119m, ["currency"] = "EUR", ["fromEInvoice"] = true, ["hasXml"] = true, ["sellerVatId"] = "DE123456789", ["sellerIban"] = "DE02120300000000202051",
            ["buyerName"] = "Anna Beispiel", ["buyerReference"] = "04011000-12345-34",
        };
        strom["isCommon"] = true;
        _server.Document("Scan vom Drucker")["canEdit"] = false;
        await OpenAsync();

        var document = Find("Stromabrechnung 2025")!;
        Assert.Equal("DE123456789", document.Remote!.SellerVatId);
        Assert.Equal("DE02120300000000202051", document.Remote.SellerIban);
        Assert.Equal("Anna Beispiel", document.Remote.BuyerName);
        Assert.Equal("04011000-12345-34", document.Remote.BuyerReference);
        Assert.True(document.Remote.HasXml);
        Assert.True(document.Remote.IsCommon);
        Assert.Equal("Anna", document.Remote.Owner);
        Assert.Equal("NAS Archiv", document.Remote.StorageLocation);

        var target = Path.Combine(_data.Folder, "rechnung.xml");
        await DocumentService.SaveEInvoiceXmlAsync(document.Id, target);
        Assert.Equal("<Invoice>XRechnung</Invoice>", await File.ReadAllTextAsync(target));
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.SaveEInvoiceXmlAsync(Find("Scan vom Drucker")!.Id, target));

        // a document the person may only see
        var scan = Find("Scan vom Drucker")!;
        Assert.False(scan.CanEdit);
        var refused = await Assert.ThrowsAsync<BusinessException>(() => DocumentService.SaveAsync(new DocumentInput { Id = scan.Id, Title = "Anders" }));
        Assert.Contains("nur ansehen", refused.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.ChangeTagAsync([scan.Id], "Privat", add: true));
    }

    [Fact]
    public async Task Public_links_are_made_listed_and_ended_by_the_owner()
    {
        _server.UseCurrentMatPaper();
        await OpenAsync();
        Assert.True(DocumentService.CanShare);
        var strom = Find("Stromabrechnung 2025")!;
        Assert.Empty(await DocumentService.ListShareLinksAsync(strom.Id));

        var link = await DocumentService.CreateShareLinkAsync(strom.Id, DateOnly.FromDateTime(DateTime.Today.AddDays(30)));
        Assert.StartsWith(FakeMatPaper.Server + "/Share/", link.Url, StringComparison.Ordinal);
        Assert.NotNull(link.Expires);
        var forGood = await DocumentService.CreateShareLinkAsync(strom.Id, null);
        Assert.Null(forGood.Expires);
        Assert.Equal([forGood.Id, link.Id], (await DocumentService.ListShareLinksAsync(strom.Id)).Select(each => each.Id));

        var past = await Assert.ThrowsAsync<BusinessException>(() => DocumentService.CreateShareLinkAsync(strom.Id, DateOnly.FromDateTime(DateTime.Today.AddDays(-1))));
        Assert.Equal("Expires", past.Field);

        await DocumentService.DeleteShareLinkAsync(strom.Id, link.Id);
        Assert.Equal([forGood.Id], (await DocumentService.ListShareLinksAsync(strom.Id)).Select(each => each.Id));

        // not the owner
        _server.Document("Scan vom Drucker")["isOwner"] = false;
        _server.Touch(_server.Document("Scan vom Drucker"));
        await Task.Delay(20);
        await LibraryService.PollAsync();
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.CreateShareLinkAsync(Find("Scan vom Drucker")!.Id, null));
    }

    [Fact]
    public async Task The_next_archive_number_comes_from_matpaper_and_archive_numbers_can_be_off()
    {
        _server.UseCurrentMatPaper();
        await OpenAsync();
        Assert.True(DocumentService.HasArchiveNumbers);
        var next = await DocumentService.NextArchiveNumberAsync();
        Assert.Equal(118, next.Number);
        Assert.Equal("ASN 00118", next.Text);

        LibraryService.Close();
        _server.ArchiveNumbersEnabled = false;
        await LibraryService.OpenAsync(LibraryService.List()[0].Id);
        Assert.False(DocumentService.HasArchiveNumbers);
        var off = await Assert.ThrowsAsync<BusinessException>(() => DocumentService.NextArchiveNumberAsync());
        Assert.Equal(nameof(DocumentInput.ArchiveSerialNumber), off.Field);
    }

    [Fact]
    public async Task An_upload_brings_its_title_and_makes_new_names()
    {
        _server.UseCurrentMatPaper();
        await OpenAsync();
        var folder = _data.MakeTree("Neu", new Dictionary<string, string>());
        var file = Path.Combine(folder, "Kaufvertrag.pdf");
        File.WriteAllBytes(file, SampleDocuments.WritePdf(SampleDocuments.All[4]));

        var result = await ImportService.AddAsync([file], ["Auto"]);
        Assert.Single(result.Added);
        Assert.Equal(["Kaufvertrag"], _server.LastUpload["title"]);
        Assert.Equal(["true"], _server.LastUpload["createNames"]);
        Assert.Equal(["Auto"], _server.LastUpload["tag"]);

        // MatPaper has it already: told as a duplicate, not as a failure
        SettingsService.Update(settings => settings with { ImportSkipsDuplicates = false });
        var again = await ImportService.AddAsync([file]);
        Assert.Equal([file], again.Duplicates);
        Assert.Empty(again.Failed);
    }

    [Fact]
    public async Task An_older_matpaper_keeps_todays_behaviour()
    {
        AddPending("Werbung", document => document["review"] = "ignored");
        await OpenAsync();
        Assert.DoesNotContain(_server.Requests, line => line.Contains("view=web", StringComparison.Ordinal));
        Assert.Contains(_server.Requests, line => line.Contains("review=any", StringComparison.Ordinal));
        Assert.False(DocumentService.HasLibraryInbox);
        Assert.False(DocumentService.HasTrash);
        Assert.False(DocumentService.CanBlock);
        Assert.False(DocumentService.CanShare);
        Assert.False(CatalogService.CanEdit);
        Assert.True(DocumentService.HasArchiveNumbers);

        // an ignored document is not filed, also here
        Assert.Equal(["Werbung"], Titles(DocumentScope.Ignored));
        Assert.DoesNotContain("Werbung", Titles(DocumentScope.All));
        Assert.Equal(1, DocumentService.Count(DocumentScope.Inbox));

        // ThixPaper's own suggestions stay for the inbox of an older MatPaper
        await TextService.WaitForAllAsync(CancellationToken.None);
        Assert.Equal("Telefonica Nord", DocumentService.Suggest(Find("Scan vom Drucker")!.Id).Correspondent);
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.SetIgnoredAsync([Find("Scan vom Drucker")!.Id], ignored: true));
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.CreateShareLinkAsync(Find("Scan vom Drucker")!.Id, null));

        // the upload sends no title
        var folder = _data.MakeTree("Neu", new Dictionary<string, string>());
        var file = Path.Combine(folder, "Brief.pdf");
        File.WriteAllBytes(file, SampleDocuments.WritePdf(SampleDocuments.All[5]));
        await ImportService.AddAsync([file]);
        Assert.False(_server.LastUpload.ContainsKey("title"));
        Assert.Empty(await DocumentService.ListStorageLocationsAsync());
    }
}
