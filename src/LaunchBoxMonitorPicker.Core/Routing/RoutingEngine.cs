using LaunchBoxMonitorPicker.Core.Ipc;
using LaunchBoxMonitorPicker.Core.Monitors;
using LaunchBoxMonitorPicker.Core.Platform;
using LaunchBoxMonitorPicker.Core.Settings;
using Microsoft.Extensions.Logging;

namespace LaunchBoxMonitorPicker.Core.Routing;

/// <summary>A read-only view of one running game for the UI.</summary>
public sealed record ActiveGameStatus(string Title, GameSessionState State, string TargetMonitor, string? Emulator);

/// <summary>
/// Receives launch events from the plugin, creates a <see cref="GameSession"/> per launch, ticks the
/// sessions, and restores display modes when games end. Thread-safe: events arrive on pipe threads,
/// ticks on a timer thread, pause/resume from the UI thread.
/// </summary>
public sealed class RoutingEngine : IDisposable
{
    /// <summary>How often sessions are ticked.</summary>
    public static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(150);

    private readonly Func<AppSettings> _settings;
    private readonly IMonitorService _monitors;
    private readonly IWindowService _windows;
    private readonly IProcessService _processes;
    private readonly DisplayModeSwitcher _modeSwitcher;
    private readonly INotificationService _notifications;
    private readonly TimeProvider _time;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<RoutingEngine> _logger;
    // Locking rules (a deadlock between the tray icon and the routing tick froze 0.2.0):
    //  _gate        protects the collections below only. Held for list copies, never during OS calls,
    //               so the UI thread (GetActiveGames, Pause/Resume) can never be blocked for long.
    //  _tickGate    serializes session ticks, which make OS calls. The UI thread never takes it.
    //  _displayGate serializes display changes (primary display, resolution). The UI thread never takes it.
    private readonly object _gate = new();
    private readonly object _tickGate = new();
    private readonly object _displayGate = new();
    private readonly Dictionary<int, GameSession> _sessions = [];
    private readonly Dictionary<GameSession, string> _modeSwitchedMonitors = [];
    private readonly IBackdropService? _backdrop;
    private readonly PrimaryMonitorSwitcher? _primarySwitcher;
    private readonly HashSet<GameSession> _primaryHolders = [];
    private readonly IWindowCreationGuard? _creationGuard;
    private readonly HashSet<GameSession> _guardHolders = [];

    /// <summary>Sessions that released the window-creation hook once their game was placed.</summary>
    private readonly HashSet<GameSession> _guardReleased = [];

    /// <summary>
    /// How long the window-creation hook stays after the game window is placed. The hook is only needed
    /// while the game starts: by then the game's process carries the hook DLL, which keeps placing its
    /// windows. A global hook left installed makes Windows route every input event of programs of the
    /// other bitness (32-bit DOSBox, for the 64-bit hook) through the hook host, which stalls them:
    /// DOSBox's sound stuttered while the mouse moved.
    /// </summary>
    public static readonly TimeSpan CreationGuardReleaseDelay = TimeSpan.FromSeconds(3);
    private ITimer? _timer;
    private bool _paused;

    public RoutingEngine(
        Func<AppSettings> settings,
        IMonitorService monitors,
        IWindowService windows,
        IProcessService processes,
        DisplayModeSwitcher modeSwitcher,
        INotificationService notifications,
        TimeProvider time,
        ILoggerFactory loggerFactory,
        IBackdropService? backdrop = null,
        PrimaryMonitorSwitcher? primarySwitcher = null,
        IWindowCreationGuard? creationGuard = null)
    {
        _creationGuard = creationGuard;
        _backdrop = backdrop;
        _primarySwitcher = primarySwitcher;
        _settings = settings;
        _monitors = monitors;
        _windows = windows;
        _processes = processes;
        _modeSwitcher = modeSwitcher;
        _notifications = notifications;
        _time = time;
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<RoutingEngine>();
    }

    /// <summary>Raised (on a background thread) when pause state or the set of active games changes.</summary>
    public event EventHandler? StatusChanged;

    /// <summary>Raised (on a background thread) for every BeforeLaunch event, even while paused.</summary>
    public event EventHandler<LaunchEventMessage>? GameLaunching;

    public bool IsPaused
    {
        get
        {
            lock (_gate)
            {
                return _paused;
            }
        }
    }

    /// <summary>Optional override of session timings (tests).</summary>
    public GameSessionOptions? SessionOptionsOverride { get; set; }

    public void Start() => _timer ??= _time.CreateTimer(_ => SafeTick(), null, TickInterval, TickInterval);

    /// <summary>Stops moving game windows. Running games keep being tracked so display modes are still restored.</summary>
    public void Pause()
    {
        lock (_gate)
        {
            _paused = true;
            foreach (var session in _sessions.Values)
            {
                session.Suspended = true;
            }
        }

        _logger.LogInformation("Routing paused");
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Resume()
    {
        lock (_gate)
        {
            _paused = false;
            foreach (var session in _sessions.Values)
            {
                session.Suspended = false;
            }
        }

        _logger.LogInformation("Routing resumed");
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    public IReadOnlyList<ActiveGameStatus> GetActiveGames()
    {
        lock (_gate)
        {
            return _sessions.Values
                .Select(s => new ActiveGameStatus(s.Title, s.State, s.Plan.Target?.DisplayLabel ?? "-", s.EmulatorName))
                .ToList();
        }
    }

    /// <summary>
    /// Handles one message from the plugin and returns the reply. For a routed BeforeLaunch the reply
    /// carries environment variables that make the emulator open on the game monitor. Never throws.
    /// </summary>
    public LaunchAck HandleMessage(LaunchEventMessage message)
    {
        var ack = LaunchAck.Ok;
        ArgumentNullException.ThrowIfNull(message);
        try
        {
            _logger.LogInformation(
                "Plugin event {Kind}: '{Title}' ({Platform}) from LaunchBox pid {Pid} in {Dir}",
                message.Kind, message.GameTitle, message.Platform, message.LaunchBoxProcessId, message.LaunchBoxDirectory);

            switch (message.Kind)
            {
                case LaunchEventKind.BeforeLaunch:
                    ack = StartSession(message);
                    GameLaunching?.Invoke(this, message);
                    break;
                case LaunchEventKind.AfterLaunch:
                    bool exists;
                    lock (_gate)
                    {
                        exists = _sessions.ContainsKey(message.LaunchBoxProcessId);
                    }

                    if (!exists)
                    {
                        // The BeforeLaunch event was missed (app started mid-launch): start now.
                        StartSession(message);
                    }

                    break;
                case LaunchEventKind.Exited:
                    GameSession? exited;
                    lock (_gate)
                    {
                        _sessions.TryGetValue(message.LaunchBoxProcessId, out exited);
                    }

                    exited?.LaunchBoxReportedExit();
                    Tick();
                    break;
                default:
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to handle plugin event {Kind}", message.Kind);
        }

        return ack;
    }

    /// <summary>Advances all sessions once. Public so tests can drive it deterministically.</summary>
    public void Tick()
    {
        lock (_tickGate)
        {
            TickCore();
        }
    }

    private void TickCore()
    {
        List<GameSession> sessions;
        lock (_gate)
        {
            sessions = [.. _sessions.Values];
        }

        // OS calls happen here, outside _gate.
        foreach (var session in sessions)
        {
            try
            {
                session.Tick();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Session for {Game} failed; ending it", session.Title);
                session.RequestEnd();
                session.Tick();
            }
        }

        AdjustCreationGuard(sessions);

        var ended = sessions.Where(s => s.IsEnded).ToList();
        if (ended.Count == 0)
        {
            return;
        }

        var releases = new List<DisplayHold>();
        lock (_gate)
        {
            foreach (var session in ended)
            {
                if (_sessions.TryGetValue(session.LaunchBoxProcessId, out var current) && ReferenceEquals(current, session))
                {
                    _sessions.Remove(session.LaunchBoxProcessId);
                }

                releases.Add(TakeDisplayHold(session));
            }
        }

        ReleaseDisplays(releases);
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Ends all sessions and restores every display mode (app exit).</summary>
    public void Shutdown()
    {
        _timer?.Dispose();
        _timer = null;
        lock (_gate)
        {
            _sessions.Clear();
            _modeSwitchedMonitors.Clear();
            _primaryHolders.Clear();
            for (var i = 0; i < _guardHolders.Count; i++)
            {
                _creationGuard?.Stop();
            }

            _guardHolders.Clear();
            _guardReleased.Clear();
        }

        lock (_displayGate)
        {
            _modeSwitcher.RestoreAll();
            _primarySwitcher?.RestoreAll();
        }
    }

    public void Dispose() => Shutdown();

    private LaunchAck StartSession(LaunchEventMessage message)
    {
        var settings = _settings();
        var monitors = _monitors.GetMonitors();

        DisplayHold? previousHold = null;
        bool paused;
        lock (_gate)
        {
            if (_sessions.Remove(message.LaunchBoxProcessId, out var previous))
            {
                _logger.LogInformation("Replacing unfinished session for {Game}", previous.Title);
                previousHold = TakeDisplayHold(previous);
            }

            paused = _paused;
        }

        if (previousHold is { } hold)
        {
            ReleaseDisplays([hold]);
        }

        if (paused)
        {
            _logger.LogInformation("Routing is paused; leaving '{Title}' where it opens", message.GameTitle);
            return LaunchAck.Ok;
        }

        var plan = RoutePlanner.Plan(message.GameId, message.Platform, settings, monitors);
        _logger.LogInformation("Plan for '{Title}': {Reason}", message.GameTitle, plan.Reason);
        if (!plan.ShouldRoute || plan.Target is null)
        {
            return LaunchAck.Ok;
        }

        if (plan.MatchKind == MonitorMatchKind.FallbackToPrimary)
        {
            _notifications.Notify(
                "Game monitor not found",
                $"The game monitor ({settings.GameMonitor?.FriendlyName}) is not connected. '{message.GameTitle}' will open on the primary monitor.",
                NotificationLevel.Warning);
        }

        var options = SessionOptionsOverride ?? new GameSessionOptions
        {
            WindowSearchTimeout = TimeSpan.FromSeconds(settings.WindowSearchTimeoutSeconds),
            KeepWindowOnTarget = settings.KeepWindowOnGameMonitor,
        };

        var launchStarted = message.TimestampUtc == default ? _time.GetUtcNow() : message.TimestampUtc;
        var session = new GameSession(
            string.IsNullOrWhiteSpace(message.GameTitle) ? "(unknown game)" : message.GameTitle,
            message.LaunchBoxProcessId,
            launchStarted,
            plan,
            _windows,
            _processes,
            _monitors,
            settings.EffectiveEmulatorProfiles(),
            options,
            _time,
            _loggerFactory.CreateLogger<GameSession>())
        {
            Backdrop = _backdrop,
        };

        // Display changes happen before the plugin lets LaunchBox start the game, so the emulator
        // opens directly on the game monitor. Never on a fallback monitor. Outside _gate: these
        // calls broadcast display-change messages to every window, including ours.
        var madePrimary = false;
        var guarded = false;
        string? modeDevice = null;
        lock (_displayGate)
        {
            if (settings.MakeGameMonitorPrimary && _primarySwitcher is not null && !plan.Target.IsPrimary &&
                plan.MatchKind is MonitorMatchKind.Exact or MonitorMatchKind.SameModel)
            {
                madePrimary = _primarySwitcher.Apply(plan.Target);
            }

            if (plan.ModeSwitch is { } mode &&
                _modeSwitcher.Apply(plan.Target, new DisplayMode(mode.Width, mode.Height, mode.RefreshHz)))
            {
                modeDevice = plan.Target.DevicePath;
            }

            // Installed before the plugin lets LaunchBox start the game: every window the game creates
            // is then born on the game monitor. Uses the monitor as it is now (after any mode switch).
            if (_creationGuard is not null)
            {
                var current = _monitors.GetMonitors().FirstOrDefault(m =>
                    string.Equals(m.DevicePath, plan.Target.DevicePath, StringComparison.OrdinalIgnoreCase)) ?? plan.Target;
                guarded = _creationGuard.Start(current);
            }
        }

        lock (_gate)
        {
            _sessions[message.LaunchBoxProcessId] = session;
            if (madePrimary)
            {
                _primaryHolders.Add(session);
            }

            if (modeDevice is not null)
            {
                _modeSwitchedMonitors[session] = modeDevice;
            }

            if (guarded)
            {
                _guardHolders.Add(session);
            }
        }

        StatusChanged?.Invoke(this, EventArgs.Empty);

        // Tell emulators to open on the game monitor (re-read: a primary switch moves coordinates).
        var target = _monitors.GetMonitors().FirstOrDefault(m =>
            string.Equals(m.DevicePath, plan.Target.DevicePath, StringComparison.OrdinalIgnoreCase)) ?? plan.Target;
        return new LaunchAck { Environment = LaunchEnvironment.For(target, settings.GameTimingLog) };
    }

    /// <summary>Display changes a session holds. Taken under _gate, released outside it.</summary>
    private readonly record struct DisplayHold(string? ModeDevicePath, bool Primary, bool Guard = false);

    private DisplayHold TakeDisplayHold(GameSession session)
    {
        _modeSwitchedMonitors.Remove(session, out var devicePath);
        _guardReleased.Remove(session);
        return new DisplayHold(devicePath, _primaryHolders.Remove(session), _guardHolders.Remove(session));
    }

    private void ReleaseDisplays(IEnumerable<DisplayHold> holds)
    {
        lock (_displayGate)
        {
            foreach (var hold in holds)
            {
                if (hold.ModeDevicePath is not null)
                {
                    _modeSwitcher.Release(hold.ModeDevicePath);
                }

                if (hold.Primary)
                {
                    _primarySwitcher?.Release();
                }

                if (hold.Guard)
                {
                    _creationGuard?.Stop();
                }
            }
        }
    }

    /// <summary>
    /// Removes the window-creation hook a few seconds after a session's game is placed, and installs it
    /// again if that game's window closes (a new window, possibly from a new process, is expected).
    /// </summary>
    private void AdjustCreationGuard(List<GameSession> sessions)
    {
        if (_creationGuard is null)
        {
            return;
        }

        var now = _time.GetUtcNow();
        var release = new List<GameSession>();
        var reinstall = new List<GameSession>();
        lock (_gate)
        {
            foreach (var session in sessions)
            {
                if (session.IsEnded)
                {
                    continue;
                }

                if (session.State == GameSessionState.Placed && now - session.StateEnteredAt >= CreationGuardReleaseDelay && _guardHolders.Remove(session))
                {
                    _guardReleased.Add(session);
                    release.Add(session);
                }
                else if (session.State == GameSessionState.WaitingForWindow && _guardReleased.Remove(session))
                {
                    reinstall.Add(session);
                }
            }
        }

        foreach (var session in release)
        {
            _logger.LogInformation("[{Game}] Game is on the game monitor; removing the window-creation hook (the game keeps placing its own windows)", session.Title);
            lock (_displayGate)
            {
                _creationGuard.Stop();
            }
        }

        foreach (var session in reinstall)
        {
            var target = session.Plan.Target;
            if (target is null)
            {
                continue;
            }

            target = _monitors.GetMonitors().FirstOrDefault(m =>
                string.Equals(m.DevicePath, target.DevicePath, StringComparison.OrdinalIgnoreCase)) ?? target;
            bool started;
            lock (_displayGate)
            {
                started = _creationGuard.Start(target);
            }

            _logger.LogInformation("[{Game}] Game window closed; window-creation hook installed again for its next window", session.Title);
            if (started)
            {
                lock (_gate)
                {
                    if (!session.IsEnded)
                    {
                        _guardHolders.Add(session);
                        continue;
                    }
                }

                lock (_displayGate)
                {
                    _creationGuard.Stop();
                }
            }
        }
    }

    private void SafeTick()
    {
        // Timer callbacks can overlap if a tick is slow; skip rather than queue up behind it.
        if (!Monitor.TryEnter(_tickGate))
        {
            return;
        }

        try
        {
            TickCore();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Routing tick failed");
        }
        finally
        {
            Monitor.Exit(_tickGate);
        }
    }
}
