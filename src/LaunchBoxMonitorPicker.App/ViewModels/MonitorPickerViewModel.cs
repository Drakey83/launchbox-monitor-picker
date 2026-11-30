using System.Collections.ObjectModel;
using System.Windows.Input;
using LaunchBoxMonitorPicker.Core.Monitors;

namespace LaunchBoxMonitorPicker.App.ViewModels;

/// <summary>One monitor in the picker.</summary>
public sealed class MonitorChoiceViewModel : ObservableObject
{
    private bool _isFrontend;
    private bool _isGame;

    public MonitorChoiceViewModel(MonitorInfo monitor, int number, bool isLikelyCrt)
    {
        Monitor = monitor;
        Number = number;
        IsLikelyCrt = isLikelyCrt;
    }

    public MonitorInfo Monitor { get; }

    public int Number { get; }

    public string Name => string.IsNullOrWhiteSpace(Monitor.FriendlyName) ? $"Monitor {Number}" : Monitor.FriendlyName;

    public string ModeText => Monitor.CurrentMode.ToString();

    public string Details =>
        $"Position {Monitor.Bounds.X}, {Monitor.Bounds.Y} · up to {Monitor.MaxMode.Width}x{Monitor.MaxMode.Height} · {Monitor.GdiDeviceName.Replace(@"\\.\", string.Empty, StringComparison.Ordinal)}";

    public bool IsPrimary => Monitor.IsPrimary;

    public bool IsLikelyCrt { get; }

    public bool IsFrontend
    {
        get => _isFrontend;
        set
        {
            if (SetField(ref _isFrontend, value))
            {
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public bool IsGame
    {
        get => _isGame;
        set
        {
            if (SetField(ref _isGame, value))
            {
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    // Layout preview position (set by the picker).
    public double CanvasLeft { get; set; }

    public double CanvasTop { get; set; }

    public double CanvasWidth { get; set; }

    public double CanvasHeight { get; set; }

    public event EventHandler? SelectionChanged;
}

/// <summary>Lets the user choose the frontend and game monitors. Shared by the wizard and settings.</summary>
public sealed class MonitorPickerViewModel : ObservableObject
{
    public const double PreviewWidth = 560;
    public const double PreviewHeight = 170;

    public MonitorPickerViewModel(IReadOnlyList<MonitorInfo> monitors, MonitorRef? frontend, MonitorRef? game, Action<MonitorInfo, string> test)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        var crt = CrtHeuristic.SuggestLikelyCrt(monitors);
        var number = 1;
        foreach (var monitor in monitors)
        {
            var choice = new MonitorChoiceViewModel(monitor, number++, crt is not null && monitor.DevicePath == crt.DevicePath);
            choice.SelectionChanged += (_, _) => OnPropertyChanged(nameof(CanFinish));
            Monitors.Add(choice);
        }

        LayoutPreview();

        // Frontend: the stored monitor if it is still here, otherwise the primary monitor (the documented default).
        var frontendMatch = MonitorResolver.Resolve(frontend, monitors);
        if (frontendMatch is not null)
        {
            Find(frontendMatch.Monitor)!.IsFrontend = true;
        }

        // Game: only a monitor the user chose before. Never pre-selected from the CRT guess.
        // A single-monitor machine has no choice to make, so that monitor is selected.
        var gameMatch = MonitorResolver.Resolve(game, monitors);
        if (gameMatch is { Kind: MonitorMatchKind.Exact or MonitorMatchKind.SameModel })
        {
            Find(gameMatch.Monitor)!.IsGame = true;
        }
        else if (monitors.Count == 1)
        {
            Monitors[0].IsGame = true;
        }

        if (gameMatch is { Kind: MonitorMatchKind.FallbackToPrimary } && game is not null)
        {
            MissingGameMonitorText = $"Your game monitor ({game.FriendlyName}) is not connected right now.";
        }

        CrtSuggestionText = crt is null
            ? string.Empty
            : $"Monitor {Find(crt)!.Number} ({Find(crt)!.Name}) looks like a CRT. If that is where you want games, pick it under \"Games\".";

        TestCommand = new RelayCommand(p =>
        {
            if (p is MonitorChoiceViewModel choice)
            {
                var heading = choice.IsGame
                    ? "This is the GAME monitor"
                    : choice.IsFrontend ? "This is the LaunchBox monitor" : $"This is monitor {choice.Number}";
                test(choice.Monitor, heading);
            }
        });
    }

    public ObservableCollection<MonitorChoiceViewModel> Monitors { get; } = [];

    public ICommand TestCommand { get; }

    public string CrtSuggestionText { get; }

    public bool HasCrtSuggestion => CrtSuggestionText.Length > 0;

    public string MissingGameMonitorText { get; } = string.Empty;

    public bool HasMissingGameMonitor => MissingGameMonitorText.Length > 0;

    public string CountText => Monitors.Count == 1 ? "1 monitor detected." : $"{Monitors.Count} monitors detected.";

    public MonitorInfo? SelectedFrontend => Monitors.FirstOrDefault(m => m.IsFrontend)?.Monitor;

    public MonitorInfo? SelectedGame => Monitors.FirstOrDefault(m => m.IsGame)?.Monitor;

    public bool CanFinish => SelectedFrontend is not null && SelectedGame is not null;

    private MonitorChoiceViewModel? Find(MonitorInfo monitor) => Monitors.FirstOrDefault(m => m.Monitor.DevicePath == monitor.DevicePath);

    private void LayoutPreview()
    {
        if (Monitors.Count == 0)
        {
            return;
        }

        var left = Monitors.Min(m => m.Monitor.Bounds.X);
        var top = Monitors.Min(m => m.Monitor.Bounds.Y);
        var right = Monitors.Max(m => m.Monitor.Bounds.Right);
        var bottom = Monitors.Max(m => m.Monitor.Bounds.Bottom);
        var scale = Math.Min((PreviewWidth - 4) / Math.Max(1, right - left), (PreviewHeight - 4) / Math.Max(1, bottom - top));
        var offsetX = (PreviewWidth - ((right - left) * scale)) / 2;
        var offsetY = (PreviewHeight - ((bottom - top) * scale)) / 2;
        foreach (var m in Monitors)
        {
            m.CanvasLeft = offsetX + ((m.Monitor.Bounds.X - left) * scale);
            m.CanvasTop = offsetY + ((m.Monitor.Bounds.Y - top) * scale);
            m.CanvasWidth = Math.Max(8, (m.Monitor.Bounds.Width * scale) - 2);
            m.CanvasHeight = Math.Max(8, (m.Monitor.Bounds.Height * scale) - 2);
        }
    }
}
