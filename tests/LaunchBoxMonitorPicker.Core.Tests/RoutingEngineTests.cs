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

        // LaunchBox reports the exit once the process it started (cmd) has ended.
        _processes.Kill(300);
        _windows.Remove(0x30);
        _processes.Kill(200);
        _engine.HandleMessage(Message(LaunchEventKind.Exited));
        Assert.Empty(_engine.GetActiveGames());
    }

    [Fact]
    public void Emulator_started_by_a_launcher_that_exits_early_is_still_routed()
    {
        // eXo Windows 9x: "start dosbox-x.exe" in the batch file, which then ends; LaunchBox reports
        // the exit before the emulator's window exists.
        _engine.HandleMessage(Message(LaunchEventKind.BeforeLaunch));
        _processes.Add(200, LaunchBoxPid, "cmd.exe", Start.AddMilliseconds(50));
        _engine.HandleMessage(Message(LaunchEventKind.AfterLaunch));
        Run(TimeSpan.FromSeconds(1));
        _processes.Add(300, 200, @"E:\eXo\emulators\dosbox\x98\dosbox-x.exe", _time.GetUtcNow());
        Run(TimeSpan.FromMilliseconds(100));
        _processes.Kill(200);
        _engine.HandleMessage(Message(LaunchEventKind.Exited));
        Assert.Single(_engine.GetActiveGames());

        Run(TimeSpan.FromSeconds(10));
        _windows.Add(new WindowInfo { Handle = 0x30, ProcessId = 300, ClassName = "SDL_app", Bounds = new PixelRect(1400, 480, 640, 480), IsVisible = true });
        Run(TimeSpan.FromSeconds(2));
        var placed = _windows.Get(0x30).Bounds;
        Assert.True(Crt.Bounds.Contains(placed.Center.X, placed.Center.Y), $"window at {placed} is not on the game monitor");

        _processes.Kill(300);
        _windows.Remove(0x30);
        Run(TimeSpan.FromSeconds(3));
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

/// <summary>Regression tests for the 0.2.0 freeze: the tray (UI thread) and the routing tick deadlocked.</summary>
public sealed class RoutingEngineConcurrencyTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private static async Task<bool> Completes(Task task, TimeSpan timeout) => await Task.WhenAny(task, Task.Delay(timeout)) == task;

    /// <summary>A window service whose window enumeration blocks until released, like a call waiting on a busy thread.</summary>
    private sealed class BlockingWindowService : IWindowService
    {
        public ManualResetEventSlim Entered { get; } = new();

        public ManualResetEventSlim Release { get; } = new();

        public IReadOnlyList<WindowInfo> GetTopLevelWindows()
        {
            Entered.Set();
            Release.Wait(TimeSpan.FromSeconds(30));
            return [];
        }

        public WindowInfo? GetWindow(nint handle) => null;

        public bool SetBounds(nint handle, PixelRect bounds) => true;

        public bool ShowNormal(nint handle) => true;

        public bool Maximize(nint handle) => true;

        public bool RemoveFrame(nint handle) => true;

        public bool Raise(nint handle) => true;

        public bool SetTopmost(nint handle, bool topmost) => true;

        public bool SendHotkey(nint handle, FullscreenHotkey hotkey) => true;

        public bool PressEnter(nint handle) => true;
    }

    [Fact]
    public async Task Tray_status_pause_and_resume_never_wait_for_a_slow_tick()
    {
        var monitors = new FakeMonitorService { Monitors = TestMonitors.FiveMonitorSetup() };
        var processes = new FakeProcessService();
        processes.Add(100, 1, "LaunchBox.exe", DateTimeOffset.UtcNow.AddHours(-1));
        processes.Add(200, 100, "dosbox.exe", DateTimeOffset.UtcNow);
        var windows = new BlockingWindowService();
        var switcher = new DisplayModeSwitcher(new FakeDisplayModeService(), monitors, _dir.Combine("m.json"), NullLogger<DisplayModeSwitcher>.Instance);
        using var engine = new RoutingEngine(
            () => new AppSettings { GameMonitor = MonitorRef.From(monitors.Monitors[2]) },
            monitors, windows, processes, switcher, new FakeNotifications(), TimeProvider.System, NullLoggerFactory.Instance);
        engine.HandleMessage(new LaunchEventMessage { Kind = LaunchEventKind.BeforeLaunch, LaunchBoxProcessId = 100, GameTitle = "Prince", TimestampUtc = DateTimeOffset.UtcNow });

        var tick = Task.Run(engine.Tick);
        Assert.True(windows.Entered.Wait(TimeSpan.FromSeconds(10)), "tick should be inside the window call");

        // While the tick is stuck in an OS call, everything the UI thread does must return at once.
        var ui = Task.Run(() =>
        {
            var games = engine.GetActiveGames();
            engine.Pause();
            engine.Resume();
            return games.Count;
        });
        Assert.True(await Completes(ui, TimeSpan.FromSeconds(2)), "UI-thread calls were blocked by the routing tick (deadlock)");
        Assert.Equal(1, await ui);

        windows.Release.Set();
        Assert.True(await Completes(tick, TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task Exit_event_is_handled_after_a_slow_tick_and_restores_displays()
    {
        var monitors = new FakeMonitorService { Monitors = TestMonitors.FiveMonitorSetup() };
        var processes = new FakeProcessService();
        var windows = new BlockingWindowService();
        var topology = new FakeTopologyService();
        var switcher = new DisplayModeSwitcher(new FakeDisplayModeService(), monitors, _dir.Combine("m.json"), NullLogger<DisplayModeSwitcher>.Instance);
        using var engine = new RoutingEngine(
            () => new AppSettings { GameMonitor = MonitorRef.From(monitors.Monitors[2]), MakeGameMonitorPrimary = true },
            monitors, windows, processes, switcher, new FakeNotifications(), TimeProvider.System, NullLoggerFactory.Instance,
            null, new PrimaryMonitorSwitcher(topology, _dir.Combine("p.json"), NullLogger<PrimaryMonitorSwitcher>.Instance));
        engine.HandleMessage(new LaunchEventMessage { Kind = LaunchEventKind.BeforeLaunch, LaunchBoxProcessId = 100, TimestampUtc = DateTimeOffset.UtcNow });
        processes.Add(200, 100, "dosbox.exe", DateTimeOffset.UtcNow);

        var tick = Task.Run(engine.Tick);
        Assert.True(windows.Entered.Wait(TimeSpan.FromSeconds(10)));
        processes.Kill(200); // the game has exited by the time LaunchBox says so
        var exit = Task.Run(() => engine.HandleMessage(new LaunchEventMessage { Kind = LaunchEventKind.Exited, LaunchBoxProcessId = 100 }));

        windows.Release.Set();
        Assert.True(await Completes(exit, TimeSpan.FromSeconds(10)), "exit was never handled");
        Assert.True(await Completes(tick, TimeSpan.FromSeconds(10)));
        Assert.Equal("Restore", topology.Calls[^1]);
        Assert.Empty(engine.GetActiveGames());
    }
}

public sealed class LaunchEnvironmentEngineTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private RoutingEngine Engine(FakeMonitorService monitors, AppSettings settings) => new(
        () => settings, monitors, new FakeWindowService(), new FakeProcessService(),
        new DisplayModeSwitcher(new FakeDisplayModeService(), monitors, _dir.Combine("m.json"), NullLogger<DisplayModeSwitcher>.Instance),
        new FakeNotifications(), TimeProvider.System, NullLoggerFactory.Instance);

    [Fact]
    public void Routed_launch_tells_emulators_to_open_on_the_game_monitor()
    {
        var monitors = new FakeMonitorService { Monitors = TestMonitors.FiveMonitorSetup() };
        var crt = monitors.Monitors[2]; // at -1024,617
        using var engine = Engine(monitors, new AppSettings { GameMonitor = MonitorRef.From(crt) });

        var ack = engine.HandleMessage(new LaunchEventMessage { Kind = LaunchEventKind.BeforeLaunch, LaunchBoxProcessId = 1 });

        Assert.Equal("-992,649", ack.Environment[LaunchEnvironment.SdlWindowPosition]);
        Assert.Equal("-992,649", ack.Environment[LaunchEnvironment.StagingWindowPosition]);
        Assert.True(ack.Environment.ContainsKey(LaunchEnvironment.SdlCentered));
        Assert.Null(ack.Environment[LaunchEnvironment.SdlCentered]);
    }

    [Fact]
    public void Paused_or_unrouted_launches_get_a_plain_ok()
    {
        var monitors = new FakeMonitorService { Monitors = TestMonitors.FiveMonitorSetup() };
        var settings = new AppSettings
        {
            GameMonitor = MonitorRef.From(monitors.Monitors[2]),
            PlatformOverrides = [new PlatformOverride { Platform = "Arcade", Override = new RoutingOverride { Target = MonitorTarget.DoNotMove } }],
        };
        using var engine = Engine(monitors, settings);

        Assert.Empty(engine.HandleMessage(new LaunchEventMessage { Kind = LaunchEventKind.BeforeLaunch, LaunchBoxProcessId = 1, Platform = "Arcade" }).Environment);
        engine.Pause();
        Assert.Empty(engine.HandleMessage(new LaunchEventMessage { Kind = LaunchEventKind.BeforeLaunch, LaunchBoxProcessId = 2 }).Environment);
        Assert.Empty(engine.HandleMessage(new LaunchEventMessage { Kind = LaunchEventKind.Exited, LaunchBoxProcessId = 2 }).Environment);
    }

    [Fact]
    public void Position_follows_any_monitor_layout()
    {
        var game = TestMonitors.Make("BBB0002", 3840, -300, 1280, 1024);
        var env = LaunchEnvironment.For(game);
        Assert.Equal("3872,-268", env[LaunchEnvironment.SdlWindowPosition]);
    }

    [Fact]
    public void Game_timing_measurements_are_off_unless_turned_on_in_settings()
    {
        Assert.False(new AppSettings().GameTimingLog);
        var game = TestMonitors.Make("BBB0002", 3840, -300, 1280, 1024);

        // Off: the variable is cleared (never inherited from an earlier launch).
        var off = LaunchEnvironment.For(game);
        Assert.True(off.ContainsKey(LaunchEnvironment.Diagnostics));
        Assert.Null(off[LaunchEnvironment.Diagnostics]);

        Assert.Equal("1", LaunchEnvironment.For(game, gameTimingLog: true)[LaunchEnvironment.Diagnostics]);
    }

    [Fact]
    public void Engine_passes_the_game_timing_setting_to_the_game()
    {
        var monitors = new FakeMonitorService { Monitors = TestMonitors.FiveMonitorSetup() };
        var settings = new AppSettings { GameMonitor = MonitorRef.From(monitors.Monitors[2]), GameTimingLog = true };
        using var engine = Engine(monitors, settings);
        var ack = engine.HandleMessage(new LaunchEventMessage { Kind = LaunchEventKind.BeforeLaunch, LaunchBoxProcessId = 1 });
        Assert.Equal("1", ack.Environment[LaunchEnvironment.Diagnostics]);
    }
}

public sealed class WindowCreationGuardEngineTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private sealed class FakeGuard : IWindowCreationGuard
    {
        public List<string> Calls { get; } = [];

        public bool Accept { get; set; } = true;

        public bool Start(MonitorInfo target)
        {
            Calls.Add($"Start {target.Bounds}");
            return Accept;
        }

        public void Stop() => Calls.Add("Stop");
    }

    private (RoutingEngine Engine, FakeGuard Guard, FakeMonitorService Monitors) Create(AppSettings? settings = null)
    {
        var monitors = new FakeMonitorService { Monitors = TestMonitors.FiveMonitorSetup() };
        var guard = new FakeGuard();
        var s = settings ?? new AppSettings { GameMonitor = MonitorRef.From(monitors.Monitors[2]) };
        var engine = new RoutingEngine(
            () => s, monitors, new FakeWindowService(), new FakeProcessService(),
            new DisplayModeSwitcher(new FakeDisplayModeService(), monitors, _dir.Combine("m.json"), NullLogger<DisplayModeSwitcher>.Instance),
            new FakeNotifications(), TimeProvider.System, NullLoggerFactory.Instance, null, null, guard);
        return (engine, guard, monitors);
    }

    [Fact]
    public void Guard_is_active_from_before_launch_until_exit()
    {
        var (engine, guard, monitors) = Create();
        using (engine)
        {
            var ack = engine.HandleMessage(new LaunchEventMessage { Kind = LaunchEventKind.BeforeLaunch, LaunchBoxProcessId = 1 });
            Assert.Equal([$"Start {monitors.Monitors[2].Bounds}"], guard.Calls);
            Assert.Equal("-1024,617,1024,768", ack.Environment[LaunchEnvironment.GameRect]);
            Assert.Equal(monitors.Monitors[2].GdiDeviceName, ack.Environment[LaunchEnvironment.GameDevice]);

            engine.HandleMessage(new LaunchEventMessage { Kind = LaunchEventKind.Exited, LaunchBoxProcessId = 1 });
            Assert.Equal("Stop", guard.Calls[^1]);
        }
    }

    [Fact]
    public void Unrouted_or_paused_launches_do_not_start_the_guard()
    {
        var (engine, guard, _) = Create(new AppSettings
        {
            PlatformOverrides = [new PlatformOverride { Platform = "Arcade", Override = new RoutingOverride { Target = MonitorTarget.DoNotMove } }],
        });
        using (engine)
        {
            engine.HandleMessage(new LaunchEventMessage { Kind = LaunchEventKind.BeforeLaunch, LaunchBoxProcessId = 1, Platform = "Arcade" });
            engine.Pause();
            engine.HandleMessage(new LaunchEventMessage { Kind = LaunchEventKind.BeforeLaunch, LaunchBoxProcessId = 2 });
            Assert.Empty(guard.Calls);
        }
    }

    [Fact]
    public void Shutdown_stops_a_running_guard_and_failed_start_is_never_stopped()
    {
        var (engine, guard, _) = Create();
        engine.HandleMessage(new LaunchEventMessage { Kind = LaunchEventKind.BeforeLaunch, LaunchBoxProcessId = 1 });
        engine.Shutdown();
        Assert.Equal(["Start {X=-1024,Y=617,Width=1024,Height=768}".Replace("{X=-1024,Y=617,Width=1024,Height=768}", guard.Calls[0][6..]), "Stop"], guard.Calls);

        var (engine2, guard2, _) = Create();
        guard2.Accept = false;
        engine2.HandleMessage(new LaunchEventMessage { Kind = LaunchEventKind.BeforeLaunch, LaunchBoxProcessId = 1 });
        engine2.HandleMessage(new LaunchEventMessage { Kind = LaunchEventKind.Exited, LaunchBoxProcessId = 1 });
        engine2.Dispose();
        Assert.DoesNotContain("Stop", guard2.Calls);
    }
}

public sealed class WindowCreationGuardReleaseTests : IDisposable
{
    private const int LaunchBoxPid = 100;
    private static readonly DateTimeOffset Start = new(2026, 11, 30, 20, 0, 0, TimeSpan.Zero);

    private readonly TempDir _dir = new();
    private readonly FakeTimeProvider _time = new(Start);
    private readonly FakeMonitorService _monitors = new() { Monitors = TestMonitors.FiveMonitorSetup() };
    private readonly FakeProcessService _processes = new();
    private readonly FakeWindowService _windows = new();
    private readonly CountingGuard _guard = new();
    private readonly RoutingEngine _engine;

    private sealed class CountingGuard : IWindowCreationGuard
    {
        public int Installed { get; private set; }

        public List<string> Calls { get; } = [];

        public bool Start(MonitorInfo target)
        {
            Installed++;
            Calls.Add("Start");
            return true;
        }

        public void Stop()
        {
            Installed--;
            Calls.Add("Stop");
        }
    }

    public WindowCreationGuardReleaseTests()
    {
        var settings = new AppSettings { GameMonitor = MonitorRef.From(_monitors.Monitors[2]) };
        var switcher = new DisplayModeSwitcher(new FakeDisplayModeService(), _monitors, _dir.Combine("journal.json"), NullLogger<DisplayModeSwitcher>.Instance);
        _engine = new RoutingEngine(() => settings, _monitors, _windows, _processes, switcher, new FakeNotifications(), _time, NullLoggerFactory.Instance, null, null, _guard)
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

    private static LaunchEventMessage Message(LaunchEventKind kind) => new()
    {
        Kind = kind,
        LaunchBoxProcessId = LaunchBoxPid,
        GameId = "qfg1",
        GameTitle = "Quest for Glory I",
        Platform = "MS-DOS",
        TimestampUtc = Start,
    };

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
    public void Hook_is_removed_once_the_game_is_placed_and_reinstalled_while_a_new_window_is_awaited()
    {
        _engine.HandleMessage(Message(LaunchEventKind.BeforeLaunch));
        _processes.Add(200, LaunchBoxPid, "cmd.exe", Start.AddMilliseconds(50));
        _processes.Add(300, 200, @"E:\eXo\emulators\dosbox\DOSBox.exe", Start.AddMilliseconds(100));
        _windows.Add(new WindowInfo { Handle = 0x30, ProcessId = 300, ClassName = "SDL_app", Bounds = new PixelRect(1400, 480, 640, 480), IsVisible = true });
        _engine.HandleMessage(Message(LaunchEventKind.AfterLaunch));

        // Placed within a second or two; the hook stays for the release delay, then goes.
        Run(TimeSpan.FromSeconds(2));
        Assert.Equal(GameSessionState.Placed, Assert.Single(_engine.GetActiveGames()).State);
        Assert.Equal(1, _guard.Installed);
        Run(RoutingEngine.CreationGuardReleaseDelay + TimeSpan.FromSeconds(1));
        Assert.Equal(0, _guard.Installed);

        // The emulator closes its window and starts a new one (another DOSBox from the same batch file).
        _windows.Remove(0x30);
        _processes.Kill(300);
        _processes.Add(301, 200, @"E:\eXo\emulators\dosbox\DOSBox.exe", _time.GetUtcNow());
        Run(TimeSpan.FromSeconds(1));
        Assert.Equal(1, _guard.Installed);

        _windows.Add(new WindowInfo { Handle = 0x31, ProcessId = 301, ClassName = "SDL_app", Bounds = new PixelRect(-1024, 617, 640, 480), IsVisible = true });
        Run(RoutingEngine.CreationGuardReleaseDelay + TimeSpan.FromSeconds(3));
        Assert.Equal(0, _guard.Installed);

        // Exit never stops a hook that is no longer installed.
        _engine.HandleMessage(Message(LaunchEventKind.Exited));
        Run(TimeSpan.FromSeconds(1));
        Assert.Equal(0, _guard.Installed);
        Assert.Equal(["Start", "Stop", "Start", "Stop"], _guard.Calls);
    }

    [Fact]
    public void Exit_before_placement_stops_the_hook_once()
    {
        _engine.HandleMessage(Message(LaunchEventKind.BeforeLaunch));
        _engine.HandleMessage(Message(LaunchEventKind.Exited));
        Run(TimeSpan.FromSeconds(1));
        Assert.Equal(["Start", "Stop"], _guard.Calls);
    }
}
