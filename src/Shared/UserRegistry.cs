// Compiled into the LaunchBox plugin and its loader (linked file). They target .NET Core 3.1, where the
// managed Registry class is a separate package; the plugin must not ship extra DLLs into LaunchBox, so
// the two values it needs are read with RegGetValue directly.
using System.Runtime.InteropServices;
using System.Text;

namespace LaunchBoxMonitorPicker.Core.Ipc;

/// <summary>Reads values under HKEY_CURRENT_USER. Never throws; a missing value is null.</summary>
internal static class UserRegistry
{
    private static readonly IntPtr CurrentUser = new(unchecked((int)0x80000001));
    private const int RrfRtRegSz = 0x00000002;
    private const int RrfRtRegDword = 0x00000010;
    private const int ErrorSuccess = 0;
    private const int ErrorMoreData = 234;

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegGetValueW")]
    private static extern int RegGetValueString(IntPtr key, string subKey, string value, int flags, IntPtr type, StringBuilder? data, ref int size);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegGetValueW")]
    private static extern int RegGetValueDword(IntPtr key, string subKey, string value, int flags, IntPtr type, out int data, ref int size);

    public static string? ReadString(string subKey, string value)
    {
        try
        {
            var size = 0;
            var result = RegGetValueString(CurrentUser, subKey, value, RrfRtRegSz, IntPtr.Zero, null, ref size);
            if ((result != ErrorSuccess && result != ErrorMoreData) || size <= 2)
            {
                return null;
            }

            var buffer = new StringBuilder(size / 2);
            result = RegGetValueString(CurrentUser, subKey, value, RrfRtRegSz, IntPtr.Zero, buffer, ref size);
            return result == ErrorSuccess ? buffer.ToString() : null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    public static int? ReadDword(string subKey, string value)
    {
        try
        {
            var size = sizeof(int);
            return RegGetValueDword(CurrentUser, subKey, value, RrfRtRegDword, IntPtr.Zero, out var data, ref size) == ErrorSuccess ? data : null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }
}
