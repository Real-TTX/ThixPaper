namespace ThixPaper.Core.Models;

// MatPaper's imports, exports and connections (docs/API.md of MatPaper, "Import, export and connections (administrators)"): instance-wide, for
// administrators only. The records read MatPaper's answers as they are; the same records go back as the body of a POST or PATCH (refs give their ids,
// Password and ClientSecret are only ever written, never read).

/// <summary>An entry another one points to (<c>{"id": 4, "name": "Postfach Anna"}</c>).</summary>
public sealed record MatPaperRef(long Id, string Name = "");

/// <summary>What <c>GET /me</c> says about managing tasks: an administrator with the feature <c>tasks</c>, a key that may write.</summary>
public sealed record MatPaperTaskAccess(bool IsMatPaper, bool IsAdmin, bool HasTasks, bool CanWrite, string AccountName)
{
    public static readonly MatPaperTaskAccess None = new(false, false, false, false, "");

    /// <summary>The section "In MatPaper" may show the tasks.</summary>
    public bool CanManage => IsMatPaper && IsAdmin && HasTasks;
}

/// <summary>The latest run of a task in its list entry.</summary>
public sealed record MatPaperRunInfo
{
    public long Id { get; init; }

    /// <summary><c>running</c>, <c>success</c>, <c>failed</c>, <c>cancelled</c>.</summary>
    public string State { get; init; } = "";

    public DateTimeOffset StartedAt { get; init; }

    public DateTimeOffset? FinishedAt { get; init; }

    public int ItemsProcessed { get; init; }
}

/// <summary>The source of a rule that watches a folder of the server.</summary>
public sealed record MatPaperFilesystemSource
{
    public string SourcePath { get; init; } = "";

    public string Pattern { get; init; } = "*";

    public bool Recursive { get; init; }

    /// <summary><c>none</c>, <c>delete</c>, <c>move</c>.</summary>
    public string PostAction { get; init; } = "none";

    public string? MoveToPath { get; init; }
}

/// <summary>The source of an IMAP or POP3 rule: a saved connection or its own server, the filters and what happens to a mail afterwards.</summary>
public sealed record MatPaperMailSource
{
    public MatPaperRef? Connection { get; init; }

    public string? Host { get; init; }

    public int Port { get; init; } = 993;

    public bool UseSsl { get; init; } = true;

    public string? Username { get; init; }

    public bool HasPassword { get; init; }

    /// <summary>Written only (a new password; null or empty keeps the stored one).</summary>
    public string? Password { get; init; }

    public string? Folder { get; init; } = "INBOX";

    public bool OnlyUnread { get; init; }

    public string? FromFilter { get; init; }

    public string? ToFilter { get; init; }

    public string? SubjectFilter { get; init; }

    public string? SenderRegex { get; init; }

    public string? SubjectRegex { get; init; }

    /// <summary><c>auto</c>, <c>server</c>, <c>local</c>.</summary>
    public string FilterWhere { get; init; } = "server";

    public string? AttachmentExtensions { get; init; } = ".pdf";

    public bool ImportBodyAsPdf { get; init; }

    public bool MarkSeen { get; init; } = true;

    public bool Flag { get; init; }

    /// <summary><c>none</c>, <c>move</c>, <c>delete</c>.</summary>
    public string PostAction { get; init; } = "none";

    public string? MoveToFolder { get; init; }
}

/// <summary>The source of a rule on a network share.</summary>
public sealed record MatPaperSmbSource
{
    public MatPaperRef? Connection { get; init; }

    public string? Host { get; init; }

    public string? Share { get; init; }

    public string? Path { get; init; }

    public string? Domain { get; init; }

    public string? Username { get; init; }

    public bool HasPassword { get; init; }

    /// <summary>Written only.</summary>
    public string? Password { get; init; }

    public string Pattern { get; init; } = "*";

    public bool Recursive { get; init; }

    public string PostAction { get; init; } = "none";

    public string? MoveToPath { get; init; }
}

/// <summary>An import rule of MatPaper (<c>/tasks/imports</c>): where documents come from and what they get.</summary>
public sealed record MatPaperImportRule
{
    public long Id { get; init; }

    public string Name { get; init; } = "";

    /// <summary><c>filesystem</c>, <c>imap</c>, <c>pop3</c>, <c>smb</c>.</summary>
    public string Type { get; init; } = "filesystem";

    public bool Enabled { get; init; } = true;

    /// <summary>Five cron fields in the time zone of the instance; empty: only on demand.</summary>
    public string? Cron { get; init; }

    public MatPaperRef? Group { get; init; }

    public int Priority { get; init; }

    public bool Busy { get; init; }

    public MatPaperRunInfo? LastRun { get; init; }

    public DateTimeOffset? NextRun { get; init; }

    public bool HasSyncState { get; init; }

    public int DocumentCount { get; init; }

    public MatPaperRef? StorageLocation { get; init; }

    public MatPaperRef? Correspondent { get; init; }

    public MatPaperRef? DocumentType { get; init; }

    public MatPaperRef? Project { get; init; }

    public List<MatPaperRef> Tags { get; init; } = [];

    public MatPaperRef? Owner { get; init; }

    public bool SkipInbox { get; init; }

    public bool IsCommon { get; init; }

    /// <summary><c>all</c>, <c>days</c>, <c>date</c>.</summary>
    public string LookbackMode { get; init; } = "all";

    public int LookbackDays { get; init; } = 30;

    public DateOnly? LookbackDate { get; init; }

    public int MaxPerRun { get; init; }

    public MatPaperFilesystemSource? Filesystem { get; init; }

    public MatPaperMailSource? Mail { get; init; }

    public MatPaperSmbSource? Smb { get; init; }
}

/// <summary>A rule as its group lists it.</summary>
public sealed record MatPaperGroupRule
{
    public long Id { get; init; }

    public string Name { get; init; } = "";

    public string Type { get; init; } = "";

    public bool Enabled { get; init; }

    public int Priority { get; init; }

    public MatPaperRunInfo? LastRun { get; init; }
}

/// <summary>The source a group fixes for all its rules (<c>path</c>: the folder, the folder of the share or the mailbox folder).</summary>
public sealed record MatPaperGroupSource
{
    public string Type { get; init; } = "imap";

    public MatPaperRef? Connection { get; init; }

    public string? Share { get; init; }

    public string? Path { get; init; }
}

/// <summary>An import group: rules that share a target and a schedule and run in order.</summary>
public sealed record MatPaperImportGroup
{
    public long Id { get; init; }

    public string Name { get; init; } = "";

    public bool Enabled { get; init; } = true;

    public string? Cron { get; init; }

    public bool Busy { get; init; }

    public MatPaperRunInfo? LastRun { get; init; }

    public DateTimeOffset? NextRun { get; init; }

    public MatPaperGroupSource? Source { get; init; }

    public MatPaperRef? StorageLocation { get; init; }

    public MatPaperRef? Owner { get; init; }

    public bool IsCommon { get; init; }

    public bool SkipInbox { get; init; }

    public MatPaperRef? Project { get; init; }

    public List<MatPaperRef> Tags { get; init; } = [];

    public List<MatPaperGroupRule> Rules { get; init; } = [];
}

/// <summary>A backup of MatPaper (its configuration, optionally the documents) into a folder of the server.</summary>
public sealed record MatPaperBackupSettings
{
    public string TargetPath { get; init; } = "";

    public bool IncludeConfig { get; init; } = true;

    public bool IncludeDocuments { get; init; }

    public int Retention { get; init; } = 7;
}

/// <summary>An export of documents (filters combined) into a storage location by a template.</summary>
public sealed record MatPaperExportSettings
{
    public List<MatPaperRef> Tags { get; init; } = [];

    public MatPaperRef? Correspondent { get; init; }

    public MatPaperRef? DocumentType { get; init; }

    public MatPaperRef? Project { get; init; }

    public MatPaperRef? Owner { get; init; }

    public MatPaperRef? SourceLocation { get; init; }

    public string? SourceFolder { get; init; }

    public MatPaperRef? TargetLocation { get; init; }

    public string? PathTemplate { get; init; }
}

/// <summary>An export task of MatPaper (<c>backup</c> or <c>export</c>).</summary>
public sealed record MatPaperExportTask
{
    public long Id { get; init; }

    public string Name { get; init; } = "";

    public string Type { get; init; } = "export";

    public bool Enabled { get; init; } = true;

    public string? Cron { get; init; }

    public bool Busy { get; init; }

    public MatPaperRunInfo? LastRun { get; init; }

    public DateTimeOffset? NextRun { get; init; }

    public MatPaperBackupSettings? Backup { get; init; }

    public MatPaperExportSettings? Export { get; init; }
}

/// <summary>A run of the task history (System → Task history).</summary>
public sealed record MatPaperTaskRun
{
    public long Id { get; init; }

    /// <summary><c>import</c>, <c>importgroup</c>, <c>export</c>, <c>scan</c>, <c>align</c>.</summary>
    public string Kind { get; init; } = "";

    public long TaskId { get; init; }

    public string TaskName { get; init; } = "";

    public string State { get; init; } = "";

    public DateTimeOffset StartedAt { get; init; }

    public DateTimeOffset? FinishedAt { get; init; }

    public double? DurationSeconds { get; init; }

    public int ItemsProcessed { get; init; }

    /// <summary>Only in <c>GET /runs/{id}</c>.</summary>
    public string? Log { get; init; }
}

public sealed record MatPaperRunPage(List<MatPaperTaskRun> Items, int Total, int Page, int PageSize);

/// <summary>A connection of MatPaper (SMB, IMAP, POP3, Google Drive, OneDrive); secrets are only written.</summary>
public sealed record MatPaperConnection
{
    public long Id { get; init; }

    public string Name { get; init; } = "";

    /// <summary><c>smb</c>, <c>imap</c>, <c>pop3</c>, <c>googledrive</c>, <c>onedrive</c>.</summary>
    public string Kind { get; init; } = "imap";

    /// <summary><c>password</c> or <c>oauth2</c>.</summary>
    public string AuthMode { get; init; } = "password";

    /// <summary><c>none</c>, <c>google</c>, <c>microsoft</c>.</summary>
    public string Provider { get; init; } = "none";

    public string? Username { get; init; }

    public string? Domain { get; init; }

    public string? Host { get; init; }

    public int? Port { get; init; }

    public bool? UseSsl { get; init; }

    public string? Share { get; init; }

    public string? Path { get; init; }

    public string? RootFolderId { get; init; }

    public string? DriveId { get; init; }

    public string? RootItemId { get; init; }

    public bool HasPassword { get; init; }

    public string? OauthClientId { get; init; }

    public bool HasClientSecret { get; init; }

    public bool IsOAuthConnected { get; init; }

    public DateTimeOffset? OauthConnectedAt { get; init; }

    /// <summary>OAuth: where an administrator connects the account in the browser.</summary>
    public string? ConnectUrl { get; init; }

    public string? RedirectUri { get; init; }

    /// <summary>Written only.</summary>
    public string? Password { get; init; }

    /// <summary>Written only.</summary>
    public string? OauthClientSecret { get; init; }
}

public sealed record MatPaperTaskStorageLocation(long Id, string Name, string Kind, bool IsDefault, bool Busy);

/// <summary>The answer of a connection test.</summary>
public sealed record MatPaperTestResult(bool Ok, string Message);

public sealed record MatPaperBrowseEntry(string Path, string Name, int? Count, bool HasChildren);

/// <summary>The answer of a picker (mail folders, shares, folders).</summary>
public sealed record MatPaperBrowseResult(bool Ok, string? Error, List<MatPaperBrowseEntry> Entries);

public sealed record MatPaperPreviewItem(string Title, string? Detail, DateTimeOffset? Date, string? Extra);

/// <summary>The dry run: what a rule would pick up now among the newest <see cref="Scanned"/> items.</summary>
public sealed record MatPaperPreview(bool Ok, string? Error, int Total, int Scanned, bool Truncated, List<MatPaperPreviewItem> Items);

public sealed record MatPaperImportedDocument(long Id, string Title, DateTimeOffset Added);

public sealed record MatPaperImportedDocuments(int Total, List<MatPaperImportedDocument> Items);

/// <summary>The names the forms choose from (with their ids): correspondents, types, projects, tags, storage locations, users, connections, groups.</summary>
public sealed record MatPaperTaskChoices
{
    public IReadOnlyList<MatPaperRef> Correspondents { get; init; } = [];

    public IReadOnlyList<MatPaperRef> DocumentTypes { get; init; } = [];

    public IReadOnlyList<MatPaperRef> Projects { get; init; } = [];

    public IReadOnlyList<MatPaperRef> Tags { get; init; } = [];

    public IReadOnlyList<MatPaperTaskStorageLocation> StorageLocations { get; init; } = [];

    public IReadOnlyList<MatPaperRef> Users { get; init; } = [];

    public IReadOnlyList<MatPaperConnection> Connections { get; init; } = [];

    public IReadOnlyList<MatPaperImportGroup> Groups { get; init; } = [];
}
