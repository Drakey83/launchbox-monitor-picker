using System.Diagnostics;
using System.Runtime.InteropServices;
using LaunchBoxMonitorPicker.Core.Platform;
using LaunchBoxMonitorPicker.Win32.Native;
using Microsoft.Extensions.Logging;
using static LaunchBoxMonitorPicker.Win32.Native.NativeMethods;

namespace LaunchBoxMonitorPicker.Win32;

/// <summary>Process snapshots via the Toolhelp API (which includes parent process ids).</summary>
public sealed class Win32ProcessService : IProcessService
{
    private static readonly nint InvalidHandle = -1;

    public IReadOnlyList<ProcessEntry> GetProcesses()
    {
        var snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snapshot == InvalidHandle || snapshot == 0)
        {
            return [];
        }

        try
        {
            var result = new List<ProcessEntry>(512);
            var entry = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
            if (!Process32First(snapshot, ref entry))
            {
                return result;
            }

            do
            {
                result.Add(new ProcessEntry((int)entry.th32ProcessID, (int)entry.th32ParentProcessID, entry.szExeFile ?? string.Empty));
            }
            while (Process32Next(snapshot, ref entry));

            return result;
        }
        finally
        {
            CloseHandle(snapshot);
        }
    }

    public string? GetExecutablePath(int processId)
    {
        var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)processId);
        if (handle == 0)
        {
            return null;
        }

        try
        {
            var buffer = new char[1024];
            var size = (uint)buffer.Length;
            return QueryFullProcessImageName(handle, 0, buffer, ref size) ? new string(buffer, 0, (int)size) : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    public DateTimeOffset? GetStartTime(int processId)
    {
        var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)processId);
        if (handle == 0)
        {
            return null;
        }

        try
        {
            return GetProcessTimes(handle, out var created, out _, out _, out _)
                ? DateTimeOffset.FromFileTime(created).ToUniversalTime()
                : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }
}

/// <summary>Starts executables (used to start LaunchBox).</summary>
public sealed class Win32ProcessLauncher : IProcessLauncher
{
    private readonly ILogger<Win32ProcessLauncher> _logger;

    public Win32ProcessLauncher(ILogger<Win32ProcessLauncher> logger) => _logger = logger;

    public int? Start(string executablePath, string arguments, string workingDirectory)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(executablePath, arguments)
            {
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
            });
            return process?.Id;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            _logger.LogError(ex, "Could not start {Exe}", executablePath);
            return null;
        }
    }
}
