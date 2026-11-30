using LaunchBoxMonitorPicker.Core.Ipc;
using Unbroken.LaunchBox.Plugins;
using Unbroken.LaunchBox.Plugins.Data;

namespace LaunchBoxMonitorPicker.LaunchBoxPlugin;

/// <summary>
/// LaunchBox entry point. LaunchBox creates one instance through the parameterless constructor and
/// calls it on its UI thread, so every method returns immediately: events are queued and sent to the
/// helper app on a background thread. Nothing here can throw into LaunchBox or delay a launch.
/// </summary>
public sealed class MonitorPickerPlugin : IGameLaunchingPlugin, ISystemEventsPlugin
{
    private readonly LaunchEventForwarder _forwarder;

    public MonitorPickerPlugin()
        : this(new LaunchEventForwarder(new PipeEventSender(), LaunchBoxContext.Current(), new RegistryHelperStarter()))
    {
    }

    internal MonitorPickerPlugin(LaunchEventForwarder forwarder) => _forwarder = forwarder;

    /// <summary>
    /// When LaunchBox or Big Box has finished starting, make sure the helper app is running (start it
    /// in the tray if needed) and let it move the frontend to its monitor. Runs on a worker thread.
    /// </summary>
    public void OnEventRaised(string eventType)
    {
        if (eventType is "LaunchBoxStartupCompleted" or "BigBoxStartupCompleted")
        {
            _forwarder.FrontendStarted();
        }
    }

    public void OnBeforeGameLaunching(IGame game, IAdditionalApplication app, IEmulator emulator) =>
        _forwarder.Forward(LaunchEventKind.BeforeLaunch, game, app, emulator);

    public void OnAfterGameLaunched(IGame game, IAdditionalApplication app, IEmulator emulator) =>
        _forwarder.Forward(LaunchEventKind.AfterLaunch, game, app, emulator);

    public void OnGameExited() => _forwarder.Forward(LaunchEventKind.Exited, null, null, null);
}

/// <summary>Who is sending: the LaunchBox process and its install folder.</summary>
internal sealed record LaunchBoxContext(int ProcessId, string Directory)
{
    public static LaunchBoxContext Current()
    {
        var directory = string.Empty;
        try
        {
            directory = Path.GetDirectoryName(Environment.ProcessPath) ?? string.Empty;

            // LaunchBox 11+ runs from <install>\Core; report the install folder.
            if (string.Equals(Path.GetFileName(directory), "Core", StringComparison.OrdinalIgnoreCase))
            {
                directory = Path.GetDirectoryName(directory) ?? directory;
            }
        }
        catch (ArgumentException)
        {
            // Leave empty; the helper does not need it to route.
        }

        return new LaunchBoxContext(Environment.ProcessId, directory);
    }
}

/// <summary>Sends one serialized message. Implementations must not throw.</summary>
internal interface IEventSender
{
    void Send(string line);

    /// <summary>Sends and waits for the helper's acknowledgement. Returns false on timeout or if the helper is not running.</summary>
    bool SendAndWait(string line, TimeSpan timeout);
}

/// <summary>Builds messages and sends them, in order, on a background thread.</summary>
internal sealed class LaunchEventForwarder
{
    private readonly IEventSender _sender;
    private readonly LaunchBoxContext _context;
    private readonly IHelperStarter? _starter;
    private readonly object _gate = new();
    private Task _queue = Task.CompletedTask;

    public LaunchEventForwarder(IEventSender sender, LaunchBoxContext context, IHelperStarter? starter = null)
    {
        _sender = sender;
        _context = context;
        _starter = starter;
    }

    /// <summary>How long a launch waits for a helper the plugin just started to begin listening.</summary>
    internal static readonly TimeSpan HelperStartWait = TimeSpan.FromSeconds(3);

    /// <summary>
    /// LaunchBox finished starting. If the helper is running, tell it (it moves LaunchBox to the
    /// frontend monitor); otherwise start it, passing this LaunchBox folder so it does the same.
    /// </summary>
    public void FrontendStarted()
    {
        lock (_gate)
        {
            _queue = _queue.ContinueWith(
                _ =>
                {
                    try
                    {
                        if (_starter is not null && !_starter.IsRunning())
                        {
                            _starter.TryStart(_context.Directory);
                            return;
                        }

                        _sender.Send(BuildMessage(LaunchEventKind.FrontendStarted, null, null, null).Serialize());
                    }
                    catch (Exception)
                    {
                        // Never let LaunchBox see an exception.
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
        }
    }

    /// <summary>The tail of the send queue (tests wait on it).</summary>
    internal Task Pending
    {
        get
        {
            lock (_gate)
            {
                return _queue;
            }
        }
    }

    /// <summary>
    /// Longest time a launch can be held while the helper prepares the game monitor (making it the
    /// primary display takes about a second). Only applies when the helper is running.
    /// </summary>
    internal static readonly TimeSpan BeforeLaunchWait = TimeSpan.FromSeconds(4);

    public void Forward(LaunchEventKind kind, IGame? game, IAdditionalApplication? app, IEmulator? emulator)
    {
        string line;
        try
        {
            line = BuildMessage(kind, game, app, emulator).Serialize();
        }
        catch (Exception)
        {
            // Reading LaunchBox's objects should never fail, but a plugin must never break LaunchBox.
            return;
        }

        if (kind == LaunchEventKind.BeforeLaunch)
        {
            // Synchronous on purpose: the helper makes the game monitor the primary display (and
            // switches its resolution if enabled) before the game starts, so the game opens there
            // directly. Earlier events are flushed first so they cannot overtake this one.
            // Bounded: if the helper is not running the connect fails within 250 ms.
            try
            {
                Pending.Wait(TimeSpan.FromSeconds(1));
                if (!_sender.SendAndWait(line, BeforeLaunchWait))
                {
                    StartHelperAndRetry(line);
                }
            }
            catch (Exception)
            {
                // Never let LaunchBox see an exception.
            }

            return;
        }

        lock (_gate)
        {
            // Chained so events keep their order.
            _queue = _queue.ContinueWith(
                _ => SafeSend(line),
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
        }
    }

    /// <summary>
    /// The helper was not reachable: if it is not running (closed, or LaunchBox started before it),
    /// start it and give it a few seconds to start listening, so this game is still routed.
    /// </summary>
    private void StartHelperAndRetry(string line)
    {
        if (_starter is null || _starter.IsRunning() || !_starter.TryStart(_context.Directory))
        {
            return;
        }

        var deadline = DateTime.UtcNow + HelperStartWait;
        while (DateTime.UtcNow < deadline)
        {
            if (_sender.SendAndWait(line, BeforeLaunchWait))
            {
                return;
            }

            Thread.Sleep(200);
        }
    }

    internal LaunchEventMessage BuildMessage(LaunchEventKind kind, IGame? game, IAdditionalApplication? app, IEmulator? emulator) => new()
    {
        Kind = kind,
        LaunchBoxProcessId = _context.ProcessId,
        LaunchBoxDirectory = _context.Directory,
        GameId = game?.Id ?? string.Empty,
        GameTitle = game?.Title ?? string.Empty,
        Platform = game?.Platform ?? string.Empty,
        ApplicationPath = app?.ApplicationPath ?? game?.ApplicationPath ?? string.Empty,
        EmulatorTitle = emulator?.Title ?? string.Empty,
        EmulatorPath = emulator?.ApplicationPath ?? string.Empty,
        TimestampUtc = DateTimeOffset.UtcNow,
    };

    private void SafeSend(string line)
    {
        try
        {
            _sender.Send(line);
        }
        catch (Exception)
        {
            // Helper not running, pipe busy, anything: the game launches normally regardless.
        }
    }
}
