using System.Text.Json;
using LaunchBoxMonitorPicker.Core.Monitors;
using LaunchBoxMonitorPicker.Core.Platform;
using Microsoft.Extensions.Logging;

namespace LaunchBoxMonitorPicker.Core.Routing;

/// <summary>
/// Switches a monitor's display mode while a game runs and puts it back afterwards.
/// <list type="bullet">
/// <item>Changes are dynamic (not saved to the registry), so a reboot always restores the normal mode.</item>
/// <item>Before changing anything, the change is written to a journal file. If the app crashes,
/// <see cref="RecoverFromJournal"/> restores the mode on the next start.</item>
/// <item>Reference counted: if two games use the same monitor, it is restored when the last one exits.</item>
/// </list>
/// </summary>
public sealed class DisplayModeSwitcher
{
    private readonly IDisplayModeService _displayModes;
    private readonly IMonitorService _monitors;
    private readonly string _journalPath;
    private readonly ILogger<DisplayModeSwitcher> _logger;
    private readonly object _gate = new();
    private readonly Dictionary<string, JournalEntry> _active = new(StringComparer.OrdinalIgnoreCase);

    public DisplayModeSwitcher(IDisplayModeService displayModes, IMonitorService monitors, string journalPath, ILogger<DisplayModeSwitcher> logger)
    {
        _displayModes = displayModes;
        _monitors = monitors;
        _journalPath = journalPath;
        _logger = logger;
    }

    /// <summary>Switches <paramref name="monitor"/> to <paramref name="mode"/>. Returns true if a change is now in effect.</summary>
    public bool Apply(MonitorInfo monitor, DisplayMode mode)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        lock (_gate)
        {
            if (_active.TryGetValue(monitor.DevicePath, out var existing))
            {
                _active[monitor.DevicePath] = existing with { RefCount = existing.RefCount + 1 };
                return true;
            }

            if (monitor.CurrentMode == mode)
            {
                _logger.LogInformation("{Monitor} is already in {Mode}; no mode change needed", monitor.DisplayLabel, mode);
                return false;
            }

            var entry = new JournalEntry(monitor.DevicePath, monitor.GdiDeviceName, monitor.CurrentMode, 1);
            _active[monitor.DevicePath] = entry;
            WriteJournal();

            if (_displayModes.TrySetMode(monitor.GdiDeviceName, mode))
            {
                _logger.LogInformation("Switched {Monitor} to {Mode}", monitor.DisplayLabel, mode);
                return true;
            }

            _logger.LogWarning("Driver refused {Mode} on {Monitor}; leaving the mode unchanged", mode, monitor.DisplayLabel);
            _active.Remove(monitor.DevicePath);
            WriteJournal();
            return false;
        }
    }

    /// <summary>Releases one use of the monitor's mode change; restores the mode when the last user releases it.</summary>
    public void Release(string devicePath)
    {
        lock (_gate)
        {
            if (!_active.TryGetValue(devicePath, out var entry))
            {
                return;
            }

            if (entry.RefCount > 1)
            {
                _active[devicePath] = entry with { RefCount = entry.RefCount - 1 };
                return;
            }

            RestoreEntry(entry);
            _active.Remove(devicePath);
            WriteJournal();
        }
    }

    /// <summary>Restores every mode this instance changed (used on app exit).</summary>
    public void RestoreAll()
    {
        lock (_gate)
        {
            foreach (var entry in _active.Values.ToList())
            {
                RestoreEntry(entry);
            }

            _active.Clear();
            WriteJournal();
        }
    }

    /// <summary>Restores modes recorded by a previous run that did not exit cleanly. Call once at startup.</summary>
    public int RecoverFromJournal()
    {
        lock (_gate)
        {
            List<JournalEntry>? entries;
            try
            {
                if (!File.Exists(_journalPath))
                {
                    return 0;
                }

                entries = JsonSerializer.Deserialize<List<JournalEntry>>(File.ReadAllText(_journalPath));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Could not read display mode journal {Path}", _journalPath);
                entries = null;
            }

            var count = 0;
            foreach (var entry in entries ?? [])
            {
                _logger.LogWarning("Restoring display mode left over from a previous session on {Monitor}", entry.DevicePath);
                RestoreEntry(entry);
                count++;
            }

            TryDeleteJournal();
            return count;
        }
    }

    public bool IsActive(string devicePath)
    {
        lock (_gate)
        {
            return _active.ContainsKey(devicePath);
        }
    }

    private void RestoreEntry(JournalEntry entry)
    {
        // The GDI name can change if monitors were re-plugged; look it up again by device path.
        var gdiName = _monitors.GetMonitors()
            .FirstOrDefault(m => string.Equals(m.DevicePath, entry.DevicePath, StringComparison.OrdinalIgnoreCase))
            ?.GdiDeviceName ?? entry.GdiDeviceName;

        var restored = _displayModes.TrySetMode(gdiName, entry.OriginalMode) || _displayModes.RestoreDefaultMode(gdiName);
        if (restored)
        {
            _logger.LogInformation("Restored {Monitor} to {Mode}", entry.DevicePath, entry.OriginalMode);
        }
        else
        {
            _logger.LogError("Could not restore display mode on {Monitor}; Windows will restore it on the next sign-in", entry.DevicePath);
        }
    }

    private void WriteJournal()
    {
        try
        {
            if (_active.Count == 0)
            {
                TryDeleteJournal();
                return;
            }

            var directory = Path.GetDirectoryName(_journalPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(_journalPath, JsonSerializer.Serialize(_active.Values.ToList()));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not write display mode journal");
        }
    }

    private void TryDeleteJournal()
    {
        try
        {
            File.Delete(_journalPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not delete display mode journal");
        }
    }

    internal sealed record JournalEntry(string DevicePath, string GdiDeviceName, DisplayMode OriginalMode, int RefCount);
}
