namespace LaunchBoxMonitorPicker.Core.Frontend;

public enum ExoDosBoxMode
{
    /// <summary>Not an eXo collection, or eXo has no fullscreen/windowed choice recorded.</summary>
    NotApplicable,
    Fullscreen,
    Windowed,
}

/// <summary>
/// eXo's own fullscreen/windowed choice for DOSBox. eXo's setup records it as eXo\util\FULL.SEL or
/// eXo\util\WIN.SEL, and its launch scripts apply it before every game. With a separate game monitor,
/// windowed is needed: DOSBox's own fullscreen (SDL 1.2) always uses the primary display and changes
/// its resolution, so the game would appear on the main screen. In windowed mode the app opens the
/// game on the game monitor and fills it. This changes the same files eXo's setup changes.
/// </summary>
public static class ExoDisplayMode
{
    private const string FullscreenFile = "FULL.SEL";
    private const string WindowedFile = "WIN.SEL";

    /// <summary>eXo's setup writes the output of "echo >" into the file; mirror it exactly.</summary>
    private const string MarkerContent = "ECHO is off.\r\n";

    public static string UtilDirectory(LaunchBoxInstall install)
    {
        ArgumentNullException.ThrowIfNull(install);
        return Path.Combine(install.Directory, "eXo", "util");
    }

    public static ExoDosBoxMode Get(LaunchBoxInstall install)
    {
        var util = UtilDirectory(install);
        if (File.Exists(Path.Combine(util, WindowedFile)))
        {
            return ExoDosBoxMode.Windowed;
        }

        return File.Exists(Path.Combine(util, FullscreenFile)) ? ExoDosBoxMode.Fullscreen : ExoDosBoxMode.NotApplicable;
    }

    /// <summary>Switches an eXo collection between fullscreen and windowed DOSBox, as eXo's setup does.</summary>
    public static bool Set(LaunchBoxInstall install, ExoDosBoxMode mode)
    {
        if (mode == ExoDosBoxMode.NotApplicable || Get(install) == ExoDosBoxMode.NotApplicable)
        {
            return false;
        }

        var util = UtilDirectory(install);
        var (remove, create) = mode == ExoDosBoxMode.Windowed ? (FullscreenFile, WindowedFile) : (WindowedFile, FullscreenFile);
        try
        {
            File.Delete(Path.Combine(util, remove));
            File.WriteAllText(Path.Combine(util, create), MarkerContent);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
