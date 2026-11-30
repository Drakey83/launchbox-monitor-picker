using LaunchBoxMonitorPicker.Core.Frontend;

namespace LaunchBoxMonitorPicker.App.ViewModels;

/// <summary>A detected LaunchBox install and the state of our plugin in it.</summary>
public sealed class LaunchBoxInstallViewModel : ObservableObject
{
    private readonly PluginInstaller _installer;
    private bool _installPlugin = true;
    private string _pluginStatus = string.Empty;

    public LaunchBoxInstallViewModel(LaunchBoxInstall install, PluginInstaller installer)
    {
        Install = install;
        _installer = installer;
        RefreshStatus();
    }

    public LaunchBoxInstall Install { get; }

    public string Name => Install.DisplayName;

    public string Directory => Install.Directory;

    public string Label => $"{Install.DisplayName}  ({Install.Directory})";

    public bool InstallPlugin
    {
        get => _installPlugin;
        set => SetField(ref _installPlugin, value);
    }

    public string PluginStatus
    {
        get => _pluginStatus;
        private set => SetField(ref _pluginStatus, value);
    }

    public void RefreshStatus()
    {
        PluginStatus = !_installer.IsInstalled(Install)
            ? "Plugin not installed"
            : _installer.IsUpToDate(Install) ? "Plugin installed" : "Plugin out of date";
        OnPropertyChanged(nameof(ExoModeText));
        OnPropertyChanged(nameof(IsExo));
        OnPropertyChanged(nameof(ExoToggleText));
    }

    public ExoDosBoxMode ExoMode => ExoDisplayMode.Get(Install);

    public bool IsExo => ExoMode != ExoDosBoxMode.NotApplicable;

    public string ExoModeText => ExoMode switch
    {
        ExoDosBoxMode.Fullscreen => "eXo DOSBox: fullscreen (on the game monitor)",
        ExoDosBoxMode.Windowed => "eXo DOSBox: windowed (on the game monitor)",
        _ => string.Empty,
    };

    public string ExoToggleText => ExoMode == ExoDosBoxMode.Fullscreen ? "Use windowed" : "Use fullscreen";

    /// <summary>Switches eXo's DOSBox setting the same way eXo's setup does.</summary>
    public string ToggleExoMode()
    {
        var next = ExoMode == ExoDosBoxMode.Fullscreen ? ExoDosBoxMode.Windowed : ExoDosBoxMode.Fullscreen;
        var ok = ExoDisplayMode.Set(Install, next);
        RefreshStatus();
        return ok
            ? $"{Name}: eXo DOSBox is now {(next == ExoDosBoxMode.Windowed ? "windowed" : "fullscreen")}."
            : $"{Name}: could not change eXo's setting.";
    }

    /// <summary>Installs or updates the plugin and returns a message for the user.</summary>
    public string InstallOrUpdate()
    {
        var result = _installer.Install(Install);
        RefreshStatus();
        return result switch
        {
            PluginInstallResult.Installed => $"{Name}: plugin installed. Restart LaunchBox if it is running.",
            PluginInstallResult.AlreadyUpToDate => $"{Name}: plugin already up to date.",
            PluginInstallResult.InUse => $"{Name}: LaunchBox is running and has the plugin loaded. Close LaunchBox, then install again from Settings.",
            PluginInstallResult.SourceMissing => $"{Name}: the plugin file is missing from the app folder. Reinstall LaunchBox Monitor Picker.",
            _ => $"{Name}: the plugin could not be installed. See the log for details.",
        };
    }

    public string Remove()
    {
        var result = _installer.Uninstall(Install);
        RefreshStatus();
        return result == PluginInstallResult.InUse
            ? $"{Name}: close LaunchBox first, then remove the plugin."
            : $"{Name}: plugin removed.";
    }
}
