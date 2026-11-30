using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using LaunchBoxMonitorPicker.Core.Monitors;
using LaunchBoxMonitorPicker.Core.Platform;
using Microsoft.Extensions.Logging;

namespace LaunchBoxMonitorPicker.Win32;

/// <summary>
/// Runs the native window-creation hook (native/hook) while a game starts and runs, so every window
/// the game creates (and its console) is created on the game monitor and never appears elsewhere.
/// <list type="bullet">
/// <item>Starts lbmp_hookhost.exe for x86 and x64 (Windows loads a hook DLL only into processes of the
/// same bitness) and waits until both report the hook installed.</item>
/// <item>Publishes the game monitor in the shared block Local\LBMP_LaunchTarget for console hosts. The
/// block stays open for the whole session; its "created before" deadline limits which console
/// windows are placed.</item>
/// <item>Stop removes the hook (the hosts exit) and closes the block. The hosts also exit by themselves
/// if this app exits.</item>
/// </list>
/// </summary>
public sealed class WindowCreationGuard : IWindowCreationGuard, IDisposable
{
    public const string SharedBlockName = @"Local\LBMP_LaunchTarget";
    private const uint Magic = 0x504D424C; // "LBMP"

    /// <summary>Console windows created within this time after a launch are placed on the game monitor.</summary>
    public static readonly TimeSpan ConsoleWindowDeadline = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(3);

    private readonly string _hookDirectory;
    private readonly string? _cacheRoot;
    private readonly ILogger<WindowCreationGuard> _logger;
    private string? _runDirectory;
    private readonly object _gate = new();
    private MemoryMappedFile? _block;
    private EventWaitHandle? _stop;
    private int _users;

    /// <param name="hookDirectory">Folder containing x86\ and x64\ with lbmp_hook.dll and lbmp_hookhost.exe.</param>
    /// <param name="logger">Log.</param>
    /// <param name="cacheRoot">Where the hook runs from (a private copy, see <see cref="HookFileCache"/>); null runs it in place.</param>
    public WindowCreationGuard(string hookDirectory, ILogger<WindowCreationGuard> logger, string? cacheRoot = null)
    {
        _hookDirectory = hookDirectory;
        _cacheRoot = cacheRoot;
        _logger = logger;
    }

    /// <summary>The folder the hook runs from: a private copy, so the installed files are never locked.</summary>
    private string RunDirectory()
    {
        if (_cacheRoot is null)
        {
            return _hookDirectory;
        }

        try
        {
            return _runDirectory ??= HookFileCache.Prepare(_hookDirectory, _cacheRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not copy the window hook to {Dir}; running it from the install folder", _cacheRoot);
            return _hookDirectory;
        }
    }

    public bool IsAvailable =>
        File.Exists(Path.Combine(_hookDirectory, "x64", "lbmp_hookhost.exe")) &&
        File.Exists(Path.Combine(_hookDirectory, "x86", "lbmp_hookhost.exe"));

    public bool Start(MonitorInfo target)
    {
        ArgumentNullException.ThrowIfNull(target);
        lock (_gate)
        {
            if (_users > 0)
            {
                _users++;
                PublishTarget(target);
                return true;
            }

            if (!IsAvailable)
            {
                _logger.LogWarning("Window-creation hook not found in {Dir}; games are moved after they open instead", _hookDirectory);
                return false;
            }

            try
            {
                PublishTarget(target);
                var id = Guid.NewGuid().ToString("N");
                _stop = new EventWaitHandle(false, EventResetMode.ManualReset, $@"Local\LBMP.HookStop.{id}");
                var allReady = true;
                foreach (var arch in new[] { "x86", "x64" })
                {
                    allReady &= StartHost(arch, id);
                }

                if (!allReady)
                {
                    _logger.LogWarning("The window-creation hook did not start for every architecture");
                }

                _users = 1;
                _logger.LogInformation("Window-creation hook active: game windows open on {Monitor}", target.DisplayLabel);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or WaitHandleCannotBeOpenedException)
            {
                _logger.LogError(ex, "Could not start the window-creation hook");
                StopCore();
                return false;
            }
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (_users == 0)
            {
                return;
            }

            _users--;
            if (_users == 0)
            {
                StopCore();
                _logger.LogInformation("Window-creation hook removed");
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _users = 0;
            StopCore();
        }
    }

    private bool StartHost(string arch, string id)
    {
        var directory = RunDirectory();
        var host = Path.Combine(directory, arch, "lbmp_hookhost.exe");
        var dll = Path.Combine(directory, arch, "lbmp_hook.dll");
        var readyName = $@"Local\LBMP.HookReady.{arch}.{id}";
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, readyName);
        var start = new ProcessStartInfo(host) { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add(dll);
        start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        start.ArgumentList.Add(readyName);
        start.ArgumentList.Add($@"Local\LBMP.HookStop.{id}");
        using var process = Process.Start(start);
        if (process is null)
        {
            return false;
        }

        var ok = ready.WaitOne(ReadyTimeout);
        if (!ok)
        {
            _logger.LogWarning("{Arch} hook host did not report ready (exit code {Code})", arch, process.HasExited ? process.ExitCode : -1);
        }

        return ok;
    }

    private void PublishTarget(MonitorInfo target)
    {
        _block ??= MemoryMappedFile.CreateOrOpen(SharedBlockName, 28, MemoryMappedFileAccess.ReadWrite);
        using var view = _block.CreateViewAccessor(0, 28);
        view.Write(4, target.Bounds.X);
        view.Write(8, target.Bounds.Y);
        view.Write(12, target.Bounds.Width);
        view.Write(16, target.Bounds.Height);
        view.Write(20, (ulong)(Environment.TickCount64 + (long)ConsoleWindowDeadline.TotalMilliseconds));
        view.Write(0, Magic); // written last: readers ignore the block until it is complete
    }

    private void StopCore()
    {
        _stop?.Set();
        _stop?.Dispose();
        _stop = null;
        _block?.Dispose();
        _block = null;
    }
}
