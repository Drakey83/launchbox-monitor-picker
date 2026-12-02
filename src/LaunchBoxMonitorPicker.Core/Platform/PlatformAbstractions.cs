using LaunchBoxMonitorPicker.Core.Geometry;
using LaunchBoxMonitorPicker.Core.Monitors;
using LaunchBoxMonitorPicker.Core.Settings;

namespace LaunchBoxMonitorPicker.Core.Platform;

// Everything Core needs from the operating system goes through these interfaces. The real
// implementations live in LaunchBoxMonitorPicker.Win32; tests use fakes.

/// <summary>Enumerates attached monitors.</summary>
public interface IMonitorService
{
    /// <summary>Monitors currently attached to the desktop. Never throws; returns an empty list on failure.</summary>
    IReadOnlyList<MonitorInfo> GetMonitors();
}

/// <summary>A snapshot of one top-level window.</summary>
public sealed record WindowInfo
{
    public required nint Handle { get; init; }

    public int ProcessId { get; init; }

    public string ClassName { get; init; } = string.Empty;

    public string Title { get; init; } = string.Empty;

    public PixelRect Bounds { get; init; }

    public bool IsVisible { get; init; }

    public bool IsMinimized { get; init; }

    public bool IsMaximized { get; init; }

    /// <summary>Has an owner window (dialogs and tool palettes usually do).</summary>
    public bool IsOwned { get; init; }

    /// <summary>Has the WS_EX_TOOLWINDOW extended style.</summary>
    public bool IsToolWindow { get; init; }

    /// <summary>Has a caption or sizing border (i.e. is a normal framed window).</summary>
    public bool HasFrame { get; init; }

    /// <summary>Has the WS_EX_TOPMOST extended style (stays above normal windows and the taskbar).</summary>
    public bool IsTopmost { get; init; }

    public bool IsForeground { get; init; }
}

/// <summary>Reads and manipulates top-level windows. Every call must return promptly, even for hung windows.</summary>
public interface IWindowService
{
    IReadOnlyList<WindowInfo> GetTopLevelWindows();

    /// <summary>Fresh snapshot of one window, or null if it no longer exists.</summary>
    WindowInfo? GetWindow(nint handle);

    /// <summary>Asks the window to move/resize. Asynchronous: never blocks on the target window. Returns false if the request failed.</summary>
    bool SetBounds(nint handle, PixelRect bounds);

    /// <summary>Un-minimizes / un-maximizes the window (asynchronously).</summary>
    bool ShowNormal(nint handle);

    /// <summary>Maximizes the window (asynchronously).</summary>
    bool Maximize(nint handle);

    /// <summary>Removes the caption and borders so the window can fill a monitor edge to edge.</summary>
    bool RemoveFrame(nint handle);

    /// <summary>Raises the window to the top of the z-order without activating it or taking focus.</summary>
    bool Raise(nint handle);

    /// <summary>
    /// Puts the window in (or takes it out of) the always-on-top band without activating it. A
    /// fullscreen game is made topmost so it also covers the taskbar on the game monitor.
    /// </summary>
    bool SetTopmost(nint handle, bool topmost);

    /// <summary>
    /// Delivers the emulator's fullscreen hotkey to the window. Brings it to the foreground first;
    /// returns false if it could not be made the foreground window (keys would go elsewhere).
    /// </summary>
    bool SendHotkey(nint handle, FullscreenHotkey hotkey);

    /// <summary>
    /// Presses Enter in a dialog (its default button). Only used for an emulator's own notice that
    /// the fullscreen hotkey just caused, such as 86Box/PCBox's "Entering fullscreen mode".
    /// </summary>
    bool PressEnter(nint handle);
}

/// <summary>One entry of a process snapshot.</summary>
public readonly record struct ProcessEntry(int ProcessId, int ParentProcessId, string ExecutableName);

/// <summary>Reads the process list.</summary>
public interface IProcessService
{
    /// <summary>Cheap snapshot of all processes (no per-process handles opened).</summary>
    IReadOnlyList<ProcessEntry> GetProcesses();

    /// <summary>Full image path, or null if the process is gone or inaccessible.</summary>
    string? GetExecutablePath(int processId);

    /// <summary>Creation time, or null if the process is gone or inaccessible.</summary>
    DateTimeOffset? GetStartTime(int processId);
}

/// <summary>Changes and restores monitor display modes. Changes are dynamic (never written to the registry).</summary>
public interface IDisplayModeService
{
    /// <summary>Sets a mode on the monitor with the given GDI device name. Returns false if the driver refused it.</summary>
    bool TrySetMode(string gdiDeviceName, DisplayMode mode);

    /// <summary>Returns the monitor to the mode stored in the registry (the user's normal mode).</summary>
    bool RestoreDefaultMode(string gdiDeviceName);
}

public enum NotificationLevel
{
    Info,
    Warning,
    Error,
}

/// <summary>
/// Changes which monitor is the Windows primary display. Changes are temporary (not saved to the
/// display database), so a reboot always returns to the user's own layout.
/// </summary>
public interface IDisplayTopologyService
{
    /// <summary>Makes the monitor with this GDI device name the primary display, keeping the arrangement. Returns false on failure.</summary>
    bool TryMakePrimary(string gdiDeviceName);

    /// <summary>Re-applies the user's saved display layout (undoing <see cref="TryMakePrimary"/>).</summary>
    bool RestoreSavedLayout();
}

/// <summary>Shows a short tray notification.</summary>
public interface INotificationService
{
    void Notify(string title, string message, NotificationLevel level = NotificationLevel.Info);
}

/// <summary>
/// A black, click-through, never-activated window that covers a monitor behind a game whose window
/// cannot be resized (SDL 1.2 emulators lock their window to the video mode). It makes the game
/// look fullscreen, letterboxed, instead of showing the desktop around it.
/// </summary>
public interface IBackdropService
{
    /// <summary>Shows a backdrop over <paramref name="bounds"/>, placed just below <paramref name="gameWindow"/>. Dispose to remove it.</summary>
    IDisposable Show(PixelRect bounds, nint gameWindow);
}

/// <summary>
/// Records where the app is and whether the LaunchBox plugin may start it (see
/// <see cref="Ipc.HelperRegistration"/>).
/// </summary>
public interface IHelperRegistration
{
    void Register(string executablePath, bool startWithLaunchBox);
}

/// <summary>
/// Makes every window a game creates appear on the game monitor from the moment it is created (a
/// window-creation hook in the game's processes and their console). Reference counted.
/// </summary>
public interface IWindowCreationGuard
{
    /// <summary>Activates the guard for <paramref name="target"/>. Returns false if it could not be activated.</summary>
    bool Start(MonitorInfo target);

    void Stop();
}

/// <summary>Registers the app to start when the user signs in to Windows.</summary>
public interface IStartupRegistration
{
    bool IsEnabled();

    void SetEnabled(bool enabled);
}

/// <summary>Starts processes.</summary>
public interface IProcessLauncher
{
    /// <summary>Starts an executable. Returns the process id, or null if it failed to start.</summary>
    int? Start(string executablePath, string arguments, string workingDirectory);
}
