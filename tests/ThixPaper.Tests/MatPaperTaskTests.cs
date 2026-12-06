using ThixPaper.Core.Business;
using ThixPaper.Core.Models;
using ThixPaper.Core.Sources;

namespace ThixPaper.Tests;

/// <summary>
/// MatPaper's own imports, exports and connections through <see cref="MatPaperTaskService"/> against <see cref="FakeMatPaper"/>: the lists, a rule created
/// with MatPaper's errors at their dotted fields, a group joined only when it changes, run now (busy, a second call refused, cancelled), the history with
/// a log and a cancelled run, start over, groups and their order, exports and backups, connection secrets that are only written, a non-administrator and
/// a read key refused.
/// </summary>
public sealed class MatPaperTaskTests : IDisposable
{
    private readonly TestData _data = new();
    private readonly FakeMatPaper _server = new FakeMatPaper().UseTaskAdmin();

    public MatPaperTaskTests() => MatPaperClient.HandlerForTests = () => _server;

    public void Dispose()
    {
        MatPaperTaskService.ForgetAccess();
        LibraryService.Close();
        _data.Dispose();
    }

    private static async Task OpenAsync(string key = FakeMatPaper.WriteKey)
    {
        var library = LibraryService.Save(new LibraryInput { Name = "MatPaper", Kind = LibraryKind.MatPaper, ServerUrl = FakeMatPaper.Server, ApiKey = key, AccountName = "Anna" });
        await LibraryService.OpenAsync(library.Id);
    }

    [Fact]
    public async Task An_administrator_sees_the_rules_groups_exports_connections_and_runs()
    {
        await OpenAsync();

        var access = await MatPaperTaskService.GetAccessAsync();
        Assert.True(access.CanManage);
        Assert.True(access.CanWrite);
        var rules = await MatPaperTaskService.ListImportsAsync();
        Assert.Equal(["Rechnungen Postfach", "Scanner"], rules.Select(rule => rule.Name));
        Assert.Equal(3, rules[0].Group!.Id);
        Assert.Equal("success", rules[0].LastRun!.State);
        var group = Assert.Single(await MatPaperTaskService.ListGroupsAsync());
        Assert.Equal(12, Assert.Single(group.Rules).Id);
        Assert.Equal("Postfach Anna", group.Source!.Connection!.Name);
        var exports = await MatPaperTaskService.ListExportsAsync();
        Assert.Equal(["backup", "export"], exports.Select(task => task.Type));
        Assert.Equal("Steuerberater", exports[1].Export!.TargetLocation!.Name);
        var connection = Assert.Single(await MatPaperTaskService.ListConnectionsAsync());
        Assert.True(connection.HasPassword);
        Assert.Null(connection.Password);

        var rule = await MatPaperTaskService.GetImportAsync(12);
        Assert.Equal("rechnung@, billing@", rule.Mail!.FromFilter);
        Assert.Equal("Postfach Anna", rule.Mail.Connection!.Name);
        Assert.Equal("Finanzamt", Assert.Single(rule.Tags).Name);

        var choices = await MatPaperTaskService.GetChoicesAsync();
        Assert.Equal(["Archiv", "Steuerberater"], choices.StorageLocations.Select(location => location.Name));
        Assert.Equal(2, choices.Users.Count);
        Assert.Equal(["Finanzamt", "Privat"], choices.Tags.Select(tag => tag.Name));
        Assert.Single(choices.Groups);

        var runs = await MatPaperTaskService.ListRunsAsync();
        Assert.Equal(4, runs.Items.Count);
        Assert.Null(runs.Items[0].Log);
        Assert.Contains("fehlgeschlagen", (await MatPaperTaskService.GetRunAsync(870)).Log, StringComparison.Ordinal);
        Assert.Single((await MatPaperTaskService.ListRunsAsync(kind: "import", state: "failed")).Items);
        Assert.Equal(2, (await MatPaperTaskService.ImportRunsAsync(12)).Count);
        Assert.Equal(1, (await MatPaperTaskService.ImportDocumentsAsync(12)).Total);
    }

    [Fact]
    public async Task A_rule_is_created_with_matpapers_errors_at_their_fields_and_joins_a_group_only_when_it_changes()
    {
        await OpenAsync();

        var refused = await Assert.ThrowsAsync<BusinessException>(() => MatPaperTaskService.SaveImportAsync(new MatPaperImportRule { Type = "imap", Cron = "jede Stunde", Mail = new MatPaperMailSource() }));
        Assert.Equal("name", refused.Field);
        Assert.Equal(["name", "cron", "mail.host", "mail.username"], refused.Errors.Keys);
        Assert.Contains("Host ist erforderlich.", refused.Errors["mail.host"], StringComparison.Ordinal);

        var rule = await MatPaperTaskService.SaveImportAsync(new MatPaperImportRule
        {
            Name = "Fax", Type = "filesystem", Cron = "0 * * * *", Tags = [new MatPaperRef(2)], StorageLocation = new MatPaperRef(1),
            Filesystem = new MatPaperFilesystemSource { SourcePath = "/import/fax", Pattern = "*.pdf", PostAction = "move", MoveToPath = "/import/fax/fertig" },
        });
        Assert.True(rule.Id > 0);
        Assert.Equal("Archiv", rule.StorageLocation!.Name);
        Assert.Equal("Privat", Assert.Single(rule.Tags).Name);
        Assert.Equal("/import/fax/fertig", rule.Filesystem!.MoveToPath);
        Assert.NotNull(rule.NextRun);

        // into the group: groupId is sent; a later change of the name leaves it out (sending it again would put the rule at the end)
        var grouped = await MatPaperTaskService.SaveImportAsync(rule with { Group = new MatPaperRef(3) });
        Assert.Equal(3, grouped.Group!.Id);
        Assert.Equal(1, grouped.Priority);
        Assert.Contains("\"groupId\":3", _server.TaskBodies[^1], StringComparison.Ordinal);
        var renamed = await MatPaperTaskService.SaveImportAsync(grouped with { Name = "Faxe" });
        Assert.Equal("Faxe", renamed.Name);
        Assert.DoesNotContain("groupId", _server.TaskBodies[^1], StringComparison.Ordinal);

        await MatPaperTaskService.SetImportEnabledAsync(rule.Id, false);
        Assert.False((await MatPaperTaskService.GetImportAsync(rule.Id)).Enabled);
        await MatPaperTaskService.DeleteImportAsync(rule.Id);
        var gone = await Assert.ThrowsAsync<BusinessException>(() => MatPaperTaskService.GetImportAsync(rule.Id));
        Assert.Equal("id", gone.Field);
    }

    [Fact]
    public async Task Run_now_queues_the_rule_and_a_run_is_cancelled()
    {
        await OpenAsync();

        Assert.NotEmpty(await MatPaperTaskService.RunImportAsync(13));
        Assert.True((await MatPaperTaskService.ListImportsAsync()).Single(rule => rule.Id == 13).Busy);
        var twice = await Assert.ThrowsAsync<BusinessException>(() => MatPaperTaskService.RunImportAsync(13));
        Assert.Contains("queued or running", twice.Message, StringComparison.Ordinal);
        Assert.Null(twice.Field);

        var reset = await Assert.ThrowsAsync<BusinessException>(() => MatPaperTaskService.ResetImportAsync(13));
        Assert.Contains("running right now", reset.Message, StringComparison.Ordinal);
        await MatPaperTaskService.CancelTaskAsync("import", 13);
        Assert.False((await MatPaperTaskService.GetImportAsync(13)).Busy);

        await MatPaperTaskService.RunExportAsync(7);
        Assert.True((await MatPaperTaskService.GetExportAsync(7)).Busy);
        await MatPaperTaskService.RunGroupAsync(3);
        Assert.True((await MatPaperTaskService.GetGroupAsync(3)).Busy);

        await MatPaperTaskService.CancelRunAsync(890);
        Assert.Equal("cancelled", (await MatPaperTaskService.GetRunAsync(890)).State);
        await Assert.ThrowsAsync<BusinessException>(() => MatPaperTaskService.CancelRunAsync(881));
    }

    [Fact]
    public async Task Start_over_forgets_the_position()
    {
        await OpenAsync();
        Assert.True((await MatPaperTaskService.GetImportAsync(12)).HasSyncState);

        var message = await MatPaperTaskService.ResetImportAsync(12);

        Assert.StartsWith("Neu begonnen", message, StringComparison.Ordinal);
        Assert.False((await MatPaperTaskService.GetImportAsync(12)).HasSyncState);
        Assert.NotEmpty(await MatPaperTaskService.ResetGroupAsync(3));
    }

    [Fact]
    public async Task Test_browse_and_preview_take_what_the_form_says()
    {
        await OpenAsync();
        var typed = new MatPaperImportRule { Name = "Neu", Type = "imap", Mail = new MatPaperMailSource { Host = "imap.example.com", Username = "anna", Password = "neu" } };

        Assert.True((await MatPaperTaskService.TestImportAsync(typed)).Ok);
        Assert.False((await MatPaperTaskService.TestImportAsync(typed with { Mail = typed.Mail with { Host = "falsch.example.com" } })).Ok);
        Assert.False((await MatPaperTaskService.TestImportAsync(new MatPaperImportRule { Type = "filesystem" })).Ok);
        Assert.Equal(["INBOX", "Erledigt"], (await MatPaperTaskService.BrowseImportAsync(typed, "mail-folders", null)).Entries.Select(entry => entry.Name));
        Assert.Equal(["scanner", "fax"], (await MatPaperTaskService.BrowseImportAsync(new MatPaperImportRule { Type = "filesystem" }, "local-folders", "/import")).Entries.Select(entry => entry.Name));
        var preview = await MatPaperTaskService.PreviewImportAsync(typed, 1000);
        Assert.Equal(2, preview.Total);
        Assert.Equal(1000, preview.Scanned);
        Assert.Equal("window", (await Assert.ThrowsAsync<BusinessException>(() => MatPaperTaskService.PreviewImportAsync(typed, 333))).Field);
        Assert.Contains("\"password\":\"neu\"", _server.TaskBodies[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_group_takes_rules_and_keeps_their_order()
    {
        await OpenAsync();

        var group = await MatPaperTaskService.AddRuleToGroupAsync(3, 13);
        Assert.Equal([12L, 13L], group.Rules.Select(rule => rule.Id));
        group = await MatPaperTaskService.MoveRuleAsync(3, 13, up: true);
        Assert.Equal([13L, 12L], group.Rules.Select(rule => rule.Id));
        group = await MatPaperTaskService.RemoveRuleFromGroupAsync(3, 13);
        Assert.Equal([12L], group.Rules.Select(rule => rule.Id));
        Assert.Equal("ruleId", (await Assert.ThrowsAsync<BusinessException>(() => MatPaperTaskService.AddRuleToGroupAsync(3, 12))).Field);

        var refused = await Assert.ThrowsAsync<BusinessException>(() => MatPaperTaskService.SaveGroupAsync(new MatPaperImportGroup { Name = "Postfach Anna", Source = new MatPaperGroupSource { Type = "smb" } }));
        Assert.Equal(["name", "source.connectionId"], refused.Errors.Keys);
        var saved = await MatPaperTaskService.SaveGroupAsync(new MatPaperImportGroup { Name = "Scanner", Cron = "*/5 * * * *", Source = new MatPaperGroupSource { Type = "filesystem", Path = "/import" } });
        Assert.Equal("/import", saved.Source!.Path);
        await MatPaperTaskService.DeleteGroupAsync(saved.Id);
        Assert.Single(await MatPaperTaskService.ListGroupsAsync());
    }

    [Fact]
    public async Task Exports_and_backups_are_saved_with_their_checks()
    {
        await OpenAsync();

        var refused = await Assert.ThrowsAsync<BusinessException>(() => MatPaperTaskService.SaveExportAsync(new MatPaperExportTask { Name = "Kopie", Export = new MatPaperExportSettings() }));
        Assert.Equal("export.targetLocationId", refused.Field);
        var backup = await Assert.ThrowsAsync<BusinessException>(() => MatPaperTaskService.SaveExportAsync(new MatPaperExportTask { Name = "Sicherung", Type = "backup", Backup = new MatPaperBackupSettings { Retention = 0 } }));
        Assert.Equal(["backup.targetPath", "backup.retention"], backup.Errors.Keys);

        var export = await MatPaperTaskService.SaveExportAsync(new MatPaperExportTask
        {
            Name = "Rechnungen", Cron = "0 4 * * 1",
            Export = new MatPaperExportSettings { DocumentType = new MatPaperRef(1), TargetLocation = new MatPaperRef(2), PathTemplate = "{Year}/{Title}{Ext}" },
        });
        Assert.Equal("Rechnung", export.Export!.DocumentType!.Name);
        Assert.Equal("Steuerberater", export.Export.TargetLocation!.Name);
        await MatPaperTaskService.SetExportEnabledAsync(export.Id, false);
        Assert.Null((await MatPaperTaskService.GetExportAsync(export.Id)).NextRun);
        await MatPaperTaskService.DeleteExportAsync(export.Id);
        Assert.Equal(2, (await MatPaperTaskService.ListExportsAsync()).Count);
    }

    [Fact]
    public async Task Connection_secrets_are_only_written_and_kept_when_left_empty()
    {
        await OpenAsync();

        var refused = await Assert.ThrowsAsync<BusinessException>(() => MatPaperTaskService.SaveConnectionAsync(new MatPaperConnection { Name = "NAS", Kind = "smb", Host = "nas.local", Username = "scan" }));
        Assert.Equal("password", refused.Field);
        var connection = await MatPaperTaskService.SaveConnectionAsync(new MatPaperConnection { Name = "NAS", Kind = "smb", Host = "nas.local", Share = "Dokumente", Username = "scan", Password = "streng-geheim" });
        Assert.True(connection.HasPassword);
        Assert.Null(connection.Password);
        Assert.Equal("streng-geheim", _server.Secrets[$"connection:{connection.Id}"]);

        var changed = await MatPaperTaskService.SaveConnectionAsync(connection with { Username = "scanner" });
        Assert.DoesNotContain("\"password\":", _server.TaskBodies[^1], StringComparison.Ordinal);
        Assert.True(changed.HasPassword);
        Assert.Equal("streng-geheim", _server.Secrets[$"connection:{connection.Id}"]);
        Assert.DoesNotContain(_server.Requests.ToArray(), line => line.Contains("streng-geheim", StringComparison.Ordinal));

        var drive = await MatPaperTaskService.SaveConnectionAsync(new MatPaperConnection
        {
            Name = "Drive Anna", Kind = "googledrive", AuthMode = "oauth2", Provider = "google", Username = "anna@example.com", OauthClientId = "123-abc", OauthClientSecret = "client-geheim",
        });
        Assert.Equal(FakeMatPaper.Server + $"/System/Connections/Edit?id={drive.Id}", drive.ConnectUrl);
        Assert.True(drive.HasClientSecret);
        Assert.False(drive.IsOAuthConnected);
    }

    [Fact]
    public async Task Somebody_who_is_no_administrator_is_refused()
    {
        _server.IsAdmin = false;
        _server.Features.Remove("tasks");
        await OpenAsync();

        var access = await MatPaperTaskService.GetAccessAsync();
        Assert.True(access.IsMatPaper);
        Assert.False(access.CanManage);
        var refused = await Assert.ThrowsAsync<BusinessException>(() => MatPaperTaskService.ListImportsAsync());
        Assert.Equal(MatPaperTaskService.NoAdminMessage, refused.Message);
        Assert.DoesNotContain(_server.Requests.ToArray(), line => line.Contains("/tasks/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_key_that_may_only_read_lists_and_tests_but_changes_nothing()
    {
        await OpenAsync(FakeMatPaper.ReadKey);

        Assert.Equal(2, (await MatPaperTaskService.ListImportsAsync()).Count);
        Assert.True((await MatPaperTaskService.TestImportAsync(await MatPaperTaskService.GetImportAsync(12))).Ok);
        var refused = await Assert.ThrowsAsync<BusinessException>(() => MatPaperTaskService.RunImportAsync(12));
        Assert.Equal(MatPaperTaskService.ReadOnlyMessage, refused.Message);
        await Assert.ThrowsAsync<BusinessException>(() => MatPaperTaskService.SaveConnectionAsync(new MatPaperConnection { Name = "X" }));
        Assert.DoesNotContain(_server.Requests.ToArray(), line => line.StartsWith("POST /api/v1/tasks/imports/12/run", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_folder_library_has_no_matpaper_tasks()
    {
        await TestData.OpenFolderAsync(_data.Samples());
        Assert.False(MatPaperTaskService.IsMatPaperOpen);
        Assert.False((await MatPaperTaskService.GetAccessAsync()).IsMatPaper);
        await Assert.ThrowsAsync<BusinessException>(() => MatPaperTaskService.ListImportsAsync());
    }

    [Fact]
    public void A_simple_schedule_is_said_in_words()
    {
        Assert.Equal("Nur von Hand", MatPaperTaskService.DescribeCron(null));
        Assert.Equal("Alle 15 Minuten", MatPaperTaskService.DescribeCron("*/15 * * * *"));
        Assert.Equal("Stündlich zur Minute 5", MatPaperTaskService.DescribeCron("5 * * * *"));
        Assert.Equal("Täglich um 08:00", MatPaperTaskService.DescribeCron("0 8 * * *"));
        Assert.Equal("Montags um 04:30", MatPaperTaskService.DescribeCron("30 4 * * 1"));
        Assert.Equal("Monatlich am 1. um 03:00", MatPaperTaskService.DescribeCron("0 3 1 * *"));
        Assert.Equal("0 8 1-5 * *", MatPaperTaskService.DescribeCron("0 8 1-5 * *"));
    }
}
