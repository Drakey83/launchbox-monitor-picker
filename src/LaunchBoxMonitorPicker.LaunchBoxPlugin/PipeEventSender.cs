using System.IO.Pipes;
using System.Text;
using LaunchBoxMonitorPicker.Core.Ipc;

namespace LaunchBoxMonitorPicker.LaunchBoxPlugin;

/// <summary>Writes one line to the helper's named pipe. Gives up quickly if the helper is not running.</summary>
internal sealed class PipeEventSender : IEventSender
{
    /// <summary>Connect timeout. Short, because when the helper is not running there is nobody to wait for.</summary>
    internal const int ConnectTimeoutMilliseconds = 250;

    private readonly string _pipeName;

    public PipeEventSender(string pipeName = PipeNames.LaunchEvents) => _pipeName = pipeName;

    public void Send(string line) => SendAndWait(line, TimeSpan.Zero);

    public bool SendAndWait(string line, TimeSpan timeout)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
            client.Connect(ConnectTimeoutMilliseconds);
            var bytes = Encoding.UTF8.GetBytes(line + "\n");
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
            if (timeout <= TimeSpan.Zero)
            {
                return true;
            }

            using var cts = new CancellationTokenSource(timeout);
            using var reader = new StreamReader(client, Encoding.UTF8, false, 64, leaveOpen: true);
            var reply = reader.ReadLineAsync(cts.Token).AsTask().GetAwaiter().GetResult();
            return reply == "ok";
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException)
        {
            // Helper not running, not reachable, or slow: the game launches anyway.
            return false;
        }
    }
}
