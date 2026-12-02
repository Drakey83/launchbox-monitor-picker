// Launch harness: starts games the way LaunchBox and the plugin do, against the running Monitor Picker
// app, and records where every window of the game ends up. Used to check that each emulator opens
// fullscreen on the game monitor. See README.md.
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using LaunchBoxMonitorPicker.Core.Geometry;
using LaunchBoxMonitorPicker.Core.Ipc;
using LaunchBoxMonitorPicker.Core.Platform;
using LaunchBoxMonitorPicker.Core.Routing;
using LaunchBoxMonitorPicker.Win32;
using Microsoft.Extensions.Logging.Abstractions;

SetProcessDpiAwarenessContext(-4); // per-monitor v2: physical pixels, like the app

if (args.Length < 1)
{
    Console.WriteLine("usage: LaunchHarness <cases.json> [output.txt] [case-name-filter]");
    return 2;
}

var plan = JsonSerializer.Deserialize<CasePlan>(File.ReadAllText(args[0]), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
           ?? throw new InvalidOperationException("empty case file");
var output = args.Length > 1 ? args[1] : Path.ChangeExtension(args[0], ".results.txt");
var filter = args.Length > 2 ? args[2] : null;
using var log = new StreamWriter(output, append: false, Encoding.UTF8) { AutoFlush = true };
void Log(string line)
{
    var stamped = $"{DateTime.Now:HH:mm:ss.fff} {line}";
    Console.WriteLine(stamped);
    log.WriteLine(stamped);
}

var processes = new Win32ProcessService();
var windows = new Win32WindowService(NullLogger<Win32WindowService>.Instance);
var self = Environment.ProcessId;
var summary = new List<string>();
var caseNumber = 0;

var filters = filter?.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
foreach (var c in plan.Cases.Where(c => filters is null || filters.Any(f => c.Name.Contains(f, StringComparison.OrdinalIgnoreCase))))
{
    Log($"=== {c.Name}");
    var result = RunCase(c);
    summary.Add($"{(result.Ok ? "PASS" : "FAIL"),-4} {c.Name}: {result.Verdict}");
    Log($"--- {(result.Ok ? "PASS" : "FAIL")}: {result.Verdict}");
    Thread.Sleep(TimeSpan.FromSeconds(3));
}

Log("=== Summary");
foreach (var line in summary)
{
    Log(line);
}

return 0;

CaseResult RunCase(LaunchCase c)
{
    var before = Message(LaunchEventKind.BeforeLaunch, c);
    var ack = Send(before, TimeSpan.FromSeconds(5));
    if (ack is null)
    {
        return new CaseResult(false, "the app did not answer (is Monitor Picker running?)");
    }

    if (!ack.Environment.TryGetValue(LaunchEnvironment.GameRect, out var rectText) || rectText is null || !TryParseRect(rectText, out var target))
    {
        return new CaseResult(false, "the app did not route this launch (no game monitor in its reply)");
    }

    Log($"target {target}; environment: {string.Join(", ", ack.Environment.Select(kv => $"{kv.Key}={kv.Value}"))}");
    var previous = ack.Environment.ToDictionary(kv => kv.Key, kv => Environment.GetEnvironmentVariable(kv.Key));
    foreach (var (name, value) in ack.Environment)
    {
        Environment.SetEnvironmentVariable(name, value);
    }

    var started = DateTimeOffset.UtcNow;
    Process launched;
    try
    {
        // Like LaunchBox: a .bat runs through the shell, in its own folder, with a console.
        launched = Process.Start(new ProcessStartInfo(c.File, c.Arguments ?? string.Empty)
        {
            UseShellExecute = true,
            WorkingDirectory = c.WorkingDirectory ?? Path.GetDirectoryName(c.File)!,
        })!;
    }
    finally
    {
        foreach (var (name, value) in previous)
        {
            Environment.SetEnvironmentVariable(name, value);
        }
    }

    Send(Message(LaunchEventKind.AfterLaunch, c), TimeSpan.Zero);
    var tracked = new HashSet<int> { launched.Id };
    var exitSent = false;
    var last = string.Empty;
    var shownElsewhere = new List<string>();
    WindowInfo? main = null;
    var end = DateTime.UtcNow + TimeSpan.FromSeconds(c.Seconds);
    while (DateTime.UtcNow < end)
    {
        var snapshot = processes.GetProcesses();
        bool added;
        do
        {
            added = false;
            foreach (var p in snapshot)
            {
                if (!tracked.Contains(p.ProcessId) && tracked.Contains(p.ParentProcessId) && processes.GetStartTime(p.ProcessId) >= started.AddSeconds(-1))
                {
                    tracked.Add(p.ProcessId);
                    added = true;
                    Log($"process started: {p.ExecutableName} (pid {p.ProcessId}, parent {p.ParentProcessId})");
                }
            }
        }
        while (added);

        // LaunchBox reports the exit as soon as the process it started ends (eXo's "start" hand-offs).
        if (!exitSent && launched.HasExited)
        {
            exitSent = true;
            Log($"launched process exited (code {launched.ExitCode}); sending Exited like LaunchBox");
            Send(Message(LaunchEventKind.Exited, c), TimeSpan.Zero);
        }

        var all = windows.GetTopLevelWindows();
        var game = all.Where(w => tracked.Contains(w.ProcessId) && w.IsVisible && !IsConsole(w.ClassName)).ToList();
        var backdrop = all.Any(w => w.IsVisible && w.ProcessId != self && IsAppWindow(w) && w.Bounds.ApproximatelyEquals(target));
        var state = string.Join(" | ", game.Select(Describe)) + (backdrop ? " | +backdrop" : string.Empty);
        if (state != last)
        {
            Log(state.Length == 0 ? "(no game window)" : state);
            last = state;
        }

        foreach (var w in game.Where(w => !w.IsMinimized && w.Bounds.Width > 100 && w.Bounds.Height > 100 &&
                                          !target.Contains(w.Bounds.Center.X, w.Bounds.Center.Y)))
        {
            shownElsewhere.Add($"{w.ClassName} {w.Bounds}");
        }

        main = game.Where(w => !w.IsMinimized).OrderByDescending(w => (long)w.Bounds.Width * w.Bounds.Height).FirstOrDefault();
        Thread.Sleep(100);
    }

    // What the game monitor actually shows (menus and black bars are invisible in window sizes).
    try
    {
        var shot = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!,
            $"{++caseNumber:00}-{string.Concat(c.Name.Select(ch => char.IsLetterOrDigit(ch) ? ch : '_'))}.png");
        using var bitmap = new System.Drawing.Bitmap(target.Width, target.Height);
        using (var g = System.Drawing.Graphics.FromImage(bitmap))
        {
            g.CopyFromScreen(target.X, target.Y, 0, 0, bitmap.Size);
        }

        bitmap.Save(shot, System.Drawing.Imaging.ImageFormat.Png);
        Log($"screenshot {shot}");
    }
    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or ExternalException or ArgumentException)
    {
        Log($"screenshot failed: {ex.Message}");
    }

    // Verdict on the state just before closing.
    var finalBackdrop = windows.GetTopLevelWindows().Any(w => w.IsVisible && IsAppWindow(w) && w.Bounds.ApproximatelyEquals(target));
    string verdict;
    bool ok;
    if (main is null)
    {
        (ok, verdict) = (false, "no game window");
    }
    else if (!target.Contains(main.Bounds.Center.X, main.Bounds.Center.Y))
    {
        (ok, verdict) = (false, $"game window is on another monitor: {Describe(main)}");
    }
    else if (main.HasFrame)
    {
        (ok, verdict) = (false, $"game window has a title bar/frame (windowed): {Describe(main)}");
    }
    else if (main.Bounds.ApproximatelyEquals(target))
    {
        (ok, verdict) = (true, "fullscreen on the game monitor");
    }
    else if (finalBackdrop)
    {
        (ok, verdict) = (true, $"centred {main.Bounds.Width}x{main.Bounds.Height} on a black backdrop");
    }
    else
    {
        (ok, verdict) = (false, $"borderless but does not cover the game monitor: {Describe(main)}");
    }

    if (shownElsewhere.Count > 0)
    {
        ok = false;
        verdict += $"; was shown on another monitor ({shownElsewhere.Distinct().Count()} times, first {shownElsewhere[0]})";
    }

    // Close everything the launch started, then report the exit as LaunchBox would.
    foreach (var pid in tracked)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            p.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // already gone
        }
    }

    if (!exitSent)
    {
        launched.WaitForExit(5000);
        Send(Message(LaunchEventKind.Exited, c), TimeSpan.Zero);
    }

    return new CaseResult(ok, verdict);
}

LaunchEventMessage Message(LaunchEventKind kind, LaunchCase c) => new()
{
    Kind = kind,
    LaunchBoxProcessId = self,
    LaunchBoxDirectory = plan.LaunchBoxDirectory,
    GameId = c.Name,
    GameTitle = kind == LaunchEventKind.Exited ? string.Empty : c.Name,
    Platform = kind == LaunchEventKind.Exited ? string.Empty : c.Platform,
    ApplicationPath = c.File,
    PluginVersion = "harness",
    TimestampUtc = DateTimeOffset.UtcNow,
};

static LaunchAck? Send(LaunchEventMessage message, TimeSpan replyTimeout)
{
    try
    {
        using var client = new NamedPipeClientStream(".", PipeNames.LaunchEvents, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
        client.Connect(1000);
        var bytes = Encoding.UTF8.GetBytes(message.Serialize() + "\n");
        client.Write(bytes, 0, bytes.Length);
        client.Flush();
        if (replyTimeout <= TimeSpan.Zero)
        {
            return LaunchAck.Ok;
        }

        using var reader = new StreamReader(client, Encoding.UTF8, false, 256, leaveOpen: true);
        var read = reader.ReadLineAsync();
        return read.Wait(replyTimeout) ? LaunchAck.TryParse(read.Result) : null;
    }
    catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
    {
        return null;
    }
}

static bool TryParseRect(string text, out PixelRect rect)
{
    var parts = text.Split(',');
    if (parts.Length == 4 && parts.All(p => int.TryParse(p, out _)))
    {
        rect = new PixelRect(int.Parse(parts[0]), int.Parse(parts[1]), int.Parse(parts[2]), int.Parse(parts[3]));
        return true;
    }

    rect = default;
    return false;
}

static bool IsConsole(string cls) => cls is "ConsoleWindowClass" or "CASCADIA_HOSTING_WINDOW_CLASS" or "PseudoConsoleWindow";

static bool IsAppWindow(WindowInfo w)
{
    try
    {
        using var p = Process.GetProcessById(w.ProcessId);
        return p.ProcessName.StartsWith("LaunchBoxMonitorPicker", StringComparison.OrdinalIgnoreCase);
    }
    catch (ArgumentException)
    {
        return false;
    }
}

static string Describe(WindowInfo w) =>
    $"{w.ClassName} '{(w.Title.Length > 40 ? w.Title[..40] : w.Title)}' {w.Bounds}{(w.HasFrame ? " framed" : " borderless")}" +
    $"{(w.IsTopmost ? " topmost" : string.Empty)}{(w.IsMinimized ? " minimized" : string.Empty)}{(w.IsMaximized ? " maximized" : string.Empty)}" +
    $"{(w.IsOwned ? " owned" : string.Empty)}{(w.IsForeground ? " fg" : string.Empty)}";

[DllImport("user32.dll")]
static extern bool SetProcessDpiAwarenessContext(nint value);

internal sealed record CasePlan(string LaunchBoxDirectory, List<LaunchCase> Cases);

internal sealed record LaunchCase(string Name, string Platform, string File, string? Arguments, string? WorkingDirectory, int Seconds = 25);

internal sealed record CaseResult(bool Ok, string Verdict);
