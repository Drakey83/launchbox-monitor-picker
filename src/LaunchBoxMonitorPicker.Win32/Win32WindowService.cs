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

    public bool Raise(nint handle) =>
        IsWindow(handle) && SetWindowPos(handle, 0 /* HWND_TOP */, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);

    public bool SetTopmost(nint handle, bool topmost) =>
        IsWindow(handle) && SetWindowPos(handle, topmost ? -1 /* HWND_TOPMOST */ : -2 /* HWND_NOTOPMOST */, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);

    public bool ShowNormal(nint handle) => IsWindow(handle) && ShowWindowAsync(handle, SW_RESTORE);

    public bool Maximize(nint handle) => IsWindow(handle) && ShowWindowAsync(handle, SW_MAXIMIZE);

    public bool RemoveFrame(nint handle)
    {
        if (!IsWindow(handle) || IsHungAppWindow(handle))
        {
            return false;
        }

        // SetWindowLongPtr sends WM_STYLECHANGING synchronously, and an emulator that is still starting
        // up can take a while to answer. Do it on a worker thread and never wait for it: the routing
        // tick carries on, and a later move picks up the new frame (SWP_FRAMECHANGED).
        _ = Task.Run(() =>
        {
            try
            {
                var style = (long)GetWindowLongPtr(handle, GWL_STYLE);
                var exStyle = (long)GetWindowLongPtr(handle, GWL_EXSTYLE);
                SetWindowLongPtr(handle, GWL_STYLE, (nint)WindowStyleMath.BorderlessStyle(style));
                SetWindowLongPtr(handle, GWL_EXSTYLE, (nint)WindowStyleMath.BorderlessExStyle(exStyle));
                SetWindowPos(handle, 0, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED | SWP_ASYNCWINDOWPOS);
            }
            catch (Exception ex) when (ex is ExternalException or InvalidOperationException)
            {
                _logger.LogDebug(ex, "Removing the frame of {Handle:X} failed", handle);
            }
        });
        return true;
    }

    /// <summary>
    /// Makes one of our own windows a backdrop: never activated, click-through, not in Alt+Tab.
    /// Then sizes it to <paramref name="bounds"/> and puts it directly below <paramref name="gameWindow"/>.
    /// </summary>
    public static void ConfigureBackdrop(nint backdrop, nint gameWindow, PixelRect bounds)
    {
        const long WS_EX_NOACTIVATE = 0x08000000;
        const long WS_EX_TRANSPARENT = 0x00000020;
        var exStyle = (long)GetWindowLongPtr(backdrop, GWL_EXSTYLE);
        SetWindowLongPtr(backdrop, GWL_EXSTYLE, (nint)(exStyle | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WindowStyleMath.WS_EX_TOOLWINDOW));

        // hWndInsertAfter = game window places the backdrop immediately below it in the z-order.
        SetWindowPos(backdrop, gameWindow, bounds.X, bounds.Y, bounds.Width, bounds.Height, SWP_NOACTIVATE | SWP_FRAMECHANGED | SWP_NOOWNERZORDER);
    }

    public bool SendHotkey(nint handle, FullscreenHotkey hotkey) => SendKeys(handle, WindowStyleMath.KeySequence(hotkey), hotkey.ToString());

    public bool PressEnter(nint handle) => SendKeys(handle, WindowStyleMath.EnterKey, "Enter");

    private bool SendKeys(nint handle, IReadOnlyList<WindowStyleMath.KeyEvent> sequence, string what)
    {
        if (sequence.Count == 0 || !IsWindow(handle) || IsHungAppWindow(handle))
        {
            return false;
        }

        if (!EnsureForeground(handle))
        {
            _logger.LogDebug("Could not bring {Handle:X} to the foreground; not sending {Keys}", handle, what);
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
            Title = ReadString(handle, InternalGetWindowText, 512),
            Bounds = PixelRect.FromEdges(rect.left, rect.top, rect.right, rect.bottom),
            IsVisible = IsWindowVisible(handle) && !cloaked,
            IsMinimized = IsIconic(handle),
            IsMaximized = IsZoomed(handle),
            IsOwned = NativeMethods.GetWindow(handle, GW_OWNER) != 0,
            IsToolWindow = (exStyle & WindowStyleMath.WS_EX_TOOLWINDOW) != 0,
            HasFrame = WindowStyleMath.HasFrame(style),
            IsTopmost = (exStyle & 0x8 /* WS_EX_TOPMOST */) != 0,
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
