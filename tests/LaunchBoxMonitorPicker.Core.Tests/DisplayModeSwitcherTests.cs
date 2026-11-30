using LaunchBoxMonitorPicker.Core.Monitors;
using LaunchBoxMonitorPicker.Core.Routing;
using LaunchBoxMonitorPicker.Core.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;

namespace LaunchBoxMonitorPicker.Core.Tests;

public sealed class DisplayModeSwitcherTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeDisplayModeService _modes = new();
    private readonly FakeMonitorService _monitors = new() { Monitors = TestMonitors.FiveMonitorSetup() };

    public void Dispose() => _dir.Dispose();

    private string JournalPath => _dir.Combine("pending-mode-restore.json");

    private MonitorInfo Crt => _monitors.Monitors[2];

    private DisplayModeSwitcher Create() => new(_modes, _monitors, JournalPath, NullLogger<DisplayModeSwitcher>.Instance);

    [Fact]
    public void Apply_writes_journal_then_switches_and_release_restores()
    {
        var switcher = Create();
        Assert.True(switcher.Apply(Crt, new DisplayMode(640, 480, 60)));
        Assert.True(File.Exists(JournalPath));
        Assert.True(switcher.IsActive(Crt.DevicePath));

        switcher.Release(Crt.DevicePath);

        Assert.Equal([$"Set {Crt.GdiDeviceName} 640x480 @ 60 Hz", $"Set {Crt.GdiDeviceName} 1024x768 @ 85 Hz"], _modes.Calls);
        Assert.False(File.Exists(JournalPath));
        Assert.False(switcher.IsActive(Crt.DevicePath));
    }

    [Fact]
    public void Same_mode_is_a_no_op()
    {
        Assert.False(Create().Apply(Crt, Crt.CurrentMode));
        Assert.Empty(_modes.Calls);
    }

    [Fact]
    public void Refused_mode_leaves_nothing_to_restore()
    {
        _modes.Accept = false;
        var switcher = Create();
        Assert.False(switcher.Apply(Crt, new DisplayMode(320, 240, 60)));
        Assert.False(File.Exists(JournalPath));
        Assert.False(switcher.IsActive(Crt.DevicePath));
    }

    [Fact]
    public void Reference_counting_restores_after_last_release()
    {
        var switcher = Create();
        switcher.Apply(Crt, new DisplayMode(640, 480, 60));
        switcher.Apply(Crt, new DisplayMode(640, 480, 60));
        switcher.Release(Crt.DevicePath);
        Assert.Single(_modes.Calls);
        switcher.Release(Crt.DevicePath);
        Assert.Equal(2, _modes.Calls.Count);
    }

    [Fact]
    public void Crash_recovery_restores_journaled_modes()
    {
        var crashed = Create();
        crashed.Apply(Crt, new DisplayMode(640, 480, 60));
        _modes.Calls.Clear();

        // A new process starts after the crash.
        var restarted = Create();
        Assert.Equal(1, restarted.RecoverFromJournal());
        Assert.Equal([$"Set {Crt.GdiDeviceName} 1024x768 @ 85 Hz"], _modes.Calls);
        Assert.False(File.Exists(JournalPath));
    }

    [Fact]
    public void Recovery_uses_current_gdi_name_when_display_numbers_changed()
    {
        Create().Apply(Crt, new DisplayMode(640, 480, 60));
        _modes.Calls.Clear();
        _monitors.Monitors[2] = Crt with { GdiDeviceName = @"\\.\DISPLAY9" };

        Create().RecoverFromJournal();

        Assert.Equal([@"Set \\.\DISPLAY9 1024x768 @ 85 Hz"], _modes.Calls);
    }

    [Fact]
    public void Recovery_falls_back_to_registry_mode_when_explicit_mode_fails()
    {
        Create().Apply(Crt, new DisplayMode(640, 480, 60));
        _modes.Calls.Clear();
        _modes.Accept = false;
        Create().RecoverFromJournal();
        Assert.Contains($"RestoreDefault {Crt.GdiDeviceName}", _modes.Calls);
    }

    [Fact]
    public void Recovery_with_no_or_corrupt_journal_is_harmless()
    {
        Assert.Equal(0, Create().RecoverFromJournal());
        File.WriteAllText(JournalPath, "not json");
        Assert.Equal(0, Create().RecoverFromJournal());
        Assert.False(File.Exists(JournalPath));
    }

    [Fact]
    public void RestoreAll_restores_every_active_change()
    {
        var switcher = Create();
        switcher.Apply(Crt, new DisplayMode(640, 480, 60));
        switcher.Apply(_monitors.Monitors[1], new DisplayMode(800, 600, 60));
        _modes.Calls.Clear();
        switcher.RestoreAll();
        Assert.Equal(2, _modes.Calls.Count);
        Assert.False(File.Exists(JournalPath));
    }

    [Fact]
    public void Releasing_unknown_monitor_does_nothing()
    {
        Create().Release("nope");
        Assert.Empty(_modes.Calls);
    }
}
