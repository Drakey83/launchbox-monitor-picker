using LaunchBoxMonitorPicker.Core.Monitors;
using LaunchBoxMonitorPicker.Core.Routing;
using LaunchBoxMonitorPicker.Core.Settings;
using LaunchBoxMonitorPicker.Core.Tests.Fakes;

namespace LaunchBoxMonitorPicker.Core.Tests;

public class RoutePlannerTests
{
    private readonly List<MonitorInfo> _monitors = TestMonitors.FiveMonitorSetup();

    private MonitorInfo Crt => _monitors[2];

    private MonitorInfo Primary => _monitors[0];

    private MonitorInfo Cintiq => _monitors[1];

    private AppSettings Settings => new()
    {
        GameMonitor = MonitorRef.From(Crt),
        FrontendMonitor = MonitorRef.From(Primary),
    };

    [Fact]
    public void Default_routes_to_game_monitor_fullscreen()
    {
        var plan = RoutePlanner.Plan("g1", "MS-DOS", Settings, _monitors);
        Assert.True(plan.ShouldRoute);
        Assert.Same(Crt, plan.Target);
        Assert.Equal(WindowPresentation.Fullscreen, plan.Presentation);
        Assert.Equal(OverrideSource.None, plan.OverrideSource);
        Assert.Null(plan.ModeSwitch);
    }

    [Fact]
    public void Platform_override_applies_case_insensitively()
    {
        var settings = Settings with
        {
            PlatformOverrides = [new PlatformOverride { Platform = "windows 9x ", Override = new RoutingOverride { Presentation = WindowPresentation.Windowed } }],
        };
        var plan = RoutePlanner.Plan("g1", "Windows 9x", settings, _monitors);
        Assert.Equal(WindowPresentation.Windowed, plan.Presentation);
        Assert.Equal(OverrideSource.Platform, plan.OverrideSource);
        Assert.Same(Crt, plan.Target);
    }

    [Fact]
    public void Game_override_beats_platform_override()
    {
        var settings = Settings with
        {
            PlatformOverrides = [new PlatformOverride { Platform = "MS-DOS", Override = new RoutingOverride { Target = MonitorTarget.DoNotMove } }],
            GameOverrides = [new GameOverride { GameId = "G1", Override = new RoutingOverride { Target = MonitorTarget.SpecificMonitor, SpecificMonitor = MonitorRef.From(Cintiq) } }],
        };
        var plan = RoutePlanner.Plan("g1", "MS-DOS", settings, _monitors);
        Assert.True(plan.ShouldRoute);
        Assert.Same(Cintiq, plan.Target);
        Assert.Equal(OverrideSource.Game, plan.OverrideSource);
    }

    [Fact]
    public void Do_not_move_override_skips_routing()
    {
        var settings = Settings with
        {
            GameOverrides = [new GameOverride { GameId = "g1", Override = new RoutingOverride { Target = MonitorTarget.DoNotMove } }],
        };
        var plan = RoutePlanner.Plan("g1", "MS-DOS", settings, _monitors);
        Assert.False(plan.ShouldRoute);
        Assert.Equal(OverrideSource.Game, plan.OverrideSource);
    }

    [Fact]
    public void Frontend_monitor_target_uses_frontend_monitor()
    {
        var settings = Settings with
        {
            PlatformOverrides = [new PlatformOverride { Platform = "ScummVM", Override = new RoutingOverride { Target = MonitorTarget.FrontendMonitor } }],
        };
        Assert.Same(Primary, RoutePlanner.Plan("x", "ScummVM", settings, _monitors).Target);
    }

    [Fact]
    public void Missing_game_monitor_falls_back_to_primary_without_mode_switch()
    {
        var settings = Settings with
        {
            MonitorModes = [new MonitorModeSetting { Monitor = MonitorRef.From(Crt), Enabled = true }],
        };
        var withoutCrt = _monitors.Where(m => m != Crt).ToList();
        var plan = RoutePlanner.Plan("g1", "MS-DOS", settings, withoutCrt);
        Assert.True(plan.ShouldRoute);
        Assert.Same(Primary, plan.Target);
        Assert.Equal(MonitorMatchKind.FallbackToPrimary, plan.MatchKind);
        Assert.Null(plan.ModeSwitch);
        Assert.Contains("missing", plan.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Enabled_mode_switch_is_included_for_target()
    {
        var settings = Settings with
        {
            MonitorModes = [new MonitorModeSetting { Monitor = MonitorRef.From(Crt), Enabled = true, Width = 640, Height = 480, RefreshHz = 60 }],
        };
        var plan = RoutePlanner.Plan("g1", "MS-DOS", settings, _monitors);
        Assert.NotNull(plan.ModeSwitch);
        Assert.Equal(640, plan.ModeSwitch.Width);
    }

    [Fact]
    public void Unconfigured_game_monitor_uses_primary()
    {
        var plan = RoutePlanner.Plan("g1", "MS-DOS", new AppSettings(), _monitors);
        Assert.Same(Primary, plan.Target);
        Assert.Equal(MonitorMatchKind.NotConfigured, plan.MatchKind);
    }

    [Fact]
    public void No_monitors_means_no_routing()
    {
        Assert.False(RoutePlanner.Plan("g1", "MS-DOS", Settings, []).ShouldRoute);
    }

    [Fact]
    public void Default_presentation_setting_of_default_becomes_fullscreen()
    {
        var plan = RoutePlanner.Plan("g1", "MS-DOS", Settings with { DefaultPresentation = WindowPresentation.Default }, _monitors);
        Assert.Equal(WindowPresentation.Fullscreen, plan.Presentation);
    }

    [Fact]
    public void Override_with_default_presentation_inherits_global_default()
    {
        var settings = Settings with
        {
            DefaultPresentation = WindowPresentation.Windowed,
            PlatformOverrides = [new PlatformOverride { Platform = "MS-DOS", Override = new RoutingOverride { Target = MonitorTarget.GameMonitor } }],
        };
        Assert.Equal(WindowPresentation.Windowed, RoutePlanner.Plan("g", "MS-DOS", settings, _monitors).Presentation);
    }
}
