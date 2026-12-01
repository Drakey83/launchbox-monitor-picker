using System.Runtime.Loader;
using LaunchBoxMonitorPicker.LaunchBoxPlugin.Loader;
using Unbroken.LaunchBox.Plugins;
using Unbroken.LaunchBox.Plugins.Data;

namespace LaunchBoxMonitorPicker.LaunchBoxPlugin.Tests;

/// <summary>
/// Stands in for the real runtime: the loader tests load a copy of this test assembly the way the
/// loader loads LaunchBoxMonitorPicker.PluginRuntime.dll. It reports which load context handled each
/// call through the objects LaunchBox passes in (a fake game's title).
/// </summary>
public sealed class FakeRuntime : IGameLaunchingPlugin, ISystemEventsPlugin
{
    private static string Context => AssemblyLoadContext.GetLoadContext(typeof(FakeRuntime).Assembly)?.Name ?? "?";

    public void OnBeforeGameLaunching(IGame game, IAdditionalApplication app, IEmulator emulator) => game.Title = "before@" + Context;

    public void OnAfterGameLaunched(IGame game, IAdditionalApplication app, IEmulator emulator) => game.Title = "after@" + Context;

    public void OnGameExited() => Environment.SetEnvironmentVariable("LBMP_LOADER_TEST_EXITED", Context);

    public void OnEventRaised(string eventType) => Environment.SetEnvironmentVariable("LBMP_LOADER_TEST_EVENT", eventType + "@" + Context);
}

public sealed class LoaderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "lbmp-loader-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _log = [];

    public LoaderTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private sealed class Game : IGame
    {
        public string Id => "g";

        public string Title { get; set; } = "untouched";

        public string Platform { get; set; } = "MS-DOS";

        public string ApplicationPath { get; set; } = string.Empty;
    }

    private string RuntimePath => Path.Combine(_dir, "runtime.dll");

    private static byte[] FakeRuntimeBytes => File.ReadAllBytes(typeof(FakeRuntime).Assembly.Location);

    /// <summary>Writes the runtime file with a distinct timestamp, as an update would.</summary>
    private void WriteRuntime(byte[] bytes, int minutesFromNow)
    {
        File.WriteAllBytes(RuntimePath, bytes);
        File.SetLastWriteTimeUtc(RuntimePath, DateTime.UtcNow.AddMinutes(minutesFromNow));
    }

    private RuntimeHost Host(Func<string?>? locate = null) =>
        new(locate ?? (() => RuntimePath), _log.Add, typeof(FakeRuntime).FullName!);

    private static string Before(MonitorPickerPluginLoader loader)
    {
        var game = new Game();
        loader.OnBeforeGameLaunching(game, null!, null!);
        return game.Title;
    }

    private static string After(MonitorPickerPluginLoader loader)
    {
        var game = new Game();
        loader.OnAfterGameLaunched(game, null!, null!);
        return game.Title;
    }

    [Fact]
    public void Forwards_every_call_to_the_runtime_in_its_own_context()
    {
        WriteRuntime(FakeRuntimeBytes, 0);
        var loader = new MonitorPickerPluginLoader(Host());

        Assert.Equal("before@LaunchBoxMonitorPicker runtime #1", Before(loader));
        Assert.Equal("after@LaunchBoxMonitorPicker runtime #1", After(loader));
        loader.OnGameExited();
        Assert.Equal("LaunchBoxMonitorPicker runtime #1", Environment.GetEnvironmentVariable("LBMP_LOADER_TEST_EXITED"));
        loader.OnEventRaised("LaunchBoxStartupCompleted");
        Assert.Equal("LaunchBoxStartupCompleted@LaunchBoxMonitorPicker runtime #1", Environment.GetEnvironmentVariable("LBMP_LOADER_TEST_EVENT"));
    }

    [Fact]
    public void Runtime_file_is_not_locked_so_an_update_can_replace_or_delete_it()
    {
        WriteRuntime(FakeRuntimeBytes, 0);
        var loader = new MonitorPickerPluginLoader(Host());
        Before(loader);

        File.WriteAllBytes(RuntimePath, FakeRuntimeBytes);
        File.Delete(RuntimePath);
    }

    [Fact]
    public void Update_is_picked_up_at_the_next_launch_and_never_between_launch_and_exit()
    {
        WriteRuntime(FakeRuntimeBytes, 0);
        var host = Host();
        var loader = new MonitorPickerPluginLoader(host);
        Assert.EndsWith("#1", Before(loader), StringComparison.Ordinal);

        // The app is updated while the game runs: the game's remaining calls stay on the old version.
        WriteRuntime(FakeRuntimeBytes, 5);
        Assert.EndsWith("#1", After(loader), StringComparison.Ordinal);
        loader.OnGameExited();
        loader.OnEventRaised("Whatever");
        Assert.Equal(1, host.Generation);

        // The next launch uses the new version, and keeps using it while nothing changes.
        Assert.EndsWith("#2", Before(loader), StringComparison.Ordinal);
        Assert.EndsWith("#2", After(loader), StringComparison.Ordinal);
        Assert.EndsWith("#2", Before(loader), StringComparison.Ordinal);
        Assert.Equal(2, host.Generation);
        Assert.Contains(_log, l => l.Contains("updated", StringComparison.Ordinal));
    }

    [Fact]
    public void A_broken_or_half_written_update_keeps_the_running_version()
    {
        WriteRuntime(FakeRuntimeBytes, 0);
        var loader = new MonitorPickerPluginLoader(Host());
        Assert.EndsWith("#1", Before(loader), StringComparison.Ordinal);

        WriteRuntime(FakeRuntimeBytes.AsSpan(0, 1000).ToArray(), 5);
        Assert.EndsWith("#1", Before(loader), StringComparison.Ordinal);
        Assert.Contains(_log, l => l.Contains("Could not load", StringComparison.Ordinal));

        WriteRuntime(FakeRuntimeBytes, 10);
        Assert.EndsWith("#3", Before(loader), StringComparison.Ordinal);
    }

    [Fact]
    public void Without_the_app_every_call_is_a_harmless_no_op_until_it_is_installed()
    {
        var installed = false;
        var loader = new MonitorPickerPluginLoader(Host(() => installed ? RuntimePath : null));

        Assert.Equal("untouched", Before(loader));
        Assert.Equal("untouched", After(loader));
        loader.OnGameExited();
        loader.OnEventRaised("LaunchBoxStartupCompleted");

        WriteRuntime(FakeRuntimeBytes, 0);
        installed = true;
        Assert.EndsWith("#1", Before(loader), StringComparison.Ordinal);
    }

    [Fact]
    public void Wrong_runtime_type_is_logged_not_thrown()
    {
        WriteRuntime(FakeRuntimeBytes, 0);
        var loader = new MonitorPickerPluginLoader(new RuntimeHost(() => RuntimePath, _log.Add, "No.Such.Type"));
        Assert.Equal("untouched", Before(loader));
        Assert.NotEmpty(_log);
    }

    [Fact]
    public void Real_runtime_file_name_and_type_match_the_runtime_project()
    {
        var runtime = typeof(MonitorPickerPlugin).Assembly;
        Assert.Equal(RuntimeHost.RuntimeFileName, runtime.GetName().Name + ".dll");
        Assert.Equal(RuntimeHost.RuntimeTypeName, typeof(MonitorPickerPlugin).FullName);
        Assert.NotNull(typeof(MonitorPickerPlugin).GetConstructor(Type.EmptyTypes));
    }

    [Fact]
    public void Loader_is_what_launchbox_loads_and_never_changes_between_releases()
    {
        var loader = typeof(MonitorPickerPluginLoader).Assembly;
        Assert.Equal("LaunchBoxMonitorPicker.LaunchBoxPlugin", loader.GetName().Name);
        // Bumped only when the loader itself changes; 1.1.0 = .NET Core 3.1 build replacing the .NET 8 one.
        Assert.Equal(new Version(1, 1, 0, 0), loader.GetName().Version);
        Assert.True(typeof(MonitorPickerPluginLoader).IsPublic);
        Assert.NotNull(typeof(MonitorPickerPluginLoader).GetConstructor(Type.EmptyTypes));
        Assert.True(typeof(IGameLaunchingPlugin).IsAssignableFrom(typeof(MonitorPickerPluginLoader)));
        Assert.True(typeof(ISystemEventsPlugin).IsAssignableFrom(typeof(MonitorPickerPluginLoader)));

        var references = loader.GetReferencedAssemblies().Select(a => a.Name!).ToList();
        Assert.All(references, name => Assert.True(
            name.StartsWith("System", StringComparison.Ordinal) || name.StartsWith("Microsoft.Win32.", StringComparison.Ordinal) ||
            name == "Unbroken.LaunchBox.Plugins" || name == "netstandard",
            $"Unexpected dependency loaded into LaunchBox: {name}"));
    }
}
