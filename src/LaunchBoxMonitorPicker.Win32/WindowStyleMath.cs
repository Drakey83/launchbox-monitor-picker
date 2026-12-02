using LaunchBoxMonitorPicker.Core.Settings;

namespace LaunchBoxMonitorPicker.Win32;

/// <summary>Pure helpers for window styles and key input, kept separate so they can be unit tested.</summary>
internal static class WindowStyleMath
{
    public const long WS_CAPTION = 0x00C00000;
    public const long WS_THICKFRAME = 0x00040000;
    public const long WS_MINIMIZEBOX = 0x00020000;
    public const long WS_MAXIMIZEBOX = 0x00010000;
    public const long WS_SYSMENU = 0x00080000;
    public const long WS_EX_DLGMODALFRAME = 0x00000001;
    public const long WS_EX_WINDOWEDGE = 0x00000100;
    public const long WS_EX_CLIENTEDGE = 0x00000200;
    public const long WS_EX_STATICEDGE = 0x00020000;
    public const long WS_EX_TOOLWINDOW = 0x00000080;

    public const ushort VK_CONTROL = 0x11;
    public const ushort VK_MENU = 0x12;
    public const ushort VK_RETURN = 0x0D;
    public const ushort VK_PRIOR = 0x21;
    public const ushort VK_F = 0x46;

    public static bool HasFrame(long style) => (style & (WS_CAPTION | WS_THICKFRAME)) != 0;

    /// <summary>Style with caption and borders removed (other bits untouched).</summary>
    public static long BorderlessStyle(long style) =>
        style & ~(WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU);

    /// <summary>Extended style with edge decorations removed.</summary>
    public static long BorderlessExStyle(long exStyle) =>
        exStyle & ~(WS_EX_DLGMODALFRAME | WS_EX_WINDOWEDGE | WS_EX_CLIENTEDGE | WS_EX_STATICEDGE);

    /// <summary>A single key event: virtual key, whether it is an extended key, and whether it is a release.</summary>
    public readonly record struct KeyEvent(ushort VirtualKey, bool Extended, bool KeyUp);

    /// <summary>Enter pressed and released (a dialog's default button).</summary>
    public static IReadOnlyList<KeyEvent> EnterKey { get; } = [new(VK_RETURN, false, false), new(VK_RETURN, false, true)];

    /// <summary>Presses modifiers, presses and releases the key, then releases modifiers in reverse order.</summary>
    public static IReadOnlyList<KeyEvent> KeySequence(FullscreenHotkey hotkey)
    {
        var (modifiers, key, extended) = hotkey switch
        {
            FullscreenHotkey.AltEnter => (new[] { VK_MENU }, VK_RETURN, false),
            FullscreenHotkey.F => (Array.Empty<ushort>(), VK_F, false),
            FullscreenHotkey.CtrlAltPageUp => (new[] { VK_CONTROL, VK_MENU }, VK_PRIOR, true),
            _ => (Array.Empty<ushort>(), (ushort)0, false),
        };

        if (key == 0)
        {
            return [];
        }

        var events = new List<KeyEvent>();
        events.AddRange(modifiers.Select(m => new KeyEvent(m, false, false)));
        events.Add(new KeyEvent(key, extended, false));
        events.Add(new KeyEvent(key, extended, true));
        events.AddRange(modifiers.Reverse().Select(m => new KeyEvent(m, false, true)));
        return events;
    }
}
