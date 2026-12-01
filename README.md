# LaunchBox Monitor Picker

[![CI](https://github.com/Drakey83/launchbox-monitor-picker/actions/workflows/ci.yml/badge.svg)](https://github.com/Drakey83/launchbox-monitor-picker/actions/workflows/ci.yml)
[![Downloads](https://img.shields.io/github/downloads/Drakey83/launchbox-monitor-picker/total)](https://github.com/Drakey83/launchbox-monitor-picker/releases)

<img src="docs/icon.png" width="64" align="right" alt="" />

Opens **LaunchBox** on one monitor and makes every game you launch open on another monitor, such
as a CRT, fullscreen, covering that monitor's taskbar. Games open **only** on that monitor, never on
your main screen first, and your main screen's resolution and layout are never touched. When the
game exits, everything goes back the way it was.

It works with **eXoDOS, eXoWin3x, eXoWin9x, eXoScummVM, eXoDREAMM** and any other LaunchBox
platform. It isn't tied to DOSBox: it handles whatever emulator LaunchBox starts, including
DOSBox 0.74, DOSBox ECE, DOSBox Staging, DOSBox-X, ScummVM, RetroArch, MAME, 86Box, PCBox and
DREAMM.

It runs only on your computer: no telemetry and no ads. The only network connection it ever makes
is when you click **Check for updates**. Some antivirus programs flag window hooks in general; the
hook is open source (`native/hook`) and only acts on the game LaunchBox starts.

## Screenshots

**Setup wizard.** Every monitor is detected and drawn as Windows arranges it. A likely CRT is
marked but never chosen for you.

![Setup wizard: monitor layout preview and the LaunchBox and Games choice for each monitor](docs/screenshots/setup-wizard.png)

**Test screen.** Test fills the chosen monitor so you can see which physical screen it is.

<img src="docs/screenshots/test-screen.png" width="480" alt="Test screen filling the CRT: This is the GAME monitor, DELL M781s, 1024x768 at 85 Hz" />

**Settings.** Choose how games open, whether the app starts with LaunchBox, and logging.

![Settings, General tab](docs/screenshots/settings-general.png)

**LaunchBox tab.** Every LaunchBox install is found, including one per eXo collection. Install or
update the plugin in each, and switch eXo's DOSBox between fullscreen and windowed.

![Settings, LaunchBox tab: each detected LaunchBox with its plugin status](docs/screenshots/settings-launchbox.png)

## How it works

1. **The plugin.** A small LaunchBox plugin tells the app when a game is about to start, when it has
   started, and when it exits. It marks the processes LaunchBox starts for the game.
2. **Window-creation hook.** Just before the game starts, the app installs a small window-creation
   hook. In the game's processes, and in the game's console window:
   - every window is **created on the game monitor**, so it never appears anywhere else, not for a
     single frame;
   - any move the game makes is kept on the game monitor;
   - the emulator's own fullscreen and resolution changes are redirected to the game monitor, so
     eXo's DOSBox fullscreen setting works on a CRT and your main screen's resolution is never
     touched.

   The hook does nothing in any other program. The system-wide part of it is removed a few seconds
   after the game is on the game monitor (the game keeps placing its own windows), so it never slows
   down other programs, and it is fully gone when the game ends.
3. **Fullscreen.** DOSBox's own fullscreen only works on the primary display, so when an emulator asks
   for fullscreen it gets a borderless window that covers the game monitor exactly. It still thinks it
   is fullscreen. The app keeps the game above that monitor's taskbar (or keeps it windowed, if you
   prefer).
4. **When the game exits,** anything the app changed is restored. Your display layout is never
   changed, and LaunchBox is never touched while a game runs.

While a game runs the app only does cheap checks; the full monitor scan (which goes through the
graphics driver) is done once and repeated only when the display layout actually changes.

Monitors are identified by their hardware ID (EDID and device path), not by Windows' display
numbers, so unplugging a monitor or updating a driver doesn't mix them up. Nothing assumes a
particular resolution, monitor count, layout or taskbar position. If the game monitor is
unplugged, games open on the primary monitor, you get a notification, and nothing breaks.

## Install

1. Download the latest release from
   [Releases](https://github.com/Drakey83/launchbox-monitor-picker/releases):
   - `LaunchBoxMonitorPicker-x.y.z-setup.exe` is the installer. It installs per user and needs no
     admin rights.
   - `LaunchBoxMonitorPicker-x.y.z-portable-win-x64.zip` is the portable version: unzip it
     anywhere and run `LaunchBoxMonitorPicker.exe`.

   Both are self-contained, so you don't need to install .NET.
2. **Close LaunchBox and Big Box**, then start LaunchBox Monitor Picker.
3. The setup wizard opens:
   - Choose the monitor for **LaunchBox** and the monitor for **Games**. Use **Test** to check
     which physical screen is which. A likely CRT is marked, but nothing is chosen for you.
   - Choose which LaunchBox to start. Each eXo collection has its own LaunchBox; all of them are
     found automatically.
   - Leave **install the plugin** ticked for every LaunchBox you start games from.
4. Click **Finish**. The app lives in the system tray.

## Use

- **You don't need to start the app yourself.** Once the plugin is installed, opening LaunchBox or
  Big Box starts the app in the tray and moves LaunchBox to its monitor. If the app was closed,
  launching a game starts it again. You can also turn on **Start with Windows** in Settings.
- **Start LaunchBox** from the tray menu, or let the app start it when it launches (a setting).
- Launch any game as usual. It opens on the game monitor.
- The tray menu has **Pause Routing** / **Resume Routing** (games open where they normally would),
  **Open Settings**, **Check for Updates...**, **Open Log Folder** and **Exit**.

## Updating

Click **Check for Updates...** in the tray menu, or **Check for updates** in Settings → About. If a
newer version is available, click **Download and install**:

1. The installer is downloaded.
2. It is checked against the release's SHA-256 checksum.
3. It is installed silently.
4. The app restarts in the tray.

The LaunchBox plugin is updated at the same time, and LaunchBox can stay open: the next game you
launch uses the new version. (The file in LaunchBox's Plugins folder is a small loader that never
changes; it loads the plugin from the app's folder.)

The portable version shows a link to the new zip instead. Updates are never checked automatically.

## Settings

Open them from the tray icon (double-click it, or right-click and choose **Open Settings**).
Settings are saved in `%APPDATA%\LaunchBoxMonitorPicker\settings.json`.

| Tab | What you can change |
|---|---|
| General | Start automatically when LaunchBox starts (on by default). Fullscreen or windowed by default. Keep the game on its monitor. How long to wait for the game window. Start with Windows (off by default). Start LaunchBox with the app. Debug logging, and measuring DOSBox games while they run (both off by default). An experimental primary-display switch (off by default; not recommended, it can rearrange other windows). |
| Monitors | Frontend and game monitors, with Test buttons. Optional resolution switch for the game monitor while a game runs, for example 640x480 at 60 Hz on a CRT (off by default, always restored, even after a crash). |
| LaunchBox | Which LaunchBox or Big Box to start. Install, update or remove the plugin in each detected LaunchBox. |
| Overrides | Per platform or per game: open on the game monitor, the LaunchBox monitor, a specific monitor, or don't move it at all. Each can be windowed or fullscreen. |
| Emulators | Built-in emulator rules, plus your own (executable pattern, fullscreen method, hotkey). |
| About | Version, Check for updates (with an option to include pre-releases), and re-run the setup wizard. |

### Tips for eXo collections

- Leave eXo's DOSBox setting on **fullscreen** (eXo's default): the game then fills the game monitor.
  Windowed works too; Settings → LaunchBox has the same switch as eXo's own setup.
- eXo's DOSBox 0.74 builds can't be resized by another program while windowed; such a window is
  centred on the game monitor on black, letterboxed.
- If an eXo game shows a question before it starts (language, "change these options? Y/N"), answer
  it as usual. The app waits for the real game window.
- When a DOSBox game has captured the mouse, press Ctrl+F10 (DOSBox) or Alt+Tab to get it back.

## Logs and reporting problems

Logs are in `%APPDATA%\LaunchBoxMonitorPicker\logs`. Use **Open Log Folder** in the tray menu to get
there. Turn on debug logging in Settings for more detail, reproduce the problem, then attach the
newest log file to a
[bug report](https://github.com/Drakey83/launchbox-monitor-picker/issues/new?template=bug_report.yml).

For stutter or slowdown in DOSBox games, also turn on **Measure DOSBox games while they run** in
Settings → General, play for a minute, and attach `game-timing.log` from the same folder. Every 10
seconds it records the game's frame timing, emulator stalls, sound dropouts and, when the emulator is
stuck, where.

See [docs/known-limitations.md](docs/known-limitations.md) for what can't be done and why.

## Build from source

Requirements: Windows 10 or 11, the [.NET 10 SDK](https://dotnet.microsoft.com/download), and the
Visual Studio C++ build tools for the native hook (`./build/native.ps1`). The app targets .NET 10; the
LaunchBox plugin targets .NET Core 3.1 so it loads in every LaunchBox from 11.x to 14.x (see
[known limitations](docs/known-limitations.md#plugin-target-framework)). Releases are self-contained:
users don't install .NET.

```powershell
git clone https://github.com/Drakey83/launchbox-monitor-picker.git
cd launchbox-monitor-picker
dotnet build -c Release
dotnet test -c Release
```

The app is built to `src/LaunchBoxMonitorPicker.App/bin/Release/net10.0-windows/`, with the plugin
loader and runtime in its `plugin` subfolder.

To package a release: install [Inno Setup 6](https://jrsoftware.org/isinfo.php), then run:

```powershell
./build/package.ps1 -Version 1.0.0
```

Add `-SkipInstaller` to build only the portable zip. Output goes to `artifacts/`.

Pushing a tag like `v1.0.0` runs the Release workflow. It builds, tests, packages and publishes a
GitHub Release. Versions follow [Semantic Versioning](https://semver.org); see
[CHANGELOG.md](CHANGELOG.md).

### Repository layout

| Path | Contents |
|---|---|
| `src/LaunchBoxMonitorPicker.Core` | All the logic: monitor selection, settings, window matching, the launch/exit state machine, display-change journals. No UI and no Win32 calls. |
| `src/LaunchBoxMonitorPicker.Win32` | P/Invoke wrappers behind Core's interfaces. |
| `src/LaunchBoxMonitorPicker.App` | WPF tray app, wizard and settings. |
| `src/LaunchBoxMonitorPicker.LaunchBoxPlugin.Loader` | The file LaunchBox loads from its Plugins folder: a loader that never changes and loads the runtime from the app's folder, reloading it after updates. |
| `src/LaunchBoxMonitorPicker.LaunchBoxPlugin` | The plugin runtime (`LaunchBoxMonitorPicker.PluginRuntime.dll`): forwards launch events to the app. |
| `stubs/Unbroken.LaunchBox.Plugins` | Compile-time stand-in for LaunchBox's plugin API (never shipped). |
| `tests/*` | xUnit tests. Win32 is faked; the real display API is never touched by tests. |
| `docs/` | [Decision record](docs/decision-launch-detection.md), [known limitations](docs/known-limitations.md), [manual test checklist](docs/manual-test-checklist.md). |

## How this project is made

This app is written with the help of AI (Anthropic's Claude, through Claude Code), directed, tested
and maintained by its author. Every change is built and tested before release; see the tests in
`tests/` and the [manual test checklist](docs/manual-test-checklist.md).

## License

[MIT](LICENSE). LaunchBox and Big Box are products of Unbroken Software; this project is not
affiliated with them or with the eXo projects.
