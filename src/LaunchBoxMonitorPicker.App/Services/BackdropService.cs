using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using LaunchBoxMonitorPicker.Core.Geometry;
using LaunchBoxMonitorPicker.Core.Platform;
using LaunchBoxMonitorPicker.Win32;

namespace LaunchBoxMonitorPicker.App.Services;

/// <summary>
/// Black window that sits directly behind a size-locked game on the game monitor, so the game
/// looks fullscreen (letterboxed). It is click-through and never takes focus.
/// </summary>
internal sealed class BackdropService : IBackdropService
{
    public IDisposable Show(PixelRect bounds, nint gameWindow)
    {
        var token = new Token();

        // Called from the routing thread: create the window asynchronously on the UI thread.
        App.RunOnUiThread(() =>
        {
            if (token.IsDisposed)
            {
                return;
            }

            var window = new Window
            {
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                ShowActivated = false,

                // Topmost so it covers the taskbar; it is then placed directly below the (topmost) game.
                Topmost = true,
                Focusable = false,
                Background = Brushes.Black,
                Title = "LaunchBox Monitor Picker backdrop",
                Width = 1,
                Height = 1,
                Left = bounds.X,
                Top = bounds.Y,
            };
            window.SourceInitialized += (_, _) =>
                Win32WindowService.ConfigureBackdrop(new WindowInteropHelper(window).Handle, gameWindow, bounds);
            window.DpiChanged += (_, _) =>
                window.Dispatcher.BeginInvoke(() => Win32WindowService.ConfigureBackdrop(new WindowInteropHelper(window).Handle, gameWindow, bounds));
            window.Show();

            // Showing a window puts it on top; put it back directly below the game.
            Win32WindowService.ConfigureBackdrop(new WindowInteropHelper(window).Handle, gameWindow, bounds);
            token.Window = window;
        });

        return token;
    }

    private sealed class Token : IDisposable
    {
        public Window? Window { get; set; }

        public bool IsDisposed { get; private set; }

        public void Dispose()
        {
            IsDisposed = true;
            App.RunOnUiThread(() =>
            {
                Window?.Close();
                Window = null;
            });
        }
    }
}
