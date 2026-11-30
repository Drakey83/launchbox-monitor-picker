using LaunchBoxMonitorPicker.Core.Frontend;
using LaunchBoxMonitorPicker.Core.Geometry;
using LaunchBoxMonitorPicker.Core.Monitors;
using LaunchBoxMonitorPicker.Core.Platform;
using LaunchBoxMonitorPicker.Core.Settings;
using LaunchBoxMonitorPicker.Core.Tests.Fakes;
using LaunchBoxMonitorPicker.Core.Updates;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace LaunchBoxMonitorPicker.Core.Tests;

public sealed class LaunchBoxLocatorTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private sealed class ListSource(params string[] items) : ILaunchBoxCandidateSource
    {
        public string Name => "test";

        public IEnumerable<string> GetCandidates() => items;
    }

    private sealed class ThrowingSource : ILaunchBoxCandidateSource
    {
        public string Name => "throws";

        public IEnumerable<string> GetCandidates() => throw new UnauthorizedAccessException();
    }

    [Fact]
    public void Resolves_folder_exe_and_core_subfolder_to_the_same_install()
    {
        _dir.CreateFile(@"LB\LaunchBox.exe");
        _dir.CreateFile(@"LB\Core\LaunchBox.exe");
        var expected = _dir.Combine("LB");

        Assert.Equal(expected, LaunchBoxLocator.TryResolve(expected)!.Directory);
        Assert.Equal(expected, LaunchBoxLocator.TryResolve(_dir.Combine("LB", "LaunchBox.exe"))!.Directory);
        Assert.Equal(expected, LaunchBoxLocator.TryResolve(_dir.Combine("LB", "Core"))!.Directory);
        Assert.Equal(expected, LaunchBoxLocator.TryResolve("\"" + expected + "\\\"")!.Directory);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(@"Z:\definitely\not\here")]
    [InlineData("<>|")]
    public void Invalid_candidates_resolve_to_null(string? candidate) => Assert.Null(LaunchBoxLocator.TryResolve(candidate));

    [Fact]
    public void Discover_deduplicates_and_survives_failing_sources()
    {
        _dir.CreateFile(@"A\LaunchBox.exe");
        _dir.CreateFile(@"B\LaunchBox.exe");
        var locator = new LaunchBoxLocator(
        [
            new ThrowingSource(),
            new ListSource(_dir.Combine("A"), _dir.Combine("A", "LaunchBox.exe"), _dir.Combine("nope")),
            new ListSource(_dir.Combine("B")),
        ]);

        var installs = locator.Discover();

        Assert.Equal(2, installs.Count);
        Assert.Equal("A", installs[0].DisplayName);
    }

    [Fact]
    public void Common_paths_source_finds_every_exo_collection()
    {
        foreach (var collection in new[] { "eXoDOS", "eXoWin3x", "eXoWin9x", "eXoScummVM" })
        {
            _dir.CreateFile($@"eXoDOS\{collection}\LaunchBox.exe");
        }

        _dir.CreateFile(@"LaunchBox\LaunchBox.exe");
        var source = new CommonPathsCandidateSource([_dir.Path], userProfile: string.Empty);

        var installs = new LaunchBoxLocator([source]).Discover();

        Assert.Equal(5, installs.Count);
        Assert.Contains(installs, i => i.DisplayName == "eXoWin9x");
    }

    [Fact]
    public void Install_paths_are_derived_from_directory()
    {
        var install = new LaunchBoxInstall(@"E:\eXoDOS\eXoDOS");
        Assert.Equal(@"E:\eXoDOS\eXoDOS\LaunchBox.exe", install.LaunchBoxExe);
        Assert.Equal(@"E:\eXoDOS\eXoDOS\Plugins", install.PluginsDirectory);
        Assert.Equal("eXoDOS", install.DisplayName);
        Assert.Contains("eXoDOS", install.ToString(), StringComparison.Ordinal);
    }
}

public sealed class PluginInstallerTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private (PluginInstaller Installer, LaunchBoxInstall Install) Setup(bool withSource = true)
    {
        if (withSource)
        {
            _dir.CreateFile(@"app\plugin\" + PluginInstaller.PluginFileName, "v1");
        }

        _dir.CreateFile(@"lb\LaunchBox.exe");
        return (new PluginInstaller(_dir.Combine("app", "plugin"), NullLogger<PluginInstaller>.Instance), new LaunchBoxInstall(_dir.Combine("lb")));
    }

    [Fact]
    public void Install_copies_into_plugins_subfolder_and_is_idempotent()
    {
        var (installer, install) = Setup();
        Assert.False(installer.IsInstalled(install));

        Assert.Equal(PluginInstallResult.Installed, installer.Install(install));
        Assert.True(installer.IsInstalled(install));
        Assert.True(installer.IsUpToDate(install));
        Assert.Equal(PluginInstallResult.AlreadyUpToDate, installer.Install(install));
        Assert.True(File.Exists(_dir.Combine("lb", "Plugins", "LaunchBoxMonitorPicker", PluginInstaller.PluginFileName)));
    }

    [Fact]
    public void Changed_source_is_reinstalled()
    {
        var (installer, install) = Setup();
        installer.Install(install);
        File.WriteAllText(installer.SourcePluginPath, "v2");
        Assert.False(installer.IsUpToDate(install));
        Assert.Equal(PluginInstallResult.Installed, installer.Install(install));
    }

    [Fact]
    public void Assemblies_are_compared_by_name_and_version_not_bytes()
    {
        var (installer, install) = Setup();
        var assembly = File.ReadAllBytes(typeof(PluginInstaller).Assembly.Location);
        File.WriteAllBytes(installer.SourcePluginPath, assembly);
        installer.Install(install);

        // Same loader rebuilt elsewhere: same name and version, different bytes. Up to date.
        File.WriteAllBytes(PluginInstaller.InstalledPluginPath(install), [.. assembly, 0]);
        Assert.True(installer.IsUpToDate(install));

        // A different assembly (an old full plugin carries another version): replaced.
        File.WriteAllBytes(PluginInstaller.InstalledPluginPath(install), File.ReadAllBytes(typeof(PluginInstallerTests).Assembly.Location));
        Assert.False(installer.IsUpToDate(install));
        Assert.Equal(PluginInstallResult.Installed, installer.Install(install));
        Assert.True(installer.IsUpToDate(install));
    }

    [Fact]
    public void Missing_source_is_reported()
    {
        var (installer, install) = Setup(withSource: false);
        Assert.Equal(PluginInstallResult.SourceMissing, installer.Install(install));
    }

    [Fact]
    public void Locked_plugin_reports_in_use()
    {
        var (installer, install) = Setup();
        installer.Install(install);
        File.WriteAllText(installer.SourcePluginPath, "v2");
        using (File.Open(PluginInstaller.InstalledPluginPath(install), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Equal(PluginInstallResult.InUse, installer.Install(install));
        }
    }

    [Fact]
    public void Uninstall_removes_the_plugin_folder()
    {
        var (installer, install) = Setup();
        installer.Install(install);
        installer.Uninstall(install);
        Assert.False(installer.IsInstalled(install));
        Assert.Equal(PluginInstallResult.Installed, installer.Uninstall(install));
    }
}

public sealed class FrontendTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 11, 29, 20, 0, 0, TimeSpan.Zero);

    private readonly TempDir _dir = new();
    private readonly FakeTimeProvider _time = new(Start);
    private readonly FakeMonitorService _monitors = new() { Monitors = TestMonitors.FiveMonitorSetup() };
    private readonly FakeProcessService _processes = new();
    private readonly FakeWindowService _windows = new();
    private readonly LaunchBoxInstall _install;

    public FrontendTests()
    {
        _dir.CreateFile(@"LB\LaunchBox.exe");
        _dir.CreateFile(@"LB\BigBox.exe");
        _install = new LaunchBoxInstall(_dir.Combine("LB"));
    }

    public void Dispose() => _dir.Dispose();

    private MonitorInfo Cintiq => _monitors.Monitors[1];

    private void LaunchBoxRunning(PixelRect bounds, bool maximized = false, string exe = "LaunchBox.exe")
    {
        _processes.Add(500, 1, Path.Combine(_install.Directory, "Core", exe), Start);
        _windows.Add(new WindowInfo { Handle = 0x50, ProcessId = 500, ClassName = "HwndWrapper", Title = "LaunchBox", Bounds = bounds, IsVisible = true, IsMaximized = maximized });
    }

    private FrontendPlacer Placer(MonitorInfo target) =>
        new(_install, target, _windows, _processes, _monitors, _time, NullLogger.Instance, TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(300));

    private void Run(FrontendPlacer placer)
    {
        for (var i = 0; i < 200 && !placer.IsFinished; i++)
        {
            placer.Tick();
            _time.Advance(TimeSpan.FromMilliseconds(100));
        }
    }

    [Fact]
    public void Moves_launchbox_window_onto_frontend_monitor()
    {
        LaunchBoxRunning(new PixelRect(100, 100, 1280, 800));
        var placer = Placer(Cintiq);
        Run(placer);
        Assert.Equal(FrontendPlacementState.Done, placer.State);
        var b = _windows.Get(0x50).Bounds;
        Assert.True(Cintiq.Bounds.Contains(b.Center.X, b.Center.Y));
    }

    [Fact]
    public void Maximized_launchbox_is_restored_moved_and_maximized_again()
    {
        LaunchBoxRunning(new PixelRect(0, 0, 3440, 1400), maximized: true);
        var placer = Placer(Cintiq);
        Run(placer);
        Assert.Equal(FrontendPlacementState.Done, placer.State);
        Assert.Contains("ShowNormal 80", _windows.Calls);
        Assert.Equal("Maximize 80", _windows.Calls[^1]);
    }

    [Fact]
    public void Big_box_filling_a_monitor_is_moved_to_fill_the_target()
    {
        LaunchBoxRunning(_monitors.Monitors[0].Bounds, exe: "BigBox.exe");
        var placer = Placer(Cintiq);
        Run(placer);
        Assert.Equal(Cintiq.Bounds, _windows.Get(0x50).Bounds);
    }

    [Fact]
    public void Already_on_frontend_monitor_means_no_move()
    {
        LaunchBoxRunning(new PixelRect(3500, 100, 1280, 800));
        var placer = Placer(Cintiq);
        Run(placer);
        Assert.Equal(FrontendPlacementState.Done, placer.State);
        Assert.Empty(_windows.Calls);
    }

    [Fact]
    public void Ignores_launchbox_from_another_install_and_small_splash_windows()
    {
        _processes.Add(600, 1, @"Z:\OtherLB\Core\LaunchBox.exe", Start);
        _windows.Add(new WindowInfo { Handle = 0x60, ProcessId = 600, ClassName = "HwndWrapper", Bounds = new PixelRect(0, 0, 1280, 800), IsVisible = true });
        _processes.Add(500, 1, Path.Combine(_install.Directory, "Core", "LaunchBox.exe"), Start);
        _windows.Add(new WindowInfo { Handle = 0x51, ProcessId = 500, ClassName = "HwndWrapper", Bounds = new PixelRect(0, 0, 400, 250), IsVisible = true });

        var placer = Placer(Cintiq);
        Run(placer);

        Assert.Equal(FrontendPlacementState.GaveUp, placer.State);
        Assert.Empty(_windows.Calls);
    }

    [Fact]
    public void Stuck_window_gives_up_after_three_attempts()
    {
        _windows.MovesTakeEffect = false;
        LaunchBoxRunning(new PixelRect(100, 100, 1280, 800));
        var placer = Placer(Cintiq);
        Run(placer);
        Assert.Equal(FrontendPlacementState.GaveUp, placer.State);
        Assert.Equal(3, _windows.Calls.Count(c => c.StartsWith("SetBounds", StringComparison.Ordinal)));
    }

    [Fact]
    public void Missing_target_monitor_gives_up()
    {
        LaunchBoxRunning(new PixelRect(100, 100, 1280, 800));
        var placer = Placer(TestMonitors.Make("ZZZ9999", 0, 0, 800, 600));
        Run(placer);
        Assert.Equal(FrontendPlacementState.GaveUp, placer.State);
    }

    /// <summary>
    /// Advances the fake clock until the launcher finishes. Real time passes between steps so the
    /// launcher's continuations run before the clock moves on (a tight loop outran them on slow CI).
    /// </summary>
    private async Task<T> DriveAsync<T>(Task<T> task)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (!task.IsCompleted && DateTime.UtcNow < deadline)
        {
            _time.Advance(TimeSpan.FromMilliseconds(250));
            await Task.Delay(10);
        }

        return await task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Launcher_starts_launchbox_when_not_running_and_places_it()
    {
        var launcher = new FakeProcessLauncher
        {
            OnStart = _ =>
            {
                LaunchBoxRunning(new PixelRect(100, 100, 1280, 800));
                return 500;
            },
        };
        var frontend = new FrontendLauncher(launcher, _windows, _processes, _monitors, new FakeNotifications(), _time, NullLogger<FrontendLauncher>.Instance);
        var settings = new AppSettings { LaunchBoxPath = _install.LaunchBoxExe, FrontendMonitor = MonitorRef.From(Cintiq) };

        var task = frontend.LaunchAsync(settings);
        Assert.Equal(FrontendLaunchResult.Placed, await DriveAsync(task));
        Assert.Equal([_install.LaunchBoxExe], launcher.Started);
    }

    [Fact]
    public async Task Launcher_uses_big_box_when_configured()
    {
        var launcher = new FakeProcessLauncher { OnStart = _ => null };
        var notes = new FakeNotifications();
        var frontend = new FrontendLauncher(launcher, _windows, _processes, _monitors, notes, _time, NullLogger<FrontendLauncher>.Instance);
        var result = await frontend.LaunchAsync(new AppSettings { LaunchBoxPath = _install.Directory, UseBigBox = true });
        Assert.Equal(FrontendLaunchResult.StartFailed, result);
        Assert.Equal([_install.BigBoxExe], launcher.Started);
        Assert.Single(notes.Shown);
    }

    [Fact]
    public async Task Launcher_reports_missing_launchbox()
    {
        var notes = new FakeNotifications();
        var frontend = new FrontendLauncher(new FakeProcessLauncher(), _windows, _processes, _monitors, notes, _time, NullLogger<FrontendLauncher>.Instance);
        Assert.Equal(FrontendLaunchResult.NotConfigured, await frontend.LaunchAsync(new AppSettings()));
        Assert.Single(notes.Shown);
    }

    [Fact]
    public async Task Launchbox_opened_directly_is_moved_without_starting_anything()
    {
        LaunchBoxRunning(new PixelRect(100, 100, 1280, 800));
        var launcher = new FakeProcessLauncher();
        var frontend = new FrontendLauncher(launcher, _windows, _processes, _monitors, new FakeNotifications(), _time, NullLogger<FrontendLauncher>.Instance);

        // Settings point at a different LaunchBox: the one that started us is the one placed.
        var task = frontend.PlaceRunningAsync(_install.Directory, new AppSettings { LaunchBoxPath = @"Z:\Other\LaunchBox.exe", FrontendMonitor = MonitorRef.From(Cintiq) });
        Assert.Equal(FrontendLaunchResult.Placed, await DriveAsync(task));
        Assert.Empty(launcher.Started);
        var b = _windows.Get(0x50).Bounds;
        Assert.True(Cintiq.Bounds.Contains(b.Center.X, b.Center.Y));
    }

    [Fact]
    public async Task Placing_an_unknown_folder_reports_not_configured()
    {
        var frontend = new FrontendLauncher(new FakeProcessLauncher(), _windows, _processes, _monitors, new FakeNotifications(), _time, NullLogger<FrontendLauncher>.Instance);
        Assert.Equal(FrontendLaunchResult.NotConfigured, await frontend.PlaceRunningAsync(@"Z:\nowhere", new AppSettings()));
    }

    [Fact]
    public async Task Launcher_does_not_start_a_second_copy()
    {
        LaunchBoxRunning(new PixelRect(3500, 100, 1280, 800));
        var launcher = new FakeProcessLauncher();
        var frontend = new FrontendLauncher(launcher, _windows, _processes, _monitors, new FakeNotifications(), _time, NullLogger<FrontendLauncher>.Instance);
        var task = frontend.LaunchAsync(new AppSettings { LaunchBoxPath = _install.Directory, FrontendMonitor = MonitorRef.From(Cintiq) });
        Assert.Equal(FrontendLaunchResult.Placed, await DriveAsync(task));
        Assert.Empty(launcher.Started);
    }
}

public sealed class LaunchBoxPlatformsTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Reads_names_from_platforms_xml_and_platform_files()
    {
        _dir.CreateFile(@"LB\LaunchBox.exe");
        _dir.CreateFile(@"LB\Data\Platforms.xml", "<LaunchBox><Platform><Name>MS-DOS</Name></Platform><Platform><Name>Windows 3x</Name></Platform></LaunchBox>");
        _dir.CreateFile(@"LB\Data\Platforms\ScummVM.xml", "<LaunchBox />");
        _dir.CreateFile(@"LB\Data\Platforms\MS-DOS.xml", "<LaunchBox />");

        var names = LaunchBoxPlatforms.Read(new LaunchBoxInstall(_dir.Combine("LB")));

        Assert.Equal(["MS-DOS", "ScummVM", "Windows 3x"], names);
    }

    [Fact]
    public void Corrupt_or_missing_data_yields_what_can_be_read()
    {
        _dir.CreateFile(@"LB\Data\Platforms.xml", "<not xml");
        Assert.Empty(LaunchBoxPlatforms.Read(new LaunchBoxInstall(_dir.Combine("LB"))));
        Assert.Empty(LaunchBoxPlatforms.Read(new LaunchBoxInstall(_dir.Combine("missing"))));
    }
}

public class RecentGamesTests
{
    [Fact]
    public void Recent_games_are_deduplicated_newest_first_and_capped()
    {
        var settings = new AppSettings();
        for (var i = 0; i < 40; i++)
        {
            settings = settings.WithRecentGame(new RecentGame { GameId = $"g{i}", Title = $"Game {i}" });
        }

        settings = settings.WithRecentGame(new RecentGame { GameId = "G5", Title = "Again" });

        Assert.Equal(AppSettings.MaxRecentGames, settings.RecentGames.Count);
        Assert.Equal("Again", settings.RecentGames[0].Title);
        Assert.Single(settings.RecentGames, g => g.GameId.Equals("g5", StringComparison.OrdinalIgnoreCase));
        Assert.Same(settings, settings.WithRecentGame(new RecentGame()));
    }
}

public sealed class PluginRefresherTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeProcessService _processes = new();

    public void Dispose() => _dir.Dispose();

    private (PluginRefresher Refresher, PluginInstaller Installer, LaunchBoxInstall Running, LaunchBoxInstall Idle, LaunchBoxInstall Without) Setup()
    {
        _dir.CreateFile(@"app\plugin\" + PluginInstaller.PluginFileName, "v1");
        foreach (var name in new[] { "running", "idle", "without" })
        {
            _dir.CreateFile($@"{name}\LaunchBox.exe");
        }

        var installer = new PluginInstaller(_dir.Combine("app", "plugin"), NullLogger<PluginInstaller>.Instance);
        var running = new LaunchBoxInstall(_dir.Combine("running"));
        var idle = new LaunchBoxInstall(_dir.Combine("idle"));
        var without = new LaunchBoxInstall(_dir.Combine("without"));
        installer.Install(running);
        installer.Install(idle);
        File.WriteAllText(installer.SourcePluginPath, "v2"); // the app was updated
        _processes.Add(700, 1, Path.Combine(running.Directory, "Core", "LaunchBox.exe"), DateTimeOffset.UtcNow);

        var refresher = new PluginRefresher(() => [running, idle, without], installer, _processes, NullLogger<PluginRefresher>.Instance);
        return (refresher, installer, running, idle, without);
    }

    [Fact]
    public void Updates_only_installs_that_have_the_plugin_and_are_closed()
    {
        var (refresher, installer, running, idle, without) = Setup();

        Assert.Equal(1, refresher.RefreshIdleInstalls());

        Assert.True(installer.IsUpToDate(idle));
        Assert.False(installer.IsUpToDate(running)); // LaunchBox is open: waits
        Assert.False(installer.IsInstalled(without)); // never installs where the user did not
    }

    [Fact]
    public void Running_install_is_updated_after_launchbox_closes()
    {
        var (refresher, installer, running, _, _) = Setup();
        refresher.RefreshIdleInstalls();

        _processes.Kill(700);
        Assert.Equal(1, refresher.RefreshIdleInstalls());
        Assert.True(installer.IsUpToDate(running));
        Assert.Equal(0, refresher.RefreshIdleInstalls());
    }
}

public sealed class ExoDisplayModeTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Reads_and_switches_exo_fullscreen_choice_like_exo_setup()
    {
        _dir.CreateFile(@"eXoDOS\LaunchBox.exe");
        _dir.CreateFile(@"eXoDOS\eXo\util\FULL.SEL", "ECHO is off.\r\n");
        var install = new LaunchBoxInstall(_dir.Combine("eXoDOS"));
        Assert.Equal(ExoDosBoxMode.Fullscreen, ExoDisplayMode.Get(install));

        Assert.True(ExoDisplayMode.Set(install, ExoDosBoxMode.Windowed));
        Assert.Equal(ExoDosBoxMode.Windowed, ExoDisplayMode.Get(install));
        Assert.False(File.Exists(_dir.Combine("eXoDOS", "eXo", "util", "FULL.SEL")));
        Assert.Equal("ECHO is off.\r\n", File.ReadAllText(_dir.Combine("eXoDOS", "eXo", "util", "WIN.SEL")));

        Assert.True(ExoDisplayMode.Set(install, ExoDosBoxMode.Fullscreen));
        Assert.Equal(ExoDosBoxMode.Fullscreen, ExoDisplayMode.Get(install));
        Assert.False(File.Exists(_dir.Combine("eXoDOS", "eXo", "util", "WIN.SEL")));
    }

    [Fact]
    public void Non_exo_installs_are_left_alone()
    {
        _dir.CreateFile(@"LB\LaunchBox.exe");
        var install = new LaunchBoxInstall(_dir.Combine("LB"));
        Assert.Equal(ExoDosBoxMode.NotApplicable, ExoDisplayMode.Get(install));
        Assert.False(ExoDisplayMode.Set(install, ExoDosBoxMode.Windowed));
        Assert.False(Directory.Exists(_dir.Combine("LB", "eXo")));
    }
}

public sealed class PendingUpdateTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Failed_update_is_reported_once_and_success_is_recognised()
    {
        var file = _dir.Combine("pending-update.txt");
        Assert.Equal(PendingUpdateOutcome.None, PendingUpdate.Check(file, SemanticVersion.TryParse("0.4.2")).Outcome);

        PendingUpdate.Record(file, SemanticVersion.TryParse("0.4.4")!);
        var (outcome, expected) = PendingUpdate.Check(file, SemanticVersion.TryParse("0.4.2"));
        Assert.Equal(PendingUpdateOutcome.Failed, outcome);
        Assert.Equal("0.4.4", expected!.ToString());
        Assert.Equal(PendingUpdateOutcome.None, PendingUpdate.Check(file, SemanticVersion.TryParse("0.4.2")).Outcome);

        PendingUpdate.Record(file, SemanticVersion.TryParse("0.4.4")!);
        Assert.Equal(PendingUpdateOutcome.Installed, PendingUpdate.Check(file, SemanticVersion.TryParse("0.4.4")).Outcome);
    }
}
