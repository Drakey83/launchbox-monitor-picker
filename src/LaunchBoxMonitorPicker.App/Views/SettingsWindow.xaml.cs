using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using LaunchBoxMonitorPicker.App.Services;
using LaunchBoxMonitorPicker.App.ViewModels;
using LaunchBoxMonitorPicker.Core;
using LaunchBoxMonitorPicker.Core.Frontend;
using LaunchBoxMonitorPicker.Core.Monitors;
using LaunchBoxMonitorPicker.Core.Platform;
using LaunchBoxMonitorPicker.Core.Settings;
using LaunchBoxMonitorPicker.Core.Updates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;

namespace LaunchBoxMonitorPicker.App.Views;

/// <summary>All settings. Changes apply when Save is clicked.</summary>
public partial class SettingsWindow : Window
{
    private readonly SettingsService _settings;
    private readonly IMonitorService _monitors;
    private readonly LaunchBoxLocator _locator;
    private readonly PluginInstaller _pluginInstaller;
    private readonly MonitorTester _tester;
    private readonly AppPaths _paths;
    private readonly IServiceProvider _services;
    private readonly ObservableCollection<LaunchBoxInstallViewModel> _installs = [];
    private readonly ObservableCollection<OverrideRowViewModel> _platformRows = [];
    private readonly ObservableCollection<OverrideRowViewModel> _gameRows = [];
    private readonly ObservableCollection<EmulatorRowViewModel> _customEmulators = [];
    private readonly List<MonitorOption> _monitorOptions = [];
    private MonitorPickerViewModel _picker = null!;
    private ReleaseInfo? _availableUpdate;
    private IReadOnlyList<MonitorInfo> _attached = [];

    public SettingsWindow(
        SettingsService settings,
        IMonitorService monitors,
        LaunchBoxLocator locator,
        PluginInstaller pluginInstaller,
        MonitorTester tester,
        AppPaths paths,
        IServiceProvider services)
    {
        InitializeComponent();
        _settings = settings;
        _monitors = monitors;
        _locator = locator;
        _pluginInstaller = pluginInstaller;
        _tester = tester;
        _paths = paths;
        _services = services;

        DefaultPresentation.ItemsSource = new[] { WindowPresentation.Fullscreen, WindowPresentation.Windowed };
        var targets = Enum.GetValues<MonitorTarget>();
        var presentations = Enum.GetValues<WindowPresentation>();
        PlatformTargetColumn.ItemsSource = targets;
        GameTargetColumn.ItemsSource = targets;
        PlatformPresentationColumn.ItemsSource = presentations;
        GamePresentationColumn.ItemsSource = presentations;
        CustomFullscreenColumn.ItemsSource = Enum.GetValues<FullscreenMethod>();
        CustomHotkeyColumn.ItemsSource = Enum.GetValues<FullscreenHotkey>();

        PlatformGrid.ItemsSource = _platformRows;
        GameGrid.ItemsSource = _gameRows;
        CustomEmulatorGrid.ItemsSource = _customEmulators;
        Installs.ItemsSource = _installs;
        BuiltInEmulatorGrid.ItemsSource = EmulatorProfile.Defaults().Select(EmulatorRowViewModel.From).ToList();

        VersionText.Text = $"Version {Composition.Version}";
        SettingsPathText.Text = $"Settings: {FriendlyPath(paths.SettingsFile)}";
        LogPathText.Text = FriendlyPath(paths.LogDirectory);
        LogPathText.ToolTip = paths.LogDirectory;

        LoadFrom(settings.Current);
    }

    private void LoadFrom(AppSettings s)
    {
        DefaultPresentation.SelectedItem = s.DefaultPresentation == WindowPresentation.Windowed ? WindowPresentation.Windowed : WindowPresentation.Fullscreen;
        KeepOnMonitor.IsChecked = s.KeepWindowOnGameMonitor;
        MakePrimary.IsChecked = s.MakeGameMonitorPrimary;
        SearchTimeout.Text = s.WindowSearchTimeoutSeconds.ToString(System.Globalization.CultureInfo.CurrentCulture);
        StartWithWindows.IsChecked = s.StartWithWindows;
        StartWithLaunchBox.IsChecked = s.StartWithLaunchBox;
        StartFrontend.IsChecked = s.StartFrontendOnLaunch;
        DebugLogging.IsChecked = s.DebugLogging;
        GameTimingLog.IsChecked = s.GameTimingLog;
        IncludePreReleases.IsChecked = s.IncludePreReleaseUpdates;
        LaunchBoxPath.Text = s.LaunchBoxPath;
        UseBigBox.IsChecked = s.UseBigBox;

        LoadMonitors(s.FrontendMonitor, s.GameMonitor);
        LoadInstalls();

        _platformRows.Clear();
        foreach (var p in s.PlatformOverrides)
        {
            _platformRows.Add(OverrideRowViewModel.From(p.Override, _monitorOptions, p.Platform));
        }

        _gameRows.Clear();
        foreach (var g in s.GameOverrides)
        {
            _gameRows.Add(OverrideRowViewModel.From(g.Override, _monitorOptions, g.Platform, g.GameId, g.Title));
        }

        RefreshMonitorOptionColumns();
        RecentGamePicker.ItemsSource = s.RecentGames;
        RecentGamePicker.SelectedIndex = s.RecentGames.Count > 0 ? 0 : -1;

        _customEmulators.Clear();
        foreach (var e in s.CustomEmulatorProfiles)
        {
            _customEmulators.Add(EmulatorRowViewModel.From(e));
        }
    }

    private void LoadMonitors(MonitorRef? frontend, MonitorRef? game)
    {
        _attached = _monitors.GetMonitors();
        _picker = new MonitorPickerViewModel(_attached, frontend, game, _tester.Test);
        _picker.PropertyChanged += OnPickerChanged;
        Picker.DataContext = _picker;

        _monitorOptions.Clear();
        foreach (var choice in _picker.Monitors)
        {
            _monitorOptions.Add(new MonitorOption($"{choice.Number}. {choice.Name}", MonitorRef.From(choice.Monitor)));
        }

        LoadModeChoices();
    }

    private void RefreshMonitorOptionColumns()
    {
        PlatformMonitorColumn.ItemsSource = _monitorOptions.ToList();
        GameMonitorColumn.ItemsSource = _monitorOptions.ToList();
    }

    private void OnPickerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MonitorPickerViewModel.CanFinish))
        {
            LoadModeChoices();
        }
    }

    /// <summary>Fills the mode list for the currently selected game monitor.</summary>
    private void LoadModeChoices()
    {
        var game = _picker.SelectedGame;
        ModeCombo.ItemsSource = game?.SupportedModes ?? [];
        var setting = game is null
            ? null
            : _settings.Current.MonitorModes.FirstOrDefault(m => string.Equals(m.Monitor.DevicePath, game.DevicePath, StringComparison.OrdinalIgnoreCase));
        ModeSwitchEnabled.IsChecked = setting?.Enabled == true;
        ModeSwitchEnabled.IsEnabled = game is not null;
        ModeCombo.SelectedItem = setting is null
            ? game?.SupportedModes.FirstOrDefault(m => m is { Width: 640, Height: 480 }) ?? game?.CurrentMode
            : new DisplayMode(setting.Width, setting.Height, setting.RefreshHz);
    }

    private void LoadInstalls()
    {
        _installs.Clear();
        foreach (var install in _locator.Discover())
        {
            _installs.Add(new LaunchBoxInstallViewModel(install, _pluginInstaller));
        }

        var configured = LaunchBoxLocator.TryResolve(LaunchBoxPath.Text);
        if (configured is not null && _installs.All(i => !i.Directory.Equals(configured.Directory, StringComparison.OrdinalIgnoreCase)))
        {
            _installs.Insert(0, new LaunchBoxInstallViewModel(configured, _pluginInstaller));
        }

        NoInstallsText.Visibility = _installs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var platforms = _installs.SelectMany(i => LaunchBoxPlatforms.Read(i.Install)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        PlatformPicker.ItemsSource = platforms;
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(SearchTimeout.Text, out var timeout) || timeout < 5 || timeout > 3600)
        {
            MessageBox.Show(this, "The wait time must be a number of seconds between 5 and 3600.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!string.IsNullOrWhiteSpace(LaunchBoxPath.Text) && LaunchBoxLocator.TryResolve(LaunchBoxPath.Text) is null)
        {
            MessageBox.Show(this, "LaunchBox.exe was not found at that path.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var game = _picker.SelectedGame;
        var frontend = _picker.SelectedFrontend;
        _settings.Update(s =>
        {
            var modes = s.MonitorModes.ToList();
            if (game is not null)
            {
                modes.RemoveAll(m => string.Equals(m.Monitor.DevicePath, game.DevicePath, StringComparison.OrdinalIgnoreCase));
                if (ModeSwitchEnabled.IsChecked == true && ModeCombo.SelectedItem is DisplayMode mode)
                {
                    modes.Add(new MonitorModeSetting { Monitor = MonitorRef.From(game), Enabled = true, Width = mode.Width, Height = mode.Height, RefreshHz = mode.RefreshHz });
                }
            }

            return s with
            {
                SetupCompleted = s.SetupCompleted || (game is not null && frontend is not null),
                FrontendMonitor = frontend is null ? s.FrontendMonitor : MonitorRef.From(frontend),
                GameMonitor = game is null ? s.GameMonitor : MonitorRef.From(game),
                DefaultPresentation = DefaultPresentation.SelectedItem is WindowPresentation p ? p : WindowPresentation.Fullscreen,
                KeepWindowOnGameMonitor = KeepOnMonitor.IsChecked == true,
                MakeGameMonitorPrimary = MakePrimary.IsChecked == true,
                WindowSearchTimeoutSeconds = timeout,
                StartWithWindows = StartWithWindows.IsChecked == true,
                StartWithLaunchBox = StartWithLaunchBox.IsChecked == true,
                StartFrontendOnLaunch = StartFrontend.IsChecked == true,
                DebugLogging = DebugLogging.IsChecked == true,
                GameTimingLog = GameTimingLog.IsChecked == true,
                IncludePreReleaseUpdates = IncludePreReleases.IsChecked == true,
                LaunchBoxPath = LaunchBoxPath.Text.Trim(),
                UseBigBox = UseBigBox.IsChecked == true,
                MonitorModes = modes,
                PlatformOverrides = _platformRows
                    .Where(r => !string.IsNullOrWhiteSpace(r.Platform))
                    .Select(r => new PlatformOverride { Platform = r.Platform.Trim(), Override = r.ToOverride() })
                    .ToList(),
                GameOverrides = _gameRows
                    .Select(r => new GameOverride { GameId = r.GameId, Title = r.GameTitle, Platform = r.Platform, Override = r.ToOverride() })
                    .ToList(),
                CustomEmulatorProfiles = _customEmulators.Select(r => r.ToProfile()).Where(p => p.ExecutablePatterns.Count > 0).ToList(),
            };
        });

        Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    private void OnRefreshMonitors(object sender, RoutedEventArgs e)
    {
        var frontend = _picker.SelectedFrontend is { } f ? MonitorRef.From(f) : _settings.Current.FrontendMonitor;
        var game = _picker.SelectedGame is { } g ? MonitorRef.From(g) : _settings.Current.GameMonitor;
        LoadMonitors(frontend, game);
        RefreshMonitorOptionColumns();
        StatusText.Text = _picker.CountText;
    }

    private void OnOpenLogs(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_paths.LogDirectory);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_paths.LogDirectory}\"") { UseShellExecute = true });
    }

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Find LaunchBox.exe", Filter = "LaunchBox|LaunchBox.exe;BigBox.exe|Programs|*.exe", CheckFileExists = true };
        if (dialog.ShowDialog(this) == true)
        {
            var install = LaunchBoxLocator.TryResolve(dialog.FileName);
            if (install is null)
            {
                MessageBox.Show(this, "That folder does not contain LaunchBox.exe.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            LaunchBoxPath.Text = install.LaunchBoxExe;
            LoadInstalls();
        }
    }

    private void OnRescan(object sender, RoutedEventArgs e)
    {
        LoadInstalls();
        StatusText.Text = $"{_installs.Count} LaunchBox install(s) found.";
    }

    private void OnUseInstall(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is LaunchBoxInstallViewModel install)
        {
            LaunchBoxPath.Text = install.Install.LaunchBoxExe;
        }
    }

    private void OnInstallPlugin(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is LaunchBoxInstallViewModel install)
        {
            StatusText.Text = install.InstallOrUpdate();
        }
    }

    private void OnToggleExoMode(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is LaunchBoxInstallViewModel install)
        {
            StatusText.Text = install.ToggleExoMode();
        }
    }

    private void OnRemovePlugin(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is LaunchBoxInstallViewModel install)
        {
            StatusText.Text = install.Remove();
        }
    }

    private void OnAddPlatform(object sender, RoutedEventArgs e)
    {
        var name = PlatformPicker.Text?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            return;
        }

        if (_platformRows.Any(r => string.Equals(r.Platform, name, StringComparison.OrdinalIgnoreCase)))
        {
            StatusText.Text = $"{name} already has an override.";
            return;
        }

        _platformRows.Add(new OverrideRowViewModel { Platform = name, Target = MonitorTarget.GameMonitor, Presentation = WindowPresentation.Default });
    }

    private void OnRemovePlatform(object sender, RoutedEventArgs e) => RemoveSelected(PlatformGrid, _platformRows);

    private void OnAddGame(object sender, RoutedEventArgs e)
    {
        if (RecentGamePicker.SelectedItem is not RecentGame game)
        {
            return;
        }

        if (_gameRows.Any(r => string.Equals(r.GameId, game.GameId, StringComparison.OrdinalIgnoreCase)))
        {
            StatusText.Text = $"{game.Title} already has an override.";
            return;
        }

        _gameRows.Add(new OverrideRowViewModel { GameId = game.GameId, GameTitle = game.Title, Platform = game.Platform });
    }

    private void OnRemoveGame(object sender, RoutedEventArgs e) => RemoveSelected(GameGrid, _gameRows);

    private void OnAddEmulator(object sender, RoutedEventArgs e) => _customEmulators.Add(new EmulatorRowViewModel());

    private void OnRemoveEmulator(object sender, RoutedEventArgs e) => RemoveSelected(CustomEmulatorGrid, _customEmulators);

    private static void RemoveSelected<T>(DataGrid grid, ObservableCollection<T> rows)
    {
        foreach (var item in grid.SelectedItems.OfType<T>().ToList())
        {
            rows.Remove(item);
        }
    }

    /// <summary>Switches to the About tab and checks for updates (tray menu "Check for Updates...").</summary>
    public void ShowUpdatesAndCheck()
    {
        AboutTab.IsSelected = true;
        OnCheckUpdates(this, new RoutedEventArgs());
    }

    private async void OnCheckUpdates(object sender, RoutedEventArgs e)
    {
        var updates = _services.GetRequiredService<UpdateService>();
        CheckUpdatesButton.IsEnabled = false;
        InstallUpdateButton.Visibility = Visibility.Collapsed;
        ReleasePageButton.Visibility = Visibility.Collapsed;
        UpdateNotes.Visibility = Visibility.Collapsed;
        UpdateStatus.Text = "Checking...";
        try
        {
            var result = await updates.CheckAsync(IncludePreReleases.IsChecked == true);
            UpdateStatus.Text = result.Message;
            _availableUpdate = result.Status == UpdateCheckStatus.UpdateAvailable ? result.Latest : null;
            if (_availableUpdate is null)
            {
                return;
            }

            UpdateNotes.Text = string.IsNullOrWhiteSpace(_availableUpdate.Notes) ? "(no release notes)" : _availableUpdate.Notes;
            UpdateNotes.Visibility = Visibility.Visible;
            ReleasePageButton.Visibility = Visibility.Visible;
            if (UpdateService.IsInstalledCopy(AppContext.BaseDirectory) && _availableUpdate.InstallerUrl is not null)
            {
                InstallUpdateButton.Visibility = Visibility.Visible;
            }
            else
            {
                UpdateStatus.Text += " This is the portable version: download the new zip from the release page and replace this folder with it.";
            }
        }
        finally
        {
            CheckUpdatesButton.IsEnabled = true;
        }
    }

    private async void OnInstallUpdate(object sender, RoutedEventArgs e)
    {
        if (_availableUpdate is null)
        {
            return;
        }

        var confirm = MessageBox.Show(
            this,
            $"Download and install version {_availableUpdate.Version}?\n\nLaunchBox Monitor Picker will close, update itself and start again. Finish or quit any running game first.",
            "Update",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.OK)
        {
            return;
        }

        InstallUpdateButton.IsEnabled = false;
        CheckUpdatesButton.IsEnabled = false;
        UpdateProgress.Value = 0;
        UpdateProgress.Visibility = Visibility.Visible;
        UpdateStatus.Text = "Downloading...";
        var directory = Path.Combine(Path.GetTempPath(), "LaunchBoxMonitorPicker-update");
        var result = await _services.GetRequiredService<UpdateService>()
            .DownloadInstallerAsync(_availableUpdate, directory, new Progress<double>(p => UpdateProgress.Value = p));
        UpdateStatus.Text = result.Message;
        UpdateProgress.Visibility = Visibility.Collapsed;
        if (!result.Success || result.InstallerPath is null)
        {
            InstallUpdateButton.IsEnabled = true;
            CheckUpdatesButton.IsEnabled = true;
            return;
        }

        ((App)Application.Current).InstallUpdateAndExit(result.InstallerPath, _availableUpdate.Version);
    }

    private void OnOpenReleasePage(object sender, RoutedEventArgs e)
    {
        var url = string.IsNullOrEmpty(_availableUpdate?.PageUrl) ? UpdateSource.Default.ReleasesPageUrl : _availableUpdate.PageUrl;
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    /// <summary>Shows %APPDATA% instead of the user's own profile path (shorter, and nothing personal on screen).</summary>
    private static string FriendlyPath(string path)
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return path.StartsWith(appData, StringComparison.OrdinalIgnoreCase) ? "%APPDATA%" + path[appData.Length..] : path;
    }

    private void OnRunWizard(object sender, RoutedEventArgs e)
    {
        var wizard = ActivatorUtilities.CreateInstance<SetupWizardWindow>(_services);
        wizard.Owner = this;
        if (wizard.ShowDialog() == true)
        {
            LoadFrom(_settings.Current);
        }
    }
}
