using LaunchBoxMonitorPicker.Core.Geometry;
using LaunchBoxMonitorPicker.Core.Platform;
using LaunchBoxMonitorPicker.Core.Settings;
using LaunchBoxMonitorPicker.Core.Tests.Fakes;
using LaunchBoxMonitorPicker.Core.Tracking;

namespace LaunchBoxMonitorPicker.Core.Tests;

public class ProcessTreeTrackerTests
{
    private static readonly DateTimeOffset Launch = new(2026, 11, 29, 20, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Tracks_batch_file_chain_down_to_the_emulator()
    {
        var p = new FakeProcessService();
        p.Add(100, 1, @"E:\eXoDOS\Core\LaunchBox.exe", Launch.AddHours(-1));
        p.Add(200, 100, @"C:\Windows\System32\cmd.exe", Launch.AddSeconds(1));
        p.Add(300, 200, @"C:\Windows\System32\cmd.exe", Launch.AddSeconds(2));
        p.Add(400, 300, @"E:\eXo\emulators\dosbox\DOSBox.exe", Launch.AddSeconds(3));

        var tracker = new ProcessTreeTracker(100, Launch, p.GetStartTime);
        tracker.Update(p.GetProcesses());

        Assert.Equal(new HashSet<int> { 200, 300, 400 }, tracker.TrackedProcessIds.ToHashSet());
        Assert.True(tracker.HasSeenGameProcess);
    }

    [Fact]
    public void Child_stays_tracked_after_its_parent_exits()
    {
        var p = new FakeProcessService();
        p.Add(200, 100, "cmd.exe", Launch.AddSeconds(1));
        var tracker = new ProcessTreeTracker(100, Launch, p.GetStartTime);
        tracker.Update(p.GetProcesses());

        p.Add(400, 200, "dosbox.exe", Launch.AddSeconds(2));
        tracker.Update(p.GetProcesses());
        p.Kill(200);
        tracker.Update(p.GetProcesses());

        Assert.Contains(400, tracker.TrackedProcessIds);
        Assert.Single(tracker.AliveProcesses(p.GetProcesses()));
    }

    [Fact]
    public void Ignores_launchbox_children_that_existed_before_the_launch()
    {
        var p = new FakeProcessService();
        p.Add(150, 100, "ffmpeg.exe", Launch.AddMinutes(-5));
        p.Add(160, 150, "child-of-old.exe", Launch.AddSeconds(5));
        var tracker = new ProcessTreeTracker(100, Launch, p.GetStartTime);
        tracker.Update(p.GetProcesses());
        Assert.Empty(tracker.TrackedProcessIds);
        Assert.False(tracker.HasSeenGameProcess);
    }

    [Fact]
    public void Accepts_children_started_slightly_before_the_plugin_timestamp()
    {
        var p = new FakeProcessService();
        p.Add(200, 100, "cmd.exe", Launch.AddSeconds(-1));
        var tracker = new ProcessTreeTracker(100, Launch, p.GetStartTime);
        tracker.Update(p.GetProcesses());
        Assert.Contains(200, tracker.TrackedProcessIds);
    }

    [Fact]
    public void Ignores_launchbox_own_processes_and_unrelated_processes()
    {
        var p = new FakeProcessService();
        p.Add(200, 100, "LaunchBox.Health.exe", Launch.AddSeconds(1));
        p.Add(201, 100, "BigBox.exe", Launch.AddSeconds(1));
        p.Add(999, 5, "explorer.exe", Launch.AddSeconds(1));
        var tracker = new ProcessTreeTracker(100, Launch, p.GetStartTime);
        tracker.Update(p.GetProcesses());
        Assert.Empty(tracker.TrackedProcessIds);
    }

    [Fact]
    public void Inaccessible_start_time_is_not_tracked()
    {
        var p = new FakeProcessService();
        p.Processes.Add(new ProcessEntry(200, 100, "cmd.exe"));
        var tracker = new ProcessTreeTracker(100, Launch, p.GetStartTime);
        tracker.Update(p.GetProcesses());
        Assert.Empty(tracker.TrackedProcessIds);
    }
}

public class WindowMatcherTests
{
    private static WindowInfo Window(nint handle, int pid, string cls = "SDL_app", int w = 640, int h = 480) => new()
    {
        Handle = handle,
        ProcessId = pid,
        ClassName = cls,
        Title = "Game",
        Bounds = new PixelRect(0, 0, w, h),
        IsVisible = true,
        HasFrame = true,
    };

    [Theory]
    [InlineData("ConsoleWindowClass")]
    [InlineData("CASCADIA_HOSTING_WINDOW_CLASS")]
    [InlineData("#32770")]
    [InlineData("IME")]
    public void Consoles_and_dialogs_are_not_candidates(string cls) =>
        Assert.False(WindowMatcher.IsCandidate(Window(1, 1, cls)));

    [Fact]
    public void Hidden_owned_tool_and_tiny_windows_are_not_candidates()
    {
        Assert.False(WindowMatcher.IsCandidate(Window(1, 1) with { IsVisible = false }));
        Assert.False(WindowMatcher.IsCandidate(Window(1, 1) with { IsOwned = true }));
        Assert.False(WindowMatcher.IsCandidate(Window(1, 1) with { IsToolWindow = true }));
        Assert.False(WindowMatcher.IsCandidate(Window(1, 1, w: 150, h: 100)));
    }

    [Fact]
    public void Minimized_windows_are_candidates_despite_parked_bounds()
    {
        var minimized = Window(1, 1) with { IsMinimized = true, Bounds = new PixelRect(-32000, -32000, 160, 28) };
        Assert.True(WindowMatcher.IsCandidate(minimized));
    }

    [Fact]
    public void Picks_known_emulator_over_unknown_bigger_window_and_ignores_other_processes()
    {
        var windows = new List<WindowInfo>
        {
            Window(1, 10, "SomeLauncher", 1600, 1200),
            Window(2, 20, "SDL_app", 640, 480),
            Window(3, 99, "SDL_app", 1920, 1080), // not a game process
        };
        var paths = new Dictionary<int, string> { [10] = @"C:\x\setup.exe", [20] = @"C:\x\dosbox.exe" };

        var best = WindowMatcher.SelectMainWindow(windows, new HashSet<int> { 10, 20 }, pid => paths[pid], EmulatorProfile.Defaults());

        Assert.NotNull(best);
        Assert.Equal(2, best.Window.Handle);
        Assert.Equal("DOSBox (SDL 1.2 builds)", best.Profile?.Name);
    }

    [Fact]
    public void Unknown_emulator_still_gets_largest_window()
    {
        var windows = new List<WindowInfo> { Window(1, 10, "A", 400, 300), Window(2, 10, "A", 800, 600) };
        var best = WindowMatcher.SelectMainWindow(windows, new HashSet<int> { 10 }, _ => @"C:\x\unknown.exe", EmulatorProfile.Defaults());
        Assert.Equal(2, best!.Window.Handle);
        Assert.Null(best.Profile);
    }

    [Fact]
    public void Returns_null_when_only_consoles_exist()
    {
        var windows = new List<WindowInfo> { Window(1, 10, "ConsoleWindowClass") };
        Assert.Null(WindowMatcher.SelectMainWindow(windows, new HashSet<int> { 10 }, _ => "cmd.exe", EmulatorProfile.Defaults()));
    }

    [Fact]
    public void Executable_path_is_looked_up_once_per_process()
    {
        var calls = 0;
        var windows = new List<WindowInfo> { Window(1, 10), Window(2, 10), Window(3, 10) };
        WindowMatcher.SelectMainWindow(windows, new HashSet<int> { 10 }, _ => { calls++; return "dosbox.exe"; }, EmulatorProfile.Defaults());
        Assert.Equal(1, calls);
    }
}
