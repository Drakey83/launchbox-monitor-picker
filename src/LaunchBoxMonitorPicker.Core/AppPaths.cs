namespace LaunchBoxMonitorPicker.Core;

/// <summary>Per-user locations under %APPDATA%\LaunchBoxMonitorPicker.</summary>
public sealed class AppPaths
{
    public const string AppFolderName = "LaunchBoxMonitorPicker";

    public AppPaths(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = root;
    }

    public string Root { get; }

    public string SettingsFile => Path.Combine(Root, "settings.json");

    public string LogDirectory => Path.Combine(Root, "logs");

    /// <summary>Records display-mode changes so they can be undone after a crash.</summary>
    public string ModeJournalFile => Path.Combine(Root, "pending-mode-restore.json");

    /// <summary>Exists while the game monitor is temporarily the primary display.</summary>
    public string PrimaryJournalFile => Path.Combine(Root, "pending-primary-restore.json");

    /// <summary>The version an update is installing, checked at the next start.</summary>
    public string PendingUpdateFile => Path.Combine(Root, "pending-update.txt");

    public static AppPaths ForCurrentUser() =>
        new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppFolderName));
}
