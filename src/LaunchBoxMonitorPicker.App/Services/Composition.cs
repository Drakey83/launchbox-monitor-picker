using System.Net.Http;
using System.Reflection;
using LaunchBoxMonitorPicker.App.Views;
using LaunchBoxMonitorPicker.Core;
using LaunchBoxMonitorPicker.Core.Frontend;
using LaunchBoxMonitorPicker.Core.Platform;
using LaunchBoxMonitorPicker.Core.Routing;
using LaunchBoxMonitorPicker.Core.Settings;
using LaunchBoxMonitorPicker.Core.Updates;
using LaunchBoxMonitorPicker.Win32;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace LaunchBoxMonitorPicker.App.Services;

/// <summary>Dependency-injection setup and logging configuration.</summary>
internal static class Composition
{
    private static readonly LoggingLevelSwitch LevelSwitch = new(LogEventLevel.Information);

    public static string Version =>
        typeof(Composition).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0]
        ?? "0.0.0";

    public static ServiceProvider Build()
    {
        var paths = AppPaths.ForCurrentUser();
        Directory.CreateDirectory(paths.Root);

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.ControlledBy(LevelSwitch)
            .Enrich.FromLogContext()
            .WriteTo.File(
                Path.Combine(paths.LogDirectory, "monitor-picker-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                fileSizeLimitBytes: 10 * 1024 * 1024,
                rollOnFileSizeLimit: true,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}")
            .CreateLogger();

        var services = new ServiceCollection();
        services.AddLogging(b => b.ClearProviders().AddSerilog(dispose: false).SetMinimumLevel(LogLevel.Trace));
        services.AddSingleton(paths);
        services.AddSingleton(TimeProvider.System);

        // Settings
        services.AddSingleton<ISettingsStore>(sp => new JsonSettingsStore(paths.SettingsFile, sp.GetRequiredService<ILogger<JsonSettingsStore>>()));
        services.AddSingleton<SettingsService>();

        // Win32 implementations of Core's platform interfaces
        services.AddSingleton<IMonitorService, Win32MonitorService>();
        services.AddSingleton<IWindowService, Win32WindowService>();
        services.AddSingleton<IProcessService, Win32ProcessService>();
        services.AddSingleton<IDisplayModeService, Win32DisplayModeService>();
        services.AddSingleton<IDisplayTopologyService, Win32DisplayTopologyService>();
        services.AddSingleton<IProcessLauncher, Win32ProcessLauncher>();
        services.AddSingleton<IHelperRegistration, RegistryHelperRegistration>();
        services.AddSingleton<IStartupRegistration>(_ => new RunKeyStartupRegistration("LaunchBoxMonitorPicker", Environment.ProcessPath ?? "LaunchBoxMonitorPicker.exe"));

        // UI-backed services
        services.AddSingleton<TrayIcon>();
        services.AddSingleton<INotificationService>(sp => sp.GetRequiredService<TrayIcon>());
        services.AddSingleton<MonitorTester>();
        services.AddSingleton<IBackdropService, BackdropService>();

        // Core
        services.AddSingleton(sp => new DisplayModeSwitcher(
            sp.GetRequiredService<IDisplayModeService>(),
            sp.GetRequiredService<IMonitorService>(),
            paths.ModeJournalFile,
            sp.GetRequiredService<ILogger<DisplayModeSwitcher>>()));
        services.AddSingleton(sp => new RoutingEngine(
            () => sp.GetRequiredService<SettingsService>().Current,
            sp.GetRequiredService<IMonitorService>(),
            sp.GetRequiredService<IWindowService>(),
            sp.GetRequiredService<IProcessService>(),
            sp.GetRequiredService<DisplayModeSwitcher>(),
            sp.GetRequiredService<INotificationService>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILoggerFactory>(),
            sp.GetRequiredService<IBackdropService>(),
            sp.GetRequiredService<PrimaryMonitorSwitcher>(),
            sp.GetRequiredService<IWindowCreationGuard>()));
        services.AddSingleton<IWindowCreationGuard>(sp => new WindowCreationGuard(
            Path.Combine(AppContext.BaseDirectory, "hook"),
            sp.GetRequiredService<ILogger<WindowCreationGuard>>(),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LaunchBoxMonitorPicker", "hook-cache")));
        services.AddSingleton(sp => new PrimaryMonitorSwitcher(
            sp.GetRequiredService<IDisplayTopologyService>(),
            paths.PrimaryJournalFile,
            sp.GetRequiredService<ILogger<PrimaryMonitorSwitcher>>(),
            sp.GetRequiredService<IWindowService>(),
            sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<FrontendLauncher>();

        // Updates: only used when the user clicks "Check for updates". A generic user agent; nothing personal is sent.
        services.AddSingleton(_ =>
        {
            var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"LaunchBoxMonitorPicker/{Version}");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return http;
        });
        services.AddSingleton(sp => new UpdateService(
            sp.GetRequiredService<HttpClient>(),
            UpdateSource.Default,
            SemanticVersion.TryParse(Version) ?? new SemanticVersion(0, 0, 0),
            sp.GetRequiredService<ILogger<UpdateService>>()));
        services.AddSingleton(sp => new PluginInstaller(
            Path.Combine(AppContext.BaseDirectory, "plugin"),
            sp.GetRequiredService<ILogger<PluginInstaller>>()));
        services.AddSingleton(_ => new LaunchBoxLocator(
        [
            new CommonPathsCandidateSource(FixedDrives.Roots(), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)),
            new UninstallRegistryCandidateSource(),
            new ShortcutCandidateSource(),
        ]));

        return services.BuildServiceProvider();
    }

    public static void ApplyLoggingLevel(AppSettings settings) =>
        LevelSwitch.MinimumLevel = settings.DebugLogging ? LogEventLevel.Debug : LogEventLevel.Information;

    public static void CloseLogging() => Log.CloseAndFlush();
}
