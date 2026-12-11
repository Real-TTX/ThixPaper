using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ThixPaper.Core.Infrastructure;
using ThixPaper.Core.Models;
using ThixPaper.Core.Platform;

namespace ThixPaper.Core.Sources;

/// <summary>
/// MatPaper refused a call of the task API: its status and every field it named (<c>{"errors": {"mail.host": "…"}}</c>, dotted names for nested fields,
/// <c>""</c> for the request as a whole).
/// </summary>
internal sealed class MatPaperTaskRefusal(HttpStatusCode status, IReadOnlyDictionary<string, string> errors)
    : Exception(errors.Count > 0 ? string.Join(" ", errors.Values) : $"Der MatPaper-Server hat die Anfrage abgelehnt ({(int)status}).")
{
    public HttpStatusCode Status { get; } = status;

    public IReadOnlyDictionary<string, string> Errors { get; } = errors;
}

/// <summary>
/// The HTTP client of MatPaper's import, export and connection API (<c>/api/v1/tasks/…</c>, administrators only; docs/API.md of MatPaper). It sends the
/// bodies as MatPaper reads them (ids instead of <c>{id, name}</c>, a field that may be empty as JSON null, a secret only when one was typed) and asks
/// for German messages. A refusal is a <see cref="MatPaperTaskRefusal"/>; a server that does not answer a <see cref="StorageException"/>.
/// </summary>
internal sealed class MatPaperTaskClient : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;

    private MatPaperTaskClient(HttpClient http) => _http = http;

    /// <summary>A client for the server and key of a library; tests answer through <see cref="MatPaperClient.HandlerForTests"/>.</summary>
    public static MatPaperTaskClient Create(string serverUrl, string? apiKey)
    {
        var http = new HttpClient(MatPaperClient.HandlerForTests?.Invoke() ?? new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }, disposeHandler: true)
        {
            BaseAddress = new Uri(serverUrl.TrimEnd('/') + "/api/v1/"),
            Timeout = TimeSpan.FromMinutes(2),
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"{AppInfo.ProductName}/{AppInfo.Version}");
        http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("de");
        if (!string.IsNullOrEmpty(apiKey))
        {
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        return new MatPaperTaskClient(http);
    }

    public Task<T> GetAsync<T>(string path, CancellationToken cancellationToken) => SendAsync<T>(HttpMethod.Get, path, null, cancellationToken);

    public Task<T> PostAsync<T>(string path, JsonNode? body, CancellationToken cancellationToken) => SendAsync<T>(HttpMethod.Post, path, body, cancellationToken);

    public Task<T> PatchAsync<T>(string path, JsonNode body, CancellationToken cancellationToken) => SendAsync<T>(HttpMethod.Patch, path, body, cancellationToken);

    /// <summary>An action that answers <c>{"ok": true, "message": "…"}</c> (run now, start over, cancel); returns the message.</summary>
    public async Task<string> ActAsync(string path, JsonNode? body, CancellationToken cancellationToken)
    {
        var answer = await SendAsync<JsonObject>(HttpMethod.Post, path, body, cancellationToken);
        return (string?)answer["message"] ?? "";
    }

    public async Task DeleteAsync(string path, CancellationToken cancellationToken)
    {
        using var response = await SendRawAsync(HttpMethod.Delete, path, null, cancellationToken);
    }

    // ---- bodies -----------------------------------------------------------------------------------------------------------------

    /// <summary>The body of an import rule (<paramref name="withGroup"/>: <c>groupId</c> is sent – it moves the rule to the end of the group).</summary>
    public static JsonObject RuleBody(MatPaperImportRule rule, bool withGroup)
    {
        var body = new JsonObject
        {
            ["name"] = rule.Name,
            ["type"] = rule.Type,
            ["enabled"] = rule.Enabled,
            ["cron"] = Text(rule.Cron),
            ["storageLocationId"] = Id(rule.StorageLocation),
            ["correspondentId"] = Id(rule.Correspondent),
            ["documentTypeId"] = Id(rule.DocumentType),
            ["projectId"] = Id(rule.Project),
            ["tagIds"] = Ids(rule.Tags),
            ["ownerUserId"] = Id(rule.Owner),
            ["skipInbox"] = rule.SkipInbox,
            ["isCommon"] = rule.IsCommon,
            ["lookbackMode"] = rule.LookbackMode,
            ["lookbackDays"] = rule.LookbackDays,
            ["lookbackDate"] = rule.LookbackDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["maxPerRun"] = rule.MaxPerRun,
        };
        if (withGroup)
        {
            body["groupId"] = Id(rule.Group);
        }

        switch (rule.Type)
        {
            case "imap" or "pop3":
                var mail = rule.Mail ?? new MatPaperMailSource();
                var mailBody = new JsonObject
                {
                    ["connectionId"] = Id(mail.Connection),
                    ["host"] = Text(mail.Host),
                    ["port"] = mail.Port,
                    ["useSsl"] = mail.UseSsl,
                    ["username"] = Text(mail.Username),
                    ["folder"] = Text(mail.Folder),
                    ["onlyUnread"] = mail.OnlyUnread,
                    ["fromFilter"] = Text(mail.FromFilter),
                    ["toFilter"] = Text(mail.ToFilter),
                    ["subjectFilter"] = Text(mail.SubjectFilter),
                    ["senderRegex"] = Text(mail.SenderRegex),
                    ["subjectRegex"] = Text(mail.SubjectRegex),
                    ["filterWhere"] = mail.FilterWhere,
                    ["attachmentExtensions"] = Text(mail.AttachmentExtensions),
                    ["importBodyAsPdf"] = mail.ImportBodyAsPdf,
                    ["markSeen"] = mail.MarkSeen,
                    ["flag"] = mail.Flag,
                    ["postAction"] = mail.PostAction,
                    ["moveToFolder"] = Text(mail.MoveToFolder),
                };
                Secret(mailBody, "password", mail.Password);
                body["mail"] = mailBody;
                break;
            case "smb":
                var smb = rule.Smb ?? new MatPaperSmbSource();
                var smbBody = new JsonObject
                {
                    ["connectionId"] = Id(smb.Connection),
                    ["host"] = Text(smb.Host),
                    ["share"] = Text(smb.Share),
                    ["path"] = Text(smb.Path),
                    ["domain"] = Text(smb.Domain),
                    ["username"] = Text(smb.Username),
                    ["pattern"] = Text(smb.Pattern) ?? "*",
                    ["recursive"] = smb.Recursive,
                    ["postAction"] = smb.PostAction,
                    ["moveToPath"] = Text(smb.MoveToPath),
                };
                Secret(smbBody, "password", smb.Password);
                body["smb"] = smbBody;
                break;
            default:
                var folder = rule.Filesystem ?? new MatPaperFilesystemSource();
                body["filesystem"] = new JsonObject
                {
                    ["sourcePath"] = Text(folder.SourcePath),
                    ["pattern"] = Text(folder.Pattern) ?? "*",
                    ["recursive"] = folder.Recursive,
                    ["postAction"] = folder.PostAction,
                    ["moveToPath"] = Text(folder.MoveToPath),
                };
                break;
        }

        return body;
    }

    public static JsonObject GroupBody(MatPaperImportGroup group) => new()
    {
        ["name"] = group.Name,
        ["enabled"] = group.Enabled,
        ["cron"] = Text(group.Cron),
        ["source"] = group.Source is { } source
            ? new JsonObject { ["type"] = source.Type, ["connectionId"] = Id(source.Connection), ["share"] = Text(source.Share), ["path"] = Text(source.Path) }
            : null,
        ["storageLocationId"] = Id(group.StorageLocation),
        ["ownerUserId"] = Id(group.Owner),
        ["isCommon"] = group.IsCommon,
        ["skipInbox"] = group.SkipInbox,
        ["projectId"] = Id(group.Project),
        ["tagIds"] = Ids(group.Tags),
    };

    public static JsonObject ExportBody(MatPaperExportTask task)
    {
        var body = new JsonObject { ["name"] = task.Name, ["type"] = task.Type, ["enabled"] = task.Enabled, ["cron"] = Text(task.Cron) };
        if (task.Type == "backup")
        {
            var backup = task.Backup ?? new MatPaperBackupSettings();
            body["backup"] = new JsonObject
            {
                ["targetPath"] = Text(backup.TargetPath),
                ["includeConfig"] = backup.IncludeConfig,
                ["includeDocuments"] = backup.IncludeDocuments,
                ["retention"] = backup.Retention,
            };
        }
        else
        {
            var export = task.Export ?? new MatPaperExportSettings();
            body["export"] = new JsonObject
            {
                ["tagIds"] = Ids(export.Tags),
                ["correspondentId"] = Id(export.Correspondent),
                ["documentTypeId"] = Id(export.DocumentType),
                ["projectId"] = Id(export.Project),
                ["ownerUserId"] = Id(export.Owner),
                ["sourceLocationId"] = Id(export.SourceLocation),
                ["sourceFolder"] = Text(export.SourceFolder),
                ["targetLocationId"] = Id(export.TargetLocation),
                ["pathTemplate"] = Text(export.PathTemplate),
            };
        }

        return body;
    }

    public static JsonObject ConnectionBody(MatPaperConnection connection)
    {
        var body = new JsonObject
        {
            ["name"] = connection.Name,
            ["kind"] = connection.Kind,
            ["authMode"] = connection.AuthMode,
            ["provider"] = connection.Provider,
            ["username"] = Text(connection.Username),
            ["domain"] = Text(connection.Domain),
            ["host"] = Text(connection.Host),
            ["port"] = connection.Port,
            ["useSsl"] = connection.UseSsl,
            ["share"] = Text(connection.Share),
            ["path"] = Text(connection.Path),
            ["rootFolderId"] = Text(connection.RootFolderId),
            ["driveId"] = Text(connection.DriveId),
            ["rootItemId"] = Text(connection.RootItemId),
            ["oauthClientId"] = Text(connection.OauthClientId),
        };
        Secret(body, "password", connection.Password);
        Secret(body, "oauthClientSecret", connection.OauthClientSecret);
        return body;
    }

    public void Dispose() => _http.Dispose();

    private static JsonNode? Id(MatPaperRef? reference) => reference is { Id: > 0 } ? JsonValue.Create(reference.Id) : null;

    private static JsonArray Ids(IEnumerable<MatPaperRef> references) => new([.. references.Select(reference => (JsonNode?)JsonValue.Create(reference.Id))]);

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>A secret goes only when one was typed: without it MatPaper keeps the stored one.</summary>
    private static void Secret(JsonObject body, string name, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            body[name] = value;
        }
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, JsonNode? body, CancellationToken cancellationToken)
    {
        using var response = await SendRawAsync(method, path, body, cancellationToken);
        try
        {
            return JsonSerializer.Deserialize<T>(await response.Content.ReadAsStringAsync(cancellationToken), Json)
                   ?? throw new StorageException(StorageErrorKind.Unknown, "Der MatPaper-Server hat eine leere Antwort geschickt.");
        }
        catch (JsonException ex)
        {
            throw new StorageException(StorageErrorKind.Unknown, "Der MatPaper-Server hat eine unlesbare Antwort geschickt.", ex);
        }
    }

    private async Task<HttpResponseMessage> SendRawAsync(HttpMethod method, string path, JsonNode? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        }

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw new StorageException(StorageErrorKind.Unreachable, $"Der MatPaper-Server ist nicht erreichbar ({_http.BaseAddress?.Host}).", ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new StorageException(StorageErrorKind.Unreachable, "Der MatPaper-Server antwortet nicht.", ex);
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        var errors = new Dictionary<string, string>();
        try
        {
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            if (document.RootElement.TryGetProperty("errors", out var list) && list.ValueKind == JsonValueKind.Object)
            {
                foreach (var error in list.EnumerateObject())
                {
                    errors[error.Name] = error.Value.ToString();
                }
            }
        }
        catch (JsonException)
        {
            // no JSON
        }

        var status = response.StatusCode;
        response.Dispose();
        throw new MatPaperTaskRefusal(status, errors);
    }
}
