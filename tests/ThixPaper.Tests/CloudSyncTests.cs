using ThixPaper.Core.Business;
using ThixPaper.Core.Infrastructure;
using ThixPaper.Core.Models;

namespace ThixPaper.Tests;

/// <summary>
/// ThixCloud (MatCloud, app "paper"): the libraries of one computer appear on the other – never a password or API key – and a deletion is a tombstone.
/// Against <see cref="FakeCloud"/>.
/// </summary>
public sealed class CloudSyncTests : IDisposable
{
    private const string Server = "https://cloud.example.com";
    private readonly TestData _data = new();
    private readonly FakeCloud _cloud = new();

    public CloudSyncTests()
    {
        CloudClient.HandlerForTests = () => _cloud;
    }

    public void Dispose() => _data.Dispose();

    [Fact]
    public async Task Libraries_reach_the_other_computer_without_their_secrets()
    {
        var nas = _data.Samples("NAS");
        await CloudSyncService.ConnectAsync(Server, FakeCloud.UserName, FakeCloud.Password, "Anna-PC");
        var library = LibraryService.Save(new LibraryInput { Name = "Familienfotos", Kind = LibraryKind.Folder, FolderPath = nas });
        LibraryService.Save(new LibraryInput { Name = "Archiv", Kind = LibraryKind.NetworkShare, ShareAddress = @"\\nas\archiv", UserName = "anna", Password = "nas-geheim" });
        LibraryService.Save(new LibraryInput { Name = "Büro", Kind = LibraryKind.MatPaper, ServerUrl = "https://paper.example.com", ApiKey = "mp_geheim", PathTemplate = "" });
        await CloudSyncService.SyncOnceAsync();

        Assert.DoesNotContain(_cloud.Live("libraries"), item => item.Data!.Contains("nas-geheim", StringComparison.Ordinal));
        Assert.DoesNotContain(_cloud.Live("libraries"), item => item.Data!.Contains("mp_geheim", StringComparison.Ordinal));
        Assert.Equal(3, _cloud.Live("libraries").Count);

        _data.UseComputer("ben-pc");
        CloudSyncService.ResetForTests();
        await CloudSyncService.ConnectAsync(Server, FakeCloud.UserName, FakeCloud.Password, "Ben-Laptop");
        await CloudSyncService.SyncOnceAsync();

        Assert.Equal(["Archiv", "Büro", "Familienfotos"], LibraryService.List().Select(each => each.Name).Order());
        Assert.False(LibraryService.List().Single(each => each.Name == "Archiv").HasSecret, "the password stays on Anna's computer");
        Assert.Equal(nas, LibraryService.Find(library.Id)!.FolderPath);
        Assert.False(LibraryService.List().Single(each => each.Name == "Büro").HasSecret, "the API key stays on Anna's computer");
        Assert.Equal(Library.DefaultPathTemplate, LibraryService.Find(library.Id)!.PathTemplate);
    }

    [Fact]
    public async Task A_removed_library_goes_on_every_computer_but_its_documents_stay()
    {
        var nas = _data.Samples("NAS");
        await CloudSyncService.ConnectAsync(Server, FakeCloud.UserName, FakeCloud.Password, "Anna-PC");
        var library = LibraryService.Save(new LibraryInput { Name = "Familienfotos", Kind = LibraryKind.Folder, FolderPath = nas });
        await CloudSyncService.SyncOnceAsync();

        _data.UseComputer("ben-pc");
        CloudSyncService.ResetForTests();
        await CloudSyncService.ConnectAsync(Server, FakeCloud.UserName, FakeCloud.Password, "Ben-Laptop");
        await CloudSyncService.SyncOnceAsync();
        LibraryService.Delete(library.Id);
        await CloudSyncService.SyncOnceAsync();

        _data.UseComputer("anna-pc");
        CloudSyncService.ResetForTests();
        await CloudSyncService.SyncOnceAsync();
        Assert.Empty(LibraryService.List());
        Assert.Equal(15, Directory.GetFiles(nas, "*.pdf", SearchOption.AllDirectories).Count(file => !file.Contains(".thixpaper", StringComparison.Ordinal)));
    }
}
