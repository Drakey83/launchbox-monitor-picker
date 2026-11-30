using LaunchBoxMonitorPicker.Core.Platform;
using Microsoft.Extensions.Logging;

namespace LaunchBoxMonitorPicker.Core.Frontend;

/// <summary>
/// Keeps the plugin in every LaunchBox install up to date with the copy shipped with the app (for
/// example after an update). LaunchBox locks plugin files while it runs, and the app is usually
/// started by LaunchBox, so an outdated copy is replaced the next time that LaunchBox is closed.
/// Only installs that already have the plugin are touched.
/// </summary>
public sealed class PluginRefresher
{
    private readonly Func<IReadOnlyList<LaunchBoxInstall>> _installs;
    private readonly PluginInstaller _installer;
    private readonly IProcessService _processes;
    private readonly ILogger<PluginRefresher> _logger;

    public PluginRefresher(Func<IReadOnlyList<LaunchBoxInstall>> installs, PluginInstaller installer, IProcessService processes, ILogger<PluginRefresher> logger)
    {
        _installs = installs;
        _installer = installer;
        _processes = processes;
        _logger = logger;
    }

    /// <summary>Updates outdated plugin copies whose LaunchBox is not running. Returns how many were updated.</summary>
    public int RefreshIdleInstalls()
    {
        var updated = 0;
        foreach (var install in _installs())
        {
            try
            {
                if (!_installer.IsInstalled(install) || _installer.IsUpToDate(install))
                {
                    continue;
                }

                if (FrontendPlacer.FindFrontendProcesses(install, _processes).Count > 0)
                {
                    _logger.LogDebug("Plugin in {Dir} is out of date; waiting for LaunchBox to close", install.Directory);
                    continue;
                }

                if (_installer.Install(install) == PluginInstallResult.Installed)
                {
                    _logger.LogInformation("Updated the plugin in {Dir}", install.Directory);
                    updated++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Could not refresh the plugin in {Dir}", install.Directory);
            }
        }

        return updated;
    }
}
