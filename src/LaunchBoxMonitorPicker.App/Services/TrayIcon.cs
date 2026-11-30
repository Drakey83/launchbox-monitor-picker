using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using LaunchBoxMonitorPicker.Core;
using LaunchBoxMonitorPicker.Core.Platform;
using LaunchBoxMonitorPicker.Core.Routing;
using Microsoft.Extensions.Logging;

namespace LaunchBoxMonitorPicker.App.Services;

/// <summary>System tray icon and menu. Also shows notifications as balloon tips.</summary>
internal sealed class TrayIcon : INotificationService, IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _pauseItem;
    private readonly ToolStripMenuItem _resumeItem;
    private readonly ToolStripMenuItem _statusItem;
    private readonly IServiceProvider _services;
    private readonly AppPaths _paths;
    private readonly ILogger<TrayIcon> _logger;
    private RoutingEngine? _engine;

    public TrayIcon(IServiceProvider services, AppPaths paths, ILogger<TrayIcon> logger)
    {
        _services = services;
        _paths = paths;
        _logger = logger;

        _statusItem = new ToolStripMenuItem("Routing games to the game monitor") { Enabled = false };
        _pauseItem = new ToolStripMenuItem("Pause Routing", null, (_, _) => Engine.Pause());
        _resumeItem = new ToolStripMenuItem("Resume Routing", null, (_, _) => Engine.Resume()) { Visible = false };

        var menu = new ContextMenuStrip();
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Start LaunchBox", null, (_, _) => StartFrontendRequested?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(new ToolStripMenuItem("Open Settings", null, (_, _) => OpenSettingsRequested?.Invoke(this, EventArgs.Empty)) { Font = new Font(menu.Font, System.Drawing.FontStyle.Bold) });
        menu.Items.Add(_pauseItem);
        menu.Items.Add(_resumeItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Check for Updates...", null, (_, _) => CheckForUpdatesRequested?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(new ToolStripMenuItem("Open Log Folder", null, (_, _) => OpenLogFolder()));
        menu.Items.Add(new ToolStripMenuItem("Exit", null, (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty)));

        _icon = new NotifyIcon
        {
            Icon = LoadIcon(),
            Text = "LaunchBox Monitor Picker",
            ContextMenuStrip = menu,
        };
        _icon.DoubleClick += (_, _) => OpenSettingsRequested?.Invoke(this, EventArgs.Empty);
    }

    public event EventHandler? OpenSettingsRequested;

    public event EventHandler? StartFrontendRequested;

    public event EventHandler? ExitRequested;

    public event EventHandler? CheckForUpdatesRequested;

    private RoutingEngine Engine => _engine ??= (RoutingEngine)_services.GetService(typeof(RoutingEngine))!;

    public void Show()
    {
        Engine.StatusChanged += (_, _) => App.RunOnUiThread(RefreshStatus);
        RefreshStatus();
        _icon.Visible = true;
    }

    public void Notify(string title, string message, NotificationLevel level = NotificationLevel.Info)
    {
        _logger.LogInformation("Notification: {Title} - {Message}", title, message);
        App.RunOnUiThread(() =>
        {
            if (!_icon.Visible)
            {
                return;
            }

            var icon = level switch
            {
                NotificationLevel.Warning => ToolTipIcon.Warning,
                NotificationLevel.Error => ToolTipIcon.Error,
                _ => ToolTipIcon.Info,
            };
            _icon.ShowBalloonTip(5000, title, message, icon);
        });
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Icon?.Dispose();
        _icon.Dispose();
    }

    private void RefreshStatus()
    {
        var paused = Engine.IsPaused;
        _pauseItem.Visible = !paused;
        _resumeItem.Visible = paused;

        var games = Engine.GetActiveGames();
        var status = paused
            ? "Routing paused"
            : games.Count > 0
                ? $"Playing: {games[0].Title} → {games[0].TargetMonitor}"
                : "Routing games to the game monitor";
        _statusItem.Text = status;

        // NotifyIcon.Text is limited to 127 characters.
        var tip = $"LaunchBox Monitor Picker\n{status}";
        _icon.Text = tip.Length > 127 ? tip[..127] : tip;
    }

    private void OpenLogFolder()
    {
        Directory.CreateDirectory(_paths.LogDirectory);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_paths.LogDirectory}\"") { UseShellExecute = true });
    }

    private static Icon LoadIcon()
    {
        var resource = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
        if (resource is null)
        {
            return (Icon)SystemIcons.Application.Clone();
        }

        using var stream = resource.Stream;
        return new Icon(stream, SystemInformation.SmallIconSize);
    }
}
