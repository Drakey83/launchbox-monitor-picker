namespace LaunchBoxMonitorPicker.Core.Monitors;

/// <summary>Parts of a monitor device interface path.</summary>
public readonly record struct DevicePathParts(string Manufacturer, string ProductCode, string Instance);

/// <summary>
/// Parses monitor device paths of the form <c>\\?\DISPLAY#DEL32B0#5&amp;4cd58d0&amp;0&amp;UID4352#{guid}</c>
/// or PnP ids of the form <c>DISPLAY\DEL32B0\5&amp;4cd58d0&amp;0&amp;UID4352_0</c>.
/// </summary>
public static class DevicePathParser
{
    public static DevicePathParts Parse(string? devicePath)
    {
        if (string.IsNullOrWhiteSpace(devicePath))
        {
            return new DevicePathParts(string.Empty, string.Empty, string.Empty);
        }

        var parts = devicePath.Split(['#', '\\'], StringSplitOptions.RemoveEmptyEntries);
        var displayIndex = Array.FindIndex(parts, p => p.Equals("DISPLAY", StringComparison.OrdinalIgnoreCase));
        if (displayIndex < 0 || displayIndex + 1 >= parts.Length)
        {
            return new DevicePathParts(string.Empty, string.Empty, string.Empty);
        }

        var hardwareId = parts[displayIndex + 1];
        var instance = displayIndex + 2 < parts.Length ? parts[displayIndex + 2] : string.Empty;

        // EDID PnP ids are a 3-letter manufacturer code followed by a 4-hex-digit product code.
        if (hardwareId.Length >= 7)
        {
            return new DevicePathParts(
                hardwareId[..3].ToUpperInvariant(),
                hardwareId[3..].ToUpperInvariant(),
                instance);
        }

        return new DevicePathParts(hardwareId.ToUpperInvariant(), string.Empty, instance);
    }
}
