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

    public void Send(string line)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(ConnectTimeoutMilliseconds);
            var bytes = Encoding.UTF8.GetBytes(line + "\n");
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Helper not running or not reachable.
        }
    }
}
