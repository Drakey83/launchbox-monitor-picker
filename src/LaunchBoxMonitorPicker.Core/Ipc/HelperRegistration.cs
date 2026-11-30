// Compiled into both Core and the LaunchBox plugin (linked file). Base class library only.
namespace LaunchBoxMonitorPicker.Core.Ipc;

/// <summary>
/// How the LaunchBox plugin finds and starts the helper app. The app records its own location
/// under HKCU\Software\LaunchBoxMonitorPicker every time it starts (and the installer does too),
/// so the plugin can start it when LaunchBox starts, wherever it was installed or unzipped.
/// </summary>
public static class HelperRegistration
{
    public const string RegistryKeyPath = @"Software\LaunchBoxMonitorPicker";

    /// <summary>REG_SZ: full path to LaunchBoxMonitorPicker.exe.</summary>
    public const string ExePathValue = "ExePath";

    /// <summary>REG_DWORD: 1 = the plugin starts the app when LaunchBox or Big Box starts (default), 0 = never.</summary>
    public const string StartWithLaunchBoxValue = "StartWithLaunchBox";

    /// <summary>Process name of the helper, used to tell whether it is already running.</summary>
    public const string ProcessName = "LaunchBoxMonitorPicker";

    /// <summary>Command-line switch: started by the plugin (stay in the tray, do not start LaunchBox again).</summary>
    public const string StartedByLaunchBoxArgument = "--started-by-launchbox";

    /// <summary>Command-line switch followed by the LaunchBox folder that started the app.</summary>
    public const string LaunchBoxDirectoryArgument = "--launchbox-dir";
}
