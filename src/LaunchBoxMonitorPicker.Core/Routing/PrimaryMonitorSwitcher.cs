using LaunchBoxMonitorPicker.Core.Monitors;
using LaunchBoxMonitorPicker.Core.Platform;
using Microsoft.Extensions.Logging;

namespace LaunchBoxMonitorPicker.Core.Routing;

/// <summary>
/// Makes the game monitor the primary display while games run, so emulators open directly on it.
/// Reference counted (two games on the same monitor restore once). Journaled: a marker file exists
/// while the layout is changed, so a crash is undone at the next start (and a reboot undoes it anyway,
/// because the change is never saved by Windows).
/// </summary>
public sealed class PrimaryMonitorSwitcher
{
    private readonly IDisplayTopologyService _topology;
    private readonly string _journalPath;
    private readonly ILogger<PrimaryMonitorSwitcher> _logger;
    private readonly object _gate = new();
    private readonly WindowLayoutGuard? _layoutGuard;
    private readonly TimeProvider _time;
    private int _users;

    /// <param name="windows">When given, other windows that Windows moves during the change are put back afterwards.</param>
    public PrimaryMonitorSwitcher(
        IDisplayTopologyService topology,
        string journalPath,
        ILogger<PrimaryMonitorSwitcher> logger,
        IWindowService? windows = null,
        TimeProvider? time = null)
    {
        _topology = topology;
        _journalPath = journalPath;
        _logger = logger;
        _time = time ?? TimeProvider.System;
        _layoutGuard = windows is null ? null : new WindowLayoutGuard(windows, logger, Environment.ProcessId);
    }

    /// <summary>Time Explorer and applications get to react to the restored layout before windows are put back.</summary>
    public static TimeSpan SettleDelay { get; } = TimeSpan.FromMilliseconds(1500);

    /// <summary>Completes when the most recent put-back of other windows has run (tests).</summary>
    public Task LastLayoutRestore { get; private set; } = Task.CompletedTask;

    public bool IsActive
    {
        get
        {
            lock (_gate)
            {
                return _users > 0;
            }
        }
    }

    /// <summary>Makes <paramref name="monitor"/> primary. Returns true if this caller now holds a change that must be released.</summary>
    public bool Apply(MonitorInfo monitor)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        lock (_gate)
        {
            if (_users > 0)
            {
                _users++;
                return true;
            }

            if (monitor.IsPrimary)
            {
                return false;
            }

            WriteJournal(monitor.DevicePath);
            _layoutGuard?.Capture();
            if (_topology.TryMakePrimary(monitor.GdiDeviceName))
            {
                _users = 1;
                _logger.LogInformation("{Monitor} is the primary display while the game runs", monitor.DisplayLabel);
                KeepWindowsOnTheirMonitors(monitor);
                return true;
            }

            _logger.LogWarning("Could not make {Monitor} primary; the game window will be moved instead", monitor.DisplayLabel);
            DeleteJournal();
            return false;
        }
    }

    public void Release()
    {
        lock (_gate)
        {
            if (_users == 0)
            {
                return;
            }

            _users--;
            if (_users == 0)
            {
                _topology.RestoreSavedLayout();
                DeleteJournal();
                ScheduleWindowRestore();
            }
        }
    }

    public void RestoreAll()
    {
        lock (_gate)
        {
            if (_users > 0)
            {
                _users = 0;
                _topology.RestoreSavedLayout();
                DeleteJournal();
            }
        }
    }

    /// <summary>Undoes a primary-display change left by a previous run. Call once at startup.</summary>
    public bool RecoverFromJournal()
    {
        lock (_gate)
        {
            if (!File.Exists(_journalPath))
            {
                return false;
            }

            _logger.LogWarning("Restoring the display layout left changed by a previous session");
            _topology.RestoreSavedLayout();
            DeleteJournal();
            return true;
        }
    }

    /// <summary>
    /// Windows moves other applications' windows when the primary display changes (LaunchBox can land
    /// on the game monitor). Give it a moment to finish, then put every window back on its own
    /// monitor, twice, because Windows can apply its own placement a little later.
    /// </summary>
    private void KeepWindowsOnTheirMonitors(MonitorInfo newPrimary)
    {
        if (_layoutGuard is null)
        {
            return;
        }

        foreach (var delay in RehomeDelays)
        {
            Thread.Sleep(delay);
            _layoutGuard.RehomeAfterPrimaryChange(newPrimary.Bounds.X, newPrimary.Bounds.Y);
        }
    }

    /// <summary>Waits before each put-back after the switch. Part of the bounded launch wait (about 1 s in total).</summary>
    public IReadOnlyList<TimeSpan> RehomeDelays { get; init; } = [TimeSpan.FromMilliseconds(350), TimeSpan.FromMilliseconds(650)];

    private void ScheduleWindowRestore()
    {
        if (_layoutGuard is null)
        {
            return;
        }

        var guard = _layoutGuard;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ITimer? timer = null;
        timer = _time.CreateTimer(
            _ =>
            {
                try
                {
                    guard.Restore();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Could not put other windows back after the display change");
                }
                finally
                {
                    timer?.Dispose();
                    done.TrySetResult();
                }
            },
            null,
            SettleDelay,
            Timeout.InfiniteTimeSpan);
        LastLayoutRestore = done.Task;
    }

    private void WriteJournal(string devicePath)
    {
        try
        {
            var directory = Path.GetDirectoryName(_journalPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(_journalPath, devicePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not write the primary display journal");
        }
    }

    private void DeleteJournal()
    {
        try
        {
            File.Delete(_journalPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not delete the primary display journal");
        }
    }
}
