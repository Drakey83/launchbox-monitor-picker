// This file is compiled into both Core and the LaunchBox plugin (as a linked file), so it must
// only depend on the base class library.
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LaunchBoxMonitorPicker.Core.Ipc;

/// <summary>Events the LaunchBox plugin forwards to the helper app.</summary>
public enum LaunchEventKind
{
    /// <summary>LaunchBox is about to start a game (OnBeforeGameLaunching).</summary>
    BeforeLaunch,

    /// <summary>LaunchBox has started the game's process (OnAfterGameLaunched).</summary>
    AfterLaunch,

    /// <summary>The game's process LaunchBox started has exited (OnGameExited).</summary>
    Exited,

    /// <summary>LaunchBox or Big Box finished starting (ISystemEventsPlugin). The app moves it to the frontend monitor.</summary>
    FrontendStarted,
}

/// <summary>One message from the plugin. Serialized as a single line of JSON.</summary>
public sealed record LaunchEventMessage
{
    /// <summary>Bumped if the message shape ever changes incompatibly.</summary>
    public const int CurrentProtocolVersion = 1;

    /// <summary>Upper bound on a message, to reject garbage on the pipe.</summary>
    public const int MaxMessageBytes = 64 * 1024;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    public int ProtocolVersion { get; init; } = CurrentProtocolVersion;

    public LaunchEventKind Kind { get; init; }

    /// <summary>Process id of the LaunchBox or Big Box process that sent the event.</summary>
    public int LaunchBoxProcessId { get; init; }

    /// <summary>Folder that contains LaunchBox.exe (distinguishes several installs, e.g. one per eXo collection).</summary>
    public string LaunchBoxDirectory { get; init; } = string.Empty;

    public string GameId { get; init; } = string.Empty;

    public string GameTitle { get; init; } = string.Empty;

    public string Platform { get; init; } = string.Empty;

    public string ApplicationPath { get; init; } = string.Empty;

    /// <summary>Title of the LaunchBox emulator entry, empty when the game runs without one (as eXo games do).</summary>
    public string EmulatorTitle { get; init; } = string.Empty;

    public string EmulatorPath { get; init; } = string.Empty;

    /// <summary>Version of the plugin runtime that sent the event (empty from plugins before 0.4.0).</summary>
    public string PluginVersion { get; init; } = string.Empty;

    /// <summary>When the plugin raised the event (UTC).</summary>
    public DateTimeOffset TimestampUtc { get; init; }

    public string Serialize() => JsonSerializer.Serialize(this, Options);

    /// <summary>Parses a message. Returns null for anything malformed or from an unknown protocol version.</summary>
    public static LaunchEventMessage? TryDeserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaxMessageBytes)
        {
            return null;
        }

        try
        {
            var message = JsonSerializer.Deserialize<LaunchEventMessage>(json, Options);
            return message is { ProtocolVersion: CurrentProtocolVersion } ? message : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
