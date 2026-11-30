using LaunchBoxMonitorPicker.Core.Frontend;
using LaunchBoxMonitorPicker.Core.Platform;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace LaunchBoxMonitorPicker.Win32;

/// <summary>Start-with-Windows via the per-user Run key (no admin rights needed).</summary>
public sealed class RunKeyStartupRegistration : IStartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private readonly string _valueName;
    private readonly string _command;

    public RunKeyStartupRegistration(string valueName, string executablePath)
    {
        _valueName = valueName;
        _command = $"\"{executablePath}\" --background";
    }

    public bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(_valueName) is string value && value.Length > 0;
    }

    public void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        if (enabled)
        {
            key.SetValue(_valueName, _command);
        }
        else
        {
            key.DeleteValue(_valueName, throwOnMissingValue: false);
        }
    }
}

/// <summary>Writes HKCU\Software\LaunchBoxMonitorPicker for the LaunchBox plugin.</summary>
public sealed class RegistryHelperRegistration : IHelperRegistration
{
    public void Register(string executablePath, bool startWithLaunchBox)
    {
        using var key = Registry.CurrentUser.CreateSubKey(LaunchBoxMonitorPicker.Core.Ipc.HelperRegistration.RegistryKeyPath, writable: true);
        key.SetValue(LaunchBoxMonitorPicker.Core.Ipc.HelperRegistration.ExePathValue, executablePath, RegistryValueKind.String);
        key.SetValue(LaunchBoxMonitorPicker.Core.Ipc.HelperRegistration.StartWithLaunchBoxValue, startWithLaunchBox ? 1 : 0, RegistryValueKind.DWord);
    }
}

/// <summary>Installed-programs entries (Inno Setup, eXo installers, LaunchBox's own installer).</summary>
public sealed class UninstallRegistryCandidateSource : ILaunchBoxCandidateSource
{
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";

    public string Name => "Installed programs (registry)";

    public IEnumerable<string> GetCandidates()
    {
        var results = new List<string>();
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using var root = RegistryKey.OpenBaseKey(hive, view);
                    using var uninstall = root.OpenSubKey(UninstallKey);
                    if (uninstall is null)
                    {
                        continue;
                    }

                    foreach (var name in uninstall.GetSubKeyNames())
                    {
                        using var app = uninstall.OpenSubKey(name);
                        var displayName = app?.GetValue("DisplayName") as string ?? string.Empty;
                        if (!displayName.Contains("LaunchBox", StringComparison.OrdinalIgnoreCase) &&
                            !displayName.StartsWith("eXo", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        AddIfPresent(results, app?.GetValue("InstallLocation") as string);
                        AddDirectoryOf(results, app?.GetValue("DisplayIcon") as string);
                        AddDirectoryOf(results, app?.GetValue("UninstallString") as string);
                    }
                }
                catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
                {
                    // Skip unreadable hives.
                }
            }
        }

        return results;
    }

    private static void AddIfPresent(List<string> results, string? path)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            results.Add(path);
        }
    }

    private static void AddDirectoryOf(List<string> results, string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return;
        }

        var path = command.Trim();
        if (path.StartsWith('"'))
        {
            var end = path.IndexOf('"', 1);
            path = end > 0 ? path[1..end] : path.Trim('"');
        }
        else
        {
            var comma = path.IndexOf(',', StringComparison.Ordinal);
            if (comma > 0)
            {
                path = path[..comma];
            }
        }

        try
        {
            AddIfPresent(results, Path.GetDirectoryName(path));
        }
        catch (ArgumentException)
        {
            // Not a path.
        }
    }
}

/// <summary>Start Menu and Desktop shortcuts whose name mentions LaunchBox, Big Box or eXo.</summary>
public sealed class ShortcutCandidateSource : ILaunchBoxCandidateSource
{
    public string Name => "Start Menu and Desktop shortcuts";

    public IEnumerable<string> GetCandidates()
    {
        var folders = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
        };

        var shortcuts = new List<string>();
        foreach (var folder in folders.Where(Directory.Exists))
        {
            try
            {
                shortcuts.AddRange(Directory.EnumerateFiles(folder, "*.lnk", SearchOption.AllDirectories)
                    .Where(f =>
                    {
                        var n = Path.GetFileNameWithoutExtension(f);
                        return n.Contains("LaunchBox", StringComparison.OrdinalIgnoreCase) ||
                               n.Contains("Big Box", StringComparison.OrdinalIgnoreCase) ||
                               n.Contains("BigBox", StringComparison.OrdinalIgnoreCase) ||
                               n.StartsWith("eXo", StringComparison.OrdinalIgnoreCase);
                    }));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Skip.
            }
        }

        return shortcuts.Select(ResolveShortcut).Where(t => !string.IsNullOrEmpty(t)).Cast<string>().ToList();
    }

    /// <summary>Reads a .lnk target through the Windows Script Host shell object (always present on Windows).</summary>
    private static string? ResolveShortcut(string shortcutPath)
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null)
            {
                return null;
            }

            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic link = shell.CreateShortcut(shortcutPath);
            return (string?)link.TargetPath;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or ArgumentException)
        {
            return null;
        }
    }
}

/// <summary>Fixed drives that are ready, as roots for <see cref="CommonPathsCandidateSource"/>.</summary>
public static class FixedDrives
{
    public static IEnumerable<string> Roots() =>
        DriveInfo.GetDrives()
            .Where(d => d.DriveType == DriveType.Fixed && SafeIsReady(d))
            .Select(d => d.RootDirectory.FullName);

    private static bool SafeIsReady(DriveInfo drive)
    {
        try
        {
            return drive.IsReady;
        }
        catch (IOException)
        {
            return false;
        }
    }
}

/// <summary>Logs when discovery ran, so a bug report shows where LaunchBox was looked for.</summary>
public static class DiscoveryLog
{
    public static void LogSources(ILogger logger, IEnumerable<ILaunchBoxCandidateSource> sources)
    {
        ArgumentNullException.ThrowIfNull(logger);
        logger.LogDebug("LaunchBox discovery sources: {Sources}", string.Join(", ", sources.Select(s => s.Name)));
    }
}
