using System.Reflection;
using System.Runtime.InteropServices;
using LaunchBoxMonitorPicker.Core.Ipc;
using Unbroken.LaunchBox.Plugins.Data;
using Xunit.Abstractions;

namespace LaunchBoxMonitorPicker.LaunchBoxPlugin.Tests;

public class PluginTests
{
    private sealed class FakeGame : IGame
    {
        public string Id { get; init; } = "1b2c";

        public string Title { get; set; } = "Cadillacs and Dinosaurs";

        public string Platform { get; set; } = "MS-DOS";

        public string ApplicationPath { get; set; } = @"eXo\eXoDOS\!dos\Cadillac\Cadillacs.bat";
    }

    private sealed class FakeEmulator : IEmulator
    {
        public string Title { get; set; } = "RetroArch";

        public string ApplicationPath { get; set; } = @"C:\RetroArch\retroarch.exe";
    }

    private sealed class RecordingSender : IEventSender
    {
        public List<string> Lines { get; } = [];

        public Func<string, bool>? Throw { get; set; }

        public LaunchAck Reply { get; set; } = LaunchAck.Ok;

        public bool SendAndWait(string line, TimeSpan timeout)
        {
            Send(line);
            return true;
        }

        public LaunchAck? SendAndReceive(string line, TimeSpan timeout)
        {
            Send(line);
            return Reply;
        }

        public void Send(string line)
        {
            if (Throw?.Invoke(line) == true)
            {
                throw new InvalidOperationException("boom");
            }

            Thread.Sleep(5); // make reordering likely if the queue were not ordered
            lock (Lines)
            {
                Lines.Add(line);
            }
        }
    }

    private static readonly LaunchBoxContext Context = new(4321, @"E:\eXoDOS\eXoDOS");

    private sealed class FakeStarter : IHelperStarter
    {
        public bool Running { get; set; }

        public List<string> Started { get; } = [];

        public Action? OnStart { get; set; }

        public bool IsRunning() => Running;

        public bool TryStart(string launchBoxDirectory)
        {
            Started.Add(launchBoxDirectory);
            OnStart?.Invoke();
            return true;
        }
    }

    /// <summary>Sender whose acknowledgement depends on whether the "helper" is up.</summary>
    private sealed class HelperDependentSender(FakeStarter starter) : IEventSender
    {
        public List<string> Acknowledged { get; } = [];

        public void Send(string line) => SendAndWait(line, TimeSpan.Zero);

        public bool SendAndWait(string line, TimeSpan timeout) => SendAndReceive(line, timeout) is not null;

        public LaunchAck? SendAndReceive(string line, TimeSpan timeout)
        {
            if (!starter.Running)
            {
                return null;
            }

            Acknowledged.Add(line);
            return LaunchAck.Ok;
        }
    }

    [Fact]
    public async Task Launchbox_startup_starts_the_helper_when_it_is_not_running()
    {
        var starter = new FakeStarter();
        var sender = new RecordingSender();
        var plugin = new MonitorPickerPlugin(new LaunchEventForwarder(sender, Context, starter));

        plugin.OnEventRaised("LaunchBoxStartupCompleted");
        await WaitForQueue(plugin);

        Assert.Equal([@"E:\eXoDOS\eXoDOS"], starter.Started);
        Assert.Empty(sender.Lines);
    }

    [Fact]
    public async Task Launchbox_startup_tells_a_running_helper_to_place_the_frontend()
    {
        var starter = new FakeStarter { Running = true };
        var sender = new RecordingSender();
        var plugin = new MonitorPickerPlugin(new LaunchEventForwarder(sender, Context, starter));

        plugin.OnEventRaised("BigBoxStartupCompleted");
        await WaitForQueue(plugin);

        Assert.Empty(starter.Started);
        Assert.Equal(LaunchEventKind.FrontendStarted, LaunchEventMessage.TryDeserialize(Assert.Single(sender.Lines))!.Kind);
    }

    [Fact]
    public async Task Other_system_events_are_ignored()
    {
        var starter = new FakeStarter();
        var sender = new RecordingSender();
        var plugin = new MonitorPickerPlugin(new LaunchEventForwarder(sender, Context, starter));
        plugin.OnEventRaised("SelectionChanged");
        plugin.OnEventRaised("GameStarting");
        await WaitForQueue(plugin);
        Assert.Empty(starter.Started);
        Assert.Empty(sender.Lines);
    }

    [Fact]
    public void Game_launch_starts_a_closed_helper_and_still_gets_routed()
    {
        var starter = new FakeStarter();
        starter.OnStart = () => starter.Running = true; // helper comes up after being started
        var sender = new HelperDependentSender(starter);
        var forwarder = new LaunchEventForwarder(sender, Context, starter);

        forwarder.Forward(LaunchEventKind.BeforeLaunch, new FakeGame(), null, null);

        Assert.Single(starter.Started);
        Assert.Single(sender.Acknowledged);
    }

    [Fact]
    public void Game_launch_gives_up_quickly_when_the_helper_cannot_be_started()
    {
        var starter = new FakeStarter(); // never comes up
        var sender = new HelperDependentSender(starter);
        var forwarder = new LaunchEventForwarder(sender, Context, starter);

        var started = DateTime.UtcNow;
        forwarder.Forward(LaunchEventKind.BeforeLaunch, new FakeGame(), null, null);

        Assert.Empty(sender.Acknowledged);
        Assert.True(DateTime.UtcNow - started < LaunchEventForwarder.HelperStartWait + TimeSpan.FromSeconds(2));
    }

    private static Task WaitForQueue(MonitorPickerPlugin plugin)
    {
        var forwarder = (LaunchEventForwarder)typeof(MonitorPickerPlugin)
            .GetField("_forwarder", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(plugin)!;
        return forwarder.Pending.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Builds_message_from_game_and_emulator()
    {
        var forwarder = new LaunchEventForwarder(new RecordingSender(), Context);
        var message = forwarder.BuildMessage(LaunchEventKind.BeforeLaunch, new FakeGame(), null, new FakeEmulator());

        Assert.Equal(LaunchEventKind.BeforeLaunch, message.Kind);
        Assert.Equal(4321, message.LaunchBoxProcessId);
        Assert.Equal(@"E:\eXoDOS\eXoDOS", message.LaunchBoxDirectory);
        Assert.Equal("1b2c", message.GameId);
        Assert.Equal("MS-DOS", message.Platform);
        Assert.Equal(@"eXo\eXoDOS\!dos\Cadillac\Cadillacs.bat", message.ApplicationPath);
        Assert.Equal("RetroArch", message.EmulatorTitle);
    }

    [Fact]
    public void Exit_message_has_no_game_but_identifies_launchbox()
    {
        var forwarder = new LaunchEventForwarder(new RecordingSender(), Context);
        var message = forwarder.BuildMessage(LaunchEventKind.Exited, null, null, null);
        Assert.Equal(string.Empty, message.GameId);
        Assert.Equal(4321, message.LaunchBoxProcessId);
    }

    [Fact]
    public async Task Events_are_sent_in_order_without_blocking_the_caller()
    {
        var sender = new RecordingSender();
        var plugin = new MonitorPickerPlugin(new LaunchEventForwarder(sender, Context));
        var forwarder = (LaunchEventForwarder)typeof(MonitorPickerPlugin)
            .GetField("_forwarder", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(plugin)!;

        plugin.OnBeforeGameLaunching(new FakeGame(), null!, null!);
        plugin.OnAfterGameLaunched(new FakeGame(), null!, null!);
        plugin.OnGameExited();
        await forwarder.Pending.WaitAsync(TimeSpan.FromSeconds(5));

        var kinds = sender.Lines.Select(l => LaunchEventMessage.TryDeserialize(l)!.Kind).ToList();
        Assert.Equal([LaunchEventKind.BeforeLaunch, LaunchEventKind.AfterLaunch, LaunchEventKind.Exited], kinds);
    }

    [Fact]
    public async Task A_failing_send_does_not_stop_later_events_or_throw()
    {
        var sender = new RecordingSender { Throw = l => l.Contains("BeforeLaunch", StringComparison.Ordinal) };
        var forwarder = new LaunchEventForwarder(sender, Context);
        forwarder.Forward(LaunchEventKind.BeforeLaunch, new FakeGame(), null, null);
        forwarder.Forward(LaunchEventKind.Exited, null, null, null);
        await forwarder.Pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(sender.Lines);
    }

    [Fact]
    public void Before_launch_is_sent_synchronously()
    {
        var sender = new RecordingSender();
        var forwarder = new LaunchEventForwarder(sender, Context);
        forwarder.Forward(LaunchEventKind.BeforeLaunch, new FakeGame(), null, null);

        // Already sent when Forward returns: the launch waits for the helper.
        Assert.Single(sender.Lines);
    }

    [Fact]
    public async Task Before_launch_waits_for_the_real_pipe_acknowledgement()
    {
        var pipeName = "lbmp-ack-" + Guid.NewGuid().ToString("N");
        // Minimal stand-in for the helper: read one line, work for 300 ms, acknowledge.
        // The pipe is created before the client connects, as the real helper's is (it listens from start-up).
        var pipe = new System.IO.Pipes.NamedPipeServerStream(pipeName, System.IO.Pipes.PipeDirection.InOut, 1, System.IO.Pipes.PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous | System.IO.Pipes.PipeOptions.CurrentUserOnly);
        var server = Task.Run(async () =>
        {
            await using var owned = pipe;
            await pipe.WaitForConnectionAsync();
            using var reader = new StreamReader(pipe, leaveOpen: true);
            await reader.ReadLineAsync();
            await Task.Delay(300);
            var ack = System.Text.Encoding.UTF8.GetBytes("ok\n");
            await pipe.WriteAsync(ack);
            await pipe.FlushAsync();
        });
        var sender = new PipeEventSender(pipeName);

        var started = DateTime.UtcNow;
        var acknowledged = sender.SendAndWait(new LaunchEventMessage { Kind = LaunchEventKind.BeforeLaunch }.Serialize(), TimeSpan.FromSeconds(5));

        Assert.True(acknowledged);
        Assert.True(DateTime.UtcNow - started >= TimeSpan.FromMilliseconds(250), "should have waited for the handler");
        await server.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Pipe_sender_returns_quickly_when_helper_is_not_running()
    {
        var sender = new PipeEventSender("lbmp-nobody-listens-" + Guid.NewGuid().ToString("N"));
        var started = DateTime.UtcNow;
        Assert.False(sender.SendAndWait("{}", TimeSpan.FromSeconds(10)));
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(3));
    }

    [Fact]
    public void Context_for_current_process_has_pid()
    {
        Assert.Equal(Environment.ProcessId, LaunchBoxContext.Current().ProcessId);
    }

    [Fact]
    public void Plugin_has_public_parameterless_constructor_for_launchbox()
    {
        var ctor = typeof(MonitorPickerPlugin).GetConstructor(Type.EmptyTypes);
        Assert.NotNull(ctor);
        Assert.True(typeof(MonitorPickerPlugin).IsPublic);
    }

    [Fact]
    public void Plugin_assembly_references_nothing_but_the_framework_and_launchbox()
    {
        var references = typeof(MonitorPickerPlugin).Assembly.GetReferencedAssemblies().Select(a => a.Name!).ToList();
        Assert.All(references, name => Assert.True(
            name.StartsWith("System", StringComparison.Ordinal) || name.StartsWith("Microsoft.Win32.", StringComparison.Ordinal) ||
            name == "Unbroken.LaunchBox.Plugins" || name == "netstandard",
            $"Unexpected dependency loaded into LaunchBox: {name}"));
    }
}

/// <summary>
/// Checks the compile-time stub against the real LaunchBox plugin API when a LaunchBox install is
/// available (set LAUNCHBOX_CORE_DIR, or it looks in E:\eXoDOS\eXoDOS\Core). Passes trivially in CI,
/// where LaunchBox is not installed; the output says so.
/// </summary>
public class StubCompatibilityTests
{
    private readonly ITestOutputHelper _output;

    public StubCompatibilityTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void Stub_members_exist_with_identical_signatures_in_real_launchbox_assembly()
    {
        var coreDir = Environment.GetEnvironmentVariable("LAUNCHBOX_CORE_DIR") ?? @"E:\eXoDOS\eXoDOS\Core";
        var realPath = Path.Combine(coreDir, "Unbroken.LaunchBox.Plugins.dll");
        if (!File.Exists(realPath))
        {
            _output.WriteLine($"LaunchBox not found at {realPath}; compatibility check not run.");
            return;
        }

        // LaunchBox ships self-contained (its own runtime in Core). Prefer its copies; fill gaps from ours.
        var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.GetFiles(coreDir, "*.dll").Concat(Directory.GetFiles(RuntimeEnvironment.GetRuntimeDirectory(), "*.dll")))
        {
            byName.TryAdd(Path.GetFileName(file), file);
        }

        var resolver = new PathAssemblyResolver(byName.Values);
        using var context = new MetadataLoadContext(resolver);
        var real = context.LoadFromAssemblyPath(realPath);
        var stub = typeof(Unbroken.LaunchBox.Plugins.IGameLaunchingPlugin).Assembly;

        foreach (var stubType in stub.GetExportedTypes())
        {
            var realType = real.GetType(stubType.FullName!);
            Assert.True(realType is not null, $"{stubType.FullName} is missing from LaunchBox");
            Assert.True(realType!.IsInterface == stubType.IsInterface, $"{stubType.FullName} kind differs");

            foreach (var method in stubType.GetMethods())
            {
                var parameterTypes = method.GetParameters().Select(p => p.ParameterType.FullName).ToArray();
                var match = AllMethods(realType).FirstOrDefault(m =>
                    m.Name == method.Name &&
                    m.ReturnType.FullName == method.ReturnType.FullName &&
                    m.GetParameters().Select(p => p.ParameterType.FullName).SequenceEqual(parameterTypes));
                Assert.True(match is not null, $"{stubType.FullName}.{method.Name}({string.Join(", ", parameterTypes)}) not found in LaunchBox");
            }
        }

        // Interfaces the plugin implements must have exactly the members the stub declares,
        // otherwise LaunchBox could not load the plugin (unimplemented interface member).
        foreach (var implemented in typeof(MonitorPickerPlugin).GetInterfaces().Concat(typeof(LaunchBoxMonitorPicker.LaunchBoxPlugin.Loader.MonitorPickerPluginLoader).GetInterfaces()).Distinct())
        {
            var realInterface = real.GetType(implemented.FullName!)!;
            Assert.Equal(
                implemented.GetMethods().Select(m => m.Name).Order(),
                realInterface.GetMethods().Select(m => m.Name).Order());
        }

        _output.WriteLine($"Stub verified against {realPath} ({real.GetName().Version}).");
    }

    private static IEnumerable<MethodInfo> AllMethods(Type type) =>
        type.GetMethods().Concat(type.GetInterfaces().SelectMany(i => i.GetMethods()));
}

public class LaunchEnvironmentTests
{
    private sealed class RecordingSender(LaunchAck reply) : IEventSender
    {
        public void Send(string line)
        {
        }

        public bool SendAndWait(string line, TimeSpan timeout) => true;

        public LaunchAck? SendAndReceive(string line, TimeSpan timeout) => reply;
    }

    private sealed class FakeEnvironment : IProcessEnvironment
    {
        public Dictionary<string, string?> Values { get; } = [];

        public List<string> Log { get; } = [];

        public void Set(string name, string? value)
        {
            Values[name] = value;
            Log.Add($"{name}={value ?? "<removed>"}");
        }
    }

    private static readonly LaunchBoxContext Context = new(1, "LB");

    [Fact]
    public void Environment_from_the_helper_is_set_before_launch_and_put_back_after()
    {
        var name = "LBMP_TEST_" + Guid.NewGuid().ToString("N");
        var ack = new LaunchAck { Environment = new Dictionary<string, string?> { [name] = "-992,649" } };
        var env = new FakeEnvironment();
        var forwarder = new LaunchEventForwarder(new RecordingSender(ack), Context, null, env);

        forwarder.Forward(LaunchEventKind.BeforeLaunch, null, null, null);
        Assert.Equal("-992,649", env.Values[name]);

        forwarder.Forward(LaunchEventKind.AfterLaunch, null, null, null);
        Assert.Null(env.Values[name]); // was not set before, so it is removed again
        Assert.Equal([$"{name}=-992,649", $"{name}=<removed>"], env.Log);
    }

    [Fact]
    public void Null_value_removes_a_variable_for_the_launch()
    {
        var ack = new LaunchAck { Environment = new Dictionary<string, string?> { ["SDL_VIDEO_CENTERED"] = null } };
        var env = new FakeEnvironment();
        new LaunchEventForwarder(new RecordingSender(ack), Context, null, env).Forward(LaunchEventKind.BeforeLaunch, null, null, null);
        Assert.Equal(["SDL_VIDEO_CENTERED=<removed>"], env.Log);
    }

    [Fact]
    public void No_helper_means_no_environment_changes()
    {
        var env = new FakeEnvironment();
        var sender = new NullSender();
        new LaunchEventForwarder(sender, Context, null, env).Forward(LaunchEventKind.BeforeLaunch, null, null, null);
        Assert.Empty(env.Log);
    }

    private sealed class NullSender : IEventSender
    {
        public void Send(string line)
        {
        }

        public bool SendAndWait(string line, TimeSpan timeout) => false;

        public LaunchAck? SendAndReceive(string line, TimeSpan timeout) => null;
    }

    [Theory]
    [InlineData("ok", 0)]
    [InlineData("ok {\"SDL_VIDEO_WINDOW_POS\":\"-992,649\",\"SDL_VIDEO_CENTERED\":null}", 2)]
    [InlineData("ok {not json", 0)]
    public void Acknowledgements_parse(string line, int variables) =>
        Assert.Equal(variables, LaunchAck.TryParse(line)!.Environment.Count);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("nope")]
    public void Non_acknowledgements_are_rejected(string? line) => Assert.Null(LaunchAck.TryParse(line));

    [Fact]
    public void Ack_round_trips()
    {
        var ack = new LaunchAck { Environment = new Dictionary<string, string?> { ["A"] = "1", ["B"] = null } };
        var parsed = LaunchAck.TryParse(ack.Serialize())!;
        Assert.Equal("1", parsed.Environment["A"]);
        Assert.Null(parsed.Environment["B"]);
        Assert.Equal("ok", LaunchAck.Ok.Serialize());
    }
}

public class HelperLookupTests
{
    [Fact]
    public void Default_install_path_matches_the_installer()
    {
        // installer/LaunchBoxMonitorPicker.iss: DefaultDirName={localappdata}\Programs\LaunchBoxMonitorPicker
        var expected = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "LaunchBoxMonitorPicker", "LaunchBoxMonitorPicker.exe");
        Assert.Equal(expected, RegistryHelperStarter.DefaultInstallPath());
    }

    [Fact]
    public void Installer_script_uses_the_same_default_folder()
    {
        var iss = File.ReadAllText(Path.Combine(FindRepoRoot(), "installer", "LaunchBoxMonitorPicker.iss"));
        Assert.Contains(@"DefaultDirName={localappdata}\Programs\LaunchBoxMonitorPicker", iss, StringComparison.Ordinal);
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
