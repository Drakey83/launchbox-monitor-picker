using System.IO.Pipes;
using System.Text;
using Microsoft.Extensions.Logging;

namespace LaunchBoxMonitorPicker.Core.Ipc;

/// <summary>Receives <see cref="LaunchEventMessage"/>s from the plugin over a local named pipe.</summary>
public sealed class LaunchEventPipeServer : IAsyncDisposable
{
    private readonly string _pipeName;
    private readonly Func<LaunchEventMessage, LaunchAck> _onMessage;
    private readonly ILogger<LaunchEventPipeServer> _logger;
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;

    public LaunchEventPipeServer(Func<LaunchEventMessage, LaunchAck> onMessage, ILogger<LaunchEventPipeServer> logger, string pipeName = PipeNames.LaunchEvents)
    {
        _onMessage = onMessage;
        _logger = logger;
        _pipeName = pipeName;
    }

    /// <summary>For handlers that never need to send anything back but "ok".</summary>
    public LaunchEventPipeServer(Action<LaunchEventMessage> onMessage, ILogger<LaunchEventPipeServer> logger, string pipeName = PipeNames.LaunchEvents)
    {
        _onMessage = m =>
        {
            onMessage(m);
            return LaunchAck.Ok;
        };
        _logger = logger;
        _pipeName = pipeName;
    }

    public void Start() => _loop ??= Task.Run(() => RunAsync(_cts.Token));

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        if (_loop is not null)
        {
            try
            {
                await _loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected on shutdown.
            }
        }

        _cts.Dispose();
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Listening for LaunchBox plugin events on pipe {Pipe}", _pipeName);
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);

                // Handle each client independently so a slow client never holds up the next event.
                _ = Task.Run(() => HandleClientAsync(server, cancellationToken), cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (IOException ex)
            {
                _logger.LogWarning(ex, "Pipe error; retrying");
                await Task.Delay(500, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static async Task AcknowledgeAsync(NamedPipeServerStream server, LaunchAck ack, CancellationToken cancellationToken)
    {
        try
        {
            var bytes = Encoding.UTF8.GetBytes(ack.Serialize() + "\n");
            await server.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            await server.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // Client did not wait for the acknowledgement (only BeforeLaunch waits).
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream server, CancellationToken cancellationToken)
    {
        await using (server.ConfigureAwait(false))
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                using var reader = new StreamReader(server, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
                var line = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false);
                var message = LaunchEventMessage.TryDeserialize(line);
                if (message is null)
                {
                    _logger.LogWarning("Ignored malformed message from plugin");
                    return;
                }

                // Handled synchronously, then acknowledged: for BeforeLaunch the plugin waits for this
                // so display changes (primary monitor, resolution) are done before the game starts.
                var ack = _onMessage(message);
                await AcknowledgeAsync(server, ack, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                _logger.LogDebug("Plugin connection timed out or app is shutting down");
            }
            catch (IOException ex)
            {
                _logger.LogDebug(ex, "Plugin connection closed early");
            }
            catch (Exception ex)
            {
                // A handler bug must never kill the listener.
                _logger.LogError(ex, "Error while handling plugin event");
            }
        }
    }
}
