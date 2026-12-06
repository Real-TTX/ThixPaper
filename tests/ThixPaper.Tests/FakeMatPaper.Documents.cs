using System.Collections.Specialized;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace ThixPaper.Tests;

/// <summary>
/// The document part of MatPaper's API in the fake (docs/API.md of MatPaper, "Documents" to "Archive numbers"): <c>me</c> with <c>isAdmin</c> and
/// <c>archiveNumbers</c>; the lists with <c>view=web</c> and <c>review</c> (archive, pending and ignored scoped to the person's own and the common area,
/// deleted), <c>documents/removed</c>; the inbox (ignore and back, storage locations, keep/refile, analyze, process, suggestions, the processing that blocks
/// confirming); the bin and restore; delete and block, the blocklist of an administrator; the names with all their fields (types: administrators,
/// projects: their owner); public links; the next archive number; the XML of an e-invoice; uploads with title, <c>createNames</c> and the statuses
/// created, duplicate, blocked and nostorage. <see cref="UseCurrentMatPaper"/> switches every feature on; without it the fake is a MatPaper that knows only
/// <c>filing</c>, <c>delete</c> and <c>thumbnail</c>.
/// </summary>
internal sealed partial class FakeMatPaper
{
    /// <summary>The person of the key: Anna (id 2).</summary>
    public const long PersonId = 2;

    private long _nextNameId = 20;
    private long _nextLinkId = 20;

    /// <summary>The person of the key is an administrator (the blocklist, the document types, every owner's inbox).</summary>
    public bool IsAdmin { get; set; }

    /// <summary>What <c>archiveNumbers.enabled</c> says; null: an older MatPaper that says nothing.</summary>
    public bool? ArchiveNumbersEnabled { get; set; }

    public long NextArchiveNumber { get; set; } = 118;

    public List<JsonObject> StorageLocations { get; } =
    [
        new() { ["id"] = 1, ["name"] = "NAS Archiv", ["isDefault"] = true, ["kind"] = "smb" },
        new() { ["id"] = 3, ["name"] = "Google Drive", ["isDefault"] = false, ["kind"] = "cloud" },
    ];

    public List<JsonObject> Blocklist { get; } = [];

    /// <summary>Contents an upload answers <c>blocked</c> for (MatPaper adds a deliberate upload of a blocked file; a ZIP or a scan may not).</summary>
    public HashSet<string> BlockedUploads { get; } = [];

    /// <summary>MatPaper has no storage location for an upload: <c>nostorage</c>.</summary>
    public bool NoStorage { get; set; }

    public List<JsonObject> ShareLinks { get; } = [];

    /// <summary>What <c>/suggestions</c> answers per document (else nothing).</summary>
    public Dictionary<long, JsonObject> Suggestions { get; } = [];

    /// <summary>Documents that went out of the person's sight (a share revoked …): the note MatPaper writes, with its moment.</summary>
    public List<(long Id, DateTime When)> SightLost { get; } = [];

    /// <summary>The body of the last PATCH of a document.</summary>
    public JsonObject? LastChange { get; private set; }

    /// <summary>The fields of the last upload besides the file.</summary>
    public Dictionary<string, List<string>> LastUpload { get; } = [];

    public Dictionary<string, List<JsonObject>> Names { get; } = new()
    {
        ["correspondents"] =
        [
            new() { ["id"] = 7, ["name"] = "Stadtwerke", ["matchPattern"] = "Stadtwerke, SWM", ["email"] = "info@stadtwerke.de", ["phone"] = null, ["address"] = null, ["notes"] = null },
            new() { ["id"] = 8, ["name"] = "Telefonica Nord", ["matchPattern"] = null, ["email"] = null, ["phone"] = null, ["address"] = null, ["notes"] = null },
        ],
        ["document-types"] =
        [
            new() { ["id"] = 1, ["name"] = "Rechnung", ["matchPattern"] = "Rechnung" },
            new() { ["id"] = 2, ["name"] = "Vertrag", ["matchPattern"] = null },
        ],
        ["tags"] =
        [
            new() { ["id"] = 3, ["name"] = "Finanzamt", ["color"] = "#c0392b" },
            new() { ["id"] = 4, ["name"] = "Privat", ["color"] = "#2e7d32" },
        ],
        ["projects"] =
        [
            new() { ["id"] = 5, ["name"] = "Renovierung", ["color"] = "#ef6c00", ["isCommon"] = false, ["owner"] = new JsonObject { ["id"] = PersonId, ["name"] = "Anna" } },
            new() { ["id"] = 6, ["name"] = "Gartenhaus", ["color"] = "#00838f", ["isCommon"] = true, ["owner"] = new JsonObject { ["id"] = 9, ["name"] = "Bernd" } },
        ],
    };

    /// <summary>A MatPaper of today: every feature of the document API and archive numbers on.</summary>
    public FakeMatPaper UseCurrentMatPaper()
    {
        foreach (var feature in new[] { "inbox", "block", "trash", "names", "share", "upload-filing", "web-view" })
        {
            if (!Features.Contains(feature))
            {
                Features.Add(feature);
            }
        }

        ArchiveNumbersEnabled = true;
        return this;
    }

    /// <summary>A change of a document: a newer <c>modified</c>.</summary>
    public void Touch(JsonObject document) =>
        document["modified"] = DateTime.UtcNow.AddMilliseconds(5).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    public JsonObject Document(string title) => Documents.Single(document => (string)document["title"]! == title);

    /// <summary>The fields of a document of today's API.</summary>
    private static void Extend(JsonObject document)
    {
        document["processing"] = "done";
        document["storageLocation"] = new JsonObject { ["id"] = 1, ["name"] = "NAS Archiv" };
        document["owner"] = new JsonObject { ["id"] = PersonId, ["name"] = "Anna" };
        document["isCommon"] = false;
        document["canEdit"] = true;
        document["isOwner"] = true;
        document["deleted"] = false;
    }

    private JsonObject Me(string key) => new()
    {
        ["id"] = PersonId,
        ["username"] = "anna",
        ["displayName"] = "Anna",
        ["role"] = IsAdmin ? "Admin" : "User",
        ["isAdmin"] = IsAdmin,
        ["canWrite"] = key == WriteKey,
        ["keyName"] = "ThixPaper",
        ["features"] = new JsonArray([.. Features.Select(feature => (JsonNode)feature)]),
        ["archiveNumbers"] = ArchiveNumbersEnabled is { } enabled
            ? new JsonObject { ["enabled"] = enabled, ["format"] = "ASN 00000", ["prefix"] = "ASN", ["digits"] = 5 }
            : null,
    };

    /// <summary>Whether a document is in a list of the browser (or, without <paramref name="web"/>, of the API).</summary>
    private bool InView(JsonObject document, string review, bool web, bool allOwners)
    {
        var deleted = document["deleted"]?.GetValue<bool>() == true;
        if (review == "deleted")
        {
            return deleted;
        }

        if (deleted)
        {
            return false;
        }

        var state = (string)document["review"]!;
        var mine = document["owner"]?["id"] is null || Id(document["owner"]?["id"]) == PersonId || document["isCommon"]?.GetValue<bool>() == true || (IsAdmin && allOwners);
        var found = document["found"]?.GetValue<bool>() == true;
        return review switch
        {
            "any" => true,
            "pending" => state == "pending" && (!web || mine),
            "ignored" => state == "ignored" && (!web || mine),
            "reviewed" => state == "reviewed",
            _ => state is "pending" or "reviewed" && !found,
        };
    }

    /// <summary>The routes of this part; null: the main part answers.</summary>
    private async Task<HttpResponseMessage?> RouteDocumentsAsync(HttpRequestMessage request, string key, string route, string[] segments, NameValueCollection query,
        CancellationToken cancellationToken)
    {
        var method = request.Method;
        if (route == "documents" && method == HttpMethod.Get)
        {
            return List(query);
        }

        if (route == "documents/removed" && method == HttpMethod.Get && Features.Contains("web-view"))
        {
            return Removed(query);
        }

        if (route == "documents" && method == HttpMethod.Post)
        {
            return await UploadAsync(request, key, cancellationToken);
        }

        if (route == "storage-locations" && method == HttpMethod.Get && Features.Contains("inbox"))
        {
            return Ok(new JsonArray([.. StorageLocations.Select(location => (JsonNode)location.DeepClone())]));
        }

        if (route == "archive-numbers/next" && method == HttpMethod.Get)
        {
            return ArchiveNumbersEnabled == true
                ? Ok(new JsonObject { ["number"] = NextArchiveNumber, ["text"] = $"ASN {NextArchiveNumber:00000}" })
                : Refuse(HttpStatusCode.Conflict, "archiveNumbers", "Archive numbers are off.");
        }

        if (segments.Length >= 3 && segments[2] == "blocklist" && Features.Contains("block"))
        {
            return Blocked(method, key, segments);
        }

        if (segments.Length == 4 && segments[2] == "share-links" && method == HttpMethod.Delete && Features.Contains("share"))
        {
            if (key != WriteKey)
            {
                return Refuse(HttpStatusCode.Forbidden, "", "This key may only read.");
            }

            lock (_gate)
            {
                var link = ShareLinks.FirstOrDefault(each => Id(each["id"]) == long.Parse(segments[3], CultureInfo.InvariantCulture));
                if (link is null)
                {
                    return Refuse(HttpStatusCode.NotFound, "id", "There is no such link.");
                }

                ShareLinks.Remove(link);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
        }

        if (segments.Length >= 3 && segments[2] is "correspondents" or "document-types" or "tags" or "projects")
        {
            return await NamesAsync(request, key, segments, cancellationToken);
        }

        if (segments.Length >= 4 && segments[2] == "documents" && long.TryParse(segments[3], out var id))
        {
            return await DocumentAsync(request, key, id, string.Join('/', segments.Skip(4)), cancellationToken);
        }

        return null;
    }

    private HttpResponseMessage List(NameValueCollection query)
    {
        lock (_gate)
        {
            var review = query["review"] ?? "archive";
            var web = query["view"] == "web";
            IEnumerable<JsonObject> items = Documents.Where(document => InView(document, review, web, query["allOwners"] == "true"));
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

    private HttpResponseMessage Removed(NameValueCollection query)
    {
        if (query["since"] is not { } sinceText)
        {
            return Refuse(HttpStatusCode.BadRequest, "since", "since is required.");
        }

        var since = DateTimeOffset.Parse(sinceText, CultureInfo.InvariantCulture);
        var review = query["review"] ?? "archive";
        lock (_gate)
        {
            var ids = Documents
                .Where(document => DateTimeOffset.Parse((string)document["modified"]!, CultureInfo.InvariantCulture) > since &&
                                   !InView(document, review, web: true, query["allOwners"] == "true"))
                .Select(document => Id(document["id"]))
                .Concat(SightLost.Where(lost => lost.When > since.UtcDateTime).Select(lost => lost.Id))
                .Distinct()
                .ToList();
            return Ok(new JsonObject
            {
                ["ids"] = new JsonArray([.. ids.Select(each => (JsonNode)each)]),
                ["until"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
            });
        }
    }

    private async Task<HttpResponseMessage> UploadAsync(HttpRequestMessage request, string key, CancellationToken cancellationToken)
    {
        if (key != WriteKey)
        {
            return Refuse(HttpStatusCode.Forbidden, "key", "This key may only read.");
        }

        var form = await request.Content!.ReadAsMultipartAsync(cancellationToken);
        var file = form.First(part => part.Name == "file");
        var bytes = file.Bytes;
        var hash = Core.Files.ContentHash.Of(bytes);
        lock (_gate)
        {
            LastUpload.Clear();
            foreach (var part in form.Where(part => part.Name != "file"))
            {
                LastUpload.TryAdd(part.Name, []);
                LastUpload[part.Name].Add(Encoding.UTF8.GetString(part.Bytes));
            }

            JsonObject Answer(string status, long? id) =>
                new() { ["documents"] = new JsonArray(new JsonObject { ["name"] = file.FileName, ["status"] = status, ["id"] = id }), ["failed"] = new JsonArray() };

            if (Documents.FirstOrDefault(document => (string?)document["contentHash"] == hash) is { } twin)
            {
                return Ok(Answer("duplicate", Id(twin["id"])));
            }

            if (BlockedUploads.Contains(hash))
            {
                return Ok(Answer("blocked", null));
            }

            if (NoStorage)
            {
                return Ok(Answer("nostorage", null));
            }
        }

        string? Field(string name) => LastUpload.TryGetValue(name, out var values) ? values[0] : null;
        var tags = LastUpload.TryGetValue("tag", out var tagValues) ? tagValues.ToArray() : [];
        var title = Features.Contains("upload-filing") ? Field("title") : null;
        var added = Add(title ?? Path.GetFileNameWithoutExtension(file.FileName), file.FileName, Field("correspondent"), null, tags, "pending", null, bytes, "hochgeladen",
            DateTime.UtcNow);
        return new HttpResponseMessage(HttpStatusCode.Created)
        {
            Content = new StringContent(new JsonObject { ["documents"] = new JsonArray(new JsonObject { ["name"] = file.FileName, ["status"] = "created", ["id"] = Id(added["id"]) }), ["failed"] = new JsonArray() }.ToJsonString(), Encoding.UTF8, "application/json"),
        };
    }

    private HttpResponseMessage Blocked(HttpMethod method, string key, string[] segments)
    {
        if (!IsAdmin)
        {
            return Refuse(HttpStatusCode.Forbidden, "", "Only administrators manage the blocklist.");
        }

        lock (_gate)
        {
            if (segments.Length == 3 && method == HttpMethod.Get)
            {
                return Ok(new JsonArray([.. Blocklist.AsEnumerable().Reverse().Select(entry => (JsonNode)entry.DeepClone())]));
            }

            if (segments.Length == 4 && method == HttpMethod.Delete)
            {
                if (key != WriteKey)
                {
                    return Refuse(HttpStatusCode.Forbidden, "", "This key may only read.");
                }

                var entry = Blocklist.FirstOrDefault(each => Id(each["id"]) == long.Parse(segments[3], CultureInfo.InvariantCulture));
                if (entry is null)
                {
                    return Refuse(HttpStatusCode.NotFound, "id", "There is no such entry.");
                }

                Blocklist.Remove(entry);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
        }

        return Refuse(HttpStatusCode.NotFound, "route", "No route.");
    }

    private async Task<HttpResponseMessage?> DocumentAsync(HttpRequestMessage request, string key, long id, string rest, CancellationToken cancellationToken)
    {
        JsonObject? document;
        lock (_gate)
        {
            document = Documents.FirstOrDefault(each => Id(each["id"]) == id);
        }

        if (document is null)
        {
            return null; // the main part answers 404
        }

        var method = request.Method;
        var deleted = document["deleted"]?.GetValue<bool>() == true;
        if (rest == "restore" && method == HttpMethod.Post && Features.Contains("trash"))
        {
            if (!deleted)
            {
                return Refuse(HttpStatusCode.NotFound, "id", "It is not in the bin.");
            }

            if (key != WriteKey || document["isOwner"]?.GetValue<bool>() == false)
            {
                return Refuse(HttpStatusCode.Forbidden, "", "Only its owner or an administrator restores it.");
            }

            lock (_gate)
            {
                document["deleted"] = false;
                Touch(document);
                return Ok(document.DeepClone());
            }
        }

        if (deleted)
        {
            return Refuse(HttpStatusCode.NotFound, "id", "There is no such document.");
        }

        if (rest == "" && method == HttpMethod.Delete && Features.Contains("delete"))
        {
            if (key != WriteKey)
            {
                return Refuse(HttpStatusCode.Forbidden, "key", "This key may only read.");
            }

            if (document["isOwner"]?.GetValue<bool>() == false)
            {
                return Refuse(HttpStatusCode.Forbidden, "", "Only its owner or an administrator deletes it.");
            }

            lock (_gate)
            {
                if (request.RequestUri!.Query.Contains("block=true", StringComparison.Ordinal))
                {
                    Blocklist.Add(new JsonObject
                    {
                        ["id"] = Blocklist.Count + 5,
                        ["name"] = (string)document["title"]!,
                        ["originalFileName"] = (string)document["fileName"]!,
                        ["contentHash"] = (string)document["contentHash"]!,
                        ["owner"] = new JsonObject { ["id"] = PersonId, ["name"] = "Anna" },
                        ["created"] = "2026-12-06T09:20:11Z",
                    });
                }

                // into the bin, as the browser does (an older MatPaper without the bin: gone from every list just the same)
                document["deleted"] = true;
                Touch(document);
            }

            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        if (rest == "analyze" && method == HttpMethod.Post && Features.Contains("inbox"))
        {
            if (key != WriteKey || document["canEdit"]?.GetValue<bool>() == false)
            {
                return Refuse(HttpStatusCode.Forbidden, "", "You may not change this document.");
            }

            var body = request.Content is null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(cancellationToken)) as JsonObject;
            var overwrite = body?["overwrite"]?.GetValue<bool>() == true;
            lock (_gate)
            {
                if (overwrite || document["correspondent"] is null)
                {
                    document["correspondent"] = new JsonObject { ["id"] = 8, ["name"] = "Telefonica Nord" };
                }

                if (overwrite || document["documentType"] is null)
                {
                    document["documentType"] = new JsonObject { ["id"] = 1, ["name"] = "Rechnung" };
                }

                Touch(document);
                return Ok(document.DeepClone());
            }
        }

        if (rest == "process" && method == HttpMethod.Post && Features.Contains("inbox"))
        {
            lock (_gate)
            {
                if ((string?)document["processing"] != "deferred")
                {
                    return Refuse(HttpStatusCode.Conflict, "processing", "Only a found file nobody started can be started.");
                }

                document["processing"] = "queued";
                Touch(document);
                return Ok(document.DeepClone());
            }
        }

        if (rest == "suggestions" && method == HttpMethod.Get && Features.Contains("inbox"))
        {
            lock (_gate)
            {
                return Ok(Suggestions.TryGetValue(id, out var suggestion)
                    ? suggestion.DeepClone()
                    : new JsonObject { ["correspondents"] = new JsonArray(), ["existingCorrespondent"] = null, ["archiveSerialNumber"] = null });
            }
        }

        if (rest == "xml" && method == HttpMethod.Get)
        {
            return document["invoice"]?["hasXml"]?.GetValue<bool>() == true
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<Invoice>XRechnung</Invoice>", Encoding.UTF8, "application/xml") }
                : Refuse(HttpStatusCode.NotFound, "id", "It has no XML.");
        }

        if (rest == "share-links" && Features.Contains("share"))
        {
            if (document["isOwner"]?.GetValue<bool>() == false)
            {
                return Refuse(HttpStatusCode.Forbidden, "", "Sharing is the owner's.");
            }

            if (method == HttpMethod.Get)
            {
                lock (_gate)
                {
                    return Ok(new JsonArray([.. ShareLinks.Where(link => Id(link["documentId"]) == id).Reverse()
                        .Select(link => (JsonNode)new JsonObject { ["id"] = link["id"]!.DeepClone(), ["url"] = link["url"]!.DeepClone(), ["expires"] = link["expires"]?.DeepClone(), ["created"] = link["created"]!.DeepClone() })]));
                }
            }

            if (method == HttpMethod.Post)
            {
                if (key != WriteKey)
                {
                    return Refuse(HttpStatusCode.Forbidden, "", "This key may only read.");
                }

                var body = request.Content is null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(cancellationToken)) as JsonObject;
                var expires = (string?)body?["expires"];
                if (expires is not null && DateTimeOffset.Parse(expires, CultureInfo.InvariantCulture) <= DateTimeOffset.UtcNow)
                {
                    return Refuse(HttpStatusCode.BadRequest, "expires", "The moment lies in the past.");
                }

                lock (_gate)
                {
                    var link = new JsonObject
                    {
                        ["id"] = _nextLinkId++,
                        ["documentId"] = id,
                        ["url"] = $"{Server}/Share/{Guid.NewGuid():D}",
                        ["expires"] = expires,
                        ["created"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                    };
                    ShareLinks.Add(link);
                    return new HttpResponseMessage(HttpStatusCode.Created)
                    {
                        Content = new StringContent(new JsonObject { ["id"] = link["id"]!.DeepClone(), ["url"] = link["url"]!.DeepClone(), ["expires"] = expires, ["created"] = link["created"]!.DeepClone() }.ToJsonString(),
                            Encoding.UTF8, "application/json"),
                    };
                }
            }
        }

        return null;
    }

    /// <summary>A PATCH MatPaper refuses (checked before the main part changes anything); null: allowed.</summary>
    private HttpResponseMessage? RefuseChange(JsonObject document, JsonObject change)
    {
        if (document["canEdit"]?.GetValue<bool>() == false)
        {
            return Refuse(HttpStatusCode.Forbidden, "", "You may not change this document.");
        }

        var review = (string?)change["review"];
        var state = (string?)document["review"];
        if (review == "reviewed" && state == "ignored")
        {
            return Refuse(HttpStatusCode.Conflict, "review", "An ignored document goes back into the inbox first.");
        }

        if (review == "reviewed" && state == "pending" && (string?)document["processing"] is "queued" or "running")
        {
            return Refuse(HttpStatusCode.Conflict, "processing", "Its text is still being read.");
        }

        if (review == "ignored" && (state != "pending" || document["staging"]?.GetValue<bool>() == true))
        {
            return Refuse(HttpStatusCode.Conflict, "review", "Only a found document of the inbox can be ignored.");
        }

        if (change.ContainsKey("filingMode") && review != "reviewed")
        {
            return Refuse(HttpStatusCode.BadRequest, "filingMode", "filingMode goes with review: reviewed.");
        }

        if (change["storageLocation"] is { } location && !StorageLocations.Any(each => Id(each["id"]) == Id(location)))
        {
            return Refuse(HttpStatusCode.BadRequest, "storageLocation", "There is no such storage location.");
        }

        if (Features.Contains("names"))
        {
            if (change["type"] is { } type && !Names["document-types"].Any(each => (string)each["name"]! == (string)type!) && !IsAdmin)
            {
                return Refuse(HttpStatusCode.Forbidden, "type", "Document types are made by administrators.");
            }

            if (change["project"] is { } project && !Names["projects"].Any(each => (string)each["name"]! == (string)project!))
            {
                return Refuse(HttpStatusCode.BadRequest, "project", $"There is no project \"{(string)project!}\".");
            }
        }

        return null;
    }

    /// <summary>What a PATCH does besides the fields the main part sets: the storage location, a found file confirmed.</summary>
    private void ApplyChange(JsonObject document, JsonObject change)
    {
        LastChange = (JsonObject)change.DeepClone();
        if (change["storageLocation"] is { } location)
        {
            var id = Id(location);
            document["storageLocation"] = new JsonObject { ["id"] = id, ["name"] = (string)StorageLocations.Single(each => Id(each["id"]) == id)["name"]! };
        }

        if ((string?)change["review"] == "reviewed")
        {
            document["found"] = false;
            if ((string?)document["processing"] == "deferred")
            {
                document["processing"] = "queued";
            }
        }
    }

    private async Task<HttpResponseMessage> NamesAsync(HttpRequestMessage request, string key, string[] segments, CancellationToken cancellationToken)
    {
        var list = segments[2];
        var entries = Names[list];
        var method = request.Method;
        if (segments.Length == 3 && method == HttpMethod.Get)
        {
            lock (_gate)
            {
                return Ok(new JsonArray([.. entries.Select(entry => (JsonNode)Described(list, entry))]));
            }
        }

        if (!Features.Contains("names"))
        {
            return Refuse(HttpStatusCode.NotFound, "route", "No route.");
        }

        if (key != WriteKey)
        {
            return Refuse(HttpStatusCode.Forbidden, "", "This key may only read.");
        }

        if (list == "document-types" && !IsAdmin)
        {
            return Refuse(HttpStatusCode.Forbidden, "", "Document types are the administrators'.");
        }

        var body = method == HttpMethod.Delete ? new JsonObject() : JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject();
        lock (_gate)
        {
            JsonObject? entry = null;
            if (segments.Length == 4)
            {
                entry = entries.FirstOrDefault(each => Id(each["id"]) == long.Parse(segments[3], CultureInfo.InvariantCulture));
                if (entry is null)
                {
                    return Refuse(HttpStatusCode.NotFound, "id", "There is no such entry.");
                }

                if (list == "projects" && !CanEditProject(entry))
                {
                    return Refuse(HttpStatusCode.Forbidden, "", "Only its owner or an administrator changes a project.");
                }
            }

            if (method == HttpMethod.Delete && entry is not null)
            {
                entries.Remove(entry);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            var name = ((string?)body["name"])?.Trim();
            if (entry is null && string.IsNullOrEmpty(name))
            {
                return Refuse(HttpStatusCode.BadRequest, "name", "The name is required.");
            }

            if (name is not null && entries.Any(each => each != entry && string.Equals((string)each["name"]!, name, StringComparison.OrdinalIgnoreCase)))
            {
                return Refuse(HttpStatusCode.Conflict, "name", "The name is in use.");
            }

            var created = entry is null;
            if (created)
            {
                entry = new JsonObject { ["id"] = _nextNameId++ };
                if (list == "projects")
                {
                    entry["owner"] = new JsonObject { ["id"] = PersonId, ["name"] = "Anna" };
                    entry["isCommon"] = false;
                }

                entries.Add(entry);
            }

            var before = (string?)entry!["name"];
            foreach (var (field, value) in body)
            {
                if (value is null)
                {
                    continue; // null stays as it is
                }

                entry[field] = value.GetValueKind() == System.Text.Json.JsonValueKind.String && (string)value! == "" && field != "name" ? null : value.DeepClone();
            }

            // a rename keeps the documents: they show the new name at once
            if (before is not null && name is not null && before != name)
            {
                var field = list switch { "correspondents" => "correspondent", "document-types" => "documentType", "projects" => "project", _ => "tags" };
                foreach (var document in Documents)
                {
                    var changed = false;
                    if (field == "tags")
                    {
                        foreach (var tag in document["tags"]!.AsArray().OfType<JsonObject>().Where(tag => (string)tag["name"]! == before))
                        {
                            tag["name"] = name;
                            changed = true;
                        }
                    }
                    else if ((string?)document[field]?["name"] == before)
                    {
                        document[field]!["name"] = name;
                        changed = true;
                    }

                    if (changed)
                    {
                        Touch(document);
                    }
                }
            }

            var answer = Described(list, entry);
            return created
                ? new HttpResponseMessage(HttpStatusCode.Created) { Content = new StringContent(answer.ToJsonString(), Encoding.UTF8, "application/json") }
                : Ok(answer);
        }
    }

    private bool CanEditProject(JsonObject project) => IsAdmin || (project["owner"]?["id"] is { } owner && Id(owner) == PersonId);

    /// <summary>A number of the JSON, whether it was written as an int or a long.</summary>
    private static long Id(JsonNode? node) => long.Parse(node!.ToJsonString(), CultureInfo.InvariantCulture);

    /// <summary>An entry as the list answers it: its fields, the number of documents, for a project <c>canEdit</c>.</summary>
    private JsonObject Described(string list, JsonObject entry)
    {
        var described = (JsonObject)entry.DeepClone();
        var name = (string)entry["name"]!;
        described["documentCount"] = list switch
        {
            "correspondents" => Documents.Count(document => (string?)document["correspondent"]?["name"] == name),
            "document-types" => Documents.Count(document => (string?)document["documentType"]?["name"] == name),
            "projects" => Documents.Count(document => (string?)document["project"]?["name"] == name),
            _ => Documents.Count(document => document["tags"]!.AsArray().Any(tag => (string?)tag?["name"] == name)),
        };
        if (list == "projects")
        {
            described["canEdit"] = CanEditProject(entry);
        }

        return described;
    }
}
