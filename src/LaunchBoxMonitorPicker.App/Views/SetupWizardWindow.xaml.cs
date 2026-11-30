using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using LaunchBoxMonitorPicker.App.Services;
using LaunchBoxMonitorPicker.App.ViewModels;
using LaunchBoxMonitorPicker.Core.Frontend;
using LaunchBoxMonitorPicker.Core.Monitors;
using LaunchBoxMonitorPicker.Core.Platform;
using LaunchBoxMonitorPicker.Core.Settings;
using Microsoft.Win32;

namespace LaunchBoxMonitorPicker.App.Views;

/// <summary>First-run setup: monitors, LaunchBox location and plugin install.</summary>
public partial class SetupWizardWindow : Window
{
    private readonly SettingsService _settings;
    private readonly PluginInstaller _pluginInstaller;
    private readonly MonitorPickerViewModel _picker;
    private readonly ObservableCollection<LaunchBoxInstallViewModel> _installs = [];

    public SetupWizardWindow(
        SettingsService settings,
        IMonitorService monitors,
        LaunchBoxLocator locator,
        PluginInstaller pluginInstaller,
        MonitorTester tester)
    {
        InitializeComponent();
        _settings = settings;
        _pluginInstaller = pluginInstaller;

        var current = settings.Current;
        _picker = new MonitorPickerViewModel(monitors.GetMonitors(), current.FrontendMonitor, current.GameMonitor, tester.Test);
        _picker.PropertyChanged += OnPickerChanged;
        Picker.DataContext = _picker;

        foreach (var install in locator.Discover())
        {
            _installs.Add(new LaunchBoxInstallViewModel(install, pluginInstaller));
        }

        var configured = LaunchBoxLocator.TryResolve(current.LaunchBoxPath);
        if (configured is not null && _installs.All(i => !i.Directory.Equals(configured.Directory, StringComparison.OrdinalIgnoreCase)))
        {
            _installs.Insert(0, new LaunchBoxInstallViewModel(configured, pluginInstaller));
        }

        InstallCombo.ItemsSource = _installs;
        PluginInstalls.ItemsSource = _installs;
        InstallCombo.SelectedItem = configured is null
            ? _installs.FirstOrDefault()
            : _installs.First(i => i.Directory.Equals(configured.Directory, StringComparison.OrdinalIgnoreCase));
        UseBigBox.IsChecked = current.UseBigBox;
        StartFrontend.IsChecked = current.StartFrontendOnLaunch;
        NoInstallsText.Visibility = _installs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateFinish();
    }

    private void OnPickerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MonitorPickerViewModel.CanFinish))
        {
            UpdateFinish();
        }
    }

    private void UpdateFinish()
    {
        FinishButton.IsEnabled = _picker.CanFinish;
        FinishHint.Text = _picker.CanFinish
            ? $"Games will open on {_picker.SelectedGame!.DisplayLabel}."
            : "Pick a monitor for games to continue.";
    }

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Find LaunchBox.exe",
            Filter = "LaunchBox|LaunchBox.exe;BigBox.exe|Programs|*.exe",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var install = LaunchBoxLocator.TryResolve(dialog.FileName);
        if (install is null)
        {
            MessageBox.Show(this, "That folder does not contain LaunchBox.exe.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var existing = _installs.FirstOrDefault(i => i.Directory.Equals(install.Directory, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            existing = new LaunchBoxInstallViewModel(install, _pluginInstaller);
            _installs.Insert(0, existing);
        }

        InstallCombo.SelectedItem = existing;
        NoInstallsText.Visibility = Visibility.Collapsed;
    }

    private void OnFinish(object sender, RoutedEventArgs e)
    {
        if (!_picker.CanFinish)
        {
            return;
        }

        var selectedInstall = InstallCombo.SelectedItem as LaunchBoxInstallViewModel;
        _settings.Update(s => s with
        {
            SetupCompleted = true,
            FrontendMonitor = MonitorRef.From(_picker.SelectedFrontend!),
            GameMonitor = MonitorRef.From(_picker.SelectedGame!),
            LaunchBoxPath = selectedInstall?.Install.LaunchBoxExe ?? s.LaunchBoxPath,
            UseBigBox = UseBigBox.IsChecked == true,
            StartFrontendOnLaunch = StartFrontend.IsChecked == true,
        });

        var messages = _installs.Where(i => i.InstallPlugin).Select(i => i.InstallOrUpdate()).ToList();
        if (messages.Count > 0)
        {
            MessageBox.Show(this, string.Join(Environment.NewLine + Environment.NewLine, messages), "LaunchBox plugin", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
