using LaunchBoxMonitorPicker.Core.Monitors;
using LaunchBoxMonitorPicker.Core.Settings;

namespace LaunchBoxMonitorPicker.App.ViewModels;

/// <summary>A monitor choice for the "specific monitor" column.</summary>
public sealed record MonitorOption(string Label, MonitorRef Reference)
{
    public override string ToString() => Label;
}

/// <summary>One editable row of the per-platform or per-game override grids.</summary>
public sealed class OverrideRowViewModel : ObservableObject
{
    private string _platform = string.Empty;
    private MonitorTarget _target = MonitorTarget.GameMonitor;
    private MonitorOption? _specificMonitor;
    private WindowPresentation _presentation = WindowPresentation.Default;

    /// <summary>Game id for game rows; empty for platform rows.</summary>
    public string GameId { get; init; } = string.Empty;

    public string GameTitle { get; init; } = string.Empty;

    /// <summary>Platform name (editable for platform rows).</summary>
    public string Platform
    {
        get => _platform;
        set => SetField(ref _platform, value);
    }

    public MonitorTarget Target
    {
        get => _target;
        set => SetField(ref _target, value);
    }

    public MonitorOption? SpecificMonitor
    {
        get => _specificMonitor;
        set => SetField(ref _specificMonitor, value);
    }

    public WindowPresentation Presentation
    {
        get => _presentation;
        set => SetField(ref _presentation, value);
    }

    public RoutingOverride ToOverride() => new()
    {
        Target = Target == MonitorTarget.SpecificMonitor && SpecificMonitor is null ? MonitorTarget.GameMonitor : Target,
        SpecificMonitor = Target == MonitorTarget.SpecificMonitor ? SpecificMonitor?.Reference : null,
        Presentation = Presentation,
    };

    public static OverrideRowViewModel From(RoutingOverride value, IList<MonitorOption> options, string platform, string gameId = "", string gameTitle = "")
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(options);
        MonitorOption? option = null;
        if (value.SpecificMonitor is { } reference)
        {
            option = options.FirstOrDefault(o => string.Equals(o.Reference.DevicePath, reference.DevicePath, StringComparison.OrdinalIgnoreCase));
            if (option is null)
            {
                option = new MonitorOption($"{reference.FriendlyName} (not connected)", reference);
                options.Add(option);
            }
        }

        return new OverrideRowViewModel
        {
            GameId = gameId,
            GameTitle = gameTitle,
            Platform = platform,
            Target = value.Target,
            SpecificMonitor = option,
            Presentation = value.Presentation,
        };
    }
}

/// <summary>An editable custom emulator rule.</summary>
public sealed class EmulatorRowViewModel : ObservableObject
{
    public string Name { get; set; } = "My emulator";

    /// <summary>Comma-separated executable patterns.</summary>
    public string Patterns { get; set; } = "myemu*.exe";

    public FullscreenMethod Fullscreen { get; set; } = FullscreenMethod.Borderless;

    public FullscreenHotkey Hotkey { get; set; } = FullscreenHotkey.None;

    public bool Enabled { get; set; } = true;

    public static EmulatorRowViewModel From(EmulatorProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return new EmulatorRowViewModel
        {
            Name = profile.Name,
            Patterns = string.Join(", ", profile.ExecutablePatterns),
            Fullscreen = profile.Fullscreen,
            Hotkey = profile.Hotkey,
            Enabled = profile.Enabled,
        };
    }

    public EmulatorProfile ToProfile() => new()
    {
        Name = Name.Trim(),
        ExecutablePatterns = Patterns.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
        Fullscreen = Fullscreen,
        Hotkey = Hotkey,
        Enabled = Enabled,
    };
}
