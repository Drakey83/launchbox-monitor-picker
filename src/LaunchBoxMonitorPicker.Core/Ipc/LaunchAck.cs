// Compiled into both Core and the LaunchBox plugin (linked file). Base class library only.
using System.Text.Json;

namespace LaunchBoxMonitorPicker.Core.Ipc;

/// <summary>
/// The helper's reply to a plugin event: "ok", optionally followed by environment variables the plugin
/// sets in LaunchBox's process just before LaunchBox starts the game. The game inherits them, which is
/// how emulators are told to open their window directly on the game monitor (SDL_VIDEO_WINDOW_POS for
/// SDL 1.2 builds such as DOSBox 0.74/ECE/DOSBox-X, DOSBOX_SDL_WINDOW_POSITION for DOSBox Staging).
/// A null value means "remove the variable".
/// </summary>
public sealed record LaunchAck
{
    public const string Prefix = "ok";

    public static LaunchAck Ok { get; } = new();

    public IReadOnlyDictionary<string, string?> Environment { get; init; } = new Dictionary<string, string?>();

    public string Serialize() =>
        Environment.Count == 0 ? Prefix : Prefix + " " + JsonSerializer.Serialize(Environment);

    /// <summary>Parses a reply line. Returns null when it is not an acknowledgement.</summary>
    public static LaunchAck? TryParse(string? line)
    {
        if (line is null || !line.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var rest = line[Prefix.Length..].Trim();
        if (rest.Length == 0)
        {
            return Ok;
        }

        try
        {
            var environment = JsonSerializer.Deserialize<Dictionary<string, string?>>(rest);
            return new LaunchAck { Environment = environment ?? new Dictionary<string, string?>() };
        }
        catch (JsonException)
        {
            return Ok;
        }
    }
}
