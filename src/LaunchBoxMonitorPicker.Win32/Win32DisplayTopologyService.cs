using System.Runtime.InteropServices;
using LaunchBoxMonitorPicker.Core.Platform;
using LaunchBoxMonitorPicker.Win32.Native;
using Microsoft.Extensions.Logging;
using static LaunchBoxMonitorPicker.Win32.Native.NativeMethods;

namespace LaunchBoxMonitorPicker.Win32;

/// <summary>
/// Temporarily makes a monitor the primary display by shifting every display's desktop position so
/// the chosen one sits at (0,0). Uses SetDisplayConfig without SDC_SAVE_TO_DATABASE, so the change
/// is never saved: restoring re-applies the saved layout, and a reboot restores it too.
/// </summary>
public sealed class Win32DisplayTopologyService : IDisplayTopologyService
{
    private readonly ILogger<Win32DisplayTopologyService> _logger;

    public Win32DisplayTopologyService(ILogger<Win32DisplayTopologyService> logger) => _logger = logger;

    public bool TryMakePrimary(string gdiDeviceName)
    {
        try
        {
            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out var pathCount, out var modeCount) != 0)
            {
                return false;
            }

            var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
            if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, 0) != 0)
            {
                return false;
            }

            paths = paths.Take((int)pathCount).ToArray();
            modes = modes.Take((int)modeCount).ToArray();

            var sourceIndex = FindSourceModeIndex(paths, modes, gdiDeviceName);
            if (sourceIndex < 0)
            {
                _logger.LogWarning("Could not find display {Device} in the current display configuration", gdiDeviceName);
                return false;
            }

            var offsetX = modes[sourceIndex].sourcePositionX;
            var offsetY = modes[sourceIndex].sourcePositionY;
            if (offsetX == 0 && offsetY == 0)
            {
                return true; // already primary
            }

            if (!TopologyMath.ShiftSourcePositions(modes, offsetX, offsetY))
            {
                return false;
            }

            var result = SetDisplayConfig((uint)paths.Length, paths, (uint)modes.Length, modes, SDC_APPLY | SDC_USE_SUPPLIED_DISPLAY_CONFIG | SDC_ALLOW_CHANGES);
            if (result != 0)
            {
                _logger.LogWarning("SetDisplayConfig refused to make {Device} primary (error {Code})", gdiDeviceName, result);
                return false;
            }

            _logger.LogInformation("Made {Device} the primary display (temporary)", gdiDeviceName);
            return true;
        }
        catch (Exception ex) when (ex is ExternalException or EntryPointNotFoundException)
        {
            _logger.LogError(ex, "Changing the primary display failed");
            return false;
        }
    }

    public bool RestoreSavedLayout()
    {
        var result = SetDisplayConfig(0, null, 0, null, SDC_APPLY | SDC_USE_DATABASE_CURRENT);
        if (result != 0)
        {
            _logger.LogError("Restoring the saved display layout failed (error {Code})", result);
        }
        else
        {
            _logger.LogInformation("Restored the saved display layout");
        }

        return result == 0;
    }

    private static int FindSourceModeIndex(DISPLAYCONFIG_PATH_INFO[] paths, DISPLAYCONFIG_MODE_INFO[] modes, string gdiDeviceName)
    {
        foreach (var path in paths)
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

            if (DisplayConfigGetDeviceInfo(ref source) == 0 &&
                string.Equals(source.viewGdiDeviceName, gdiDeviceName, StringComparison.OrdinalIgnoreCase) &&
                path.sourceInfo.modeInfoIdx < modes.Length &&
                modes[path.sourceInfo.modeInfoIdx].infoType == DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE)
            {
                return (int)path.sourceInfo.modeInfoIdx;
            }
        }

        return -1;
    }
}

/// <summary>Pure helper, unit tested.</summary>
internal static class TopologyMath
{
    /// <summary>Moves every source (desktop) position by (-offsetX, -offsetY). Returns false if there were no source modes.</summary>
    public static bool ShiftSourcePositions(DISPLAYCONFIG_MODE_INFO[] modes, int offsetX, int offsetY)
    {
        var any = false;
        for (var i = 0; i < modes.Length; i++)
        {
            if (modes[i].infoType != DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE)
            {
                continue;
            }

            modes[i].sourcePositionX -= offsetX;
            modes[i].sourcePositionY -= offsetY;
            any = true;
        }

        return any;
    }
}
