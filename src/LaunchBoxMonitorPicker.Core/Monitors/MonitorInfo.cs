using LaunchBoxMonitorPicker.Core.Geometry;

namespace LaunchBoxMonitorPicker.Core.Monitors;

/// <summary>A display mode (resolution and refresh rate).</summary>
public readonly record struct DisplayMode(int Width, int Height, int RefreshHz)
{
    public long Pixels => (long)Width * Height;

    public override string ToString() => RefreshHz > 0 ? $"{Width}x{Height} @ {RefreshHz} Hz" : $"{Width}x{Height}";
}

/// <summary>A monitor that is currently attached to the desktop.</summary>
public sealed record MonitorInfo
{
    /// <summary>
    /// Stable identity: the monitor's device interface path (for example
    /// <c>\\?\DISPLAY#DEL32B0#5&amp;4cd58d0&amp;0&amp;UID4352#{e6f07b5f-...}</c>). It contains the EDID
    /// manufacturer and product code plus the connector instance, and does not change when Windows
    /// renumbers displays.
    /// </summary>
    public required string DevicePath { get; init; }

    /// <summary>GDI device name such as <c>\\.\DISPLAY3</c>. Not stable; used only for API calls.</summary>
    public required string GdiDeviceName { get; init; }

    /// <summary>EDID friendly name, for example "DELL M781s". May be empty for generic monitors.</summary>
    public string FriendlyName { get; init; } = string.Empty;

    public required PixelRect Bounds { get; init; }

    public PixelRect WorkArea { get; init; }

    public bool IsPrimary { get; init; }

    public DisplayMode CurrentMode { get; init; }

    /// <summary>Every mode the monitor reports, used for the CRT heuristic and the mode picker.</summary>
    public IReadOnlyList<DisplayMode> SupportedModes { get; init; } = [];

    public string EdidManufacturer => DevicePathParser.Parse(DevicePath).Manufacturer;

    public string EdidProductCode => DevicePathParser.Parse(DevicePath).ProductCode;

    public DisplayMode MaxMode =>
        SupportedModes.Count == 0
            ? CurrentMode
            : SupportedModes.OrderByDescending(m => m.Pixels).ThenByDescending(m => m.RefreshHz).First();

    /// <summary>Human readable label: "DELL M781s (1024x768 @ 85 Hz)".</summary>
    public string DisplayLabel
    {
        get
        {
            var name = string.IsNullOrWhiteSpace(FriendlyName) ? GenericName : FriendlyName;
            return $"{name} ({CurrentMode})";
        }
    }

    private string GenericName =>
        string.IsNullOrEmpty(EdidManufacturer) ? "Generic monitor" : $"{EdidManufacturer} {EdidProductCode} monitor";
}
