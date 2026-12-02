using LaunchBoxMonitorPicker.Core.Geometry;
using LaunchBoxMonitorPicker.Core.Monitors;
using LaunchBoxMonitorPicker.Core.Platform;
using LaunchBoxMonitorPicker.Core.Settings;

namespace LaunchBoxMonitorPicker.Core.Tests.Fakes;

public static class TestMonitors
{
    public static MonitorInfo Make(
        string id,
        int x,
        int y,
        int width,
        int height,
        bool primary = false,
        string name = "",
        int refresh = 60,
        IReadOnlyList<DisplayMode>? modes = null) => new()
    {
        DevicePath = $@"\\?\DISPLAY#{id}#5&4cd58d0&0&UID{Math.Abs(id.GetHashCode(StringComparison.Ordinal)) % 10000}#{{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}}",
        GdiDeviceName = $@"\\.\DISPLAY_{id}",
        FriendlyName = name,
        Bounds = new PixelRect(x, y, width, height),
        WorkArea = new PixelRect(x, y, width, height - 40),
        IsPrimary = primary,
        CurrentMode = new DisplayMode(width, height, refresh),
        SupportedModes = modes ?? [new DisplayMode(width, height, refresh)],
    };

    /// <summary>The five-monitor layout the app was developed on, including a CRT.</summary>
    public static List<MonitorInfo> FiveMonitorSetup() =>
    [
        Make("ACR078B", 0, 0, 3440, 1440, primary: true, name: "XZ342CK"),
        Make("WAC1025", 3440, 0, 1920, 1200, name: "Cintiq 24HDT"),
        Make("DEL32B0", -1024, 617, 1024, 768, name: "DELL M781s", refresh: 85, modes:
        [
            new(640, 480, 60), new(640, 480, 85), new(800, 600, 85), new(1024, 768, 85), new(1280, 1024, 60), new(1600, 1200, 60),
        ]),
        Make("TCL0000", 3459, -2160, 3840, 2160, name: "55S405"),
        Make("CRXED00", 899, 1440, 2560, 720, name: "XENEON EDGE"),
    ];
}

public sealed class FakeMonitorService : IMonitorService
{
    public List<MonitorInfo> Monitors { get; set; } = [];

    public IReadOnlyList<MonitorInfo> GetMonitors() => Monitors.ToList();
}

public sealed class FakeProcessService : IProcessService
{
    public List<ProcessEntry> Processes { get; } = [];

    public Dictionary<int, string> Paths { get; } = [];

    public Dictionary<int, DateTimeOffset> StartTimes { get; } = [];

    public void Add(int pid, int parent, string path, DateTimeOffset started)
    {
        Processes.Add(new ProcessEntry(pid, parent, Path.GetFileName(path)));
        Paths[pid] = path;
        StartTimes[pid] = started;
    }

    public void Kill(int pid) => Processes.RemoveAll(p => p.ProcessId == pid);

    public IReadOnlyList<ProcessEntry> GetProcesses() => Processes.ToList();

    public string? GetExecutablePath(int processId) => Paths.TryGetValue(processId, out var p) ? p : null;

    public DateTimeOffset? GetStartTime(int processId) => StartTimes.TryGetValue(processId, out var t) ? t : null;
}

public sealed class FakeWindowService : IWindowService
{
    private readonly Dictionary<nint, WindowInfo> _windows = [];

    public List<string> Calls { get; } = [];

    /// <summary>When false, SetBounds is accepted but the window does not move (a stuck/hung window).</summary>
    public bool MovesTakeEffect { get; set; } = true;

    /// <summary>When true, windows move but keep their size (SDL 1.2 emulators lock their window size).</summary>
    public bool SizeLocked { get; set; }

    /// <summary>Simulates the emulator reacting to a fullscreen hotkey. Return the window's new bounds, or null to ignore.</summary>
    public Func<WindowInfo, FullscreenHotkey, PixelRect?>? OnHotkey { get; set; }

    public bool HotkeyDelivered { get; set; } = true;

    public void Add(WindowInfo window) => _windows[window.Handle] = window;

    public void Remove(nint handle) => _windows.Remove(handle);

    public WindowInfo Get(nint handle) => _windows[handle];

    public void Update(nint handle, Func<WindowInfo, WindowInfo> change) => _windows[handle] = change(_windows[handle]);

    public IReadOnlyList<WindowInfo> GetTopLevelWindows() => _windows.Values.ToList();

    public WindowInfo? GetWindow(nint handle) => _windows.TryGetValue(handle, out var w) ? w : null;

    public bool SetBounds(nint handle, PixelRect bounds)
    {
        Calls.Add($"SetBounds {handle} {bounds}");
        if (!_windows.ContainsKey(handle))
        {
            return false;
        }

        if (MovesTakeEffect)
        {
            Update(handle, w => w with
            {
                Bounds = SizeLocked ? bounds with { Width = w.Bounds.Width, Height = w.Bounds.Height } : bounds,
                IsMaximized = false,
                IsMinimized = false,
            });
        }

        return true;
    }

    public bool ShowNormal(nint handle)
    {
        Calls.Add($"ShowNormal {handle}");
        if (_windows.ContainsKey(handle))
        {
            Update(handle, w => w with { IsMaximized = false, IsMinimized = false });
        }

        return true;
    }

    public bool Raise(nint handle)
    {
        Calls.Add($"Raise {handle}");
        return true;
    }

    public bool SetTopmost(nint handle, bool topmost)
    {
        Calls.Add($"Topmost {handle} {topmost}");
        if (_windows.ContainsKey(handle))
        {
            Update(handle, w => w with { IsTopmost = topmost });
        }

        return true;
    }

    public bool Maximize(nint handle)
    {
        Calls.Add($"Maximize {handle}");
        return true;
    }

    public bool RemoveFrame(nint handle)
    {
        Calls.Add($"RemoveFrame {handle}");
        if (_windows.ContainsKey(handle))
        {
            Update(handle, w => w with { HasFrame = false });
        }

        return true;
    }

    public bool SendHotkey(nint handle, FullscreenHotkey hotkey)
    {
        Calls.Add($"Hotkey {handle} {hotkey}");
        if (!HotkeyDelivered || !_windows.TryGetValue(handle, out var window))
        {
            return false;
        }

        var result = OnHotkey?.Invoke(window, hotkey);
        if (result is { } bounds)
        {
            Update(handle, w => w with { Bounds = bounds });
        }

        return true;
    }

    /// <summary>What a dialog does when Enter is pressed in it (default: closes).</summary>
    public Action<nint>? OnEnter { get; set; }

    public bool PressEnter(nint handle)
    {
        Calls.Add($"Enter {handle}");
        if (OnEnter is null)
        {
            _windows.Remove(handle);
        }
        else
        {
            OnEnter(handle);
        }

        return true;
    }
}

public sealed class FakeBackdropService : IBackdropService
{
    public List<(PixelRect Bounds, nint Above)> Shown { get; } = [];

    public int Hidden { get; private set; }

    public int Visible => Shown.Count - Hidden;

    public IDisposable Show(PixelRect bounds, nint gameWindow)
    {
        Shown.Add((bounds, gameWindow));
        return new Token(this);
    }

    private sealed class Token(FakeBackdropService owner) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                owner.Hidden++;
            }
        }
    }
}

public sealed class FakeDisplayModeService : IDisplayModeService
{
    public List<string> Calls { get; } = [];

    public bool Accept { get; set; } = true;

    public bool TrySetMode(string gdiDeviceName, DisplayMode mode)
    {
        Calls.Add($"Set {gdiDeviceName} {mode}");
        return Accept;
    }

    public bool RestoreDefaultMode(string gdiDeviceName)
    {
        Calls.Add($"RestoreDefault {gdiDeviceName}");
        return true;
    }
}

public sealed class FakeNotifications : INotificationService
{
    public List<(string Title, string Message, NotificationLevel Level)> Shown { get; } = [];

    public void Notify(string title, string message, NotificationLevel level = NotificationLevel.Info) =>
        Shown.Add((title, message, level));
}

public sealed class FakeProcessLauncher : IProcessLauncher
{
    public List<string> Started { get; } = [];

    public Func<string, int?> OnStart { get; set; } = _ => 4242;

    public int? Start(string executablePath, string arguments, string workingDirectory)
    {
        Started.Add(executablePath);
        return OnStart(executablePath);
    }
}

/// <summary>A temporary directory deleted on dispose.</summary>
public sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "lbmp-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public string CreateFile(string relative, string content = "x")
    {
        var full = Combine(relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // Best effort.
        }
    }
}
