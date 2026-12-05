using System.Text.Json;
using Microsoft.Data.Sqlite;
using ThixPaper.Core.Models;

namespace ThixPaper.Core.Infrastructure;

/// <summary>
/// The libraries of this computer (SQLite, thixpaper.db) with their state in the ThixCloud. Only the business layer
/// uses this class; the UI never sees a query.
///
/// Tables follow the relational rules of the project: PascalCase names, a 64-bit key "Id", the audit columns CreateDate/CreateUserId/UpdateDate/UpdateUserId
/// and UpdateState (0 deleted, 1 created, 2 updated). A deleted row stays as a tombstone (UpdateState 0) until the cloud has it. "SyncId" is the key in the
/// cloud (a GUID). Dates are Unix milliseconds (UTC). The password or device token of a library is kept protected (DPAPI / Keychain) and never leaves this computer.
/// </summary>
internal static class AppStore
{
    /// <summary>The one local user of a desktop installation (CreateUserId / UpdateUserId).</summary>
    public const long LocalUserId = 1;

    public const string LibraryTable = "Library";

    private const int SchemaVersion = 1;

    private static readonly Lock Gate = new();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static SqliteConnection? _connection;
    private static string? _openedPath;

    // ---- Libraries -------------------------------------------------------------------------------------------------

    public static List<Library> LoadLibraries()
    {
        lock (Gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = $"SELECT {LibraryColumns} FROM Library WHERE UpdateState <> 0 ORDER BY Name COLLATE NOCASE";
            using var reader = command.ExecuteReader();
            var libraries = new List<Library>();
            while (reader.Read())
            {
                libraries.Add(ReadLibrary(reader));
            }

            return libraries;
        }
    }

    public static Library? FindLibrary(Guid id, out bool isDeleted)
    {
        lock (Gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = $"SELECT {LibraryColumns}, UpdateState FROM Library WHERE SyncId = $id";
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                isDeleted = false;
                return null;
            }

            isDeleted = reader.GetInt32(reader.FieldCount - 1) == 0;
            return ReadLibrary(reader);
        }
    }

    /// <summary>Saves a library (new or changed). <paramref name="protectedSecret"/>: a new secret (null keeps the one it has).</summary>
    public static void SaveLibrary(Library library, string? protectedSecret, SyncState syncState = SyncState.Pending)
    {
        lock (Gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = """
                INSERT INTO Library (SyncId, Name, Kind, FolderPath, ShareAddress, UserName, ServerUrl, AccountName, HasSecret, ProtectedSecret,
                    PathTemplate, ClientUpdateDate, SyncState, CreateDate, CreateUserId, UpdateDate, UpdateUserId, UpdateState)
                VALUES ($id, $name, $kind, $folder, $share, $user, $server, $account, $hasSecret, COALESCE($secret, ''), $template, $client, $sync, $created,
                    $userId, $now, $userId, 1)
                ON CONFLICT (SyncId) DO UPDATE SET Name = $name, Kind = $kind, FolderPath = $folder, ShareAddress = $share, UserName = $user, ServerUrl = $server,
                    AccountName = $account, HasSecret = $hasSecret, ProtectedSecret = COALESCE($secret, ProtectedSecret),
                    PathTemplate = $template, ClientUpdateDate = $client, SyncState = $sync, UpdateDate = $now, UpdateUserId = $userId, UpdateState = 2
                """;
            command.Parameters.AddWithValue("$id", library.Id.ToString("D"));
            command.Parameters.AddWithValue("$name", library.Name);
            command.Parameters.AddWithValue("$kind", (int)library.Kind);
            command.Parameters.AddWithValue("$folder", library.FolderPath);
            command.Parameters.AddWithValue("$share", library.ShareAddress);
            command.Parameters.AddWithValue("$user", library.UserName);
            command.Parameters.AddWithValue("$server", library.ServerUrl);
            command.Parameters.AddWithValue("$account", library.AccountName);
            command.Parameters.AddWithValue("$hasSecret", library.HasSecret ? 1 : 0);
            command.Parameters.AddWithValue("$secret", (object?)protectedSecret ?? DBNull.Value);
            command.Parameters.AddWithValue("$template", library.PathTemplate);
            command.Parameters.AddWithValue("$client", ToMilliseconds(library.UpdateDate));
            command.Parameters.AddWithValue("$sync", (int)syncState);
            command.Parameters.AddWithValue("$created", ToMilliseconds(library.CreateDate));
            command.Parameters.AddWithValue("$userId", LocalUserId);
            command.Parameters.AddWithValue("$now", Now());
            command.ExecuteNonQuery();
        }
    }

    public static string ReadProtectedSecret(Guid id)
    {
        lock (Gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = "SELECT ProtectedSecret FROM Library WHERE SyncId = $id";
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            return command.ExecuteScalar() as string ?? "";
        }
    }

    public static void DeleteLibrary(Guid id, DateTimeOffset when, bool keepTombstone) =>
        MarkDeleted(LibraryTable, id, when, keepTombstone, "ProtectedSecret = '', HasSecret = 0");

    /// <summary>What has to go to the cloud: rows that changed here (SyncState Pending), tombstones included.</summary>
    public static List<PendingRow> Pending(int limit)
    {
        lock (Gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = """
                SELECT 'Library', SyncId, ClientUpdateDate, UpdateState FROM Library WHERE SyncState = 1
                LIMIT $limit
                """;
            command.Parameters.AddWithValue("$limit", limit);
            using var reader = command.ExecuteReader();
            var rows = new List<PendingRow>();
            while (reader.Read())
            {
                rows.Add(new PendingRow(reader.GetString(0), Guid.Parse(reader.GetString(1)), FromMilliseconds(reader.GetInt64(2)), reader.GetInt32(3) == 0));
            }

            return rows;
        }
    }

    /// <summary>Everything goes up again (a new connection to the cloud): every row becomes Pending.</summary>
    public static void MarkAllPending() => Execute(
        "UPDATE Library SET SyncState = 1 WHERE SyncState <> 2;");

    /// <summary>Without the cloud nobody needs the tombstones.</summary>
    public static void RemoveTombstones() => Execute(
        "DELETE FROM Library WHERE UpdateState = 0;");

    /// <summary>The time a row was last changed on a device (null: not there).</summary>
    public static DateTimeOffset? ClientUpdateDate(string table, Guid id)
    {
        lock (Gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = $"SELECT ClientUpdateDate FROM {CheckTable(table)} WHERE SyncId = $id";
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            return command.ExecuteScalar() is long value ? FromMilliseconds(value) : null;
        }
    }

    /// <summary>The cloud has the row as it was sent: synced (unless it changed again meanwhile); a tombstone goes.</summary>
    public static void SetSynced(string table, Guid id, DateTimeOffset sentUpdate)
    {
        lock (Gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = $"""
                DELETE FROM {CheckTable(table)} WHERE SyncId = $id AND UpdateState = 0 AND ClientUpdateDate <= $sent;
                UPDATE {table} SET SyncState = 0 WHERE SyncId = $id AND ClientUpdateDate <= $sent AND SyncState = 1;
                """;
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.Parameters.AddWithValue("$sent", ToMilliseconds(sentUpdate));
            command.ExecuteNonQuery();
        }
    }

    public static void SetSyncState(string table, Guid id, SyncState state)
    {
        lock (Gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = $"UPDATE {CheckTable(table)} SET SyncState = $state WHERE SyncId = $id";
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.Parameters.AddWithValue("$state", (int)state);
            command.ExecuteNonQuery();
        }
    }

    /// <summary>Closes the database (exit, tests).</summary>
    public static void Close()
    {
        lock (Gate)
        {
            _connection?.Dispose();
            _connection = null;
            _openedPath = null;
            SqliteConnection.ClearAllPools();
        }
    }

    // ---- Plumbing --------------------------------------------------------------------------------------------------

    private const string LibraryColumns =
        "SyncId, Name, Kind, FolderPath, ShareAddress, UserName, ServerUrl, AccountName, HasSecret, PathTemplate, CreateDate, ClientUpdateDate";

    private static SqliteConnection Connection
    {
        get
        {
            var path = AppPaths.DatabaseFile;
            if (_connection is not null && _openedPath == path)
            {
                return _connection;
            }

            _connection?.Dispose();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            _connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, DefaultTimeout = 30 }.ToString());
            _connection.Open();
            _openedPath = path;
            CreateSchema(_connection);
            return _connection;
        }
    }

    private static void CreateSchema(SqliteConnection connection)
    {
        const string sync = """
                ClientUpdateDate INTEGER NOT NULL,
                SyncState INTEGER NOT NULL DEFAULT 0,
                CreateDate INTEGER NOT NULL,
                CreateUserId INTEGER NOT NULL,
                UpdateDate INTEGER NOT NULL,
                UpdateUserId INTEGER NOT NULL,
                UpdateState INTEGER NOT NULL DEFAULT 1
            """;
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            PRAGMA journal_mode = WAL;
            PRAGMA busy_timeout = 10000;
            CREATE TABLE IF NOT EXISTS Library (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                SyncId TEXT NOT NULL UNIQUE,
                Name TEXT NOT NULL,
                Kind INTEGER NOT NULL,
                FolderPath TEXT NOT NULL DEFAULT '',
                ShareAddress TEXT NOT NULL DEFAULT '',
                UserName TEXT NOT NULL DEFAULT '',
                ServerUrl TEXT NOT NULL DEFAULT '',
                AccountName TEXT NOT NULL DEFAULT '',
                HasSecret INTEGER NOT NULL DEFAULT 0,
                ProtectedSecret TEXT NOT NULL DEFAULT '',
                PathTemplate TEXT NOT NULL DEFAULT '',
            {sync}
            );
            PRAGMA user_version = {SchemaVersion};
            """;
        command.ExecuteNonQuery();
    }

    private static void MarkDeleted(string table, Guid id, DateTimeOffset when, bool keepTombstone, string clear)
    {
        lock (Gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = keepTombstone
                ? $"UPDATE {CheckTable(table)} SET {clear}, ClientUpdateDate = $when, SyncState = 1, UpdateDate = $now, UpdateUserId = $user, UpdateState = 0 WHERE SyncId = $id"
                : $"DELETE FROM {CheckTable(table)} WHERE SyncId = $id";
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.Parameters.AddWithValue("$when", ToMilliseconds(when));
            command.Parameters.AddWithValue("$now", Now());
            command.Parameters.AddWithValue("$user", LocalUserId);
            command.ExecuteNonQuery();
        }
    }

    private static void Execute(string sql)
    {
        lock (Gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }
    }

    private static Library ReadLibrary(SqliteDataReader reader) => new()
    {
        Id = Guid.Parse(reader.GetString(0)),
        Name = reader.GetString(1),
        Kind = (LibraryKind)reader.GetInt32(2),
        FolderPath = reader.GetString(3),
        ShareAddress = reader.GetString(4),
        UserName = reader.GetString(5),
        ServerUrl = reader.GetString(6),
        AccountName = reader.GetString(7),
        HasSecret = reader.GetInt32(8) != 0,
        PathTemplate = reader.GetString(9) is { Length: > 0 } template ? template : Library.DefaultPathTemplate,
        CreateDate = FromMilliseconds(reader.GetInt64(10)),
        UpdateDate = FromMilliseconds(reader.GetInt64(11)),
    };

    private static T? Deserialize<T>(string json)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string CheckTable(string table) => table is LibraryTable
        ? table
        : throw new ArgumentException($"unknown table {table}", nameof(table));

    private static long Now() => AppClock.Now.ToUnixTimeMilliseconds();

    private static long ToMilliseconds(DateTimeOffset value) => value.ToUnixTimeMilliseconds();

    private static DateTimeOffset FromMilliseconds(long value) => DateTimeOffset.FromUnixTimeMilliseconds(value);
}
