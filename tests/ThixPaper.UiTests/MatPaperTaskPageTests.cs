using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ThixPaper.Core.Business;
using ThixPaper.Core.Models;
using ThixPaper.Core.Sources;
using ThixPaper.Pages;

namespace ThixPaper.UiTests;

/// <summary>
/// "In MatPaper" on the page Aufgaben, rendered headless against the fake MatPaper: the four lists (rules with their group, exports, the history with a
/// log, connections), a rule saved, MatPaper's errors at their fields, the message of a connection test, and the note for somebody who is no administrator.
/// </summary>
public sealed class MatPaperTaskPageTests : IDisposable
{
    private readonly TestData _data = new();
    private readonly Tests.FakeMatPaper _server = new Tests.FakeMatPaper().UseTaskAdmin();

    public MatPaperTaskPageTests() => MatPaperClient.HandlerForTests = () => _server;

    public void Dispose()
    {
        MatPaperTaskService.ForgetAccess();
        _data.Dispose();
    }

    private async Task<MainWindow> OpenAsync()
    {
        var library = LibraryService.Save(new LibraryInput { Name = "MatPaper", Kind = LibraryKind.MatPaper, ServerUrl = Tests.FakeMatPaper.Server, ApiKey = Tests.FakeMatPaper.WriteKey, AccountName = "Anna" });
        await LibraryService.OpenAsync(library.Id);
        var window = await TestData.WindowAsync();
        window.ShowTasks();
        await TestData.SettleAsync();
        window.TasksPage.ShowMatPaper();
        return window;
    }

    [AvaloniaFact]
    public async Task The_lists_show_rules_with_their_group_exports_runs_and_connections()
    {
        var window = await OpenAsync();
        var section = window.TasksPage.MatPaper;
        await TestData.UntilAsync(() => section.Rules.Table.ItemCount == 3, "the group and two rules");
        Assert.Equal(2, window.TasksPage.Sections.ItemCount);
        Assert.True(section.Tabs.IsVisible);
        Assert.Equal(2, section.Exports.Table.ItemCount);
        Assert.Equal(4, section.Runs.Table.ItemCount);
        Assert.Equal(1, section.Connections.Table.ItemCount);

        section.Rules.Toolbar.Children.OfType<ComboBox>().First().SelectedIndex = 5; // Gruppen
        await TestData.SettleAsync();
        Assert.Equal(1, section.Rules.Table.ItemCount);

        section.Tabs.SelectedIndex = 2;
        section.Runs.Table.SelectedItem = section.Runs.Table.List.Items.OfType<MatPaperTaskRun>().Single(run => run.Id == 870);
        await TestData.UntilAsync(() => section.Runs.LogText.Contains("fehlgeschlagen", StringComparison.Ordinal), "the log of the failed run");

        // run now: the rule waits (busy) and the button cancels it
        section.Tabs.SelectedIndex = 0;
        section.Rules.Toolbar.Children.OfType<ComboBox>().First().SelectedIndex = 0;
        await TestData.SettleAsync();
        section.Rules.Table.SelectedItem = section.Rules.Table.List.Items.OfType<MatPaperImportRow>().Single(row => row.Rule?.Id == 13);
        section.Rules.RunButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => _server.Queued.Contains("import:13"), "the rule queued");
        await TestData.UntilAsync(() => section.Rules.Table.List.Items.OfType<MatPaperImportRow>().Single(row => row.Rule?.Id == 13).Busy, "the rule busy in the list");
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_group_that_never_ran_and_runs_only_by_hand_shows_its_line()
    {
        // MatPaper of 6.12.2026: the group "Invoices" without schedule and without a run took the list down (its line fell through to a rule it has not)
        var window = await OpenAsync();
        var section = window.TasksPage.MatPaper;
        await TestData.UntilAsync(() => section.Rules.Table.ItemCount == 3, "the group and two rules");
        await MatPaperTaskService.SaveGroupAsync(new MatPaperImportGroup { Name = "Invoices", Cron = null });
        await section.ReloadAsync();
        await TestData.UntilAsync(() => section.Rules.Table.ItemCount == 4, "both groups and two rules");
        var row = section.Rules.Table.List.Items.OfType<MatPaperImportRow>().Single(line => line.Group?.Name == "Invoices");
        Assert.Null(row.LastRun);
        Assert.Null(row.Cron);
        Assert.Null(row.NextRun);

        section.Rules.Table.SelectedItem = row;
        await TestData.SettleAsync();
        lock (TestApp.LateErrors)
        {
            Assert.DoesNotContain(TestApp.LateErrors, error => error.StackTrace?.Contains(nameof(MatPaperRulesView), StringComparison.Ordinal) == true);
        }

        window.Close();
    }

    [AvaloniaFact]
    public async Task A_new_rule_is_saved_and_matpapers_errors_show_at_their_fields()
    {
        var window = await OpenAsync();
        var section = window.TasksPage.MatPaper;
        await TestData.UntilAsync(() => section.Rules.Table.ItemCount == 3, "the rules");
        section.Rules.Table.SelectedItem = null;
        await TestData.SettleAsync();
        section.Rules.NewRuleButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.SettleAsync();
        var form = Assert.IsType<MatPaperRuleForm>(window.CurrentPage);
        await form.Loading;

        // an IMAP rule without a name and a server: MatPaper names every field
        form.TypeBox.SelectedIndex = 1;
        form.Tabs.SelectedIndex = 1;
        await TestData.SettleAsync();
        form.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => form.Fields.Find("name")!.Error is not null, "the error at the name");
        Assert.Equal(0, form.Tabs.SelectedIndex);
        Assert.NotNull(form.Fields.Find("mail.host")!.Error);
        Assert.NotNull(form.Fields.Find("mail.username")!.Error);
        Assert.IsType<MatPaperRuleForm>(window.CurrentPage);

        // a folder of the server
        form.NameBox.Text = "Fax";
        form.TypeBox.SelectedIndex = 0;
        form.SourcePathBox.Text = "/import/fax";
        form.CronBox.Cron = "0 * * * *";
        form.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => window.CurrentPage is TasksPage, "back on the list");
        await TestData.UntilAsync(() => section.Rules.Table.List.Items.OfType<MatPaperImportRow>().Any(row => row.Name == "Fax"), "the new rule listed");
        Assert.Contains(window.TasksPage.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains("„Fax“ ist auf dem MatPaper-Server gespeichert", StringComparison.Ordinal) == true);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_connection_test_says_what_matpaper_answered()
    {
        var window = await OpenAsync();
        window.ShowMatPaperRuleForm(null, null);
        var form = window.MatPaperRuleForm;
        await form.Loading;
        form.TypeBox.SelectedIndex = 1;
        form.Tabs.SelectedIndex = 1;
        await TestData.SettleAsync();
        form.MailHostBox.Text = "imap.example.com";
        form.MailUserBox.Text = "anna";
        form.TestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => form.TestResult.Text == "Verbunden und angemeldet.", "the answer of the test");
        Assert.Contains(form.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.StartsWith("Verbindung in Ordnung", StringComparison.Ordinal) == true);

        form.MailHostBox.Text = "falsch.example.com";
        form.TestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => form.TestResult.Text?.Contains("antwortet nicht", StringComparison.Ordinal) == true, "the failed test");

        // the dry run lists what the rule would pick up
        form.Tabs.SelectedIndex = 2;
        await TestData.SettleAsync();
        form.PreviewButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => form.PreviewTable.ItemCount == 2, "the preview");
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_connection_is_saved_without_showing_its_password_again()
    {
        var window = await OpenAsync();
        window.ShowMatPaperConnectionForm(null, "smb");
        var form = window.MatPaperConnectionForm;
        await form.Loading;
        form.KindBox.SelectedIndex = 2;
        form.NameBox.Text = "NAS";
        form.HostBox.Text = "nas.local";
        form.UserBox.Text = "scan";
        form.PasswordBox.Text = "streng-geheim";
        form.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => window.CurrentPage is TasksPage, "back on the list");
        var saved = (await MatPaperTaskService.ListConnectionsAsync()).Single(connection => connection.Name == "NAS");
        Assert.True(saved.HasPassword);

        window.ShowMatPaperConnectionForm(saved.Id, saved.Kind);
        await window.MatPaperConnectionForm.Loading;
        Assert.Equal("", form.PasswordBox.Text);
        Assert.Contains("gespeichert", form.PasswordBox.Watermark, StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Somebody_who_is_no_administrator_sees_a_note()
    {
        _server.IsAdmin = false;
        _server.Features.Remove("tasks");
        var window = await OpenAsync();
        var section = window.TasksPage.MatPaper;
        await TestData.UntilAsync(() => section.NoteText.Text?.Contains("Administrator", StringComparison.Ordinal) == true, "the note");
        Assert.False(section.Tabs.IsVisible);
        window.Close();
    }
}
