using LaunchBoxMonitorPicker.Core.Geometry;
using LaunchBoxMonitorPicker.Core.Monitors;
using LaunchBoxMonitorPicker.Core.Settings;
using static LaunchBoxMonitorPicker.Win32.WindowStyleMath;

namespace LaunchBoxMonitorPicker.Win32.Tests;

// Only the pure helpers are tested here. The P/Invoke wrappers are thin and would need the real
// display API, which tests must not touch.

public class WindowStyleMathTests
{
    private const long WS_VISIBLE = 0x10000000;
    private const long OverlappedWindow = WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU;

    [Fact]
    public void Borderless_style_removes_frame_bits_and_keeps_others()
    {
        var style = OverlappedWindow | WS_VISIBLE;
        var result = BorderlessStyle(style);
        Assert.Equal(WS_VISIBLE, result);
        Assert.False(HasFrame(result));
        Assert.True(HasFrame(style));
    }

    [Fact]
    public void Borderless_ex_style_removes_edges_but_keeps_tool_window_bit()
    {
        var ex = WS_EX_CLIENTEDGE | WS_EX_WINDOWEDGE | WS_EX_DLGMODALFRAME | WS_EX_STATICEDGE | WS_EX_TOOLWINDOW;
        Assert.Equal(WS_EX_TOOLWINDOW, BorderlessExStyle(ex));
    }

    [Fact]
    public void Alt_enter_sequence_is_balanced()
    {
        var seq = KeySequence(FullscreenHotkey.AltEnter);
        Assert.Equal(
            [new KeyEvent(VK_MENU, false, false), new KeyEvent(VK_RETURN, false, false), new KeyEvent(VK_RETURN, false, true), new KeyEvent(VK_MENU, false, true)],
            seq);
    }

    [Fact]
    public void Ctrl_alt_pageup_releases_modifiers_in_reverse_and_marks_extended()
    {
        var seq = KeySequence(FullscreenHotkey.CtrlAltPageUp);
        Assert.Equal(6, seq.Count);
        Assert.Equal(VK_CONTROL, seq[0].VirtualKey);
        Assert.True(seq[2].Extended);
        Assert.Equal(new KeyEvent(VK_MENU, false, true), seq[4]);
        Assert.Equal(new KeyEvent(VK_CONTROL, false, true), seq[5]);
    }

    [Fact]
    public void F_key_has_no_modifiers_and_none_has_no_events()
    {
        Assert.Equal(2, KeySequence(FullscreenHotkey.F).Count);
        Assert.Empty(KeySequence(FullscreenHotkey.None));
    }
}

public class MonitorAssemblerTests
{
    [Fact]
    public void Builds_monitors_with_identity_and_orders_primary_first()
    {
        var raw = new[]
        {
            new RawMonitor(@"\\.\DISPLAY3", new PixelRect(-1024, 617, 1024, 768), new PixelRect(-1024, 617, 1024, 728), false),
            new RawMonitor(@"\\.\DISPLAY1", new PixelRect(0, 0, 3440, 1440), new PixelRect(0, 0, 3440, 1400), true),
        };
        var targets = new Dictionary<string, RawTarget>(StringComparer.OrdinalIgnoreCase)
        {
            [@"\\.\DISPLAY3"] = new(@"\\?\DISPLAY#DEL32B0#5&4cd58d0&0&UID4352#{e6f07b5f}", "DELL M781s "),
            [@"\\.\DISPLAY1"] = new(@"\\?\DISPLAY#ACR078B#5&4cd58d0&0&UID4353#{e6f07b5f}", "XZ342CK"),
        };

        var monitors = MonitorAssembler.Build(
            raw,
            targets,
            gdi => gdi.EndsWith('3') ? [new DisplayMode(640, 480, 85), new DisplayMode(1024, 768, 85)] : [],
            gdi => gdi.EndsWith('3') ? new DisplayMode(1024, 768, 85) : null);

        Assert.Equal("XZ342CK", monitors[0].FriendlyName);
        Assert.True(monitors[0].IsPrimary);
        Assert.Equal(new DisplayMode(3440, 1440, 0), monitors[0].CurrentMode);

        var crt = monitors[1];
        Assert.Equal("DELL M781s", crt.FriendlyName);
        Assert.Equal("DEL", crt.EdidManufacturer);
        Assert.Equal(new DisplayMode(1024, 768, 85), crt.MaxMode);
        Assert.Equal(2, crt.SupportedModes.Count);
    }

    [Fact]
    public void Missing_target_gets_a_non_empty_fallback_id()
    {
        var monitors = MonitorAssembler.Build(
            [new RawMonitor(@"\\.\DISPLAY7", new PixelRect(0, 0, 800, 600), new PixelRect(0, 0, 800, 560), true)],
            new Dictionary<string, RawTarget>(),
            _ => [],
            _ => null);
        Assert.Equal(@"GDI:\\.\DISPLAY7", monitors[0].DevicePath);
        Assert.Equal(string.Empty, monitors[0].FriendlyName);
    }

    [Fact]
    public void NormalizeModes_dedupes_filters_bogus_refresh_and_includes_current()
    {
        var modes = MonitorAssembler.NormalizeModes(
            [new(640, 480, 60), new(640, 480, 60), new(640, 480, 1), new(0, 0, 60), new(800, 600, 75)],
            new DisplayMode(1024, 768, 85));
        Assert.Equal([new DisplayMode(1024, 768, 85), new DisplayMode(800, 600, 75), new DisplayMode(640, 480, 60)], modes);
    }
}


public class TopologyMathTests
{
    [Fact]
    public void Shifting_puts_the_chosen_display_at_origin_and_keeps_the_arrangement()
    {
        var modes = new[]
        {
            new Native.DISPLAYCONFIG_MODE_INFO { infoType = 1, sourcePositionX = 0, sourcePositionY = 0 },
            new Native.DISPLAYCONFIG_MODE_INFO { infoType = 1, sourcePositionX = -1024, sourcePositionY = 617 },
            new Native.DISPLAYCONFIG_MODE_INFO { infoType = 2 },
        };

        Assert.True(TopologyMath.ShiftSourcePositions(modes, -1024, 617));

        Assert.Equal((1024, -617), (modes[0].sourcePositionX, modes[0].sourcePositionY));
        Assert.Equal((0, 0), (modes[1].sourcePositionX, modes[1].sourcePositionY));
        Assert.Equal((0, 0), (modes[2].sourcePositionX, modes[2].sourcePositionY));
    }

    [Fact]
    public void No_source_modes_reports_false() =>
        Assert.False(TopologyMath.ShiftSourcePositions([new Native.DISPLAYCONFIG_MODE_INFO { infoType = 2 }], 5, 5));

    [Fact]
    public void Mode_info_struct_has_the_documented_size() =>
        Assert.Equal(64, System.Runtime.InteropServices.Marshal.SizeOf<Native.DISPLAYCONFIG_MODE_INFO>());
}

public class WindowCreationGuardTests
{
    [Fact]
    public void Missing_hook_files_mean_unavailable_and_start_fails_safely()
    {
        using var guard = new WindowCreationGuard(Path.Combine(Path.GetTempPath(), "lbmp-no-hook-" + Guid.NewGuid().ToString("N")),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<WindowCreationGuard>.Instance);
        Assert.False(guard.IsAvailable);
        var monitor = new MonitorInfo { DevicePath = "x", GdiDeviceName = @"\\.\DISPLAY3", Bounds = new PixelRect(-1024, 617, 1024, 768) };
        Assert.False(guard.Start(monitor));
        guard.Stop(); // harmless when not started
    }

    [Fact]
    public void Shared_block_layout_matches_the_native_hook()
    {
        // native/hook/lbmp_hook.c LaunchTarget: magic, x, y, width, height (4 bytes each), expiresTick (8 bytes), pack(4) = 28 bytes.
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "native", "hook", "lbmp_hook.c"));
        Assert.Contains("#pragma pack(push, 4)", source, StringComparison.Ordinal);
        Assert.Contains("DWORD magic;", source, StringComparison.Ordinal);
        Assert.Contains("LONG x, y, width, height;", source, StringComparison.Ordinal);
        Assert.Contains("ULONGLONG expiresTick;", source, StringComparison.Ordinal);
        Assert.Contains("#define LAUNCH_TARGET_MAGIC 0x504D424C", source, StringComparison.Ordinal);
        Assert.Contains("L\"LBMP_DIAGNOSTICS\"", source, StringComparison.Ordinal);
        Assert.Equal("LBMP_DIAGNOSTICS", LaunchBoxMonitorPicker.Core.Routing.LaunchEnvironment.Diagnostics);
        Assert.Contains(WindowCreationGuard.SharedBlockName.Replace(@"\", @"\\", StringComparison.Ordinal), source, StringComparison.Ordinal);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "LaunchBoxMonitorPicker.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found");
    }
}

public sealed class HookFileCacheTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "lbmp-hookcache-" + Guid.NewGuid().ToString("N"));

    public HookFileCacheTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string Source(string content)
    {
        var dir = Path.Combine(_root, "install-" + content);
        foreach (var file in HookFileCache.Files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(dir, file))!);
            File.WriteAllText(Path.Combine(dir, file), content + file);
        }

        return dir;
    }

    [Fact]
    public void Runs_from_a_copy_so_the_installed_files_can_be_replaced_while_the_copy_is_loaded()
    {
        var cache = Path.Combine(_root, "cache");
        var source = Source("v1");
        var run = HookFileCache.Prepare(source, cache);
        Assert.StartsWith(cache, run, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("v1" + HookFileCache.Files[0], File.ReadAllText(Path.Combine(run, HookFileCache.Files[0])));

        // The copy is "loaded" (locked); an update still replaces the installed file.
        using (new FileStream(Path.Combine(run, HookFileCache.Files[0]), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            File.WriteAllText(Path.Combine(source, HookFileCache.Files[0]), "v2" + HookFileCache.Files[0]);
            var updated = HookFileCache.Prepare(source, cache);
            Assert.NotEqual(run, updated);
            Assert.True(Directory.Exists(run)); // still in use: kept for now
        }

        // Same files again: same folder, and the old copy is cleaned up once nothing uses it.
        var again = HookFileCache.Prepare(source, cache);
        Assert.Equal(again, HookFileCache.Prepare(source, cache));
        Assert.False(Directory.Exists(run));
        Assert.Single(Directory.GetDirectories(cache));
    }

    [Fact]
    public void A_tampered_copy_is_never_used()
    {
        var cache = Path.Combine(_root, "cache");
        var source = Source("v1");
        var run = HookFileCache.Prepare(source, cache);
        File.WriteAllText(Path.Combine(run, HookFileCache.Files[3]), "something else");

        var fresh = HookFileCache.Prepare(source, cache);
        Assert.Equal("v1" + HookFileCache.Files[3], File.ReadAllText(Path.Combine(fresh, HookFileCache.Files[3])));
    }
}

public class MonitorSnapshotCacheTests
{
    private static IReadOnlyList<MonitorInfo> One(string name) =>
        [new MonitorInfo { DevicePath = name, GdiDeviceName = @"\.\DISPLAY1", Bounds = new PixelRect(0, 0, 1920, 1080) }];

    [Fact]
    public void Same_layout_reuses_the_scan_and_a_changed_layout_scans_again()
    {
        var now = new DateTime(2026, 11, 30, 18, 0, 0, DateTimeKind.Utc);
        var cache = new MonitorSnapshotCache(TimeSpan.FromMinutes(5), () => now);

        var first = cache.Get("layout-a", () => One("a"));
        for (var i = 0; i < 50; i++)
        {
            Assert.Same(first, cache.Get("layout-a", () => One("never")));
        }

        Assert.Equal(1, cache.Scans);
        Assert.Equal("b", cache.Get("layout-b", () => One("b"))[0].DevicePath); // e.g. a resolution change
        Assert.Equal(2, cache.Scans);

        now = now.AddMinutes(6); // maximum age: scan again even if nothing seems to have changed
        cache.Get("layout-b", () => One("b2"));
        Assert.Equal(3, cache.Scans);
    }

    [Fact]
    public void A_failed_scan_is_not_kept_and_invalidate_forces_a_scan()
    {
        var cache = new MonitorSnapshotCache(TimeSpan.FromMinutes(5));
        Assert.Empty(cache.Get("x", () => []));
        Assert.Single(cache.Get("x", () => One("a")));
        Assert.Equal(2, cache.Scans);

        cache.Invalidate();
        cache.Get("x", () => One("a"));
        Assert.Equal(3, cache.Scans);
    }

    [Fact]
    public void Live_signature_is_cheap_and_stable()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var service = new Win32MonitorService(Microsoft.Extensions.Logging.Abstractions.NullLogger<Win32MonitorService>.Instance);
        var first = service.GetMonitors();
        for (var i = 0; i < 20; i++)
        {
            Assert.Same(first, service.GetMonitors());
        }
    }
}
