using LaunchBoxMonitorPicker.Core.Monitors;
using LaunchBoxMonitorPicker.Core.Platform;
using LaunchBoxMonitorPicker.Core.Settings;
using Microsoft.Extensions.Logging;

namespace LaunchBoxMonitorPicker.Core.Frontend;

public enum FrontendLaunchResult
{
    Placed,
    AlreadyOnMonitor,
    NotConfigured,
    StartFailed,
    PlacementFailed,
}

/// <summary>Starts LaunchBox (or Big Box) and moves it to the frontend monitor.</summary>
public sealed class FrontendLauncher
{
    private readonly IProcessLauncher _launcher;
    private readonly IWindowService _windows;
    private readonly IProcessService _processes;
    private readonly IMonitorService _monitors;
    private readonly INotificationService _notifications;
    private readonly TimeProvider _time;
    private readonly ILogger<FrontendLauncher> _logger;

    public FrontendLauncher(
        IProcessLauncher launcher,
        IWindowService windows,
        IProcessService processes,
        IMonitorService monitors,
        INotificationService notifications,
        TimeProvider time,
        ILogger<FrontendLauncher> logger)
    {
        _launcher = launcher;
        _windows = windows;
        _processes = processes;
        _monitors = monitors;
        _notifications = notifications;
        _time = time;
        _logger = logger;
    }

    public async Task<FrontendLaunchResult> LaunchAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var install = LaunchBoxLocator.TryResolve(settings.LaunchBoxPath);
        if (install is null)
        {
            _logger.LogWarning("LaunchBox path is not configured or not found: '{Path}'", settings.LaunchBoxPath);
            _notifications.Notify("LaunchBox not found", "Choose your LaunchBox folder in Settings.", NotificationLevel.Warning);
            return FrontendLaunchResult.NotConfigured;
        }

        var monitors = _monitors.GetMonitors();
        var resolution = MonitorResolver.Resolve(settings.FrontendMonitor, monitors);
        if (resolution is null)
        {
            return FrontendLaunchResult.PlacementFailed;
        }

        if (resolution.IsFallback)
        {
            _notifications.Notify(
                "Frontend monitor not found",
                $"{settings.FrontendMonitor?.FriendlyName} is not connected; LaunchBox will open on the primary monitor.",
                NotificationLevel.Warning);
        }

        if (FrontendPlacer.FindFrontendProcesses(install, _processes).Count == 0)
        {
            var exe = settings.UseBigBox && install.HasBigBox ? install.BigBoxExe : install.LaunchBoxExe;
            _logger.LogInformation("Starting {Exe}", exe);
            if (_launcher.Start(exe, string.Empty, install.Directory) is null)
            {
                _notifications.Notify("Could not start LaunchBox", exe, NotificationLevel.Error);
                return FrontendLaunchResult.StartFailed;
            }
        }
        else
        {
            _logger.LogInformation("LaunchBox in {Dir} is already running; only moving its window", install.Directory);
        }

        var placer = new FrontendPlacer(install, resolution.Monitor, _windows, _processes, _monitors, _time, _logger);
        while (!placer.IsFinished)
        {
            placer.Tick();
            await Task.Delay(TimeSpan.FromMilliseconds(250), _time, cancellationToken).ConfigureAwait(false);
        }

        return placer.State == FrontendPlacementState.Done ? FrontendLaunchResult.Placed : FrontendLaunchResult.PlacementFailed;
    }
}
