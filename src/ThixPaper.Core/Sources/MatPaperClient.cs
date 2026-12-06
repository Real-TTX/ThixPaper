using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using ThixPaper.Core.Infrastructure;
using ThixPaper.Core.Platform;

namespace ThixPaper.Core.Sources;

/// <summary>The answer of <c>GET /api/v1/me</c>: whose key it is and whether it may write.</summary>
public sealed record MatPaperAccount(long Id, string Username, string DisplayName, string Role, bool CanWrite, string KeyName, IReadOnlyList<string>? Features = null)
{
    /// <summary>MatPaper changes title, date, correspondent, type, project, ASN and the inbox through the API (<c>features: ["filing"]</c>).</summary>
    public bool CanFile => Features?.Contains("filing") == true;

    public bool CanDelete => Features?.Contains("delete") == true;

    public bool HasThumbnails => Features?.Contains("thumbnail") == true;
}

/// <summary>The start of the sign-in of this computer in the browser (<c>POST device/start</c>): the code the person confirms and where.</summary>
public sealed record MatPaperDeviceStart(string DeviceCode, string UserCode, string VerificationUrl, int Interval, int ExpiresIn);

/// <summary>What <c>POST device/poll</c> gives once the person allowed this computer: its own key (<c>mp_…</c>) and whose it is.</summary>
public sealed record MatPaperDeviceToken(string Token, string? AccountName);

public sealed record MatPaperNamed(long Id, string Name, string? Color = null);

public sealed record MatPaperInvoice
{
    public string? Number { get; init; }
    public decimal? Net { get; init; }
    public decimal? Tax { get; init; }
    public decimal? Gross { get; init; }
    public string? Currency { get; init; }
    public DateOnly? DueDate { get; init; }
    public bool FromEInvoice { get; init; }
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
}

internal sealed record MatPaperDocumentPage(List<MatPaperDocument> Items, int Total, int Page, int PageSize);

internal sealed record MatPaperUploaded(string Name, string Status, long? Id);

internal sealed record MatPaperUploadAnswer(List<MatPaperUploaded> Documents, List<string> Failed);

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
    public const string ClientId = "thixpaper";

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
            throw new StorageException(StorageErrorKind.Unknown, "Dieser MatPaper kennt die Anmeldung im Browser noch nicht – er braucht ein Update.");
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new StorageException(StorageErrorKind.Unknown,
                await ReadRefusalAsync(response, cancellationToken) ?? $"MatPaper hat die Anmeldung abgelehnt ({(int)response.StatusCode}).");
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

    public Task<MatPaperDocumentPage> GetDocumentsAsync(int page, DateTimeOffset? changedSince, CancellationToken cancellationToken)
    {
        var query = $"documents?review=any&sort=added&pageSize=500&page={page}";
        if (changedSince is { } since)
        {
            query += "&changedSince=" + Uri.EscapeDataString(since.UtcDateTime.ToString("O"));
        }

        return GetJsonAsync<MatPaperDocumentPage>(query, cancellationToken);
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

    public async Task<MatPaperUploadAnswer> UploadAsync(string path, string? correspondent, string? documentType, IEnumerable<string> tags, string? project,
        CancellationToken cancellationToken)
    {
        using var form = new MultipartFormDataContent();
        var file = new StreamContent(File.OpenRead(path));
        file.Headers.ContentType = new MediaTypeHeaderValue(Files.DocumentFormats.ContentTypeOf(path));
        form.Add(file, "file", Path.GetFileName(path));
        if (!string.IsNullOrEmpty(correspondent))
        {
            form.Add(new StringContent(correspondent), "correspondent");
        }

        if (!string.IsNullOrEmpty(documentType))
        {
            form.Add(new StringContent(documentType), "type");
        }

        if (!string.IsNullOrEmpty(project))
        {
            form.Add(new StringContent(project), "project");
        }

        foreach (var tag in tags)
        {
            form.Add(new StringContent(tag), "tag");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, "documents") { Content = form };
        using var response = await SendAsync(request, cancellationToken);
        return await response.Content.ReadFromJsonAsync<MatPaperUploadAnswer>(Json, cancellationToken) ?? throw Unreadable();
    }

    /// <summary><c>DELETE documents/{id}</c>: MatPaper deletes it as its own page does.</summary>
    public async Task DeleteAsync(long id, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"documents/{id}"), cancellationToken);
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
            throw new StorageException(StorageErrorKind.Unreachable, $"MatPaper ist nicht erreichbar ({_http.BaseAddress?.Host}).", ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new StorageException(StorageErrorKind.Unreachable, "MatPaper antwortet nicht.", ex);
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
            throw new StorageException(StorageErrorKind.Unreachable, $"MatPaper ist nicht erreichbar ({_http.BaseAddress?.Host}).", ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new StorageException(StorageErrorKind.Unreachable, "MatPaper antwortet nicht.", ex);
        }
        finally
        {
            request.Dispose();
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        var refusal = await ReadRefusalAsync(response, cancellationToken);
        var status = response.StatusCode;
        response.Dispose();
        throw status switch
        {
            HttpStatusCode.Unauthorized => new StorageException(StorageErrorKind.Authentication, "MatPaper kennt die Anmeldung dieses Computers nicht (mehr) – melde ihn unter Bibliotheken neu an."),
            HttpStatusCode.Forbidden => new StorageException(StorageErrorKind.AccessDenied, refusal ?? "Die Anmeldung darf das nicht (nur lesen?)."),
            HttpStatusCode.NotFound => new StorageException(StorageErrorKind.Unknown, refusal ?? "MatPaper kennt das Dokument nicht (mehr)."),
            _ => new StorageException(StorageErrorKind.Unknown, refusal ?? $"MatPaper hat die Anfrage abgelehnt ({(int)status})."),
        };
    }

    /// <summary>MatPaper's refusals are <c>{"errors": {"field": "message"}}</c>.</summary>
    private static async Task<string?> ReadRefusalAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            if (document.RootElement.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Object)
            {
                return string.Join(" ", errors.EnumerateObject().Select(error => error.Value.ToString()));
            }
        }
        catch (JsonException)
        {
            // no JSON
        }

        return null;
    }

    private static StorageException Unreadable() => new(StorageErrorKind.Unknown, "MatPaper hat eine unlesbare Antwort geschickt.");
}
