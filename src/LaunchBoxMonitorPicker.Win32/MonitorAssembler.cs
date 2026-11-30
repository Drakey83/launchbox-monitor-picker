using LaunchBoxMonitorPicker.Core.Geometry;
using LaunchBoxMonitorPicker.Core.Monitors;

namespace LaunchBoxMonitorPicker.Win32;

/// <summary>Raw data about one desktop monitor from EnumDisplayMonitors/GetMonitorInfo.</summary>
internal readonly record struct RawMonitor(string GdiDeviceName, PixelRect Bounds, PixelRect WorkArea, bool IsPrimary);

/// <summary>Raw data about the physical monitor behind a GDI source, from DisplayConfig or EnumDisplayDevices.</summary>
internal readonly record struct RawTarget(string DevicePath, string FriendlyName);

/// <summary>Combines the raw Win32 results into <see cref="MonitorInfo"/>. Pure, so it is unit tested.</summary>
internal static class MonitorAssembler
{
    /// <summary>Lowest refresh considered a real mode (filters 0/1 Hz "default" entries).</summary>
    private const int MinimumRealRefresh = 23;

    public static List<MonitorInfo> Build(
        IEnumerable<RawMonitor> monitors,
        IReadOnlyDictionary<string, RawTarget> targetsByGdiName,
        Func<string, IEnumerable<DisplayMode>> modes,
        Func<string, DisplayMode?> currentMode)
    {
        var result = new List<MonitorInfo>();
        foreach (var raw in monitors)
        {
            targetsByGdiName.TryGetValue(raw.GdiDeviceName, out var target);
            var devicePath = string.IsNullOrWhiteSpace(target.DevicePath)
                ? "GDI:" + raw.GdiDeviceName // last resort; not stable, but never empty
                : target.DevicePath;

            var current = currentMode(raw.GdiDeviceName) ?? new DisplayMode(raw.Bounds.Width, raw.Bounds.Height, 0);
            result.Add(new MonitorInfo
            {
                DevicePath = devicePath,
                GdiDeviceName = raw.GdiDeviceName,
                FriendlyName = target.FriendlyName?.Trim() ?? string.Empty,
                Bounds = raw.Bounds,
                WorkArea = raw.WorkArea,
                IsPrimary = raw.IsPrimary,
                CurrentMode = current,
                SupportedModes = NormalizeModes(modes(raw.GdiDeviceName), current),
            });
        }

        // Primary first, then left-to-right, top-to-bottom: a stable, human-friendly order.
        return result
            .OrderByDescending(m => m.IsPrimary)
            .ThenBy(m => m.Bounds.X)
            .ThenBy(m => m.Bounds.Y)
            .ToList();
    }

    /// <summary>Distinct modes, sorted largest first, always including the current mode.</summary>
    public static List<DisplayMode> NormalizeModes(IEnumerable<DisplayMode> modes, DisplayMode current) =>
        modes
            .Where(m => m.Width > 0 && m.Height > 0 && m.RefreshHz >= MinimumRealRefresh)
            .Append(current)
            .Where(m => m.Width > 0 && m.Height > 0)
            .Distinct()
            .OrderByDescending(m => m.Pixels)
            .ThenByDescending(m => m.RefreshHz)
            .ToList();
}
