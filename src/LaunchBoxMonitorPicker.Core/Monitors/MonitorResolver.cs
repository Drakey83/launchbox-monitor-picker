namespace LaunchBoxMonitorPicker.Core.Monitors;

/// <summary>How a <see cref="MonitorRef"/> was matched to an attached monitor.</summary>
public enum MonitorMatchKind
{
    /// <summary>The exact device path is attached.</summary>
    Exact,

    /// <summary>The same model (EDID manufacturer and product) is attached on a different port.</summary>
    SameModel,

    /// <summary>No monitor was configured; the primary monitor is used.</summary>
    NotConfigured,

    /// <summary>The configured monitor is missing; the primary monitor is used instead.</summary>
    FallbackToPrimary,
}

public sealed record MonitorResolution(MonitorInfo Monitor, MonitorMatchKind Kind)
{
    public bool IsFallback => Kind == MonitorMatchKind.FallbackToPrimary;
}

/// <summary>Finds the attached monitor a stored <see cref="MonitorRef"/> refers to.</summary>
public static class MonitorResolver
{
    /// <summary>
    /// Resolves <paramref name="reference"/> against the attached monitors. Never throws for a
    /// missing monitor: falls back to the primary (or first) monitor. Returns null only when no
    /// monitors are attached at all.
    /// </summary>
    public static MonitorResolution? Resolve(MonitorRef? reference, IReadOnlyList<MonitorInfo> monitors)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        if (monitors.Count == 0)
        {
            return null;
        }

        var primary = monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
        if (reference is null || string.IsNullOrWhiteSpace(reference.DevicePath))
        {
            return new MonitorResolution(primary, MonitorMatchKind.NotConfigured);
        }

        var exact = monitors.FirstOrDefault(m =>
            string.Equals(m.DevicePath, reference.DevicePath, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
        {
            return new MonitorResolution(exact, MonitorMatchKind.Exact);
        }

        var sameModel = FindUniqueSameModel(reference, monitors);
        if (sameModel is not null)
        {
            return new MonitorResolution(sameModel, MonitorMatchKind.SameModel);
        }

        return new MonitorResolution(primary, MonitorMatchKind.FallbackToPrimary);
    }

    /// <summary>
    /// Matches by EDID model when exactly one attached monitor is that model, so a monitor moved
    /// to another port is still found. Two identical monitors are ambiguous and never matched.
    /// </summary>
    private static MonitorInfo? FindUniqueSameModel(MonitorRef reference, IReadOnlyList<MonitorInfo> monitors)
    {
        if (string.IsNullOrEmpty(reference.EdidManufacturer) || string.IsNullOrEmpty(reference.EdidProductCode))
        {
            return null;
        }

        var candidates = monitors
            .Where(m =>
                string.Equals(m.EdidManufacturer, reference.EdidManufacturer, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(m.EdidProductCode, reference.EdidProductCode, StringComparison.OrdinalIgnoreCase))
            .ToList();

        return candidates.Count == 1 ? candidates[0] : null;
    }
}
