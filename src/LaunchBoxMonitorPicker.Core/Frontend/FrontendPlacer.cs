using LaunchBoxMonitorPicker.Core.Geometry;
using LaunchBoxMonitorPicker.Core.Monitors;
using LaunchBoxMonitorPicker.Core.Platform;
using LaunchBoxMonitorPicker.Core.Tracking;
using Microsoft.Extensions.Logging;

namespace LaunchBoxMonitorPicker.Core.Frontend;

public enum FrontendPlacementState
{
    WaitingForWindow,
    Moving,
    Done,
    GaveUp,
}

/// <summary>
/// Moves the LaunchBox (or Big Box) main window onto the frontend monitor once, after start-up.
/// LaunchBox is never touched again afterwards (in particular not while a game runs).
/// </summary>
public sealed class FrontendPlacer
{
    private const int MinimumWidth = 480;
    private const int MinimumHeight = 360;

    private readonly LaunchBoxInstall _install;
    private readonly string _targetDevicePath;
    private readonly IWindowService _windows;
    private readonly IProcessService _processes;
    private readonly IMonitorService _monitors;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly DateTimeOffset _startedAt;
    private readonly TimeSpan _timeout;
    private readonly TimeSpan _stableFor;

    private nint _candidate;
    private DateTimeOffset _candidateSince;
    private DateTimeOffset _moveRequestedAt;
    private bool _restoreMaximized;
    private PixelRect _expected;
    private int _attempts;

    public FrontendPlacer(
        LaunchBoxInstall install,
        MonitorInfo target,
        IWindowService windows,
        IProcessService processes,
        IMonitorService monitors,
        TimeProvider time,
        ILogger logger,
        TimeSpan? timeout = null,
        TimeSpan? stableFor = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        _install = install;
        _targetDevicePath = target.DevicePath;
        _windows = windows;
        _processes = processes;
        _monitors = monitors;
        _time = time;
        _logger = logger;
        _startedAt = time.GetUtcNow();
        _timeout = timeout ?? TimeSpan.FromSeconds(90);
        _stableFor = stableFor ?? TimeSpan.FromSeconds(1.5);
    }

    public FrontendPlacementState State { get; private set; } = FrontendPlacementState.WaitingForWindow;

    public bool IsFinished => State is FrontendPlacementState.Done or FrontendPlacementState.GaveUp;

    public void Tick()
    {
        if (IsFinished)
        {
            return;
        }

        var now = _time.GetUtcNow();
        if (now - _startedAt > _timeout)
        {
            Finish(FrontendPlacementState.GaveUp, "LaunchBox window did not appear in time");
            return;
        }

        var target = _monitors.GetMonitors().FirstOrDefault(m =>
            string.Equals(m.DevicePath, _targetDevicePath, StringComparison.OrdinalIgnoreCase));
        if (target is null)
        {
            Finish(FrontendPlacementState.GaveUp, "frontend monitor is not attached");
            return;
        }

        if (State == FrontendPlacementState.WaitingForWindow)
        {
            TickWaiting(now, target);
        }
        else
        {
            TickMoving(now, target);
        }
    }

    /// <summary>Process ids of the frontend belonging to this install (LaunchBox.exe or BigBox.exe, root or Core folder).</summary>
    public static HashSet<int> FindFrontendProcesses(LaunchBoxInstall install, IProcessService processes)
    {
        ArgumentNullException.ThrowIfNull(install);
        ArgumentNullException.ThrowIfNull(processes);
        var result = new HashSet<int>();
        foreach (var process in processes.GetProcesses())
        {
            if (!process.ExecutableName.Equals("LaunchBox.exe", StringComparison.OrdinalIgnoreCase) &&
                !process.ExecutableName.Equals("BigBox.exe", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var path = processes.GetExecutablePath(process.ProcessId);
            if (path is not null && path.StartsWith(install.Directory.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(process.ProcessId);
            }
        }

        return result;
    }

    private void TickWaiting(DateTimeOffset now, MonitorInfo target)
    {
        var pids = FindFrontendProcesses(_install, _processes);
        var window = _windows.GetTopLevelWindows()
            .Where(w => pids.Contains(w.ProcessId) && WindowMatcher.IsCandidate(w) &&
                        (w.IsMinimized || w.IsMaximized || (w.Bounds.Width >= MinimumWidth && w.Bounds.Height >= MinimumHeight)))
            .OrderByDescending(w => w.Bounds.Area)
            .FirstOrDefault();

        if (window is null)
        {
            _candidate = 0;
            return;
        }

        if (window.Handle != _candidate)
        {
            _candidate = window.Handle;
            _candidateSince = now;
            return;
        }

        if (now - _candidateSince < _stableFor)
        {
            return;
        }

        if (!window.IsMinimized && target.Bounds.Contains(window.Bounds.Center.X, window.Bounds.Center.Y))
        {
            Finish(FrontendPlacementState.Done, "LaunchBox is already on the frontend monitor");
            return;
        }

        RequestMove(window, target, now);
    }

    private void RequestMove(WindowInfo window, MonitorInfo target, DateTimeOffset now)
    {
        _attempts++;
        var fillsAMonitor = _monitors.GetMonitors().Any(m => window.Bounds.ApproximatelyEquals(m.Bounds));
        _restoreMaximized = window.IsMaximized;

        if (window.IsMaximized || window.IsMinimized)
        {
            _windows.ShowNormal(window.Handle);
        }

        if (fillsAMonitor)
        {
            // Big Box (or LaunchBox in a borderless fullscreen mode): fill the target monitor.
            _expected = target.Bounds;
        }
        else
        {
            var area = target.WorkArea.IsEmpty ? target.Bounds : target.WorkArea;
            var size = window.IsMinimized || window.IsMaximized || window.Bounds.IsEmpty
                ? new PixelRect(0, 0, area.Width * 3 / 4, area.Height * 3 / 4)
                : window.Bounds;
            _expected = size.CenteredIn(area);
        }

        _windows.SetBounds(window.Handle, _expected);
        _moveRequestedAt = now;
        State = FrontendPlacementState.Moving;
        _logger.LogInformation("Moving LaunchBox window to {Bounds} on {Monitor}", _expected, target.DisplayLabel);
    }

    private void TickMoving(DateTimeOffset now, MonitorInfo target)
    {
        var window = _windows.GetWindow(_candidate);
        if (window is null)
        {
            State = FrontendPlacementState.WaitingForWindow;
            _candidate = 0;
            return;
        }

        if (target.Bounds.Contains(window.Bounds.Center.X, window.Bounds.Center.Y))
        {
            if (_restoreMaximized)
            {
                _windows.Maximize(window.Handle);
            }

            Finish(FrontendPlacementState.Done, "LaunchBox moved to the frontend monitor");
            return;
        }

        if (now - _moveRequestedAt < TimeSpan.FromSeconds(2))
        {
            return;
        }

        if (_attempts >= 3)
        {
            Finish(FrontendPlacementState.GaveUp, "LaunchBox window did not move after 3 attempts");
            return;
        }

        RequestMove(window, target, now);
    }

    private void Finish(FrontendPlacementState state, string reason)
    {
        State = state;
        if (state == FrontendPlacementState.Done)
        {
            _logger.LogInformation("Frontend placement: {Reason}", reason);
        }
        else
        {
            _logger.LogWarning("Frontend placement: {Reason}", reason);
        }
    }
}
