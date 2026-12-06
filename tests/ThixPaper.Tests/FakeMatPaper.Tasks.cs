using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace ThixPaper.Tests;

/// <summary>
/// MatPaper's import, export and connection API (<c>/api/v1/tasks/…</c>, docs/API.md of MatPaper) in memory: import rules (one IMAP rule in the group
/// "Postfach Anna", one folder rule on its own), export tasks (an export and a backup), runs, connections (an IMAP connection with a stored password),
/// storage locations and users. Only an administrator (<see cref="UseTaskAdmin"/>) gets in, a read key only reads (tests, pickers and dry runs too). The checks
/// name several fields at once with dotted names, as MatPaper does. Run now queues (<c>busy</c>, a second call 409); nothing runs by itself.
/// </summary>
internal sealed partial class FakeMatPaper
{
    private readonly Dictionary<long, JsonObject> _rules = [];
    private readonly Dictionary<long, JsonObject> _groups = [];
    private readonly Dictionary<long, JsonObject> _exports = [];
    private readonly Dictionary<long, JsonObject> _connections = [];
    private readonly List<JsonObject> _runs = [];
    private readonly HashSet<string> _queued = [];
    private long _nextTaskId = 50;
    private bool _tasksSeeded;

    /// <summary>The person of the key is an administrator of a MatPaper that knows the task API: <c>/me</c> says <c>isAdmin</c> and lists <c>tasks</c>.</summary>
    public FakeMatPaper UseTaskAdmin()
    {
        IsAdmin = true;
        if (!Features.Contains("tasks"))
        {
            Features.Add("tasks");
        }

        return this;
    }

    /// <summary>The secrets MatPaper keeps (never in an answer): "connection:4" → the password, "rule:12" → the password of its own server.</summary>
    public Dictionary<string, string> Secrets { get; } = [];

    /// <summary>Every body of a task request as it came (tests look into it).</summary>
    public List<string> TaskBodies { get; } = [];

    /// <summary>The tasks waiting to run ("import:12", "importgroup:3", "export:7").</summary>
    public IReadOnlyCollection<string> Queued => _queued;

    private static readonly (long Id, string Name, string Kind, bool IsDefault)[] Locations = [(1, "Archiv", "local", true), (2, "Steuerberater", "smb", false)];
    private static readonly (long Id, string Name)[] Users = [(1, "Administrator"), (2, "Anna Beispiel")];

    private Task<HttpResponseMessage>? TryTasks(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        return path.StartsWith("/api/v1/tasks/", StringComparison.Ordinal) && !IsDown ? TasksAsync(request, path, cancellationToken) : null;
    }

    private async Task<HttpResponseMessage> TasksAsync(HttpRequestMessage request, string path, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        lock (_gate)
        {
            if (!string.IsNullOrEmpty(body))
            {
                TaskBodies.Add(body);
            }

            var key = request.Headers.Authorization?.Parameter;
            if (key is not (WriteKey or ReadKey))
            {
                return Refuse(HttpStatusCode.Unauthorized, "key", "The key is not valid.");
            }

            if (!IsAdmin)
            {
                return Refuse(HttpStatusCode.Forbidden, "", "Only an administrator may manage imports, exports and connections.");
            }

            var route = path["/api/v1/tasks/".Length..].TrimEnd('/');
            var segments = route.Split('/');
            var method = request.Method.Method;
            var readOnly = route.EndsWith("/test", StringComparison.Ordinal) || route.EndsWith("/browse", StringComparison.Ordinal) ||
                           route.EndsWith("/preview", StringComparison.Ordinal) || route is "imports/test" or "imports/browse" or "imports/preview";
            if (method != "GET" && !readOnly && key != WriteKey)
            {
                return Refuse(HttpStatusCode.Forbidden, "", "This key may only read. Make a key that may write.");
            }

            SeedTasks();
            var json = string.IsNullOrEmpty(body) ? new JsonObject() : JsonNode.Parse(body)!.AsObject();
            var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query);
            return segments[0] switch
            {
                "imports" => Imports(method, segments, json, query),
                "import-groups" => Groups(method, segments, json),
                "exports" => Exports(method, segments, json),
                "runs" => Runs(method, segments, json, query),
                "connections" => Connections(method, segments, json),
                "storage-locations" => Ok(new JsonArray([.. Locations.Select(location => (JsonNode)new JsonObject { ["id"] = location.Id, ["name"] = location.Name, ["kind"] = location.Kind, ["isDefault"] = location.IsDefault, ["busy"] = false })])),
                "users" => Ok(new JsonArray([.. Users.Select(user => (JsonNode)new JsonObject { ["id"] = user.Id, ["name"] = user.Name })])),
                _ => Refuse(HttpStatusCode.NotFound, "route", $"No route tasks/{route}."),
            };
        }
    }

    // ---- import rules ---------------------------------------------------------------------------------------------------------------------

    private HttpResponseMessage Imports(string method, string[] segments, JsonObject body, System.Collections.Specialized.NameValueCollection query)
    {
        if (segments.Length == 1)
        {
            if (method == "GET")
            {
                return Ok(new JsonArray([.. _rules.Values.OrderBy(rule => (string?)rule["name"]).Select(rule => (JsonNode)RuleSummary(rule))]));
            }

            var rule = Defaults();
            Merge(rule, body);
            if (CheckRule(rule) is { } refused)
            {
                return refused;
            }

            rule["id"] = _nextTaskId++;
            JoinGroup(rule, body);
            _rules[(long)rule["id"]!] = rule;
            KeepSecrets("rule", (long)rule["id"]!, body);
            return Created(RenderRule(rule));
        }

        if (segments[1] is "test" or "browse" or "preview")
        {
            return Probe(segments[1], null, body);
        }

        if (!long.TryParse(segments[1], out var id) || !_rules.TryGetValue(id, out var existing))
        {
            return Refuse(HttpStatusCode.NotFound, "id", "There is no such import rule.");
        }

        if (segments.Length == 2)
        {
            switch (method)
            {
                case "GET":
                    return Ok(RenderRule(existing));
                case "DELETE":
                    _rules.Remove(id);
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                default:
                    var changed = (JsonObject)existing.DeepClone();
                    Merge(changed, body);
                    if (CheckRule(changed) is { } refused)
                    {
                        return refused;
                    }

                    if (body.ContainsKey("groupId"))
                    {
                        JoinGroup(changed, body);
                    }

                    _rules[id] = changed;
                    KeepSecrets("rule", id, body);
                    return Ok(RenderRule(changed));
            }
        }

        return segments[2] switch
        {
            "run" => Queue("import", id, "The rule is already queued or running."),
            "reset" => _queued.Contains($"import:{id}")
                ? Refuse(HttpStatusCode.Conflict, "", "The rule is running right now. Start over when it has finished.")
                : Reset(existing),
            "test" or "browse" or "preview" => Probe(segments[2], existing, body),
            "runs" => Ok(new JsonArray([.. RunsOf("import", id).Take(Limit(query)).Select(run => (JsonNode)Without(run, "log"))])),
            "documents" => Ok(new JsonObject { ["total"] = 1, ["items"] = new JsonArray(new JsonObject { ["id"] = 913, ["title"] = "Stadtwerke Rechnung 2026-117", ["added"] = "2026-12-06T09:45:03Z" }) }),
            _ => Refuse(HttpStatusCode.NotFound, "route", "No route."),
        };
    }

    private static JsonObject Defaults() => new()
    {
        ["name"] = "", ["type"] = "filesystem", ["enabled"] = true, ["cron"] = null, ["groupId"] = null, ["priority"] = 0, ["hasSyncState"] = false, ["documentCount"] = 0,
        ["storageLocationId"] = null, ["correspondentId"] = null, ["documentTypeId"] = null, ["projectId"] = null, ["tagIds"] = new JsonArray(), ["ownerUserId"] = null,
        ["skipInbox"] = false, ["isCommon"] = false, ["lookbackMode"] = "all", ["lookbackDays"] = 30, ["lookbackDate"] = null, ["maxPerRun"] = 0,
    };

    private HttpResponseMessage? CheckRule(JsonObject rule)
    {
        var errors = new JsonObject();
        if (string.IsNullOrWhiteSpace((string?)rule["name"]))
        {
            errors["name"] = "Name ist erforderlich.";
        }

        CheckCron(rule, errors);
        if ((string?)rule["lookbackMode"] == "days" && (int?)rule["lookbackDays"] is null or < 1)
        {
            errors["lookbackDays"] = "Gib eine Zahl von Tagen ab 1 an.";
        }

        var groupGivesSource = (long?)rule["groupId"] is { } groupId && _groups.TryGetValue(groupId, out var group) && group["source"] is JsonObject;
        switch ((string?)rule["type"])
        {
            case "filesystem":
                var folder = rule["filesystem"] as JsonObject ?? [];
                if (!groupGivesSource && string.IsNullOrWhiteSpace((string?)folder["sourcePath"]))
                {
                    errors["filesystem.sourcePath"] = "Quellpfad ist erforderlich.";
                }

                if ((string?)folder["postAction"] == "move" && string.IsNullOrWhiteSpace((string?)folder["moveToPath"]))
                {
                    errors["filesystem.moveToPath"] = "Für das Verschieben ist ein Zielpfad erforderlich.";
                }

                break;
            case "imap" or "pop3":
                var mail = rule["mail"] as JsonObject ?? [];
                if (!groupGivesSource && mail["connectionId"] is null)
                {
                    if (string.IsNullOrWhiteSpace((string?)mail["host"]))
                    {
                        errors["mail.host"] = "Host ist erforderlich.";
                    }

                    if (string.IsNullOrWhiteSpace((string?)mail["username"]))
                    {
                        errors["mail.username"] = "Benutzername ist erforderlich.";
                    }
                }

                break;
            case "smb":
                var smb = rule["smb"] as JsonObject ?? [];
                if (!groupGivesSource && string.IsNullOrWhiteSpace((string?)smb["share"]))
                {
                    errors["smb.share"] = "Freigabename ist erforderlich.";
                }

                if (!groupGivesSource && smb["connectionId"] is null && string.IsNullOrWhiteSpace((string?)smb["host"]))
                {
                    errors["smb.host"] = "Host ist erforderlich.";
                }

                break;
            default:
                errors["type"] = "Use one of: filesystem, imap, pop3, smb.";
                break;
        }

        return errors.Count > 0 ? new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = Content(new JsonObject { ["errors"] = errors }) } : null;
    }

    private static void CheckCron(JsonObject task, JsonObject errors)
    {
        if ((string?)task["cron"] is { Length: > 0 } cron && cron.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).Length != 5)
        {
            errors["cron"] = "Der Zeitplan ist kein gültiger Cron-Ausdruck.";
        }
    }

    private void JoinGroup(JsonObject rule, JsonObject body)
    {
        if ((long?)body["groupId"] is { } groupId && _groups.ContainsKey(groupId))
        {
            rule["groupId"] = groupId;
            rule["priority"] = _rules.Values.Count(other => (long?)other["groupId"] == groupId && other != rule && (long?)other["id"] != (long?)rule["id"]);
        }
        else
        {
            rule["groupId"] = null;
            rule["priority"] = 0;
        }
    }

    private void KeepSecrets(string kind, long id, JsonObject body)
    {
        foreach (var part in new[] { body, body["mail"] as JsonObject, body["smb"] as JsonObject })
        {
            if ((string?)part?["password"] is { Length: > 0 } password)
            {
                Secrets[$"{kind}:{id}"] = password;
            }

            if ((string?)part?["oauthClientSecret"] is { Length: > 0 } secret)
            {
                Secrets[$"{kind}:{id}:client"] = secret;
            }
        }
    }

    private HttpResponseMessage Reset(JsonObject rule)
    {
        rule["hasSyncState"] = false;
        return Ok(new JsonObject { ["ok"] = true, ["message"] = "Neu begonnen: Die Position ist vergessen, gelöschte Dokumente dieser Regel können wieder importiert werden." });
    }

    private JsonObject RuleSummary(JsonObject rule)
    {
        var full = RenderRule(rule);
        var summary = new JsonObject();
        foreach (var field in new[] { "id", "name", "type", "enabled", "cron", "group", "priority", "busy", "lastRun", "nextRun" })
        {
            summary[field] = full[field]?.DeepClone();
        }

        return summary;
    }

    private JsonObject RenderRule(JsonObject rule)
    {
        var id = (long)rule["id"]!;
        var groupId = (long?)rule["groupId"];
        var answer = new JsonObject
        {
            ["id"] = id,
            ["name"] = (string?)rule["name"],
            ["type"] = (string?)rule["type"],
            ["enabled"] = (bool?)rule["enabled"] ?? true,
            ["cron"] = (string?)rule["cron"],
            ["group"] = groupId is { } inGroup && _groups.TryGetValue(inGroup, out var group) ? Ref(inGroup, (string?)group["name"]) : null,
            ["priority"] = (int?)rule["priority"] ?? 0,
            ["busy"] = _queued.Contains($"import:{id}"),
            ["lastRun"] = LastRun("import", id),
            ["nextRun"] = (bool?)rule["enabled"] == true && !string.IsNullOrEmpty((string?)rule["cron"]) ? "2026-12-06T10:00:00Z" : null,
            ["hasSyncState"] = (bool?)rule["hasSyncState"] ?? false,
            ["documentCount"] = (int?)rule["documentCount"] ?? 0,
            ["storageLocation"] = LocationRef((long?)rule["storageLocationId"]),
            ["correspondent"] = NameRef("correspondents", (long?)rule["correspondentId"]),
            ["documentType"] = NameRef("document-types", (long?)rule["documentTypeId"]),
            ["project"] = null,
            ["tags"] = new JsonArray([.. (rule["tagIds"] as JsonArray ?? []).Select(tag => (JsonNode?)NameRef("tags", (long?)tag))]),
            ["owner"] = UserRef((long?)rule["ownerUserId"]),
            ["skipInbox"] = (bool?)rule["skipInbox"] ?? false,
            ["isCommon"] = (bool?)rule["isCommon"] ?? false,
            ["lookbackMode"] = (string?)rule["lookbackMode"] ?? "all",
            ["lookbackDays"] = (int?)rule["lookbackDays"] ?? 30,
            ["lookbackDate"] = (string?)rule["lookbackDate"],
            ["maxPerRun"] = (int?)rule["maxPerRun"] ?? 0,
            ["filesystem"] = null,
            ["mail"] = null,
            ["smb"] = null,
        };
        switch ((string?)rule["type"])
        {
            case "imap" or "pop3":
                answer["mail"] = Source(rule["mail"] as JsonObject, $"rule:{id}");
                break;
            case "smb":
                answer["smb"] = Source(rule["smb"] as JsonObject, $"rule:{id}");
                break;
            default:
                answer["filesystem"] = (rule["filesystem"] as JsonObject)?.DeepClone() ?? new JsonObject { ["sourcePath"] = "", ["pattern"] = "*", ["recursive"] = false, ["postAction"] = "none", ["moveToPath"] = null };
                break;
        }

        return answer;
    }

    /// <summary>A mail or SMB source as MatPaper answers it: the connection as {id, name}, no password, but whether there is one.</summary>
    private JsonObject Source(JsonObject? source, string secret)
    {
        var answer = (JsonObject?)source?.DeepClone() ?? [];
        answer.Remove("password");
        var connectionId = (long?)answer["connectionId"];
        answer.Remove("connectionId");
        answer["connection"] = connectionId is { } id && _connections.TryGetValue(id, out var connection) ? Ref(id, (string?)connection["name"]) : null;
        answer["hasPassword"] = Secrets.ContainsKey(secret);
        return answer;
    }

    private HttpResponseMessage Probe(string what, JsonObject? saved, JsonObject body)
    {
        var settings = (JsonObject?)saved?.DeepClone() ?? Defaults();
        if (body["settings"] is JsonObject typed)
        {
            Merge(settings, typed);
        }

        var type = (string?)settings["type"];
        switch (what)
        {
            case "test":
                if (type == "filesystem")
                {
                    return Ok(new JsonObject { ["ok"] = false, ["message"] = "Ein Ordner-Import hat keine Verbindung zum Testen." });
                }

                var source = settings["mail"] as JsonObject ?? settings["smb"] as JsonObject ?? [];
                var host = (string?)source["host"];
                return source["connectionId"] is not null || host == "imap.example.com" || host == "nas.local"
                    ? Ok(new JsonObject { ["ok"] = true, ["message"] = "Verbunden und angemeldet." })
                    : Ok(new JsonObject { ["ok"] = false, ["message"] = $"Der Server {host} antwortet nicht." });
            case "browse":
                var scope = (string?)body["scope"];
                var below = (string?)body["path"];
                var entries = scope switch
                {
                    "mail-folders" => new[] { ("INBOX", "INBOX", 120, false), ("Erledigt", "Erledigt", 14, false) },
                    "smb-shares" => [("Dokumente", "Dokumente", 0, true), ("Scans", "Scans", 0, true)],
                    _ => string.IsNullOrEmpty(below) || below == "/"
                        ? [("/import", "import", 0, true), ("/backup", "backup", 0, false)]
                        : [($"{below.TrimEnd('/')}/scanner", "scanner", 3, false), ($"{below.TrimEnd('/')}/fax", "fax", 0, false)],
                };
                return Ok(new JsonObject
                {
                    ["ok"] = true, ["error"] = null,
                    ["entries"] = new JsonArray([.. entries.Select(entry => (JsonNode)new JsonObject { ["path"] = entry.Item1, ["name"] = entry.Item2, ["count"] = entry.Item3, ["hasChildren"] = entry.Item4 })]),
                });
            default:
                if ((int?)body["window"] is { } window && window is not (200 or 500 or 1000 or 2000 or 5000))
                {
                    return Refuse(HttpStatusCode.BadRequest, "window", "Use one of: 200, 500, 1000, 2000, 5000.");
                }

                return Ok(new JsonObject
                {
                    ["ok"] = true, ["error"] = null, ["total"] = 2, ["scanned"] = (int?)body["window"] ?? 500, ["truncated"] = false,
                    ["items"] = new JsonArray(
                        new JsonObject { ["title"] = "Ihre Rechnung 2026-117", ["detail"] = "billing@stadtwerke.de", ["date"] = "2026-12-01T07:14:00Z", ["extra"] = "rechnung.pdf" },
                        new JsonObject { ["title"] = "Mobilfunk Dezember", ["detail"] = "rechnung@telefonica.de", ["date"] = "2026-12-03T08:00:00Z", ["extra"] = "dezember.pdf" }),
                });
        }
    }

    // ---- import groups ---------------------------------------------------------------------------------------------------------------------

    private HttpResponseMessage Groups(string method, string[] segments, JsonObject body)
    {
        if (segments.Length == 1)
        {
            if (method == "GET")
            {
                return Ok(new JsonArray([.. _groups.Values.OrderBy(group => (string?)group["name"]).Select(group => (JsonNode)RenderGroup(group))]));
            }

            var group = new JsonObject { ["name"] = "", ["enabled"] = true, ["cron"] = null, ["source"] = null, ["tagIds"] = new JsonArray() };
            Merge(group, body);
            if (CheckGroup(group, 0) is { } refused)
            {
                return refused;
            }

            group["id"] = _nextTaskId++;
            _groups[(long)group["id"]!] = group;
            return Created(RenderGroup(group));
        }

        if (segments[1] is "test" or "browse")
        {
            return Probe(segments[1], null, new JsonObject { ["scope"] = body["scope"]?.DeepClone(), ["path"] = body["path"]?.DeepClone() });
        }

        if (!long.TryParse(segments[1], out var id) || !_groups.TryGetValue(id, out var existing))
        {
            return Refuse(HttpStatusCode.NotFound, "id", "There is no such import group.");
        }

        if (segments.Length == 2)
        {
            switch (method)
            {
                case "GET":
                    return Ok(RenderGroup(existing));
                case "DELETE":
                    foreach (var rule in _rules.Values.Where(rule => (long?)rule["groupId"] == id))
                    {
                        rule["groupId"] = null;
                        rule["priority"] = 0;
                    }

                    _groups.Remove(id);
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                default:
                    var changed = (JsonObject)existing.DeepClone();
                    if (body.ContainsKey("source"))
                    {
                        changed["source"] = body["source"]?.DeepClone();
                    }

                    Merge(changed, body);
                    if (CheckGroup(changed, id) is { } refused)
                    {
                        return refused;
                    }

                    _groups[id] = changed;
                    return Ok(RenderGroup(changed));
            }
        }

        switch (segments[2])
        {
            case "run":
                return Queue("importgroup", id, "This group is already running.");
            case "reset":
                return Ok(new JsonObject { ["ok"] = true, ["message"] = "Neu begonnen: alle Regeln der Gruppe." });
            case "test" or "browse":
                return Probe(segments[2], null, new JsonObject { ["scope"] = body["scope"]?.DeepClone(), ["path"] = body["path"]?.DeepClone(), ["settings"] = new JsonObject { ["type"] = (string?)existing["source"]?["type"] ?? "imap", ["mail"] = new JsonObject { ["connectionId"] = 4 } } });
            case "runs":
                return Ok(new JsonArray([.. RunsOf("importgroup", id).Select(run => (JsonNode)Without(run, "log"))]));
            case "rules" when segments.Length == 3:
                var ruleId = (long?)body["ruleId"];
                if (ruleId is null || !_rules.TryGetValue(ruleId.Value, out var single) || single["groupId"] is not null)
                {
                    return Refuse(HttpStatusCode.BadRequest, "ruleId", "Wähle eine einzelne Regel (eine, die in keiner Gruppe ist).");
                }

                JoinGroup(single, new JsonObject { ["groupId"] = id });
                return Ok(RenderGroup(existing));
            case "rules" when segments.Length == 4 && long.TryParse(segments[3], out var memberId):
                if (!_rules.TryGetValue(memberId, out var member) || (long?)member["groupId"] != id)
                {
                    return Refuse(HttpStatusCode.NotFound, "ruleId", "Die Regel ist nicht in dieser Gruppe.");
                }

                member["groupId"] = null;
                member["priority"] = 0;
                Renumber(id);
                return Ok(RenderGroup(existing));
            case "rules" when segments.Length == 5 && segments[4] == "move" && long.TryParse(segments[3], out var movedId):
                var order = _rules.Values.Where(rule => (long?)rule["groupId"] == id).OrderBy(rule => (int?)rule["priority"]).ToList();
                var index = order.FindIndex(rule => (long?)rule["id"] == movedId);
                if (index < 0)
                {
                    return Refuse(HttpStatusCode.NotFound, "ruleId", "Die Regel ist nicht in dieser Gruppe.");
                }

                var target = (string?)body["direction"] == "up" ? index - 1 : index + 1;
                if (target >= 0 && target < order.Count)
                {
                    (order[index], order[target]) = (order[target], order[index]);
                }

                for (var place = 0; place < order.Count; place++)
                {
                    order[place]["priority"] = place;
                }

                return Ok(RenderGroup(existing));
            default:
                return Refuse(HttpStatusCode.NotFound, "route", "No route.");
        }
    }

    private void Renumber(long groupId)
    {
        var place = 0;
        foreach (var rule in _rules.Values.Where(rule => (long?)rule["groupId"] == groupId).OrderBy(rule => (int?)rule["priority"]))
        {
            rule["priority"] = place++;
        }
    }

    private HttpResponseMessage? CheckGroup(JsonObject group, long id)
    {
        var errors = new JsonObject();
        var name = (string?)group["name"];
        if (string.IsNullOrWhiteSpace(name))
        {
            errors["name"] = "Name ist erforderlich.";
        }
        else if (_groups.Values.Any(other => (long?)other["id"] != id && string.Equals((string?)other["name"], name, StringComparison.OrdinalIgnoreCase)))
        {
            errors["name"] = "Eine Gruppe mit diesem Namen gibt es schon.";
        }

        CheckCron(group, errors);
        if (group["source"] is JsonObject source)
        {
            if ((string?)source["type"] is "imap" or "pop3" or "smb" && source["connectionId"] is null)
            {
                errors["source.connectionId"] = "Wähle eine gespeicherte Verbindung.";
            }

            if ((string?)source["type"] == "filesystem" && string.IsNullOrWhiteSpace((string?)source["path"]))
            {
                errors["source.path"] = "Quellpfad ist erforderlich.";
            }
        }

        return errors.Count > 0 ? new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = Content(new JsonObject { ["errors"] = errors }) } : null;
    }

    private JsonObject RenderGroup(JsonObject group)
    {
        var id = (long)group["id"]!;
        return new JsonObject
        {
            ["id"] = id,
            ["name"] = (string?)group["name"],
            ["enabled"] = (bool?)group["enabled"] ?? true,
            ["cron"] = (string?)group["cron"],
            ["busy"] = _queued.Contains($"importgroup:{id}"),
            ["lastRun"] = LastRun("importgroup", id),
            ["nextRun"] = (bool?)group["enabled"] == true && !string.IsNullOrEmpty((string?)group["cron"]) ? "2026-12-06T10:00:00Z" : null,
            ["source"] = group["source"] is JsonObject source
                ? new JsonObject
                {
                    ["type"] = (string?)source["type"],
                    ["connection"] = (long?)source["connectionId"] is { } connectionId && _connections.TryGetValue(connectionId, out var connection) ? Ref(connectionId, (string?)connection["name"]) : null,
                    ["share"] = (string?)source["share"],
                    ["path"] = (string?)source["path"],
                }
                : null,
            ["storageLocation"] = LocationRef((long?)group["storageLocationId"]),
            ["owner"] = UserRef((long?)group["ownerUserId"]),
            ["isCommon"] = (bool?)group["isCommon"] ?? false,
            ["skipInbox"] = (bool?)group["skipInbox"] ?? false,
            ["project"] = null,
            ["tags"] = new JsonArray([.. (group["tagIds"] as JsonArray ?? []).Select(tag => (JsonNode?)NameRef("tags", (long?)tag))]),
            ["rules"] = new JsonArray([.. _rules.Values.Where(rule => (long?)rule["groupId"] == id).OrderBy(rule => (int?)rule["priority"]).Select(rule => (JsonNode)new JsonObject
            {
                ["id"] = (long)rule["id"]!, ["name"] = (string?)rule["name"], ["type"] = (string?)rule["type"], ["enabled"] = (bool?)rule["enabled"] ?? true,
                ["priority"] = (int?)rule["priority"] ?? 0, ["lastRun"] = LastRun("import", (long)rule["id"]!),
            })]),
        };
    }

    // ---- exports -----------------------------------------------------------------------------------------------------------------------------

    private HttpResponseMessage Exports(string method, string[] segments, JsonObject body)
    {
        if (segments.Length == 1)
        {
            if (method == "GET")
            {
                return Ok(new JsonArray([.. _exports.Values.OrderBy(task => (string?)task["name"]).Select(task => (JsonNode)RenderExport(task))]));
            }

            var task = new JsonObject { ["name"] = "", ["type"] = "export", ["enabled"] = true, ["cron"] = null };
            Merge(task, body);
            if (CheckExport(task) is { } refused)
            {
                return refused;
            }

            task["id"] = _nextTaskId++;
            _exports[(long)task["id"]!] = task;
            return Created(RenderExport(task));
        }

        if (!long.TryParse(segments[1], out var id) || !_exports.TryGetValue(id, out var existing))
        {
            return Refuse(HttpStatusCode.NotFound, "id", "There is no such export task.");
        }

        if (segments.Length == 2)
        {
            switch (method)
            {
                case "GET":
                    return Ok(RenderExport(existing));
                case "DELETE":
                    _exports.Remove(id);
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                default:
                    var changed = (JsonObject)existing.DeepClone();
                    Merge(changed, body);
                    if (CheckExport(changed) is { } refused)
                    {
                        return refused;
                    }

                    _exports[id] = changed;
                    return Ok(RenderExport(changed));
            }
        }

        return segments[2] switch
        {
            "run" => Queue("export", id, "The export task is already queued or running."),
            "runs" => Ok(new JsonArray([.. RunsOf("export", id).Select(run => (JsonNode)Without(run, "log"))])),
            _ => Refuse(HttpStatusCode.NotFound, "route", "No route."),
        };
    }

    private static HttpResponseMessage? CheckExport(JsonObject task)
    {
        var errors = new JsonObject();
        if (string.IsNullOrWhiteSpace((string?)task["name"]))
        {
            errors["name"] = "Name ist erforderlich.";
        }

        CheckCron(task, errors);
        if ((string?)task["type"] == "backup")
        {
            var backup = task["backup"] as JsonObject ?? [];
            if (string.IsNullOrWhiteSpace((string?)backup["targetPath"]))
            {
                errors["backup.targetPath"] = "Zielpfad ist erforderlich.";
            }

            if ((int?)backup["retention"] is < 1)
            {
                errors["backup.retention"] = "Die Aufbewahrung muss mindestens 1 sein.";
            }
        }
        else if ((task["export"] as JsonObject)?["targetLocationId"] is null)
        {
            errors["export.targetLocationId"] = "Eine Regel braucht einen Zielspeicherort.";
        }

        return errors.Count > 0 ? new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = Content(new JsonObject { ["errors"] = errors }) } : null;
    }

    private JsonObject RenderExport(JsonObject task)
    {
        var id = (long)task["id"]!;
        var answer = new JsonObject
        {
            ["id"] = id, ["name"] = (string?)task["name"], ["type"] = (string?)task["type"], ["enabled"] = (bool?)task["enabled"] ?? true, ["cron"] = (string?)task["cron"],
            ["busy"] = _queued.Contains($"export:{id}"), ["lastRun"] = LastRun("export", id),
            ["nextRun"] = (bool?)task["enabled"] == true && !string.IsNullOrEmpty((string?)task["cron"]) ? "2026-12-07T02:00:00Z" : null,
            ["backup"] = null, ["export"] = null,
        };
        if ((string?)task["type"] == "backup")
        {
            answer["backup"] = task["backup"]?.DeepClone();
        }
        else if (task["export"] is JsonObject export)
        {
            answer["export"] = new JsonObject
            {
                ["tags"] = new JsonArray([.. (export["tagIds"] as JsonArray ?? []).Select(tag => (JsonNode?)NameRef("tags", (long?)tag))]),
                ["correspondent"] = NameRef("correspondents", (long?)export["correspondentId"]),
                ["documentType"] = NameRef("document-types", (long?)export["documentTypeId"]),
                ["project"] = null,
                ["owner"] = UserRef((long?)export["ownerUserId"]),
                ["sourceLocation"] = LocationRef((long?)export["sourceLocationId"]),
                ["sourceFolder"] = (string?)export["sourceFolder"],
                ["targetLocation"] = LocationRef((long?)export["targetLocationId"]),
                ["pathTemplate"] = (string?)export["pathTemplate"],
            };
        }

        return answer;
    }

    // ---- runs --------------------------------------------------------------------------------------------------------------------------------

    private HttpResponseMessage Runs(string method, string[] segments, JsonObject body, System.Collections.Specialized.NameValueCollection query)
    {
        if (segments.Length == 1)
        {
            IEnumerable<JsonObject> runs = _runs.OrderByDescending(run => (string?)run["startedAt"]);
            if (query["kind"] is { Length: > 0 } kind)
            {
                runs = runs.Where(run => (string?)run["kind"] == kind);
            }

            if (query["state"] is { Length: > 0 } state)
            {
                runs = runs.Where(run => (string?)run["state"] == state);
            }

            var list = runs.ToList();
            return Ok(new JsonObject { ["items"] = new JsonArray([.. list.Select(run => (JsonNode)Without(run, "log"))]), ["total"] = list.Count, ["page"] = 1, ["pageSize"] = 200 });
        }

        if (segments[1] == "cancel" && method == "POST")
        {
            return _queued.Remove($"{(string?)body["kind"]}:{(long?)body["taskId"]}")
                ? Accepted("Wird angehalten …")
                : Refuse(HttpStatusCode.Conflict, "", "Dort läuft nichts.");
        }

        if (!long.TryParse(segments[1], out var id) || _runs.FirstOrDefault(run => (long?)run["id"] == id) is not { } found)
        {
            return Refuse(HttpStatusCode.NotFound, "id", "There is no such run.");
        }

        if (segments.Length == 3 && segments[2] == "cancel")
        {
            if ((string?)found["state"] != "running")
            {
                return Refuse(HttpStatusCode.Conflict, "", "Der Lauf läuft nicht.");
            }

            found["state"] = "cancelled";
            found["finishedAt"] = "2026-12-06T10:01:00Z";
            return Accepted("Wird angehalten … der Lauf endet an seinem nächsten Haltepunkt.");
        }

        return Ok(found.DeepClone());
    }

    private IEnumerable<JsonObject> RunsOf(string kind, long id) =>
        _runs.Where(run => (string?)run["kind"] == kind && (long?)run["taskId"] == id).OrderByDescending(run => (string?)run["startedAt"]);

    private JsonObject? LastRun(string kind, long id) => RunsOf(kind, id).FirstOrDefault() is { } run
        ? new JsonObject { ["id"] = (long)run["id"]!, ["state"] = (string?)run["state"], ["startedAt"] = (string?)run["startedAt"], ["finishedAt"] = (string?)run["finishedAt"], ["itemsProcessed"] = (int?)run["itemsProcessed"] ?? 0 }
        : null;

    private HttpResponseMessage Queue(string kind, long id, string busy) =>
        _queued.Add($"{kind}:{id}") ? Accepted("Aufgabe eingereiht") : Refuse(HttpStatusCode.Conflict, "", busy);

    // ---- connections -------------------------------------------------------------------------------------------------------------------------

    private HttpResponseMessage Connections(string method, string[] segments, JsonObject body)
    {
        if (segments.Length == 1)
        {
            if (method == "GET")
            {
                return Ok(new JsonArray([.. _connections.Values.OrderBy(connection => (string?)connection["name"]).Select(connection => (JsonNode)RenderConnection(connection))]));
            }

            var connection = new JsonObject { ["name"] = "", ["kind"] = "imap", ["authMode"] = "password", ["provider"] = "none" };
            Merge(connection, body);
            if (CheckConnection(connection, body, 0) is { } refused)
            {
                return refused;
            }

            var id = _nextTaskId++;
            connection["id"] = id;
            _connections[id] = connection;
            KeepSecrets("connection", id, body);
            return Created(RenderConnection(connection));
        }

        if (!long.TryParse(segments[1], out var known) || !_connections.TryGetValue(known, out var existing))
        {
            return Refuse(HttpStatusCode.NotFound, "id", "There is no such connection.");
        }

        switch (method)
        {
            case "GET":
                return Ok(RenderConnection(existing));
            case "DELETE":
                _connections.Remove(known);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            default:
                var changed = (JsonObject)existing.DeepClone();
                Merge(changed, body);
                if (CheckConnection(changed, body, known) is { } refused)
                {
                    return refused;
                }

                _connections[known] = changed;
                KeepSecrets("connection", known, body);
                return Ok(RenderConnection(changed));
        }
    }

    private HttpResponseMessage? CheckConnection(JsonObject connection, JsonObject body, long id)
    {
        var errors = new JsonObject();
        var name = (string?)connection["name"];
        if (string.IsNullOrWhiteSpace(name))
        {
            errors["name"] = "Name ist erforderlich.";
        }
        else if (_connections.Values.Any(other => (long?)other["id"] != id && string.Equals((string?)other["name"], name, StringComparison.OrdinalIgnoreCase)))
        {
            errors["name"] = "Eine Verbindung mit diesem Namen gibt es schon.";
        }

        var kind = (string?)connection["kind"];
        var oauth = (string?)connection["authMode"] == "oauth2";
        if (kind is "googledrive" or "onedrive" && !oauth)
        {
            errors["authMode"] = "Cloud-Laufwerke brauchen OAuth.";
        }

        if (kind == "smb" && oauth)
        {
            errors["authMode"] = "SMB kennt kein OAuth.";
        }

        if (string.IsNullOrWhiteSpace((string?)connection["username"]))
        {
            errors["username"] = oauth ? "Die E-Mail-Adresse des Kontos ist erforderlich." : "Benutzername ist erforderlich.";
        }

        if (kind is "imap" or "pop3" or "smb" && string.IsNullOrWhiteSpace((string?)connection["host"]))
        {
            errors["host"] = "Host ist erforderlich.";
        }

        if (!oauth && id == 0 && string.IsNullOrEmpty((string?)body["password"]))
        {
            errors["password"] = "Für eine neue Verbindung ist ein Passwort erforderlich.";
        }

        if (oauth && string.IsNullOrWhiteSpace((string?)connection["oauthClientId"]))
        {
            errors["oauthClientId"] = "Die Client-ID ist erforderlich.";
        }

        return errors.Count > 0 ? new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = Content(new JsonObject { ["errors"] = errors }) } : null;
    }

    private JsonObject RenderConnection(JsonObject connection)
    {
        var id = (long)connection["id"]!;
        var answer = (JsonObject)connection.DeepClone();
        answer.Remove("password");
        answer.Remove("oauthClientSecret");
        var oauth = (string?)connection["authMode"] == "oauth2";
        answer["hasPassword"] = Secrets.ContainsKey($"connection:{id}");
        answer["hasClientSecret"] = Secrets.ContainsKey($"connection:{id}:client");
        answer["isOAuthConnected"] = false;
        answer["connectUrl"] = oauth ? $"{Server}/System/Connections/Edit?id={id}" : null;
        answer["redirectUri"] = oauth ? $"{Server}/signin-oauth" : null;
        return answer;
    }

    // ---- the seed and helpers ------------------------------------------------------------------------------------------------------------------

    private void SeedTasks()
    {
        if (_tasksSeeded)
        {
            return;
        }

        _tasksSeeded = true;
        _connections[4] = new JsonObject
        {
            ["id"] = 4, ["name"] = "Postfach Anna", ["kind"] = "imap", ["authMode"] = "password", ["provider"] = "none", ["username"] = "anna@example.com",
            ["domain"] = null, ["host"] = "imap.example.com", ["port"] = 993, ["useSsl"] = true, ["share"] = null, ["path"] = null,
        };
        Secrets["connection:4"] = "geheimes-app-passwort";
        _groups[3] = new JsonObject
        {
            ["id"] = 3, ["name"] = "Postfach Anna", ["enabled"] = true, ["cron"] = "*/15 * * * *",
            ["source"] = new JsonObject { ["type"] = "imap", ["connectionId"] = 4, ["share"] = null, ["path"] = "INBOX" },
            ["storageLocationId"] = 1, ["ownerUserId"] = 2, ["tagIds"] = new JsonArray(1),
        };
        _rules[12] = new JsonObject
        {
            ["id"] = 12, ["name"] = "Rechnungen Postfach", ["type"] = "imap", ["enabled"] = true, ["cron"] = null, ["groupId"] = 3, ["priority"] = 0, ["hasSyncState"] = true,
            ["documentCount"] = 214, ["documentTypeId"] = 1, ["tagIds"] = new JsonArray(1), ["lookbackMode"] = "days", ["lookbackDays"] = 30,
            ["mail"] = new JsonObject { ["connectionId"] = 4, ["folder"] = "INBOX", ["fromFilter"] = "rechnung@, billing@", ["filterWhere"] = "auto", ["attachmentExtensions"] = ".pdf", ["markSeen"] = true, ["postAction"] = "move", ["moveToFolder"] = "Erledigt" },
        };
        _rules[13] = new JsonObject
        {
            ["id"] = 13, ["name"] = "Scanner", ["type"] = "filesystem", ["enabled"] = true, ["cron"] = "*/5 * * * *", ["groupId"] = null, ["priority"] = 0,
            ["filesystem"] = new JsonObject { ["sourcePath"] = "/import/scanner", ["pattern"] = "*.pdf", ["recursive"] = false, ["postAction"] = "delete", ["moveToPath"] = null },
        };
        _exports[7] = new JsonObject
        {
            ["id"] = 7, ["name"] = "Steuer-Kopie", ["type"] = "export", ["enabled"] = true, ["cron"] = "0 3 * * *",
            ["export"] = new JsonObject { ["tagIds"] = new JsonArray(1), ["documentTypeId"] = 1, ["targetLocationId"] = 2, ["pathTemplate"] = "{Year}/{Correspondent}/{Title}{Ext}" },
        };
        _exports[8] = new JsonObject
        {
            ["id"] = 8, ["name"] = "Nachts sichern", ["type"] = "backup", ["enabled"] = false, ["cron"] = "0 2 * * *",
            ["backup"] = new JsonObject { ["targetPath"] = "/backup", ["includeConfig"] = true, ["includeDocuments"] = false, ["retention"] = 7 },
        };
        _runs.Add(Run(881, "import", 12, "Rechnungen Postfach", "success", "2026-12-06T09:45:00Z", "2026-12-06T09:45:04Z", 2, "Verbunden mit imap.example.com\nRechnung 2026-117 importiert\nRechnung 2026-118 importiert"));
        _runs.Add(Run(870, "import", 12, "Rechnungen Postfach", "failed", "2026-12-06T09:30:00Z", "2026-12-06T09:30:20Z", 0, "Die Anmeldung am Server ist fehlgeschlagen."));
        _runs.Add(Run(880, "importgroup", 3, "Postfach Anna", "success", "2026-12-06T09:44:58Z", "2026-12-06T09:45:09Z", 3, "Gruppe Postfach Anna: 3 Dokumente"));
        _runs.Add(Run(890, "export", 7, "Steuer-Kopie", "running", "2026-12-06T10:00:00Z", null, 5, "Kopiere nach Steuerberater …"));

        // as if they had come as JSON: their numbers read as any whole number type
        foreach (var store in new[] { _connections, _groups, _rules, _exports })
        {
            foreach (var id in store.Keys.ToList())
            {
                store[id] = Parsed(store[id]);
            }
        }

        for (var index = 0; index < _runs.Count; index++)
        {
            _runs[index] = Parsed(_runs[index]);
        }
    }

    private static JsonObject Parsed(JsonObject value) => JsonNode.Parse(value.ToJsonString())!.AsObject();

    private static JsonObject Run(long id, string kind, long taskId, string name, string state, string started, string? finished, int items, string log) => new()
    {
        ["id"] = id, ["kind"] = kind, ["taskId"] = taskId, ["taskName"] = name, ["state"] = state, ["startedAt"] = started, ["finishedAt"] = finished,
        ["durationSeconds"] = finished is null ? null : (DateTime.Parse(finished, System.Globalization.CultureInfo.InvariantCulture) - DateTime.Parse(started, System.Globalization.CultureInfo.InvariantCulture)).TotalSeconds,
        ["itemsProcessed"] = items, ["log"] = log,
    };

    /// <summary>A PATCH: the fields sent replace, nested objects are merged, a password is never stored with the object.</summary>
    private static void Merge(JsonObject target, JsonObject patch)
    {
        foreach (var (name, value) in patch)
        {
            if (name is "password" or "oauthClientSecret" or "settings")
            {
                continue;
            }

            if (value is JsonObject nested && target[name] is JsonObject existing)
            {
                Merge(existing, nested);
            }
            else if (value is JsonObject fresh)
            {
                var copy = new JsonObject();
                Merge(copy, fresh);
                target[name] = copy;
            }
            else
            {
                target[name] = value?.DeepClone();
            }
        }
    }

    private static JsonObject Without(JsonObject value, string field)
    {
        var copy = (JsonObject)value.DeepClone();
        copy.Remove(field);
        copy[field] = null;
        return copy;
    }

    private static int Limit(System.Collections.Specialized.NameValueCollection query) => int.TryParse(query["limit"], out var limit) ? Math.Clamp(limit, 1, 100) : 8;

    private static JsonObject Ref(long id, string? name) => new() { ["id"] = id, ["name"] = name };

    private static JsonObject? LocationRef(long? id) => id is { } known && Locations.FirstOrDefault(location => location.Id == known) is { Name: not null } location ? Ref(known, location.Name) : null;

    private static JsonObject? UserRef(long? id) => id is { } known && Users.FirstOrDefault(user => user.Id == known) is { Name: not null } user ? Ref(known, user.Name) : null;

    private static JsonObject? NameRef(string list, long? id)
    {
        if (id is not { } known)
        {
            return null;
        }

        var names = list switch
        {
            "correspondents" => new[] { "Stadtwerke", "Telefonica Nord" },
            "document-types" => ["Rechnung", "Vertrag"],
            "tags" => ["Finanzamt", "Privat"],
            _ => [],
        };
        return known >= 1 && known <= names.Length ? Ref(known, names[known - 1]) : null;
    }

    private static StringContent Content(JsonNode body) => new(body.ToJsonString(), Encoding.UTF8, "application/json");

    private static HttpResponseMessage Created(JsonNode body) => new(HttpStatusCode.Created) { Content = Content(body) };

    private static HttpResponseMessage Accepted(string message) => new(HttpStatusCode.Accepted) { Content = Content(new JsonObject { ["ok"] = true, ["message"] = message }) };
}
