using System.Runtime.InteropServices;
using LaunchBoxMonitorPicker.Core.Geometry;
using LaunchBoxMonitorPicker.Core.Platform;
using LaunchBoxMonitorPicker.Core.Settings;
using LaunchBoxMonitorPicker.Win32.Native;
using Microsoft.Extensions.Logging;
using static LaunchBoxMonitorPicker.Win32.Native.NativeMethods;

namespace LaunchBoxMonitorPicker.Win32;

/// <summary>
/// Window enumeration and manipulation. Calls that could block on a hung target window are either
/// asynchronous (SWP_ASYNCWINDOWPOS, ShowWindowAsync) or run with a timeout.
/// </summary>
public sealed class Win32WindowService : IWindowService
{
    private static readonly TimeSpan BlockingCallTimeout = TimeSpan.FromMilliseconds(750);
    private readonly ILogger<Win32WindowService> _logger;

    public Win32WindowService(ILogger<Win32WindowService> logger) => _logger = logger;

    public IReadOnlyList<WindowInfo> GetTopLevelWindows()
    {
        var foreground = GetForegroundWindow();
        var handles = new List<nint>();
        EnumWindows((h, _) =>
        {
            handles.Add(h);
            return true;
        }, 0);

        var result = new List<WindowInfo>(handles.Count);
        foreach (var handle in handles)
        {
            var info = Describe(handle, foreground);
            if (info is not null)
            {
                result.Add(info);
            }
        }

        return result;
    }

    public WindowInfo? GetWindow(nint handle) => IsWindow(handle) ? Describe(handle, GetForegroundWindow()) : null;

    public bool SetBounds(nint handle, PixelRect bounds)
    {
        if (!IsWindow(handle))
        {
            return false;
        }

        // SWP_ASYNCWINDOWPOS posts the request to the window's thread, so a hung emulator cannot block us.
        var ok = SetWindowPos(
            handle, 0, bounds.X, bounds.Y, bounds.Width, bounds.Height,
            SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_FRAMECHANGED | SWP_ASYNCWINDOWPOS);
        if (!ok)
        {
            _logger.LogDebug("SetWindowPos failed for {Handle:X}: error {Error}", handle, Marshal.GetLastWin32Error());
        }

        return ok;
    }

    public bool ShowNormal(nint handle) => IsWindow(handle) && ShowWindowAsync(handle, SW_RESTORE);

    public bool Maximize(nint handle) => IsWindow(handle) && ShowWindowAsync(handle, SW_MAXIMIZE);

    public bool RemoveFrame(nint handle)
    {
        if (!IsWindow(handle) || IsHungAppWindow(handle))
        {
            return false;
        }

        // SetWindowLongPtr sends WM_STYLECHANGING synchronously; guard against a hung window with a timeout.
        return RunWithTimeout(() =>
        {
            var style = (long)GetWindowLongPtr(handle, GWL_STYLE);
            var exStyle = (long)GetWindowLongPtr(handle, GWL_EXSTYLE);
            SetWindowLongPtr(handle, GWL_STYLE, (nint)WindowStyleMath.BorderlessStyle(style));
            SetWindowLongPtr(handle, GWL_EXSTYLE, (nint)WindowStyleMath.BorderlessExStyle(exStyle));
            return true;
        });
    }

    public bool SendHotkey(nint handle, FullscreenHotkey hotkey)
    {
        var sequence = WindowStyleMath.KeySequence(hotkey);
        if (sequence.Count == 0 || !IsWindow(handle) || IsHungAppWindow(handle))
        {
            return false;
        }

        if (!EnsureForeground(handle))
        {
            _logger.LogDebug("Could not bring {Handle:X} to the foreground; not sending {Hotkey}", handle, hotkey);
            return false;
        }

        var inputs = sequence.Select(e => new INPUT
        {
            type = INPUT_KEYBOARD,
            u = new INPUTUNION
            {
                ki = new KEYBDINPUT
                {
                    wVk = e.VirtualKey,
                    wScan = (ushort)MapVirtualKey(e.VirtualKey, 0),
                    dwFlags = (e.Extended ? KEYEVENTF_EXTENDEDKEY : 0) | (e.KeyUp ? KEYEVENTF_KEYUP : 0),
                },
            },
        }).ToArray();

        var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        return sent == inputs.Length;
    }

    private static bool EnsureForeground(nint handle)
    {
        if (GetForegroundWindow() == handle)
        {
            return true;
        }

        // Windows only lets the foreground thread change the foreground window. Attaching our input
        // queue to the current foreground thread is the documented way around that for a helper.
        var foregroundThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        var currentThread = GetCurrentThreadId();
        var attached = foregroundThread != 0 && foregroundThread != currentThread &&
                       AttachThreadInput(currentThread, foregroundThread, true);
        try
        {
            BringWindowToTop(handle);
            SetForegroundWindow(handle);
        }
        finally
        {
            if (attached)
            {
                AttachThreadInput(currentThread, foregroundThread, false);
            }
        }

        return GetForegroundWindow() == handle;
    }

    private bool RunWithTimeout(Func<bool> action)
    {
        var task = Task.Run(action);
        try
        {
            if (task.Wait(BlockingCallTimeout))
            {
                return task.Result;
            }

            _logger.LogWarning("Window call timed out after {Timeout} ms; the window may be hung", BlockingCallTimeout.TotalMilliseconds);
            return false;
        }
        catch (AggregateException ex)
        {
            _logger.LogWarning(ex.InnerException, "Window call failed");
            return false;
        }
    }

    private static WindowInfo? Describe(nint handle, nint foreground)
    {
        if (!GetWindowRect(handle, out var rect))
        {
            return null;
        }

        GetWindowThreadProcessId(handle, out var pid);
        var style = (long)GetWindowLongPtr(handle, GWL_STYLE);
        var exStyle = (long)GetWindowLongPtr(handle, GWL_EXSTYLE);
        var cloaked = DwmGetWindowAttribute(handle, DWMWA_CLOAKED, out var cloakedValue, sizeof(int)) == 0 && cloakedValue != 0;

        return new WindowInfo
        {
            Handle = handle,
            ProcessId = (int)pid,
            ClassName = ReadString(handle, GetClassName, 256),
            Title = ReadString(handle, GetWindowText, 512),
            Bounds = PixelRect.FromEdges(rect.left, rect.top, rect.right, rect.bottom),
            IsVisible = IsWindowVisible(handle) && !cloaked,
            IsMinimized = IsIconic(handle),
            IsMaximized = IsZoomed(handle),
            IsOwned = NativeMethods.GetWindow(handle, GW_OWNER) != 0,
            IsToolWindow = (exStyle & WindowStyleMath.WS_EX_TOOLWINDOW) != 0,
            HasFrame = WindowStyleMath.HasFrame(style),
            IsForeground = handle == foreground,
        };
    }

    private static string ReadString(nint handle, Func<nint, char[], int, int> reader, int capacity)
    {
        var buffer = new char[capacity];
        var length = reader(handle, buffer, buffer.Length);
        return length > 0 ? new string(buffer, 0, length) : string.Empty;
    }
}
