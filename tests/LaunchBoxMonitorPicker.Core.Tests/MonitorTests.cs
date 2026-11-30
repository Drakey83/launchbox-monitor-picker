using LaunchBoxMonitorPicker.Core.Geometry;
using LaunchBoxMonitorPicker.Core.Monitors;
using LaunchBoxMonitorPicker.Core.Tests.Fakes;

namespace LaunchBoxMonitorPicker.Core.Tests;

public class PixelRectTests
{
    [Fact]
    public void Center_and_edges_are_computed()
    {
        var r = new PixelRect(-1024, 617, 1024, 768);
        Assert.Equal(0, r.Right);
        Assert.Equal(1385, r.Bottom);
        Assert.Equal((-512, 1001), r.Center);
        Assert.True(r.Contains(-1, 617));
        Assert.False(r.Contains(0, 617));
    }

    [Fact]
    public void CenteredIn_centres_and_shrinks_to_fit()
    {
        var container = new PixelRect(100, 100, 800, 600);
        Assert.Equal(new PixelRect(260, 220, 480, 360), new PixelRect(0, 0, 480, 360).CenteredIn(container));
        Assert.Equal(container, new PixelRect(0, 0, 2000, 2000).CenteredIn(container));
    }

    [Fact]
    public void Intersect_of_disjoint_rects_is_empty()
    {
        Assert.True(new PixelRect(0, 0, 10, 10).Intersect(new PixelRect(20, 20, 5, 5)).IsEmpty);
        Assert.Equal(new PixelRect(5, 5, 5, 5), new PixelRect(0, 0, 10, 10).Intersect(new PixelRect(5, 5, 10, 10)));
    }

    [Theory]
    [InlineData(0, 0, 0, 0, true)]
    [InlineData(2, -2, 0, 0, true)]
    [InlineData(3, 0, 0, 0, false)]
    [InlineData(0, 0, 0, 3, false)]
    public void ApproximatelyEquals_uses_tolerance(int dx, int dy, int dw, int dh, bool expected)
    {
        var a = new PixelRect(100, 100, 640, 480);
        var b = new PixelRect(100 + dx, 100 + dy, 640 + dw, 480 + dh);
        Assert.Equal(expected, a.ApproximatelyEquals(b));
    }

    [Fact]
    public void FromEdges_and_area()
    {
        var r = PixelRect.FromEdges(10, 20, 110, 70);
        Assert.Equal(new PixelRect(10, 20, 100, 50), r);
        Assert.Equal(5000, r.Area);
        Assert.Equal(0, default(PixelRect).Area);
    }
}

public class DevicePathParserTests
{
    [Fact]
    public void Parses_device_interface_path()
    {
        var parts = DevicePathParser.Parse(@"\\?\DISPLAY#DEL32B0#5&4cd58d0&0&UID4352#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}");
        Assert.Equal("DEL", parts.Manufacturer);
        Assert.Equal("32B0", parts.ProductCode);
        Assert.Equal("5&4cd58d0&0&UID4352", parts.Instance);
    }

    [Fact]
    public void Parses_pnp_instance_id()
    {
        var parts = DevicePathParser.Parse(@"DISPLAY\ACR078B\5&4cd58d0&0&UID4353_0");
        Assert.Equal("ACR", parts.Manufacturer);
        Assert.Equal("078B", parts.ProductCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData(@"\\?\DISPLAY")]
    public void Unparseable_input_yields_empty_parts(string? input)
    {
        var parts = DevicePathParser.Parse(input);
        Assert.Equal(string.Empty, parts.Manufacturer);
        Assert.Equal(string.Empty, parts.ProductCode);
    }

    [Fact]
    public void Short_hardware_id_is_kept_as_manufacturer()
    {
        Assert.Equal("ABC", DevicePathParser.Parse(@"\\?\DISPLAY#abc#1").Manufacturer);
    }
}

public class MonitorResolverTests
{
    private readonly List<MonitorInfo> _monitors = TestMonitors.FiveMonitorSetup();

    private MonitorInfo Crt => _monitors.Single(m => m.FriendlyName == "DELL M781s");

    private MonitorInfo Primary => _monitors.Single(m => m.IsPrimary);

    [Fact]
    public void Exact_device_path_wins()
    {
        var result = MonitorResolver.Resolve(MonitorRef.From(Crt), _monitors);
        Assert.NotNull(result);
        Assert.Same(Crt, result.Monitor);
        Assert.Equal(MonitorMatchKind.Exact, result.Kind);
        Assert.False(result.IsFallback);
    }

    [Fact]
    public void Device_path_match_is_case_insensitive()
    {
        var reference = MonitorRef.From(Crt) with { DevicePath = Crt.DevicePath.ToLowerInvariant() };
        Assert.Equal(MonitorMatchKind.Exact, MonitorResolver.Resolve(reference, _monitors)!.Kind);
    }

    [Fact]
    public void Null_reference_uses_primary_as_not_configured()
    {
        var result = MonitorResolver.Resolve(null, _monitors)!;
        Assert.Same(Primary, result.Monitor);
        Assert.Equal(MonitorMatchKind.NotConfigured, result.Kind);
    }

    [Fact]
    public void Monitor_moved_to_another_port_is_found_by_model()
    {
        var reference = MonitorRef.From(Crt) with { DevicePath = @"\\?\DISPLAY#DEL32B0#7&deadbeef&0&UID9999#{guid}" };
        var result = MonitorResolver.Resolve(reference, _monitors)!;
        Assert.Same(Crt, result.Monitor);
        Assert.Equal(MonitorMatchKind.SameModel, result.Kind);
    }

    [Fact]
    public void Two_identical_models_are_ambiguous_and_fall_back()
    {
        var twins = new List<MonitorInfo>
        {
            TestMonitors.Make("DEL32B0", 0, 0, 1024, 768, primary: true),
            TestMonitors.Make("DEL32B0", 1024, 0, 1024, 768) with { DevicePath = @"\\?\DISPLAY#DEL32B0#other#{g}" },
        };
        var reference = new MonitorRef { DevicePath = @"\\?\DISPLAY#DEL32B0#missing#{g}", EdidManufacturer = "DEL", EdidProductCode = "32B0" };
        var result = MonitorResolver.Resolve(reference, twins)!;
        Assert.Equal(MonitorMatchKind.FallbackToPrimary, result.Kind);
        Assert.True(result.Monitor.IsPrimary);
    }

    [Fact]
    public void Missing_monitor_falls_back_to_primary()
    {
        var reference = MonitorRef.From(Crt);
        var withoutCrt = _monitors.Where(m => m != Crt).ToList();
        var result = MonitorResolver.Resolve(reference, withoutCrt)!;
        Assert.Same(Primary, result.Monitor);
        Assert.True(result.IsFallback);
    }

    [Fact]
    public void No_primary_flag_falls_back_to_first_monitor()
    {
        var monitors = new List<MonitorInfo> { TestMonitors.Make("AAA1111", 0, 0, 800, 600), TestMonitors.Make("BBB2222", 800, 0, 800, 600) };
        var result = MonitorResolver.Resolve(new MonitorRef { DevicePath = "nope" }, monitors)!;
        Assert.Same(monitors[0], result.Monitor);
    }

    [Fact]
    public void No_monitors_returns_null()
    {
        Assert.Null(MonitorResolver.Resolve(MonitorRef.From(Crt), []));
    }

    [Fact]
    public void MonitorRef_round_trips_identity()
    {
        var reference = MonitorRef.From(Crt);
        Assert.Equal("DEL", reference.EdidManufacturer);
        Assert.Equal("32B0", reference.EdidProductCode);
        Assert.Equal("DELL M781s", reference.FriendlyName);
        Assert.Contains("DELL M781s", reference.ToString(), StringComparison.Ordinal);
    }
}

public class CrtHeuristicTests
{
    [Fact]
    public void Suggests_the_crt_in_a_five_monitor_setup()
    {
        var monitors = TestMonitors.FiveMonitorSetup();
        var suggestion = CrtHeuristic.SuggestLikelyCrt(monitors);
        Assert.NotNull(suggestion);
        Assert.Equal("DELL M781s", suggestion.FriendlyName);
    }

    [Fact]
    public void Suggests_crt_even_when_driver_lists_widescreen_modes()
    {
        // Real data from the development machine: the CRT runs 1024x768 @ 85 Hz but the GPU lists
        // up to 1920x1080; the Cintiq is 1920x1200 @ 59 Hz; the Xeneon Edge is 2560x720.
        var monitors = new List<MonitorInfo>
        {
            TestMonitors.Make("ACR078B", 0, 0, 3440, 1440, primary: true, name: "XZ342CK", refresh: 144),
            TestMonitors.Make("DEL32B0", -1024, 617, 1024, 768, name: "DELL M781s", refresh: 85, modes:
                [new(1920, 1080, 60), new(1024, 768, 85), new(800, 600, 85), new(640, 480, 85)]),
            TestMonitors.Make("CRXED00", 899, 1440, 2560, 720, name: "XENEON EDGE", modes: [new(1920, 1080, 60), new(2560, 720, 60)]),
            TestMonitors.Make("WAC1025", 3440, 0, 1920, 1200, name: "Cintiq 24HDT", refresh: 59, modes: [new(1920, 1200, 60), new(640, 480, 75)]),
            TestMonitors.Make("TCL0000", 3459, -2160, 3840, 2160, name: "55S405", modes: [new(4096, 2160, 60)]),
        };

        Assert.Equal("DELL M781s", CrtHeuristic.SuggestLikelyCrt(monitors)?.FriendlyName);
    }

    [Fact]
    public void High_refresh_gaming_lcd_is_not_mistaken_for_a_crt()
    {
        var lcd = TestMonitors.Make("ACR078B", 0, 0, 3440, 1440, refresh: 144);
        Assert.True(CrtHeuristic.Score(lcd) < 3);
    }

    [Fact]
    public void No_suggestion_on_a_single_monitor_machine()
    {
        Assert.Null(CrtHeuristic.SuggestLikelyCrt([TestMonitors.Make("DEL32B0", 0, 0, 1024, 768, primary: true)]));
    }

    [Fact]
    public void No_suggestion_when_nothing_looks_like_a_crt()
    {
        var monitors = new List<MonitorInfo>
        {
            TestMonitors.Make("AAA1111", 0, 0, 3840, 2160, primary: true),
            TestMonitors.Make("BBB2222", 3840, 0, 3840, 2160),
        };
        Assert.Null(CrtHeuristic.SuggestLikelyCrt(monitors));
    }

    [Fact]
    public void No_suggestion_when_two_monitors_tie()
    {
        var monitors = new List<MonitorInfo>
        {
            TestMonitors.Make("AAA1111", 0, 0, 1024, 768, primary: true),
            TestMonitors.Make("BBB2222", 1024, 0, 1024, 768),
        };
        Assert.Null(CrtHeuristic.SuggestLikelyCrt(monitors));
    }

    [Fact]
    public void Name_hint_counts()
    {
        var plain = TestMonitors.Make("AAA1111", 0, 0, 1920, 1080);
        var named = plain with { FriendlyName = "Sony Trinitron" };
        Assert.True(CrtHeuristic.Score(named) > CrtHeuristic.Score(plain));
    }

    [Fact]
    public void Four_by_three_low_res_scores_higher_than_widescreen()
    {
        var crt = TestMonitors.Make("AAA1111", 0, 0, 1024, 768);
        var wide = TestMonitors.Make("BBB2222", 0, 0, 2560, 1440);
        Assert.True(CrtHeuristic.Score(crt) > CrtHeuristic.Score(wide));
    }
}

public class MonitorInfoTests
{
    [Fact]
    public void MaxMode_picks_largest_mode_and_label_includes_name()
    {
        var crt = TestMonitors.FiveMonitorSetup().Single(m => m.FriendlyName == "DELL M781s");
        Assert.Equal(new DisplayMode(1600, 1200, 60), crt.MaxMode);
        Assert.Equal("DELL M781s (1024x768 @ 85 Hz)", crt.DisplayLabel);
    }

    [Fact]
    public void Unnamed_monitor_gets_a_generic_label()
    {
        var m = TestMonitors.Make("GSM5B09", 0, 0, 800, 600);
        Assert.StartsWith("GSM 5B09 monitor", m.DisplayLabel, StringComparison.Ordinal);
        Assert.Equal(m.CurrentMode, (m with { SupportedModes = [] }).MaxMode);
    }

    [Fact]
    public void DisplayMode_to_string()
    {
        Assert.Equal("640x480 @ 60 Hz", new DisplayMode(640, 480, 60).ToString());
        Assert.Equal("640x480", new DisplayMode(640, 480, 0).ToString());
    }
}
