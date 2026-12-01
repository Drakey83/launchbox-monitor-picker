using System.Windows;
using System.Windows.Threading;
using LaunchBoxMonitorPicker.App.Services;
using LaunchBoxMonitorPicker.App.Views;
using LaunchBoxMonitorPicker.Core.Frontend;
using LaunchBoxMonitorPicker.Core.Ipc;
using LaunchBoxMonitorPicker.Core.Platform;
using LaunchBoxMonitorPicker.Core.Routing;
using LaunchBoxMonitorPicker.Core;
using LaunchBoxMonitorPicker.Core.Settings;
using LaunchBoxMonitorPicker.Core.Updates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LaunchBoxMonitorPicker.App;

public partial class App : Application
{
    /// <summary>
    /// Per-monitor DPI awareness (PerMonitorV2) for the whole process, set before WPF or WinForms create
    /// any window: every coordinate the app reads or sets is then in real pixels on every monitor.
    /// (It used to be in app.manifest; .NET 10's WinForms analyzer asks for code instead.)
    /// </summary>
    static App()
    {
        try
        {
            SetProcessDpiAwarenessContext(DpiAwarenessContextPerMonitorAwareV2);
        }
        catch (EntryPointNotFoundException)
        {
            // Windows 10 before 1703; the app requires a later version anyway.
        }
    }

    private static readonly nint DpiAwarenessContextPerMonitorAwareV2 = -4;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool SetProcessDpiAwarenessContext(nint value);

    private const string MutexName = @"Local\LaunchBoxMonitorPicker.SingleInstance";
    private const string ShowSettingsEventName = @"Local\LaunchBoxMonitorPicker.ShowSettings";

    private Mutex? _singleInstance;
    private EventWaitHandle? _showSettingsSignal;
    private ServiceProvider? _services;
    private ILogger<App>? _logger;
    private RoutingEngine? _engine;
    private LaunchEventPipeServer? _pipeServer;
    private TrayIcon? _tray;
    private SettingsWindow? _settingsWindow;
    private ITimer? _pluginRefreshTimer;
    private bool _shuttingDown;

    public static bool IsBackgroundStart { get; private set; }

    /// <summary>LaunchBox folder passed by the plugin when LaunchBox started this app.</summary>
    private static string? StartedByLaunchBoxDirectory { get; set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        IsBackgroundStart = e.Args.Contains("--background", StringComparer.OrdinalIgnoreCase) ||
                            e.Args.Contains(HelperRegistration.StartedByLaunchBoxArgument, StringComparer.OrdinalIgnoreCase);
        var dirIndex = Array.FindIndex(e.Args, a => a.Equals(HelperRegistration.LaunchBoxDirectoryArgument, StringComparison.OrdinalIgnoreCase));
        StartedByLaunchBoxDirectory = dirIndex >= 0 && dirIndex + 1 < e.Args.Length ? e.Args[dirIndex + 1] : null;

        _singleInstance = new Mutex(initiallyOwned: true, MutexName, out var isFirstInstance);
        if (!isFirstInstance)
        {
            // Already running: ask the running copy to show its settings, then quit.
            try
            {
                using var signal = EventWaitHandle.OpenExisting(ShowSettingsEventName);
                signal.Set();
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                // The other instance is still starting up.
            }

            Shutdown();
            return;
        }

        _services = Composition.Build();
        _logger = _services.GetRequiredService<ILogger<App>>();
        _logger.LogInformation("LaunchBox Monitor Picker {Version} starting", Composition.Version);
        HookUnhandledExceptions();

        // Undo any display mode a previous run left behind (for example after a crash or power loss).
        if (_services.GetRequiredService<PrimaryMonitorSwitcher>().RecoverFromJournal())
        {
            _logger.LogWarning("Restored the display layout left changed by a previous session");
        }

        var restored = _services.GetRequiredService<DisplayModeSwitcher>().RecoverFromJournal();
        if (restored > 0)
        {
            _logger.LogWarning("Restored {Count} display mode(s) left over from a previous session", restored);
        }

        var settings = _services.GetRequiredService<SettingsService>();
        Composition.ApplyLoggingLevel(settings.Current);
        RegisterWithPlugin(settings.Current);
        settings.Changed += OnSettingsChanged;

        _engine = _services.GetRequiredService<RoutingEngine>();
        _engine.GameLaunching += (_, message) =>
            settings.Update(s => s.WithRecentGame(new RecentGame { GameId = message.GameId, Title = message.GameTitle, Platform = message.Platform }));

        _tray = _services.GetRequiredService<TrayIcon>();
        _tray.OpenSettingsRequested += (_, _) => ShowSettings();
        _tray.StartFrontendRequested += (_, _) => _ = StartFrontendAsync();
        _tray.ExitRequested += (_, _) => ExitApplication();
        _tray.CheckForUpdatesRequested += (_, _) => ShowSettings(checkForUpdates: true);
        _tray.Show();
        CheckPendingUpdate();

        if (!settings.Current.SetupCompleted)
        {
            RunSetupWizard();
        }

        _pipeServer = new LaunchEventPipeServer(OnPluginMessage, _services.GetRequiredService<ILogger<LaunchEventPipeServer>>());
        _pipeServer.Start();
        _engine.Start();

        ListenForShowSettings();
        StartPluginRefresh();

        if (settings.Current.SetupCompleted && settings.Current.StartFrontendOnLaunch && !IsBackgroundStart)
        {
            _ = StartFrontendAsync();
        }
        else if (settings.Current.SetupCompleted && !string.IsNullOrEmpty(StartedByLaunchBoxDirectory))
        {
            // LaunchBox was opened directly and started us: move it to the frontend monitor.
            _ = PlaceFrontendAsync(StartedByLaunchBoxDirectory);
        }
    }

    /// <summary>After an update, replace outdated plugin copies once their LaunchBox is closed.</summary>
    private void StartPluginRefresh()
    {
        var services = _services!;
        var locator = services.GetRequiredService<LaunchBoxLocator>();
        IReadOnlyList<LaunchBoxInstall>? installs = null;
        var refresher = new PluginRefresher(
            () => installs ??= locator.Discover(),
            services.GetRequiredService<PluginInstaller>(),
            services.GetRequiredService<IProcessService>(),
            services.GetRequiredService<ILogger<PluginRefresher>>());
        _pluginRefreshTimer = TimeProvider.System.CreateTimer(
            _ =>
            {
                try
                {
                    refresher.RefreshIdleInstalls();
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, "Plugin refresh failed");
                }
            },
            null,
            TimeSpan.FromSeconds(10),
            TimeSpan.FromMinutes(1));
    }

    private LaunchAck OnPluginMessage(LaunchEventMessage message)
    {
        if (message.Kind is LaunchEventKind.FrontendStarted or LaunchEventKind.BeforeLaunch)
        {
            _logger?.LogInformation(
                "Plugin event {Kind} from {Dir} (plugin {PluginVersion})",
                message.Kind,
                message.LaunchBoxDirectory,
                string.IsNullOrEmpty(message.PluginVersion) ? "before 0.4.0" : message.PluginVersion);
        }

        if (message.Kind == LaunchEventKind.FrontendStarted)
        {
            if (_services!.GetRequiredService<SettingsService>().Current.SetupCompleted)
            {
                _ = PlaceFrontendAsync(message.LaunchBoxDirectory);
            }

            return LaunchAck.Ok;
        }

        return _engine!.HandleMessage(message);
    }

    private async Task PlaceFrontendAsync(string launchBoxDirectory)
    {
        try
        {
            var services = _services!;
            var result = await services.GetRequiredService<FrontendLauncher>()
                .PlaceRunningAsync(launchBoxDirectory, services.GetRequiredService<SettingsService>().Current)
                .ConfigureAwait(false);
            _logger?.LogInformation("Frontend placement for {Dir}: {Result}", launchBoxDirectory, result);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Placing the frontend failed");
        }
    }

    /// <summary>Lets the LaunchBox plugin find and start this app (see HelperRegistration).</summary>
    private void RegisterWithPlugin(AppSettings settings)
    {
        try
        {
            _services!.GetRequiredService<IHelperRegistration>().Register(Environment.ProcessPath ?? string.Empty, settings.StartWithLaunchBox);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            _logger?.LogError(ex, "Could not record the app location for the LaunchBox plugin");
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ShutdownServices();
        base.OnExit(e);
    }

    private void RunSetupWizard()
    {
        var services = _services!;
        var wizard = ActivatorUtilities.CreateInstance<SetupWizardWindow>(services);
        wizard.ShowDialog();
        if (!services.GetRequiredService<SettingsService>().Current.SetupCompleted)
        {
            services.GetRequiredService<INotificationService>().Notify(
                "Setup not finished",
                "Games will open on the primary monitor until you choose a game monitor. Right-click the tray icon and choose Open Settings.",
                NotificationLevel.Warning);
        }
    }

    /// <summary>After an update, tell the user if the installer did not actually replace this version.</summary>
    private void CheckPendingUpdate()
    {
        var (outcome, expected) = PendingUpdate.Check(AppPaths.ForCurrentUser().PendingUpdateFile, SemanticVersion.TryParse(Composition.Version));
        if (outcome == PendingUpdateOutcome.Installed)
        {
            _logger?.LogInformation("Updated to {Version}", expected);
        }
        else if (outcome == PendingUpdateOutcome.Failed)
        {
            _logger?.LogWarning("The update to {Expected} was not installed; still running {Current}", expected, Composition.Version);
            _services!.GetRequiredService<INotificationService>().Notify(
                "Update not installed",
                $"The update to {expected} did not install, so this is still version {Composition.Version}. Restart Windows, then choose Check for Updates again.",
                NotificationLevel.Warning);
        }
    }

    public void ShowSettings() => ShowSettings(checkForUpdates: false);

    public void ShowSettings(bool checkForUpdates)
    {
        if (_services is null)
        {
            return;
        }

        if (_settingsWindow is not { IsLoaded: true })
        {
            _settingsWindow = ActivatorUtilities.CreateInstance<SettingsWindow>(_services);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show();
        }

        _settingsWindow.Activate();
        if (checkForUpdates)
        {
            _settingsWindow.ShowUpdatesAndCheck();
        }
    }

    /// <summary>
    /// Runs a downloaded, verified installer silently and exits so it can replace this app. Display
    /// changes are restored first (ShutdownServices). The installer starts the new version when done.
    /// </summary>
    public void InstallUpdateAndExit(string installerPath, SemanticVersion version)
    {
        _logger?.LogInformation("Installing update {Version} from {Path}", version, installerPath);
        try
        {
            PendingUpdate.Record(AppPaths.ForCurrentUser().PendingUpdateFile, version);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger?.LogWarning(ex, "Could not record the pending update");
        }

        try
        {
            // Never close other programs: nothing outside this app holds its files (the hook runs from
            // a private copy), and this app exits right after starting the installer.
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(installerPath)
            {
                Arguments = "/SILENT /SUPPRESSMSGBOXES /NORESTART /NOCLOSEAPPLICATIONS",
                UseShellExecute = true,
            });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _logger?.LogError(ex, "Could not start the installer");
            MessageBox.Show("The installer could not be started. You can run it yourself from:\n" + installerPath, "Update", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ExitApplication();
    }

    private async Task StartFrontendAsync()
    {
        try
        {
            var services = _services!;
            var launcher = services.GetRequiredService<FrontendLauncher>();
            var result = await launcher.LaunchAsync(services.GetRequiredService<SettingsService>().Current).ConfigureAwait(true);
            _logger?.LogInformation("Frontend start: {Result}", result);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Starting the frontend failed");
        }
    }

    private void OnSettingsChanged(object? sender, (AppSettings Old, AppSettings New) change)
    {
        Composition.ApplyLoggingLevel(change.New);
        if (change.Old.StartWithLaunchBox != change.New.StartWithLaunchBox)
        {
            RegisterWithPlugin(change.New);
        }

        if (change.Old.StartWithWindows != change.New.StartWithWindows)
        {
            try
            {
                _services!.GetRequiredService<IStartupRegistration>().SetEnabled(change.New.StartWithWindows);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                _logger?.LogError(ex, "Could not change the start-with-Windows setting");
            }
        }
    }

    private void ListenForShowSettings()
    {
        _showSettingsSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSettingsEventName);
        var thread = new Thread(() =>
        {
            while (!_shuttingDown && _showSettingsSignal.WaitOne())
            {
                if (_shuttingDown)
                {
                    break;
                }

                Dispatcher.BeginInvoke(ShowSettings);
            }
        })
        {
            IsBackground = true,
            Name = "ShowSettingsListener",
        };
        thread.Start();
    }

    public void ExitApplication()
    {
        ShutdownServices();
        Shutdown();
    }

    private void ShutdownServices()
    {
        if (_shuttingDown)
        {
            return;
        }

        _shuttingDown = true;
        _logger?.LogInformation("Shutting down");
        try
        {
            _engine?.Shutdown(); // restores any display modes still changed
            _pipeServer?.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2));
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error during shutdown");
        }

        _showSettingsSignal?.Set();
        _pluginRefreshTimer?.Dispose();
        _tray?.Dispose();
        _services?.Dispose();
        Composition.CloseLogging();
        _singleInstance?.ReleaseMutex();
        _singleInstance?.Dispose();
    }

    private void HookUnhandledExceptions()
    {
        DispatcherUnhandledException += (_, e) =>
        {
            _logger?.LogError(e.Exception, "Unhandled UI exception");
            e.Handled = true;
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            _logger?.LogError(e.Exception, "Unobserved task exception");
            e.SetObserved();
        };

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            _logger?.LogCritical(e.ExceptionObject as Exception, "Fatal error");
            try
            {
                // Best effort: never leave a CRT in a game mode. The journal covers the rest on next start.
                _services?.GetService<DisplayModeSwitcher>()?.RestoreAll();
                _services?.GetService<PrimaryMonitorSwitcher>()?.RestoreAll();
            }
            catch (Exception)
            {
                // Nothing more can be done here.
            }

            Composition.CloseLogging();
        };
    }

    internal static void RunOnUiThread(Action action)
    {
        var dispatcher = Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted)
        {
            return;
        }

        if (dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            dispatcher.BeginInvoke(action, DispatcherPriority.Normal);
        }
    }
}
