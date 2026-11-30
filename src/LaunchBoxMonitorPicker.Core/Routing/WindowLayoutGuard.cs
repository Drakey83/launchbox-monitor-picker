using LaunchBoxMonitorPicker.Core.Geometry;
using LaunchBoxMonitorPicker.Core.Platform;
using LaunchBoxMonitorPicker.Core.Tracking;
using Microsoft.Extensions.Logging;

namespace LaunchBoxMonitorPicker.Core.Routing;

/// <summary>
/// Changing the primary display makes Windows rearrange other applications' windows. This records
/// where every ordinary window was before the change and, after the saved layout is restored, puts
/// back any window that Windows moved. It only undoes the side effect of our own display change.
/// </summary>
public sealed class WindowLayoutGuard
{
    /// <summary>Shell windows that Explorer repositions itself after a display change.</summary>
    private static readonly string[] ShellClasses =
    [
        "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Progman", "WorkerW", "EdgeUiInputTopWndClass", "EdgeUiInputWndClass",
    ];

    private readonly IWindowService _windows;
    private readonly ILogger _logger;
    private readonly int _ownProcessId;
    private Dictionary<nint, WindowInfo> _snapshot = [];

    public WindowLayoutGuard(IWindowService windows, ILogger logger, int ownProcessId)
    {
        _windows = windows;
        _logger = logger;
        _ownProcessId = ownProcessId;
    }

    public int Count => _snapshot.Count;

    /// <summary>Records the current position of ordinary visible windows.</summary>
    public void Capture()
    {
        _snapshot = _windows.GetTopLevelWindows()
            .Where(IsGuarded)
            .GroupBy(w => w.Handle)
            .ToDictionary(g => g.Key, g => g.First());
    }

    /// <summary>
    /// Moves windows back where <see cref="Capture"/> found them. Windows that were closed, or that are
    /// now minimized, are left alone. Returns how many windows were put back.
    /// </summary>
    public int Restore()
    {
        var restored = 0;
        foreach (var (handle, before) in _snapshot)
        {
            var now = _windows.GetWindow(handle);
            if (now is null || now.IsMinimized || !now.IsVisible || now.Bounds.ApproximatelyEquals(before.Bounds))
            {
                continue;
            }

            if (before.IsMaximized)
            {
                // Put the restored window on its original monitor, then maximize it there again.
                _windows.ShowNormal(handle);
                _windows.SetBounds(handle, Shrink(before.Bounds));
                _windows.Maximize(handle);
            }
            else
            {
                _windows.SetBounds(handle, before.Bounds);
            }

            restored++;
        }

        if (restored > 0)
        {
            _logger.LogInformation("Put {Count} window(s) back where they were before the display change", restored);
        }

        _snapshot = [];
        return restored;
    }

    private bool IsGuarded(WindowInfo w) =>
        w.IsVisible && !w.IsMinimized && !w.IsOwned && !w.IsToolWindow && w.ProcessId != _ownProcessId &&
        w.Bounds.Width >= WindowMatcher.MinimumWidth && w.Bounds.Height >= WindowMatcher.MinimumHeight &&
        !ShellClasses.Contains(w.ClassName, StringComparer.OrdinalIgnoreCase);

    /// <summary>A maximized window's rectangle overhangs its monitor; shrink it so it sits fully inside before maximizing.</summary>
    private static PixelRect Shrink(PixelRect maximized) =>
        new(maximized.X + 16, maximized.Y + 16, Math.Max(200, maximized.Width - 32), Math.Max(150, maximized.Height - 32));
}
