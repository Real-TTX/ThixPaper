using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using ThixPaper.Core.Infrastructure;
using ThixPaper.Core.Models;
using ThixPaper.Core.Platform;
using ThixPaper.Core.Sources;

namespace ThixPaper.Core.Business;

/// <summary>
/// MatPaper's own imports, exports and connections of the open MatPaper library ("Aufgaben" → "In MatPaper"): import rules and groups, export tasks
/// (backups and exports), the task history and the connections – instance-wide and for administrators, as System in MatPaper's browser. Every call checks
/// here that the open library is a MatPaper library, that its account is an administrator with the feature <c>tasks</c>, and for a change that the key may
/// write; MatPaper checks the values and names every wrong field (<c>mail.host</c>, <c>export.targetLocationId</c>): they come back as a
/// <see cref="BusinessException"/> with <see cref="BusinessException.Errors"/> keyed by the same dotted names, which the forms use as their field names.
/// Run now only queues a task: <c>busy</c> in the lists says it waits or runs, the run appears in the history once it starts.
/// </summary>
public static class MatPaperTaskService
{
    public const string NoAdminMessage = "Import und Export richtet ein Administrator auf dem MatPaper-Server ein.";

    public const string ReadOnlyMessage = "Diese Anmeldung darf in MatPaper nur lesen – melde den Computer mit einem Konto an, das schreiben darf.";

    private static readonly TimeSpan AccessKept = TimeSpan.FromMinutes(1);
    private static readonly object Gate = new();
    private static (Guid LibraryId, MatPaperTaskAccess Access, DateTimeOffset At)? _access;

    /// <summary>Whether the open library is a MatPaper library (the section "In MatPaper" shows, with the tasks or with a note).</summary>
    public static bool IsMatPaperOpen => LibraryService.Current?.Kind == LibraryKind.MatPaper;

    /// <summary>What the account of the open library may do with the tasks (asked again after a minute, or when <paramref name="refresh"/>).</summary>
    public static Task<MatPaperTaskAccess> GetAccessAsync(bool refresh = false, CancellationToken cancellationToken = default) => Task.Run(async () =>
    {
        if (LibraryService.Current is not { Kind: LibraryKind.MatPaper } library)
        {
            return MatPaperTaskAccess.None;
        }

        lock (Gate)
        {
            if (!refresh && _access is { } known && known.LibraryId == library.Id && AppClock.UtcNow - known.At < AccessKept)
            {
                return known.Access;
            }
        }

        // MatPaper's /me as the document client reads it (MatPaperAccount)
        using var client = MatPaperClient.Create(library.ServerUrl, LibraryService.SecretOf(library));
        try
        {
            var account = await client.GetAccountAsync(cancellationToken);
            var name = account.DisplayName.Length > 0 ? account.DisplayName : account.Username;
            var access = new MatPaperTaskAccess(true, account.IsAdmin, account.Features?.Contains("tasks") == true, account.CanWrite, name);
            lock (Gate)
            {
                _access = (library.Id, access, AppClock.UtcNow);
            }

            return access;
        }
        catch (StorageException ex)
        {
            throw new BusinessException(ex.Message);
        }
    }, cancellationToken);

    /// <summary>The names the forms choose from, all at once.</summary>
    public static Task<MatPaperTaskChoices> GetChoicesAsync(CancellationToken cancellationToken = default) => CallAsync(false, async client =>
    {
        var correspondents = client.GetAsync<List<MatPaperRef>>("correspondents", cancellationToken);
        var types = client.GetAsync<List<MatPaperRef>>("document-types", cancellationToken);
        var projects = client.GetAsync<List<MatPaperRef>>("projects", cancellationToken);
        var tags = client.GetAsync<List<MatPaperRef>>("tags", cancellationToken);
        var locations = client.GetAsync<List<MatPaperTaskStorageLocation>>("tasks/storage-locations", cancellationToken);
        var users = client.GetAsync<List<MatPaperRef>>("tasks/users", cancellationToken);
        var connections = client.GetAsync<List<MatPaperConnection>>("tasks/connections", cancellationToken);
        var groups = client.GetAsync<List<MatPaperImportGroup>>("tasks/import-groups", cancellationToken);
        await Task.WhenAll(correspondents, types, projects, tags, locations, users, connections, groups);
        static List<MatPaperRef> Sorted(List<MatPaperRef> names) => [.. names.OrderBy(name => name.Name, StringComparer.CurrentCultureIgnoreCase)];
        return new MatPaperTaskChoices
        {
            Correspondents = Sorted(correspondents.Result),
            DocumentTypes = Sorted(types.Result),
            Projects = Sorted(projects.Result),
            Tags = Sorted(tags.Result),
            StorageLocations = locations.Result,
            Users = users.Result,
            Connections = connections.Result,
            Groups = groups.Result,
        };
    }, cancellationToken);

    // ---- import rules -----------------------------------------------------------------------------------------------------------------

    public static Task<IReadOnlyList<MatPaperImportRule>> ListImportsAsync(CancellationToken cancellationToken = default) =>
        CallAsync<IReadOnlyList<MatPaperImportRule>>(false, async client => await client.GetAsync<List<MatPaperImportRule>>("tasks/imports", cancellationToken), cancellationToken);

    public static Task<MatPaperImportRule> GetImportAsync(long id, CancellationToken cancellationToken = default) =>
        CallAsync(false, client => client.GetAsync<MatPaperImportRule>($"tasks/imports/{id}", cancellationToken), cancellationToken);

    /// <summary>Creates (<see cref="MatPaperImportRule.Id"/> 0) or changes a rule; its group is sent only when it changes (joining puts a rule at the end).</summary>
    public static Task<MatPaperImportRule> SaveImportAsync(MatPaperImportRule rule, CancellationToken cancellationToken = default) => CallAsync(true, async client =>
    {
        if (rule.Id == 0)
        {
            return await client.PostAsync<MatPaperImportRule>("tasks/imports", MatPaperTaskClient.RuleBody(rule, withGroup: true), cancellationToken);
        }

        var saved = await client.GetAsync<MatPaperImportRule>($"tasks/imports/{rule.Id}", cancellationToken);
        var groupChanged = saved.Group?.Id != rule.Group?.Id;
        return await client.PatchAsync<MatPaperImportRule>($"tasks/imports/{rule.Id}", MatPaperTaskClient.RuleBody(rule, groupChanged), cancellationToken);
    }, cancellationToken);

    public static Task SetImportEnabledAsync(long id, bool enabled, CancellationToken cancellationToken = default) =>
        CallAsync(true, client => client.PatchAsync<JsonObject>($"tasks/imports/{id}", new JsonObject { ["enabled"] = enabled }, cancellationToken), cancellationToken);

    public static Task DeleteImportAsync(long id, CancellationToken cancellationToken = default) =>
        CallAsync(true, async client => { await client.DeleteAsync($"tasks/imports/{id}", cancellationToken); return true; }, cancellationToken);

    /// <summary>Queues the rule (202); its run appears in the history once it starts. Returns MatPaper's message.</summary>
    public static Task<string> RunImportAsync(long id, CancellationToken cancellationToken = default) =>
        CallAsync(true, client => client.ActAsync($"tasks/imports/{id}/run", null, cancellationToken), cancellationToken);

    /// <summary>"Neu beginnen": the rule forgets where it stopped and may bring deleted documents again.</summary>
    public static Task<string> ResetImportAsync(long id, CancellationToken cancellationToken = default) =>
        CallAsync(true, client => client.ActAsync($"tasks/imports/{id}/reset", null, cancellationToken), cancellationToken);

    /// <summary>"Verbindung testen" with what the form says (not saved yet; a password not typed is the saved one).</summary>
    public static Task<MatPaperTestResult> TestImportAsync(MatPaperImportRule rule, CancellationToken cancellationToken = default) => CallAsync(false, client =>
        client.PostAsync<MatPaperTestResult>(rule.Id == 0 ? "tasks/imports/test" : $"tasks/imports/{rule.Id}/test", Settings(rule), cancellationToken), cancellationToken);

    /// <summary>"Durchsuchen": mail folders, shares or folders (<paramref name="scope"/>: <c>mail-folders</c>, <c>smb-shares</c>, <c>smb-folders</c>, <c>local-folders</c>).</summary>
    public static Task<MatPaperBrowseResult> BrowseImportAsync(MatPaperImportRule rule, string scope, string? path, CancellationToken cancellationToken = default)
    {
        var body = Settings(rule);
        body["scope"] = scope;
        body["path"] = path;
        return CallAsync(false, client => client.PostAsync<MatPaperBrowseResult>(rule.Id == 0 ? "tasks/imports/browse" : $"tasks/imports/{rule.Id}/browse", body, cancellationToken), cancellationToken);
    }

    /// <summary>"Vorschau": what the rule would pick up now among the newest <paramref name="window"/> items (200, 500, 1000, 2000, 5000).</summary>
    public static Task<MatPaperPreview> PreviewImportAsync(MatPaperImportRule rule, int window = 500, CancellationToken cancellationToken = default)
    {
        var body = Settings(rule);
        body["window"] = window;
        return CallAsync(false, client => client.PostAsync<MatPaperPreview>(rule.Id == 0 ? "tasks/imports/preview" : $"tasks/imports/{rule.Id}/preview", body, cancellationToken), cancellationToken);
    }

    public static Task<IReadOnlyList<MatPaperTaskRun>> ImportRunsAsync(long id, int limit = 20, CancellationToken cancellationToken = default) =>
        CallAsync<IReadOnlyList<MatPaperTaskRun>>(false, async client => await client.GetAsync<List<MatPaperTaskRun>>($"tasks/imports/{id}/runs?limit={limit}", cancellationToken), cancellationToken);

    public static Task<MatPaperImportedDocuments> ImportDocumentsAsync(long id, int limit = 20, CancellationToken cancellationToken = default) =>
        CallAsync(false, client => client.GetAsync<MatPaperImportedDocuments>($"tasks/imports/{id}/documents?limit={limit}", cancellationToken), cancellationToken);

    // ---- import groups ----------------------------------------------------------------------------------------------------------------

    public static Task<IReadOnlyList<MatPaperImportGroup>> ListGroupsAsync(CancellationToken cancellationToken = default) =>
        CallAsync<IReadOnlyList<MatPaperImportGroup>>(false, async client => await client.GetAsync<List<MatPaperImportGroup>>("tasks/import-groups", cancellationToken), cancellationToken);

    public static Task<MatPaperImportGroup> GetGroupAsync(long id, CancellationToken cancellationToken = default) =>
        CallAsync(false, client => client.GetAsync<MatPaperImportGroup>($"tasks/import-groups/{id}", cancellationToken), cancellationToken);

    public static Task<MatPaperImportGroup> SaveGroupAsync(MatPaperImportGroup group, CancellationToken cancellationToken = default) => CallAsync(true, client => group.Id == 0
        ? client.PostAsync<MatPaperImportGroup>("tasks/import-groups", MatPaperTaskClient.GroupBody(group), cancellationToken)
        : client.PatchAsync<MatPaperImportGroup>($"tasks/import-groups/{group.Id}", MatPaperTaskClient.GroupBody(group), cancellationToken), cancellationToken);

    public static Task SetGroupEnabledAsync(long id, bool enabled, CancellationToken cancellationToken = default) =>
        CallAsync(true, client => client.PatchAsync<JsonObject>($"tasks/import-groups/{id}", new JsonObject { ["enabled"] = enabled }, cancellationToken), cancellationToken);

    /// <summary>Deletes a group; its rules stay as single rules.</summary>
    public static Task DeleteGroupAsync(long id, CancellationToken cancellationToken = default) =>
        CallAsync(true, async client => { await client.DeleteAsync($"tasks/import-groups/{id}", cancellationToken); return true; }, cancellationToken);

    public static Task<string> RunGroupAsync(long id, CancellationToken cancellationToken = default) =>
        CallAsync(true, client => client.ActAsync($"tasks/import-groups/{id}/run", null, cancellationToken), cancellationToken);

    public static Task<string> ResetGroupAsync(long id, CancellationToken cancellationToken = default) =>
        CallAsync(true, client => client.ActAsync($"tasks/import-groups/{id}/reset", null, cancellationToken), cancellationToken);

    public static Task<MatPaperImportGroup> AddRuleToGroupAsync(long groupId, long ruleId, CancellationToken cancellationToken = default) =>
        CallAsync(true, client => client.PostAsync<MatPaperImportGroup>($"tasks/import-groups/{groupId}/rules", new JsonObject { ["ruleId"] = ruleId }, cancellationToken), cancellationToken);

    public static Task<MatPaperImportGroup> RemoveRuleFromGroupAsync(long groupId, long ruleId, CancellationToken cancellationToken = default) => CallAsync(true, async client =>
    {
        await client.DeleteAsync($"tasks/import-groups/{groupId}/rules/{ruleId}", cancellationToken);
        return await client.GetAsync<MatPaperImportGroup>($"tasks/import-groups/{groupId}", cancellationToken);
    }, cancellationToken);

    /// <summary>Moves a rule of a group one place up or down (the order the rules run in).</summary>
    public static Task<MatPaperImportGroup> MoveRuleAsync(long groupId, long ruleId, bool up, CancellationToken cancellationToken = default) =>
        CallAsync(true, client => client.PostAsync<MatPaperImportGroup>($"tasks/import-groups/{groupId}/rules/{ruleId}/move", new JsonObject { ["direction"] = up ? "up" : "down" }, cancellationToken), cancellationToken);

    public static Task<MatPaperTestResult> TestGroupAsync(MatPaperImportGroup group, CancellationToken cancellationToken = default) => CallAsync(false, client =>
        client.PostAsync<MatPaperTestResult>(group.Id == 0 ? "tasks/import-groups/test" : $"tasks/import-groups/{group.Id}/test", new JsonObject { ["settings"] = MatPaperTaskClient.GroupBody(group) }, cancellationToken),
        cancellationToken);

    public static Task<MatPaperBrowseResult> BrowseGroupAsync(MatPaperImportGroup group, string scope, string? path, CancellationToken cancellationToken = default) => CallAsync(false, client =>
        client.PostAsync<MatPaperBrowseResult>(group.Id == 0 ? "tasks/import-groups/browse" : $"tasks/import-groups/{group.Id}/browse",
            new JsonObject { ["scope"] = scope, ["path"] = path, ["settings"] = MatPaperTaskClient.GroupBody(group) }, cancellationToken), cancellationToken);

    public static Task<IReadOnlyList<MatPaperTaskRun>> GroupRunsAsync(long id, int limit = 20, CancellationToken cancellationToken = default) =>
        CallAsync<IReadOnlyList<MatPaperTaskRun>>(false, async client => await client.GetAsync<List<MatPaperTaskRun>>($"tasks/import-groups/{id}/runs?limit={limit}", cancellationToken), cancellationToken);

    // ---- export tasks -----------------------------------------------------------------------------------------------------------------

    public static Task<IReadOnlyList<MatPaperExportTask>> ListExportsAsync(CancellationToken cancellationToken = default) =>
        CallAsync<IReadOnlyList<MatPaperExportTask>>(false, async client => await client.GetAsync<List<MatPaperExportTask>>("tasks/exports", cancellationToken), cancellationToken);

    public static Task<MatPaperExportTask> GetExportAsync(long id, CancellationToken cancellationToken = default) =>
        CallAsync(false, client => client.GetAsync<MatPaperExportTask>($"tasks/exports/{id}", cancellationToken), cancellationToken);

    public static Task<MatPaperExportTask> SaveExportAsync(MatPaperExportTask task, CancellationToken cancellationToken = default) => CallAsync(true, client => task.Id == 0
        ? client.PostAsync<MatPaperExportTask>("tasks/exports", MatPaperTaskClient.ExportBody(task), cancellationToken)
        : client.PatchAsync<MatPaperExportTask>($"tasks/exports/{task.Id}", MatPaperTaskClient.ExportBody(task), cancellationToken), cancellationToken);

    public static Task SetExportEnabledAsync(long id, bool enabled, CancellationToken cancellationToken = default) =>
        CallAsync(true, client => client.PatchAsync<JsonObject>($"tasks/exports/{id}", new JsonObject { ["enabled"] = enabled }, cancellationToken), cancellationToken);

    public static Task DeleteExportAsync(long id, CancellationToken cancellationToken = default) =>
        CallAsync(true, async client => { await client.DeleteAsync($"tasks/exports/{id}", cancellationToken); return true; }, cancellationToken);

    public static Task<string> RunExportAsync(long id, CancellationToken cancellationToken = default) =>
        CallAsync(true, client => client.ActAsync($"tasks/exports/{id}/run", null, cancellationToken), cancellationToken);

    public static Task<IReadOnlyList<MatPaperTaskRun>> ExportRunsAsync(long id, int limit = 20, CancellationToken cancellationToken = default) =>
        CallAsync<IReadOnlyList<MatPaperTaskRun>>(false, async client => await client.GetAsync<List<MatPaperTaskRun>>($"tasks/exports/{id}/runs?limit={limit}", cancellationToken), cancellationToken);

    // ---- the task history -------------------------------------------------------------------------------------------------------------

    /// <summary>The task history, newest first (<paramref name="kind"/>: <c>import</c>, <c>importgroup</c>, <c>export</c>, <c>scan</c>, <c>align</c>; <paramref name="state"/>: <c>running</c>, <c>success</c>, <c>failed</c>, <c>cancelled</c>).</summary>
    public static Task<MatPaperRunPage> ListRunsAsync(string? kind = null, string? state = null, string? text = null, int page = 1, int pageSize = 200,
        CancellationToken cancellationToken = default)
    {
        var query = $"tasks/runs?page={page}&pageSize={Math.Clamp(pageSize, 1, 500)}&sort=started_desc";
        if (!string.IsNullOrEmpty(kind))
        {
            query += "&kind=" + Uri.EscapeDataString(kind);
        }

        if (!string.IsNullOrEmpty(state))
        {
            query += "&state=" + Uri.EscapeDataString(state);
        }

        if (!string.IsNullOrWhiteSpace(text))
        {
            query += "&q=" + Uri.EscapeDataString(text.Trim());
        }

        return CallAsync(false, client => client.GetAsync<MatPaperRunPage>(query, cancellationToken), cancellationToken);
    }

    /// <summary>A run with its log.</summary>
    public static Task<MatPaperTaskRun> GetRunAsync(long id, CancellationToken cancellationToken = default) =>
        CallAsync(false, client => client.GetAsync<MatPaperTaskRun>($"tasks/runs/{id}", cancellationToken), cancellationToken);

    /// <summary>Stops a running run (it ends as cancelled at its next checkpoint).</summary>
    public static Task<string> CancelRunAsync(long id, CancellationToken cancellationToken = default) =>
        CallAsync(true, client => client.ActAsync($"tasks/runs/{id}/cancel", null, cancellationToken), cancellationToken);

    /// <summary>Stops what runs or waits for a task (also a queued run that has no id yet).</summary>
    public static Task<string> CancelTaskAsync(string kind, long taskId, CancellationToken cancellationToken = default) =>
        CallAsync(true, client => client.ActAsync("tasks/runs/cancel", new JsonObject { ["kind"] = kind, ["taskId"] = taskId }, cancellationToken), cancellationToken);

    // ---- connections ------------------------------------------------------------------------------------------------------------------

    public static Task<IReadOnlyList<MatPaperConnection>> ListConnectionsAsync(CancellationToken cancellationToken = default) =>
        CallAsync<IReadOnlyList<MatPaperConnection>>(false, async client => await client.GetAsync<List<MatPaperConnection>>("tasks/connections", cancellationToken), cancellationToken);

    public static Task<MatPaperConnection> GetConnectionAsync(long id, CancellationToken cancellationToken = default) =>
        CallAsync(false, client => client.GetAsync<MatPaperConnection>($"tasks/connections/{id}", cancellationToken), cancellationToken);

    /// <summary>Creates or changes a connection; a password or client secret goes only when one was typed (else MatPaper keeps the stored one).</summary>
    public static Task<MatPaperConnection> SaveConnectionAsync(MatPaperConnection connection, CancellationToken cancellationToken = default) => CallAsync(true, client => connection.Id == 0
        ? client.PostAsync<MatPaperConnection>("tasks/connections", MatPaperTaskClient.ConnectionBody(connection), cancellationToken)
        : client.PatchAsync<MatPaperConnection>($"tasks/connections/{connection.Id}", MatPaperTaskClient.ConnectionBody(connection), cancellationToken), cancellationToken);

    public static Task DeleteConnectionAsync(long id, CancellationToken cancellationToken = default) =>
        CallAsync(true, async client => { await client.DeleteAsync($"tasks/connections/{id}", cancellationToken); return true; }, cancellationToken);

    /// <summary>The page of a part of System in MatPaper's browser (for "In MatPaper öffnen").</summary>
    public static string? WebPage(string relative = "System/ImportTasks") => LibraryService.WebPage(relative);

    /// <summary>Forgets what the account may (tests, a new sign-in).</summary>
    internal static void ForgetAccess()
    {
        lock (Gate)
        {
            _access = null;
        }
    }

    private static JsonObject Settings(MatPaperImportRule rule) => new() { ["settings"] = MatPaperTaskClient.RuleBody(rule, withGroup: false) };

    private static MatPaperTaskClient ClientOf(Library library) => MatPaperTaskClient.Create(library.ServerUrl, LibraryService.SecretOf(library));

    /// <summary>
    /// One call of the task API on the thread pool, after the checks: a MatPaper library, an administrator with <c>tasks</c>, a key that may write for a
    /// change. MatPaper's refusals become a <see cref="BusinessException"/> with the fields it named.
    /// </summary>
    private static Task<T> CallAsync<T>(bool changes, Func<MatPaperTaskClient, Task<T>> call, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        if (LibraryService.Current is not { Kind: LibraryKind.MatPaper } library)
        {
            throw new BusinessException("Die geöffnete Bibliothek liegt nicht auf einem MatPaper-Server.");
        }

        var access = await GetAccessAsync(cancellationToken: cancellationToken);
        if (!access.CanManage)
        {
            throw new BusinessException(access.IsAdmin ? "Dieser MatPaper-Server kennt die Aufgaben über die API noch nicht – er braucht ein Update." : NoAdminMessage);
        }

        if (changes && !access.CanWrite)
        {
            throw new BusinessException(ReadOnlyMessage);
        }

        using var client = ClientOf(library);
        try
        {
            return await call(client);
        }
        catch (MatPaperTaskRefusal refusal)
        {
            throw Translate(refusal);
        }
        catch (StorageException ex)
        {
            throw new BusinessException(ex.Message);
        }
    }, cancellationToken);

    /// <summary>MatPaper's refusal as a business error: its fields as the forms name them, the first one as <see cref="BusinessException.Field"/>.</summary>
    internal static BusinessException Translate(MatPaperTaskRefusal refusal)
    {
        if (refusal.Status == HttpStatusCode.Unauthorized)
        {
            return new BusinessException("Der MatPaper-Server kennt die Anmeldung dieses Computers nicht (mehr) – melde ihn unter Bibliotheken neu an.");
        }

        var fields = refusal.Errors.Where(error => error.Key.Length > 0).ToDictionary(error => FieldOf(error.Key), error => error.Value, StringComparer.OrdinalIgnoreCase);
        var whole = refusal.Errors.TryGetValue("", out var general) ? general : null;
        if (fields.Count == 0)
        {
            return new BusinessException(whole ?? refusal.Message);
        }

        var first = fields.First();
        return new BusinessException(fields.Count == 1 ? first.Value : string.Join(" ", fields.Values), first.Key) { Errors = fields };
    }

    /// <summary>The form field of a field MatPaper names: the same dotted name (<c>mail.host</c>), the lists of ids by their names.</summary>
    private static string FieldOf(string field) => field switch
    {
        "tagIds" => "tags",
        "export.tagIds" => "export.tags",
        _ => field,
    };

    /// <summary>"Täglich um 08:00" for the simple schedules of MatPaper's browser, else the five fields; empty: only on demand.</summary>
    public static string DescribeCron(string? cron)
    {
        if (string.IsNullOrWhiteSpace(cron))
        {
            return "Nur von Hand";
        }

        var parts = cron.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 5)
        {
            return cron;
        }

        var (minute, hour, day, month, weekday) = (parts[0], parts[1], parts[2], parts[3], parts[4]);
        static bool Number(string value) => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out _);
        string Time() => $"{int.Parse(hour, CultureInfo.InvariantCulture):00}:{int.Parse(minute, CultureInfo.InvariantCulture):00}";
        if (minute.StartsWith("*/", StringComparison.Ordinal) && hour == "*" && day == "*" && month == "*" && weekday == "*")
        {
            return $"Alle {minute[2..]} Minuten";
        }

        if (Number(minute) && hour == "*" && day == "*" && month == "*" && weekday == "*")
        {
            return $"Stündlich zur Minute {minute}";
        }

        if (Number(minute) && Number(hour) && day == "*" && month == "*" && weekday == "*")
        {
            return $"Täglich um {Time()}";
        }

        if (Number(minute) && Number(hour) && day == "*" && month == "*" && int.TryParse(weekday, out var dayOfWeek) && dayOfWeek is >= 0 and <= 7)
        {
            return $"{CultureInfo.GetCultureInfo("de-DE").DateTimeFormat.GetDayName((DayOfWeek)(dayOfWeek % 7))}s um {Time()}";
        }

        if (Number(minute) && Number(hour) && Number(day) && month == "*" && weekday == "*")
        {
            return $"Monatlich am {day}. um {Time()}";
        }

        return cron;
    }
}
