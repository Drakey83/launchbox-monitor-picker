using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using LaunchBoxMonitorPicker.Core.Monitors;
using LaunchBoxMonitorPicker.Core.Platform;

namespace LaunchBoxMonitorPicker.App.Views;

/// <summary>Fills one monitor with a clear label so the user can confirm they picked the right one.</summary>
public partial class TestWindow : Window
{
    private const int Seconds = 8;
    private readonly MonitorInfo _monitor;
    private readonly IWindowService _windows;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private int _remaining = Seconds;

    public TestWindow(MonitorInfo monitor, string heading, IWindowService windows)
    {
        InitializeComponent();
        _monitor = monitor;
        _windows = windows;
        RoleText.Text = heading;
        NameText.Text = string.IsNullOrWhiteSpace(monitor.FriendlyName) ? monitor.GdiDeviceName : monitor.FriendlyName;
        ModeText.Text = monitor.CurrentMode.ToString();
        UpdateCountdown();

        // Start small and off to the side; it is moved to exact pixel bounds once it has a handle.
        Width = 200;
        Height = 200;
        WindowStartupLocation = WindowStartupLocation.Manual;

        _timer.Tick += (_, _) =>
        {
            _remaining--;
            if (_remaining <= 0)
            {
                Close();
            }
            else
            {
                UpdateCountdown();
            }
        };

        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            _windows.SetBounds(handle, _monitor.Bounds);
        };
        Loaded += (_, _) => _timer.Start();

        // Moving onto a monitor with a different DPI makes WPF resize the window; apply the exact bounds again.
        ContentRendered += (_, _) => _windows.SetBounds(new WindowInteropHelper(this).Handle, _monitor.Bounds);
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(() => _windows.SetBounds(new WindowInteropHelper(this).Handle, _monitor.Bounds));
        MouseDown += (_, _) => Close();
        KeyDown += (_, _) => Close();
        Closed += (_, _) => _timer.Stop();
    }

    private void UpdateCountdown() =>
        CountdownText.Text = $"Closes in {_remaining} s. Click or press any key to close.";

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        Close();
    }
}
