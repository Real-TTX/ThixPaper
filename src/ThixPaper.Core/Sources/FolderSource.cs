using System.Globalization;
using System.Text.Json;
using ThixPaper.Core.Files;
using ThixPaper.Core.Infrastructure;
using ThixPaper.Core.Models;
using ThixPaper.Core.Platform;

namespace ThixPaper.Core.Sources;

/// <summary>
/// A library in a folder: of this computer, a drive, or a NAS share (connected with its own sign-in, or mounted already). The documents are plain files in
/// folders with readable names, their metadata in <c>.matpaper.json</c> beside them; catalog, saved searches, journals, the shared cache and the trash in
/// <c>.thixpaper/</c> (docs/FORMAT.md). Several computers open the same folder: each writes only its own journal and the metadata of what it changed.
/// </summary>
internal sealed class FolderSource(Library library, Guid deviceId, string deviceName, bool shareCache, string? password) : IDocumentSource
{
    private const string JournalOffsetsKey = "journal-offsets";
    private const string TrashStampFormat = "yyyy-MM-dd HHmmss";

    private string? _root;
    private HashSet<string>? _blocked;
    private long _blockedStamp;

    public Library Library { get; } = library;

    public string? Root => _root;

    public bool CanWrite { get; private set; }

    public bool CanChangeFiling => true;

    public bool HasTrash => true;

    public bool CanDelete => true;

    public Task<byte[]?> GetLibraryThumbnailAsync(DocumentRecord document, CancellationToken cancellationToken) => Task.FromResult<byte[]?>(null);

    public bool CanEditCatalog => CanWrite;

    public string CacheDirectory => shareCache && CanWrite && _root is not null
        ? LibraryLayout.CacheDirectory(_root)
        : Path.Combine(AppPaths.LibraryDirectory(Library.Id), "cache");

    private string RootOrThrow => _root ?? throw new InvalidOperationException("the library is not open");

    public async Task OpenAsync(CancellationToken cancellationToken)
    {
        if (Library.Kind == LibraryKind.NetworkShare)
        {
            var address = NetworkShares.Parse(Library.ShareAddress)
                ?? throw new StorageException(StorageErrorKind.Unreachable, $"„{Library.ShareAddress}“ ist keine Adresse einer Freigabe.");
            _root = await NetworkShares.ConnectAsync(address, Library.UserName, password, Library.Id, cancellationToken);
        }
        else
        {
            _root = Library.FolderPath;
        }

        if (!Directory.Exists(_root))
        {
            throw new StorageException(StorageErrorKind.Unreachable, $"Der Ordner „{_root}“ ist nicht erreichbar.");
        }

        // a library of a newer ThixPaper (a newer format) is only read: this one does not know what the newer one writes
        if (LibraryFiles.ReadManifest(_root) is { FormatVersion: > LibraryLayout.FormatVersion } newer)
        {
            CanWrite = false;
            Log.Warning($"Library {Library.Id}: format {newer.FormatVersion} of a newer ThixPaper, read only");
            return;
        }

        try
        {
            if (LibraryFiles.ReadManifest(_root) is null)
            {
                LibraryFiles.WriteManifest(_root, new LibraryManifest
                {
                    Id = Library.Id,
                    Name = Library.Name,
                    CreateDate = AppClock.Now,
                    CreatedBy = $"{AppInfo.ProductName} {AppInfo.Version}",
                });
            }

            if (!File.Exists(LibraryLayout.CatalogFile(_root)))
            {
                // MatPaper's document types, so a new library can sort at once
                var catalog = new LibraryCatalog();
                catalog.DocumentTypes.AddRange(Documents.DocumentAnalyzer.DefaultTypes.Select(name => new CatalogFileEntry { Name = name }));
                LibraryFiles.WriteCatalog(_root, catalog);
            }

            Directory.CreateDirectory(LibraryLayout.JournalDirectory(_root));
            Directory.CreateDirectory(LibraryLayout.ToLocal(_root, LibraryLayout.InboxFolder));
            CanWrite = true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            CanWrite = false;
            Log.Warning($"Library {Library.Id}: read only ({ex.GetType().Name})");
        }
    }

    // ---- Scan ------------------------------------------------------------------------------------------------------

    public Task<ScanResult> ScanAsync(DocumentIndex index, IProgress<WorkProgress>? progress, CancellationToken cancellationToken) =>
        Task.Run(() => Scan(index, progress, cancellationToken), cancellationToken);

    private ScanResult Scan(DocumentIndex index, IProgress<WorkProgress>? progress, CancellationToken cancellationToken)
    {
        var root = RootOrThrow;
        if (!Directory.Exists(root))
        {
            throw new StorageException(StorageErrorKind.Unreachable, $"Der Ordner „{root}“ ist nicht erreichbar.");
        }

        var known = index.All().ToDictionary(document => document.Path, StringComparer.OrdinalIgnoreCase);
        var found = new List<(string Path, FileInfo File, FileInfo? Sidecar)>();
        var failed = 0;
        var complete = true;
        var pending = new Stack<string>();
        pending.Push("");
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = pending.Pop();
            FileSystemInfo[] entries;
            try
            {
                entries = new DirectoryInfo(LibraryLayout.ToLocal(root, relative)).GetFileSystemInfos();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                failed++;
                complete = false;
                continue;
            }

            var files = entries.OfType<FileInfo>().ToDictionary(file => file.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                if (entry is DirectoryInfo folder)
                {
                    if (!DocumentFormats.IsSkippedFolder(folder.Name) && !folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        pending.Push(LibraryLayout.Join(relative, folder.Name));
                    }

                    continue;
                }

                if (entry is FileInfo file && DocumentFormats.IsDocument(file.Name))
                {
                    found.Add((LibraryLayout.Join(relative, file.Name), file, files.GetValueOrDefault(file.Name + DocumentSidecar.Suffix)));
                }
            }
        }

        int added = 0, changed = 0, removed = 0, done = 0;
        foreach (var (path, file, sidecar) in found)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new WorkProgress(++done, found.Count));
            var fileModified = Milliseconds(file.LastWriteTimeUtc);
            var sidecarModified = sidecar is null ? 0 : Milliseconds(sidecar.LastWriteTimeUtc);
            known.Remove(path, out var existing);
            if (existing is not null && existing.Size == file.Length && existing.FileModified == fileModified && existing.SidecarModified == sidecarModified)
            {
                continue;
            }

            try
            {
                index.Upsert(Describe(path, file, sidecar, existing));
                if (existing is null)
                {
                    added++;
                }
                else
                {
                    changed++;
                }
            }
            catch (IOException ex)
            {
                failed++;
                Log.Warning($"Scan: {path} could not be read ({ex.Message})");
            }
        }

        // what is gone from the disk leaves the index – only when every folder could be read
        if (complete)
        {
            foreach (var gone in known.Values)
            {
                index.Remove(gone.Id);
                removed++;
            }
        }

        // the journals before this scan are known now
        index.SetState(JournalOffsetsKey, JsonSerializer.Serialize(LibraryJournal.ReadNew(root, deviceId, ReadOffsets(index)).Offsets));
        index.SetState("last-scan", AppClock.Now.ToString("O", CultureInfo.InvariantCulture));
        return new ScanResult(added, changed, removed, failed, found.Count);
    }

    /// <summary>A document as its file and metadata file say (an <see cref="IOException"/> when the metadata cannot be read now).</summary>
    private DocumentRecord Describe(string path, FileInfo file, FileInfo? sidecar, DocumentRecord? existing)
    {
        var read = sidecar is null ? null : DocumentSidecar.Read(sidecar.FullName);
        var meta = read?.Meta ?? new DocumentMeta
        {
            Title = Path.GetFileNameWithoutExtension(file.Name),
            OriginalFileName = file.Name,
            Reviewed = false,
        };
        var created = file.CreationTimeUtc < file.LastWriteTimeUtc && file.CreationTimeUtc.Year > 1980 ? file.CreationTimeUtc : file.LastWriteTimeUtc;
        return new DocumentRecord
        {
            Path = path,
            Size = file.Length,
            FileModified = Milliseconds(file.LastWriteTimeUtc),
            SidecarModified = sidecar is null ? 0 : Milliseconds(sidecar.LastWriteTimeUtc),
            ContentType = DocumentFormats.ContentTypeOf(file.Name),
            ContentHash = read?.ContentHash is { } hash && ContentHash.IsHash(hash) && existing is null ? hash : existing?.ContentHash ?? "",
            AddedDate = existing?.AddedDate ?? new DateTimeOffset(DateTime.SpecifyKind(created, DateTimeKind.Utc)),
            PageCount = existing?.PageCount ?? 0,
            Meta = meta,
        };
    }

    private void Reindex(DocumentIndex index, string path)
    {
        var root = RootOrThrow;
        var local = LibraryLayout.ToLocal(root, path);
        var file = new FileInfo(local);
        if (!file.Exists)
        {
            index.RemoveByPath(path);
            return;
        }

        var sidecar = new FileInfo(DocumentSidecar.PathOf(local));
        index.Upsert(Describe(path, file, sidecar.Exists ? sidecar : null, index.FindByPath(path)));
    }

    // ---- Changes of other computers --------------------------------------------------------------------------------

    public Task<bool> PollChangesAsync(DocumentIndex index, CancellationToken cancellationToken) => Task.Run(() =>
    {
        var root = RootOrThrow;
        if (!Directory.Exists(LibraryLayout.DataDirectory(root)) && !Directory.Exists(root))
        {
            throw new StorageException(StorageErrorKind.Unreachable, $"Der Ordner „{root}“ ist nicht erreichbar.");
        }

        var (entries, offsets) = LibraryJournal.ReadNew(root, deviceId, ReadOffsets(index));
        var changed = false;
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (entry.Change)
            {
                case JournalChange.Moved when entry.From is not null:
                    if (index.FindByPath(entry.From) is { } moved && File.Exists(LibraryLayout.ToLocal(root, entry.Path)))
                    {
                        index.Move(moved.Id, entry.Path);
                    }
                    else
                    {
                        index.RemoveByPath(entry.From);
                    }

                    Reindex(index, entry.Path);
                    break;
                case JournalChange.Trashed:
                    index.RemoveByPath(entry.Path);
                    break;
                case JournalChange.Document or JournalChange.Added or JournalChange.Restored:
                    Reindex(index, entry.Path);
                    break;
            }

            changed = true;
        }

        index.SetState(JournalOffsetsKey, JsonSerializer.Serialize(offsets));

        // a scanner or another program may drop files into the inbox folder of the NAS: they come in without a journal
        changed |= TakeNewInboxFiles(index);
        return changed;
    }, cancellationToken);

    private bool TakeNewInboxFiles(DocumentIndex index)
    {
        var root = RootOrThrow;
        var inbox = LibraryLayout.ToLocal(root, LibraryLayout.InboxFolder);
        if (!Directory.Exists(inbox))
        {
            return false;
        }

        var changed = false;
        try
        {
            foreach (var file in new DirectoryInfo(inbox).EnumerateFiles())
            {
                if (!DocumentFormats.IsDocument(file.Name) || IsBeingWritten(file))
                {
                    continue;
                }

                var path = LibraryLayout.Join(LibraryLayout.InboxFolder, file.Name);
                var existing = index.FindByPath(path);
                if (existing is not null && existing.Size == file.Length && existing.FileModified == Milliseconds(file.LastWriteTimeUtc))
                {
                    continue;
                }

                // a scanner brought a content that was blocked: straight into the trash
                if (existing is null && CanWrite && BlockedHashes().Count > 0 && IsBlocked(ContentHash.Of(file.FullName)))
                {
                    var batch = Path.Combine(LibraryLayout.TrashDirectory(root), AppClock.Now.ToString(TrashStampFormat, CultureInfo.InvariantCulture));
                    var target = Path.Combine(batch, path.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    MoveWithSidecar(file.FullName, target);
                    Journal([Entry(JournalChange.Trashed, path)]);
                    Log.Info($"Inbox of {Library.Id}: {file.Name} is blocked and went into the trash.");
                    continue;
                }

                var sidecar = new FileInfo(DocumentSidecar.PathOf(file.FullName));
                if (existing is not null && sidecar.Exists && existing.SidecarModified != Milliseconds(sidecar.LastWriteTimeUtc))
                {
                    continue; // a journal line of another computer brings it
                }

                index.Upsert(Describe(path, file, sidecar.Exists ? sidecar : null, existing));
                changed = true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Inbox of {Library.Id}: {ex.Message}");
        }

        return changed;
    }

    /// <summary>A file a scanner is still writing (changed within the last few seconds) is taken next time.</summary>
    private static bool IsBeingWritten(FileInfo file) => DateTime.UtcNow - file.LastWriteTimeUtc < TimeSpan.FromSeconds(3);

    // ---- Files -----------------------------------------------------------------------------------------------------

    public Task<string> GetLocalFileAsync(DocumentRecord document, CancellationToken cancellationToken)
    {
        var local = LibraryLayout.ToLocal(RootOrThrow, document.Path);
        return File.Exists(local)
            ? Task.FromResult(local)
            : throw new StorageException(StorageErrorKind.Unreachable, $"Die Datei „{document.FileName}“ ist nicht mehr da oder nicht erreichbar.");
    }

    public Task<string?> GetLibraryTextAsync(DocumentRecord document, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

    public Task<DocumentRecord> SaveMetaAsync(DocumentIndex index, DocumentRecord document, DocumentMeta meta, FilingMode filing, CancellationToken cancellationToken) =>
        Task.Run(() =>
        {
            EnsureWritable();
            var root = RootOrThrow;
            var local = LibraryLayout.ToLocal(root, document.Path);
            if (!File.Exists(local))
            {
                throw new BusinessException($"Die Datei „{document.FileName}“ ist nicht mehr da. Lies die Bibliothek neu ein.");
            }

            meta = meta with { Token = meta.Token ?? document.Meta.Token ?? Guid.NewGuid(), OriginalFileName = meta.OriginalFileName ?? document.FileName };
            var date = meta.Date ?? DateOnly.FromDateTime(document.AddedDate.LocalDateTime);
            var target = document.Path;
            var byTemplate = filing switch
            {
                FilingMode.ByTemplate => true,
                FilingMode.KeepPlace => false,
                _ => meta.Reviewed && (LibraryLayout.IsInInbox(document.Path) || IsWhereTemplatePuts(document)),
            };
            if (byTemplate && meta.Reviewed)
            {
                target = PathTemplate.Build(Library.PathTemplate, meta, date, document.FileName);
            }

            var journal = new List<JournalEntry>();
            if (!target.Equals(document.Path, StringComparison.Ordinal))
            {
                target = FreePath(root, target, document.Path);
                var targetLocal = LibraryLayout.ToLocal(root, target);
                Directory.CreateDirectory(Path.GetDirectoryName(targetLocal)!);
                MoveWithSidecar(local, targetLocal);
                RemoveEmptyFolders(Path.GetDirectoryName(local)!, root);
                index.Move(document.Id, target);
                local = targetLocal;
                journal.Add(Entry(JournalChange.Moved, target, document.Path));
            }

            DocumentSidecar.Write(DocumentSidecar.PathOf(local), meta, document.ContentHash, $"{AppInfo.ProductName} {AppInfo.Version}");
            journal.Add(Entry(JournalChange.Document, target));
            Journal(journal);
            Reindex(index, target);
            return index.FindByPath(target) ?? throw new BusinessException("Das Dokument ist nach dem Speichern nicht mehr da.");
        }, cancellationToken);

    /// <summary>Whether a document lies where the template puts it with its metadata of now (then a change moves it along).</summary>
    private bool IsWhereTemplatePuts(DocumentRecord document)
    {
        var expected = PathTemplate.Build(Library.PathTemplate, document.Meta, document.EffectiveDate, document.FileName);
        var stem = Path.ChangeExtension(expected, null);
        var actual = Path.ChangeExtension(document.Path, null);

        // " (2)" a name taken there got still counts
        return actual.Equals(stem, StringComparison.OrdinalIgnoreCase) ||
               (actual.StartsWith(stem + " (", StringComparison.OrdinalIgnoreCase) && actual.EndsWith(')'));
    }

    public Task<DocumentRecord> AddFileAsync(DocumentIndex index, string sourcePath, DocumentMeta meta, string contentHash, CancellationToken cancellationToken) =>
        Task.Run(() =>
        {
            EnsureWritable();
            var root = RootOrThrow;
            var name = PathTemplate.SanitizeSegment(Path.GetFileName(sourcePath));
            var target = FreePath(root, LibraryLayout.Join(LibraryLayout.InboxFolder, name.Length > 0 ? name : "Dokument" + Path.GetExtension(sourcePath)), null);
            var local = LibraryLayout.ToLocal(root, target);
            Directory.CreateDirectory(Path.GetDirectoryName(local)!);
            File.Copy(sourcePath, local);
            File.SetLastWriteTimeUtc(local, File.GetLastWriteTimeUtc(sourcePath));
            meta = meta with { Token = meta.Token ?? Guid.NewGuid(), OriginalFileName = meta.OriginalFileName ?? Path.GetFileName(sourcePath) };
            DocumentSidecar.Write(DocumentSidecar.PathOf(local), meta, contentHash, $"{AppInfo.ProductName} {AppInfo.Version}");
            var file = new FileInfo(local);
            index.Upsert(new DocumentRecord
            {
                Path = target,
                Size = file.Length,
                FileModified = Milliseconds(file.LastWriteTimeUtc),
                SidecarModified = Milliseconds(File.GetLastWriteTimeUtc(DocumentSidecar.PathOf(local))),
                ContentType = DocumentFormats.ContentTypeOf(local),
                ContentHash = contentHash,
                AddedDate = AppClock.Now,
                Meta = meta,
            });
            Journal([Entry(JournalChange.Added, target)]);
            return index.FindByPath(target)!;
        }, cancellationToken);

    // ---- Trash -----------------------------------------------------------------------------------------------------

    public Task TrashAsync(DocumentIndex index, IReadOnlyList<DocumentRecord> documents, CancellationToken cancellationToken) => Task.Run(() =>
    {
        EnsureWritable();
        var root = RootOrThrow;
        var batch = Path.Combine(LibraryLayout.TrashDirectory(root), AppClock.Now.ToString(TrashStampFormat, CultureInfo.InvariantCulture));
        var journal = new List<JournalEntry>();
        foreach (var document in documents)
        {
            var local = LibraryLayout.ToLocal(root, document.Path);
            if (File.Exists(local))
            {
                var target = Path.Combine(batch, document.Path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                MoveWithSidecar(local, target);
                RemoveEmptyFolders(Path.GetDirectoryName(local)!, root);
            }

            index.Remove(document.Id);
            journal.Add(Entry(JournalChange.Trashed, document.Path));
        }

        Journal(journal);
    }, cancellationToken);

    public Task<IReadOnlyList<TrashEntry>> ListTrashAsync(CancellationToken cancellationToken) => Task.Run<IReadOnlyList<TrashEntry>>(() =>
    {
        var trash = LibraryLayout.TrashDirectory(RootOrThrow);
        if (!Directory.Exists(trash))
        {
            return [];
        }

        var entries = new List<TrashEntry>();
        foreach (var batch in Directory.EnumerateDirectories(trash))
        {
            var stamp = DateTime.TryParseExact(Path.GetFileName(batch), TrashStampFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var when)
                ? new DateTimeOffset(when)
                : new DateTimeOffset(Directory.GetCreationTime(batch));
            foreach (var file in Directory.EnumerateFiles(batch, "*", SearchOption.AllDirectories).Where(DocumentFormats.IsDocument))
            {
                var original = Path.GetRelativePath(batch, file).Replace(Path.DirectorySeparatorChar, '/');
                var meta = TryRead(DocumentSidecar.PathOf(file));
                entries.Add(new TrashEntry
                {
                    Id = Path.GetRelativePath(trash, file).Replace(Path.DirectorySeparatorChar, '/'),
                    OriginalPath = original,
                    FileName = Path.GetFileName(file),
                    Title = meta?.Title is { Length: > 0 } title ? title : Path.GetFileNameWithoutExtension(file),
                    Size = new FileInfo(file).Length,
                    DeletedDate = stamp,
                });
            }
        }

        return [.. entries.OrderByDescending(entry => entry.DeletedDate).ThenBy(entry => entry.OriginalPath, StringComparer.OrdinalIgnoreCase)];
    }, cancellationToken);

    public Task RestoreAsync(DocumentIndex index, IReadOnlyList<TrashEntry> entries, CancellationToken cancellationToken) => Task.Run(() =>
    {
        EnsureWritable();
        var root = RootOrThrow;
        var trash = LibraryLayout.TrashDirectory(root);
        var journal = new List<JournalEntry>();
        foreach (var entry in entries)
        {
            var source = Path.Combine(trash, entry.Id.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(source))
            {
                continue;
            }

            var target = FreePath(root, entry.OriginalPath, null);
            var local = LibraryLayout.ToLocal(root, target);
            Directory.CreateDirectory(Path.GetDirectoryName(local)!);
            MoveWithSidecar(source, local);
            RemoveEmptyFolders(Path.GetDirectoryName(source)!, trash);
            Reindex(index, target);
            journal.Add(Entry(JournalChange.Restored, target));
        }

        Journal(journal);
    }, cancellationToken);

    public Task EmptyTrashAsync(CancellationToken cancellationToken) => Task.Run(() =>
    {
        EnsureWritable();
        var trash = LibraryLayout.TrashDirectory(RootOrThrow);
        if (Directory.Exists(trash))
        {
            foreach (var batch in Directory.EnumerateDirectories(trash))
            {
                Directory.Delete(batch, recursive: true);
            }
        }
    }, cancellationToken);

    // ---- Blocked contents ------------------------------------------------------------------------------------------

    public bool CanBlock => true;

    public async Task BlockAsync(DocumentIndex index, IReadOnlyList<DocumentRecord> documents, CancellationToken cancellationToken)
    {
        await Task.Run(() =>
        {
            EnsureWritable();
            var root = RootOrThrow;
            var blocked = LibraryFiles.ReadBlocklist(root);
            foreach (var document in documents)
            {
                var hash = document.ContentHash;
                var local = LibraryLayout.ToLocal(root, document.Path);
                if (!ContentHash.IsHash(hash) && File.Exists(local))
                {
                    hash = ContentHash.Of(local);
                }

                if (ContentHash.IsHash(hash) && !blocked.Any(entry => entry.ContentHash == hash))
                {
                    blocked.Add(new BlockedEntry
                    {
                        Id = hash, ContentHash = hash, Name = document.DisplayTitle, OriginalFileName = document.Meta.OriginalFileName ?? document.FileName,
                        BlockedDate = AppClock.Now, BlockedBy = AppInfo.MachineName,
                    });
                }
            }

            LibraryFiles.WriteBlocklist(root, blocked);
            _blocked = null;
        }, cancellationToken);
        await TrashAsync(index, documents, cancellationToken);
    }

    public Task<IReadOnlyList<BlockedEntry>> ListBlockedAsync(CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<BlockedEntry>>(() => [.. LibraryFiles.ReadBlocklist(RootOrThrow).OrderByDescending(entry => entry.BlockedDate)], cancellationToken);

    public Task ReleaseBlockedAsync(IReadOnlyList<BlockedEntry> entries, CancellationToken cancellationToken) => Task.Run(() =>
    {
        EnsureWritable();
        var root = RootOrThrow;
        var released = entries.Select(entry => entry.ContentHash).ToHashSet(StringComparer.Ordinal);
        LibraryFiles.WriteBlocklist(root, LibraryFiles.ReadBlocklist(root).Where(entry => !released.Contains(entry.ContentHash)));
        _blocked = null;
    }, cancellationToken);

    public bool IsBlocked(string contentHash) => BlockedHashes().Contains(contentHash);

    /// <summary>The blocked hashes, read again when another computer changed the file.</summary>
    private HashSet<string> BlockedHashes()
    {
        var file = LibraryLayout.BlocklistFile(RootOrThrow);
        var stamp = File.Exists(file) ? File.GetLastWriteTimeUtc(file).Ticks : 0;
        if (_blocked is { } cached && _blockedStamp == stamp)
        {
            return cached;
        }

        var hashes = LibraryFiles.ReadBlocklist(RootOrThrow).Select(entry => entry.ContentHash).ToHashSet(StringComparer.Ordinal);
        (_blocked, _blockedStamp) = (hashes, stamp);
        return hashes;
    }

    // ---- Catalog and saved searches --------------------------------------------------------------------------------

    public Task<LibraryCatalog> LoadCatalogAsync(CancellationToken cancellationToken) => Task.Run(() => LibraryFiles.ReadCatalog(RootOrThrow), cancellationToken);

    public Task SaveCatalogAsync(LibraryCatalog catalog, CancellationToken cancellationToken) => Task.Run(() =>
    {
        EnsureWritable();
        LibraryFiles.WriteCatalog(RootOrThrow, catalog);
        Journal([Entry(JournalChange.Catalog, "catalog.json")]);
    }, cancellationToken);

    public Task<IReadOnlyList<SavedSearch>> LoadSearchesAsync(CancellationToken cancellationToken) => Task.Run(() => LibraryFiles.ReadSearches(RootOrThrow), cancellationToken);

    public Task SaveSearchAsync(SavedSearch search, CancellationToken cancellationToken) => Task.Run(() =>
    {
        EnsureWritable();
        LibraryFiles.WriteSearch(RootOrThrow, search);
        Journal([Entry(JournalChange.Search, search.Id.ToString("N"))]);
    }, cancellationToken);

    public Task DeleteSearchAsync(Guid id, CancellationToken cancellationToken) => Task.Run(() =>
    {
        EnsureWritable();
        LibraryFiles.DeleteSearch(RootOrThrow, id);
        Journal([Entry(JournalChange.Search, id.ToString("N"))]);
    }, cancellationToken);

    public void Dispose()
    {
        // a share stays connected for the next time (the system keeps it)
    }

    // ---- Plumbing --------------------------------------------------------------------------------------------------

    private void EnsureWritable()
    {
        if (!CanWrite)
        {
            throw new BusinessException($"Die Bibliothek „{Library.Name}“ kann nur gelesen werden.");
        }
    }

    private JournalEntry Entry(JournalChange change, string path, string? from = null) =>
        new() { Time = AppClock.Now, Change = change, Path = path, From = from, Device = deviceName };

    private void Journal(IEnumerable<JournalEntry> entries)
    {
        try
        {
            LibraryJournal.Append(RootOrThrow, deviceId, entries);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the change is on disk; other computers see it at their next full scan
            Log.Warning($"Journal of {Library.Id}: {ex.Message}");
        }
    }

    private static DocumentMeta? TryRead(string sidecar)
    {
        try
        {
            return DocumentSidecar.Read(sidecar)?.Meta;
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>A path that is free in the library: the wanted one, else with " (2)", " (3)" … (<paramref name="own"/>: the document's own path counts as free).</summary>
    private static string FreePath(string root, string wanted, string? own)
    {
        var folder = LibraryLayout.ParentOf(wanted);
        var stem = Path.GetFileNameWithoutExtension(wanted);
        var extension = Path.GetExtension(wanted);
        var candidate = wanted;
        for (var number = 2; ; number++)
        {
            var local = LibraryLayout.ToLocal(root, candidate);
            var taken = File.Exists(local) || File.Exists(DocumentSidecar.PathOf(local));
            if (!taken || (own is not null && candidate.Equals(own, StringComparison.OrdinalIgnoreCase)))
            {
                return candidate;
            }

            candidate = LibraryLayout.Join(folder, $"{stem} ({number}){extension}");
        }
    }

    /// <summary>Moves a document with its metadata file (a new case of the same name too).</summary>
    private static void MoveWithSidecar(string source, string target)
    {
        File.Move(source, target);
        var sidecar = DocumentSidecar.PathOf(source);
        if (File.Exists(sidecar))
        {
            try
            {
                File.Move(sidecar, DocumentSidecar.PathOf(target), overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                File.Move(target, source); // the document goes back: never one without its metadata
                throw;
            }
        }
    }

    /// <summary>Removes folders a move left empty (with what a system left in them), up to the top of the library.</summary>
    private static void RemoveEmptyFolders(string directory, string stopAt)
    {
        var stop = Path.GetFullPath(stopAt).TrimEnd(Path.DirectorySeparatorChar);
        var current = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
        while (current.Length > stop.Length && current.StartsWith(stop, StringComparison.OrdinalIgnoreCase))
        {
            if (Path.GetFileName(current).Equals(LibraryLayout.InboxFolder, StringComparison.OrdinalIgnoreCase) &&
                Path.GetDirectoryName(current)!.Equals(stop, StringComparison.OrdinalIgnoreCase))
            {
                return; // the inbox folder stays
            }

            try
            {
                var entries = Directory.GetFileSystemEntries(current);
                if (entries.Any(entry => !DocumentFormats.IsSystemLeftover(Path.GetFileName(entry))))
                {
                    return;
                }

                foreach (var leftover in entries)
                {
                    if (Directory.Exists(leftover))
                    {
                        Directory.Delete(leftover, recursive: true);
                    }
                    else
                    {
                        File.Delete(leftover);
                    }
                }

                Directory.Delete(current);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return;
            }

            current = Path.GetDirectoryName(current)!;
        }
    }

    private static Dictionary<string, long> ReadOffsets(DocumentIndex index)
    {
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, long>>(index.GetState(JournalOffsetsKey) ?? "{}") ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static long Milliseconds(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
}
