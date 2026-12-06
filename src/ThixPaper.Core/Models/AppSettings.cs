namespace ThixPaper.Core.Models;

public enum ThemeChoice
{
    System = 0,
    Light = 1,
    Dark = 2,
}

/// <summary>The settings of this computer (settings.json). Only <see cref="Business.SettingsService"/> writes them.</summary>
public sealed record AppSettings
{
    public const int MinThumbnailSize = 100;
    public const int MaxThumbnailSize = 400;

    public ThemeChoice Theme { get; init; } = ThemeChoice.System;

    /// <summary>
    /// "Anwendung ins Tray minimieren" (installer.json, Einstellungen › Allgemein): on, the icon in the tray (macOS: the menu bar, in the Dock
    /// only while the window is open) and closing the window only hides it; off, no tray icon, closing the window ends ThixPaper and a start
    /// in the background shows the window. On by default: in the tray ThixPaper keeps the library up to date and runs its import and export
    /// tasks (a scanner's folder) after the window is closed.
    /// </summary>
    public bool MinimizeToTray { get; init; } = true;

    /// <summary>The library the window shows (null: the first one).</summary>
    public Guid? CurrentLibraryId { get; init; }

    // ---- Library ----

    /// <summary>The width of a tile in the grid of documents (device-independent pixels).</summary>
    public int ThumbnailSize { get; init; } = 160;

    /// <summary>The documents show as a list (else as tiles with thumbnails).</summary>
    public bool ListView { get; init; }

    /// <summary>Look for changes of other computers and of the folders every so many seconds (journals, new files).</summary>
    public int WatchIntervalSeconds { get; init; } = 30;

    /// <summary>Check the whole library at start (new, changed and removed files).</summary>
    public bool ScanOnStart { get; init; } = true;

    /// <summary>Keep thumbnails and recognised texts in the library (<c>.thixpaper/cache</c>), so the other computers need not make them again.</summary>
    public bool ShareCache { get; init; } = true;

    // ---- Import ----

    /// <summary>Files the library has already (the same content: SHA-256) are left out of an import; twins within one import always are.</summary>
    public bool ImportSkipsDuplicates { get; init; } = true;

    /// <summary>
    /// The watched folders of earlier versions: read only to become import tasks (<see cref="Business.TaskService"/> does it once and empties the list); nothing
    /// else uses it.
    /// </summary>
    public IReadOnlyList<string> WatchFolders { get; init; } = [];

    // ---- Updates ----

    public bool CheckForUpdates { get; init; } = true;

    /// <summary>Full auto update: install new versions without asking (on by default, the setup offers it).</summary>
    public bool InstallUpdatesAutomatically { get; init; } = true;

    // ---- Remembered by the app ----

    /// <summary>This computer in the journals of the libraries (made once, never changes).</summary>
    public Guid DeviceId { get; init; }

    /// <summary>Size of the main window (device-independent pixels).</summary>
    public double WindowWidth { get; init; } = 1320;

    public double WindowHeight { get; init; } = 860;

    /// <summary>The menu at the left of the main window is folded to its icons.</summary>
    public bool IsSidebarCollapsed { get; init; }

    /// <summary>The panel at the right of the document list (preview) is shown.</summary>
    public bool IsPanelOpen { get; init; } = true;

    public bool FirstStartDone { get; init; }

    public CloudSettings Cloud { get; init; } = new();

}

/// <summary>The connection to MatCloud. The device token is stored protected (DPAPI / Keychain), not in here.</summary>
public sealed record CloudSettings
{
    /// <summary>The address of the cloud, e.g. https://cloud.example.com. Empty = not connected.</summary>
    public string ServerUrl { get; init; } = "";

    public string UserName { get; init; } = "";

    public string DisplayName { get; init; } = "";

    public string DeviceName { get; init; } = "";

    public long DeviceId { get; init; }

    /// <summary>The highest revision of the account this computer has applied.</summary>
    public long LastRevision { get; init; }

    /// <summary>The device token, protected for this user (Windows DPAPI); on macOS it lives in the Keychain.</summary>
    public string ProtectedToken { get; init; } = "";

    public bool IsConnected => ServerUrl.Length > 0 && DeviceId > 0;
}
