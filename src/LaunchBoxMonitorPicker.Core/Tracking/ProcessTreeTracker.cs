using LaunchBoxMonitorPicker.Core.Platform;

namespace LaunchBoxMonitorPicker.Core.Tracking;

/// <summary>
/// Follows every process a game launch creates under the LaunchBox process, including hops through
/// cmd.exe batch files (eXo games are LaunchBox → cmd → cmd → emulator). A child stays tracked after
/// its parent exits, because the tracker records it while the parent is still alive.
/// </summary>
public sealed class ProcessTreeTracker
{
    /// <summary>Processes that are part of LaunchBox itself and are never a game.</summary>
    private static readonly HashSet<string> IgnoredExecutables = new(StringComparer.OrdinalIgnoreCase)
    {
        "LaunchBox.exe",
        "BigBox.exe",
        "LaunchBox.Health.exe",
        "CefSharp.BrowserSubprocess.exe",
        "msedgewebview2.exe",
    };

    private readonly int _rootProcessId;
    private readonly DateTimeOffset _launchStartedUtc;
    private readonly Func<int, DateTimeOffset?> _startTimeLookup;
    private readonly HashSet<int> _tracked = [];
    private readonly HashSet<int> _rejectedRootChildren = [];

    /// <param name="rootProcessId">The LaunchBox (or Big Box) process id.</param>
    /// <param name="launchStartedUtc">When the launch began. Direct children of the root that started before this (minus a small slack) are not part of the game.</param>
    /// <param name="startTimeLookup">Returns a process's creation time; only called for direct children of the root.</param>
    public ProcessTreeTracker(int rootProcessId, DateTimeOffset launchStartedUtc, Func<int, DateTimeOffset?> startTimeLookup)
    {
        _rootProcessId = rootProcessId;
        _launchStartedUtc = launchStartedUtc;
        _startTimeLookup = startTimeLookup;
    }

    /// <summary>Allowed clock skew between the plugin's timestamp and process creation.</summary>
    public static TimeSpan StartTimeSlack { get; } = TimeSpan.FromSeconds(3);

    public IReadOnlySet<int> TrackedProcessIds => _tracked;

    /// <summary>True once at least one game process has been seen.</summary>
    public bool HasSeenGameProcess => _tracked.Count > 0;

    /// <summary>Adds newly created descendants from a fresh snapshot.</summary>
    public void Update(IReadOnlyList<ProcessEntry> snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        bool added;
        do
        {
            added = false;
            foreach (var process in snapshot)
            {
                if (process.ProcessId == _rootProcessId || _tracked.Contains(process.ProcessId) ||
                    IgnoredExecutables.Contains(process.ExecutableName))
                {
                    continue;
                }

                if (_tracked.Contains(process.ParentProcessId) || IsNewChildOfRoot(process))
                {
                    _tracked.Add(process.ProcessId);
                    added = true;
                }
            }
        }
        while (added);
    }

    /// <summary>Tracked processes that are still running in <paramref name="snapshot"/>.</summary>
    public IReadOnlyList<ProcessEntry> AliveProcesses(IReadOnlyList<ProcessEntry> snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return snapshot.Where(p => _tracked.Contains(p.ProcessId)).ToList();
    }

    private bool IsNewChildOfRoot(ProcessEntry process)
    {
        if (process.ParentProcessId != _rootProcessId || _rejectedRootChildren.Contains(process.ProcessId))
        {
            return false;
        }

        var started = _startTimeLookup(process.ProcessId);
        if (started is null || started.Value < _launchStartedUtc - StartTimeSlack)
        {
            // Pre-existing helper of LaunchBox (or inaccessible): remember so we don't look it up again.
            _rejectedRootChildren.Add(process.ProcessId);
            return false;
        }

        return true;
    }
}
