using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ThixPaper.Controls;
using ThixPaper.Core.Business;
using ThixPaper.Core.Models;
using ThixPaper.Dialogs;

namespace ThixPaper.UiTests;

/// <summary>
/// The pages of a library in a MatPaper of today, rendered headless: a document of its inbox (MatPaper's suggestion note, its proposals filling the field, the
/// storage location, "Ignorieren" and back, the ignored ones in the inbox's filter, no taking over while MatPaper reads), the catalog form of a correspondent
/// with match words and e-mail and a type read-only for somebody who is no administrator, the public links of a document, the e-invoice facts with the XML,
/// the next archive number, the bin without "Papierkorb leeren" and the blocklist of a person who is no administrator.
/// </summary>
public sealed class MatPaperPageTests : IDisposable
{
    private readonly TestData _data = new();
    private readonly Tests.FakeMatPaper _server = new Tests.FakeMatPaper().UseCurrentMatPaper();
    private readonly List<string> _copied = [];

    public MatPaperPageTests()
    {
        Core.Sources.MatPaperClient.HandlerForTests = () => _server;
        Ui.CopyForTests = _copied.Add;
    }

    public void Dispose()
    {
        Ui.CopyForTests = null;
        FilePicker.SaveAnswerForTests = null;
        _data.Dispose();
    }

    private static async Task<MainWindow> OpenAsync()
    {
        var library = LibraryService.Save(new LibraryInput { Name = "MatPaper", Kind = LibraryKind.MatPaper, ServerUrl = Tests.FakeMatPaper.Server, ApiKey = Tests.FakeMatPaper.WriteKey });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        return await TestData.WindowAsync();
    }

    private static DocumentRecord Document(string title) =>
        DocumentService.Query(new DocumentQuery { Scope = DocumentScope.Inbox, PageSize = 500 }).Items
            .Concat(DocumentService.Query(new DocumentQuery { PageSize = 500 }).Items)
            .Concat(DocumentService.Query(new DocumentQuery { Scope = DocumentScope.Ignored, PageSize = 500 }).Items)
            .First(document => document.Meta.Title == title);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static string Text(Button button) => button.Content is IconLabel label ? label.Text : button.Content?.ToString() ?? "";

    [AvaloniaFact]
    public async Task A_document_of_matpapers_inbox_shows_its_suggestion_and_proposals_and_is_ignored()
    {
        var scan = _server.Document("Scan vom Drucker");
        scan["correspondent"] = new JsonObject { ["id"] = 8, ["name"] = "Telefonica Nord" };
        _server.Suggestions[(long)scan["id"]!] = new JsonObject
        {
            ["correspondents"] = new JsonArray("Muster Energie GmbH"),
            ["existingCorrespondent"] = null,
            ["archiveSerialNumber"] = 117,
        };
        var window = await OpenAsync();
        var document = Document("Scan vom Drucker");
        window.ShowDocument(document.Id, [document.Id]);
        var page = window.DocumentPage;
        await TestData.UntilAsync(() => page.Proposals.Children.Count == 2, "MatPaper's proposals");

        Assert.True(page.LibraryCard.IsVisible);
        Assert.False(page.SuggestionCard.IsVisible); // no suggestions of ThixPaper's own
        Assert.Equal("Vom MatPaper-Server vorgeschlagen", page.LibraryTitle.Text);
        Assert.Equal("Telefonica Nord", page.CorrespondentBox.Value);
        Assert.Equal(2, page.StorageLocationBox.ItemCount);
        Assert.Equal("NAS Archiv", page.StorageLocationBox.SelectedItem);
        Assert.True(page.ReviewButton.IsVisible);

        // one click fills the field
        var proposal = page.Proposals.Children.OfType<Button>().Single(button => Text(button) == "Neuer Korrespondent: Muster Energie GmbH");
        Click(proposal);
        Assert.Equal("Muster Energie GmbH", page.CorrespondentBox.Value);
        Click(page.Proposals.Children.OfType<Button>().Single(button => Text(button).StartsWith("Archivnummer", StringComparison.Ordinal)));
        Assert.Equal("117", page.ArchiveNumberBox.Text);

        // ignored: out of the inbox, "Wiederherstellen" brings it back
        Click(page.IgnoreButton);
        await TestData.UntilAsync(() => page.Document?.IsIgnored == true, "ignored");
        Assert.Equal("Ignoriert", page.LibraryTitle.Text);
        Assert.True(page.UnignoreButton.IsVisible);
        Assert.False(page.ReviewButton.IsVisible);
        Assert.Equal("ignored", (string?)_server.LastChange!["review"]);

        window.ShowDocuments(DocumentScope.Inbox);
        await TestData.SettleAsync();
        Assert.True(window.DocumentsPage.InboxView.IsVisible);
        Assert.Equal(0, window.DocumentsPage.List.ItemCount);
        window.DocumentsPage.InboxView.SelectedIndex = 1;
        await TestData.SettleAsync();
        Assert.Equal(1, window.DocumentsPage.List.ItemCount);

        window.ShowDocument(document.Id, [document.Id]);
        await TestData.SettleAsync();
        Click(window.DocumentPage.UnignoreButton);
        await TestData.UntilAsync(() => window.DocumentPage.Document?.IsIgnored == false, "back in the inbox");
        Assert.True(window.DocumentPage.ReviewButton.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_document_matpaper_still_reads_cannot_be_taken_over()
    {
        _server.Document("Scan vom Drucker")["processing"] = "running";
        var window = await OpenAsync();
        var document = Document("Scan vom Drucker");
        window.ShowDocument(document.Id, [document.Id]);
        await TestData.SettleAsync();
        Assert.True(window.DocumentPage.ReviewButton.IsVisible);
        Assert.False(window.DocumentPage.ReviewButton.IsEnabled);
        Assert.Contains("liest den Text noch", window.DocumentPage.LibraryText.Text, StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_catalog_form_of_a_matpaper_correspondent_has_its_match_words_and_contacts()
    {
        var window = await OpenAsync();
        window.ShowCatalogForm(CatalogKind.Correspondent, "Stadtwerke");
        await TestData.SettleAsync();
        var form = window.CatalogForm;
        Assert.Equal("Stadtwerke, SWM", form.MatchBox.Text);
        Assert.True(form.EmailBox.IsEffectivelyVisible);
        Assert.Equal("info@stadtwerke.de", form.EmailBox.Text);
        Assert.True(form.SaveButton.IsEnabled);

        form.MatchBox.Text = "Stadtwerke, SWM, Stadtwerk";
        form.PhoneBox.Text = "0341 1234";
        Click(form.SaveButton);
        await TestData.UntilAsync(() => (string?)_server.Names["correspondents"].Single(entry => (int)entry["id"]! == 7)["phone"] == "0341 1234", "saved in MatPaper");
        Assert.Equal("Stadtwerke, SWM, Stadtwerk", (string?)_server.Names["correspondents"].Single(entry => (int)entry["id"]! == 7)["matchPattern"]);

        // a wrong e-mail at its field
        window.ShowCatalogForm(CatalogKind.Correspondent, null);
        await TestData.SettleAsync();
        window.CatalogForm.NameBox.Text = "Neu";
        window.CatalogForm.EmailBox.Text = "kein-mail";
        Click(window.CatalogForm.SaveButton);
        await TestData.UntilAsync(() => window.CatalogForm.Fields.Find(nameof(CatalogInput.Email))?.Error is not null, "the error at the e-mail");

        // a document type: the administrators'
        window.ShowCatalogForm(CatalogKind.DocumentType, "Rechnung");
        await TestData.SettleAsync();
        Assert.False(window.CatalogForm.SaveButton.IsEnabled);
        Assert.False(window.CatalogForm.EmailBox.IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_public_links_of_a_document_are_made_copied_and_listed()
    {
        var window = await OpenAsync();
        var strom = Document("Stromabrechnung 2025");
        window.ShowDocument(strom.Id, [strom.Id]);
        var page = window.DocumentPage;
        page.Tabs.SelectedIndex = 3;
        await TestData.UntilAsync(() => page.ShareLinks.Children.Count == 1, "the empty list of links");
        Assert.True(page.SharePanel.IsVisible);
        Assert.Contains(page.ShareLinks.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Noch kein Link.");

        page.ShareExpiresBox.Text = DateTime.Today.AddDays(10).ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture);
        Click(page.CreateLinkButton);
        await TestData.UntilAsync(() => page.ShareLinks.Children.OfType<DockPanel>().Any(), "the new link");
        var link = Assert.Single(_server.ShareLinks);
        Assert.Equal([(string)link["url"]!], _copied);
        Assert.Contains(page.ShareLinks.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.StartsWith("gültig bis", StringComparison.Ordinal) == true);
        Assert.Contains(page.FileFacts.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "NAS Archiv");

        // a past day is told at its field
        page.ShareExpiresBox.Text = DateTime.Today.AddDays(-2).ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture);
        Click(page.CreateLinkButton);
        await TestData.SettleAsync();
        Assert.Single(_server.ShareLinks);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_e_invoice_facts_the_xml_and_the_next_archive_number_show()
    {
        _server.Document("Stromabrechnung 2025")["invoice"] = new JsonObject
        {
            ["gross"] = 119m, ["currency"] = "EUR", ["fromEInvoice"] = true, ["hasXml"] = true, ["sellerVatId"] = "DE123456789", ["sellerIban"] = "DE02120300000000202051",
        };
        var window = await OpenAsync();
        var strom = Document("Stromabrechnung 2025");
        window.ShowDocument(strom.Id, [strom.Id]);
        await TestData.SettleAsync();
        var page = window.DocumentPage;
        Assert.True(page.InvoiceFacts.IsVisible);
        Assert.Contains(page.InvoiceFacts.Children.OfType<StackPanel>().SelectMany(panel => panel.Children.OfType<SelectableTextBlock>()), text => text.Text == "DE123456789");
        Assert.True(page.SaveXmlButton.IsVisible);

        var target = Path.Combine(_data.Folder, "strom.xml");
        FilePicker.SaveAnswerForTests = _ => target;
        Click(page.SaveXmlButton);
        await TestData.UntilAsync(() => File.Exists(target), "the XML saved");

        Assert.True(page.ArchiveNumberField.IsVisible);
        Click(page.NextArchiveNumberButton);
        await TestData.UntilAsync(() => page.ArchiveNumberBox.Text == "118", "the next free number");
        window.Close();

        // archive numbers off in MatPaper: no field
        LibraryService.Close();
        _server.ArchiveNumbersEnabled = false;
        await LibraryService.OpenAsync(LibraryService.List()[0].Id);
        var off = await TestData.WindowAsync();
        off.ShowDocument(Document("Stromabrechnung 2025").Id, []);
        await TestData.SettleAsync();
        Assert.False(off.DocumentPage.ArchiveNumberField.IsVisible);
        off.Close();
    }

    [AvaloniaFact]
    public async Task The_bin_of_matpaper_has_no_empty_and_its_blocklist_is_an_administrators()
    {
        _server.Document("Stromabrechnung 2025")["deleted"] = true;
        var window = await OpenAsync();
        window.ShowTrash();
        await TestData.UntilAsync(() => window.TrashPage.List.Table.ItemCount == 1, "the bin of MatPaper");
        Assert.False(window.TrashPage.EmptyButton.IsVisible);

        window.ShowBlocklist();
        await TestData.SettleAsync();
        Assert.False(window.BlocklistPage.ReleaseButton.IsEnabled);
        Assert.Contains(window.BlocklistPage.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains("Administrator", StringComparison.Ordinal) == true);
        window.Close();
    }
}
