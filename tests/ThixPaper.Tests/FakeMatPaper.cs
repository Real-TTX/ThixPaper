using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ThixPaper.Core.Sources;

namespace ThixPaper.Tests;

/// <summary>
/// MatPaper's API for apps (<c>/api/v1</c>, docs/API.md of MatPaper) in memory: <c>me</c>, the paged list with <c>changedSince</c>, one document, its text and
/// file, PATCH of tags and amounts, the upload into the inbox (with MatPaper's duplicate answer) and the four lists of names. A key is <c>mp_test</c> (writes)
/// or <c>mp_read</c> (reads only); anything else is 401. <see cref="IsDown"/> answers nothing. The sign-in of a device (<c>device/start</c>, <c>device/poll</c>): the
/// first poll waits (428), the next one gives <see cref="WriteKey"/> once – or 400 when <see cref="DeviceAnswer"/> is false; an older MatPaper
/// (<see cref="HasDeviceSignIn"/> false) does not know the routes.
/// </summary>
internal sealed class FakeMatPaper : HttpMessageHandler
{
    public const string Server = "https://paper.example.com";
    public const string WriteKey = "mp_test";
    public const string ReadKey = "mp_read";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly Lock _gate = new();
    private long _nextId = 100;

    public FakeMatPaper()
    {
        Add("Stromabrechnung 2025", "stadtwerke.pdf", "Stadtwerke", "Rechnung", ["Finanzamt"], "reviewed", 119m, Core.Business.SampleDocuments.WritePdf(Core.Business.SampleDocuments.All[0]),
            "Gesamtbetrag 1.424,50 EUR Verbrauch 3.412 kWh");
        Add("Scan vom Drucker", "scan.pdf", null, null, [], "pending", null, Core.Business.SampleDocuments.WritePdf(Core.Business.SampleDocuments.All[12]), "Telefonica Nord Rechnung");
    }

    public List<JsonObject> Documents { get; } = [];

    public Dictionary<long, (byte[] File, string Text)> Contents { get; } = [];

    public List<string> Requests { get; } = [];

    public bool IsDown { get; set; }

    /// <summary>The tags MatPaper has (a PATCH adds an unknown one only with <c>createNames</c>).</summary>
    public HashSet<string> KnownTags { get; } = ["Finanzamt", "Privat", "Steuer", "Haushalt"];

    /// <summary>Whether this MatPaper knows the sign-in of a device in the browser.</summary>
    public bool HasDeviceSignIn { get; set; } = true;

    /// <summary>What the person chooses in the browser: true "Erlauben", false "Ablehnen".</summary>
    public bool DeviceAnswer { get; set; } = true;

    /// <summary>The device name the last sign-in brought.</summary>
    public string? DeviceName { get; private set; }

    private int _polls;
    private bool _tokenFetched;

    /// <summary>What GET me says this MatPaper can (an older MatPaper: none).</summary>
    public List<string> Features { get; } = ["filing", "delete", "thumbnail"];

    public JsonObject Add(string title, string fileName, string? correspondent, string? type, string[] tags, string review, decimal? gross, byte[] file, string text,
        DateTime? modified = null)
    {
        lock (_gate)
        {
            var id = _nextId++;
            var document = new JsonObject
            {
                ["id"] = id,
                ["title"] = title,
                ["date"] = "2025-03-14",
                ["added"] = "2025-03-16T08:12:44Z",
                ["modified"] = (modified ?? new DateTime(2025, 3, 17, 19, 2, 10, DateTimeKind.Utc)).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                ["correspondent"] = correspondent is null ? null : new JsonObject { ["id"] = 7, ["name"] = correspondent },
                ["documentType"] = type is null ? null : new JsonObject { ["id"] = 1, ["name"] = type },
                ["project"] = null,
                ["tags"] = new JsonArray([.. tags.Select(tag => (JsonNode)new JsonObject { ["id"] = 3, ["name"] = tag, ["color"] = "#c0392b" })]),
                ["review"] = review,
                ["archiveSerialNumber"] = null,
                ["fileName"] = fileName,
                ["contentType"] = "application/pdf",
                ["fileSize"] = file.Length,
                ["pageCount"] = 1,
                ["contentHash"] = Core.Files.ContentHash.Of(file),
                ["invoice"] = gross is null ? null : new JsonObject { ["gross"] = gross, ["currency"] = "EUR", ["fromEInvoice"] = false },
            };
            Documents.Add(document);
            Contents[id] = (file, text);
            return document;
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (IsDown)
        {
            throw new HttpRequestException("MatPaper is down");
        }

        var path = request.RequestUri!.AbsolutePath;
        var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
        lock (_gate)
        {
            Requests.Add($"{request.Method} {path}{request.RequestUri.Query}");
        }

        if (path.StartsWith("/api/v1/device/", StringComparison.Ordinal) && request.Method == HttpMethod.Post)
        {
            if (!HasDeviceSignIn)
            {
                return Refuse(HttpStatusCode.NotFound, "route", "No route.");
            }

            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject();
            if (path.EndsWith("/start", StringComparison.Ordinal))
            {
                DeviceName = (string?)body["deviceName"];
                _polls = 0;
                _tokenFetched = false;
                return (string?)body["client"] == MatPaperClient.ClientId
                    ? Ok(new JsonObject { ["deviceCode"] = "geheim", ["userCode"] = "WXYZ-1234", ["verificationUrl"] = Server + "/Account/Apps/Link?code=WXYZ-1234", ["interval"] = 5, ["expiresIn"] = 600 })
                    : Refuse(HttpStatusCode.BadRequest, "client", "Unknown client.");
            }

            if ((string?)body["deviceCode"] != "geheim" || _tokenFetched)
            {
                return Refuse(HttpStatusCode.BadRequest, "", "Die Anmeldung ist abgelaufen oder unbekannt.");
            }

            if (_polls++ == 0)
            {
                return Refuse(HttpStatusCode.PreconditionRequired, "", "Waiting for the person.");
            }

            if (!DeviceAnswer)
            {
                return Refuse(HttpStatusCode.BadRequest, "", "Die Anmeldung wurde abgelehnt.");
            }

            _tokenFetched = true;
            return Ok(new JsonObject { ["token"] = WriteKey, ["accountName"] = "Anna" });
        }

        var key = request.Headers.Authorization?.Parameter;
        if (key is not (WriteKey or ReadKey))
        {
            return Refuse(HttpStatusCode.Unauthorized, "key", "The key is not valid.");
        }

        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries); // api v1 …
        var route = string.Join('/', segments.Skip(2));
        if (route == "me" && request.Method == HttpMethod.Get)
        {
            return Ok(new JsonObject { ["id"] = 2, ["username"] = "anna", ["displayName"] = "Anna", ["role"] = "User", ["canWrite"] = key == WriteKey, ["keyName"] = "ThixPaper", ["features"] = new JsonArray([.. Features.Select(feature => (JsonNode)feature)]) });
        }

        if (route == "documents" && request.Method == HttpMethod.Get)
        {
            lock (_gate)
            {
                IEnumerable<JsonObject> items = Documents;
                if (query["changedSince"] is { } since)
                {
                    var moment = DateTimeOffset.Parse(since, CultureInfo.InvariantCulture);
                    items = items.Where(document => DateTimeOffset.Parse((string)document["modified"]!, CultureInfo.InvariantCulture) > moment);
                }

                var list = items.ToList();
                var page = int.Parse(query["page"] ?? "1", CultureInfo.InvariantCulture);
                var size = int.Parse(query["pageSize"] ?? "50", CultureInfo.InvariantCulture);
                return Ok(new JsonObject
                {
                    ["items"] = new JsonArray([.. list.Skip((page - 1) * size).Take(size).Select(document => document.DeepClone())]),
                    ["total"] = list.Count,
                    ["page"] = page,
                    ["pageSize"] = size,
                });
            }
        }

        if (route == "documents" && request.Method == HttpMethod.Post)
        {
            if (key != WriteKey)
            {
                return Refuse(HttpStatusCode.Forbidden, "key", "This key may only read.");
            }

            var form = await request.Content!.ReadAsMultipartAsync(cancellationToken);
            var file = form.First(part => part.Name == "file");
            var bytes = file.Bytes;
            lock (_gate)
            {
                var hash = Core.Files.ContentHash.Of(bytes);
                if (Documents.FirstOrDefault(document => (string?)document["contentHash"] == hash) is { } twin)
                {
                    return Ok(new JsonObject { ["documents"] = new JsonArray(new JsonObject { ["name"] = file.FileName, ["status"] = "duplicate", ["id"] = (long)twin["id"]! }), ["failed"] = new JsonArray() });
                }
            }

            var tags = form.Where(part => part.Name == "tag").Select(part => Encoding.UTF8.GetString(part.Bytes)).ToArray();
            var correspondent = form.FirstOrDefault(part => part.Name == "correspondent") is { } named ? Encoding.UTF8.GetString(named.Bytes) : null;
            var added = Add(Path.GetFileNameWithoutExtension(file.FileName), file.FileName, correspondent, null, tags, "pending", null, bytes, "hochgeladen",
                DateTime.UtcNow);
            return new HttpResponseMessage(HttpStatusCode.Created)
            {
                Content = new StringContent(new JsonObject { ["documents"] = new JsonArray(new JsonObject { ["name"] = file.FileName, ["status"] = "created", ["id"] = (long)added["id"]! }), ["failed"] = new JsonArray() }.ToJsonString(), Encoding.UTF8, "application/json"),
            };
        }

        if (segments.Length >= 4 && segments[2] == "documents" && long.TryParse(segments[3], out var id))
        {
            JsonObject? document;
            lock (_gate)
            {
                document = Documents.FirstOrDefault(each => (long)each["id"]! == id);
            }

            if (document is null)
            {
                return Refuse(HttpStatusCode.NotFound, "id", "There is no such document.");
            }

            var rest = string.Join('/', segments.Skip(4));
            if (rest == "" && request.Method == HttpMethod.Get)
            {
                return Ok(document.DeepClone());
            }

            if (rest == "text")
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Contents[id].Text, Encoding.UTF8, "text/plain") };
            }

            if (rest == "thumbnail" && Features.Contains("thumbnail"))
            {
                var page = Core.Documents.PdfRenderer.Render(Contents[id].File, 0, 120);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Core.Documents.DocumentReader.EncodePng(page)) };
            }

            if (rest == "" && request.Method == HttpMethod.Delete && Features.Contains("delete"))
            {
                if (key != WriteKey)
                {
                    return Refuse(HttpStatusCode.Forbidden, "key", "This key may only read.");
                }

                lock (_gate)
                {
                    Documents.Remove(document);
                }

                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            if (rest == "file")
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Contents[id].File) };
            }

            if (rest == "" && request.Method == HttpMethod.Patch)
            {
                if (key != WriteKey)
                {
                    return Refuse(HttpStatusCode.Forbidden, "key", "This key may only read.");
                }

                var change = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject();
                lock (_gate)
                {
                    // as MatPaper: the money of an e-invoice comes from its data, an unknown tag only with createNames
                    if (document["invoice"]?["fromEInvoice"]?.GetValue<bool>() == true &&
                        (change["clearAmounts"]?.GetValue<bool>() == true || new[] { "gross", "net", "tax", "currency", "dueDate", "invoiceNumber" }.Any(field => change[field] is not null)))
                    {
                        return Refuse(HttpStatusCode.Conflict, "gross", "The amounts of an e-invoice come from its data.");
                    }

                    var createNames = change["createNames"]?.GetValue<bool>() == true;
                    foreach (var tag in change["addTags"]?.AsArray() ?? [])
                    {
                        if (!createNames && !KnownTags.Contains((string)tag!))
                        {
                            return Refuse(HttpStatusCode.BadRequest, "addTags", $"There is no tag {(string)tag!}. Tags are made in MatPaper.");
                        }

                        KnownTags.Add((string)tag!);
                    }

                    var tags = document["tags"]!.AsArray();
                    foreach (var tag in change["addTags"]?.AsArray() ?? [])
                    {
                        tags.Add(new JsonObject { ["id"] = 9, ["name"] = (string)tag!, ["color"] = null });
                    }

                    foreach (var tag in change["removeTags"]?.AsArray() ?? [])
                    {
                        foreach (var gone in tags.Where(each => (string)each!["name"]! == (string)tag!).ToList())
                        {
                            tags.Remove(gone);
                        }
                    }

                    if (change["clearAmounts"]?.GetValue<bool>() == true)
                    {
                        document["invoice"] = null;
                    }
                    else if (change["gross"] is { } gross)
                    {
                        document["invoice"] = new JsonObject { ["gross"] = gross.GetValue<decimal>(), ["net"] = change["net"]?.GetValue<decimal>(), ["currency"] = (string?)change["currency"] ?? "EUR", ["number"] = (string?)change["invoiceNumber"], ["fromEInvoice"] = false };
                    }

                    if (Features.Contains("filing"))
                    {
                        if (change["title"] is { } title)
                        {
                            document["title"] = (string)title!;
                        }

                        if (change.ContainsKey("date"))
                        {
                            document["date"] = change["date"]?.DeepClone();
                        }

                        foreach (var (field, name) in new[] { ("correspondent", "correspondent"), ("type", "documentType"), ("project", "project") })
                        {
                            if (change.ContainsKey(field))
                            {
                                document[name] = change[field] is { } value ? new JsonObject { ["id"] = 50, ["name"] = (string)value! } : null;
                            }
                        }

                        if (change.ContainsKey("archiveSerialNumber"))
                        {
                            document["archiveSerialNumber"] = change["archiveSerialNumber"]?.DeepClone();
                        }

                        if (change["review"] is { } review)
                        {
                            document["review"] = (string)review!;
                        }
                    }

                    document["modified"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
                    return Ok(document.DeepClone());
                }
            }
        }

        if (route is "correspondents" or "document-types" or "tags" or "projects")
        {
            var names = route switch
            {
                "correspondents" => new[] { "Stadtwerke", "Telefonica Nord" },
                "document-types" => ["Rechnung", "Vertrag"],
                "tags" => ["Finanzamt", "Privat"],
                _ => [],
            };
            return Ok(new JsonArray([.. names.Select((name, index) => (JsonNode)new JsonObject { ["id"] = index + 1, ["name"] = name, ["color"] = route == "tags" ? "#c0392b" : null })]));
        }

        return Refuse(HttpStatusCode.NotFound, "route", $"No route {route}.");
    }

    private static HttpResponseMessage Ok(JsonNode body) => new(HttpStatusCode.OK) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Refuse(HttpStatusCode status, string field, string message) =>
        new(status) { Content = new StringContent(new JsonObject { ["errors"] = new JsonObject { [field] = message } }.ToJsonString(), Encoding.UTF8, "application/json") };
}

/// <summary>A part of a multipart body (the upload).</summary>
internal sealed record FormPart(string Name, string FileName, byte[] Bytes);

internal static class MultipartReading
{
    public static async Task<List<FormPart>> ReadAsMultipartAsync(this HttpContent content, CancellationToken cancellationToken)
    {
        var parts = new List<FormPart>();
        if (content is MultipartFormDataContent multipart)
        {
            foreach (var part in multipart)
            {
                var disposition = part.Headers.ContentDisposition;
                parts.Add(new FormPart(disposition?.Name?.Trim('"') ?? "", disposition?.FileName?.Trim('"') ?? "", await part.ReadAsByteArrayAsync(cancellationToken)));
            }
        }

        return parts;
    }
}
