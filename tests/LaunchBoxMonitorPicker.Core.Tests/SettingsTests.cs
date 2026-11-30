using LaunchBoxMonitorPicker.Core.Monitors;
using LaunchBoxMonitorPicker.Core.Settings;
using LaunchBoxMonitorPicker.Core.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace LaunchBoxMonitorPicker.Core.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private JsonSettingsStore Store() => new(_dir.Combine("sub", "settings.json"), NullLogger<JsonSettingsStore>.Instance);

    [Fact]
    public void Missing_file_returns_defaults()
    {
        var settings = Store().Load();
        Assert.False(settings.SetupCompleted);
        Assert.Null(settings.GameMonitor);
        Assert.False(settings.StartWithWindows);
        Assert.Equal(WindowPresentation.Fullscreen, settings.DefaultPresentation);
        Assert.Empty(settings.MonitorModes);
    }

    [Fact]
    public void Save_then_load_round_trips_everything()
    {
        var store = Store();
        var crt = MonitorRef.From(TestMonitors.FiveMonitorSetup()[2]);
        var original = new AppSettings
        {
            SetupCompleted = true,
            GameMonitor = crt,
            FrontendMonitor = new MonitorRef { DevicePath = "front" },
            LaunchBoxPath = @"E:\eXoDOS\eXoDOS\LaunchBox.exe",
            StartWithWindows = true,
            DebugLogging = true,
            UseBigBox = true,
            DefaultPresentation = WindowPresentation.Windowed,
            WindowSearchTimeoutSeconds = 99,
            MonitorModes = [new MonitorModeSetting { Monitor = crt, Enabled = true, Width = 640, Height = 480, RefreshHz = 60 }],
            PlatformOverrides = [new PlatformOverride { Platform = "Windows 9x", Override = new RoutingOverride { Presentation = WindowPresentation.Windowed } }],
            GameOverrides = [new GameOverride { GameId = "abc", Title = "Doom", Override = new RoutingOverride { Target = MonitorTarget.DoNotMove } }],
            CustomEmulatorProfiles = [new EmulatorProfile { Name = "Mine", ExecutablePatterns = ["mine.exe"], Fullscreen = FullscreenMethod.MoveOnly }],
        };

        store.Save(original);
        var loaded = store.Load();

        Assert.True(loaded.SetupCompleted);
        Assert.Equal(crt, loaded.GameMonitor);
        Assert.Equal("front", loaded.FrontendMonitor!.DevicePath);
        Assert.Equal(original.LaunchBoxPath, loaded.LaunchBoxPath);
        Assert.True(loaded.StartWithWindows);
        Assert.True(loaded.DebugLogging);
        Assert.True(loaded.UseBigBox);
        Assert.Equal(WindowPresentation.Windowed, loaded.DefaultPresentation);
        Assert.Equal(99, loaded.WindowSearchTimeoutSeconds);
        Assert.Equal(640, Assert.Single(loaded.MonitorModes).Width);
        Assert.Equal("Windows 9x", Assert.Single(loaded.PlatformOverrides).Platform);
        Assert.Equal(MonitorTarget.DoNotMove, Assert.Single(loaded.GameOverrides).Override.Target);
        Assert.Equal(FullscreenMethod.MoveOnly, Assert.Single(loaded.CustomEmulatorProfiles).Fullscreen);
    }

    [Fact]
    public void Enums_are_written_as_strings()
    {
        var store = Store();
        store.Save(new AppSettings { DefaultPresentation = WindowPresentation.Windowed });
        Assert.Contains("\"Windowed\"", File.ReadAllText(store.FilePath), StringComparison.Ordinal);
    }

    [Fact]
    public void Corrupt_file_is_backed_up_and_defaults_used()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));
        var path = _dir.CreateFile("settings.json", "{ this is not json");
        var store = new JsonSettingsStore(path, NullLogger<JsonSettingsStore>.Instance, time);

        var settings = store.Load();

        Assert.False(settings.SetupCompleted);
        Assert.False(File.Exists(path));
        Assert.True(File.Exists(path + ".corrupt-20261129120000"));
    }

    [Fact]
    public void Out_of_range_values_are_clamped_and_nulls_repaired()
    {
        var path = _dir.CreateFile("settings.json", """{ "windowSearchTimeoutSeconds": 0, "gameOverrides": null, "launchBoxPath": null, }""");
        var settings = new JsonSettingsStore(path, NullLogger<JsonSettingsStore>.Instance).Load();
        Assert.Equal(5, settings.WindowSearchTimeoutSeconds);
        Assert.NotNull(settings.GameOverrides);
        Assert.Equal(string.Empty, settings.LaunchBoxPath);
    }

    [Fact]
    public void Save_creates_directory_and_leaves_no_temp_file()
    {
        var store = Store();
        store.Save(new AppSettings());
        Assert.True(File.Exists(store.FilePath));
        Assert.False(File.Exists(store.FilePath + ".tmp"));
    }

    [Fact]
    public void FindEnabledModeSetting_ignores_disabled_and_other_monitors()
    {
        var monitors = TestMonitors.FiveMonitorSetup();
        var crt = monitors[2];
        var settings = new AppSettings
        {
            MonitorModes =
            [
                new MonitorModeSetting { Monitor = MonitorRef.From(monitors[0]), Enabled = true },
                new MonitorModeSetting { Monitor = MonitorRef.From(crt), Enabled = false },
            ],
        };
        Assert.Null(settings.FindEnabledModeSetting(crt));

        var enabled = settings with { MonitorModes = [new MonitorModeSetting { Monitor = MonitorRef.From(crt), Enabled = true }] };
        Assert.NotNull(enabled.FindEnabledModeSetting(crt));
    }

    [Fact]
    public void Custom_profiles_come_before_defaults_and_disabled_ones_are_skipped()
    {
        var settings = new AppSettings
        {
            CustomEmulatorProfiles =
            [
                new EmulatorProfile { Name = "Off", Enabled = false, ExecutablePatterns = ["dosbox.exe"] },
                new EmulatorProfile { Name = "Mine", ExecutablePatterns = ["dosbox.exe"] },
            ],
        };
        var profiles = settings.EffectiveEmulatorProfiles();
        Assert.Equal("Mine", profiles[0].Name);
        Assert.DoesNotContain(profiles, p => p.Name == "Off");
        Assert.Equal(EmulatorProfile.Defaults().Count + 1, profiles.Count);
    }
}

public class WildcardMatcherTests
{
    [Theory]
    [InlineData("dosbox.exe", "dosbox*.exe", true)]
    [InlineData("DOSBox.EXE", "dosbox*.exe", true)]
    [InlineData("dosbox-x_x64_SDL2.exe", "dosbox-x*sdl1*.exe", false)]
    [InlineData("dosbox-x_x64_SDL1.exe", "dosbox-x*sdl1*.exe", true)]
    [InlineData("scummvm.exe", "scumm?m.exe", true)]
    [InlineData("abc", "*", true)]
    [InlineData("", "*", true)]
    [InlineData("abc", "", false)]
    [InlineData("abc", "abcd", false)]
    [InlineData("Qt5152QWindowIcon", "Qt*QWindowIcon", true)]
    public void Matches(string text, string pattern, bool expected) =>
        Assert.Equal(expected, WildcardMatcher.IsMatch(text, pattern));

    [Fact]
    public void Null_text_never_matches() => Assert.False(WildcardMatcher.IsMatch(null, "*"));
}

public class EmulatorProfileTests
{
    private static string ProfileFor(string path) =>
        Tracking.WindowMatcher.FindProfile(path, "SDL_app", EmulatorProfile.Defaults())?.Name ?? "(none)";

    [Theory]
    [InlineData(@"E:\eXoDOS\eXoDOS\eXo\emulators\dosbox\DOSBox.exe", "DOSBox (SDL 1.2 builds)")]
    [InlineData(@"E:\eXoDOS\eXoDOS\eXo\emulators\dosbox\ece4481\dosbox.exe", "DOSBox (SDL 1.2 builds)")]
    [InlineData(@"E:\eXoDOS\eXoDOS\eXo\emulators\dosbox\staging0.81.0a\dosbox.exe", "DOSBox Staging")]
    [InlineData(@"C:\Games\DOSBox Staging\dosbox_staging.exe", "DOSBox Staging")]
    [InlineData(@"E:\eXoDOS\eXoWin9x\eXo\emulators\dosbox\x98\dosbox-x.exe", "DOSBox-X")]
    [InlineData(@"E:\eXo\emulators\dosbox\x\dosbox-x_x64_SDL1.exe", "DOSBox-X (SDL 1.2 builds)")]
    [InlineData(@"E:\eXo\emulators\dosbox\x\dosbox-x_x64_SDL2.exe", "DOSBox-X")]
    [InlineData(@"E:\eXoDOS\eXoScummVM\eXo\emulators\scummvm\scummvm.exe", "ScummVM")]
    [InlineData(@"C:\RetroArch-Win64\retroarch.exe", "RetroArch")]
    [InlineData(@"C:\MAME\mame.exe", "MAME")]
    [InlineData(@"E:\eXoDOS\eXoWin9x\eXo\emulators\86Box98\86Box.exe", "86Box / PCBox")]
    [InlineData(@"E:\eXo\emulators\PCBox\PCBox.exe", "86Box / PCBox")]
    [InlineData(@"E:\eXo\emulators\DREAMM\3.01\dreamm.exe", "DREAMM")]
    [InlineData(@"C:\Windows\notepad.exe", "(none)")]
    [InlineData("", "(none)")]
    public void Default_profiles_recognise_exo_emulators(string path, string expected) =>
        Assert.Equal(expected, ProfileFor(path));

    [Fact]
    public void Window_class_patterns_restrict_matches()
    {
        var profile = new EmulatorProfile { ExecutablePatterns = ["x.exe"], WindowClassPatterns = ["SDL_app"] };
        Assert.True(profile.MatchesWindowClass("SDL_app"));
        Assert.False(profile.MatchesWindowClass("#32770"));
        Assert.True(new EmulatorProfile().MatchesWindowClass("anything"));
    }
}

public sealed class SettingsServiceTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private sealed class FailingStore : ISettingsStore
    {
        public string FilePath => "x";

        public AppSettings Load() => new();

        public void Save(AppSettings settings) => throw new IOException("disk full");
    }

    [Fact]
    public void Update_persists_and_raises_changed()
    {
        var store = new JsonSettingsStore(_dir.Combine("s.json"), NullLogger<JsonSettingsStore>.Instance);
        var service = new SettingsService(store, NullLogger<SettingsService>.Instance);
        (AppSettings Old, AppSettings New)? seen = null;
        service.Changed += (_, e) => seen = e;

        Assert.True(service.Update(s => s with { DebugLogging = true }));

        Assert.True(service.Current.DebugLogging);
        Assert.True(store.Load().DebugLogging);
        Assert.False(seen!.Value.Old.DebugLogging);
        Assert.True(seen.Value.New.DebugLogging);
    }

    [Fact]
    public void Failed_save_keeps_change_in_memory_and_reports_false()
    {
        var service = new SettingsService(new FailingStore(), NullLogger<SettingsService>.Instance);
        Assert.False(service.Update(s => s with { UseBigBox = true }));
        Assert.True(service.Current.UseBigBox);
    }
}
