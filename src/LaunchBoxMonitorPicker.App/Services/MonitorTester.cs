using LaunchBoxMonitorPicker.App.Views;
using LaunchBoxMonitorPicker.Core.Monitors;
using LaunchBoxMonitorPicker.Core.Platform;

namespace LaunchBoxMonitorPicker.App.Services;

/// <summary>Opens the full-screen identification window on a monitor.</summary>
public sealed class MonitorTester
{
    private readonly IWindowService _windows;

    public MonitorTester(IWindowService windows) => _windows = windows;

    public void Test(MonitorInfo monitor, string heading)
    {
        var window = new TestWindow(monitor, heading, _windows);
        window.Show();
    }
}
