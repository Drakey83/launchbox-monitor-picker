using LaunchBoxMonitorPicker.Core.Platform;
using LaunchBoxMonitorPicker.Core.Settings;

namespace LaunchBoxMonitorPicker.Core.Tracking;

/// <summary>A window picked as a game's main window, with the emulator rule that matched it (if any).</summary>
public sealed record WindowCandidate(WindowInfo Window, EmulatorProfile? Profile, string ExecutablePath, int Score);

/// <summary>Decides which of a game's windows is the main game window.</summary>
public static class WindowMatcher
{
    /// <summary>Smallest window treated as a game window. Smaller ones are splash screens, prompts or tool windows.</summary>
    public const int MinimumWidth = 200;

    public const int MinimumHeight = 150;

    /// <summary>Window classes that are never the game: consoles, standard dialogs, IME and tooltip windows.</summary>
    private static readonly string[] ExcludedClassPatterns =
    [
        "ConsoleWindowClass",
        "CASCADIA_HOSTING_WINDOW_CLASS",
        "PseudoConsoleWindow",
        "#32770",
        "tooltips_class32",
        "IME",
        "MSCTFIME UI",
        "SysShadow",
        "Shell_TrayWnd",
    ];

    /// <summary>True when the window could be a game's main window at all.</summary>
    public static bool IsCandidate(WindowInfo window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (!window.IsVisible || window.IsOwned || window.IsToolWindow)
        {
            return false;
        }

        if (ExcludedClassPatterns.Any(p => WildcardMatcher.IsMatch(window.ClassName, p)))
        {
            return false;
        }

        // Minimized windows report a parked position; accept them and restore before moving.
        return window.IsMinimized || (window.Bounds.Width >= MinimumWidth && window.Bounds.Height >= MinimumHeight);
    }

    /// <summary>Finds the emulator rule for an executable, first match wins.</summary>
    public static EmulatorProfile? FindProfile(string executablePath, string className, IReadOnlyList<EmulatorProfile> profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        return profiles.FirstOrDefault(p => p.Enabled && p.MatchesExecutable(executablePath) && p.MatchesWindowClass(className));
    }

    /// <summary>
    /// Picks the best main-window candidate among windows owned by the game's processes.
    /// Known emulators win over unknown programs; SDL windows over other classes; then larger windows.
    /// </summary>
    public static WindowCandidate? SelectMainWindow(
        IReadOnlyList<WindowInfo> windows,
        IReadOnlySet<int> gameProcessIds,
        Func<int, string?> executablePathLookup,
        IReadOnlyList<EmulatorProfile> profiles)
    {
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(gameProcessIds);
        ArgumentNullException.ThrowIfNull(executablePathLookup);

        WindowCandidate? best = null;
        var pathCache = new Dictionary<int, string>();
        foreach (var window in windows)
        {
            if (!gameProcessIds.Contains(window.ProcessId) || !IsCandidate(window))
            {
                continue;
            }

            if (!pathCache.TryGetValue(window.ProcessId, out var path))
            {
                path = executablePathLookup(window.ProcessId) ?? string.Empty;
                pathCache[window.ProcessId] = path;
            }

            var profile = FindProfile(path, window.ClassName, profiles);
            var score = Score(window, profile);
            if (best is null || score > best.Score ||
                (score == best.Score && window.Bounds.Area > best.Window.Bounds.Area))
            {
                best = new WindowCandidate(window, profile, path, score);
            }
        }

        return best;
    }

    private static int Score(WindowInfo window, EmulatorProfile? profile)
    {
        var score = 0;
        if (profile is not null)
        {
            score += 100;
        }

        if (window.ClassName.StartsWith("SDL_app", StringComparison.OrdinalIgnoreCase))
        {
            score += 20;
        }

        if (!string.IsNullOrWhiteSpace(window.Title))
        {
            score += 1;
        }

        return score;
    }
}
