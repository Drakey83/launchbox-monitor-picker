namespace LaunchBoxMonitorPicker.Core.Monitors;

/// <summary>
/// A persisted reference to a monitor. Stores enough to find the same physical monitor again
/// even if Windows renumbers displays or the monitor moves to a different port.
/// </summary>
public sealed record MonitorRef
{
    public string DevicePath { get; init; } = string.Empty;

    public string EdidManufacturer { get; init; } = string.Empty;

    public string EdidProductCode { get; init; } = string.Empty;

    public string FriendlyName { get; init; } = string.Empty;

    public static MonitorRef From(MonitorInfo monitor) => new()
    {
        DevicePath = monitor.DevicePath,
        EdidManufacturer = monitor.EdidManufacturer,
        EdidProductCode = monitor.EdidProductCode,
        FriendlyName = monitor.FriendlyName,
    };

    public override string ToString() =>
        string.IsNullOrWhiteSpace(FriendlyName) ? DevicePath : $"{FriendlyName} [{DevicePath}]";
}
