namespace LaunchBoxMonitorPicker.Core.Updates;

public enum PendingUpdateOutcome
{
    /// <summary>No update was started.</summary>
    None,

    /// <summary>The app now runs the version the update installed.</summary>
    Installed,

    /// <summary>The installer ran but the app still has an older version (for example, a file was in use).</summary>
    Failed,
}

/// <summary>
/// Remembers which version an update is installing, so the next start can tell whether it worked.
/// The installer runs silently after the app exits, so without this a failed update goes unnoticed.
/// </summary>
public static class PendingUpdate
{
    public static void Record(string path, SemanticVersion expected)
    {
        ArgumentNullException.ThrowIfNull(expected);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, expected.ToString());
    }

    /// <summary>Reads and clears the record. Returns what happened and the version that was being installed.</summary>
    public static (PendingUpdateOutcome Outcome, SemanticVersion? Expected) Check(string path, SemanticVersion? current)
    {
        if (!File.Exists(path))
        {
            return (PendingUpdateOutcome.None, null);
        }

        string text;
        try
        {
            text = File.ReadAllText(path);
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (PendingUpdateOutcome.None, null);
        }

        var expected = SemanticVersion.TryParse(text);
        if (expected is null || current is null)
        {
            return (PendingUpdateOutcome.None, expected);
        }

        return (current >= expected ? PendingUpdateOutcome.Installed : PendingUpdateOutcome.Failed, expected);
    }
}
