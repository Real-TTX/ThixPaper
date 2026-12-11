using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using MatPaper.Core.Infrastructure;
using MatPaper.Core.Platform;

namespace MatPaper.Core.Sources;

/// <summary>The answer of <c>GET /api/v1/me</c>: whose key it is, whether it may write, what this MatPaper can (<c>features</c>) and its archive numbers.</summary>
public sealed record MatPaperAccount(long Id, string Username, string DisplayName, string Role, bool CanWrite, string KeyName, IReadOnlyList<string>? Features = null)
{
    /// <summary>An administrator: the blocklist and the document types are theirs.</summary>
    public bool IsAdmin { get; init; }

    /// <summary>Whether the archive numbers are on and how they look; null: a MatPaper from before (they count as on).</summary>
    public MatPaperArchiveNumbers? ArchiveNumbers { get; init; }

    /// <summary>MatPaper changes title, date, correspondent, type, project, ASN and the inbox through the API (<c>features: ["filing"]</c>).</summary>
    public bool CanFile => Has("filing");

    public bool CanDelete => Has("delete");

    public bool HasThumbnails => Has("thumbnail");

    /// <summary><c>view=web</c> of the lists and <c>GET documents/removed</c>.</summary>
    public bool HasWebView => Has("web-view");

    /// <summary>MatPaper's inbox: ignored, storage locations, keep/refile, analyze, process, suggestions, the new fields of a document.</summary>
    public bool HasInbox => Has("inbox");

    public bool CanBlock => Has("block");

    public bool HasTrash => Has("trash");

    public bool HasNames => Has("names");

    public bool CanShare => Has("share");

    /// <summary>Title, storage location, common area and <c>createNames</c> of an upload.</summary>
    public bool HasUploadFiling => Has("upload-filing");

    public bool HasArchiveNumbers => ArchiveNumbers?.Enabled != false;

    private bool Has(string feature) => Features?.Contains(feature) == true;
}

public sealed record MatPaperArchiveNumbers(bool Enabled, string? Format, string? Prefix, int Digits);

/// <summary>The start of the sign-in of this computer in the browser (<c>POST device/start</c>): the code the person confirms and where.</summary>
public sealed record MatPaperDeviceStart(string DeviceCode, string UserCode, string VerificationUrl, int Interval, int ExpiresIn);

/// <summary>What <c>POST device/poll</c> gives once the person allowed this computer: its own key (<c>mp_…</c>) and whose it is.</summary>
public sealed record MatPaperDeviceToken(string Token, string? AccountName);

public sealed record MatPaperNamed(long Id, string Name, string? Color = null);

/// <summary>A correspondent, tag, document type or project with all its fields (feature <c>names</c>); a field a kind has not stays null.</summary>
public sealed record MatPaperName
{
    public long Id { get; init; }
    public string Name { get; init; } = "";
    public string? Color { get; init; }
    public string? MatchPattern { get; init; }
    public string? Email { get; init; }
    public string? Phone { get; init; }
    public string? Address { get; init; }
    public string? Notes { get; init; }
    public int DocumentCount { get; init; }
    public bool IsCommon { get; init; }
    public MatPaperNamed? Owner { get; init; }

    /// <summary>A project: its owner or an administrator may change it; null for the other kinds (anybody's, types: administrators').</summary>
    public bool? CanEdit { get; init; }
}

public sealed record MatPaperInvoice
{
    public string? Number { get; init; }
    public decimal? Net { get; init; }
    public decimal? Tax { get; init; }
    public decimal? Gross { get; init; }
    public string? Currency { get; init; }
    public DateOnly? DueDate { get; init; }
    public bool FromEInvoice { get; init; }
    public bool HasXml { get; init; }
    public string? SellerVatId { get; init; }
    public string? SellerIban { get; init; }
    public string? BuyerName { get; init; }
    public string? BuyerReference { get; init; }
}

/// <summary>A document as MatPaper's API describes it (docs/API.md of MatPaper).</summary>
public sealed record MatPaperDocument
{
    public long Id { get; init; }
    public string Title { get; init; } = "";
    public DateOnly? Date { get; init; }
    public DateTime Added { get; init; }
    public DateTime Modified { get; init; }
    public MatPaperNamed? Correspondent { get; init; }
    public MatPaperNamed? DocumentType { get; init; }
    public MatPaperNamed? Project { get; init; }
    public List<MatPaperNamed> Tags { get; init; } = [];

    /// <summary><c>pending</c> (in the inbox), <c>reviewed</c>, <c>ignored</c>.</summary>
    public string Review { get; init; } = "pending";

    public long? ArchiveSerialNumber { get; init; }
    public string FileName { get; init; } = "";
    public string ContentType { get; init; } = "application/octet-stream";
    public long FileSize { get; init; }
    public int PageCount { get; init; }
    public string? ContentHash { get; init; }
    public MatPaperInvoice? Invoice { get; init; }

    /// <summary><c>done</c>, <c>queued</c>, <c>running</c>, <c>deferred</c>, <c>failed</c> (feature <c>inbox</c>; null before).</summary>
    public string? Processing { get; init; }

    public MatPaperNamed? StorageLocation { get; init; }
    public MatPaperNamed? Owner { get; init; }
    public bool IsCommon { get; init; }

    /// <summary>Null from a MatPaper before the feature <c>inbox</c>: it decides itself.</summary>
    public bool? CanEdit { get; init; }

    public bool? IsOwner { get; init; }
    public bool Deleted { get; init; }
}

internal sealed record MatPaperDocumentPage(List<MatPaperDocument> Items, int Total, int Page, int PageSize);

/// <summary>What left a list (<c>GET documents/removed</c>): the ids, and the moment of the answer to send as the next <c>since</c>.</summary>
internal sealed record MatPaperRemoved(List<long> Ids, DateTimeOffset Until);

internal sealed record MatPaperStorageLocation(long Id, string Name, bool IsDefault, string? Kind);

internal sealed record MatPaperSuggestions(List<string>? Correspondents, MatPaperNamed? ExistingCorrespondent, long? ArchiveSerialNumber);

internal sealed record MatPaperBlocked(long Id, string? Name, string? OriginalFileName, string? ContentHash, MatPaperNamed? Owner, DateTimeOffset Created);

internal sealed record MatPaperShareLink(long Id, string Url, DateTimeOffset? Expires, DateTimeOffset Created);

internal sealed record MatPaperNextNumber(long Number, string? Text);

internal sealed record MatPaperUploaded(string Name, string Status, long? Id);

internal sealed record MatPaperUploadAnswer(List<MatPaperUploaded> Documents, List<string> Failed);

/// <summary>What an upload brings besides the file (title, storage location, common area and <c>createNames</c> only with the feature <c>upload-filing</c>).</summary>
internal sealed record MatPaperUpload
{
    public string? Correspondent { get; init; }
    public string? DocumentType { get; init; }
    public string? Project { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
    public string? Title { get; init; }
    public long? StorageLocation { get; init; }
    public bool? IsCommon { get; init; }
    public bool CreateNames { get; init; }
}

/// <summary>What <c>PATCH /api/v1/documents/{id}</c> takes: only what is sent changes.</summary>
internal sealed record MatPaperChange
{
    public decimal? Gross { get; init; }
    public decimal? Net { get; init; }
    public decimal? Tax { get; init; }
    public string? Currency { get; init; }
    public DateOnly? DueDate { get; init; }
    public string? InvoiceNumber { get; init; }
    public bool ClearAmounts { get; init; }
    public List<string>? AddTags { get; init; }
    public List<string>? RemoveTags { get; init; }
}

/// <summary>
/// The HTTP client of MatPaper's API (<c>/api/v1</c>) with a personal key (<c>mp_…</c>, Account → API in MatPaper). Every answer that is not a success is a
/// <see cref="StorageException"/> with a German message (a refusal of a field: MatPaper's own words).
/// </summary>
internal sealed class MatPaperClient : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly HttpClient _http;

    private MatPaperClient(HttpClient http) => _http = http;

    /// <summary>The name of this app in MatPaper's list of connected apps.</summary>
    public const string ClientId = "thixpaper"; // the id the servers know this app by (MatPhoto, MatPaper, MatDo, MatBill, MatGate/MatDesk register it): it stays

    /// <summary>Tests hand in their own handler (a fake MatPaper in memory).</summary>
    internal static Func<HttpMessageHandler>? HandlerForTests { get; set; }

    public static MatPaperClient Create(string serverUrl, string? apiKey)
    {
        var http = new HttpClient(HandlerForTests?.Invoke() ?? new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }, disposeHandler: true)
        {
            BaseAddress = new Uri(serverUrl.TrimEnd('/') + "/api/v1/"),
            Timeout = TimeSpan.FromMinutes(5),
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"{AppInfo.ProductName}/{AppInfo.Version}");
        if (!string.IsNullOrEmpty(apiKey))
        {
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        return new MatPaperClient(http);
    }

    /// <summary>Starts the sign-in of this computer: MatPaper answers a code that the person confirms in the browser.</summary>
    public async Task<MatPaperDeviceStart> StartDeviceSignInAsync(string deviceName, CancellationToken cancellationToken)
    {
        using var response = await PostDeviceAsync("device/start", new { client = ClientId, deviceName }, cancellationToken);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed or HttpStatusCode.Unauthorized)
        {
            // a MatPaper from before the sign-in in the browser
            throw new StorageException(StorageErrorKind.Unknown, "Dieser MatPaper-Server kennt die Anmeldung im Browser noch nicht – er braucht ein Update.");
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new StorageException(StorageErrorKind.Unknown,
                await ReadRefusalAsync(response, cancellationToken) ?? $"Der MatPaper-Server hat die Anmeldung abgelehnt ({(int)response.StatusCode}).");
        }

        return await ReadAsync<MatPaperDeviceStart>(response, cancellationToken);
    }

    /// <summary>The key of this computer once the person allowed it in the browser; null while it waits (428).</summary>
    public async Task<MatPaperDeviceToken?> PollDeviceSignInAsync(string deviceCode, CancellationToken cancellationToken)
    {
        using var response = await PostDeviceAsync("device/poll", new { deviceCode }, cancellationToken);
        if (response.StatusCode is HttpStatusCode.PreconditionRequired or HttpStatusCode.Accepted)
        {
            return null;
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new StorageException(StorageErrorKind.Authentication,
                await ReadRefusalAsync(response, cancellationToken) ?? "Die Anmeldung wurde abgelehnt oder ist abgelaufen. Bitte noch einmal.");
        }

        var token = await ReadAsync<MatPaperDeviceToken>(response, cancellationToken);
        return string.IsNullOrEmpty(token.Token) ? throw Unreadable() : token;
    }

    public Task<MatPaperAccount> GetAccountAsync(CancellationToken cancellationToken) => GetJsonAsync<MatPaperAccount>("me", cancellationToken);

    /// <summary>
    /// One page of a list: <paramref name="review"/> <c>any</c> without <paramref name="web"/> (everything the person may see, an older MatPaper), else the list of
    /// the browser (<c>view=web</c>: <c>archive</c>, <c>pending</c>, <c>ignored</c>, <c>deleted</c>).
    /// </summary>
    public Task<MatPaperDocumentPage> GetDocumentsAsync(int page, DateTimeOffset? changedSince, CancellationToken cancellationToken, string review = "any", bool web = false)
    {
        var query = $"documents?review={review}&sort=added&pageSize=500&page={page}" + (web ? "&view=web" : "");
        if (changedSince is { } since)
        {
            query += "&changedSince=" + Moment(since);
        }

        return GetJsonAsync<MatPaperDocumentPage>(query, cancellationToken);
    }

    /// <summary>The ids that left a list of the browser since a moment (<c>GET documents/removed</c>).</summary>
    public Task<MatPaperRemoved> GetRemovedAsync(string review, DateTimeOffset since, CancellationToken cancellationToken) =>
        GetJsonAsync<MatPaperRemoved>($"documents/removed?view=web&review={review}&since={Moment(since)}", cancellationToken);

    public Task<List<MatPaperStorageLocation>> GetStorageLocationsAsync(CancellationToken cancellationToken) =>
        GetJsonAsync<List<MatPaperStorageLocation>>("storage-locations", cancellationToken);

    /// <summary>"Neu analysieren": only the empty fields, all with <paramref name="overwrite"/>.</summary>
    public Task<MatPaperDocument> AnalyzeAsync(long id, bool overwrite, CancellationToken cancellationToken) =>
        SendJsonAsync<MatPaperDocument>(HttpMethod.Post, $"documents/{id}/analyze", new { overwrite }, cancellationToken);

    /// <summary>Starts the text recognition of a found file (<c>processing: deferred</c>).</summary>
    public Task<MatPaperDocument> ProcessAsync(long id, CancellationToken cancellationToken) =>
        SendJsonAsync<MatPaperDocument>(HttpMethod.Post, $"documents/{id}/process", null, cancellationToken);

    public Task<MatPaperSuggestions> GetSuggestionsAsync(long id, CancellationToken cancellationToken) =>
        GetJsonAsync<MatPaperSuggestions>($"documents/{id}/suggestions", cancellationToken);

    public Task<MatPaperDocument> RestoreAsync(long id, CancellationToken cancellationToken) =>
        SendJsonAsync<MatPaperDocument>(HttpMethod.Post, $"documents/{id}/restore", null, cancellationToken);

    public Task<List<MatPaperBlocked>> GetBlocklistAsync(CancellationToken cancellationToken) => GetJsonAsync<List<MatPaperBlocked>>("blocklist", cancellationToken);

    public async Task ReleaseBlockedAsync(long id, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"blocklist/{id}"), cancellationToken);
    }

    /// <summary>The names of a list (<c>correspondents</c>, <c>tags</c>, <c>document-types</c>, <c>projects</c>) with all their fields.</summary>
    public Task<List<MatPaperName>> GetNameEntriesAsync(string list, CancellationToken cancellationToken) => GetJsonAsync<List<MatPaperName>>(list, cancellationToken);

    public Task<MatPaperName> CreateNameAsync(string list, System.Text.Json.Nodes.JsonObject body, CancellationToken cancellationToken) =>
        SendJsonAsync<MatPaperName>(HttpMethod.Post, list, body, cancellationToken);

    public Task<MatPaperName> ChangeNameAsync(string list, long id, System.Text.Json.Nodes.JsonObject body, CancellationToken cancellationToken) =>
        SendJsonAsync<MatPaperName>(HttpMethod.Patch, $"{list}/{id}", body, cancellationToken);

    public async Task DeleteNameAsync(string list, long id, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"{list}/{id}"), cancellationToken);
    }

    public Task<List<MatPaperShareLink>> GetShareLinksAsync(long id, CancellationToken cancellationToken) =>
        GetJsonAsync<List<MatPaperShareLink>>($"documents/{id}/share-links", cancellationToken);

    public Task<MatPaperShareLink> CreateShareLinkAsync(long id, DateTimeOffset? expires, CancellationToken cancellationToken) =>
        SendJsonAsync<MatPaperShareLink>(HttpMethod.Post, $"documents/{id}/share-links",
            new System.Text.Json.Nodes.JsonObject { ["expires"] = expires?.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture) },
            cancellationToken);

    public async Task DeleteShareLinkAsync(long linkId, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"share-links/{linkId}"), cancellationToken);
    }

    public Task<MatPaperNextNumber> GetNextArchiveNumberAsync(CancellationToken cancellationToken) => GetJsonAsync<MatPaperNextNumber>("archive-numbers/next", cancellationToken);

    /// <summary>The original XML of an imported XRechnung into a file.</summary>
    public async Task DownloadXmlAsync(long id, string targetPath, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(new HttpRequestMessage(HttpMethod.Get, $"documents/{id}/xml"), cancellationToken, HttpCompletionOption.ResponseHeadersRead);
        var temporary = targetPath + ".part";
        await using (var file = File.Create(temporary))
        {
            await response.Content.CopyToAsync(file, cancellationToken);
        }

        File.Move(temporary, targetPath, overwrite: true);
    }

    private static string Moment(DateTimeOffset moment) => Uri.EscapeDataString(moment.UtcDateTime.ToString("O"));

    private async Task<T> SendJsonAsync<T>(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = new StringContent(body is System.Text.Json.Nodes.JsonNode node ? node.ToJsonString() : JsonSerializer.Serialize(body, Json),
                System.Text.Encoding.UTF8, "application/json");
        }

        using var response = await SendAsync(request, cancellationToken);
        return await ReadAsync<T>(response, cancellationToken);
    }

    public Task<MatPaperDocument> GetDocumentAsync(long id, CancellationToken cancellationToken) => GetJsonAsync<MatPaperDocument>($"documents/{id}", cancellationToken);

    public async Task<string> GetTextAsync(long id, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(new HttpRequestMessage(HttpMethod.Get, $"documents/{id}/text"), cancellationToken);
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    public async Task DownloadFileAsync(long id, string targetPath, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(new HttpRequestMessage(HttpMethod.Get, $"documents/{id}/file"), cancellationToken, HttpCompletionOption.ResponseHeadersRead);
        var temporary = targetPath + ".part";
        await using (var file = File.Create(temporary))
        {
            await response.Content.CopyToAsync(file, cancellationToken);
        }

        File.Move(temporary, targetPath, overwrite: true);
    }

    /// <summary>
    /// <c>PATCH documents/{id}</c>: the amounts and tags of <paramref name="change"/>, plus the filing fields of <paramref name="filing"/> – a field not in it
    /// stays, a field with JSON null is cleared (MatPaper tells the two apart).
    /// </summary>
    public async Task<MatPaperDocument> ChangeAsync(long id, MatPaperChange change, System.Text.Json.Nodes.JsonObject? filing, CancellationToken cancellationToken)
    {
        var body = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(change, Json))!.AsObject();
        if (filing is not null)
        {
            foreach (var (key, value) in filing.ToList())
            {
                filing.Remove(key);
                body[key] = value;
            }
        }

        using var request = new HttpRequestMessage(HttpMethod.Patch, $"documents/{id}") { Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json") };
        using var response = await SendAsync(request, cancellationToken);
        return await response.Content.ReadFromJsonAsync<MatPaperDocument>(Json, cancellationToken) ?? throw Unreadable();
    }

    public async Task<MatPaperUploadAnswer> UploadAsync(string path, MatPaperUpload upload, CancellationToken cancellationToken)
    {
        using var form = new MultipartFormDataContent();
        var file = new StreamContent(File.OpenRead(path));
        file.Headers.ContentType = new MediaTypeHeaderValue(Files.DocumentFormats.ContentTypeOf(path));
        form.Add(file, "file", Path.GetFileName(path));
        void Field(string name, string? value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                form.Add(new StringContent(value), name);
            }
        }

        Field("correspondent", upload.Correspondent);
        Field("type", upload.DocumentType);
        Field("project", upload.Project);
        foreach (var tag in upload.Tags)
        {
            Field("tag", tag);
        }

        Field("title", upload.Title);
        Field("storageLocation", upload.StorageLocation?.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Field("isCommon", upload.IsCommon is { } common ? (common ? "true" : "false") : null);
        Field("createNames", upload.CreateNames ? "true" : null);

        using var request = new HttpRequestMessage(HttpMethod.Post, "documents") { Content = form };
        using var response = await SendAsync(request, cancellationToken);
        return await response.Content.ReadFromJsonAsync<MatPaperUploadAnswer>(Json, cancellationToken) ?? throw Unreadable();
    }

    /// <summary><c>DELETE documents/{id}</c>: MatPaper deletes it into its bin as its own page does; <paramref name="block"/>: "Löschen und sperren".</summary>
    public async Task DeleteAsync(long id, CancellationToken cancellationToken, bool block = false)
    {
        using var response = await SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"documents/{id}" + (block ? "?block=true" : "")), cancellationToken);
    }

    /// <summary>MatPaper's own thumbnail of a document (WebP); null when it has none.</summary>
    public async Task<byte[]?> GetThumbnailAsync(long id, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(new HttpRequestMessage(HttpMethod.Get, $"documents/{id}/thumbnail"), cancellationToken);
            return await response.Content.ReadAsByteArrayAsync(cancellationToken);
        }
        catch (StorageException exception) when (exception.Kind == StorageErrorKind.Unknown)
        {
            return null; // 404: none yet
        }
    }

    public Task<List<MatPaperNamed>> GetNamesAsync(string list, CancellationToken cancellationToken) => GetJsonAsync<List<MatPaperNamed>>(list, cancellationToken);

    public void Dispose() => _http.Dispose();

    private async Task<T> GetJsonAsync<T>(string path, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(new HttpRequestMessage(HttpMethod.Get, path), cancellationToken);
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(Json, cancellationToken) ?? throw Unreadable();
        }
        catch (JsonException)
        {
            throw Unreadable();
        }
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(Json, cancellationToken) ?? throw Unreadable();
        }
        catch (JsonException)
        {
            throw Unreadable();
        }
    }

    /// <summary>A post of the sign-in: the answer comes back whatever its status (428 means "still waiting").</summary>
    private async Task<HttpResponseMessage> PostDeviceAsync(string path, object body, CancellationToken cancellationToken)
    {
        try
        {
            return await _http.PostAsJsonAsync(path, body, Json, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw new StorageException(StorageErrorKind.Unreachable, $"Der MatPaper-Server ist nicht erreichbar ({_http.BaseAddress?.Host}).", ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new StorageException(StorageErrorKind.Unreachable, "Der MatPaper-Server antwortet nicht.", ex);
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken,
        HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead)
    {
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, completion, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw new StorageException(StorageErrorKind.Unreachable, $"Der MatPaper-Server ist nicht erreichbar ({_http.BaseAddress?.Host}).", ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new StorageException(StorageErrorKind.Unreachable, "Der MatPaper-Server antwortet nicht.", ex);
        }
        finally
        {
            request.Dispose();
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        var (refusal, field) = await ReadRefusalWithFieldAsync(response, cancellationToken);
        var status = response.StatusCode;
        response.Dispose();
        var (kind, message) = status switch
        {
            HttpStatusCode.Unauthorized => (StorageErrorKind.Authentication, "Der MatPaper-Server kennt die Anmeldung dieses Computers nicht (mehr) – melde ihn unter Bibliotheken neu an."),
            HttpStatusCode.Forbidden => (StorageErrorKind.AccessDenied, refusal ?? "Die Anmeldung darf das nicht (nur lesen?)."),
            HttpStatusCode.NotFound => (StorageErrorKind.Unknown, refusal ?? "Der MatPaper-Server kennt das Dokument nicht (mehr)."),
            _ => (StorageErrorKind.Unknown, refusal ?? $"Der MatPaper-Server hat die Anfrage abgelehnt ({(int)status})."),
        };
        throw new StorageException(kind, message) { Field = field, Status = (int)status };
    }

    /// <summary>MatPaper's refusals are <c>{"errors": {"field": "message"}}</c>.</summary>
    private static async Task<string?> ReadRefusalAsync(HttpResponseMessage response, CancellationToken cancellationToken) =>
        (await ReadRefusalWithFieldAsync(response, cancellationToken)).Message;

    /// <summary>The messages of a refusal and the first field it names ("" – the request as a whole – counts as none).</summary>
    private static async Task<(string? Message, string? Field)> ReadRefusalWithFieldAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            if (document.RootElement.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Object)
            {
                var fields = errors.EnumerateObject().ToList();
                return (string.Join(" ", fields.Select(error => error.Value.ToString())), fields.Select(error => error.Name).FirstOrDefault(name => name.Length > 0));
            }
        }
        catch (JsonException)
        {
            // no JSON
        }

        return (null, null);
    }

    private static StorageException Unreadable() => new(StorageErrorKind.Unknown, "Der MatPaper-Server hat eine unlesbare Antwort geschickt.");
}
