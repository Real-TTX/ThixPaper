using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using ThixPaper.Core.Models;

namespace ThixPaper.Core.Infrastructure;

/// <summary>
/// The index of one library on this computer (<c>index.db</c> in the app data, never on the share): every document with its metadata and its recognised text
/// in a full-text index (SQLite FTS5, umlauts and accents folded). It is a cache – the files and their <c>.matpaper.json</c> are the truth; a lost index is
/// rebuilt by a scan (the text comes back from the library's shared cache). Only the business layer and the sources use it.
/// </summary>
internal sealed class DocumentIndex : IDisposable
{
    /// <summary>Raised when the shape of the index changes: an older index is dropped and the library read again.</summary>
    private const int SchemaVersion = 2;

    private const string Columns =
        "Id, Path, RemoteId, Size, FileModified, SidecarModified, ContentType, PageCount, ContentHash, AddedDate, Token, Title, DocumentDate, Correspondent, " +
        "DocumentType, Project, Tags, Reviewed, OriginalFileName, ArchiveSerialNumber, InvoiceNumber, NetAmount, TaxAmount, GrossAmount, Currency, DueDate, " +
        "IsEInvoice, HasText, Views, Remote";

    private readonly Lock _gate = new();
    private readonly SqliteConnection _connection;

    public DocumentIndex(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, DefaultTimeout = 30 }.ToString());
        _connection.Open();
        CreateSchema();
    }

    // ---- State -----------------------------------------------------------------------------------------------------

    public string? GetState(string key)
    {
        lock (_gate)
        {
            using var command = Command("SELECT Value FROM IndexState WHERE Key = $key");
            command.Parameters.AddWithValue("$key", key);
            return command.ExecuteScalar() as string;
        }
    }

    public void SetState(string key, string? value)
    {
        lock (_gate)
        {
            using var command = Command(value is null
                ? "DELETE FROM IndexState WHERE Key = $key"
                : "INSERT INTO IndexState (Key, Value) VALUES ($key, $value) ON CONFLICT (Key) DO UPDATE SET Value = $value");
            command.Parameters.AddWithValue("$key", key);
            if (value is not null)
            {
                command.Parameters.AddWithValue("$value", value);
            }

            command.ExecuteNonQuery();
        }
    }

    // ---- Read ------------------------------------------------------------------------------------------------------

    public DocumentRecord? Find(long id)
    {
        lock (_gate)
        {
            using var command = Command($"SELECT {Columns} FROM Document WHERE Id = $id");
            command.Parameters.AddWithValue("$id", id);
            return ReadOne(command);
        }
    }

    public DocumentRecord? FindByPath(string path)
    {
        lock (_gate)
        {
            using var command = Command($"SELECT {Columns} FROM Document WHERE Path = $path");
            command.Parameters.AddWithValue("$path", path);
            return ReadOne(command);
        }
    }

    public DocumentRecord? FindByRemoteId(string remoteId)
    {
        lock (_gate)
        {
            using var command = Command($"SELECT {Columns} FROM Document WHERE RemoteId = $remote AND RemoteId <> ''");
            command.Parameters.AddWithValue("$remote", remoteId);
            return ReadOne(command);
        }
    }

    public List<DocumentRecord> FindByHash(string contentHash)
    {
        lock (_gate)
        {
            using var command = Command($"SELECT {Columns} FROM Document WHERE ContentHash = $hash AND ContentHash <> ''");
            command.Parameters.AddWithValue("$hash", contentHash);
            return ReadAll(command);
        }
    }

    public List<DocumentRecord> FindMany(IEnumerable<long> ids)
    {
        var list = ids.Distinct().ToList();
        if (list.Count == 0)
        {
            return [];
        }

        lock (_gate)
        {
            using var command = Command($"SELECT {Columns} FROM Document WHERE Id IN ({string.Join(",", list)})");
            return ReadAll(command);
        }
    }

    /// <summary>Every document (for a scan: path → what the index knows).</summary>
    public List<DocumentRecord> All()
    {
        lock (_gate)
        {
            using var command = Command($"SELECT {Columns} FROM Document");
            return ReadAll(command);
        }
    }

    public int Count(DocumentScope scope)
    {
        lock (_gate)
        {
            var (where, _) = Where(new DocumentQuery { Scope = scope });
            using var command = Command($"SELECT COUNT(*) FROM Document d WHERE {where}");
            Bind(command, new DocumentQuery { Scope = scope });
            return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
    }

    /// <summary>One page of the documents a query asks for.</summary>
    public DocumentResults Query(DocumentQuery query)
    {
        lock (_gate)
        {
            var (where, _) = Where(query);
            using var count = Command($"SELECT COUNT(*) FROM Document d WHERE {where}");
            Bind(count, query);
            var total = Convert.ToInt32(count.ExecuteScalar(), CultureInfo.InvariantCulture);
            var pageSize = Math.Clamp(query.PageSize, 1, 1000);
            var page = Math.Clamp(query.Page, 1, Math.Max(1, (total + pageSize - 1) / pageSize));
            using var command = Command($"SELECT {Columns} FROM Document d WHERE {where} ORDER BY {OrderBy(query.Sort)} LIMIT $limit OFFSET $offset");
            Bind(command, query);
            command.Parameters.AddWithValue("$limit", pageSize);
            command.Parameters.AddWithValue("$offset", (page - 1) * pageSize);
            return new DocumentResults(ReadAll(command), total, page, pageSize);
        }
    }

    /// <summary>The ids of every document of a query (for "Alle auswählen", export).</summary>
    public List<long> QueryIds(DocumentQuery query)
    {
        lock (_gate)
        {
            var (where, _) = Where(query);
            using var command = Command($"SELECT Id FROM Document d WHERE {where} ORDER BY {OrderBy(query.Sort)}");
            Bind(command, query);
            using var reader = command.ExecuteReader();
            var ids = new List<long>();
            while (reader.Read())
            {
                ids.Add(reader.GetInt64(0));
            }

            return ids;
        }
    }

    /// <summary>The sums of the gross amounts of a query, one row per currency.</summary>
    public List<AmountTotal> Totals(DocumentQuery query)
    {
        lock (_gate)
        {
            var (where, _) = Where(query);
            using var command = Command($"""
                SELECT COALESCE(NULLIF(Currency, ''), 'EUR'), 1, GrossAmount FROM Document d
                WHERE {where} AND GrossAmount IS NOT NULL
                """);
            Bind(command, query);
            using var reader = command.ExecuteReader();
            var sums = new Dictionary<string, (int Count, decimal Gross)>();
            while (reader.Read())
            {
                var currency = reader.GetString(0);
                var gross = decimal.Parse(reader.GetString(2), CultureInfo.InvariantCulture);
                var (count, sum) = sums.GetValueOrDefault(currency);
                sums[currency] = (count + 1, sum + gross);
            }

            return [.. sums.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new AmountTotal(pair.Key, pair.Value.Count, pair.Value.Gross))];
        }
    }

    /// <summary>The names of a kind the documents use, with the number of documents.</summary>
    public Dictionary<string, int> NamesInUse(CatalogKind kind)
    {
        lock (_gate)
        {
            using var command = Command(kind switch
            {
                CatalogKind.Correspondent => "SELECT Correspondent, COUNT(*) FROM Document WHERE Correspondent <> '' GROUP BY Correspondent COLLATE NOCASE",
                CatalogKind.DocumentType => "SELECT DocumentType, COUNT(*) FROM Document WHERE DocumentType <> '' GROUP BY DocumentType COLLATE NOCASE",
                CatalogKind.Project => "SELECT Project, COUNT(*) FROM Document WHERE Project <> '' GROUP BY Project COLLATE NOCASE",
                _ => "SELECT Tag, COUNT(*) FROM DocumentTag GROUP BY Tag COLLATE NOCASE",
            });
            using var reader = command.ExecuteReader();
            var names = new Dictionary<string, int>(StringComparer.CurrentCultureIgnoreCase);
            while (reader.Read())
            {
                names[reader.GetString(0)] = reader.GetInt32(1);
            }

            return names;
        }
    }

    /// <summary>The documents that use a name (for a rename or a delete of a correspondent, type, tag, project).</summary>
    public List<DocumentRecord> WithName(CatalogKind kind, string name)
    {
        lock (_gate)
        {
            using var command = Command(kind switch
            {
                CatalogKind.Correspondent => $"SELECT {Columns} FROM Document WHERE Correspondent = $name COLLATE NOCASE",
                CatalogKind.DocumentType => $"SELECT {Columns} FROM Document WHERE DocumentType = $name COLLATE NOCASE",
                CatalogKind.Project => $"SELECT {Columns} FROM Document WHERE Project = $name COLLATE NOCASE",
                _ => $"SELECT {Columns} FROM Document WHERE Id IN (SELECT DocumentId FROM DocumentTag WHERE Tag = $name COLLATE NOCASE)",
            });
            command.Parameters.AddWithValue("$name", name);
            return ReadAll(command);
        }
    }

    /// <summary>The highest archive number a document has (0: none) – "Nächste freie Nummer" of a folder library.</summary>
    public long MaxArchiveNumber()
    {
        lock (_gate)
        {
            using var command = Command("SELECT COALESCE(MAX(ArchiveSerialNumber), 0) FROM Document");
            return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
    }

    public string GetText(long id)
    {
        lock (_gate)
        {
            using var command = Command("SELECT Body FROM DocumentText WHERE rowid = $id");
            command.Parameters.AddWithValue("$id", id);
            return command.ExecuteScalar() as string ?? "";
        }
    }

    /// <summary>Documents whose text has not been read yet (the background reader takes them one by one).</summary>
    public List<DocumentRecord> WithoutText(int limit)
    {
        lock (_gate)
        {
            using var command = Command($"SELECT {Columns} FROM Document WHERE HasText = 0 ORDER BY AddedDate DESC LIMIT $limit");
            command.Parameters.AddWithValue("$limit", limit);
            return ReadAll(command);
        }
    }

    // ---- Write -----------------------------------------------------------------------------------------------------

    /// <summary>
    /// Puts a document into the index (new or changed by its path) and returns its id. The text stays when the content did not change (same hash, or same
    /// size and time); else it is read again.
    /// </summary>
    public long Upsert(DocumentRecord document)
    {
        lock (_gate)
        {
            using var transaction = _connection.BeginTransaction();
            var existing = FindByPathLocked(document.Path, transaction);
            long id;
            if (existing is null)
            {
                using var insert = Command($"""
                    INSERT INTO Document (Path, RemoteId, Size, FileModified, SidecarModified, ContentType, PageCount, ContentHash, AddedDate, HasText, Views, Remote)
                    VALUES ($path, $remote, $size, $modified, 0, $type, $pages, $hash, $added, 0, $views, $facts);
                    SELECT last_insert_rowid();
                    """, transaction);
                insert.Parameters.AddWithValue("$views", (int)document.Views);
                insert.Parameters.AddWithValue("$facts", Facts(document.Remote));
                insert.Parameters.AddWithValue("$path", document.Path);
                insert.Parameters.AddWithValue("$remote", document.RemoteId);
                insert.Parameters.AddWithValue("$size", document.Size);
                insert.Parameters.AddWithValue("$modified", document.FileModified);
                insert.Parameters.AddWithValue("$type", document.ContentType);
                insert.Parameters.AddWithValue("$pages", document.PageCount);
                insert.Parameters.AddWithValue("$hash", document.ContentHash);
                insert.Parameters.AddWithValue("$added", document.AddedDate.ToUnixTimeMilliseconds());
                id = (long)insert.ExecuteScalar()!;
            }
            else
            {
                id = existing.Id;
                var sameContent = (document.ContentHash.Length > 0 && document.ContentHash == existing.ContentHash) ||
                                  (document.Size == existing.Size && document.FileModified == existing.FileModified);
                using var update = Command("""
                    UPDATE Document SET RemoteId = $remote, Size = $size, FileModified = $modified, ContentType = $type,
                        PageCount = CASE WHEN $same THEN MAX(PageCount, $pages) ELSE $pages END,
                        ContentHash = CASE WHEN $hash <> '' THEN $hash WHEN $same THEN ContentHash ELSE '' END,
                        HasText = CASE WHEN $same THEN HasText ELSE 0 END, Views = $views, Remote = $facts
                    WHERE Id = $id
                    """, transaction);
                update.Parameters.AddWithValue("$id", id);
                update.Parameters.AddWithValue("$views", (int)document.Views);
                update.Parameters.AddWithValue("$facts", Facts(document.Remote));
                update.Parameters.AddWithValue("$remote", document.RemoteId);
                update.Parameters.AddWithValue("$size", document.Size);
                update.Parameters.AddWithValue("$modified", document.FileModified);
                update.Parameters.AddWithValue("$type", document.ContentType);
                update.Parameters.AddWithValue("$pages", document.PageCount);
                update.Parameters.AddWithValue("$hash", document.ContentHash);
                update.Parameters.AddWithValue("$same", sameContent ? 1 : 0);
                update.ExecuteNonQuery();
            }

            WriteMetaLocked(id, document.Meta, document.SidecarModified, transaction);
            transaction.Commit();
            return id;
        }
    }

    /// <summary>The metadata of a document as its file says now.</summary>
    public void UpdateMeta(long id, DocumentMeta meta, long sidecarModified)
    {
        lock (_gate)
        {
            using var transaction = _connection.BeginTransaction();
            WriteMetaLocked(id, meta, sidecarModified, transaction);
            transaction.Commit();
        }
    }

    public void SetContentHash(long id, string contentHash)
    {
        lock (_gate)
        {
            using var command = Command("UPDATE Document SET ContentHash = $hash WHERE Id = $id");
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$hash", contentHash);
            command.ExecuteNonQuery();
        }
    }

    /// <summary>The recognised text of a document (and its number of pages).</summary>
    public void SetText(long id, string text, int pageCount)
    {
        lock (_gate)
        {
            using var transaction = _connection.BeginTransaction();
            using var update = Command("UPDATE Document SET HasText = 1, PageCount = CASE WHEN $pages > 0 THEN $pages ELSE PageCount END WHERE Id = $id", transaction);
            update.Parameters.AddWithValue("$id", id);
            update.Parameters.AddWithValue("$pages", pageCount);
            update.ExecuteNonQuery();
            using var body = Command("UPDATE DocumentText SET Body = $body WHERE rowid = $id", transaction);
            body.Parameters.AddWithValue("$id", id);
            body.Parameters.AddWithValue("$body", text);
            body.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    /// <summary>The text of a document is read again (its source has a newer one, e.g. MatPaper finished reading it).</summary>
    public void ForgetText(long id)
    {
        lock (_gate)
        {
            using var command = Command("UPDATE Document SET HasText = 0 WHERE Id = $id");
            command.Parameters.AddWithValue("$id", id);
            command.ExecuteNonQuery();
        }
    }

    /// <summary>A document moved (its id, text and metadata go with it). A row that is in the way at the new path goes.</summary>
    public void Move(long id, string newPath)
    {
        lock (_gate)
        {
            using var transaction = _connection.BeginTransaction();
            if (FindByPathLocked(newPath, transaction) is { } other && other.Id != id)
            {
                RemoveLocked(other.Id, transaction);
            }

            using var command = Command("UPDATE Document SET Path = $path WHERE Id = $id", transaction);
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$path", newPath);
            command.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    public void Remove(long id)
    {
        lock (_gate)
        {
            using var transaction = _connection.BeginTransaction();
            RemoveLocked(id, transaction);
            transaction.Commit();
        }
    }

    public void RemoveByPath(string path)
    {
        if (FindByPath(path) is { } document)
        {
            Remove(document.Id);
        }
    }

    /// <summary>Forgets everything (a MatPaper library read again from the start).</summary>
    public void Clear()
    {
        lock (_gate)
        {
            using var command = Command("DELETE FROM DocumentTag; DELETE FROM DocumentText; DELETE FROM Document;");
            command.ExecuteNonQuery();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _connection.Dispose();
        }
    }

    // ---- Plumbing --------------------------------------------------------------------------------------------------

    private void WriteMetaLocked(long id, DocumentMeta meta, long sidecarModified, SqliteTransaction transaction)
    {
        using (var command = Command("""
            UPDATE Document SET SidecarModified = $sidecar, Token = $token, Title = $title, DocumentDate = $date, Correspondent = $correspondent,
                DocumentType = $type, Project = $project, Tags = $tags, Reviewed = $reviewed, OriginalFileName = $original, ArchiveSerialNumber = $asn,
                InvoiceNumber = $invoice, NetAmount = $net, TaxAmount = $tax, GrossAmount = $gross, Currency = $currency, DueDate = $due, IsEInvoice = $einvoice
            WHERE Id = $id
            """, transaction))
        {
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$sidecar", sidecarModified);
            command.Parameters.AddWithValue("$token", meta.Token?.ToString("D") ?? "");
            command.Parameters.AddWithValue("$title", meta.Title);
            command.Parameters.AddWithValue("$date", (object?)meta.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? DBNull.Value);
            command.Parameters.AddWithValue("$correspondent", meta.Correspondent ?? "");
            command.Parameters.AddWithValue("$type", meta.DocumentType ?? "");
            command.Parameters.AddWithValue("$project", meta.Project ?? "");
            command.Parameters.AddWithValue("$tags", JsonSerializer.Serialize(meta.Tags));
            command.Parameters.AddWithValue("$reviewed", meta.Reviewed ? 1 : 0);
            command.Parameters.AddWithValue("$original", meta.OriginalFileName ?? "");
            command.Parameters.AddWithValue("$asn", (object?)meta.ArchiveSerialNumber ?? DBNull.Value);
            command.Parameters.AddWithValue("$invoice", meta.InvoiceNumber ?? "");
            command.Parameters.AddWithValue("$net", Money(meta.NetAmount));
            command.Parameters.AddWithValue("$tax", Money(meta.TaxAmount));
            command.Parameters.AddWithValue("$gross", Money(meta.GrossAmount));
            command.Parameters.AddWithValue("$currency", meta.Currency ?? "");
            command.Parameters.AddWithValue("$due", (object?)meta.DueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? DBNull.Value);
            command.Parameters.AddWithValue("$einvoice", meta.IsEInvoice ? 1 : 0);
            command.ExecuteNonQuery();
        }

        using (var tags = Command("DELETE FROM DocumentTag WHERE DocumentId = $id", transaction))
        {
            tags.Parameters.AddWithValue("$id", id);
            tags.ExecuteNonQuery();
        }

        foreach (var tag in meta.Tags.Distinct(StringComparer.CurrentCultureIgnoreCase))
        {
            using var insert = Command("INSERT INTO DocumentTag (DocumentId, Tag) VALUES ($id, $tag)", transaction);
            insert.Parameters.AddWithValue("$id", id);
            insert.Parameters.AddWithValue("$tag", tag);
            insert.ExecuteNonQuery();
        }

        // the full-text row: the names are searched too (a virtual table knows no upsert)
        var title = meta.Title + " " + meta.OriginalFileName + " " + meta.InvoiceNumber + " " + meta.ArchiveSerialNumber;
        var names = string.Join(" ", new[] { meta.Correspondent, meta.DocumentType, meta.Project }.Concat(meta.Tags).Where(name => !string.IsNullOrEmpty(name)));
        using var update = Command("UPDATE DocumentText SET Title = $title, Names = $names WHERE rowid = $id", transaction);
        update.Parameters.AddWithValue("$id", id);
        update.Parameters.AddWithValue("$title", title);
        update.Parameters.AddWithValue("$names", names);
        if (update.ExecuteNonQuery() == 0)
        {
            using var insert = Command("INSERT INTO DocumentText (rowid, Title, Names, Body) VALUES ($id, $title, $names, '')", transaction);
            insert.Parameters.AddWithValue("$id", id);
            insert.Parameters.AddWithValue("$title", title);
            insert.Parameters.AddWithValue("$names", names);
            insert.ExecuteNonQuery();
        }
    }

    private static string Facts(RemoteFacts? facts) => facts is null ? "" : JsonSerializer.Serialize(facts);

    private static RemoteFacts? Facts(SqliteDataReader reader, int column)
    {
        if (reader.GetString(column) is not { Length: > 0 } json)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<RemoteFacts>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static object Money(decimal? value) => value is { } amount ? Math.Round(amount, 2).ToString(CultureInfo.InvariantCulture) : DBNull.Value;

    private DocumentRecord? FindByPathLocked(string path, SqliteTransaction transaction)
    {
        using var command = Command($"SELECT {Columns} FROM Document WHERE Path = $path", transaction);
        command.Parameters.AddWithValue("$path", path);
        return ReadOne(command);
    }

    private void RemoveLocked(long id, SqliteTransaction transaction)
    {
        using var command = Command("DELETE FROM DocumentTag WHERE DocumentId = $id; DELETE FROM DocumentText WHERE rowid = $id; DELETE FROM Document WHERE Id = $id;", transaction);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    /// <summary>In the document list: a folder library's every document, MatPaper's list (not the ignored ones, not a found file only its inbox shows).</summary>
    private const string InList = "(d.Views = 0 OR (d.Views & 1) <> 0)";

    private static (string Where, bool UsesText) Where(DocumentQuery query)
    {
        // MatPaper's lists (Views): the document list, the inbox and the ignored ones of its browser; 0 – a folder library – follows Reviewed alone
        var parts = new List<string>();
        switch (query.Scope)
        {
            case DocumentScope.Inbox:
                parts.Add("d.Reviewed = 0 AND (d.Views = 0 OR (d.Views & 2) <> 0)");
                break;
            case DocumentScope.Ignored:
                parts.Add("(d.Views & 4) <> 0");
                break;
            case DocumentScope.Recent:
                parts.Add(InList);
                parts.Add("d.AddedDate >= $recent");
                break;
            case DocumentScope.WithAmount:
                parts.Add(InList);
                parts.Add("d.GrossAmount IS NOT NULL");
                break;
            default:
                parts.Add(InList);
                break;
        }

        var filter = query.Filter;
        if (filter.Correspondent is not null)
        {
            parts.Add("d.Correspondent = $correspondent COLLATE NOCASE");
        }

        if (filter.DocumentType is not null)
        {
            parts.Add("d.DocumentType = $documentType COLLATE NOCASE");
        }

        if (filter.Project is not null)
        {
            parts.Add("d.Project = $project COLLATE NOCASE");
        }

        for (var index = 0; index < filter.Tags.Count; index++)
        {
            parts.Add($"d.Id IN (SELECT DocumentId FROM DocumentTag WHERE Tag = $tag{index} COLLATE NOCASE)");
        }

        if (filter.From is not null)
        {
            parts.Add("COALESCE(d.DocumentDate, strftime('%Y-%m-%d', d.AddedDate / 1000, 'unixepoch', 'localtime')) >= $from");
        }

        if (filter.To is not null)
        {
            parts.Add("COALESCE(d.DocumentDate, strftime('%Y-%m-%d', d.AddedDate / 1000, 'unixepoch', 'localtime')) <= $to");
        }

        var usesText = MatchExpression(filter.Text) is not null;
        if (usesText)
        {
            parts.Add("d.Id IN (SELECT rowid FROM DocumentText WHERE DocumentText MATCH $match)");
        }

        return (string.Join(" AND ", parts), usesText);
    }

    private static void Bind(SqliteCommand command, DocumentQuery query)
    {
        var filter = query.Filter;
        if (query.Scope == DocumentScope.Recent)
        {
            command.Parameters.AddWithValue("$recent", AppClock.Now.AddDays(-30).ToUnixTimeMilliseconds());
        }

        if (filter.Correspondent is not null)
        {
            command.Parameters.AddWithValue("$correspondent", filter.Correspondent);
        }

        if (filter.DocumentType is not null)
        {
            command.Parameters.AddWithValue("$documentType", filter.DocumentType);
        }

        if (filter.Project is not null)
        {
            command.Parameters.AddWithValue("$project", filter.Project);
        }

        for (var index = 0; index < filter.Tags.Count; index++)
        {
            command.Parameters.AddWithValue($"$tag{index}", filter.Tags[index]);
        }

        if (filter.From is { } from)
        {
            command.Parameters.AddWithValue("$from", from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        if (filter.To is { } to)
        {
            command.Parameters.AddWithValue("$to", to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        if (MatchExpression(filter.Text) is { } match)
        {
            command.Parameters.AddWithValue("$match", match);
        }
    }

    /// <summary>The words of a search as an FTS5 query: every word must be there, as a word or the start of one (<c>strom</c> finds "Stromabrechnung").</summary>
    internal static string? MatchExpression(string text)
    {
        var words = new List<string>();
        var current = new StringBuilder();
        foreach (var ch in text + " ")
        {
            if (char.IsLetterOrDigit(ch))
            {
                current.Append(ch);
            }
            else if (current.Length > 0)
            {
                words.Add(current.ToString());
                current.Clear();
            }
        }

        return words.Count == 0 ? null : string.Join(" AND ", words.Select(word => $"\"{word}\"*"));
    }

    private static string OrderBy(DocumentSort sort) => sort switch
    {
        DocumentSort.Newest => "COALESCE(d.DocumentDate, strftime('%Y-%m-%d', d.AddedDate / 1000, 'unixepoch', 'localtime')) DESC, d.Id DESC",
        DocumentSort.Oldest => "COALESCE(d.DocumentDate, strftime('%Y-%m-%d', d.AddedDate / 1000, 'unixepoch', 'localtime')) ASC, d.Id ASC",
        DocumentSort.Title => "CASE WHEN d.Title = '' THEN d.Path ELSE d.Title END COLLATE NOCASE, d.Id",
        DocumentSort.Correspondent => "d.Correspondent = '', d.Correspondent COLLATE NOCASE, d.DocumentDate DESC, d.Id DESC",
        DocumentSort.Amount => "d.GrossAmount IS NULL, CAST(d.GrossAmount AS REAL) DESC, d.Id DESC",
        _ => "d.AddedDate DESC, d.Id DESC",
    };

    private SqliteCommand Command(string sql, SqliteTransaction? transaction = null)
    {
        var command = _connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        return command;
    }

    private static DocumentRecord? ReadOne(SqliteCommand command)
    {
        using var reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    private static List<DocumentRecord> ReadAll(SqliteCommand command)
    {
        using var reader = command.ExecuteReader();
        var list = new List<DocumentRecord>();
        while (reader.Read())
        {
            list.Add(Read(reader));
        }

        return list;
    }

    private static DocumentRecord Read(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt64(0),
        Path = reader.GetString(1),
        RemoteId = reader.GetString(2),
        Size = reader.GetInt64(3),
        FileModified = reader.GetInt64(4),
        SidecarModified = reader.GetInt64(5),
        ContentType = reader.GetString(6),
        PageCount = reader.GetInt32(7),
        ContentHash = reader.GetString(8),
        AddedDate = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(9)),
        HasText = reader.GetInt32(27) != 0,
        Views = (DocumentViews)reader.GetInt32(28),
        Remote = Facts(reader, 29),
        Meta = new DocumentMeta
        {
            Token = Guid.TryParse(reader.GetString(10), out var token) ? token : null,
            Title = reader.GetString(11),
            Date = Day(reader, 12),
            Correspondent = Name(reader, 13),
            DocumentType = Name(reader, 14),
            Project = Name(reader, 15),
            Tags = JsonSerializer.Deserialize<List<string>>(reader.GetString(16)) ?? [],
            Reviewed = reader.GetInt32(17) != 0,
            OriginalFileName = Name(reader, 18),
            ArchiveSerialNumber = reader.IsDBNull(19) ? null : reader.GetInt64(19),
            InvoiceNumber = Name(reader, 20),
            NetAmount = Amount(reader, 21),
            TaxAmount = Amount(reader, 22),
            GrossAmount = Amount(reader, 23),
            Currency = Name(reader, 24),
            DueDate = Day(reader, 25),
            IsEInvoice = reader.GetInt32(26) != 0,
        },
    };

    private static string? Name(SqliteDataReader reader, int column) => reader.GetString(column) is { Length: > 0 } text ? text : null;

    private static decimal? Amount(SqliteDataReader reader, int column) =>
        reader.IsDBNull(column) ? null : decimal.Parse(reader.GetString(column), CultureInfo.InvariantCulture);

    private static DateOnly? Day(SqliteDataReader reader, int column) =>
        reader.IsDBNull(column) ? null : DateOnly.ParseExact(reader.GetString(column), "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private void CreateSchema()
    {
        using (var version = Command("PRAGMA user_version"))
        {
            var current = Convert.ToInt32(version.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (current == 1)
            {
                // version 2 knows MatPaper's lists and facts: two columns more, the rest (and the texts read) stays
                using var migrate = Command("ALTER TABLE Document ADD COLUMN Views INTEGER NOT NULL DEFAULT 0; ALTER TABLE Document ADD COLUMN Remote TEXT NOT NULL DEFAULT '';");
                migrate.ExecuteNonQuery();
            }
            else if (current != 0 && current != SchemaVersion)
            {
                using var drop = Command("DROP TABLE IF EXISTS DocumentTag; DROP TABLE IF EXISTS DocumentText; DROP TABLE IF EXISTS Document; DROP TABLE IF EXISTS IndexState;");
                drop.ExecuteNonQuery();
            }
        }

        using var command = Command($"""
            PRAGMA journal_mode = WAL;
            PRAGMA busy_timeout = 10000;
            CREATE TABLE IF NOT EXISTS Document (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Path TEXT NOT NULL UNIQUE,
                RemoteId TEXT NOT NULL DEFAULT '',
                Size INTEGER NOT NULL DEFAULT 0,
                FileModified INTEGER NOT NULL DEFAULT 0,
                SidecarModified INTEGER NOT NULL DEFAULT 0,
                ContentType TEXT NOT NULL DEFAULT '',
                PageCount INTEGER NOT NULL DEFAULT 0,
                ContentHash TEXT NOT NULL DEFAULT '',
                AddedDate INTEGER NOT NULL,
                Token TEXT NOT NULL DEFAULT '',
                Title TEXT NOT NULL DEFAULT '',
                DocumentDate TEXT NULL,
                Correspondent TEXT NOT NULL DEFAULT '',
                DocumentType TEXT NOT NULL DEFAULT '',
                Project TEXT NOT NULL DEFAULT '',
                Tags TEXT NOT NULL DEFAULT '[]',
                Reviewed INTEGER NOT NULL DEFAULT 0,
                OriginalFileName TEXT NOT NULL DEFAULT '',
                ArchiveSerialNumber INTEGER NULL,
                InvoiceNumber TEXT NOT NULL DEFAULT '',
                NetAmount TEXT NULL,
                TaxAmount TEXT NULL,
                GrossAmount TEXT NULL,
                Currency TEXT NOT NULL DEFAULT '',
                DueDate TEXT NULL,
                IsEInvoice INTEGER NOT NULL DEFAULT 0,
                HasText INTEGER NOT NULL DEFAULT 0,
                Views INTEGER NOT NULL DEFAULT 0,
                Remote TEXT NOT NULL DEFAULT ''
            );
            CREATE INDEX IF NOT EXISTS IX_Document_RemoteId ON Document (RemoteId);
            CREATE INDEX IF NOT EXISTS IX_Document_ContentHash ON Document (ContentHash);
            CREATE INDEX IF NOT EXISTS IX_Document_AddedDate ON Document (AddedDate);
            CREATE TABLE IF NOT EXISTS DocumentTag (
                DocumentId INTEGER NOT NULL,
                Tag TEXT NOT NULL,
                PRIMARY KEY (DocumentId, Tag)
            );
            CREATE INDEX IF NOT EXISTS IX_DocumentTag_Tag ON DocumentTag (Tag COLLATE NOCASE);
            CREATE VIRTUAL TABLE IF NOT EXISTS DocumentText USING fts5 (Title, Names, Body, tokenize = 'unicode61 remove_diacritics 2');
            CREATE TABLE IF NOT EXISTS IndexState (
                Key TEXT PRIMARY KEY,
                Value TEXT NOT NULL
            );
            PRAGMA user_version = {SchemaVersion};
            """);
        command.ExecuteNonQuery();
    }
}
