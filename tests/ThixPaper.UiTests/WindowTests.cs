using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using MatDesktop;
using ThixPaper.Controls;
using ThixPaper.Core.Business;
using ThixPaper.Core.Files;
using ThixPaper.Core.Models;
using ThixPaper.Pages;

namespace ThixPaper.UiTests;

/// <summary>
/// The window rendered headless: the first start without a library, the documents as tiles and as a list with the toolbar filtering, the menu with the names of
/// the catalog, a document of the inbox taken over (filed by the template), the forms with their errors at the field, a saved search in the menu, files added
/// through the file dialog, the trash, a MatPaper library read-only where MatPaper decides, the keys, and every picture of the snapshot in light and dark.
/// </summary>
public sealed class WindowTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [AvaloniaFact]
    public async Task Anwendung_ins_Tray_minimieren_turned_off_takes_the_tray_icon_away_and_closing_ends_ThixPaper()
    {
        var icon = new Avalonia.Controls.TrayIcon();
        Avalonia.Controls.TrayIcon.SetIcons(Avalonia.Application.Current!, [icon]);
        var window = await TestData.WindowAsync();
        var exits = 0;
        window.ExitRequested += (_, _) => exits++;
        try
        {
            // on by default (the library kept up to date, the tasks running): the icon is there, the X only hides
            Assert.True(SettingsService.Get().MinimizeToTray);
            TrayBehavior.ApplyTrayIcon();
            Assert.True(icon.IsVisible);
            window.CloseToTrayOrExit();
            await TestData.SettleAsync();
            Assert.False(window.IsVisible);
            Assert.Equal(0, exits);

            // turned off in Einstellungen › Allgemein: no icon, the X ends ThixPaper instead of hiding into a tray that is not there
            window.ShowFromTray();
            window.ShowSettings();
            await TestData.SettleAsync();
            var page = window.SettingsPage;
            Assert.True(page.TraySwitch.IsChecked);
            Assert.Contains("Schließen beendet ThixPaper", page.TrayRow.Description);
            page.TraySwitch.IsChecked = false;
            await TestData.SettleAsync();
            Assert.False(SettingsService.Get().MinimizeToTray);
            TrayBehavior.ApplyTrayIcon();
            Assert.False(icon.IsVisible);
            window.Close();
            await TestData.SettleAsync();
            Assert.Equal(1, exits);
            Assert.True(window.IsVisible);

            // on again: the icon comes back, the X hides
            page.TraySwitch.IsChecked = true;
            await TestData.SettleAsync();
            TrayBehavior.ApplyTrayIcon();
            Assert.True(icon.IsVisible);
            window.Close();
            await TestData.SettleAsync();
            Assert.False(window.IsVisible);
            Assert.Equal(1, exits);
        }
        finally
        {
            Avalonia.Controls.TrayIcon.SetIcons(Avalonia.Application.Current!, []);
            icon.Dispose();
        }
    }

    [Fact]
    public void The_setup_assistant_asks_what_installer_json_offers_with_its_defaults()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var options = Setup.ThixPaperSetup.Options().ToDictionary(option => option.Key, option => option.IsOn);
        Assert.Equal(new Dictionary<string, bool> { ["autostart"] = false, ["tray"] = true, ["shortcut"] = true, ["updates"] = true }, options);
        Assert.Equal(new InstallChoices(true, false, true, MinimizeToTray: true), Setup.ThixPaperSetup.Choices(options));
    }

    [AvaloniaFact]
    public async Task The_first_start_without_a_library_says_what_to_do()
    {
        var window = await TestData.WindowAsync();
        Assert.Equal("Keine Bibliothek", window.LibraryTitle);
        Assert.IsType<DocumentsPage>(window.CurrentPage);
        Assert.Equal(0, window.DocumentsPage.List.ItemCount);
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains("Noch keine Bibliothek", StringComparison.Ordinal) == true);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_documents_show_as_tiles_and_as_a_list_and_the_toolbar_filters()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        window.ShowDocuments(DocumentScope.All);
        await TestData.SettleAsync();
        Assert.Equal(15, window.DocumentsPage.List.ItemCount);

        // the correspondent of the toolbar
        var correspondent = window.DocumentsPage.Toolbar.Children.OfType<ComboBox>().First();
        correspondent.SelectedItem = "Telefonica Nord";
        await TestData.SettleAsync();
        Assert.Equal(3, window.DocumentsPage.List.ItemCount);

        // the search in the text
        correspondent.SelectedIndex = 0;
        window.DocumentsPage.Toolbar.SearchBox.Text = "kwh";
        await TestData.UntilAsync(() => window.DocumentsPage.List.ItemCount == 1, "the search for kwh");

        // the list view keeps the same documents
        window.DocumentsPage.Toolbar.Children.OfType<Avalonia.Controls.Primitives.ToggleButton>().Single().IsChecked = true;
        await TestData.SettleAsync();
        Assert.Equal(1, window.DocumentsPage.List.ItemCount);
        Assert.True(SettingsService.Get().ListView);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_menu_shows_the_names_and_their_documents()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var tag = window.Menu.ItemOf(DocumentSidebar.NameKey(CatalogKind.Tag, "Steuer"));
        Assert.NotNull(tag);
        tag!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await TestData.SettleAsync();
        Assert.Equal(4, window.DocumentsPage.List.ItemCount);
        Assert.Equal(DocumentSidebar.NameKey(CatalogKind.Tag, "Steuer"), window.Menu.Current);

        window.ShowCatalog(CatalogKind.Correspondent);
        await TestData.SettleAsync();
        Assert.Equal(9, window.CatalogPage.Table.ItemCount);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_document_of_the_inbox_is_taken_over_and_filed()
    {
        var root = await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var scan = DocumentService.Query(new DocumentQuery { Scope = DocumentScope.Inbox }).Items.Single(document => document.FileName == "Scan_20261205_0001.pdf");
        window.ShowDocument(scan.Id, [scan.Id]);
        await TestData.SettleAsync(20);
        var page = window.DocumentPage;
        Assert.True(page.ReviewButton.IsVisible);
        Assert.Equal("Telefonica Nord", page.CorrespondentBox.Text);
        Assert.Equal("29,99", page.GrossBox.Text);
        await TestData.UntilAsync(() => page.PageCount == 1, "the page drawn");

        page.TitleBox.Text = "Mobilfunk Dezember";
        page.TagBox.Add("Haushalt");
        page.ReviewButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => DocumentService.Find(scan.Id)?.Meta.Reviewed == true, "the document taken over");

        var filed = DocumentService.Find(scan.Id)!;
        Assert.Equal("Telefonica Nord/2026/Rechnung/2026-12-05 Mobilfunk Dezember.pdf", filed.Path);
        Assert.Equal(["Haushalt"], filed.Meta.Tags);
        Assert.True(File.Exists(DocumentSidecar.PathOf(Path.Combine(root, "Telefonica Nord", "2026", "Rechnung", "2026-12-05 Mobilfunk Dezember.pdf"))));
        await TestData.UntilAsync(() => !page.ReviewButton.IsVisible, "the page shows the filed document"); // the index is written before the page is drawn again
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_wrong_amount_and_date_are_told_at_their_fields()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var document = DocumentService.Query(new DocumentQuery { Filter = new DocumentFilter { Text = "kwh" } }).Items.Single();
        window.ShowDocument(document.Id, [document.Id]);
        await TestData.SettleAsync();
        var page = window.DocumentPage;
        page.GrossBox.Text = "viel";
        page.SaveButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await TestData.SettleAsync();
        Assert.Equal(1, page.Tabs.SelectedIndex);
        Assert.Contains(page.GetVisualDescendants().OfType<MatFormField>(), field => field.Error?.Contains("Betrag", StringComparison.Ordinal) == true);
        Assert.Equal(1424.50m, DocumentService.Find(document.Id)!.Meta.GrossAmount);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_new_tag_is_saved_and_a_taken_name_is_told_at_the_field()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        window.ShowCatalog(CatalogKind.Tag);
        window.ShowCatalogForm(CatalogKind.Tag, null);
        await TestData.SettleAsync();
        window.CatalogForm.NameBox.Text = "steuer";
        window.CatalogForm.SaveButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await TestData.SettleAsync();
        Assert.IsType<CatalogForm>(window.CurrentPage);
        Assert.Contains(window.CatalogForm.GetVisualDescendants().OfType<MatFormField>(), field => field.Error?.Contains("gibt es schon", StringComparison.Ordinal) == true);

        window.CatalogForm.NameBox.Text = "Auto";
        window.CatalogForm.ColorBox.Text = "#1565c0";
        window.CatalogForm.SaveButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => window.CurrentPage is CatalogPage, "back on the list");
        Assert.Contains(CatalogService.List(CatalogKind.Tag), entry => entry is { Name: "Auto", Color: "#1565c0" });
        Assert.NotNull(window.Menu.ItemOf(DocumentSidebar.NameKey(CatalogKind.Tag, "Auto")));
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_saved_search_goes_into_the_menu_and_shows_its_documents()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        window.ShowSearchForm(null, new SavedSearch { Filter = new DocumentFilter { Correspondent = "Malerbetrieb Kunz" } });
        await TestData.SettleAsync();
        window.SearchForm.NameBox.Text = "Maler";
        window.SearchForm.SaveButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => window.CurrentPage is DocumentsPage, "the search shown");
        var search = SearchService.List().Single(each => each.Name == "Maler");
        Assert.NotNull(window.Menu.ItemOf(DocumentSidebar.SearchPrefix + search.Id.ToString("D")));
        Assert.Equal(3, window.DocumentsPage.List.ItemCount); // two filed, the reminder of the inbox by its text
        window.Close();
    }

    [AvaloniaFact]
    public async Task Files_chosen_in_the_dialog_come_into_the_inbox()
    {
        await _data.OpenSamplesAsync();
        var outside = Path.Combine(_data.Folder, "Downloads");
        Directory.CreateDirectory(outside);
        var file = Path.Combine(outside, "Kfz-Steuer 2027.pdf");
        File.WriteAllBytes(file, SampleDocuments.WritePdf(SampleDocuments.All[4] with { Title = "Kfz-Steuer 2027" }));
        _data.PickedFiles = [file];
        var window = await TestData.WindowAsync();
        window.ShowImport();
        await TestData.SettleAsync();
        var choose = window.ImportPage.GetVisualDescendants().OfType<Button>().First(button => Avalonia.Automation.AutomationProperties.GetName(button) == "Dateien wählen …" ||
            button.Content is IconLabel { Text: "Dateien wählen …" });
        choose.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => DocumentService.Count(DocumentScope.Inbox) == 4, "the file in the inbox");
        Assert.Contains(DocumentService.Query(new DocumentQuery { Scope = DocumentScope.Inbox }).Items, document => document.Path == "Eingang/Kfz-Steuer 2027.pdf");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Ctrl_2_shows_the_inbox_and_escape_goes_back()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        window.KeyPressQwerty(PhysicalKey.Digit2, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control);
        await TestData.SettleAsync();
        Assert.Equal(DocumentSidebar.InboxKey, window.Menu.Current);
        Assert.Equal(3, window.DocumentsPage.List.ItemCount);

        window.ShowLibraries();
        await TestData.SettleAsync();
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        await TestData.SettleAsync();
        Assert.IsType<DocumentsPage>(window.CurrentPage);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_matpaper_library_signs_this_computer_in_through_the_browser()
    {
        var server = new Tests.FakeMatPaper();
        Core.Sources.MatPaperClient.HandlerForTests = () => server;
        var window = await TestData.WindowAsync();
        window.ShowLibraryForm(null);
        await TestData.SettleAsync();
        var form = window.LibraryForm;
        form.KindCards.SelectedKey = "matpaper";
        form.Tabs.SelectedIndex = 1;
        form.ServerUrlBox.Text = Tests.FakeMatPaper.Server;
        Assert.Equal("Noch nicht angemeldet.", form.AccountText.Text);

        form.SignInButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => form.AccountText.Text?.StartsWith("Angemeldet als Anna", StringComparison.Ordinal) == true, "signed in");
        Assert.Equal("WXYZ-1234", form.CodeText.Text);
        Assert.Contains(Tests.FakeMatPaper.Server + "/Account/Apps/Link?code=WXYZ-1234", _data.Opened);
        Assert.Equal("MatPaper", form.NameBox.Text);

        form.SaveButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => LibraryService.Current?.Kind == LibraryKind.MatPaper, "the library opened");
        var library = LibraryService.Current!;
        Assert.Equal("Anna", library.AccountName);
        Assert.True(library.HasSecret);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_matpaper_library_and_its_documents_open_in_matpapers_web_and_a_folder_library_blocks()
    {
        var server = new Tests.FakeMatPaper();
        Core.Sources.MatPaperClient.HandlerForTests = () => server;
        var library = LibraryService.Save(new LibraryInput { Name = "MatPaper", Kind = LibraryKind.MatPaper, ServerUrl = Tests.FakeMatPaper.Server + "/", ApiKey = Tests.FakeMatPaper.WriteKey });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        var window = await TestData.WindowAsync();

        window.ShowLibraries();
        await TestData.SettleAsync();
        var web = window.LibrariesPage.GetVisualDescendants().OfType<Button>().Single(button => button.Content is IconLabel { Text: "In MatPaper öffnen" });
        Assert.True(web.IsEnabled);
        web.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Contains(Tests.FakeMatPaper.Server + "/", _data.Opened);

        var strom = DocumentService.Query(new DocumentQuery()).Items.Single(document => document.Meta.Title == "Stromabrechnung 2025");
        window.ShowDocument(strom.Id, [strom.Id]);
        await TestData.SettleAsync();
        Assert.True(window.DocumentPage.WebButton.IsVisible);
        Assert.False(window.DocumentPage.BlockButton.IsVisible); // this MatPaper cannot block yet
        window.DocumentPage.WebButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Contains(Tests.FakeMatPaper.Server + "/Documents/Edit?id=100", _data.Opened);
        window.Close();

        LibraryService.Close();
        await _data.OpenSamplesAsync();
        var folderWindow = await TestData.WindowAsync();
        var any = DocumentService.Query(new DocumentQuery()).Items[0];
        folderWindow.ShowDocument(any.Id, [any.Id]);
        await TestData.SettleAsync();
        Assert.False(folderWindow.DocumentPage.WebButton.IsVisible);
        Assert.True(folderWindow.DocumentPage.BlockButton.IsVisible);
        folderWindow.Close();
    }

    [AvaloniaFact]
    public async Task An_older_matpaper_library_leaves_the_filing_to_matpaper()
    {
        var server = new Tests.FakeMatPaper();
        server.Features.Clear();
        Core.Sources.MatPaperClient.HandlerForTests = () => server;
        var library = LibraryService.Save(new LibraryInput { Name = "MatPaper", Kind = LibraryKind.MatPaper, ServerUrl = Tests.FakeMatPaper.Server, ApiKey = Tests.FakeMatPaper.WriteKey });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        var window = await TestData.WindowAsync();
        var strom = DocumentService.Query(new DocumentQuery()).Items.Single(document => document.Meta.Title == "Stromabrechnung 2025");
        window.ShowDocument(strom.Id, [strom.Id]);
        await TestData.SettleAsync();
        Assert.True(window.DocumentPage.TitleBox.IsReadOnly);
        Assert.False(window.DocumentPage.CorrespondentBox.IsEnabled);
        Assert.False(window.DocumentPage.ReviewButton.IsVisible);
        Assert.False(window.DocumentsPage.TrashButton.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void Every_picture_of_the_snapshot_is_drawn_in_light_and_dark()
    {
        var folder = Path.Combine(_data.Folder, "pictures");
        var report = Snapshot.Render(folder);
        Assert.Empty(report.Written.Except(Snapshot.FileNames));
        Assert.Equal(Snapshot.FileNames.Count, report.Written.Count + report.Skipped.Count);
        Assert.All(report.Written, file => Assert.True(new FileInfo(Path.Combine(folder, file)).Length > 1000, file));
    }
}
