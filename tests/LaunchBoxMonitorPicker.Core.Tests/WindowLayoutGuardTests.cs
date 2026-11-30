using LaunchBoxMonitorPicker.Core.Geometry;
using LaunchBoxMonitorPicker.Core.Platform;
using LaunchBoxMonitorPicker.Core.Routing;
using LaunchBoxMonitorPicker.Core.Settings;
using LaunchBoxMonitorPicker.Core.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace LaunchBoxMonitorPicker.Core.Tests;

public class WindowLayoutGuardTests
{
    /// <summary>
    /// A process id that is never the test's own: the guard ignores its own process's windows, and
    /// on CI the test host itself was sometimes process 500, which made these tests fail at random.
    /// </summary>
    private static readonly int OtherProcess = Environment.ProcessId == 500 ? 501 : 500;

    private static WindowInfo Window(nint h, PixelRect bounds, string cls = "AppWindow", int? pid = null, bool maximized = false) => new()
    {
        Handle = h,
        ProcessId = pid ?? OtherProcess,
        ClassName = cls,
        Bounds = bounds,
        IsVisible = true,
        IsMaximized = maximized,
    };

    [Fact]
    public void Windows_moved_by_the_display_change_are_put_back()
    {
        var windows = new FakeWindowService();
        windows.Add(Window(1, new PixelRect(100, 100, 800, 600)));
        windows.Add(Window(2, new PixelRect(4000, 100, 800, 600)));
        var guard = new WindowLayoutGuard(windows, NullLogger.Instance, ownProcessId: 42);
        guard.Capture();

        // Windows rearranges window 1 while the primary display is changed.
        windows.Update(1, w => w with { Bounds = new PixelRect(1924, 717, 800, 600) });

        Assert.Equal(1, guard.Restore());
        Assert.Equal(new PixelRect(100, 100, 800, 600), windows.Get(1).Bounds);
        Assert.DoesNotContain(windows.Calls, c => c.Contains(" 2 ", StringComparison.Ordinal));
    }

    [Fact]
    public void Maximized_window_is_moved_to_its_monitor_and_maximized_again()
    {
        var windows = new FakeWindowService();
        windows.Add(Window(1, new PixelRect(-8, -8, 3456, 1400), maximized: true));
        var guard = new WindowLayoutGuard(windows, NullLogger.Instance, 42);
        guard.Capture();
        windows.Update(1, w => w with { Bounds = new PixelRect(891, 1432, 2576, 680) });

        guard.Restore();

        Assert.Equal(["ShowNormal 1", "SetBounds 1 3424x1368 at (8,8)", "Maximize 1"], windows.Calls);
    }

    [Fact]
    public void Shell_windows_our_own_closed_minimized_and_tiny_windows_are_left_alone()
    {
        var windows = new FakeWindowService();
        windows.Add(Window(1, new PixelRect(0, 1384, 3440, 56), cls: "Shell_TrayWnd"));
        windows.Add(Window(2, new PixelRect(0, 0, 800, 600), pid: 42));
        windows.Add(Window(3, new PixelRect(0, 0, 800, 600)));
        windows.Add(Window(4, new PixelRect(0, 0, 800, 600)));
        windows.Add(Window(5, new PixelRect(0, 0, 100, 50)));
        var guard = new WindowLayoutGuard(windows, NullLogger.Instance, 42);
        guard.Capture();
        Assert.Equal(2, guard.Count);

        windows.Remove(3);
        windows.Update(4, w => w with { Bounds = new PixelRect(5, 5, 800, 600), IsMinimized = true });

        Assert.Equal(0, guard.Restore());
        Assert.Empty(windows.Calls);
    }

    [Fact]
    public async Task Primary_switch_restores_other_windows_after_the_layout_is_restored()
    {
        using var dir = new TempDir();
        var windows = new FakeWindowService();
        windows.Add(Window(7, new PixelRect(100, 100, 800, 600)));
        var time = new FakeTimeProvider();
        var switcher = new PrimaryMonitorSwitcher(new FakeTopologyService(), dir.Combine("p.json"), NullLogger<PrimaryMonitorSwitcher>.Instance, windows, time);

        switcher.Apply(TestMonitors.FiveMonitorSetup()[2]);
        windows.Update(7, w => w with { Bounds = new PixelRect(1124, 717, 800, 600) });
        switcher.Release();

        // Nothing happens until the settle delay has passed.
        Assert.Equal(new PixelRect(1124, 717, 800, 600), windows.Get(7).Bounds);
        time.Advance(PrimaryMonitorSwitcher.SettleDelay);
        await switcher.LastLayoutRestore.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(new PixelRect(100, 100, 800, 600), windows.Get(7).Bounds);
    }
}

public class SnapBackTests
{
    [Fact]
    public void Window_that_keeps_snapping_back_to_its_size_is_centred_with_a_backdrop()
    {
        var start = new DateTimeOffset(2026, 11, 29, 20, 0, 0, TimeSpan.Zero);
        var time = new FakeTimeProvider(start);
        var monitors = new FakeMonitorService { Monitors = TestMonitors.FiveMonitorSetup() };
        var crt = monitors.Monitors[2];
        var processes = new FakeProcessService();
        processes.Add(2, 1, @"E:\eXo\emulators\scummvm\scummvm.exe", start.AddSeconds(1));
        var windows = new FakeWindowService { HotkeyDelivered = false };
        windows.Add(new WindowInfo { Handle = 9, ProcessId = 2, ClassName = "SDL_app", Bounds = new PixelRect(crt.Bounds.X + 100, crt.Bounds.Y + 100, 564, 422), IsVisible = true });
        var backdrop = new FakeBackdropService();
        var session = new GameSession(
            "g", 1, start, new RoutePlan { ShouldRoute = true, Target = crt, Presentation = WindowPresentation.Fullscreen },
            windows, processes, monitors, EmulatorProfile.Defaults(),
            new GameSessionOptions { WindowStableFor = TimeSpan.FromMilliseconds(200), CorrectionInterval = TimeSpan.FromMilliseconds(300) },
            time, NullLogger.Instance)
        {
            Backdrop = backdrop,
        };

        for (var i = 0; i < 80; i++)
        {
            // ScummVM's launcher accepts the full-size move, then shrinks itself back.
            if (windows.Get(9).Bounds.Width == crt.Bounds.Width)
            {
                windows.Update(9, w => w with { Bounds = w.Bounds with { Width = 564, Height = 422 } });
            }

            session.Tick();
            time.Advance(TimeSpan.FromMilliseconds(100));
        }

        Assert.Single(backdrop.Shown);
        Assert.Equal(new PixelRect(0, 0, 564, 422).CenteredIn(crt.Bounds), windows.Get(9).Bounds);
    }
}
