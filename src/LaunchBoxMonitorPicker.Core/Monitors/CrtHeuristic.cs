namespace LaunchBoxMonitorPicker.Core.Monitors;

/// <summary>
/// Suggests which monitor is likely a CRT. This is only a hint shown in the wizard; it never
/// selects anything on its own.
/// </summary>
public static class CrtHeuristic
{
    /// <summary>Highest resolution (in pixels) a consumer CRT typically offers (2048x1536).</summary>
    private const long MaxCrtPixels = 2048L * 1536;

    /// <summary>Scores how CRT-like a monitor is. 0 means "no reason to think so".</summary>
    public static int Score(MonitorInfo monitor)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        var score = 0;
        var max = monitor.MaxMode;

        if (max.Width > 0 && max.Height > 0 && IsFourByThree(max.Width, max.Height))
        {
            score += 2;
        }

        if (max.Pixels > 0 && max.Pixels <= MaxCrtPixels)
        {
            score += 2;
        }

        // CRTs commonly advertise refresh rates above 60 Hz at low resolutions (75/85/100 Hz)
        // and low "VGA-era" modes such as 640x480 or 320x240-derived ones.
        if (monitor.SupportedModes.Any(m => m.Width <= 640 && m.Height <= 480 && m.RefreshHz >= 75))
        {
            score += 1;
        }

        if (monitor.FriendlyName.Contains("CRT", StringComparison.OrdinalIgnoreCase) ||
            monitor.FriendlyName.Contains("Trinitron", StringComparison.OrdinalIgnoreCase) ||
            monitor.FriendlyName.Contains("PVM", StringComparison.OrdinalIgnoreCase) ||
            monitor.FriendlyName.Contains("BVM", StringComparison.OrdinalIgnoreCase))
        {
            score += 3;
        }

        return score;
    }

    /// <summary>
    /// Returns the single most CRT-like monitor, or null when nothing stands out (for example a
    /// single-monitor machine, or every monitor scores the same).
    /// </summary>
    public static MonitorInfo? SuggestLikelyCrt(IReadOnlyList<MonitorInfo> monitors)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        if (monitors.Count < 2)
        {
            return null;
        }

        var scored = monitors.Select(m => (Monitor: m, Score: Score(m))).OrderByDescending(x => x.Score).ToList();
        var best = scored[0];
        if (best.Score < 3 || scored[1].Score == best.Score)
        {
            return null;
        }

        return best.Monitor;
    }

    private static bool IsFourByThree(int width, int height)
    {
        // 5:4 (1280x1024) is also common on CRTs; accept the range 1.25..1.34.
        var ratio = (double)width / height;
        return ratio is >= 1.24 and <= 1.34;
    }
}
