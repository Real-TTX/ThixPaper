using ThixPaper.Core.Business;
using ThixPaper.Core.Models;
using ThixPaper.Core.Sources;

namespace ThixPaper.Tests;

/// <summary>
/// A library in MatPaper against <see cref="FakeMatPaper"/>: this computer signed in through the browser (allowed, denied, an older MatPaper), the key checked, the documents listed with MatPaper's metadata, its text used for the search, tags and
/// amounts changed through PATCH, the filing (title, date, correspondent, type, inbox) and deleting of a MatPaper that can (<c>features</c>) – an older one keeps
/// them read-only –, MatPaper's thumbnails, an upload landing in MatPaper's inbox (a duplicate told), the changes of another device taken by <c>changedSince</c>,
/// a key that may only read, an unreachable server.
/// </summary>
public sealed class MatPaperTests : IDisposable
{
    private readonly TestData _data = new();
    private readonly FakeMatPaper _server = new();

    public MatPaperTests()
    {
        MatPaperClient.HandlerForTests = () => _server;
        LibraryService.SignInPollInterval = TimeSpan.Zero;
    }

    public void Dispose()
    {
        LibraryService.SignInPollInterval = null;
        LibraryService.Close();
        _data.Dispose();
    }

    private static async Task<Library> OpenAsync(string key = FakeMatPaper.WriteKey)
    {
        var account = await LibraryService.CheckMatPaperAsync(FakeMatPaper.Server, key);
        var library = LibraryService.Save(new LibraryInput { Name = "MatPaper", Kind = LibraryKind.MatPaper, ServerUrl = FakeMatPaper.Server, ApiKey = key, AccountName = account.DisplayName });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        return library;
    }

    [Fact]
    public async Task This_computer_signs_in_through_the_browser_and_gets_its_own_key()
    {
        var start = await LibraryService.StartMatPaperSignInAsync(FakeMatPaper.Server + "/");
        Assert.Equal("WXYZ-1234", start.UserCode);
        Assert.Equal(FakeMatPaper.Server + "/Account/Apps/Link?code=WXYZ-1234", start.VerificationUrl);
        Assert.Equal(Core.Infrastructure.AppInfo.MachineName, _server.DeviceName);

        var token = await LibraryService.WaitForMatPaperSignInAsync(FakeMatPaper.Server, start);
        Assert.Equal(FakeMatPaper.WriteKey, token.Token);
        Assert.Equal(2, _server.Requests.Count(line => line == "POST /api/v1/device/poll"));

        var account = await LibraryService.CheckMatPaperAsync(FakeMatPaper.Server, token.Token);
        var library = LibraryService.Save(new LibraryInput { Name = "MatPaper", Kind = LibraryKind.MatPaper, ServerUrl = FakeMatPaper.Server, ApiKey = token.Token, AccountName = account.DisplayName });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        Assert.Equal(LibraryState.Ready, LibraryService.Status.State);
        Assert.True(LibraryService.CanWrite);

        // the code was used: it gives nothing twice
        var again = await Assert.ThrowsAsync<BusinessException>(() => LibraryService.WaitForMatPaperSignInAsync(FakeMatPaper.Server, start));
        Assert.Equal(nameof(LibraryInput.ApiKey), again.Field);
    }

    [Fact]
    public async Task A_denied_sign_in_and_an_older_matpaper_are_told_and_nothing_is_saved_without_a_sign_in()
    {
        _server.DeviceAnswer = false;
        var start = await LibraryService.StartMatPaperSignInAsync(FakeMatPaper.Server);
        var denied = await Assert.ThrowsAsync<BusinessException>(() => LibraryService.WaitForMatPaperSignInAsync(FakeMatPaper.Server, start));
        Assert.Contains("abgelehnt", denied.Message, StringComparison.Ordinal);
        Assert.Equal(nameof(LibraryInput.ApiKey), denied.Field);

        _server.HasDeviceSignIn = false;
        var old = await Assert.ThrowsAsync<BusinessException>(() => LibraryService.StartMatPaperSignInAsync(FakeMatPaper.Server));
        Assert.Contains("Update", old.Message, StringComparison.Ordinal);
        Assert.Equal(nameof(LibraryInput.ServerUrl), old.Field);

        var wrongUrl = await Assert.ThrowsAsync<BusinessException>(() => LibraryService.StartMatPaperSignInAsync("paper.example.com"));
        Assert.Equal(nameof(LibraryInput.ServerUrl), wrongUrl.Field);

        var unsigned = Assert.Throws<BusinessException>(() => LibraryService.Save(new LibraryInput { Name = "MatPaper", Kind = LibraryKind.MatPaper, ServerUrl = FakeMatPaper.Server }));
        Assert.Equal(nameof(LibraryInput.ApiKey), unsigned.Field);
    }

    [Fact]
    public async Task The_documents_of_matpaper_are_listed_with_their_metadata_and_text()
    {
        var library = await OpenAsync();
        Assert.Equal("Anna", library.AccountName);
        Assert.Equal(LibraryState.Ready, LibraryService.Status.State);

        var strom = TestData.Document("Stromabrechnung 2025");
        Assert.Equal("Stadtwerke", strom.Meta.Correspondent);
        Assert.Equal(119m, strom.Meta.GrossAmount);
        Assert.True(strom.Meta.Reviewed);
        Assert.Equal(1, DocumentService.Count(DocumentScope.Inbox));
        Assert.True(DocumentService.CanChangeFiling);
        Assert.True(DocumentService.CanDelete);
        Assert.False(DocumentService.HasTrash);
        Assert.NotNull(await PreviewService.ThumbnailAsync(strom));
        Assert.Contains(_server.Requests, line => line.EndsWith("/thumbnail", StringComparison.Ordinal));
        Assert.Contains(CatalogService.List(CatalogKind.Correspondent), entry => entry.Name == "Telefonica Nord");

        await TextService.WaitForAllAsync(CancellationToken.None);
        Assert.Equal("Stromabrechnung 2025", Assert.Single(DocumentService.Query(new DocumentQuery { Filter = new DocumentFilter { Text = "kwh" } }).Items).DisplayTitle);

        var file = await DocumentService.GetLocalFileAsync(strom.Id);
        Assert.Equal(_server.Contents[100].File, await File.ReadAllBytesAsync(file));
    }

    [Fact]
    public async Task An_older_matpaper_keeps_the_filing_and_deleting_for_itself()
    {
        _server.Features.Clear();
        await OpenAsync();
        Assert.False(DocumentService.CanChangeFiling);
        Assert.False(DocumentService.CanDelete);
        var strom = TestData.Document("Stromabrechnung 2025");

        var saved = await DocumentService.SaveAsync(new DocumentInput
        {
            Id = strom.Id, Title = strom.Meta.Title, Date = strom.Meta.Date, Correspondent = strom.Meta.Correspondent, DocumentType = strom.Meta.DocumentType,
            Tags = ["Steuer"], GrossAmount = 120m, NetAmount = 100.84m, Currency = "EUR", Reviewed = true,
        });

        Assert.Equal(["Steuer"], saved.Meta.Tags);
        Assert.Equal(120m, saved.Meta.GrossAmount);
        Assert.Contains(_server.Requests, line => line.StartsWith("PATCH /api/v1/documents/100", StringComparison.Ordinal));

        var refused = await Assert.ThrowsAsync<BusinessException>(() => DocumentService.SaveAsync(new DocumentInput
        {
            Id = strom.Id, Title = "Anders", Date = strom.Meta.Date, Correspondent = strom.Meta.Correspondent, DocumentType = strom.Meta.DocumentType, Tags = ["Steuer"],
        }));
        Assert.Contains("MatPaper", refused.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<BusinessException>(() => CatalogService.SaveAsync(new CatalogInput { Kind = CatalogKind.Tag, Name = "Neu" }));
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.TrashAsync([strom.Id]));
    }

    [Fact]
    public async Task A_matpaper_with_filing_takes_title_names_and_the_inbox_and_deletes()
    {
        await OpenAsync();
        var scan = TestData.Document("Scan vom Drucker");
        var saved = await DocumentService.SaveAsync(new DocumentInput
        {
            Id = scan.Id, Title = "Mobilfunk Dezember", Date = new DateOnly(2026, 12, 5), Correspondent = "Telefonica Nord", DocumentType = "Rechnung",
            Tags = ["Haushalt"], Reviewed = true,
        });

        Assert.Equal("Mobilfunk Dezember", saved.Meta.Title);
        Assert.Equal("Telefonica Nord", saved.Meta.Correspondent);
        Assert.Equal(new DateOnly(2026, 12, 5), saved.Meta.Date);
        Assert.True(saved.Meta.Reviewed);
        Assert.Equal(0, DocumentService.Count(DocumentScope.Inbox));
        Assert.Null(DocumentService.PlannedPath(saved, new DocumentInput { Id = saved.Id, Title = "x" }));

        // a cleared date goes to MatPaper as null
        saved = await DocumentService.SaveAsync(new DocumentInput { Id = saved.Id, Title = "Mobilfunk Dezember", Correspondent = "Telefonica Nord", DocumentType = "Rechnung", Tags = ["Haushalt"] });
        Assert.Null(saved.Meta.Date);

        await DocumentService.TrashAsync([saved.Id]);
        Assert.Equal(1, DocumentService.Count(DocumentScope.All));
        Assert.Contains(_server.Requests, line => line.StartsWith("DELETE /api/v1/documents/101", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_e_invoice_keeps_its_amounts_and_a_new_tag_alone_is_made_in_matpaper()
    {
        _server.Documents[0]["invoice"]!["fromEInvoice"] = true;
        _server.Documents[0]["modified"] = "2025-03-18T08:00:00Z";
        await OpenAsync();
        var strom = TestData.Document("Stromabrechnung 2025");
        Assert.True(strom.Meta.IsEInvoice);

        // only a tag changes: no amount goes to MatPaper (it refuses every one of an e-invoice), the new tag is made there
        var saved = await DocumentService.SaveAsync(new DocumentInput
        {
            Id = strom.Id, Title = strom.Meta.Title, Date = strom.Meta.Date, Correspondent = strom.Meta.Correspondent, DocumentType = strom.Meta.DocumentType,
            Tags = [.. strom.Meta.Tags, "Nebenkosten"], GrossAmount = strom.Meta.GrossAmount, Currency = strom.Meta.Currency, Reviewed = true,
        });
        Assert.Contains("Nebenkosten", saved.Meta.Tags);
        Assert.Equal(119m, saved.Meta.GrossAmount);
        Assert.Contains("Nebenkosten", _server.KnownTags);
    }

    [Fact]
    public async Task A_text_matpaper_had_not_read_yet_is_fetched_again_when_matpaper_changed_the_document()
    {
        _server.Add("Frisch gescannt", "frisch.pdf", null, null, [], "pending", null, SampleDocuments.WritePdf(SampleDocuments.All[2]), "");
        await OpenAsync();
        await TextService.WaitForAllAsync(CancellationToken.None);
        Assert.Empty(DocumentService.Query(new DocumentQuery { Filter = new DocumentFilter { Text = "zahnreinigung" } }).Items);

        // MatPaper finished reading it: its text and a newer modified
        var fresh = _server.Documents.Single(document => (string)document["title"]! == "Frisch gescannt");
        var id = (long)fresh["id"]!;
        _server.Contents[id] = (_server.Contents[id].File, "Professionelle Zahnreinigung 95,00 EUR");
        fresh["modified"] = DateTime.UtcNow.AddMinutes(1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);

        Assert.True(await LibraryService.PollAsync());
        TextService.Kick();
        await TextService.WaitForAllAsync(CancellationToken.None);
        Assert.Equal("Frisch gescannt", Assert.Single(DocumentService.Query(new DocumentQuery { Filter = new DocumentFilter { Text = "zahnreinigung" } }).Items).DisplayTitle);
    }

    [Fact]
    public async Task An_upload_lands_in_matpapers_inbox_and_a_twin_is_told()
    {
        await OpenAsync();
        var folder = _data.MakeTree("Neu", new Dictionary<string, string>());
        var file = Path.Combine(folder, "Brief.pdf");
        File.WriteAllBytes(file, SampleDocuments.WritePdf(SampleDocuments.All[5]));

        var result = await ImportService.AddAsync([file], ["Neu"]);
        var added = Assert.Single(result.Added);
        Assert.False(added.Meta.Reviewed);
        Assert.Equal(["Neu"], added.Meta.Tags);
        Assert.Equal(2, DocumentService.Count(DocumentScope.Inbox));

        // the same content again: the index knows it already
        var again = await ImportService.AddAsync([file]);
        Assert.Single(again.Duplicates);
    }

    [Fact]
    public async Task Changes_of_another_device_come_with_changedSince()
    {
        await OpenAsync();
        _server.Add("Neuer Vertrag", "vertrag.pdf", "Stadtwerke", "Vertrag", [], "reviewed", null, SampleDocuments.WritePdf(SampleDocuments.All[1]), "Vertrag",
            DateTime.UtcNow.AddMinutes(1));

        Assert.True(await LibraryService.PollAsync());
        Assert.Equal("Vertrag", TestData.Document("Neuer Vertrag").Meta.DocumentType);
        Assert.Contains(_server.Requests, line => line.Contains("changedSince=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_read_key_only_reads_and_a_wrong_key_is_told_at_its_field()
    {
        await OpenAsync(FakeMatPaper.ReadKey);
        Assert.False(LibraryService.CanWrite);
        var strom = TestData.Document("Stromabrechnung 2025");
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.ChangeTagAsync([strom.Id], "Steuer", add: true));

        var wrong = await Assert.ThrowsAsync<BusinessException>(() => LibraryService.CheckMatPaperAsync(FakeMatPaper.Server, "mp_falsch"));
        Assert.Equal(nameof(LibraryInput.ApiKey), wrong.Field);
    }

    [Fact]
    public async Task An_unreachable_matpaper_leaves_the_library_offline_with_what_the_index_knows()
    {
        var library = await OpenAsync();
        LibraryService.Close();
        _server.IsDown = true;

        await LibraryService.OpenAsync(library.Id);
        Assert.Equal(LibraryState.Offline, LibraryService.Status.State);
        Assert.Equal(2, DocumentService.Count(DocumentScope.All));
    }
}
