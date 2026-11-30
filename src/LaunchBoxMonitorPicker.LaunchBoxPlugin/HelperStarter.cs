using System.Diagnostics;
using LaunchBoxMonitorPicker.Core.Ipc;
using Microsoft.Win32;

namespace LaunchBoxMonitorPicker.LaunchBoxPlugin;

/// <summary>Starts the helper app if it is not running. Implementations must not throw.</summary>
internal interface IHelperStarter
{
    bool IsRunning();

    /// <summary>Starts the helper (tray only). Returns true if a start was attempted.</summary>
    bool TryStart(string launchBoxDirectory);
}

/// <summary>Finds the helper through the path it records in the registry.</summary>
internal sealed class RegistryHelperStarter : IHelperStarter
{
    /// <summary>
    /// The helper to start, or null if starting it is switched off or it cannot be found. Uses the
    /// path the app records in the registry, falling back to the installer's default folder so a
    /// missing or stale registry entry never stops the app from starting with LaunchBox.
    /// </summary>
    internal static string? FindHelper()
    {
        using var key = Registry.CurrentUser.OpenSubKey(HelperRegistration.RegistryKeyPath);
        if (key?.GetValue(HelperRegistration.StartWithLaunchBoxValue) is int and 0)
        {
            return null;
        }

        if (key?.GetValue(HelperRegistration.ExePathValue) is string recorded && File.Exists(recorded))
        {
            return recorded;
        }

        var installed = DefaultInstallPath();
        return File.Exists(installed) ? installed : null;
    }

    /// <summary>Where the installer puts the app (per user, no admin rights).</summary>
    internal static string DefaultInstallPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs",
        "LaunchBoxMonitorPicker",
        "LaunchBoxMonitorPicker.exe");

    public bool IsRunning()
    {
        try
        {
            var processes = Process.GetProcessesByName(HelperRegistration.ProcessName);
            foreach (var process in processes)
            {
                process.Dispose();
            }

            return processes.Length > 0;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    public bool TryStart(string launchBoxDirectory)
    {
        try
        {
            var exe = FindHelper();
            if (exe is null)
            {
                return false;
            }

            var start = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? string.Empty,
            };
            start.ArgumentList.Add(HelperRegistration.StartedByLaunchBoxArgument);
            if (!string.IsNullOrEmpty(launchBoxDirectory))
            {
                start.ArgumentList.Add(HelperRegistration.LaunchBoxDirectoryArgument);
                start.ArgumentList.Add(launchBoxDirectory);
            }

            using var process = Process.Start(start);
            return process is not null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException
                                       or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
