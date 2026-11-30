using LaunchBoxMonitorPicker.Core.Monitors;

namespace LaunchBoxMonitorPicker.Win32;

/// <summary>
/// Keeps the last full monitor scan and returns it while the desktop layout has not changed.
/// <para>
/// A full scan (DisplayConfig names plus every display mode of every monitor) goes through the graphics
/// driver and Windows' display lock: about 30–60 ms with five monitors and 600 modes. The mouse cursor
/// needs that same lock, so scanning several times a second while a game ran froze the game every time
/// the mouse moved (DOSBox: stuttering music and game speed). The layout is checked with a cheap
/// signature instead (monitor positions, work areas and current modes, ~0.05 ms); only a change, or the
/// maximum age, triggers a new full scan.
/// </para>
/// </summary>
public sealed class MonitorSnapshotCache
{
    private readonly TimeSpan _maxAge;
    private readonly Func<DateTime> _now;
    private readonly object _gate = new();
    private string? _signature;
    private IReadOnlyList<MonitorInfo>? _monitors;
    private DateTime _scannedAt;

    public MonitorSnapshotCache(TimeSpan maxAge, Func<DateTime>? now = null)
    {
        _maxAge = maxAge;
        _now = now ?? (() => DateTime.UtcNow);
    }

    /// <summary>Full scans done so far (tests, diagnostics).</summary>
    public int Scans { get; private set; }

    /// <summary>The cached monitors if <paramref name="signature"/> still matches, else a new scan.</summary>
    public IReadOnlyList<MonitorInfo> Get(string signature, Func<IReadOnlyList<MonitorInfo>> scan)
    {
        ArgumentNullException.ThrowIfNull(scan);
        lock (_gate)
        {
            var now = _now();
            if (_monitors is not null && string.Equals(signature, _signature, StringComparison.Ordinal) && now - _scannedAt < _maxAge)
            {
                return _monitors;
            }

            var monitors = scan();
            Scans++;

            // A failed scan (nothing found) is never kept: the next call tries again.
            if (monitors.Count > 0)
            {
                _signature = signature;
                _monitors = monitors;
                _scannedAt = now;
            }
            else
            {
                _monitors = null;
            }

            return monitors;
        }
    }

    public void Invalidate()
    {
        lock (_gate)
        {
            _monitors = null;
        }
    }
}
