using LaunchBoxMonitorPicker.Core.Monitors;

namespace LaunchBoxMonitorPicker.Core.Routing;

/// <summary>
/// Environment variables that make emulators open their window directly on the game monitor, so a
/// game never appears on the main screen first. Verified on real eXo builds: DOSBox 0.74, DOSBox ECE
/// and DOSBox-X (SDL 1.2) honour SDL_VIDEO_WINDOW_POS; DOSBox Staging honours
/// DOSBOX_SDL_WINDOW_POSITION. Emulators that ignore both are still moved after they open.
/// </summary>
public static class LaunchEnvironment
{
    public const string SdlWindowPosition = "SDL_VIDEO_WINDOW_POS";
    public const string SdlCentered = "SDL_VIDEO_CENTERED";
    public const string StagingWindowPosition = "DOSBOX_SDL_WINDOW_POSITION";

    /// <summary>Marks the game's processes for the window-creation hook: the game monitor as "x,y,width,height".</summary>
    public const string GameRect = "LBMP_GAME_RECT";

    /// <summary>The game monitor's GDI device name, so the hook can redirect display-mode changes to it.</summary>
    public const string GameDevice = "LBMP_GAME_DEVICE";

    /// <summary>"1" turns on the hook's game timing measurements (game-timing.log); absent = off.</summary>
    public const string Diagnostics = "LBMP_DIAGNOSTICS";

    /// <summary>Inset from the monitor's corner, so the window's title bar is on the monitor too.</summary>
    public const int Inset = 32;

    public static IReadOnlyDictionary<string, string?> For(MonitorInfo target, bool gameTimingLog = false)
    {
        ArgumentNullException.ThrowIfNull(target);
        var position = $"{target.Bounds.X + Inset},{target.Bounds.Y + Inset}";
        return new Dictionary<string, string?>
        {
            [SdlWindowPosition] = position,
            [StagingWindowPosition] = position,

            // SDL 1.2 ignores the position when this is set.
            [SdlCentered] = null,

            [GameRect] = $"{target.Bounds.X},{target.Bounds.Y},{target.Bounds.Width},{target.Bounds.Height}",
            [GameDevice] = target.GdiDeviceName,

            // Cleared when off, so a value left in LaunchBox's environment is never inherited.
            [Diagnostics] = gameTimingLog ? "1" : null,
        };
    }
}
