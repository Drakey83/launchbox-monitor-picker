using Microsoft.Extensions.Logging;

namespace LaunchBoxMonitorPicker.Core.Frontend;

public enum PluginInstallResult
{
    Installed,
    AlreadyUpToDate,
    SourceMissing,

    /// <summary>The plugin DLL is in use; LaunchBox must be closed first.</summary>
    InUse,
    Failed,
}

/// <summary>Copies the LaunchBox plugin into (or removes it from) an install's Plugins folder.</summary>
public sealed class PluginInstaller
{
    public const string PluginFolderName = "LaunchBoxMonitorPicker";
    public const string PluginFileName = "LaunchBoxMonitorPicker.LaunchBoxPlugin.dll";

    private readonly string _pluginSourceDirectory;
    private readonly ILogger<PluginInstaller> _logger;

    /// <param name="pluginSourceDirectory">Folder that holds the built plugin DLL (shipped next to the app).</param>
    public PluginInstaller(string pluginSourceDirectory, ILogger<PluginInstaller> logger)
    {
        _pluginSourceDirectory = pluginSourceDirectory;
        _logger = logger;
    }

    public string SourcePluginPath => Path.Combine(_pluginSourceDirectory, PluginFileName);

    public static string InstalledPluginPath(LaunchBoxInstall install)
    {
        ArgumentNullException.ThrowIfNull(install);
        return Path.Combine(install.PluginsDirectory, PluginFolderName, PluginFileName);
    }

    public bool IsInstalled(LaunchBoxInstall install) => File.Exists(InstalledPluginPath(install));

    /// <summary>
    /// True when the installed copy is the shipped one. Since 0.4.0 the shipped file is the plugin
    /// loader, whose assembly version is pinned and only bumped when the loader itself changes, so
    /// two builds of the same loader count as up to date (their bytes differ by build details only).
    /// Older plugins carry the app's version and are replaced. Files that are not assemblies are
    /// compared byte for byte.
    /// </summary>
    public bool IsUpToDate(LaunchBoxInstall install)
    {
        var installed = InstalledPluginPath(install);
        if (!File.Exists(installed) || !File.Exists(SourcePluginPath))
        {
            return false;
        }

        try
        {
            if (TryGetAssemblyIdentity(installed) is { } installedIdentity && TryGetAssemblyIdentity(SourcePluginPath) is { } sourceIdentity)
            {
                return installedIdentity == sourceIdentity;
            }

            return File.ReadAllBytes(installed).AsSpan().SequenceEqual(File.ReadAllBytes(SourcePluginPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Locked or unreadable: treat as not up to date; Install reports the real problem.
            return false;
        }
    }

    public PluginInstallResult Install(LaunchBoxInstall install)
    {
        ArgumentNullException.ThrowIfNull(install);
        if (!File.Exists(SourcePluginPath))
        {
            _logger.LogError("Plugin file not found at {Path}", SourcePluginPath);
            return PluginInstallResult.SourceMissing;
        }

        if (IsUpToDate(install))
        {
            return PluginInstallResult.AlreadyUpToDate;
        }

        try
        {
            var target = InstalledPluginPath(install);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(SourcePluginPath, target, overwrite: true);
            _logger.LogInformation("Installed plugin into {Path}", target);
            return PluginInstallResult.Installed;
        }
        catch (IOException ex) when (IsSharingViolation(ex))
        {
            _logger.LogWarning("Plugin in {Dir} is in use; LaunchBox must be closed to update it", install.Directory);
            return PluginInstallResult.InUse;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not install plugin into {Dir}", install.Directory);
            return PluginInstallResult.Failed;
        }
    }

    public PluginInstallResult Uninstall(LaunchBoxInstall install)
    {
        ArgumentNullException.ThrowIfNull(install);
        var folder = Path.GetDirectoryName(InstalledPluginPath(install))!;
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }

            return PluginInstallResult.Installed;
        }
        catch (IOException ex) when (IsSharingViolation(ex))
        {
            return PluginInstallResult.InUse;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not remove plugin from {Dir}", install.Directory);
            return PluginInstallResult.Failed;
        }
    }

    private static string? TryGetAssemblyIdentity(string path)
    {
        try
        {
            var name = System.Reflection.AssemblyName.GetAssemblyName(path);
            return $"{name.Name}, {name.Version}";
        }
        catch (Exception ex) when (ex is BadImageFormatException or FileLoadException or ArgumentException)
        {
            return null;
        }
    }

    // ERROR_SHARING_VIOLATION (32) and ERROR_LOCK_VIOLATION (33) surface as HResult 0x80070020/21.
    private static bool IsSharingViolation(IOException ex) => (ex.HResult & 0xFFFF) is 32 or 33;
}
