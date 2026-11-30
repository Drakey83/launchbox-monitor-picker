using System.IO.Pipes;
using System.Text;
using LaunchBoxMonitorPicker.Core.Ipc;
using Microsoft.Extensions.Logging.Abstractions;

namespace LaunchBoxMonitorPicker.Core.Tests;

public class LaunchEventMessageTests
{
    [Fact]
    public void Round_trips_through_json()
    {
        var message = new LaunchEventMessage
        {
            Kind = LaunchEventKind.AfterLaunch,
            LaunchBoxProcessId = 1234,
            LaunchBoxDirectory = @"E:\eXoDOS\eXoDOS",
            GameId = "a1b2",
            GameTitle = "Cadillacs and Dinosaurs: The Second Cataclysm",
            Platform = "MS-DOS",
            ApplicationPath = @"eXo\eXoDOS\!dos\Cadillac\Cadillacs.bat",
            TimestampUtc = new DateTimeOffset(2026, 11, 29, 1, 2, 3, TimeSpan.Zero),
        };

        var json = message.Serialize();
        Assert.DoesNotContain('\n', json);
        Assert.Contains("\"AfterLaunch\"", json, StringComparison.Ordinal);
        Assert.Equal(message, LaunchEventMessage.TryDeserialize(json));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{"protocolVersion":99,"kind":"Exited"}""")]
    [InlineData("""{"kind":"Nonsense"}""")]
    public void Rejects_bad_input(string? json) => Assert.Null(LaunchEventMessage.TryDeserialize(json));

    [Fact]
    public void Rejects_oversized_input() =>
        Assert.Null(LaunchEventMessage.TryDeserialize(new string('x', LaunchEventMessage.MaxMessageBytes + 1)));
}

public class LaunchEventPipeServerTests
{
    [Fact]
    public async Task Receives_a_message_sent_over_the_pipe()
    {
        var pipeName = "lbmp-test-" + Guid.NewGuid().ToString("N");
        var received = new TaskCompletionSource<LaunchEventMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new LaunchEventPipeServer(m => received.TrySetResult(m), NullLogger<LaunchEventPipeServer>.Instance, pipeName);
        server.Start();

        await SendAsync(pipeName, new LaunchEventMessage { Kind = LaunchEventKind.Exited, LaunchBoxProcessId = 7 }.Serialize());

        var message = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(LaunchEventKind.Exited, message.Kind);
        Assert.Equal(7, message.LaunchBoxProcessId);
    }

    [Fact]
    public async Task Malformed_message_is_ignored_and_server_keeps_listening()
    {
        var pipeName = "lbmp-test-" + Guid.NewGuid().ToString("N");
        var received = new TaskCompletionSource<LaunchEventMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new LaunchEventPipeServer(m => received.TrySetResult(m), NullLogger<LaunchEventPipeServer>.Instance, pipeName);
        server.Start();

        await SendAsync(pipeName, "garbage");
        await SendAsync(pipeName, new LaunchEventMessage { Kind = LaunchEventKind.BeforeLaunch }.Serialize());

        var message = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(LaunchEventKind.BeforeLaunch, message.Kind);
    }

    [Fact]
    public async Task Handler_exception_does_not_stop_the_server()
    {
        var pipeName = "lbmp-test-" + Guid.NewGuid().ToString("N");
        var calls = 0;
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new LaunchEventPipeServer(
            _ =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    throw new InvalidOperationException("boom");
                }

                second.TrySetResult();
            },
            NullLogger<LaunchEventPipeServer>.Instance,
            pipeName);
        server.Start();

        await SendAsync(pipeName, new LaunchEventMessage().Serialize());
        await SendAsync(pipeName, new LaunchEventMessage().Serialize());

        await second.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static async Task SendAsync(string pipeName, string line)
    {
        await using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(5000);
        var bytes = Encoding.UTF8.GetBytes(line + "\n");
        await client.WriteAsync(bytes);
        await client.FlushAsync();
    }
}
