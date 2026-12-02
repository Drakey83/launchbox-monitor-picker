using LaunchBoxMonitorPicker.Core.Geometry;
using LaunchBoxMonitorPicker.Core.Monitors;
using LaunchBoxMonitorPicker.Core.Platform;
using LaunchBoxMonitorPicker.Core.Settings;
using LaunchBoxMonitorPicker.Core.Tracking;
using Microsoft.Extensions.Logging;

namespace LaunchBoxMonitorPicker.Core.Routing;

public enum GameSessionState
{
    /// <summary>Waiting for the game's main window to appear.</summary>
    WaitingForWindow,

    /// <summary>A window was found; its fullscreen state on the wrong monitor is being undone.</summary>
    LeavingFullscreen,

    /// <summary>A move was requested; waiting to confirm the window arrived.</summary>
    Moving,

    /// <summary>The emulator's fullscreen hotkey was sent; waiting to confirm it went fullscreen on the target.</summary>
    AwaitingNativeFullscreen,

    /// <summary>The window is on the target monitor. Watching it until the game exits.</summary>
    Placed,

    /// <summary>Gave up placing the window (timeout or repeated failure). The game is left where it is.</summary>
    GaveUp,

    /// <summary>The game exited. Nothing more to do except cleanup by the engine.</summary>
    Ended,
}

/// <summary>Tuning values for <see cref="GameSession"/>. Defaults suit real emulators; tests shorten them.</summary>
public sealed record GameSessionOptions
{
    public TimeSpan WindowSearchTimeout { get; init; } = TimeSpan.FromMinutes(3);

    /// <summary>How long a candidate must stay the best candidate before it is moved (skips splash screens).</summary>
    public TimeSpan WindowStableFor { get; init; } = TimeSpan.FromMilliseconds(400);

    /// <summary>How long to wait for a requested move to take effect before retrying.</summary>
    public TimeSpan MoveVerifyTimeout { get; init; } = TimeSpan.FromSeconds(2);

    public int MaxMoveAttempts { get; init; } = 3;

    /// <summary>How long after a borderless move a window that reached the monitor but kept its size is treated as size-locked.</summary>
    public TimeSpan SizeLockDetectDelay { get; init; } = TimeSpan.FromMilliseconds(900);

    public TimeSpan LeaveFullscreenTimeout { get; init; } = TimeSpan.FromSeconds(2);

    public TimeSpan NativeFullscreenTimeout { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// How long a window must stay windowed on the game monitor before the emulator's fullscreen
    /// hotkey is sent. An emulator set to start fullscreen (eXo's ScummVM with -f) may still be
    /// getting there; the hotkey would then toggle it back to a window.
    /// </summary>
    public TimeSpan NativeHotkeyDelay { get; init; } = TimeSpan.FromSeconds(1.5);

    /// <summary>How long all game processes must be gone before the session ends on its own.</summary>
    public TimeSpan ProcessGoneGrace { get; init; } = TimeSpan.FromSeconds(2);

    public bool KeepWindowOnTarget { get; init; } = true;

    /// <summary>Upper bound on corrections while placed, so we never fight an emulator forever.</summary>
    public int MaxCorrections { get; init; } = 20;

    public TimeSpan CorrectionInterval { get; init; } = TimeSpan.FromMilliseconds(750);
}

/// <summary>
/// The launch/exit state machine for one game. Driven by <see cref="Tick"/>, which the engine calls
/// a few times per second. Every OS interaction goes through Core interfaces, and every wait has a
/// timeout: if anything fails, the game is left where it opened and the failure is logged.
/// </summary>
public sealed class GameSession
{
    private readonly RoutePlan _plan;
    private readonly IWindowService _windows;
    private readonly IProcessService _processes;
    private readonly IMonitorService _monitors;
    private readonly IReadOnlyList<EmulatorProfile> _profiles;
    private readonly GameSessionOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly ProcessTreeTracker _tracker;
    private readonly DateTimeOffset _createdAt;

    private DateTimeOffset _stateEnteredAt;
    private nint _candidateHandle;
    private DateTimeOffset _candidateSince;
    private WindowCandidate? _game;
    private PixelRect _expectedBounds;
    private bool _wantFullscreen;
    private bool _usingBorderless;
    private int _moveAttempts;
    private int _corrections;
    private DateTimeOffset _lastCorrectionAt;
    private DateTimeOffset? _processesGoneSince;
    private volatile bool _endRequested;
    private long _launchBoxExitedTicks; // UTC ticks; 0 until LaunchBox reports the exit (set from the pipe thread)
    private bool _loggedHandOff;
    private bool _fullscreensItself; // a window of this game filled the game monitor without our hotkey
    private DateTimeOffset? _fullscreenHotkeySentAt;
    private readonly Dictionary<nint, int> _noticePresses = [];

    /// <summary>How long after the fullscreen hotkey the emulator's fullscreen notice is confirmed.</summary>
    private static readonly TimeSpan NoticeWindow = TimeSpan.FromSeconds(15);
    private volatile bool _suspended;
    private bool _sizeLocked;
    private IDisposable? _backdrop;
    private nint _topmostWindow;
    private bool _reassertedTopmost;
    private (int Width, int Height) _lastCorrectionSize;

    /// <summary>
    /// Shows a black backdrop behind games whose window size cannot be changed. Optional; without
    /// one, such games are simply centred on the game monitor.
    /// </summary>
    public IBackdropService? Backdrop { get; init; }

    public GameSession(
        string title,
        int launchBoxProcessId,
        DateTimeOffset launchStartedUtc,
        RoutePlan plan,
        IWindowService windows,
        IProcessService processes,
        IMonitorService monitors,
        IReadOnlyList<EmulatorProfile> profiles,
        GameSessionOptions options,
        TimeProvider time,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(processes);
        Title = title;
        LaunchBoxProcessId = launchBoxProcessId;
        _plan = plan;
        _windows = windows;
        _processes = processes;
        _monitors = monitors;
        _profiles = profiles;
        _options = options;
        _time = time;
        _logger = logger;
        _createdAt = time.GetUtcNow();
        _stateEnteredAt = _createdAt;
        _tracker = new ProcessTreeTracker(launchBoxProcessId, launchStartedUtc, processes.GetStartTime);
    }

    public string Title { get; }

    public int LaunchBoxProcessId { get; }

    public GameSessionState State { get; private set; } = GameSessionState.WaitingForWindow;

    /// <summary>When the session entered its current state.</summary>
    public DateTimeOffset StateEnteredAt => _stateEnteredAt;

    public RoutePlan Plan => _plan;

    /// <summary>The window being managed, once found.</summary>
    public nint GameWindow => _game?.Window.Handle ?? 0;

    public string? EmulatorName => _game?.Profile?.Name;

    /// <summary>When true, the session keeps tracking the game (for exit) but makes no window changes.</summary>
    public bool Suspended
    {
        get => _suspended;
        set => _suspended = value;
    }

    public bool IsEnded => State == GameSessionState.Ended;

    /// <summary>Ends the session at the next tick, whatever is still running.</summary>
    public void RequestEnd() => _endRequested = true;

    /// <summary>
    /// LaunchBox reported that the process it started has exited. Usually the game is over, but some
    /// launchers hand off and exit early: eXo's Windows 9x script runs <c>start dosbox-x.exe</c> and
    /// ends while Windows 98 is still booting. If processes the launch started are still running, the
    /// session keeps following them and ends when they are gone (or no window ever appears).
    /// </summary>
    public void LaunchBoxReportedExit() => Interlocked.CompareExchange(ref _launchBoxExitedTicks, _time.GetUtcNow().UtcTicks, 0);

    /// <summary>Advances the state machine. Never throws for OS failures.</summary>
    public void Tick()
    {
        if (State == GameSessionState.Ended)
        {
            return;
        }

        var now = _time.GetUtcNow();
        var snapshot = _processes.GetProcesses();
        _tracker.Update(snapshot);

        if (_endRequested || AllGameProcessesGone(snapshot, now))
        {
            Transition(GameSessionState.Ended, _endRequested ? "LaunchBox reported the game exited" : "all game processes exited");
            return;
        }

        var exitedTicks = Interlocked.Read(ref _launchBoxExitedTicks);
        if (exitedTicks != 0 && LaunchBoxExitEndsSession(snapshot, now, new DateTimeOffset(exitedTicks, TimeSpan.Zero)))
        {
            return;
        }

        if (!_tracker.HasSeenGameProcess && now - _createdAt > _options.WindowSearchTimeout)
        {
            // Nothing was ever launched that we could see; end so any mode switch is restored.
            Transition(GameSessionState.Ended, "no game process was ever seen");
            return;
        }

        if (Suspended)
        {
            return;
        }

        ConfirmFullscreenNotice(now);

        switch (State)
        {
            case GameSessionState.WaitingForWindow:
                TickWaiting(now);
                break;
            case GameSessionState.LeavingFullscreen:
                TickLeavingFullscreen(now);
                break;
            case GameSessionState.Moving:
                TickMoving(now);
                break;
            case GameSessionState.AwaitingNativeFullscreen:
                TickAwaitingNativeFullscreen(now);
                break;
            case GameSessionState.Placed:
                TickPlaced(now);
                break;
            case GameSessionState.GaveUp:
            case GameSessionState.Ended:
            default:
                break;
        }
    }

    /// <summary>
    /// 86Box/PCBox show "Entering fullscreen mode" (with OK) when their fullscreen hotkey is used, and
    /// with eXo's freshly copied config they show it every time. It is a result of our hotkey, so it is
    /// confirmed here: only a window of the game, with exactly a title the profile lists, shortly after
    /// the hotkey, at most a few presses each.
    /// </summary>
    private void ConfirmFullscreenNotice(DateTimeOffset now)
    {
        var titles = _game?.Profile?.FullscreenNoticeTitles;
        if (_fullscreenHotkeySentAt is not { } sentAt || titles is not { Count: > 0 } || now - sentAt > NoticeWindow)
        {
            return;
        }

        foreach (var window in _windows.GetTopLevelWindows())
        {
            if (!window.IsVisible || !_tracker.TrackedProcessIds.Contains(window.ProcessId) ||
                !titles.Contains(window.Title, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            var presses = _noticePresses.GetValueOrDefault(window.Handle);
            if (presses >= 3)
            {
                continue;
            }

            _noticePresses[window.Handle] = presses + 1;
            _logger.LogInformation("[{Game}] Confirming the emulator's '{Title}' notice", Title, window.Title);
            _windows.PressEnter(window.Handle);
        }
    }

    /// <summary>Handles LaunchBox's exit report; true when the session ended because of it.</summary>
    private bool LaunchBoxExitEndsSession(IReadOnlyList<ProcessEntry> snapshot, DateTimeOffset now, DateTimeOffset exitedAt)
    {
        if (_tracker.AliveProcesses(snapshot).Count == 0)
        {
            Transition(GameSessionState.Ended, "LaunchBox reported the game exited");
            return true;
        }

        if (!_loggedHandOff)
        {
            _loggedHandOff = true;
            _logger.LogInformation(
                "[{Game}] LaunchBox reported the game exited, but the launcher left it running ({Processes}); following it until it closes",
                Title, string.Join(", ", _tracker.AliveProcesses(snapshot).Select(p => p.ExecutableName).Distinct(StringComparer.OrdinalIgnoreCase)));
        }

        // Something left behind that never shows a game window (a helper, not a game): don't hold
        // the game monitor for it forever.
        if (_game is null && now - exitedAt > _options.WindowSearchTimeout)
        {
            Transition(GameSessionState.Ended, "LaunchBox reported the game exited and no game window appeared");
            return true;
        }

        return false;
    }

    private bool AllGameProcessesGone(IReadOnlyList<ProcessEntry> snapshot, DateTimeOffset now)
    {
        if (!_tracker.HasSeenGameProcess || _tracker.AliveProcesses(snapshot).Count > 0)
        {
            _processesGoneSince = null;
            return false;
        }

        _processesGoneSince ??= now;
        return now - _processesGoneSince.Value >= _options.ProcessGoneGrace;
    }

    private void TickWaiting(DateTimeOffset now)
    {
        if (now - _stateEnteredAt > _options.WindowSearchTimeout)
        {
            Transition(GameSessionState.GaveUp, $"no game window appeared within {_options.WindowSearchTimeout.TotalSeconds:0}s; leaving the game where it is");
            return;
        }

        var candidate = WindowMatcher.SelectMainWindow(
            _windows.GetTopLevelWindows(), _tracker.TrackedProcessIds, _processes.GetExecutablePath, _profiles);
        if (candidate is null)
        {
            _candidateHandle = 0;
            return;
        }

        if (candidate.Window.Handle != _candidateHandle)
        {
            _candidateHandle = candidate.Window.Handle;
            _candidateSince = now;
            return;
        }

        if (now - _candidateSince < _options.WindowStableFor)
        {
            return;
        }

        _game = candidate;
        _logger.LogInformation(
            "Found game window for {Game}: '{Title}' class {Class} from {Exe} ({Emulator})",
            Title, candidate.Window.Title, candidate.Window.ClassName, candidate.ExecutablePath, candidate.Profile?.Name ?? "unknown emulator");
        BeginPlacement(candidate.Window, now);
    }

    private void BeginPlacement(WindowInfo window, DateTimeOffset now)
    {
        var target = CurrentTarget();
        if (target is null)
        {
            Transition(GameSessionState.GaveUp, "the target monitor is no longer attached");
            return;
        }

        _wantFullscreen = _plan.Presentation == WindowPresentation.Fullscreen &&
                          _game?.Profile?.Fullscreen != FullscreenMethod.MoveOnly;
        _moveAttempts = 0;

        // Already exactly where we want it (e.g. emulator remembered its position)?
        if (_wantFullscreen && IsFullscreenOn(window, target))
        {
            _fullscreensItself = true;
            Transition(GameSessionState.Placed, "window already fills the game monitor");
            return;
        }

        // Fullscreen on some other monitor: leave fullscreen first, using the emulator's own hotkey.
        var fullscreenOn = MonitorFilledBy(window.Bounds);
        if (fullscreenOn is not null && !string.Equals(fullscreenOn.DevicePath, target.DevicePath, StringComparison.OrdinalIgnoreCase))
        {
            var hotkey = _game?.Profile?.Hotkey ?? FullscreenHotkey.None;
            if (hotkey != FullscreenHotkey.None && _windows.SendHotkey(window.Handle, hotkey))
            {
                Transition(GameSessionState.LeavingFullscreen, $"window is fullscreen on {fullscreenOn.DisplayLabel}; sent {hotkey} to leave fullscreen");
                return;
            }

            _logger.LogInformation("Window is fullscreen on another monitor and cannot be toggled; moving it borderless");
        }

        RequestMove(window, target, now);
    }

    private void TickLeavingFullscreen(DateTimeOffset now)
    {
        var window = RefreshGameWindow();
        if (window is null)
        {
            return;
        }

        var stillFullscreen = MonitorFilledBy(window.Bounds) is not null;
        if (stillFullscreen && now - _stateEnteredAt < _options.LeaveFullscreenTimeout)
        {
            return;
        }

        var target = CurrentTarget();
        if (target is null)
        {
            Transition(GameSessionState.GaveUp, "the target monitor is no longer attached");
            return;
        }

        RequestMove(window, target, now);
    }

    private void RequestMove(WindowInfo window, MonitorInfo target, DateTimeOffset now)
    {
        _moveAttempts++;
        if (window.IsMinimized || window.IsMaximized)
        {
            _windows.ShowNormal(window.Handle);
        }

        var method = _game?.Profile?.Fullscreen ?? FullscreenMethod.Borderless;
        if (_wantFullscreen && (method == FullscreenMethod.Borderless || _usingBorderless))
        {
            _usingBorderless = true;
            _windows.RemoveFrame(window.Handle);
            _expectedBounds = target.Bounds;
        }
        else
        {
            // Windowed (or a first step before the native fullscreen hotkey): keep the size, centre it.
            var size = window.IsMinimized || window.Bounds.IsEmpty
                ? new PixelRect(0, 0, Math.Min(1024, target.WorkArea.Width), Math.Min(768, target.WorkArea.Height))
                : window.Bounds;
            var area = target.WorkArea.IsEmpty ? target.Bounds : target.WorkArea;
            _expectedBounds = size.CenteredIn(area);
        }

        if (!_windows.SetBounds(window.Handle, _expectedBounds))
        {
            _logger.LogWarning("Move request for {Game} failed (attempt {Attempt})", Title, _moveAttempts);
        }

        Transition(GameSessionState.Moving, $"moving window to {_expectedBounds} on {target.DisplayLabel} (attempt {_moveAttempts})");
    }

    private void TickMoving(DateTimeOffset now)
    {
        var window = RefreshGameWindow();
        if (window is null)
        {
            return;
        }

        var target = CurrentTarget();
        if (target is null)
        {
            Transition(GameSessionState.GaveUp, "the target monitor is no longer attached");
            return;
        }

        // The emulator went fullscreen on the game monitor by itself while being placed.
        if (_wantFullscreen && !_usingBorderless && IsFullscreenOn(window, target))
        {
            _fullscreensItself = true;
            Transition(GameSessionState.Placed, "emulator went fullscreen on the game monitor by itself");
            return;
        }

        if (IsAtExpected(window, target))
        {
            var method = _game?.Profile?.Fullscreen ?? FullscreenMethod.Borderless;
            if (_wantFullscreen && !_usingBorderless && method == FullscreenMethod.NativeHotkey)
            {
                // The hotkey toggles. If this emulator goes fullscreen on its own (it did earlier in
                // this game, e.g. ScummVM's launcher before the game window), sending it would turn
                // fullscreen off; wait for the emulator instead (borderless if it never gets there).
                if (_fullscreensItself)
                {
                    Transition(GameSessionState.AwaitingNativeFullscreen, "emulator goes fullscreen by itself; waiting for it instead of sending the hotkey");
                    return;
                }

                if (now - _stateEnteredAt < _options.NativeHotkeyDelay)
                {
                    return;
                }

                var hotkey = _game?.Profile?.Hotkey ?? FullscreenHotkey.None;
                if (hotkey != FullscreenHotkey.None && _windows.SendHotkey(window.Handle, hotkey))
                {
                    _fullscreenHotkeySentAt = now;
                    Transition(GameSessionState.AwaitingNativeFullscreen, $"sent {hotkey} for the emulator's own fullscreen");
                    return;
                }

                _logger.LogInformation("Could not deliver the fullscreen hotkey; using borderless fullscreen instead");
                _usingBorderless = true;
                _moveAttempts = 0;
                RequestMove(window, target, now);
                return;
            }

            Transition(GameSessionState.Placed, $"window placed at {window.Bounds}");
            return;
        }

        // Borderless: the window reached the game monitor but kept its own size. SDL 1.2 emulators
        // (DOSBox 0.74 and most forks) lock the window to their video mode and refuse resizing.
        // Centre it and cover the rest of the monitor with a black backdrop instead.
        if (_usingBorderless && target.Bounds.Contains(window.Bounds.Center.X, window.Bounds.Center.Y) &&
            now - _stateEnteredAt >= _options.SizeLockDetectDelay)
        {
            _sizeLocked = true;
            _expectedBounds = window.Bounds.CenteredIn(target.Bounds);
            _windows.SetBounds(window.Handle, _expectedBounds);
            ShowBackdrop(target, window.Handle);
            Transition(GameSessionState.Placed, $"emulator keeps its window at {window.Bounds.Width}x{window.Bounds.Height}; centred on the game monitor with a backdrop");
            return;
        }

        if (now - _stateEnteredAt < _options.MoveVerifyTimeout)
        {
            return;
        }

        if (_moveAttempts >= _options.MaxMoveAttempts)
        {
            Transition(GameSessionState.GaveUp, $"window did not move after {_moveAttempts} attempts; leaving it where it is");
            return;
        }

        RequestMove(window, target, now);
    }

    private void TickAwaitingNativeFullscreen(DateTimeOffset now)
    {
        var window = RefreshGameWindow();
        if (window is null)
        {
            return;
        }

        var target = CurrentTarget();
        if (target is null)
        {
            Transition(GameSessionState.GaveUp, "the target monitor is no longer attached");
            return;
        }

        if (IsFullscreenOn(window, target))
        {
            Transition(GameSessionState.Placed, "emulator is fullscreen on the game monitor");
            return;
        }

        var filled = MonitorFilledBy(window.Bounds);
        if (filled is not null)
        {
            // The emulator went fullscreen on the wrong monitor (an SDL 1.2 build behind an SDL 2 rule).
            // Toggle back and use borderless instead.
            _logger.LogInformation("Emulator went fullscreen on {Monitor} instead of the game monitor; switching to borderless", filled.DisplayLabel);
            _windows.SendHotkey(window.Handle, _game?.Profile?.Hotkey ?? FullscreenHotkey.None);
            _usingBorderless = true;
            _moveAttempts = 0;
            Transition(GameSessionState.LeavingFullscreen, "undoing fullscreen on the wrong monitor");
            return;
        }

        if (now - _stateEnteredAt >= _options.NativeFullscreenTimeout)
        {
            _logger.LogInformation("Emulator did not go fullscreen after the hotkey; using borderless fullscreen");
            _usingBorderless = true;
            _moveAttempts = 0;
            RequestMove(window, target, now);
        }
    }

    private void TickPlaced(DateTimeOffset now)
    {
        if (!_options.KeepWindowOnTarget || now - _lastCorrectionAt < _options.CorrectionInterval)
        {
            return;
        }

        var window = _game is null ? null : _windows.GetWindow(_game.Window.Handle);
        if (window is null || !window.IsVisible)
        {
            // Some emulators recreate their window (renderer or video-mode change). Look for it again.
            _game = null;
            _candidateHandle = 0;
            _usingBorderless = false;
            Transition(GameSessionState.WaitingForWindow, "game window closed; watching for a new one");
            return;
        }

        if (window.IsMinimized)
        {
            return;
        }

        var target = CurrentTarget();
        if (target is null)
        {
            return;
        }

        // SDL 1.2 makes its window "not topmost" again whenever the game changes video mode (it treats
        // it as a normal window), which lets the game monitor's taskbar back on top. Put it back.
        if (_topmostWindow == window.Handle && !window.IsTopmost)
        {
            _windows.SetTopmost(window.Handle, true);
            if (!_reassertedTopmost)
            {
                _reassertedTopmost = true;
                _logger.LogInformation("Game window stopped being topmost (video mode change); keeping it above the taskbar");
            }
        }

        // The emulator switched itself to fullscreen after it was placed (eXo's DOSBox does this once
        // its configuration has loaded). SDL 1.2 fullscreen always lands on the primary display, so
        // leave fullscreen and place the window again, the same way as at launch.
        var fullscreenElsewhere = MonitorFilledBy(window.Bounds);
        if (fullscreenElsewhere is not null &&
            !string.Equals(fullscreenElsewhere.DevicePath, target.DevicePath, StringComparison.OrdinalIgnoreCase) &&
            _corrections < _options.MaxCorrections)
        {
            _corrections++;
            _lastCorrectionAt = now;
            _logger.LogInformation("Game went fullscreen on {Monitor}; moving it back to the game monitor", fullscreenElsewhere.DisplayLabel);
            _usingBorderless = false;
            _sizeLocked = false;
            BeginPlacement(window, now);
            return;
        }

        var wrongMonitor = !target.Bounds.Contains(window.Bounds.Center.X, window.Bounds.Center.Y);
        var lostBorderlessSize = _usingBorderless && !_sizeLocked && !window.Bounds.ApproximatelyEquals(target.Bounds);

        // Size-locked windows change size with the game's video mode (640x400 -> 640x480); keep them centred.
        var offCentre = _sizeLocked && !window.Bounds.ApproximatelyEquals(window.Bounds.CenteredIn(target.Bounds));

        // SDL 1.2 re-applies its own window style whenever the game changes video mode.
        var regainedFrame = _usingBorderless && window.HasFrame;
        if (!wrongMonitor && !lostBorderlessSize && !offCentre && !regainedFrame)
        {
            return;
        }

        _lastCorrectionAt = now;
        if (_corrections >= _options.MaxCorrections)
        {
            return;
        }

        _corrections++;

        // A window that snaps back to its own size again after being sized to the monitor cannot be
        // resized from outside (like SDL 1.2): stop fighting it, centre it and add the backdrop.
        if (lostBorderlessSize && !wrongMonitor && _lastCorrectionSize == (window.Bounds.Width, window.Bounds.Height))
        {
            _sizeLocked = true;
            _expectedBounds = window.Bounds.CenteredIn(target.Bounds);
            _windows.SetBounds(window.Handle, _expectedBounds);
            ShowBackdrop(target, window.Handle);
            _logger.LogInformation("Emulator keeps resizing its window to {Width}x{Height}; centred with a backdrop", window.Bounds.Width, window.Bounds.Height);
            return;
        }

        _lastCorrectionSize = lostBorderlessSize ? (window.Bounds.Width, window.Bounds.Height) : default;
        _logger.LogInformation(
            "Game window drifted ({Reason}); correcting ({Count}/{Max})",
            wrongMonitor ? "left the game monitor" : "was resized by the emulator", _corrections, _options.MaxCorrections);

        if (regainedFrame)
        {
            _windows.RemoveFrame(window.Handle);
        }

        if (_sizeLocked)
        {
            _expectedBounds = window.Bounds.CenteredIn(target.Bounds);
        }
        else if (_usingBorderless)
        {
            _windows.RemoveFrame(window.Handle);
            _expectedBounds = target.Bounds;
        }
        else
        {
            _expectedBounds = window.Bounds.CenteredIn(target.WorkArea.IsEmpty ? target.Bounds : target.WorkArea);
        }

        _windows.SetBounds(window.Handle, _expectedBounds);
    }

    private WindowInfo? RefreshGameWindow()
    {
        var window = _game is null ? null : _windows.GetWindow(_game.Window.Handle);
        if (window is null)
        {
            _game = null;
            _candidateHandle = 0;
            Transition(GameSessionState.WaitingForWindow, "game window disappeared while placing; watching for a new one");
        }

        return window;
    }

    private bool IsAtExpected(WindowInfo window, MonitorInfo target)
    {
        if (window.Bounds.ApproximatelyEquals(_expectedBounds, tolerance: 4))
        {
            return true;
        }

        // Windowed: emulators may adjust their own size slightly; being on the right monitor is what matters.
        return !_usingBorderless && target.Bounds.Contains(window.Bounds.Center.X, window.Bounds.Center.Y);
    }

    private MonitorInfo? CurrentTarget()
    {
        if (_plan.Target is null)
        {
            return null;
        }

        // Re-read: a display-mode switch changes the monitor's bounds.
        return _monitors.GetMonitors().FirstOrDefault(m =>
            string.Equals(m.DevicePath, _plan.Target.DevicePath, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Fullscreen means covering the whole monitor without a frame. A framed window of exactly the
    /// monitor's size is still a window with a title bar: DREAMM opens like that for games whose own
    /// saved setting is windowed, after the creation hook keeps its oversized window on the game monitor.
    /// </summary>
    private static bool IsFullscreenOn(WindowInfo window, MonitorInfo monitor) =>
        !window.HasFrame && window.Bounds.ApproximatelyEquals(monitor.Bounds);

    private MonitorInfo? MonitorFilledBy(PixelRect bounds) =>
        _monitors.GetMonitors().FirstOrDefault(m => bounds.ApproximatelyEquals(m.Bounds));

    private void Transition(GameSessionState next, string reason)
    {
        _logger.LogInformation("[{Game}] {From} -> {To}: {Reason}", Title, State, next, reason);
        var previous = State;
        State = next;
        _stateEnteredAt = _time.GetUtcNow();

        // Once placed, make sure the game is not hidden behind other windows on the game monitor
        // (z-order only: focus is never taken, so alt-tab and focus changes are left to the user).
        // A fullscreen game is made topmost so it also covers the taskbar; a windowed one is just raised.
        if (next == GameSessionState.Placed && previous != GameSessionState.Placed && _game is not null)
        {
            if (_wantFullscreen)
            {
                _windows.SetTopmost(_game.Window.Handle, true);
                _topmostWindow = _game.Window.Handle;
            }
            else
            {
                _windows.Raise(_game.Window.Handle);
            }
        }
        else if (next != GameSessionState.Placed && _topmostWindow != 0)
        {
            _windows.SetTopmost(_topmostWindow, false);
            _topmostWindow = 0;
        }

        if (next is GameSessionState.Ended or GameSessionState.GaveUp or GameSessionState.WaitingForWindow)
        {
            HideBackdrop();
            if (next == GameSessionState.WaitingForWindow)
            {
                _sizeLocked = false;
            }
        }
    }

    private void ShowBackdrop(MonitorInfo target, nint gameWindow)
    {
        if (Backdrop is null || _backdrop is not null)
        {
            return;
        }

        try
        {
            _backdrop = Backdrop.Show(target.Bounds, gameWindow);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _logger.LogWarning(ex, "Could not show the backdrop; the game is centred without it");
        }
    }

    private void HideBackdrop()
    {
        _backdrop?.Dispose();
        _backdrop = null;
    }
}
