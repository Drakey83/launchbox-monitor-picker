using LaunchBoxMonitorPicker.Core.Geometry;
using LaunchBoxMonitorPicker.Core.Monitors;
using LaunchBoxMonitorPicker.Core.Platform;
using LaunchBoxMonitorPicker.Core.Routing;
using LaunchBoxMonitorPicker.Core.Settings;
using LaunchBoxMonitorPicker.Core.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace LaunchBoxMonitorPicker.Core.Tests;

public class GameSessionTests
{
    private const int LaunchBoxPid = 100;
    private const int CmdPid = 200;
    private const int EmulatorPid = 300;
    private const nint LaunchBoxWindow = 0x10;
    private const nint GameWindow = 0x30;

    private static readonly DateTimeOffset Start = new(2026, 11, 29, 20, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(Start);
    private readonly FakeMonitorService _monitors = new() { Monitors = TestMonitors.FiveMonitorSetup() };
    private readonly FakeProcessService _processes = new();
    private readonly FakeWindowService _windows = new();

    public GameSessionTests()
    {
        _processes.Add(LaunchBoxPid, 1, @"E:\eXoDOS\eXoDOS\Core\LaunchBox.exe", Start.AddHours(-1));
        _windows.Add(new WindowInfo
        {
            Handle = LaunchBoxWindow,
            ProcessId = LaunchBoxPid,
            ClassName = "HwndWrapper[LaunchBox.exe;;1]",
            Title = "LaunchBox",
            Bounds = Primary.Bounds,
            IsVisible = true,
        });
    }

    private MonitorInfo Crt => _monitors.Monitors[2];

    private MonitorInfo Primary => _monitors.Monitors[0];

    private static GameSessionOptions FastOptions => new()
    {
        WindowSearchTimeout = TimeSpan.FromSeconds(30),
        WindowStableFor = TimeSpan.FromMilliseconds(300),
        MoveVerifyTimeout = TimeSpan.FromSeconds(1),
        LeaveFullscreenTimeout = TimeSpan.FromSeconds(1),
        NativeFullscreenTimeout = TimeSpan.FromSeconds(1),
        ProcessGoneGrace = TimeSpan.FromSeconds(1),
        CorrectionInterval = TimeSpan.FromMilliseconds(500),
        MaxCorrections = 3,
    };

    private readonly FakeBackdropService _backdrop = new();

    private GameSession CreateSession(WindowPresentation presentation = WindowPresentation.Fullscreen, GameSessionOptions? options = null)
    {
        var plan = new RoutePlan { ShouldRoute = true, Target = Crt, Presentation = presentation };
        return new GameSession(
            "Test Game", LaunchBoxPid, Start, plan, _windows, _processes, _monitors,
            EmulatorProfile.Defaults(), options ?? FastOptions, _time, NullLogger.Instance)
        {
            Backdrop = _backdrop,
        };
    }

    private void LaunchEmulator(string exePath, PixelRect bounds, string cls = "SDL_app", bool hasFrame = true)
    {
        _processes.Add(CmdPid, LaunchBoxPid, @"C:\Windows\System32\cmd.exe", Start.AddMilliseconds(100));
        _processes.Add(EmulatorPid, CmdPid, exePath, Start.AddMilliseconds(500));
        _windows.Add(new WindowInfo
        {
            Handle = GameWindow,
            ProcessId = EmulatorPid,
            ClassName = cls,
            Title = "DOSBox",
            Bounds = bounds,
            IsVisible = true,
            HasFrame = hasFrame,
            IsForeground = true,
        });
    }

    /// <summary>Ticks every 100 ms for the given duration.</summary>
    private static void Run(GameSession session, FakeTimeProvider time, TimeSpan duration)
    {
        var end = time.GetUtcNow() + duration;
        while (time.GetUtcNow() < end && !session.IsEnded)
        {
            session.Tick();
            time.Advance(TimeSpan.FromMilliseconds(100));
        }
    }

    private const string Dosbox074 = @"E:\eXoDOS\eXoDOS\eXo\emulators\dosbox\DOSBox.exe";
    private const string Staging = @"E:\eXoDOS\eXoDOS\eXo\emulators\dosbox\staging0.81.0a\dosbox.exe";

    /// <summary>SDL 2 behaviour: fullscreen fills whichever monitor the window is on, without a frame.</summary>
    private PixelRect? Sdl2Fullscreen(WindowInfo w, FullscreenHotkey key)
    {
        _windows.Update(w.Handle, x => x with { HasFrame = false });
        return _monitors.Monitors.First(m => m.Bounds.Contains(w.Bounds.Center.X, w.Bounds.Center.Y)).Bounds;
    }

    [Fact]
    public void Sdl1_dosbox_is_moved_borderless_onto_the_crt()
    {
        var session = CreateSession();
        LaunchEmulator(Dosbox074, new PixelRect(1400, 480, 640, 480));

        Run(session, _time, TimeSpan.FromSeconds(3));

        Assert.Equal(GameSessionState.Placed, session.State);
        Assert.Equal(Crt.Bounds, _windows.Get(GameWindow).Bounds);
        Assert.Contains($"RemoveFrame {GameWindow}", _windows.Calls);
        Assert.Equal("DOSBox (SDL 1.2 builds)", session.EmulatorName);
    }

    [Fact]
    public void Launchbox_window_is_never_touched()
    {
        var session = CreateSession();
        LaunchEmulator(Dosbox074, new PixelRect(1400, 480, 640, 480));
        Run(session, _time, TimeSpan.FromSeconds(5));
        Assert.DoesNotContain(_windows.Calls, c => c.Contains($" {LaunchBoxWindow} ", StringComparison.Ordinal) || c.EndsWith($" {LaunchBoxWindow}", StringComparison.Ordinal));
        Assert.Equal(Primary.Bounds, _windows.Get(LaunchBoxWindow).Bounds);
    }

    [Fact]
    public void Window_must_be_stable_before_it_is_moved()
    {
        var session = CreateSession();
        LaunchEmulator(Dosbox074, new PixelRect(1400, 480, 640, 480));
        session.Tick();
        _time.Advance(TimeSpan.FromMilliseconds(100));
        session.Tick();
        Assert.Empty(_windows.Calls);
        Assert.Equal(GameSessionState.WaitingForWindow, session.State);
    }

    [Fact]
    public void Console_prompt_and_setup_dialog_are_ignored_until_the_game_window_appears()
    {
        var session = CreateSession();
        _processes.Add(CmdPid, LaunchBoxPid, "cmd.exe", Start.AddMilliseconds(100));
        _windows.Add(new WindowInfo { Handle = 0x20, ProcessId = CmdPid, ClassName = "ConsoleWindowClass", Bounds = new PixelRect(0, 0, 800, 600), IsVisible = true });
        _processes.Add(EmulatorPid, CmdPid, Dosbox074, Start.AddSeconds(1));
        _windows.Add(new WindowInfo { Handle = 0x21, ProcessId = EmulatorPid, ClassName = "#32770", Bounds = new PixelRect(0, 0, 400, 300), IsVisible = true });

        Run(session, _time, TimeSpan.FromSeconds(5));
        Assert.Empty(_windows.Calls);

        _windows.Add(new WindowInfo { Handle = GameWindow, ProcessId = EmulatorPid, ClassName = "SDL_app", Bounds = new PixelRect(100, 100, 640, 480), IsVisible = true });
        Run(session, _time, TimeSpan.FromSeconds(3));

        Assert.Equal(GameSessionState.Placed, session.State);
        Assert.All(_windows.Calls, c => Assert.Contains($"{GameWindow}", c, StringComparison.Ordinal));
    }

    [Fact]
    public void Sdl2_emulator_uses_its_own_fullscreen_after_being_moved()
    {
        _windows.OnHotkey = Sdl2Fullscreen;
        var session = CreateSession();
        LaunchEmulator(Staging, new PixelRect(1400, 480, 640, 480));

        Run(session, _time, TimeSpan.FromSeconds(3));

        Assert.Equal(GameSessionState.Placed, session.State);
        Assert.Equal(Crt.Bounds, _windows.Get(GameWindow).Bounds);
        Assert.Contains($"Hotkey {GameWindow} AltEnter", _windows.Calls);
        Assert.DoesNotContain($"RemoveFrame {GameWindow}", _windows.Calls);
    }

    [Fact]
    public void Native_fullscreen_on_the_wrong_monitor_is_undone_and_borderless_used()
    {
        // An SDL 1.2 build behind an SDL 2 rule: fullscreen always lands on the primary monitor.
        var toggled = false;
        _windows.OnHotkey = (w, k) =>
        {
            toggled = !toggled;
            return toggled ? Primary.Bounds : new PixelRect(Crt.Bounds.X, Crt.Bounds.Y, 640, 480);
        };
        var session = CreateSession();
        LaunchEmulator(Staging, new PixelRect(1400, 480, 640, 480));

        Run(session, _time, TimeSpan.FromSeconds(6));

        Assert.Equal(GameSessionState.Placed, session.State);
        Assert.Equal(Crt.Bounds, _windows.Get(GameWindow).Bounds);
        Assert.Equal(2, _windows.Calls.Count(c => c.StartsWith("Hotkey", StringComparison.Ordinal)));
        Assert.Contains($"RemoveFrame {GameWindow}", _windows.Calls);
    }

    [Fact]
    public void Undeliverable_hotkey_falls_back_to_borderless()
    {
        _windows.HotkeyDelivered = false;
        var session = CreateSession();
        LaunchEmulator(Staging, new PixelRect(1400, 480, 640, 480));

        Run(session, _time, TimeSpan.FromSeconds(4));

        Assert.Equal(GameSessionState.Placed, session.State);
        Assert.Equal(Crt.Bounds, _windows.Get(GameWindow).Bounds);
    }

    [Fact]
    public void Emulator_ignoring_hotkey_times_out_to_borderless()
    {
        _windows.OnHotkey = (_, _) => null;
        var session = CreateSession();
        LaunchEmulator(Staging, new PixelRect(1400, 480, 640, 480));

        Run(session, _time, TimeSpan.FromSeconds(5));

        Assert.Equal(GameSessionState.Placed, session.State);
        Assert.Equal(Crt.Bounds, _windows.Get(GameWindow).Bounds);
    }

    [Fact]
    public void Game_already_fullscreen_on_primary_leaves_fullscreen_then_moves()
    {
        // eXo's options.conf has fullscreen=true: DOSBox 0.74 opens fullscreen on the primary monitor.
        _windows.OnHotkey = (_, _) => new PixelRect(1400, 480, 640, 480);
        var session = CreateSession();
        LaunchEmulator(Dosbox074, Primary.Bounds);

        Run(session, _time, TimeSpan.FromSeconds(5));

        Assert.Equal(GameSessionState.Placed, session.State);
        Assert.Equal(Crt.Bounds, _windows.Get(GameWindow).Bounds);
        Assert.StartsWith("Hotkey", _windows.Calls[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Window_already_fullscreen_on_target_is_left_alone()
    {
        var session = CreateSession();
        LaunchEmulator(Dosbox074, Crt.Bounds, hasFrame: false);
        Run(session, _time, TimeSpan.FromSeconds(2));
        Assert.Equal(GameSessionState.Placed, session.State);
        Assert.Equal([$"Topmost {GameWindow} True"], _windows.Calls);
    }

    [Fact]
    public void Windowed_presentation_centres_the_window_in_the_work_area()
    {
        var session = CreateSession(WindowPresentation.Windowed);
        LaunchEmulator(Dosbox074, new PixelRect(1400, 480, 640, 480));

        Run(session, _time, TimeSpan.FromSeconds(3));

        Assert.Equal(GameSessionState.Placed, session.State);
        Assert.Equal(new PixelRect(0, 0, 640, 480).CenteredIn(Crt.WorkArea), _windows.Get(GameWindow).Bounds);
        Assert.DoesNotContain($"RemoveFrame {GameWindow}", _windows.Calls);
    }

    [Fact]
    public void Minimized_or_maximized_window_is_restored_before_moving()
    {
        var session = CreateSession(WindowPresentation.Windowed);
        LaunchEmulator(Dosbox074, new PixelRect(0, 0, 3440, 1400));
        _windows.Update(GameWindow, w => w with { IsMaximized = true });

        Run(session, _time, TimeSpan.FromSeconds(3));

        Assert.Contains($"ShowNormal {GameWindow}", _windows.Calls);
        Assert.Equal(GameSessionState.Placed, session.State);
    }

    [Fact]
    public void Stuck_window_is_retried_then_left_where_it_opened()
    {
        _windows.MovesTakeEffect = false;
        var original = new PixelRect(1400, 480, 640, 480);
        var session = CreateSession();
        LaunchEmulator(Dosbox074, original);

        Run(session, _time, TimeSpan.FromSeconds(10));

        Assert.Equal(GameSessionState.GaveUp, session.State);
        Assert.Equal(3, _windows.Calls.Count(c => c.StartsWith("SetBounds", StringComparison.Ordinal)));
        Assert.Equal(original, _windows.Get(GameWindow).Bounds);
    }

    [Fact]
    public void Gives_up_when_no_window_appears_in_time()
    {
        var session = CreateSession(options: FastOptions with { WindowSearchTimeout = TimeSpan.FromSeconds(2) });
        _processes.Add(CmdPid, LaunchBoxPid, "cmd.exe", Start.AddMilliseconds(100));
        Run(session, _time, TimeSpan.FromSeconds(3));
        Assert.Equal(GameSessionState.GaveUp, session.State);
        Assert.Empty(_windows.Calls);
    }

    [Fact]
    public void Ends_when_no_game_process_is_ever_seen()
    {
        var session = CreateSession(options: FastOptions with { WindowSearchTimeout = TimeSpan.FromSeconds(2) });
        Run(session, _time, TimeSpan.FromSeconds(5));
        Assert.Equal(GameSessionState.Ended, session.State);
    }

    [Fact]
    public void Ends_when_launchbox_reports_exit()
    {
        var session = CreateSession();
        LaunchEmulator(Dosbox074, new PixelRect(1400, 480, 640, 480));
        Run(session, _time, TimeSpan.FromSeconds(3));
        session.RequestEnd();
        session.Tick();
        Assert.True(session.IsEnded);
    }

    [Fact]
    public void Launchbox_exit_report_ends_the_session_when_nothing_is_left_running()
    {
        var session = CreateSession();
        LaunchEmulator(Dosbox074, new PixelRect(1400, 480, 640, 480));
        Run(session, _time, TimeSpan.FromSeconds(3));

        _processes.Kill(EmulatorPid);
        _processes.Kill(CmdPid);
        session.LaunchBoxReportedExit();
        session.Tick();

        Assert.True(session.IsEnded);
    }

    private const string DosboxX98 = @"E:\eXoDOS\eXoDOS\eXo\emulators\dosbox\x98\dosbox-x.exe";

    [Fact]
    public void Follows_an_emulator_the_launcher_left_running_after_launchbox_reports_exit()
    {
        // eXo Windows 9x: the batch file runs "start dosbox-x.exe" and ends while Windows 98 boots,
        // so LaunchBox reports the exit before the emulator has shown its window.
        var session = CreateSession();
        _processes.Add(CmdPid, LaunchBoxPid, @"C:\Windows\System32\cmd.exe", Start.AddMilliseconds(100));
        Run(session, _time, TimeSpan.FromSeconds(1));
        _processes.Add(EmulatorPid, CmdPid, DosboxX98, Start.AddSeconds(1));
        session.Tick();
        _processes.Kill(CmdPid);
        session.LaunchBoxReportedExit();
        Run(session, _time, TimeSpan.FromSeconds(5));
        Assert.False(session.IsEnded);

        _windows.Add(new WindowInfo
        {
            Handle = GameWindow,
            ProcessId = EmulatorPid,
            ClassName = "SDL_app",
            Title = "DOSBox-X",
            Bounds = new PixelRect(1400, 480, 640, 480),
            IsVisible = true,
            HasFrame = true,
        });
        Run(session, _time, TimeSpan.FromSeconds(3));
        Assert.Equal(GameSessionState.Placed, session.State);
        Assert.Equal("DOSBox-X", session.EmulatorName);

        _processes.Kill(EmulatorPid);
        _windows.Remove(GameWindow);
        Run(session, _time, TimeSpan.FromSeconds(3));
        Assert.True(session.IsEnded);
    }

    [Fact]
    public void A_leftover_process_without_a_window_does_not_hold_the_session_after_launchbox_reports_exit()
    {
        var session = CreateSession(options: FastOptions with { WindowSearchTimeout = TimeSpan.FromSeconds(5) });
        _processes.Add(CmdPid, LaunchBoxPid, @"C:\Windows\System32\cmd.exe", Start.AddMilliseconds(100));
        _processes.Add(EmulatorPid, CmdPid, @"C:\Tools\helper.exe", Start.AddMilliseconds(200));
        session.Tick();
        _processes.Kill(CmdPid);
        session.LaunchBoxReportedExit();

        Run(session, _time, TimeSpan.FromSeconds(4));
        Assert.False(session.IsEnded);
        Run(session, _time, TimeSpan.FromSeconds(3));
        Assert.True(session.IsEnded);
    }

    private const string ScummVm = @"E:\eXoDOS\eXoDOS\eXo\emulators\scmvm\svn2.7_5300\scummvm.exe";

    [Fact]
    public void Scummvm_started_fullscreen_is_not_toggled_back_to_a_window_when_it_opens_the_game()
    {
        // From a real log (eXo, "-f"): ScummVM's first window fills the CRT by itself, then it closes it
        // and opens the game in a new, briefly small window that goes fullscreen on its own. Alt+Enter
        // would toggle it back to a window, so it must not be sent.
        var session = CreateSession();
        LaunchEmulator(ScummVm, Crt.Bounds, hasFrame: false);
        Run(session, _time, TimeSpan.FromSeconds(1));
        Assert.Equal(GameSessionState.Placed, session.State);

        _windows.Remove(GameWindow);
        Run(session, _time, TimeSpan.FromSeconds(1));
        const nint gameWindow = 0x31;
        _windows.Add(new WindowInfo
        {
            Handle = gameWindow, ProcessId = EmulatorPid, ClassName = "SDL_app", Title = "Alpha Polaris",
            Bounds = new PixelRect(Crt.Bounds.X + 344, Crt.Bounds.Y + 236, 336, 239), IsVisible = true, HasFrame = true,
        });
        Run(session, _time, TimeSpan.FromSeconds(2));
        _windows.Update(gameWindow, w => w with { Bounds = Crt.Bounds, HasFrame = false }); // its own fullscreen
        Run(session, _time, TimeSpan.FromSeconds(2));

        Assert.Equal(GameSessionState.Placed, session.State);
        Assert.Equal(Crt.Bounds, _windows.Get(gameWindow).Bounds);
        Assert.DoesNotContain(_windows.Calls, c => c.StartsWith("Hotkey", StringComparison.Ordinal));
    }

    private const string Dreamm = @"E:\eXoDOS\eXoDOS\eXo\emulators\DREAMM\3.01\dreamm.exe";

    [Fact]
    public void A_framed_window_the_size_of_the_game_monitor_is_not_taken_for_fullscreen()
    {
        // From a real run: DREAMM opens a game whose own saved setting is windowed; the creation hook
        // keeps its oversized window on the CRT, so it is exactly the CRT's size but has a title bar.
        var session = CreateSession();
        LaunchEmulator(Dreamm, Crt.Bounds);
        _windows.OnHotkey = Sdl2Fullscreen;

        Run(session, _time, TimeSpan.FromSeconds(5));

        Assert.Contains($"Hotkey {GameWindow} AltEnter", _windows.Calls);
        Assert.Equal(GameSessionState.Placed, session.State);
        Assert.False(_windows.Get(GameWindow).HasFrame);
        Assert.Equal(Crt.Bounds, _windows.Get(GameWindow).Bounds);
    }

    [Fact]
    public void Pcbox_goes_fullscreen_with_its_own_hotkey_and_its_fullscreen_notice_is_confirmed()
    {
        // From a real run: PCBox (Qt) goes fullscreen on the monitor its window is on after Ctrl+Alt+PgUp,
        // then shows "Entering fullscreen mode" with an OK button on top of the game.
        const nint notice = 0x40;
        var session = CreateSession();
        LaunchEmulator(@"E:\eXoDOS\eXoDOS\eXo\emulators\PCBox\PCBox.exe", new PixelRect(1400, 480, 730, 456), "Qt51516QWindowIcon");
        _windows.OnHotkey = (w, k) =>
        {
            _windows.Add(new WindowInfo
            {
                Handle = notice, ProcessId = EmulatorPid, ClassName = "Qt51516QWindowIcon", Title = "Entering fullscreen mode",
                Bounds = new PixelRect(Crt.Bounds.X + 330, Crt.Bounds.Y + 300, 359, 146), IsVisible = true, HasFrame = true, IsOwned = true,
            });
            return Sdl2Fullscreen(w, k);
        };

        Run(session, _time, TimeSpan.FromSeconds(5));

        Assert.Contains($"Hotkey {GameWindow} CtrlAltPageUp", _windows.Calls);
        Assert.Contains($"Enter {notice}", _windows.Calls);
        Assert.Equal(GameSessionState.Placed, session.State);
        Assert.Equal(Crt.Bounds, _windows.Get(GameWindow).Bounds);
        Assert.DoesNotContain($"RemoveFrame {GameWindow}", _windows.Calls);
    }

    [Fact]
    public void Other_dialogs_of_the_game_are_never_confirmed()
    {
        var session = CreateSession();
        LaunchEmulator(@"E:\eXoDOS\eXoDOS\eXo\emulators\PCBox\PCBox.exe", new PixelRect(1400, 480, 730, 456), "Qt51516QWindowIcon");
        _windows.OnHotkey = (w, k) =>
        {
            _windows.Add(new WindowInfo
            {
                Handle = 0x41, ProcessId = EmulatorPid, Title = "Are you sure you want to exit?", IsVisible = true, IsOwned = true,
                Bounds = new PixelRect(Crt.Bounds.X + 330, Crt.Bounds.Y + 300, 359, 146),
            });
            return Sdl2Fullscreen(w, k);
        };

        Run(session, _time, TimeSpan.FromSeconds(5));

        Assert.DoesNotContain(_windows.Calls, c => c.StartsWith("Enter", StringComparison.Ordinal));
    }

    [Fact]
    public void Hotkey_waits_for_an_emulator_that_goes_fullscreen_by_itself_shortly_after_opening()
    {
        var session = CreateSession();
        LaunchEmulator(ScummVm, new PixelRect(1400, 480, 640, 480));
        Run(session, _time, TimeSpan.FromSeconds(1));
        _windows.Update(GameWindow, w => w with { Bounds = Crt.Bounds, HasFrame = false });
        Run(session, _time, TimeSpan.FromSeconds(1));

        Assert.Equal(GameSessionState.Placed, session.State);
        Assert.DoesNotContain(_windows.Calls, c => c.StartsWith("Hotkey", StringComparison.Ordinal));
    }

    [Fact]
    public void Ends_when_all_game_processes_exit_even_if_crash_means_no_exit_event()
    {
        var session = CreateSession();
        LaunchEmulator(Dosbox074, new PixelRect(1400, 480, 640, 480));
        Run(session, _time, TimeSpan.FromSeconds(3));

        _processes.Kill(EmulatorPid);
        _processes.Kill(CmdPid);
        _windows.Remove(GameWindow);
        session.Tick();
        Assert.False(session.IsEnded); // grace period

        Run(session, _time, TimeSpan.FromSeconds(2));
        Assert.True(session.IsEnded);
    }

    [Fact]
    public void Suspended_session_makes_no_window_changes_but_still_detects_exit()
    {
        var session = CreateSession();
        session.Suspended = true;
        LaunchEmulator(Dosbox074, new PixelRect(1400, 480, 640, 480));
        Run(session, _time, TimeSpan.FromSeconds(3));
        Assert.Empty(_windows.Calls);

        session.RequestEnd();
        session.Tick();
        Assert.True(session.IsEnded);
    }

    [Fact]
    public void Emulator_resizing_itself_is_corrected_a_limited_number_of_times()
    {
        _windows.MovesTakeEffect = true;
        var session = CreateSession();
        LaunchEmulator(Dosbox074, new PixelRect(1400, 480, 640, 480));
        Run(session, _time, TimeSpan.FromSeconds(3));
        Assert.Equal(GameSessionState.Placed, session.State);
        var movesBefore = _windows.Calls.Count(c => c.StartsWith("SetBounds", StringComparison.Ordinal));

        for (var i = 0; i < 10; i++)
        {
            // DOSBox changes video mode and resizes its window.
            _windows.Update(GameWindow, w => w with { Bounds = new PixelRect(Crt.Bounds.X, Crt.Bounds.Y, 720, 400) });
            Run(session, _time, TimeSpan.FromSeconds(1));
        }

        var corrections = _windows.Calls.Count(c => c.StartsWith("SetBounds", StringComparison.Ordinal)) - movesBefore;
        Assert.Equal(FastOptions.MaxCorrections, corrections);
    }

    [Fact]
    public void Window_dragged_to_another_monitor_is_brought_back_when_keep_on_target_is_on()
    {
        var session = CreateSession(WindowPresentation.Windowed);
        LaunchEmulator(Dosbox074, new PixelRect(1400, 480, 640, 480));
        Run(session, _time, TimeSpan.FromSeconds(3));

        _windows.Update(GameWindow, w => w with { Bounds = new PixelRect(100, 100, 640, 480) });
        Run(session, _time, TimeSpan.FromSeconds(1));

        var b = _windows.Get(GameWindow).Bounds;
        Assert.True(Crt.Bounds.Contains(b.Center.X, b.Center.Y));
    }

    [Fact]
    public void Keep_on_target_off_leaves_the_window_alone_after_placement()
    {
        var session = CreateSession(WindowPresentation.Windowed, FastOptions with { KeepWindowOnTarget = false });
        LaunchEmulator(Dosbox074, new PixelRect(1400, 480, 640, 480));
        Run(session, _time, TimeSpan.FromSeconds(3));
        var calls = _windows.Calls.Count;

        _windows.Update(GameWindow, w => w with { Bounds = new PixelRect(100, 100, 640, 480) });
        Run(session, _time, TimeSpan.FromSeconds(2));

        Assert.Equal(calls, _windows.Calls.Count);
    }

    [Fact]
    public void Recreated_window_is_found_and_placed_again()
    {
        var session = CreateSession();
        LaunchEmulator(Dosbox074, new PixelRect(1400, 480, 640, 480));
        Run(session, _time, TimeSpan.FromSeconds(3));

        _windows.Remove(GameWindow);
        Run(session, _time, TimeSpan.FromSeconds(1));
        Assert.Equal(GameSessionState.WaitingForWindow, session.State);

        _windows.Add(new WindowInfo { Handle = 0x31, ProcessId = EmulatorPid, ClassName = "SDL_app", Bounds = new PixelRect(1400, 480, 640, 480), IsVisible = true });
        Run(session, _time, TimeSpan.FromSeconds(3));

        Assert.Equal(GameSessionState.Placed, session.State);
        Assert.Equal(Crt.Bounds, _windows.Get(0x31).Bounds);
    }

    [Fact]
    public void Target_monitor_unplugged_mid_placement_gives_up_safely()
    {
        _windows.MovesTakeEffect = false;
        var session = CreateSession();
        LaunchEmulator(Dosbox074, new PixelRect(1400, 480, 640, 480));
        Run(session, _time, TimeSpan.FromMilliseconds(600));
        _monitors.Monitors.RemoveAt(2);
        Run(session, _time, TimeSpan.FromSeconds(1));
        Assert.Equal(GameSessionState.GaveUp, session.State);
    }

    [Fact]
    public void Move_only_profile_never_goes_fullscreen()
    {
        var profiles = new List<EmulatorProfile>
        {
            new() { Name = "Plain", ExecutablePatterns = ["plain.exe"], Fullscreen = FullscreenMethod.MoveOnly },
        };
        var plan = new RoutePlan { ShouldRoute = true, Target = Crt, Presentation = WindowPresentation.Fullscreen };
        var session = new GameSession("t", LaunchBoxPid, Start, plan, _windows, _processes, _monitors, profiles, FastOptions, _time, NullLogger.Instance);
        LaunchEmulator(@"C:\x\plain.exe", new PixelRect(1400, 480, 640, 480));

        Run(session, _time, TimeSpan.FromSeconds(3));

        Assert.Equal(GameSessionState.Placed, session.State);
        Assert.Equal(640, _windows.Get(GameWindow).Bounds.Width);
        Assert.DoesNotContain($"RemoveFrame {GameWindow}", _windows.Calls);
    }

    [Fact]
    public void Size_locked_sdl1_window_is_centred_on_the_crt_with_a_backdrop()
    {
        // Real behaviour of DOSBox 0.74: it moves, but keeps its 640x400 window whatever size it is asked for.
        _windows.SizeLocked = true;
        var session = CreateSession();
        LaunchEmulator(Dosbox074, new PixelRect(1400, 480, 640, 400));

        Run(session, _time, TimeSpan.FromSeconds(4));

        Assert.Equal(GameSessionState.Placed, session.State);
        Assert.Equal(new PixelRect(0, 0, 640, 400).CenteredIn(Crt.Bounds), _windows.Get(GameWindow).Bounds);
        var shown = Assert.Single(_backdrop.Shown);
        Assert.Equal(Crt.Bounds, shown.Bounds);
        Assert.Equal(GameWindow, shown.Above);
        Assert.Equal(1, _backdrop.Visible);
    }

    [Fact]
    public void Size_locked_window_is_recentred_when_the_game_changes_video_mode()
    {
        _windows.SizeLocked = true;
        var session = CreateSession();
        LaunchEmulator(Dosbox074, new PixelRect(1400, 480, 640, 400));
        Run(session, _time, TimeSpan.FromSeconds(4));

        // The game switches to 640x480; SDL keeps the top-left corner.
        _windows.Update(GameWindow, w => w with { Bounds = w.Bounds with { Height = 480 } });
        Run(session, _time, TimeSpan.FromSeconds(2));

        Assert.Equal(new PixelRect(0, 0, 640, 480).CenteredIn(Crt.Bounds), _windows.Get(GameWindow).Bounds);
        Assert.Equal(GameSessionState.Placed, session.State);
    }

    [Fact]
    public void Backdrop_is_removed_when_the_game_exits()
    {
        _windows.SizeLocked = true;
        var session = CreateSession();
        LaunchEmulator(Dosbox074, new PixelRect(1400, 480, 640, 400));
        Run(session, _time, TimeSpan.FromSeconds(4));

        session.RequestEnd();
        session.Tick();

        Assert.Equal(0, _backdrop.Visible);
    }

    [Fact]
    public void No_backdrop_when_window_can_fill_the_monitor()
    {
        var session = CreateSession();
        LaunchEmulator(Dosbox074, new PixelRect(1400, 480, 640, 400));
        Run(session, _time, TimeSpan.FromSeconds(4));
        Assert.Empty(_backdrop.Shown);
    }

    [Fact]
    public void Frame_that_the_emulator_puts_back_is_removed_again()
    {
        _windows.SizeLocked = true;
        var session = CreateSession();
        LaunchEmulator(Dosbox074, new PixelRect(1400, 480, 640, 400));
        Run(session, _time, TimeSpan.FromSeconds(4));
        var removalsBefore = _windows.Calls.Count(c => c.StartsWith("RemoveFrame", StringComparison.Ordinal));

        // SDL 1.2 re-applies WS_CAPTION when the game changes video mode.
        _windows.Update(GameWindow, w => w with { HasFrame = true });
        Run(session, _time, TimeSpan.FromSeconds(1));

        Assert.Equal(removalsBefore + 1, _windows.Calls.Count(c => c.StartsWith("RemoveFrame", StringComparison.Ordinal)));
        Assert.False(_windows.Get(GameWindow).HasFrame);
    }

    [Fact]
    public void Fullscreen_game_is_made_topmost_to_cover_the_taskbar_and_released_on_exit()
    {
        var session = CreateSession();
        LaunchEmulator(Dosbox074, new PixelRect(1400, 480, 640, 480));
        Run(session, _time, TimeSpan.FromSeconds(5));
        Assert.Single(_windows.Calls, c => c == $"Topmost {GameWindow} True");
        Assert.DoesNotContain(_windows.Calls, c => c.StartsWith("Raise", StringComparison.Ordinal));

        session.RequestEnd();
        session.Tick();
        Assert.Equal($"Topmost {GameWindow} False", _windows.Calls[^1]);
    }

    [Fact]
    public void Fullscreen_game_that_loses_topmost_on_a_video_mode_change_gets_it_back()
    {
        var session = CreateSession();
        LaunchEmulator(Dosbox074, new PixelRect(1400, 480, 640, 480));
        Run(session, _time, TimeSpan.FromSeconds(5));
        Assert.True(_windows.Get(GameWindow).IsTopmost);

        // SDL 1.2 calls SetWindowPos(HWND_NOTOPMOST) when the game switches video mode.
        _windows.Update(GameWindow, w => w with { IsTopmost = false });
        Run(session, _time, TimeSpan.FromSeconds(1));

        Assert.True(_windows.Get(GameWindow).IsTopmost);
        Assert.Equal(2, _windows.Calls.Count(c => c == $"Topmost {GameWindow} True"));
    }

    [Fact]
    public void Borderless_fullscreen_covers_the_whole_monitor_including_the_taskbar_area()
    {
        var session = CreateSession();
        LaunchEmulator(Dosbox074, new PixelRect(1400, 480, 640, 480));
        Run(session, _time, TimeSpan.FromSeconds(5));

        // Full monitor bounds, not the work area (which excludes the taskbar).
        Assert.Equal(Crt.Bounds, _windows.Get(GameWindow).Bounds);
        Assert.NotEqual(Crt.WorkArea, _windows.Get(GameWindow).Bounds);
    }

    [Fact]
    public void Windowed_game_is_raised_but_not_topmost()
    {
        var session = CreateSession(WindowPresentation.Windowed);
        LaunchEmulator(Dosbox074, new PixelRect(1400, 480, 640, 480));
        Run(session, _time, TimeSpan.FromSeconds(5));
        Assert.Single(_windows.Calls, c => c == $"Raise {GameWindow}");
        Assert.DoesNotContain(_windows.Calls, c => c.StartsWith("Topmost", StringComparison.Ordinal));
    }

    [Fact]
    public void Game_that_goes_fullscreen_on_the_main_screen_after_placement_is_brought_back()
    {
        // eXo's DOSBox opens windowed, is placed on the CRT, then switches itself to fullscreen once its
        // configuration loads. SDL 1.2 fullscreen lands on the primary display.
        _windows.OnHotkey = (_, _) => new PixelRect(1400, 480, 640, 400); // Alt+Enter: back to a window
        var session = CreateSession();
        LaunchEmulator(Dosbox074, new PixelRect(1400, 480, 640, 480));
        Run(session, _time, TimeSpan.FromSeconds(3));
        Assert.Equal(GameSessionState.Placed, session.State);

        _windows.Update(GameWindow, w => w with { Bounds = Primary.Bounds, HasFrame = false });
        Run(session, _time, TimeSpan.FromSeconds(5));

        Assert.Equal(GameSessionState.Placed, session.State);
        Assert.Equal(Crt.Bounds, _windows.Get(GameWindow).Bounds);
        Assert.Contains($"Hotkey {GameWindow} AltEnter", _windows.Calls);
    }

    [Fact]
    public void Primary_display_switch_is_off_by_default()
    {
        Assert.False(new AppSettings().MakeGameMonitorPrimary);
    }
}
