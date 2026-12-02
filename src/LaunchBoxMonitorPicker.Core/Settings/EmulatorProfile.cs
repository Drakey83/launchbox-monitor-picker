namespace LaunchBoxMonitorPicker.Core.Settings;

/// <summary>How an emulator is made fullscreen on the game monitor.</summary>
public enum FullscreenMethod
{
    /// <summary>
    /// Remove the window frame and size the window to fill the monitor. Works for every emulator,
    /// including SDL 1.2 builds whose own fullscreen always uses the primary monitor.
    /// </summary>
    Borderless,

    /// <summary>
    /// Move the window, then press the emulator's own fullscreen hotkey so it goes fullscreen on
    /// the monitor it is now on. Used for emulators whose fullscreen follows the window (SDL 2).
    /// Falls back to <see cref="Borderless"/> if the key cannot be delivered.
    /// </summary>
    NativeHotkey,

    /// <summary>Only move the window; never change its size or style.</summary>
    MoveOnly,
}

/// <summary>Keyboard shortcut that an emulator uses to toggle fullscreen.</summary>
public enum FullscreenHotkey
{
    None,
    AltEnter,
    F,
    CtrlAltPageUp,
}

/// <summary>Rules that recognise one emulator family and say how to present it.</summary>
public sealed record EmulatorProfile
{
    public string Name { get; init; } = string.Empty;

    /// <summary>
    /// Executable patterns, case-insensitive, '*' and '?' wildcards allowed. A pattern without a
    /// backslash matches the file name only; a pattern with one matches the full path (for example
    /// <c>*\staging*\dosbox.exe</c>, because eXo ships DOSBox Staging as plain dosbox.exe).
    /// Profiles are checked in order and the first match wins.
    /// </summary>
    public List<string> ExecutablePatterns { get; init; } = [];

    /// <summary>Optional window class name patterns, '*' wildcards allowed. Empty = any class.</summary>
    public List<string> WindowClassPatterns { get; init; } = [];

    public FullscreenMethod Fullscreen { get; init; } = FullscreenMethod.Borderless;

    /// <summary>Hotkey that toggles the emulator's own fullscreen (also used to leave fullscreen on the wrong monitor).</summary>
    public FullscreenHotkey Hotkey { get; init; } = FullscreenHotkey.None;

    /// <summary>
    /// Titles of notices the emulator shows when its fullscreen hotkey is used (86Box/PCBox: "Entering
    /// fullscreen mode", every launch, because eXo copies a fresh config each time). The app confirms
    /// them with Enter right after it sent the hotkey, so the game is not left behind a dialog.
    /// </summary>
    public List<string> FullscreenNoticeTitles { get; init; } = [];

    public bool Enabled { get; init; } = true;

    public bool MatchesExecutable(string executablePath)
    {
        if (string.IsNullOrEmpty(executablePath))
        {
            return false;
        }

        var fileName = Path.GetFileName(executablePath);
        return ExecutablePatterns.Any(p =>
            p.Contains('\\', StringComparison.Ordinal)
                ? WildcardMatcher.IsMatch(executablePath, p)
                : WildcardMatcher.IsMatch(fileName, p));
    }

    public bool MatchesWindowClass(string className) =>
        WindowClassPatterns.Count == 0 || WindowClassPatterns.Any(p => WildcardMatcher.IsMatch(className, p));

    /// <summary>
    /// Built-in profiles for the emulators eXo and typical LaunchBox setups use. Anything not
    /// listed still works through the generic window matcher with borderless fullscreen.
    /// </summary>
    public static List<EmulatorProfile> Defaults() =>
    [
        new()
        {
            // eXo ships Staging as ...\emulators\dosbox\staging0.8x\dosbox.exe. SDL 2: fullscreen follows the window.
            Name = "DOSBox Staging",
            ExecutablePatterns = [@"*\staging*\dosbox*.exe", "dosbox_staging*.exe", "dosbox-staging*.exe"],
            Fullscreen = FullscreenMethod.NativeHotkey,
            Hotkey = FullscreenHotkey.AltEnter,
        },
        new()
        {
            Name = "DOSBox-X (SDL 1.2 builds)",
            ExecutablePatterns = ["dosbox-x*sdl1*.exe"],
            Fullscreen = FullscreenMethod.Borderless,
            Hotkey = FullscreenHotkey.AltEnter,
        },
        new()
        {
            Name = "DOSBox-X",
            ExecutablePatterns = ["dosbox-x*.exe", "dosbox_x*.exe", @"*\dosbox\x\dosbox*.exe", @"*\dosbox\x2\dosbox*.exe", @"*\dosbox\x98\dosbox*.exe"],
            Fullscreen = FullscreenMethod.NativeHotkey,
            Hotkey = FullscreenHotkey.AltEnter,
        },
        new()
        {
            // SDL 1.2 builds: DOSBox 0.74, ECE, SVN-Daum, GunStick, tc_dosbox, 0.63/0.73 and other forks.
            // Their own fullscreen always uses the primary monitor, so borderless is used.
            Name = "DOSBox (SDL 1.2 builds)",
            ExecutablePatterns = ["dosbox*.exe"],
            Fullscreen = FullscreenMethod.Borderless,
            Hotkey = FullscreenHotkey.AltEnter,
        },
        new()
        {
            Name = "ScummVM",
            ExecutablePatterns = ["scummvm*.exe"],
            Fullscreen = FullscreenMethod.NativeHotkey,
            Hotkey = FullscreenHotkey.AltEnter,
        },
        new()
        {
            Name = "RetroArch",
            ExecutablePatterns = ["retroarch*.exe"],
            Fullscreen = FullscreenMethod.Borderless,
            Hotkey = FullscreenHotkey.F,
        },
        new()
        {
            Name = "MAME",
            ExecutablePatterns = ["mame*.exe", "groovymame*.exe"],
            Fullscreen = FullscreenMethod.Borderless,
            Hotkey = FullscreenHotkey.AltEnter,
        },
        new()
        {
            // Qt: the window holds a menu bar and status bar, and resizes itself with the guest's video
            // mode, so stretching it is not fullscreen. Their own fullscreen (Ctrl+Alt+PgUp) uses the
            // monitor the window is on and scales the guest screen to it.
            Name = "86Box / PCBox",
            ExecutablePatterns = ["86box*.exe", "pcbox*.exe"],
            Fullscreen = FullscreenMethod.NativeHotkey,
            Hotkey = FullscreenHotkey.CtrlAltPageUp,
            FullscreenNoticeTitles = ["Entering fullscreen mode"],
        },
        new()
        {
            Name = "DREAMM",
            ExecutablePatterns = ["dreamm*.exe"],
            Fullscreen = FullscreenMethod.NativeHotkey,
            Hotkey = FullscreenHotkey.AltEnter,
        },
    ];
}
