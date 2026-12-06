namespace ThixBill.Core.Models;

public enum ThemeChoice
{
    System = 0,
    Light = 1,
    Dark = 2,
}

/// <summary>The settings of this computer (settings.json). Only <see cref="Business.SettingsService"/> writes them.</summary>
public sealed record AppSettings
{
    public ThemeChoice Theme { get; init; } = ThemeChoice.System;

    /// <summary>
    /// "Anwendung ins Tray minimieren" (installer.json, Einstellungen › Allgemein): on, the icon in the tray (macOS: the menu bar, in the Dock
    /// only while the window is open) and closing the window only hides it; off, no tray icon, closing the window ends ThixBill and a start
    /// in the background shows the window. Off by default: ThixBill is an ordinary program – opened to write an invoice or file an expense and
    /// closed again; whoever wants the tray menu (Neue Rechnung, Ausgabe erfassen) turns it on.
    /// </summary>
    public bool MinimizeToTray { get; init; }

    /// <summary>The library the window shows (null: the first one).</summary>
    public Guid? CurrentLibraryId { get; init; }

    // ---- Library ----

    /// <summary>Look for changes of other computers every so many seconds (their journals; a MatBill library: its change feed).</summary>
    public int WatchIntervalSeconds { get; init; } = 10;

    /// <summary>Tell in the tray when series made invoices or failed.</summary>
    public bool NotifySeries { get; init; } = true;

    /// <summary>The folder the last export or saved PDF went to.</summary>
    public string ExportFolder { get; init; } = "";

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
