namespace LaunchBoxMonitorPicker.Core.Frontend;

/// <summary>A LaunchBox installation (one machine can have several, e.g. one per eXo collection).</summary>
public sealed record LaunchBoxInstall(string Directory)
{
    public string LaunchBoxExe => Path.Combine(Directory, "LaunchBox.exe");

    public string BigBoxExe => Path.Combine(Directory, "BigBox.exe");

    public bool HasBigBox => File.Exists(BigBoxExe);

    public string PluginsDirectory => Path.Combine(Directory, "Plugins");

    /// <summary>Short name: the collection folder for eXo installs ("eXoDOS"), otherwise the folder name.</summary>
    public string DisplayName
    {
        get
        {
            var name = Path.GetFileName(Directory.TrimEnd('\\', '/'));
            return string.IsNullOrEmpty(name) ? Directory : name;
        }
    }

    public override string ToString() => $"{DisplayName} ({Directory})";
}

/// <summary>A source of folders that might contain LaunchBox (registry, Start Menu, common paths...).</summary>
public interface ILaunchBoxCandidateSource
{
    string Name { get; }

    /// <summary>Paths to LaunchBox.exe files or to folders that may contain one.</summary>
    IEnumerable<string> GetCandidates();
}

/// <summary>Finds LaunchBox installs from several sources, validates and de-duplicates them.</summary>
public sealed class LaunchBoxLocator
{
    private readonly IReadOnlyList<ILaunchBoxCandidateSource> _sources;

    public LaunchBoxLocator(IEnumerable<ILaunchBoxCandidateSource> sources) => _sources = sources.ToList();

    public IReadOnlyList<LaunchBoxInstall> Discover()
    {
        var found = new Dictionary<string, LaunchBoxInstall>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in _sources)
        {
            IEnumerable<string> candidates;
            try
            {
                candidates = source.GetCandidates().ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                continue;
            }

            foreach (var candidate in candidates)
            {
                var install = TryResolve(candidate);
                if (install is not null)
                {
                    found.TryAdd(install.Directory, install);
                }
            }
        }

        return found.Values.OrderBy(i => i.Directory, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Turns a candidate path into an install. Accepts the install folder, LaunchBox.exe / BigBox.exe,
    /// or the Core subfolder (where the real executables live in LaunchBox 11+).
    /// </summary>
    public static LaunchBoxInstall? TryResolve(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return null;
        }

        try
        {
            var path = Path.GetFullPath(Environment.ExpandEnvironmentVariables(candidate.Trim().Trim('"')));
            var directory = File.Exists(path) ? Path.GetDirectoryName(path) : path;
            if (string.IsNullOrEmpty(directory))
            {
                return null;
            }

            if (string.Equals(Path.GetFileName(directory), "Core", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(Path.Combine(Path.GetDirectoryName(directory) ?? string.Empty, "LaunchBox.exe")))
            {
                directory = Path.GetDirectoryName(directory)!;
            }

            return File.Exists(Path.Combine(directory, "LaunchBox.exe"))
                ? new LaunchBoxInstall(directory.TrimEnd('\\', '/'))
                : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or System.Security.SecurityException)
        {
            return null;
        }
    }
}

/// <summary>
/// Common install locations on every fixed drive: X:\LaunchBox, X:\Games\LaunchBox, the user profile,
/// and the eXo layout (X:\eXo*\&lt;collection&gt;\LaunchBox.exe), which installs one LaunchBox per collection.
/// </summary>
public sealed class CommonPathsCandidateSource : ILaunchBoxCandidateSource
{
    private readonly IReadOnlyList<string> _driveRoots;
    private readonly string _userProfile;

    public CommonPathsCandidateSource(IEnumerable<string> driveRoots, string userProfile)
    {
        _driveRoots = driveRoots.ToList();
        _userProfile = userProfile;
    }

    public string Name => "Common install paths";

    public IEnumerable<string> GetCandidates()
    {
        if (!string.IsNullOrEmpty(_userProfile))
        {
            yield return Path.Combine(_userProfile, "LaunchBox");
            yield return Path.Combine(_userProfile, "Documents", "LaunchBox");
        }

        foreach (var root in _driveRoots)
        {
            yield return Path.Combine(root, "LaunchBox");
            yield return Path.Combine(root, "Games", "LaunchBox");
            yield return Path.Combine(root, "Emulation", "LaunchBox");
            yield return Path.Combine(root, "Program Files", "LaunchBox");
            yield return Path.Combine(root, "Program Files (x86)", "LaunchBox");

            foreach (var exoRoot in SafeDirectories(root, "eXo*"))
            {
                yield return exoRoot;
                foreach (var collection in SafeDirectories(exoRoot, "*"))
                {
                    yield return collection;
                }
            }
        }
    }

    private static IEnumerable<string> SafeDirectories(string path, string pattern)
    {
        try
        {
            return Directory.Exists(path) ? Directory.GetDirectories(path, pattern) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
