using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace LaunchBoxMonitorPicker.Core.Settings;

public interface ISettingsStore
{
    /// <summary>Full path of the settings file.</summary>
    string FilePath { get; }

    AppSettings Load();

    void Save(AppSettings settings);
}

/// <summary>
/// Loads and saves <see cref="AppSettings"/> as JSON. A missing file yields defaults. A corrupt
/// file is kept as <c>settings.json.corrupt-&lt;timestamp&gt;</c> and defaults are used, so a bad
/// file never stops the app (or a game) from starting. Saves are atomic (write temp, then replace).
/// </summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    internal static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly ILogger<JsonSettingsStore> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly object _gate = new();

    public JsonSettingsStore(string filePath, ILogger<JsonSettingsStore> logger, TimeProvider? timeProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        FilePath = filePath;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public string FilePath { get; }

    public AppSettings Load()
    {
        lock (_gate)
        {
            if (!File.Exists(FilePath))
            {
                _logger.LogInformation("No settings file at {Path}; using defaults", FilePath);
                return new AppSettings();
            }

            try
            {
                var json = File.ReadAllText(FilePath);
                var settings = JsonSerializer.Deserialize<AppSettings>(json, SerializerOptions) ?? new AppSettings();
                return Normalize(settings);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                var backup = $"{FilePath}.corrupt-{_timeProvider.GetUtcNow():yyyyMMddHHmmss}";
                _logger.LogError(ex, "Settings file is corrupt; moved to {Backup} and using defaults", backup);
                TryMove(FilePath, backup);
                return new AppSettings();
            }
            catch (IOException ex)
            {
                _logger.LogError(ex, "Could not read settings file {Path}; using defaults", FilePath);
                return new AppSettings();
            }
        }
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_gate)
        {
            var directory = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var tempPath = FilePath + ".tmp";
            var json = JsonSerializer.Serialize(settings with { SchemaVersion = AppSettings.CurrentSchemaVersion }, SerializerOptions);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, FilePath, overwrite: true);
            _logger.LogDebug("Saved settings to {Path}", FilePath);
        }
    }

    /// <summary>Repairs values a hand-edited file might get wrong.</summary>
    private static AppSettings Normalize(AppSettings settings) => settings with
    {
        WindowSearchTimeoutSeconds = Math.Clamp(settings.WindowSearchTimeoutSeconds, 5, 3600),
        MonitorModes = settings.MonitorModes ?? [],
        PlatformOverrides = settings.PlatformOverrides ?? [],
        GameOverrides = settings.GameOverrides ?? [],
        RecentGames = settings.RecentGames ?? [],
        CustomEmulatorProfiles = settings.CustomEmulatorProfiles ?? [],
        LaunchBoxPath = settings.LaunchBoxPath ?? string.Empty,
    };

    private void TryMove(string from, string to)
    {
        try
        {
            File.Move(from, to, overwrite: true);
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "Could not back up corrupt settings file");
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning(ex, "Could not back up corrupt settings file");
        }
    }
}
