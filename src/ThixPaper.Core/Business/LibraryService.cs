using System.Globalization;
using ThixPaper.Core.Infrastructure;
using ThixPaper.Core.Models;
using ThixPaper.Core.Platform;
using ThixPaper.Core.Sources;

namespace ThixPaper.Core.Business;

/// <summary>What the open library is doing.</summary>
public enum LibraryState
{
    /// <summary>No library is open (none defined, or none chosen).</summary>
    None = 0,
    Opening = 1,
    Scanning = 2,
    Ready = 3,

    /// <summary>The place cannot be reached (NAS off, signed out): the index still shows what it knew.</summary>
    Offline = 4,
}

public sealed record LibraryStatus(LibraryState State, string Message, WorkProgress? Progress = null);

/// <summary>What a person enters for a library (the page Bibliothek). A password or token of null keeps the one that is saved.</summary>
public sealed record LibraryInput
{
    public Guid? Id { get; init; }

    public string Name { get; init; } = "";

    public LibraryKind Kind { get; init; }

    public string FolderPath { get; init; } = "";

    public string ShareAddress { get; init; } = "";

    public string UserName { get; init; } = "";

    public string? Password { get; init; }

    public string ServerUrl { get; init; } = "";

    /// <summary>MatPaper: whose key it is (shown).</summary>
    public string AccountName { get; init; } = "";

    /// <summary>The key of this computer in MatPaper (<c>mp_…</c>): what the sign-in in the browser gave (<see cref="LibraryService.WaitForMatPaperSignInAsync"/>).</summary>
    public string? ApiKey { get; init; }

    public string PathTemplate { get; init; } = Library.DefaultPathTemplate;
}

/// <summary>
/// The libraries of this computer and the one that is open. Opening a library connects to its place, brings the index up to date (scan) and then looks for
/// changes of other computers every few seconds (<see cref="AppSettings.WatchIntervalSeconds"/>) and scans the whole library again every 15 minutes.
/// The definitions travel through the ThixCloud (without passwords and tokens).
/// </summary>
public static class LibraryService
{
    private static readonly TimeSpan FullScanInterval = TimeSpan.FromMinutes(15);
    private static readonly Lock Gate = new();
    private static readonly SemaphoreSlim ScanGate = new(1, 1);
    private static LibrarySession? _session;
    private static LibraryStatus _status = new(LibraryState.None, "Keine Bibliothek geöffnet");

    /// <summary>Another library was opened or the open one was closed (any thread).</summary>
    public static event EventHandler? CurrentChanged;

    /// <summary>Documents, the catalog or saved searches of the open library changed (a scan, another computer, an import) (any thread).</summary>
    public static event EventHandler? Changed;

    /// <summary>The list of libraries changed (saved, deleted, from the cloud) (any thread).</summary>
    public static event EventHandler? ListChanged;

    public static event EventHandler<LibraryStatus>? StatusChanged;

    public static LibraryStatus Status => _status;

    public static Library? Current => _session?.Library;

    /// <summary>Documents can be changed in the open library.</summary>
    public static bool CanWrite => _session?.Source.CanWrite == true;

    /// <summary>The folder of the open library on this computer (null for MatPaper).</summary>
    public static string? CurrentRoot => _session?.Source.Root;

    public static IReadOnlyList<Library> List() => AppStore.LoadLibraries();

    public static Library? Find(Guid id) => AppStore.FindLibrary(id, out var isDeleted) is { } library && !isDeleted ? library : null;

    /// <summary>The libraries with what this computer knows of them (numbers of the open one, the last scan).</summary>
    public static IReadOnlyList<LibrarySummary> Summaries()
    {
        var current = _session;
        return [.. List().Select(library =>
        {
            if (current?.Library.Id == library.Id)
            {
                var lastScan = DateTimeOffset.TryParse(current.Index.GetState("last-scan"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var when) ? when : (DateTimeOffset?)null;
                return new LibrarySummary(library, current.Index.Count(DocumentScope.All), lastScan, true);
            }

            return new LibrarySummary(library, -1, null, false);
        })];
    }

    // ---- Create, change, delete ------------------------------------------------------------------------------------

    public static Library Save(LibraryInput input)
    {
        AccessPolicy.EnsureConfigurationEditable();
        AccessPolicy.EnsureLibraryKindAllowed(input.Kind);
        var existing = input.Id is { } id ? Find(id) ?? throw new BusinessException("Diese Bibliothek gibt es nicht mehr.") : null;
        var name = input.Name.Trim();
        if (name.Length == 0)
        {
            throw new BusinessException("Gib der Bibliothek einen Namen.", nameof(LibraryInput.Name));
        }

        if (name.Length > 80)
        {
            throw new BusinessException("Der Name ist zu lang (höchstens 80 Zeichen).", nameof(LibraryInput.Name));
        }

        if (List().Any(library => library.Id != existing?.Id && library.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)))
        {
            throw new BusinessException($"Eine Bibliothek „{name}“ gibt es schon.", nameof(LibraryInput.Name));
        }

        if (!Enum.IsDefined(input.Kind))
        {
            throw new BusinessException("Diese Art von Bibliothek gibt es nicht.", nameof(LibraryInput.Kind));
        }

        if (existing is not null && existing.Kind != input.Kind)
        {
            throw new BusinessException("Die Art einer Bibliothek lässt sich nicht ändern. Lege eine neue an.", nameof(LibraryInput.Kind));
        }

        var folder = input.FolderPath.Trim();
        var share = input.ShareAddress.Trim();
        var server = input.ServerUrl.Trim().TrimEnd('/');
        string? secret = null;
        switch (input.Kind)
        {
            case LibraryKind.Folder:
                if (!Path.IsPathFullyQualified(folder))
                {
                    throw new BusinessException("Wähle einen Ordner (ein vollständiger Pfad, z. B. D:\\Dokumente oder \\\\nas\\dokumente).", nameof(LibraryInput.FolderPath));
                }

                if (!Directory.Exists(folder))
                {
                    throw new BusinessException($"Den Ordner „{folder}“ gibt es nicht oder er ist nicht erreichbar.", nameof(LibraryInput.FolderPath));
                }

                break;
            case LibraryKind.NetworkShare:
                if (NetworkShares.Parse(share) is null)
                {
                    throw new BusinessException("Gib die Freigabe als \\\\server\\freigabe\\ordner oder smb://server/freigabe/ordner an.", nameof(LibraryInput.ShareAddress));
                }

                secret = input.Password;
                break;
            case LibraryKind.MatPaper:
                if (!Uri.TryCreate(server, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                {
                    throw new BusinessException("Gib die Adresse von MatPaper an (https://…).", nameof(LibraryInput.ServerUrl));
                }

                if (existing is null && string.IsNullOrWhiteSpace(input.ApiKey))
                {
                    throw new BusinessException(SignInFirst, nameof(LibraryInput.ApiKey));
                }

                secret = string.IsNullOrWhiteSpace(input.ApiKey) ? null : input.ApiKey.Trim();
                break;
        }

        var template = input.PathTemplate.Trim();
        if (input.Kind != LibraryKind.MatPaper && Files.PathTemplate.Problem(template) is { } problem)
        {
            throw new BusinessException(problem, nameof(LibraryInput.PathTemplate));
        }

        var now = AppClock.Now;
        var library = new Library
        {
            Id = existing?.Id ?? Guid.NewGuid(),
            Name = name,
            Kind = input.Kind,
            FolderPath = input.Kind == LibraryKind.Folder ? folder : "",
            ShareAddress = input.Kind == LibraryKind.NetworkShare ? share : "",
            UserName = input.Kind == LibraryKind.NetworkShare ? input.UserName.Trim() : "",
            ServerUrl = input.Kind == LibraryKind.MatPaper ? server : "",
            AccountName = input.Kind == LibraryKind.MatPaper ? input.AccountName.Trim() : "",
            HasSecret = secret is not null ? secret.Length > 0 : existing?.HasSecret ?? false,
            PathTemplate = input.Kind == LibraryKind.MatPaper ? Library.DefaultPathTemplate : template,
            CreateDate = existing?.CreateDate ?? now,
            UpdateDate = now,
        };

        var protectedSecret = secret is null ? null : secret.Length == 0 ? "" : TokenStore.Save(SecretAccount(library.Id), secret);
        AppStore.SaveLibrary(library, protectedSecret);
        ListChanged?.Invoke(null, EventArgs.Empty);
        CloudSyncService.Kick();
        return library;
    }

    /// <summary>Removes a library from this computer and the cloud. The documents and everything in the library's folder stay where they are.</summary>
    public static void Delete(Guid id)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var library = Find(id) ?? throw new BusinessException("Diese Bibliothek gibt es nicht mehr.");
        if (_session?.Library.Id == id)
        {
            Close();
        }

        TokenStore.Delete(SecretAccount(id));
        AppStore.DeleteLibrary(id, AppClock.Now, keepTombstone: CloudSyncService.IsConnected);
        ForgetIndex(id);
        if (SettingsService.Get().CurrentLibraryId == library.Id)
        {
            SettingsService.Remember(settings => settings with { CurrentLibraryId = null });
        }

        ListChanged?.Invoke(null, EventArgs.Empty);
        CloudSyncService.Kick();
    }

    // ---- Open, scan, watch -----------------------------------------------------------------------------------------

    /// <summary>
    /// Opens a library (null: the one of last time, else the first) and starts the scan and the watching in the background. False when there is no library;
    /// a place that cannot be reached leaves the library open with what its index knows (<see cref="LibraryState.Offline"/>).
    /// </summary>
    public static async Task<bool> OpenAsync(Guid? id = null, CancellationToken cancellationToken = default)
    {
        var libraries = List();
        var wanted = id ?? SettingsService.Get().CurrentLibraryId;
        var library = libraries.FirstOrDefault(item => item.Id == wanted) ?? libraries.FirstOrDefault();
        if (library is null)
        {
            Close();
            return false;
        }

        AccessPolicy.EnsureLibraryKindAllowed(library.Kind);
        if (_session?.Library.Id == library.Id && _session.Library == library)
        {
            return true;
        }

        Close();
        var source = CreateSource(library);
        var session = new LibrarySession(library, source);
        lock (Gate)
        {
            _session = session;
        }

        SettingsService.Remember(settings => settings with { CurrentLibraryId = library.Id });
        SetStatus(new LibraryStatus(LibraryState.Opening, $"„{library.Name}“ wird geöffnet …"));
        CurrentChanged?.Invoke(null, EventArgs.Empty);

        try
        {
            await source.OpenAsync(cancellationToken);
            await session.ReloadAsync(cancellationToken);
            SetStatus(new LibraryStatus(LibraryState.Ready, Ready(session)));
        }
        catch (StorageException ex)
        {
            SetStatus(new LibraryStatus(LibraryState.Offline, ex.Message));
        }

        Changed?.Invoke(null, EventArgs.Empty);
        _ = Task.Run(() => WatchAsync(session), CancellationToken.None);
        return true;
    }

    /// <summary>Closes the open library (the index stays for the next time).</summary>
    public static void Close()
    {
        LibrarySession? session;
        lock (Gate)
        {
            session = _session;
            _session = null;
        }

        if (session is null)
        {
            return;
        }

        session.Dispose();
        SetStatus(new LibraryStatus(LibraryState.None, "Keine Bibliothek geöffnet"));
        CurrentChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Checks the whole library now (new, changed and removed files); a scan that runs already is waited for first.</summary>
    public static Task<ScanResult> ScanAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => ScanAsync(onlyIfNeverScanned: false, cancellationToken), cancellationToken); // the gate never over the dispatcher of a window

    /// <summary>
    /// The scan; <paramref name="onlyIfNeverScanned"/>: the first scan of a library that was never read – skipped when another scan (Neu einlesen, the import)
    /// read it meanwhile, so the library is not read twice right after it was opened.
    /// </summary>
    private static async Task<ScanResult> ScanAsync(bool onlyIfNeverScanned, CancellationToken cancellationToken)
    {
        var session = RequireSession();
        await ScanGate.WaitAsync(cancellationToken);
        try
        {
            if (!ReferenceEquals(_session, session))
            {
                return ScanResult.None; // another library was opened meanwhile
            }

            if (onlyIfNeverScanned && session.Index.GetState("last-scan") is not null)
            {
                return ScanResult.None;
            }

            if (_status.State == LibraryState.Offline)
            {
                await session.Source.OpenAsync(cancellationToken);
                await session.ReloadAsync(cancellationToken);
            }

            var progress = new InlineProgress<WorkProgress>(step => SetStatus(new LibraryStatus(LibraryState.Scanning,
                step.Total > 0 ? $"{Format.Count(step.Done)} von {Format.Count(step.Total)} Dokumenten gelesen" : "Bibliothek wird geprüft …", step)));
            SetStatus(new LibraryStatus(LibraryState.Scanning, "Bibliothek wird geprüft …"));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, session.Stopping);
                        var result = await session.Source.ScanAsync(session.Index, progress, linked.Token);
            await session.ReloadAsync(linked.Token);
            if (ReferenceEquals(_session, session))
            {
                SetStatus(new LibraryStatus(LibraryState.Ready, Ready(session)));
                Changed?.Invoke(null, EventArgs.Empty);
                TextService.Kick();
            }

            return result;
        }
        catch (StorageException ex)
        {
            SetStatus(new LibraryStatus(LibraryState.Offline, ex.Message));
            throw new BusinessException(ex.Message);
        }
        catch (OperationCanceledException) when (session.Stopping.IsCancellationRequested)
        {
            return ScanResult.None;
        }
        finally
        {
            ScanGate.Release();
        }
    }

    /// <summary>Looks into the journals of the other computers now (the watch loop does it every few seconds); true when something changed.</summary>
    public static async Task<bool> PollAsync(CancellationToken cancellationToken = default)
    {
        var session = RequireSession();
        if (!await session.Source.PollChangesAsync(session.Index, cancellationToken))
        {
            return false;
        }

        await session.ReloadAsync(cancellationToken);
        Changed?.Invoke(null, EventArgs.Empty);
        TextService.Kick();
        return true;
    }

    /// <summary>
    /// The loop of an open library: the first scan (also without <see cref="AppSettings.ScanOnStart"/> when the index was never read or an older ThixPaper read
    /// its developments), then the journals of other computers, then a full scan now and then.
    /// </summary>
    private static async Task WatchAsync(LibrarySession session)
    {
        var lastFullScan = DateTimeOffset.MinValue;
        try
        {
            if (SettingsService.Get().ScanOnStart || session.Index.GetState("last-scan") is null)
            {
                await TryScanAsync(onlyIfNeverScanned: !SettingsService.Get().ScanOnStart);
            }

            lastFullScan = AppClock.UtcNow;
            while (!session.Stopping.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(5, SettingsService.Get().WatchIntervalSeconds)), session.Stopping);
                if (AppClock.UtcNow - lastFullScan > FullScanInterval || _status.State == LibraryState.Offline)
                {
                    await TryScanAsync();
                    lastFullScan = AppClock.UtcNow;
                    continue;
                }

                try
                {
                    if (await session.Source.PollChangesAsync(session.Index, session.Stopping))
                    {
                        await session.ReloadAsync(session.Stopping);
                        Changed?.Invoke(null, EventArgs.Empty);
                        TextService.Kick();
                    }
                }
                catch (StorageException ex)
                {
                    SetStatus(new LibraryStatus(LibraryState.Offline, ex.Message));
                }
                catch (IOException ex)
                {
                    Log.Warning($"Watching {session.Library.Id}: {ex.Message}");
                }
                catch (System.Data.Common.DbException ex)
                {
                    // the index could not take a change: watching goes on, and the next round reads the library again in full
                    Log.Warning($"Watching {session.Library.Id}: the index refused a change ({ex.Message}); reading the library again");
                    lastFullScan = DateTimeOffset.MinValue;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // closed
        }
        catch (Exception ex) when (ex is ObjectDisposedException)
        {
            // closed while it looked
        }

        async Task TryScanAsync(bool onlyIfNeverScanned = false)
        {
            try
            {
                if (ReferenceEquals(_session, session))
                {
                    await ScanAsync(onlyIfNeverScanned, session.Stopping);
                }
            }
            catch (BusinessException)
            {
                // offline: the status says it
            }
        }
    }

    // ---- MatPaper --------------------------------------------------------------------------------------------------

    /// <summary>The web app of a MatPaper library (its start page) to open in the browser; null for a folder or a share.</summary>
    public static string? WebUrl(Library library) => library.Kind == LibraryKind.MatPaper ? WebUrl(library.ServerUrl) : null;

    /// <summary>The address of MatPaper as typed, ending in a slash; null when it is no http(s) address.</summary>
    public static string? WebUrl(string? serverUrl)
    {
        var url = (serverUrl ?? "").Trim().TrimEnd('/');
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Length > 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0
            ? url + "/"
            : null;
    }

    /// <summary>A page of the open MatPaper library (<c>Inbox</c>, <c>Documents/Edit?id=7</c>); null when the open library is not in MatPaper.</summary>
    internal static string? WebPage(string relative) => Current is { } library && WebUrl(library) is { } root ? root + relative : null;

    private const string SignInFirst = "Melde diesen Computer beim MatPaper-Server an: „Im Browser anmelden“.";

    /// <summary>
    /// Starts the sign-in of this computer in MatPaper: MatPaper answers a code; the person opens <see cref="MatPaperDeviceStart.VerificationUrl"/> in the browser
    /// (signed in to MatPaper as always) and allows this computer.
    /// </summary>
    public static async Task<MatPaperDeviceStart> StartMatPaperSignInAsync(string serverUrl, CancellationToken cancellationToken = default)
    {
        var url = CheckMatPaperUrl(serverUrl);
        using var client = MatPaperClient.Create(url, null);
        try
        {
            return await client.StartDeviceSignInAsync(AppInfo.MachineName, cancellationToken);
        }
        catch (StorageException ex)
        {
            throw new BusinessException(ex.Message, nameof(LibraryInput.ServerUrl));
        }
    }

    /// <summary>Waits until the person allowed this computer in the browser (or it expired, or they said no) and returns its key.</summary>
    public static async Task<MatPaperDeviceToken> WaitForMatPaperSignInAsync(string serverUrl, MatPaperDeviceStart start, CancellationToken cancellationToken = default)
    {
        using var client = MatPaperClient.Create(CheckMatPaperUrl(serverUrl), null);
        var until = DateTime.UtcNow.AddSeconds(Math.Max(30, start.ExpiresIn));
        while (DateTime.UtcNow < until)
        {
            await Task.Delay(SignInPollInterval ?? TimeSpan.FromSeconds(Math.Clamp(start.Interval, 1, 10)), cancellationToken);
            try
            {
                if (await client.PollDeviceSignInAsync(start.DeviceCode, cancellationToken) is { } token)
                {
                    return token;
                }
            }
            catch (StorageException ex) when (ex.Kind == StorageErrorKind.Unreachable)
            {
                // a short break of the network: ask again
            }
            catch (StorageException ex)
            {
                throw new BusinessException(ex.Message, nameof(LibraryInput.ApiKey));
            }
        }

        throw new BusinessException("Die Anmeldung ist abgelaufen. Bitte noch einmal.", nameof(LibraryInput.ApiKey));
    }

    /// <summary>Tests ask without the pause of MatPaper's interval.</summary>
    internal static TimeSpan? SignInPollInterval { get; set; }

    private static string CheckMatPaperUrl(string serverUrl)
    {
        AccessPolicy.EnsureLibraryKindAllowed(LibraryKind.MatPaper);
        var url = serverUrl.Trim().TrimEnd('/');
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            throw new BusinessException("Gib die Adresse von MatPaper an (https://…).", nameof(LibraryInput.ServerUrl));
        }

        return url;
    }

    /// <summary>Checks an address and a key of MatPaper: whose key it is, whether it may write and what this MatPaper can.</summary>
    public static async Task<MatPaperAccount> CheckMatPaperAsync(string serverUrl, string apiKey, CancellationToken cancellationToken = default)
    {
        var url = CheckMatPaperUrl(serverUrl);

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new BusinessException(SignInFirst, nameof(LibraryInput.ApiKey));
        }

        using var client = MatPaperClient.Create(url, apiKey.Trim());
        try
        {
            return await client.GetAccountAsync(cancellationToken);
        }
        catch (StorageException ex)
        {
            throw new BusinessException(ex.Message, ex.Kind == StorageErrorKind.Authentication ? nameof(LibraryInput.ApiKey) : nameof(LibraryInput.ServerUrl));
        }
    }

    // ---- For the other services and the cloud ----------------------------------------------------------------------

    internal static LibrarySession RequireSession() => _session ?? throw new BusinessException("Es ist keine Bibliothek geöffnet.");

    internal static LibrarySession? Session => _session;

    /// <summary>Tells the views that documents changed (after a change of this computer).</summary>
    internal static void RaiseChanged() => Changed?.Invoke(null, EventArgs.Empty);

    /// <summary>A library from the cloud (newer than the one here): saved without touching the secret of this computer.</summary>
    internal static void ApplyRemote(Library library)
    {
        var existing = AppStore.FindLibrary(library.Id, out _);
        AppStore.SaveLibrary(library with { HasSecret = existing?.HasSecret ?? false }, null, SyncState.Synced);
        ListChanged?.Invoke(null, EventArgs.Empty);
        if (_session?.Library.Id == library.Id)
        {
            _ = OpenAsync(library.Id);
        }
    }

    internal static void ApplyRemoteDelete(Guid id)
    {
        if (_session?.Library.Id == id)
        {
            Close();
        }

        TokenStore.Delete(SecretAccount(id));
        AppStore.DeleteLibrary(id, AppClock.Now, keepTombstone: false);
        ForgetIndex(id);
        ListChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>The password or key of a library kept on this computer (null: none) – MatPaper's key for the task client of the open library.</summary>
    internal static string? SecretOf(Library library) => library.HasSecret ? TokenStore.Read(SecretAccount(library.Id), AppStore.ReadProtectedSecret(library.Id)) : null;

    private static IDocumentSource CreateSource(Library library)
    {
        var secret = SecretOf(library);
        var settings = SettingsService.Get();
        return library.Kind == LibraryKind.MatPaper
            ? new MatPaperSource(library, secret)
            : new FolderSource(library, SettingsService.DeviceId(), AppInfo.MachineName, settings.ShareCache, secret);
    }

    private static string Ready(LibrarySession session)
    {
        var count = session.Index.Count(DocumentScope.All);
        return count == 1 ? "1 Dokument" : $"{Format.Count(count)} Dokumente";
    }

    private static void ForgetIndex(Guid id)
    {
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            var directory = AppPaths.LibraryDirectory(id);
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Index of {id} could not be removed: {ex.Message}");
        }
    }

    private static string SecretAccount(Guid id) => $"library:{id:N}";

    private static void SetStatus(LibraryStatus status)
    {
        _status = status;
        StatusChanged?.Invoke(null, status);
    }
}

/// <summary>
/// A progress that reports at once on the thread that does the work – unlike <see cref="Progress{T}"/>, whose reports are posted and may arrive after the work
/// ended (a late "liest ein …" over "Bereit").
/// </summary>
internal sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}
