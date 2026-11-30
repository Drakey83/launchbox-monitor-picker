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

public sealed class RoutingEngineTests : IDisposable
{
    private const int LaunchBoxPid = 100;
    private static readonly DateTimeOffset Start = new(2026, 11, 29, 20, 0, 0, TimeSpan.Zero);

    private readonly TempDir _dir = new();
    private readonly FakeTimeProvider _time = new(Start);
    private readonly FakeMonitorService _monitors = new() { Monitors = TestMonitors.FiveMonitorSetup() };
    private readonly FakeProcessService _processes = new();
    private readonly FakeWindowService _windows = new();
    private readonly FakeDisplayModeService _modes = new();
    private readonly FakeNotifications _notifications = new();
    private AppSettings _settings;
    private readonly RoutingEngine _engine;

    public RoutingEngineTests()
    {
        _settings = new AppSettings { GameMonitor = MonitorRef.From(Crt), FrontendMonitor = MonitorRef.From(_monitors.Monitors[0]) };
        var switcher = new DisplayModeSwitcher(_modes, _monitors, _dir.Combine("journal.json"), NullLogger<DisplayModeSwitcher>.Instance);
        _engine = new RoutingEngine(() => _settings, _monitors, _windows, _processes, switcher, _notifications, _time, NullLoggerFactory.Instance)
        {
            SessionOptionsOverride = new GameSessionOptions
            {
                WindowStableFor = TimeSpan.FromMilliseconds(200),
                ProcessGoneGrace = TimeSpan.FromMilliseconds(500),
                WindowSearchTimeout = TimeSpan.FromSeconds(20),
            },
        };
        _processes.Add(LaunchBoxPid, 1, @"E:\eXoDOS\eXoDOS\Core\LaunchBox.exe", Start.AddHours(-1));
    }

    public void Dispose()
    {
        _engine.Dispose();
        _dir.Dispose();
    }

    private MonitorInfo Crt => _monitors.Monitors[2];

    private static LaunchEventMessage Message(LaunchEventKind kind, string platform = "MS-DOS", string gameId = "game-1") => new()
    {
        Kind = kind,
        LaunchBoxProcessId = LaunchBoxPid,
        GameId = gameId,
        GameTitle = "Cadillacs and Dinosaurs",
        Platform = platform,
        TimestampUtc = Start,
    };

    private void StartEmulator()
    {
        _processes.Add(200, LaunchBoxPid, "cmd.exe", Start.AddMilliseconds(50));
        _processes.Add(300, 200, @"E:\eXo\emulators\dosbox\DOSBox.exe", Start.AddMilliseconds(100));
        _windows.Add(new WindowInfo { Handle = 0x30, ProcessId = 300, ClassName = "SDL_app", Bounds = new PixelRect(1400, 480, 640, 480), IsVisible = true });
    }

    private void Run(TimeSpan duration)
    {
        var end = _time.GetUtcNow() + duration;
        while (_time.GetUtcNow() < end)
        {
            _engine.Tick();
            _time.Advance(TimeSpan.FromMilliseconds(100));
        }
    }

    [Fact]
    public void Launch_routes_game_to_crt_and_exit_ends_session()
    {
        _engine.HandleMessage(Message(LaunchEventKind.BeforeLaunch));
        StartEmulator();
        _engine.HandleMessage(Message(LaunchEventKind.AfterLaunch));
        Run(TimeSpan.FromSeconds(2));

        Assert.Equal(Crt.Bounds, _windows.Get(0x30).Bounds);
        var active = Assert.Single(_engine.GetActiveGames());
        Assert.Equal(GameSessionState.Placed, active.State);

        _engine.HandleMessage(Message(LaunchEventKind.Exited));
        Assert.Empty(_engine.GetActiveGames());
    }

    [Fact]
    public void After_launch_without_before_launch_still_creates_a_session()
    {
        StartEmulator();
        _engine.HandleMessage(Message(LaunchEventKind.AfterLaunch));
        Run(TimeSpan.FromSeconds(2));
        Assert.Equal(Crt.Bounds, _windows.Get(0x30).Bounds);
    }

    [Fact]
    public void Paused_engine_leaves_new_games_alone()
    {
        _engine.Pause();
        Assert.True(_engine.IsPaused);
        _engine.HandleMessage(Message(LaunchEventKind.BeforeLaunch));
        StartEmulator();
        Run(TimeSpan.FromSeconds(2));

        Assert.Empty(_windows.Calls);
        Assert.Empty(_engine.GetActiveGames());
    }

    [Fact]
    public void Pausing_mid_game_stops_moves_and_resume_continues()
    {
        _engine.HandleMessage(Message(LaunchEventKind.BeforeLaunch));
        _engine.Pause();
        StartEmulator();
        Run(TimeSpan.FromSeconds(2));
        Assert.Empty(_windows.Calls);

        _engine.Resume();
        Run(TimeSpan.FromSeconds(2));
        Assert.Equal(Crt.Bounds, _windows.Get(0x30).Bounds);
    }

    [Fact]
    public void Mode_switch_is_applied_on_launch_and_restored_on_exit()
    {
        _settings = _settings with
        {
            MonitorModes = [new MonitorModeSetting { Monitor = MonitorRef.From(Crt), Enabled = true, Width = 640, Height = 480, RefreshHz = 60 }],
        };

        _engine.HandleMessage(Message(LaunchEventKind.BeforeLaunch));
        Assert.Equal([$"Set {Crt.GdiDeviceName} 640x480 @ 60 Hz"], _modes.Calls);

        _engine.HandleMessage(Message(LaunchEventKind.Exited));
        Assert.Equal($"Set {Crt.GdiDeviceName} 1024x768 @ 85 Hz", _modes.Calls[^1]);
    }

    [Fact]
    public void Game_crash_restores_mode_without_an_exit_event()
    {
        _settings = _settings with
        {
            MonitorModes = [new MonitorModeSetting { Monitor = MonitorRef.From(Crt), Enabled = true, Width = 640, Height = 480, RefreshHz = 60 }],
        };
        _engine.HandleMessage(Message(LaunchEventKind.BeforeLaunch));
        StartEmulator();
        Run(TimeSpan.FromSeconds(2));

        // Emulator crashes; LaunchBox's batch file is killed too and no exit event arrives.
        _processes.Kill(300);
        _processes.Kill(200);
        _windows.Remove(0x30);
        Run(TimeSpan.FromSeconds(2));

        Assert.Empty(_engine.GetActiveGames());
        Assert.Equal(2, _modes.Calls.Count);
        Assert.Equal($"Set {Crt.GdiDeviceName} 1024x768 @ 85 Hz", _modes.Calls[^1]);
    }

    [Fact]
    public void Shutdown_restores_modes_of_running_games()
    {
        _settings = _settings with
        {
            MonitorModes = [new MonitorModeSetting { Monitor = MonitorRef.From(Crt), Enabled = true, Width = 640, Height = 480, RefreshHz = 60 }],
        };
        _engine.HandleMessage(Message(LaunchEventKind.BeforeLaunch));
        _engine.Shutdown();
        Assert.Equal(2, _modes.Calls.Count);
    }

    [Fact]
    public void Missing_game_monitor_notifies_and_routes_to_primary()
    {
        _monitors.Monitors.RemoveAt(2);
        _engine.HandleMessage(Message(LaunchEventKind.BeforeLaunch));
        StartEmulator();
        Run(TimeSpan.FromSeconds(2));

        var note = Assert.Single(_notifications.Shown);
        Assert.Equal(NotificationLevel.Warning, note.Level);
        Assert.Equal(_monitors.Monitors[0].Bounds, _windows.Get(0x30).Bounds);
    }

    [Fact]
    public void Do_not_move_override_creates_no_session()
    {
        _settings = _settings with
        {
            PlatformOverrides = [new PlatformOverride { Platform = "MS-DOS", Override = new RoutingOverride { Target = MonitorTarget.DoNotMove } }],
        };
        _engine.HandleMessage(Message(LaunchEventKind.BeforeLaunch));
        Assert.Empty(_engine.GetActiveGames());
    }

    [Fact]
    public void New_launch_from_same_launchbox_replaces_stale_session()
    {
        _engine.HandleMessage(Message(LaunchEventKind.BeforeLaunch, gameId: "a"));
        _engine.HandleMessage(Message(LaunchEventKind.BeforeLaunch, gameId: "b"));
        Assert.Single(_engine.GetActiveGames());
    }

    [Fact]
    public void Exit_for_unknown_launchbox_is_ignored()
    {
        _engine.HandleMessage(Message(LaunchEventKind.Exited));
        Assert.Empty(_engine.GetActiveGames());
    }

    [Fact]
    public void Status_changed_is_raised_for_pause_resume_and_sessions()
    {
        var count = 0;
        _engine.StatusChanged += (_, _) => count++;
        _engine.Pause();
        _engine.Resume();
        _engine.HandleMessage(Message(LaunchEventKind.BeforeLaunch));
        _engine.HandleMessage(Message(LaunchEventKind.Exited));
        Assert.Equal(4, count);
    }

    [Fact]
    public void Timer_driven_start_ticks_sessions()
    {
        _engine.Start();
        _engine.HandleMessage(Message(LaunchEventKind.BeforeLaunch));
        StartEmulator();
        for (var i = 0; i < 30; i++)
        {
            _time.Advance(RoutingEngine.TickInterval);
        }

        Assert.Equal(Crt.Bounds, _windows.Get(0x30).Bounds);
    }
}

public sealed class RoutingEngineEventTests
{
    [Fact]
    public void Game_launching_is_raised_even_while_paused()
    {
        var monitors = new FakeMonitorService { Monitors = TestMonitors.FiveMonitorSetup() };
        using var dir = new TempDir();
        var switcher = new DisplayModeSwitcher(new FakeDisplayModeService(), monitors, dir.Combine("j.json"), NullLogger<DisplayModeSwitcher>.Instance);
        using var engine = new RoutingEngine(() => new AppSettings(), monitors, new FakeWindowService(), new FakeProcessService(), switcher, new FakeNotifications(), TimeProvider.System, NullLoggerFactory.Instance);
        var seen = new List<string>();
        engine.GameLaunching += (_, m) => seen.Add(m.GameTitle);
        engine.Pause();

        engine.HandleMessage(new LaunchEventMessage { Kind = LaunchEventKind.BeforeLaunch, GameTitle = "Doom" });
        engine.HandleMessage(new LaunchEventMessage { Kind = LaunchEventKind.Exited });

        Assert.Equal(["Doom"], seen);
    }
}
