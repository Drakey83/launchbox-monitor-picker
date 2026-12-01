using System.Reflection;
using System.Runtime.Loader;
using LaunchBoxMonitorPicker.Core.Ipc;
using Microsoft.Win32;
using Unbroken.LaunchBox.Plugins;
using Unbroken.LaunchBox.Plugins.Data;

namespace LaunchBoxMonitorPicker.LaunchBoxPlugin.Loader;

/// <summary>
/// The class LaunchBox finds in its Plugins folder. It forwards every call to the real plugin, which
/// lives in the app's install folder (<c>plugin\LaunchBoxMonitorPicker.PluginRuntime.dll</c>).
/// <para>
/// The real plugin is read into memory, so the file is never locked: updating the app can replace it
/// while LaunchBox runs. Before each game launch the loader checks whether the file changed and, if
/// so, loads the new version, so the next game already uses the updated plugin.
/// </para>
/// Nothing here can throw into LaunchBox; if the app is not installed, the calls do nothing.
/// </summary>
public sealed class MonitorPickerPluginLoader : IGameLaunchingPlugin, ISystemEventsPlugin
{
    private readonly RuntimeHost _host;

    public MonitorPickerPluginLoader()
        : this(RuntimeHost.Shared)
    {
    }

    internal MonitorPickerPluginLoader(RuntimeHost host) => _host = host;

    public void OnEventRaised(string eventType) => _host.OnEventRaised(eventType);

    public void OnBeforeGameLaunching(IGame game, IAdditionalApplication app, IEmulator emulator) =>
        _host.OnBeforeGameLaunching(game, app, emulator);

    public void OnAfterGameLaunched(IGame game, IAdditionalApplication app, IEmulator emulator) =>
        _host.OnAfterGameLaunched(game, app, emulator);

    public void OnGameExited() => _host.OnGameExited();
}

/// <summary>Loads the real plugin and keeps it current. Shared by every instance LaunchBox creates.</summary>
internal sealed class RuntimeHost
{
    public const string RuntimeFileName = "LaunchBoxMonitorPicker.PluginRuntime.dll";
    public const string RuntimeTypeName = "LaunchBoxMonitorPicker.LaunchBoxPlugin.MonitorPickerPlugin";

    /// <summary>How often a missing or broken runtime is looked for again outside of game launches.</summary>
    internal static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(5);

    private static readonly Lazy<RuntimeHost> SharedHost = new(() => new RuntimeHost(RuntimeLocator.Find, LoaderLog.Write));

    private readonly Func<string?> _locateRuntime;
    private readonly Action<string> _log;
    private readonly string _typeName;
    private readonly object _gate = new();
    private Loaded? _current;
    private DateTime _nextRetryUtc = DateTime.MinValue;
    private int _generation;

    /// <param name="locateRuntime">Returns the full path of the runtime DLL, or null if the app is not installed.</param>
    internal RuntimeHost(Func<string?> locateRuntime, Action<string> log, string typeName = RuntimeTypeName)
    {
        _locateRuntime = locateRuntime;
        _log = log;
        _typeName = typeName;
    }

    public static RuntimeHost Shared => SharedHost.Value;

    /// <summary>Version of the loaded runtime, or null (tests, diagnostics).</summary>
    internal string? LoadedVersion => _current?.Version;

    /// <summary>How many times a runtime was loaded (tests).</summary>
    internal int Generation => _generation;

    public void OnEventRaised(string eventType) =>
        Invoke(checkForUpdate: false, r => r.Events?.OnEventRaised(eventType));

    /// <summary>
    /// The only point where a new runtime version is picked up: before a launch, no launch is in
    /// progress, so the old version has nothing left to finish (its After/Exited calls already ran).
    /// </summary>
    public void OnBeforeGameLaunching(IGame game, IAdditionalApplication app, IEmulator emulator) =>
        Invoke(checkForUpdate: true, r => r.Games.OnBeforeGameLaunching(game, app, emulator));

    public void OnAfterGameLaunched(IGame game, IAdditionalApplication app, IEmulator emulator) =>
        Invoke(checkForUpdate: false, r => r.Games.OnAfterGameLaunched(game, app, emulator));

    public void OnGameExited() => Invoke(checkForUpdate: false, r => r.Games.OnGameExited());

    private void Invoke(bool checkForUpdate, Action<Loaded> call)
    {
        Loaded? runtime;
        try
        {
            runtime = Current(checkForUpdate);
        }
        catch (Exception ex)
        {
            Log($"Could not load the plugin runtime: {ex.GetType().Name}: {ex.Message}");
            return;
        }

        if (runtime is null)
        {
            return;
        }

        try
        {
            call(runtime);
        }
        catch (Exception ex)
        {
            // The runtime never throws by design; a plugin must never break LaunchBox regardless.
            Log($"Plugin runtime {runtime.Version} threw {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>The runtime to call: loads it the first time, and reloads it if the file changed (when asked to check).</summary>
    internal Loaded? Current(bool checkForUpdate)
    {
        lock (_gate)
        {
            var now = DateTime.UtcNow;
            if (_current is not null && !checkForUpdate)
            {
                return _current;
            }

            if (_current is null && !checkForUpdate && now < _nextRetryUtc)
            {
                return null;
            }

            var path = _locateRuntime();
            if (path is null || !File.Exists(path))
            {
                if (_current is null)
                {
                    _nextRetryUtc = now + RetryInterval;
                }

                return _current;
            }

            var stamp = FileStamp.Of(path);
            if (_current is not null && _current.Path.Equals(path, StringComparison.OrdinalIgnoreCase) && _current.Stamp == stamp)
            {
                return _current;
            }

            try
            {
                var loaded = Load(path, stamp);
                Log(_current is null
                    ? $"Loaded plugin runtime {loaded.Version} from {path}"
                    : $"Plugin runtime updated from {_current.Version} to {loaded.Version} ({path})");
                _current = loaded;
            }
            catch (Exception ex)
            {
                // Mid-update, or a broken file: keep the version already running and try again later.
                Log($"Could not load the plugin runtime from {path}: {ex.GetType().Name}: {ex.Message}");
                _nextRetryUtc = now + RetryInterval;
            }

            return _current;
        }
    }

    private Loaded Load(string path, FileStamp stamp)
    {
        // Read the bytes and close the file at once: nothing stays locked.
        byte[] bytes;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            bytes = new byte[stream.Length];
            var read = 0;
            while (read < bytes.Length)
            {
                var n = stream.Read(bytes, read, bytes.Length - read);
                if (n == 0)
                {
                    throw new IOException($"{path} ended early (it is being replaced)");
                }

                read += n;
            }
        }

        var generation = Interlocked.Increment(ref _generation);
        var context = new RuntimeLoadContext($"LaunchBoxMonitorPicker runtime #{generation}");
        var assembly = context.LoadFromStream(new MemoryStream(bytes));
        var type = assembly.GetType(_typeName, throwOnError: true)!;
        var instance = Activator.CreateInstance(type) ?? throw new MissingMethodException(_typeName, ".ctor");
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                      ?? assembly.GetName().Version?.ToString() ?? "?";
        var plus = version.IndexOf('+', StringComparison.Ordinal);
        return new Loaded(path, stamp, (IGameLaunchingPlugin)instance, instance as ISystemEventsPlugin, plus > 0 ? version[..plus] : version);
    }

    private void Log(string message)
    {
        try
        {
            _log(message);
        }
        catch (Exception)
        {
            // Logging is best effort.
        }
    }

    internal sealed record Loaded(string Path, FileStamp Stamp, IGameLaunchingPlugin Games, ISystemEventsPlugin? Events, string Version);

    internal readonly record struct FileStamp(DateTime LastWriteUtc, long Length)
    {
        public static FileStamp Of(string path)
        {
            var info = new FileInfo(path);
            return new FileStamp(info.LastWriteTimeUtc, info.Length);
        }
    }
}

/// <summary>
/// Each runtime version gets its own context. LaunchBox's plugin API resolves to the exact assembly
/// this loader is bound to, so the runtime's plugin class implements the same interfaces LaunchBox
/// calls; everything else comes from the framework.
/// </summary>
internal sealed class RuntimeLoadContext : AssemblyLoadContext
{
    private static readonly Assembly LaunchBoxApi = typeof(IGameLaunchingPlugin).Assembly;

    public RuntimeLoadContext(string name)
        : base(name, isCollectible: false)
    {
    }

    protected override Assembly? Load(AssemblyName assemblyName) =>
        string.Equals(assemblyName.Name, LaunchBoxApi.GetName().Name, StringComparison.OrdinalIgnoreCase) ? LaunchBoxApi : null;
}

/// <summary>Finds the runtime next to the installed app.</summary>
internal static class RuntimeLocator
{
    /// <summary>
    /// <c>plugin\LaunchBoxMonitorPicker.PluginRuntime.dll</c> in the folder of the app the registry
    /// points to (the app records itself every time it starts), else in the installer's default folder.
    /// </summary>
    public static string? Find()
    {
        try
        {
            if (UserRegistry.ReadString(HelperRegistration.RegistryKeyPath, HelperRegistration.ExePathValue) is { } exe &&
                Path.GetDirectoryName(exe) is { Length: > 0 } dir)
            {
                var recorded = RuntimePath(dir);
                if (File.Exists(recorded))
                {
                    return recorded;
                }
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentException)
        {
            // Fall back to the default install folder.
        }

        var installed = RuntimePath(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "LaunchBoxMonitorPicker"));
        return File.Exists(installed) ? installed : null;
    }

    internal static string RuntimePath(string appDirectory) => Path.Combine(appDirectory, "plugin", RuntimeHost.RuntimeFileName);
}

/// <summary>A small log of what the loader did, next to the app's own logs.</summary>
internal static class LoaderLog
{
    private const long MaxBytes = 256 * 1024;

    public static void Write(string message)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LaunchBoxMonitorPicker", "logs");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "plugin-loader.log");
        if (File.Exists(file) && new FileInfo(file).Length > MaxBytes)
        {
            File.Delete(file);
        }

        File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [pid {CurrentProcess.Id}] {message}{Environment.NewLine}");
    }
}

/// <summary>The current process's id; Environment.ProcessId needs .NET 5, and this runs on .NET Core 3.1.</summary>
internal static class CurrentProcess
{
    public static readonly int Id = System.Diagnostics.Process.GetCurrentProcess().Id;
}
