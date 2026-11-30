// Compiled into both Core and the LaunchBox plugin (linked file). Base class library only.
namespace LaunchBoxMonitorPicker.Core.Ipc;

public static class PipeNames
{
    /// <summary>
    /// Local named pipe the helper listens on. Both ends use PipeOptions.CurrentUserOnly, so
    /// only processes of the same Windows user (and session) can connect.
    /// </summary>
    public const string LaunchEvents = "LaunchBoxMonitorPicker.LaunchEvents.v1";
}
