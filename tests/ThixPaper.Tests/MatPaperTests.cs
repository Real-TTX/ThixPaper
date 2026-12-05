using ThixPaper.Core.Business;
using ThixPaper.Core.Models;
using ThixPaper.Core.Sources;

namespace ThixPaper.Tests;

/// <summary>
/// A library in MatPaper against <see cref="FakeMatPaper"/>: the key checked, the documents listed with MatPaper's metadata, its text used for the search, tags and
/// amounts changed through PATCH, the fields MatPaper keeps for itself refused, an upload landing in MatPaper's inbox (a duplicate told), the changes of another
/// device taken by <c>changedSince</c>, a key that may only read, an unreachable server.
/// </summary>
public sealed class MatPaperTests : IDisposable
{
    private readonly TestData _data = new();
    private readonly FakeMatPaper _server = new();

    public MatPaperTests()
    {
        MatPaperClient.HandlerForTests = () => _server;
    }

    public void Dispose()
    {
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
        Assert.False(DocumentService.CanChangeFiling);
        Assert.False(DocumentService.HasTrash);
        Assert.Contains(CatalogService.List(CatalogKind.Correspondent), entry => entry.Name == "Telefonica Nord");

        await TextService.WaitForAllAsync(CancellationToken.None);
        Assert.Equal("Stromabrechnung 2025", Assert.Single(DocumentService.Query(new DocumentQuery { Filter = new DocumentFilter { Text = "kwh" } }).Items).DisplayTitle);

        var file = await DocumentService.GetLocalFileAsync(strom.Id);
        Assert.Equal(_server.Contents[100].File, await File.ReadAllBytesAsync(file));
    }

    [Fact]
    public async Task Tags_and_amounts_go_to_matpaper_but_the_filing_stays_there()
    {
        await OpenAsync();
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
