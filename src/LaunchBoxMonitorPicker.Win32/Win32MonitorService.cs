using System.Runtime.InteropServices;
using LaunchBoxMonitorPicker.Core.Geometry;
using LaunchBoxMonitorPicker.Core.Monitors;
using LaunchBoxMonitorPicker.Core.Platform;
using LaunchBoxMonitorPicker.Win32.Native;
using Microsoft.Extensions.Logging;
using static LaunchBoxMonitorPicker.Win32.Native.NativeMethods;

namespace LaunchBoxMonitorPicker.Win32;

/// <summary>
/// Discovers monitors at runtime. Identity comes from the DisplayConfig API (monitor device path and
/// EDID friendly name), falling back to EnumDisplayDevices; nothing is ever keyed on the display number.
/// </summary>
public sealed class Win32MonitorService : IMonitorService
{
    private readonly ILogger<Win32MonitorService> _logger;

    /// <summary>A full scan at most every 5 minutes while nothing changes; see <see cref="MonitorSnapshotCache"/>.</summary>
    private readonly MonitorSnapshotCache _cache = new(TimeSpan.FromMinutes(5));

    public Win32MonitorService(ILogger<Win32MonitorService> logger) => _logger = logger;

    /// <summary>
    /// The monitors, from the last full scan while the layout is unchanged. Callers can call this as
    /// often as they like (the routing engine does, several times a second while a game runs).
    /// </summary>
    public IReadOnlyList<MonitorInfo> GetMonitors()
    {
        try
        {
            var raw = EnumerateDesktopMonitors();
            return _cache.Get(Signature(raw), () => Scan(raw));
        }
        catch (Exception ex) when (ex is ExternalException or EntryPointNotFoundException or DllNotFoundException)
        {
            _logger.LogError(ex, "Monitor enumeration failed");
            return [];
        }
    }

    /// <summary>
    /// Cheap description of the desktop layout: each monitor's position, work area, primary flag and
    /// current mode. Any change (monitor added, moved, resolution or refresh changed) changes it.
    /// </summary>
    internal static string Signature(IReadOnlyList<RawMonitor> raw) =>
        string.Join(';', raw.Select(m => $"{m.GdiDeviceName}={m.Bounds}/{m.WorkArea}/{m.IsPrimary}/{CurrentMode(m.GdiDeviceName)}"));

    private IReadOnlyList<MonitorInfo> Scan(List<RawMonitor> raw)
    {
        {
            var targets = QueryDisplayConfigTargets();
            foreach (var monitor in raw.Where(m => !targets.ContainsKey(m.GdiDeviceName)))
            {
                var fallback = QueryDisplayDevice(monitor.GdiDeviceName);
                if (fallback is { } target)
                {
                    targets[monitor.GdiDeviceName] = target;
                }
            }

            return MonitorAssembler.Build(raw, targets, EnumerateModes, CurrentMode);
        }
    }

    private static List<RawMonitor> EnumerateDesktopMonitors()
    {
        var result = new List<RawMonitor>();
        EnumDisplayMonitors(0, 0, (nint handle, nint _, ref RECT _, nint _) =>
        {
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(handle, ref info))
            {
                result.Add(new RawMonitor(
                    info.szDevice,
                    PixelRect.FromEdges(info.rcMonitor.left, info.rcMonitor.top, info.rcMonitor.right, info.rcMonitor.bottom),
                    PixelRect.FromEdges(info.rcWork.left, info.rcWork.top, info.rcWork.right, info.rcWork.bottom),
                    (info.dwFlags & MONITORINFOF_PRIMARY) != 0));
            }

            return true;
        }, 0);
        return result;
    }

    private Dictionary<string, RawTarget> QueryDisplayConfigTargets()
    {
        var result = new Dictionary<string, RawTarget>(StringComparer.OrdinalIgnoreCase);
        if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out var pathCount, out var modeCount) != 0)
        {
            return result;
        }

        var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
        var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
        if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, 0) != 0)
        {
            _logger.LogDebug("QueryDisplayConfig failed; falling back to EnumDisplayDevices");
            return result;
        }

        foreach (var path in paths.Take((int)pathCount))
        {
            var source = new DISPLAYCONFIG_SOURCE_DEVICE_NAME
            {
                header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                {
                    type = DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME,
                    size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(),
                    adapterId = path.sourceInfo.adapterId,
                    id = path.sourceInfo.id,
                },
            };
            var target = new DISPLAYCONFIG_TARGET_DEVICE_NAME
            {
                header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                {
                    type = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME,
                    size = (uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>(),
                    adapterId = path.targetInfo.adapterId,
                    id = path.targetInfo.id,
                },
            };

            if (DisplayConfigGetDeviceInfo(ref source) != 0 || DisplayConfigGetDeviceInfo(ref target) != 0)
            {
                continue;
            }

            // In clone mode one source has several targets; the first one identifies the monitor.
            if (!string.IsNullOrEmpty(target.monitorDevicePath))
            {
                result.TryAdd(source.viewGdiDeviceName, new RawTarget(target.monitorDevicePath, target.monitorFriendlyDeviceName));
            }
        }

        return result;
    }

    private static RawTarget? QueryDisplayDevice(string gdiDeviceName)
    {
        var device = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
        return EnumDisplayDevices(gdiDeviceName, 0, ref device, EDD_GET_DEVICE_INTERFACE_NAME) && !string.IsNullOrEmpty(device.DeviceID)
            ? new RawTarget(device.DeviceID, device.DeviceString)
            : null;
    }

    private static IEnumerable<DisplayMode> EnumerateModes(string gdiDeviceName)
    {
        var modes = new List<DisplayMode>();
        var mode = NewDevMode();
        for (var i = 0; i < 4096 && EnumDisplaySettings(gdiDeviceName, i, ref mode); i++)
        {
            if (mode.dmBitsPerPel >= 16)
            {
                modes.Add(new DisplayMode((int)mode.dmPelsWidth, (int)mode.dmPelsHeight, (int)mode.dmDisplayFrequency));
            }

            mode = NewDevMode();
        }

        return modes;
    }

    private static DisplayMode? CurrentMode(string gdiDeviceName)
    {
        var mode = NewDevMode();
        return EnumDisplaySettings(gdiDeviceName, ENUM_CURRENT_SETTINGS, ref mode)
            ? new DisplayMode((int)mode.dmPelsWidth, (int)mode.dmPelsHeight, (int)mode.dmDisplayFrequency)
            : null;
    }

    internal static DEVMODE NewDevMode() => new()
    {
        dmDeviceName = string.Empty,
        dmFormName = string.Empty,
        dmSize = (ushort)Marshal.SizeOf<DEVMODE>(),
    };
}

/// <summary>Dynamic (non-persistent) display mode changes.</summary>
public sealed class Win32DisplayModeService : IDisplayModeService
{
    private readonly ILogger<Win32DisplayModeService> _logger;

    public Win32DisplayModeService(ILogger<Win32DisplayModeService> logger) => _logger = logger;

    public bool TrySetMode(string gdiDeviceName, DisplayMode mode)
    {
        var devMode = Win32MonitorService.NewDevMode();
        devMode.dmPelsWidth = (uint)mode.Width;
        devMode.dmPelsHeight = (uint)mode.Height;
        devMode.dmFields = DM_PELSWIDTH | DM_PELSHEIGHT;
        if (mode.RefreshHz > 0)
        {
            devMode.dmDisplayFrequency = (uint)mode.RefreshHz;
            devMode.dmFields |= DM_DISPLAYFREQUENCY;
        }

        // Test first so an unsupported mode never blanks the monitor.
        var test = ChangeDisplaySettingsEx(gdiDeviceName, ref devMode, 0, CDS_TEST, 0);
        if (test != DISP_CHANGE_SUCCESSFUL)
        {
            _logger.LogWarning("Mode {Mode} is not supported on {Device} (code {Code})", mode, gdiDeviceName, test);
            return false;
        }

        // Flags 0 = dynamic change, not written to the registry: a reboot or sign-out always undoes it.
        var result = ChangeDisplaySettingsEx(gdiDeviceName, ref devMode, 0, 0, 0);
        if (result != DISP_CHANGE_SUCCESSFUL)
        {
            _logger.LogWarning("Changing {Device} to {Mode} failed (code {Code})", gdiDeviceName, mode, result);
        }

        return result == DISP_CHANGE_SUCCESSFUL;
    }

    public bool RestoreDefaultMode(string gdiDeviceName)
    {
        // A null DEVMODE resets the device to the mode stored in the registry.
        var result = ChangeDisplaySettingsEx(gdiDeviceName, 0, 0, 0, 0);
        return result == DISP_CHANGE_SUCCESSFUL;
    }
}
