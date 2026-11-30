using Microsoft.Extensions.Logging;

namespace LaunchBoxMonitorPicker.Core.Settings;

/// <summary>
/// Holds the current settings in memory, persists every change, and tells listeners. Thread-safe:
/// the routing engine reads <see cref="Current"/> from background threads while the UI updates it.
/// </summary>
public sealed class SettingsService
{
    private readonly ISettingsStore _store;
    private readonly ILogger<SettingsService> _logger;
    private readonly object _gate = new();
    private AppSettings _current;

    public SettingsService(ISettingsStore store, ILogger<SettingsService> logger)
    {
        _store = store;
        _logger = logger;
        _current = store.Load();
    }

    /// <summary>Raised after a change is applied (old, new).</summary>
    public event EventHandler<(AppSettings Old, AppSettings New)>? Changed;

    public AppSettings Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    /// <summary>Applies <paramref name="change"/>, saves, and raises <see cref="Changed"/>. Returns false if saving failed (the change still applies in memory).</summary>
    public bool Update(Func<AppSettings, AppSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        AppSettings old;
        AppSettings updated;
        lock (_gate)
        {
            old = _current;
            updated = change(old);
            _current = updated;
        }

        var saved = true;
        try
        {
            _store.Save(updated);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not save settings");
            saved = false;
        }

        Changed?.Invoke(this, (old, updated));
        return saved;
    }
}
