using LaunchBoxMonitorPicker.Core.Geometry;
using LaunchBoxMonitorPicker.Core.Ipc;
using LaunchBoxMonitorPicker.Core.Monitors;
using LaunchBoxMonitorPicker.Core.Platform;
using LaunchBoxMonitorPicker.Core.Routing;
using LaunchBoxMonitorPicker.Core.Settings;
using LaunchBoxMonitorPicker.Core.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace LaunchBoxMonitorPicker.Core.Tests;

public sealed class FakeTopologyService : IDisplayTopologyService
{
    public List<string> Calls { get; } = [];

    public bool Accept { get; set; } = true;

    public bool TryMakePrimary(string gdiDeviceName)
    {
        Calls.Add($"Primary {gdiDeviceName}");
        return Accept;
    }

    public bool RestoreSavedLayout()
    {
        Calls.Add("Restore");
        return true;
    }
}

public sealed class PrimaryMonitorSwitcherTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeTopologyService _topology = new();
    private readonly List<MonitorInfo> _monitors = TestMonitors.FiveMonitorSetup();

    public void Dispose() => _dir.Dispose();

    private string Journal => _dir.Combine("pending-primary-restore.json");

    private PrimaryMonitorSwitcher Create() => new(_topology, Journal, NullLogger<PrimaryMonitorSwitcher>.Instance);

    [Fact]
    public void Apply_journals_and_switches_then_release_restores()
    {
        var switcher = Create();
        Assert.True(switcher.Apply(_monitors[2]));
        Assert.True(File.Exists(Journal));
        Assert.True(switcher.IsActive);

        switcher.Release();

        Assert.Equal([$"Primary {_monitors[2].GdiDeviceName}", "Restore"], _topology.Calls);
        Assert.False(File.Exists(Journal));
    }

    [Fact]
    public void Already_primary_monitor_needs_no_change()
    {
        Assert.False(Create().Apply(_monitors[0]));
        Assert.Empty(_topology.Calls);
    }

    [Fact]
    public void Refused_change_leaves_no_journal()
    {
        _topology.Accept = false;
        var switcher = Create();
        Assert.False(switcher.Apply(_monitors[2]));
        Assert.False(File.Exists(Journal));
        Assert.False(switcher.IsActive);
    }

    [Fact]
    public void Two_games_restore_once_after_the_last()
    {
        var switcher = Create();
        switcher.Apply(_monitors[2]);
        switcher.Apply(_monitors[2]);
        switcher.Release();
        Assert.DoesNotContain("Restore", _topology.Calls);
        switcher.Release();
        Assert.Single(_topology.Calls, "Restore");
        switcher.Release(); // extra release is harmless
        Assert.Single(_topology.Calls, "Restore");
    }

    [Fact]
    public void Crash_recovery_restores_saved_layout()
    {
        Create().Apply(_monitors[2]);
        _topology.Calls.Clear();

        Assert.True(Create().RecoverFromJournal());
        Assert.Equal(["Restore"], _topology.Calls);
        Assert.False(Create().RecoverFromJournal());
    }

    [Fact]
    public void RestoreAll_restores_when_active_only()
    {
        var switcher = Create();
        switcher.RestoreAll();
        Assert.Empty(_topology.Calls);
        switcher.Apply(_monitors[2]);
        switcher.RestoreAll();
        Assert.Equal("Restore", _topology.Calls[^1]);
    }
}

public sealed class RoutingEnginePrimaryTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeMonitorService _monitors = new() { Monitors = TestMonitors.FiveMonitorSetup() };
    private readonly FakeTopologyService _topology = new();
    private readonly FakeDisplayModeService _modes = new();
    private readonly RoutingEngine _engine;
    private AppSettings _settings;

    public RoutingEnginePrimaryTests()
    {
        _settings = new AppSettings { GameMonitor = MonitorRef.From(_monitors.Monitors[2]), MakeGameMonitorPrimary = true };
        _engine = new RoutingEngine(
            () => _settings, _monitors, new FakeWindowService(), new FakeProcessService(),
            new DisplayModeSwitcher(_modes, _monitors, _dir.Combine("m.json"), NullLogger<DisplayModeSwitcher>.Instance),
            new FakeNotifications(), new FakeTimeProvider(), NullLoggerFactory.Instance,
            new FakeBackdropService(),
            new PrimaryMonitorSwitcher(_topology, _dir.Combine("p.json"), NullLogger<PrimaryMonitorSwitcher>.Instance));
    }

    public void Dispose()
    {
        _engine.Dispose();
        _dir.Dispose();
    }

    private static LaunchEventMessage Msg(LaunchEventKind kind) => new() { Kind = kind, LaunchBoxProcessId = 1, GameId = "g", Platform = "MS-DOS" };

    [Fact]
    public void Game_monitor_is_made_primary_when_the_launch_is_handled_and_restored_on_exit()
    {
        _engine.HandleMessage(Msg(LaunchEventKind.BeforeLaunch));
        Assert.Equal([$"Primary {_monitors.Monitors[2].GdiDeviceName}"], _topology.Calls);

        _engine.HandleMessage(Msg(LaunchEventKind.Exited));
        Assert.Equal("Restore", _topology.Calls[^1]);
    }

    [Fact]
    public void Setting_off_means_no_primary_change()
    {
        _settings = _settings with { MakeGameMonitorPrimary = false };
        _engine.HandleMessage(Msg(LaunchEventKind.BeforeLaunch));
        Assert.Empty(_topology.Calls);
    }

    [Fact]
    public void Missing_game_monitor_never_changes_the_primary()
    {
        _monitors.Monitors.RemoveAt(2);
        _engine.HandleMessage(Msg(LaunchEventKind.BeforeLaunch));
        Assert.Empty(_topology.Calls);
    }

    [Fact]
    public void Paused_routing_never_changes_the_primary()
    {
        _engine.Pause();
        _engine.HandleMessage(Msg(LaunchEventKind.BeforeLaunch));
        Assert.Empty(_topology.Calls);
    }

    [Fact]
    public void Shutdown_restores_layout_and_modes()
    {
        _settings = _settings with
        {
            MonitorModes = [new MonitorModeSetting { Monitor = MonitorRef.From(_monitors.Monitors[2]), Enabled = true, Width = 640, Height = 480, RefreshHz = 60 }],
        };
        _engine.HandleMessage(Msg(LaunchEventKind.BeforeLaunch));
        _engine.Shutdown();
        Assert.Equal("Restore", _topology.Calls[^1]);
        Assert.Equal(2, _modes.Calls.Count);
    }
}

/// <summary>The same routing on layouts other than the development machine's.</summary>
public class OtherSetupsTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 29, 20, 0, 0, TimeSpan.Zero);

    private static (GameSession Session, FakeWindowService Windows) Launch(List<MonitorInfo> monitors, MonitorInfo target, PixelRect opensAt)
    {
        var time = new FakeTimeProvider(Start);
        var processes = new FakeProcessService();
        processes.Add(2, 1, @"C:\Games\SomeEmu\emu.exe", Start.AddSeconds(1));
        var windows = new FakeWindowService();
        windows.Add(new WindowInfo { Handle = 9, ProcessId = 2, ClassName = "EmuWindow", Bounds = opensAt, IsVisible = true, HasFrame = true });
        var plan = new RoutePlan { ShouldRoute = true, Target = target, Presentation = WindowPresentation.Fullscreen };
        var session = new GameSession(
            "g", 1, Start, plan, windows, processes, new FakeMonitorService { Monitors = monitors }, EmulatorProfile.Defaults(),
            new GameSessionOptions { WindowStableFor = TimeSpan.FromMilliseconds(200) }, time, NullLogger.Instance);
        for (var i = 0; i < 40; i++)
        {
            session.Tick();
            time.Advance(TimeSpan.FromMilliseconds(100));
        }

        return (session, windows);
    }

    [Theory]
    [InlineData(1920, 1080)]
    [InlineData(2560, 1440)]
    [InlineData(3840, 2160)]
    [InlineData(640, 480)]
    [InlineData(1280, 1024)]
    public void Unknown_emulator_fills_a_game_monitor_of_any_resolution(int width, int height)
    {
        var primary = TestMonitors.Make("AAA0001", 0, 0, 1920, 1080, primary: true);
        var game = TestMonitors.Make("BBB0002", 1920, 0, width, height);
        var (session, windows) = Launch([primary, game], game, new PixelRect(200, 200, 800, 600));
        Assert.Equal(GameSessionState.Placed, session.State);
        Assert.Equal(game.Bounds, windows.Get(9).Bounds);
    }

    [Fact]
    public void Game_monitor_above_and_left_of_primary_with_negative_coordinates()
    {
        var primary = TestMonitors.Make("AAA0001", 0, 0, 2560, 1440, primary: true);
        var game = TestMonitors.Make("BBB0002", -800, -600, 800, 600);
        var (_, windows) = Launch([primary, game], game, new PixelRect(100, 100, 640, 480));
        Assert.Equal(game.Bounds, windows.Get(9).Bounds);
    }

    [Fact]
    public void Fullscreen_covers_a_taskbar_on_the_left_side()
    {
        var primary = TestMonitors.Make("AAA0001", 0, 0, 1920, 1080, primary: true);
        var game = TestMonitors.Make("BBB0002", 1920, 0, 1600, 1200) with { WorkArea = new PixelRect(1920 + 60, 0, 1540, 1200) };
        var (_, windows) = Launch([primary, game], game, new PixelRect(100, 100, 640, 480));
        Assert.Equal(game.Bounds, windows.Get(9).Bounds);
    }

    [Fact]
    public void Single_monitor_machine_routes_to_that_monitor()
    {
        var only = TestMonitors.Make("AAA0001", 0, 0, 1366, 768, primary: true);
        var (session, windows) = Launch([only], only, new PixelRect(100, 100, 640, 480));
        Assert.Equal(GameSessionState.Placed, session.State);
        Assert.Equal(only.Bounds, windows.Get(9).Bounds);
    }
}
