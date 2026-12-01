using LaunchBoxMonitorPicker.Core.Monitors;

namespace LaunchBoxMonitorPicker.Core.Settings;

/// <summary>How a game window should be shown on its target monitor.</summary>
public enum WindowPresentation
{
    /// <summary>Use the default for the emulator (see <see cref="EmulatorProfile.Fullscreen"/>).</summary>
    Default,

    /// <summary>Move the window to the monitor and keep it windowed (centred).</summary>
    Windowed,

    /// <summary>Move the window to the monitor and make it fill that monitor.</summary>
    Fullscreen,
}

/// <summary>Which monitor an override sends a game to.</summary>
public enum MonitorTarget
{
    /// <summary>The configured game monitor.</summary>
    GameMonitor,

    /// <summary>The configured frontend (LaunchBox) monitor.</summary>
    FrontendMonitor,

    /// <summary>A specific monitor stored in <see cref="RoutingOverride.SpecificMonitor"/>.</summary>
    SpecificMonitor,

    /// <summary>Leave the game where it opens (no routing at all).</summary>
    DoNotMove,
}

/// <summary>A per-platform or per-game override.</summary>
public sealed record RoutingOverride
{
    public MonitorTarget Target { get; init; } = MonitorTarget.GameMonitor;

    public MonitorRef? SpecificMonitor { get; init; }

    public WindowPresentation Presentation { get; init; } = WindowPresentation.Default;
}

public sealed record PlatformOverride
{
    /// <summary>LaunchBox platform name, for example "MS-DOS" or "Windows 3x". Case-insensitive.</summary>
    public string Platform { get; init; } = string.Empty;

    public RoutingOverride Override { get; init; } = new();
}

public sealed record GameOverride
{
    /// <summary>LaunchBox game id (a GUID string).</summary>
    public string GameId { get; init; } = string.Empty;

    /// <summary>Title at the time the override was created; for display only.</summary>
    public string Title { get; init; } = string.Empty;

    public string Platform { get; init; } = string.Empty;

    public RoutingOverride Override { get; init; } = new();
}

/// <summary>A game seen in a launch event.</summary>
public sealed record RecentGame
{
    public string GameId { get; init; } = string.Empty;

    public string Title { get; init; } = string.Empty;

    public string Platform { get; init; } = string.Empty;
}

/// <summary>Optional display-mode switch for a monitor while a game runs (off by default).</summary>
public sealed record MonitorModeSetting
{
    public MonitorRef Monitor { get; init; } = new();

    public bool Enabled { get; init; }

    public int Width { get; init; } = 640;

    public int Height { get; init; } = 480;

    public int RefreshHz { get; init; } = 60;
}

/// <summary>All user settings. Persisted as JSON in %APPDATA%\LaunchBoxMonitorPicker\settings.json.</summary>
public sealed record AppSettings
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    /// <summary>False until the first-run wizard has been completed.</summary>
    public bool SetupCompleted { get; init; }

    /// <summary>Monitor LaunchBox should be shown on. Null means the Windows primary monitor.</summary>
    public MonitorRef? FrontendMonitor { get; init; }

    /// <summary>Monitor games should be moved to. Null means the Windows primary monitor.</summary>
    public MonitorRef? GameMonitor { get; init; }

    /// <summary>Full path to LaunchBox.exe the app starts. Empty = not configured.</summary>
    public string LaunchBoxPath { get; init; } = string.Empty;

    /// <summary>Start Big Box instead of LaunchBox when the frontend is launched from the app.</summary>
    public bool UseBigBox { get; init; }

    /// <summary>Start the frontend when the app starts.</summary>
    public bool StartFrontendOnLaunch { get; init; } = true;

    /// <summary>
    /// Let the LaunchBox plugin start this app (in the tray) whenever LaunchBox or Big Box starts, or
    /// when a game is launched while the app is closed. On by default: this is what makes routing
    /// work no matter how LaunchBox is opened.
    /// </summary>
    public bool StartWithLaunchBox { get; init; } = true;

    /// <summary>Start the app when Windows starts. Off by default.</summary>
    public bool StartWithWindows { get; init; }

    /// <summary>Offer pre-release versions when checking for updates (all 0.x releases are pre-releases).</summary>
    public bool IncludePreReleaseUpdates { get; init; } = true;

    /// <summary>Write debug-level log entries.</summary>
    public bool DebugLogging { get; init; }

    /// <summary>
    /// Troubleshooting: measure DOSBox (SDL 1.2) games while they run (frame timing, emulation stalls,
    /// sound dropouts, where a stalled game is stuck) and write it to game-timing.log every 10 seconds.
    /// Off by default.
    /// </summary>
    public bool GameTimingLog { get; init; }

    /// <summary>Default presentation for games with no override.</summary>
    public WindowPresentation DefaultPresentation { get; init; } = WindowPresentation.Fullscreen;

    /// <summary>
    /// How long to wait for a game's main window after launch. eXo games may show a console menu
    /// first, so this is generous; searching is cheap.
    /// </summary>
    public int WindowSearchTimeoutSeconds { get; init; } = 180;

    /// <summary>
    /// Experimental, off by default. Makes the game monitor the Windows primary display while a game
    /// runs. Windows then rearranges other windows (LaunchBox included) and keeps re-positioning them
    /// for the whole game, which in practice moved LaunchBox and the game to the wrong places
    /// (see docs/known-limitations.md). Kept only for setups where it is known to behave.
    /// </summary>
    public bool MakeGameMonitorPrimary { get; init; }

    /// <summary>Re-apply placement if the emulator moves its own window off the game monitor.</summary>
    public bool KeepWindowOnGameMonitor { get; init; } = true;

    public List<MonitorModeSetting> MonitorModes { get; init; } = [];

    public List<PlatformOverride> PlatformOverrides { get; init; } = [];

    public List<GameOverride> GameOverrides { get; init; } = [];

    /// <summary>Games launched recently (newest first), so per-game overrides can be picked from a list.</summary>
    public List<RecentGame> RecentGames { get; init; } = [];

    /// <summary>Maximum number of <see cref="RecentGames"/> kept.</summary>
    public const int MaxRecentGames = 30;

    /// <summary>Returns settings with <paramref name="game"/> moved to the front of the recent list.</summary>
    public AppSettings WithRecentGame(RecentGame game)
    {
        ArgumentNullException.ThrowIfNull(game);
        if (string.IsNullOrWhiteSpace(game.GameId))
        {
            return this;
        }

        var list = new List<RecentGame> { game };
        list.AddRange(RecentGames.Where(g => !string.Equals(g.GameId, game.GameId, StringComparison.OrdinalIgnoreCase)));
        return this with { RecentGames = list.Take(MaxRecentGames).ToList() };
    }

    /// <summary>
    /// User-defined emulator rules. They are checked before the built-in rules, so a user rule
    /// can override a built-in one. Built-ins are not stored, so app updates can improve them.
    /// </summary>
    public List<EmulatorProfile> CustomEmulatorProfiles { get; init; } = [];

    /// <summary>User rules first, then the built-in defaults.</summary>
    public IReadOnlyList<EmulatorProfile> EffectiveEmulatorProfiles() =>
        [.. CustomEmulatorProfiles.Where(p => p.Enabled), .. EmulatorProfile.Defaults()];

    /// <summary>Returns the mode-switch setting for a monitor, if one is enabled.</summary>
    public MonitorModeSetting? FindEnabledModeSetting(MonitorInfo monitor)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        return MonitorModes.FirstOrDefault(m =>
            m.Enabled && string.Equals(m.Monitor.DevicePath, monitor.DevicePath, StringComparison.OrdinalIgnoreCase));
    }
}
