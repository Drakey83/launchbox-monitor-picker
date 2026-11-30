using LaunchBoxMonitorPicker.Core.Monitors;
using LaunchBoxMonitorPicker.Core.Settings;

namespace LaunchBoxMonitorPicker.Core.Routing;

/// <summary>Where the override (if any) for a launch came from.</summary>
public enum OverrideSource
{
    None,
    Platform,
    Game,
}

/// <summary>What to do with one game launch.</summary>
public sealed record RoutePlan
{
    /// <summary>False when the game should be left where it opens.</summary>
    public bool ShouldRoute { get; init; }

    public string Reason { get; init; } = string.Empty;

    /// <summary>Target monitor (resolved now; re-resolved by device path when placing, in case a mode switch moved it).</summary>
    public MonitorInfo? Target { get; init; }

    public MonitorMatchKind MatchKind { get; init; }

    /// <summary>Windowed or fullscreen. Never <see cref="WindowPresentation.Default"/>.</summary>
    public WindowPresentation Presentation { get; init; } = WindowPresentation.Fullscreen;

    /// <summary>Display mode to switch the target monitor to while the game runs, if enabled.</summary>
    public MonitorModeSetting? ModeSwitch { get; init; }

    public OverrideSource OverrideSource { get; init; }

    public static RoutePlan DoNotRoute(string reason, OverrideSource source = OverrideSource.None) =>
        new() { ShouldRoute = false, Reason = reason, OverrideSource = source };
}

/// <summary>Turns settings, overrides and the attached monitors into a <see cref="RoutePlan"/>.</summary>
public static class RoutePlanner
{
    public static RoutePlan Plan(
        string gameId,
        string platform,
        AppSettings settings,
        IReadOnlyList<MonitorInfo> monitors)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(monitors);

        var (routingOverride, source) = FindOverride(gameId, platform, settings);
        if (routingOverride?.Target == MonitorTarget.DoNotMove)
        {
            return RoutePlan.DoNotRoute($"{source} override says do not move", source);
        }

        var reference = (routingOverride?.Target ?? MonitorTarget.GameMonitor) switch
        {
            MonitorTarget.FrontendMonitor => settings.FrontendMonitor,
            MonitorTarget.SpecificMonitor => routingOverride!.SpecificMonitor,
            _ => settings.GameMonitor,
        };

        var resolution = MonitorResolver.Resolve(reference, monitors);
        if (resolution is null)
        {
            return RoutePlan.DoNotRoute("No monitors detected", source);
        }

        var presentation = routingOverride?.Presentation is { } p && p != WindowPresentation.Default
            ? p
            : settings.DefaultPresentation;
        if (presentation == WindowPresentation.Default)
        {
            presentation = WindowPresentation.Fullscreen;
        }

        // Mode switches only apply to the monitor they were configured for, and never to a fallback
        // monitor (we must not change the primary monitor's mode because the CRT is unplugged).
        var modeSwitch = resolution.IsFallback ? null : settings.FindEnabledModeSetting(resolution.Monitor);

        return new RoutePlan
        {
            ShouldRoute = true,
            Target = resolution.Monitor,
            MatchKind = resolution.Kind,
            Presentation = presentation,
            ModeSwitch = modeSwitch,
            OverrideSource = source,
            Reason = resolution.IsFallback
                ? $"Configured monitor {reference} is missing; using primary monitor {resolution.Monitor.DisplayLabel}"
                : $"Routing to {resolution.Monitor.DisplayLabel}",
        };
    }

    private static (RoutingOverride? Override, OverrideSource Source) FindOverride(string gameId, string platform, AppSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(gameId))
        {
            var game = settings.GameOverrides.FirstOrDefault(g =>
                string.Equals(g.GameId, gameId, StringComparison.OrdinalIgnoreCase));
            if (game is not null)
            {
                return (game.Override, OverrideSource.Game);
            }
        }

        if (!string.IsNullOrWhiteSpace(platform))
        {
            var platformOverride = settings.PlatformOverrides.FirstOrDefault(p =>
                string.Equals(p.Platform.Trim(), platform.Trim(), StringComparison.OrdinalIgnoreCase));
            if (platformOverride is not null)
            {
                return (platformOverride.Override, OverrideSource.Platform);
            }
        }

        return (null, OverrideSource.None);
    }
}
